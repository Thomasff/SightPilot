using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SightPilot.Agent.Desktop;

/// <summary>One control on screen, as the last read found it.</summary>
public class Node {
    public required IUIAutomationElement Element { get; init; }
    public required Node? Parent { get; init; }
    public required int Depth { get; init; }
    public required string Name { get; init; }
    /// <summary>What Windows calls its type, in the user's language, and the number of the type.</summary>
    public required string Type { get; init; }
    public required int Control { get; init; }
    public required Rect Rect { get; init; }
    public required bool HasText { get; set; }
    /// <summary>A password field: it is to be painted over in pictures.</summary>
    public bool Secret { get; init; }
    public string? Value { get; set; }
    /// <summary>焦点, 已选, 不可用, 开 or 关. View writes them in the assistant's language.</summary>
    public List<string> States { get; } = [];
    /// <summary>For the text control with the focus: its text, and where the selection starts and ends.</summary>
    public (string Text, int? From, int? To)? Doc { get; set; }
}

/// <summary>Reads what a window shows through UI Automation. Desk.read() of desk.py, node for node.
/// What acts in it is in Desk.</summary>
/// <param name="uia">null only in tests that stand in for Read.</param>
/// <param name="me">Nodes that show this name are left out; "" keeps them.</param>
/// <param name="secrets">What tells the password fields seen so far, see Walk. Hand the same set to the readers of all windows
/// and tasks, so that a field stays one; they are to run on one thread then.</param>
public partial class WindowReader(IUIAutomation? uia, nint window, string me, HashSet<object>? secrets = null) {
    const int Name = 30005, LocalType = 30004, Control = 30003, Enabled = 30010, Offscreen = 30022, Focus = 30008, Value = 30045, Toggle = 30086,
        Selected = 30079, Expand = 30070, Bounds = 30001, HasTextPattern = 30040, HasToggle = 30041, Handle = 30020, Password = 30019, Id = 30000;
    const int TextPattern = 10014, Edit = 50004, Thumb = 50027, ScrollBar = 50014, TitleBar = 50037, ElementAndSubtree = 7;
    const int DocChars = 20000, ValueChars = 400;
    const int NudgeMs = 200;   // how long one empty message waits for its answer
    const double NudgeS = 0.002;
    static string Hidden => Lang.Of("（密码框，内容不显示）", "(password field, content not shown)");   // stands for whatever is in a password field, also when it is empty

    IUIAutomationCacheRequest? request;   // made for the first read
    HashSet<(string, int, Rect)> focus = [];   // what had the focus when the window was last read in front
    readonly HashSet<object> secrets = secrets ?? [];
    bool there;
    HashSet<nint> seen = [];
    List<Node> nodes = [];
    List<Node> unseen = [];   // password fields within what is left out of the view: only to be painted over

    static IUIAutomationCacheRequest Request(IUIAutomation uia) {
        var r = uia.CreateCacheRequest();
        foreach (int p in (int[])[Name, LocalType, Control, Enabled, Offscreen, Focus, Value, Toggle, Selected, Expand, Bounds, HasTextPattern, HasToggle, Handle, Password, Id]) r.AddProperty(p);
        r.SetTreeScope(ElementAndSubtree);
        r.SetTreeFilter(uia.ControlViewCondition());
        return r;
    }

    /// <summary>0: none.</summary>
    public nint Hwnd => window;

    /// <summary>All controls on screen in document order, those of the window's menus and dialogs included.</summary>
    public virtual List<Node> Read() {
        bool read = false;
        // Word in front answers only every 60 ms or so while it has nothing to do, and is asked a dozen times: 1.3 s for a read, 0.15
        // when empty messages keep it awake. The next one waits for the answer to the last, so that they do not pile up in a program that hangs.
        new Thread(() => {
            while (!Volatile.Read(ref read)) {
                SendMessageTimeoutW(window, 0, 0, 0, 2, NudgeMs, out _);   // WM_NULL, SMTO_ABORTIFHUNG
                Input.Rest(NudgeS);
            }
        }) { IsBackground = true, Name = "nudge" }.Start();
        try {
            return Walked();
        } finally {
            Volatile.Write(ref read, true);
        }
    }

