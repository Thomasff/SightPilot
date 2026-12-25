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
        if (!windows.Alive(Hwnd)) throw new ToolError(Lang.Of("这个窗口已经关了，未执行", "This window has been closed, not done"));
        if (Ahead(Foreground())) return;
        Halt.Check();
        if (windows.Minimised(Hwnd)) {
            if (!Answers(Hwnd)) throw new ToolError(Lang.Of("没能把这个窗口切到前面，未执行", "This window could not be brought to the front, not done"));
            ShowWindow(Hwnd, 9);   // SW_RESTORE
        }
        for (int i = 0; i < 3; i++) {
            Nudge();   // any input of ours lets this process set the foreground
            SetForegroundWindow(Hwnd);
            Rest(0.08);
            if (Ahead(Foreground())) return;
        }
        throw new ToolError(Lang.Of("没能把这个窗口切到前面，未执行", "This window could not be brought to the front, not done"));
    }

    internal override nint Foreground() => windows.Foreground();

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint h, int how);
}

/// <summary>The desktop with the taskbar and the notification area, see Windows.DesktopWindow(). The one window that stays behind the others
/// even when it has the focus.</summary>
public sealed class DesktopWindow(Windows windows, Connection? shared, Halt halt, nint hwnd) : Window(windows, shared, halt, hwnd) {
    protected override void Reach(Spot at) {
        if (!Ahead(Windows.At(at))) throw new ToolError(Lang.Of("这个位置被别的窗口挡着，未执行。桌面上的图标被挡住时，先点任务栏最右端的“显示桌面”；要开软件或文件，也可以直接 open 或用命令打开",
            "Another window covers this position, not done. When an icon on the desktop is covered, first click “Show desktop” at the far right of the taskbar; to open an app or a file, you can also use open directly or a command"));
    }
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
        if (!Windows.Alive(Hwnd) || !Ahead(Foreground())) throw new ToolError(Lang.Of("菜单已经关了，未执行", "The menu has been closed, not done"));
    }
}
