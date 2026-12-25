using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace userdata
{
    /// <summary>
    /// 简易匿名遥测与连接成功率计数服务：
    /// 1. 定期上报在线心跳（用于后台统计分时段在线数、DAU/3日/7日/月活）
    /// 2. 按节点统计连接成功率，FastP2P 仅在用户手动关闭未连通的隧道时记失败。
    /// 所有上报均为后台静默异步执行，失败不影响主程序任何功能。
    /// </summary>
    internal sealed class TelemetryService
    {
        public static TelemetryService Instance { get; } = new TelemetryService();

        /// <summary>
        /// 统计后台地址；部署好 opl-stats 后可在此处或 bin\stats_url.txt 中配置。
        /// </summary>
        public const string DefaultBaseUrl = "https://stats.gldhn.top";

        /// <summary>
        /// 可选上报校验密钥（对应服务端 OPL_STATS_INGEST_KEY，留空则不启用校验）。
        /// </summary>
        public const string DefaultIngestKey = "";

        public const int MinValidRunSeconds = 10;
        public const int MinValidFastP2pFailSeconds = 25;
        private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(2);

        private static readonly HttpClient Client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(5)
        };

        private readonly object _lock = new object();
        private Func<string> _uidProvider;
        private Func<string> _nodeProvider;
        private Timer _heartbeatTimer;
        private bool _presenceStarted;
        private string _resolvedBaseUrl;

        // 当前运行会话的连接计数状态
        private string _runId;
        private string _runNodeId;
        private string _runNodeName;
        private string _runCore;
        private bool _runHasTunnels;
        private readonly System.Diagnostics.Stopwatch _runTimer = new System.Diagnostics.Stopwatch();
        private bool _runMinDurationReached;
        private bool _runAttemptReported;
        private bool _runSucceeded;
        private bool _runSuccessReported;
        private bool _runPeerOffline;
        private bool _runPeerOfflineReported;
        private string _runConnectMode;
        private CancellationTokenSource _runDelayCts;

        private TelemetryService() { }

        public string ResolveBaseUrl()
        {
            if (_resolvedBaseUrl != null)
                return _resolvedBaseUrl;

            string url = DefaultBaseUrl;
            try
            {
                string overridePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "stats_url.txt");
                if (File.Exists(overridePath))
                {
                    string custom = File.ReadAllText(overridePath, Encoding.UTF8).Trim();
                    if (!string.IsNullOrWhiteSpace(custom) &&
                        (custom.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                         custom.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
                    {
                        url = custom;
                    }
                }
            }
            catch { }

            _resolvedBaseUrl = (url ?? string.Empty).Trim().TrimEnd('/');
            return _resolvedBaseUrl;
        }

        public static string ComputeClientId(string rawUid)
        {
            string source = string.IsNullOrWhiteSpace(rawUid) ? Environment.MachineName : rawUid.Trim();
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("opl-client:" + source));
                var sb = new StringBuilder(16);
                for (int i = 0; i < 8; i++)
                    sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        private string GetClientId()
        {
            try
            {
                string uid = _uidProvider != null ? _uidProvider() : null;
                return ComputeClientId(uid);
            }
            catch
            {
                return ComputeClientId(null);
            }
        }

        public void StartPresence(Func<string> uidProvider, Func<string> nodeProvider)
        {
            lock (_lock)
            {
                _uidProvider = uidProvider;
                _nodeProvider = nodeProvider;
                if (_presenceStarted)
                    return;
                _presenceStarted = true;
                _heartbeatTimer = new Timer(_ => SendHeartbeatAsync(), null, TimeSpan.FromSeconds(2), HeartbeatInterval);
            }
        }

        public void SendOfflineBestEffort()
        {
            EndConnectionRun();
            Timer timerToDispose;
            lock (_lock)
            {
                timerToDispose = _heartbeatTimer;
                _heartbeatTimer = null;
                _presenceStarted = false;
            }
            try { timerToDispose?.Dispose(); } catch { }

            string baseUrl = ResolveBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
                return;

            try
            {
                var payload = new { clientId = GetClientId() };
                Task task = PostJsonAsync(baseUrl + "/api/v1/telemetry/offline", payload, timeoutMs: 1000);
                task.Wait(1000);
            }
            catch { }
        }

        private void SendHeartbeatAsync()
        {
            string baseUrl = ResolveBaseUrl();
            if (string.IsNullOrEmpty(baseUrl))
                return;

            string nodeId = string.Empty;
            try { nodeId = _nodeProvider != null ? (_nodeProvider() ?? string.Empty) : string.Empty; } catch { }

            var payload = new
            {
                clientId = GetClientId(),
                appVersion = AppVersion.Current,
                nodeId,
                os = Environment.Is64BitOperatingSystem ? "windows-x64" : "windows-x86"
            };
            _ = PostJsonAsync(baseUrl + "/api/v1/telemetry/heartbeat", payload, timeoutMs: 5000);
        }

        /// <summary>
        /// 每次启动核心后调用。满 10 秒后开始统计有效连接。
        /// </summary>
        public void BeginConnectionRun(string nodeId, string nodeName, string coreName, bool hasEnabledTunnels)
        {
            CancellationToken token;
            string runId;

            lock (_lock)
            {
                CancelRunTimerLocked();

                runId = Guid.NewGuid().ToString("N");
                _runId = runId;
                _runNodeId = string.IsNullOrWhiteSpace(nodeId) ? "custom" : nodeId.Trim();
                _runNodeName = string.IsNullOrWhiteSpace(nodeName) ? _runNodeId : nodeName.Trim();
                _runCore = string.IsNullOrWhiteSpace(coreName) ? "openp2p" : coreName.Trim();
                _runHasTunnels = hasEnabledTunnels;
                _runTimer.Restart();
                _runMinDurationReached = false;
                _runAttemptReported = false;
                _runSucceeded = false;
                _runSuccessReported = false;
                _runPeerOffline = false;
                _runPeerOfflineReported = false;
                _runConnectMode = string.Empty;
                _runDelayCts = new CancellationTokenSource();
                token = _runDelayCts.Token;
            }

            _ = WaitAndReportAttemptAsync(runId, token);
        }

        /// <summary>
        /// 当本次运行建立连接成功时调用：
        /// - 若运行未满 10s，仅标记成功状态，待满 10s 后一并上报；
        /// - 若已满 10s 且尚未上报成功，立即以同一 runId 幂等补报成功次数 +1。
        /// </summary>
        public void MarkCurrentRunSucceeded(string connectMode = null, bool isTunnelEvent = false)
        {
            object payloadToSend = null;

            lock (_lock)
            {
                if (string.IsNullOrEmpty(_runId))
                    return;

                // 有启用隧道时，只以真实隧道连通作为成功；无启用隧道（房主模式）时以节点上线作为成功
                if (_runHasTunnels && !isTunnelEvent)
                    return;

                string normalizedMode = string.IsNullOrWhiteSpace(connectMode)
                    ? string.Empty
                    : connectMode.Trim().ToLowerInvariant();
                bool modeUpgraded = false;
                if (!string.IsNullOrEmpty(normalizedMode))
                {
                    // 允许空值补齐，或将先到达的 direct（如中继传输层 QUIC connected）修正为 relay
                    bool shouldSetMode = string.IsNullOrEmpty(_runConnectMode) ||
                        (string.Equals(_runConnectMode, "direct", StringComparison.Ordinal) &&
                         string.Equals(normalizedMode, "relay", StringComparison.Ordinal));
                    if (shouldSetMode && !string.Equals(_runConnectMode, normalizedMode, StringComparison.Ordinal))
                    {
                        _runConnectMode = normalizedMode;
                        modeUpgraded = true;
                    }
                }
                else if (!_runHasTunnels && string.IsNullOrEmpty(_runConnectMode))
                {
                    _runConnectMode = "host";
                }

                _runPeerOffline = false;
                _runSucceeded = true;

                if ((_runAttemptReported || _runMinDurationReached) && (!_runSuccessReported || modeUpgraded))
                {
                    _runAttemptReported = true;
                    _runSuccessReported = true;
                    payloadToSend = BuildConnectPayloadLocked();
                }
            }

            if (payloadToSend != null)
            {
                string baseUrl = ResolveBaseUrl();
                if (!string.IsNullOrEmpty(baseUrl))
                    _ = PostJsonAsync(baseUrl + "/api/v1/telemetry/connect", payloadToSend, timeoutMs: 5000);
            }
        }

        /// <summary>
        /// 当检测到对端不在线（peer offline）时调用：
        /// - 未满 10s：在满 10s 时抑制失败尝试上报；
        /// - 已满 10s 且之前已上报过未成功尝试：立即以同一 runId 补报 peerOffline=true，让后台从分母中排除。
        /// </summary>
        public void MarkCurrentRunPeerOffline()
        {
            object payloadToSend = null;

            lock (_lock)
            {
                if (string.IsNullOrEmpty(_runId) || _runSucceeded || !_runHasTunnels)
                    return;

                _runPeerOffline = true;
                if (_runAttemptReported && !_runPeerOfflineReported)
                {
                    _runPeerOfflineReported = true;
                    payloadToSend = BuildConnectPayloadLocked();
                }
            }

            if (payloadToSend != null)
            {
                string baseUrl = ResolveBaseUrl();
                if (!string.IsNullOrEmpty(baseUrl))
                    _ = PostJsonAsync(baseUrl + "/api/v1/telemetry/connect", payloadToSend, timeoutMs: 5000);
            }
        }

        public bool TryReportFastP2pStop(out string runId, out int durationSeconds)
        {
            object payload;
            lock (_lock)
            {
                runId = _runId;
                var elapsed = _runTimer.Elapsed;
                durationSeconds = (int)elapsed.TotalSeconds;
                if (runId == null || _runCore != "fastp2p" || !_runHasTunnels || _runSucceeded ||
                    _runPeerOffline || _runAttemptReported || elapsed.TotalSeconds < MinValidFastP2pFailSeconds)
                    return false;

                _runAttemptReported = true;
                payload = BuildConnectPayloadLocked();
            }
            string baseUrl = ResolveBaseUrl();
            if (!string.IsNullOrEmpty(baseUrl))
                _ = PostJsonAsync(baseUrl + "/api/v1/telemetry/connect", payload, timeoutMs: 5000);
            return true;
        }

        public void EndConnectionRun()
        {
            lock (_lock)
            {
                CancelRunTimerLocked();
                _runId = null;
                _runMinDurationReached = false;
                _runAttemptReported = false;
                _runSucceeded = false;
                _runSuccessReported = false;
                _runPeerOffline = false;
                _runPeerOfflineReported = false;
            }
        }

        /// <summary>
        /// 在用户明确同意后，上报 FastP2P 本次连接失败的未脱敏原始日志与环境信息。
        /// </summary>
        public void ReportFastP2pFailure(
            string runId,
            string nodeUid,
            string failReason,
            int durationSeconds,
            string tunnelsSummary,
            string rawLogs)
        {
            string baseUrl = ResolveBaseUrl();
            if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrWhiteSpace(runId))
                return;

            bool hasProxyTun = FastP2pSupport.DetectProxyOrTunAdapters(out string proxyAdapters);
            var payload = new
            {
                runId = runId.Trim(),
                clientId = GetClientId(),
                nodeUid = (nodeUid ?? string.Empty).Trim(),
                appVersion = AppVersion.Current,
                os = Environment.Is64BitOperatingSystem ? "windows-x64" : "windows-x86",
                failReason = string.IsNullOrWhiteSpace(failReason) ? "unknown" : failReason.Trim(),
                durationSec = Math.Max(0, durationSeconds),
                hasProxyTun,
                proxyAdapters = proxyAdapters ?? string.Empty,
                tunnelsSummary = tunnelsSummary ?? string.Empty,
                rawLogs = rawLogs ?? string.Empty
            };

            _ = PostJsonAsync(baseUrl + "/api/v1/telemetry/fastp2p-fail", payload, timeoutMs: 10000);
        }

        private async Task WaitAndReportAttemptAsync(string expectedRunId, CancellationToken token)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(MinValidRunSeconds), token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                    return;

                object payloadToSend = null;
                lock (_lock)
                {
                    if (token.IsCancellationRequested ||
                        !string.Equals(_runId, expectedRunId, StringComparison.Ordinal) ||
                        _runAttemptReported)
                    {
                        return;
                    }

                    _runMinDurationReached = true;
                    if (!_runSucceeded && (_runPeerOffline || _runCore == "fastp2p"))
                        return;

                    _runAttemptReported = true;
                    if (_runSucceeded)
                        _runSuccessReported = true;
                    payloadToSend = BuildConnectPayloadLocked();
                }

                if (payloadToSend != null)
                {
                    string baseUrl = ResolveBaseUrl();
                    if (!string.IsNullOrEmpty(baseUrl))
                        await PostJsonAsync(baseUrl + "/api/v1/telemetry/connect", payloadToSend, timeoutMs: 5000).ConfigureAwait(false);
                }
            }
            catch (TaskCanceledException) { }
            catch { }
        }

        private object BuildConnectPayloadLocked()
        {
            int duration = Math.Max(MinValidRunSeconds, (int)_runTimer.Elapsed.TotalSeconds);
            return new
            {
                clientId = GetClientId(),
                runId = _runId,
                nodeId = _runNodeId,
                nodeName = _runNodeName,
                core = _runCore,
                appVersion = AppVersion.Current,
                runType = _runHasTunnels ? "tunnel" : "host",
                succeeded = _runSucceeded,
                peerOffline = _runPeerOffline && !_runSucceeded,
                connectMode = _runConnectMode ?? string.Empty,
                durationSec = duration
            };
        }

        private void CancelRunTimerLocked()
        {
            if (_runDelayCts != null)
            {
                try { _runDelayCts.Cancel(); } catch { }
                try { _runDelayCts.Dispose(); } catch { }
                _runDelayCts = null;
            }
        }

        private static async Task PostJsonAsync(string url, object payload, int timeoutMs)
        {
            try
            {
                string jsonText = JsonConvert.SerializeObject(payload);
                using (var cts = new CancellationTokenSource(timeoutMs))
                using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                {
                    if (!string.IsNullOrEmpty(DefaultIngestKey))
                        request.Headers.TryAddWithoutValidation("X-OPL-Key", DefaultIngestKey);
                    request.Content = new StringContent(jsonText, Encoding.UTF8, "application/json");
                    using (await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false))
                    {
                    }
                }
            }
            catch
            {
                // 静默忽略遥测网络异常，避免干扰主流程
            }
        }
    }
}
