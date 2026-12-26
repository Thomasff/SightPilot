using System.Runtime.InteropServices;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>A point on the screen.</summary>
public readonly record struct Spot(int X, int Y);

/// <summary>What all windows share: the connection to UI Automation, the user's name that is left out of views ("" for none), and
/// the password fields seen so far. Desk.start() of desk.py.</summary>
/// <param name="uia">null only in tests.</param>
public sealed class Connection(IUIAutomation? uia = null) {
    const int ListenMs = 1000;

    public IUIAutomation? Uia => uia;
    public string Me { get; set; } = "";
    public HashSet<object> Secrets { get; } = [];

    /// <summary>desk.ME: the account name as it is looked for in views.</summary>
    public static string User { get; } = PyText.Lower(((string[])["LOGNAME", "USER", "LNAME", "USERNAME"])
        .Select(Environment.GetEnvironmentVariable).FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? Environment.UserName);

    /// <summary>On the desktop thread.</summary>
    public static Connection Start() {
        var uia = Desktop.Uia.Create();
        // Office builds the document panes' UIA tree only after some client listens for events. On a thread of its own: a window
        // of any program that hangs holds this up, maybe for as long as it hangs.
        var listen = new Thread(() => {
            try {
                uia.AddFocusChangedEventHandler(null, sink);
            } catch (Exception e) when (Desktop.Uia.Failed(e)) {
                Console.Error.WriteLine(e);
            }
        }) { IsBackground = true };
        listen.SetApartmentState(ApartmentState.MTA);
        listen.Start();
        listen.Join(ListenMs);
        return new(uia) { Me = User };
    }

    static readonly FocusSink sink = new();

    [ClassInterface(ClassInterfaceType.None)]
    sealed class FocusSink : IUIAutomationFocusChangedEventHandler {
        public void HandleFocusChangedEvent(IUIAutomationElement? sender) { }
    }
}

/// <summary>One window to read and act in. All of it on the desktop thread. What cannot be done is a ToolError, written for the
/// model; Halted once the user is at it. Virtual so that tests can stand in for it, without a connection then.</summary>
/// <param name="hwnd">0: none.</param>
public partial class Desk(Connection? shared, Halt halt, nint hwnd) : WindowReader(shared?.Uia, hwnd, shared?.Me ?? "", shared?.Secrets) {
    const int SelectionItemPattern = 10010, InvokePattern = 10000, TextPattern = 10014, IsSelected = 30079, ControlType = 30003, Descendants = 4;
    const int From = 0, To = 1;   // the ends of a range
    const int MostHits = 50, MostNames = 60;
    const string Null = "NULL COM pointer access";

    internal static string PasswordRefused => Lang.Of("焦点在密码框，密码由用户自己输，未输入。用 mark 请用户输，不要问密码是什么，也不要写出密码；同一次的 act 写 {\"do\":\"wait\",\"until\":\"password\"}，"
        + "用户输完、焦点离开密码框就叫你",
        "The focus is in a password field. Users type their passwords themselves, so nothing was typed. Ask the user with mark to type it; do not ask what the password is, and do not write it out. "
        + "In the same reply make act {\"do\":\"wait\",\"until\":\"password\"}: you are called once the user has typed it and the focus has left the password field");

    // About 0.3 s in all (was 0.85: 12 steps, 0.03, 0.2). On PowerPoint, once the end is reached twice (below), 8 steps
    // at 0.02 with a 0.1 hold and 12 steps with no hold both landed within a pixel; a short hold is kept for apps that
    // start a drag only after the pointer rests a moment on press, or take the drop only after it rests on the target.
    const int DragSteps = 8;         // moves between press and release: some apps take a single jump for no drag at all
    const double DragPause = 0.02;   // seconds after each move, for the app to follow
    const double DragHold = 0.05;    // seconds still after the press and before the release
    const double LineRest = 0.03;    // seconds after the end of a line
    const double FirstRest = 0.05;   // seconds after the first character: an app just started may take a while for that, and reads it as the next one if that comes too soon

