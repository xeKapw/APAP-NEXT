using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Microsoft.Win32;

namespace Apap.Desktop;

internal sealed partial class Shell
{
    private const string Host = "next.local";
    private const string Origin = "https://" + Host + "/";
    private WebView2? _web;
    private bool _ready;
    private bool _visible = true;
    private bool _publisher;
    private bool _previewPage;

    private static bool Trusted(string? uri) => uri is Origin or Origin + "index.html";

    private async Task OpenWeb()
    {
        _ready = _previewPage = false;
        _web?.Dispose();
        try
        {
            string root = Path.Combine(AppContext.BaseDirectory, "web");
            if (!File.Exists(Path.Combine(root, "index.html"))) throw new FileNotFoundException();
            var environment = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_workspace.Root, "WebView2"),
                new CoreWebView2EnvironmentOptions("--disk-cache-size=67108864"));
            if (_closing.IsCancellationRequested) return;
            var browser = _web = new WebView2 { AllowExternalDrop = false };
            Content = browser;
            await browser.EnsureCoreWebView2Async(environment);
            if (browser != _web || _closing.IsCancellationRequested) return;
            var core = browser.CoreWebView2;
            var settings = core.Settings;
            settings.AreHostObjectsAllowed = false;
            settings.AreDefaultContextMenusEnabled = false;
            settings.AreDevToolsEnabled = false;
            settings.IsStatusBarEnabled = false;
            settings.IsZoomControlEnabled = false;
            settings.IsWebMessageEnabled = true;
            core.SetVirtualHostNameToFolderMapping(Host, root, CoreWebView2HostResourceAccessKind.Deny);
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += Serve;
            core.NavigationStarting += (_, e) => e.Cancel = !Trusted(e.Uri);
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                    CoreWebView2ProcessFailedKind.RenderProcessExited) ShowProblem(T("app.webview"));
            };
            core.WebMessageReceived += Receive;
            core.NavigationCompleted += (_, e) =>
            {
                _ready = e.IsSuccess;
                if (!_ready) ShowProblem(T("app.webview"));
            };
            core.Navigate(Origin + "index.html");
            if (!_publisher)
            {
                _publisher = true;
                StateChanged += (_, _) => _visible = WindowState != WindowState.Minimized && IsVisible;
                IsVisibleChanged += (_, _) => _visible = IsVisible && WindowState != WindowState.Minimized;
                _ = Publish();
            }
        }
        catch (Exception error)
        {
            ShowProblem(T("app.webview") + " · " + error.GetType().Name);
        }
    }

    private void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var core = (CoreWebView2)sender!;
        var uri = new Uri(args.Request.Uri);
        if (uri.Scheme is "blob" or "data") return;
        if (uri.Scheme == "https" && uri.Host == Host && uri.IsDefaultPort && args.Request.Method == "GET") return;
        // The static WebView folder mapping takes precedence over handlers. Keep private image data on its own origin.
        bool webp = uri.AbsolutePath is "/icons/egg.webp" or "/icons/special.webp";
        bool icon = webp || uri.AbsolutePath is "/icons/cursor-500185.png" or "/icons/cursor-500360.png";
        bool cursor = uri.AbsolutePath.StartsWith("/cursors/", StringComparison.Ordinal)
            && uri.AbsolutePath.EndsWith(".png", StringComparison.Ordinal);
        bool kibo = uri.AbsolutePath.StartsWith("/kibo/", StringComparison.Ordinal);
        bool tile = uri.AbsolutePath == "/tile";
        bool overview = uri.AbsolutePath == "/overview.jpg";
        if (uri.Scheme != "https" || uri.Host != "atlas.next.invalid" || !uri.IsDefaultPort ||
            (!icon && !cursor && !kibo && !tile && !overview && uri.AbsolutePath != "/current.png") || args.Request.Method != "GET")
        {
            args.Response = core.Environment.CreateWebResourceResponse(null, 403, "Forbidden", "");
            return;
        }
        if (cursor)
        {
            var cancel = _closing.Token;
            ServeGenerated(core, args, () => _workspace.CursorImage(uri.AbsolutePath[9..^4], cancel), "private, max-age=3600");
            return;
        }
        if (kibo)
        {
            var bytes = _workspace.KiboImage(uri.AbsolutePath);
            args.Response = bytes == null
                ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : core.Environment.CreateWebResourceResponse(new MemoryStream(bytes, writable: false), 200, "OK",
                    "Content-Type: image/png\r\nCache-Control: private, max-age=300\r\nX-Content-Type-Options: nosniff");
            return;
        }
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var map = query["map"];
        if (tile)
        {
            if (!int.TryParse(query["z"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int z) ||
                !int.TryParse(query["x"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int x) ||
                !int.TryParse(query["y"], NumberStyles.Integer, CultureInfo.InvariantCulture, out int y))
            {
                args.Response = core.Environment.CreateWebResourceResponse(null, 400, "Bad Request", "");
                return;
            }
            ServeGenerated(core, args, () => Task.FromResult(_workspace.AtlasTile(map, z, x, y)));
            return;
        }
        if (overview)
        {
            ServeGenerated(core, args, () => Task.FromResult(_workspace.AtlasOverview(map)));
            return;
        }
        string? path = icon ? _workspace.IconPath(Path.GetFileName(uri.AbsolutePath))
            : _workspace.AtlasPath(map);
        if (path != null)
        {
            try
            {
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                string cache = !icon && !string.IsNullOrEmpty(query["v"])
                    ? "private, max-age=31536000, immutable" : "no-store";
                args.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK",
                    $"Content-Type: {(webp ? "image/webp" : "image/png")}\r\nCache-Control: {cache}\r\nX-Content-Type-Options: nosniff");
                return;
            }
            catch (IOException) { }
        }
        args.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "");
    }

    private async void ServeGenerated(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs args,
        Func<Task<(byte[] Bytes, string ContentType)?>> render, string cache = "private, max-age=31536000, immutable")
    {
        var deferral = args.GetDeferral();
        try
        {
            var result = await Task.Run(render);
            if (_closing.IsCancellationRequested) return;
            args.Response = result == null
                ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
                : core.Environment.CreateWebResourceResponse(new MemoryStream(result.Value.Bytes, writable: false),
                    200, "OK",
                    $"Content-Type: {result.Value.ContentType}\r\nCache-Control: {cache}\r\nX-Content-Type-Options: nosniff");
        }
        catch (Exception error)
        {
            if (!_closing.IsCancellationRequested)
            {
                _workspace.NoteFault(error);
                try { args.Response = core.Environment.CreateWebResourceResponse(null, 500, "Error", ""); }
                catch (Exception) { }
            }
        }
        finally
        {
            try { deferral.Complete(); }
            catch (Exception) { }
        }
    }

    private async Task Publish()
    {
        var cancel = _closing.Token;
        string? prior = null;
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                bool paint = _visible && _ready;
                bool preview = paint && _previewPage;
                string? payload = await Task.Run(() =>
                {
                    _workspace.Maintain(preview);
                    if (!paint) return null;
                    var snapshot = _workspace.Snapshot(true);
                    return JsonSerializer.Serialize(new { @event = "tick", data = snapshot }, JsonFile.Options);
                }, cancel);
                if (payload != null && payload != prior && !cancel.IsCancellationRequested && _ready)
                {
                    _web?.CoreWebView2?.PostWebMessageAsJson(payload);
                    prior = payload;
                }
                await Task.Delay(paint ? 170 : 900, cancel);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                if (!cancel.IsCancellationRequested)
                {
                    _workspace.NoteFault(error);
                    await Task.Delay(850);
                }
            }
        }
    }

    private static string ReadFileName(string? name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string((name ?? "").Where(c => !invalid.Contains(c)).Take(80).ToArray());
    }

    private string? Dialog(string command, JsonElement body)
    {
        if (command == "start" && body.TryGetProperty("workflow", out var flow) &&
            flow.TryGetProperty("shutdown", out var seconds) && seconds.GetInt32() > 0)
            return MessageBox.Show(this, T("wf.powerPrompt"), T("task.shutdown"), MessageBoxButton.YesNo,
                MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes ? "confirmed" : null;
        if (command == "importPack" && body.GetProperty("folder").GetBoolean())
        {
            var picker = new OpenFolderDialog { Title = T("dialog.folder"), Multiselect = false };
            return picker.ShowDialog(this) == true ? picker.FolderName : null;
        }
        FileDialog? dialog = command switch
        {
            "chooseMap" => new OpenFileDialog { Title = T("dialog.map"), Filter = T("filter.image") },
            "chooseExe" => new OpenFileDialog { Title = T("dialog.client"), Filter = T("filter.exe") },
            "exportWorkflow" => new SaveFileDialog
            {
                Title = T("wf.export"), Filter = T("wf.filter"), DefaultExt = ".json",
                FileName = "APAP-" + ReadFileName(body.GetProperty("plan").GetProperty("name").GetString()) + ".workflow.json"
            },
            "importRoute" => new OpenFileDialog { Title = T("dialog.route"), Filter = T("filter.json") },
            "importPack" => new OpenFileDialog { Title = T("dialog.pack"), Filter = T("filter.zip") },
            "exportPack" or "exportRoute" or "exportPlaylist" => new SaveFileDialog
            {
                Title = T("dialog.export"), Filter = T("filter.zip"), FileName = "APAP-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")
            },
            "diagnostics" => new SaveFileDialog
            {
                Title = T("dialog.diagnostics"), Filter = T("dialog.zip"), FileName = "APAP-NEXT-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")
            },
            _ => null
        };
        return dialog?.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private async void Receive(object? sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!Trusted(args.Source) || sender != _web?.CoreWebView2) return;
        string? id = null;
        string json = args.WebMessageAsJson;
        string reply;
        try
        {
            using var doc = JsonDocument.Parse(json, new() { MaxDepth = 48 });
            var message = doc.RootElement;
            id = message.GetProperty("id").GetString();
            if (!Guid.TryParse(id, out _)) return;
            var command = message.GetProperty("command").GetString() ?? "";
            var body = message.GetProperty("body");
            if (command == "watchPreview") _previewPage = body.GetProperty("visible").GetBoolean();
            int intent = _workspace.ReceiveControl(command);
            // A native file dialog must run after the WebView callback has returned.
            string? file = await Dispatcher.InvokeAsync(() => Dialog(command, body), DispatcherPriority.Normal);
            var cancel = _closing.Token;
            reply = await Task.Run(async () =>
            {
                object? data = await _workspace.InvokeAsync(command, body, file, intent, cancel);
                return JsonSerializer.Serialize(new { id, ok = true, data }, JsonFile.Options);
            }, cancel);
        }
        catch (Exception error)
        {
            string key = _workspace.NoteFault(error);
            reply = JsonSerializer.Serialize(new { id, ok = false, error = key });
        }
        if (_closing.IsCancellationRequested || !ReferenceEquals(sender, _web?.CoreWebView2)) return;
        try { _web?.CoreWebView2?.PostWebMessageAsJson(reply); }
        catch (InvalidOperationException) { _ready = false; }
    }
}
