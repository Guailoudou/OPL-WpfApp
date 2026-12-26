using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Newtonsoft.Json;
using OPL_WpfApp.Utils;
using userdata;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace OPL_WpfApp
{
    /// <summary>
    /// Minecraft 房间模式逻辑（仅凭 6 位房间号加入，自动对齐节点并配置临时隧道）
    /// </summary>
    public partial class MainWindow_opl : Window
    {
        private readonly ObservableCollection<RoomDraftPortItem> _roomDraftPorts = new ObservableCollection<RoomDraftPortItem>();
        private bool _roomSessionActive;
        private bool _roomIsHost;
        private string _activeRoomCode;
        private string _activeRoomHostToken;
        private string _activeRoomName;
        private string _activeRoomTag;
        private string _activeRoomDescription;
        private string _activeRoomNodeName;
        private List<RoomPortDto> _activeRoomPorts = new List<RoomPortDto>();
        private List<userdata.App> _roomSavedUserApps;
        private OpenP2pNode _roomSavedPreferredNode;
        private DispatcherTimer _roomHeartbeatTimer;
        private bool _roomHeartbeatInFlight;
        private bool _roomBusy;
        private bool _roomLanDetecting;

        private sealed class RoomDraftPortItem
        {
            public string Protocol { get; set; } = "tcp";
            public int Port { get; set; }
            public string Name { get; set; }
            public string ProtocolUpper => (Protocol ?? "tcp").ToUpperInvariant();
            public string DisplayText => $"{ProtocolUpper} {Port}" + (string.IsNullOrWhiteSpace(Name) ? "" : $" · {Name}");
        }

        private sealed class ActiveRoomPortStatusItem
        {
            public string Name { get; set; }
            public string ProtocolUpper { get; set; }
            public string PortMapping { get; set; }
            public string LocalAddress { get; set; }
            public string StatusText { get; set; }
            public Brush StatusBrush { get; set; }
            public string ModeText { get; set; }
            public Visibility ModeVisibility => string.IsNullOrEmpty(ModeText) ? Visibility.Collapsed : Visibility.Visible;
            public string McPlayersText { get; set; }
            public Visibility McPlayersVisibility => string.IsNullOrEmpty(McPlayersText) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void InitRoomModeUi()
        {
            if (_roomDraftPorts.Count == 0)
            {
                _roomDraftPorts.Add(new RoomDraftPortItem
                {
                    Protocol = "tcp",
                    Port = 25565,
                    Name = "Minecraft 游戏端口"
                });
            }
            if (RoomDraftPortsList != null)
                RoomDraftPortsList.ItemsSource = _roomDraftPorts;

            UpdateRoomViewVisibility();
        }

        private void AddRoomDraftPort_Click(object sender, RoutedEventArgs e)
        {
            string proto = (RoomAddPortProtoCombo?.SelectedItem as ComboBoxItem)?.Content?.ToString()?.ToLowerInvariant() ?? "tcp";
            string rawPort = (RoomAddPortNumberInput?.Text ?? string.Empty).Trim();
            string remark = (RoomAddPortNameInput?.Text ?? string.Empty).Trim();

            if (!int.TryParse(rawPort, out int port))
            {
                MessageBox.Show("请输入有效的数字端口号（1 ~ 65535）。", "提示");
                return;
            }
            if (!RoomService.TryValidatePort(port, out string err))
            {
                MessageBox.Show(err, "端口受限");
                return;
            }
            if (_roomDraftPorts.Count >= 6)
            {
                MessageBox.Show("单个房间最多添加 6 个开放端口。", "提示");
                return;
            }
            if (_roomDraftPorts.Any(p => p.Port == port && string.Equals(p.Protocol, proto, StringComparison.OrdinalIgnoreCase)))
            {
                MessageBox.Show("该协议与端口已在列表中。", "提示");
                return;
            }

            _roomDraftPorts.Add(new RoomDraftPortItem
            {
                Protocol = proto,
                Port = port,
                Name = string.IsNullOrWhiteSpace(remark) ? $"MC {proto.ToUpperInvariant()}:{port}" : remark
            });
            RoomAddPortNumberInput.Text = string.Empty;
            RoomAddPortNameInput.Text = string.Empty;
        }

        private void RemoveRoomDraftPort_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is RoomDraftPortItem item)
                _roomDraftPorts.Remove(item);
        }

        private async void DetectMcLanPortForRoom_Click(object sender, RoutedEventArgs e)
        {
            if (_roomLanDetecting)
                return;

            _roomLanDetecting = true;
            DetectRoomMcPortButton.IsEnabled = false;
            DetectRoomMcPortButtonText.Text = "检测 MC 端口中…";

            var listener = new Multicast();
            var lanTcs = new TaskCompletionSource<int?>();
            listener.DataReceived += (s, msg) =>
            {
                Match m = Regex.Match(msg ?? string.Empty, @"\[AD\](\d+)\[/AD\]");
                if (m.Success && int.TryParse(m.Groups[1].Value, out int p))
                    lanTcs.TrySetResult(p);
            };

            try
            {
                _ = listener.StartListeningAsync();
                Task<Multicast.ServerStatusResult> local25565Task = Multicast.ProbeServerStatusAsync("127.0.0.1", 25565, 1800);
                Task lanWaitTask = Task.WhenAny(lanTcs.Task, Task.Delay(4000));
                await Task.WhenAll(local25565Task, lanWaitTask);
                listener.StopListening();

                var detected = new List<(int Port, string Label)>();
                if (lanTcs.Task.IsCompleted && lanTcs.Task.Result.HasValue)
                    detected.Add((lanTcs.Task.Result.Value, "MC 局域网世界"));
                if (local25565Task.Result != null && local25565Task.Result.IsMinecraft &&
                    !detected.Any(d => d.Port == 25565))
                {
                    string ver = string.IsNullOrWhiteSpace(local25565Task.Result.VersionName)
                        ? "MC 本地服务端"
                        : $"MC {local25565Task.Result.VersionName}";
                    detected.Add((25565, ver));
                }

                if (detected.Count > 0)
                {
                    if (_roomDraftPorts.Count == 1 && _roomDraftPorts[0].Port == 25565 && _roomDraftPorts[0].Protocol == "tcp")
                        _roomDraftPorts.Clear();

                    int added = 0;
                    foreach (var d in detected)
                    {
                        if (!RoomService.TryValidatePort(d.Port, out string err))
                        {
                            MessageBox.Show(err, "端口受限");
                            continue;
                        }
                        RoomDraftPortItem existing = _roomDraftPorts.FirstOrDefault(p => p.Protocol == "tcp" && p.Port == d.Port);
                        if (existing != null)
                            _roomDraftPorts.Remove(existing);
                        _roomDraftPorts.Add(new RoomDraftPortItem
                        {
                            Protocol = "tcp",
                            Port = d.Port,
                            Name = d.Label
                        });
                        added++;
                    }
                    if (added > 0)
                        Logger.Log($"[提示] 房间模式已自动检测到 {added} 个 Minecraft 端口：" + string.Join(", ", detected.Select(x => x.Port)));
                }
                else
                {
                    MessageBox.Show("未检测到运行中的 Minecraft 局域网世界或本地 25565 服务端。\n请先在 MC 存档内点击「对局域网开放」（或启动本地服务端），再重新检测。", "未检测到 MC 端口");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("检测 MC 端口失败：" + ex.Message, "提示");
            }
            finally
            {
                _roomLanDetecting = false;
                DetectRoomMcPortButton.IsEnabled = true;
                DetectRoomMcPortButtonText.Text = "自动检测 MC 端口";
            }
        }

        private async void CreateRoom_Click(object sender, RoutedEventArgs e)
        {
            if (_roomBusy)
                return;

            if (eton || on || _roomSessionActive)
            {
                MessageBox.Show("当前已有正在运行的服务或房间，请先关闭后再创建新房间。", "提示");
                return;
            }

            if (_roomDraftPorts.Count == 0)
            {
                MessageBox.Show("请至少添加 1 个需要开放的 Minecraft 端口。", "提示");
                return;
            }

            foreach (RoomDraftPortItem p in _roomDraftPorts)
            {
                if (!RoomService.TryValidatePort(p.Port, out string err))
                {
                    MessageBox.Show(err, "端口受限");
                    return;
                }
            }

            _roomBusy = true;
            CreateRoomButton.IsEnabled = false;
            try
            {
                OpenP2pNode node = GetSelectedNode();
                string nodeId = node?.Id ?? "main";
                string nodeName = node?.Name ?? "当前节点";
                bool dualCore = set.settings.DualCoreHostCompat && FastP2pSupport.IsSupportedPlatform &&
                                (node == null || !node.UsesFastP2pCore);

                string mcVersion = string.Empty;
                int playersNow = 0, playersMax = 0;
                RoomDraftPortItem firstTcp = _roomDraftPorts.FirstOrDefault(p => p.Protocol == "tcp");
                if (firstTcp != null)
                {
                    Multicast.ServerStatusResult probe = await Multicast.ProbeServerStatusAsync("127.0.0.1", firstTcp.Port, 1500);
                    if (probe.IsMinecraft)
                    {
                        mcVersion = probe.VersionName ?? string.Empty;
                        playersNow = probe.PlayersOnline ?? 0;
                        playersMax = probe.PlayersMax ?? 0;
                    }
                }

                var req = new CreateRoomRequest
                {
                    HostUid = LocalUid,
                    NodeId = nodeId,
                    NodeName = nodeName,
                    DualCore = dualCore,
                    Game = "minecraft",
                    Name = (RoomNameInput?.Text ?? string.Empty).Trim(),
                    Tag = (RoomTagInput?.Text ?? string.Empty).Trim(),
                    Description = (RoomDescInput?.Text ?? string.Empty).Trim(),
                    Password = RoomPasswordInput?.Password ?? string.Empty,
                    IsPublic = false,
                    Ports = _roomDraftPorts.Select(p => new RoomPortDto { Protocol = p.Protocol, Port = p.Port, Name = p.Name }).ToList(),
                    McVersion = mcVersion,
                    PlayersOnline = playersNow,
                    PlayersMax = playersMax
                };

                CreateRoomResponse created = await RoomService.Instance.CreateRoomAsync(req);

                if (!StartRoomCoreSession(new List<userdata.App>(), targetNode: null))
                {
                    _ = RoomService.Instance.CloseRoomAsync(created.Code, created.HostToken);
                    return;
                }

                _roomSessionActive = true;
                _roomIsHost = true;
                _activeRoomCode = created.Code;
                _activeRoomHostToken = created.HostToken;
                _activeRoomName = string.IsNullOrWhiteSpace(req.Name) ? "Minecraft 联机房间" : req.Name;
                _activeRoomTag = req.Tag;
                _activeRoomDescription = req.Description;
                _activeRoomNodeName = nodeName + (dualCore ? "（双核兼容）" : "");
                _activeRoomPorts = created.Ports ?? req.Ports;

                StartRoomHostHeartbeatTimer();
                UpdateRoomViewVisibility();
                RefreshActiveRoomUi(memberCount: 0, mcVersion: mcVersion, playersNow: playersNow, playersMax: playersMax);
                Logger.Log($"[提示] 已开启 Minecraft 房间：{created.Code}");
            }
            catch (Exception ex)
            {
                Logger.Log("[错误] 创建房间失败：" + ex.Message, "错误");
                MessageBox.Show("创建房间失败：" + ex.Message, "错误");
            }
            finally
            {
                _roomBusy = false;
                CreateRoomButton.IsEnabled = true;
            }
        }

        private async void JoinRoomByCode_Click(object sender, RoutedEventArgs e)
        {
            string code = (JoinRoomCodeInput?.Text ?? string.Empty).Trim().ToUpperInvariant();
            string pwd = JoinRoomPasswordInput?.Password ?? string.Empty;
            if (string.IsNullOrWhiteSpace(code))
            {
                MessageBox.Show("请输入 6 位房间号。", "提示");
                return;
            }
            await JoinRoomInternalAsync(code, pwd);
        }

        private async Task JoinRoomInternalAsync(string code, string password)
        {
            if (_roomBusy)
                return;

            if (eton || on || _roomSessionActive)
            {
                MessageBox.Show("当前已有正在运行的服务或房间，请先关闭后再加入房间。", "提示");
                return;
            }

            _roomBusy = true;
            if (JoinRoomButton != null)
                JoinRoomButton.IsEnabled = false;

            try
            {
                JoinedRoomDto joined = await RoomService.Instance.JoinRoomAsync(code, LocalUid, password);
                if (joined.Ports == null || joined.Ports.Count == 0)
                    throw new InvalidOperationException("该房间未配置任何可用端口。");

                foreach (RoomPortDto p in joined.Ports)
                {
                    if (!RoomService.TryValidatePort(p.Port, out string err))
                        throw new InvalidOperationException(err);
                }

                OpenP2pNode currentNode = GetSelectedNode();
                OpenP2pNode targetNode = null;
                bool keepCurrentFastP2p = joined.DualCore && currentNode != null && currentNode.UsesFastP2pCore;
                if (!keepCurrentFastP2p && !string.IsNullOrWhiteSpace(joined.NodeId) &&
                    !string.Equals(currentNode?.Id, joined.NodeId, StringComparison.OrdinalIgnoreCase))
                {
                    if (ServersCombo?.ItemsSource is IEnumerable<OpenP2pNode> available)
                    {
                        targetNode = available.FirstOrDefault(n =>
                            string.Equals(n.Id, joined.NodeId, StringComparison.OrdinalIgnoreCase));
                    }
                    if (targetNode == null)
                    {
                        MessageBox.Show($"房主所在节点「{joined.NodeName ?? joined.NodeId}」不在当前本地节点列表中，请先前往「设置」刷新节点列表后重试。", "节点不匹配");
                        _ = RoomService.Instance.LeaveRoomAsync(joined.Code, LocalUid);
                        return;
                    }
                }

                OpenP2pNode effectiveNode = targetNode ?? currentNode;
                if (effectiveNode != null && effectiveNode.UsesFastP2pCore && !System.IO.File.Exists(FastP2pSupport.ExecutablePath))
                {
                    Logger.Log("[提示] 加入 FastP2P 房间，正在准备 FastP2P 核心…");
                    await FastP2pSupport.EnsureCoreAsync(updateCheck, set.settings.Auto_upop);
                }

                var tempApps = new List<userdata.App>();
                foreach (RoomPortDto p in joined.Ports)
                {
                    tempApps.Add(new userdata.App
                    {
                        AppName = string.IsNullOrWhiteSpace(p.Name) ? joined.Name : p.Name,
                        Protocol = string.IsNullOrWhiteSpace(p.Protocol) ? "tcp" : p.Protocol.ToLowerInvariant(),
                        SrcPort = p.Port,
                        DstPort = p.Port,
                        PeerNode = joined.HostUid,
                        DstHost = "localhost",
                        PeerUser = "",
                        Enabled = 1
                    });
                }

                if (!StartRoomCoreSession(tempApps, targetNode))
                {
                    _ = RoomService.Instance.LeaveRoomAsync(joined.Code, LocalUid);
                    return;
                }

                _roomSessionActive = true;
                _roomIsHost = false;
                _activeRoomCode = joined.Code;
                _activeRoomHostToken = null;
                _activeRoomName = joined.Name;
                _activeRoomTag = joined.Tag;
                _activeRoomDescription = joined.Description;
                _activeRoomNodeName = effectiveNode?.Name ?? joined.NodeName ?? joined.NodeId;
                _activeRoomPorts = joined.Ports;

                UpdateRoomViewVisibility();
                RefreshActiveRoomUi(joined.MemberCount, joined.McVersion, joined.PlayersOnline, joined.PlayersMax);
                Logger.Log($"[提示] 已加入 Minecraft 房间 {joined.Code}（{joined.Name}），自动配置了 {tempApps.Count} 条临时隧道。");
            }
            catch (Exception ex)
            {
                Logger.Log("[错误] 加入房间失败：" + ex.Message, "错误");
                MessageBox.Show("加入房间失败：" + ex.Message, "加入失败");
            }
            finally
            {
                _roomBusy = false;
                if (JoinRoomButton != null)
                    JoinRoomButton.IsEnabled = true;
            }
        }

        private bool StartRoomCoreSession(List<userdata.App> roomApps, OpenP2pNode targetNode)
        {
            if (!sjson.getjson())
            {
                MessageBox.Show("无法读取当前配置，请检查 bin\\config.json。", "启动失败");
                return false;
            }

            string backupJson = JsonConvert.SerializeObject(sjson.config.Apps ?? new List<userdata.App>());
            _roomSavedUserApps = JsonConvert.DeserializeObject<List<userdata.App>>(backupJson) ?? new List<userdata.App>();
            _roomSavedPreferredNode = null;

            if (targetNode != null && ServersCombo != null)
            {
                _roomSavedPreferredNode = ServersCombo.SelectedItem as OpenP2pNode;
                applyingNodeCatalog = true;
                try
                {
                    ServersCombo.SelectedItem = targetNode;
                }
                finally
                {
                    applyingNodeCatalog = false;
                }
            }

            sjson.config.Apps = roomApps ?? new List<userdata.App>();
            sjson.Save();

            Strapp();
            if (!on)
            {
                RestoreRoomSavedState();
                return false;
            }
            return true;
        }

        private void RestoreRoomSavedState()
        {
            if (_roomSavedUserApps != null && sjson?.config != null)
            {
                sjson.config.Apps = _roomSavedUserApps;
                _roomSavedUserApps = null;
                try { sjson.Save(); } catch { }
            }

            if (_roomSavedPreferredNode != null && ServersCombo != null)
            {
                OpenP2pNode saved = _roomSavedPreferredNode;
                _roomSavedPreferredNode = null;
                applyingNodeCatalog = true;
                try
                {
                    ServersCombo.SelectedItem = saved;
                }
                finally
                {
                    applyingNodeCatalog = false;
                }
            }
        }

        private void StartRoomHostHeartbeatTimer()
        {
            StopRoomHostHeartbeatTimer();
            _roomHeartbeatTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(25)
            };
            _roomHeartbeatTimer.Tick += async (s, e) => await SendRoomHostHeartbeatAsync();
            _roomHeartbeatTimer.Start();
        }

        private void StopRoomHostHeartbeatTimer()
        {
            if (_roomHeartbeatTimer != null)
            {
                _roomHeartbeatTimer.Stop();
                _roomHeartbeatTimer = null;
            }
        }

        private async Task SendRoomHostHeartbeatAsync()
        {
            if (!_roomSessionActive || !_roomIsHost || _roomHeartbeatInFlight || string.IsNullOrEmpty(_activeRoomCode))
                return;

            _roomHeartbeatInFlight = true;
            try
            {
                string mcVersion = null;
                int? playersNow = null, playersMax = null;
                RoomPortDto firstTcp = _activeRoomPorts.FirstOrDefault(p => string.Equals(p.Protocol, "tcp", StringComparison.OrdinalIgnoreCase));
                if (firstTcp != null)
                {
                    Multicast.ServerStatusResult probe = await Multicast.ProbeServerStatusAsync("127.0.0.1", firstTcp.Port, 1500);
                    if (probe.IsMinecraft)
                    {
                        mcVersion = probe.VersionName;
                        playersNow = probe.PlayersOnline;
                        playersMax = probe.PlayersMax;
                    }
                }

                RoomHeartbeatResponse resp = await RoomService.Instance.HeartbeatAsync(_activeRoomCode, new RoomHeartbeatRequest
                {
                    HostToken = _activeRoomHostToken,
                    McVersion = mcVersion,
                    PlayersOnline = playersNow,
                    PlayersMax = playersMax
                });

                RefreshActiveRoomUi(resp.MemberCount, mcVersion, playersNow ?? 0, playersMax ?? 0);
            }
            catch (Exception ex)
            {
                Logger.Log("[警告] 房间心跳续期失败：" + ex.Message, "警告");
            }
            finally
            {
                _roomHeartbeatInFlight = false;
            }
        }

        private void CloseOrLeaveRoom_Click(object sender, RoutedEventArgs e)
        {
            if (on || (process != null && !process.HasExited))
                StopOpenP2pProcess(intentional: true);
            else
                CleanupRoomSessionOnStop();
        }

        private void CopyActiveRoomCode_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_activeRoomCode) && Copy_text(_activeRoomCode))
                MessageBox.Show($"房间号 {_activeRoomCode} 已复制到剪贴板，发给好友在「房间」页输入即可一键加入！", "已复制");
        }

        private void CopyRoomPortAddress_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is ActiveRoomPortStatusItem item &&
                !string.IsNullOrWhiteSpace(item.LocalAddress))
            {
                if (Copy_text(item.LocalAddress))
                    MessageBox.Show($"已复制本地连接地址：{item.LocalAddress}", "已复制");
            }
        }

        private void CleanupRoomSessionOnStop()
        {
            StopRoomHostHeartbeatTimer();

            bool wasActive = _roomSessionActive;
            bool wasHost = _roomIsHost;
            string code = _activeRoomCode;
            string token = _activeRoomHostToken;

            _roomSessionActive = false;
            _roomIsHost = false;
            _activeRoomCode = null;
            _activeRoomHostToken = null;
            _activeRoomPorts = new List<RoomPortDto>();

            RestoreRoomSavedState();

            if (wasActive && !string.IsNullOrEmpty(code))
            {
                if (wasHost)
                    _ = RoomService.Instance.CloseRoomAsync(code, token);
                else
                    _ = RoomService.Instance.LeaveRoomAsync(code, LocalUid);
            }

            UpdateRoomViewVisibility();
        }

        private void UpdateRoomViewVisibility()
        {
            if (RoomIdlePanel == null || RoomActivePanel == null)
                return;

            RoomIdlePanel.Visibility = _roomSessionActive ? Visibility.Collapsed : Visibility.Visible;
            RoomActivePanel.Visibility = _roomSessionActive ? Visibility.Visible : Visibility.Collapsed;
        }

        private void RefreshActiveRoomUi(int memberCount = -1, string mcVersion = null, int playersNow = 0, int playersMax = 0)
        {
            if (!_roomSessionActive || ActiveRoomCodeText == null)
                return;

            ActiveRoomRoleBadgeText.Text = _roomIsHost ? "房主模式" : "成员模式";
            ActiveRoomCodeText.Text = _activeRoomCode ?? "------";
            ActiveRoomNameText.Text = _activeRoomName ?? "Minecraft 联机房间";
            ActiveRoomVisibilityText.Text = "私有房间（仅凭 6 位房间号加入）";
            ActiveRoomNodeText.Text = "节点：" + (_activeRoomNodeName ?? "未知");
            CloseOrLeaveRoomButtonText.Text = _roomIsHost ? "关闭房间" : "退出房间";

            if (memberCount >= 0 && ActiveRoomStatsText != null)
            {
                string mcPart = playersMax > 0
                    ? $" · MC 在线 {playersNow}/{playersMax}" + (string.IsNullOrWhiteSpace(mcVersion) ? "" : $" ({mcVersion})")
                    : (string.IsNullOrWhiteSpace(mcVersion) ? "" : $" · MC {mcVersion}");
                ActiveRoomStatsText.Text = $"已加入成员：{memberCount} 人{mcPart}";
            }

            RefreshActiveRoomPortsList();
        }

        private void RefreshActiveRoomPortsList()
        {
            if (!_roomSessionActive || ActiveRoomPortsList == null)
                return;

            var items = new List<ActiveRoomPortStatusItem>();
            if (_roomIsHost)
            {
                foreach (RoomPortDto p in _activeRoomPorts)
                {
                    items.Add(new ActiveRoomPortStatusItem
                    {
                        Name = string.IsNullOrWhiteSpace(p.Name) ? "Minecraft 端口" : p.Name,
                        ProtocolUpper = (p.Protocol ?? "tcp").ToUpperInvariant(),
                        PortMapping = $"本机端口 {p.Port}",
                        LocalAddress = $"127.0.0.1:{p.Port}",
                        StatusText = fsterto ? "等待好友连入" : "核心连接中",
                        StatusBrush = fsterto ? StatusConnectedBrush : StatusConnectingBrush
                    });
                }
            }
            else
            {
                var apps = sjson?.config?.Apps ?? new List<userdata.App>();
                foreach (userdata.App app in apps)
                {
                    if (app == null || app.Enabled == 0)
                        continue;
                    string proto = (app.Protocol ?? "tcp").ToLowerInvariant();
                    string stateKey = proto + ":" + app.SrcPort;
                    var resolved = ResolveTunnelStatus(stateKey, true);
                    string mode = ResolveTunnelConnectMode(stateKey, true);
                    string modeLabel = string.Equals(mode, "direct", StringComparison.OrdinalIgnoreCase) ? "直连"
                        : string.Equals(mode, "relay", StringComparison.OrdinalIgnoreCase) ? "中继" : null;
                    var mcBadge = ResolveTunnelMcBadge(stateKey, true);

                    items.Add(new ActiveRoomPortStatusItem
                    {
                        Name = string.IsNullOrWhiteSpace(app.AppName) ? _activeRoomName : app.AppName,
                        ProtocolUpper = proto.ToUpperInvariant(),
                        PortMapping = $"{app.DstPort} → {app.SrcPort}",
                        LocalAddress = $"127.0.0.1:{app.SrcPort}",
                        StatusText = resolved.text,
                        StatusBrush = resolved.brush,
                        ModeText = modeLabel,
                        McPlayersText = mcBadge.badgeText
                    });
                }
            }

            ActiveRoomPortsList.ItemsSource = items;
        }
    }
}
