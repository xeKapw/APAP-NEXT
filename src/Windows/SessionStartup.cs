using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.Json;

namespace Apap.Windows;

public enum StartupStage { Check, Guard, Credentials, Startup, Rdp, Logon, Desktop, Detach, RestoreViewer, Reconnect, VerifyViewer, Worker, Handshake, Game }

internal readonly record struct ChildSlot(uint Id, int Sessions, int Processes)
{
    internal string? Recheck(uint current, ChildSlot? previous) => current == uint.MaxValue ? null :
        current != Id ? "session.slotChanging" : Reason(previous);
    internal string Reason(ChildSlot? previous) => (Sessions, Processes) switch
    {
        (< 0, _) or (_, < 0) => "session.checkFailed",
        (> 0, _) => "session.busy",
        (_, > 0) => "session.processPending",
        _ when previous == this => "session.staleSlot",
        _ => "session.slotChanging"
    };
}

internal enum WindowFit { Wait, Adjust, Ready, Exhausted }

internal sealed class ChildWindowFit
{
    // WS_POPUP without WS_CAPTION or WS_THICKFRAME. Keep visibility and other unrelated flags.
    internal static uint Borderless(uint style) => (style & ~0x00C40000u) | 0x80000000u;

    private int _stable, _attempts;
    private int _splashGrace = 5;

    internal bool CanMeasure(int width, int height)
    {
        if (width <= 0 || height <= 0) return false;
        // Give a small startup splash time to disappear, but also fit a game saved at low resolution.
        if (_splashGrace > 0 && (width < 800 || height < 450))
        {
            _splashGrace--;
            return false;
        }
        _splashGrace = 0;
        return true;
    }

    internal WindowFit Observe(bool aligned)
    {
        if (aligned)
        {
            if (_stable == 5) return WindowFit.Wait;
            if (++_stable < 5) return WindowFit.Wait;
            _attempts = 0;
            return WindowFit.Ready;
        }
        _stable = 0;
        if (++_attempts <= 10) return WindowFit.Adjust;
        _attempts = 0;
        return WindowFit.Exhausted;
    }
}

internal sealed class ConsoleHandoff(int original)
{
    int consecutive;
    internal bool Stable(uint child, int state, bool console)
    {
        consecutive = original > 0 && child == original && state == 0 && console ? consecutive + 1 : 0;
        return consecutive >= 5;
    }
}

public enum LogoffResult { MissingLogon, HostRunning, UnknownSlot, OtherChild, UnknownSession, ReusedId, NotDisconnected, Occupied, Rejected, Sent }

internal sealed record ChildLogon(int Id, long Logon)
{
    internal LogoffResult? Blocked(int id, int parent, uint child, int state, long logon, bool automatic)
    {
        if (id <= 0 || id == parent || id != Id) return LogoffResult.OtherChild;
        if (Logon <= 0 || logon <= 0) return LogoffResult.MissingLogon;
        if (logon != Logon) return LogoffResult.ReusedId;
        if (child != uint.MaxValue && child != id) return LogoffResult.OtherChild;
        if (state != 4) return LogoffResult.NotDisconnected;
        return automatic && child != uint.MaxValue ? LogoffResult.Occupied : null;
    }
}