    List<Node> Walked() {
        (nodes, unseen, seen) = ([], [], []);
        there = Ahead(Foreground());
        if (there) focus = [];
        foreach (nint h in Tops()) {
            if (seen.Contains(h)) continue;   // walked already as part of an earlier window
            IUIAutomationElement root;
            try {
                root = uia!.ElementFromHandleBuildCache(h, request ??= Request(uia));
            } catch (Exception e) when (Uia.Failed(e)) {
                continue;
            }
            Walk(root, null, 0);
        }
        return nodes;
    }

    public virtual List<nint> Tops() {
        int pid = Pid(window);
        return [window, .. Visible().Where(h => h != window && Pid(h) == pid)];
    }

    /// <summary>desk.windows(None): the visible top-level windows of all programs, front to back.</summary>
    internal static List<nint> Visible() {
        var all = new List<nint>();
        EnumWindows((h, _) => {
            if (IsWindowVisible(h)) all.Add(h);
            return true;
        }, 0);
        return all;
    }

    /// <summary>Whether h, which is in front, is this window or a dialog or menu of it.</summary>
    public virtual bool Ahead(nint h) => h == window || Pid(h) == Pid(window);

    /// <summary>The window that takes the keys now.</summary>
    internal virtual nint Foreground() => GetForegroundWindow();

    /// <summary>What a password field is known by later on, see Walk.</summary>
    List<object> Tells(int control, string? name, Rect rect, int[]? id) {
        List<object> tells = [View.OneLine(Bare(name)) is { Length: > 0 } n ? (window, control, n) : (window, control, rect)];
        if (id is { Length: > 0 }) tells.Add(string.Join('.', id));
        return tells;
    }

    /// <summary>Whether this one, by what it says now, is a password field seen before.</summary>
    private protected bool KnownSecret(int control, string? name, Rect rect, int[]? id) => Tells(control, name, rect, id).Exists(secrets.Contains);

    static string Bare(string? name) => PyText.Strip(name ?? "").Trim('\u202a', '\u202c');

    /// <summary>Within the bounds of a parent that has the focus: an open drop-down list.</summary>
    static bool Inside(Rect r, Node? parent) => parent is { Rect: var p } && parent.States.Contains("焦点")
        && r.Left < r.Right && r.Top < r.Bottom && p.Left <= r.Left && p.Top <= r.Top && r.Right <= p.Right && r.Bottom <= p.Bottom;

    /// <summary>What it is and whether it is a password field; null if it is not on screen.</summary>
    Node? Seen(IUIAutomationElement el, Node? parent, int depth) {
        RuntimeHelpers.EnsureSufficientExecutionStack();   // RecursionError there; running out ends the program here, and a page may be as deep as it likes
        var rect = el.CachedBoundingRectangle();
        // Office flags the items of an open drop-down list offscreen; trust them inside a focused list.
        if (depth > 0 && el.GetCachedPropertyValue(Offscreen) is true && !Inside(rect, parent)) return null;
        int control = (int)el.GetCachedPropertyValue(Control)!;
        if (control is Thumb or ScrollBar or TitleBar) return null;
        string name = View.OneLine(Bare(el.GetCachedPropertyValue(Name) as string));
        // A password field whose text is shown says it is a plain one, and may be another control with the same name.
        object? said = el.GetCachedPropertyValue(Password);
        var tells = Tells(control, name, rect, el.GetCachedPropertyValue(Id) as int[]);
        bool known = said is true || tells.Exists(secrets.Contains);
        if (known) secrets.UnionWith(tells);
        bool secret = known || said is not false;   // one that does not say is taken for a password field too
        return new() {
            Element = el, Parent = parent, Depth = depth, Rect = rect, Control = control,
            Name = name, Secret = secret,
            Type = View.OneLine(el.GetCachedPropertyValue(LocalType) as string ?? ""),   // a web page can write its own type too
            HasText = !secret && el.GetCachedPropertyValue(HasTextPattern) is true,
        };
    }

    /// <summary>Nothing of it is told, but a password field in it is on the pictures all the same.</summary>
    void LeaveOut(Node n) {
        if (n.Secret) {
            unseen.Add(n);
            HideAround(n);
            return;
        }
        if (n.Element.GetCachedChildren() is not { } kids) return;
        for (int i = 0, all = kids.Length(); i < all; i++)
            if (Seen(kids.GetElement(i), n, n.Depth + 1) is { } kid) LeaveOut(kid);
    }

