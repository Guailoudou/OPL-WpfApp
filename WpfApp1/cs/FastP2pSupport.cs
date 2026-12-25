using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OPL_WpfApp.Utils;

namespace userdata
{
    /// <summary>
    /// FastP2P 实验节点附加适配模块：
    /// 不修改原有 OpenP2P 核心逻辑，仅在切换到 FastP2P 实验节点时自动将 OPL 配置转化为 FastP2P 配置、
    /// 启动独立核心并将 FastP2P 的结构化 JSON 事件映射为现有 OPL 日志事件。
    /// </summary>
    internal static class FastP2pSupport
    {
        public const string NodeId = "fastp2p.top";
        public const string NodeName = "FastP2P 实验节点 (测试)";
        public const string ServerHost = "fastp2p.top";
        public const int ServerPort = 27183;

        /// <summary>
        /// 统一测试账号 Token（16 位数字）。
        /// 拿到官方测试账号 Token 后直接填入此处即可；在未硬编码前也支持通过 bin\fastp2p_token.txt 本地覆盖测试。
        /// </summary>
        public static readonly ulong UnifiedToken = 2115392132806551UL;

        public const string ExecutableName = "fastp2p.exe";
        public const string ArchiveName = "fastp2p.zip";
        public const string ConfigFileName = "fastp2p.config.json";
        public const string HostCompanionConfigFileName = "fastp2p.host.config.json";
        public const string IdentityFileName = "fastp2p.identity";
        public const string TokenOverrideFileName = "fastp2p_token.txt";
        public const string LogFileName = "fastp2p.log";
        private const long MaxLogFileBytes = 5L * 1024 * 1024;
        private static readonly object LogFileLock = new object();

        public const string ReleaseDownloadUrlPrefix =
            "https://file.gldhn.top/file/fastp2p-windows-x86_64-v";

        public const string LegacyReleaseDownloadUrl =
            "https://file.gldhn.top/file/fastp2p-windows-x86_64.exe";

        public static string GetReleaseDownloadUrl(string version) =>
            $"{ReleaseDownloadUrlPrefix}{version}.zip";

        public static bool IsZipReleaseUrl(string url) =>
            !string.IsNullOrWhiteSpace(url) &&
            url.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        public static bool IsValidReleaseUrl(string version, string url)
        {
            if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url))
                return false;

