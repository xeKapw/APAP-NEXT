using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Apap.Desktop;

/// <summary>推箱子解谜窗口。只加载随包 web/puzzle 的本地页面，不进入任务与子会话通信。</summary>
internal sealed class PuzzleWindow : Window
{
    private const string Host = "next.local";
    private const string Page = "https://" + Host + "/puzzle/index.html";
    private readonly CoreWebView2Environment _environment;
    private readonly WebView2 _web = new() { AllowExternalDrop = false };

    public PuzzleWindow(CoreWebView2Environment environment, Window owner)
    {
        _environment = environment;
        Title = $"{Program.Text("puzzle.title")} · {Program.Text("app.title")}";
        Owner = owner;
        Icon = owner.Icon;
        Width = Math.Min(1280, SystemParameters.WorkArea.Width * .94);
        Height = Math.Min(880, SystemParameters.WorkArea.Height * .93);
        MinWidth = Math.Min(980, SystemParameters.WorkArea.Width);
        MinHeight = Math.Min(640, SystemParameters.WorkArea.Height);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(245, 246, 248));
        Content = _web;
        Loaded += async (_, _) => await OpenAsync();
        Closed += (_, _) => _web.Dispose();
    }

    private async Task OpenAsync()
    {
        try
        {
            await _web.EnsureCoreWebView2Async(_environment);
            CoreWebView2 core = _web.CoreWebView2;
            CoreWebView2Settings settings = core.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsWebMessageEnabled = false;
            string root = Path.Combine(AppContext.BaseDirectory, "web");
            core.SetVirtualHostNameToFolderMapping(Host, root, CoreWebView2HostResourceAccessKind.Deny);
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://" + Host + "/puzzle/", StringComparison.Ordinal)) e.Cancel = true;
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.Navigate(Page);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError("Puzzle window: {0}", error);
            MessageBox.Show(this, Program.Text("puzzle.loadFailed"), Program.Text("puzzle.title"));
            Close();
        }
    }
}
