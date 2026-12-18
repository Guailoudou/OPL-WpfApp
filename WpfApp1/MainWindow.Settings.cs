using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using iNKORE.UI.WPF.Modern;
using iNKORE.UI.WPF.Modern.Controls;
using OPL_WpfApp.Utils;
using userdata;
using MessageBox = iNKORE.UI.WPF.Modern.Controls.MessageBox;

namespace OPL_WpfApp
{
    /// <summary>
    /// 设置与主题管理
    /// </summary>
    public partial class MainWindow_opl : Window
    {
        private void ThemeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            OperatingSystem os = Environment.OSVersion;
            Version vers = os.Version;
            
            if (vers.Major <= 6 && vers.Minor <= 1)
            {
                MessageBox.Show("当前系统过低，主题设置可能存在意想不到的后果", "警告");
            }
            var comboBox = sender as ComboBox;
            if (comboBox != null && comboBox.SelectedItem is ComboBoxItem selectedItem)
            {
                switch (selectedItem.Content.ToString())
                {
                    case "跟随系统":
                        ThemeManager.Current.ApplicationTheme = null;
                        SetThene("");
                        break;
                    case "浅色":
                        ThemeManager.Current.ApplicationTheme = ApplicationTheme.Light;
                        SetThene("Light");
                        break;
                    case "深色":
                        ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;
                        SetThene("Dark");
                        break;
                }
                ApplyBackgroundVisualParams();
            }
        }
        
        private void ColorPicker_Set(object sender, RoutedEventArgs e)
        {
            SolidColorBrush color = ColorBlock.SelectColor;
            ThemeManager.Current.AccentColor = color.Color;
            set.settings.Color = color.Color.ToString();
            set.Write();
            MessageBox.Show($"设置颜色成功{color.Color} 部分样式可能需要重启生效");
        }

        private void ColorPicker_ReSet(object sender, RoutedEventArgs e)
        {
            set.settings.Color = "";
            set.Write();
            MessageBox.Show($"已重置，重启生效");
        }

        private void SetReColor(object sender, RoutedEventArgs e)
        {
            var Border = sender as Border;
            SolidColorBrush color = Border.Background as SolidColorBrush;
            ThemeManager.Current.AccentColor = color.Color;
            ColorBlock.SelectColor = color;
            set.settings.Color = color.Color.ToString();
            set.Write();
            MessageBox.Show($"设置颜色成功{color.Color} 部分样式可能需要重启生效");
        }

        private static readonly string[] SupportedImageExtensions =
            { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp" };

        private bool _loadingBackgroundSettings;

        private void SelectBackground_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择自定义背景图片",
                Filter = "图片文件 (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };

            if (dialog.ShowDialog(this) == true)
                ApplySelectedBackgroundFile(dialog.FileName);
        }