    protected Halt Halt => halt;

    /// <summary>Has our own windows taken off the points, or off the line between them, while body runs. stay: the pointer rests
    /// there afterwards. See LiveEx.Aside.</summary>
    public Action<IReadOnlyList<Spot>, bool, Action>? Aside { get; set; }

    /// <summary>Tests put a list here: nothing of theirs may go out.</summary>
    internal Action<InputEvent[]> Send { get; set; } = Input.Send;
    internal virtual void Rest(double seconds) => Input.Rest(seconds);
    internal virtual Rect Screens() => Input.Screens();

    /// <summary>Whether the next key goes into a password field, asked fresh. null if another window has the focus, or it
    /// cannot be read: some apps never tell, and typing must go on there.</summary>
    public virtual bool? InPassword() {
        nint h = Foreground();
        if (!Ahead(h)) return null;
        try {
            if (shared!.Uia!.GetFocusedElement() is not { } el) return null;
            var r = Bounds(el);
            bool known = KnownSecret(el.CurrentControlType(), el.CurrentName(), r, el.GetRuntimeId());
            if (el.CurrentIsPassword() || known) return true;
            return h == Hwnd ? false : null;   // another window of the app: they may have gone to copy the password
        } catch (Exception e) when (Uia.Failed(e)) {
            return null;
        }
    }

    static Rect Bounds(IUIAutomationElement el) {
        if (el.CurrentBoundingRectangle(out var r) is var code and < 0) Marshal.ThrowExceptionForHR(code);
        return r;
    }

    static IUIAutomationTextPattern? TextOf(IUIAutomationElement el) => (IUIAutomationTextPattern?)el.GetCurrentPattern(TextPattern);

    /// <summary>Around mouse input at the points, or along the line between them. See Aside.</summary>
    void Clear(Spot[] points, bool stay, Action body) {
        if (Aside is not { } aside) {
            body();
            return;
        }
        aside(points, stay, () => {
            Front();   // another window may have come up during the wait
            body();
        });
    }

    /// <summary>Right before mouse input at a point: a ToolError if something else than this window would get it.</summary>
    protected virtual void Reach(Spot at) { }

    /// <summary>A real click at a screen point. last is called right before it, when nothing more is waited for: it throws if
    /// the click must not go out after all.</summary>
    public virtual void ClickAt(int x, int y, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null, Action? last = null) {
        Front();
        Clear([new(x, y)], false, () => {
            last?.Invoke();
            ClickPoint(new(x, y), twice, right, mods);
        });
    }

    /// <summary>Moves to a point and turns the wheel there: Windows scrolls what is under the pointer, focused or not.</summary>
    /// <param name="notches">Above 0 scrolls up, or right when sideways.</param>
    public virtual void Wheel(int x, int y, int notches, bool sideways = false, IReadOnlyList<string>? mods = null) {
        Front();
        Clear([new(x, y)], false, () => {
            Reach(new(x, y));
            halt.Check();
            var (on, off) = Input.Held(mods);
            var turn = Input.Mouse(sideways ? 0x1000u : 0x0800, data: notches > 0 ? 120 : -120);
            Send([.. on, Input.Move(x, y, Screens()), .. Enumerable.Repeat(turn, Math.Abs(notches)), .. off]);
        });
    }

    public virtual void Hover(int x, int y) {
        Front();
        Clear([new(x, y)], true, () => {
            Reach(new(x, y));
            halt.Check();
            Send([Input.Move(x, y, Screens())]);
        });
    }

    /// <param name="last">See ClickAt.</param>
    public virtual void Drag(int x0, int y0, int x1, int y1, IReadOnlyList<string>? mods = null, Action? last = null) {
        Front();
        Clear([new(x0, y0), new(x1, y1)], false, () => {
            last?.Invoke();
            DragPoints(new(x0, y0), new(x1, y1), mods);
        });
    }

