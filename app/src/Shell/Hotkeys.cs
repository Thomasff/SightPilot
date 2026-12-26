using System.Runtime.InteropServices;

namespace SightPilot.Shell;

/// <summary>
/// The key that calls up the bar, the key held to talk, and double Esc. Combinations are registered with Windows. A
/// double tap, a key held by itself and double Esc need a keyboard hook, which exists only while one of them is wanted and runs on a thread of its own, so a busy
/// window never delays the user's typing. It passes every key on, and keeps none. Only our own input is left out: what
/// remote desktop or a key remapper sends is the user's as well.
/// During a task the mouse is watched too, only for when the user last used it, and on request for where it is pressed.
/// </summary>
public sealed class Hotkeys : NativeWindow, IDisposable {
    const uint MOD_NOREPEAT = 0x4000;
    const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207,
        WM_XBUTTONDOWN = 0x20B, WM_KEYUP = 0x101, WM_SYSKEYUP = 0x105;

    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string? name);
    readonly record struct KeyInfo(uint Vk, uint Scan, uint Flags, uint Time, IntPtr Extra);
    readonly record struct MouseInfo(int X, int Y, uint Data, uint Flags, uint Time, IntPtr Extra);

    readonly SynchronizationContext ui;
    readonly SynchronizationContext hooks;   // the hook thread
    readonly HookProc onKey, onMouse;
    IntPtr keyboard, mouse;

    // Only touched on the hook thread.
    DoubleTap? tap;
    DoubleEsc? esc;
    HeldKey? held;
    System.Windows.Forms.Timer? due;   // for held
    bool quiet;                        // TalkNear is still to come
    bool presses;

    // On the window thread: Windows tells when a combination is pressed, but not when it is let go.
    readonly System.Windows.Forms.Timer letGo = new() { Interval = 30 };
    Combo? holdCombo;

    public Presence Presence { get; } = new();

    /// <summary>The user called for the bar.</summary>
    public event Action? Called;

    /// <summary>How long the second press of a double tap lasts before it may be about talking. It is mostly for calling
    /// the bar, and the microphone is not to open each time.</summary>
    const int NearAfter = 200;   // milliseconds

    /// <summary>The key to talk went down, but does not count as held yet; false when nothing comes of it.</summary>
    public event Action<bool>? TalkNear;

    /// <summary>The key to talk is held; true when it has been for <see cref="HeldKey.After"/>.</summary>
    public event Action<bool>? TalkStarted;

    /// <summary>It was let go, or, when true, turned out to be meant for something else.</summary>
    public event Action<bool>? TalkEnded;

    /// <summary>The user pressed Esc twice.</summary>
    public event Action? Stopped;

    /// <summary>The user pressed a mouse button there. Only while asked for with <see cref="WatchPresses"/>.</summary>
    public event Action<Point>? Pressed;

    /// <summary>Make it on the thread that is to get the events.</summary>
    public Hotkeys() {
        ui = SynchronizationContext.Current!;
        CreateHandle(new());
        (onKey, onMouse) = (OnKey, OnMouse);
        letGo.Tick += (_, _) => {
            if (holdCombo is { } c && Native.IsDown(c.Key)) return;
            letGo.Stop();
            TalkEnded?.Invoke(false);
        };
        var ready = new TaskCompletionSource<SynchronizationContext>();
        new Thread(() => {
            Log.WatchThread();
            var mine = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(mine);
            ready.SetResult(mine);
            Application.Run();
        }) { IsBackground = true, Name = "Hooks", Priority = ThreadPriority.AboveNormal }.Start();
        hooks = ready.Task.Result;
    }

    /// <summary>Replaces the keys. Also puts the hook in again, which Windows may have dropped.</summary>
    /// <param name="modifier">"Ctrl", "Alt" or "Shift" for a double tap; null for none.</param>
    /// <param name="hold">Whether holding the right Ctrl key is for talking, and so the second press of the double tap.</param>
    /// <param name="task">Whether a task is going on: double Esc stops it, and the user's input is told from ours.</param>
    public void Watch(string? modifier, bool hold, bool task) {
        if (task) Presence.Begin(Presence.System);
        else Presence.End((uint)Environment.TickCount);
        hooks.Post(_ => Install(modifier, hold, task), null);
    }

    public void WatchPresses(bool on) => hooks.Post(_ => {
        presses = on;
        KeepMouse();
    }, null);

    void Install(string? modifier, bool hold, bool task) {
        tap = modifier switch {
            "Ctrl" => new(Keys.LControlKey, Keys.RControlKey),
            "Alt" => new(Keys.LMenu, Keys.RMenu),
            "Shift" => new(Keys.LShiftKey, Keys.RShiftKey),
            _ => null,
        };
        esc = task ? new() : null;
        // A task starting or ending must not cut off someone who is talking.
        if (!hold) {
            if (held is not null) Tell(held.Spoil());
            held = null;
        } else {
            held ??= new(Keys.RControlKey);
        }
        Unhook(ref keyboard);
        Unhook(ref mouse);
        KeepMouse();
        if (tap is null && esc is null && held is null) return;
        keyboard = SetWindowsHookEx(WH_KEYBOARD_LL, onKey, GetModuleHandle(null), 0);
        if (keyboard == 0) Log.Write("The keyboard hook failed: " + Marshal.GetLastPInvokeError());
    }

    bool MouseMatters => presses || esc is not null || tap is { Watching: true } || held is { Waiting: true };

    /// <summary>Has the mouse pass through us exactly while it matters: during a task, within a double tap,
    /// before a held key counts, and while presses are asked for.</summary>
    void KeepMouse() {
        bool wanted = MouseMatters;
        if (!wanted) Unhook(ref mouse);
        else if (mouse == 0) mouse = SetWindowsHookEx(WH_MOUSE_LL, onMouse, GetModuleHandle(null), 0);
    }

    const int CallId = 1, HoldId = 2;

    /// <summary>The combination that calls up the bar.</summary>
    /// <returns>False when another program has the combination.</returns>
    public bool Register(Combo? combo) => Register(CallId, combo);

    /// <summary>The combination held to talk.</summary>
    public bool RegisterHold(Combo? combo) {
        holdCombo = combo;
        return Register(HoldId, combo);
    }

    bool Register(int id, Combo? combo) {
        Native.UnregisterHotKey(Handle, id);
        return combo is not { } c || Native.RegisterHotKey(Handle, id, c.Modifiers | MOD_NOREPEAT, (uint)c.Key);
    }

    protected override void WndProc(ref Message m) {
        if (m.Msg != Native.WM_HOTKEY) {
            base.WndProc(ref m);
        } else if (m.WParam == HoldId) {
            TalkStarted?.Invoke(false);
            letGo.Start();
        } else {
            Called?.Invoke();
        }
    }

    static void Unhook(ref IntPtr hook) {
        if (hook != 0) UnhookWindowsHookEx(hook);
        hook = 0;
    }

    /// <param name="extra">dwExtraInfo of the input.</param>
    public static bool IsUsers(IntPtr extra) => (uint)(long)extra != Native.OurInput;

    IntPtr OnKey(int code, IntPtr w, IntPtr l) {
        if (code >= 0) {
            var k = Marshal.PtrToStructure<KeyInfo>(l);
            if (IsUsers(k.Extra)) {
                Presence.Input(k.Time);
                Judge((Keys)k.Vk, w is not (WM_KEYUP or WM_SYSKEYUP), k.Time);
            }
        }
        return CallNextHookEx(0, code, w, l);
    }

    void Judge(Keys key, bool down, uint time) {
        if (esc?.Key(key, down, time) == true) ui.Post(_ => Stopped?.Invoke(), null);
        bool ours = tap?.IsMine(key) == true || held is not null && key == Keys.RControlKey;
        bool alone = !down || !ours || OthersUp(key);
        if (tap?.Key(key, down, alone, time) == true) ui.Post(_ => Called?.Invoke(), null);
        bool second = tap?.Second == true;
        if (held is not null) Tell(held.Key(key, down, alone, second), second && key != Keys.RControlKey);
        KeepMouse();
    }

    /// <param name="later">Not to tell of it at once, see <see cref="NearAfter"/>.</param>
    void Tell(HeldKey.Change change, bool later = false) {
        if (change == HeldKey.Change.None) return;
        due?.Stop();
        if (change == HeldKey.Change.Forget || change == HeldKey.Change.Wait && !later) ui.Post(_ => TalkNear?.Invoke(change == HeldKey.Change.Wait), null);
        if (change == HeldKey.Change.Wait) {
            quiet = later;
            if (due is null) {
                due = new();
                due.Tick += (_, _) => {
                    due.Stop();
                    if (quiet) {
                        quiet = false;
                        ui.Post(_ => TalkNear?.Invoke(true), null);
                        due.Interval = HeldKey.After - NearAfter;
                        due.Start();
                        return;
                    }
                    if (held?.Due() == true) ui.Post(_ => TalkStarted?.Invoke(true), null);
                    KeepMouse();
                };
            }
            due.Interval = later ? NearAfter : HeldKey.After;
            due.Start();
        } else if (change is HeldKey.Change.End or HeldKey.Change.Cancel) {
            ui.Post(_ => TalkEnded?.Invoke(change == HeldKey.Change.Cancel), null);
        }
    }

    static bool OthersUp(Keys key) {
        // Mouse buttons are in this range too. The sideless modifiers only mirror the sided ones.
        for (var k = Keys.LButton; k <= Keys.OemClear; k++)
            if (k != key && k is not (Keys.ShiftKey or Keys.ControlKey or Keys.Menu) && Native.IsDown(k)) return false;
        return true;
    }

    IntPtr OnMouse(int code, IntPtr w, IntPtr l) {
        if (code >= 0) {
            var m = Marshal.PtrToStructure<MouseInfo>(l);
            if (IsUsers(m.Extra)) {
                Presence.Input(m.Time);
                if (presses && w is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN)
                    ui.Post(_ => Pressed?.Invoke(new(m.X, m.Y)), null);
                if (w != WM_MOUSEMOVE) {
                    tap?.Reset();
                    if (held is { Waiting: true }) Tell(held.Spoil());
                }
            }
            tap?.Expire(m.Time);
            if (!MouseMatters) hooks.Post(_ => KeepMouse(), null);   // not from inside its own call
        }
        return CallNextHookEx(0, code, w, l);
    }

    public void Dispose() {
        hooks.Post(_ => {
            Unhook(ref keyboard);
            Unhook(ref mouse);
            Application.ExitThread();
        }, null);
        letGo.Dispose();
        Register(null);
        RegisterHold(null);
        DestroyHandle();
    }
}
