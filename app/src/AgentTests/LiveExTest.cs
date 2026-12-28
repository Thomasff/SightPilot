using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Stands for windows.py: handle -> (title, exe), front to back.</summary>
class LiveWindows(Halt halt) : Windows(halt) {
    public OrderedDictionary<nint, (string Title, string Exe)> Open = [];
    public HashSet<nint> Locked = [];   // run as administrator
    public Func<nint>? Front;
    /// <summary>The window at a point; InFront is the one asked for without a point.</summary>
    public Dictionary<Spot, nint> Under = [];
    public nint? InFront;
    /// <summary>A menu in front, of a program and with a process id of its own; 0: none.</summary>
    public nint Popup;
    public string PopupExe = "qqmusic";
    public Func<nint, int> PidAt = _ => 0;
    public Func<List<Rect>> Fields = () => [];
    public Func<Rect, Picture>? Shoot;
    public Action<string>? Page;
    public Func<string, nint>? Shown;
    public nint Focus;
    public bool Menu, Near;
    public Func<nint, Desk>? Make;
    public double Input;

    nint First => Open.Count > 0 ? Open.GetAt(0).Key : 0;

    public override string Title(nint h) => Open.TryGetValue(h, out var w) ? w.Title : "";
    public override string ExeOf(nint h) => Open.TryGetValue(h, out var w) ? w.Exe : h != 0 && h == Popup ? PopupExe : "";
    public override int PidOf(nint h) => PidAt(h);
    public override nint Foreground() => Focus;
    public override bool Flyout(nint h) => Menu;
    public override bool ClickThrough(nint h) => false;
    public override Rect DesktopRect() => new(0, 0, 1600, 800);
    /// <summary>The desktop, unless 0.</summary>
    public nint Behind;
    public override nint DesktopWindow() => Behind;
    public string Product = "";
    public override string ProductOf(nint h) => Product;
    public override bool Alive(nint h) => Open.ContainsKey(h) || h != 0 && (h == Popup || h == Behind);
    public override nint NewMenu(IReadOnlySet<nint> before, IReadOnlySet<int> mine) => before.Contains(Popup) ? 0 : Popup;
    public override Desk MenuWindow(Connection shared, nint h) => Window(shared, h);
    public override bool Exists(nint h) => Open.ContainsKey(h);
    public override bool Minimised(nint h) => false;
    public override bool Elevated(nint h) => Locked.Contains(h);
    public override List<nint> All() => [.. Popup != 0 ? (nint[])[Popup] : [], .. Open.Keys];
    public override List<nint> MainWindows(IReadOnlySet<int> mine) => [.. Open.Keys];
    public override nint FrontWindow(IReadOnlySet<int> mine) => Front is null ? First : Front();
    public override nint MainOf(nint h) => h;
    public override nint At(Spot? point = null) => point is { } p ? Under.GetValueOrDefault(p) : InFront ?? First;
    public override bool OursNear(IReadOnlyList<Spot> points, IReadOnlySet<int> mine) => Near;
    public override double LastInput() => Input;
    public override Rect ScreenOf(nint h) => new(0, 0, 1600, 800);
    public override Picture Screenshot(Rect at) => Shoot!(at);
    public override List<Rect> PasswordFields(Connection shared, Rect at, IReadOnlySet<int> mine) => Fields();
    public override string DefaultBrowser() => "chrome";
    public override void Browse(string url) => Page!(url);
    public override nint Opened(IReadOnlySet<nint> before, nint was, IReadOnlySet<int> mine, Func<bool>? stop = null, string page = "") =>
        Shown is null ? Open.Keys.FirstOrDefault(h => !before.Contains(h)) : Shown(page);
    public override Desk Window(Connection shared, nint h) => Make is null ? new LiveDesk(Halt, h) : Make(h);
}

/// <summary>A window in which nothing happens.</summary>
class LiveDesk(Halt halt, nint h) : Desk(null, halt, h) {
    public Func<List<Node>> Shows = () => [];
    public List<string> Clicked = [];
    public List<Spot> ClickedAt = [];
    public IReadOnlyList<string> Path = [];
    public (string, bool)? Button;
    public bool Closed;

    public override void Front() { }
    public override void Type(string text, string line = "enter", int from = 0, double gap = 0) { }
    public override List<Node> Read() => Shows();
    public override Rect FrameRect() => new(0, 0, 10, 10);
    internal override Rect FrameRect(nint h) => new(0, 0, 10, 10);
    public override Rect WindowRect() => new(0, 0, 10, 10);
    public override List<nint> Tops() => [Hwnd];
    public override (Picture Image, Rect At) Capture(nint popup = 0) => (Shots.Plain(10, 10, 9, 9, 9), FrameRect());
    public override bool Ahead(nint h) => h == Hwnd;
    public override void Keys(string combo) {
        if (Input.SystemKey(combo)) throw new ToolError(Input.SystemRefused);
    }
    public override IReadOnlyList<string> FocusPath() => Path;
    public override (int Control, IReadOnlyList<string> Names) Focused() => (0, []);
    public override (string Name, bool Dialog)? Pressed() => Button;
    public override void ClickAt(int x, int y, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null, Action? last = null) =>
        ClickedAt.Add(new(x, y));
    public override string Click(Node n, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null) {
        if (Closed) throw new ToolError("菜单已经关了，未执行");
        Clicked.Add(n.Name);
        return "mouse";
    }
}

class LiveReader : ITextReader {
    public string? Broken => null;
    public void Warm() { }
    public JsonArray Read(Picture picture) => [];
    public void Close() { }
}

class LiveUi : IUi {
    public Answer Answer = Answer.Yes;
    public List<Card> Asked = [];
    public List<string> Told = [];
    public List<(Rect? At, string Text)> Marks = [];
    public List<bool> Held = [];
    public int Cleared;
    public List<(string Tab, string? Section)> Opened = [];

    public Answer Allow(string kind, string title, string about, string? detail = null, string? also = null, string? yes = null) {
        Asked.Add(new(kind, title, about, detail, also, yes));
        return Answer;
    }
    public Answer Allow(Card card) {
        Asked.Add(card);
        return Answer;
    }
    public bool ReviewsMessages { get; set; }
    public Answer AllowCommand(string command, string cwd, string why = "") => throw new NotSupportedException();
    public void Checking(bool on) => throw new NotSupportedException();
    public void Notice(string text) => Told.Add(text);
    public void Mark(Rect? rect, string text, IReadOnlyList<Rect>? many = null) => Marks.Add((rect, text));
    public void Unmark() => Cleared++;
    public void OpenPage(string tab, string? section) => Opened.Add((tab, section));
    public void HoldMarks(bool on) => Held.Add(on);
    public Task<bool> Way(IReadOnlyList<Spot> points) => throw new NotSupportedException();
    public void Back(Task<bool> way, bool stay = false) => throw new NotSupportedException();
    public Func<Task<bool>> Hide = () => Task.FromResult(true);
    public int Hidden, Shown;
    public Task<bool> Unseen() {
        Hidden++;
        return Hide();
    }
    public void Seen(Task<bool> way) => Shown++;
    public Shell Shell(Tools tools) => throw new NotSupportedException();
    public virtual Tools Tools() => throw new NotSupportedException();
    public Crew? Crew() => null;
    public string Skills() => "";
    public virtual IReadOnlyList<KeyValuePair<string, string>> Guides(string app, string title) => [];
}

/// <summary>What the start menu has, by what is asked for.</summary>
class LiveApps(Windows windows) : Apps(windows) {
    public Dictionary<string, List<(string, string)>> Has = [];
    public Dictionary<string, List<string>> Close = [];
    public Action<string> Starts = _ => throw new NotSupportedException();
    public override void Warm() { }
    public override List<(string Name, string Id)> Find(string name) => Has.GetValueOrDefault(name, []);
    public override List<string> Near(string name) => Close.GetValueOrDefault(name, []);
    public override void Start(string id) => Starts(id);
}

