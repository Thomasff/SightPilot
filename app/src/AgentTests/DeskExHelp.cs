using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

// Stand-ins for the tests of DeskEx: nothing here touches the desktop. FakeDesk, FakeReader and FakeOverlay of test_vision.py.

readonly record struct Ink(byte R, byte G, byte B) {
    public static readonly Ink White = new(255, 255, 255), Black = new(0, 0, 0), Red = new(255, 0, 0), Green = new(0, 255, 0), Blue = new(0, 0, 255), Gray = new(128, 128, 128);

    /// <summary>The color of a pixel.</summary>
    public static Ink Of(Picture img, int x, int y) {
        int i = (y * img.Width + x) * 4;
        return new(img.Data[i + 2], img.Data[i + 1], img.Data[i]);
    }

    /// <summary>img.paste(color, box)</summary>
    public void Fill(Picture img, Rect box) {
        var (l, t, r, b) = (Math.Max(0, box.Left), Math.Max(0, box.Top), Math.Min(img.Width, box.Right), Math.Min(img.Height, box.Bottom));
        if (l < r && t < b) Shots.Paste(img, Shots.Plain(r - l, b - t, R, G, B), l, t);
    }
}

/// <summary>What Windows would tell. Every window is there and has no title, unless a test says so.</summary>
class StageWindows(Halt halt) : Windows(halt) {
    public Func<nint, string> Titles = _ => "", Exes = _ => "";
    public bool Folder;
    public bool Gone, Small, Held;
    public Spot Mouse;
    public nint Above = 1;   // the window there
    public Rect Screens = new(0, 0, 9000, 9000);

    public override string Title(nint h) => Titles(h);
    public override string ExeOf(nint h) => Exes(h);
    public override bool IsFolder(nint h) => Folder;
    public override List<nint> All() => [1];
    public override int PidOf(nint h) => 1;
    public override nint Foreground() => 1;
    public override nint RootOf(nint h) => h;
    public override bool Exists(nint h) => !Gone;
    public override bool Minimised(nint h) => Small;
    public override bool Holding() => Held;
    public override Spot Pointer() => Mouse;
    public override nint At(Spot? point = null) => Above;
    public override bool TakesOver(nint h) => true;
    public nint Shadow;
    public override bool ClickThrough(nint h) => h == Shadow && h != 0;
    public override bool Flyout(nint h) => false;
    public override Rect DesktopRect() => Screens;
}

/// <summary>A window of 2000x1000 at (100, 50), white with a red square at (1000, 500) in it. What is done to it goes into lists.</summary>
class StageDesk(Halt halt, nint h = 1) : Desk(null, halt, h) {
    public static readonly Rect Frame = new(100, 50, 2100, 1050);

    public Picture Page = Square();
    public Spot At = new(100, 50);
    /// <summary>Painted over the page, one after another.</summary>
    public List<(Ink Color, Rect Box)> Paint = [];
    /// <summary>Clicks and other uses of the mouse, in words.</summary>
    public List<string> Clicks = [];
    public List<string> Typed = [];
    public List<Node> Clicked = [];
    public Spot Last;
    public IReadOnlyList<string> Path = ["编辑器"];
    public (int, IReadOnlyList<string>) Focus = (0, []);
    public (string, bool)? Button;
    public bool? Password = false;
    public int Title;
    public List<nint> Open = [h];
    /// <summary>What a popup shows, and where; null: the same as the window.</summary>
    public Func<nint, (Picture, Rect)>? Popup;
    public Func<List<Node>> Shows = () => [];
    /// <summary>For each frame.</summary>
    public Action<Picture>? Framed;
    /// <summary>Before a click or drag, as while our windows step aside; and after a click.</summary>
    public Action? Aways, After;
    public Action<Spot>? Hovered;

    static Picture Square() {
        var img = Shots.Plain(2000, 1000, 255, 255, 255);
        Ink.Red.Fill(img, new(1000, 500, 1100, 600));
        return img;
    }

