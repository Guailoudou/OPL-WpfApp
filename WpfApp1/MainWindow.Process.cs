using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OPL_WpfApp.Utils;
using userdata;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace OPL_WpfApp
{
    /// <summary>
    /// OpenP2P 进程与日志事件管理
    /// </summary>
    public partial class MainWindow_opl : Window
    {
        private const int MaxAutoRestartAttempts = 3;
        private const int DefaultErrorDisplaySeconds = 10;
        private const int ConnectTimeoutReminderSeconds = 15;
        private const int FastP2pSuggestTimeoutSeconds = 120;
        private const int MaxFastP2pRawLogLines = 400;

        public static List<UdpClientKeepAlive> udps = new List<UdpClientKeepAlive>();

        private readonly Dictionary<string, TcpClientWithKeepAlive> _tcpKeepAlives =
            new Dictionary<string, TcpClientWithKeepAlive>(StringComparer.OrdinalIgnoreCase);

        private Process process;
        private Process _fastP2pCompanionProcess;
        private volatile bool _fastP2pCompanionOnline;
        private readonly object _fastP2pCompanionLock = new object();
        private Task legacyCoreDownload;
        private Task<UpdateInfo> updateCheck;
        private Task fastP2pCoreDownload = Task.CompletedTask;
        private bool _activeCoreIsFastP2p;
        private List<userdata.App> _activeFastP2pApps;
        private string _lastOpenP2pConnectMode;
        private bool _fastP2pRelayObserved;
        private string _lastFastP2pProgressHint;
        private readonly object _fastP2pLogLock = new object();
        private readonly Queue<string> _fastP2pRawLogLines = new Queue<string>();
        private string _fastP2pLastFailureHint;
        private bool _fastP2pConsentDialogOpen;
        private bool _isWindowClosing;
        private CancellationTokenSource _restartCts;
        private CancellationTokenSource _connectWatchdogCts;
        private CancellationTokenSource _fastP2pSuggestCts;
        private bool _fastP2pSuggestShownForCurrentRun;
        private readonly HashSet<string> _openP2pOfflinePeers =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool _openP2pGenericPeerOffline;
        private bool _nodeFailHintLoggedForCurrentRun;
        private DispatcherTimer _globalErrorTimer;
        private bool _isGlobalErrorPersistent;
        private string _globalErrorPeerId;
        private DateTime OpenDate;
        private long _processGeneration;
        private volatile bool _stoppingProcess;
        private bool fsterto;
        private int _autoRestartAttempts;

        private void Button_Click_open(object sender, RoutedEventArgs e) => Strapp();

        private void Strapp(bool isSys = false, int networkId = 0)
        {
            if (eton)
            {
                MessageBox.Show("组网运行情况下无法运行该模块，请先关闭正在运行的程序", "提示");
                return;
            }

            if (!isSys)
            {
                CancelPendingRestart();
                if (!on && OpenDate != default(DateTime) && OpenDate.AddSeconds(1) > DateTime.Now)
                {
                    MessageBox.Show("操作太频繁，请稍后再试 (请至少间隔 1s，防止出现 BUG)", "警告");
                    return;
                }
            }

            OpenDate = DateTime.Now;

            try
            {
                if (on || (process != null && !process.HasExited))
                {
                    if (!isSys && _activeCoreIsFastP2p && process != null && !process.HasExited)
                        ReportManualFastP2pStop();
                    StopOpenP2pProcess(intentional: true);
                    return;
                }
            }
            catch (Exception ex)
            {
                Logger.Log("[警告] 错误信息：" + ex.Message);
                Logger.Log("[警告] 详细错误信息：" + ex.StackTrace);
                MessageBox.Show("启动报错，请查看是否启动成功，如果失败请尝试点击设置->自动添加安全中心白名单 然后重启软件\n" + ex.StackTrace, "错误");
            }

            if (!isSys)
                _autoRestartAttempts = 0;

            var node = ServersCombo.SelectedItem as OpenP2pNode;
            if (!sjson.getjson())
            {
                MessageBox.Show("无法读取当前配置，请检查 bin\\config.json。", "启动失败");
                return;
            }
            string executable = GetOpenP2pExecutable(node);
            if (executable == null)
                return;

            bool isFastP2p = node != null && node.UsesFastP2pCore;
            string processArguments = null;
            List<userdata.App> convertedFastP2pApps = null;
            userdata.App networkPort = null;
            string networkConfig = null;

            try
            {
                if (networkId != 0)
                    networkPort = PrepareVirtualNetwork(networkId, isSys);
                if (!LocalPorts.Check(sjson.config, isFastP2p, networkId == 1 ? networkPort : null,
                    ConfirmPortChanges, out bool changed))
                {
                    Relist();
                    return;
                }

                if (networkId != 0)
                    networkConfig = tunnel.BuildConfig(networkId, networkPort.SrcPort);
                if (isFastP2p)
                {
                    ulong fpToken = FastP2pSupport.ResolveToken();
                    string fpConfigPath = FastP2pSupport.ConvertAndWriteConfig(sjson.config, fpToken, out convertedFastP2pApps);
                    processArguments = FastP2pSupport.BuildRunArguments(fpConfigPath);
                }
                else if (node != null)
                {
                    sjson.SetServer(node);
                }
                if ((changed || networkId != 0) && (isFastP2p || node == null))
                    sjson.Save();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException ||
                                       ex is ArgumentException || ex is System.Net.Sockets.SocketException)
            {
                Relist();
                Logger.Log("[错误] 启动失败：" + ex.Message);
                MessageBox.Show(ex.Message, "启动失败");
                return;
            }

            _activeFastP2pApps = convertedFastP2pApps;
            _lastOpenP2pConnectMode = null;
            _fastP2pRelayObserved = false;
            _lastFastP2pProgressHint = null;
            _tunnelConnectModes.Clear();
            ClearAllTunnelHints();
            ResetFastP2pFailCapture();

            if (!Open(executable, processArguments, isFastP2p))
            {
                Relist();
                return;
            }

            runningNodeUid = sjson.config.Network.Node;
            if (networkId != 0 && !tunnel.OpenTunnel(networkConfig))
            {
                StopOpenP2pProcess(intentional: true);
                Relist();
                return;
            }
            virtualNetworkId = networkId;

            bool hasEnabledTunnels = isFastP2p
                ? (convertedFastP2pApps != null && convertedFastP2pApps.Count > 0)
                : (sjson?.config?.Apps != null && sjson.config.Apps.Exists(a => a != null && a.Enabled != 0));
            string statNodeId = node?.Id ?? sjson?.config?.Network?.ServerHost ?? "custom";
            string statNodeName = node?.Name ?? statNodeId;
            string statCore = isFastP2p ? "fastp2p" : (node?.UsesLegacyCore == true ? "openp2p-legacy" : "openp2p");
            TelemetryService.Instance.BeginConnectionRun(statNodeId, statNodeName, statCore, hasEnabledTunnels);

            lastStartedNodeId = node?.Id;
            openbutton.Content = "关闭";
            Logger.Log(isFastP2p
                ? "-----------------------FastP2P 实验核心已开始运行，请耐心等待隧道连接-----------------"
                : "-----------------------程序已开始运行请耐心等待隧道连接----------------------------", "提示");
            fstert.Fill = StatusConnectingBrush;
            ServiceStatusText.Text = "正在连接";
            fsterto = false;
            _nodeFailHintLoggedForCurrentRun = false;
            _fastP2pSuggestShownForCurrentRun = false;
            _openP2pOfflinePeers.Clear();
            _openP2pGenericPeerOffline = false;
            ClearGlobalError();
            on = true;
            long currentGen = Interlocked.Read(ref _processGeneration);
            StartConnectTimeoutWatchdog(currentGen);
            Relist();
            UpdateFastP2pSuggestWatchdog(currentGen);
            if (!isFastP2p && !hasEnabledTunnels && networkId == 0 && set.settings.DualCoreHostCompat &&
                FastP2pSupport.IsSupportedPlatform && FastP2pSupport.ResolveToken() != 0UL)
            {
                _ = StartFastP2pCompanionAsync(currentGen, runningNodeUid);
            }
            if (networkId != 0) ShowVirtualNetwork(networkId, networkPort.SrcPort, isSys);
        }

        private static bool ConfirmPortChanges(string suggestions)
        {
            return MessageBox.Show("以下本地端口已被占用、重复或不可用，建议改为附近的可用端口。\n\n" +
                suggestions + "\n\n远程目标端口保持不变。点击「确定」保存并启动，点击「取消」保留原配置并停止启动。",
                "本地端口冲突", MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK;
        }

        private string GetOpenP2pExecutable(OpenP2pNode node)
        {
            if (node == null && !string.IsNullOrEmpty(PreferredNodeId))
            {
                MessageBox.Show("无法使用此前选择的节点，请在设置中刷新或重新选择。", "连接节点");
                return null;
            }

            if (node != null && node.UsesFastP2pCore)
            {
                if (!FastP2pSupport.IsSupportedPlatform)
                {
                    MessageBox.Show("FastP2P 实验节点仅支持 64 位 Windows 系统。", "提示");
                    return null;
                }
                if (FastP2pSupport.ResolveToken() == 0UL)
                {
                    MessageBox.Show("FastP2P 实验节点尚未配置统一测试 Token，请等待更新或联系开发者。", "提示");
                    return null;
                }
                if (!fastP2pCoreDownload.IsCompleted)
                {
                    MessageBox.Show("FastP2P 核心正在检查或下载更新，请稍候再试。", "提示");
                    return null;
                }
                if (File.Exists(FastP2pSupport.ExecutablePath))
                    return FastP2pSupport.ExecutableName;

                updateCheck = UpdateService.Default.CheckAsync(set.settings, fastP2pOnly: true);
                _ = PreloadFastP2pCoreAsync();
                MessageBox.Show("缺少 FastP2P 实验核心，已开始自动下载，请等待下载完成后重试。", "提示");
                return null;
            }

            bool useLegacyCore = node?.UsesLegacyCore ?? (sjson.config.LogLevel == 2);
            string executable = useLegacyCore ? OpenP2pNode.LegacyExecutable : OpenP2pNode.CurrentExecutable;
            if (!useLegacyCore && !over)
            {
                MessageBox.Show("OpenP2P 核心正在更新或上次更新失败。请稍候，或重启后重试。", "提示");
                return null;
            }
            if (File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", executable)))
                return executable;

            if (useLegacyCore)
            {
                if (legacyCoreDownload == null || legacyCoreDownload.IsCompleted)
                {
                    const string url = "https://file.gldhn.top/file/openp2p-r3.21.12.windows-386.zip";
                    legacyCoreDownload = new Updata(Net.Getmirror(url), "openp2p21.zip").DownloadTask;
                }
                MessageBox.Show("缺少备用节点所需核心。请等待下载完成后重试。", "提示");
            }
            else
                MessageBox.Show("缺少 OpenP2P 核心文件，请等待更新或从官方压缩包重新解压。", "提示");
            return null;
        }

        private bool Open(string executable, string arguments = null, bool isFastP2p = false)
        {
            long generation = Interlocked.Increment(ref _processGeneration);
            _stoppingProcess = false;
            _activeCoreIsFastP2p = isFastP2p;

            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", executable),
                Arguments = arguments ?? string.Empty,
                RedirectStandardOutput = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            var newProcess = new Process
            {
                StartInfo = startInfo,
                EnableRaisingEvents = true
            };

            newProcess.OutputDataReceived += (sender, e) =>
            {
                if (string.IsNullOrEmpty(e.Data))
                    return;
                if (generation != Interlocked.Read(ref _processGeneration))
                    return;

                IReadOnlyList<OpenP2pLogEvent> events;
                if (isFastP2p)
                {
                    AppendFastP2pRawLog(e.Data);
                    string failHint = FastP2pSupport.ExtractFailureHint(e.Data);
                    if (!string.IsNullOrEmpty(failHint))
                        _fastP2pLastFailureHint = failHint;

                    events = FastP2pSupport.ParseOutputLine(
                        e.Data,
                        _activeFastP2pApps,
                        out string formattedLine,
                        out bool fpConnected,
                        out string fpMode);
                    Logger.AppendUiLine(formattedLine);
                    if (fpConnected)
                    {
                        string resolvedFpMode = null;
                        if (string.Equals(fpMode, "relay", StringComparison.OrdinalIgnoreCase))
                        {
                            _fastP2pRelayObserved = true;
                            resolvedFpMode = "relay";
                            TelemetryService.Instance.MarkCurrentRunSucceeded("relay", isTunnelEvent: true);
                        }
                        else if (!_fastP2pRelayObserved)
                        {
                            resolvedFpMode = fpMode;
                            TelemetryService.Instance.MarkCurrentRunSucceeded(fpMode, isTunnelEvent: true);
                        }

                        if (!string.IsNullOrEmpty(resolvedFpMode) && _activeFastP2pApps != null)
                        {
                            string capturedMode = resolvedFpMode;
                            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                            {
                                if (generation != Interlocked.Read(ref _processGeneration) || !on)
                                    return;
                                foreach (userdata.App app in _activeFastP2pApps)
                                {
                                    if (app != null && app.SrcPort > 0)
                                    {
                                        string key = (string.Equals(app.Protocol, "udp", StringComparison.OrdinalIgnoreCase) ? "udp" : "tcp") + ":" + app.SrcPort;
                                        _tunnelConnectModes[key] = capturedMode;
                                        ClearTunnelHintByKey(key);
                                    }
                                }
                                RefreshTunnelStatuses();
                            }));
                        }
                    }
                    else if (_activeFastP2pApps != null && _activeFastP2pApps.Count > 0)
                    {
                        string progressHint = FastP2pSupport.ExtractProgressHint(e.Data);
                        if (!string.IsNullOrEmpty(progressHint) &&
                            !string.Equals(progressHint, _lastFastP2pProgressHint, StringComparison.Ordinal))
                        {
                            _lastFastP2pProgressHint = progressHint;
                            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                            {
                                if (generation != Interlocked.Read(ref _processGeneration) || !on)
                                    return;
                                ShowConnectingTunnelsHint(progressHint);
                            }));
                        }
                    }
                }
                else
                {
                    Logger.AppendUiLine(e.Data);
                    if (e.Data.IndexOf("buildDirectTunnel ok.", StringComparison.Ordinal) >= 0)
                        _lastOpenP2pConnectMode = "direct";
                    else if (e.Data.IndexOf("buildRelayTunnel ", StringComparison.Ordinal) >= 0 &&
                             e.Data.IndexOf(" use tunnel ", StringComparison.Ordinal) >= 0)
                        _lastOpenP2pConnectMode = "relay";
                    events = OpenP2pLogParser.ParseLine(e.Data);
                }

                if (events.Count == 0)
                    return;

                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (generation != Interlocked.Read(ref _processGeneration))
                        return;
                    HandleOpenP2pEvents(events);
                }));
            };

            newProcess.ErrorDataReceived += (sender, e) =>
            {
                if (string.IsNullOrEmpty(e.Data))
                    return;
                if (generation != Interlocked.Read(ref _processGeneration))
                    return;

                if (isFastP2p)
                    AppendFastP2pRawLog("[stderr] " + e.Data);

                Logger.Log("【错误】: " + e.Data);
                string errText = e.Data.Trim();
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (generation != Interlocked.Read(ref _processGeneration))
                        return;
                    ShowGlobalError("核心错误：" + errText);
                }));
            };

            newProcess.Exited += (sender, e) =>
            {
                if (generation != Interlocked.Read(ref _processGeneration) || _stoppingProcess)
                    return;

                int exitCode = -1;
                try { exitCode = newProcess.ExitCode; } catch { }

                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                {
                    if (generation != Interlocked.Read(ref _processGeneration) || _stoppingProcess)
                        return;
                    HandleUnexpectedProcessExit(exitCode);
                }));
            };

            process = newProcess;

            try
            {
                newProcess.Start();
                if (isFastP2p)
                    FastP2pSupport.AppendLogBanner("FastP2P Run Start");
                newProcess.BeginOutputReadLine();
                newProcess.BeginErrorReadLine();
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log("[错误] 启动失败，看来被安全中心拦截" + ex.ToString());
                MessageBox.Show("启动失败，可能被安全中心拦截了，请尝试添加排除后重新启动\r可以点击本软件设置页面右上角自动添加排除按钮后重试\r内网穿透程序常被黑客用来用来入侵企业内网，故非常容易报毒，请信任程序的安全性\r\r请进行如下操作：Windows 安全中心->病毒和威胁防护->\u201c病毒和威胁防护\u201d设置->管理设置->排除项->添加或删除排除项->添加排除项->文件夹  添加以下路径\r" + Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin") + "\r" + AppDomain.CurrentDomain.BaseDirectory + "\n\n如果还是不行请进行如下尝试\r\nWindows 安全中心->应用和浏览器控制->智能应用控制设置->关闭", "警告");
                try { if (!newProcess.HasExited) newProcess.Kill(); }
                catch (InvalidOperationException) { }
                StopOpenP2pProcess(intentional: true);
                return false;
            }
        }

        private void StopOpenP2pProcess(bool intentional)
        {
            if (intentional)
                CancelPendingRestart();

            _stoppingProcess = true;
            Interlocked.Increment(ref _processGeneration);
            StopFastP2pCompanionProcess();

            Process current = process;
            process = null;
            if (current != null)
            {
                try
                {
                    if (!current.HasExited)
                    {
                        try { current.CancelOutputRead(); } catch { }
                        try { current.CancelErrorRead(); } catch { }
                        current.Kill();
                    }
                }
                catch { }
                finally
                {
                    try { current.Dispose(); } catch { }
                }
            }

            Stop();
        }

        private void Stop()
        {
            StopFastP2pCompanionProcess();
            CancelConnectTimeoutWatchdog();
            CancelFastP2pSuggestWatchdog();
            _fastP2pSuggestShownForCurrentRun = false;
            _openP2pOfflinePeers.Clear();
            _openP2pGenericPeerOffline = false;
            TelemetryService.Instance.EndConnectionRun();
            StopAllKeepAlives();
            _tunnelMcInfo.Clear();
            Multicast.Stop();

            bool wasRunning = on || process != null;
            bool wasFastP2p = _activeCoreIsFastP2p;
            if (tunnel.getruning())
            {
                tunnel.CloseTunnel();
                tunbutton.Content = "创建/开启网络";
                tunjoinbutton.Content = "连接网络";
            }
            virtualNetworkId = 0;
            runningNodeUid = null;
            UID.Text = LocalUid;
            process = null;
            fsterto = false;
            _activeCoreIsFastP2p = false;
            _activeFastP2pApps = null;
            _lastOpenP2pConnectMode = null;
            _fastP2pRelayObserved = false;
            _lastFastP2pProgressHint = null;
            ResetFastP2pFailCapture();

            openbutton.Content = "启动";
            fstert.Fill = StatusIdleBrush;
            ServiceStatusText.Text = "服务未启动";
            state.Clear();
            _tunnelConnectModes.Clear();
            on = false;
            ClearAllPersistentTunnelErrors();
            ClearAllTunnelHints();
            ClearPersistentGlobalError();
            CleanupRoomSessionOnStop();
            RefreshTunnelStatuses();
            UpdateTrayStatus();

            if (wasRunning)
            {
                Logger.Log("[提示]----------------------------------程序已停止运行----------------------------------");
                if (wasFastP2p)
                    FastP2pSupport.AppendLogBanner("FastP2P Run End");
                _ = Woplog();
            }
        }

        private bool HasEnabledOpenP2pTunnels()
        {
            return sjson?.config?.Apps != null &&
                   sjson.config.Apps.Exists(a => a != null && a.Enabled != 0);
        }

        private async Task StartFastP2pCompanionAsync(long generation, string nodeUid)
        {
            if (_isWindowClosing || string.IsNullOrWhiteSpace(nodeUid) ||
                !FastP2pSupport.IsSupportedPlatform || HasEnabledOpenP2pTunnels())
                return;

            ulong token = FastP2pSupport.ResolveToken();
            if (token == 0UL)
                return;

            StopFastP2pCompanionProcess();

            try
            {
                if (!File.Exists(FastP2pSupport.ExecutablePath) || !fastP2pCoreDownload.IsCompleted)
                {
                    if (!File.Exists(FastP2pSupport.ExecutablePath) && fastP2pCoreDownload.IsCompleted)
                    {
                        if (updateCheck == null || updateCheck.IsCompleted)
                            updateCheck = UpdateService.Default.CheckAsync(set.settings, fastP2pOnly: true);
                        await PreloadFastP2pCoreAsync();
                    }
                    else
                    {
                        await fastP2pCoreDownload;
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log("[FastP2P双核兼容] 准备核心失败（不影响 OpenP2P 正常使用）：" + ex.Message);
                return;
            }

            await Dispatcher.InvokeAsync(() =>
            {
                if (_isWindowClosing || !on || _activeCoreIsFastP2p || virtualNetworkId != 0 ||
                    HasEnabledOpenP2pTunnels() ||
                    generation != Interlocked.Read(ref _processGeneration) ||
                    set?.settings?.DualCoreHostCompat != true)
                    return;

                if (!File.Exists(FastP2pSupport.ExecutablePath))
                {
                    Logger.Log("[FastP2P双核兼容] 本地缺少 FastP2P 核心，本次仅运行 OpenP2P");
                    return;
                }

                string configPath;
                try
                {
                    configPath = FastP2pSupport.WriteHostCompanionConfig(nodeUid, token);
                }
                catch (Exception ex)
                {
                    Logger.Log("[FastP2P双核兼容] 生成兼容配置失败（不影响 OpenP2P 正常使用）：" + ex.Message);
                    return;
                }

                var companion = new Process
                {
                    StartInfo = new ProcessStartInfo
                    {
                        FileName = FastP2pSupport.ExecutablePath,
                        Arguments = FastP2pSupport.BuildRunArguments(configPath),
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8,
                        StandardErrorEncoding = Encoding.UTF8,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    },
                    EnableRaisingEvents = true
                };

                companion.OutputDataReceived += (sender, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data) || FastP2pSupport.IsHeartbeatLine(e.Data))
                        return;
                    if (generation != Interlocked.Read(ref _processGeneration))
                        return;

                    FastP2pSupport.AppendLogLine("[companion] " + e.Data);
                    var events = FastP2pSupport.ParseOutputLine(e.Data, null, out string formattedLine, out _, out _);
                    foreach (OpenP2pLogEvent ev in events)
                    {
                        if (ev.Kind == OpenP2pLogEventKind.ServiceOnline && !_fastP2pCompanionOnline)
                        {
                            _fastP2pCompanionOnline = true;
                            Logger.Log("[FastP2P双核兼容] 已就绪，切换至 FastP2P 的好友可直接连入本机（其他 OpenP2P 队友不受影响）");
                            UpdateTrayStatus();
                        }
                        else if (ev.Kind == OpenP2pLogEventKind.ServiceOffline && _fastP2pCompanionOnline)
                        {
                            _fastP2pCompanionOnline = false;
                            UpdateTrayStatus();
                        }
                    }
                };

                companion.ErrorDataReceived += (sender, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data) || generation != Interlocked.Read(ref _processGeneration))
                        return;
                    FastP2pSupport.AppendLogLine("[companion][stderr] " + e.Data);
                    Logger.Log("[FastP2P双核兼容] " + e.Data.Trim());
                };

                companion.Exited += (sender, e) =>
                {
                    bool wasCurrent;
                    lock (_fastP2pCompanionLock)
                    {
                        wasCurrent = ReferenceEquals(_fastP2pCompanionProcess, companion);
                        if (wasCurrent)
                            _fastP2pCompanionProcess = null;
                    }
                    _fastP2pCompanionOnline = false;
                    try { companion.Dispose(); } catch { }

                    if (wasCurrent && !_stoppingProcess && !_isWindowClosing &&
                        generation == Interlocked.Read(ref _processGeneration))
                    {
                        Logger.Log("[FastP2P双核兼容] 兼容监听进程已退出（不影响 OpenP2P 正常连接）");
                        UpdateTrayStatus();
                    }
                };

                lock (_fastP2pCompanionLock)
                {
                    if (_isWindowClosing || !on || _activeCoreIsFastP2p ||
                        generation != Interlocked.Read(ref _processGeneration))
                    {
                        try { companion.Dispose(); } catch { }
                        return;
                    }
                    _fastP2pCompanionProcess = companion;
                }

                try
                {
                    companion.Start();
                    FastP2pSupport.AppendLogBanner("FastP2P Dual-Core Companion Start");
                    companion.BeginOutputReadLine();
                    companion.BeginErrorReadLine();
                    Logger.Log("[FastP2P双核兼容] 已随 OpenP2P 后台启动房主兼容监听");
                }
                catch (Exception ex)
                {
                    lock (_fastP2pCompanionLock)
                    {
                        if (ReferenceEquals(_fastP2pCompanionProcess, companion))
                            _fastP2pCompanionProcess = null;
                    }
                    _fastP2pCompanionOnline = false;
                    try { companion.Dispose(); } catch { }
                    Logger.Log("[FastP2P双核兼容] 启动失败（不影响 OpenP2P 正常连接）：" + ex.Message);
                }
            });
        }

        private void StopFastP2pCompanionProcess()
        {
            Process companion;
            lock (_fastP2pCompanionLock)
            {
                companion = _fastP2pCompanionProcess;
                _fastP2pCompanionProcess = null;
            }
            _fastP2pCompanionOnline = false;

            if (companion == null)
                return;

            FastP2pSupport.AppendLogBanner("FastP2P Dual-Core Companion End");
            try
            {
                if (!companion.HasExited)
                {
                    try { companion.CancelOutputRead(); } catch { }
                    try { companion.CancelErrorRead(); } catch { }
                    companion.Kill();
                }
            }
            catch { }
            finally
            {
                try { companion.Dispose(); } catch { }
            }
        }

        private void HandleUnexpectedProcessExit(int exitCode)
        {
            int networkId = virtualNetworkId;
            StopOpenP2pProcess(intentional: false);
            Logger.Log($"主程序 openp2p 意外退出（退出码 {exitCode}），请查看日志或网络状态", "错误");

            if (_autoRestartAttempts >= MaxAutoRestartAttempts)
            {
                Logger.Log($"[错误] 已连续自动重启 {MaxAutoRestartAttempts} 次仍失败，已停止自动重试，请手动排查后重试");
                ShowGlobalError($"OpenP2P 连续重启 {MaxAutoRestartAttempts} 次失败，请检查日志");
                ShowAlertAsync(
                    $"OpenP2P 核心异常退出（退出码 {exitCode}），已连续自动重启 {MaxAutoRestartAttempts} 次均失败，连接已停止。\r\n请查看运行日志排查原因，或尝试在设置中添加 Windows 安全中心排除项后重试。",
                    "服务异常停止",
                    MessageBoxImage.Error);
                return;
            }

            int delayMs = 2000 * (1 << _autoRestartAttempts);
            _autoRestartAttempts++;
            Logger.Log($"将在 {delayMs / 1000}s 后自动重新启动（第 {_autoRestartAttempts}/{MaxAutoRestartAttempts} 次）...");
            ShowGlobalError($"OpenP2P 异常退出（退出码 {exitCode}），{delayMs / 1000}s 后自动重启");
            ScheduleRestart(delayMs, networkId);
        }

        private void ScheduleRestart(int delayMs, int networkId)
        {
            CancelPendingRestart();
            var cts = new CancellationTokenSource();
            _restartCts = cts;
            _ = RestartAfterDelayAsync(delayMs, networkId, cts.Token);
        }

        private void CancelPendingRestart()
        {
            CancellationTokenSource old = Interlocked.Exchange(ref _restartCts, null);
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                try { old.Dispose(); } catch { }
            }
        }

        private void StartConnectTimeoutWatchdog(long generation)
        {
            CancelConnectTimeoutWatchdog();
            var cts = new CancellationTokenSource();
            _connectWatchdogCts = cts;
            _ = WatchNodeConnectTimeoutAsync(generation, cts.Token);
        }

        private void CancelConnectTimeoutWatchdog()
        {
            CancellationTokenSource old = Interlocked.Exchange(ref _connectWatchdogCts, null);
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                try { old.Dispose(); } catch { }
            }
        }

        private async Task WatchNodeConnectTimeoutAsync(long generation, CancellationToken token)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(ConnectTimeoutReminderSeconds), token);
                if (token.IsCancellationRequested)
                    return;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested ||
                        generation != Interlocked.Read(ref _processGeneration) ||
                        !on || fsterto)
                        return;

                    string switchHint = GetSwitchNodeShortHint();
                    NotifyBackupNodeHint($"连接节点超时，{switchHint}",
                        $"[提示] 连接当前节点超时，若持续无法连接，{switchHint}。");
                });
            }
            catch (TaskCanceledException) { }
        }

        private string GetSwitchNodeShortHint()
        {
            return !_activeCoreIsFastP2p && FastP2pSupport.IsSupportedPlatform
                ? "可前往「设置 -> 连接节点」优先切换 FastP2P 节点（或备用节点）"
                : "可前往「设置 -> 连接节点」切换备用节点临时使用";
        }

        private void NotifyBackupNodeHint(string bannerMessage, string logMessage)
        {
            if (!_nodeFailHintLoggedForCurrentRun)
            {
                _nodeFailHintLoggedForCurrentRun = true;
                Logger.Log(logMessage);
            }
            ShowGlobalError(bannerMessage, durationSeconds: 0);
        }

        private bool IsOpenP2pStuckInConnectingState()
        {
            if (!on || _activeCoreIsFastP2p || _isWindowClosing || !FastP2pSupport.IsSupportedPlatform)
                return false;

            if (!fsterto)
                return true;

            if (sjson?.config?.Apps == null)
                return false;

            bool hasEnabledTunnel = false;
            bool hasConnectingNonOfflineTunnel = false;
            foreach (userdata.App app in sjson.config.Apps)
            {
                if (app == null || app.Enabled == 0)
                    continue;

                hasEnabledTunnel = true;
                string stateKey = (app.Protocol ?? "tcp").ToLowerInvariant() + ":" + app.SrcPort;
                if (state.TryGetValue(stateKey, out int appState) && appState == 2)
                    return false;

                string peerUid = (app.PeerNode ?? string.Empty).Trim();
                bool isKnownPeerOffline = _openP2pGenericPeerOffline ||
                    (!string.IsNullOrEmpty(peerUid) && _openP2pOfflinePeers.Contains(peerUid));
                if (!isKnownPeerOffline)
                    hasConnectingNonOfflineTunnel = true;
            }

            return hasEnabledTunnel && hasConnectingNonOfflineTunnel;
        }

        private void UpdateFastP2pSuggestWatchdog(long generation)
        {
            if (_fastP2pSuggestShownForCurrentRun || !IsOpenP2pStuckInConnectingState())
            {
                CancelFastP2pSuggestWatchdog();
                return;
            }

            if (_fastP2pSuggestCts != null)
                return;

            var cts = new CancellationTokenSource();
            _fastP2pSuggestCts = cts;
            _ = WatchOpenP2pConnectingForFastP2pSuggestAsync(generation, cts.Token);
        }

        private void CancelFastP2pSuggestWatchdog()
        {
            CancellationTokenSource old = Interlocked.Exchange(ref _fastP2pSuggestCts, null);
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                try { old.Dispose(); } catch { }
            }
        }

        private async Task WatchOpenP2pConnectingForFastP2pSuggestAsync(long generation, CancellationToken token)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(FastP2pSuggestTimeoutSeconds), token);
                if (token.IsCancellationRequested)
                    return;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested ||
                        generation != Interlocked.Read(ref _processGeneration) ||
                        _fastP2pSuggestShownForCurrentRun ||
                        !IsOpenP2pStuckInConnectingState())
                        return;

                    _fastP2pSuggestShownForCurrentRun = true;
                    CancelFastP2pSuggestWatchdog();
                    Logger.Log("[提示] OpenP2P 核心已持续处于连接中超过 2 分钟，建议前往「设置 -> 连接节点」切换为 FastP2P 实验节点体验更优秀的 P2P 连接算法测试。");

                    var fastP2pNode = FindNodeById(FastP2pSupport.NodeId);
                    if (fastP2pNode != null)
                    {
                        var dialog = new MessageBox
                        {
                            Owner = this,
                            Title = "连接耗时较长 - 建议尝试 FastP2P",
                            Caption = "连接耗时较长 - 建议尝试 FastP2P",
                            MessageBoxButtons = MessageBoxButton.YesNo,
                            YesButtonText = "立即切换并重启",
                            NoButtonText = "暂不切换",
                            WindowStartupLocation = WindowStartupLocation.CenterOwner,
                            Content =
                                "检测到当前使用 OpenP2P 核心已持续处于连接中超过 2 分钟。\r\n\r\n" +
                                "是否立即停止当前连接，将节点切换为「FastP2P 实验节点 (测试)」并重新启动？（也可稍后在「设置 -> 连接节点」手动修改）\r\n\r\n" +
                                "说明：FastP2P 为更优秀的 P2P 连接算法测试，在复杂网络环境下具备更高的直连成功率。\r\n" +
                                "• 若房主使用新版 OPL（默认开启「双核兼容模式」），你直接切换为 FastP2P 即可连入，其他队友无需换节点或断线。\r\n" +
                                "• 若房主为旧版或关闭了双核兼容模式，则所有参与联机的成员必须切换到同一个 FastP2P 节点才能互通。"
                        };
                        if (dialog.ShowDialog() == MessageBoxResult.Yes)
                            _ = SwitchToNodeAndRestartAsync(fastP2pNode, restartAfterSwitch: true);
                    }
                    else
                    {
                        MessageBox.Show(
                            "检测到当前使用 OpenP2P 核心已持续处于连接中超过 2 分钟。\r\n\r\n" +
                            "你可以先关闭当前连接，然后前往「设置 -> 连接节点」将节点修改为「FastP2P 实验节点 (测试)」后再重新启动。\r\n\r\n" +
                            "说明：FastP2P 为更优秀的 P2P 连接算法测试，在复杂网络环境下具备更高的直连成功率。\r\n" +
                            "• 若房主开启了「双核兼容模式」，你单方切换即可连入；否则所有参与联机的成员必须使用同一个节点才能互通。",
                            "连接耗时较长 - 建议尝试 FastP2P",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                    }
                });
            }
            catch (TaskCanceledException) { }
        }

        private async Task RestartAfterDelayAsync(int delayMs, int networkId, CancellationToken token)
        {
            try
            {
                await Task.Delay(delayMs, token);
                if (token.IsCancellationRequested)
                    return;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested && !on && !eton)
                        Strapp(isSys: true, networkId: networkId);
                });
            }
            catch (TaskCanceledException) { }
        }

        private void StartTcpKeepAlive(string stateKey, int port)
        {
            StopTcpKeepAlive(stateKey);
            _tcpKeepAlives[stateKey] = new TcpClientWithKeepAlive("127.0.0.1", port);
        }

        private void StopTcpKeepAlive(string stateKey)
        {
            if (string.IsNullOrEmpty(stateKey))
                return;

            if (_tcpKeepAlives.TryGetValue(stateKey, out TcpClientWithKeepAlive existing))
            {
                _tcpKeepAlives.Remove(stateKey);
                existing.Dispose();
            }
        }

        private void StopAllKeepAlives()
        {
            foreach (TcpClientWithKeepAlive keepAlive in _tcpKeepAlives.Values)
            {
                try { keepAlive.Dispose(); } catch { }
            }
            _tcpKeepAlives.Clear();

            if (udps != null)
            {
                foreach (UdpClientKeepAlive udp in udps)
                {
                    try { udp.Dispose(); } catch { }
                }
                udps.Clear();
            }
        }

        private void ShowGlobalError(string message, int durationSeconds = DefaultErrorDisplaySeconds, string peerId = null)
        {
            if (string.IsNullOrWhiteSpace(message) || GlobalErrorBanner == null || GlobalErrorText == null)
                return;

            GlobalErrorText.Text = message;
            GlobalErrorBanner.ToolTip = message;
            GlobalErrorBanner.Visibility = Visibility.Visible;
            _isGlobalErrorPersistent = durationSeconds <= 0;
            _globalErrorPeerId = peerId;

            if (_isGlobalErrorPersistent)
            {
                if (_globalErrorTimer != null)
                    _globalErrorTimer.Stop();
                return;
            }

            if (_globalErrorTimer == null)
            {
                _globalErrorTimer = new DispatcherTimer();
                _globalErrorTimer.Tick += (s, e) => ClearGlobalError();
            }

            _globalErrorTimer.Stop();
            _globalErrorTimer.Interval = TimeSpan.FromSeconds(durationSeconds);
            _globalErrorTimer.Start();
        }

        private void ClearGlobalError()
        {
            if (_globalErrorTimer != null)
                _globalErrorTimer.Stop();
            _isGlobalErrorPersistent = false;
            _globalErrorPeerId = null;
            if (GlobalErrorBanner != null)
            {
                GlobalErrorBanner.Visibility = Visibility.Collapsed;
                GlobalErrorBanner.ToolTip = null;
            }
            if (GlobalErrorText != null)
                GlobalErrorText.Text = string.Empty;
        }

        private void ClearPersistentGlobalError(string peerId = null)
        {
            if (!_isGlobalErrorPersistent)
                return;

            if (string.IsNullOrEmpty(peerId) ||
                string.IsNullOrEmpty(_globalErrorPeerId) ||
                string.Equals(_globalErrorPeerId, peerId, StringComparison.OrdinalIgnoreCase))
            {
                ClearGlobalError();
            }
        }

        private void ShowAlertAsync(string message, string title, MessageBoxImage icon = MessageBoxImage.None)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (icon == MessageBoxImage.None)
                    MessageBox.Show(message, title);
                else
                    MessageBox.Show(message, title, MessageBoxButton.OK, icon);
            }));
        }

        private async Task Woplog()
        {
            string absolutePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "log", "openp2p.log");
            Directory.CreateDirectory(Path.GetDirectoryName(absolutePath));
            DateTime date = DateTime.Now;
            await Task.Delay(500);
            Logger.AppendTextToFile(absolutePath, Environment.NewLine + "[" + date.ToString("yyyy-MM-dd HH:mm:ss.fff") + "]" + "----- OPENP2P Launcher by Guailoudou -----" + Environment.NewLine);
        }

        public void Checkopen(string m)
        {
            IReadOnlyList<OpenP2pLogEvent> events = OpenP2pLogParser.ParseLine(m);
            if (events.Count > 0)
                HandleOpenP2pEvents(events);
        }

        private void HandleOpenP2pEvents(IReadOnlyList<OpenP2pLogEvent> events)
        {
            foreach (OpenP2pLogEvent ev in events)
            {
                switch (ev.Kind)
                {
                    case OpenP2pLogEventKind.ServiceOnline:
                        CancelConnectTimeoutWatchdog();
                        _nodeFailHintLoggedForCurrentRun = false;
                        Logger.Log("[提示] 程序启动完毕，请耐心等待隧道连接");
                        fstert.Fill = StatusConnectedBrush;
                        ServiceStatusText.Text = "服务已连接";
                        fsterto = true;
                        _autoRestartAttempts = 0;
                        ClearGlobalError();
                        TelemetryService.Instance.MarkCurrentRunSucceeded("host", isTunnelEvent: false);
                        UpdateFastP2pSuggestWatchdog(Interlocked.Read(ref _processGeneration));
                        UpdateTrayStatus();
                        break;

                    case OpenP2pLogEventKind.ServiceOffline:
                        string offlineHint = GetSwitchNodeShortHint();
                        Logger.Log($"[提示] 与节点的连接已中断，请检查网络连接；如长时间无法恢复，{offlineHint}");
                        fstert.Fill = StatusConnectingBrush;
                        ServiceStatusText.Text = "连接已中断";
                        fsterto = false;
                        ShowGlobalError($"节点连接已中断，{offlineHint}");
                        UpdateFastP2pSuggestWatchdog(Interlocked.Read(ref _processGeneration));
                        UpdateTrayStatus();
                        break;

                    case OpenP2pLogEventKind.TunnelListeningStarted:
                        Logger.Log("[提示] 隧道本地端口为 " + ev.StateKey + " 连接成功");
                        state[ev.StateKey] = 2;
                        if (!_activeCoreIsFastP2p && !string.IsNullOrEmpty(_lastOpenP2pConnectMode))
                            _tunnelConnectModes[ev.StateKey] = _lastOpenP2pConnectMode;
                        ClearTunnelErrorByKey(ev.StateKey);
                        ClearTunnelHintByKey(ev.StateKey);
                        ClearPersistentGlobalError();
                        UpdateTunnelStatus(ev.StateKey);
                        UpdateFastP2pSuggestWatchdog(Interlocked.Read(ref _processGeneration));
                        UpdateTrayStatus();
                        if (!_activeCoreIsFastP2p)
                            TelemetryService.Instance.MarkCurrentRunSucceeded(_lastOpenP2pConnectMode, isTunnelEvent: true);
                        if (string.Equals(ev.Protocol, "tcp", StringComparison.OrdinalIgnoreCase))
                        {
                            StartTcpKeepAlive(ev.StateKey, ev.Port);
                            userdata.App matchedApp = sjson?.config?.Apps?.Find(a =>
                                a != null && a.Enabled != 0 &&
                                string.Equals(a.Protocol, "tcp", StringComparison.OrdinalIgnoreCase) &&
                                a.SrcPort == ev.Port);
                            _ = Multicast.RegisterTcpTunnelAsync(
                                ev.Port,
                                matchedApp?.AppName,
                                matchedApp?.DstPort ?? 0);
                        }
                        break;

                    case OpenP2pLogEventKind.TunnelListeningEnded:
                        Logger.Log("[错误] 隧道本地端口为 " + ev.StateKey + " 断开连接");
                        state[ev.StateKey] = 1;
                        _tunnelConnectModes.Remove(ev.StateKey);
                        _tunnelMcInfo.Remove(ev.StateKey);
                        StopTcpKeepAlive(ev.StateKey);
                        if (string.Equals(ev.Protocol, "tcp", StringComparison.OrdinalIgnoreCase))
                            Multicast.UnregisterPort(ev.Port);
                        UpdateTunnelStatus(ev.StateKey);
                        UpdateFastP2pSuggestWatchdog(Interlocked.Read(ref _processGeneration));
                        UpdateTrayStatus();
                        if (!ShowTunnelErrorByKey(ev.StateKey, "隧道连接已断开，等待自动重连", DefaultErrorDisplaySeconds))
                            ShowGlobalError($"隧道 {ev.StateKey} 已断开连接");
                        break;

                    case OpenP2pLogEventKind.LoginError:
                        string loginHint = GetSwitchNodeShortHint();
                        Logger.Log($"[错误] 连接节点失败！请检查网络连接或防火墙权限，也可{loginHint}");
                        StopOpenP2pProcess(intentional: true);
                        ShowGlobalError($"连接节点失败，{loginHint}");
                        var fallbackNode = FindPreferredFallbackNode();
                        if (fallbackNode != null && !_isWindowClosing)
                        {
                            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                            {
                                if (_isWindowClosing || on)
                                    return;
                                bool isFpFallback = fallbackNode.UsesFastP2pCore;
                                string content = isFpFallback
                                    ? "连接当前节点失败，连接已停止。\r\n" +
                                      "请检查是否已连接网络，或确认程序拥有网络访问权限且未被安全软件拦截。\r\n\r\n" +
                                      $"是否立即切换为「{fallbackNode.Name}」并重新启动？（推荐，直连成功率更高）\r\n" +
                                      "• 若房主使用新版 OPL 且开启「双核兼容」，你单方切换即可直接连入；否则所有参与联机的成员必须使用同一个节点。"
                                    : "连接当前节点失败，连接已停止。\r\n" +
                                      "请检查是否已连接网络，或确认程序拥有网络访问权限且未被安全软件拦截。\r\n\r\n" +
                                      $"是否立即切换为备用节点「{fallbackNode.Name}」并重新启动？\r\n" +
                                      "注意：切换至备用节点后，所有参与联机的成员必须使用同一个节点才能正常互通。";
                                var dialog = new MessageBox
                                {
                                    Owner = this,
                                    Title = "节点连接失败",
                                    Caption = "节点连接失败",
                                    MessageBoxButtons = MessageBoxButton.YesNo,
                                    YesButtonText = isFpFallback ? "切换至 FastP2P" : "切换备用节点",
                                    NoButtonText = "取消",
                                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                                    Content = content
                                };
                                if (dialog.ShowDialog() == MessageBoxResult.Yes)
                                    _ = SwitchToNodeAndRestartAsync(fallbackNode, restartAfterSwitch: true);
                            }));
                        }
                        else
                        {
                            ShowAlertAsync(
                                $"连接节点失败，连接已停止。\r\n请检查是否已连接网络，或确认程序拥有网络访问权限且未被安全软件拦截。\r\n也可以{loginHint}。",
                                "节点连接失败",
                                MessageBoxImage.Error);
                        }
                        break;

                    case OpenP2pLogEventKind.NodeConnectFailed:
                        if (!fsterto)
                        {
                            string failHint = GetSwitchNodeShortHint();
                            NotifyBackupNodeHint(
                                $"连接节点失败，{failHint}",
                                $"[警告] 连接当前节点失败，正在重试；若持续无法连接，{failHint}。");
                        }
                        break;

                    case OpenP2pLogEventKind.PortConflict:
                        HandlePortConflict(ev);
                        break;

                    case OpenP2pLogEventKind.DnsError:
                        string dnsHint = GetSwitchNodeShortHint();
                        Logger.Log($"[错误] 节点域名 DNS 解析失败！请检查 DNS 或网络连接，也可{dnsHint}");
                        ShowGlobalError($"DNS 解析失败，{dnsHint}");
                        break;

                    case OpenP2pLogEventKind.PeerOfflineAutoReconnect:
                        TelemetryService.Instance.MarkCurrentRunPeerOffline();
                        if (!string.IsNullOrWhiteSpace(ev.PeerId))
                            _openP2pOfflinePeers.Add(ev.PeerId.Trim());
                        UpdateFastP2pSuggestWatchdog(Interlocked.Read(ref _processGeneration));
                        Logger.Log("[错误]" + ev.PeerId + "不在线！请查询对方 UID 是否输入错误，询问对方程序是否处于启动状态，当对方在线时会自动进行连接");
                        if (!ShowTunnelErrorByPeer(ev.PeerId, "对方不在线，等待对方上线后将自动重连", durationSeconds: 0))
                            ShowGlobalError($"对端 {ev.PeerId} 不在线，等待上线后自动重连", durationSeconds: 0, peerId: ev.PeerId);
                        break;

                    case OpenP2pLogEventKind.PeerOffline:
                        TelemetryService.Instance.MarkCurrentRunPeerOffline();
                        _openP2pGenericPeerOffline = true;
                        UpdateFastP2pSuggestWatchdog(Interlocked.Read(ref _processGeneration));
                        Logger.Log("[错误] 你连接的人不在线！请查询对方 UID 是否输入错误，询问对方程序是否处于启动状态，当对方在线时会自动进行连接");
                        if (!ShowSingleEnabledTunnelError("对方不在线，等待对方上线后将自动重连", durationSeconds: 0))
                            ShowGlobalError("连接目标不在线，等待对方上线后自动重连", durationSeconds: 0);
                        break;

                    case OpenP2pLogEventKind.PeerOnline:
                        if (!string.IsNullOrWhiteSpace(ev.PeerId))
                            _openP2pOfflinePeers.Remove(ev.PeerId.Trim());
                        _openP2pGenericPeerOffline = false;
                        UpdateFastP2pSuggestWatchdog(Interlocked.Read(ref _processGeneration));
                        Logger.Log("[提示] 对端 " + ev.PeerId + " 已上线，正在建立连接");
                        ClearTunnelErrorByPeer(ev.PeerId);
                        ClearPersistentGlobalError(ev.PeerId);
                        break;

                    case OpenP2pLogEventKind.NatDetected:
                        if (ev.NatType == "2")
                            Logger.Log("[提示] 你的 NAT 类型为对称形 Symmetric NAT，连接可能受阻，或连接时间较长");
                        if (!string.IsNullOrEmpty(ev.PublicIp))
                            _ = net.Getisp(ev.PublicIp);
                        break;

                    case OpenP2pLogEventKind.LoginSucceeded:
                        Logger.Log("[提示] 你的实际 UID 为 " + ev.NodeId);
                        break;
                }
            }
        }

        private void HandlePortConflict(OpenP2pLogEvent ev)
        {
            string portLabel = ev.HasPortInfo ? ev.StateKey : "未知端口";

            // 检查通过后仍可能被其他进程抢占，不能静默改写用户端口。
            StopOpenP2pProcess(intentional: true);
            string message = $"本地端口 {portLabel} 监听失败。再次启动时将重新检查并建议可用端口。";
            Logger.Log("[错误] " + message);
            if (!ev.HasPortInfo || !ShowTunnelErrorByKey(ev.StateKey, message, DefaultErrorDisplaySeconds))
                ShowGlobalError(message);
            ShowAlertAsync(message, "本地端口冲突", MessageBoxImage.Warning);
        }

        private void AppendFastP2pRawLog(string rawLine)
        {
            if (string.IsNullOrWhiteSpace(rawLine) || FastP2pSupport.IsHeartbeatLine(rawLine))
                return;

            FastP2pSupport.AppendLogLine(rawLine);

            lock (_fastP2pLogLock)
            {
                if (_fastP2pRawLogLines.Count >= MaxFastP2pRawLogLines)
                    _fastP2pRawLogLines.Dequeue();
                _fastP2pRawLogLines.Enqueue(rawLine);
            }
        }

        private string SnapshotFastP2pRawLogs()
        {
            lock (_fastP2pLogLock)
            {
                return _fastP2pRawLogLines.Count == 0
                    ? string.Empty
                    : string.Join("\n", _fastP2pRawLogLines);
            }
        }

        private void ResetFastP2pFailCapture()
        {
            lock (_fastP2pLogLock)
            {
                _fastP2pRawLogLines.Clear();
            }
            _fastP2pLastFailureHint = null;
        }

        private void ReportManualFastP2pStop()
        {
            if (_isWindowClosing || _fastP2pLastFailureHint == "peer_offline" ||
                !TelemetryService.Instance.TryReportFastP2pStop(out string runId, out int durationSec))
                return;

            bool? consent = set?.settings?.FastP2pFailReportConsent;
            if (consent == false)
                return;

            string nodeUid = LocalUid ?? string.Empty;
            string tunnelsSummary = FastP2pSupport.FormatTunnelsSummary(_activeFastP2pApps);
            string rawLogs = SnapshotFastP2pRawLogs();
            string finalReason = _fastP2pLastFailureHint ?? "stopped_before_connected";

            if (consent == true)
            {
                TelemetryService.Instance.ReportFastP2pFailure(runId, nodeUid, finalReason, durationSec, tunnelsSummary, rawLogs);
                Logger.Log("[提示] 已将本次 FastP2P 连接失败日志上报用于连接优化。");
                return;
            }

            // 首次上报前必须先弹窗征求用户同意
            Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
            {
                if (_isWindowClosing || _fastP2pConsentDialogOpen)
                    return;

                bool? latestConsent = set?.settings?.FastP2pFailReportConsent;
                if (latestConsent == true)
                {
                    TelemetryService.Instance.ReportFastP2pFailure(runId, nodeUid, finalReason, durationSec, tunnelsSummary, rawLogs);
                    return;
                }
                if (latestConsent == false)
                    return;

                _fastP2pConsentDialogOpen = true;
                try
                {
                    const string prompt =
                        "检测到 FastP2P 实验节点本次连接失败。\r\n\r\n" +
                        "是否同意将本次 FastP2P 的完整原始运行日志（包含网络探测、IP/端口与打洞过程信息，未做脱敏处理）及基础网络环境上报给开发者？\r\n\r\n" +
                        "• 数据用途：仅用于定位 FastP2P 与 OPL 的 NAT 穿透及连接失败原因，帮助持续优化联机成功率。\r\n" +
                        "• 保留说明：相关数据仅用于本次问题分析，使用完毕后将立即删除，不会保留或作他用。\r\n\r\n" +
                        "点击「是」将上报本次及后续 FastP2P 失败日志；点击「否」则本次及后续均不上报且不再重复询问。";

                    MessageBoxResult res = MessageBox.Show(
                        prompt,
                        "FastP2P 连接失败日志上报确认",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    bool agreed = res == MessageBoxResult.Yes;
                    if (set?.settings != null)
                    {
                        set.settings.FastP2pFailReportConsent = agreed;
                        try { set.Write(); } catch { }
                    }

                    if (agreed)
                    {
                        TelemetryService.Instance.ReportFastP2pFailure(runId, nodeUid, finalReason, durationSec, tunnelsSummary, rawLogs);
                        Logger.Log("[提示] 感谢支持！已上报本次 FastP2P 连接失败日志用于优化分析。");
                    }
                    else
                    {
                        Logger.Log("[提示] 已记录您的选择，不会上报 FastP2P 连接失败日志。");
                    }
                }
                finally
                {
                    _fastP2pConsentDialogOpen = false;
                }
            }));
        }
    }
}