[TestClass] public class LiveExTest {
    /// <summary>With pictures that can be made to fail, as when the window closes.</summary>
    sealed class Live(Windows w, Halt halt, nint h, IUi ui, LiveExOptions options) : LiveEx(null, w, halt, null, h, ui, options) {
        public bool Gone;
        protected internal override (Picture Image, Rect At) Snap(bool wide = false) => Gone ? throw new ToolError("截图失败") : base.Snap(wide);
    }

    readonly Halt halt = new();
    readonly LiveWindows w;
    readonly LiveUi ui = new();

    public LiveExTest() => w = new(halt) { Open = { [1] = ("预算.xlsx - Excel", "excel"), [2] = ("a - 记事本", "notepad"), [3] = ("b - 记事本", "notepad") } };

    Live Ex(nint h = 1, Apps? apps = null, params int[] mine) =>
        new(w, halt, h, ui, new() { Apps = apps ?? new LiveApps(w), Mine = mine.ToHashSet(), Reader = new LiveReader() });

    static T Run<T>(Func<Task<T>> todo) {
        T got = default!;
        Loop.Run(async () => got = await todo());
        return got;
    }

    static Acted Act(LiveEx e, JsonObject a) => Run(() => e.Act(a, []));

    static JsonObject Do(string what, params (string Key, JsonNode? Value)[] more) {
        var a = new JsonObject { ["do"] = what };
        foreach (var (key, value) in more) a[key] = value;
        return a;
    }
    static JsonObject Click(string target) => Do("click", ("target", target));
    static JsonObject Key(string keys) => Do("key", ("keys", keys));

    static Node Node(string name, string type = "", Rect? at = null) => new() {
        Element = null!, Parent = null, Depth = 0, Name = name, Type = type, Control = 0, Rect = at ?? new(0, 0, 9, 9), HasText = false, Value = "",
    };

    static LiveDesk Desk(LiveEx e) => (LiveDesk)e.D;
    static void Has(string part, string text) => Assert.IsTrue(text.Contains(part, StringComparison.Ordinal), text);
    static void Lacks(string part, string text) => Assert.IsFalse(text.Contains(part, StringComparison.Ordinal), text);

    [TestMethod] public void ViewNamesTheWindowAndHidesPersonalLines() {
        var e = Ex();
        Assert.IsTrue(e.ViewNow().StartsWith("窗口：“预算.xlsx - Excel”（excel）", StringComparison.Ordinal));
        e.Personal = ["secret"];
        Assert.AreEqual("a\n" + LiveText.Hidden + "\nb", e.Hide("a\nmy secret\nb"));
        w.Open[1] = ("secret", "excel");
        Lacks("secret", e.ViewNow());
    }

    [TestMethod] public void Use() {
        var e = Ex();
        Assert.IsTrue(Act(e, Do("use", ("window", "a - "))).Ok);
        Assert.AreEqual(2, e.D.Hwnd);
        CollectionAssert.AreEqual(new[] { "开始操作“a - 记事本”" }, ui.Told);
        var (ok, note, _) = Act(e, Do("use", ("window", "记事本")));
        Assert.IsFalse(ok);
        Has("nth=2 “b - 记事本”", note);
        Assert.IsTrue(Act(e, Do("use", ("window", "notepad"), ("nth", 2))).Ok);
        Assert.AreEqual(3, e.D.Hwnd);
        Has("预算", Act(e, Do("use", ("window", "没有"))).Note);
        Assert.IsFalse(Act(e, Do("use")).Ok);
        Has("（当前）", Act(e, Do("windows")).Note);
    }

    /// <summary>type(nth) is int: whatever else the model writes for a number is none.</summary>
    [TestMethod] public void NthIsAWholeNumber() {
        var e = Ex();
        foreach (string nth in (string[])["true", "2.0", "0", "3", "-1", "99999999999999999999", "\"2\"", "null"])
            Assert.IsFalse(Act(e, Do("use", ("window", "notepad"), ("nth", PyJson.Parse(nth)))).Ok, nth);
        Assert.IsTrue(Act(e, Do("use", ("window", "notepad"), ("nth", PyJson.Parse("2")))).Ok);
    }

    static JsonObject Type(string text) => Do("type", ("text", text));

    [TestMethod] public void AllThatATerminalIsToRunIsShown() {
        const string Long = @"cd C:\Users\me\project; ls; Remove-Item ..\photos -Recurse -Force";
        var e = Ex();
        Desk(e).Path = ["命令行", "Windows PowerShell"];
        ui.Answer = Answer.No;
        Act(e, Type(Long + "\n"));
        Has(Long, ui.Asked[^1].Detail ?? "");
        Act(e, Type("echo ```\nrm x\n"));
        Has("````powershell\necho ```\nrm x\n````", ui.Asked[^1].Detail ?? "");   // it cannot end the block it is shown in
        Act(e, Type(Long));
        Assert.AreEqual(2, ui.Asked.Count);   // nothing runs yet
        Act(e, Key("enter"));
        Has(Long, ui.Asked[^1].Detail ?? "");
        Has("可能还有别的", ui.Asked[^1].Detail ?? "");   // what stood there before
    }

    [TestMethod] public void ACommandTypedInPartsIsShownWhole() {
        var e = Ex();
        Desk(e).Path = ["命令行"];
        Act(e, Type("rm -rf"));
        Act(e, Type(@" C:\x"));
        Act(e, Type("\n"));
        Has("```powershell\nrm -rf C:\\x\n```", ui.Asked[^1].Detail ?? "");
        Act(e, Key("enter"));   // that one ran: this answers what it asks
        Lacks("rm -rf", ui.Asked[^1].Detail ?? "");
        Has("没看到要运行什么", ui.Asked[^1].Detail ?? "");
    }

    [TestMethod] public void ACommandNotKnownWholeIsNotShownAsIfItWere() {
        const string Gap = "前面还有内容没列出";
        var e = Ex();
        Desk(e).Path = ["命令行"];
        foreach (var between in (JsonObject[])[Key("end"), Key("ctrl+v")]) {
            Act(e, Type(@"Remove-Item C:\work "));
            Act(e, between);
            Act(e, Type("-Force"));
            Act(e, Key("enter"));
            Has(Gap, ui.Asked[^1].Detail ?? "");
            Has("-Force", ui.Asked[^1].Detail ?? "");
            Act(e, Type("ls\n"));   // a new line, and all of it known
            Lacks(Gap, ui.Asked[^1].Detail ?? "");
        }
        Act(e, Key("ctrl+v"));
        Act(e, Type(" -Force\n"));
        Has(Gap, ui.Asked[^1].Detail ?? "");
    }

    [TestMethod] public void NorAfterAClickOrAnEnterThatRanNothing() {
        const string Gap = "前面还有内容没列出";
        var e = Ex();
        Desk(e).Path = ["命令行"];
        Desk(e).Shows = () => [Node("A")];
        e.Nodes = [Node("A")];
        Assert.IsTrue(Act(e, Click("A")).Ok);
        Act(e, Type("ls\n"));   // clicked into it, nothing typed yet
        Lacks(Gap, ui.Asked[^1].Detail ?? "");

        var right = Click("A");
        right["right"] = true;   // pastes there
        Assert.IsTrue(Act(e, right).Ok);
        Act(e, Type("ls\n"));
        Has(Gap, ui.Asked[^1].Detail ?? "");

        Act(e, Type("rm -rf "));
        Act(e, Key("shift+enter"));   // may only begin another line
        Act(e, Type("x\n"));
        Has(Gap, ui.Asked[^1].Detail ?? "");

        Act(e, Type("rm -rf "));
        Act(e, Click("A"));   // into the editor beside it, and back
        Desk(e).Path = ["编辑器"];
        Act(e, Key("enter"));
        Act(e, Type("a\n"));
        Act(e, Click("A"));
        Desk(e).Path = ["命令行"];
        Act(e, Type("x\n"));
        Has(Gap, ui.Asked[^1].Detail ?? "");
        Act(e, Type("ls\n"));
        Lacks(Gap, ui.Asked[^1].Detail ?? "");
    }

    [TestMethod] public void WhatWasTypedElsewhereMeanwhileDoesNotHideTheCommand() {
        var e = Ex();
        Desk(e).Path = ["命令行"];
        Act(e, Type("rm -rf"));
        Act(e, Do("use", ("window", "a - ")));
        Act(e, Type("note"));
        Act(e, Do("use", ("window", "预算")));
        Desk(e).Path = ["命令行"];
        Act(e, Type(" x\n"));
        Has("```powershell\nrm -rf x\n```", ui.Asked[^1].Detail ?? "");
    }

    [TestMethod] public void AButtonInATerminalRunsNoCommand() {
        var e = Ex();
        Desk(e).Path = ["命令行"];
        Act(e, Type("ls"));
        Desk(e).Button = ("全部关闭", true);
        Act(e, Key("enter"));
        Has("按下“全部关闭”", ui.Asked[^1].Title);
        Assert.IsNull(ui.Asked[^1].Detail);
    }

    [TestMethod] public void WhatIsNotKnownToStandInTheTerminalIsNotShown() {
        var e = Ex();
        Desk(e).Path = ["命令行"];
        ui.Answer = Answer.No;
        Act(e, Key("enter"));
        Has("没看到要运行什么", ui.Asked[^1].Detail ?? "");
        Act(e, Type("typed elsewhere"));
        Act(e, Do("use", ("window", "a - ")));
        Desk(e).Path = ["命令行"];
        Act(e, Key("enter"));
        Has("没看到要运行什么", ui.Asked[^1].Detail ?? "");
        Lacks("elsewhere", ui.Asked[^1].Detail ?? "");
    }

    [TestMethod] public void Open() {
        var e = Ex(apps: new LiveApps(w) {
            Has = { ["计算器"] = [("计算器", "c")], ["卸载"] = [("卸载 X", "u")], ["多"] = [("多1", "1"), ("多2", "2")] },
            Close = { ["计"] = ["计算器"] }, Starts = _ => w.Open[9] = ("计算器", "calc"),
        });
        var (ok, note, _) = Act(e, Do("open", ("app", "计算器")));
        Assert.IsTrue(ok);
        Assert.AreEqual(9, e.D.Hwnd);
        Has("已打开", note);
        ui.Answer = Answer.No;
        Has("已拦截", Act(e, Do("open", ("app", "卸载"))).Note);
        Assert.AreEqual(("action", "打开“卸载 X”（运行或安装）？"), (ui.Asked[0].Kind, ui.Asked[0].Title));
        Has("多1、多2", Act(e, Do("open", ("app", "多"))).Note);
        Assert.IsTrue(Act(e, Do("open", ("app", "无"))).Note.EndsWith("没有叫“无”的软件", StringComparison.Ordinal));
        Has("相近的有：计算器", Act(e, Do("open", ("app", "计"))).Note);
    }

    [TestMethod] public void OpenAPage() {
        var e = Ex();
        var pages = new List<string>();
        w.Page = url => {
            pages.Add(url);
            w.Open[9] = ("新标签页", "chrome");
        };
        Assert.IsTrue(Act(e, Do("open", ("app", "https://example.com/a?b=1"))).Ok);
        CollectionAssert.AreEqual(new[] { "https://example.com/a?b=1" }, pages);
        Assert.AreEqual(9, e.D.Hwnd);
    }

    [TestMethod] public void OpenAPageOfTheSettings() {
        var e = Ex();
        var pages = new List<string>();
        string? app = null;
        w.Page = url => {
            pages.Add(url);
            w.Open[9] = ("设置", "systemsettings");
        };
        w.Shown = page => {
            app = page;
            return 9;
        };
        string[] all = ["ms-settings:display", "MS-Settings:network-wifi?activationSource=x"];
        foreach (string url in all) {
            var (ok, note, _) = Act(e, Do("open", ("app", url)));
            Assert.IsTrue(ok, note);
            Has("已打开", note);
        }
        CollectionAssert.AreEqual(all, pages);
        Assert.AreEqual((9, "systemsettings"), ((int)e.D.Hwnd, app));
    }

    [TestMethod] public void OpenTakesNoOtherAddress() {
        var e = Ex();
        var pages = new List<string>();
        w.Page = pages.Add;
        foreach (string url in (string[])["ms-settings:display & calc", "ms-store:x", "file:///C:/a.exe", "mailto:a@b.c"])
            Assert.IsFalse(Act(e, Do("open", ("app", url))).Ok, url);
        Assert.AreEqual(0, pages.Count);
    }

    [TestMethod] public void OpenWhatIsOpenAlready() {
        var started = new List<string>();
        w.Open[4] = ("微信", "weixin");
        var e = Ex(apps: new LiveApps(w) {
            Has = { ["微信"] = [("微信", "w")] }, Starts = id => {
                started.Add(id);
                w.Open[9] = ("登录", "weixin");
            },
        });
        var (ok, note, _) = Act(e, Do("open", ("app", "微信")));
        Assert.IsTrue(ok);
        Has("已经开着", note);
        Assert.AreEqual(0, started.Count);
        Assert.AreEqual(4, e.D.Hwnd);
        Assert.IsTrue(Act(e, Do("open", ("app", "微信"), ("new", true))).Ok);
        CollectionAssert.AreEqual(new[] { "w" }, started);
        Assert.AreEqual(9, e.D.Hwnd);
    }

    [TestMethod] public void AWindowOurInputBringsUpIsFollowed() {
        var e = Ex();
        nint front = 1;
        w.Front = () => front;
        Act(e, Key("alt+a"));
        e.ViewNow();
        Assert.AreEqual(1, e.D.Hwnd);
        w.Open[8] = ("Weixin", "weixin");
        front = 8;
        Has("“Weixin”（weixin）", e.ViewNow().Split('\n')[0]);
        Assert.AreEqual((8, "mid"), ((int)e.D.Hwnd, e.WantShot));
        Has("弹出了新窗口“Weixin”（weixin），现在操作的是它。附图 1", Run(e.Changes));
        Assert.AreEqual("", Run(e.Changes));
    }

    /// <summary>The menu of an icon in the notification area is of another program, and closes once the user is asked anything.</summary>
    [TestMethod] public void AMenuOurInputBringsUpIsFollowedUntilItCloses() {
        var e = Ex();
        w.PidAt = h => h is 7 or 8 ? 70 : 1;
        Act(e, Click("QQ音乐"));
        w.Popup = 7;
        Has("“qqmusic 的菜单”（qqmusic）", e.ViewNow().Split('\n')[0]);
        Assert.AreEqual((7, "mid"), ((int)e.D.Hwnd, e.WantShot));
        Has("弹出了菜单，现在操作的是它", Run(e.Changes));
        Assert.AreEqual(0, ui.Asked.Count);
        e.ViewNow();
        Assert.AreEqual(7, e.D.Hwnd);   // nothing new
        Act(e, Click("退出"));
        w.Popup = 0;
        Has("预算", e.ViewNow().Split('\n')[0]);
        Assert.AreEqual(1, e.D.Hwnd);
        Has("菜单关了，", Run(e.Changes));

        // what was chosen there brings up a window of the program that was open before
        w.Open[8] = ("QQ音乐", "qqmusic");
        Act(e, Click("QQ音乐"));
        w.Popup = 7;
        e.ViewNow();
        Act(e, Click("打开"));
        w.Popup = 0;
        (w.Front, w.Focus) = (() => 8, 8);
        e.ViewNow();
        Assert.AreEqual(8, e.D.Hwnd);
    }

    /// <summary>From wherever the task is.</summary>
    [TestMethod] public void TheTaskbarCanBeGoneTo() {
        w.Behind = 9;
        w.Open[4] = ("桌面整理 - 记事本", "notepad");
        var e = Ex();
        Has("5. “桌面和任务栏”（），任务栏和托盘图标也在里面", Act(e, Do("windows")).Note);
        foreach (string name in (string[])["托盘", "任务栏", "桌面", "桌面和任务栏", "Program Manager"]) {
            Act(e, Do("use", ("window", "预算")));
            Has("已切换到“桌面和任务栏”", Act(e, Do("use", ("window", name))).Note);
            Assert.AreEqual(9, e.D.Hwnd);
        }
        Has("（当前），任务栏", Act(e, Do("windows")).Note);
        Assert.IsTrue(Act(e, Do("use", ("window", "桌面整理"))).Ok);
        Assert.AreEqual(4, e.D.Hwnd);
        Has(LiveText.DesktopHint, Act(e, Key("win+b")).Note);
        w.Behind = 0;
        Assert.IsFalse(Act(e, Do("use", ("window", "托盘"))).Ok);
    }

    /// <summary>One that was open already does not count as new elsewhere, for the user may have it beside the other.</summary>
    [TestMethod] public void AWindowBroughtUpFromTheTaskbarIsFollowed() {
        w.Behind = 9;
        var e = Ex(9);
        w.InFront = 9;
        Act(e, Click("开始"));
        e.ViewNow();
        Assert.AreEqual(9, e.D.Hwnd);
        (w.Front, w.InFront) = (() => 2, 2);
        Act(e, Click("记事本"));
        e.ViewNow();
        Assert.AreEqual(2, e.D.Hwnd);
        (w.Front, w.InFront) = (() => 3, 3);
        Act(e, Click("A"));
        e.ViewNow();
        Assert.AreEqual(2, e.D.Hwnd);
    }

    /// <summary>A player has the song for a title, and a menu has none.</summary>
    [TestMethod] public void ARuleKnowsTheProgramByItsProduct() {
        w.Open[1] = ("歌名 - 歌手", "qqmusic");
        var e = Ex();
        e.Rules = [new() { ["what"] = "不要退出", ["names"] = new JsonArray("退出"), ["app"] = "QQ音乐", ["then"] = "block" }];
        Assert.IsNull(e.Gate("点击“退出”", ["退出"]));
        w.Product = "qq音乐\nqq音乐 听我想听";
        Has("不要退出", e.Gate("点击“退出”", ["退出"])!);
        w.Product = "";
        Act(e, Click("图标"));
        w.Popup = 7;
        e.ViewNow();
        Assert.AreEqual(7, e.D.Hwnd);
        Assert.IsNull(e.Gate("点击“退出”", ["退出"]));   // of another program
        w.Product = "qq音乐";
        Has("不要退出", e.Gate("点击“退出”", ["退出"])!);
    }

    /// <summary>Answering takes the focus, and the menu closes: the user is not asked the same again and again.</summary>
    [TestMethod] public void WhatWasAgreedToInAMenuIsAskedOnce() {
        var e = Ex();
        var menu = new LiveDesk(halt, 7) { Shows = () => [Node("删除")], Closed = true };
        w.Make = h => h == 7 ? menu : new LiveDesk(halt, h) { Shows = () => [Node("图标"), Node("别的")] };
        e = Ex();
        void Unfold(string from) {
            w.Popup = 0;
            e.ViewNow();
            Assert.IsTrue(Act(e, Do("click", ("target", from), ("right", true))).Ok);
            w.Popup = 7;
            e.ViewNow();
            Assert.AreEqual(7, e.D.Hwnd);
        }
        Unfold("图标");
        var done = Act(e, Click("删除"));
        Assert.IsFalse(done.Ok);
        Has("不会再问", done.Note);
        Assert.AreEqual(1, ui.Asked.Count);
        menu.Closed = false;
        Unfold("图标");
        Assert.IsTrue(Act(e, Click("删除")).Ok);
        Assert.AreEqual((1, 1), (ui.Asked.Count, menu.Clicked.Count));
        Unfold("图标");   // done with: that was for the one time
        Assert.IsTrue(Act(e, Click("删除")).Ok);
        Assert.AreEqual(2, ui.Asked.Count);

        menu.Closed = true;
        Unfold("图标");
        Act(e, Click("删除"));
        menu.Closed = false;
        Unfold("别的");   // would delete something else
        Act(e, Click("删除"));
        Assert.AreEqual(4, ui.Asked.Count);

        ui.Answer = Answer.No;
        Unfold("图标");
        Lacks("不会再问", Act(e, Click("删除")).Note);
        Unfold("图标");
        Act(e, Click("删除"));
        Assert.AreEqual(6, ui.Asked.Count);
    }

    /// <summary>Agreed to for what was selected then. Only the menu is opened again for it, and nothing else done in between.</summary>
    [TestMethod] public void WhatWasAgreedToInAMenuEndsWithTheNextStep() {
        w.Behind = 9;
        w.PidAt = h => h == 7 ? 70 : 1;
        var menu = new LiveDesk(halt, 7) { Shows = () => [Node("删除"), Node("立即支付"), Node("更多")] };
        w.Make = h => h == 7 ? menu : new LiveDesk(halt, h) { Shows = () => [Node("箭头"), Node("图标"), Node("别的")] };
        LiveEx e = Ex();
        JsonObject icon() => Do("click", ("target", "图标"), ("right", true));
        // Whether the user is asked again after these steps between their yes and the menu opened again.
        bool Again(nint from, string item, JsonObject[] first, params JsonObject[] between) {
            e = Ex(from);
            w.InFront = from;
            ui.Asked.Clear();
            void Unfold() {
                w.Popup = 0;
                Act(e, icon());
                w.Popup = 7;
                e.ViewNow();
                Assert.AreEqual(7, e.D.Hwnd);
            }
            w.Popup = 0;
            foreach (var step in first) Act(e, step);
            Unfold();
            menu.Closed = true;
            Assert.IsFalse(Act(e, Click(item)).Ok);
            menu.Closed = false;
            Assert.AreEqual(1, ui.Asked.Count);
            w.Popup = 0;
            e.ViewNow();
            foreach (var step in between) Act(e, step);
            Unfold();
            Assert.IsTrue(Act(e, Click(item)).Ok);
            return ui.Asked.Count == 2;
        }
        Assert.IsFalse(Again(1, "删除", []));
        Assert.IsFalse(Again(1, "删除", [], Do("windows"), Do("unmark"), Do("use", ("window", "预算"))));
        foreach (var step in (JsonObject[])[Click("别的"), Do("click", ("target", "别的"), ("mods", new JsonArray("ctrl"))), Key("shift+down"), Do("type", ("text", "a")), Do("open", ("app", "没有"))])
            Assert.IsTrue(Again(1, "删除", [], step), step.ToJsonString());
        Assert.IsTrue(Again(1, "删除", [Click("箭头")], Click("箭头")));
        // The icons of the notification area fold away along with the menu: what brought them up may be done again.
        Assert.IsFalse(Again(9, "删除", [Click("箭头")], Click("箭头")));
        Assert.IsTrue(Again(9, "删除", [Click("箭头")], Click("别的")));
        Assert.IsTrue(Again(1, "立即支付", []));   // each time

        // another item of the menu, before the one agreed to
        ui.Asked.Clear();
        e = Ex();
        w.Popup = 0;
        Act(e, icon());
        w.Popup = 7;
        e.ViewNow();
        menu.Closed = true;
        Act(e, Click("删除"));
        menu.Closed = false;
        Act(e, Click("更多"));
        Act(e, Click("删除"));
        Assert.AreEqual(2, ui.Asked.Count);
    }

    /// <summary>A splash screen may look like a menu.</summary>
    [TestMethod] public void WhatComesAfterAMenuIsFollowed() {
        var e = Ex();
        nint front = 1;
        w.Front = () => front;
        Act(e, Click("软件"));
        w.Popup = 7;
        e.ViewNow();
        w.Popup = 0;
        w.Open[8] = ("软件", "app");
        front = 8;
        e.ViewNow();
        Assert.AreEqual(8, e.D.Hwnd);
    }

    [TestMethod] public void AMenuOfTheUserIsNotFollowed() {
        var e = Ex();
        w.Popup = 7;
        e.ViewNow();
        Assert.AreEqual(1, e.D.Hwnd);
        Act(e, Click("A"));   // there already
        e.ViewNow();
        Assert.AreEqual(1, e.D.Hwnd);
        w.Popup = 0;
        Act(e, Click("A"));
        e.Touch("单击", default);
        w.Popup = 7;
        e.ViewNow();
        Assert.AreEqual(1, e.D.Hwnd);
        w.Popup = 0;
        Act(e, Click("A"));
        (w.Popup, w.Locked) = (7, [7]);   // we could do nothing there
        e.ViewNow();
        Assert.AreEqual(1, e.D.Hwnd);
    }

    [TestMethod] public void AWindowThatComesLateStopsWhatWasMeantForTheOneBefore() {
        var e = Ex();
        nint front = 1;
        w.Front = () => front;
        Act(e, Key("alt+a"));
        w.Open[8] = ("Weixin", "weixin");
        front = 8;
        var (ok, note, _) = Act(e, Key("enter"));
        Assert.IsFalse(ok);
        Has("弹出了新窗口", note);
        Assert.AreEqual(8, e.D.Hwnd);
    }

    [TestMethod] public void AWindowTheUserOpensIsNotFollowed() {
        var e = Ex();
        nint front = 1;
        w.Front = () => front;
        Act(e, Key("a"));
        e.Since = e.Since! with { At = e.Since.At - LiveEx.FollowS - 1 };
        w.Open[8] = ("聊天", "weixin");
        front = 8;
        e.ViewNow();
        Assert.AreEqual(1, e.D.Hwnd);
    }

    [TestMethod] public void WhereTheUserIs() {
        var e = Ex(mine: 100);
        w.PidAt = h => h == 100 ? 100 : 1;
        foreach (var (front, first, away) in ((nint, nint, bool)[])[(1, 1, false), (2, 2, true), (0, 2, false),   // none: in the middle of a switch
                                                                    (100, 1, false), (100, 2, true)]) {   // at the assistant itself: where they were before
            (w.InFront, w.Front) = (front, () => first);
            Assert.AreEqual(away, Run(e.Away), $"{front} {first}");
        }
        w.Open.Remove(1);   // closed: there is nothing to take back
        w.InFront = 2;
        Assert.IsFalse(Run(e.Away));
    }

    /// <summary>Another window may cover this one: a click there is on none of its controls.</summary>
    [TestMethod] public void WhatTheUserDoesElsewhereIsNotToldAsDoneHere() {
        var e = Ex();
        e.Nodes = [Node("C4")];
        w.Under = new() { [new(5, 5)] = 1, [new(6, 6)] = 2 };
        w.InFront = 2;
        (string?, bool) Told(string kind, Touch info) => (e.Touch(kind, info), e.Elsewhere(kind, info));
        Assert.AreEqual(("单击“C4”", false), Told("单击", new(At: new(5, 5))));
        Assert.AreEqual((null, true), Told("单击", new(At: new(6, 6))));
        Assert.AreEqual((null, true), Told("key", new("打字")));
        Assert.IsTrue(e.Elsewhere("滚轮", default));
        Assert.IsTrue(e.Elsewhere(Hands.Moved, default));
        w.InFront = 1;
        Assert.AreEqual("打字", e.Touch("key", new("打字")));
        Assert.IsFalse(e.Elsewhere(Hands.Moved, default));
        w.InFront = 0;   // for a moment, while it changes
        Assert.IsTrue(e.Elsewhere(Hands.Moved, default));
        Assert.IsFalse(e.Elsewhere("key", new("打字")));
    }

    [TestMethod] public void AWindowTheUserOpensRightAfterOurInputIsTheirs() {
        var e = Ex();
        nint front = 1;
        w.Front = () => front;
        Act(e, Key("a"));
        e.Touch("key", new("按 win"));
        w.Open[8] = ("聊天", "weixin");
        front = 8;
        e.ViewNow();
        Assert.AreEqual(1, e.D.Hwnd);
    }

    [TestMethod] public void OnlyADialogStopsAList() {
        var e = Ex();
        w.PidAt = h => h < 100 ? 1 : 2;
        foreach (var (h, menu, stops) in ((nint, bool, bool)[])[(50, true, false), (50, false, true), (150, true, true), (7, false, false), (0, false, false)]) {
            e.Known = [7];
            (w.Focus, w.Menu) = (h, menu);
            Assert.AreEqual(stops, Run(e.Intruder) is not null, $"{h} {menu}");
        }
    }

    [TestMethod] public void AListWaitsForTheItemsOfAMenu() {
        var e = Ex();
        var reads = new Queue<List<Node>>([[], [], [Node("矩形", "菜单项")]]);
        var desk = Desk(e);
        desk.Shows = () => reads.TryDequeue(out var nodes) ? nodes : [];
        e.Nodes = [Node("形状", "菜单项")];
        Assert.IsFalse(e.ActNow(Click("矩形")).Ok);
        Assert.AreEqual(3, reads.Count);   // alone: the view the model saw is the latest
        e.Batch = true;
        Assert.IsTrue(e.ActNow(Click("矩形")).Ok);
        CollectionAssert.AreEqual(new[] { "矩形" }, desk.Clicked);
        Assert.AreEqual(0, reads.Count);
    }

    [TestMethod] public void Unmark() {
        Assert.IsTrue(Act(Ex(), Do("unmark")).Ok);
        Assert.AreEqual(1, ui.Cleared);
    }

    [TestMethod] public void APageOfOurOwnIsOpened() {
        var e = Ex();
        var done = Act(e, Do("settings", ("page", "模型 API")));
        Assert.IsTrue(done.Ok, done.Note);
        Assert.IsTrue(Act(e, Do("settings", ("page", " 对话 "))).Ok);
        CollectionAssert.AreEqual(new (string, string?)[] { ("settings", "key"), ("history", null) }, ui.Opened);
        Assert.AreEqual(0, Desk(e).Clicked.Count);
        foreach (var page in (JsonNode?[])["声音", null, 3]) {
            done = Act(e, Do("settings", ("page", page)));
            Assert.IsFalse(done.Ok);
            Has("权限", done.Note);   // told which there are
        }
        Assert.AreEqual(2, ui.Opened.Count);
        Has("模型 API、用量", e.ActionsDoc);
        Lacks("{pages}", e.ActionsDoc);
    }

    [TestMethod] public void PagesOfOurOwnAreCalledAsOnTheScreen() {
        var texts = JsonNode.Parse(File.ReadAllText(Path.Combine(TestEnv.Repo, @"app\web\src\text\zh-CN.json")))!;
        var wanted = texts["settings"]!["pages"]!.AsObject().Select(p => ((string)p.Value!, "settings", (string?)p.Key))
            .Concat(new[] { "history", "memory", "skills" }.Select(tab => ((string)texts["tabs"]![tab]!, tab, (string?)null)));
        CollectionAssert.AreEqual(wanted.ToList(), LiveEx.OwnPages.Select(p => (p.Key, p.Value.Tab, p.Value.Section)).ToList());
    }

    static (int, int, int) Pixel((Rect At, Picture Image) shot, int x) {
        int i = (210 * shot.Image.Width + x) * 4;
        var d = shot.Image.Data;
        return (d[i + 2], d[i + 1], d[i]);
    }

    [TestMethod] public void TheWholeScreenIsAskedFor() {
        var e = Ex();
        var order = new List<Rect>();
        w.Shoot = at => {
            Assert.AreEqual(order.Count, ui.Asked.Count);   // before the user is asked
            Assert.AreEqual((1, 0), (ui.Hidden, ui.Shown));   // without our own windows
            order.Add(at);
            return Shots.Plain(1600, 800, 9, 9, 9);
        };
        var look = Do("look", ("screen", true));
        var (ok, note, _) = Act(e, look);
        Assert.IsTrue(ok, note);
        Has("图 1（整个屏幕，high，宽 1600 高 800）", note);
        Assert.AreEqual(("action", "截整个屏幕（会拍到别的窗口）？"), (ui.Asked[0].Kind, ui.Asked[0].Title));
        CollectionAssert.AreEqual(new Rect[] { new(0, 0, 1600, 800) }, order);
        Assert.AreEqual((1, 1), (ui.Hidden, ui.Shown));
        Assert.AreEqual(1, e.Images.Count);
        Assert.AreEqual((9, 9, 9), Pixel(e.Shots[^1], 210));
        w.Shoot = _ => Shots.Plain(1600, 800, 9, 9, 9);
        w.Fields = () => [new(200, 200, 600, 400)];
        Act(e, look);
        Assert.AreEqual((0, 0, 0), Pixel(e.Shots[^1], 210));
        var found = new Queue<Rect>([new(200, 200, 600, 400), new(220, 200, 620, 400), new(240, 200, 640, 400), new(240, 200, 640, 400)]);   // being moved, then still
        w.Fields = () => [found.Dequeue()];
        Act(e, look);
        Assert.AreEqual((9, 9, 9), Pixel(e.Shots[^1], 210));
        Assert.AreEqual((0, 0, 0), Pixel(e.Shots[^1], 250));
        int moving = 0;
        w.Fields = () => [new(moving++, 200, 600, 400)];
        Assert.AreEqual(new Acted(false, "截图失败：画面里有密码框，而且一直在动，等它停下来再截"), Act(e, look));
        w.Fields = () => [];
        e.Images.RemoveRange(1, e.Images.Count - 1);
        e.Pics.Remove(2);
        e.Pics.Remove(3);
        ui.Answer = Answer.No;
        Assert.AreEqual(new Acted(false, "已拦截：用户没有同意截整个屏幕（会拍到别的窗口）"), Act(e, look));
        Assert.AreEqual((1, 1), (e.Images.Count, e.Pics.Count));
    }

    [TestMethod] public void OurWindowsComeBackAfterAPictureThatFailedOrTookThemTooLong() {
        var e = Ex();
        var look = Do("look", ("screen", true));
        w.Shoot = _ => throw new IOException();
        Assert.IsFalse(Act(e, look).Ok);
        Assert.AreEqual((1, 1), (ui.Hidden, ui.Shown));
        w.Shoot = _ => Shots.Plain(1600, 800, 9, 9, 9);
        e.WayS = 0.05;
        ui.Hide = () => new TaskCompletionSource<bool>().Task;   // no answer
        Assert.IsTrue(Act(e, look).Ok);
        Assert.AreEqual((2, 2), (ui.Hidden, ui.Shown));
    }

    /// <summary>A task of a conversation: what was agreed to is kept with its tools.</summary>
    Live Task(Tools tools, string? home = null) => new(w, halt, 1, ui, new() { Apps = new LiveApps(w), Mine = new HashSet<int>(), Reader = new LiveReader(), Tools = tools, Home = home });

    [TestMethod] public void WhatIsAgreedToForTheConversationOutlastsTheTask() {
        using var home = new TempFolder();
        var granted = new Granted();
        Tools Chat(Granted g) => new([home.Path], new() { Granted = g });
        w.Shoot = _ => Shots.Plain(1600, 800, 9, 9, 9);
        w.Fields = () => [];
        var look = Do("look", ("screen", true));
        var (_, note, _) = Act(Task(Chat(granted)), look);
        Has("是问用户之前的样子", note);
        Assert.AreEqual(LiveText.ChatAlso, ui.Asked[^1].Also);
        Has("这个对话里再截整个屏幕就不问了", ui.Asked[^1].Detail!);
        Act(Task(Chat(granted)), look);
        Assert.AreEqual(2, ui.Asked.Count);   // 同意 counts once
        ui.Answer = Answer.Also;
        Act(Task(Chat(granted)), look);
        Task(Chat(granted)).Gate("点击“关闭”", ["关闭"]);
        Task(Chat(granted)).Agreed.Add(("weixin", "张三"));
        Assert.AreEqual(4, ui.Asked.Count);
        ui.Answer = Answer.No;
        var next = Task(Chat(granted));
        (var ok, note, _) = Act(next, look);
        Assert.IsTrue(ok, note);
        Lacks("问用户", note);
        Assert.IsNull(next.Gate("点击“关闭”", ["关闭"]));
        Assert.IsTrue(next.Agreed.Contains(("weixin", "张三")));
        Assert.AreEqual(4, ui.Asked.Count);
        Assert.IsNotNull(next.Gate("点击“重启”", ["重启"]));
        var other = Task(Chat(new()));   // another conversation
        Assert.IsFalse(Act(other, look).Ok);
        Assert.IsNotNull(other.Gate("点击“关闭”", ["关闭"]));
        Assert.AreEqual(0, other.Agreed.Count);
    }

    [TestMethod] public void TheWholeScreenIsNotAskedForWithItsRuleOff() {
        using var home = new TempFolder();
        home.Put(DeskEx.OffPath, """{"off":["screen"]}""");
        w.Shoot = _ => Shots.Plain(1600, 800, 9, 9, 9);
        w.Fields = () => [];
        ui.Answer = Answer.No;
        var e = Task(new([home.Path]), home.Path);
        var (ok, note, _) = Act(e, Do("look", ("screen", true)));
        Assert.IsTrue(ok, note);
        Assert.AreEqual(0, ui.Asked.Count);
        home.Put(DeskEx.OffPath, """{"off":[]}""");
        Assert.IsFalse(Act(e, Do("look", ("screen", true))).Ok);   // on again at once
    }

    [TestMethod] public void ClosedWindowAndNoWindow() {
        var e = Ex();
        w.Open.Remove(1);
        Has("a - 记事本", e.ViewNow());
        Has("原来的窗口关了", Act(e, Do("windows")).Note);
        w.Open.Clear();
        Assert.AreEqual(LiveText.None, e.ViewNow());
        foreach (var a in (JsonObject[])[Click("A"), Do("look"), Key("enter")]) Assert.AreEqual(new Acted(false, LiveText.NoWindow), Act(e, a));
        e = Ex(0);
        Assert.AreEqual((LiveText.None, ""), (e.ViewNow(), e.Where()));
    }

    [TestMethod] public void AWindowThatClosesDuringAStepIsNoCrash() {
        var e = Ex();
        (e.Gone, e.Sparse) = (true, true);
        Assert.AreEqual(new Acted(false, "截图失败"), Act(e, Click("A")));
        Loop.Run(() => e.Begin([Click("A"), Click("B")]));
        var gray = Pixels.Gray(new byte[400], 10, 10);
        e.Watch = new() { Hwnd = 1, Tell = false, Before = gray, Last = gray, Frame = default };
        e.WantShot = "mid";
        Assert.IsFalse(Run(e.Motion));
        Assert.IsNull(Run(e.Picture));
    }

    [TestMethod] public void AWindowRunAsAdministrator() {
        var e = Ex();
        w.Locked.Add(2);
        Has("“a - 记事本”（notepad）" + LiveText.LockedTag, Act(e, Do("windows")).Note);
        Assert.AreEqual(new Acted(false, LiveText.Locked), Act(e, Do("use", ("window", "a - "))));
        Assert.AreEqual(1, e.D.Hwnd);
        Lacks(LiveText.Locked, e.ViewNow());
        e = Ex(2);
        Has(LiveText.Locked, e.ViewNow());
        foreach (var a in (JsonObject[])[Click("A"), Key("enter"), Do("click_at", ("img", 1), ("x", 1), ("y", 1), ("name", "A")), Do("scroll", ("target", "A"))])
            Assert.AreEqual(new Acted(false, LiveText.Locked), Act(e, a));
        Assert.IsTrue(Act(e, Do("use", ("window", "b - "))).Ok);
    }

    [TestMethod] public void MarksAreHeldDuringOurOwnActions() {
        Act(Ex(), Click("A"));
        CollectionAssert.AreEqual(new[] { true, false }, ui.Held);
    }

    [TestMethod] public void ANameCircledWrongIsToldWithTheNearOnes() {
        static Node Item(string name, Rect? at = null) => Node(name, "列表项目", at ?? new(1, 2, 30, 40));
        var e = Ex();
        e.Nodes = [Item("标准 计算器"), Item("标准运算符"), Item("加"), Item("加"), Item("远处", new(0, 0, 0, 0))];
        string? Said(string? target = null) => Run(() => e.Mark(target is null ? new() { ["text"] = "点这里" } : new() { ["target"] = target, ["text"] = "点这里" }));
        Assert.AreEqual("“标准”没有圈出来：界面上没有这个名称，相近的有：“标准 计算器”、“标准运算符”", Said("标准"));
        Assert.AreEqual("“没有”没有圈出来：界面上没有这个名称", Said("没有"));
        Assert.AreEqual("“没⏎有”没有圈出来：界面上没有这个名称", Said("没\n有"));
        Has("同名的有 2 个，用 in", Said("加")!);
        Assert.AreEqual((null, null, null), (Said("标准 计算器"), Said(), Said("远处")));
        Assert.AreEqual(1, ui.Marks.Count);
    }

    [TestMethod] public void AClickByPicture() {
        var e = Ex();
        Assert.AreEqual((true, "已点击，点位上的字：一。效果未核对"), e.ClickNow(Do("click_at", ("name", "一")), new() { Pts = [new(5, 6)], Said = ["一"] }));
        CollectionAssert.AreEqual(new Spot[] { new(5, 6) }, Desk(e).ClickedAt);
    }

    [TestMethod] public void MarksWithoutAPlaceAreNotDrawn() {
        var e = Ex();
        Run(() => e.Mark(new() { ["text"] = "好", ["target"] = "没有" }));
        Assert.AreEqual("text", (string?)e.Marks[0]["placed"]);
        Assert.AreEqual(0, ui.Marks.Count);
    }

    [TestMethod] public void ThePlaceOfAMarkBeingWritten() {
        var e = Ex();
        e.Nodes = [Node("A", at: new(1, 2, 30, 40))];
        Assert.AreEqual(0, e.Spot(new() { ["text"] = "好" })!.Count);
        Assert.AreEqual(0, e.Spot(new() { ["target"] = "没有" })!.Count);
        CollectionAssert.AreEqual(new Rect[] { new(1, 2, 30, 40) }, e.Spot(new() { ["target"] = "A" })!.ToArray());
        Assert.IsNull(e.Spot(new() { ["box"] = new JsonArray(1, 2, 3, 4) }));   // there is no picture
        w.InFront = 2;
        Assert.IsNull(e.Spot(new() { ["target"] = "A" }));
        Assert.AreEqual(0, ui.Marks.Count);
    }

    [TestMethod] public void PreviewIsWhatWillBeAsked() {
        using var home = new TempFolder();
        var e = Ex();
        e.Home = home.Path;
        var a = Do("write", ("path", home.At("偏好.md")));
        Assert.IsNull(e.Preview(a));
        a["content"] = "用中文";
        Assert.AreEqual(new Card("memory", "记住这条？", @"写入 M\偏好.md", "用中文"), e.Preview(a));
        e.Ask(e.MemoryWrite(a)!);
        CollectionAssert.AreEqual(new[] { e.Preview(a) }, ui.Asked);
        a["path"] = "C:/别处/a.md";
        Assert.IsNull(e.Preview(a));   // asks nothing
        Assert.IsNull(e.Preview(Do("run", ("command", "dir"))));
    }

    [TestMethod] public void MemoriesOfAnAppGoWhereItsOthersAre() {
        using var home = new TempFolder();
        var e = Ex(apps: new LiveApps(w) { Has = { ["QQ音乐"] = [("QQ音乐", "q")] }, Starts = _ => w.Open[9] = ("晴天", "qqmusic") });
        e.Home = home.Path;
        string Asked(string path) => e.Preview(Do("write", ("path", home.At(path)), ("content", "x")))!.About;
        Assert.AreEqual(@"写入 M\apps\weixin\a.md", Asked(@"apps\微信\a.md"));
        Assert.AreEqual(@"写入 M\apps\QQ音乐\a.md", Asked(@"apps\QQ音乐\a.md"));   // not known yet
        Act(e, Do("open", ("app", "QQ音乐")));
        Assert.AreEqual(@"写入 M\apps\qqmusic\a.md", Asked(@"apps\QQ音乐\a.md"));
        home.Put("apps/微信/a.md", "旧的");
        Assert.AreEqual(@"写入 M\apps\微信\a.md", Asked(@"apps\微信\a.md"));   // what is there is meant
        Assert.AreEqual(@"写入 M\flows\微信\a.md", Asked(@"flows\微信\a.md"));
    }

    [TestMethod] public void MemoryConfirmShowsTheText() {
        Assert.IsNull(Ex().Ask(@"记住（写入 M\偏好.md）：用中文"));
        CollectionAssert.AreEqual(new[] { new Card("memory", "记住这条？", @"写入 M\偏好.md", "用中文") }, ui.Asked);
    }

    [TestMethod] public void MemoryConfirmShowsAllOfItAndWhatIsTakenOut() {
        using var home = new TempFolder();
        var e = Ex();
        e.Home = home.Path;
        string text = "用中文\n" + new string('长', 300) + "尾";
        string? Asked(JsonObject a) => e.AskMemory(e.MemoryWrite(a)!, a);
        Assert.IsNull(Asked(Do("write", ("path", home.At("新.md")), ("content", text))));
        Assert.AreEqual(new Card("memory", "记住这条？", @"写入 M\新.md", text), ui.Asked[^1]);
        Asked(Do("write", ("path", home.Put("偏好.md", "用中文\r\n少说话\r\n")), ("content", text)));
        Assert.AreEqual(new Card("memory", "改这条记忆？", @"写入 M\偏好.md", text + "\n\n**会去掉**：\n\n```text\n少说话\n```"), ui.Asked[^1]);
        Asked(Do("edit", ("path", home.At("偏好.md")), ("old", "少说话"), ("new", "")));
        Has("少说话", ui.Asked[^1].Detail ?? "");
        ui.Answer = Answer.No;
        var no = Asked(Do("write", ("path", home.At("新.md")), ("content", text)));
        Has("用户没有同意", no ?? "");
        Assert.IsFalse(no!.Contains('尾'));   // the model knows what it wrote
    }

    static JsonObject Message(string text, bool cut = false, params string[] files) => new() {
        ["sends"] = true, ["to"] = new JsonArray("张三"), ["text"] = text, ["files"] = new JsonArray([.. files.Select(f => (JsonNode)f)]), ["cut"] = cut,
    };

    [TestMethod] public void AMessageIsShownWholeWithWhomItGoesTo() {
        var e = Ex();
        ui.Answer = Answer.Also;
        Assert.IsNull(e.Ask("发给“张三”", Message("1. 先看 *第一点*\n    <b>再说</b>", false, "合同.pdf", "a_b_.xlsx")));
        Assert.AreEqual("also", (string?)e.Asks[^1]["ok"]);
        var card = ui.Asked.Single();
        Assert.AreEqual(("action", "发给“张三”？", "预算.xlsx - Excel", LiveText.ChatAlso), (card.Kind, card.Title, card.About, card.Also));
        Has("1\\. 先看 \\*第一点\\*\n\u3000\u3000\\<b\\>再说\\<\\/b\\>", card.Detail!);   // what was typed is no Markdown
        Has(@"**附件**：合同\.pdf、a\_b\_\.xlsx", card.Detail!);
        Has(LiveText.ChatAlso, card.Detail!);
        Lacks("可能不全", card.Detail!);
        e.Ask("发给“张三”", Message("", true));
        Has("没看清内容", ui.Asked[^1].Detail!);
        Has("可能不全", ui.Asked[^1].Detail!);
        e.Ask("发给“张三”", Message(new string('字', 200), false, "合同.pdf", "a_b_.xlsx"));
        Has("可能不全", ui.Asked[^1].Detail!);
    }

    [TestMethod] public void APopupThatASettingWouldSaveSaysWhich() {
        string? Setting(Action<LiveEx> asks) {
            ui.Asked.Clear();
            asks(Ex());
            return ui.Asked.Single().Setting;
        }
        Assert.AreEqual("actions", Setting(e => e.Gate("点击“关闭”", ["关闭"])));
        Assert.AreEqual("actions", Setting(e => e.Gate("点击“运行”", ["运行"])));
        foreach (string name in (string[])["删除", "立即支付", "安装", "重启", "仍要运行"]) Assert.IsNull(Setting(e => e.Gate("点击", [name])), name);
        Assert.AreEqual("messages", Setting(e => e.Ask("发给“张三”", Message("我晚点到"))));
        Assert.IsNull(Setting(e => e.Ask("发给“张三”", Message(new string('字', 151)))));   // asked about either way
        Assert.IsNull(Setting(e => e.Ask("按 enter（发送）", [])));
        ui.ReviewsMessages = true;
        Assert.IsNull(Setting(e => e.Ask("发给“张三”", Message("我晚点到"), why: "你没说过*时间*")));
        Has("**为什么问你**：你没说过\\*时间\\*", ui.Asked[^1].Detail!);
        Assert.AreEqual("messages", (string?)Host.CardOf(new("action", "x", "y", Setting: "messages"))["setting"]);
        Assert.IsNull(Host.CardOf(new("action", "x", "y"))["setting"]);
    }

    [TestMethod] public void AMessageNobodyCouldRead() {
        ui.Answer = Answer.No;
        Assert.AreEqual("已拦截：用户没有同意按 enter（发送）", Ex().Ask("按 enter（发送）", []));
        var card = ui.Asked.Single();
        Assert.IsNull(card.Also);   // without a third button: nobody knows who it would hold for
        Assert.AreEqual("按 enter（发送）？", card.Title);
        Has("没看清会发给谁", card.Detail!);
    }

    /// <summary>The third button as Python has it, where a yes held for the task.</summary>
    internal static (string? Detail, string? Also) AsBefore(string? detail, string? also) => also != LiveText.ChatAlso ? (detail, also)
        : (detail!.Replace("选“本对话不再问”，这个对话里再", "选“同意，不再问”，这次任务里再"), "同意，不再问");

    /// <summary>Texts and what is made of made-up ones, as Python has them.</summary>
    [TestMethod] public void AsInPython() {
        var words = typeof(LiveText).GetProperties().ToDictionary(
            f => string.Concat(f.Name.Select((c, i) => (i > 0 && char.IsUpper(c) ? "_" : "") + char.ToUpperInvariant(c))), f => (string)f.GetValue(null)!);
        words["RUN_DOC"] = ToolsGoldenTest.RunDoc;
        words["SEND_ALSO"] = "同意，不再问";   // see AsBefore()
        words["AGENT_DOC"] = words["AGENT_DOC"].Replace("用户的偏好和规则由程序附给它；流程和软件记忆它看不到，里面和这件事有关的要求也写进 task。", "");   // that came after the port
        words["WHERE_DOC"] = "在这些目录里直接用：{roots}" + LiveText.WhereDoc[LiveText.WhereDoc.IndexOf('。')..];   // see Stage.Ported()
        var e = Ex();
        Golden.Check("executor", asked => {
            string text = (string)asked![1]!;
            switch ((string)asked[0]!) {
                case "text":
                    return words[text];
                case "plainly":
                    return LiveEx.Plainly(text);
                case "message":
                    var (shown, third) = LiveEx.MessageCard(text, asked[2]!.AsObject());
                    var (detail, also) = AsBefore(shown, third);
                    return also is null ? new JsonArray(detail) : new JsonArray(detail, also);
                case "memory":
                    var card = LiveEx.MemoryCard(text);
                    return new JsonArray(card.Kind, card.Title, card.About, card.Detail);
                case "personal":
                    e.Personal = [.. asked[2]!.AsArray().Select(x => (string)x!)];
                    return e.Hide(text);
                default:
                    string page = PyText.Strip(text), flat = PyRegex.Flat(page);
                    return LiveEx.Page.IsMatch(flat) ? new JsonArray(page, "browser") : LiveEx.Settings.IsMatch(flat) ? new JsonArray(page, "systemsettings") : null;
            }
        });
    }

    [TestMethod] public void LabelOutlivesTheTitle() {
        var e = Ex(2);
        Assert.AreEqual("notepad 1", e.Where());
        w.Open[2] = ("*改了", "notepad");
        Assert.AreEqual(("notepad 1", "notepad 2"), (e.Where(), e.Label(3)));
    }
}