    /// <summary>Move and click in one SendInput, which Windows never interleaves with other input: a user's mouse moving in
    /// between cannot shift the click. The pointer stays where it clicked.</summary>
    /// <param name="mods">Modifier keys held around the click, in the same SendInput.</param>
    void ClickPoint(Spot at, bool twice, bool right, IReadOnlyList<string>? mods) {
        Reach(at);
        halt.Check();
        InputEvent down = Input.Mouse(right ? 8u : 2), up = Input.Mouse(right ? 0x10u : 4);
        var (on, off) = Input.Held(mods);
        InputEvent[] once = [down, up], all = twice ? [.. once, .. once] : once;
        Send([.. on, Input.Move(at.X, at.Y, Screens()), .. all, .. off]);
    }

    /// <summary>Press at one point, move in steps, release at the other. Unlike a click this takes several SendInputs; when the
    /// user takes over halfway, Esc cancels the drag (in apps that take it) and the button is released back at the start.</summary>
    void DragPoints(Spot from, Spot to, IReadOnlyList<string>? mods) {
        Reach(from);
        Reach(to);
        halt.Check();
        var (on, off) = Input.Held(mods);
        var all = Screens();
        Send([.. on, Input.Move(from.X, from.Y, all), Input.Mouse(2)]);
        bool done = false;
        halt.Dragging = true;
        try {
            Rest(DragHold);
            int back = to.X > from.X ? -1 : 1;
            static int Part(int whole, int k) => (int)Math.Floor((double)whole * k / DragSteps);
            // PowerPoint drops at the second-to-last distinct position it was moved to, and a move to where the pointer
            // already is does not count: the end is reached twice, from one pixel back, so it is off by a pixel at most.
            for (int i = 1; i < DragSteps + 3; i++) {
                halt.Check(Lang.Of("拖动途中用户开始操作，已取消拖动，在起点松开", "The user took over during the drag; it was canceled and let go at the start"));
                int k = Math.Min(i, DragSteps);
                Send([Input.Move(from.X + Part(to.X - from.X, k) + (i == DragSteps + 1 ? back : 0), from.Y + Part(to.Y - from.Y, k), all)]);
                Rest(DragPause);
            }
            Rest(DragHold);
            done = true;
        } finally {
            halt.Dragging = false;
            if (!done) {
                Send([.. Input.Keys(Input.Vk["esc"]), Input.Move(from.X, from.Y, all)]);
                Rest(DragHold);
            }
            Send([Input.Mouse(4), .. off]);
        }
    }

    public virtual void Front() {
        if (Ahead(Foreground())) return;   // a dialog or menu of ours has the focus: keep it
        // Any synthetic input lets this process take the foreground. Not Alt: Office would enter KeyTips mode.
        Nudge();
        SetForegroundWindow(Hwnd);
        Rest(0.08);
    }

    protected void Nudge() => Send([Input.Mouse(1)]);   // MOUSEEVENTF_MOVE by zero

    /// <summary>A real click at the element's center, as a person would. UIA patterns are only a fallback for
    /// elements without a usable position: Toggle on Office ribbon buttons flips the look without running
    /// the command, and Invoke on an Excel cell starts editing it.
    /// How it was done: mouse, double, select or invoke.</summary>
    public virtual string Click(Node n, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null) {
        Front();
        var el = n.Element;
        if (HitPoint(el) is { } at) {
            Clear([at], false, () => ClickPoint(at, twice, right, mods));
            return twice ? "double" : "mouse";
        }
        if (right || mods is { Count: > 0 }) throw new ToolError(Lang.Of("目标没有可点击的位置，不能右键或按住修饰键点击", "The target has no position to click, so it cannot be right-clicked or clicked with a key held"));
        halt.Check();
        if (Pattern(el, SelectionItemPattern) is { } item) {
            ((IUIAutomationSelectionItemPattern)item).Select();
            return "select";
        }
        if (Pattern(el, InvokePattern) is { } button) {
            ((IUIAutomationInvokePattern)button).Invoke();
            return "invoke";
        }
        throw new ToolError(Lang.Of("目标没有可点击的位置", "The target has no position to click"));
    }