    public override (Picture Image, Rect At) Capture(nint popup = 0) {
        if (popup != 0 && Popup is not null) return Popup(popup);
        var img = new Picture(Page.Width, Page.Height, [.. Page.Data]);
        foreach (var (color, box) in Paint) color.Fill(img, box);
        Framed?.Invoke(img);
        return (img, FrameRect());
    }
    public override Rect FrameRect() => new(At.X, At.Y, At.X + Page.Width, At.Y + Page.Height);
    internal override Rect FrameRect(nint h) => Popup?.Invoke(h).Item2 ?? FrameRect();
    public override Rect WindowRect() => FrameRect();
    public override int TitleHeight() => Title;
    public override List<Node> Read() => Shows();
    public override List<nint> Tops() => Open;
    public override bool Ahead(nint h) => true;
    public override void Front() { }
    public override bool? InPassword() => Password;
    public override IReadOnlyList<string> FocusPath() => Path;
    public override (int Control, IReadOnlyList<string> Names) Focused() => Focus;
    public override (string Name, bool Dialog)? Pressed() => Button;

    void Did(string what, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null) =>
        Clicks.Add(string.Join(' ', [what, .. twice ? ["twice"] : (string[])[], .. right ? ["right"] : (string[])[], .. mods ?? []]));

    public override void ClickAt(int x, int y, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null, Action? last = null) {
        Aways?.Invoke();
        last?.Invoke();
        Last = new(x, y);
        Did($"at {x} {y}", twice, right, mods);
        After?.Invoke();
    }
    public override void Wheel(int x, int y, int notches, bool sideways = false, IReadOnlyList<string>? mods = null) =>
        Did($"wheel {x} {y} {notches}" + (sideways ? " sideways" : ""), mods: mods);
    public override void Hover(int x, int y) {
        Hovered?.Invoke(new(x, y));
        Did($"hover {x} {y}");
    }
    public override void Drag(int x0, int y0, int x1, int y1, IReadOnlyList<string>? mods = null, Action? last = null) {
        Aways?.Invoke();
        last?.Invoke();
        Did($"drag {x0} {y0} {x1} {y1}", mods: mods);
    }
    public override string Click(Node n, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null) {
        Clicked.Add(n);
        Did("on " + n.Name, twice, right, mods);
        return "mouse";
    }
    /// <summary>What the last text ended its lines with.</summary>
    public string Line = "";
    public override void Type(string text, string line = "enter", int from = 0, double gap = 0) {
        Halt.Check();
        Line = line;
        Typed.Add(text[from..]);
        Pressing?.Invoke();
    }
    /// <summary>After a key or a text.</summary>
    public Action? Pressing;
    public override void Keys(string combo) {
        Typed.Add(combo);
        Pressing?.Invoke();
    }

    /// <summary>What was done but moving the pointer.</summary>
    public List<string> Done => [.. Clicks.Where(c => !c.StartsWith("hover ", StringComparison.Ordinal))];
}

/// <summary>Recognizes the lines it was given, in the pixels of the picture read.</summary>
class StageReader(params (string Text, Rect Box)[] lines) : ITextReader {
    public (string Text, Rect Box)[] Lines = lines;
    public List<(int Width, int Height)> Sizes = [];

    public string? Broken { get; set; }
    public void Warm() { }
    public JsonArray Read(Picture picture) {
        lock (Sizes) Sizes.Add((picture.Width, picture.Height));
        return [.. Lines.Select(x => new JsonObject { ["text"] = x.Text, ["box"] = new JsonArray(x.Box.Left, x.Box.Top, x.Box.Right, x.Box.Bottom), ["score"] = 0.98 })];
    }
    public void Close() { }
}

class StageOverlay : IOverlay {
    public List<(Rect? At, bool Boxed, string Text, IReadOnlyList<Rect>? Many)> Shown = [];
    public void Show(Rect? rect, bool boxed, string text, IReadOnlyList<Rect>? many = null) => Shown.Add((rect, boxed, text, many));
    public void Send(string line) { }
}

/// <summary>Everything runs at once on the thread of the test, unless there is a pool. Some of what it does can be watched or
/// replaced.</summary>
class StageEx(StageWindows windows, Halt halt, StageDesk d, DeskExOptions options, DesktopThread? pool = null) : DeskEx(pool, windows, halt, d, options) {
    public Action<Picture, string, Spot[]>? OnScaled;
    public Action? OnSnap;
    public Func<Acted>? InPlaceOfUi;
    public Func<bool>? Popups;
    public string? Shows, Tree;
    /// <summary>Whether messages are reviewed, and why the user was asked about them all the same.</summary>
    public bool Reviews;
    public List<string> Whys = [];

