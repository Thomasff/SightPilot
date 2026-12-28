using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;
using S = SightPilot.Agent.Host.Shots;
using V = SightPilot.Agent.Desktop.View;

namespace SightPilot.Agent.Host;

/// <summary>A picture as sent: where it is on screen, its size, and the window.</summary>
public readonly record struct Shot(Rect At, (int Width, int Height) Size, nint Window);

/// <summary>What draws marks: office.Overlay there, the interface in the product.</summary>
public interface IOverlay {
    void Show(Rect? rect, bool boxed, string text, IReadOnlyList<Rect>? many = null);
    /// <summary>"hold" or "rebase"</summary>
    void Send(string line);
}

/// <summary>A model asked about something apart from the task.</summary>
public delegate Task<Reply> Judge(IReadOnlyList<JsonObject> messages, string think, CancellationToken cancel = default);

/// <summary>The constants of office.py and until.py that tests change. Everything else there is a const.</summary>
public sealed class DeskPace {
    /// <summary>Whether points on pictures are judged before a click or drag.</summary>
    public bool Aim = true;
    public double AimWaitS = 0.05, DrawnS = 0.2, HoverS = 1.0, LateS = 0.6, MenuS = 0.3, SendReadS = 15, SendReviewS = 10, PeekS = 0.3, TouchReadS = 2;
    // until.py
    public double StillS = 0.5, AskStillS = 1.0, PollS = 0.25, IdleS = 0.5, RestlessS = 10, StallS = 30, TreeS = 1.0, AppearS = 1.0;
    public double AskGapS = 3.0, AskGapMaxS = 30.0, AskMovingS = 5.0;
    public double SmallS = 1.2, UnderS = 1.0, TrailS = 1.5, NoticeS = 1.0;
}

public sealed class DeskExOptions {
    public IOverlay? Overlay { get; init; }
    public Tools? Tools { get; init; }
    /// <summary>The memory folder.</summary>
    public string? Home { get; init; }
    public bool Vision { get; init; } = true;
    /// <summary>Further windows the task may switch to with use.</summary>
    public IReadOnlyList<Desk> Others { get; init; } = [];
    /// <summary>Stands for the product's popup. null refuses all.</summary>
    public Func<string, Answer>? Confirm { get; init; }
    public Judge? Judge { get; init; }
    public Func<string, string, IReadOnlyList<KeyValuePair<string, string>>>? Guides { get; init; }
    /// <summary>Where the memory and guides of apps are told; null: in the prompt, for the first one.</summary>
    public PastNotes? Notes { get; init; }
    /// <summary>What recognizes text; null starts the real one on first use. The tests always give one.</summary>
    public ITextReader? Reader { get; init; }
    /// <summary>What the prompt says of run and of the folders: run_doc and where_doc there.</summary>
    public string RunDoc { get; init; } = OfficeText.RunDoc;
    public string WhereDoc { get; init; } = OfficeText.WhereDoc;
    /// <summary>Text that never goes to the model.</summary>
    public IReadOnlyList<string> Personal { get; init; } = [];
    public DeskPace Pace { get; init; } = new();
}

/// <summary>pixels.Reader, for tests to stand in for.</summary>
public interface ITextReader {
    string? Broken { get; }
    void Warm();
    /// <summary>[{"text":..., "box":[l, t, r, b]}, ...]</summary>
    JsonArray Read(Picture picture);
    void Close();
}

/// <summary>What the rules say of an action, see DeskEx.Weigh(). Refusal: it must not be done. Else the user is to be asked,
/// with the rest as Put() takes it. Light: a setting has all of the kind done without asking.</summary>
public sealed record Weighed(string? Refusal, string What = "", string Step = "", bool Sure = true, Lasting? Lasting = null, bool Light = false);

/// <summary>What the user may agree to for the rest of the conversation. Key: in Granted.Steps. What: in words, to go with 再 or "again".</summary>
public sealed record Lasting(string Key, string What);

/// <summary>The window as the model last saw it, or was told of it. Shown: the pictures of it sent, by the part they show.</summary>
public sealed class Eyed(nint hwnd, (Picture Image, Rect At) frame, OrderedDictionary<Rect, int>? shown = null, Spot? pointer = null) {
    public nint Hwnd => hwnd;
    public (Picture Image, Rect At) Frame => frame;
    public OrderedDictionary<Rect, int> Shown { get; } = shown ?? [];
    /// <summary>Where the pointer was then.</summary>
    public Spot? Pointer => pointer;
}

