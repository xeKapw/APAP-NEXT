using Apap.Core;
using Apap.Windows;

namespace Apap.Algorithms;

internal static partial class Program
{
    private static void CaptureRecoveryChecks()
    {
        Check(CaptureRecovery.DelayMs(0) == 15000 && CaptureRecovery.DelayMs(1) == 30000 &&
            CaptureRecovery.DelayMs(2) == 60000 && CaptureRecovery.DelayMs(30) == 120000, "bounded capture retry delay");
        Check(!CaptureRecovery.Fresh(10, 1800, 11, 1700, 1900), "late request cannot rewind sequence");
        Check(!CaptureRecovery.Fresh(12, 1699, 11, 1700, 1900), "late present cannot rewind time");
        Check(!CaptureRecovery.Fresh(12, 1800, 11, 1700, 2300), "expired probe cannot replace a static surface");
        Check(CaptureRecovery.Fresh(12, 1800, 11, 1700, 1900), "fresh probe can take over");
        var device = new DeviceStatus(State: "device.live", Capture: CaptureMode.PrintWindow, CaptureId: 7);
        var view = new ProgressView(PageCapture: 7, PageMs: 1000, PageSource: CaptureMode.PrintWindow);
        Check(view.PageCurrent(device, 1100, 900) && !view.PageCurrent(device, 2501, 900), "only recent recognition is current");
        Check(!view.PageCurrent(device, 1100, 1050), "resume waits for a new observation");
        Check(!view.PageCurrent(device with { Capture = CaptureMode.Wgc }, 1100, 900), "handover invalidates previous page");
        Check(!view.PageCurrent(device with { CaptureId = 8 }, 1100, 900), "rebind invalidates previous page");
        Check(!view.PageCurrent(device with { State = "device.black" }, 1100, 900), "black frame hides earlier recognition");
    }
}
