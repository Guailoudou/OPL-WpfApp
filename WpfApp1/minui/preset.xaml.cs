using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OPL_WpfApp.Utils;
using userdata;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace OPL_WpfApp
{
    public partial class preset : Window
    {
        private readonly RemoteCatalogService catalogs = new RemoteCatalogService(RemoteFiles.Default);

        public preset()
        {
            InitializeComponent();
            WindowHelper.CenterOnScreen(this);
            Loaded += LoadPresets;
        }

        private async void LoadPresets(object sender, RoutedEventArgs e)
        {
            Loaded -= LoadPresets;
            var cached = catalogs.ReadPresets();
            if (cached != null)
                ShowPresets(cached);

            var latest = await catalogs.RefreshPresetsAsync();
            if (IsLoaded)
                ShowPresets(latest ?? cached);
        }

        private void ShowPresets(TunnelPresetCatalog catalog)
        {
            string selectedName = (type.SelectedItem as TunnelPreset)?.Name;
            type.ItemsSource = catalog?.Presets;
            type.SelectedItem = catalog?.Presets.FirstOrDefault(item => item.Name == selectedName);
            AddPresetButton.IsEnabled = type.SelectedItem is TunnelPreset;
            PresetStatus.Text = catalog == null ? "无法获取预设，可返回手动添加。" :
                catalog.Presets.Count == 0 ? "暂无可用预设，可返回手动添加。" : "";
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            if (!(type.SelectedItem is TunnelPreset selected))
                return;

            string uid = SUID.Text.Replace(" ", "");
            if (string.IsNullOrWhiteSpace(uid))
            {
                MessageBox.Show("请输入房主 UID", "提示");
                return;
            }

            var config = new json();
            foreach (var entry in selected.Tunnel)
                if (!config.newapp(uid, entry.SPort, entry.Type, entry.CPort, selected.Name))
                    return;

            Logger.Log("已添加预设：" + selected.Name);
            if (!string.IsNullOrWhiteSpace(selected.Note))
                MessageBox.Show(selected.Note, "提示");
            DialogResult = true;
        }

        private void ComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (AddPresetButton != null)
                AddPresetButton.IsEnabled = type.SelectedItem is TunnelPreset;
        }
    }
}
