using System.Runtime.InteropServices;

namespace Apap.Windows;

// The pinned host keeps its transparent form alive off-screen. set_preview(true)
// would activate it and expose its own input toggle. Borrow only the fill panel:
// its docked ActiveX control retains the host's SmartSizing and connection.
internal sealed class ChildView
{
    const uint NoActivate = 0x10, Show = 0x40;
    readonly uint pid;
    readonly nint form, panel, control, frame;
    nint previousFocus;
    public bool Interactive { get; private set; }
    public nint Parent { get; }
    public nint Browser { get; }
    bool clipped;

    public ChildView(nint parent, nint browser, uint pid)
    {
        Require(GetWindowThreadProcessId(parent, out uint owner) == GetCurrentThreadId() && owner == Environment.ProcessId);
        Parent = parent;
        Require(GetParent(browser) == parent && WindowTarget.IsOriginal(browser, owner));
        Browser = browser;
        this.pid = pid;
        (form, panel, control) = FindPanel(pid);
        // Enabled local parent catches hits on the disabled preview rather than
        // passing them through to WebView2. SS_NOTIFY prevents HTTRANSPARENT.
        using var pixels = new WindowTarget.PhysicalPixels();
        frame = CreateWindowExW(0, "STATIC", null, 0x46000100, // CHILD | CLIPSIBLINGS | CLIPCHILDREN | NOTIFY
            0, 0, 0, 0, parent, 0, 0, 0);
        Require(frame != 0);
    }

    static (nint, nint, nint) FindPanel(uint pid)
    {
        // With the toolbar hidden there is exactly one visible WinForms panel
        // with a single visible direct child. Never match by translated caption.
        List<(nint, nint, nint)> matches = [];
        EnumWindows((window, _) =>
        {
            if (!WindowTarget.IsOriginal(window, pid) || !IsWindowVisible(window)) return true;
            EnumChildWindows(window, (child, _) =>
            {
                if (GetParent(child) != window || !IsWindowVisible(child) || !WindowTarget.IsOriginal(child, pid)) return true;
                var name = new char[128];
                int length = GetClassNameW(child, name, name.Length);
                if (!name.AsSpan(0, length).StartsWith("WindowsForms10.Window.")) return true;
                nint ocx = GetWindow(child, 5); // GW_CHILD
                if (WindowTarget.IsOriginal(ocx, pid) && IsWindowVisible(ocx) && GetWindow(ocx, 2) == 0) // GW_HWNDNEXT
                    matches.Add((window, child, ocx));
                return true;
            }, 0);
            return true;
        }, 0);
        Require(matches.Count == 1);
        return matches[0];
    }

    public void Place(int x, int y, int width, int height, bool allowInput)
    {
        using var pixels = new WindowTarget.PhysicalPixels();
        Require(GetParent(frame) == Parent && WindowTarget.IsOriginal(panel, pid) &&
            WindowTarget.IsOriginal(control, pid) && GetParent(control) == panel);
        if (!allowInput || !Interactive) LockInput();
        if (GetParent(panel) == form) Require(SetParent(panel, frame) == form);
        Require(GetParent(panel) == frame);
        // SetParent changes the HWND hierarchy, not the WinForms Dock=Fill owner.
        // Match its client area so a layout pass cannot reset the panel to 1264x721.
        Require(GetWindowRect(form, out var outer));
        Require(GetClientRect(form, out var client));
        if (client.Right != width || client.Bottom != height)
        {
            const uint noMove = 2, noZOrder = 4;
            Require(SetWindowPos(form, 0, 0, 0, width + outer.Right - outer.Left - client.Right,
                height + outer.Bottom - outer.Top - client.Bottom, NoActivate | noMove | noZOrder));
        }
        Require(SetWindowPos(panel, 0, 0, 0, width, height, NoActivate | Show));
        Require(SetWindowPos(frame, 0, x, y, width, height, NoActivate | Show));
    }

    public bool Fits(int width, int height, out string detail)
    {
        using var pixels = new WindowTarget.PhysicalPixels();
        Require(WindowTarget.IsOriginal(form, pid) && GetParent(panel) == frame && GetParent(control) == panel);
        // The offscreen form can be clamped to a system minimum. Only the displayed HWNDs constrain the image.
        string f = GetClientRect(form, out var hidden) ? $"{hidden.Right}x{hidden.Bottom}" : "unknown";
        bool fits = Measure(panel, out var p) & Measure(control, out var c)
            & Measure(frame, out var area);
        detail = $"dpi={GetDpiForWindow(Parent)} target={width}x{height} form={f} panel={p} control={c} frame={area}";
        return fits;

        bool Measure(nint window, out string size)
        {
            if (!GetClientRect(window, out var actual)) { size = "unknown"; return false; }
            size = $"{actual.Right}x{actual.Bottom}";
            // A zero-area control has no input surface. A nonzero size difference is diagnostic only.
            Require(actual.Right > 0 && actual.Bottom > 0);
            return actual.Right == width && actual.Bottom == height;
        }
    }

    public void Reveal(bool allowInput)
    {
        using var pixels = new WindowTarget.PhysicalPixels();
        ClipBrowser();
        if (allowInput)
        {
            EnableWindow(panel, true);
            EnableWindow(control, true);
            Require(IsWindowEnabled(panel) && IsWindowEnabled(control));
            if (!Interactive && WindowTarget.GetForegroundWindow() == Parent)
            {
                previousFocus = GetFocus();
                SetFocus(control);
            }
            Interactive = true;
        }
        else Require(!IsWindowEnabled(panel) && !IsWindowEnabled(control));
    }

