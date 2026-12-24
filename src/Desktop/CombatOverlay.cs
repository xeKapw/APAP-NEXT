using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Apap.Games.AzurPromilia.Vision;
using Apap.Windows;

namespace Apap.Desktop;

// A separate transparent window keeps the game image and the manual screenshot clean.
internal sealed class CombatOverlay(Workbench workspace) : FrameworkElement
{
    private Window? _window;
    private nint _handle;
    private bool _excluded, _regions;
    private PixelRect _client;
    private CombatSample? _sample;
    private readonly List<Rect> _labels = [];
    private static readonly Typeface Font = new("Microsoft YaHei UI");
    private static readonly Brush Back = new SolidColorBrush(Color.FromArgb(222, 11, 21, 32));
    private static readonly Pen Shadow = new(new SolidColorBrush(Color.FromArgb(145, 6, 15, 27)), 3);
    private static readonly Pen[] Pens =
    [
        new(new SolidColorBrush(Color.FromArgb(200, 190, 210, 230)), 1) { DashStyle = DashStyles.Dash },
        new(new SolidColorBrush(Color.FromRgb(92, 242, 201)), 1.6),
        new(new SolidColorBrush(Color.FromRgb(255, 223, 93)), 2),
        new(new SolidColorBrush(Color.FromRgb(255, 152, 91)), 1.6),
        new(new SolidColorBrush(Color.FromRgb(213, 168, 255)), 1.8)
    ];

    internal void Attach(CancellationToken closing)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background);
        timer.Tick += (_, _) =>
        {
            try
            {
                UpdateWindow();
                int ms = workspace.DisplayOptions.Combat?.Enabled == true ? 48 : 400;
                if (timer.Interval.TotalMilliseconds != ms) timer.Interval = TimeSpan.FromMilliseconds(ms);
            }
            catch (Exception error) { timer.Stop(); _window?.Hide(); workspace.NoteFault(error); }
        };
        timer.Start();
        closing.Register(() => { timer.Stop(); _window?.Close(); });
    }

    private void UpdateWindow()
    {
        var view = workspace.CombatView;
        if (workspace.DisplayOptions.Combat is not { Enabled: true } options || view == null ||
            view.Capture != workspace.Capture || OverlayWindow.Bounds(view.Window) is not { } bounds ||
            bounds.Width != view.Width || bounds.Height != view.Height)
        {
            if (_window?.IsVisible == true) _window.Hide();
            _sample = null;
            return;
        }
        if (_window == null)
        {
            _window = new Window
            {
                AllowsTransparency = true, WindowStyle = WindowStyle.None, ShowActivated = false,
                Background = Brushes.Transparent, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
                Topmost = true, Width = 1, Height = 1, Focusable = false, IsHitTestVisible = false, Content = this
            };
            _handle = new WindowInteropHelper(_window).EnsureHandle();
            _excluded = OverlayWindow.Prepare(_handle);
        }
        if (!_excluded && view.Source == Apap.Core.CaptureMode.Dxgi)
        {
            if (_window.IsVisible) _window.Hide();
            return;
        }
        if (!_window.IsVisible || bounds != _client)
        {
            _client = bounds;
            OverlayWindow.Place(_handle, bounds, through: true);
            if (!_window.IsVisible)
            {
                _window.Show();
                OverlayWindow.Place(_handle, bounds, through: true);
            }
        }
        if (ReferenceEquals(view, _sample) && _regions == options.Regions) return;
        _sample = view;
        _regions = options.Regions;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_sample is not { } view || ActualWidth <= 0 || ActualHeight <= 0) return;
        double sx = ActualWidth / view.Width, sy = ActualHeight / view.Height;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var size = Math.Clamp(ActualHeight / 76, 11, 17);
        _labels.Clear();
        foreach (var box in view.Boxes)
        {
            bool region = box.Style == BoxStyle.Region;
            if (!_regions && region) continue;
            var pen = Pens[(int)box.Style];
            var a = box.Area;
            var rect = new Rect(a.X * sx, a.Y * sy, a.Width * sx, a.Height * sy);
            void Stroke(Pen line)
            {
                if (box.Circle)
                    dc.DrawEllipse(null, line, new(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2),
                        rect.Width / 2, rect.Height / 2);
                else dc.DrawRoundedRectangle(null, line, rect, 2, 2);
            }
            if (!region && rect.Height > 4) Stroke(Shadow);
            Stroke(pen);
            if (box.Label.Length == 0) continue;
            string label = Program.Text(box.Label);
            string value = box.Detail.Length == 0 ? label : label + "  " + box.Detail;
            var text = new FormattedText(value, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                Font, size, pen.Brush, dpi);
            double w = text.Width + 10, h = text.Height + 4;
            double x = Math.Clamp(rect.Left, 0, Math.Max(0, ActualWidth - w));
            // The two gauges are only a few pixels apart. Keep the labels for
            // the lower strip and its prompt below the bars.
            bool below = box.Label is "boxes.white" or "boxes.fury" or "boxes.furyHit";
            double y = below ? rect.Bottom + 3 : rect.Top - h - 3;
            var tag = new Rect(x, y < 0 ? rect.Bottom + 3 : y, w, h);
            for (int i = 0; i < 6 && _labels.Exists(tag.IntersectsWith); i++)
            {
                if (i == 0) tag.Y = rect.Bottom + 4;
                else tag.Y += h + 2;
                if (tag.Bottom > ActualHeight) tag.Y = Math.Max(0, y - h * i);
            }
            _labels.Add(tag);
            dc.DrawRoundedRectangle(Back, null, tag, 4, 4);
            dc.DrawText(text, new(tag.X + 5, tag.Y + 2));
        }
    }
}
