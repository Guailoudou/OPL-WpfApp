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
        private const int FastP2pFailWatchdogSeconds = 30;
        private const int MaxFastP2pRawLogLines = 400;

        public static List<UdpClientKeepAlive> udps = new List<UdpClientKeepAlive>();

        private readonly Dictionary<string, TcpClientWithKeepAlive> _tcpKeepAlives =
            new Dictionary<string, TcpClientWithKeepAlive>(StringComparer.OrdinalIgnoreCase);

        private Process process;
        private Task legacyCoreDownload;
        private Task fastP2pCoreDownload;
        private bool _activeCoreIsFastP2p;
        private List<userdata.App> _activeFastP2pApps;
        private string _lastOpenP2pConnectMode;
        private readonly object _fastP2pLogLock = new object();
        private readonly Queue<string> _fastP2pRawLogLines = new Queue<string>();
        private string _fastP2pLastFailureHint;
        private bool _fastP2pFailReportTriggeredForRun;
        private bool _fastP2pConsentDialogOpen;
        private bool _isWindowClosing;
        private CancellationTokenSource _fastP2pFailWatchdogCts;
        private CancellationTokenSource _restartCts;
        private CancellationTokenSource _connectWatchdogCts;
        private bool _nodeFailHintLoggedForCurrentRun;
        private DispatcherTimer _globalErrorTimer;
        private bool _isGlobalErrorPersistent;
        private string _globalErrorPeerId;
        private DateTime OpenDate;
        private long _processGeneration;
        private volatile bool _stoppingProcess;
        private bool fsterto;
        private int fsterton;
        private int _autoRestartAttempts;

        private void Button_Click_open(object sender, RoutedEventArgs e) => Strapp();

        private void Strapp(bool isSys = false)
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
                if (process != null && !process.HasExited)
                {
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
            {
                _autoRestartAttempts = 0;
                fsterton = 0;
            }

            var node = ServersCombo.SelectedItem as OpenP2pNode;
            sjson.getjson();
            string executable = GetOpenP2pExecutable(node);
            if (executable == null)
                return;

            bool isFastP2p = node != null && node.UsesFastP2pCore;
            string processArguments = null;
            List<userdata.App> convertedFastP2pApps = null;

            try
            {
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
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
            {
                Logger.Log("[错误] 无法写入节点配置：" + ex.Message);
                return;
            }

            _activeFastP2pApps = convertedFastP2pApps;
            _lastOpenP2pConnectMode = null;
            ResetFastP2pFailCapture();

            if (!Open(executable, processArguments, isFastP2p))
                return;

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
            ClearGlobalError();
            on = true;
            long currentGen = Interlocked.Read(ref _processGeneration);
            StartConnectTimeoutWatchdog(currentGen);
            if (isFastP2p)
                StartFastP2pFailWatchdog(currentGen);
            Relist();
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
                if (File.Exists(FastP2pSupport.ExecutablePath))
                    return FastP2pSupport.ExecutableName;

                fastP2pCoreDownload = FastP2pSupport.StartDownloadIfNeeded(fastP2pCoreDownload);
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
                        CancelFastP2pFailWatchdog();
                        TelemetryService.Instance.MarkCurrentRunSucceeded(fpMode, isTunnelEvent: true);
                    }
                }
                else
                {
                    Logger.AppendUiLine(e.Data);
                    if (e.Data.IndexOf("buildDirectTunnel ok.", StringComparison.Ordinal) >= 0)
                        _lastOpenP2pConnectMode = "direct";
                    else if (e.Data.IndexOf("buildRelayTunnel", StringComparison.Ordinal) >= 0)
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
            if (intentional && _activeCoreIsFastP2p && !_isWindowClosing &&
                TelemetryService.Instance.TryGetCurrentRunState(out _, out bool runOk, out int runSec) &&
                !runOk && runSec >= TelemetryService.MinValidRunSeconds)
            {
                TriggerFastP2pFailureReport(_fastP2pLastFailureHint ?? "stopped_before_connected");
            }

            if (intentional)
                CancelPendingRestart();

            _stoppingProcess = true;
            Interlocked.Increment(ref _processGeneration);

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
            CancelConnectTimeoutWatchdog();
            CancelFastP2pFailWatchdog();
            TelemetryService.Instance.EndConnectionRun();
            StopAllKeepAlives();
            Multicast.Stop();

            bool wasRunning = on || process != null;
            process = null;
            fsterto = false;
            _activeCoreIsFastP2p = false;
            _activeFastP2pApps = null;
            _lastOpenP2pConnectMode = null;
            ResetFastP2pFailCapture();

            openbutton.Content = "启动";
            fstert.Fill = StatusIdleBrush;
            ServiceStatusText.Text = "服务未启动";
            state.Clear();
            on = false;
            ClearAllPersistentTunnelErrors();
            ClearPersistentGlobalError();
            RefreshTunnelStatuses();

            if (wasRunning)
            {
                Logger.Log("[提示]----------------------------------程序已停止运行----------------------------------");
                _ = Woplog();
            }
        }

        private void HandleUnexpectedProcessExit(int exitCode)
        {
            if (_activeCoreIsFastP2p)
                TriggerFastP2pFailureReport(_fastP2pLastFailureHint ?? ("process_exit_" + exitCode));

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
            ScheduleRestart(delayMs);
        }

        private void ScheduleRestart(int delayMs)
        {
            CancelPendingRestart();
            var cts = new CancellationTokenSource();
            _restartCts = cts;
            _ = RestartAfterDelayAsync(delayMs, cts.Token);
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

                    NotifyBackupNodeHint("连接节点超时，可前往「设置」切换备用节点临时使用",
                        "[提示] 连接当前节点超时，若持续无法连接，可前往「设置 -> 连接节点」切换备用节点临时使用。");
                });
            }
            catch (TaskCanceledException) { }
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

        private async Task RestartAfterDelayAsync(int delayMs, CancellationToken token)
        {
            try
            {
                await Task.Delay(delayMs, token);
                if (token.IsCancellationRequested)
                    return;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested && !on && !eton)
                        Strapp(isSys: true);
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
                        fsterton = 0;
                        _autoRestartAttempts = 0;
                        ClearGlobalError();
                        TelemetryService.Instance.MarkCurrentRunSucceeded("host", isTunnelEvent: false);
                        break;

                    case OpenP2pLogEventKind.ServiceOffline:
                        Logger.Log("[提示] 与节点的连接已中断，请检查网络连接；如长时间无法恢复，可前往「设置 -> 连接节点」切换备用节点临时使用");
                        fstert.Fill = StatusConnectingBrush;
                        ServiceStatusText.Text = "连接已中断";
                        fsterto = false;
                        ShowGlobalError("节点连接已中断，可前往「设置」切换备用节点临时使用");
                        break;

                    case OpenP2pLogEventKind.TunnelListeningStarted:
                        Logger.Log("[提示] 隧道本地端口为 " + ev.StateKey + " 连接成功");
                        state[ev.StateKey] = 2;
                        ClearTunnelErrorByKey(ev.StateKey);
                        ClearPersistentGlobalError();
                        UpdateTunnelStatus(ev.StateKey);
                        TelemetryService.Instance.MarkCurrentRunSucceeded(_lastOpenP2pConnectMode, isTunnelEvent: true);
                        if (string.Equals(ev.Protocol, "tcp", StringComparison.OrdinalIgnoreCase))
                        {
                            StartTcpKeepAlive(ev.StateKey, ev.Port);
                            if (!Multicast.IsMulticastOpen() && tcpnum == 1)
                            {
                                Multicast.SetSrcPort(ev.Port);
                                _ = Multicast.Seed();
                            }
                        }
                        break;

                    case OpenP2pLogEventKind.TunnelListeningEnded:
                        Logger.Log("[错误] 隧道本地端口为 " + ev.StateKey + " 断开连接");
                        state[ev.StateKey] = 1;
                        StopTcpKeepAlive(ev.StateKey);
                        UpdateTunnelStatus(ev.StateKey);
                        if (!ShowTunnelErrorByKey(ev.StateKey, "隧道连接已断开，等待自动重连", DefaultErrorDisplaySeconds))
                            ShowGlobalError($"隧道 {ev.StateKey} 已断开连接");
                        break;

                    case OpenP2pLogEventKind.LoginError:
                        if (_activeCoreIsFastP2p)
                            TriggerFastP2pFailureReport("gateway_rejected_login");
                        Logger.Log("[错误] 连接节点失败！请检查网络连接或防火墙权限，也可前往「设置 -> 连接节点」切换备用节点临时使用");
                        StopOpenP2pProcess(intentional: true);
                        ShowGlobalError("连接节点失败，可前往「设置」切换备用节点临时使用");
                        ShowAlertAsync(
                            "连接 OpenP2P 节点失败，连接已停止。\r\n请检查是否已连接网络，或确认程序拥有网络访问权限且未被安全软件拦截。\r\n也可以前往「设置 -> 连接节点」切换备用节点临时使用。",
                            "节点连接失败",
                            MessageBoxImage.Error);
                        break;

                    case OpenP2pLogEventKind.NodeConnectFailed:
                        if (!fsterto)
                        {
                            NotifyBackupNodeHint(
                                "连接节点失败，可前往「设置」切换备用节点临时使用",
                                "[警告] 连接当前节点失败，正在重试；若持续无法连接，可前往「设置 -> 连接节点」切换备用节点临时使用。");
                        }
                        break;

                    case OpenP2pLogEventKind.PortConflict:
                        HandlePortConflict(ev);
                        break;

                    case OpenP2pLogEventKind.DnsError:
                        if (_activeCoreIsFastP2p)
                            TriggerFastP2pFailureReport("gateway_dns_failed");
                        Logger.Log("[错误] 节点域名 DNS 解析失败！请检查 DNS 或网络连接，也可前往「设置 -> 连接节点」切换备用节点临时使用");
                        ShowGlobalError("DNS 解析失败，可前往「设置」切换备用节点临时使用");
                        break;

                    case OpenP2pLogEventKind.PeerOfflineAutoReconnect:
                        TelemetryService.Instance.MarkCurrentRunPeerOffline();
                        Logger.Log("[错误]" + ev.PeerId + "不在线！请查询对方 UID 是否输入错误，询问对方程序是否处于启动状态，当对方在线时会自动进行连接");
                        if (!ShowTunnelErrorByPeer(ev.PeerId, "对方不在线，等待对方上线后将自动重连", durationSeconds: 0))
                            ShowGlobalError($"对端 {ev.PeerId} 不在线，等待上线后自动重连", durationSeconds: 0, peerId: ev.PeerId);
                        break;

                    case OpenP2pLogEventKind.PeerOffline:
                        TelemetryService.Instance.MarkCurrentRunPeerOffline();
                        Logger.Log("[错误] 你连接的人不在线！请查询对方 UID 是否输入错误，询问对方程序是否处于启动状态，当对方在线时会自动进行连接");
                        if (!ShowSingleEnabledTunnelError("对方不在线，等待对方上线后将自动重连", durationSeconds: 0))
                            ShowGlobalError("连接目标不在线，等待对方上线后自动重连", durationSeconds: 0);
                        break;

                    case OpenP2pLogEventKind.PeerOnline:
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

            if (fsterto)
            {
                Logger.Log($"[错误]: 本地端口 {portLabel} 被占用，请更换相关本地端口");
                StopOpenP2pProcess(intentional: true);
                string msg = $"本地端口 {portLabel} 被占用，请更换本地端口（房主无需启用连接隧道）";
                if (!ev.HasPortInfo || !ShowTunnelErrorByKey(ev.StateKey, msg, DefaultErrorDisplaySeconds))
                    ShowGlobalError(msg);
                ShowAlertAsync(
                    $"本地端口 {portLabel} 被占用，连接已停止，请更换相关本地端口！\r\n注意：仅连接方需要创建并启用隧道，开房方在无隧道启用状态下启动即可。",
                    "端口被占用",
                    MessageBoxImage.Error);
                return;
            }

            fsterton++;
            if (fsterton > 3)
            {
                StopOpenP2pProcess(intentional: true);
                ShowGlobalError("监听端口多次被占用，请排查端口冲突或安全软件");
                ShowAlertAsync(
                    "注意，你的计算机可能中病毒了！！\r\n请再尝试一次，如果一直这样根据之前的反馈统计情况，如果你每次打开都弹出该窗口，你的计算机极有可能中病毒了，有黑客正在监视你的计算机网络数据，请立即尝试使用杀毒软件\r\n请尝试使用杀毒软件进行全盘查杀，或使用 卡巴斯基病毒清除工具、360 系统急救箱或火绒恶性木马专杀工具\r\n等工具进行查杀",
                    "警告",
                    MessageBoxImage.Hand);
                return;
            }

            Logger.Log($"[错误]: 本地端口 {portLabel} 被占用，当前为监听连接端口，正在尝试切换端口并重启");
            StopOpenP2pProcess(intentional: false);
            ShowGlobalError($"监听端口 {portLabel} 被占用，正在切换端口并重启…");

            if (ev.HasPortInfo && sjson?.config?.Network != null && sjson.config.Network.PublicIPPort == ev.Port)
            {
                if (sjson.config.Network.PublicIPPort < 5000)
                    sjson.config.Network.PublicIPPort = 65000;
                else
                    sjson.config.Network.PublicIPPort -= 233;
                sjson.Save();
            }

            ScheduleRestart(300);
        }

        private void AppendFastP2pRawLog(string rawLine)
        {
            if (string.IsNullOrWhiteSpace(rawLine) || FastP2pSupport.IsHeartbeatLine(rawLine))
                return;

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
            CancelFastP2pFailWatchdog();
            lock (_fastP2pLogLock)
            {
                _fastP2pRawLogLines.Clear();
            }
            _fastP2pLastFailureHint = null;
            _fastP2pFailReportTriggeredForRun = false;
        }

        private void StartFastP2pFailWatchdog(long generation)
        {
            CancelFastP2pFailWatchdog();
            var cts = new CancellationTokenSource();
            _fastP2pFailWatchdogCts = cts;
            _ = WatchFastP2pFailAsync(generation, cts.Token);
        }

        private void CancelFastP2pFailWatchdog()
        {
            CancellationTokenSource old = Interlocked.Exchange(ref _fastP2pFailWatchdogCts, null);
            if (old != null)
            {
                try { old.Cancel(); } catch { }
                try { old.Dispose(); } catch { }
            }
        }

        private async Task WatchFastP2pFailAsync(long generation, CancellationToken token)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(FastP2pFailWatchdogSeconds), token);
                if (token.IsCancellationRequested)
                    return;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested ||
                        generation != Interlocked.Read(ref _processGeneration) ||
                        !on || !_activeCoreIsFastP2p)
                        return;

                    TriggerFastP2pFailureReport(_fastP2pLastFailureHint ?? "connect_timeout_30s");
                });
            }
            catch (TaskCanceledException) { }
        }

        private void TriggerFastP2pFailureReport(string reason)
        {
            if (!_activeCoreIsFastP2p || _fastP2pFailReportTriggeredForRun || _isWindowClosing)
                return;

            // 排除对方不在线（未开启程序或 UID 填错），避免误报与误弹窗
            if (string.Equals(reason, "peer_offline", StringComparison.OrdinalIgnoreCase) ||
                TelemetryService.Instance.IsCurrentRunPeerOffline())
                return;

            if (!TelemetryService.Instance.TryGetCurrentRunState(out string runId, out bool succeeded, out int durationSec) || succeeded)
                return;

            bool? consent = set?.settings?.FastP2pFailReportConsent;
            if (consent == false)
                return;

            _fastP2pFailReportTriggeredForRun = true;

            string nodeUid = userData?.UID ?? sjson?.config?.Network?.Node ?? string.Empty;
            string tunnelsSummary = FastP2pSupport.FormatTunnelsSummary(_activeFastP2pApps);
            string rawLogs = SnapshotFastP2pRawLogs();
            string finalReason = string.IsNullOrWhiteSpace(reason) ? "unknown" : reason;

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