/// <summary>Frames of the action in progress, while pixels stand in for the view.</summary>
public sealed class Watched {
    public required nint Hwnd { get; init; }
    /// <summary>Say afterwards where the picture changed.</summary>
    public required bool Tell { get; init; }
    public required GrayPicture Before { get; init; }
    public required GrayPicture Last { get; set; }
    public required (Picture Image, Rect At) Frame { get; set; }
    /// <summary>What moved between the last two frames, null if nothing did.</summary>
    public GrayPicture? Moving { get; set; }
    /// <summary>The window at the last frame.</summary>
    public nint? Now { get; set; }
    /// <summary>The picture whose coordinates are told, null for the newest that fits.</summary>
    public int? On { get; init; }
    /// <summary>Read the text there.</summary>
    public bool Read { get; init; } = true;
}

/// <summary>Where an action by picture goes, and what was found out about it: the dict c there.</summary>
public sealed class Aimed {
    /// <summary>The point, or both ends of a drag.</summary>
    public required IReadOnlyList<Spot> Pts { get; init; }
    public Node? Node { get; init; }
    /// <summary>The text read there.</summary>
    public IReadOnlyList<string> Said { get; init; } = [];
    public Weighed? Verdict { get; init; }
    /// <summary>The pixels at the points as the judge saw them, null if they are not to be compared.</summary>
    public IReadOnlyList<GrayPicture>? Core { get; set; }
    /// <summary>The same without the pointer there, as a button looks again once the user goes to agree. Null if the judge did not
    /// pass that.</summary>
    public IReadOnlyList<GrayPicture>? Bare { get; set; }
    /// <summary>With Bare, all across the window at that height: what a button belongs to often stands at the other end of its row.</summary>
    public GrayPicture? Row { get; set; }
    public string Note { get; set; } = "";
    public Rect? Frame { get; init; }
    /// <summary>The frame with the pointer there, if that changed the points.</summary>
    public (Picture Image, Rect At)? After { get; set; }
    /// <summary>What the task's model gets if this is rejected.</summary>
    public (Picture Image, Rect At, IReadOnlyList<Spot> Ends)? Shown { get; set; }
}

/// <summary>A picture made for a model: scaled and marked, its data URI, and what it shows of the screen.</summary>
public readonly record struct Marking(Picture Image, string Uri, Rect At);

/// <summary>Executor over one window: office.DeskEx without what only experiments use. Every desktop call goes through the one
/// desktop thread. Where Python has both x() and _x(), the latter is XNow() here: it runs on the desktop thread.
/// The state needs no lock: the loop waits for the desktop thread each time. Only Judged, Asks and Asking are also added to by
/// what goes on beside that.</summary>
public partial class DeskEx : TaskExecutor {
    const int ViewChars = 9000;
    /// <summary>In place of a window, for a picture read from a file.</summary>
    const nint FromFile = -1;
    /// <summary>What several steps in one reply may hold (see Session): input to the window as it is now.</summary>
    static readonly HashSet<string> Batched = ["click", "double", "select", "type", "key", "click_at", "scroll", "hover", "drag"];
    static readonly HashSet<string> VisionVerbs = ["look", "click_at"];
    /// <summary>Pointer actions without a click: at a named control, or at a point on a picture. drag only on pictures.</summary>
    static readonly HashSet<string> PointerVerbs = ["scroll", "hover", "drag"];
    // Windows read mostly through pictures: those whose view is nearly empty, and apps known to draw their own canvas.
    // Coming back to one after work elsewhere, the use result carries a fresh picture: a newest picture 2k tokens back
    // already misled the model, and one picture at the switch fixed it (C2f). The app list is a first guess.
    static readonly HashSet<string> PictureApps = ["photoshop", "illustrator", "acad", "blender", "mspaint"];