    /// <summary>What is inside may be named after the text, and the text of a page around it has it too.</summary>
    static void HideAround(Node n) {
        for (var up = n.Parent; up is not null; up = up.Parent) (up.Doc, up.HasText) = (null, false);
    }

    void Walk(IUIAutomationElement el, Node? parent, int depth) {
        if (Seen(el, parent, depth) is not { } n) return;
        var (rect, control, secret) = (n.Rect, n.Control, n.Secret);
        if ((secret ? Hidden : el.GetCachedPropertyValue(Value)) is string v && PyText.Strip(v) is { Length: > 0 } value) {
            // Whether the last line is ended decides how to add another.
            string end = v[PyText.RightStrip(v).Length..].Replace("\r\n", "\n").Replace('\r', '\n');
            n.Value = control == Edit ? value + new string('\n', end.Count(c => c == '\n')) : value;
        }
        if (n.Value is null && n.HasText) n.Value = Text(el);
        if (el.GetCachedPropertyValue(Enabled) is false) n.States.Add("不可用");
        var at = (n.Name, control, rect);
        // Behind another window nothing has the focus, but what had it gets it back with the window.
        if (el.GetCachedPropertyValue(Focus) is true || !there && focus.Contains(at)) {
            n.States.Add("焦点");
            if (there) focus.Add(at);
            if (n.HasText) n.Doc = ReadDoc(el);
        }
        // The toggle state reads 0 on controls without one too.
        if (el.GetCachedPropertyValue(Toggle) is int and (0 or 1) and var on && el.GetCachedPropertyValue(HasToggle) is true) n.States.Add(on == 1 ? "开" : "关");
        if (el.GetCachedPropertyValue(Selected) is true) n.States.Add("已选");
        if (el.GetCachedPropertyValue(Handle) is int h and not 0) seen.Add(h);
        if (Mine(n.Name)) {   // the account name in a title bar: never part of a view
            LeaveOut(n);
            return;
        }
        if (Mine(n.Value)) n.Value = null;
        if (Mine(n.Doc?.Text)) n.Doc = null;
        nodes.Add(n);
        if (secret) {
            HideAround(n);
            return;
        }
        if (el.GetCachedChildren() is not { } kids) return;
        for (int i = 0, all = kids.Length(); i < all; i++) Walk(kids.GetElement(i), n, depth + 1);
    }

    /// <summary>All password fields of the last read, those the view leaves out included.</summary>
    public virtual IEnumerable<Node> SecretFields() => [.. nodes.Where(n => n.Secret), .. unseen];

    bool Mine(string? text) => me != "" && text is not null && text.Contains(me, StringComparison.OrdinalIgnoreCase);

    /// <summary>Text boxes without a value (PowerPoint placeholders) tell their content as a range of text.</summary>
    static string? Text(IUIAutomationElement el) {
        try {
            return el.GetCurrentPattern(TextPattern) is IUIAutomationTextPattern p && PyText.Strip(p.DocumentRange().GetText(ValueChars)) is { Length: > 0 } text ? text : null;
        } catch (Exception e) when (Uia.Failed(e)) {
            return null;
        }
    }

    static (string, int?, int?)? ReadDoc(IUIAutomationElement el) {
        try {
            if (el.GetCurrentPattern(TextPattern) is not IUIAutomationTextPattern p) return null;
            var all = p.DocumentRange();
            string text = all.GetText(DocChars);
            if (p.GetSelection() is not { } picked || picked.Length() == 0) return (text, null, null);
            var range = picked.GetElement(0);
            int Offset(int end) {
                var before = all.Clone();
                before.MoveEndpointByRange(1, range, end);
                return PyText.Len(before.GetText(-1));
            }
            return (text, Offset(0), Offset(1));
        } catch (Exception e) when (Uia.Failed(e)) {
            return null;
        }
    }

    internal static int Pid(nint h) {
        _ = GetWindowThreadProcessId(h, out int pid);
        return pid;
    }

    delegate bool Each(nint h, nint _);
    [LibraryImport("user32")] internal static partial nint GetForegroundWindow();
    [LibraryImport("user32")] private static partial uint GetWindowThreadProcessId(nint h, out int pid);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool IsWindowVisible(nint h);
    [DllImport("user32")] static extern bool EnumWindows(Each each, nint _);
}