[TestClass] public class RealDesktopTest {
    sealed class Asked : IModel {
        public List<(string? Purpose, string Think)> Calls = [];
        public string Url => "http://127.0.0.1";
        public string Name => "none";
        public Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null,
                string? purpose = null, CancellationToken cancel = default) {
            Calls.Add((purpose, think));
            return Task.FromResult(new Reply("{}"));
        }
        public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000,
                string purpose = "work", string think = "high", CancellationToken cancel = default) =>
            throw new NotSupportedException();
    }

    sealed class GuidedUi : LiveUi {
        public override IReadOnlyList<KeyValuePair<string, string>> Guides(string app, string title) => app == "excel" ? [new("sheets", "做法")] : [];
    }

    readonly Halt halt = new();
    readonly LiveWindows w;
    readonly RealDesktop desktop;

    public RealDesktopTest() {
        w = new(halt) { Open = { [1] = ("预算", "excel"), [2] = ("a", "notepad") } };
        desktop = new(halt, w, new LiveApps(w)) { Connect = () => new Connection(), Ring = () => throw new InvalidOperationException("no sound in a test") };
    }

    LiveEx[] Open(IUi ui, IModel model, params (nint? Target, JsonObject Setup)[] all) {
        var got = new List<LiveEx>();
        Loop.Run(async () => {
            foreach (var (target, setup) in all) got.Add((LiveEx)await desktop.Open(ui, target, setup, model));
            await Task.Delay(50);
        });
        return [.. got];
    }

    [TestMethod] public void OpensTheWindowTheUserIsAt() {
        w.PidAt = h => h == 2 ? 7 : 0;
        halt.Set();
        var got = Open(new LiveUi(), new Asked(), (2, new()), (1, new()), (99, new()), (null, new()), (2, new() { ["pids"] = new JsonArray(7) }));
        CollectionAssert.AreEqual(new nint[] { 2, 1, 1, 1, 1 }, got.Select(e => e.Hwnd).ToArray());   // closed, none, or the assistant itself: the one in front
        Assert.IsFalse(halt.On);
    }

    [TestMethod] public void WhatIsPersonalIsKeptUnlessTheUserSaysOtherwise() {
        var got = Open(new LiveUi(), new Asked(), (1, new()), (1, new() { ["guard"] = true }), (1, new() { ["guard"] = false }));
        CollectionAssert.AreEqual(new[] { true, true, false }, got.Select(e => e.Personal.Contains(@"C:\Users")).ToArray());
    }

    [TestMethod] public void TheFixedWordsAreSentOncePerModel() {
        var model = new Asked();
        Open(new LiveUi(), model, (1, new()), (1, new()));
        Assert.AreEqual(3, model.Calls.Count);
        Assert.IsTrue(model.Calls.TrueForAll(c => c == ("aim", "off")));
    }

    /// <summary>The rest of test_guides_are_told_with_the_windows: what the interface knows of guides reaches the executor.</summary>
    [TestMethod] public void GuidesComeFromTheInterface() {
        var ui = new GuidedUi();
        var e = Open(ui, new Asked(), (1, new()))[0];
        Assert.AreEqual("做法", e.Guides!("excel", "")[0].Value);
    }

    [TestMethod] public void WhenTheUserLastUsedTheComputer() {
        w.Input = 5;
        Assert.AreEqual(5, desktop.Touched());
        desktop.Unwatch();
        Assert.IsTrue(halt.On);   // nothing of the ended task may still be typed
        w.Input = Clock.Now + 0.4;   // still that of the task
        Assert.IsNull(desktop.Touched());
        w.Input = Clock.Now + 1;
        Assert.AreEqual(w.Input, desktop.Touched());
        desktop.Free();
        Assert.IsFalse(halt.On);
    }

    [TestMethod] public void AppOfAWindowThatIsOpen() => Assert.AreEqual(("notepad", ""), (desktop.App(2), desktop.App(99)));
}