    /// <param name="pool">null in tests: On() runs what it is given at once then.</param>
    public DeskEx(DesktopThread? pool, Windows windows, Halt halt, Desk d, DeskExOptions options) {
        (Pool, Windows, Halt, D, Pace, Vision) = (pool, windows, halt, d, options.Pace, options.Vision);
        (Overlay, Tools, Confirm, Judge, Guides, Personal) = (options.Overlay, options.Tools, options.Confirm, options.Judge, options.Guides, options.Personal);
        notes = options.Notes;
        Desks = [d, .. options.Others];
        told = [d.Hwnd];
        if (!string.IsNullOrEmpty(options.Home)) {
            RuleFile = new(PyPath.NormPath(PyPath.Join(options.Home, RulePath)), WholeRules);
            OffFile = new(PyPath.NormPath(PyPath.Join(options.Home, OffPath)), v => v is JsonObject o && Texts(o["off"]));
        }
        Fresh();
        Home = Tools is null ? null : options.Home;
        Reader = !Vision ? null : options.Reader ?? Desktop.Reader.Local();
        Doc = OfficeText.ActionsDoc;
        if (Tools is not null) {
            string comma = Lang.Of("、", ", "), shut = string.Join(comma, Tools.ShownProtected);
            Doc += OfficeText.ToolsDoc.Replace("{run}", options.RunDoc).Replace("{where}", options.WhereDoc)
                .Replace("{protected}", shut == "" ? Lang.Of("无", "none") : shut).Replace("{home}", options.Home ?? "None");
            IndexDoc = OfficeText.IndexDoc.Replace("{index}", MemoryIndex(options.Home));
            RootsDoc = OfficeText.RootsDoc.Replace("{roots}", string.Join(comma, Tools.ShownRoots));
            if (Recall(d) is { Length: > 0 } memory && notes is null) toldDoc = "\n" + memory;
        }
        if (Desks.Count > 1) Doc += OfficeText.WindowsDoc;
        if (Vision) Doc += OfficeText.VisionDoc.Replace("{aim}", Pace.Aim ? OfficeText.AimDoc : "") + OfficeText.UntilDoc;
        firstRules = RuleList();
        if (Rules.Count > 0) RulesDoc = Lang.Of("\n用户定的规则：\n", "\nRules the user set:\n") + firstRules;
        if (RuleFile is { Bad: true }) RulesDoc += "\n" + RulesBad() + Lang.Of("。先把这件事告诉用户", ". Tell the user about this first");
    }

    Loop? loop;                                 // for Message()
    readonly HashSet<nint> told;                // windows the user was told about; the first is the one the task started in
    readonly Dictionary<nint, int> left = [];   // window -> Worked when the task last switched away from it

    protected DesktopThread? Pool { get; }
    public Windows Windows { get; }
    protected Halt Halt { get; }
    protected internal DeskPace Pace { get; }
    /// <summary>The window it acts in now.</summary>
    public Desk D { get; protected internal set; }
    protected internal List<Desk> Desks { get; }
    /// <summary>Text that never goes to the model.</summary>
    public IReadOnlyList<string> Personal { get; protected internal set; }
    /// <summary>The memory folder; null also without tools.</summary>
    public string? Home { get; protected internal set; }
    public override Tools? Tools { get; }
    public IOverlay? Overlay { get; protected internal set; }
    /// <summary>For aiming clicks, messages and waits; null clicks unjudged.</summary>
    protected internal Judge? Judge { get; set; }
    protected internal Func<string, Answer>? Confirm { get; set; }
    protected internal Func<string, string, IReadOnlyList<KeyValuePair<string, string>>>? Guides { get; set; }
    protected internal ITextReader? Reader { get; set; }