    static object? Pattern(IUIAutomationElement el, int which) {
        try {
            return el.GetCurrentPattern(which);
        } catch (Exception e) when (Uia.Failed(e)) {
            return null;
        }
    }

    /// <summary>Where a person would click: on the element's first line of text if it has one, else its center.
    /// PowerPoint lets a click in a title placeholder's empty middle fall through to the slide (a double
    /// click there even adds a new text box), and UIA/MSAA hit-testing was unreliable here to detect that.</summary>
    internal virtual Spot? HitPoint(IUIAutomationElement el) {
        var r = Bounds(el);
        if (r.Right <= r.Left || r.Bottom <= r.Top) return null;
        double[]? line = null;
        try {
            line = TextOf(el)?.DocumentRange().GetBoundingRectangles();
        } catch (Exception e) when (Uia.Failed(e)) { }
        if (line is { Length: >= 4 } && line[2] > 0 && line[3] > 0)   // left, top, width, height of line 1
            return new((int)(line[0] + line[2] / 2), (int)(line[1] + line[3] / 2));
        return new(r.Left + r.Right >> 1, r.Top + r.Bottom >> 1);
    }

    /// <summary>Select the nth occurrence of text inside a text control through UIA, so typing replaces it.</summary>
    public virtual void Select(Node n, string text, int? nth = null) {
        if (Pattern(n.Element, TextPattern) is not { } p) throw new ToolError(Lang.Of("这个控件不支持按文字选中", "This control does not support selecting by text"));
        var tp = (IUIAutomationTextPattern)p;
        var hits = new List<IUIAutomationTextRange>();
        var rest = tp.DocumentRange();
        while (hits.Count < MostHits && rest.FindText(text, false, false) is { } found) {
            hits.Add(found);
            rest = rest.Clone();
            rest.MoveEndpointByRange(From, found, To);
        }
        if (hits.Count == 0) throw new ToolError(Lang.Of("控件里没有这段文字，要逐字取自界面", "This text is not in the control, take it from the view word for word"));
        if (nth is null && hits.Count > 1) throw new ToolError(Lang.Of($"这段文字在控件里出现 {hits.Count} 次，请用 nth 指明第几处", $"This text appears {hits.Count} times in the control, use nth to say which one"));
        if (nth is int k && !(k >= 1 && k <= hits.Count)) throw new ToolError(Lang.Of($"这段文字只出现 {hits.Count} 次，nth 超出范围", $"This text appears only {Lang.Count(hits.Count, "time")}, nth is out of range"));
        var hit = hits[(nth ?? 1) - 1];
        halt.Check();
        Front();
        for (int attempt = 0; attempt < 2; attempt++) {
            halt.Check();
            try {
                n.Element.SetFocus();
            } catch (Exception e) when (Uia.Failed(e)) { }
            hit.Select();
            Rest(0.15);
            if (tp.GetSelection() is { } picked && picked.Length() > 0 && picked.GetElement(0).GetText(-1) == hit.GetText(-1)) return;
            if (attempt == 0 && HitPoint(n.Element) is not null) {   // e.g. a text box that takes a selection only while edited
                Click(n);
                Rest(0.3);
            }
        }
        throw new ToolError(Lang.Of("选中没有生效", "The selection did not take effect"));
    }

    /// <summary>What gets the keys: the window, and the kind of control in it, 0 where that cannot be read. null: another app does.</summary>
    protected (nint Window, int Control, string Name)? Taker() {
        nint h = Foreground();
        if (!Ahead(h)) return null;
        try {
            return shared?.Uia?.GetFocusedElement() is { } el ? (h, el.CurrentControlType(), el.CurrentName() ?? "") : (h, 0, "");
        } catch (Exception e) when (Uia.Failed(e)) {
            return (h, 0, "");
        }
    }