        private void BackgroundPreview_DragOver(object sender, DragEventArgs e)
        {
            string file = ExtractDroppedImagePath(e);
            e.Effects = file != null ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void BackgroundPreview_Drop(object sender, DragEventArgs e)
        {
            string file = ExtractDroppedImagePath(e);
            if (file != null)
                ApplySelectedBackgroundFile(file);
            e.Handled = true;
        }

        private static string ExtractDroppedImagePath(DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop))
                return null;
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0)
                return null;

            string path = files[0];
            if (!File.Exists(path))
                return null;

            string ext = Path.GetExtension(path);
            return SupportedImageExtensions.Any(s => string.Equals(s, ext, StringComparison.OrdinalIgnoreCase))
                ? path
                : null;
        }

        private void ApplySelectedBackgroundFile(string sourcePath)
        {
            try
            {
                BitmapImage previewBitmap = LoadBitmapUnlocked(sourcePath);
                string cachedPath = CopyBackgroundToAppBin(sourcePath);
                BitmapImage activeBitmap = string.Equals(cachedPath, sourcePath, StringComparison.OrdinalIgnoreCase)
                    ? previewBitmap
                    : LoadBitmapUnlocked(cachedPath);

                set.settings.BackgroundImagePath = cachedPath;
                set.Write();

                ApplyBackgroundBitmap(activeBitmap);
                ApplyBackgroundVisualParams();
                Logger.Log("[提示] 已更新自定义背景图片");
            }
            catch (Exception ex)
            {
                Logger.Log("[错误] 加载自定义背景图片失败：" + ex.Message, "错误");
                MessageBox.Show("无法加载所选图片，请确认文件格式有效（支持 PNG / JPG / BMP / GIF 等）。\n" + ex.Message, "背景设置失败");
            }
        }

        private void ClearBackground_Click(object sender, RoutedEventArgs e)
        {
            ClearBackgroundDisplay();
            DeleteCachedBackgroundFiles();
            set.settings.BackgroundImagePath = "";
            set.Write();
            Logger.Log("[提示] 已清除自定义背景图片");
        }

        private void BackgroundOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized || _loadingBackgroundSettings || BackgroundOpacityText == null || set?.settings == null)
                return;

            double value = Clamp(BackgroundOpacitySlider.Value, 0.1, 1.0);
            set.settings.BackgroundOpacity = Math.Round(value, 2);
            ApplyBackgroundVisualParams();
        }

        private void BackgroundTabOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized || _loadingBackgroundSettings || BackgroundTabOpacityText == null || set?.settings == null)
                return;

            double value = Clamp(BackgroundTabOpacitySlider.Value, 0.0, 1.0);
            set.settings.BackgroundTabOpacity = Math.Round(value, 2);
            ApplyBackgroundVisualParams();
        }

        private void BackgroundContentOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized || _loadingBackgroundSettings || BackgroundContentOpacityText == null || set?.settings == null)
                return;

            double value = Clamp(BackgroundContentOpacitySlider.Value, 0.0, 1.0);
            set.settings.BackgroundContentOpacity = Math.Round(value, 2);
            ApplyBackgroundVisualParams();
        }

        private void BackgroundBlurSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!IsInitialized || _loadingBackgroundSettings || BackgroundBlurText == null || set?.settings == null)
                return;

            double value = Math.Round(Clamp(BackgroundBlurSlider.Value, 0, 24));
            set.settings.BackgroundBlur = value;
            ApplyBackgroundVisualParams();
        }

        private void BackgroundSlider_Commit(object sender, RoutedEventArgs e)
        {
            if (IsInitialized && !_loadingBackgroundSettings && set?.settings != null)
                set.Write();
        }

        private void BackgroundStretchCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!IsInitialized || _loadingBackgroundSettings || set?.settings == null)
                return;

            if (BackgroundStretchCombo?.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                set.settings.BackgroundStretch = tag;
                ApplyBackgroundVisualParams();
                set.Write();
            }
        }

        private void LoadCustomBackgroundSettings()
        {
            _loadingBackgroundSettings = true;
            try
            {
                ThemeManager.RemoveActualThemeChangedHandler(this, OnActualThemeChangedForBackground);
                ThemeManager.AddActualThemeChangedHandler(this, OnActualThemeChangedForBackground);

                double opacity = Clamp(set.settings.BackgroundOpacity <= 0 ? 0.6 : set.settings.BackgroundOpacity, 0.1, 1.0);
                double tabOpacity = Clamp(set.settings.BackgroundTabOpacity, 0.0, 1.0);
                double contentOpacity = Clamp(set.settings.BackgroundContentOpacity, 0.0, 1.0);
                double blur = Clamp(set.settings.BackgroundBlur, 0, 24);
                string stretchName = string.IsNullOrWhiteSpace(set.settings.BackgroundStretch)
                    ? "UniformToFill"
                    : set.settings.BackgroundStretch;

                set.settings.BackgroundOpacity = opacity;
                set.settings.BackgroundTabOpacity = tabOpacity;
                set.settings.BackgroundContentOpacity = contentOpacity;
                set.settings.BackgroundBlur = blur;
                set.settings.BackgroundStretch = stretchName;

                BackgroundOpacitySlider.Value = opacity;
                BackgroundTabOpacitySlider.Value = tabOpacity;
                BackgroundContentOpacitySlider.Value = contentOpacity;
                BackgroundBlurSlider.Value = blur;

                foreach (ComboBoxItem item in BackgroundStretchCombo.Items)
                {
                    if (string.Equals(item.Tag as string, stretchName, StringComparison.OrdinalIgnoreCase))
                    {
                        BackgroundStretchCombo.SelectedItem = item;
                        break;
                    }
                }

                string path = set.settings.BackgroundImagePath;
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                {
                    try
                    {
                        BitmapImage bitmap = LoadBitmapUnlocked(path);
                        ApplyBackgroundBitmap(bitmap);
                    }
                    catch (Exception ex)
                    {
                        Logger.Log("[警告] 恢复自定义背景图片失败：" + ex.Message, "警告");
                        ClearBackgroundDisplay();
                    }
                }
                else
                {
                    ClearBackgroundDisplay();
                }

                ApplyBackgroundVisualParams();
            }
            finally
            {
                _loadingBackgroundSettings = false;
            }
        }

        private void OnActualThemeChangedForBackground(object sender, RoutedEventArgs e)
        {
            ApplyBackgroundVisualParams();
        }

        private void ApplyBackgroundBitmap(BitmapImage bitmap)
        {
            BackgroundImage.Source = bitmap;
            BackgroundPreviewImage.Source = bitmap;
            BackgroundEmptyHint.Visibility = Visibility.Collapsed;
            CustomBackgroundLayer.Visibility = Visibility.Visible;
            ClearBackgroundButton.IsEnabled = true;
            BackgroundOptionsPanel.IsEnabled = true;
        }

        private void ClearBackgroundDisplay()
        {
            BackgroundImage.Source = null;
            BackgroundPreviewImage.Source = null;
            BackgroundEmptyHint.Visibility = Visibility.Visible;
            CustomBackgroundLayer.Visibility = Visibility.Collapsed;
            ClearBackgroundButton.IsEnabled = false;
            BackgroundOptionsPanel.IsEnabled = false;
            RestoreDefaultSurfaceResources();
        }

        private void RestoreDefaultSurfaceResources()
        {
            Resources["DefaultSurfaceVisibility"] = Visibility.Visible;
            Resources["CustomSurfaceVisibility"] = Visibility.Collapsed;
            Resources["CustomTabSurfaceOpacity"] = 0.0;
            Resources["CustomTabBorderOpacity"] = 1.0;
            Resources.Remove(ThemeKeys.CardBackgroundFillColorDefaultBrushKey);
            Resources.Remove(ThemeKeys.CardBackgroundFillColorSecondaryBrushKey);
        }

        private void ApplyBackgroundVisualParams()
        {
            if (BackgroundImage == null || BackgroundBlurEffect == null ||
                BackgroundOpacityText == null || BackgroundTabOpacityText == null ||
                BackgroundContentOpacityText == null || BackgroundBlurText == null || set?.settings == null)
                return;

            double opacity = Clamp(set.settings.BackgroundOpacity, 0.1, 1.0);
            double tabOpacity = Clamp(set.settings.BackgroundTabOpacity, 0.0, 1.0);
            double contentOpacity = Clamp(set.settings.BackgroundContentOpacity, 0.0, 1.0);
            double blur = Clamp(set.settings.BackgroundBlur, 0, 24);
            Stretch stretch = ParseStretch(set.settings.BackgroundStretch);

            BackgroundImage.Opacity = opacity;
            BackgroundImage.Stretch = stretch;
            BackgroundBlurEffect.Radius = blur;
            // 模糊半径大于 0 且铺满模式时轻微外扩，避免窗口边缘出现发白羽化边
            BackgroundImage.Margin = (blur > 0 && stretch == Stretch.UniformToFill)
                ? new Thickness(-blur)
                : new Thickness(0);

            BackgroundOpacityText.Text = $"{(int)Math.Round(opacity * 100)}%";
            BackgroundTabOpacityText.Text = $"{(int)Math.Round(tabOpacity * 100)}%";
            BackgroundContentOpacityText.Text = $"{(int)Math.Round(contentOpacity * 100)}%";
            BackgroundBlurText.Text = $"{(int)Math.Round(blur)} px";

            bool hasCustomBg = BackgroundImage.Source != null;
            if (!hasCustomBg)
            {
                RestoreDefaultSurfaceResources();
                return;
            }

            Resources["DefaultSurfaceVisibility"] = Visibility.Collapsed;
            Resources["CustomSurfaceVisibility"] = Visibility.Visible;
            Resources["CustomTabSurfaceOpacity"] = tabOpacity;
            Resources["CustomTabBorderOpacity"] = tabOpacity > 0.01 ? 1.0 : 0.0;

            bool isDark = ThemeManager.GetActualTheme(this) == ElementTheme.Dark
                || ThemeManager.Current?.ActualApplicationTheme == ApplicationTheme.Dark;
            byte primaryAlpha = (byte)Math.Round(contentOpacity * 245);
            byte secondaryAlpha = (byte)Math.Round(contentOpacity * 200);
            Color baseCardColor = isDark ? Color.FromRgb(34, 34, 34) : Color.FromRgb(255, 255, 255);

            var primaryCardBrush = new SolidColorBrush(Color.FromArgb(primaryAlpha, baseCardColor.R, baseCardColor.G, baseCardColor.B));
            primaryCardBrush.Freeze();
            var secondaryCardBrush = new SolidColorBrush(Color.FromArgb(secondaryAlpha, baseCardColor.R, baseCardColor.G, baseCardColor.B));
            secondaryCardBrush.Freeze();

            Resources[ThemeKeys.CardBackgroundFillColorDefaultBrushKey] = primaryCardBrush;
            Resources[ThemeKeys.CardBackgroundFillColorSecondaryBrushKey] = secondaryCardBrush;
        }

        private static BitmapImage LoadBitmapUnlocked(string filePath)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bitmap.DecodePixelWidth = 1920;
            bitmap.UriSource = new Uri(Path.GetFullPath(filePath), UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        private static string CopyBackgroundToAppBin(string sourcePath)
        {
            string binDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
            Directory.CreateDirectory(binDir);

            string ext = Path.GetExtension(sourcePath);
            if (string.IsNullOrWhiteSpace(ext))
                ext = ".png";

            string targetPath = Path.Combine(binDir, "custom_bg" + ext.ToLowerInvariant());
            string fullSource = Path.GetFullPath(sourcePath);
            string fullTarget = Path.GetFullPath(targetPath);

            if (!string.Equals(fullSource, fullTarget, StringComparison.OrdinalIgnoreCase))
            {
                DeleteCachedBackgroundFiles(exceptPath: fullTarget);
                File.Copy(fullSource, fullTarget, overwrite: true);
            }

            return targetPath;
        }

        private static void DeleteCachedBackgroundFiles(string exceptPath = null)
        {
            try
            {
                string binDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bin");
                if (!Directory.Exists(binDir))
                    return;

                foreach (string file in Directory.GetFiles(binDir, "custom_bg.*"))
                {
                    if (exceptPath != null &&
                        string.Equals(Path.GetFullPath(file), exceptPath, StringComparison.OrdinalIgnoreCase))
                        continue;
                    try { File.Delete(file); } catch { }
                }
            }
            catch { }
        }

        private static Stretch ParseStretch(string value)
        {
            if (string.Equals(value, "Uniform", StringComparison.OrdinalIgnoreCase))
                return Stretch.Uniform;
            if (string.Equals(value, "Fill", StringComparison.OrdinalIgnoreCase))
                return Stretch.Fill;
            return Stretch.UniformToFill;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private void Autoup_op(object sender, RoutedEventArgs e)
        {
            set.settings.Auto_upop = true;
            set.Write();
        }

        private void UnAutoup_op(object sender, RoutedEventArgs e)
        {
            MessageBoxResult result = MessageBox.Show(
                "关闭后将不再自动校验和更新已安装的 OpenP2P 和 FastP2P 核心。确定关闭吗？",
                "警告",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question); 
            if (result == MessageBoxResult.OK)
            {
                set.settings.Auto_upop = false;
                set.Write();
            }
            else
            {
                Autoup_opn.IsChecked = true;
                return;
            }
        }

        private void Autoup(object sender, RoutedEventArgs e)
        {
            set.settings.Auto_up = true;
            set.Write();
        }

        private void Autoup_et(object sender, RoutedEventArgs e)
        {
            set.settings.Auto_upet = true;
            set.Write();
        }

        private void UnAutoup_et(object sender, RoutedEventArgs e)
        {
            MessageBoxResult result = MessageBox.Show(
                "确定要关闭 EasyTier 核心自动更新吗？旧版本可能无法使用新节点或新协议。",
                "警告",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (result == MessageBoxResult.OK)
            {
                set.settings.Auto_upet = false;
                set.Write();
            }
            else
            {
                Autoup_etn.IsChecked = true;
            }
        }

        private void UnAutoup(object sender, RoutedEventArgs e)
        {
            MessageBoxResult result = MessageBox.Show(
                "你确定要关闭自动升级吗，你需要知道你在做什么，这可能会导致你的程序存在 bug！！!",
                "警告",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (result == MessageBoxResult.OK)
            {
                set.settings.Auto_up = false;
                set.Write();
            }
            else
            {
                Autoupn.IsChecked = true;
                return;
            }
        }

        private void Auto_boot(object sender, RoutedEventArgs e)
        {
            MessageBox.Show("开启此功能后开机仍然可能会弹出以管理员启动的同意弹窗\r想要不提示，可以在电脑底部搜索框输入 UAC，打开\u201c更改用户账户控制设置\u201d把权限降到最低即可", "提示");
            AutoStartWith.AddToStartup();
        }

        private void Auto_open(object sender, RoutedEventArgs e)
        {
            set.settings.Auto_open = true;
            set.Write();
        }

        private void UnAuto_boot(object sender, RoutedEventArgs e)
        {
            AutoStartWith.RemoveFromStartup();
        }

        private void UnAuto_open(object sender, RoutedEventArgs e)
        {
            set.settings.Auto_open = false;
            set.Write();
        }

        private void Ispwarn(object sender, RoutedEventArgs e)
        {
            set.settings.ispwarning = true;
            set.Write();
        }

        private void UnIspwarn(object sender, RoutedEventArgs e)
        {
            set.settings.ispwarning = false;
            set.Write();
        }

        private void Minimize_ev(object sender, RoutedEventArgs e)
        {
            set.settings.minimize = true;
            set.Write();
        }

        private void Unminimize_ev(object sender, RoutedEventArgs e)
        {
            set.settings.minimize = false;
            set.Write();
        }

        private void CleanLog_ev(object sender, RoutedEventArgs e)
        {
            set.settings.CleanLogOnExit = true;
            set.Write();
        }

        private void UnCleanLog_ev(object sender, RoutedEventArgs e)
        {
            set.settings.CleanLogOnExit = false;
            set.Write();
        }

        private void DualCoreHostCompat_Checked(object sender, RoutedEventArgs e)
        {
            set.settings.DualCoreHostCompat = true;
            set.Write();
            Logger.Log("[提示] 已开启双核兼容模式：纯房主模式（0 条启用隧道）使用 OpenP2P 节点时将同时挂载 FastP2P 监听，允许 FastP2P 好友直接连入");
            if (FastP2pSupport.IsSupportedPlatform)
            {
                if (on && !_activeCoreIsFastP2p && virtualNetworkId == 0 && !HasEnabledOpenP2pTunnels())
                    _ = StartFastP2pCompanionAsync(System.Threading.Interlocked.Read(ref _processGeneration), LocalUid);
                else if (!HasEnabledOpenP2pTunnels() && !File.Exists(FastP2pSupport.ExecutablePath))
                    _ = PreloadFastP2pCoreAsync();
            }
        }

        private void DualCoreHostCompat_Unchecked(object sender, RoutedEventArgs e)
        {
            set.settings.DualCoreHostCompat = false;
            set.Write();
            StopFastP2pCompanionProcess();
            UpdateTrayStatus();
            Logger.Log("[提示] 已关闭双核兼容模式");
        }

        private void SetThene(string theme)
        {
            set.settings.Theme = theme;
            set.Write();
        }

        private void GetTheme()
        {
            string Theme = set.settings.Theme;
            if (Theme != null)
                switch (Theme)
                {
                    case "":
                        ThemeManager.Current.ApplicationTheme = null;
                        Theme_auto.IsSelected = true;
                        break;
                    case "Light":
                        ThemeManager.Current.ApplicationTheme = ApplicationTheme.Light;
                        Theme_Light.IsSelected = true;
                        break;
                    case "Dark":
                        ThemeManager.Current.ApplicationTheme = ApplicationTheme.Dark;
                        Theme_Dark.IsSelected = true;
                        break;
                }
            else
            {
                ThemeManager.Current.ApplicationTheme = null;
                Theme_auto.IsSelected = true;
            }
        }

        private void Initialization()
        {
            if (set.settings.Auto_upop)
            {
                Autoup_opn.IsChecked = true;
            }
            if (set.settings.Auto_upet)
            {
                Autoup_etn.IsChecked = true;
            }
            if(set.settings.Auto_up)
            {
                Autoupn.IsChecked = true;
            }
            if (set.settings.Auto_open)
            {
                Autoup_openn.IsChecked = true;
            }
            try
            {
                if (AutoStartWith.IsInStartup())
                {
                    Autoup_bootn.IsChecked = true;
                }
            }catch (Exception ex)
            {
                Logger.Log($"{ex.Message}","错误");
            }
            
            if (set.settings.ispwarning)
            {
                Ispwarning.IsChecked = true;
            }
            if (set.settings.minimize)
            {
                minimize.IsChecked = true;
            }
            if (set.settings.CleanLogOnExit)
            {
                CleanLogCheck.IsChecked = true;
            }
            if (DualCoreHostCompatCheck != null)
            {
                DualCoreHostCompatCheck.IsEnabled = FastP2pSupport.IsSupportedPlatform;
                DualCoreHostCompatCheck.IsChecked = FastP2pSupport.IsSupportedPlatform && set.settings.DualCoreHostCompat;
            }
            LoadCustomBackgroundSettings();
            Autoup_bootn.Checked += Auto_boot;
            Autoup_bootn.Unchecked += UnAuto_boot;

            Autoup_opn.Checked += Autoup_op;
            Autoup_opn.Unchecked += UnAutoup_op;

            Autoup_etn.Checked += Autoup_et;
            Autoup_etn.Unchecked += UnAutoup_et;

            Autoupn.Checked += Autoup;
            Autoupn.Unchecked += UnAutoup;

            Autoup_openn.Checked += Auto_open;
            Autoup_openn.Unchecked += UnAuto_open;

            Ispwarning.Checked += Ispwarn;
            Ispwarning.Unchecked += UnIspwarn;

            minimize.Checked += Minimize_ev;
            minimize.Unchecked += Unminimize_ev;

            CleanLogCheck.Checked += CleanLog_ev;
            CleanLogCheck.Unchecked += UnCleanLog_ev;

            if (DualCoreHostCompatCheck != null)
            {
                DualCoreHostCompatCheck.Checked += DualCoreHostCompat_Checked;
                DualCoreHostCompatCheck.Unchecked += DualCoreHostCompat_Unchecked;
            }

            string newuuid;
            try
            {
                newuuid = GetSmBIOSUUID();
                if (newuuid == null) throw new ArgumentException("未获取到正确数据");
            }
            catch (Exception e)
            {
                Logger.Log("获取设备 id 失败 : "+e.Message,"错误");
                return;
            }
            Logger.Log("设备 ID 为："+newuuid,"信息");
            if(set.settings.csproduct==null||set.settings.csproduct=="")
                set.settings.csproduct = newuuid;
            else if(set.settings.csproduct!=newuuid)
            {
                MessageBoxResult result = MessageBox.Show(
                "检测到设备更改，是否要重置 UID？（如果这是别人发你的，请点确定，否则可能会导致运行问题）",
                "提示",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
                if (result == MessageBoxResult.OK)
                {
                    ResetNodeUid();
                }
                set.settings.csproduct = newuuid;
            }
            set.Write();
            tunnel.csh(tunspeed);
        }
    }
}
