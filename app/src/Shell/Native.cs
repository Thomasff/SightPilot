using System.Runtime.InteropServices;
using System.Text;

namespace SightPilot.Shell;

/// <summary>The Win32 calls WinForms has no equivalent for.</summary>
public static class Native {
    public const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000,
        WS_EX_NOACTIVATE = 0x8000000;
    public const int WM_ACTIVATE = 0x6, WM_SETTINGCHANGE = 0x1A, WM_SETCURSOR = 0x20, WM_MOUSEACTIVATE = 0x21, WM_GETMINMAXINFO = 0x24,
        WM_DISPLAYCHANGE = 0x7E, WM_LBUTTONUP = 0x202, WM_HOTKEY = 0x312;
    public const int MA_NOACTIVATE = 3;
    const int GWL_EXSTYLE = -20;
    const uint SWP_NOSIZE = 1, SWP_NOMOVE = 2, SWP_NOACTIVATE = 0x10;
    static readonly IntPtr Topmost = new(-1), NotTopmost = new(-2);

    /// <summary>In dwExtraInfo of all input we send, to tell it from the user's. The same as OURS in
    /// experiments\desktop\desk.py.</summary>
    public const uint OurInput = 0x53505054;

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint flags);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr h, IntPtr region, bool redraw);
    [DllImport("user32.dll")] static extern int GetWindowRgnBox(IntPtr h, out Side r);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Side r);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLong(IntPtr h, int index, IntPtr value);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc each, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, [In] byte[] inputs, int size);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int l, int t, int r, int b);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out Side value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmEnableBlurBehindWindow(IntPtr h, ref BlurBehind b);
    [DllImport("dwmapi.dll")] public static extern int DwmFlush();
    struct BlurBehind { public uint Flags; public int Enable; public IntPtr Region; public int Maximized; }

    // ---------- foreground ----------

    public static IntPtr Root(IntPtr h) => GetAncestor(h, 2);
    /// <summary>The main window behind a dialog, however deep.</summary>
    public static IntPtr RootOwner(IntPtr h) => GetAncestor(h, 3);

    public static bool IsOurs(IntPtr h) {
        GetWindowThreadProcessId(h, out uint pid);
        return pid == Environment.ProcessId;
    }

    public static string ClassOf(IntPtr h) {
        var name = new StringBuilder(256);
        GetClassName(h, name, name.Capacity);
        return name.ToString();
    }

    public static bool Activate(IntPtr h) {
        if (!IsWindowVisible(h) || IsIconic(h)) return false;
        SetForegroundWindow(h);
        if (GetForegroundWindow() == h) return true;
        // Windows only lets the program that had the last input take the foreground, and a keyboard hook does not
        // count. An empty mouse event (no move, no button) makes that us.
        HaveLastInput();
        SetForegroundWindow(h);
        if (GetForegroundWindow() == h) return true;
        // With the user moving the mouse meanwhile, the last input is someone else's again. Sharing the input queue of
        // the window in front gives us its right to hand the foreground on. Not with a window that hangs: we would too.
        IntPtr front = GetForegroundWindow();
        uint theirs = GetWindowThreadProcessId(front, out _), mine = GetCurrentThreadId();
        if (front == 0 || theirs == mine || IsHungAppWindow(front) || !AttachThreadInput(mine, theirs, true)) return false;
        SetForegroundWindow(h);
        AttachThreadInput(mine, theirs, false);
        return GetForegroundWindow() == h;
    }

    static void HaveLastInput() {
        byte[] nothing = new byte[40];   // an INPUT; dwExtraInfo is at 32
        BitConverter.TryWriteBytes(nothing.AsSpan(32), OurInput);
        SendInput(1, nothing, 40);
    }

    /// <summary>Lets the program about to open something for the user come to the front, also when it is one that already
    /// runs. The click was the browser's, which does not give us that right.</summary>
    public static void LetOthersForward() {
        HaveLastInput();
        AllowSetForegroundWindow(-1);
    }

    // ---------- windows ----------

    /// <summary>Moves and sizes a topmost window without activating it.</summary>
    public static void Place(IntPtr h, Rectangle r) => SetWindowPos(h, Topmost, r.X, r.Y, r.Width, r.Height, SWP_NOACTIVATE);

    /// <summary>Leaves only a part of the window: the rest is neither seen nor clicked. Nothing in it moves, which moving
    /// the window and its contents the other way does for a frame.</summary>
    public static void Clip(IntPtr h, Rectangle part) => SetWindowRgn(h, CreateRectRgn(part.Left, part.Top, part.Right, part.Bottom), true);   // which then owns the region

    /// <summary>What can be seen of a window, which has borders beyond that to drag it by. Empty when it is not on screen.</summary>
    public static Rectangle Seen(IntPtr h) => IsWindowVisible(h) && !IsIconic(h) && DwmGetWindowAttribute(h, 9, out Side r, 16) == 0
        ? Rectangle.FromLTRB(r.L, r.T, r.R, r.B) : default;

    /// <summary>The same, of one that may be clipped.</summary>
    public static Rectangle SeenPart(IntPtr h) {
        var all = Seen(h);
        if (all.IsEmpty || GetWindowRgnBox(h, out var part) == 0 || !GetWindowRect(h, out var r)) return all;   // 0 for one that is not
        return new(r.L + part.L, r.T + part.T, part.R - part.L, part.B - part.T);
    }

    /// <summary>In front of the other windows, once, without activating it.</summary>
    public static void Raise(IntPtr h) {
        OnTop(h, true);
        OnTop(h, false);
    }

    /// <summary>Always in front of the other windows, or from now on only until one of them comes there.</summary>
    public static void OnTop(IntPtr h, bool on) => SetWindowPos(h, on ? Topmost : NotTopmost, 0, 0, 0, 0, SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE);

    /// <param name="quiet">Without activating it.</param>
    public static void Unminimize(IntPtr h, bool quiet) => ShowWindow(h, quiet ? 4 : 9);   // SW_SHOWNOACTIVATE, SW_RESTORE

    /// <summary>A cloaked window is still laid out and drawn, but is not on screen and takes no clicks.</summary>
    public static void Cloak(IntPtr h, bool on) => Attribute(h, 13, on ? 1 : 0);

    public static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, 14, out int why, 4) == 0 && why != 0;

    public static void DarkTitle(IntPtr h, bool on) => Attribute(h, 20, on ? 1 : 0);

    /// <summary>The colour of the title bar. Only since Windows 11.</summary>
    public static void TitleColour(IntPtr h, Color c) => Attribute(h, 35, ColorTranslator.ToWin32(c));

    /// <summary>Whether the system rounds the corners of windows: since Windows 11.</summary>
    public static readonly bool Rounds = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    /// <summary>Rounded as the system does its own menus, with a thin line around.</summary>
    public static void RoundCorners(IntPtr h, Color line) {
        if (!Rounds) return;
        Attribute(h, 33, 2);
        Attribute(h, 34, ColorTranslator.ToWin32(line));
    }

    static void Attribute(IntPtr h, int attribute, int value) => DwmSetWindowAttribute(h, attribute, ref value, 4);

    /// <summary>Makes black pixels of the window show what is behind it.</summary>
    public static void SeeThrough(IntPtr h) {
        IntPtr empty = CreateRectRgn(0, 0, -1, -1);
        var b = new BlurBehind { Flags = 3, Enable = 1, Region = empty };
        DwmEnableBlurBehindWindow(h, ref b);
        DeleteObject(empty);
    }

    /// <summary>Set by --capturable, to look at the windows in a screenshot whatever the settings say.</summary>
    public static bool Capturable;

    /// <summary>See <see cref="Captures"/>.</summary>
    public static void KeepOutOfCapture(IntPtr h, bool on) {
        if (!SetWindowDisplayAffinity(h, on ? 0x11u : 0) && on) Log.Write("A window stays visible in screenshots: " + ClassOf(h));
    }

    /// <summary>Whether clicking inside the window may activate it. The browser's windows inside ours decide for
    /// themselves, each by this style, so they need it too.</summary>
    public static void AllowActivation(IntPtr h, bool on) {
        EnumChildWindows(h, (child, _) => {
            long old = GetWindowLong(child, GWL_EXSTYLE), style = on ? old & ~WS_EX_NOACTIVATE : old | WS_EX_NOACTIVATE;
            if (style != old) SetWindowLong(child, GWL_EXSTYLE, (IntPtr)style);
            return true;
        }, 0);
    }

    /// <summary>Whether what is at the point is the window, or a dialog of it.</summary>
    public static bool IsAt(IntPtr h, Point p) => RootOwner(WindowFromPoint(p)) == h;

    public static bool OursAt(Point p) => IsOurs(Root(WindowFromPoint(p)));

    // ---------- keys ----------

    public static bool IsDown(Keys key) => GetAsyncKeyState((int)key) < 0;

    // ---------- monitors ----------

    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point p, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr m, ref MonitorInfo info);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr m, int kind, out uint x, out uint y);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfo {
        public int Size; public Side Area, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    struct Side { public int L, T, R, B; }

    /// <summary>One screen as it is now; WinForms' Screen keeps old values for a while after a change.</summary>
    public readonly record struct Monitor(Rectangle Area, Rectangle Work, double Scale) {
        public static Monitor At(Point p) => From(MonitorFromPoint(p, 2));   // the nearest one
        public static Monitor Of(IntPtr window) => From(MonitorFromWindow(window, 1));   // the primary one if it has none

        static Monitor From(IntPtr m) {
            var i = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            GetMonitorInfoW(m, ref i);
            GetDpiForMonitor(m, 0, out uint dpi, out _);
            return new(Rectangle.FromLTRB(i.Area.L, i.Area.T, i.Area.R, i.Area.B),
                Rectangle.FromLTRB(i.Work.L, i.Work.T, i.Work.R, i.Work.B), dpi / 96.0);
        }
    }
}