    protected override bool ReviewsMessages => Reviews;
    protected internal override string? Ask(string what, JsonObject? message = null, (string Text, bool Gap)? command = null, Lasting? lasting = null, bool light = false, string why = "") {
        Whys.Add(why);
        return base.Ask(what, message, command, lasting, light, why);
    }

    /// <summary>The window it is in, and what reads text in it.</summary>
    public StageDesk Desk => (StageDesk)D;
    public StageReader Text => (StageReader)Reader!;
    public StageOverlay Drawer => (StageOverlay)Overlay!;

    protected internal override (Picture Image, string Uri) Scaled(Picture img, string detail, Spot? point = null, Spot? to = null) {
        OnScaled?.Invoke(img, detail, [.. new[] { point, to }.OfType<Spot>()]);
        return base.Scaled(img, detail, point, to);
    }
    protected internal override (Picture Image, Rect At) Snap(bool wide = false) {
        OnSnap?.Invoke();
        return base.Snap(wide);
    }
    protected internal override Task<Acted> Ui(JsonObject a, IReadOnlyList<string> words) => InPlaceOfUi is null ? base.Ui(a, words) : Task.FromResult(InPlaceOfUi());
    protected internal override bool InPopup(Node? n) => Popups?.Invoke() ?? base.InPopup(n);
    protected internal override string TreeText() => Tree ?? base.TreeText();
    public override Task<string> View() => Shows is null ? base.View() : Task.FromResult(Shows);

    // What the tests do in one line.
    public Acted Do(string json, params string[] words) => Do(Stage.A(json), words);
    public Acted Do(JsonObject a, params string[] words) => Stage.Run(() => Act(a, words));
    public Acted Sees(string json, params string[] words) => Stage.Run(() => See(Stage.A(json), words));
    public IReadOnlyList<string>? Pictured() => Stage.Run(Picture);
}

static partial class Stage {
    public static JsonObject A(string json) => PyJson.Parse(json)!.AsObject();

    /// <summary>An action like another, but for this.</summary>
    public static JsonObject With(this JsonObject a, string key, JsonNode? value) {
        var made = (JsonObject)a.DeepClone();
        made[key] = value;
        return made;
    }

    /// <summary>asyncio.run()</summary>
    public static T Run<T>(Func<Task<T>> todo) {
        T got = default!;
        Loop.Run(async () => got = await todo());
        return got;
    }

    public static Node Node(string name, Rect at, string type = "按钮", int control = 0) => new() {
        Element = null!, Parent = null, Depth = 0, Name = name, Type = type, Control = control, Rect = at, HasText = false,
    };

    /// <summary>No waiting for an app to answer.</summary>
    public static DeskPace Pace() => new() { AimWaitS = 0, HoverS = 0, DrawnS = 0 };

    /// <summary>What the prompt says of skip, which came after the port.</summary>
    public const string SkipDoc = """还可以加 "img":2,"skip":[[x1,y1,x2,y2],...]，写一块或几块不用看的，也能和 box 一起写，坐标都按 img 那张图；被无关的变化反复叫醒，或结果里写“仍在变化”的地方和要等的事无关时才加，框得比它稍大，只对这一次等待有效。""";

    /// <summary>Of pictures, reworded since: now and then.</summary>
    static readonly (string Now, string Then)[] Reworded = [
        ("""只重截图 2 里的这块区域，看小目标、小字。只写 "img" 不写 "box"，就是把那张图显示的地方再截一次""", "把图 2 里这块区域按原分辨率重截，看小目标、小字"),
        ("""look 和下面的 check 都用 "detail" 选清晰度，越清楚越占用量，不写就是 "mid"：""", """look 可加 "detail" 选清晰度，越清楚越占用量："""),
        ("\"mid\" 认一般的按钮和文字", "\"mid\"（默认）认一般的按钮和文字"),
        ("没变化、变化很小或位置不对时，自己 look；事先就知道要看清效果的，用 check。", "没变化、变化很小、位置不对，或要看清效果时，自己 look。"),
        ("""除 password 外都可以加 "img":2""", """前三种可以加 "img":2"""),
        ("""。只写 "img" 不写 "box"，就盯那张图显示的地方；都不写就盯整个窗口。""", "，不写就盯整个窗口。"),
    ];

