using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using OPL_WpfApp.Utils;
using userdata;

namespace OPL_WpfApp.minui
{
    public partial class NetworkDiagnosticsWindow : Window
    {
        private static readonly Brush PassIndicatorBrush = Freeze(Color.FromRgb(0x10, 0xB9, 0x81));
        private static readonly Brush WarnIndicatorBrush = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
        private static readonly Brush FailIndicatorBrush = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
        private static readonly Brush RunningIndicatorBrush = Freeze(Color.FromRgb(0x3B, 0x82, 0xF6));

        private static readonly Brush PassBadgeBg = Freeze(Color.FromArgb(0x24, 0x10, 0xB9, 0x81));
        private static readonly Brush PassBadgeFg = Freeze(Color.FromRgb(0x10, 0xB9, 0x81));
        private static readonly Brush WarnBadgeBg = Freeze(Color.FromArgb(0x28, 0xF5, 0x9E, 0x0B));
        private static readonly Brush WarnBadgeFg = Freeze(Color.FromRgb(0xD9, 0x77, 0x06));
        private static readonly Brush FailBadgeBg = Freeze(Color.FromArgb(0x26, 0xEF, 0x44, 0x44));
        private static readonly Brush FailBadgeFg = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));

        private readonly Func<DiagnosticContext> _contextFactory;
        private CancellationTokenSource _cts;
        private DiagnosticReport _lastReport;
        private bool _isRunning;

        internal NetworkDiagnosticsWindow(Func<DiagnosticContext> contextFactory)
        {
            InitializeComponent();
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            await RunDiagnosticsAsync();
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            CancelCurrentRun();
        }

        private async void RerunButton_Click(object sender, RoutedEventArgs e)
        {
            await RunDiagnosticsAsync();
        }

        private async Task RunDiagnosticsAsync()
        {
            if (_isRunning)
                return;

            CancelCurrentRun();
            _cts = new CancellationTokenSource();
            CancellationToken ct = _cts.Token;

            _isRunning = true;
            _lastReport = null;
            RerunButton.IsEnabled = false;
            CopyReportButton.IsEnabled = false;
            CopyReportButtonText.Text = "复制诊断报告";
            LoadingRing.IsActive = true;
            LoadingRing.Visibility = Visibility.Visible;
            SummaryIndicator.Background = RunningIndicatorBrush;
            SummaryTitleText.Text = "正在并行检测网络环境…";
            SummarySubtitleText.Text = "正在测试 STUN NAT、IPv6、代理网卡、节点延迟与本地端口，请稍候";
            FooterHintText.Text = "";
            ResultsItemsControl.ItemsSource = null;

            var sw = Stopwatch.StartNew();
            try
            {
                DiagnosticContext ctx = _contextFactory();
                DiagnosticReport report = await NetworkDiagnosticService.RunAsync(ctx, ct);
                sw.Stop();

                if (ct.IsCancellationRequested)
                    return;

                _lastReport = report;
                var cards = new List<DiagnosticCardViewModel>(report.Items.Count);
                foreach (DiagnosticItem item in report.Items)
                    cards.Add(DiagnosticCardViewModel.FromItem(item));

                ResultsItemsControl.ItemsSource = cards;
                UpdateSummaryBanner(report, sw.ElapsedMilliseconds);
                CopyReportButton.IsEnabled = true;
                FooterHintText.Text = $"检测时间：{report.Timestamp:HH:mm:ss}";
            }
            catch (OperationCanceledException)
            {
                // 窗口关闭或重新触发，忽略
            }
            catch (Exception ex)
            {
                Logger.Log("[警告] 网络诊断异常：" + ex.Message, "警告");
                SummaryIndicator.Background = FailIndicatorBrush;
                SummaryTitleText.Text = "网络诊断执行失败";
                SummarySubtitleText.Text = ex.Message;
            }
            finally
            {
                _isRunning = false;
                LoadingRing.IsActive = false;
                LoadingRing.Visibility = Visibility.Collapsed;
                RerunButton.IsEnabled = true;
            }
        }

        private void UpdateSummaryBanner(DiagnosticReport report, long elapsedMs)
        {
            int total = report.Items.Count;
            int fail = report.FailCount;
            int warn = report.WarnCount;
            int pass = total - fail - warn;
            string elapsedText = elapsedMs < 1000
                ? $"{elapsedMs} ms"
                : $"{elapsedMs / 1000.0:F1} s";

            if (fail > 0)
            {
                SummaryIndicator.Background = FailIndicatorBrush;
                SummaryTitleText.Text = $"发现 {fail} 项异常" + (warn > 0 ? $"、{warn} 项需要注意" : "");
                SummarySubtitleText.Text = $"共检测 {total} 项（正常 {pass} / 注意 {warn} / 异常 {fail}）· 耗时 {elapsedText}，请优先处理标红项目";
            }
            else if (warn > 0)
            {
                SummaryIndicator.Background = WarnIndicatorBrush;
                SummaryTitleText.Text = $"整体可用，但有 {warn} 项需要注意";
                SummarySubtitleText.Text = $"共检测 {total} 项（正常 {pass} / 注意 {warn}）· 耗时 {elapsedText}，可按下方建议优化联机体验";
            }
            else
            {
                SummaryIndicator.Background = PassIndicatorBrush;
                SummaryTitleText.Text = "网络环境良好，全部检测通过";
                SummarySubtitleText.Text = $"共检测 {total} 项，全部正常 · 耗时 {elapsedText}";
            }
        }

        private async void CopyReportButton_Click(object sender, RoutedEventArgs e)
        {
            if (_lastReport == null)
                return;

            string text = _lastReport.ToPlainText();
            if (!MainWindow_opl.Copy_text(text))
                return;

            CopyReportButtonText.Text = "已复制报告";
            await Task.Delay(1800);
            if (IsLoaded)
                CopyReportButtonText.Text = "复制诊断报告";
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void CancelCurrentRun()
        {
            if (_cts == null)
                return;
            try
            {
                _cts.Cancel();
                _cts.Dispose();
            }
            catch { }
            _cts = null;
        }

        private static SolidColorBrush Freeze(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private sealed class DiagnosticCardViewModel
        {
            public string Title { get; private set; }
            public string Summary { get; private set; }
            public string Detail { get; private set; }
            public string Advice { get; private set; }
            public string BadgeText { get; private set; }
            public Brush BadgeBackground { get; private set; }
            public Brush BadgeForeground { get; private set; }
            public Visibility DetailVisibility => string.IsNullOrWhiteSpace(Detail) ? Visibility.Collapsed : Visibility.Visible;
            public Visibility AdviceVisibility => string.IsNullOrWhiteSpace(Advice) ? Visibility.Collapsed : Visibility.Visible;

            public static DiagnosticCardViewModel FromItem(DiagnosticItem item)
            {
                Brush bg;
                Brush fg;
                string badge;
                switch (item.Level)
                {
                    case DiagnosticLevel.Fail:
                        bg = FailBadgeBg;
                        fg = FailBadgeFg;
                        badge = "异常";
                        break;
                    case DiagnosticLevel.Warn:
                        bg = WarnBadgeBg;
                        fg = WarnBadgeFg;
                        badge = "注意";
                        break;
                    default:
                        bg = PassBadgeBg;
                        fg = PassBadgeFg;
                        badge = "正常";
                        break;
                }

                return new DiagnosticCardViewModel
                {
                    Title = item.Title,
                    Summary = item.Summary,
                    Detail = item.Detail,
                    Advice = item.Advice,
                    BadgeText = badge,
                    BadgeBackground = bg,
                    BadgeForeground = fg
                };
            }
        }
    }
}