    protected internal bool Vision { get; }
    /// <summary>What the user was asked and the answer, for the record: {"what", "ok", "message"?}; ok is true, false or "also",
    /// see AsOk().</summary>
    protected internal List<JsonObject> Asks { get; } = [];
    /// <summary>What the user was told, for the record.</summary>
    protected internal List<string> Notices { get; } = [];
    /// <summary>The user's rules.</summary>
    protected internal List<JsonObject> Rules { get; set; } = [];
    /// <summary>Ids of the default rules switched off.</summary>
    protected internal HashSet<string> Off { get; set; } = [];
    /// <summary>The rules as last told to the model, which goes by these numbers.</summary>
    protected internal List<JsonObject> Listed { get; set; } = [];
    protected internal JsonFile? RuleFile { get; }
    protected internal JsonFile? OffFile { get; }
    /// <summary>Every picture sent gets a number; coordinates name the picture they were read off, so a newer picture never
    /// silently changes what they mean (the model kept using a zoom's coordinates after a new picture).</summary>
    protected internal Dictionary<int, Shot> Pics { get; } = [];
    /// <summary>Numbers of pictures folded out of the trunk.</summary>
    protected internal HashSet<int> Folded { get; } = [];
    /// <summary>What the judge said each time, for the record. Lock it to read or write while a wait or the user's question may
    /// be under way.</summary>
    protected internal List<JsonObject> Judged { get; } = [];
    /// <summary>Inside a list of steps, see Begin().</summary>
    protected internal bool Batch { get; set; }
    /// <summary>Windows there when the list began.</summary>
    protected internal HashSet<nint> Known { get; set; } = [];
    readonly Granted own = new();
    /// <summary>What the user need not be asked about again in this conversation.</summary>
    protected Granted Allowed => Tools?.Granted ?? own;
    /// <summary>Messages among that.</summary>
    protected internal HashSet<(string App, string To)> Agreed => Allowed.Messages;
    /// <summary>Judge calls under way; those of steps cut off are left to end, for their token count.</summary>
    protected internal HashSet<Task> Asking { get; } = [];
    /// <summary>Data URIs waiting to go to the model with the next action result.</summary>
    protected internal List<string> Images { get; set; } = [];
    /// <summary>"low", "mid" or "high" of the picture to take once the screen settles.</summary>
    protected internal string? WantShot {
        get;
        set => (field, wanted) = (value, null);
    }
    /// <summary>The check that wants it, if of the part some picture shows.</summary>
    JsonObject? wanted;
    /// <summary>What to say of the latest picture with the next result.</summary>
    string remark = "";
    /// <summary>How many pictures in a row were of the whole window and not "low". Below 0 once the model was told of it.</summary>
    int wide;
    /// <summary>The latest pictures sent. Only the tests look at them, and each takes some megabytes.</summary>
    protected internal List<(Rect At, Picture Image)> Shots { get; } = [];
    /// <summary>Actions done so far, other than switching and looking.</summary>
    protected internal int Worked { get; set; }
    /// <summary>What the last action typed, if it did.</summary>
    protected internal string Typed { get; set; } = "";
    /// <summary>What was typed into each window since its last line end: what Enter would run in a terminal, as far as is known. Gap:
    /// other keys or clicks came between, and only what was typed after them is here.</summary>
    readonly Dictionary<nint, (string Text, bool Gap)> lines = [];
    /// <summary>Whether the latest view was of a window read mostly through pictures (see Pictorial).</summary>
    protected internal bool Sparse { get; set; }
    /// <summary>The window as the model last saw it, or was told of it. Waits compare against it. null when it was acted on since
    /// without looking at its pixels.</summary>
    protected internal Eyed? Eyed { get; set; }
    internal Passing Passing { get; } = new();
    /// <summary>The box the last wait watched, see Drifted().</summary>
    protected internal Rect? Guard { get; set; }
    /// <summary>What that wait was told to leave out, in the window's own pixels.</summary>
    protected internal IReadOnlyList<Rect> Skipped { get; set; } = [];
    /// <summary>What woke the model last, and Worked then: the same again without anything done in between may be of no use to it.</summary>
    (nint Window, int Worked, List<Rect> Parts) woken = (0, 0, []);
    /// <summary>Frames of the action in progress, while pixels stand in for the view (see Motion).</summary>
    protected internal Watched? Watch { get; set; }
    /// <summary>The window during a takeover.</summary>
    protected internal (nint Hwnd, (Picture Image, Rect At) Frame)? Peeked { get; set; }
    /// <summary>What a click of the user's was on, not read yet, by the text it stands as.</summary>
    protected internal OrderedDictionary<string, (string Kind, Picture Image, int X, int Y)> TouchShots { get; private set; } = [];

