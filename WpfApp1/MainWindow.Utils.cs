using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using iNKORE.UI.WPF.Modern.Controls;
using OPL_WpfApp.Utils;
using OPL_WpfApp.cs;
using userdata;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace OPL_WpfApp
{
    /// <summary>
    /// 工具方法
    /// </summary>
    public partial class MainWindow_opl : Window
    {
        private void share_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
            string sshare = share.Text;
            int shares;
            try
            {
                shares = int.Parse(sshare.Replace(" ", ""));
            }
            catch {
                MessageBox.Show("错误的输入", "错误");
                share.Text = sjson.config.Network.ShareBandwidth.ToString();
                return;
            }
            sjson.Setshare(shares);
        }

        public void DerLog(bool oon =true)
        {
            DateTime Date = DateTime.Now;
            string zipFilePath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "log-pack-"+Date.ToString("yyyyMMdd-HHmmssfff") +".zip");
            string packoplog = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin","bin","log","openp2p.log");
            string packopllog = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "bin", "log", "opl.log");
            string newpackopllog = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "log", "opl.log");
            string newpackoplog = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "log", "openp2p.log");
            string configfile = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin", "config.json");
            try
            {
                using (var archive = ZipFile.Open(zipFilePath, ZipArchiveMode.Create))
                {
                    if (File.Exists(packopllog))
                        archive.CreateEntryFromFile(packopllog, System.IO.Path.Combine("old",System.IO.Path.GetFileName(packopllog)));
                    if (File.Exists(packoplog))
                        archive.CreateEntryFromFile(packoplog, System.IO.Path.Combine("old", System.IO.Path.GetFileName(packoplog)));
                    if (File.Exists(configfile))
                        archive.CreateEntryFromFile(configfile, System.IO.Path.GetFileName(configfile));
                    if (File.Exists(newpackopllog))
                        archive.CreateEntryFromFile(newpackopllog, System.IO.Path.GetFileName(newpackopllog));
                    if (File.Exists(newpackoplog))
                        archive.CreateEntryFromFile(newpackoplog, System.IO.Path.GetFileName(newpackoplog));
                    if (File.Exists(FastP2pSupport.LogFilePath))
                        archive.CreateEntryFromFile(FastP2pSupport.LogFilePath, System.IO.Path.GetFileName(FastP2pSupport.LogFilePath));
                    if (File.Exists(FastP2pSupport.RotatedLogFilePath))
                        archive.CreateEntryFromFile(FastP2pSupport.RotatedLogFilePath, System.IO.Path.GetFileName(FastP2pSupport.RotatedLogFilePath));
                    if (File.Exists(FastP2pSupport.ConfigPath))
                        archive.CreateEntryFromFile(FastP2pSupport.ConfigPath, System.IO.Path.GetFileName(FastP2pSupport.ConfigPath));
                    if (File.Exists(FastP2pSupport.HostCompanionConfigPath))
                        archive.CreateEntryFromFile(FastP2pSupport.HostCompanionConfigPath, System.IO.Path.GetFileName(FastP2pSupport.HostCompanionConfigPath));
                }
            }catch (Exception e)
            {
                Logger.Log("[错误] 日志打包出错，错误信息：" + e.Message);
                MessageBox.Show("日志打包出错，错误信息：" + e.Message, "错误");
            }
                
            Logger.Log("[提示] 日志已打包完毕，路径为："+zipFilePath);
            if (oon)
            {
                MessageBox.Show("日志已打包完毕，路径为：" + zipFilePath + "\n即将自动打开根目录文件夹", "提示");
                try
                {
                    Process.Start("explorer.exe", zipFilePath + ",/select");
                }
                catch { }
            }
        }

        private void ExportLog(object sender, RoutedEventArgs e)
        {
            if (on)
            {
                MessageBox.Show("程序在运行，禁止操作!", "警告");
                return;
            }
            DerLog();
        }

        private void CopyLog_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(richOutput.Text))
            {
                MessageBox.Show("当前没有可复制的日志内容", "提示");
                return;
            }
            if (Copy_text(richOutput.Text))
                MessageBox.Show("运行日志已复制到剪贴板", "提示");
        }

        private void AutoScrollLogCheck_Changed(object sender, RoutedEventArgs e)
        {
            if (AutoScrollLogCheck != null)
                Logger.SetAutoScroll(AutoScrollLogCheck.IsChecked == true);
        }

        private void OpenQQGroup(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start("https://qm.qq.com/q/3RkVoRjBx0");
            }
            catch { }
        }

        private void OpenMe(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start("https://space.bilibili.com/496960407");
            }
            catch { }
        }

        private void OpenGit(object sender, RoutedEventArgs e)
        {
            OpenExternalUrl("https://github.com/Guailoudou/OPL-WpfApp");
        }

        private void OpenAfdian_Click(object sender, RoutedEventArgs e)
        {
            OpenExternalUrl("https://afdian.com/@guailoudou");
        }

        private void OpenCreditLink_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement element && element.Tag is string url)
                OpenExternalUrl(url);
        }

        private static void OpenExternalUrl(string url)
        {
            try
            {
                if (Uri.TryCreate(url, UriKind.Absolute, out Uri uri) &&
                    (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
            }
            catch { }
        }

        private void OpenReleaseNotes_Click(object sender, RoutedEventArgs e)
        {
            OpenReleaseNotesDialog(isPostUpdate: false);
        }

        private void OpenNetworkDiagnostics_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new minui.NetworkDiagnosticsWindow(BuildDiagnosticContext)
            {
                Owner = this
            };
            dialog.ShowDialog();
        }

        private bool _toolboxQuerying;

        private void AboutSubTab_Checked(object sender, RoutedEventArgs e)
        {
            if (AboutSponsorsTabContent == null || AboutToolboxTabContent == null)
                return;

            bool showToolbox = AboutToolboxTabButton?.IsChecked == true;
            AboutSponsorsTabContent.Visibility = showToolbox ? Visibility.Collapsed : Visibility.Visible;
            AboutToolboxTabContent.Visibility = showToolbox ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void ToolboxQueryServer_Click(object sender, RoutedEventArgs e)
        {
            await QueryToolboxServerStatusAsync();
        }

        private async void ToolboxServerInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                await QueryToolboxServerStatusAsync();
            }
        }

        private async Task QueryToolboxServerStatusAsync()
        {
            if (_toolboxQuerying)
                return;

            string rawHost = (ToolboxServerHostInput?.Text ?? string.Empty).Trim();
            string rawPort = (ToolboxServerPortInput?.Text ?? string.Empty).Trim();

            if (string.IsNullOrWhiteSpace(rawHost))
            {
                ShowToolboxStatusError("请输入服务器 IP 或域名");
                return;
            }

            // 支持直接在地址框输入 host:port（不含 IPv6 多冒号或处理 [ipv6]:port）
            if (rawHost.StartsWith("[", StringComparison.Ordinal))
            {
                int closeIdx = rawHost.IndexOf(']');
                if (closeIdx > 1)
                {
                    string after = rawHost.Substring(closeIdx + 1);
                    rawHost = rawHost.Substring(1, closeIdx - 1);
                    if (after.StartsWith(":", StringComparison.Ordinal) && after.Length > 1)
                    {
                        rawPort = after.Substring(1).Trim();
                        ToolboxServerHostInput.Text = rawHost;
                        ToolboxServerPortInput.Text = rawPort;
                    }
                }
            }
            else if (rawHost.Count(c => c == ':') == 1)
            {
                int colon = rawHost.IndexOf(':');
                string parsedHost = rawHost.Substring(0, colon).Trim();
                string parsedPort = rawHost.Substring(colon + 1).Trim();
                if (!string.IsNullOrEmpty(parsedHost) && int.TryParse(parsedPort, out int p) && p >= 1 && p <= 65535)
                {
                    rawHost = parsedHost;
                    rawPort = parsedPort;
                    ToolboxServerHostInput.Text = rawHost;
                    ToolboxServerPortInput.Text = rawPort;
                }
            }

            if (string.IsNullOrWhiteSpace(rawPort))
            {
                rawPort = "25565";
                ToolboxServerPortInput.Text = rawPort;
            }

            if (!int.TryParse(rawPort, out int port) || port < 1 || port > 65535)
            {
                ShowToolboxStatusError("端口号必须是 1 ~ 65535 之间的整数");
                return;
            }

            _toolboxQuerying = true;
            ToolboxQueryServerButton.IsEnabled = false;
            ToolboxQueryServerButtonText.Text = "查询中…";
            ShowToolboxStatusLoading($"{rawHost}:{port}");

            try
            {
                Multicast.ServerStatusResult res = await Multicast.ProbeServerStatusAsync(rawHost, port, 5000);
                RenderToolboxServerResult(res);
            }
            catch (Exception ex)
            {
                ShowToolboxStatusError("查询异常：" + ex.Message);
            }
            finally
            {
                _toolboxQuerying = false;
                ToolboxQueryServerButton.IsEnabled = true;
                ToolboxQueryServerButtonText.Text = "查询状态";
            }
        }

        private void ShowToolboxStatusLoading(string endpoint)
        {
            ToolboxServerResultBorder.Visibility = Visibility.Visible;
            ToolboxServerIconFrame.Visibility = Visibility.Collapsed;
            ToolboxServerIconImage.Source = null;
            ToolboxStatusBadge.Background = new SolidColorBrush(Color.FromArgb(0x24, 0x3B, 0x82, 0xF6));
            ToolboxStatusBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6));
            ToolboxStatusBadgeText.Text = "探测中";
            ToolboxServerTitleText.Text = endpoint;
            ToolboxServerLatencyText.Text = "正在连接并探测服务器状态…";
            ToolboxServerMetaText.Visibility = Visibility.Collapsed;
            ToolboxServerMotdText.Visibility = Visibility.Collapsed;
            ToolboxServerPlayersText.Visibility = Visibility.Collapsed;
        }

        private void ShowToolboxStatusError(string message)
        {
            ToolboxServerResultBorder.Visibility = Visibility.Visible;
            ToolboxServerIconFrame.Visibility = Visibility.Collapsed;
            ToolboxServerIconImage.Source = null;
            ToolboxStatusBadge.Background = new SolidColorBrush(Color.FromArgb(0x26, 0xEF, 0x44, 0x44));
            ToolboxStatusBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0xEF, 0x44, 0x44));
            ToolboxStatusBadgeText.Text = "无法连接";
            ToolboxServerTitleText.Text = "查询失败";
            ToolboxServerLatencyText.Text = string.Empty;
            ToolboxServerMetaText.Text = message;
            ToolboxServerMetaText.Visibility = Visibility.Visible;
            ToolboxServerMotdText.Visibility = Visibility.Collapsed;
            ToolboxServerPlayersText.Visibility = Visibility.Collapsed;
        }

        private void RenderToolboxServerResult(Multicast.ServerStatusResult res)
        {
            ToolboxServerResultBorder.Visibility = Visibility.Visible;
            ToolboxServerIconFrame.Visibility = Visibility.Collapsed;
            ToolboxServerIconImage.Source = null;

            string endpoint = $"{res.Host}:{res.Port}";
            if (!res.TcpReachable)
            {
                ShowToolboxStatusError(res.ErrorMessage ?? "目标服务器不可达或连接超时。");
                ToolboxServerTitleText.Text = endpoint;
                return;
            }

            ToolboxStatusBadge.Background = new SolidColorBrush(Color.FromArgb(0x24, 0x10, 0xB9, 0x81));
            ToolboxStatusBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(0x10, 0xB9, 0x81));
            ToolboxServerTitleText.Text = endpoint;
            ToolboxServerLatencyText.Text = $"延迟 {res.LatencyMs} ms";

            if (res.IsMinecraft)
            {
                ToolboxStatusBadgeText.Text = "MC 在线";

                var metaParts = new List<string>();
                if (!string.IsNullOrWhiteSpace(res.VersionName))
                {
                    string ver = res.ProtocolVersion.HasValue
                        ? $"版本：{res.VersionName}（协议 {res.ProtocolVersion.Value}）"
                        : $"版本：{res.VersionName}";
                    metaParts.Add(ver);
                }
                if (res.PlayersOnline.HasValue)
                {
                    string players = res.PlayersMax.HasValue && res.PlayersMax.Value > 0
                        ? $"在线人数：{res.PlayersOnline.Value}/{res.PlayersMax.Value}"
                        : $"在线人数：{res.PlayersOnline.Value}";
                    metaParts.Add(players);
                }

                ToolboxServerMetaText.Text = metaParts.Count > 0 ? string.Join("   |   ", metaParts) : "Minecraft Java 服务端在线";
                ToolboxServerMetaText.Visibility = Visibility.Visible;

                if (!string.IsNullOrWhiteSpace(res.MotdText))
                {
                    ToolboxServerMotdText.Text = res.MotdText;
                    ToolboxServerMotdText.Visibility = Visibility.Visible;
                }
                else
                {
                    ToolboxServerMotdText.Visibility = Visibility.Collapsed;
                }

                if (res.SamplePlayers != null && res.SamplePlayers.Count > 0)
                {
                    ToolboxServerPlayersText.Text = "在线玩家样本：" + string.Join("、", res.SamplePlayers);
                    ToolboxServerPlayersText.Visibility = Visibility.Visible;
                }
                else
                {
                    ToolboxServerPlayersText.Visibility = Visibility.Collapsed;
                }

                if (!string.IsNullOrWhiteSpace(res.FaviconBase64))
                {
                    try
                    {
                        byte[] bytes = Convert.FromBase64String(res.FaviconBase64);
                        using (var ms = new MemoryStream(bytes))
                        {
                            var bmp = new BitmapImage();
                            bmp.BeginInit();
                            bmp.CacheOption = BitmapCacheOption.OnLoad;
                            bmp.StreamSource = ms;
                            bmp.EndInit();
                            bmp.Freeze();
                            ToolboxServerIconImage.Source = bmp;
                            ToolboxServerIconFrame.Visibility = Visibility.Visible;
                        }
                    }
                    catch { }
                }
            }
            else
            {
                ToolboxStatusBadgeText.Text = "端口开放";
                ToolboxServerMetaText.Text = "TCP 端口连通正常，但未返回 Minecraft Java SLP 信息（可能是其他游戏服务或普通 TCP 端口）。";
                ToolboxServerMetaText.Visibility = Visibility.Visible;
                ToolboxServerMotdText.Visibility = Visibility.Collapsed;
                ToolboxServerPlayersText.Visibility = Visibility.Collapsed;
            }
        }

        private DiagnosticContext BuildDiagnosticContext()
        {
            var nodes = new List<OpenP2pNode>();
            if (ServersCombo?.ItemsSource is IEnumerable<OpenP2pNode> source)
                nodes.AddRange(source);

            int connectedCount = on ? state.Values.Count(v => v == 2) : 0;

            return new DiagnosticContext
            {
                LocalUid = LocalUid,
                SelectedNode = GetSelectedNode(),
                AvailableNodes = nodes,
                CurrentConfig = sjson?.config,
                IsServiceRunning = on,
                IsEasyTierRunning = eton,
                ConnectedTunnelCount = connectedCount
            };
        }

        private void OpenReleaseNotesDialog(bool isPostUpdate)
        {
            var dialog = new minui.ReleaseNotesWindow(catalogs, isPostUpdate)
            {
                Owner = this
            };
            dialog.ShowDialog();
        }

        private async Task RunPostStartupChecksAsync()
        {
            MaybeShowPostUpdateReleaseNotes();
            await CheckAndShowNewNotices();
        }

        private void MaybeShowPostUpdateReleaseNotes()
        {
            string current = AppVersion.Current;
            string last = set.settings.LastLaunchedVersion;
            if (string.Equals(last, current, StringComparison.Ordinal))
                return;

            Version currentParsed = AppVersion.Parsed;
            Version lastParsed = AppVersion.ParseSemVer(last);
            bool isUpgrade = (lastParsed != null && currentParsed > lastParsed)
                || (string.IsNullOrEmpty(last) && App.HadExistingSettingsOnStartup);

            set.settings.LastLaunchedVersion = current;
            set.Write();

            if (isUpgrade)
                OpenReleaseNotesDialog(isPostUpdate: true);
        }

        private async void RefreshSponsors_Click(object sender, RoutedEventArgs e)
        {
            await LoadSponsorsAsync();
        }

        private async Task LoadSponsorsAsync()
        {
            if (RefreshSponsorsButton != null)
                RefreshSponsorsButton.IsEnabled = false;
            if (SponsorsItemsControl != null && (SponsorsItemsControl.ItemsSource == null || SponsorsItemsControl.Items.Count == 0))
            {
                SponsorsStatusText.Text = "正在获取赞助名单…";
                SponsorsStatusPanel.Visibility = Visibility.Visible;
            }

            try
            {
                IReadOnlyList<SponsorEntry> sponsors = await catalogs.ReadSponsorsAsync();
                if (sponsors != null && sponsors.Count > 0)
                {
                    var viewItems = new List<SponsorDisplayItem>(sponsors.Count);
                    foreach (SponsorEntry entry in sponsors)
                        viewItems.Add(SponsorDisplayItem.FromEntry(entry));

                    SponsorsItemsControl.ItemsSource = viewItems;
                    SponsorCountText.Text = $"共 {viewItems.Count} 位";
                    SponsorCountBadge.Visibility = Visibility.Visible;
                    SponsorsStatusPanel.Visibility = Visibility.Collapsed;
                    Logger.Log($"[提示] 获取赞助名单成功，共 {viewItems.Count} 位支持者");
                }
                else
                {
                    SponsorsStatusText.Text = "暂时无法获取赞助名单，请检查网络后点击右上角「刷新」重试";
                    SponsorsStatusPanel.Visibility = Visibility.Visible;
                    SponsorCountBadge.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception ex)
            {
                Logger.Log($"[错误] 获取赞助名单失败：{ex.Message}");
                SponsorsStatusText.Text = "暂时无法获取赞助名单，请检查网络后点击右上角「刷新」重试";
                SponsorsStatusPanel.Visibility = Visibility.Visible;
                SponsorCountBadge.Visibility = Visibility.Collapsed;
            }
            finally
            {
                if (RefreshSponsorsButton != null)
                    RefreshSponsorsButton.IsEnabled = true;
            }
        }

        private sealed class SponsorDisplayItem
        {
            private static readonly SolidColorBrush GoldAmountFg = Freeze(Color.FromRgb(0xD9, 0x77, 0x06));
            private static readonly SolidColorBrush NormalAmountFg = Freeze(Color.FromRgb(0x16, 0xA3, 0x4A));

            public string Name { get; private set; }
            public string DisplayAmount { get; private set; }
            public Visibility AmountVisibility => string.IsNullOrEmpty(DisplayAmount) ? Visibility.Collapsed : Visibility.Visible;
            public Brush AmountForeground { get; private set; }

            public static SponsorDisplayItem FromEntry(SponsorEntry entry)
            {
                return new SponsorDisplayItem
                {
                    Name = entry.Name,
                    DisplayAmount = entry.DisplayAmount,
                    AmountForeground = entry.HasAmount && entry.Amount >= 20m ? GoldAmountFg : NormalAmountFg
                };
            }

            private static SolidColorBrush Freeze(Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
        }

        private void Button_help(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start("https://blog.gldhn.top/2024/07/12/oplwin_help/");
            }
            catch { }
        }

        private void Multput(object sender, RoutedEventArgs e)
        {
            string nodeTag = GetExportableNodeTag();
            string nodeName = GetSelectedNode()?.Name;
            minui.Mult mult = new minui.Mult(LocalUid, nodeTag, nodeName);
            mult.Owner = this;
            mult.Topmost = true;
            mult.ShowDialog();
        }

        private void AddMpBotton(object sender, RoutedEventArgs e)
        {
            string absolutePath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
            AddMpPreference addMpPreference = new AddMpPreference();
            addMpPreference.AddMp(absolutePath);
        }

        /// <summary>
        /// 获取公告并检查是否有新公告，有则弹窗展示
        /// </summary>
        private async Task CheckAndShowNewNotices()
        {
            var notices = await net.Getnotice(notice);
            if (notices == null || notices.Count == 0)
                return;

            string lastTime = set.settings.LastNoticeTime;

            var newNotices = new System.Collections.Generic.List<notice>();
            foreach (var item in notices)
            {
                if (string.IsNullOrEmpty(lastTime) || string.Compare(item.time, lastTime, StringComparison.Ordinal) > 0)
                {
                    newNotices.Add(item);
                }
            }

            if (newNotices.Count == 0)
                return;

            string msgTitle = newNotices.Count == 1
                ? "有新的公告"
                : $"有 {newNotices.Count} 条新公告";
            var mdBuilder = new System.Text.StringBuilder();
            for (int i = 0; i < newNotices.Count; i++)
            {
                var item = newNotices[i];
                if (i > 0)
                    mdBuilder.AppendLine("\n---\n");
                mdBuilder.Append("## ").AppendLine(string.IsNullOrWhiteSpace(item.title) ? "公告" : item.title.Trim());
                if (!string.IsNullOrWhiteSpace(item.time))
                    mdBuilder.Append("> 发布时间：`").Append(item.time.Trim()).AppendLine("`\n");
                mdBuilder.AppendLine(item.content ?? string.Empty);
            }

            var noticeDialog = new minui.NoticeDialog(msgTitle, mdBuilder.ToString().TrimEnd())
            {
                Owner = this
            };
            noticeDialog.ShowDialog();

            set.settings.LastNoticeTime = newNotices[newNotices.Count - 1].time;
            set.Write();
        }

        public static string GetSmBIOSUUID()
        {
            var cmd = "wmic csproduct get UUID";
            return ExecuteCMD(cmd, output =>
            {
                string uuid = GetTextAfterSpecialText(output, "UUID");
                if (uuid == "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF")
                    uuid = null;
                return uuid;
            });
        }

        private static string ExecuteCMD(string cmd, Func<string, string> filterFunc)
        {
            var process = new Process();
            process.StartInfo.FileName = "cmd.exe";
            process.StartInfo.UseShellExecute = false;
            process.StartInfo.RedirectStandardInput = true;
            process.StartInfo.RedirectStandardOutput = true;
            process.StartInfo.RedirectStandardError = true;
            process.StartInfo.CreateNoWindow = true;
            process.Start();
            process.StandardInput.WriteLine(cmd + " &exit");
            process.StandardInput.AutoFlush = true;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            process.Close();
            return filterFunc(output);
        }

        private static string GetTextAfterSpecialText(string fullText, string specialText)
        {
            if (string.IsNullOrWhiteSpace(fullText) || string.IsNullOrWhiteSpace(specialText))
                return null;

            string lastText = null;
            var idx = fullText.LastIndexOf(specialText);
            if (idx > 0)
                lastText = fullText.Substring(idx + specialText.Length).Trim();

            return lastText;
        }

        public static bool Copy_text(string text)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(text);
            }
            catch (Exception ex)
            {
                Logger.Log($"[错误] 自动复制失败：{ex.Message} - {text}");
                minui.copy_ui ui = new minui.copy_ui(text);
                ui.Owner = App.Current.MainWindow;
                ui.Topmost = true;
                ui.ShowDialog();
                return false;
            }
            return true;
        }

        private void RichTextBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        {
        }

        private void Form1_Load(object sender, RoutedEventArgs e)
        {
        }
    }
}
