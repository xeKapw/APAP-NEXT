using Apap.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using System.Windows;
using System.Windows.Controls;

namespace Apap.Desktop;

internal sealed partial class Shell
{
    private const string HubAddress = "https://ap.88480721.xyz/next/";
    private WebView2? _hub;
    private bool _hubReady;
    private string? _hubTheme;

    // WebView2 hosts sibling HWNDs. WPF Grid child order alone cannot place one over the other.
    private void ShowHubLayer(WebView2 view)
    {
        if (_hub == view && view.IsVisible && view.CoreWebView2 != null &&
            !WindowAppearance.RaiseChild(view.Handle))
            HubEvent(new { type = "error" });
    }

    private void CloseHub()
    {
        var view = _hub;
        _hub = null;
        _hubReady = false;
        if (view == null) return;
        if (view.Parent is Grid grid) grid.Children.Remove(view);
        view.Dispose();
    }

    private void HubEvent(object value)
    {
        if (!_closing.IsCancellationRequested && _ready)
            _web?.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { @event = "hub", value }));
    }

    // No desktop command dispatcher or host objects on the network WebView.
    private async Task HubView(JsonElement body)
    {
        string? action = body.GetProperty("action").GetString();
        if (action == "close") { CloseHub(); return; }
        if (action == "send")
        {
            if (!_hubReady || _hub?.CoreWebView2 is not { Source: HubAddress } target)
                throw new DataError("hub.unavailable");
            target.PostWebMessageAsJson(body.GetProperty("message").GetRawText());
            return;
        }
        if (action == "hide")
        {
            if (_hub != null) _hub.Visibility = Visibility.Hidden;
            return;
        }
        if (action != "show" || _web?.Parent is not Grid grid) return;
        var view = _hub;
        bool first = view == null;
        if (view == null)
        {
            view = _hub = new WebView2 { AllowExternalDrop = false };
            view.IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) ShowHubLayer(view);
            };
            grid.Children.Add(view);
        }
        // CSS pixels and WPF units can differ even on one display. Both views fill the same grid.
        double Edge(string key) => Math.Clamp(body.GetProperty(key).GetDouble(), 0, 1);
        view.Margin = new Thickness(Edge("left") * grid.ActualWidth, Edge("top") * grid.ActualHeight,
            (1 - Edge("right")) * grid.ActualWidth, (1 - Edge("bottom")) * grid.ActualHeight);
        view.Visibility = Visibility.Visible;
        var theme = body.GetProperty("theme").GetRawText();
        if (!first && theme == _hubTheme) return;
        _hubTheme = theme;
        if (!first)
        {
            if (_hubReady && view.CoreWebView2 is { Source: HubAddress } current)
                current.PostWebMessageAsJson(_hubTheme);
            return;
        }
        try
        {
            await view.EnsureCoreWebView2Async(_web.CoreWebView2.Environment);
            if (_hub != view) return;
            ShowHubLayer(view);
            var core = view.CoreWebView2;
            core.Settings.AreHostObjectsAllowed = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.NavigationStarting += (_, e) =>
            {
                e.Cancel = _hub != view || !Uri.TryCreate(e.Uri,UriKind.Absolute,out var uri) ||
                    uri.GetLeftPart(UriPartial.Path) != HubAddress;
                if (!e.Cancel) _hubReady = false;
            };
            core.NavigationCompleted += (_, e) =>
            {
                if (_hub == view && !e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                    HubEvent(new { type = "error" });
            };
            core.DownloadStarting += (_, e) =>
            {
                var url = e.DownloadOperation.Uri;
                if (!System.Text.RegularExpressions.Regex.IsMatch(url,
                    @"^https://ap\.88480721\.xyz/api/(next/resources/[a-f0-9]{32}|admin/diagnostics/[\w-]+)/download$"))
                    e.Cancel = true;
                else e.ResultFilePath = Path.Combine(Path.GetDirectoryName(e.ResultFilePath)!,
                    "APAP-" + Guid.NewGuid().ToString("N") + ".zip");
            };
            core.WebMessageReceived += (_, e) =>
            {
                if (_hub != view || _sessionBlocked || _closing.IsCancellationRequested ||
                    e.Source != HubAddress || core.Source != HubAddress) return;
                try
                {
                    string raw = e.WebMessageAsJson;
                    if (raw.Length > 10*1024*1024) return;
                    using var doc = JsonDocument.Parse(raw,new() { MaxDepth = 48 });
                    var msg = doc.RootElement;
                    if (msg.ValueKind != JsonValueKind.Object || !msg.TryGetProperty("type", out var type) ||
                        type.ValueKind != JsonValueKind.String) return;
                    if (type.GetString() == "ready")
                    {
                        _hubReady = true;
                        core.PostWebMessageAsJson(_hubTheme!);
                    }
                    else if (!_hubReady || !view.IsVisible || type.GetString() is not ("choose" or "import")) return;
                    HubEvent(msg);
                }
                catch (JsonException) { }
            };
            core.Navigate(HubAddress);
        }
        catch when (_hub != view) { }
        catch { CloseHub(); throw new DataError("hub.unavailable"); }
    }
}