    // Chromium can composite over a sibling HWND even when hit testing reaches RDP.
    // Exclude the actual frame in device pixels, not the CSS placeholder bounds.
    void ClipBrowser()
    {
        Require(GetParent(Browser) == Parent && WindowTarget.IsOriginal(Browser, (uint)Environment.ProcessId));
        Require(GetWindowRect(Browser, out var web));
        Require(GetWindowRect(frame, out var view));
        nint region = CreateRectRgn(0, 0, web.Right - web.Left, web.Bottom - web.Top);
        nint hole = CreateRectRgn(view.Left - web.Left, view.Top - web.Top, view.Right - web.Left, view.Bottom - web.Top);
        try
        {
            Require(region != 0 && hole != 0 && CombineRgn(region, region, hole, 4) != 0); // RGN_DIFF
            Require(SetWindowRgn(Browser, region, true) != 0);
            region = 0; // Windows owns the region after success.
            clipped = true;
            RedrawWindow(frame, 0, 0, 0x185); // invalidate, erase, update now, all children
        }
        finally
        {
            if (hole != 0) DeleteObject(hole);
            if (region != 0) DeleteObject(region);
        }
    }

    bool InPanel(nint window) => window == panel || IsChild(panel, window);

    void LockInput()
    {
        // Reparenting joins the two input queues. A drag may still have capture
        // in an RDP descendant even when the panel itself gets WM_CANCELMODE.
        nint capture = GetCapture();
        if (InPanel(capture))
        {
            Require(SendMessageTimeoutW(capture, 0x001F, 0, 0, 2, 500, out _) != 0); // WM_CANCELMODE
            if (InPanel(GetCapture())) ReleaseCapture();
        }
        if (InPanel(GetFocus()))
            SetFocus(IsChild(Parent, previousFocus) && IsWindowEnabled(previousFocus) ? previousFocus : Parent);
        EnableWindow(panel, false);
        if (WindowTarget.IsOriginal(control, pid)) EnableWindow(control, false);
        Interactive = false;
        Require(!IsWindowEnabled(panel) && !InPanel(GetFocus()) && !InPanel(GetCapture()));
    }

    public void Restore()
    {
        using var pixels = new WindowTarget.PhysicalPixels();
        bool ownsFrame = WindowTarget.IsOriginal(frame, (uint)Environment.ProcessId) && GetParent(frame) == Parent;
        if (ownsFrame) ShowWindow(frame, 0);
        if (clipped && GetParent(Browser) == Parent && WindowTarget.IsOriginal(Browser, (uint)Environment.ProcessId))
        {
            Require(SetWindowRgn(Browser, 0, true) != 0);
            clipped = false;
        }
        if (WindowTarget.IsOriginal(panel, pid))
        {
            LockInput();
            Require(WindowTarget.IsOriginal(form, pid));
            if (GetParent(panel) == frame) Require(SetParent(panel, form) == frame);
            Require(GetParent(panel) == form);
            Require(GetClientRect(form, out var bounds));
            Require(SetWindowPos(panel, 0, 0, 0, bounds.Right, bounds.Bottom, NoActivate | Show));
            EnableWindow(panel, true);
            if (WindowTarget.IsOriginal(control, pid)) EnableWindow(control, true);
        }
        // Destroy only after the foreign subtree is safely back on its form.
        if (ownsFrame) Require(DestroyWindow(frame));
    }

    static void Require(bool ok)
    {
        if (!ok) throw new IOException("session.hostCommand");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    delegate bool Visit(nint hwnd, nint data);
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32")] static extern bool EnumWindows(Visit callback, nint data);
    [DllImport("user32")] static extern bool EnumChildWindows(nint parent, Visit callback, nint data);
    [DllImport("user32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(nint hwnd, [Out] char[] name, int length);
    [DllImport("user32", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern nint CreateWindowExW(uint ex, string type, string? name, uint style, int x, int y, int w, int h,
        nint parent, nint menu, nint instance, nint param);
    [DllImport("user32")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32")] static extern nint GetParent(nint hwnd);
    [DllImport("user32")] static extern nint SetParent(nint hwnd, nint parent);
    [DllImport("user32")] static extern bool IsChild(nint parent, nint child);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint hwnd);
    [DllImport("user32")] static extern bool GetClientRect(nint hwnd, out Rect rect);
    [DllImport("user32")] static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("gdi32")] static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32")] static extern int CombineRgn(nint result, nint first, nint second, int mode);
    [DllImport("gdi32")] static extern bool DeleteObject(nint handle);
    [DllImport("user32")] static extern int SetWindowRgn(nint hwnd, nint region, bool redraw);
    [DllImport("user32")] static extern bool RedrawWindow(nint hwnd, nint rect, nint region, uint flags);
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] static extern bool ShowWindow(nint hwnd, int cmd);
    [DllImport("user32")] static extern bool EnableWindow(nint hwnd, bool enable);
    [DllImport("user32")] static extern bool IsWindowEnabled(nint hwnd);
    [DllImport("user32")] static extern nint GetFocus();
    [DllImport("user32")] static extern nint SetFocus(nint hwnd);
    [DllImport("user32")] static extern nint GetCapture();
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32", ExactSpelling = true)] static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint w, nint l,
        uint flags, uint timeout, out nuint result);
}
