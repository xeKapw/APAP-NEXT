using System.Windows;
using System.Windows.Controls;

namespace Apap.Desktop;

internal static class Program
{
    private static Dictionary<string, string> _words = [];
    private static readonly string Content = Path.Combine(AppContext.BaseDirectory, "content");
    public static string Text(string key) => _words.GetValueOrDefault(key, key);

    internal static void LoadText()
    {
        _words = JsonFile.Read<Dictionary<string, string>>(Path.Combine(Content, "ui", "engine-zh.json"));
        foreach (var entry in JsonFile.Read<Dictionary<string, string>>(Path.Combine(Content, "ui", "zh-CN.json")))
            _words.TryAdd(entry.Key, entry.Value);
    }

    [STAThread]
    public static int Main(string[] args)
    {
        string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "APAP-NEXT");
        int index = Array.IndexOf(args, "--data");
        if (index >= 0 && index + 1 < args.Length) data = Path.GetFullPath(args[index + 1]);
        bool child = args.FirstOrDefault() == "--next-child";
        bool restart = args.FirstOrDefault() == "--wait-parent";
        if (!restart && !child && Elevation.RelaunchIfNeeded(data, index >= 0 && index + 1 < args.Length)) return 0;
        try
        {
            if (child) return SessionRpc.WorkerAsync(args, data, Content).GetAwaiter().GetResult();
            LoadText();
            if (restart)
            {
                if (args.Length != 4 || index != 2 || !int.TryParse(args[1], out int pid) || pid <= 0) return 1;
                try
                {
                    using var parent = System.Diagnostics.Process.GetProcessById(pid);
                    if (!parent.WaitForExit(60000))
                    {
                        MessageBox.Show(Text("session.restartTimeout"), Text("app.title"));
                        return 1;
                    }
                }
                catch (ArgumentException) { /* Already exited. */ }
            }
            using var single = new Mutex(true, @"Global\ApapNext.Workbench", out bool first);
            using var legacy = new Mutex(true, @"Local\ApapNext.Workbench", out bool localFirst);
            const string activation = @"Local\ApapNext.Workbench.Activate";
            if (!first || !localFirst)
            {
                try
                {
                    if (EventWaitHandle.TryOpenExisting(activation, out var signal))
                    {
                        using (signal) signal.Set();
                        return 0;
                    }
                }
                catch (UnauthorizedAccessException) { }
                MessageBox.Show(Text("app.duplicate"), Text("app.title"));
                return 0;
            }
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var controller = new SessionController(data, Content);
            app.DispatcherUnhandledException += (_, error) =>
            {
                error.Handled = true;
                controller.Fault(error.Exception);
            };
            controller.Start();
            using var restore = new EventWaitHandle(false, EventResetMode.AutoReset, activation);
            var listener = ThreadPool.RegisterWaitForSingleObject(restore, (_, _) =>
            {
                app.Dispatcher.InvokeAsync(() =>
                {
                    if (app.MainWindow is Shell shell) shell.ActivateWorkbench();
                });
            }, null, Timeout.Infinite, false);
            try { return app.Run(); }
            finally { listener.Unregister(null); }
        }
        catch (Exception error)
        {
            if (child) return 1;
            MessageBox.Show(Text("app.startup") + " · " + error.GetType().Name, Text("app.title"));
            return 1;
        }
    }
}

internal sealed partial class Shell : Window
{
    private readonly Workbench? _workspace;
    private readonly SessionRpc? _remote;
    private readonly SessionController _controller;
    private readonly CancellationTokenSource _closing = new();
    private MapOverlay? _map;
    private readonly WindowFrame _frame;
    private static string T(string key) => Program.Text(key);

    public Shell(SessionController controller, Workbench? workspace, SessionRpc? remote)
    {
        _controller = controller;
        _remote = remote;
        _workspace = workspace;
        Title = T("app.title");
        AttachBranding();
        Content = _frame = new WindowFrame(this, remote != null);
        MinWidth = Math.Min(1000, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(650, SystemParameters.WorkArea.Height);
        Width = Math.Min(1440, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(900, SystemParameters.WorkArea.Height * .93);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _frame.Body.Content = new TextBlock
        {
            Text = Title, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = DesktopTheme.Brush("Green"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        Loaded += async (_, _) =>
        {
            if (_closing.IsCancellationRequested) return;
            if (workspace != null)
            {
                _map = new MapOverlay(workspace);
                _map.Attach(_closing.Token);
                new CombatOverlay(workspace).Attach(_closing.Token);
            }
            await OpenWeb();
        };
    }

    public void ShowProblem(string reason, bool missingWebView = false)
    {
        if (_closing.IsCancellationRequested) return;
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new TextBlock { Text = reason, FontSize = 16, Foreground = DesktopTheme.Brush("Ink"), Margin = new Thickness(0,0,0,14) });
        void Control(string key, Action action)
        {
            var b = new Button { Content = T(key), Padding = new Thickness(10), Margin = new Thickness(0, 4, 0, 0) };
            b.Click += (_, _) => action();
            panel.Children.Add(b);
        }
        if (missingWebView)
        {
            Control("app.downloadWebview", () =>
            {
                try
                {
                    using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        "https://developer.microsoft.com/microsoft-edge/webview2/#download-section") { UseShellExecute = true });
                }
                catch (System.ComponentModel.Win32Exception) { MessageBox.Show(this, T("app.webviewUrl")); }
            });
        }
        Control("app.pause", _controller.Pause);
        Control("app.stop", _controller.Stop);
        Control("app.reload", () => _ = OpenWeb());
        ResetView();
        _frame.Body.Content = panel;
    }
}
