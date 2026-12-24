using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Apap.Desktop;

// The WebView is torn down during a backend switch. Keep its last palette on the dispatcher.
internal partial class WorkbenchDialog : Window
{
    private static readonly string[] Keys = ["Panel", "Ink", "Sub", "Stroke", "Muted", "Accent", "Green", "Active", "Primary", "OnPrimary"];
    private static string[] _colors = ["#fff", "#202633", "#576170", "#e8eaee", "#f4f6f7", "#199651", "#128445", "#e2f5e9", "#199651", "#fff"];

    internal static void ApplyTheme(JsonElement theme)
    {
        if (theme.ValueKind != JsonValueKind.Array || theme.GetArrayLength() != Keys.Length) return;
        var colors = theme.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "").ToArray();
        if (colors[8] == "") { colors[8] = colors[5]; colors[9] = "#fff"; }
        if (colors.All(s => s.Length is 4 or 7 && s[0] == '#' && s.Skip(1).All(char.IsAsciiHexDigit))) _colors = colors;
    }

    private WorkbenchDialog(Window? owner, string heading, string body)
    {
        InitializeComponent();
        for (int i = 0; i < Keys.Length; i++)
            Resources[Keys[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_colors[i]));
        if (owner is { IsVisible: true })
        {
            Owner = owner;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        Title = Heading.Text = Program.Text(heading);
        Description.Text = body;
        CancelAction.Content = Program.Text("common.cancel");
        AcceptAction.Content = Program.Text("dialog.acknowledge");
        Heading.MouseLeftButtonDown += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed) DragMove(); };
    }

    internal static bool Confirm(Window owner, string heading, string body, string action)
    {
        var dialog = new WorkbenchDialog(owner, heading, body);
        dialog.CancelAction.IsCancel = true;
        dialog.Loaded += (_, _) => dialog.CancelAction.Focus();
        dialog.AcceptAction.Content = Program.Text(action);
        dialog.AcceptAction.Click += (_, _) => dialog.DialogResult = true;
        return dialog.ShowDialog() == true;
    }

    internal static void Notify(Window? owner, string heading, string body, string? report = null)
    {
        var dialog = new WorkbenchDialog(owner, heading, body);
        dialog.Glyph.Data = Geometry.Parse("M12,2 A10,10 0 1 0 12,22 A10,10 0 1 0 12,2 Z M12,10 V17 M12,6 V8");
        if (report == null) dialog.CancelAction.Visibility = Visibility.Collapsed;
        else
        {
            dialog.CancelAction.Content = Program.Text("session.copy");
            dialog.CancelAction.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(report);
                    dialog.CancelAction.Content = Program.Text("session.copied");
                }
                catch (System.Runtime.InteropServices.ExternalException)
                {
                    dialog.CancelAction.Content = Program.Text("session.copyRetry");
                }
            };
        }
        dialog.AcceptAction.IsDefault = true;
        dialog.AcceptAction.IsCancel = true;
        dialog.AcceptAction.Click += (_, _) => dialog.Close();
        dialog.ShowDialog();
    }

    private bool _retry;

    internal void BeginCleanup()
    {
        ResetRetry("session.retryLogoff");
        CancelAction.Visibility = Visibility.Collapsed;
        AcceptAction.Click += (_, _) => { _retry = true; AcceptAction.IsEnabled = false; };
    }

    internal void ResetRetry(string action)
    {
        _retry = false;
        Actions.Visibility = Visibility.Collapsed;
        AcceptAction.Content = Program.Text(action);
    }

    internal bool RetryRequested()
    {
        Actions.Visibility = AcceptAction.Visibility = Visibility.Visible;
        if (!_retry) { AcceptAction.IsEnabled = true; return false; }
        _retry = false;
        return true;
    }

    internal static WorkbenchDialog Switching(bool connect)
    {
        var dialog = new WorkbenchDialog(null, connect ? "session.connect" : "session.disconnect",
            Program.Text(connect ? "session.opening" : "session.closing"));
        dialog.Track.Visibility = Visibility.Visible;
        dialog.AcceptAction.Visibility = Visibility.Collapsed;
        if (!connect) dialog.Actions.Visibility = Visibility.Collapsed;
        else dialog.CancelAction.Click += (_, _) => dialog.Close();
        return dialog;
    }
}