    /// <summary>What the prompt says of the actions as it was when ported: skip, waiting for what loads, waits in a list, typing along and newline
    /// came after that.</summary>
    public static string Ported(string doc) => TypeDoc().Replace(LoadDoc().Replace(CheckDoc().Replace(Reworded.Aggregate(doc, (d, x) => d.Replace(x.Now, x.Then)), OldCheck).Replace("任务之后整理时你提议", "任务结束复盘时你提议").Replace("任务之后会另外整理，到时再提。", "任务结束后会让你复盘，到时再提。").Replace(SkipDoc, "").Replace("- change 和 password 要单独用，", "- 要单独用，").Replace("- 单独用的，等到以后", "- 等到以后"), ""), _ => """{"do":"type","text":"..."} 在当前焦点处输入文字；选中单元格后输入会替换原内容，"\n" 表示回车""");

    /// <summary>The same with what changes back in its old places, among what does not.</summary>
    public static string Ported(DeskEx e) {
        string roots = e.RootsDoc == "" ? "" : e.RootsDoc[OfficeText.RootsDoc.IndexOf("{roots}", StringComparison.Ordinal)..];
        string changing = e.IndexDoc + e.RulesDoc + e.RootsDoc, doc = e.ActionsDoc;
        int at = changing == "" ? doc.Length : doc.IndexOf(changing, StringComparison.Ordinal);
        string rest = doc[(at + changing.Length)..];
        doc = doc[..at];
        if (e.RulesDoc != "") doc = doc.Insert(doc.IndexOf(LiveText.LiveDoc, StringComparison.Ordinal) is var live and >= 0 ? live : doc.Length, e.RulesDoc);
        doc = doc.Replace(LiveText.WhereDoc, $"在这些目录里直接用：{roots}" + LiveText.WhereDoc[LiveText.WhereDoc.IndexOf('。')..])
            .Replace(OfficeText.WhereDoc, "只能用于这些目录：" + roots).Replace("（须是可以直接用的目录）", "（须是上面能写的目录）");
        const string end = "不确定就问用户，不要乱做。";
        if (e.IndexDoc != "") doc = doc.Insert(doc.IndexOf(end, StringComparison.Ordinal) + end.Length, e.IndexDoc[1..]);
        return Ported(doc + rest);
    }

    const string OldCheck = """任何动作都可加 "check"：动作做完后附一张当前窗口的截图，按你 say 里说的核对。true 用 mid，也可直接写 "low" 或 "high"。效果在图上太小看不清时，再自己 look 放大。上次看图之后什么都没变，就不用再截；放大过还看不准""";
    [GeneratedRegex("""操作后要看效果.*?放大过还看不准""", RegexOptions.Singleline)] private static partial Regex CheckDoc();
    [GeneratedRegex(@"- (打开网页、跳转页面|写 text、gone、ask 的)[^\n]*\n")] private static partial Regex LoadDoc();
    [GeneratedRegex("""\{"do":"type","text":"\.\.\."\}[^\r\n]*""")] private static partial Regex TypeDoc();

    public static void Has(string part, string text) => Assert.IsTrue(text.Contains(part, StringComparison.Ordinal), $"no “{part}” in: {text}");
    public static void Lacks(string part, string text) => Assert.IsFalse(text.Contains(part, StringComparison.Ordinal), $"“{part}” in: {text}");
    public static void Starts(string part, string text) => Assert.IsTrue(text.StartsWith(part, StringComparison.Ordinal), $"“{part}” is not how it starts: {text}");
    public static void Same<T>(IEnumerable<T> wanted, IEnumerable<T> got) =>
        Assert.IsTrue(wanted.SequenceEqual(got), $"wanted [{string.Join(" | ", wanted)}]\ngot    [{string.Join(" | ", got)}]");
    public static void SameJson(string wanted, IEnumerable<JsonNode?> got) {
        var all = new JsonArray([.. got.Select(x => x?.DeepClone())]);
        Assert.IsTrue(DeskEx.Same(PyJson.Parse(wanted), all), $"wanted {wanted}\ngot    {PyJson.Write(all)}");
    }
    public static string Str(this JsonObject o, string key) => o[key]!.GetValue<string>();
    public static string What(this DeskEx e) => e.Asks[^1].Str("what");
}