            return string.Equals(url, GetReleaseDownloadUrl(version), StringComparison.Ordinal) ||
                   string.Equals(url, LegacyReleaseDownloadUrl, StringComparison.Ordinal);
        }

        public static bool IsSupportedPlatform => Environment.Is64BitOperatingSystem;

        public static string BinDirectory => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
        public static string LogDirectory => Path.Combine(BinDirectory, "log");
        public static string ExecutablePath => Path.Combine(BinDirectory, ExecutableName);
        public static string ConfigPath => Path.Combine(BinDirectory, ConfigFileName);
        public static string HostCompanionConfigPath => Path.Combine(BinDirectory, HostCompanionConfigFileName);
        public static string IdentityPath => Path.Combine(BinDirectory, IdentityFileName);
        public static string LogFilePath => Path.Combine(LogDirectory, LogFileName);
        public static string RotatedLogFilePath => LogFilePath + ".1";

        public static void AppendLogBanner(string title)
        {
            AppendLogLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] ----- {title} -----");
        }

        public static void AppendLogLine(string line)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;

            string clean = line.TrimEnd('\r', '\n');
            lock (LogFileLock)
            {
                try
                {
                    Directory.CreateDirectory(LogDirectory);
                    if (File.Exists(LogFilePath))
                    {
                        var info = new FileInfo(LogFilePath);
                        if (info.Length >= MaxLogFileBytes)
                        {
                            try { if (File.Exists(RotatedLogFilePath)) File.Delete(RotatedLogFilePath); } catch { }
                            try { File.Move(LogFilePath, RotatedLogFilePath); } catch { }
                        }
                    }

                    using (var writer = new StreamWriter(LogFilePath, append: true, encoding: Encoding.UTF8))
                    {
                        writer.WriteLine(clean);
                    }
                }
                catch { }
            }
        }

        public static ulong ResolveToken()
        {
            if (UnifiedToken != 0UL)
                return UnifiedToken;

            try
            {
                string overridePath = Path.Combine(BinDirectory, TokenOverrideFileName);
                if (File.Exists(overridePath))
                {
                    string raw = File.ReadAllText(overridePath, Encoding.UTF8).Trim();
                    if (ulong.TryParse(raw, out ulong parsed) && parsed != 0UL)
                        return parsed;
                }
            }
            catch { }

            return 0UL;
        }

        public static OpenP2pNode CreateExperimentalNode()
        {
            return new OpenP2pNode
            {
                Id = NodeId,
                Name = NodeName,
                Host = ServerHost,
                Token = ResolveToken(),
                Core = OpenP2pNode.FastP2pCore
            };
        }

        public static string BuildRunArguments(string configPath)
        {
            return $"run --config \"{configPath}\" --identity-file \"{IdentityPath}\"";
        }

        /// <summary>
        /// 将 OPL 当前的 OpenP2P 配置自动转化为 FastP2P JSON 配置并写入独立的 bin\fastp2p.config.json，
        /// 不会改动原有 bin\config.json。
        /// </summary>
        public static string ConvertAndWriteConfig(Config openP2pConfig, ulong token, out List<App> activeApps)
        {
            if (openP2pConfig == null || openP2pConfig.Network == null)
                throw new InvalidOperationException("OPL 基础配置尚未初始化。");
            if (token == 0UL)
                throw new InvalidOperationException("FastP2P 实验节点 Token 尚未配置。");

            string nodeUid = (openP2pConfig.Network.Node ?? string.Empty).Trim();
            if (nodeUid.Length < 8)
                throw new InvalidOperationException("本机 UID 长度不足 8 位，无法用于 FastP2P 节点名。");

            activeApps = new List<App>();
            var appsArray = new JArray();

            if (openP2pConfig.Apps != null)
            {
                int index = 0;
                foreach (App app in openP2pConfig.Apps)
                {
                    index++;
                    if (app == null || app.Enabled == 0)
                        continue;

                    string peerNode = (app.PeerNode ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(peerNode) ||
                        string.Equals(peerNode, nodeUid, StringComparison.OrdinalIgnoreCase) ||
                        app.SrcPort <= 0 || app.SrcPort > 65535 ||
                        app.DstPort <= 0 || app.DstPort > 65535)
                    {
                        Logger.Log($"[提示] FastP2P 配置转化已跳过无效或自连隧道：{app.AppName ?? ("#" + index)}");
                        continue;
                    }

                    string protocol = string.Equals(app.Protocol, "udp", StringComparison.OrdinalIgnoreCase)
                        ? "udp"
                        : "tcp";
                    string dstHost = string.IsNullOrWhiteSpace(app.DstHost) ? "127.0.0.1" : app.DstHost.Trim();
                    string underlay = NormalizeUnderlayProtocol(app.UnderlayProtocol);
                    string appName = string.IsNullOrWhiteSpace(app.AppName)
                        ? $"opl-{protocol}-{app.SrcPort}"
                        : app.AppName.Trim();

                    var appObj = new JObject
                    {
                        ["AppName"] = appName,
                        ["Protocol"] = protocol,
                        ["BindIP"] = "127.0.0.1",
                        ["SrcPort"] = app.SrcPort,
                        ["PeerNode"] = peerNode,
                        ["DstHost"] = dstHost,
                        ["DstPort"] = app.DstPort,
                        ["UnderlayProtocol"] = underlay,
                        ["Enabled"] = 1
                    };

                    if (!string.IsNullOrWhiteSpace(app.RelayNode))
                        appObj["RelayNode"] = app.RelayNode.Trim();

                    appsArray.Add(appObj);
                    activeApps.Add(new App
                    {
                        AppName = appName,
                        Protocol = protocol,
                        SrcPort = app.SrcPort,
                        PeerNode = peerNode,
                        DstHost = dstHost,
                        DstPort = app.DstPort,
                        UnderlayProtocol = underlay,
                        Enabled = 1
                    });
                }
            }

            var networkObj = new JObject
            {
                ["Node"] = nodeUid,
                ["AutoNode"] = false,
                ["Token"] = token,
                ["ServerHost"] = ServerHost,
                ["ServerPort"] = ServerPort,
                ["AutoPortMapping"] = true
            };
            if (openP2pConfig.Network.PublicIPPort > 0 && openP2pConfig.Network.PublicIPPort <= 65535)
                networkObj["PublicIPPort"] = openP2pConfig.Network.PublicIPPort;

            var root = new JObject
            {
                ["network"] = networkObj,
                ["apps"] = appsArray
            };

            Directory.CreateDirectory(BinDirectory);
            string jsonText = root.ToString(Formatting.Indented);
            // 无 BOM UTF-8，确保 json-c 严格解析通过
            File.WriteAllText(ConfigPath, jsonText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Logger.Log($"[执行] 已自动将 OPL 配置转化为 FastP2P 配置（有效隧道 {activeApps.Count} 条）");
            return ConfigPath;
        }

        /// <summary>
        /// 写入双核兼容模式专用的 FastP2P 纯房主监听配置（无出站隧道、不占用固定本地端口），
        /// 与当前 OpenP2P 核心共享同一本机 UID，使切换至 FastP2P 的好友可直接连入本机。
        /// </summary>
        public static string WriteHostCompanionConfig(string nodeUid, ulong token)
        {
            string trimmedUid = (nodeUid ?? string.Empty).Trim();
            if (trimmedUid.Length < 8)
                throw new InvalidOperationException("本机 UID 长度不足 8 位，无法启动 FastP2P 双核兼容监听。");
            if (token == 0UL)
                throw new InvalidOperationException("FastP2P Token 尚未配置。");

            var root = new JObject
            {
                ["network"] = new JObject
                {
                    ["Node"] = trimmedUid,
                    ["AutoNode"] = false,
                    ["Token"] = token,
                    ["ServerHost"] = ServerHost,
                    ["ServerPort"] = ServerPort,
                    ["AutoPortMapping"] = true
                },
                ["apps"] = new JArray()
            };

            Directory.CreateDirectory(BinDirectory);
            string jsonText = root.ToString(Formatting.Indented);
            File.WriteAllText(HostCompanionConfigPath, jsonText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return HostCompanionConfigPath;
        }

        private static string NormalizeUnderlayProtocol(string raw)
        {
            string val = (raw ?? string.Empty).Trim().ToLowerInvariant();
            switch (val)
            {
                case "tcp":
                case "tcp-v4":
                case "tcp-v6":
                case "quic":
                case "quic-v4":
                case "quic-v6":
                    return val;
                default:
                    return "quic";
            }
        }

        public static string Sha256(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
        }

        public static bool TryExtractVerifiedExecutable(string zipPath, string destinationPath, string expectedSha256, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(expectedSha256))
            {
                error = "缺少 FastP2P SHA-256 校验值";
                return false;
            }

            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(zipPath))
                {
                    ZipArchiveEntry entry = archive.Entries.FirstOrDefault(e =>
                        !string.IsNullOrEmpty(e.Name) &&
                        (string.Equals(e.Name, ExecutableName, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(e.Name, "fastp2p-windows-x86_64.exe", StringComparison.OrdinalIgnoreCase)));

                    if (entry == null)
                    {
                        error = $"压缩包内未找到 {ExecutableName}";
                        return false;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destinationPath));
                    using (Stream entryStream = entry.Open())
                    using (var outputStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        entryStream.CopyTo(outputStream);
                    }
                }

                string actualHash = Sha256(destinationPath);
                if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"校验值不匹配（期望 {expectedSha256}，实际 {actualHash ?? "null"}）";
                    try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
                    return false;
                }

                return true;
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                error = ex.Message;
                try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
                return false;
            }
        }

        public static async Task EnsureCoreAsync(Task<UpdateInfo> check, bool autoUpdate)
        {
            bool installed = File.Exists(ExecutablePath);
            if (installed && !autoUpdate)
                return;

            var update = await check;
            if (update == null && !installed)
                update = UpdateService.Default.ReadCached();
            if (update?.HasFastP2p != true)
            {
                Logger.Log("[警告] 缺少有效的 FastP2P 更新信息，已跳过下载");
                return;
            }
            if (installed && string.Equals(Sha256(ExecutablePath), update.FpSha256, StringComparison.OrdinalIgnoreCase))
                return;

            string saveName = IsZipReleaseUrl(update.FpUrl) ? ArchiveName : ExecutableName;
            Logger.Log($"[提示] 正在下载 FastP2P {update.FpVersion}");
            await new Updata(Net.Getmirror(update.FpUrl), saveName, expectedHash: update.FpSha256).DownloadTask;
        }

        /// <summary>
        /// 解析 fastp2p.exe stdout 输出的 JSON 事件行，并映射为 OPL 现有事件列表。
        /// </summary>
        public static IReadOnlyList<OpenP2pLogEvent> ParseOutputLine(
            string rawLine,
            IReadOnlyList<App> activeApps,
            out string formattedLine,
            out bool isTunnelConnected,
            out string connectMode)
        {
            formattedLine = rawLine;
            isTunnelConnected = false;
            connectMode = null;

            if (string.IsNullOrWhiteSpace(rawLine))
                return Array.Empty<OpenP2pLogEvent>();

            string trimmed = rawLine.Trim();
            if (!trimmed.StartsWith("{", StringComparison.Ordinal) || !trimmed.EndsWith("}", StringComparison.Ordinal))
            {
                var plainEvents = new List<OpenP2pLogEvent>(1);
                if (trimmed.IndexOf("cannot bind", StringComparison.OrdinalIgnoreCase) >= 0)
                    plainEvents.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.PortConflict));
                else if (trimmed.IndexOf("Client failed", StringComparison.OrdinalIgnoreCase) >= 0)
                    plainEvents.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.NodeConnectFailed));
                return plainEvents;
            }

            JObject obj;
            try
            {
                obj = JObject.Parse(trimmed);
            }
            catch
            {
                return Array.Empty<OpenP2pLogEvent>();
            }

            string eventType = obj.Value<string>("event") ?? string.Empty;
            int stateVal = obj.Value<int?>("state") ?? -1;
            string message = obj.Value<string>("message") ?? string.Empty;
            string timeText = obj.Value<string>("time") ?? string.Empty;

            // 心跳事件刷屏，简化展示
            formattedLine = string.IsNullOrEmpty(timeText)
                ? $"[FastP2P][{eventType}] {message}"
                : $"{timeText} [FastP2P][{eventType}] {message}";

            var events = new List<OpenP2pLogEvent>(2);

            if (string.Equals(eventType, "state", StringComparison.OrdinalIgnoreCase))
            {
                // FASTP2P_ONLINE = 2, FASTP2P_RECONNECTING = 3, FASTP2P_STOPPED = 0
                if (stateVal == 2)
                {
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.ServiceOnline));
                }
                else if (stateVal == 3 || stateVal == 0)
                {
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.ServiceOffline));
                }

                if (message.StartsWith("node name:", StringComparison.OrdinalIgnoreCase))
                {
                    string assigned = message.Substring("node name:".Length).Trim();
                    if (!string.IsNullOrEmpty(assigned))
                        events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.LoginSucceeded, nodeId: assigned));
                }
            }
            else if (string.Equals(eventType, "tunnel", StringComparison.OrdinalIgnoreCase))
            {
                bool hasActiveApps = activeApps != null && activeApps.Count > 0;
                if (IsTunnelConnectedMessage(message, hasActiveApps, out string mode))
                {
                    isTunnelConnected = true;
                    connectMode = mode;

                    if (hasActiveApps)
                    {
                        foreach (App app in activeApps)
                        {
                            if (app != null && app.SrcPort > 0)
                            {
                                events.Add(new OpenP2pLogEvent(
                                    OpenP2pLogEventKind.TunnelListeningStarted,
                                    protocol: string.Equals(app.Protocol, "udp", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp",
                                    port: app.SrcPort));
                            }
                        }
                    }
                }
                else if (message.IndexOf("disconnected", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         message.IndexOf("closed", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (activeApps != null)
                    {
                        foreach (App app in activeApps)
                        {
                            if (app != null && app.SrcPort > 0)
                            {
                                events.Add(new OpenP2pLogEvent(
                                    OpenP2pLogEventKind.TunnelListeningEnded,
                                    protocol: string.Equals(app.Protocol, "udp", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp",
                                    port: app.SrcPort));
                            }
                        }
                    }
                }
            }
            else if (string.Equals(eventType, "error", StringComparison.OrdinalIgnoreCase))
            {
                if (message.IndexOf("gateway rejected login", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.LoginError));
                }
                else if (message.IndexOf("DNS resolution failed", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.DnsError));
                }
                else if (message.IndexOf("cannot bind forwarding listener", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.PortConflict));
                }
                else if (message.IndexOf("peer offline", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.PeerOffline));
                }
                else if (message.IndexOf("gateway", StringComparison.OrdinalIgnoreCase) >= 0 ||
                         message.IndexOf("connect", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    events.Add(new OpenP2pLogEvent(OpenP2pLogEventKind.NodeConnectFailed));
                }
            }

            return events;
        }

        private static bool IsTunnelConnectedMessage(string message, bool hasActiveApps, out string mode)
        {
            mode = "direct";
            if (!hasActiveApps || string.IsNullOrWhiteSpace(message))
                return false;

            if (message.IndexOf("forward attached to relay", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("relay session paired", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("relay session already paired", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                mode = "relay";
                return true;
            }

            if (message.IndexOf("forward attached to tunnel", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("TCP tunnel connected", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("QUIC tunnel connected", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("UDP peer listener connected", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("TCP peer listener connected", StringComparison.OrdinalIgnoreCase) >= 0 ||
                message.IndexOf("sidecar connected", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                mode = "direct";
                return true;
            }

            return false;
        }

        public static bool IsHeartbeatLine(string rawLine)
        {
            return !string.IsNullOrEmpty(rawLine) &&
                   rawLine.IndexOf("\"event\":\"heartbeat\"", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string ExtractProgressHint(string rawLine)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
                return null;
            if (rawLine.IndexOf("0-RTT preRelay activated", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rawLine.IndexOf("relay requested from the gateway", StringComparison.OrdinalIgnoreCase) >= 0)
                return "直连打洞受阻，正在尝试中继连接，请稍候…";
            if (rawLine.IndexOf("punch scheduled", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rawLine.IndexOf("UDP punch", StringComparison.OrdinalIgnoreCase) >= 0 ||
                rawLine.IndexOf("TCP punch", StringComparison.OrdinalIgnoreCase) >= 0)
                return "正在尝试 NAT 打洞，复杂网络约需 15–30 秒，请耐心等待";
            if (rawLine.IndexOf("discovering NAT", StringComparison.OrdinalIgnoreCase) >= 0)
                return "正在探测网络与 NAT 类型…";
            return null;
        }

        public static string ExtractFailureHint(string rawLine)
        {
            if (string.IsNullOrWhiteSpace(rawLine))
                return null;
            if (rawLine.IndexOf("gateway rejected login", StringComparison.OrdinalIgnoreCase) >= 0)
                return "gateway_rejected_login";
            if (rawLine.IndexOf("gateway DNS resolution failed", StringComparison.OrdinalIgnoreCase) >= 0)
                return "gateway_dns_failed";
            if (rawLine.IndexOf("no relay node available", StringComparison.OrdinalIgnoreCase) >= 0)
                return "no_relay_available";
            if (rawLine.IndexOf("relay join rejected", StringComparison.OrdinalIgnoreCase) >= 0)
                return "relay_join_rejected";
            if (rawLine.IndexOf("relay busy", StringComparison.OrdinalIgnoreCase) >= 0)
                return "relay_busy";
            if (rawLine.IndexOf("direct attempts exhausted", StringComparison.OrdinalIgnoreCase) >= 0)
                return "direct_exhausted";
            if (rawLine.IndexOf("tunnel establishment timed out", StringComparison.OrdinalIgnoreCase) >= 0)
                return "tunnel_establishment_timeout";
            if (rawLine.IndexOf("peer offline", StringComparison.OrdinalIgnoreCase) >= 0)
                return "peer_offline";
            if (rawLine.IndexOf("cannot bind forwarding listener", StringComparison.OrdinalIgnoreCase) >= 0)
                return "port_bind_failed";
            return null;
        }

        public static string FormatTunnelsSummary(IReadOnlyList<App> apps)
        {
            if (apps == null || apps.Count == 0)
                return "host(no-tunnels)";

            var parts = new List<string>(apps.Count);
            foreach (App app in apps)
            {
                if (app == null)
                    continue;
                parts.Add($"{app.Protocol}:{app.SrcPort}->{app.PeerNode}:{app.DstPort}({app.UnderlayProtocol})");
            }
            return parts.Count > 0 ? string.Join("; ", parts) : "host(no-tunnels)";
        }

        private static readonly string[] ProxyAdapterKeywords =
        {
            "clash", "mihomo", "sing-box", "singbox", "wintun", "v2ray", "nekoray",
            "flclash", "surge", "meta", "uu", "leigod", "biubiu", "tailscale",
            "wireguard", "zerotier", "tap-windows", "openvpn"
        };

        public static bool DetectProxyOrTunAdapters(out string adapterNames)
        {
            adapterNames = string.Empty;
            try
            {
                var found = new List<string>();
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up)
                        continue;

                    string combined = ((nic.Name ?? string.Empty) + " " + (nic.Description ?? string.Empty)).ToLowerInvariant();
                    foreach (string kw in ProxyAdapterKeywords)
                    {
                        if (combined.IndexOf(kw, StringComparison.Ordinal) >= 0)
                        {
                            string label = string.IsNullOrWhiteSpace(nic.Name) ? nic.Description : nic.Name;
                            if (!string.IsNullOrWhiteSpace(label) && !found.Contains(label))
                                found.Add(label);
                            break;
                        }
                    }
                }
                if (found.Count > 0)
                {
                    adapterNames = string.Join(", ", found);
                    return true;
                }
            }
            catch { }
            return false;
        }
    }
}
