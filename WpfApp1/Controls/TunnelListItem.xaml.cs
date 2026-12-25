using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace OPL_WpfApp.Controls
{
    public partial class TunnelListItem : UserControl
    {
        private bool _updating;
        private Point _dragStart;
        private UIElement _dragRoot;
        private AdornerLayer _dragLayer;
        private DragPreviewAdorner _dragPreview;
        private DispatcherTimer _errorTimer;

        public int Index { get; private set; }
        public string StateKey { get; private set; }
        public string PeerUid { get; private set; }
        public bool IsTunnelEnabled => EnabledCheckBox.IsChecked == true;

        public event EventHandler EnabledChanged;
        public event RoutedEventHandler CopyRequested;
        public event RoutedEventHandler EditRequested;
        public event RoutedEventHandler DeleteRequested;
        public event Action<int, int> MoveRequested;

        public TunnelListItem()
        {
            InitializeComponent();
            Unloaded += (s, e) => StopErrorTimer();
        }

        private static readonly Brush DirectBadgeBg = FreezeBrush(Color.FromArgb(28, 16, 185, 129));
        private static readonly Brush DirectBadgeFg = FreezeBrush(Color.FromRgb(16, 185, 129));
        private static readonly Brush RelayBadgeBg = FreezeBrush(Color.FromArgb(28, 245, 158, 11));
        private static readonly Brush RelayBadgeFg = FreezeBrush(Color.FromRgb(217, 119, 6));

        private static SolidColorBrush FreezeBrush(Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            return b;
        }

        public void Bind(int index, string name, string uid, string protocol, int remotePort,
            int localPort, string address, bool enabled, Brush statusBrush, string statusText, string connectMode = null)
        {
            _updating = true;
            Index = index;
            PeerUid = (uid ?? string.Empty).Trim();
            string protoLower = (protocol ?? "tcp").ToLowerInvariant();
            StateKey = protoLower + ":" + localPort;
            string safeName = string.IsNullOrWhiteSpace(name) ? "未命名" : name.Trim();
            NameText.Text = safeName.EndsWith("隧道", StringComparison.Ordinal) ? safeName : safeName + " 隧道";
            UidText.Text = "UID · " + uid;
            string proto = protoLower.ToUpperInvariant();
            ProtocolText.Text = proto;
            if (proto == "UDP")
            {
                ProtocolBadge.Background = new SolidColorBrush(Color.FromArgb(26, 139, 92, 246));
                ProtocolText.Foreground = new SolidColorBrush(Color.FromRgb(139, 92, 246));
            }
            else
            {
                ProtocolBadge.Background = new SolidColorBrush(Color.FromArgb(26, 59, 130, 246));
                ProtocolText.Foreground = new SolidColorBrush(Color.FromRgb(59, 130, 246));
            }

            PortText.Text = remotePort + " → " + localPort;
            AddressText.Text = address;
            EnabledCheckBox.IsChecked = enabled;
            UpdateStatus(statusBrush, statusText, connectMode);
            UpdateMcInfo(null, null);
            CardBorder.Opacity = enabled ? 1.0 : 0.68;
            _updating = false;
        }

        public void UpdateMcInfo(string badgeText, string tooltip)
        {
            if (string.IsNullOrWhiteSpace(badgeText))
            {
                McInfoBadge.Visibility = Visibility.Collapsed;
                McInfoText.Text = string.Empty;
                McInfoBadge.ToolTip = null;
            }
            else
            {
                McInfoText.Text = badgeText;
                McInfoBadge.ToolTip = string.IsNullOrWhiteSpace(tooltip) ? null : tooltip;
                McInfoBadge.Visibility = Visibility.Visible;
            }
        }

        public void UpdateStatus(Brush statusBrush, string statusText, string connectMode = null)
        {
            StatusDot.Fill = statusBrush;
            StatusText.Text = statusText;
            if (statusBrush is SolidColorBrush scb)
            {
                StatusBadge.Background = new SolidColorBrush(Color.FromArgb(24, scb.Color.R, scb.Color.G, scb.Color.B));
            }

            if (string.Equals(connectMode, "direct", StringComparison.OrdinalIgnoreCase))
            {
                ModeText.Text = "直连";
                ModeBadge.Background = DirectBadgeBg;
                ModeText.Foreground = DirectBadgeFg;
                ModeBadge.ToolTip = "P2P 点对点直连";
                ModeBadge.Visibility = Visibility.Visible;
            }
            else if (string.Equals(connectMode, "relay", StringComparison.OrdinalIgnoreCase))
            {
                ModeText.Text = "中继";
                ModeBadge.Background = RelayBadgeBg;
                ModeText.Foreground = RelayBadgeFg;
                ModeBadge.ToolTip = "通过中继节点转发";
                ModeBadge.Visibility = Visibility.Visible;
            }
            else
            {
                ModeBadge.Visibility = Visibility.Collapsed;
                ModeText.Text = string.Empty;
            }
        }

        public void ShowHint(string message)
        {
            if (string.IsNullOrWhiteSpace(message))
            {
                ClearHint();
                return;
            }

            HintText.Text = message;
            HintBanner.Visibility = Visibility.Visible;
        }

        public void ClearHint()
        {
            HintBanner.Visibility = Visibility.Collapsed;
            HintText.Text = string.Empty;
        }

        public bool IsPersistentError { get; private set; }

        public void ShowError(string message, int durationSeconds = 10)
        {
            if (string.IsNullOrWhiteSpace(message))
                return;

            ErrorText.Text = message;
            ErrorBanner.Visibility = Visibility.Visible;
            IsPersistentError = durationSeconds <= 0;

            if (IsPersistentError)
            {
                StopErrorTimer();
                return;
            }

            if (_errorTimer == null)
            {
                _errorTimer = new DispatcherTimer();
                _errorTimer.Tick += (s, e) => ClearError();
            }

            _errorTimer.Stop();
            _errorTimer.Interval = TimeSpan.FromSeconds(durationSeconds);
            _errorTimer.Start();
        }

        public void ClearError()
        {
            StopErrorTimer();
            IsPersistentError = false;
            ErrorBanner.Visibility = Visibility.Collapsed;
            ErrorText.Text = string.Empty;
        }

        public void ClearPersistentError()
        {
            if (IsPersistentError)
                ClearError();
        }

        private void StopErrorTimer()
        {
            if (_errorTimer != null)
                _errorTimer.Stop();
        }

        public void SetEditingEnabled(bool enabled)
        {
            EnabledCheckBox.IsEnabled = enabled;
            EditButton.IsEnabled = enabled;
            DeleteButton.IsEnabled = enabled;
            DragHandle.IsHitTestVisible = enabled;
            DragHandle.Opacity = enabled ? 1 : 0.45;
            DragHandle.Cursor = enabled ? Cursors.SizeAll : Cursors.Arrow;
        }

        private void EnabledCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!_updating) EnabledChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Copy_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke(this, e);
        private void Edit_Click(object sender, RoutedEventArgs e) => EditRequested?.Invoke(this, e);
        private void Delete_Click(object sender, RoutedEventArgs e) => DeleteRequested?.Invoke(this, e);

        private void DragHandle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
            => _dragStart = e.GetPosition(this);

        private void DragHandle_MouseMove(object sender, MouseEventArgs e)
        {
            Point current = e.GetPosition(this);
            if (e.LeftButton == MouseButtonState.Pressed &&
                (Math.Abs(current.X - _dragStart.X) > SystemParameters.MinimumHorizontalDragDistance ||
                 Math.Abs(current.Y - _dragStart.Y) > SystemParameters.MinimumVerticalDragDistance))
            {
                Animate(CardScale, ScaleTransform.ScaleXProperty, 0.98);
                Animate(CardScale, ScaleTransform.ScaleYProperty, 0.98);
                Animate(this, OpacityProperty, 0.35);
                ShowDragPreview();
                try
                {
                    DragDrop.DoDragDrop(this, Index, DragDropEffects.Move);
                }
                finally
                {
                    HideDragPreview();
                    Animate(CardScale, ScaleTransform.ScaleXProperty, 1);
                    Animate(CardScale, ScaleTransform.ScaleYProperty, 1);
                    Animate(this, OpacityProperty, 1);
                }
            }
        }

        private void ShowDragPreview()
        {
            _dragRoot = Window.GetWindow(this)?.Content as UIElement;
            if (_dragRoot == null) return;
            _dragLayer = AdornerLayer.GetAdornerLayer(_dragRoot);
            if (_dragLayer == null) return;
            _dragPreview = new DragPreviewAdorner(_dragRoot, CardBorder, _dragStart);
            _dragLayer.Add(_dragPreview);
            GiveFeedback += DragHandle_GiveFeedback;
            _dragPreview.Update(Mouse.GetPosition(_dragRoot));
        }

        private void HideDragPreview()
        {
            GiveFeedback -= DragHandle_GiveFeedback;
            if (_dragLayer != null && _dragPreview != null) _dragLayer.Remove(_dragPreview);
            _dragPreview = null;
            _dragLayer = null;
            _dragRoot = null;
        }

        private void DragHandle_GiveFeedback(object sender, GiveFeedbackEventArgs e)
        {
            if (_dragPreview != null && _dragRoot != null)
                _dragPreview.Update(Mouse.GetPosition(_dragRoot));
            e.UseDefaultCursors = true;
            e.Handled = true;
        }

        private void TunnelListItem_DragEnter(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(int))) return;
            int sourceIndex = (int)e.Data.GetData(typeof(int));
            if (sourceIndex == Index) return;
            Animate(CardOffset, TranslateTransform.YProperty, sourceIndex < Index ? -6 : 6);
            e.Effects = DragDropEffects.Move;
            e.Handled = true;
        }

        private void TunnelListItem_DragLeave(object sender, DragEventArgs e)
            => Animate(CardOffset, TranslateTransform.YProperty, 0);

        private void TunnelListItem_Drop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(typeof(int))) return;
            int sourceIndex = (int)e.Data.GetData(typeof(int));
            Animate(CardOffset, TranslateTransform.YProperty, 0);
            if (sourceIndex != Index) MoveRequested?.Invoke(sourceIndex, Index);
            e.Handled = true;
        }

        private static void Animate(IAnimatable target, DependencyProperty property, double value)
        {
            target.BeginAnimation(property, new DoubleAnimation(value, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }

        private sealed class DragPreviewAdorner : Adorner
        {
            private readonly VisualBrush _brush;
            private readonly Size _size;
            private readonly Point _offset;
            private Point _position;

            public DragPreviewAdorner(UIElement adornedElement, UIElement preview, Point offset)
                : base(adornedElement)
            {
                IsHitTestVisible = false;
                Opacity = 0.9;
                _brush = new VisualBrush(preview);
                _size = preview.RenderSize;
                _offset = offset;
            }

            public void Update(Point position)
            {
                _position = position;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                drawingContext.DrawRoundedRectangle(_brush, null,
                    new Rect(_position.X - _offset.X, _position.Y - _offset.Y, _size.Width, _size.Height), 8, 8);
            }
        }
    }
}
