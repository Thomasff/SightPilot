using System.Runtime.InteropServices;

namespace SightPilot.Agent.Desktop;

/// <summary>INPUT of SendInput, 64 bit: a key or something of the mouse.</summary>
[StructLayout(LayoutKind.Explicit, Size = 40)]
public struct InputEvent {
    [FieldOffset(0)] public int Type;   // 0: mouse, 1: key

    [FieldOffset(8)] public ushort Vk;
    [FieldOffset(10)] public ushort Scan;
    [FieldOffset(12)] public uint KeyFlags;
    [FieldOffset(24)] public nuint KeyExtra;

    [FieldOffset(8)] public int X;
    [FieldOffset(12)] public int Y;
    [FieldOffset(16)] public int Data;
    [FieldOffset(20)] public uint MouseFlags;
    [FieldOffset(32)] public nuint MouseExtra;
}

/// <summary>Keys and what is sent of them: the functions of desk.py that need no window.</summary>
public static partial class Input {
    /// <summary>Our input carries this, so that Hands can tell it from the user's.</summary>
    public const nuint Ours = 0x53505054;

    public static readonly string[] Modifiers = ["ctrl", "shift", "alt", "win"];

    /// <summary>In the order of VK in desk.py.</summary>
    public static readonly OrderedDictionary<string, int> Vk = new() {
        ["ctrl"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["enter"] = 0x0D, ["tab"] = 0x09, ["esc"] = 0x1B, ["delete"] = 0x2E,
        ["backspace"] = 0x08, ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27, ["home"] = 0x24, ["end"] = 0x23,
        ["pageup"] = 0x21, ["pagedown"] = 0x22, ["space"] = 0x20, ["insert"] = 0x2D, ["win"] = 0x5B,
        ["minus"] = 0xBD, ["equal"] = 0xBB, ["grave"] = 0xC0,
        ["f1"] = 0x70, ["f2"] = 0x71, ["f3"] = 0x72, ["f4"] = 0x73, ["f5"] = 0x74, ["f6"] = 0x75,
        ["f7"] = 0x76, ["f8"] = 0x77, ["f9"] = 0x78, ["f10"] = 0x79, ["f11"] = 0x7A, ["f12"] = 0x7B,
    };

    /// <summary>Keys with a name that put a character into a text.</summary>
    internal static readonly HashSet<string> Types = ["space", "minus", "equal", "grave"];

    // Navigation keys must be sent as extended keys; otherwise, with NumLock on, Shift+arrow acts as the
    // keypad key and Windows drops the Shift, so selections do not extend.
    static readonly HashSet<int> Extended = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B];

    // Other spellings a model uses for the same key. Sending and the rules both go through Canon.
    static readonly Dictionary<string, string> Aliases = new() {
        ["control"] = "ctrl", ["escape"] = "esc", ["del"] = "delete", ["return"] = "enter", ["windows"] = "win", ["ins"] = "insert",
        ["-"] = "minus", ["="] = "equal", ["`"] = "grave", ["backquote"] = "grave", ["backtick"] = "grave",
    };

    // Keys that act outside the window: the Start menu and every Win shortcut (a baseline opened the Magnifier with
    // Win+=), and switching windows.
    static readonly string[][] SwitchKeys = [["alt", "tab"], ["alt", "esc"], ["ctrl", "esc"], ["ctrl", "alt", "delete"]];   // with others held as well
    public static string SystemRefused => Lang.Of("已拦截：系统快捷键（Win 键、切换窗口）会离开这个窗口，只能操作当前窗口",
        "Blocked: system shortcuts (the Win key, switching windows) leave this window, and only the current window can be operated");

    /// <summary>The parts a character that needs shift stands for.</summary>
    static string[] Unshifted(string p) {
        if (p.Length != 1 || char.IsSurrogate(p[0]) || p[0] != '_' && PyText.IsWord(new(p[0]))) return [p];
        int at = (ushort)VkKeyScanW(p[0]);
        char plain = (char)(at >> 8 == 1 ? MapVirtualKeyW((uint)at & 0xff, 2) : 0);   // MAPVK_VK_TO_CHAR
        return plain != 0 && !Control(plain) ? ["shift", PyText.Lower(plain.ToString())] : [p];
    }

    /// <summary>One spelling per combination: lower case, aliases resolved, modifiers first in a fixed order, each once. A character
    /// that takes shift on this keyboard is its key with shift: ctrl+_ is not ctrl+minus. canon(combo)</summary>
    public static string Canon(string combo) {
        List<string> parts = [.. PyText.Lower(combo).Replace(" ", "").Split('+').SelectMany(Unshifted).Select(p => Aliases.GetValueOrDefault(p, p))];
        return string.Join('+', Modifiers.Where(parts.Contains).Concat(parts.Where(p => !Modifiers.Contains(p))));
    }

