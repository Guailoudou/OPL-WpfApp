using iNKORE.UI.WPF.Modern;
using iNKORE.UI.WPF.Modern.Controls;
using System;
using System.Threading.Tasks;
using System.Windows;
using userdata;
using OPL_WpfApp.easyTier;
using OPL_WpfApp.Utils;
using NotifyIcon = System.Windows.Forms.NotifyIcon;
using MenuItem = System.Windows.Forms.MenuItem;
using MouseButtons = System.Windows.Forms.MouseButtons;
using ContextMenu = System.Windows.Forms.ContextMenu;

namespace OPL_WpfApp
{
    /// <summary>
    /// MainWindow.xaml 的交互逻辑
    /// </summary>
    public partial class MainWindow_opl : Window
    {
        private string runningNodeUid;
        private string LocalUid => runningNodeUid ?? sjson?.config?.Network?.Node;
        json sjson;
        tunnel tunnel = new tunnel();
        private etstart ets;
        set set = new set();
        Net net = new Net();
        private readonly RemoteCatalogService catalogs = new RemoteCatalogService(RemoteFiles.Default);

        private bool _on;
        private bool _eton;
        public bool on
        {
            get => _on;
            set { _on = value; UpdateActionAvailability(); }
        }
        public bool eton
        {
            get => _eton;
            set { _eton = value; UpdateActionAvailability(); }
        }
        public static bool over = true;
        int tcpnum = 0;
        NotifyIcon notifyIcon;
        private MenuItem trayStatusItem;
        private MenuItem trayToggleRunItem;
        private MenuItem trayCopyUidItem;

        public MainWindow_opl(string[] args)
        {
            InitializeComponent();
            Multicast.McStatusChanged += OnMcStatusChanged;
            InitRoomModeUi();
            LoadEasyTierPeers();
            WindowHelper.CenterOnScreen(this);
            Logger logger = new Logger(richOutput);

            sjson = new userdata.json();
            if (sjson.config == null || sjson.config.Network == null)
            {
                Logger.Log("[错误]配置初始化失败，主窗口无法继续加载", "错误");
                return;
            }

            OperatingSystem os = Environment.OSVersion;
            Version vers = os.Version;
            Logger.Log($"[信息] 程序启动，当前版本：{AppVersion.Display}，系统版本：{vers}");
            if (vers.Major <= 6 && vers.Minor <= 1)
            {
                ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;
                Logger.Log("[提示] 当前操作系统版本过低，为防止显示问题已自动切换为黑夜模式");
            }
            else GetTheme();

            updateCheck = UpdateService.Default.CheckAsync(set.settings);
            if (FastP2pSupport.IsSupportedPlatform &&
                (System.IO.File.Exists(FastP2pSupport.ExecutablePath) ||
                 (set.settings.DualCoreHostCompat && !HasEnabledOpenP2pTunnels())))
                _ = PreloadFastP2pCoreAsync();
            var cachedNodes = catalogs.ReadNodes();
            if (cachedNodes != null)
                ShowOpenP2pNodes(cachedNodes);
            _ = LoadSponsorsAsync();

            Relist();
            share.Text = sjson.config.Network.ShareBandwidth.ToString();
            ver.Content = AppVersion.Display;
            AboutVersionText.Text = AppVersion.Display;
            string bgColor = ExtractBackgroundColor(args);
            if (bgColor != null) ColorBlock.SelectColor = new System.Windows.Media.SolidColorBrush(set.ParseColor(bgColor));

            Initialization();

            ets = new etstart(this);
            UpdateActionAvailability();

            this.notifyIcon = new NotifyIcon();
            this.notifyIcon.Text = "OPL 联机工具";
            this.notifyIcon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(System.Windows.Forms.Application.ExecutablePath);
            this.notifyIcon.Visible = true;

            trayStatusItem = new MenuItem("状态：未启动") { Enabled = false };
            trayToggleRunItem = new MenuItem("启动连接");
            trayToggleRunItem.Click += TrayToggleRun_Click;
            trayCopyUidItem = new MenuItem("复制本机 UID");
            trayCopyUidItem.Click += TrayCopyUid_Click;
            MenuItem show = new MenuItem("显示主窗口");
            show.Click += Show;
            MenuItem exit = new MenuItem("退出");
            exit.Click += Close;
            notifyIcon.ContextMenu = new ContextMenu(new[]
            {
                trayStatusItem,
                new MenuItem("-"),
                trayToggleRunItem,
                trayCopyUidItem,
                new MenuItem("-"),
                show,
                exit
            });
            UpdateTrayStatus();

            this.notifyIcon.MouseDoubleClick += (o, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    this.Show(o, e);
                }
            };

            if (set.settings.Auto_open)
            {
                if (ServersCombo.SelectedItem != null || string.IsNullOrEmpty(PreferredNodeId))
                    AutoStartCoreAsync();
                else
                    Logger.Log("[提示] 无法加载曾选节点，本次跳过自动开启；请刷新或重新选择节点");
            }

