using System.Runtime.InteropServices;

namespace SightPilot.Agent.Desktop;

/// <summary>What is known of a touch: the key in words, or the point.</summary>
public readonly record struct Touch(string? Key = null, Spot? At = null);

/// <summary>Tells the user's own keys, clicks and wheel from ours: hands.py. touch and stop run on the loop.
///
/// Low-level hooks see all input before any window does. Ours carries Input.Ours; anything else is the user's (or another
/// program acting for them, such as remote desktop). A key, a mouse button or the wheel pauses the task at once: Halt
/// drops our input not yet sent, then the session hears of it. Moving the mouse does so once it went further than FarPx: less
/// may be a knock on the table. Until it rests, it is told again every MoreS that it goes on. Leaving what they clicked in the
/// assistant's own window is none: it would cut short the very step they agreed to. During a drag of ours, which it would steer,
/// any move does; while a text of ours is typed as the model writes it, none does. Esc twice within StopS stops the task.</summary>
/// <param name="touch">kind "key" with what it was as text (null for a bare modifier), or the name of a button with the point, or
/// for the wheel, or Moved.</param>
/// <param name="go">F9 then stands for the button to go on, and never reaches the app. null: it is a key like any other.</param>
/// <param name="mine">For a point, or a key (null): whether the assistant's own window is under it or has the focus. Using that
/// is no takeover. It must be told quickly.</param>
public sealed partial class Hands(Loop loop, Halt halt, Action<string, Touch> touch, Action stop, Action? go = null, Func<Spot?, bool>? mine = null) : IDisposable {
    /// <summary>The kind of a touch that was only a move of the mouse. Compared with, never told: the same in both languages.</summary>
    public const string Moved = "移动鼠标";
    // A move is measured from where the mouse last rested for RestS. FarPx: about 1 cm, on a screen without scaling.
    // MorePx: what goes on after that has to be more than a sensor that trembles.
    const double StopS = 0.6, RestS = 0.5, MoreS = 0.1, FarPx = 40, MorePx = 5;
    const int GoKey = 0x78, Esc = 0x1B;
    const int KeyboardHook = 13, MouseHook = 14, Quit = 0x12, Move = 0x200;
    static string? Button(int message) => message switch {
        0x201 => Lang.Of("单击", "click"), 0x204 => Lang.Of("右击", "right-click"), 0x207 => Lang.Of("中键单击", "middle-click"), 0x20B => Lang.Of("侧键单击", "side-button click"),
        _ => null,
    };
    static readonly Dictionary<int, string> Mods = new() {
        [0x10] = "shift", [0xA0] = "shift", [0xA1] = "shift", [0x11] = "ctrl", [0xA2] = "ctrl", [0xA3] = "ctrl",
        [0x12] = "alt", [0xA4] = "alt", [0xA5] = "alt", [0x5B] = "win", [0x5C] = "win",
    };

    // Keys told by name. Keys that write a character (space, minus, ...) count as typing unless ctrl, alt or win is held.
    static readonly Dictionary<int, string> Names = Input.Vk.Where(k => !Input.Modifiers.Contains(k.Key) && !Input.Types.Contains(k.Key)).ToDictionary(k => k.Value, k => k.Key);

    /// <summary>How many pixels one of an unscaled screen has at a point.</summary>
    internal Func<Spot, double> Scale { get; init; } = WindowReader.ScaleAt;

    readonly HashSet<string> mods = [];
    readonly ManualResetEventSlim ready = new();
    Hook? onKey, onMouse;   // kept alive while hooked
    double lastEsc, lastMove, lastFar;
    (Spot At, double Far)? from;   // where the move under way began, and how far from there counts
    bool leaving;                  // they clicked in the assistant's own window, and the mouse did not rest since
    uint thread;
    volatile bool hooked;

    /// <summary>How a key the user pressed is told to the model: "按 ctrl+z", "按 enter", "打字", or null for a bare
    /// modifier. Plain characters are only counted: the view shows what they wrote, and a password field must not leak.</summary>
    internal static string? KeyName(int vk, IReadOnlySet<string> mods) {
        if (Mods.ContainsKey(vk)) return null;
        List<string> held = [.. Input.Modifiers.Where(mods.Contains)];
        string? name = Names.GetValueOrDefault(vk) ?? Input.Vk.FirstOrDefault(k => k.Value == vk).Key ?? (vk is >= 0x30 and <= 0x5A ? $"{char.ToLowerInvariant((char)vk)}" : null);
        return name is not null && (Names.ContainsKey(vk) || held.Exists(m => m != "shift")) ? Lang.Of("按 ", "press ") + string.Join('+', [.. held, name]) : Lang.Of("打字", "typing");
    }

    /// <summary>IOException if Windows does not let us.</summary>
    public Hands Start() {
        new Thread(Run) { IsBackground = true, Name = "hands" }.Start();
        if (!ready.Wait(2000) || !hooked) throw new IOException("could not hook the keyboard and mouse");
        return this;
    }

    public void Dispose() {
        if (thread != 0) PostThreadMessageW(thread, Quit, 0, 0);
    }

