#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
namespace SightPilot.Agent.Desktop;

/// <summary>A point on the screen.</summary>
public readonly record struct Spot(int X, int Y);

/// <summary>What all windows share: the connection to UI Automation, the user's name that is left out of views ("" for none), and
/// the password fields seen so far. Desk.start() of desk.py.</summary>
public sealed class Connection {
    public IUIAutomation2 Uia => throw new NotImplementedException();
    public string Me { get; set; } = "";
    public HashSet<object> Secrets { get; } = [];
    /// <summary>On the desktop thread.</summary>
    public static Connection Start() => throw new NotImplementedException();
}

/// <summary>One window to read and act in. All of it on the desktop thread. What cannot be done is a ToolError, written for the
/// model; Halted once the user is at it. Virtual so that tests can stand in for it, without a connection then.</summary>
/// <param name="hwnd">0: none.</param>
public class Desk(Connection? shared, Halt halt, nint hwnd) : WindowReader(shared?.Uia, hwnd, shared?.Me ?? "", shared?.Secrets) {
    protected Halt Halt => halt;

    /// <summary>Has our own windows taken off the points, or off the line between them, while body runs. stay: the pointer rests
    /// there afterwards. See LiveEx.Aside.</summary>
    public Action<IReadOnlyList<Spot>, bool, Action>? Aside { get; set; }

    /// <summary>Whether the focus is in a password field; null if it cannot be told.</summary>
    public virtual bool? InPassword() => throw new NotImplementedException();
    /// <summary>last is called right before the click, when nothing more is waited for: it throws if it must not go out after all.</summary>
    public virtual void ClickAt(int x, int y, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null, Action? last = null) => throw new NotImplementedException();
    public virtual void Wheel(int x, int y, int notches, bool sideways = false, IReadOnlyList<string>? mods = null) => throw new NotImplementedException();
    public virtual void Hover(int x, int y) => throw new NotImplementedException();
    public virtual void Drag(int x0, int y0, int x1, int y1, IReadOnlyList<string>? mods = null, Action? last = null) => throw new NotImplementedException();
    /// <summary>Whether h, which is in front, is this window or a dialog or menu of it.</summary>
    public virtual bool Ahead(nint h) => throw new NotImplementedException();
    public virtual void Front() => throw new NotImplementedException();
    /// <summary>How it was done: mouse, double, select or invoke.</summary>
    public virtual string Click(Node n, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null) => throw new NotImplementedException();
    public virtual void Select(Node n, string text, int? nth = null) => throw new NotImplementedException();
    public virtual void Type(string text) => throw new NotImplementedException();
    public virtual (int Control, IReadOnlyList<string> Names) Focused() => throw new NotImplementedException();
    public virtual IReadOnlyList<string> FocusPath() => throw new NotImplementedException();
    public virtual void Keys(string combo) => throw new NotImplementedException();
}

/// <summary>Keys and what is sent of them: the functions of desk.py that need no window.</summary>
public static class Input {
    public static readonly string[] Modifiers = ["ctrl", "shift", "alt", "win"];
    /// <summary>One way to write a combination. canon(combo)</summary>
    public static string Canon(string combo) => throw new NotImplementedException();
    public static bool SystemKey(string combo) => throw new NotImplementedException();
}