            _ = RefreshOpenP2pNodes();
        }

        private async void AutoStartCoreAsync()
        {
            var node = ServersCombo.SelectedItem as OpenP2pNode;
            if (node?.UsesFastP2pCore == true)
                await PreloadFastP2pCoreAsync();
            if (!_isWindowClosing && !on && _processGeneration == 0 &&
                node?.Id == (ServersCombo.SelectedItem as OpenP2pNode)?.Id)
                Strapp();
        }

        private void UpdateActionAvailability()
        {
            if (!IsInitialized) return;
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(UpdateActionAvailability));
                return;
            }

            bool canEdit = !on;
            ServersCombo.IsEnabled = canEdit;
            QuickAddButton.IsEnabled = canEdit;
            NewConnectionButton.IsEnabled = canEdit;
            CloseAllButton.IsEnabled = canEdit;
            ExportLogButton.IsEnabled = canEdit;
            ResetProgramButton.IsEnabled = canEdit;
            CreateEasyTierButton.IsEnabled = canEdit;
            JoinEasyTierButton.IsEnabled = canEdit;
            LeaveEasyTierButton.IsEnabled = eton;
            openbutton.IsEnabled = !eton;
            if (TunnelSceneCombo != null) TunnelSceneCombo.IsEnabled = canEdit;
            if (SaveSceneButton != null) SaveSceneButton.IsEnabled = canEdit;
            if (DeleteSceneButton != null) DeleteSceneButton.IsEnabled = canEdit && TunnelSceneCombo?.SelectedItem != null;

            if (!tunnel.getruning())
            {
                tunbutton.IsEnabled = canEdit;
                tunjoinbutton.IsEnabled = canEdit;
            }

            foreach (Controls.TunnelListItem item in sdlist.Items)
                item.SetEditingEnabled(canEdit);

            UpdateTrayStatus();
        }

        private void TrayToggleRun_Click(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isWindowClosing || eton)
                    return;
                Strapp();
            }));
        }

        private void TrayCopyUid_Click(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                string uid = LocalUid;
                if (string.IsNullOrWhiteSpace(uid))
                    return;
                if (Copy_text(uid) && notifyIcon != null)
                {
                    try
                    {
                        notifyIcon.ShowBalloonTip(2000, "OPL 联机工具", "已复制本机 UID：" + uid, System.Windows.Forms.ToolTipIcon.Info);
                    }
                    catch { }
                }
            }));
        }

        private void UpdateTrayStatus()
        {
            if (notifyIcon == null || trayStatusItem == null || trayToggleRunItem == null)
                return;

            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(UpdateTrayStatus));
                return;
            }

            int enabledTunnels = 0;
            int connectedTunnels = 0;
            if (sjson?.config?.Apps != null)
            {
                foreach (userdata.App app in sjson.config.Apps)
                {
                    if (app == null || app.Enabled == 0)
                        continue;
                    enabledTunnels++;
                    string stateKey = (app.Protocol ?? "tcp").ToLowerInvariant() + ":" + app.SrcPort;
                    if (on && state.TryGetValue(stateKey, out int appState) && appState == 2)
                        connectedTunnels++;
                }
            }

            string statusSummary;
            if (eton)
            {
                statusSummary = "EasyTier 组网运行中";
                trayToggleRunItem.Text = "启动连接";
                trayToggleRunItem.Enabled = false;
            }
            else if (on)
            {
                string coreName = _activeCoreIsFastP2p
                    ? "FastP2P"
                    : (_fastP2pCompanionOnline ? "OpenP2P+FastP2P" : "OpenP2P");
                if (fsterto)
                {
                    statusSummary = enabledTunnels > 0
                        ? $"{coreName} 已连接（隧道 {connectedTunnels}/{enabledTunnels}）"
                        : $"{coreName} 服务已连接";
                }
                else
                {
                    statusSummary = enabledTunnels > 0
                        ? $"{coreName} 连接中（隧道 {connectedTunnels}/{enabledTunnels}）"
                        : $"{coreName} 正在连接…";
                }
                trayToggleRunItem.Text = "停止连接";
                trayToggleRunItem.Enabled = true;
            }
            else
            {
                statusSummary = enabledTunnels > 0
                    ? $"未启动（已启用 {enabledTunnels} 条隧道）"
                    : "未启动";
                trayToggleRunItem.Text = "启动连接";
                trayToggleRunItem.Enabled = true;
            }

            trayStatusItem.Text = "状态：" + statusSummary;
            if (trayCopyUidItem != null)
                trayCopyUidItem.Enabled = !string.IsNullOrWhiteSpace(LocalUid);

            string tooltip = $"OPL 联机工具 - {statusSummary}";
            if (tooltip.Length > 63)
                tooltip = tooltip.Substring(0, 62) + "…";
            try
            {
                notifyIcon.Text = tooltip;
            }
            catch { }
        }
    }
}
