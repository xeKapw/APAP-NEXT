using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Apap.Windows;

namespace Apap.Desktop;

// Keep the native caption independent of the WebView, including loading and error screens.
internal partial class WindowFrame : Grid
{
    private const double Grip = 5;

    internal WindowFrame(Window owner, bool childSession)
    {
        InitializeComponent();
        DesktopTheme.ApplyTo(Resources);
        SessionMode.Text = Program.Text(childSession ? "session.event" : "window.localSession");
        VersionLabel.Text = Program.Text("unit.version").Replace("{version}", Workbench.VersionText);
        WindowChrome.SetWindowChrome(owner, new WindowChrome
        {
            CaptionHeight = Caption.Height - Grip,
            ResizeBorderThickness = new Thickness(Grip),
            // A zero glass margin gives WPF a rectangular window region that blocks DWM rounding.
            GlassFrameThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            UseAeroCaptionButtons = false
        });
        owner.SourceInitialized += (_, _) => WindowAppearance.RoundCorners(new WindowInteropHelper(owner).Handle);
        Label(Minimize, "window.minimize");
        Label(Exit, "common.close");
        Minimize.Click += (_, _) => SystemCommands.MinimizeWindow(owner);
        Maximize.Click += (_, _) =>
        {
            if (owner.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(owner);
            else SystemCommands.MaximizeWindow(owner);
        };
        Exit.Click += (_, _) => SystemCommands.CloseWindow(owner);
        owner.StateChanged += (_, _) => LayoutCaption(owner);
        owner.SizeChanged += (_, _) =>
        {
            if (owner.WindowState == WindowState.Maximized) FitToWorkArea(owner);
        };
        LayoutCaption(owner);
    }

    internal void ApplyTheme(JsonElement theme)
    {
        DesktopTheme.Read(theme);
        DesktopTheme.ApplyTo(Resources);
    }

    // Windows can place the resize borders of a maximized window outside its monitor.
    private void FitToWorkArea(Window owner)
    {
        if (PresentationSource.FromVisual(owner) == null) return;
        var work = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(owner).Handle).WorkingArea;
        var origin = owner.PointToScreen(default);
        var end = owner.PointToScreen(new Point(owner.ActualWidth, owner.ActualHeight));
        var dpi = VisualTreeHelper.GetDpi(owner);
        Margin = new Thickness(
            Math.Max(0, work.Left - origin.X) / dpi.DpiScaleX,
            Math.Max(0, work.Top - origin.Y) / dpi.DpiScaleY,
            Math.Max(0, end.X - work.Right) / dpi.DpiScaleX,
            Math.Max(0, end.Y - work.Bottom) / dpi.DpiScaleY);
        WindowChrome.GetWindowChrome(owner).CaptionHeight = Caption.Height - Grip + Margin.Top;
    }

    private void LayoutCaption(Window owner)
    {
        if (owner.WindowState == WindowState.Minimized) return;
        bool maximized = owner.WindowState == WindowState.Maximized;
        if (maximized) FitToWorkArea(owner);
        else
        {
            Margin = default;
            WindowChrome.GetWindowChrome(owner).CaptionHeight = Caption.Height - Grip;
        }
        // The native browser owns its client area. Leave the outer edges to WPF.
        Body.Margin = maximized ? default : new Thickness(Grip, 0, Grip, Grip);
        Maximize.Content = maximized ? "\uE923" : "\uE922";
        Label(Maximize, maximized ? "window.restore" : "window.maximize");
    }

    private static void Label(Button button, string key)
    {
        string name = Program.Text(key);
        button.ToolTip = name;
        AutomationProperties.SetName(button, name);
    }
}
