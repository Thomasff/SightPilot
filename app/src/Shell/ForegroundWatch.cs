using System.Runtime.InteropServices;

namespace SightPilot.Shell;

/// <summary>Follows which window of another program the user is in. Our own windows and the taskbar do not count: going
/// through them does not mean the user left.</summary>
public sealed class ForegroundWatch : IDisposable {
    delegate void EventProc(IntPtr hook, uint e, IntPtr h, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, EventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);

    static readonly HashSet<string> Taskbar = [
        "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
    ];

    const int Looks = 200;   // 10 s

    readonly EventProc proc;   // kept here so it is not collected while Windows holds it
    readonly IntPtr hook;
    readonly Func<IntPtr> front;
    readonly System.Windows.Forms.Timer late = new() { Interval = 50 };
    IntPtr coming;
    int looks;

    public IntPtr Last { get; private set; }

    /// <summary>Raised on the thread that made this object.</summary>
    public event Action? Changed;

    public ForegroundWatch() : this(Native.GetForegroundWindow) => hook = SetWinEventHook(3, 3, 0, proc, 0, 0, 0);   // EVENT_SYSTEM_FOREGROUND

    internal ForegroundWatch(Func<IntPtr> front) {
        this.front = front;
        late.Tick += (_, _) => Again();
        proc = (_, _, h, _, _, _, _) => Told(h);
        Look();
    }

    internal bool Waiting => late.Enabled;

    /// <summary>Windows tells of a store app that starts, such as Calculator, up to a second before it is in front, and not
    /// again once it is. So it is waited for, but not forever: some never come.</summary>
    internal void Told(IntPtr h) {
        (coming, looks) = (h, 0);
        Look();
        late.Enabled = front() != h;
    }

    internal void Again() {
        Look();
        if (front() == coming || ++looks == Looks) late.Stop();
    }

    void Look() {
        IntPtr now = front();
        if (now == 0 || now == Last || Native.IsOurs(now) || Taskbar.Contains(Native.ClassOf(now))) return;
        Last = now;
        Changed?.Invoke();
    }

    public void Dispose() {
        late.Dispose();
        UnhookWinEvent(hook);
    }
}
