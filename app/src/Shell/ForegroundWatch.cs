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

    readonly EventProc proc;   // kept here so it is not collected while Windows holds it
    readonly IntPtr hook;

    public IntPtr Last { get; private set; }

    /// <summary>Raised on the thread that made this object.</summary>
    public event Action? Changed;

    public ForegroundWatch() {
        proc = (_, _, _, _, _, _, _) => Look();
        hook = SetWinEventHook(3, 3, 0, proc, 0, 0, 0);   // EVENT_SYSTEM_FOREGROUND
        Look();
    }

    void Look() {
        IntPtr now = Native.GetForegroundWindow();
        if (now == 0 || now == Last || Native.IsOurs(now) || Taskbar.Contains(Native.ClassOf(now))) return;
        Last = now;
        Changed?.Invoke();
    }

    public void Dispose() => UnhookWinEvent(hook);
}