    public static bool SystemKey(string combo) {
        string[] parts = Canon(combo).Split('+');
        return parts.Contains("win") || SwitchKeys.Any(keys => keys.All(parts.Contains));
    }

    internal static bool Control(int c) => c is < 0x20 or >= 0x7F and < 0xA0;

    const uint Up = 2, Unicode = 4;

    // With the scan code: browsers fill in event.code from it, and some web games ignore a key without.
    static InputEvent Key(int vk, bool up) =>
        new() { Type = 1, Vk = (ushort)vk, Scan = (ushort)MapVirtualKeyW((uint)vk, 0), KeyFlags = (Extended.Contains(vk) ? 1u : 0) | (up ? Up : 0), KeyExtra = Ours };

    /// <summary>Down and up again, together with others: the first is held longest.</summary>
    internal static InputEvent[] Keys(params int[] vks) => [.. vks.Select(v => Key(v, false)), .. vks.Reverse().Select(v => Key(v, true))];

    /// <summary>Types a character by its code. An emoji takes two of them, which must not come apart.</summary>
    internal static InputEvent[] Char(ReadOnlySpan<char> c) {
        var all = new List<InputEvent>();
        foreach (char unit in c)
            foreach (uint up in (uint[])[0, Up]) all.Add(new() { Type = 1, Scan = unit, KeyFlags = Unicode | up, KeyExtra = Ours });
        return [.. all];
    }

    internal static InputEvent Mouse(uint flags, int x = 0, int y = 0, int data = 0) =>
        new() { Type = 0, X = x, Y = y, Data = data, MouseFlags = flags, MouseExtra = Ours };

    /// <param name="all">See Screens.</param>
    internal static InputEvent Move(int x, int y, Rect all) =>
        // MOVE|ABSOLUTE|VIRTUALDESK, in 0..65535 across the virtual screen
        Mouse(0x8001 | 0x4000, (int)Math.Round((x - all.Left) * 65535L / (double)(all.Right - all.Left - 1)), (int)Math.Round((y - all.Top) * 65535L / (double)(all.Bottom - all.Top - 1)));

    /// <summary>Key downs and ups that wrap other input in modifier keys, e.g. ctrl around a click.</summary>
    internal static (InputEvent[] On, InputEvent[] Off) Held(IReadOnlyList<string>? mods) {
        int[] vks = [.. (mods ?? []).Select(m => Vk[m])];
        var all = Keys(vks);
        return (all[..vks.Length], all[vks.Length..]);
    }

    /// <summary>The key that writes this character; null if this keyboard has none.</summary>
    internal static int? KeyFor(char c) => VkKeyScanW(c) is var at and not -1 ? at & 0xff : null;

    /// <summary>desktop_rect(): all screens together.</summary>
    internal static Rect Screens() {
        int l = GetSystemMetrics(76), t = GetSystemMetrics(77);   // SM_XVIRTUALSCREEN and those after it
        return new(l, t, l + GetSystemMetrics(78), t + GetSystemMetrics(79));
    }

    /// <summary>The one way out for all keys and mouse input of ours.</summary>
    internal static unsafe void Send(InputEvent[] events) {
        fixed (InputEvent* first = events) SendInput((uint)events.Length, first, sizeof(InputEvent));
    }

    /// <summary>time.sleep(): to the millisecond, where Thread.Sleep may take 15 more. A drag has ten of these.</summary>
    internal static void Rest(double seconds) {
        nint timer = CreateWaitableTimerExW(0, 0, 2, 0x1F0003);   // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS
        long due = -(long)Math.Ceiling(seconds * 1e7);
        bool set = timer != 0 && SetWaitableTimer(timer, due, 0, 0, 0, false);
        if (set) _ = WaitForSingleObject(timer, uint.MaxValue);
        if (timer != 0) CloseHandle(timer);
        if (!set) Thread.Sleep((int)Math.Ceiling(seconds * 1000));
    }

    [LibraryImport("user32")] private static unsafe partial uint SendInput(uint count, InputEvent* first, int size);
    [LibraryImport("user32")] private static partial short VkKeyScanW(ushort c);
    [LibraryImport("user32")] private static partial uint MapVirtualKeyW(uint code, uint how);
    [LibraryImport("user32")] private static partial int GetSystemMetrics(int index);
    [LibraryImport("kernel32")] private static partial nint CreateWaitableTimerExW(nint security, nint name, uint flags, uint access);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWaitableTimer(nint timer, in long due, int period, nint done, nint with, [MarshalAs(UnmanagedType.Bool)] bool resume);
    [LibraryImport("kernel32")] private static partial uint WaitForSingleObject(nint h, uint ms);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseHandle(nint h);
}
