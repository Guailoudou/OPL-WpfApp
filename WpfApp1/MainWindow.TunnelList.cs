using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using iNKORE.UI.WPF.Modern.Controls;
using userdata;
using OPL_WpfApp.Utils;
using OPL_WpfApp.Controls;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace OPL_WpfApp
{
    /// <summary>
    /// 隧道列表UI管理
    /// </summary>
    public partial class MainWindow_opl : Window
    {
        private static readonly Brush StatusIdleBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184));
        private static readonly Brush StatusConnectingBrush = new SolidColorBrush(Color.FromRgb(245, 158, 11));
        private static readonly Brush StatusConnectedBrush = new SolidColorBrush(Color.FromRgb(16, 185, 129));

        private Dictionary<string, int> state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, string> _tunnelConnectModes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, Multicast.McServerInfo> _tunnelMcInfo = new Dictionary<string, Multicast.McServerInfo>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<int, string> iplink = new Dictionary<int, string>();

        private void OnMcStatusChanged(int port, Multicast.McServerInfo info)
        {
            string stateKey = "tcp:" + port;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (info == null)
                    _tunnelMcInfo.Remove(stateKey);
                else
                    _tunnelMcInfo[stateKey] = info;
                UpdateTunnelStatus(stateKey);
            }));
        }

        private (string badgeText, string tooltip) ResolveTunnelMcBadge(string stateKey, bool enabled)
        {
            if (!on || !enabled ||
                !state.TryGetValue(stateKey, out int appState) || appState != 2 ||
                !_tunnelMcInfo.TryGetValue(stateKey, out Multicast.McServerInfo info) || info == null)
            {
                return (null, null);
            }

            if (!info.PlayersOnline.HasValue || info.PlayersOnline.Value < 0)
                return (null, null);

            string badge;
            string playersDesc;
            if (info.PlayersMax.HasValue && info.PlayersMax.Value > 0)
            {
                badge = $"{info.PlayersOnline.Value}/{info.PlayersMax.Value}";
                playersDesc = $"在线 {info.PlayersOnline.Value}/{info.PlayersMax.Value} 人";
            }
            else
            {
                badge = $"{info.PlayersOnline.Value}人";
                playersDesc = $"在线 {info.PlayersOnline.Value} 人";
            }

            string verPart = string.IsNullOrWhiteSpace(info.VersionName) ? "Minecraft" : $"Minecraft {info.VersionName}";
            string latencyPart = info.LatencyMs.HasValue && info.LatencyMs.Value > 0 ? $" · 延迟 {info.LatencyMs.Value} ms" : string.Empty;
            return (badge, $"{verPart} · {playersDesc}{latencyPart}（已开启局域网发现）");
        }

        private string ResolveTunnelConnectMode(string stateKey, bool enabled)
        {
            if (on && enabled &&
                state.TryGetValue(stateKey, out int appState) && appState == 2 &&
                _tunnelConnectModes.TryGetValue(stateKey, out string mode))
            {
                return mode;
            }
            return null;
        }

        public void ShowConnectingTunnelsHint(string message)
        {
            if (sdlist == null || string.IsNullOrWhiteSpace(message))
                return;

            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item && item.IsTunnelEnabled)
                {
                    int appState;
                    state.TryGetValue(item.StateKey, out appState);
                    if (appState != 2)
                        item.ShowHint(message);
                }
            }
        }

        public void ClearTunnelHintByKey(string stateKey)
        {
            if (string.IsNullOrEmpty(stateKey) || sdlist == null)
                return;

            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item &&
                    string.Equals(item.StateKey, stateKey, StringComparison.OrdinalIgnoreCase))
                {
                    item.ClearHint();
                }
            }
        }

        public void ClearAllTunnelHints()
        {
            if (sdlist == null)
                return;

            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item)
                    item.ClearHint();
            }
        }

        private (Brush brush, string text) ResolveTunnelStatus(string stateKey, bool enabled)
        {
            if (on && enabled)
            {
                int appState;
                state.TryGetValue(stateKey, out appState);
                if (appState == 2) return (StatusConnectedBrush, "已连接");
                if (appState == 1) return (StatusConnectingBrush, "连接中");
            }
            return (StatusIdleBrush, "未启动");
        }

        /// <summary>
        /// 局部更新指定隧道的状态胶囊，避免每次日志状态变化都整表重读配置与重建控件。
        /// </summary>
        public void UpdateTunnelStatus(string stateKey)
        {
            if (string.IsNullOrEmpty(stateKey) || sdlist == null)
                return;

            bool matched = false;
            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item &&
                    string.Equals(item.StateKey, stateKey, StringComparison.OrdinalIgnoreCase))
                {
                    var resolved = ResolveTunnelStatus(stateKey, item.IsTunnelEnabled);
                    string mode = ResolveTunnelConnectMode(stateKey, item.IsTunnelEnabled);
                    var mcBadge = ResolveTunnelMcBadge(stateKey, item.IsTunnelEnabled);
                    item.UpdateStatus(resolved.brush, resolved.text, mode);
                    item.UpdateMcInfo(mcBadge.badgeText, mcBadge.tooltip);
                    if (tunnel != null && tunnel.getruning() && tunellipse != null)
                        tunellipse.Fill = resolved.brush;
                    matched = true;
                }
            }

            if (!matched && tunnel != null && tunnel.getruning() && tunellipse != null)
            {
                var resolved = ResolveTunnelStatus(stateKey, true);
                tunellipse.Fill = resolved.brush;
            }
            RefreshActiveRoomPortsList();
        }

        /// <summary>
        /// 仅刷新现有隧道卡片的状态，不重读磁盘配置文件。
        /// </summary>
        public void RefreshTunnelStatuses()
        {
            if (sdlist == null)
                return;

            if (tunellipse != null)
                tunellipse.Fill = StatusIdleBrush;

            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item)
                {
                    var resolved = ResolveTunnelStatus(item.StateKey, item.IsTunnelEnabled);
                    string mode = ResolveTunnelConnectMode(item.StateKey, item.IsTunnelEnabled);
                    var mcBadge = ResolveTunnelMcBadge(item.StateKey, item.IsTunnelEnabled);
                    item.UpdateStatus(resolved.brush, resolved.text, mode);
                    item.UpdateMcInfo(mcBadge.badgeText, mcBadge.tooltip);
                    if (on && item.IsTunnelEnabled && tunnel != null && tunnel.getruning() && tunellipse != null)
                        tunellipse.Fill = resolved.brush;
                }
            }
            RefreshActiveRoomPortsList();
        }

        public bool ShowTunnelErrorByKey(string stateKey, string message, int durationSeconds = 10)
        {
            if (string.IsNullOrEmpty(stateKey) || sdlist == null)
                return false;

            bool matched = false;
            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item &&
                    string.Equals(item.StateKey, stateKey, StringComparison.OrdinalIgnoreCase))
                {
                    item.ShowError(message, durationSeconds);
                    matched = true;
                }
            }
            return matched;
        }

        public void ClearTunnelErrorByKey(string stateKey)
        {
            if (string.IsNullOrEmpty(stateKey) || sdlist == null)
                return;

            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item &&
                    string.Equals(item.StateKey, stateKey, StringComparison.OrdinalIgnoreCase))
                {
                    item.ClearError();
                }
            }
        }

        public bool ShowTunnelErrorByPeer(string peerUid, string message, int durationSeconds = 10)
        {
            if (string.IsNullOrWhiteSpace(peerUid) || sdlist == null)
                return false;

            bool matched = false;
            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item &&
                    item.IsTunnelEnabled &&
                    string.Equals(item.PeerUid, peerUid.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    item.ShowError(message, durationSeconds);
                    matched = true;
                }
            }

            if (!matched)
            {
                foreach (object raw in sdlist.Items)
                {
                    if (raw is TunnelListItem item &&
                        string.Equals(item.PeerUid, peerUid.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        item.ShowError(message, durationSeconds);
                        matched = true;
                    }
                }
            }

            return matched;
        }

        public void ClearTunnelErrorByPeer(string peerUid)
        {
            if (string.IsNullOrWhiteSpace(peerUid) || sdlist == null)
                return;

            string trimmed = peerUid.Trim();
            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item &&
                    string.Equals(item.PeerUid, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    item.ClearError();
                }
            }
        }

        public void ClearAllPersistentTunnelErrors()
        {
            if (sdlist == null)
                return;

            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item)
                    item.ClearPersistentError();
            }
        }

        public bool ShowSingleEnabledTunnelError(string message, int durationSeconds = 10)
        {
            if (sdlist == null)
                return false;

            TunnelListItem singleEnabled = null;
            foreach (object raw in sdlist.Items)
            {
                if (raw is TunnelListItem item && item.IsTunnelEnabled)
                {
                    if (singleEnabled != null)
                        return false;
                    singleEnabled = item;
                }
            }

            if (singleEnabled == null)
                return false;

            singleEnabled.ShowError(message, durationSeconds);
            return true;
        }

        public void Relist() // 刷新列表
        {
            tcpnum = 0;
            ListBox listBox = this.FindName("sdlist") as ListBox;
            if (listBox == null)
            {
                Logger.Log("[错误]刷新隧道列表失败：列表控件尚未初始化", "错误");
                return;
            }

            if (sjson == null)
            {
                Logger.Log("[错误]刷新隧道列表失败：配置对象尚未初始化", "错误");
                return;
            }

            sjson.getjson();
            if (sjson.config == null)
            {
                Logger.Log("[错误]刷新隧道列表失败：配置文件为空或无法读取", "错误");
                return;
            }

            UID.Text = LocalUid;
            listBox.Items.Clear();
            iplink.Clear();
            int index = 0;
            if (tunellipse != null)
                tunellipse.Fill = StatusIdleBrush;

            if (sjson.config.Apps != null)
            {
                foreach (userdata.App app in sjson.config.Apps)
                {
                    if (app == null)
                    {
                        Logger.Log("[警告]配置中存在空隧道项，已跳过", "警告");
                        continue;
                    }

                    bool isEnabled = app.Enabled == 1;
                    if (isEnabled && string.Equals(app.Protocol, "tcp", StringComparison.OrdinalIgnoreCase))
                        tcpnum++;

                    string stateKey = (app.Protocol ?? "tcp").ToLowerInvariant() + ":" + app.SrcPort;
                    if (!on && (!state.ContainsKey(stateKey) || state[stateKey] == 0))
                        state[stateKey] = app.Enabled;

                    string iplink_str = "127.0.0.1:" + app.SrcPort;
                    iplink[index] = iplink_str;
                    var resolved = ResolveTunnelStatus(stateKey, isEnabled);
                    if (on && isEnabled && tunnel != null && tunnel.getruning() && tunellipse != null)
                        tunellipse.Fill = resolved.brush;

                    var item = new TunnelListItem();
                    string connectMode = ResolveTunnelConnectMode(stateKey, isEnabled);
                    var mcBadge = ResolveTunnelMcBadge(stateKey, isEnabled);
                    item.Bind(index, app.AppName, app.PeerNode, app.Protocol, app.DstPort, app.SrcPort,
                        iplink_str, isEnabled, resolved.brush, resolved.text, connectMode);
                    item.UpdateMcInfo(mcBadge.badgeText, mcBadge.tooltip);
                    item.SetEditingEnabled(!on);
                    item.EnabledChanged += TunnelItem_EnabledChanged;
                    item.CopyRequested += CopyipLink;
                    item.EditRequested += Edit;
                    item.DeleteRequested += Del;
                    item.MoveRequested += MoveTunnel;
                    index++;
                    listBox.Items.Add(item);
                }
            }

            RefreshTunnelScenesUi();
            UpdateTrayStatus();
        }

        private sealed class TunnelSceneDisplayItem
        {
            public TunnelScene Scene { get; }
            public string DisplayLabel { get; }

            public TunnelSceneDisplayItem(TunnelScene scene)
            {
                Scene = scene;
                int count = scene?.TunnelKeys?.Count ?? 0;
                DisplayLabel = $"{scene?.Name} ({count} 条)";
            }
        }

        private bool _updatingSceneCombo;

        private static string BuildTunnelSceneKey(userdata.App app)
        {
            if (app == null)
                return string.Empty;
            string proto = (app.Protocol ?? "tcp").Trim().ToLowerInvariant();
            string peer = (app.PeerNode ?? string.Empty).Trim().ToLowerInvariant();
            return $"{proto}|{peer}|{app.DstPort}|{app.SrcPort}";
        }

        private HashSet<string> GetEnabledTunnelSceneKeys()
        {
            var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (sjson?.config?.Apps == null)
                return keys;

            foreach (userdata.App app in sjson.config.Apps)
            {
                if (app != null && app.Enabled == 1)
                {
                    string key = BuildTunnelSceneKey(app);
                    if (!string.IsNullOrEmpty(key))
                        keys.Add(key);
                }
            }
            return keys;
        }

        private void RefreshTunnelScenesUi()
        {
            if (TunnelSceneCombo == null || set?.settings == null)
                return;

            var scenes = set.settings.TunnelScenes ?? (set.settings.TunnelScenes = new List<TunnelScene>());
            var enabledKeys = GetEnabledTunnelSceneKeys();
            int totalCount = sjson?.config?.Apps?.Count(a => a != null) ?? 0;

            _updatingSceneCombo = true;
            try
            {
                var items = scenes
                    .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Name))
                    .Select(s => new TunnelSceneDisplayItem(s))
                    .ToList();

                TunnelSceneCombo.ItemsSource = items;

                TunnelSceneDisplayItem matched = null;
                if (enabledKeys.Count > 0)
                {
                    matched = items.FirstOrDefault(item =>
                    {
                        var sceneKeys = new HashSet<string>(
                            (item.Scene.TunnelKeys ?? new List<string>()).Where(k => !string.IsNullOrWhiteSpace(k)),
                            StringComparer.OrdinalIgnoreCase);
                        return sceneKeys.Count > 0 && sceneKeys.SetEquals(enabledKeys);
                    });
                }

                TunnelSceneCombo.SelectedItem = matched;
            }
            finally
            {
                _updatingSceneCombo = false;
            }

            if (DeleteSceneButton != null)
                DeleteSceneButton.IsEnabled = !on && TunnelSceneCombo.SelectedItem != null;

            if (TunnelSceneHintText != null)
            {
                TunnelSceneHintText.Text = totalCount == 0
                    ? "暂无隧道"
                    : $"已启用 {enabledKeys.Count} / {totalCount} 条";
            }
        }

        private void TunnelSceneCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingSceneCombo)
                return;

            if (on)
            {
                MessageBox.Show("程序在运行，禁止切换场景预设！", "警告");
                RefreshTunnelScenesUi();
                return;
            }

            if (!(TunnelSceneCombo.SelectedItem is TunnelSceneDisplayItem selected) || selected.Scene == null)
            {
                if (DeleteSceneButton != null)
                    DeleteSceneButton.IsEnabled = false;
                return;
            }

            if (!sjson.getjson())
            {
                MessageBox.Show("无法读取当前隧道配置，切换场景失败。", "错误");
                RefreshTunnelScenesUi();
                return;
            }

            var targetKeys = new HashSet<string>(
                (selected.Scene.TunnelKeys ?? new List<string>()).Where(k => !string.IsNullOrWhiteSpace(k)),
                StringComparer.OrdinalIgnoreCase);

            var usedLocalEndpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int enabledCount = 0;
            if (sjson.config.Apps != null)
            {
                foreach (userdata.App app in sjson.config.Apps)
                {
                    if (app == null)
                        continue;

                    string sceneKey = BuildTunnelSceneKey(app);
                    if (targetKeys.Contains(sceneKey))
                    {
                        string localKey = (app.Protocol ?? "tcp").ToLowerInvariant() + ":" + app.SrcPort;
                        if (usedLocalEndpoints.Add(localKey))
                        {
                            app.Enabled = 1;
                            enabledCount++;
                        }
                        else
                        {
                            app.Enabled = 0;
                        }
                    }
                    else
                    {
                        app.Enabled = 0;
                    }
                }
            }

            sjson.Save();
            Logger.Log($"[执行] 已切换隧道场景预设：{selected.Scene.Name}（已启用 {enabledCount} 条隧道）");
            Relist();

            if (enabledCount == 0)
                MessageBox.Show($"场景「{selected.Scene.Name}」对应的隧道已不存在或端口已修改，请重新启用所需隧道后覆盖保存。", "提示");
            else if (enabledCount < targetKeys.Count)
                Logger.Log($"[提示] 场景「{selected.Scene.Name}」中有 {targetKeys.Count - enabledCount} 条隧道已删除或存在本地端口冲突，已跳过");
        }

        private void SaveSceneButton_Click(object sender, RoutedEventArgs e)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作！", "警告");
                return;
            }

            if (!sjson.getjson())
            {
                MessageBox.Show("无法读取当前隧道配置。", "错误");
                return;
            }

            var enabledApps = (sjson.config.Apps ?? new List<userdata.App>())
                .Where(a => a != null && a.Enabled == 1)
                .ToList();
            if (enabledApps.Count == 0)
            {
                MessageBox.Show("当前没有已启用的隧道，请先开启需要保存的隧道后再保存场景预设。", "提示");
                return;
            }

            string defaultName = (TunnelSceneCombo?.SelectedItem as TunnelSceneDisplayItem)?.Scene?.Name;
            if (string.IsNullOrWhiteSpace(defaultName))
            {
                string firstName = enabledApps[0].AppName?.Trim();
                defaultName = !string.IsNullOrWhiteSpace(firstName) && firstName != "自定义"
                    ? firstName
                    : "我的联机场景";
            }

            string sceneName = PromptSceneName(defaultName, enabledApps.Count);
            if (string.IsNullOrWhiteSpace(sceneName))
                return;

            var keys = enabledApps
                .Select(BuildTunnelSceneKey)
                .Where(k => !string.IsNullOrEmpty(k))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (set.settings.TunnelScenes == null)
                set.settings.TunnelScenes = new List<TunnelScene>();

            var existing = set.settings.TunnelScenes.FirstOrDefault(s =>
                s != null && string.Equals(s.Name, sceneName, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                existing.Name = sceneName;
                existing.TunnelKeys = keys;
            }
            else
            {
                set.settings.TunnelScenes.Add(new TunnelScene
                {
                    Name = sceneName,
                    TunnelKeys = keys
                });
            }

            set.Write();
            Logger.Log($"[提示] 已保存隧道场景预设「{sceneName}」（包含 {keys.Count} 条隧道）");
            RefreshTunnelScenesUi();
        }

        private void DeleteSceneButton_Click(object sender, RoutedEventArgs e)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作！", "警告");
                return;
            }

            if (!(TunnelSceneCombo?.SelectedItem is TunnelSceneDisplayItem selected) || selected.Scene == null)
                return;

            MessageBoxResult confirm = MessageBox.Show(
                $"确定要删除场景预设「{selected.Scene.Name}」吗？（不会删除隧道列表中的隧道）",
                "删除场景预设",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.OK)
                return;

            set.settings.TunnelScenes?.Remove(selected.Scene);
            set.Write();
            Logger.Log($"[提示] 已删除隧道场景预设「{selected.Scene.Name}」");
            RefreshTunnelScenesUi();
        }

        private string PromptSceneName(string defaultName, int enabledTunnelCount)
        {
            var inputBox = new TextBox
            {
                Text = defaultName ?? string.Empty,
                MinWidth = 300,
                MaxLength = 32,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            inputBox.Loaded += (s, args) =>
            {
                inputBox.Focus();
                inputBox.SelectAll();
            };

            var panel = new StackPanel { Width = 320 };
            panel.Children.Add(new TextBlock
            {
                Text = $"将当前已启用的 {enabledTunnelCount} 条隧道保存为一个场景预设（同名场景将被更新）：",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            panel.Children.Add(inputBox);

            var dialog = new MessageBox
            {
                Owner = this,
                Title = "保存隧道场景预设",
                Caption = "保存隧道场景预设",
                MessageBoxButtons = MessageBoxButton.OKCancel,
                OKButtonText = "保存",
                CancelButtonText = "取消",
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = panel
            };

            if (dialog.ShowDialog() != MessageBoxResult.OK)
                return null;

            string name = (inputBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(name))
            {
                MessageBox.Show("场景名称不能为空。", "提示");
                return null;
            }
            return name;
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作!", "警告");
                return;
            }
            Add Add = new Add();
            Add.Owner = this;
            Add.Topmost = true;
            Add.ShowDialog();
            Relist();
        }

        private void TunnelItem_EnabledChanged(object sender, EventArgs e)
        {
            var item = (TunnelListItem)sender;
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作！操作无效", "警告");
                Relist();
                return;
            }

            if (item.IsTunnelEnabled) sjson.onapp(item.Index);
            else sjson.offapp(item.Index);
            Relist();
        }

        private void Del(object sender, RoutedEventArgs e)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作！操作无效", "警告");
                Relist();
                return;
            }
            MessageBoxResult result = MessageBox.Show(
                "你确定要删除隧道吗，这是不可逆的!",
                "警告",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (result == MessageBoxResult.OK)
            {
                sjson.del(((TunnelListItem)sender).Index);
            }
            else
            {
                return;
            }
            
            Relist();
        }

        private void Edit(object sender, RoutedEventArgs e)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作！操作无效", "警告");
                Relist();
                return;
            }
            int index = ((TunnelListItem)sender).Index;
            edit ed = new edit(index);
            ed.Owner = this;
            ed.Topmost = true;
            ed.ShowDialog();
            Relist();
        }

        private void MoveTunnel(int sourceIndex, int targetIndex)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作！操作无效", "警告");
                Relist();
                return;
            }
            while (sourceIndex < targetIndex) sjson.moveDown(sourceIndex++);
            while (sourceIndex > targetIndex) sjson.moveUp(sourceIndex--);
            Relist();
        }

        private void CopyipLink(object sender, RoutedEventArgs e)
        {
            int index = ((TunnelListItem)sender).Index;
            if (Copy_text(iplink[index]))
            {
                MessageBox.Show("复制成功，可在游戏中使用 ctrl+v 粘贴", "提示");
            }
        }

        private void ResetUID_Button_Click(object sender, RoutedEventArgs e)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作!", "警告");
                return;
            }
            MessageBoxResult result = MessageBox.Show(
                "你确定要重置吗？会导致失去所有已有隧道配置!",
                "警告",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (result == MessageBoxResult.OK)
                ResetNodeUid();
        }

        private void ResetNodeUid()
        {
            sjson.newjson();
            Relist();
            MessageBox.Show("已重置 UID，新的 UID 为：" + LocalUid, "提示");
        }

        private void CopyUID_Button_Click(object sender, RoutedEventArgs e)
        {
            if(Copy_text(LocalUid))
                MessageBox.Show("复制成功", "提示");
        }

        private void Button_Click_1(object sender, RoutedEventArgs e)
        {
            Relist();
        }

        private void CloseAll(object sender, RoutedEventArgs e)
        {
            sjson.Alloff();
            Relist();
        }

        private void Outlist(object sender, RoutedEventArgs e)
        {
            string output = "";
            if (sjson.config.Apps != null)
            {
                foreach (userdata.App app in sjson.config.Apps)
                {
                    if (app.Enabled == 1)
                    {
                        if(output!="")output += ";";
                        output += app.Protocol == "tcp" ? 1 : 2 ;
                        output +=  ":" + app.PeerNode + ":" + app.DstPort + ":" + app.SrcPort;
                    }
                }
                if (output == "")
                {
                    MessageBox.Show("你目前没有启用的隧道，无法导出，请将需要导出的隧道启用", "提示");
                    return;
                }
            }
            else
            {
                MessageBox.Show("你目前没有隧道，无法导出", "提示");
                return;
            }
            string nodeTag = GetExportableNodeTag();
            if (!string.IsNullOrWhiteSpace(nodeTag))
                output += "@" + nodeTag;
            if (Copy_text(output))
            {
                string nodeName = GetSelectedNode()?.Name;
                string tip = string.IsNullOrWhiteSpace(nodeTag)
                    ? "已经将启用的隧道导出为连接码，并已复制，可粘贴保存，复制连接码点击添加左边加号可添加"
                    : $"已经将启用的隧道导出为连接码（已附带节点「{nodeName ?? nodeTag}」标识）并复制，好友导入时可一键同步节点";
                MessageBox.Show(tip, "提示");
            }
        }

        private void Quick_Add(object sender, RoutedEventArgs e)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作！操作无效", "警告");
                Relist();
                return;
            }
            string pastedText = Clipboard.GetText();
            pastedText = pastedText.Replace("\r", "");
            pastedText = pastedText.Replace("\n", "");
            pastedText = pastedText.Replace(" ", "");
            pastedText = pastedText.Replace("：", ":");
            pastedText = pastedText.Replace("；", ";");
            pastedText = pastedText.Replace("＠", "@");
            try
            {
                if (pastedText == "") throw new ArgumentException("无效码");
                var connections = ConnectionParser.ParseConnections(pastedText, out string importedNodeId);
                if (!sjson.getjson()) throw new InvalidOperationException("无法读取当前配置。");
                sjson.PrepareConnections(connections);
                sjson.Save();
                Relist();
                if (!PromptNodeSyncAfterImport(importedNodeId))
                    MessageBox.Show("已将列表状态同步连接码", "提示");
            }
            catch (Exception ex)
            {
                Logger.Log($"无法识别的连接码：{pastedText} - {ex.Message} - {ex.Source} - {ex.StackTrace}");
                MessageBox.Show($"无法识别的连接码：{pastedText} \n请复制连接码后点击\r该功能为一键添加/编辑隧道为连接码隧道，房主可直接编辑发送连接码供连接方使用。 \r\r连接码用法： \r用法 1：\r uid:端口 --> tcp 协议连接码 \r示例：qwertyuioop:25565 \r\r 用法 2：\r<1/2>:uid:端口[:本地端口] --> 1 为 tcp，2 为 udp 本地端口可省略\r示例：1:qwertyuiop:25565:25575 \r多个连接可以用;间隔同时输入，末尾可附带 @节点ID 标识\r复制后直接点击该按钮即可完成添加，后直接启动即可  \r如果确认你复制的符合格式，可尝试点击右边按钮自行添加隧道\r\r {ex.Message}", "错误");
            }
        }

        private bool PromptNodeSyncAfterImport(string importedNodeId)
        {
            var currentNode = GetSelectedNode();
            string currentName = currentNode?.Name ?? "本地自定义配置";

            if (!string.IsNullOrWhiteSpace(importedNodeId))
            {
                if (currentNode != null && string.Equals(currentNode.Id, importedNodeId, StringComparison.OrdinalIgnoreCase))
                    return false;

                var targetNode = FindNodeById(importedNodeId);
                if (targetNode != null)
                {
                    var dialog = new MessageBox
                    {
                        Owner = this,
                        Title = "检测到联机码节点不一致",
                        Caption = "检测到联机码节点不一致",
                        MessageBoxButtons = MessageBoxButton.YesNo,
                        YesButtonText = "立即切换节点",
                        NoButtonText = "保持当前节点",
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Content =
                            "已成功导入联机码。\r\n\r\n" +
                            $"该联机码使用的是「{targetNode.Name}」，与你当前节点「{currentName}」不一致。\r\n" +
                            $"所有参与联机的成员必须使用同一个节点才能互通，是否立即切换为「{targetNode.Name}」？"
                    };
                    if (dialog.ShowDialog() == MessageBoxResult.Yes && SelectNodeInUi(targetNode))
                        Logger.Log($"[提示] 已根据联机码标识自动切换节点为：{targetNode.Name}");
                    return true;
                }

                MessageBox.Show(
                    $"已将列表状态同步连接码。\r\n\r\n注意：该联机码标注的节点（{importedNodeId}）不在当前可用节点列表中，请先在「设置 -> 连接节点」刷新节点或确认系统架构支持。",
                    "节点提示");
                return true;
            }

            if (currentNode?.UsesFastP2pCore == true)
            {
                var defaultOpenP2p = FindDefaultOpenP2pNode();
                if (defaultOpenP2p != null)
                {
                    var dialog = new MessageBox
                    {
                        Owner = this,
                        Title = "检测到可能的核心不一致",
                        Caption = "检测到可能的核心不一致",
                        MessageBoxButtons = MessageBoxButton.YesNo,
                        YesButtonText = "切回默认节点",
                        NoButtonText = "保持 FastP2P",
                        WindowStartupLocation = WindowStartupLocation.CenterOwner,
                        Content =
                            "已成功导入联机码。\r\n\r\n" +
                            $"该联机码未携带 FastP2P 标识（可能来自默认 OpenP2P 节点），而你当前处于「{currentNode.Name}」。\r\n" +
                            $"若房主未开启「双核兼容模式」且未切换到 FastP2P，将无法正常互通。是否立即切回「{defaultOpenP2p.Name}」？"
                    };
                    if (dialog.ShowDialog() == MessageBoxResult.Yes && SelectNodeInUi(defaultOpenP2p))
                        Logger.Log($"[提示] 导入标准联机码后已切换回 OpenP2P 节点：{defaultOpenP2p.Name}");
                    return true;
                }
            }

            return false;
        }
    }
}
