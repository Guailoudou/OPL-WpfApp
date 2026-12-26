using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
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
    /// Minecraft 房间模式与联机广场逻辑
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
        private bool _activeRoomIsPublic;
        private string _activeRoomNodeName;
        private List<RoomPortDto> _activeRoomPorts = new List<RoomPortDto>();
        private List<userdata.App> _roomSavedUserApps;
        private OpenP2pNode _roomSavedPreferredNode;
        private DispatcherTimer _roomHeartbeatTimer;
        private bool _roomHeartbeatInFlight;
        private bool _roomBusy;
        private bool _plazaLoading;
        private bool _plazaLoadedOnce;
        private bool _roomLanDetecting;

        private sealed class RoomDraftPortItem
        {
            public string Protocol { get; set; } = "tcp";
            public int Port { get; set; }
            public string Name { get; set; }
            public bool IsAutoDetected { get; set; }
            public string ProtocolUpper => (Protocol ?? "tcp").ToUpperInvariant();
            public string SourceTag => IsAutoDetected ? "[自动检测]" : "[手动]";
            public string DisplayText => $"{ProtocolUpper} {Port}" + (string.IsNullOrWhiteSpace(Name) ? "" : $" · {Name}") + $"  {SourceTag}";
        }

        private sealed class PlazaRoomCardViewModel
        {
            public PublicRoomDto Raw { get; set; }
            public string Code => Raw.Code;
            public string Name => Raw.Name;
            public string TagText => string.IsNullOrWhiteSpace(Raw.Tag) ? (string.IsNullOrWhiteSpace(Raw.McVersion) ? "Minecraft" : $"MC {Raw.McVersion}") : Raw.Tag;
            public string Description => string.IsNullOrWhiteSpace(Raw.Description) ? "房主未填写简介" : Raw.Description;
            public string NodeBadge => string.IsNullOrWhiteSpace(Raw.NodeName) ? Raw.NodeId : Raw.NodeName;
            public Visibility DualCoreVisibility => Raw.DualCore ? Visibility.Visible : Visibility.Collapsed;
            public Visibility LockVisibility => Raw.HasPassword ? Visibility.Visible : Visibility.Collapsed;
            public string PlayersText
            {
                get
                {
                    if (Raw.PlayersMax > 0)
                        return $"MC {Raw.PlayersOnline}/{Raw.PlayersMax}";
                    if (Raw.PlayersOnline > 0)
                        return $"MC {Raw.PlayersOnline}人";
                    return $"成员 {Raw.MemberCount}";
                }
            }
            public string PortSummary => $"{Math.Max(1, Raw.PortCount)} 个端口";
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

        private void MainNavTab_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.OriginalSource != MainTabControl)
                return;
            if (RoomTabItem != null && RoomTabItem.IsSelected && !_plazaLoadedOnce)
            {
                _plazaLoadedOnce = true;
                _ = LoadRoomPlazaAsync();
            }
        }

        private void RoomSubTab_Checked(object sender, RoutedEventArgs e)
        {
            if (RoomPlazaSubContent == null || RoomManageSubContent == null)
                return;

            bool showPlaza = RoomPlazaSubTabButton?.IsChecked == true;
            RoomPlazaSubContent.Visibility = showPlaza ? Visibility.Visible : Visibility.Collapsed;
            RoomManageSubContent.Visibility = showPlaza ? Visibility.Collapsed : Visibility.Visible;
            if (showPlaza)
                _ = LoadRoomPlazaAsync();
        }

        private async void RefreshPlaza_Click(object sender, RoutedEventArgs e)
        {
            await LoadRoomPlazaAsync();
        }

        private async void PlazaSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await LoadRoomPlazaAsync();
            }
        }

        private async void PlazaNoPwdCheck_Changed(object sender, RoutedEventArgs e)
        {
            await LoadRoomPlazaAsync();
        }

        private async Task LoadRoomPlazaAsync()
        {
            if (_plazaLoading || RoomPlazaItemsControl == null)
                return;

            _plazaLoading = true;
            if (RefreshPlazaButton != null)
                RefreshPlazaButton.IsEnabled = false;
            if (PlazaStatusText != null)
            {
                PlazaStatusText.Text = "正在刷新 Minecraft 联机广场…";
                PlazaStatusPanel.Visibility = Visibility.Visible;
            }

            try
            {
                string q = PlazaSearchInput?.Text?.Trim() ?? string.Empty;
                bool noPwd = PlazaNoPwdOnlyCheck?.IsChecked == true;
                List<PublicRoomDto> rooms = await RoomService.Instance.ListPublicRoomsAsync(q, noPwd);
                var cards = rooms.Select(r => new PlazaRoomCardViewModel { Raw = r }).ToList();
                RoomPlazaItemsControl.ItemsSource = cards;
                if (PlazaRoomCountText != null)
                    PlazaRoomCountText.Text = $"共 {cards.Count} 个公开房间";

                if (cards.Count == 0)
                {
                    PlazaStatusText.Text = string.IsNullOrWhiteSpace(q)
                        ? "当前广场暂无公开房间，你可以切换到「创建 / 加入房间」创建一个！"
                        : "未找到匹配的公开房间，请尝试其他关键词。";
                    PlazaStatusPanel.Visibility = Visibility.Visible;
                }
                else
                {
                    PlazaStatusPanel.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Logger.Log("[警告] 获取联机广场列表失败：" + ex.Message, "警告");
                if (PlazaStatusText != null)
                {
                    PlazaStatusText.Text = "获取联机广场失败：" + ex.Message;
                    PlazaStatusPanel.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                _plazaLoading = false;
                if (RefreshPlazaButton != null)
                    RefreshPlazaButton.IsEnabled = true;
            }
        }

        private void RoomPublicCheck_Changed(object sender, RoutedEventArgs e)
        {
            bool isPublic = RoomPublicCheck?.IsChecked == true;
            if (RoomManualPortRow != null)
                RoomManualPortRow.Visibility = isPublic ? Visibility.Collapsed : Visibility.Visible;
            if (RoomPublicPortHintBanner != null)
                RoomPublicPortHintBanner.Visibility = isPublic ? Visibility.Visible : Visibility.Collapsed;

            if (isPublic)
            {
                // 切换为公开广场模式时，移除所有手动端口，强制通过自动检测设置
                for (int i = _roomDraftPorts.Count - 1; i >= 0; i--)
                {
                    if (!_roomDraftPorts[i].IsAutoDetected)
                        _roomDraftPorts.RemoveAt(i);
                }
            }
            else if (_roomDraftPorts.Count == 0)
            {
                _roomDraftPorts.Add(new RoomDraftPortItem
                {
                    Protocol = "tcp",
                    Port = 25565,
                    Name = "Minecraft 游戏端口",
                    IsAutoDetected = false
                });
            }
        }

        private void AddRoomDraftPort_Click(object sender, RoutedEventArgs e)
        {
            if (RoomPublicCheck?.IsChecked == true)
            {
                MessageBox.Show("公开到联机广场的房间不允许手动设置端口，请使用「自动检测 MC 端口」。", "提示");
                return;
            }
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
                // 同时监听 MC 局域网广播（4s）并探测本地默认 25565 MC 服务端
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
                    bool isPublic = RoomPublicCheck?.IsChecked == true;
                    // 若列表仅含默认手动 25565 或处于公开模式，先清理手动项
                    for (int i = _roomDraftPorts.Count - 1; i >= 0; i--)
                    {
                        if (!_roomDraftPorts[i].IsAutoDetected && (isPublic || (_roomDraftPorts.Count == 1 && _roomDraftPorts[0].Port == 25565)))
                            _roomDraftPorts.RemoveAt(i);
                    }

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
                        {
                            _roomDraftPorts.Remove(existing);
                        }
                        _roomDraftPorts.Add(new RoomDraftPortItem
                        {
                            Protocol = "tcp",
                            Port = d.Port,
                            Name = d.Label,
                            IsAutoDetected = true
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

            bool isPublic = RoomPublicCheck?.IsChecked == true;
            if (_roomDraftPorts.Count == 0)
            {
                MessageBox.Show(
                    isPublic
                        ? "公开到联机广场的房间仅允许使用自动检测的端口，请先在 Minecraft 开启局域网或本地服务端，再点击「自动检测 MC 端口」。"
                        : "请至少添加 1 个需要开放的 Minecraft 端口。",
                    "提示");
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

            if (isPublic)
            {
                if (_roomDraftPorts.Any(p => !p.IsAutoDetected))
                {
                    MessageBox.Show("公开到联机广场的房间不允许手动设置端口，请先移除手动端口并点击「自动检测 MC 端口」获取端口。", "公开房间限制");
                    return;
                }
                MessageBoxResult confirm = MessageBox.Show(
                    "开启「公开到联机广场」后，其他 OPL 玩家将可在广场看到此房间并连接到你开放的 Minecraft 端口。\n\n建议在游戏内开启白名单/备份存档，或设置房间密码。确认公开创建吗？",
                    "公开房间提示",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Information);
                if (confirm != MessageBoxResult.OK)
                    return;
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

                // 若本机已开 MC 服务端，先顺手探测一次版本与人数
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
                    IsPublic = isPublic,
                    Ports = _roomDraftPorts.Select(p => new RoomPortDto { Protocol = p.Protocol, Port = p.Port, Name = p.Name }).ToList(),
                    McVersion = mcVersion,
                    PlayersOnline = playersNow,
                    PlayersMax = playersMax
                };

                CreateRoomResponse created = await RoomService.Instance.CreateRoomAsync(req);

                // 以纯房主模式（0 启用隧道）启动核心，保留用户原有隧道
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
                _activeRoomIsPublic = isPublic;
                _activeRoomNodeName = nodeName + (dualCore ? "（双核兼容）" : "");
                _activeRoomPorts = created.Ports ?? req.Ports;

                StartRoomHostHeartbeatTimer();
                UpdateRoomViewVisibility();
                RefreshActiveRoomUi(memberCount: 0, mcVersion: mcVersion, playersNow: playersNow, playersMax: playersMax);
                Logger.Log($"[提示] 已开启 Minecraft 房间：{created.Code}（{(isPublic ? "联机广场公开" : "仅凭房间号加入")}）");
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

        private async void PlazaJoinRoom_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is FrameworkElement fe) || !(fe.DataContext is PlazaRoomCardViewModel vm))
                return;

            string pwd = string.Empty;
            if (vm.Raw.HasPassword)
            {
                pwd = PromptSimpleInput($"加入加密房间「{vm.Name}」", "该房间已设置密码，请输入房间密码：", isPassword: true);
                if (pwd == null)
                    return;
            }

            await JoinRoomInternalAsync(vm.Code, pwd);
        }

        private async void PlazaReportRoom_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is FrameworkElement fe) || !(fe.DataContext is PlazaRoomCardViewModel vm))
                return;

            string reason = PromptSimpleInput($"举报房间 {vm.Code}", "请输入举报原因（如广告引流、违规内容、虚假房间等）：", isPassword: false);
            if (string.IsNullOrWhiteSpace(reason))
                return;

            try
            {
                await RoomService.Instance.ReportRoomAsync(vm.Code, reason);
                MessageBox.Show("感谢反馈，举报已提交至后台审核。", "举报成功");
                _ = LoadRoomPlazaAsync();
            }
            catch (Exception ex)
            {
                MessageBox.Show("举报失败：" + ex.Message, "提示");
            }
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

                // 自动对齐房主节点（若房主启用双核兼容且本机当前已是 FastP2P，则保留 FastP2P 无需切换）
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

                // 若目标节点需要 FastP2P 核心且尚未就绪，先拉取
                OpenP2pNode effectiveNode = targetNode ?? currentNode;
                if (effectiveNode != null && effectiveNode.UsesFastP2pCore && !System.IO.File.Exists(FastP2pSupport.ExecutablePath))
                {
                    Logger.Log("[提示] 加入 FastP2P 房间，正在准备 FastP2P 核心…");
                    await FastP2pSupport.EnsureCoreAsync(updateCheck, set.settings.Auto_upop);
                }

                // 生成临时房间隧道列表（不污染用户原有的隧道配置）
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
                _activeRoomIsPublic = joined.IsPublic;
                _activeRoomNodeName = effectiveNode?.Name ?? joined.NodeName ?? joined.NodeId;
                _activeRoomPorts = joined.Ports;

                // 切到「我的房间」视图展示实时连接状态
                if (RoomManageSubTabButton != null)
                    RoomManageSubTabButton.IsChecked = true;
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

            // 深度备份用户原有隧道列表，退出房间时原样恢复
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
            ActiveRoomVisibilityText.Text = _activeRoomIsPublic ? "联机广场公开" : "私有房间（仅房间号加入）";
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

        private string PromptSimpleInput(string title, string prompt, bool isPassword)
        {
            var win = new Window
            {
                Title = title,
                Width = 380,
                Height = 190,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Owner = this
            };

            var root = new StackPanel { Margin = new Thickness(18) };
            root.Children.Add(new TextBlock
            {
                Text = prompt,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });

            Control inputCtrl;
            TextBox tb = null;
            PasswordBox pb = null;
            if (isPassword)
            {
                pb = new PasswordBox { Height = 32 };
                inputCtrl = pb;
            }
            else
            {
                tb = new TextBox { Height = 32, VerticalContentAlignment = VerticalAlignment.Center };
                inputCtrl = tb;
            }
            root.Children.Add(inputCtrl);

            var btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 14, 0, 0)
            };
            var cancelBtn = new Button { Content = "取消", Width = 76, Height = 32, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
            var okBtn = new Button { Content = "确定", Width = 76, Height = 32, IsDefault = true };
            okBtn.Click += (s, e) => { win.DialogResult = true; win.Close(); };
            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(okBtn);
            root.Children.Add(btnRow);

            win.Content = root;
            win.Loaded += (s, e) => inputCtrl.Focus();
            if (win.ShowDialog() != true)
                return null;
            return isPassword ? pb.Password : tb.Text;
        }
    }
}