    (nint Window, int Control, string Name)? taker;   // when the text under way began

    /// <summary>A ToolError once the keys go elsewhere than when the text began: a window came up, or the end of a line led to something
    /// that takes no text. From one field or cell to the next is fine.</summary>
    void Stay(string typed, int i) {
        if (taker is not { } was) return;
        var now = Taker();
        if (now is { } on && on.Window == was.Window && (on.Control == was.Control || on.Control == 0 || was.Control == 0 || on.Control is Controls.Edit or Controls.DataItem)) return;
        string where = now is { Name: { } name } && PyText.Strip(name) != "" ? Lang.Of($"到了“{PyText.Slice(View.OneLine(name), 0, 40)}”上", $"moved to “{PyText.Slice(View.OneLine(name), 0, 40)}”") : Lang.Of("不在原来的输入框了", "left the input box");
        throw new ToolError(Lang.Of($"输入了前 {i} 个字{UpTo(typed)}后，焦点{where}，余下的没有输入。先看清现在的焦点在哪，再接着打余下的，不要从头打",
            $"After {Lang.Count(i, "character")}{UpTo(typed)} the focus {where}, and the rest was not typed. First see where the focus is now, then type only the rest, not all of it again"));
    }

    /// <summary>The last of what was typed, for the model, which cannot count characters.</summary>
    internal static string UpTo(string typed) {
        int at = Math.Max(0, typed.Length - 20);
        if (at > 0 && char.IsLowSurrogate(typed[at])) at++;
        string tail = View.OneLine(typed[at..]);
        return Lang.Of($"（到“{tail}”为止）", $" (up to “{tail}”)");
    }

    /// <param name="line">What is pressed where a line ends, spelled as Input.Canon gives it.</param>
    /// <param name="from">What stands before this was typed by the calls before this one.</param>
    /// <param name="gap">Seconds from one character to the next.</param>
    public virtual void Type(string text, string line = "enter", int from = 0, double gap = 0) {
        int i = from - text.Take(from).Count(char.IsLowSurrogate);   // characters so far
        if (from > 0) Stay(text[..from], i);   // before the window is brought to the front, or it could not be told
        Front();
        if (from == 0) taker = Taker();
        for (int at = from, units; at < text.Length; at += units, i++) {
            units = char.IsHighSurrogate(text[at]) && at + 1 < text.Length && char.IsLowSurrogate(text[at + 1]) ? 2 : 1;
            halt.Check(i > 0 ? Lang.Of($"输入了前 {i} 个字{UpTo(text[..at])}时用户开始自己操作，余下的没有输入", $"The user took over after {Lang.Count(i, "character")}{UpTo(text[..at])}, the rest was not typed") : null);
            if ((at == from || text[at - 1] is '\n' or '\t') && InPassword() is true) throw new ToolError(PasswordRefused + (i > 0 ? Lang.Of($"（前 {i} 个字已经输入在别处）", $" (the {Lang.Count(i, "character")} before that went in elsewhere)") : ""));
            if (at > from && text[at - 1] == '\n' && taker is { Control: not 0 }) {
                Rest(LineRest);   // for the app to move the focus, if it does
                Stay(text[..at], i);
            }
            // The first was asked about before typing; what went before may have led to another button since.
            if (text[at] == '\n' && text.AsSpan(0, at).IndexOfAny('\n', '\t') >= 0 && Pressed() is { } on)
                throw new ToolError(Lang.Of($"输入了前 {i} 个字后，焦点到了“{View.OneLine(on.Name)}”按钮上，没有按回车，余下的没有输入", $"After {Lang.Count(i, "character")} the focus moved to the button “{View.OneLine(on.Name)}”; Enter was not pressed and the rest was not typed"));
            Send(text[at] == '\n' ? Input.Keys([.. line.Split('+').Select(k => Input.Vk[k])]) : Input.Char(text.AsSpan(at, units)));
            if (gap > 0) Rest(gap);
            if (at == 0 && text[0] != '\n') {
                Rest(FirstRest);
                if (Taker() is { } now && now.Window == taker?.Window) taker = now;   // a cell of a table begins to be edited in a box of its own
            }
        }
    }