    void Run() {
        thread = GetCurrentThreadId();
        PeekMessageW(out _, 0, 0, 0, 0);   // from here on it can be sent messages
        (onKey, onMouse) = (OnKey, OnMouse);
        nint module = GetModuleHandleW(null), keys = SetWindowsHookExW(KeyboardHook, onKey, module, 0), mouse = SetWindowsHookExW(MouseHook, onMouse, module, 0);
        hooked = keys != 0 && mouse != 0;
        ready.Set();
        while (hooked && GetMessageW(out _, 0, 0, 0) > 0) { }
        if (keys != 0) UnhookWindowsHookEx(keys);
        if (mouse != 0) UnhookWindowsHookEx(mouse);
    }

    void Touched(string kind, Touch info) {
        halt.Set();   // before anything else: stop our input between two keys
        loop.Soon(() => touch(kind, info));
    }

    // Hook procedures must return quickly; anything slow happens on the loop. An error is only noted, as in Python: from here it
    // would end the program.
    internal unsafe nint OnKey(int code, nint message, nint at) {
        var k = (KeyInfo*)at;
        try {
            if (code == 0 && Key((int)message, k->Vk, k->Extra)) return 1;
        } catch (Exception e) {
            Console.Error.WriteLine(e);
        }
        return CallNextHookEx(0, code, message, at);
    }

    internal unsafe nint OnMouse(int code, nint message, nint at) {
        var m = (MouseInfo*)at;
        try {
            if (code == 0) Mouse((int)message, m->At, m->Extra);
        } catch (Exception e) {
            Console.Error.WriteLine(e);
        }
        return CallNextHookEx(0, code, message, at);
    }

    /// <summary>Whether it is kept from everybody else.</summary>
    internal bool Key(int message, int vk, nuint extra) {
        bool ours = extra == Input.Ours, down = message is 0x100 or 0x104, up = message is 0x101 or 0x105;   // WM_KEYDOWN, WM_SYSKEYDOWN; the same for up
        if (ours && down) return false;
        if (vk == GoKey && go is not null) {
            if (down) loop.Soon(go);
            return true;
        }
        if (ours) return false;
        string? mod = Mods.GetValueOrDefault(vk);
        if (up && mod is not null) mods.Remove(mod);
        if (!down) return false;
        if (mod is not null) mods.Add(mod);
        if (mine?.Invoke(null) is true) return false;
        Touched("key", new(KeyName(vk, mods)));
        if (vk == Esc) {
            double now = Clock.Now;
            if (now - lastEsc < StopS) loop.Soon(stop);
            lastEsc = now;
        }
        return false;
    }

    internal void Mouse(int message, Spot at, nuint extra) {
        if (extra == Input.Ours) {
            from = null;   // it may have put the pointer elsewhere
            return;
        }
        bool wheel = message is 0x20A or 0x20E;   // WM_MOUSEWHEEL, WM_MOUSEHWHEEL
        string? button = Button(message);
        if ((button is not null || wheel) && mine?.Invoke(at) is true) {
            if (button is not null) (leaving, lastMove) = (true, Clock.Now);
            return;
        }
        if (button is not null || wheel) leaving = false;
        if (button is not null) Touched(button, new(At: at));
        else if (wheel) Touched(Lang.Of("滚轮", "scroll"), default);
        else if (message == Move && halt.Dragging) {
            if (!halt.On) Touched(Lang.Of("拖动时移动鼠标", "move the mouse during the drag"), default);
        } else if (message == Move && !halt.Typing && Far(at)) Touched(Moved, default);
    }

    /// <summary>Whether the mouse has now gone far enough to count, and is not at the assistant itself. From there it is measured
    /// anew.</summary>
    bool Far(Spot at) {
        double now = Clock.Now;
        bool rested = now - lastMove > RestS;
        lastMove = now;
        if (rested) leaving = false;
        if (!rested && from is var (start, far)) {
            double x = at.X - start.X, y = at.Y - start.Y;
            if (x * x + y * y < far * far) return false;
            if (!leaving && mine?.Invoke(at) is not true) {
                if (now - lastFar < MoreS) return false;
                lastFar = now;
                from = (at, MorePx * Scale(at));
                return true;
            }
        }
        from = (at, FarPx * Scale(at));
        return false;
    }

    readonly record struct KeyInfo(int Vk, int Scan, int Flags, int Time, nuint Extra);   // KBDLLHOOKSTRUCT
    readonly record struct MouseInfo(Spot At, int Data, int Flags, int Time, nuint Extra);   // MSLLHOOKSTRUCT

    struct Message {   // MSG
        public nint Window;
        public uint What;
        public nint One, Two;
        public uint Time;
        public Spot At;
    }

    delegate nint Hook(int code, nint message, nint at);
    [LibraryImport("user32")] private static partial nint SetWindowsHookExW(int which, Hook hook, nint module, uint thread);
    [LibraryImport("user32")] private static partial nint CallNextHookEx(nint hook, int code, nint message, nint at);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool UnhookWindowsHookEx(nint hook);
    [LibraryImport("user32")] private static partial int GetMessageW(out Message m, nint h, uint first, uint last);
    [LibraryImport("user32")] private static partial int PeekMessageW(out Message m, nint h, uint first, uint last, uint take);
    [LibraryImport("user32")] private static partial int PostThreadMessageW(uint thread, uint what, nint one, nint two);
    [LibraryImport("kernel32")] private static partial uint GetCurrentThreadId();
    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint GetModuleHandleW(string? name);
}