    public override nint Hwnd => D.Hwnd;
    /// <summary>LiveEx adds to it.</summary>
    protected internal string Doc { get; set; }
    internal string IndexDoc { get; } = "";
    internal string RulesDoc { get; } = "";
    internal string RootsDoc { get; } = "";
    readonly PastNotes? notes;
    public override string Here => notes is null || Recalled.Count == 0 ? "" : InRecord(string.Join(Lang.Of("、", ", "), Recalled.Keys));
    readonly string toldDoc = "";   // what is told of the window it starts in, see Recall()
    /// <summary>What changes stands last, and what differs by window after all else: the prefix before it is cached from task to task.</summary>
    public override string ActionsDoc => Doc + IndexDoc + RulesDoc + RootsDoc + toldDoc;
    public override IReadOnlySet<string>? BatchVerbs => Batched;
    public override bool TypesAlong => true;
    /// <summary>DeskEx itself: the title.</summary>
    public override string Name(nint h) => TitleOf(h);
    public override string App(nint h) => Windows.ExeOf(h);
    /// <summary>The window views and pictures come from now; compaction keeps the latest of each.</summary>
    public override string Where() => TitleOf(D.Hwnd);
    public override void CloseReader() {
        Reader?.Close();
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);   // the pictures of the task, which is over: nothing else may need memory for hours
    }

    // ---------- threads ----------

    /// <summary>Runs act on the desktop thread. Notes the loop it was called on, for Message().</summary>
    protected internal Task<T> On<T>(Func<T> act) {
        loop = SynchronizationContext.Current as Loop ?? loop;
        return OnDesktop(act);
    }

    /// <summary>How On() does it: on the pool, or at once without one. A test that needs another thread overrides this.</summary>
    protected virtual Task<T> OnDesktop<T>(Func<T> act) {
        if (Pool is not null) return Pool.Run(act);
        try {
            return Task.FromResult(act());
        } catch (Exception e) {
            return Task.FromException<T>(e);
        }
    }

    Task Do(Action act) => On(() => {
        act();
        return true;
    });

    /// <summary>Runs a desktop action with the overlay's mark held: our own change to a marked region must not dismiss it.</summary>
    protected internal async Task<Acted> Held(Func<(bool Ok, string Note)> act) {
        Overlay?.Send("hold");
        try {
            var (ok, note) = await On(act);
            return new(ok, note);
        } catch (ToolError e) {
            return new(false, e.Message);
        } finally {
            Overlay?.Send("rebase");
        }
    }

    /// <summary>asyncio.create_task(ask()), kept in Asking until it is done.</summary>
    internal Task<T> Track<T>(Func<Task<T>> ask) {
        Task<T>? task = null;
        async Task<T> Go() {
            await Task.Yield();
            try {
                return await ask();
            } finally {
                lock (Asking) Asking.Remove(task!);
            }
        }
        lock (Asking) Asking.Add(task = Go());
        return task;
    }

    /// <summary>Lets judge calls of steps that were cut off end, so that their tokens are counted.</summary>
    public async Task Drain() {
        Task[] all;
        lock (Asking) all = [.. Asking];
        try {
            await Task.WhenAll(all);
        } catch (Exception) { }   // each ends as it may
    }

    internal void Record(JsonObject said) {
        lock (Judged) Judged.Add(said);
    }

    // ---------- the view ----------

    /// <summary>The title of a window, no longer than office.py takes it.</summary>
    protected internal virtual string TitleOf(nint h) => Windows.Title(h) is var title && title.Length > 199 ? title[..199] : title;

    public override Task<string> View() => On(ViewNow);

    protected internal virtual string ViewNow() {
        Nodes = D.Read();
        string text = V.Render(Nodes);
        if (Vision) {
            Sparse = PictureApps.Contains(Windows.ExeOf(D.Hwnd)) || PyText.Lines(text).Count < SparseLines;
            if (Sparse) Reader?.Warm();
        }
        if (Desks.Count > 1) text = Lang.Of("窗口：", "Windows: ") + Titles(x => x == D ? Lang.Of("（当前）", " (current)") : "") + "\n" + text;
        text = Hide(text);
        return PyText.Len(text) <= ViewChars ? text : PyText.Slice(text, 0, ViewChars) + Lang.Of("\n…（以下省略）", "\n... (the rest is left out)");
    }

    string Titles(Func<Desk, string>? tag = null) => string.Join(Lang.Of("；", "; "), Desks.Select(x => TitleOf(x.Hwnd) + tag?.Invoke(x)));

    /// <summary>Experiments send nothing personal: a view that holds any ends the trial.</summary>
    protected internal virtual string Hide(string text) =>
        Personal.Any(text.Contains) ? throw new InvalidOperationException("private text in view, refusing to send") : text;

    /// <summary>The smallest named node of the latest view that contains the screen point.</summary>
    protected internal Node? At(int x, int y) {
        Node? best = null;
        foreach (var n in Nodes)
            if (n.Name != "" && In(n.Rect, x, y) && (best is null || Area(n.Rect) < Area(best.Rect))) best = n;
        return best;
    }

    static bool In(Rect r, int x, int y) => r.Left <= x && x < r.Right && r.Top <= y && y < r.Bottom;
    static long Area(Rect r) => (long)(r.Right - r.Left) * (r.Bottom - r.Top);

    /// <summary>What the accessibility tree says now, read for ourselves only.</summary>
    protected internal virtual string TreeText() => V.Render(D.Read());

    /// <summary>Whether the view is still what the model last saw, tooltips aside.</summary>
    protected internal virtual bool SameView() {
        static string Told(List<Node> nodes) => V.Render([.. nodes.Where(n => n.Control != Controls.ToolTip && n.Parent?.Control != Controls.ToolTip)]);
        return Told(Nodes) == Told(D.Read());
    }

    static readonly string[] Tip = ["- 工具提示 \"", "- tool tip \"", "- tooltip \""];   // as Windows calls them

    /// <summary>Tooltips aside, as in SameView(): the user's mouse brings them up.</summary>
    public override bool Alike(string a, string b) {
        static string Told(string view) {
            var kept = new List<string>();
            int tip = -1;   // how far in the tooltip is whose lines are left out
            foreach (string line in view.Split('\n')) {
                int at = line.Length - line.TrimStart(' ').Length;
                if (tip >= 0 && at > tip) continue;
                tip = Tip.Any(t => line.AsSpan(at).StartsWith(t)) ? at : -1;
                if (tip < 0) kept.Add(line);
            }
            return string.Join('\n', kept);
        }
        return a == b || Told(a) == Told(b);
    }

    // ---------- several windows ----------

    /// <summary>Switches every later view, picture and click to the listed window whose title contains name.</summary>
    protected internal virtual (bool Ok, string Note) Use(string name) {
        string part = PyText.Lower(PyText.Strip(name));
        List<Desk> hits = [.. Desks.Where(x => PyText.Lower(TitleOf(x.Hwnd)).Contains(part))];
        if (hits.Count != 1) return (false, Lang.Of($"{(hits.Count > 0 ? "有几个" : "没有")}窗口的标题含“{name}”，可选：{Titles()}",
            $"{(hits.Count > 0 ? "Several windows have" : "No window has")} “{name}” in the title. To choose from: {Titles()}"));
        return (true, Switch(hits[0]));
    }

    /// <summary>Goes on with the window of d. What to tell the model.</summary>
    /// <param name="front">false: it is left to the next input to bring it there.</param>
    protected internal virtual string Switch(Desk d, bool front = true) {
        if (d != D) left[D.Hwnd] = Worked;
        D = d;
        if (front) D.Front();
        string memory = Recall(D);
        if (told.Add(D.Hwnd)) Notices.Add(Lang.Of($"开始操作“{TitleOf(D.Hwnd)}”", $"Now working in “{TitleOf(D.Hwnd)}”"));   // product: shown in the assistant's status area, once per app
        string note = Lang.Of($"已切换到“{TitleOf(D.Hwnd)}”", $"Switched to “{TitleOf(D.Hwnd)}”");
        if (Vision && left.GetValueOrDefault(D.Hwnd, Worked) < Worked && Pictorial()) {
            WantShot = "mid";   // taken once the screen settles, see Picture()
            note += Lang.Of($"。附图 {Pics.Count + 1}（窗口，mid），离开期间别处有改动，以这张为准",
                $". Attached: picture {Pics.Count + 1} (window, mid). Things were changed elsewhere while you were away, so go by this one");
        }
        return note + (memory != "" ? "\n" + memory : "");
    }

    /// <summary>Whether the current window is read mostly through pictures (see PictureApps).</summary>
    protected internal bool Pictorial() => PictureApps.Contains(Windows.ExeOf(D.Hwnd)) || PyText.Lines(V.Render(D.Read())).Count < SparseLines;

    // ---------- the user's own hands ----------

    /// <summary>The user let go after a takeover (see Session): our input may be sent again.</summary>
    public override void Resume() => Halt.Clear();

    Task? peeking;
    int touchesSeen;

    /// <summary>What the user touched, for the model: what was clicked by its name in the latest view, which may be just before
    /// the click. null for nothing worth telling. On the loop.</summary>
    public virtual string? Touch(string kind, Touch info) {
        if (kind == "key") return info.Key;
        if (info.At is not { } p) return kind;
        var n = At(p.X, p.Y);
        if (Sparse && Reader is not null && TouchShot(kind, p, n) is { } said) return said;
        return n is not null ? Hit(kind, n.Name) : Lang.Of($"{kind}窗口外", $"{kind} outside the window");
    }

    static string Hit(string kind, string what) => Lang.Of($"{kind}“{what}”", $"{kind} “{what}”");

    /// <summary>In a window whose view tells little: a stand-in for a click on something without a name of its own, with the
    /// picture from before it kept for Named() to read. null when the view does name it, or the click was elsewhere.</summary>
    string? TouchShot(string kind, Spot point, Node? n) {
        (nint Hwnd, (Picture Image, Rect At) Frame)? seen = Peeked ?? (Eyed is { } e ? (e.Hwnd, e.Frame) : null);
        if (peeking is null or { IsCompleted: true }) peeking = Peek();
        if (seen is not { } was || was.Hwnd != D.Hwnd) return null;
        var (img, at) = was.Frame;
        int x = point.X - at.Left, y = point.Y - at.Top;
        if (x < 0 || x >= img.Width || y < 0 || y >= img.Height) return null;
        if (n is not null && 4 * Area(n.Rect) < (long)img.Width * img.Height) return null;
        touchesSeen++;
        string said = Lang.Of($"{kind}（第 {touchesSeen} 处）", $"{kind} (place {touchesSeen})");
        var (part, px, py) = Around(img, x, y);
        TouchShots[said] = (kind, part, px, py);
        while (TouchShots.Count > TouchesRead) TouchShots.RemoveAt(0);
        return said;
    }

    /// <summary>Takes the window once it has answered the user's touch.</summary>
    async Task Peek() {
        await Task.Delay(TimeSpan.FromSeconds(Pace.PeekS));
        try {
            nint h = D.Hwnd;
            Peeked = (h, await On(() => Snap()));
        } catch (Exception e) when (e is ToolError || FileErrors.Any(e)) {   // it closed
            Peeked = null;
        }
    }

    /// <summary>The touches with what is read under those that TouchShot() stands in for.</summary>
    public override async Task<IReadOnlyList<string>> Named(IReadOnlyList<string> touches) {
        var shots = TouchShots;
        (TouchShots, Peeked) = ([], null);
        var known = new Dictionary<string, string>();
        if (shots.Count > 0)
            await Task.Run(() => {
                double end = Clock.Now + Pace.TouchReadS;
                foreach (string said in touches)
                    if (shots.TryGetValue(said, out var shot) && Clock.Now < end && WordsNear(shot.Image, shot.X, shot.Y) is { Count: > 0 } words)
                        known[said] = Hit(shot.Kind, PyText.Slice(string.Join(' ', words), 0, TextChars));
            });
        return [.. touches.Select(t => known.GetValueOrDefault(t) ?? Unread().Replace(t, Lang.Of("（没认出是什么）", " (could not make out what)")))];
    }

    [GeneratedRegex(@"(?:（第 \d+ 处）| \(place \d+\))$")]
    private static partial Regex Unread();

    // ---------- marks ----------

    /// <summary>What a mark is about as rectangles on screen, and how it was found: "boxes:n", "box" or "text"; none when it is not
    /// found. With vision, box / boxes on picture img (the newest if not given) take the place of a name.</summary>
    protected internal virtual (List<Rect> Rects, string Placed) PlaceNow(JsonObject m) {
        List<JsonNode?>? boxes = m["boxes"] is JsonArray many ? [.. many] : Truthy(m["box"]) ? [m["box"]] : null;
        (Rect At, (int Width, int Height) Size)? shown = null;
        try {
            shown = Pic(IsInt(m["img"]) ? Int(m["img"]) : Pics.Count);
        } catch (ToolError) { }
        if (Vision && boxes is { Count: > 0 } && shown is var (at, size)) {
            // only drawn: a box a little past the edge should not drop it
            Rect? Clamped(JsonNode? o) {
                if (o is not JsonArray { Count: 4 } b || !b.All(IsInt)) return null;
                int Side(int i) => (int)Math.Clamp(Int(b[i]), 0, i % 2 == 0 ? size.Width : size.Height);
                var r = new Rect(Side(0), Side(1), Side(2), Side(3));
                return r.Left < r.Right && r.Top < r.Bottom ? r : null;
            }
            List<Rect?> within = [.. boxes.Select(Clamped)];
            if (!within.Contains(null)) {
                List<Rect> rects = [.. within.Take(9).Select(b => S.ToScreen(at, size, b!.Value))];
                return (rects, $"boxes:{rects.Count}");
            }
        }
        var n = Str(m["target"]) is { Length: > 0 } target ? V.Find(Nodes, target, InOf(m)).Node : null;
        return n is not null && n.Rect.Right > n.Rect.Left && n.Rect.Bottom > n.Rect.Top ? ([n.Rect], "box") : ([], "text");
    }

    /// <summary>The "in" of a mark, which nobody checked: what is no text names nothing.</summary>
    static string? InOf(JsonObject m) => m["in"] is { } o ? Str(o) ?? "\0" : null;

    /// <summary>Boxes what it is about with the text under it, several of them with numbers; text only near the window centre if
    /// it is not found.</summary>
    protected internal virtual string? MarkNow(JsonObject m) {
        var (rects, placed) = PlaceNow(m);
        Rect rect;
        if (rects.Count > 0) {
            rect = new(rects.Min(r => r.Left), rects.Min(r => r.Top), rects.Max(r => r.Right), rects.Max(r => r.Bottom));
        } else {
            var (l, t, r, b) = D.WindowRect();
            int x = (l + r >> 1) - 200, y = (int)Math.Floor((t + b) / 3.0);
            rect = new(x, y, x, y);
        }
        D.Front();   // the overlay ties the mark to the foreground window
        Overlay!.Show(rect, rects.Count > 0, Truthy(m["text"]) ? Left.Str(m["text"]) : "", rects.Count > 1 ? rects : null);
        return placed;
    }

    /// <summary>Why nothing was circled although the mark names something, else null.</summary>
    public override async Task<string?> Mark(JsonObject m) {
        string? placed = Overlay is not null ? await On(() => MarkNow(m)) : null;
        var kept = (JsonObject)m.DeepClone();
        kept["placed"] = placed;
        Marks.Add(kept);
        return placed == "text" && Str(m["target"]) is { } target && PyText.Strip(target) != "" ? Unplaced(m, target) : null;
    }

    string? Unplaced(JsonObject m, string target) {
        string name = V.OneLine(PyText.Strip(target));
        if (V.Find(Nodes, target, InOf(m)).Node is not null) return null;   // there, but out of sight or the user is at it
        List<string> names = [.. Nodes.Where(n => V.Shown(n) && n.Name != "").Select(n => n.Name)];
        if (names.Count(x => x == name) is > 0 and var same)
            return Lang.Of($"“{name}”没有圈出来：界面上同名的有 {same} 个，" + (Truthy(m["in"]) ? "in 没写对" : "用 in 指明在哪个区域里"),
                $"“{name}” was not circled: the view has {Lang.Count(same, "item")} with this name; " + (Truthy(m["in"]) ? "in is not right" : "say with in which area it is in"));
        List<string> near = [.. names.Where(x => x.Contains(name) || PyText.Len(x) > 1 && name.Contains(x)).Distinct().Take(6)];
        return Lang.Of($"“{name}”没有圈出来：界面上没有这个名称" + (near.Count > 0 ? $"，相近的有：“{string.Join("”、“", near)}”" : ""),
            $"“{name}” was not circled: this name is not in the view" + (near.Count > 0 ? $". Similar ones: “{string.Join("”, “", near)}”" : ""));
    }
}
