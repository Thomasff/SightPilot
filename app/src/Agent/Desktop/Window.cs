using System.Runtime.InteropServices;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>One window that is already open: windows.Window.</summary>
public partial class Window(Windows windows, Connection? shared, Halt halt, nint hwnd) : Desk(shared, halt, hwnd) {
    protected Windows Windows => windows;

    /// <summary>The window and its own popups. Apps such as Excel or a browser show several documents in one process, and
    /// store apps share one: only popups that belong to this window, or to none in particular (menus), count.</summary>
    public override List<nint> Tops() {
        int pid = windows.PidOf(Hwnd);
        return [Hwnd, .. windows.All().Where(h => h != Hwnd && windows.PidOf(h) == pid && !windows.Cloaked(h) && Belongs(h))];
    }

    bool Belongs(nint h) => windows.OwnerOf(h) is var owner && (owner == Hwnd || owner == h && !windows.IsMain(h));

    public override bool Ahead(nint h) => h != 0 && (h == Hwnd || windows.PidOf(h) == windows.PidOf(Hwnd) && Belongs(h));

    /// <summary>In front and restored, or an error: input would land in another window.</summary>
    public override void Front() {
        if (!windows.Alive(Hwnd)) throw new ToolError("这个窗口已经关了，未执行");
        if (Ahead(Foreground())) return;
        Halt.Check();
        if (windows.Minimised(Hwnd)) {
            if (!Answers(Hwnd)) throw new ToolError("没能把这个窗口切到前面，未执行");
            ShowWindow(Hwnd, 9);   // SW_RESTORE
        }
        for (int i = 0; i < 3; i++) {
            Nudge();   // any input of ours lets this process set the foreground
            SetForegroundWindow(Hwnd);
            Rest(0.08);
            if (Ahead(Foreground())) return;
        }
        throw new ToolError("没能把这个窗口切到前面，未执行");
    }

    internal override nint Foreground() => windows.Foreground();

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint h, int how);
}

/// <summary>A menu that is worked in by itself, see Windows.NewMenu(). It closes once anything else is brought to the front, itself
/// included.</summary>
public sealed class MenuWindow(Windows windows, Connection? shared, Halt halt, nint hwnd) : Window(windows, shared, halt, hwnd) {
    /// <summary>The menu and those that unfold from it.</summary>
    public override List<nint> Tops() {
        int pid = Windows.PidOf(Hwnd);
        return [Hwnd, .. Windows.All().Where(h => h != Hwnd && Windows.PidOf(h) == pid && Windows.Flyout(h) && !Windows.Cloaked(h))];
    }

    public override bool Ahead(nint h) => h != 0 && Windows.PidOf(h) == Windows.PidOf(Hwnd);

    public override void Front() {
        if (!Windows.Alive(Hwnd) || !Ahead(Foreground())) throw new ToolError("菜单已经关了，未执行");
    }
}
