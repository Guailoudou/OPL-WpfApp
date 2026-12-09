using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using OPL_WpfApp.Utils;
using userdata;

namespace OPL_WpfApp.minui
{
    public partial class ReleaseNotesWindow : Window
    {
        private readonly RemoteCatalogService _catalogs;
        private readonly bool _isPostUpdate;
        private readonly Dictionary<string, string> _notesCache = new Dictionary<string, string>(StringComparer.Ordinal);
        private int _loadSequence;

        internal ReleaseNotesWindow(RemoteCatalogService catalogs, bool isPostUpdate = false)
        {
            InitializeComponent();
            _catalogs = catalogs ?? throw new ArgumentNullException(nameof(catalogs));
            _isPostUpdate = isPostUpdate;

            CurrentVersionCaption.Text = $"当前运行版本：{AppVersion.Display}";
            if (_isPostUpdate)
            {
                Title = $"已更新至 {AppVersion.Display} · 更新日志";
                HeaderTitleText.Text = $"欢迎使用 {AppVersion.Display}";
                HeaderSubtitleText.Text = "程序已完成更新，以下为本版本的主要更新内容（可在左侧查看历史版本）";
                NewVersionBadge.Visibility = Visibility.Visible;
                CloseButton.Content = "我知道了";
            }
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            await LoadVersionListAsync(clearCache: false);
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            await LoadVersionListAsync(clearCache: true);
        }

        private async Task LoadVersionListAsync(bool clearCache)
        {
            RefreshButton.IsEnabled = false;
            LoadStatusText.Text = "正在获取版本列表…";
            if (clearCache)
                _notesCache.Clear();

            string previousSelection = (VersionListBox.SelectedItem as VersionItem)?.Version;

            try
            {
                IReadOnlyList<string> versions = await _catalogs.ReadReleaseVersionsAsync(AppVersion.Current);
                var items = new List<VersionItem>();
                Version currentParsed = AppVersion.Parsed;

                for (int i = 0; i < versions.Count; i++)
                {
                    string ver = versions[i];
                    bool isCurrent = string.Equals(ver, AppVersion.Current, StringComparison.Ordinal);
                    Version parsed = AppVersion.ParseSemVer(ver);
                    bool isNewer = i == 0 && parsed != null && parsed > currentParsed;

                    items.Add(new VersionItem
                    {
                        Version = ver,
                        IsCurrent = isCurrent,
                        BadgeText = isCurrent ? "当前" : (isNewer ? "最新" : "")
                    });
                }

                if (items.Count == 0)
                {
                    items.Add(new VersionItem
                    {
                        Version = AppVersion.Current,
                        IsCurrent = true,
                        BadgeText = "当前"
                    });
                }

                VersionListBox.ItemsSource = items;
                VersionCountText.Text = $"({items.Count})";

                VersionItem toSelect = null;
                if (!string.IsNullOrEmpty(previousSelection))
                    toSelect = items.Find(x => string.Equals(x.Version, previousSelection, StringComparison.Ordinal));
                if (toSelect == null && _isPostUpdate)
                    toSelect = items.Find(x => x.IsCurrent);
                if (toSelect == null)
                    toSelect = items.Find(x => x.IsCurrent) ?? items[0];

                if (ReferenceEquals(VersionListBox.SelectedItem, toSelect))
                    await LoadVersionNotesAsync(toSelect.Version);
                else
                    VersionListBox.SelectedItem = toSelect;
            }
            catch (Exception ex)
            {
                Logger.Log("[警告] 获取更新日志版本列表失败：" + ex.Message, "警告");
                LoadStatusText.Text = "获取版本列表失败";
                MarkdownViewer.Document = MarkdownRenderer.Render("暂时无法获取更新日志，请检查网络连接后点击右上角「刷新」重试。");
            }
            finally
            {
                RefreshButton.IsEnabled = true;
            }
        }

        private async void VersionListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (VersionListBox.SelectedItem is VersionItem item)
                await LoadVersionNotesAsync(item.Version);
        }

        private async Task LoadVersionNotesAsync(string version)
        {
            int seq = ++_loadSequence;
            SelectedVersionTitle.Text = "v" + version + (string.Equals(version, AppVersion.Current, StringComparison.Ordinal) ? "（当前版本）" : "");

            if (_notesCache.TryGetValue(version, out string cachedNotes))
            {
                LoadStatusText.Text = "";
                MarkdownViewer.Document = MarkdownRenderer.Render(cachedNotes);
                return;
            }

            LoadStatusText.Text = "加载中…";
            MarkdownViewer.Document = MarkdownRenderer.Render("正在加载该版本的更新日志…");

            string notes = null;
            try
            {
                notes = await _catalogs.ReadReleaseNotesAsync(version);
            }
            catch (Exception ex)
            {
                Logger.Log($"[警告] 获取 v{version} 更新日志失败：{ex.Message}", "警告");
            }

            if (seq != _loadSequence)
                return;

            if (!string.IsNullOrWhiteSpace(notes))
            {
                _notesCache[version] = notes;
                LoadStatusText.Text = "";
                MarkdownViewer.Document = MarkdownRenderer.Render(notes);
            }
            else
            {
                LoadStatusText.Text = "暂无记录";
                MarkdownViewer.Document = MarkdownRenderer.Render($"暂时无法获取 **v{version}** 的更新日志，可能是网络不可达或该版本尚未发布说明。");
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private sealed class VersionItem
        {
            public string Version { get; set; }
            public bool IsCurrent { get; set; }
            public string BadgeText { get; set; }
            public string DisplayVersion => "v" + Version;
            public Visibility BadgeVisibility => string.IsNullOrEmpty(BadgeText) ? Visibility.Collapsed : Visibility.Visible;
        }
    }
}
