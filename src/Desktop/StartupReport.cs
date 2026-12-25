using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Apap.Windows;

namespace Apap.Desktop;

internal sealed class StartupReport : IDisposable
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly string environment;
    readonly CancellationToken cancel;
    string? summary, report;
    public SessionStartup Startup { get; } = new();
    static string T(string key) => Program.Text(key);
    string Progress => $"{T("session.phase." + Startup.Stage)} · {Startup.Milliseconds / 1000.0:F1} s";

    public StartupReport(string environment, TextBlock status, CancellationToken token)
    {
        this.environment = environment;
        cancel = token;
        status.Text = Progress;
        timer.Tick += (_, _) => { if (!token.IsCancellationRequested) status.Text = Progress; };
        timer.Start();
    }

    public static string Describe(SessionEnvironmentReport result) =>
        $"APAP-NEXT {typeof(Program).Assembly.GetName().Version} | {result.Items.First(i => i.Key == "system").Detail} | " +
        string.Join(" ", result.Items.Select(i => $"{i.Key}={(i.Ok ? i.Experimental ? "experimental" : "ok" : "failed")}"));

    public static string Check(string command, SessionEnvironmentReport result) =>
        $"{T("session.check")} {command} | {Describe(result)} | " + string.Join(" ", result.Items.Where(i => !i.Ok)
            .Select(i => T("session.item." + i.Key) + (i.Key == "slot" ? $" {i.Detail} {i.Reason}" : "") +
                (i.Reason == null ? "" : ":" + T(i.Reason)))) +
        (result.Error == null ? "" : " " + T(result.Error));

    public string Detail => report!.Replace('\n', ' ');

    public void AppendExit(string? previous, string? current)
    {
        if (previous != null) report += $"\npreviousExit: {previous}";
        if (current != null) report += $"\nexit: {current}";
    }

    public void AppendCleanup(string code)
    {
        var warning = $"\n{T("session.cleanupFailed")} {code}";
        summary += warning;
        report += warning;
    }

    public void Complete(Exception? error = null, string? loss = null)
    {
        // A disconnect can still arrive while the game error dialog is open.
        timer.Stop();
        string? key = error switch
        {
            _ when loss != null && error?.Message != "session.guardFailed" => "session.lost",
            null => null,
            SessionRpc.StartupFailure worker => worker.Key,
            DataError problem => problem.Key,
            OperationCanceledException when cancel.IsCancellationRequested => "session.cancelled",
            OperationCanceledException or TimeoutException when Startup.Stage == StartupStage.Handshake => "session.handshakeTimeout",
            OperationCanceledException when Startup.Stage == StartupStage.Worker => "session.workerTimeout",
            _ when error.Message.StartsWith("session.", StringComparison.Ordinal) && T(error.Message) != error.Message => error.Message,
            _ when Startup.Stage == StartupStage.Handshake => "session.handshakeFailed",
            _ => "session.hostCommand"
        };
        if (key != null && T(key) == key) key = "session.hostCommand";
        var result = Startup.Finish(key);
        string code = Startup.Native ?? (error switch
        {
            SessionRpc.StartupFailure init => $"HRESULT=0x{init.Code:X8}",
            null => "",
            _ => $"CLR=0x{error.HResult:X8}"
        });
        if (loss != null) code += " " + loss;
        if (Startup.Failure is { } primary && primary != result) code += " " + primary;
        summary = $"{T(result)}\n\n{Progress}\n{result} {code}".TrimEnd();
        if (Startup.SocketConnectFailed && result is "session.rdpFailed" or "session.reconnectFailed")
            summary += "\n" + T("session.socketConnectFailed");
        if (Startup.Experimental && error != null && Startup.Stage is >= StartupStage.Rdp and <= StartupStage.Desktop &&
            result is not ("session.cancelled" or "session.authInvalid" or "session.authExpired" or "session.authDenied"))
            summary += "\n" + T("session.homeConnectFailed");
        if (Startup.Cleanup != null) summary += $"\n{T("session.cleanupFailed")} {Startup.Cleanup}";
        report = $"{DateTimeOffset.Now:O} {environment}\n{summary}\nms: {Startup.Timeline} > end@{Startup.Milliseconds}";
    }

    public void Show(Window owner) => WorkbenchDialog.Notify(owner, "session.failed", summary!, report);
    public void Dispose() => timer.Stop();
}