// Host messages may contain names, paths and command lines. Only fixed labels and numeric
// codes cross into the user-visible report. Never serialize the raw event or exception.
public sealed class SessionStartup
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly List<string> steps = ["Check@0"];
    volatile StartupStage stage;
    int? login;
    string? failure;
    string? native;
    public StartupStage Stage => stage;
    public long Milliseconds => clock.ElapsedMilliseconds;
    public string Timeline => string.Join(" > ", steps);
    internal void ConsoleSample(int parent, int original, uint child, int state) =>
        steps.Add($"UU(console={parent},original={original},child={child},wts={state})@{Milliseconds}");
    public string? Native => native;
    public string? Failure => failure;
    public string? Cleanup { get; internal set; }
    public string? Disconnect { get; private set; }
    public bool SocketConnectFailed { get; private set; }
    internal void RecordSlot(string phase, string slot) => steps.Add($"{phase}={slot}@{Milliseconds}");
    public bool Experimental { get; internal set; }
    public int HandoffSession { get; internal set; }
    volatile int ownedSession;
    public int OwnedSession => ownedSession;
    internal bool ConnectSent { get; set; }
    internal volatile bool ReplacementSeen;
    // A failed second connect can lose the new ID before either event or reply arrives.
    public bool Unconfirmed => ConnectSent && (ReplacementSeen ||
        HandoffSession > 0 && Stage is (StartupStage.Reconnect or StartupStage.VerifyViewer) ||
        OwnedSession == 0 && (Cleanup != null || Stage >= StartupStage.Rdp));

    internal bool Remember(int id, int parent)
    {
        if (id <= 0 || id == parent) return false;
        if (ownedSession != 0 && ownedSession != id) ReplacementSeen = true;
        if (ReplacementSeen) return false;
        ownedSession = id;
        return true;
    }

    public void Advance(StartupStage next)
    {
        if (next <= stage || !clock.IsRunning) return;
        steps.Add($"{next}@{Milliseconds}");
        stage = next;
        if (next >= StartupStage.Desktop) login = null;
    }

    // Called in wire order by the single reader, before the connect response is delivered.
    internal void Observe(JsonElement item)
    {
        if (item.TryGetProperty("event", out var kind) && kind.GetString() == "rdpLog" && clock.IsRunning &&
            item.TryGetProperty("channel", out var channel) && channel.GetString() is "RDPClient" or "LocalSessionManager" &&
            item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out int eventId))
        {
            steps.Add($"{channel.GetString()}.event={eventId}@{Milliseconds}");
            return;
        }
        if (kind.ValueKind == JsonValueKind.String && kind.GetString() is "logon" or "disconnect" or "fatal" &&
            item.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out int value))
        {
            if (kind.GetString() != "logon")
            {
                if (Disconnect != null) return;
                SocketConnectFailed = kind.GetString() == "disconnect" && value == 516;
                Disconnect = $"RDP.{kind.GetString()}={value}";
                if (item.TryGetProperty("extended", out var extra) && extra.ValueKind == JsonValueKind.Number && extra.TryGetInt32(out int extended))
                    Disconnect += $" extended={extended}";
                return;
            }
            // OnLogonError also reports warnings and normal transitions.
            if ((stage < StartupStage.Desktop || stage == StartupStage.Reconnect) && value is 0 or 1 or 2 or -1 or -6 or -1073741714 or -1073741715 or -1073741276) login = value;
            return;
        }
        if (!item.TryGetProperty("message", out var text) || text.ValueKind != JsonValueKind.String) return;
        StartupStage? step = text.GetString() switch
        {
            "stage.credentials" => StartupStage.Credentials, "stage.startup" => StartupStage.Startup,
            "stage.rdp" => StartupStage.Rdp, "stage.logon" => StartupStage.Logon,
            "stage.desktop" => StartupStage.Desktop, _ => null
        };
        if (step == null || !clock.IsRunning) return;
        if (stage == StartupStage.Reconnect)
        {
            steps.Add($"Reconnect.{step}@{Milliseconds}");
            if (step == StartupStage.Desktop) login = null;
        }
        else Advance(step.Value);
    }

    internal void Reject(JsonElement reply)
    {
        if (failure != null || !clock.IsRunning) return;
        string? reason = null;
        if (reply.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            if (data.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String) reason = code.GetString();
            if (data.TryGetProperty("hresult", out var hr) && hr.ValueKind == JsonValueKind.Number && hr.TryGetInt32(out int result))
                native = $"HRESULT=0x{result:X8}";
            if (data.TryGetProperty("native", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out int number))
                native = reason switch
                {
                    "task" => $"Task=0x{number:X8}",
                    "workerError" => $"HRESULT=0x{number:X8}",
                    _ => $"Win32={number}"
                };
        }
        if (Disconnect != null) native = $"{Disconnect} {native}".TrimEnd();
        if (login != null) native = $"Logon={login} {native}".TrimEnd();
        failure = reason switch
        {
            "cancelled" when stage is StartupStage.Credentials or StartupStage.Reconnect => "session.credentialsCancelled",
            "unsupported" => "session.environment",
            "taskApproval" => "session.taskApproval",
            "workerAdmin" => "session.workerAdmin",
            "workerUser" => "session.workerUser",
            "missing" when stage == StartupStage.Worker => "session.exeMissing",
            _ when login is 0 or -1073741715 => "session.authInvalid",
            _ when login is 1 or -1073741276 => "session.authExpired",
            _ when login is -1 or -6 or -1073741714 => "session.authDenied",
            _ when login == 2 => "session.logonFailed",
            "timeout" when stage is StartupStage.Rdp or StartupStage.Logon => stage >= StartupStage.Logon
                ? "session.desktopTimeout" : "session.connectTimeout",
            _ => StageError()
        };
    }

    string StageError() => stage switch
    {
        StartupStage.Credentials => "session.credentialFailed",
        StartupStage.Startup => "session.startupFailed",
        StartupStage.Rdp => "session.rdpFailed",
        StartupStage.Logon or StartupStage.Desktop => "session.logonFailed",
        StartupStage.Detach => "session.detachFailed",
        StartupStage.RestoreViewer => "session.viewerFailed",
        StartupStage.Reconnect or StartupStage.VerifyViewer => "session.reconnectFailed",
        StartupStage.Worker => "session.launchFailed",
        StartupStage.Handshake => "session.handshakeFailed",
        _ => "session.hostCommand"
    };

    public string Finish(string? key)
    {
        clock.Stop();
        if (key == null) return "session.connected";
        if (key is "session.guardFailed" or "session.lost" or "session.cancelled") return key;
        return failure ?? (key == "session.hostCommand" ? StageError() : key);
    }
}
