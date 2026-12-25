using Apap.Windows;
using System.Text.Json;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void StartupDiagnostics()
    {
        Check(ChildDialogRule.Title("kmenureg.exe - Application Error") &&
            !ChildDialogRule.Title("game.exe - Application Error") && !ChildDialogRule.Title("kmenureg.exe"),
            "only exact known dialog titles qualify");
        Check(ChildDialogRule.Title("kmenureg.exe - 应用程序错误") && ChildDialogRule.Title("kmenureg.exe - 應用程式錯誤") &&
            ChildDialogRule.Button("OK") && ChildDialogRule.Button("确定") && ChildDialogRule.Button("確定") &&
            !ChildDialogRule.Button("Cancel"), "only known dialog translations qualify");
        Check(ChildDialogRule.Accept(1, true, true) && !ChildDialogRule.Accept(2, true, true) &&
            !ChildDialogRule.Accept(1, false, true) && !ChildDialogRule.Accept(1, true, false),
            "require a single enabled OK button and the known error");
        var native = new System.ComponentModel.Win32Exception(1400, "private window title");
        string detail = Apap.Core.RecentLog.ExceptionDetail(new AggregateException(native));
        Check(detail.Contains("win32=1400") && !detail.Contains("private window title"),
            "shutdown diagnostics preserve the native code without exposing the window title");
        var timeout = JsonSerializer.SerializeToElement(new { data = new { code = "timeout" } });
        const string generic = "session.hostCommand";
        var handoff = new ConsoleHandoff(4);
        var fit = new ChildWindowFit();
        Check(ChildWindowFit.Borderless(0x10CF0000u) == 0x900B0000u &&
            ChildWindowFit.Borderless(0x90000000u) == 0x90000000u,
            "borderless removes the caption and resize frame once, preserving visibility");
        Check(Enumerable.Range(0, 5).All(_ => !fit.CanMeasure(640, 360)) && fit.CanMeasure(640, 360) &&
            !fit.CanMeasure(0, 0), "small startup windows receive a finite grace period, minimized windows remain untouched");
        Check(Enumerable.Range(0, 4).All(_ => fit.Observe(true) == WindowFit.Wait) &&
            fit.Observe(true) == WindowFit.Ready && fit.Observe(true) == WindowFit.Wait, "report a stable fit only once");
        Check(fit.Observe(false) == WindowFit.Adjust && fit.Observe(true) == WindowFit.Wait &&
            fit.Observe(false) == WindowFit.Adjust, "a later resize restarts correction and resets stability");
        Check(Enumerable.Range(0, 8).All(_ => fit.Observe(false) == WindowFit.Adjust) &&
            fit.Observe(false) == WindowFit.Exhausted && fit.Observe(false) == WindowFit.Adjust,
            "ten unsuccessful corrections signal backoff without permanently disabling fitting");
        var missing = new ChildSlot(2, 0, 0);
        Check(missing.Recheck(uint.MaxValue, missing) == null && missing.Recheck(3, missing) == "session.slotChanging" &&
            missing.Recheck(2, missing) == "session.staleSlot", "the last slot read supersedes old enumerations");
        Check(missing.Reason(missing) == "session.staleSlot" && missing.Reason(null) == "session.slotChanging" &&
            missing.Reason(new(3, 0, 0)) == "session.slotChanging", "only repeated absence of the same ID suggests a stale slot");
        Check(new ChildSlot(2, 1, 0).Reason(missing) == "session.busy" &&
            new ChildSlot(2, 0, 1).Reason(missing) == "session.processPending", "a desktop or pending process still blocks startup");
        Check(new ChildSlot(2, -1, 0).Reason(missing) == "session.checkFailed" &&
            new ChildSlot(2, 0, -1).Reason(missing) == "session.checkFailed", "incomplete enumeration is not absence");
        var logon = new ChildLogon(4, 123);
        Check(logon.Blocked(4, 2, uint.MaxValue, 4, 123, true) == null &&
            logon.Blocked(4, 2, 4, 4, 123, true) == LogoffResult.Occupied &&
            logon.Blocked(4, 2, 4, 4, 123, false) == null, "only an empty slot permits automatic retry");
        foreach (bool automatic in new[] { true, false })
            Check(logon.Blocked(4, 2, uint.MaxValue, 4, 124, automatic) == LogoffResult.ReusedId &&
                logon.Blocked(4, 2, uint.MaxValue, 0, 123, automatic) == LogoffResult.NotDisconnected &&
                logon.Blocked(4, 4, uint.MaxValue, 4, 123, automatic) == LogoffResult.OtherChild &&
                logon.Blocked(4, 2, 6, 4, 123, automatic) == LogoffResult.OtherChild &&
                new ChildLogon(4, 0).Blocked(4, 2, uint.MaxValue, 4, 123, automatic) == LogoffResult.MissingLogon,
                "retry requires the original disconnected logon");
        Check(!new uint[] { 4, 6, 4, 4, 4, 4 }.Any(id => handoff.Stable(id, 0, true)) && handoff.Stable(4, 0, true),
            "temporary child IDs reset the five-sample stability window");
        Check(!handoff.Stable(4, 4, true) && !handoff.Stable(4, 0, false) && !handoff.Stable(4, 0, true),
            "a disconnected child or missing console cannot release the worker");
        var reconnect = new SessionStartup { ConnectSent = true, HandoffSession = 4 };
        reconnect.Remember(4, 2);
        reconnect.Advance(StartupStage.Reconnect);
        Check(reconnect.Unconfirmed, "a failed reconnect may leave an unreported second desktop");
        var verified = new SessionStartup { ConnectSent = true, HandoffSession = 4 };
        verified.Remember(4, 2);
        verified.Advance(StartupStage.VerifyViewer);
        Check(verified.Unconfirmed, "failed console verification also requires the desktop snapshot");
        verified.Advance(StartupStage.Worker);
        Check(!verified.Unconfirmed, "an established desktop does not wait for unrelated new users");
        reconnect.Observe(JsonSerializer.SerializeToElement(new { state = "detached" }));
        reconnect.Reject(timeout);
        Check(reconnect.Disconnect == null && reconnect.Finish(generic) == "session.reconnectFailed", "planned detach is not a runtime failure");
        static JsonElement Reply(string message) => JsonSerializer.SerializeToElement(new { message });
        static JsonElement Login(int code) => JsonSerializer.SerializeToElement(new { @event = "logon", code });
        var partial = new SessionStartup();
        partial.Cleanup = "0x80004005";
        Check(!partial.Unconfirmed, "failure before connect cannot leave a child");
        partial.ConnectSent = true;
        Check(partial.Unconfirmed, "failed cleanup with no child ID requires independent verification");
        partial.Observe(Reply("stage.logon"));
        Check(!partial.Remember(-1, 2) && !partial.Remember(2, 2) && partial.Remember(4, 2) && !partial.Unconfirmed,
            "pre-desktop cancellation retains only a valid child");
        Check(!partial.Remember(6, 2) && !partial.Remember(4, 2) && partial.Finish("session.cancelled") == "session.cancelled" &&
            partial.OwnedSession == 4 && partial.Unconfirmed, "replacement requires both original and unknown desktop checks");
        var restored = new SessionStartup();
        restored.Observe(Reply("stage.desktop"));
        restored.Advance(StartupStage.Reconnect);
        restored.Observe(Reply("stage.logon"));
        restored.Observe(Login(0));
        restored.Observe(Reply("stage.desktop"));
        restored.Reject(timeout);
        Check(restored.Stage == StartupStage.Reconnect && restored.Timeline.Contains("Reconnect.Logon@") &&
            restored.Timeline.Contains("Reconnect.Desktop@") && restored.Finish(generic) == "session.reconnectFailed" && restored.Native == null,
            "the second desktop has its own timing and clears transient logon warnings");
        var connecting = new SessionStartup();
        connecting.Observe(Reply("stage.rdp"));
        connecting.ConnectSent = true;
        Check(connecting.Unconfirmed, "an empty slot after RDP starts is not proof of logoff without an ID");
        connecting.Reject(timeout);
        Check(connecting.Finish(generic) == "session.connectTimeout", "timeout before RDP connected");
        var waiting = new SessionStartup();
        waiting.Observe(Reply("stage.logon"));
        waiting.Observe(Login(3));
        waiting.Reject(timeout);
        Check(waiting.Finish(generic) == "session.desktopTimeout", "logon warning is not an authentication failure");
        var denied = new SessionStartup();
        denied.Observe(Login(0));
        denied.Observe(JsonSerializer.SerializeToElement(new { @event = "disconnect", code = 516 }));
        denied.Reject(Reply("ignored"));
        Check(denied.Finish(generic) == "session.authInvalid" && denied.Native == "Logon=0 RDP.disconnect=516",
            "native logon failure and RDP code retained together");
        var recovered = new SessionStartup();
        recovered.Observe(Login(-1073741715));
        recovered.Advance(StartupStage.Worker);
        recovered.Observe(Login(0));
        recovered.Reject(Reply("RDP disconnected (reason 123@example.com)."));
        Check(recovered.Finish(generic) == "session.launchFailed" && recovered.Native == null && !recovered.Timeline.Contains("@example"),
            "backend launch failure cannot expose raw details or stale logon errors");
        var worker = new SessionStartup();
        worker.Advance(StartupStage.Worker);
        worker.Reject(JsonSerializer.SerializeToElement(new { data = new { code = "task", native = unchecked((int)0x80070005) } }));
        Check(worker.Native == "Task=0x80070005", "only the task result is retained");
        var fatal = new SessionStartup();
        fatal.Observe(Reply("stage.rdp"));
        fatal.Observe(JsonSerializer.SerializeToElement(new { @event = "fatal", code = 7 }));
        fatal.Reject(Reply("ignored"));
        Check(fatal.Finish(generic) == "session.rdpFailed" && fatal.Native == "RDP.fatal=7", "RDP control error retained");
        var admin = new SessionStartup();
        admin.Advance(StartupStage.Worker);
        admin.Reject(JsonSerializer.SerializeToElement(new { data = new { code = "workerAdmin", native = 5 } }));
        Check(admin.Finish(generic) == "session.workerAdmin" && admin.Native == "Win32=5", "structured worker error");
        var live = new SessionStartup();
        var socket = new SessionStartup();
        socket.Observe(Reply("stage.rdp"));
        socket.Observe(JsonSerializer.SerializeToElement(new { @event = "disconnect", code = 516, extended = 0, message = "secret" }));
        socket.Observe(JsonSerializer.SerializeToElement(new { @event = "rdpLog", channel = "RDPClient", id = 1026 }));
        socket.Observe(JsonSerializer.SerializeToElement(new { @event = "rdpLog", channel = "secret", id = 7 }));
        socket.Reject(Reply("ignored"));
        Check(socket.SocketConnectFailed && socket.Native == "RDP.disconnect=516 extended=0" &&
            socket.Timeline.Contains("RDPClient.event=1026") && !socket.Timeline.Contains("secret"),
            "only structured disconnect codes and approved event channels reach the report");
        live.Finish(null);
        live.Observe(JsonSerializer.SerializeToElement(new { @event = "disconnect", code = 516 }));
        live.Observe(JsonSerializer.SerializeToElement(new { @event = "disconnect", code = 1 }));
        Check(live.Disconnect == "RDP.disconnect=516", "first runtime disconnect retained");
        var cleanup = new SessionStartup();
        cleanup.Observe(Login(-6));
        cleanup.Reject(Reply("ignored"));
        Check(cleanup.Finish("session.guardFailed") == "session.guardFailed" && cleanup.Failure == "session.authDenied",
            "service restoration warning preserves the underlying connection failure");
        var cancelled = new SessionStartup();
        cancelled.Advance(StartupStage.Credentials);
        cancelled.Reject(JsonSerializer.SerializeToElement(new { data = new { code = "cancelled" } }));
        Check(cancelled.Finish(generic) == "session.credentialsCancelled", "credential cancellation is distinct from a link loss");
        Check(live.Finish("session.lost") == "session.lost", "a late disconnect overrides provisional success");
    }
}
