using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using iNKORE.UI.WPF.Modern.Controls;
using userdata;
using OPL_WpfApp.Utils;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace OPL_WpfApp
{
    /// <summary>
    /// 网络与隧道操作
    /// </summary>
    public partial class MainWindow_opl : Window
    {
        private int virtualNetworkId;

        private void Opentun(object sender, RoutedEventArgs e) => ToggleVirtualNetwork(true);
        private void jointun(object sender, RoutedEventArgs e) => ToggleVirtualNetwork(false);

        private void ToggleVirtualNetwork(bool host)
        {
            if (tunnel.getruning())
            {
                Strapp();
                return;
            }
            if (on)
            {
                MessageBox.Show("请先关闭正在运行的隧道。", "提示");
                return;
            }
            int id = 1;
            if (!host && (!int.TryParse(tunip.Text, out id) || id < 2))
            {
                MessageBox.Show("组网成员 ID 必须是大于等于 2 的整数。", "提示");
                return;
            }
            Strapp(networkId: id);
        }

        private userdata.App PrepareVirtualNetwork(int id, bool restarting)
        {
            if (id == 1)
            {
                if (!int.TryParse(tunport.Text, out int port) || port < 1 || port > 65535)
                    throw new ArgumentException("组网端口应在 1 到 65535 之间。");
                sjson.PrepareConnections(new List<ConnectionInfo>());
                return new userdata.App { SrcPort = port };
            }
            if (!restarting)
                sjson.PrepareConnections(ConnectionParser.ParseConnections(tunlink.Text.Replace(" ", "")));
            var udp = sjson.config.Apps.Find(a => a != null && a.Enabled != 0 && a.Protocol == "udp");
            if (udp == null) throw new ArgumentException("请填写房主提供的 UDP 组网连接码。");
            return udp;
        }

        private void ShowVirtualNetwork(int id, int port, bool restarting)
        {
            tunbutton.IsEnabled = id == 1;
            tunjoinbutton.IsEnabled = id != 1;
            if (id == 1) tunbutton.Content = "关闭网络";
            else tunjoinbutton.Content = "断开连接";
            iptext.Text = $"10.0.23.{id}";
            if (id != 1) return;

            bool portChanged = tunport.Text != port.ToString();
            tunport.Text = port.ToString();
            string linkcode = $"2:{LocalUid}:{port}:{port}";
            if ((!restarting || portChanged) && Copy_text(linkcode))
                MessageBox.Show($"复制成功：连接码 {linkcode} \n请将该内容粘贴给要进行组网的人添加", "提示");
        }

        private void copytunip(object sender, RoutedEventArgs e)
        {
            if (Copy_text(iptext.Text))
                MessageBox.Show($"复制成功： {iptext.Text} ", "提示");
        }

        private void crearEtNet(object sender, RoutedEventArgs e)
        {
            StartEasyTier(LocalUid, true);
        }

        private void joinEtNet(object sender, RoutedEventArgs e)
        {
            if (etNetText.Text == "")
            {
                MessageBox.Show("请输入连接码或创建房间", "提示");
                return;
            }
            StartEasyTier(etNetText.Text);
        }

        private sealed class EasyTierPeerItem
        {
            public EasyTierPeerItem(string address, bool isDefault)
            {
                Address = address;
                IsDefault = isDefault;
            }

            public string Address { get; }
            public bool IsDefault { get; }
            public Visibility DefaultBadgeVisibility => IsDefault ? Visibility.Visible : Visibility.Collapsed;
            public Visibility DeleteButtonVisibility => IsDefault ? Visibility.Collapsed : Visibility.Visible;
            public Thickness ChipPadding => IsDefault ? new Thickness(8, 3, 6, 3) : new Thickness(8, 3, 3, 3);
        }

        private void LoadEasyTierPeers()
        {
            EasyTierPeersList.Items.Clear();
            bool hadDefault = false;

            EasyTierPeersList.Items.Add(new EasyTierPeerItem(settings.DefaultEasyTierPeer, isDefault: true));

            if (set.settings.EasyTierPeers != null)
            {
                foreach (string raw in set.settings.EasyTierPeers)
                {
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;
                    string peer = raw.Trim().TrimEnd('/');
                    if (string.Equals(peer, settings.DefaultEasyTierPeer, StringComparison.OrdinalIgnoreCase))
                    {
                        hadDefault = true;
                        continue;
                    }
                    if (!EasyTierPeersList.Items.Cast<EasyTierPeerItem>().Any(item =>
                        string.Equals(item.Address, peer, StringComparison.OrdinalIgnoreCase)))
                    {
                        EasyTierPeersList.Items.Add(new EasyTierPeerItem(peer, isDefault: false));
                    }
                }
            }

            if (!hadDefault)
                SaveEasyTierPeers();
        }

        private void StartEasyTier(string networkName,bool isCreate = false)
        {
            if (!TryNormalizeEasyTierPeers(string.Join(",", EasyTierPeersList.Items.Cast<EasyTierPeerItem>().Select(i => i.Address)), out string peers))
            {
                MessageBox.Show("请至少添加一个有效的 tcp:// 或 udp:// 节点地址。", "提示");
                return;
            }
            ets?.setlinkname(networkName);
            newetuid.Text = networkName;
            ets?.Open(peers,isCreate);
        }

        private void AddEasyTierPeer_Click(object sender, RoutedEventArgs e)
        {
            if (!TryNormalizeEasyTierPeers(EasyTierPeerInput.Text, out string peers))
            {
                MessageBox.Show("请输入有效的 tcp:// 或 udp:// 节点地址。", "提示");
                return;
            }
            foreach (string peer in peers.Split(','))
                if (!EasyTierPeersList.Items.Cast<EasyTierPeerItem>().Any(item => string.Equals(item.Address, peer, StringComparison.OrdinalIgnoreCase)))
                    EasyTierPeersList.Items.Add(new EasyTierPeerItem(peer, isDefault: false));
            SaveEasyTierPeers();
            EasyTierPeerInput.Clear();
            EasyTierPeerInput.Focus();
        }

        private void RemoveEasyTierPeer_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is EasyTierPeerItem item && !item.IsDefault)
            {
                EasyTierPeersList.Items.Remove(item);
                SaveEasyTierPeers();
            }
        }

        private void SaveEasyTierPeers()
        {
            set.settings.EasyTierPeers = EasyTierPeersList.Items.Cast<EasyTierPeerItem>().Select(i => i.Address).ToList();
            set.Write();
        }

        private void EasyTierPeerInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            AddEasyTierPeer_Click(sender, e);
            e.Handled = true;
        }

        internal static bool TryNormalizeEasyTierPeers(string input, out string peers)
        {
            var nodes = new List<string>();
            foreach (string raw in (input ?? "").Split(new[] { ',', ';', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries))
            {
                string node = raw.Trim().TrimEnd('/');
                if (!Uri.TryCreate(node, UriKind.Absolute, out Uri uri) ||
                    (uri.Scheme != "tcp" && uri.Scheme != "udp") ||
                    string.IsNullOrWhiteSpace(uri.Host) || uri.Port < 1 || uri.Port > 65535)
                {
                    peers = null;
                    return false;
                }
                if (!nodes.Exists(value => string.Equals(value, node, StringComparison.OrdinalIgnoreCase)))
                    nodes.Add(node);
            }
            peers = string.Join(",", nodes);
            return nodes.Count > 0;
        }

        private void leaveEtNet(object sender, RoutedEventArgs e)
        {
            ets?.Stop();
            newetuid.Text = "未连接";
        }

        private void EThelp(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start("https://blog.gldhn.top/2026/07/02/opl_zw2/");
            }
            catch (Exception ex) { Logger.Log($"[错误]打开 EasyTier 帮助失败：{ex.Message}"); }
        }

        private bool applyingNodeCatalog;
        private string lastStartedNodeId;
        private string PreferredNodeId => string.IsNullOrEmpty(set.settings.OpenP2pNodeId)
            ? lastStartedNodeId : set.settings.OpenP2pNodeId;

        private async void RefreshNodesButton_Click(object sender, RoutedEventArgs e) => await RefreshOpenP2pNodes();

        private async Task RefreshOpenP2pNodes()
        {
            if (sjson?.config?.Network == null)
                return;

            RefreshNodesButton.IsEnabled = false;
            try
            {
                var catalog = await catalogs.RefreshNodesAsync();
                if (catalog != null)
                    ShowOpenP2pNodes(catalog);
                else if (ServersCombo.Items.Count == 0)
                    NodesStatusText.Text = string.IsNullOrEmpty(PreferredNodeId)
                        ? "无法获取推荐节点；可继续使用本地配置。"
                        : "无法加载曾选节点，请联网刷新后再试。";
            }
            finally
            {
                RefreshNodesButton.IsEnabled = true;
            }
        }

        private void ShowOpenP2pNodes(NodeCatalog catalog)
        {
            string preferred = PreferredNodeId;
            string configuredHost = sjson.config.Network.ServerHost;
            bool allowDefault = !on && (string.IsNullOrEmpty(configuredHost) ||
                string.Equals(configuredHost.TrimEnd('.'), json.DefaultServerHost, StringComparison.OrdinalIgnoreCase));

            var displayNodes = new List<OpenP2pNode>(catalog.Nodes);
            OpenP2pNode fastP2pNode = null;
            if (FastP2pSupport.IsSupportedPlatform &&
                !displayNodes.Any(n => string.Equals(n.Id, FastP2pSupport.NodeId, StringComparison.OrdinalIgnoreCase)))
            {
                fastP2pNode = FastP2pSupport.CreateExperimentalNode();
                displayNodes.Add(fastP2pNode);
            }

            OpenP2pNode selected = string.Equals(preferred, FastP2pSupport.NodeId, StringComparison.OrdinalIgnoreCase) && fastP2pNode != null
                ? fastP2pNode
                : catalog.Select(preferred, configuredHost, allowDefault);

            applyingNodeCatalog = true;
            try
            {
                ServersCombo.ItemsSource = displayNodes;
                ServersCombo.SelectedItem = selected;
            }
            finally
            {
                applyingNodeCatalog = false;
            }

            NodesStatusText.Text = GetNodeSelectionStatusText(selected, preferred);
            if (selected != null && selected.UsesFastP2pCore)
                _ = PreloadFastP2pCoreAsync();
        }

        private static string GetNodeSelectionStatusText(OpenP2pNode selected, string preferred)
        {
            if (selected != null)
            {
                if (selected.UsesFastP2pCore)
                {
                    if (File.Exists(FastP2pSupport.ExecutablePath))
                        return "实验节点：FastP2P 核心已就绪，启动时将自动转化配置，联机双方均须选择此节点。";
                    return "实验节点：正在后台下载 FastP2P 核心，请稍候…（联机双方均须选择此节点）";
                }
                return "";
            }
            return !string.IsNullOrEmpty(preferred)
                ? "此前选择的节点已不在推荐列表中。现有连接不受影响；下次启动前请重新选择。"
                : "未选择推荐节点；可继续使用本地配置。";
        }

        private async Task PreloadFastP2pCoreAsync()
        {
            if (!FastP2pSupport.IsSupportedPlatform || _activeCoreIsFastP2p || _fastP2pCompanionProcess != null || _isWindowClosing)
                return;

            if (ServersCombo.SelectedItem is OpenP2pNode selected && selected.UsesFastP2pCore)
                NodesStatusText.Text = "实验节点：正在检查或下载 FastP2P 核心…";
            try
            {
                if (fastP2pCoreDownload.IsCompleted)
                    fastP2pCoreDownload = FastP2pSupport.EnsureCoreAsync(updateCheck, set.settings.Auto_upop);
                await fastP2pCoreDownload;
            }
            catch (Exception ex) { Logger.Log("[警告] FastP2P 更新失败：" + ex.Message); }

            await Dispatcher.InvokeAsync(() =>
            {
                if (ServersCombo.SelectedItem is OpenP2pNode current && current.UsesFastP2pCore)
                {
                    NodesStatusText.Text = File.Exists(FastP2pSupport.ExecutablePath)
                        ? "实验节点：FastP2P 核心已就绪，启动时将自动转化配置，联机双方均须选择此节点。"
                        : "实验节点：FastP2P 核心下载失败，请检查网络后点击启动重试。";
                }
            });
        }

        private void ServersCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (applyingNodeCatalog || on || !(ServersCombo.SelectedItem is OpenP2pNode selected))
                return;

            set.settings.OpenP2pNodeId = selected.Id;
            NodesStatusText.Text = GetNodeSelectionStatusText(selected, selected.Id);
            if (selected.UsesFastP2pCore)
                _ = PreloadFastP2pCoreAsync();
            try
            {
                set.Write();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.Log("[警告] 无法保存节点选择，仅在本次运行生效");
            }
        }

        private OpenP2pNode GetSelectedNode() => ServersCombo?.SelectedItem as OpenP2pNode;

        private IEnumerable<OpenP2pNode> GetAvailableNodes()
        {
            if (ServersCombo?.ItemsSource is IEnumerable<OpenP2pNode> nodes)
                return nodes;
            return Enumerable.Empty<OpenP2pNode>();
        }

        private OpenP2pNode FindNodeById(string nodeId)
        {
            if (string.IsNullOrWhiteSpace(nodeId))
                return null;

            string trimmed = nodeId.Trim();
            return GetAvailableNodes().FirstOrDefault(n =>
                n != null && string.Equals(n.Id, trimmed, StringComparison.OrdinalIgnoreCase));
        }

        private OpenP2pNode FindDefaultOpenP2pNode()
        {
            var cached = catalogs.ReadNodes();
            if (cached != null && !string.IsNullOrWhiteSpace(cached.DefaultNodeId))
            {
                var byDefaultId = FindNodeById(cached.DefaultNodeId);
                if (byDefaultId != null && !byDefaultId.UsesFastP2pCore)
                    return byDefaultId;
            }

            return GetAvailableNodes().FirstOrDefault(n => n != null && !n.UsesFastP2pCore && !n.UsesLegacyCore)
                ?? GetAvailableNodes().FirstOrDefault(n => n != null && !n.UsesFastP2pCore);
        }

        private OpenP2pNode FindBackupOpenP2pNode()
        {
            var current = GetSelectedNode();
            var candidates = GetAvailableNodes()
                .Where(n => n != null && !n.UsesFastP2pCore &&
                            (current == null || !string.Equals(n.Id, current.Id, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            return candidates.FirstOrDefault(n => !n.UsesLegacyCore) ?? candidates.FirstOrDefault();
        }

        private OpenP2pNode FindPreferredFallbackNode()
        {
            var current = GetSelectedNode();
            if (FastP2pSupport.IsSupportedPlatform && current?.UsesFastP2pCore != true)
            {
                var fastP2p = FindNodeById(FastP2pSupport.NodeId);
                if (fastP2p != null)
                    return fastP2p;
            }
            return FindBackupOpenP2pNode();
        }

        private string GetExportableNodeTag()
        {
            var selected = GetSelectedNode();
            if (selected == null || string.IsNullOrWhiteSpace(selected.Id))
                return null;

            if (selected.UsesFastP2pCore)
                return selected.Id;

            var defaultNode = FindDefaultOpenP2pNode();
            if (defaultNode != null && string.Equals(selected.Id, defaultNode.Id, StringComparison.OrdinalIgnoreCase))
                return null;

            return selected.Id;
        }

        private bool SelectNodeInUi(OpenP2pNode targetNode)
        {
            if (targetNode == null || on)
                return false;

            var matched = FindNodeById(targetNode.Id);
            if (matched == null)
                return false;

            ServersCombo.SelectedItem = matched;
            return true;
        }

        private async Task SwitchToNodeAndRestartAsync(OpenP2pNode targetNode, bool restartAfterSwitch = true)
        {
            if (targetNode == null || _isWindowClosing)
                return;

            if (on || (process != null && !process.HasExited))
                StopOpenP2pProcess(intentional: true);

            if (!SelectNodeInUi(targetNode))
                return;

            Logger.Log($"[提示] 已一键切换连接节点为：{targetNode.Name}");
            if (!restartAfterSwitch)
                return;

            if (targetNode.UsesFastP2pCore)
            {
                if (!File.Exists(FastP2pSupport.ExecutablePath) || !fastP2pCoreDownload.IsCompleted)
                {
                    Logger.Log("[提示] 正在准备 FastP2P 核心，完成后将自动启动…");
                    if (!File.Exists(FastP2pSupport.ExecutablePath) && fastP2pCoreDownload.IsCompleted)
                        updateCheck = UpdateService.Default.CheckAsync(set.settings, fastP2pOnly: true);
                    await PreloadFastP2pCoreAsync();
                }

                if (_isWindowClosing || on || eton)
                    return;
                if (!string.Equals(GetSelectedNode()?.Id, targetNode.Id, StringComparison.OrdinalIgnoreCase))
                    return;
                if (!File.Exists(FastP2pSupport.ExecutablePath))
                {
                    MessageBox.Show("已切换为 FastP2P 实验节点，但核心下载未完成，请稍后手动点击「启动」重试。", "提示");
                    return;
                }
            }

            // 避免触发 1s 防抖拦截
            OpenDate = DateTime.MinValue;
            Strapp();
        }
    }
}