    /// <summary>The type and the names of what the next key acts on: asked fresh, since the view's focus state is stale
    /// whenever another window (the overlay, the user's) was in front when it was read. A list holding the focus, or
    /// one of its items, acts on all its selected items: PowerPoint's thumbnail pane takes the focus itself, Delete
    /// there still removes the selected slides, and after a ctrl+click the focused item is only one of them.</summary>
    public virtual (int Control, IReadOnlyList<string> Names) Focused() {
        Front();
        var u = shared!.Uia!;
        var el = u.GetFocusedElement() ?? throw new ToolError(Null);
        var scope = el.CurrentControlType() is Controls.ListItem or Controls.TreeItem ? u.ControlViewWalker().GetParentElement(el) : el;
        var which = u.CreateAndCondition(u.CreatePropertyCondition(IsSelected, true),
            u.CreateOrCondition(u.CreatePropertyCondition(ControlType, Controls.ListItem), u.CreatePropertyCondition(ControlType, Controls.TreeItem)));
        if (scope?.FindAll(Descendants, which) is not { } hits || hits.Length() is var all && all == 0) return (el.CurrentControlType(), [el.CurrentName() ?? ""]);
        return (hits.GetElement(0).CurrentControlType(), [.. Enumerable.Range(0, all).Select(i => hits.GetElement(i).CurrentName() ?? "")]);
    }

    /// <summary>Names of the element that will take the next key and of its ancestors, asked fresh (see Focused).</summary>
    public virtual IReadOnlyList<string> FocusPath() {
        Front();
        var walker = shared!.Uia!.ControlViewWalker();
        var names = new List<string>();
        for (var el = shared.Uia.GetFocusedElement(); el is not null && names.Count < MostNames; el = walker.GetParentElement(el)) names.Add(el.CurrentName() ?? "");
        return names;
    }

    /// <summary>The name of the button, link or menu item that Enter or Space would press now, and whether it is in a dialog; null
    /// when something else has the focus, or it cannot be read: the key goes on then, see InPassword. Asked fresh, see Focused.</summary>
    public virtual (string Name, bool Dialog)? Pressed() {
        Front();
        try {
            if (shared!.Uia!.GetFocusedElement() is not { } el
                || el.CurrentControlType() is not (Controls.Button or Controls.SplitButton or Controls.Hyperlink or Controls.MenuItem)) return null;
            return (el.CurrentName() ?? "", Foreground() != Hwnd);
        } catch (Exception e) when (Uia.Failed(e)) {
            return null;
        }
    }

    public virtual void Keys(string combo) {
        if (Input.SystemKey(combo)) throw new ToolError(Input.SystemRefused);
        string[] parts = Input.Canon(combo).Split('+');
        // "a+enter" would get past every rule about Enter.
        if (parts.Count(p => !Input.Modifiers.Contains(p)) > 1) throw new ToolError(Lang.Of("一次只能按一个键，可以加 ctrl、shift、alt；要按几个键就分开写", "Only one key can be pressed at a time, with ctrl, shift or alt if needed; to press several keys, write them separately"));
        Front();
        string key = parts[^1];
        if ((PyText.Len(key) == 1 || Input.Types.Contains(key)) && parts[..^1] is [] or ["shift"] && InPassword() is true) throw new ToolError(PasswordRefused);
        int[] vks = [.. parts.Select(part => Input.Vk.TryGetValue(part, out int vk) ? vk : part.Length == 1 && !Input.Control(part[0]) && Input.KeyFor(part[0]) is { } own ? own : throw new ToolError(Lang.Of($"不认识的按键：{part}", $"Unknown key: {part}")))];
        halt.Check();
        Send(Input.Keys(vks));
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] internal static partial bool SetForegroundWindow(nint h);
}
