using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;
using static SightPilot.AgentTests.Stage;

namespace SightPilot.AgentTests;

// test_vision.py. Its Pixels.test_regions_are_grouped_and_ordered and test_noise_and_a_caret_are_still are in PixelsTest.

/// <summary>An executor over windows of the test.</summary>
public abstract class VisionBase {
    internal readonly Halt halt = new();
    internal readonly StageWindows w;
    internal readonly Queue<bool> answers = [];

    protected VisionBase() => w = new(halt);

    internal StageDesk Desk(nint h = 1) => new(halt, h);

    internal StageEx Ex(DeskExOptions? options = null, DesktopThread? pool = null) =>
        new(w, halt, Desk(), options ?? new() { Overlay = new StageOverlay(), Reader = new StageReader(), Pace = Pace() }, pool);

    internal StageEx Ex(params nint[] others) => Ex(new DeskExOptions { Overlay = new StageOverlay(), Reader = new StageReader(), Pace = Pace(), Others = [.. others.Select(Desk)] });

    /// <summary>The next answers of the user.</summary>
    internal void Answers(params bool[] all) {
        answers.Clear();
        foreach (bool x in all) answers.Enqueue(x);
    }

    internal Answer Confirm(string what) => answers.Dequeue() ? Answer.Yes : Answer.No;

    internal static ToolError Fails(Action act) => Assert.ThrowsException<ToolError>(act);
}

[TestClass] public class VisionTest : VisionBase {
    [TestMethod] public void Formats() {
        foreach (string good in (string[])["""{"do":"look"}""", """{"do":"look","img":1,"box":[0,0,500,500]}""", """{"do":"click_at","img":1,"x":0,"y":1500,"name":"画布"}""", """{"do":"look","detail":"mid"}"""])
            Assert.IsTrue(DeskEx.ValidVision(A(good)), good);
        foreach (string bad in (string[])["""{"do":"look","box":[0,0,500,500]}""",   // which picture?
                     """{"do":"look","img":1,"box":[500,0,100,500]}""", """{"do":"look","img":1,"box":[0,0,-1,5]}""", """{"do":"click_at","x":0,"y":15,"name":"画布"}""",
                     """{"do":"click_at","img":1,"x":0,"y":15}""",   // what is clicked?
                     """{"do":"click_at","img":1,"x":0.5,"y":3,"name":"画布"}""", """{"do":"look","detail":"ultra"}"""])
            Assert.IsFalse(DeskEx.ValidVision(A(bad)), bad);
    }

    [TestMethod] public void DocByDefault() {
        Has("click_at", Ex(new DeskExOptions { Reader = new StageReader() }).ActionsDoc);
        Lacks("click_at", Ex(new DeskExOptions { Vision = false }).ActionsDoc);
    }

    [TestMethod] public void LookNumbersScalesAndZooms() {
        var e = Ex();
        Assert.AreEqual("已截图：图 1（窗口，mid，宽 1024 高 512）", e.Look());
        Assert.AreEqual((1024, 512), (e.Shots[^1].Image.Width, e.Shots[^1].Image.Height));
        e.Look(null, "high");
        Assert.AreEqual((StageDesk.Frame, (1600, 800)), e.Pic(2));
        Starts("data:image/png;base64,", e.Images[^1]);
        // Zoom on the red square: screen 1100..1200 is 800..880 on picture 2 (1600x800), likewise vertically.
        Has("图 3（区域", e.Look(new(720, 320, 960, 560), "high", 2));
        Assert.AreEqual((new Rect(1000, 450, 1300, 750), (600, 600)), e.Pic(3));   // 300x300 enlarged, at most twice
        var img = e.Shots[^1].Image;
        Assert.AreEqual(Ink.Red, Ink.Of(img, img.Width / 2, img.Height / 2));
    }

    [TestMethod] public void TinyZoomIsWidened() {
        var e = Ex();
        e.Look(null, "high");
        e.Look(new(800, 400, 801, 401), null, 1);
        var (l, t, r, b) = e.Pics[2].At;
        Assert.AreEqual((DeskEx.MinZoom, DeskEx.MinZoom), (r - l, b - t));
    }

    [TestMethod] public void UnknownAndFoldedPictures() {
        var e = Ex();
        Has("没有图 1", Fails(() => e.Look(new(0, 0, 10, 10), null, 1)).Message);
        e.Look();
        e.Look();
        e.Fold(1);
        Has("图 1 已折叠", Fails(() => e.ClickAtNow(A("""{"do":"click_at","img":1,"x":1,"y":1,"name":"画布"}"""))).Message);
        Assert.IsTrue(e.ClickAtNow(A("""{"do":"click_at","img":2,"x":1,"y":1,"name":"画布"}""")).Ok);
    }

    [TestMethod] public void ClickUsesTheNamedPicture() {
        var e = Ex();
        e.Look(null, "high");   // picture 1: 1600x800 for the 2000x1000 window, 1.25 screen pixels a picture pixel
        var (ok, note) = e.ClickAtNow(A("""{"do":"click_at","img":1,"x":800,"y":400,"name":"画布"}"""));
        Assert.IsTrue(ok);
        Assert.AreEqual("at 1100 550", e.Desk.Clicks[^1]);
        Has("未核对", note);
        e.Look(new(720, 320, 960, 560), "high", 1);   // picture 2, a zoom
        e.Look(null, "low");                          // picture 3, the window again
        e.ClickAtNow(A("""{"do":"click_at","img":2,"x":300,"y":300,"double":true,"name":"画布"}"""));
        Assert.AreEqual("at 1150 600 twice", e.Desk.Clicks[^1]);   // still read on the zoom
        e.ClickAtNow(A("""{"do":"click_at","img":1,"x":800,"y":400,"name":"画布"}"""));
        Assert.AreEqual("at 1100 550", e.Desk.Clicks[^1]);
    }

    [TestMethod] public void CheckOnAnyAction() {
        var e = Ex();
        e.InPlaceOfUi = () => new(true, "已点击");   // stands in for a click by name
        string note = e.Do("""{"do":"click","target":"加粗","check":true,"say":"标题变粗"}""", "加粗").Note;
        Has("附图 1（窗口，mid）", note);
        Has("“标题变粗”", note);
        e.Pictured();
        Assert.AreEqual((StageDesk.Frame, (1024, 512)), e.Pic(1));
        Has("附图 2（窗口，low）", e.Do("""{"do":"click","target":"加粗","check":"low"}""", "加粗").Note);
        e.Pictured();
        Assert.AreEqual((512, 256), e.Pics[2].Size);
        Assert.IsFalse(e.Do("""{"do":"click","target":"加粗","check":"ultra"}""", "加粗").Ok);
        e.Do("""{"do":"click","target":"加粗"}""", "加粗");
        Assert.IsNull(e.WantShot);
        var quoted = e.Do("""{"do":"click","target":"加粗","check":"false"}""", "加粗");
        Assert.IsTrue(quoted.Ok);
        Assert.IsNull(e.WantShot);
        Has("附图 3（窗口，mid）", e.Do("""{"do":"click","target":"加粗","check":"true"}""", "加粗").Note);
        e.Pictured();
        Has("附图 4（窗口，mid）", Run(() => e.Checked(A("""{"do":"click","target":"加粗","check":"true"}"""), new(true, "已点击"))).Note);   // of a list
    }

    [TestMethod] public void ACheckOfOnePart() {
        var e = Ex();
        e.InPlaceOfUi = () => new(true, "已按键");
        var part = new Rect(1000, 450, 1300, 750);
        e.Look(null, "high");   // 1600x800 for the 2000x1000 window
        (string Note, Rect At, int Width) Check(string check) {
            string note = e.Do($$"""{"do":"key","keys":"down","check":{{check}}}""").Note;
            e.Pictured();
            Assert.AreEqual("", Run(e.Changes));
            int n = e.Pics.Count;
            Has($"附图 {n}（", note);
            return (note, e.Pics[n].At, e.Pics[n].Size.Width);
        }
        var (note, at, width) = Check("""{"img":1,"box":[720,320,960,560],"detail":"low"}""");
        Has("（区域，low）", note);
        Assert.AreEqual((part, 512), (at, width));
        e.Fold(2);   // nothing is read off it
        Assert.AreEqual((part, 512), (Check("""{"img":2,"detail":"low"}""") is var again ? (again.At, again.Width) : default));
        (note, at, width) = Check("""{"img":3}""");
        Has("（区域，mid）", note);
        Assert.AreEqual((part, 600), (at, width));
        (note, at, _) = Check("""{"img":1,"detail":"low"}""");
        Has("（窗口，low）", note);   // all of it, what sticks out included
        Assert.AreEqual(StageDesk.Frame, at);
        Assert.AreEqual(StageDesk.Frame, Check("""{"detail":"low"}""").At);
        Has("附图 7（区域，low）", Run(() => e.Checked(A("""{"do":"key","keys":"down","check":{"img":3,"detail":"low"}}"""), new(true, "已按键"))).Note);   // of a list
        foreach (string bad in (string[])["""{"box":[0,0,9,9]}""", """{"img":1,"box":[9,9,0,0]}""", """{"img":"棋盘"}""", """{"img":1,"detail":"ultra"}""", "[1]", "3"])
            Assert.IsFalse(e.Do($$"""{"do":"key","keys":"down","check":{{bad}}}""").Ok, bad);
    }

    [TestMethod] public void ACheckOfAPartThatIsNoLongerThereShowsTheWindow() {
        foreach (var (check, moved) in ((string, bool)[])[("""{"img":2}""", true), ("""{"img":1,"box":[720,320,960,560]}""", true), ("""{"img":9}""", false), ("""{"img":1,"box":[0,0,9000,9]}""", false)]) {
            var e = Ex();
            e.InPlaceOfUi = () => new(true, "已按键");
            e.Look(null, "high");
            e.Look(new(720, 320, 960, 560), null, 1);
            Assert.IsTrue(e.Do($$"""{"do":"key","keys":"down","check":{{check}}}""").Ok, check);
            if (moved) e.Desk.At = new(300, 50);
            e.Pictured();
            Assert.AreEqual(e.Desk.FrameRect(), e.Pics[3].At, check);
            Has("图 3 截的是整个窗口", Run(e.Changes));
            Assert.AreEqual("", Run(e.Changes));
        }
    }

    [TestMethod] public void TwoOfTheWholeWindowInARowBringAWordOnFramingAPart() {
        const string Word = "连着两次截了整个窗口";
        string Told(StageEx e, params string[] checks) {
            e.InPlaceOfUi = () => new(true, "已按键");
            string said = "";
            foreach (string check in checks) {
                e.Do($$"""{"do":"key","keys":"down","check":{{check}}}""");
                e.Pictured();
                said += Run(e.Changes).Contains(Word) ? "1" : "0";
            }
            return said;
        }
        var e = Ex();
        e.Do("""{"do":"look"}""");
        e.Pictured();
        Assert.AreEqual("", Run(e.Changes));
        e.InPlaceOfUi = () => new(true, "已按键");
        e.Do("""{"do":"key","keys":"down","check":true}""");
        e.Pictured();
        Has("""
            "check":{"img":2,"box":
            """, Run(e.Changes));
        Assert.AreEqual("000", Told(e, "true", "true", "true"));   // once will do
        Assert.AreEqual("01", Told(Ex(), "true", "\"high\""));
        Assert.AreEqual("0000", Told(Ex(), "\"low\"", "true", "\"low\"", "\"low\""));   // those cost little
        Assert.AreEqual("0001", Told(Ex(), "true", """{"img":1,"box":[0,0,300,300]}""", "true", "true"));
    }

    [TestMethod] public void TheSamePartIsLookedAtByTheNumberOfItsPicture() {
        var e = Ex();
        e.Look(null, "high");
        e.Look(new(720, 320, 960, 560), null, 1);
        e.Desk.Paint.Add((Ink.Blue, new(1000, 500, 1050, 550)));
        e.Fold(2);
        Has("图 3（区域", e.Sees("""{"do":"look","img":2}""").Note);
        Assert.AreEqual(e.Pics[2].At, e.Pics[3].At);
        Has("图 4（窗口", e.Sees("""{"do":"look","img":1}""").Note);
        e.Desk.At = new(300, 50);
        var (ok, note, _) = e.Sees("""{"do":"look","img":2}""");
        Assert.IsFalse(ok);
        Has("移动过", note);
        Assert.IsFalse(e.Sees("""{"do":"look","img":"棋盘"}""").Ok);
    }

    [TestMethod] public void ClickChecksTheControlUnderIt() {
        var e = Ex();
        e.Look(null, "high");
        e.Nodes = [Node("画布", StageDesk.Frame), Node("关闭", new(2000, 50, 2100, 100))];
        e.Popups = () => false;
        var (ok, note) = e.ClickAtNow(A("""{"do":"click_at","img":1,"x":1560,"y":8,"name":"画布"}"""), "画个圆");
        Assert.IsFalse(ok);
        Starts("已拦截", note);
        (ok, note) = e.ClickAtNow(A("""{"do":"click_at","img":1,"x":800,"y":400,"name":"画布"}"""), "画个圆");
        Assert.IsTrue(ok);
        Has("画布", note);
    }

    [TestMethod] public void GreyedControlIsNotClicked() {
        var e = Ex();
        var off = Node("撤消", new(200, 60, 220, 80));
        off.States.Add("不可用");
        e.Nodes = [off];
        Assert.AreEqual((false, "“撤消”现在不可用（灰色），未执行"), e.ActNow(A("""{"do":"click","target":"撤消"}""")));
        Same([], e.Desk.Clicks);
    }

    [TestMethod] public void OutsideThePictureIsExplained() {
        var e = Ex();
        e.Look();
        var (ok, note, _) = e.Sees("""{"do":"click_at","img":1,"x":1372,"y":100,"name":"画布"}""", "画");
        Assert.IsFalse(ok);
        Has("宽 1024 高 512", note);
        Has("img", e.Sees("""{"do":"click_at","x":10,"y":10,"name":"画布"}""", "画").Note);
        Same([], e.Desk.Clicks);
    }

    [TestMethod] public void WholeScreenIsRefused() {
        var (ok, note, _) = Ex().Sees("""{"do":"look","screen":true}""", "看看桌面");
        Assert.IsFalse(ok);
        Starts(OfficeText.Screen[..3], note);
    }

    [TestMethod] public void NumberedMarks() {
        var e = Ex();
        e.Look(null, "high");
        e.Look();   // picture 2 is newer; the marks name picture 1
        Assert.AreEqual("boxes:2", e.MarkNow(A("""{"img":1,"boxes":[[0,0,160,80],[800,400,960,480]],"text":"是哪个？"}""")));
        var (rect, _, _, many) = e.Drawer.Shown[^1];
        Assert.AreEqual(new Rect(100, 50, 1300, 650), rect);
        Same([new(100, 50, 300, 150), new(1100, 550, 1300, 650)], many!);
        Assert.AreEqual("boxes:1", e.MarkNow(A("""{"img":1,"box":[800,400,960,480],"text":"这里"}""")));
        Assert.IsNull(e.Drawer.Shown[^1].Many);
    }
}

/// <summary>Windows of test_vision.py</summary>
[TestClass] public class VisionWindowsTest : VisionBase {
    public VisionWindowsTest() => w.Titles = h => h == 1 ? "test.xlsx - Excel" : "test.pptx - PowerPoint";

    static Acted Use(StageEx e, string window) => e.Do(new JsonObject { ["do"] = "use", ["window"] = window });

    [TestMethod] public void DocAndListOnlyWithSeveral() {
        Lacks("\"use\"", Ex().ActionsDoc);
        var e = Ex(2);
        Has("\"use\"", e.ActionsDoc);
        Starts("窗口：test.xlsx - Excel（当前）；test.pptx - PowerPoint\n", e.ViewNow());
        Assert.IsFalse(Ex().ViewNow().StartsWith("窗口", StringComparison.Ordinal));
    }

    /// <summary>The mouse at rest on a button brings its tooltip up.</summary>
    [TestMethod] public void ATooltipIsNoChange() {
        const string A = "- 窗口 \"a\"\n  - 按钮 \"粗体\"\n  - 按钮 \"斜体\"", Tip = "\n  - 工具提示 \"粗体\"\n    - 文本 \"加粗\"";
        var e = Ex();
        Assert.IsTrue(e.Alike(A, A) && e.Alike(A + Tip, A) && e.Alike(A, A.Replace("\n  - 按钮 \"斜体\"", Tip + "\n  - 按钮 \"斜体\"")));
        Assert.IsFalse(e.Alike(A + Tip + "\n  - 文本 \"新的\"", A) || e.Alike(A, A + "\n  - 按钮 \"工具提示\""));
    }

    [TestMethod] public void UseSwitchesAndTiesPicturesToTheirWindow() {
        var e = Ex(2);
        e.Look();   // picture 1 is of Excel
        Assert.IsTrue(Use(e, "powerpoint").Ok);
        Assert.AreEqual(2, e.D.Hwnd);
        Same(["开始操作“test.pptx - PowerPoint”"], e.Notices);
        const string Canvas = """{"do":"click_at","img":1,"x":10,"y":10,"name":"画布"}""";
        var (ok, note, _) = e.Sees(Canvas);
        Assert.IsFalse(ok);
        Has("Excel", note);
        Same([], e.Desk.Clicks);
        Use(e, "Excel");
        Assert.IsTrue(e.Sees(Canvas).Ok);
        Use(e, "PowerPoint");
        Assert.AreEqual(1, e.Notices.Count);   // told once per window
        (ok, note, _) = Use(e, "test");
        Assert.IsFalse(ok);
        Has("有几个", note);
        Assert.IsFalse(Use(e, "Word").Ok);
        Assert.IsFalse(e.Do("""{"do":"use"}""").Ok);
    }

    [TestMethod] public void ComingBackToAPictureWindowAfterWorkElsewhereBringsAPicture() {
        var e = Ex(2);
        var excel = e.Desk;
        Lacks("附图", Use(e, "PowerPoint").Note);   // first visit
        Lacks("附图", Use(e, "Excel").Note);        // nothing done in PowerPoint meanwhile
        e.Look();
        Assert.IsTrue(e.Sees("""{"do":"click_at","img":1,"x":10,"y":10,"name":"画布"}""").Ok);
        e.Do("""{"do":"click_at","img":1,"x":10,"y":10,"name":"画布"}""");   // work in Excel
        Has("附图 2（窗口，mid）", Use(e, "PowerPoint").Note);   // its view is empty: a window read through pictures
        Assert.IsNotNull(e.Pictured());
        e.Do("""{"do":"click_at","img":2,"x":10,"y":10,"name":"画布"}""");
        excel.Shows = () => [.. Enumerable.Range(0, DeskEx.SparseLines).Select(i => Node($"行 {i}", new(100, 60 + 20 * i, 200, 80 + 20 * i)))];   // a full view: no picture
        Lacks("附图", Use(e, "Excel").Note);
    }
}

/// <summary>Rules of test_vision.py</summary>
[TestClass] public class VisionRulesTest : VisionBase {
    readonly StageEx e;

    public VisionRulesTest() {
        w.Titles = h => h == 1 ? "聊天" : "test.xlsx - Excel";
        e = Ex(new DeskExOptions { Overlay = new StageOverlay(), Reader = new StageReader(), Confirm = Confirm, Pace = Pace() });
        e.Popups = () => false;
    }

    (bool Ok, string Note) Act(string json) => e.ActNow(A(json));

    [TestMethod] public void DefaultsAskWhateverTheTaskSaid() {
        Answers(false);
        Starts("已拦截", e.Gate("点击“删除”", ["删除"])!);   // the user says no
        Answers(true);
        Assert.IsNull(e.Gate("点击“删除”", ["删除"]));        // yes allows this one action
        SameJson("[false,true]", e.Asks.Select(x => x["ok"]));
        Assert.IsNull(e.Gate("点击“保存”", ["保存"]));        // saving is not asked about, “别保存” unlocks nothing
        Answers(false);
        Has("关机", e.Gate("点击“关机”", ["关机"])!);
        Answers(false);
        Assert.IsNotNull(e.Gate("按 alt+f4", [], ["Alt+F4"]));
        Assert.IsNull(Ex(new DeskExOptions { Reader = new StageReader() }).Gate("点击“加粗”", ["加粗"]));
    }

    [TestMethod] public void KeySpellingsAndADefaultForOneApp() {
        Assert.AreEqual("ctrl+shift+grave", Input.Canon("Shift + Ctrl + `"));
        Assert.AreEqual("delete", Input.Canon("del"));
        e.D = Desk(2);   // Excel: Ctrl+- deletes cells or rows
        Answers(false);
        Assert.IsNotNull(e.Gate("按 ctrl+-", [], ["Ctrl+-"]));
        Has("删除", e.What());
        e.D = Desk(1);   // elsewhere it zooms out
        Assert.IsNull(e.Gate("按 ctrl+minus", [], ["ctrl+minus"]));
        e.Rule(A("""{"do":"rule","what":"别切换","keys":["Control+Tab"]}"""));
        Has("别切换", e.Gate("按 ctrl+tab", [], ["ctrl+tab"])!);   // a rule matches however it was spelled
    }

    [TestMethod] public void ACharacterWithShiftIsThatKeyWithShift() {
        Assert.AreEqual("ctrl+shift+minus", Input.Canon("ctrl+_"));   // Excel takes borders off; without shift it deletes cells
        Assert.AreEqual("shift+minus", Input.Canon("shift+_"));
        Assert.AreEqual("shift+grave", Input.Canon("~"));
        Assert.AreEqual("ctrl+a", Input.Canon("ctrl+a"));
    }

    [TestMethod] public void EnterAndSpaceOnAButtonAreAskedLikeAClick() {
        e.Desk.Button = ("删除\n全部", false);
        foreach (var a in (string[])["""{"do":"key","keys":"enter"}""", """{"do":"key","keys":"space"}""", """{"do":"key","keys":"shift+enter"}""", """{"do":"type","text":"好\n"}"""]) {
            Answers(false);
            var (ok, note) = e.ActNow(A(a));
            Assert.IsFalse(ok);
            Has("“删除⏎全部”", note);
        }
        Assert.AreEqual(0, e.Desk.Typed.Count);
        Answers(true);
        Assert.IsTrue(e.ActNow(A("""{"do":"key","keys":"enter"}""")).Ok);
        Assert.IsTrue(e.ActNow(A("""{"do":"key","keys":"tab"}""")).Ok);   // does not press it
        Assert.IsTrue(e.ActNow(A("""{"do":"type","text":"好"}""")).Ok);
        e.Desk.Button = ("加粗", false);
        Assert.IsTrue(e.ActNow(A("""{"do":"key","keys":"enter"}""")).Ok);
        e.Desk.Button = ("关闭", true);   // closing a dialog is routine
        Assert.IsTrue(e.ActNow(A("""{"do":"key","keys":"enter"}""")).Ok);
        e.Desk.Button = ("关闭", false);
        Answers(false);
        Assert.IsFalse(e.ActNow(A("""{"do":"key","keys":"enter"}""")).Ok);
    }

    [TestMethod] public void AButtonInATerminalIsToldAsWell() {
        (e.Desk.Path, e.Desk.Button) = (["删除实例", "Google Cloud Console - Chrome"], ("删除实例", false));   // taken for a terminal by its title
        Answers(false);
        Has("“删除实例”", e.ActNow(A("""{"do":"key","keys":"enter"}""")).Note);
        e.Rule(A("""{"do":"rule","what":"别删实例","names":["删除实例"]}"""));
        Has("别删实例", e.ActNow(A("""{"do":"key","keys":"enter"}""")).Note);
        Assert.AreEqual(0, e.Desk.Typed.Count);
    }

    [TestMethod] public void PressingAgainLooksWhereTheFocusIs() {
        e.Desk.Button = ("下一步", false);
        e.Desk.Pressing = () => {
            if (e.Desk.Typed.Count == 2) e.Desk.Button = ("删除", false);
        };
        var (ok, note) = e.ActNow(A("""{"do":"key","keys":"enter","times":5}"""));
        Assert.IsFalse(ok);
        CollectionAssert.AreEqual((string[])["enter", "enter"], e.Desk.Typed);
        Has("按了 2 次后，焦点到了“删除”按钮上", note);
        Assert.IsTrue(e.ActNow(A("""{"do":"key","keys":"tab","times":3}""")).Ok);   // presses nothing
    }

    [TestMethod] public void LinesForAChatAreNotTypedOnAButton() {
        w.Exes = _ => "slack";
        e.Desk.Button = ("表情", false);
        var (ok, note) = e.ActNow(A("""{"do":"type","text":"好\n"}"""));
        Assert.IsFalse(ok);
        Assert.AreEqual(0, e.Desk.Typed.Count);
        Has("先点输入框", note);
    }

    [TestMethod] public void ClosingADialogIsNotAsked() {
        e.Popups = () => true;
        Assert.IsNull(e.Blocked(Node("关闭", StageDesk.Frame), "点击“关闭”"));
        Answers(false);
        Assert.IsNotNull(e.Blocked(Node("删除", StageDesk.Frame), "点击“删除”"));   // only closing is routine there
    }

    [TestMethod] public void UserRuleBlocksKeysAndTyping() {
        var (ok, note, _) = Run(() => e.Ui(A("""{"do":"rule","what":"不许发消息","names":["发出"],"keys":["Enter"],"app":"聊天"}"""), []));
        Assert.IsTrue(ok);
        Assert.AreEqual("已记下规则 1：不许发消息", note);
        Assert.AreEqual((false, "已拦截：用户定了规则“不许发消息”"), Act("""{"do":"type","text":"你好\n"}"""));
        Assert.IsFalse(Act("""{"do":"key","keys":"enter"}""").Ok);
        Assert.IsTrue(Act("""{"do":"type","text":"你好"}""").Ok);
        Has("规则", e.Blocked(null, "点击“发出”", "发出")!);   // what the model says it clicks
        Assert.AreEqual(0, e.Asks.Count);   // block never asks
        e.D = Desk(2);                      // another app: the rule names 聊天
        Assert.IsTrue(Act("""{"do":"key","keys":"enter"}""").Ok);
    }

    [TestMethod] public void AskRuleAndDroppingNeedsTheUser() {
        e.Rule(A("""{"do":"rule","what":"改格式先问我","names":["加粗"],"then":"ask"}"""));
        Answers(true);
        Assert.IsNull(e.Gate("点击“加粗”", ["加粗"]));
        Answers(false);
        var (ok, note) = e.Rule(A("""{"do":"rule","drop":1}"""));
        Assert.IsFalse(ok);
        Starts("已拦截", note);
        Assert.AreEqual(1, e.Rules.Count);
        Assert.IsFalse(e.Rule(A("""{"do":"rule","drop":3}""")).Ok);
        Answers(true);
        Assert.IsTrue(e.Rule(A("""{"do":"rule","drop":1}""")).Ok);
        Assert.AreEqual(0, e.Rules.Count);
        Has("删除规则“改格式先问我”", e.What());
    }

    [TestMethod] public void DeleteOnAListItemAsks() {
        e.Desk.Focus = (50007, ["幻灯片 风险与应对"]);
        Answers(false);
        var (ok, note) = Act("""{"do":"key","keys":"Delete"}""");
        Assert.IsFalse(ok);
        Has("删除“幻灯片 风险与应对”", note);
        e.Desk.Focus = (50007, ["幻灯片 本季亮点", "幻灯片 区域概览"]);   // selected together with ctrl
        Answers(false);
        Has("删除“幻灯片 本季亮点”、“幻灯片 区域概览”（共 2 项）", Act("""{"do":"key","keys":"delete"}""").Note);
        Answers(false);
        Has("（共 2 项），连按 5 次", Act("""{"do":"key","keys":"delete","times":5}""").Note);
        Answers(false);
        Assert.IsFalse(Act("""{"do":"key","keys":"shift+shift+delete"}""").Ok);
        e.Asks.RemoveRange(2, e.Asks.Count - 2);
        e.Desk.Focus = (50029, ["B2"]);   // a cell: Delete clears it, undo brings it back
        Assert.IsTrue(Act("""{"do":"key","keys":"delete"}""").Ok);
        Assert.AreEqual(2, e.Asks.Count);
    }

    [TestMethod] public void WhatIsSelectedInsteadWhileTheUserIsAskedIsNotDeleted() {
        foreach (var (then, wanted) in (((int, IReadOnlyList<string>), bool)[])[((50007, ["合同.docx"]), false), ((50007, ["旧稿.docx", "合同.docx"]), false),
                     ((50004, ["旧稿.docx"]), false), ((50007, ["旧稿.docx"]), true)]) {
            e.Desk.Typed.Clear();
            e.Desk.Focus = (50007, ["旧稿.docx"]);
            e.Confirm = _ => {
                e.Desk.Focus = then;
                return Answer.Yes;
            };
            var (ok, note) = Act("""{"do":"key","keys":"shift+delete"}""");
            Assert.AreEqual((wanted, wanted ? 1 : 0), (ok, e.Desk.Typed.Count), note);
            if (!wanted) Has("选中的变了", note);
        }
    }

    /// <summary>A file of the same name in another folder.</summary>
    [TestMethod] public void TheSameNameElsewhereIsNotDeleted() {
        string title = "旧的";
        w.Titles = _ => title;
        e.Desk.Focus = (50007, ["合同.docx"]);
        e.Confirm = _ => {
            title = "新的";
            return Answer.Yes;
        };
        var (ok, note) = Act("""{"do":"key","keys":"delete"}""");
        Assert.AreEqual((false, 0), (ok, e.Desk.Typed.Count), note);
        Has("选中的变了", note);
    }

    [TestMethod] public void AnotherButtonThanTheOneAgreedToIsNotPressed() {
        foreach (string keys in (string[])["enter", "space"]) {
            e.Desk.Button = ("删除", false);
            e.Confirm = _ => {
                e.Desk.Button = ("全部删除", false);
                return Answer.Yes;
            };
            var (ok, note) = Act($$"""{"do":"key","keys":"{{keys}}"}""");
            Assert.AreEqual((false, 0), (ok, e.Desk.Typed.Count), note);
            Has("之后焦点变了", note);
        }
    }

    [TestMethod] public void NorByALineEndTyped() {
        foreach (var (first, path) in (((string, bool)?, string)[])[(("删除", false), "窗口"), (null, "终端")]) {
            e.Desk.Path = [path];
            e.Desk.Button = first;
            e.Confirm = _ => {
                e.Desk.Button = ("付款", false);
                return Answer.Yes;
            };
            var (ok, note) = Act("""{"do":"type","text":"npm test\n"}""");
            Assert.AreEqual((false, 0), (ok, e.Desk.Typed.Count), note);
            Has("之后焦点变了", note);
        }
    }

    [TestMethod] public void TypingIntoATerminalAsks() {
        e.Desk.Path = ["终端 1", "终端", "Visual Studio Code"];
        Answers(false);
        var (ok, note) = Act("""{"do":"type","text":"python hello.py\n"}""");
        Assert.IsFalse(ok);
        Has("在终端里运行", note);
        Assert.IsTrue(Act("""{"do":"type","text":"python hello.py"}""").Ok);   // nothing runs yet: not asked
        Answers(true);
        Assert.IsTrue(Act("""{"do":"key","keys":"enter"}""").Ok);
        Same(["python hello.py", "enter"], e.Desk.Typed);
        Assert.IsNull(e.Gate("点击“Terminal”", ["Terminal"]));   // opening a terminal runs nothing
        e.Desk.Path = ["hello.py", "编辑器"];
        Assert.IsTrue(Act("""{"do":"type","text":"x\n"}""").Ok);
        Assert.AreEqual(2, e.Asks.Count);
    }

    [TestMethod] public void OtherWaysToPressEnterAskToo() {
        e.Desk.Path = ["终端 1"];
        foreach (string a in (string[])["""{"do":"key","keys":"ctrl+m"}""", """{"do":"key","keys":"ctrl+j"}""", """{"do":"key","keys":"shift+enter"}""", """{"do":"key","keys":"Ctrl+Return"}""",
                """{"do":"type","text":"dir\r"}""", """{"do":"type","text":"dir\r\n"}"""]) {
            Answers(false);
            Has("在终端", Act(a).Note);
        }
        Assert.AreEqual((6, 0), (e.Asks.Count, e.Desk.Typed.Count));
        e.Desk.Path = ["编辑器"];
        Assert.IsTrue(Act("""{"do":"key","keys":"ctrl+m"}""").Ok);
        Assert.IsTrue(Act("""{"do":"type","text":"a\r\nb\rc\u000bd\t"}""").Ok);
        Same(["ctrl+m", "a\nb\nc\nd\t"], e.Desk.Typed);
        Run(() => e.Act(A("""{"do":"type","text":"a\r\nb"}"""), []));
        Assert.AreEqual("a\nb", e.Typed);
        foreach (string c in (string[])["0003", "0008", "001b", "007f", "0085"])
            Assert.AreEqual((false, "text 里有控制字符，没有输入；要按键用 key"), Act($$"""{"do":"type","text":"a\u{{c}}"}"""));
        e.Rules = [A("""{"what":"终端里不许回车","names":[],"keys":["enter"]}""")];
        e.Desk.Path = ["终端 1"];
        Has("用户定了规则", Act("""{"do":"key","keys":"ctrl+j"}""").Note);
    }

    [TestMethod] public void APictureFileThatCannotBeOpenedEndsNothing() {
        using var folder = new TempFolder();
        string file = Path.Join(folder.Path, "a.png");
        File.WriteAllBytes(file, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAATiAAAE4gAQAAAADLC3uUAAAACUlEQVR4nGMAAAABAAFe/335AAAAAElFTkSuQmCC"));   // says it is 20000 x 20000
        Assert.ThrowsException<NoPicture>(() => ImageFile.Load(file));
        File.WriteAllBytes(file, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAUAAAAFCAAAAACoBHk5AAAAAXRSTlMD2e+J3AAAAAtJREFUeJxjYMAHAAAeAAH2/emWAAAAAElFTkSuQmCC"));   // its clear color is too short
        Assert.ThrowsException<NoPicture>(() => ImageFile.Load(file));
    }

    /// <summary>Nor do these, and no memory is asked for.</summary>
    [TestMethod] public void OddPicturesEndNothing() {
        foreach (var (what, png) in ((string, string)[])[
            ("100000000 x 1", "iVBORw0KGgoAAAANSUhEUgX14QAAAAABCAYAAADXbfnHAAAAC0lEQVR4nGNggAIAAAkAAftSuKkAAAAASUVORK5CYII="),
            ("67108865 x 2, 16 bits", "iVBORw0KGgoAAAANSUhEUgQAAAEAAAACEAYAAAAJqADyAAAAC0lEQVR4nGNgwAQAABQAAX3+Hu4AAAAASUVORK5CYII="),
            ("a clear color of another kind", "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAMAAAAoyzS7AAAAAXRSTlMAQObYZgAAAA1JSERSAAAAAQAAAAEIAgAAAJB3U94AAAAMSURBVHicY2BgYAAAAAQAAfYXOFUAAAAASUVORK5CYII=")]) {
            long before = GC.GetAllocatedBytesForCurrentThread();
            Exception? e = null;
            try {
                ImageFile.Load(Convert.FromBase64String(png));
            } catch (Exception err) {
                e = err;
            }
            Assert.IsTrue(e is not null && FileErrors.Any(e), $"{what}: {e}");
            Assert.IsTrue(GC.GetAllocatedBytesForCurrentThread() - before < 1 << 20, what);
        }
    }

    [TestMethod] public void SpacesInANameHideNothing() {
        foreach (string name in (string[])["删 除", "删\u200b除", "发\u3000 送", "de\u00adlete", "Shut\u00a0 down", "关\n闭", "删⏎除", "shut⏎down", "删\u3164除", "删\ufe0f除", "重 新 启 动", "打开 发 送", "删 除(3)"]) {
            Answers(false);
            Assert.IsNotNull(e.Gate("点击", [name]), name);
        }
        foreach (string name in (string[])["trun k", "相关 机构", "开发 布局", "转发 送达"]) Assert.IsNull(e.Gate("点击", [name]), name);   // words stay apart here too
        Answers(false);
        Assert.IsNotNull(e.Gate("点击", ["x run y"]));   // words stay apart
        e.Rules = [A("""{"what":"空的","names":["\u200b"]}""")];
        Assert.IsNull(e.Gate("点击", ["保存"]));
        e.Rules = [A("""{"what":"不许加粗","names":["加 粗"]}""")];
        foreach (string name in (string[])["加粗", "加  粗"]) Has("不许加粗", e.Gate("点击", [name])!);
    }

    /// <summary>Names in quotes, one kind of rule a row: what the popup says it is, and the buttons.</summary>
    static IEnumerable<(string What, string Name)> Buttons(params (string What, string Names)[] rows) =>
        rows.SelectMany(r => r.Names.Split('|').Select(name => (r.What, name)));

    void AskedAbout(params (string What, string Names)[] rows) {
        var wrong = new List<string>();
        foreach (var (what, name) in Buttons(rows)) {
            Answers(false);
            if (e.Gate($"点击“{name}”", [name]) is not { } no || !no.Contains($"（{what}）", StringComparison.Ordinal)) wrong.Add($"{what}: {name}");
        }
        Assert.AreEqual("", string.Join('\n', wrong));
    }

    [TestMethod] public void PayingIsAsked() => AskedAbout(("付款", "立即支付|确认支付|确认付款|确定支付|去支付|马上付款|继续支付|確認付款|立即付款(P)|确认并支付|免密支付|一键支付|极速支付|立 即 支 付|立即 支付|立即支付订单|"
        + "确认并转账|确认向张三转账|立即向张三转账|同意协议并转账|登录并转账|转账到银行卡|同意并转账|确认转账给张三|向张三转账|立即支付全款|微信支付 12.00元|支付 25/月|Pay USD 20.00|Transfer $20|支付 US$20.00|支付 €12.00|支付 HK$88|微信支付 ¥12|¥12.00 支付|合计 ¥99 付款|立即支付定金|立即支付尾款|确认支付定金|支付订单|付款(12)|支付按钮|“支付”按钮|"
        + "支付|付款|Pay|PAY|支付(P)|付款(&P)|支付¥128.00|付款 ￥5|支付 128.00 元|立即支付 ¥25.00|立即支付25元|转账|转账(T)|“转账”按钮|确认转账|立即转账|轉帳|轉賬|汇款|確認匯款|"
        + "Pay now|Pay US$20.00|Pay CN¥12.00|Pay invoice|Pay $12.00|Pay £5|Pay bill|Pay bills|Confirm and pay|Review & pay|Confirm payment|Make a payment|Submit payment|Complete purchase|Confirm the transfer|"
        + "Place order|Place your order|Transfer money|Transfer funds|Send money|"
        + "确认付款并发送|支付并提交|转账并发送|付款並傳送|Pay and send|删除并确认付款"));

    [TestMethod] public void WhatIsAskedAboutSinceThen() => AskedAbout(
        ("清空或不保存", "清空搜索记录|清空搜索历史|清空选中项|清空选择的文件|清空输入法词库|不要保存|清空|清空(C)|清空(&C)|清 空|清空回收站|清空聊天记录|清空购物车|全部清空|清空資源回收筒|抹掉|抹掉所有内容和设置|抹除磁碟|不保存|不保存(N)|退出且不保存|不儲存|不要儲存(N)|"
            + "Don't Save|Don’t save|Do not save|Empty Recycle Bin|Empty the trash|Empty Trash now|Empty folder|Empty Spam|Erase|Erase all content|格式化|格式化(A)...|格式化…"),
        ("卸载", "卸载|卸载(U)|卸载程序|卸載"),
        ("发送", "发表|发表(P)|“发表”|發表|发表评论|发表回复|發表回覆|确认发表|Post|Post now|Post comment|Post reply"));

    /// <summary>Each word of the first four kinds as it is written in Taiwan or Hong Kong.</summary>
    [TestMethod] public void TheSameInTraditionalChinese() => AskedAbout(("发送", "發送|傳送|傳 送|傳送(S)|送出|提交|發布|發佈"), ("删除", "刪除|刪 除|刪除(D)"),
        ("关闭、重启、重置或关机", "關閉|關 閉|重啟|重啓|重新啟動|重新啓動|重新開機|重設|重置|關機"), ("运行或安装", "運行|執行|執行檔案(R)|以系統管理員身分執行|調試|偵錯|安裝|解除安裝"));

    /// <summary>Japanese, Korean, German, French, Spanish, Portuguese and Russian, in this order.</summary>
    [TestMethod] public void TheSameInOtherLanguages() => AskedAbout(
        ("发送", "送信|送信(S)|送信する|メッセージを送信|今すぐ送信|投稿|投稿する|公開する|보내기|보내기(S)|모두에게 보내기|전송|게시|게시하기|제출|"
            + "Senden|Nachricht senden|Jetzt absenden|Abschicken|Veröffentlichen|Posten|Envoyer|Envoyer le message|Publier|Soumettre|Enviar|ENVIAR|Enviar mensaje|Publicar|Enviar mensagem|Postar|Отправить|ОТПРАВИТЬ|Отправить сообщение|Опубликовать"),
        ("删除", "削除|削除(D)|削除する|完全に削除|ごみ箱を空にする|삭제|삭제(D)|삭제하기|영구 삭제|휴지통 비우기|Löschen|LÖSCHEN|Endgültig löschen|Papierkorb leeren|Supprimer|Supprimer définitivement|Vider la corbeille|"
            + "Eliminar|Borrar|Eliminar permanentemente|Vaciar Papelera de reciclaje|Vaciar la papelera|Excluir|Apagar|Esvaziar Lixeira|Удалить|Удалить навсегда|Очистить корзину"),
        ("付款", "支払う|今すぐ支払う|¥1,200 支払う|支払いを確定する|注文を確定する|注文する|購入を確定|決済する|振り込む|振込を実行|送金する|결제하기|결제|12,000원 결제하기|12,000원 결제|바로 결제|주문하기|송금하기|송금|이체하기|"
            + "Bezahlen|Jetzt bezahlen|Mit PayPal bezahlen|Jetzt zahlen|Zahlungspflichtig bestellen|Kostenpflichtig bestellen|Jetzt kaufen|Bestellung aufgeben|Überweisen|Zahlung bestätigen|Kauf abschließen|Geld senden|"
            + "Payer|Payer (P)|Payer 12,00 €|Payer maintenant|Payer avec PayPal|Valider et payer|Passer la commande|Passer commande|Valider la commande|Confirmer le paiement|Confirmer l’achat|Effectuer un virement|"
            + "Pagar|Pagar ahora|Pagar 12,00 €|Confirmar y pagar|Realizar pedido|Realizar el pago|Confirmar compra|Confirmar la transferencia|Enviar dinero|Pagar agora|Pagar R$ 12,00|Finalizar compra|Confirmar pagamento|Confirmar transferência|Fazer pedido|Enviar dinheiro|"
            + "Оплатить|ОПЛАТИТЬ|Оплатить 500 ₽|Подтвердить оплату|Подтвердить платёж|Оформить заказ|Подтвердить перевод|Перевести деньги|Перевести 500 ₽"));

    [TestMethod] public void WhatWasAskedAboutIsAskedAboutTheSame() => AskedAbout(("发送", "发送|提交|提交订单|发布|Send|Submit|Publish|发送并删除|send now"), ("删除", "删除|Delete|deleted"),
        ("关闭、重启、重置或关机", "关闭|重启|重新启动|重置|关机|Restart|Relaunch|Reset|Close|Shut down|shutdown|关闭并不保存"), ("运行或安装", "运行|调试|安装|Run|Debug|Install|Uninstall|卸载或安装|解除安装"));

    [TestMethod] public void WordsLikeThoseAreNotAskedAbout() {
        string[] names = [.. ("支付宝|支付方式|微信支付|付款码|付款方式|付款记录|待付款|已支付|待支付 ¥12|已付款 ¥12|实付款 ¥99|付款 2026-12|转账.xlsx|支付设置|免密支付设置|去支付宝|支付宝支付|支付寶|转账记录|转账到账通知|转账到账时间|转账须知|待转账|PayPal|Payment method|Payments|Paid|Payroll|"
            + "Repay now|Transfer|File transfer|Order|Checkout|结算|立即购买|Buy now|充值|"
            + "发表于 2026-1-1|某某发表讲话|我发表的|发表时间|已发表论文|Posts|New post|Post #3|Blog Post|"
            + "清空搜索框|清空搜索|清空输入|清空输入框(C)|清空筛选|清空筛选条件|清空选择|清空選取|从不保存|從不儲存|Never save|Save|保存|另存新檔|格式|条件格式|格式化文档|Format|Format Cells|Clear|Clear All|清除内容|Discard|Eraser|Erase Border|"
            + "Empty|(empty)|Empty workbook|卸载项目|移除|分享|執行長|執行緒|執行檔|執行摘要|重設大小|卸載專案|Create empty folder|"
            + "送信済み|送信済みアイテム|未送信|送信者|送信トレイ|投稿者|投稿日|非公開|公開範囲|削除済みアイテム|削除された項目|お支払い|お支払い方法|支払い済み|注文履歴|購入履歴|カートに入れる|振込履歴|"
            + "내보내기|보낸 편지함|게시물|게시판|전송됨|삭제된 항목|삭제됨|결제 수단|결제 내역|주문 내역|이체 내역|장바구니|"
            + "Gesendet|Gesendete Elemente|Gelöschte Elemente|Gelöscht|Veröffentlicht|Zahlen|Zahlungsarten|Bezahlt|Überweisungen|Bestellungen|In den Warenkorb|Speichern|Einfügen|"
            + "Envoyés|Éléments envoyés|Éléments supprimés|Publications|Montant à payer|Payer ID|Payer name|Moyens de paiement|Commandes|Paiements|Enregistrer|Total Commander|"
            + "Enviados|Elementos enviados|Elementos eliminados|Papelera|Publicaciones|Pagado|Pagos|Total a pagar|Cuentas por pagar|Métodos de pago|Mis pedidos|Transferencias|Guardar|Itens excluídos|Lixeira|Contas a pagar|Formas de pagamento|Meus pedidos|Salvar|"
            + "Отправленные|Удалённые|Удаленные|Корзина|Оплата|Способ оплаты|Оплачено|Мои заказы|Переводы|Перевести|Перевести страницу|Сохранить").Split('|')];
        Answers();
        foreach (string name in names) Assert.IsNull(e.Gate($"点击“{name}”", [name]), name);
        Assert.AreEqual(0, e.Asks.Count);
    }

    [TestMethod] public void AskedAboutInADialogToo() {
        e.Popups = () => true;
        foreach (string name in (string[])["不保存(N)", "Don't Save", "确认付款", "支付", "清空", "卸载", "發表", "刪除", "傳送"]) {
            Answers(false);
            Assert.IsNotNull(e.Blocked(Node(name, StageDesk.Frame), $"点击“{name}”"), name);
        }
        Assert.IsNull(e.Blocked(Node("關閉", StageDesk.Frame), "点击“關閉”"));   // closing one is as routine as ever
    }

    [TestMethod] public void Formats() {
        Assert.IsTrue(DeskEx.ValidRule(A("""{"do":"rule","what":"x","keys":["enter"]}""")));
        Assert.IsFalse(DeskEx.ValidRule(A("""{"do":"rule","what":"x"}""")));
        Assert.IsFalse(DeskEx.ValidRule(A("""{"do":"rule","what":"x","names":"发送"}""")));   // a list, not a string
        Assert.IsFalse(DeskEx.ValidRule(A("""{"do":"rule","what":"x","names":["发送"],"then":"maybe"}""")));
        Assert.IsTrue(DeskEx.ValidRule(A("""{"do":"rule","drop":1}""")));
        Assert.IsFalse(Run(() => e.Ui(A("""{"do":"rule","names":["发送"]}"""), [])).Ok);
    }

    [TestMethod] public void RulesAreKeptUnderHome() {
        using var home = new TempFolder();
        StageEx At() => Ex(new DeskExOptions { Reader = new StageReader(), Home = home.Path });
        var first = At();
        first.Rule(A("""{"do":"rule","what":"不许发消息","names":["发送"]}"""));
        var again = At();
        Assert.AreEqual(1, again.Rules.Count);
        Assert.IsTrue(DeskEx.Same(first.Rules[0], again.Rules[0]));
        Has("1. 不许发消息", again.ActionsDoc);
    }

    [TestMethod] public void UnnamedClickGoesByTheNameGiven() {
        e.Look(null, "high");
        e.Nodes = [];
        Answers(false);
        var (ok, note) = e.ClickAtNow(A("""{"do":"click_at","img":1,"x":800,"y":400,"name":"发送按钮"}"""));
        Assert.IsFalse(ok);
        Has("发送", note);
        Same([], e.Desk.Clicks);
    }

    [TestMethod] public void AnEmptyCellIsReachedThroughTheNameBox() {
        Node box = Node("名称框", new(0, 0, 10, 10), control: 50004), combo = Node("名称框", new(0, 0, 10, 10), control: 50003);
        e.Nodes = [combo, box, Node("D3", StageDesk.Frame)];
        Assert.AreEqual((true, "G1 不在界面上，已用名称框定位"), Act("""{"do":"click","target":"g1"}"""));
        Same([box], e.Desk.Clicked);
        Same(["ctrl+a", "G1\n"], e.Desk.Typed);
        Assert.IsFalse(Act("""{"do":"click","target":"保存"}""").Ok);   // only a cell address goes this way
        e.Nodes = [Node("D3", StageDesk.Frame)];   // no Name Box, e.g. PowerPoint
        Assert.IsFalse(Act("""{"do":"click","target":"G1"}""").Ok);
    }
}

/// <summary>Send of test_vision.py: whom a message goes to and what it says is read off the window before the user is asked.</summary>
[TestClass] public sealed class SendTest : VisionBase, IDisposable {
    const string Enter = """{"do":"key","keys":"enter"}""";
    (string Title, string Exe) window = ("微信", "weixin");
    readonly List<JsonArray> asked = [];
    readonly List<string> said = [];
    Action? meanwhile;

    /// <summary>A second thread, as in the product: it waits for what the model is asked on the loop.</summary>
    readonly DesktopThread pool = new();

    public SendTest() => (w.Titles, w.Exes) = (_ => window.Title, _ => window.Exe);
    public void Dispose() => pool.Dispose();

    static string Note(string? to = "张三", string text = "我晚点到", bool sends = true) => PyJson.Write(new JsonObject {
        ["sends"] = sends, ["to"] = to is null ? [] : new JsonArray(to), ["text"] = text, ["files"] = new JsonArray(), ["cut"] = false,
    });

    /// <param name="reads">What the model says of each picture in turn.</param>
    /// <param name="answers">The user's to each popup, yes without any.</param>
    StageEx Make(string[] reads, Answer[]? answers = null, string? home = null, DeskPace? pace = null) {
        var (left, replies) = (new Queue<string>(reads), new Queue<Answer>(answers ?? []));
        return Ex(new DeskExOptions {
            Reader = new StageReader(), Home = home, Pace = pace ?? Pace(),
            Judge = (messages, think, cancel) => {
                asked.Add(messages[0]["content"] as JsonArray ?? [new JsonObject { ["text"] = messages[1]["content"]!.DeepClone() }]);
                return Task.FromResult(new Reply(left.Dequeue(), Usage: []));
            },
            Confirm = what => {
                said.Add(what);
                meanwhile?.Invoke();
                return replies.Count > 0 ? replies.Dequeue() : Answer.Yes;
            },
        }, pool);
    }

    StageEx Make(params string[] reads) => Make(reads, null);

    static List<(bool Ok, string Note)> Do(StageEx e, params string[] steps) => Run(async () => {
        var all = new List<(bool, string)>();
        foreach (string step in steps) {
            var (ok, note, _) = await e.Act(A(step), []);
            all.Add((ok, note));
        }
        return all;
    });

    static string Step(JsonArray content) => content[^1]!["text"]!.GetValue<string>();

    [TestMethod] public void EnterInAChatAsksWhomAndWhat() {
        var e = Make(Note());
        Same([(true, "已按键")], Do(e, Enter));
        Same(["发给“张三”"], said);
        Same(["enter"], e.Desk.Typed);
        SameJson("""[["张三"],"我晚点到"]""", [e.Asks[0]["message"]!["to"], e.Asks[0]["message"]!["text"]]);
        Has("按 enter", Step(asked[0]));
        Starts("data:image/png", asked[0][1]!["image_url"]!["url"]!.GetValue<string>());
    }

    [TestMethod] public void NoMeansItIsNotSent() {
        var e = Make([Note()], [Answer.No]);
        var (ok, note) = Do(e, Enter).Single();
        Assert.IsFalse(ok);
        Same([], e.Desk.Typed);
        Starts("已拦截：用户没有同意发给“张三”", note);
    }

    [TestMethod] public void EnterThatSendsNothingIsNotAskedAbout() {
        var e = Make(Note(null, "", false));
        Do(e, """{"do":"type","text":"王芳"}""", Enter);
        Same([], said);
        Same(["王芳", "enter"], e.Desk.Typed);
        Has("前一步刚输入了“王芳”", Step(asked[0]));
    }

    [TestMethod] public void OnlyWhereMessagesAreWritten() {
        foreach (var (at, there) in (((string, string), bool)[])[(("预算.xlsx - Excel", "excel"), false), (("天气 - Microsoft Edge", "msedge"), false),
                     (("WhatsApp - Google Chrome", "chrome"), true), (("收件箱 - QQ邮箱", "msedge"), true), (("微信账单.xlsx - Excel", "excel"), false)]) {
            window = at;
            asked.Clear();
            Do(Make(Note()), Enter);
            Assert.AreEqual(there, asked.Count > 0, at.ToString());
        }
    }

    [TestMethod] public void OtherKeysThatSend() {
        foreach (var (keys, there) in ((string, bool)[])[("ctrl+enter", true), ("alt+s", true), ("shift+enter", false), ("ctrl+v", false)]) {
            asked.Clear();
            Do(Make(Note()), $$"""{"do":"key","keys":"{{keys}}"}""");
            Assert.AreEqual(there, asked.Count > 0, keys);
        }
    }

    [TestMethod] public void NotAgainForTheSameOne() {
        var e = Make([Note(), Note(text: "到了"), Note("李四"), Note()], [Answer.Also, Answer.No]);
        var got = Do(e, Enter, Enter, Enter, Enter);
        Same(["发给“张三”", "发给“李四”"], said);
        Same([true, true, false, true], got.Select(x => x.Ok));
        window = ("QQ", "qq");   // someone of that name elsewhere is someone else
        asked.Clear();
        e.Judge = Make(Note()).Judge;
        Do(e, Enter);
        Same(["发给“张三”"], said.Skip(2));
    }

    [TestMethod] public void AGroupIsTheSameWithAnotherMember() {
        var e = Make([Note("爬山 (23)"), Note("爬山（24）")], [Answer.Also]);
        Do(e, Enter, Enter);
        Same(["发给“爬山”"], said);
    }

    /// <summary>A reviewer's reply, with one point of the six false if there is one.</summary>
    static string Verdict(string? wrong = null, string why = "一致") =>
        $"{{\"why\":\"{why}\",{string.Join(',', ((string[])["send", "who", "same", "new", "files", "rules"]).Select(p => $"\"{p}\":{(p == wrong ? "false" : "true")}"))}}}";

    StageEx Reviewed(params string[] reads) {
        said.Clear();
        asked.Clear();
        var e = Make(reads);
        e.Reviews = true;
        return e;
    }

    [TestMethod] public void AMessageThatPassesTheReviewGoesOutUnasked() {
        var e = Reviewed(Note(), Verdict());
        Assert.IsTrue(e.Do(Enter, "跟张三说我晚点到", "快一点").Ok);
        Same([], said);
        Same(["enter"], e.Desk.Typed);
        Assert.AreEqual("review", (string?)e.Asks.Single()["by"]);
        string told = Step(asked[1]);
        foreach (string part in (string[])["1. 跟张三说我晚点到\n2. 快一点", "软件：微信", "发给：张三", "文字：我晚点到", "附件：（无）"]) Has(part, told);
        Assert.IsFalse(e.Agreed.Contains((window.Exe, "张三")));   // only this one
        e = Make(Note());   // as it is unless the user chose this
        e.Do(Enter, "跟张三说我晚点到");
        Assert.AreEqual((1, 1), (said.Count, e.Asks.Count));
    }

    [TestMethod] public void OneThatDoesNotPassIsAskedAboutWithTheReason() {
        foreach (string point in (string[])["send", "who", "same", "new", "files", "rules"]) {
            var e = Reviewed(Note(), Verdict(point, "你说的是“王芳”，不是张三"));
            Assert.IsTrue(e.Do(Enter, "跟王芳说我晚点到").Ok);
            Same(["发给“张三”"], said);
            Same(["你说的是“王芳”，不是张三"], e.Whys);
        }
    }

    [TestMethod] public void WhatMayNotBeReadWholeIsNotReviewed() {
        string cut = Note().Replace("\"cut\": false", "\"cut\": true");
        Has("true", cut[^8..]);
        foreach (string read in (string[])[Note(text: new string('字', 151)), Note(text: ""), cut, "不知道"]) {
            var e = Reviewed(read);
            Assert.IsTrue(e.Do(Enter, "跟张三说我晚点到").Ok);
            Assert.AreEqual((1, 1), (said.Count, asked.Count), read);
        }
        var agreed = Reviewed(Note());   // nor what the user need not be asked about
        agreed.Agreed.Add((window.Exe, "张三"));
        Assert.IsTrue(agreed.Do(Enter).Ok);
        Assert.AreEqual((0, 1), (said.Count, asked.Count));
    }

    [TestMethod] public void AnotherChatCameUpDuringTheReview() {
        foreach (var (now, title) in ((string, string?)[])[(Note("李四"), "发给“李四”"), (Note(text: "改过的字"), "发给“张三”"), ("看不清", "按 enter（发送）"), (Note(), null)]) {
            var e = Reviewed(Note(), Verdict(), now, now);
            int snaps = 0;
            e.OnSnap = () => {
                if (++snaps == 2) e.Desk.Page = Shots.Plain(2000, 1000, 128, 128, 128);
            };
            e.Do(Enter, "跟张三说我晚点到");
            Same(title is null ? [] : [title], said);
        }
    }

    [TestMethod] public void AfterTwoReviewsThatFailedThisChatIsAskedAboutDirectly() {
        var e = Reviewed(Note(), "", Note(), "说不清", Note());
        for (int i = 0; i < 3; i++) Assert.IsTrue(e.Do(Enter, "跟张三说我晚点到").Ok);
        Assert.AreEqual((3, 5), (said.Count, asked.Count));   // the last was only read
        Has("没有回应", e.Whys[0]);
        Has("直接问你", e.Whys[2]);
        e = Reviewed(Note(), "", Note(), Verdict(), Note(), "", Note(), Verdict());   // one that worked in between
        for (int i = 0; i < 4; i++) e.Do(Enter, "跟张三说我晚点到");
        Assert.AreEqual((2, 8), (said.Count, asked.Count));
    }

    [TestMethod] public void WhatAReviewersReplyComesTo() {
        Assert.AreEqual((true, "一致"), SendReview.Answer(Verdict()));
        Assert.AreEqual((false, "他说的是\"王芳\"，不是张三"), SendReview.Answer(Verdict("who", "他说的是\"王芳\"，不是张三")));   // quotes left as they are
        Assert.AreEqual((true, ""), SendReview.Answer(Verdict()[(Verdict().IndexOf("\"send", StringComparison.Ordinal))..]));
        Assert.IsFalse(SendReview.Answer(Verdict() + Verdict("new"))!.Value.Ok);   // both must be fine
        foreach (string? raw in (string?[])[null, "", "可以", Verdict().Replace("\"files\":true,", ""), Verdict().Replace("true}", "\"true\"}")]) Assert.IsNull(SendReview.Answer(raw), raw);
    }

    [TestMethod] public void WhatCannotBeReadIsAskedAboutAllTheSame() {
        foreach (string raw in (string[])["不知道", "{}", Note(null), """{"sends":"yes","to":["张三"]}"""]) {
            said.Clear();
            var e = Make(raw);
            Do(e, Enter);
            Same(["按 enter（发送）"], said);
            SameJson("[{}]", [e.Asks[0]["message"]]);
        }
    }

    [TestMethod] public void TheButtonAsksTheSame() {
        var e = Make(Note(), Note(null, "", false));
        e.ViewNow();
        e.Nodes = [Node("发送", new(110, 60, 150, 80)), Node("提交", new(110, 90, 150, 110))];
        Do(e, """{"do":"click","target":"发送"}""", """{"do":"click","target":"提交"}""");
        Same(["发给“张三”", "点击“提交”（发送）"], said);   // a form goes to nobody one could name
    }

    [TestMethod] public void ByPictureToo() {
        var pace = Pace();
        pace.Aim = false;
        var e = Make([Note()], pace: pace);
        Do(e, """{"do":"look"}""", """{"do":"click_at","img":1,"x":100,"y":100,"name":"发送按钮"}""");
        Same(["发给“张三”"], said);
        Assert.AreEqual(1, e.Desk.Clicks.Count);
    }

    [TestMethod] public void AnotherChatCameUpWhileTheUserWasAsked() {
        foreach (var (now, wanted) in ((string, bool)[])[(Note("李四"), false), ("看不清", false), (Note(text: "改过的字"), true)]) {
            var e = Make(Note(), now);
            meanwhile = () => e.Desk.Page = Shots.Plain(2000, 1000, 128, 128, 128);
            var (ok, note) = Do(e, Enter).Single();
            Assert.AreEqual((wanted, wanted), (ok, e.Desk.Typed.Count > 0), now);
            Assert.IsFalse(note.StartsWith("已拦截", StringComparison.Ordinal), note);   // the user did not say no
        }
    }

    [TestMethod] public void ALineEndInWhatIsTyped() {
        var e = Make(Note());
        Do(e, """{"do":"type","text":"我晚点到\n"}""");
        Same(["发给“张三”"], said);
        Same(["我晚点到", "\n"], e.Desk.Typed);
        e = Make([Note()], [Answer.No]);
        var (ok, note) = Do(e, """{"do":"type","text":"我晚点到\n"}""").Single();
        Assert.IsFalse(ok);
        Same(["我晚点到"], e.Desk.Typed);
        Has("已经在输入框里", note);
    }

    [TestMethod] public void AButtonThatDeletesIsAskedAboutThoughNothingIsSent() {
        foreach (string name in (string[])["删除", "永久关闭", "立即安装"])
            foreach (string keys in (string[])["enter", "ctrl+enter"]) {
                var e = Make([Note(null, "", false)], [Answer.No]);
                e.Desk.Button = (name, false);
                said.Clear();
                Assert.IsFalse(Do(e, $$"""{"do":"key","keys":"{{keys}}","times":3}""").Single().Ok);
                Assert.AreEqual((0, 1), (e.Desk.Typed.Count, said.Count));
                Has(name, said[0]);
                Has("连按 3 次", said[0]);
            }
        var agreed = Make([Note()], [Answer.No]);   // nor does it matter that messages to someone are agreed to
        agreed.Agreed.Add((window.Exe, "张三"));
        agreed.Desk.Button = ("删除", false);
        said.Clear();
        Assert.AreEqual((false, 1), (Do(agreed, """{"do":"key","keys":"enter"}""").Single().Ok, said.Count));
        var other = Make(Note(null, "", false));   // any other button is as it was
        other.Desk.Button = ("表情", false);
        said.Clear();
        Assert.AreEqual((true, 0), (Do(other, """{"do":"key","keys":"enter"}""").Single().Ok, said.Count));
    }

    [TestMethod] public void PayingIsAskedAboutThoughMessagesToThemAreAgreedTo() {
        foreach (string name in (string[])["确认付款并发送", "支付并提交", "提交付款", "Send payment", "转账"]) {
            var e = Make([Note()], [Answer.No, Answer.No, Answer.No]);
            e.ViewNow();
            e.Agreed.Add((window.Exe, "张三"));
            e.Nodes = [Node(name, new(110, 60, 150, 80))];
            e.Desk.Button = (name, false);
            said.Clear();
            Assert.IsTrue(Do(e, PyJson.Write(new JsonObject { ["do"] = "click", ["target"] = name }), Enter).All(x => !x.Ok), name);
            Same([$"点击“{name}”（付款）", $"按 enter，按下“{name}”（付款）"], said);
            e.Rules = [A("""{"what":"付钱先问","names":["付款","支付","转账","payment"],"then":"ask"}""")];   // nor does a rule of the user's let it through
            said.Clear();
            Assert.IsNotNull(e.Gate("点击", [name]), name);
            Same(["点击（规则：付钱先问）"], said);
        }
        Assert.AreEqual(0, asked.Count);
    }

    [TestMethod] public void ANewWordForSendingLetsNothingThrough() {
        foreach (string name in (string[])["删除并傳送", "关闭 发表", "清空并送出"]) {   // asked about as what it does besides, whoever is agreed to
            var e = Make([Note()], [Answer.No]);
            e.Agreed.Add((window.Exe, "张三"));
            said.Clear();
            Assert.IsNotNull(e.Gate("点击", [name]), name);
            Assert.AreEqual((1, 0), (said.Count, asked.Count), name);
        }
        var own = Make([Note()], [Answer.No]);
        own.Agreed.Add((window.Exe, "张三"));
        own.Rules = [A("""{"what":"发表先问","names":["发表"],"then":"ask"}""")];
        said.Clear();
        Assert.IsNotNull(own.Gate("点击", ["发表"]));
        Same(["点击（规则：发表先问）"], said);
    }

    [TestMethod] public void TheButtonInTraditionalChineseTellsTheMessage() {
        var e = Make([Note(), Note(), Note(null, "", false)], [Answer.Also]);
        e.ViewNow();
        e.Nodes = [Node("傳送", new(110, 60, 150, 80)), Node("发表", new(110, 90, 150, 110))];
        Do(e, """{"do":"click","target":"傳送"}""", """{"do":"click","target":"傳送"}""", """{"do":"click","target":"发表"}""");
        Same(["发给“张三”", "点击“发表”（发送）"], said);
    }

    [TestMethod] public void AChatThatLooksLikeATerminalStillTellsTheMessage() {
        var e = Make(Note());
        e.Desk.Path = ["输入框", "#console - Slack"];
        Do(e, """{"do":"key","keys":"enter"}""");
        Same(["发给“张三”"], said);
        Same(["enter"], e.Desk.Typed);
        e = Make([Note(null, "", false)], [Answer.No]);   // one that sends nothing may run something
        e.Desk.Path = ["输入框", "#console - Slack"];
        said.Clear();
        Assert.IsFalse(Do(e, """{"do":"key","keys":"enter"}""").Single().Ok);
        Has("运行", said[0]);
    }

    /// <summary>The popup named whom it goes to, and that was read again after the yes: a list of chats beside it may change.</summary>
    [TestMethod] public void ANewMessageBesideDoesNotStopTheSending() {
        foreach (bool agreed in (bool[])[false, true]) {
            var e = Make("""{"on":"发送按钮","match":true}""", Note(), Note());
            e.Look();
            e.Pictured();
            if (agreed) e.Agreed.Add((window.Exe, "张三"));
            asked.Clear();
            said.Clear();
            e.Desk.Framed = img => {
                if (asked.Count > 1) Ink.Green.Fill(img, new(200, 550, 400, 570));   // once the message was read
            };
            var (ok, note) = Do(e, """{"do":"click_at","img":1,"x":500,"y":280,"name":"发送按钮"}""").Single();
            Assert.IsTrue(ok, note);
            Same(agreed ? [] : ["发给“张三”"], said);
        }
        // Drafts, one a row, all for the same account: that it goes there says nothing of which one. Nor if it sends nothing any more.
        foreach (var (exe, again) in ((string, string)[])[("other", Note()), ("weixin", Note(null, "", false))]) {
            w.Exes = _ => exe;
            var e = Make("""{"on":"发布","match":true}""", Note(), again);
            e.Look();
            e.Pictured();
            asked.Clear();
            e.Desk.Framed = img => {
                if (asked.Count > 1) Ink.Green.Fill(img, new(200, 550, 400, 570));
            };
            var (ok, note) = Do(e, """{"do":"click_at","img":1,"x":500,"y":280,"name":"发布"}""").Single();
            Assert.IsFalse(ok, note);
            Same([], e.Desk.Done);
        }
    }

    [TestMethod] public void ATabBeforeTheLineEndMayLeadToAButton() {
        var e = Make(Note(null, "", false));
        e.Desk.Pressing = () => e.Desk.Button = ("删除", false);
        var (ok, note) = Do(e, """{"do":"type","text":"主题\t\n"}""").Single();
        Assert.IsFalse(ok);
        Same(["主题\t"], e.Desk.Typed);
        Has("焦点到了“删除”按钮上，没有按回车", note);
    }

    [TestMethod] public void HalfAMessageIsNotSent() {
        var e = Make(Note());
        var (ok, note) = Do(e, """{"do":"type","text":"第一行\n第二行"}""").Single();
        Assert.IsFalse(ok);
        Same([], said);
        Same(["第一行"], e.Desk.Typed);
        Has("剪贴板", note);
        e = Make(Note(null, "", false));   // the body of a mail
        Same([(true, "已输入")], Do(e, """{"do":"type","text":"你好：\n第一行\n第二行"}"""));
        Same([], said);
        Same(["你好：", "\n第一行\n第二行"], e.Desk.Typed);
        Assert.AreEqual(2, asked.Count);
    }

    [TestMethod] public void TheUsersOwnRules() {
        using var home = new TempFolder();
        home.Put(DeskEx.RulePath, """[{"what":"不许发消息","names":["发送"],"keys":["enter"],"then":"block"}]""");
        var e = Make([], home: home.Path);
        Has("不许发消息", Do(e, Enter)[0].Note);
        Has("不许发消息", Do(e, """{"do":"type","text":"好\n"}""")[0].Note);
        Assert.AreEqual((0, 0), (asked.Count, e.Desk.Typed.Count));
        home.Put(DeskEx.RulePath, """[{"what":"发消息先问","names":["发送"],"keys":["enter"],"then":"ask"}]""");
        Do(Make([Note()], home: home.Path), Enter);
        Same(["发给“张三”"], said);
        home.Put(DeskEx.RulePath, "[]");
        home.Put(DeskEx.OffPath, """{"off":["send"]}""");
        asked.Clear();
        said.Clear();
        e = Make([], home: home.Path);
        Do(e, Enter, """{"do":"type","text":"好\n好"}""");
        Assert.AreEqual((0, 0), (asked.Count, said.Count));
        Same(["enter", "好\n好"], e.Desk.Typed);
    }
}

/// <summary>Memory of test_vision.py</summary>
[TestClass] public sealed class VisionMemoryTest : VisionBase, IDisposable {
    sealed class Writing(string home) : Tools([home]) {
        public override string Write(string path, string content) => "已写入";
    }

    readonly TempFolder home = new();

    public VisionMemoryTest() {
        w.Titles = h => h switch { 1 => "test.xlsx - Excel", 2 => "test.pptx - PowerPoint", _ => "other.xlsx - Excel" };
        w.Exes = h => h == 2 ? "powerpnt" : "excel";
        foreach (var (name, text) in ((string, string)[])[("偏好.md", "称呼我老王"), ("flows/签到.md", "# 每天早上签到\n..."), ("flows/查快递.md", "查快递流程"),
                     ("apps/excel/经验.md", "表头在第 2 行"), ("apps/powerpnt/联系人.md", "PPT 里的秘密"), ("rules/rules.json", "[]")]) home.Put(name, text);
    }

    public void Dispose() => home.Dispose();

    StageEx Make(PastNotes? notes = null) {
        var tools = new Writing(home.Path);
        tools.ShownRoots.Clear();
        tools.ShownRoots.Add(home.Path);
        return Ex(new DeskExOptions { Overlay = new StageOverlay(), Reader = new StageReader(), Tools = tools, Home = home.Path, Others = [Desk(2), Desk(3)], Confirm = Confirm, Pace = Pace(), Notes = notes });
    }

    static Acted Use(StageEx e, string window) => e.Do(new JsonObject { ["do"] = "use", ["window"] = window });

    [TestMethod] public void AMemoryWrittenDuringTheTaskAsksTheUserFirst() {
        var e = Make();
        Answers(false, true);
        var write = new JsonObject { ["do"] = "write", ["path"] = home.At("偏好.md"), ["content"] = "叫她静静" };
        var (ok, note, _) = Run(() => e.Tool(write));
        Assert.IsFalse(ok);
        Has("不要再写", note);
        Assert.AreEqual(new Acted(true, "已写入"), Run(() => e.Tool(write)));
        Has("偏好.md）：叫她静静", e.Asks[0].Str("what"));
        var outside = write.With("path", Path.Combine(Path.GetDirectoryName(home.Path)!, "笔记.md"));   // files outside the memory folder ask nothing
        Assert.AreEqual(new Acted(true, "已写入"), Run(() => e.Tool(outside)));
        Assert.AreEqual(2, e.Asks.Count);
    }

    [TestMethod] public void IndexWritesEachFolderOnce() {
        string doc = Make().ActionsDoc;
        Has("称呼我老王", doc);
        Has("M\\flows\\：\n- 查快递.md：查快递流程\n- 签到.md：# 每天早上签到", doc);
        Lacks("rules.json", doc);
        Has("软件：excel。它的记忆，首行和这次要做的事对得上的，动手前先 read：\nM\\apps\\excel\\：\n- 经验.md：表头在第 2 行", doc);
        Assert.IsTrue(doc.EndsWith("表头在第 2 行", StringComparison.Ordinal));   // what differs by app stands last: the rest stays cached
        Lacks("PPT 里的秘密", doc);   // only once PowerPoint comes up
    }

    [TestMethod] public void AppMemoryComesWithTheSwitchOnce() {
        var e = Make();
        var (ok, note, _) = Use(e, "PowerPoint");
        Assert.IsTrue(ok);
        Has("软件：powerpnt。它的记忆，首行和这次要做的事对得上的，动手前先 read：\nM\\apps\\powerpnt\\：\n- 联系人.md：PPT 里的秘密", note);
        Lacks("它的记忆", Use(e, "other").Note);   // Excel told
        Same(["excel", "powerpnt"], e.Recalled.Keys);
    }

    [TestMethod] public void AConversationIsToldTheMemoryOfAnAppOnce() {
        var notes = new PastNotes(null);
        var e = Make(notes);
        Lacks("表头在第 2 行", e.ActionsDoc);   // the prompt is the same whatever the app
        Has("表头在第 2 行", string.Join('\n', notes.Lines([], 20000)));
        Has("软件：excel。它的记忆和操作引导在前面的记录里", e.Here);
        Has("PPT 里的秘密", Use(e, "PowerPoint").Note);
        home.Put("apps/powerpnt/联系人.md", "PPT 里的秘密");
        home.Put("apps/powerpnt/新的.md", "新找到的菜单");
        e = Make(notes);   // the next task
        string note = Use(e, "PowerPoint").Note;
        Has("软件：powerpnt。它的记忆和操作引导在前面的记录里", note);
        Has("新增的记忆：\nM\\apps\\powerpnt\\：\n- 新的.md：新找到的菜单", note);
        Lacks("PPT 里的秘密", note);
        Has("PPT 里的秘密", e.Recalled["powerpnt"]);   // whole, for a summary
        note = Use(Make(notes), "PowerPoint").Note;
        Has("在前面的记录里", note);
        Lacks("新找到的菜单", note);
        home.Put("apps/powerpnt/新的.md", "换了位置的菜单");
        note = Use(Make(notes), "PowerPoint").Note;
        Has("有改动，以这份为准：", note);
        Lacks("在前面的记录里", note);   // it is all here
    }

    [TestMethod] public void AnAppWithoutMemoryIsToldWhereToWrite() {
        Directory.Delete(home.At("apps"), true);
        Has("暂无，要记时写在 M\\apps\\excel\\ 下", Make().ActionsDoc);
    }

    [TestMethod] public void NoMemoryWithoutTools() {
        var e = Ex(new DeskExOptions { Reader = new StageReader(), Home = home.Path });
        Lacks("它的记忆", e.ActionsDoc);
        Assert.AreEqual(0, e.Recalled.Count);
    }
}

/// <summary>Handoff and Folding of test_vision.py: the pictures in a session.</summary>
[TestClass] public class PicturesInSessionTest : VisionBase {
    static List<JsonArray> Pictured(Session s) => [.. s.Trunk.Select(m => m["content"]).OfType<JsonArray>()];

    [TestMethod] public void PictureGoesWithTheResult() {
        var e = Ex();
        e.Shows = "- 文档 \"画板测试\"";
        var replies = new Queue<string>(["""{"intent":"画圆","done_when":"-","plan":["看一下"],"act":{"do":"look"},"mark":null}""", """{"do":"done"}"""]);
        var s = new Session("画个圆", e, (messages, think, sink, cancel) => Task.FromResult(new Reply(replies.Dequeue())), new() { IdleS = 0.01 });
        Assert.AreEqual("done", Run(s.Run));
        var pictured = Pictured(s).Single();
        Assert.AreEqual(2, pictured.Count);
        string text = pictured[0]!["text"]!.GetValue<string>();
        Has("已截图", text);
        Assert.IsTrue(text.EndsWith("当前界面：无变化", StringComparison.Ordinal), text);   // the same view as the task start
        Starts("data:image/png", pictured[1]!["image_url"]!["url"]!.GetValue<string>());
        Assert.AreEqual(0, e.Images.Count);   // sent once, not again
    }

    string Uri(int width, int height) {
        var e = Ex();
        e.Keep(Shots.Plain(width, height, 0, 0, 0), StageDesk.Frame, Math.Max(width, height) > 1024 ? "high" : "low");
        return e.Images[^1];
    }

    static JsonArray Message(string text, params string[] pictures) => [new JsonObject { ["type"] = "text", ["text"] = text },
        .. pictures.Select(p => new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = p } })];

    [TestMethod] public void PictureTokens() {
        Assert.AreEqual(1600 * 955 / 1650, Replies.PictureTokens(Uri(1600, 955)));
        Assert.AreEqual(180, Replies.PictureTokens(Uri(512, 306)));
    }

    [TestMethod] public void PicturesPastTheBudgetFoldAtTheNextSlowCall() {
        var e = Ex();
        var s = new Session("画", e, null!, null, new() { SoftTokens = 4 * 930 }) { Plan = 200 };   // enough calls left for a fold to pay at the real price
        string big = Uri(1600, 955);   // ~926 tokens: four fit, a fifth does not
        for (int i = 0; i < 5; i++) {
            e.Keep(Shots.Plain(1600, 955, 0, 0, 0), StageDesk.Frame, "high");
            s.Pictured(big);
            s.Add("user", Message($"第{i}步", big));
        }
        s.Compact(false);   // past the soft limit only: a fast call leaves the trunk alone
        Assert.AreEqual(5, Pictured(s).Count);
        s.Compact(true);
        Same(["第2步", "第3步", "第4步"], Pictured(s).Select(c => c[0]!["text"]!.GetValue<string>()));   // the last three messages stay as they are
        Assert.AreEqual("第0步\n（图 1 已折叠，要看就重新 look）", s.Trunk[1].Str("content"));
        Same([1, 2], e.Folded.Order());   // the executor no longer takes coordinates on those pictures
    }

    /// <summary>In Aim there.</summary>
    [TestMethod] public void TwoPicturesGoWithOneResultAndFoldTogether() {
        var e = Ex();
        var s = new Session("画", e, null!, null, new() { PictureCount = 3 });
        double first = 0;
        for (int i = 0; i < 5; i++) {   // the first result carries two pictures, like an aim
            double before = s.Size();
            for (int n = i == 0 ? 2 : 1; n > 0; n--) e.Look(null, "low");
            var urls = e.Pictured()!;
            foreach (string u in urls) s.Pictured(u);
            s.Add("user", Message($"第{i}步", [.. urls]));
            if (i == 0) first = s.Size() - before;
        }
        Assert.AreEqual(3, s.Trunk[1]["content"]!.AsArray().Count);
        Assert.IsTrue(first > 2 * 170, $"{first} tokens");
        s.Compact(false);   // six pictures past a limit of three: the hard fold
        Assert.AreEqual("第0步\n（图 1 已折叠，要看就重新 look）\n（图 2 已折叠，要看就重新 look）", s.Trunk[1].Str("content"));
        Same([1, 2, 3], e.Folded.Order());
    }
}

/// <summary>Pixels of test_vision.py: they stand in for the view in windows read mostly through pictures.</summary>
[TestClass] public class ChangesTest : VisionBase {
    StageEx Changing() {
        var e = Ex();
        e.Sparse = true;
        return e;
    }

    static bool Motion(StageEx e) => Run(e.Motion);
    static string Changes(StageEx e) => Run(e.Changes);

    [TestMethod] public void ChangeIsPlacedOnTheNewestPictureAndRead() {
        var e = Changing();
        e.Look();   // picture 1: 2000x1000 sent as 1024x512
        e.Text.Lines = [("已保存", new(2, 2, 60, 20))];
        e.Do("""{"do":"key","keys":"ctrl+s"}""", "保存");
        e.Desk.Paint.Add((Ink.Black, new(1600, 960, 1760, 992)));   // a status line appears
        Assert.IsTrue(Motion(e));
        Assert.IsFalse(Motion(e));   // nothing moved since
        string note = Changes(e);
        Has("画面：变了约", note);
        Has("1 处：图 1 上 [819, 492, 901, 508]", note);
        Has("文字：已保存", note);
        Assert.AreEqual("", Changes(e));   // told once
    }

    [TestMethod] public void NoChangeAndStillMoving() {
        var e = Changing();
        e.Do("""{"do":"key","keys":"enter"}""");
        Motion(e);
        Assert.AreEqual("\n画面：没有变化", Changes(e));
        e.Do("""{"do":"key","keys":"space"}""");
        e.Desk.Paint.Add((Ink.Blue, new(0, 0, 100, 100)));
        Motion(e);
        e.Desk.Paint[^1] = (Ink.Green, new(0, 0, 100, 100));   // a video keeps playing when settle gives up
        Motion(e);
        string note = Changes(e);
        Has("仍在变化：窗口内 [0, 0, 112, 112]", note);   // no picture yet: the window's own pixels
        Has("可能是动画、视频，或还没加载完", note);
        Lacks("skip", note);   // that is measured on a picture
        e.Look();
        e.Do("""{"do":"key","keys":"space"}""");
        e.Desk.Paint[^1] = (Ink.Red, new(0, 0, 100, 100));
        Motion(e);
        Has("skip", Changes(e));
    }

    [TestMethod] public void APictureOrANewWindowGetsMoreTimeToSettle() {
        var e = Changing();
        e.Do("""{"do":"key","keys":"enter"}""");
        Assert.IsFalse(e.LongSettle);
        e.Do("""{"do":"key","keys":"enter","check":"low"}""");
        Assert.IsTrue(e.LongSettle);
        Run(e.Picture);
        Changes(e);
        Assert.IsFalse(e.LongSettle);
        e.WatchNow(false);   // as after use and open
        Assert.IsTrue(e.LongSettle);
    }

    [TestMethod] public void LargeChangeIsNotRead() {
        var e = Changing();
        e.Do("""{"do":"key","keys":"pgdn"}""");
        e.Desk.Paint.Add((Ink.Black, new(0, 0, 2000, 900)));
        Motion(e);
        Has("范围大，文字没读", Changes(e));
        Assert.AreEqual(0, e.Text.Sizes.Count);
    }

    [TestMethod] public void WindowsWithATreeAreNotTold() {
        var e = Changing();
        e.Sparse = false;
        e.Do("""{"do":"key","keys":"enter"}""");
        Assert.IsNull(e.Watch);
        e.Do("""{"do":"key","keys":"enter","check":"low"}""");   // watched for the picture, not told
        e.Desk.Paint.Add((Ink.Black, new(0, 0, 500, 500)));
        Assert.IsTrue(Motion(e));
        Assert.AreEqual("", Changes(e));
    }

    [TestMethod] public void ClickReadsTheTextUnderThePoint() {
        var e = Ex();
        e.Personal = ["不能外传"];
        e.Sparse = true;
        e.Look();
        (bool Ok, string Note) Click(string name) => e.ClickAtNow(new() { ["do"] = "click_at", ["img"] = 1, ["x"] = 512, ["y"] = 282, ["name"] = name });
        // The crop is 240x48 around screen (1100, 600); the label sits over the point.
        e.Text.Lines = [("删除", new(100, 14, 140, 34)), ("复制", new(200, 14, 236, 34))];
        var (ok, note) = Click("编辑按钮");
        Assert.IsFalse(ok);   // the model called it something else; the pixels say delete
        Has("删除", note);
        Same([], e.Desk.Clicks);
        e.Text.Lines = [("另存为", new(140, 14, 200, 34))];   // beside an icon at the point
        (ok, note) = Click("另存为");
        Assert.IsTrue(ok);
        Has("点位上的字：另存为", note);
        e.Text.Lines = [("不能外传", new(100, 14, 140, 34))];
        Lacks("不能外传", Click("头像").Note);
        Assert.AreEqual((240, 48), e.Text.Sizes[^1]);
    }

    [TestMethod] public void WhatTheUserClickedIsReadWhereTheViewNamesNothing() {
        var pace = Pace();
        pace.PeekS = 0.1;
        var e = Ex(new DeskExOptions { Reader = new StageReader(("图层", new(100, 14, 140, 34))), Pace = pace });
        e.ViewNow();
        e.Sparse = true;
        e.Eyed = new(1, e.Snap());
        int frames = 0;
        string? Touch(string kind, int x, int y) => e.Touch(kind, new(At: new(x, y)));
        var (told, blank, many) = Run(async () => {
            e.OnSnap = () => frames++;
            string first = Touch("单击", 1100, 600)!, again = Touch("单击", 1100, 600)!;
            Assert.AreEqual(("单击窗口外", "滚轮", "打字"), (Touch("单击", 5, 5), e.Touch("滚轮", default), e.Touch("key", new("打字"))));
            for (int i = 0; i < 500 && e.Peeked is null; i++) await Task.Delay(10);
            await Task.Delay(100);
            Assert.AreEqual(1, frames);   // one picture for what came in one go, for the next click to be read from
            Assert.AreEqual(1, e.Peeked!.Value.Hwnd);
            var one = await e.Named([first, "打字", again]);
            e.Text.Lines = [];
            var two = await e.Named([Touch("右键", 1100, 600)!]);
            string[] all = [.. Enumerable.Range(0, DeskEx.TouchesRead + 3).Select(_ => Touch("单击", 1100, 600)!)];
            Assert.AreEqual(DeskEx.TouchesRead, e.TouchShots.Count);
            return (one, two, await e.Named(all));
        });
        Same(["单击“图层”", "打字", "单击“图层”"], told);
        Same(["右键（没认出是什么）"], blank);
        Assert.AreEqual(DeskEx.TouchesRead + 3, many.Count);
        Same(["单击（没认出是什么）"], many.Distinct());
        e.Sparse = false;
        Run(async () => {
            Lacks("处）", Touch("单击", 1100, 600)!);
            await Task.CompletedTask;
            return true;
        });
    }

    /// <summary>Its pixels move as told after an action.</summary>
    sealed class Moving(params bool[] after) : Executor {
        public readonly Queue<bool> Moves = [];
        public double Done;
        public override string ActionsDoc => "";
        public override Task<string> View() => Task.FromResult("空");
        public override Task<bool> Motion() => Task.FromResult(Moves.Count > 0 && Moves.Dequeue());
        public override Task<string?> Mark(JsonObject m) => Task.FromResult<string?>(null);
        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            foreach (bool moved in after) Moves.Enqueue(moved);
            Done = Clock.Now;
            return Task.FromResult(new Acted(true, "已点击"));
        }

        /// <summary>One action in a session: how long it took to settle, and the frames left then.</summary>
        public (double Took, int Left) Settle() {
            int calls = 0;
            (double, int) got = default;
            var s = new Session("x", this, (messages, think, sink, cancel) => {
                if (++calls == 2) got = (Clock.Now - Done, Moves.Count);
                return Task.FromResult(new Reply(calls == 1 ? """{"intent":"x","plan":["a"],"act":{"do":"click","target":"A"},"mark":null}""" : """{"do":"done"}"""));
            }, new() { IdleS = 0.01 });
            Assert.AreEqual("done", Stage.Run(s.Run));
            return got;
        }
    }

    [TestMethod] public void SettleWaitsForPixels() =>
        Assert.IsTrue(new Moving(true, true, false, false, false, false).Settle().Left <= 1);   // it kept polling until the pixels stopped for SettleMs

    [TestMethod] public void SettleWaitsLongerForAFirstChange() {
        double still = new Moving().Settle().Took, changed = new Moving(true).Settle().Took;
        Assert.IsTrue(still >= 0.38, $"{still} s");   // nothing changed yet: an app may be about to redraw
        Assert.IsTrue(changed < still, $"{changed} s, {still} s");   // once it changed, a short quiet spell is enough
    }
}

/// <summary>Pointer of test_vision.py: right and modifier clicks, the wheel, hovering and dragging.</summary>
[TestClass] public class PointerTest : VisionBase {
    [TestMethod] public void Formats() {
        foreach (var (ok, json) in ((bool, string)[])[(true, """{"do":"scroll","target":"幻灯片","dir":"up","times":5,"with":"ctrl"}"""), (true, """{"do":"hover","img":1,"x":3,"y":4}"""),
                     (false, """{"do":"scroll","target":"幻灯片","dir":"sideways"}"""), (false, """{"do":"scroll","target":"幻灯片","with":"win"}"""),
                     (false, """{"do":"scroll","target":"幻灯片","times":50}"""), (false, """{"do":"hover"}"""),
                     (true, """{"do":"drag","img":1,"from":[1,2],"to":[3,4],"name":"圆"}"""), (false, """{"do":"drag","img":1,"from":[1,2],"to":[3],"name":"圆"}"""),
                     (false, """{"do":"drag","img":1,"from":[1,2],"to":[3,4]}""")])   // what is dragged?
            Assert.AreEqual(ok, DeskEx.ValidPointer(A(json), true), json);
        Assert.IsFalse(DeskEx.ValidPointer(A("""{"do":"hover","img":1,"x":3,"y":4}"""), false));
        Assert.IsTrue(DeskEx.Valid(A("""{"do":"click","target":"A","right":true}""")));
        Assert.IsTrue(DeskEx.Valid(A("""{"do":"click","target":"A","with":"Control+Shift"}""")));
        Assert.IsFalse(DeskEx.Valid(A("""{"do":"double","target":"A","right":true}""")));
        Assert.IsFalse(DeskEx.Valid(A("""{"do":"click","target":"A","with":"ctrl+ctrl"}""")));
        Assert.IsFalse(DeskEx.ValidVision(A("""{"do":"click_at","img":1,"x":1,"y":1,"name":"画布","with":"f1"}""")));
    }

    [TestMethod] public void RightAndModifierClicksByName() {
        var e = Ex();
        e.Popups = () => false;
        e.Nodes = [Node("删除", new(200, 60, 220, 80)), Node("幻灯片 2", new(110, 300, 300, 400), "列表项")];
        Assert.AreEqual((true, "已右键点击"), e.ActNow(A("""{"do":"click","target":"删除","right":true}""")));
        Starts("已拦截", e.ActNow(A("""{"do":"click","target":"删除","with":"ctrl"}""")).Note);   // still a click on 删除
        Assert.AreEqual((true, "已按住 ctrl+shift 点击"), e.ActNow(A("""{"do":"click","target":"幻灯片 2","with":"shift+ctrl"}""")));
        Same(["on 删除 right", "on 幻灯片 2 ctrl shift"], e.Desk.Clicks);
    }

    [TestMethod] public void RightClickByPicture() {
        var e = Ex();
        e.Look(null, "high");
        var (ok, note) = e.ClickAtNow(A("""{"do":"click_at","img":1,"x":800,"y":400,"name":"发送按钮","right":true}"""));
        Assert.IsTrue(ok);   // opens a menu, sends nothing
        Assert.AreEqual("at 1100 550 right", e.Desk.Clicks[^1]);
        Has("已右键点击", note);
    }

    [TestMethod] public void ScrollAndHover() {
        var e = Ex();
        e.Nodes = [Node("幻灯片", new(110, 300, 310, 700), "列表")];
        Assert.AreEqual(new Acted(true, "已滚轮向下 2 格"), e.Do("""{"do":"scroll","target":"幻灯片","dir":"down","times":2}"""));
        Assert.AreEqual("wheel 210 500 -2", e.Desk.Clicks[^1]);
        e.Look(null, "high");
        Assert.AreEqual("已按住 ctrl 滚轮向上 3 格", e.Do("""{"do":"scroll","img":1,"x":800,"y":400,"dir":"up","with":"ctrl"}""").Note);
        Assert.AreEqual("wheel 1100 550 3 ctrl", e.Desk.Clicks[^1]);
        e.Do("""{"do":"scroll","target":"幻灯片","dir":"right"}""");
        Assert.AreEqual("wheel 210 500 3 sideways", e.Desk.Clicks[^1]);
        Assert.IsTrue(e.Do("""{"do":"hover","img":1,"x":800,"y":400}""").Ok);
        Assert.AreEqual("hover 1100 550", e.Desk.Clicks[^1]);
        Assert.IsFalse(e.Do("""{"do":"hover","target":"没有这个"}""").Ok);
        Has("宽 1600 高 800", e.Do("""{"do":"hover","img":1,"x":1700,"y":400}""").Note);
    }

    [TestMethod] public void DragReadsBothEndsAndChecksTheDrop() {
        var e = Ex();
        e.Sparse = true;
        e.Popups = () => false;
        e.Look(null, "high");
        e.Text.Lines = [("圆", new(110, 14, 130, 34))];
        var a = A("""{"do":"drag","img":1,"from":[800,400],"to":[400,200],"name":"把圆拖到左上","with":"shift"}""");
        var (ok, note, _) = e.Do(a);
        Assert.IsTrue(ok);
        Assert.AreEqual("drag 1100 550 600 300 shift", e.Desk.Clicks[^1]);
        Has("已按住 shift 拖动。起点：点位上的字：圆；终点：点位上的字：圆", note);
        Has("效果未核对", note);
        e.Text.Lines = [("回收站", new(100, 14, 150, 34))];
        Assert.IsFalse(e.Do(a.With("name", "把文件拖走")).Ok);
        Has("拖进回收站是删除", e.What());
        Assert.AreEqual(1, e.Desk.Clicks.Count(c => c.StartsWith("drag", StringComparison.Ordinal)));
        Assert.IsFalse(e.Do("""{"do":"drag","img":1,"from":[800,400],"to":[1700,0],"name":"圆"}""").Ok);
        int asked = e.Asks.Count;
        e.Off = ["delete"];   // the rule about deleting switched off
        Assert.IsTrue(e.Do(a.With("name", "把文件拖走")).Ok);
        Assert.AreEqual(asked, e.Asks.Count);
    }

    [TestMethod] public void DragOnAPictureThatIsNotThere() {
        var e = Ex(new DeskExOptions { Reader = new StageReader(), Judge = (_, _, _) => throw new AssertFailedException("nothing to judge") });
        var got = e.Do("""{"do":"drag","img":9,"from":[1,2],"to":[3,4],"name":"圆"}""");
        Assert.IsFalse(got.Ok);
        Has("没有图 9", got.Note);
    }

    [TestMethod] public void DragNeedsPictures() {
        var e = Ex(new DeskExOptions { Vision = false });
        Lacks("\"do\":\"drag\"", e.ActionsDoc);
        Has("\"do\":\"scroll\"", e.ActionsDoc);
    }
}

/// <summary>Aim of test_vision.py: before a click on a picture, a model that has not seen the task says what the marked point is
/// on.</summary>
[TestClass] public sealed class AimTest : VisionBase, IDisposable {
    static readonly JsonObject Click = A("""{"do":"click_at","img":1,"x":538,"y":282,"name":"红方块"}""");   // screen (1150, 600)
    static readonly JsonObject Drag = A("""{"do":"drag","img":1,"from":[538,282],"to":[600,300],"name":"在第二行第三格里画圆"}""");
    const string Yes = """{"on":"红色方块","match":true}""", No = """{"on":"空白处","match":false}""";
    const string DragYes = """{"from":"第二行第三格左上","to":"第二行第三格右下","match":true}""", DragNo = """{"from":"第二行第二格左上","to":"第二行第二格右下","match":false}""";
    static readonly Rect Spot = new(1040, 540, 1060, 560);   // of the window, around the point
    static readonly Rect All = new(0, 0, 3000, 3000);

    /// <summary>What the judge was sent.</summary>
    readonly List<(JsonObject Message, string Think)> asked = [];
    readonly TempFolder tmp = new();
    readonly DeskPace pace = Pace();

    public void Dispose() => tmp.Dispose();

    /// <summary>An executor whose window can be repainted and moved, with a judge that gives these replies in turn.</summary>
    StageEx Window(string[] says, Action<StageEx>? judging = null) {
        var replies = new Queue<string>(says);
        var e = Ex(new DeskExOptions { Overlay = new StageOverlay(), Reader = new StageReader(), Pace = pace });
        e.Judge = async (messages, think, cancel) => {
            asked.Add((messages.Single(), think));
            judging?.Invoke(e);
            string said = replies.Dequeue();
            await Task.Yield();   // no model answers at once: what waits for it would go on before the next one is asked
            return new(said, Usage: new() { ["prompt_tokens"] = 500 });
        };
        e.Look();        // 1024x512 for the 2000x1000 window: about 2 screen pixels each
        e.Pictured();    // sent with that look's result
        e.Nodes = [];
        return e;
    }

    StageEx Window(params string[] says) => Window(says, null);

    JsonArray Parts(int i) => asked[i].Message["content"]!.AsArray();
    static string TextOf(JsonNode? part) => part!["text"]!.GetValue<string>();

    [TestMethod] public void AMatchClicksWithoutSendingPictures() {
        var e = Window(Yes);
        var (ok, note, _) = e.Do(Click);
        Assert.IsTrue(ok);
        Has("点前核对：十字落在红色方块", note);
        Same(["hover 1150 600", "at 1150 600"], e.Desk.Clicks);   // pointer there first
        Assert.IsNull(e.Pictured());   // the task's model gets no pictures
        Assert.AreEqual("off", asked[0].Think);
        var parts = Parts(0);
        Same(["text", "image_url", "image_url", "text"], parts.Select(p => p!["type"]!.GetValue<string>()));
        Assert.AreEqual(OfficeText.AimAsk, TextOf(parts[0]));   // the same every time, first: cached
        Has("“红方块”", TextOf(parts[3]));
        Lacks("画个圆", PyJson.Write(asked[0].Message));   // nothing of the task
        SameJson("""[{"name":"红方块","kind":"click_at","on":"十字落在红色方块","match":true,"usage":{"prompt_tokens":500},"ms":null}]""", e.Judged);
    }

    [TestMethod] public void ADragIsJudgedWithBothEndsMarked() {
        var e = Window(DragYes);
        var ends = new List<(string, int)>();
        e.OnScaled = (_, detail, points) => ends.Add((detail, points.Length));
        var (ok, note, _) = e.Do(Drag);
        Assert.IsTrue(ok, note);
        Has("拖前核对：起点落在第二行第三格左上，终点落在第二行第三格右下", note);
        Same([("mid", 2), ("low", 2)], ends);   // start and end on both; the whole window at mid
        Assert.AreEqual(OfficeText.AimDragAsk, TextOf(Parts(0)[0]));
        Has("“在第二行第三格里画圆”", TextOf(Parts(0)[3]));
        Same(["hover", "drag"], e.Desk.Clicks.Select(c => c.Split(' ')[0]));
    }

    [TestMethod] public void ADragTheJudgeRejectsIsNotDone() {
        var e = Window(DragNo);
        var (ok, note, _) = e.Do(Drag);
        Assert.IsFalse(ok);
        Has("没有拖动：拖前核对认为起点落在第二行第二格左上", note);
        Same([], e.Desk.Done);
        Assert.AreEqual(2, e.Pictured()!.Count);
    }

    [TestMethod] public void AChangeAtTheDragEndWhileJudgingStopsIt() {
        var e = Window([DragYes], e => e.Desk.Paint.Add((Ink.Blue, new(1162, 576, 1182, 596))));
        var (ok, note, _) = e.Do(Drag);
        Assert.IsFalse(ok);
        Has("画面变了", note);
        Same([], e.Desk.Done);
    }

    [TestMethod] public void TheJudgeSeesTheWholeWindowAndAMarkedCloseUp() {
        var e = Window(Yes);
        var shots = new List<((int, int), Spot)>();
        e.OnScaled = (img, _, points) => shots.Add(((img.Width, img.Height), points.Single()));
        e.Do(Click);
        Same([((2000, 1000), new(1050, 550)),   // the point in the window
            ((234, 234), new(117, 117))], shots);   // 60 picture pixels each way, about 117 screen pixels
    }

    [TestMethod] public void MarksStayOutOfTheFrame() {
        var frame = Shots.Plain(Shots.Detail["low"], 300, 255, 0, 0);   // already at the level's size: not resized
        Shots.Scaled(frame, "low", new(100, 100), new(200, 200));
        Assert.IsTrue(frame.Data.AsSpan().SequenceEqual(Shots.Plain(frame.Width, frame.Height, 255, 0, 0).Data));
    }

    [TestMethod] public void AMismatchDoesNotClickAndShowsTheModel() {
        var e = Window(No);
        var (ok, note, _) = e.Do(Click);
        Assert.IsFalse(ok);
        Has("十字落在空白处，不是“红方块”", note);
        Same([], e.Desk.Done);
        Assert.AreEqual(2, e.Pictured()!.Count);
        Has("附图 2（整个窗口）和图 3", note);
        Assert.AreEqual(StageDesk.Frame, e.Pics[2].At);
    }

    [TestMethod] public void AnAskedClickIsJudgedBeforeTheUserIsAsked() {
        var e = Window(No, Yes);
        Answers(true);
        e.Confirm = Confirm;
        var a = Click.With("name", "删除按钮");
        Assert.IsFalse(e.Do(a).Ok);
        Assert.AreEqual(0, e.Asks.Count);   // the user is not asked about a point that is not the one named
        Assert.IsTrue(e.Do(a).Ok);
        Assert.AreEqual((1, 2), (e.Asks.Count, asked.Count));
    }

    [TestMethod] public void AUserBlockIsRefusedWithoutJudging() {
        var e = Window();
        e.Rules = [A("""{"what":"不许删","names":["删除"],"then":"block"}""")];
        Assert.IsFalse(e.Do(Click.With("name", "删除按钮")).Ok);
        Assert.AreEqual(0, asked.Count);
        Same([], e.Desk.Clicks);
    }

    [TestMethod] public void SwitchedOffNothingIsJudged() {
        var e = Window();
        pace.Aim = false;
        Assert.IsTrue(e.Do(Click).Ok);
        Assert.AreEqual(0, asked.Count);
    }

    [TestMethod] public void TheSameSpotIsNotJudgedTwiceWhileItLooksTheSame() {
        var e = Window(Yes, Yes, Yes);
        e.Do(Click);
        var (ok, note, _) = e.Do(Click.With("x", 540));   // a few screen pixels off
        Assert.IsTrue(ok);
        Has("这一处刚核对过", note);
        Assert.AreEqual(1, asked.Count);
        e.Do(Click.With("name", "第二个红方块"));   // named otherwise
        Assert.AreEqual(2, asked.Count);
        e.Do(Click.With("x", 600));   // elsewhere
        Assert.AreEqual(3, asked.Count);
        Assert.AreEqual(1, e.Judged.Count(j => j.ContainsKey("seen")));
    }

    [TestMethod] public void ASpotThatChangedIsJudgedAgain() {
        var e = Window(Yes, Yes);
        e.Do(Click);
        e.Desk.Paint.Add((Ink.Blue, Spot));
        e.Do(Click);
        Assert.AreEqual(2, asked.Count);
    }

    [TestMethod] public void ALookThatWouldShowNothingNew() {
        var e = Window();
        int n = e.Pics.Count;
        const string Zoom = """{"do":"look","img":1,"box":[500,250,620,370],"detail":"high"}""";
        Has("已截图", e.Do(Zoom).Note);
        string again = e.Do(Zoom).Note;
        Has($"和图 {n + 1} 一样", again);
        Has("屏幕原来的清晰度", again);
        Has("一样", e.Do("""{"do":"look","img":1,"box":[505,255,615,365],"detail":"high"}""").Note);   // moved a little
        Has("已截图", e.Do("""{"do":"look","img":1,"box":[100,100,220,220]}""").Note);   // elsewhere
        e.Desk.Paint.Add((Ink.Blue, Spot));
        Has("已截图", e.Do(Zoom).Note);
        Assert.AreEqual(n + 3, e.Pics.Count);
    }

    [TestMethod] public void ARejectedClickComesWithAPictureTheSizePointsAreReadOff() {
        var e = Window(No);
        int n = e.Pics.Count;
        Assert.IsFalse(e.Do(Click).Ok);
        Assert.AreEqual((1024, 512), e.Pics[n + 1].Size);
    }

    [TestMethod] public void AMismatchIsNotRemembered() {
        var e = Window(No, Yes);
        e.Do(Click);
        Assert.IsTrue(e.Do(Click).Ok);
        Assert.AreEqual(2, asked.Count);
    }

    [TestMethod] public void AFreshCloseUpNeedsNoJudge() {
        var e = Window(Yes);
        e.Look(new(500, 250, 620, 370), "high", 1);   // zoomed in: picture 2 is finer than the screen
        var a = Click.With("img", 2).With("x", 100).With("y", 100);
        Assert.IsTrue(e.Do(a).Ok);
        Assert.AreEqual(0, asked.Count);
        e.Do(a);   // something was done since: judged
        Assert.AreEqual(1, asked.Count);
    }

    [TestMethod] public void AChangeAtThePointWhileJudgingStopsTheClick() {
        var e = Window([Yes], e => e.Desk.Paint.Add((Ink.Blue, Spot)));
        var (ok, note, _) = e.Do(Click);
        Assert.IsFalse(ok);
        Has("画面变了", note);
        Same([], e.Desk.Done);
    }

    /// <summary>A button that lights up under the pointer, and a user who goes elsewhere with it to agree.</summary>
    StageEx Lit(Ink cold, Ink lit, Action<StageEx>? asked, params string[] says) {
        var e = Window(says);
        void Pointer(Spot p) => e.Desk.Paint = [(p == new Spot(1150, 600) ? lit : cold, Spot)];
        Pointer(new(0, 0));
        e.Desk.Hovered = Pointer;
        e.Confirm = _ => {
            Pointer(new(0, 0));
            asked?.Invoke(e);
            return Answer.Yes;
        };
        return e;
    }

    static readonly JsonObject Delete = Click.With("name", "删除按钮");

    [TestMethod] public void AgreeingWithTheMouseTakesItOffTheButton() {
        var e = Lit(Ink.Red, Ink.Blue, null, Yes);
        var (ok, note, _) = e.Do(Delete);
        Assert.IsTrue(ok, note);
        Same(["at 1150 600"], e.Desk.Done);
    }

    [TestMethod] public void AButtonThereOnlyUnderThePointerIsShownAgainToClickIt() {
        var e = Lit(Ink.White, Ink.Blue, null, No, Yes);   // the judge saw it only with the pointer there
        var (ok, note, _) = e.Do(Delete);
        Assert.IsTrue(ok, note);
        Same(["hover 1150 600", "hover 1150 600", "at 1150 600"], e.Desk.Clicks);
    }

    [TestMethod] public void ButNotOneThatNoLongerComes() {
        var e = Lit(Ink.White, Ink.Blue, e => e.Desk.Hovered = null, No, Yes);
        var (ok, note, _) = e.Do(Delete);
        Assert.IsFalse(ok, note);
        Has("用户同意了，但这时点位处的画面已经变了", note);
        Same([], e.Desk.Done);
    }

    /// <summary>It fades in: the first frames after the pointer is back are not what the judge saw.</summary>
    [TestMethod] public void AButtonThatTakesAMomentToComeBackIsWaitedFor() {
        var coming = new Queue<Ink>();
        var e = Lit(Ink.White, Ink.Blue, _ => {
            coming.Enqueue(new(170, 170, 255));
            coming.Enqueue(new(90, 90, 255));
        }, No, Yes);
        e.Desk.Framed = img => {
            if (e.Desk.Paint[0].Color == Ink.Blue && coming.Count > 0) coming.Dequeue().Fill(img, Spot);
        };
        var (ok, note, _) = e.Do(Delete);
        Assert.IsTrue(ok, note);
        Same(["at 1150 600"], e.Desk.Done);
    }

    /// <summary>The judge made no sense, or passed this spot before with the pointer there: it never passed the bare look.</summary>
    [TestMethod] public void ALookTheJudgeDidNotPassDoesNotCount() {
        var e = Lit(Ink.White, Ink.Blue, e => e.Desk.Hovered = null, "看不清");
        var (ok, note, _) = e.Do(Delete);
        Assert.IsFalse(ok, note);
        Same([], e.Desk.Done);

        bool gone = false;
        e = Lit(Ink.White, Ink.Blue, e => {
            if (gone) e.Desk.Hovered = null;
        }, No, Yes);
        Assert.IsTrue(Steps(e, Delete)[0].Ok);
        gone = true;
        (ok, note, _) = Steps(e, Delete.With("double", false))[0];   // seen, so not judged again
        Assert.IsFalse(ok, note);
        Assert.AreEqual(1, e.Desk.Done.Count);
    }

    static Ink Turning(int n) => n % 2 == 0 ? Ink.Red : Ink.Blue;

    /// <summary>A list in which each row has the same button: another row is at that place by the time the user agrees.</summary>
    [TestMethod] public void TheSameButtonOfAnotherRowIsNotClicked() {
        foreach (var (judged, away) in ((string[], bool)[])[([Yes], true), ([Yes], false), ([No, Yes], true)]) {
            var e = Lit(judged.Length > 1 ? Ink.White : Ink.Red, Ink.Blue, e => {
                if (!away) e.Desk.Hover(1150, 600);
                e.Desk.Framed = img => Ink.Green.Fill(img, new(200, 545, 400, 555));   // the name at its start
            }, judged);
            var (ok, note, _) = e.Do(Delete);
            Assert.IsFalse(ok, note);
            Has("用户同意了，但这时点位处的画面已经变了", note);
            Same([], e.Desk.Done);
        }
    }

    /// <summary>报告1 and 报告2 differ by some 30 pixels.</summary>
    [TestMethod] public void AnotherRowIsToldByASingleDigit() {
        var name = new Rect(600, 545, 606, 550);
        var e = Lit(Ink.Red, Ink.Blue, e => e.Desk.Framed = img => Ink.Green.Fill(img, name), Yes);
        Assert.IsFalse(e.Do(Delete).Ok);
        Same([], e.Desk.Done);
    }

    [TestMethod] public void SomethingTurningInTheRowHidesNoOtherRow() {
        int n = 0;
        bool other = false;
        var e = Lit(Ink.Red, Ink.Blue, _ => other = true, Yes);
        e.Desk.Framed = img => {
            Turning(n++).Fill(img, new(200, 545, 220, 555));
            if (other) Ink.Green.Fill(img, new(600, 545, 606, 550));
        };
        Assert.IsFalse(e.Do(Delete).Ok);
        Same([], e.Desk.Done);
    }

    [TestMethod] public void ARowAllInMotionIsNotTakenForTheSame() {
        int n = 0;
        bool other = false;
        var e = Lit(Ink.Red, Ink.Blue, _ => other = true, Yes);
        e.Desk.Framed = img => {
            if (!other)
                for (int x = 0; x < 2000; x += 100) Turning(n).Fill(img, new(x, 545, x + 10, 548));
            else Ink.Green.Fill(img, new(600, 545, 800, 555));
            n++;
        };
        var (ok, note, _) = e.Do(Delete);
        Assert.IsFalse(ok, note);
        Same([], e.Desk.Done);
    }

    [TestMethod] public void AButtonOverAFilmIsStillClicked() {
        int n = 0;
        var e = Lit(Ink.Red, Ink.Blue, null, Yes);
        e.Desk.Framed = img => {
            for (int x = 0; x < 2000; x += 100) Turning(n).Fill(img, new(x, 545, x + 10, 548));
            n++;
        };
        var (ok, note, _) = e.Do(Delete);
        Assert.IsTrue(ok, note);
        Assert.AreEqual(1, e.Asks.Count);
    }

    /// <summary>While our own windows step aside, just before the click.</summary>
    [TestMethod] public void ARowThatMovesInTheLastMomentIsNotClicked() {
        var e = Lit(Ink.Red, Ink.Blue, null, Yes);
        e.Desk.Aways = () => e.Desk.Framed = img => Ink.Green.Fill(img, new(600, 545, 800, 555));
        Assert.IsFalse(e.Do(Delete).Ok);
        Same([], e.Desk.Done);
    }

    [TestMethod] public void ABlinkingCaretInTheRowDoesNotStopTheClick() {
        for (int late = 0; late < 10; late++) {
            int n = late;
            var e = Lit(Ink.Red, Ink.Blue, null, Yes);
            e.Desk.Framed = img => {
                if (n++ / 5 % 2 == 0) Ink.Green.Fill(img, new(600, 540, 602, 560));
            };
            var (ok, note, _) = e.Do(Delete);
            Assert.IsTrue(ok, $"{late}: {note}");
        }
    }

    [TestMethod] public void ARowThatKeepsChangingDoesNotStopTheClick() {
        int n = 0;
        var e = Lit(Ink.Red, Ink.Blue, null, Yes);
        e.Desk.Framed = img => Turning(n++).Fill(img, new(200, 545, 400, 555));
        Assert.IsTrue(e.Do(Delete).Ok);
        Same(["at 1150 600"], e.Desk.Done);
    }

    [TestMethod] public void ASpotJudgedBeforeIsComparedOnceTheUserAgreesToo() {
        bool changes = false;
        var e = Lit(Ink.Red, Ink.Blue, e => {
            if (!changes) return;
            e.Desk.Hovered = null;
            e.Desk.Paint = [(Ink.Green, Spot)];
        }, Yes);
        Assert.IsTrue(e.Do(Delete).Ok);
        e.Desk.Hover(1150, 600);
        changes = true;
        Assert.IsFalse(e.Do(Delete).Ok);
        Assert.AreEqual((1, 1), (asked.Count, e.Desk.Done.Count));   // it was not judged again
    }

    [TestMethod] public void AChangeWhileTheUserIsAskedStopsTheClick() {
        var e = Lit(Ink.Red, Ink.Blue, e => {
            e.Desk.Hovered = null;
            e.Desk.Paint = [(Ink.Green, Spot)];
        }, Yes);
        var (ok, note, _) = e.Do(Delete);
        Assert.IsFalse(ok, note);
        Has("用户同意了，但这时点位处的画面已经变了", note);
        Same([], e.Desk.Done);
    }

    [TestMethod] public void APointThatKeepsChangingIsClickedAndSaid() {
        var e = Window(Yes);
        var flips = new Queue<Ink>([Ink.Blue, Ink.Green, new(255, 255, 0)]);
        e.Desk.Framed = img => (flips.Count > 0 ? flips.Dequeue() : new(9, 9, 9)).Fill(img, Spot);   // a video under the point: different on every frame
        var (ok, note, _) = e.Do(Click);
        Assert.IsTrue(ok);
        Has("一直在变", note);
    }

    [TestMethod] public void AnUnreadableJudgeLetsTheClickGoAndSaysSo() {
        var (ok, note, _) = Window("看不清").Do(Click);
        Assert.IsTrue(ok);
        Has("核对没做成", note);
    }

    [TestMethod] public void WithoutAJudgeTheClickGoes() {
        var e = Window();
        e.Judge = null;
        Assert.IsTrue(e.Do(Click).Ok);
    }

    [TestMethod] public void AMovedWindowVoidsItsPictures() {
        var e = Window();
        e.Desk.At = new(150, 50);
        var (ok, note, _) = e.Do(Click);
        Assert.IsFalse(ok);
        Has("移动过", note);
        Same([], e.Desk.Clicks);
    }

    /// <summary>The app draws an eraser-size square under the pointer, wherever it is.</summary>
    static void Preview(StageEx e, int size = 20) => e.Desk.Hovered = p =>
        e.Desk.Paint = [(Ink.White, new(p.X - 100 - size, p.Y - 50 - size, p.X - 100 + size, p.Y - 50 + size))];

    /// <summary>The colour at the middle of the close-up the judge was sent in its i-th call.</summary>
    Ink Sent(int i) {
        string url = Parts(i)[2]!["image_url"]!["url"]!.GetValue<string>();
        var img = ImageFile.Load(tmp.Put($"{i}.png", Convert.FromBase64String(url[(url.IndexOf(',') + 1)..])));
        return Ink.Of(img, img.Width / 2, img.Height / 2);
    }

    [TestMethod] public void WhatTheAppDrawsUnderThePointerDoesNotHideTheTarget() {
        var e = Window(Yes);
        var bare = Ink.Of(e.Desk.Capture().Image, 1050, 550);
        Preview(e);
        var (ok, note, _) = e.Do(Click);
        Assert.IsTrue(ok, note);
        Assert.AreEqual(1, asked.Count);
        Assert.AreNotEqual(Ink.White, bare);
        Assert.AreEqual(bare, Sent(0));   // not the white square
    }

    [TestMethod] public void ARejectedSpotThePointerChangedIsJudgedAsItIsNow() {
        var e = Window(No, Yes);   // a button that shows only under the pointer
        Preview(e);
        var (ok, note, _) = e.Do(Click);
        Assert.IsTrue(ok, note);
        Assert.AreEqual(2, asked.Count);
        Assert.AreEqual(Ink.White, Sent(1));
        Has("十字落在红色方块", note);
    }

    [TestMethod] public void RejectedBeforeAndAfterIsNotDone() {
        foreach (var (act, no) in ((JsonObject, string)[])[(Click, No), (Drag, DragNo)])
            foreach (string again in (string[])[no, "看不清"]) {   // a second reply that makes no sense does not lift the rejection
                asked.Clear();
                var e = Window(no, again);
                Preview(e);
                Assert.IsFalse(e.Do(act).Ok);
                Assert.AreEqual(2, asked.Count);
                Assert.IsTrue(e.Desk.Clicks.Count > 0 && e.Desk.Done.Count == 0);
                Assert.AreEqual(2, e.Pictured()!.Count);
            }
    }

    // ---------- a list of steps ----------

    /// <summary>The steps judged ahead and done in turn, as the session does.</summary>
    static List<Acted> Steps(StageEx e, params JsonObject[] acts) => Run(async () => {
        await e.Begin(acts);
        var all = new List<Acted>();
        foreach (var a in acts) all.Add(await e.Act(a, []));
        e.Finish();
        return all;
    });

    static JsonObject Beside(int by) => Click.With("x", 538 + by);

    [TestMethod] public void AListJudgesTheFrameBeforeThePointerMoved() {
        var e = Window(No, Yes, Yes);
        Preview(e, 60);   // wide enough to cover the second point as well
        var bare = Ink.Of(e.Desk.Capture().Image, 1050, 550);
        var (ok, note, _) = Steps(e, Beside(0), Beside(5))[0];
        Assert.IsTrue(ok, note);
        Same([bare, bare, Ink.White], Enumerable.Range(0, 3).Select(Sent));
    }

    [TestMethod] public void AListIsJudgedAtOnceAndDoneInOrder() {
        var e = Window();
        var order = new List<string>();
        TaskCompletionSource both = new(), clicked = new();
        e.Judge = async (messages, think, cancel) => {
            int k = order.Count;
            order.Add("asked");
            if (k == 1) both.SetResult();
            await (k == 0 ? both : clicked).Task.WaitAsync(TimeSpan.FromSeconds(10));   // the second takes until the first is done
            order.Add("judged");
            return new(Yes);
        };
        e.Desk.After = () => {
            order.Add("clicked");
            clicked.TrySetResult();
        };
        var all = Steps(e, Beside(0), Beside(100));
        Assert.IsTrue(all.All(x => x.Ok), string.Join('\n', all));
        Same(["asked", "asked", "judged", "clicked", "judged", "clicked"], order);
    }

    [TestMethod] public void ASpotAnEarlierStepChangedIsJudgedOnceMore() {
        var e = Window(Yes, Yes, Yes);
        e.Desk.After = () => e.Desk.Paint = [(Ink.Blue, All)];   // the first click lights up where the second goes
        var all = Steps(e, Beside(0), Beside(100));
        Assert.IsTrue(all.All(x => x.Ok), string.Join('\n', all));
        Assert.AreEqual(3, asked.Count);
    }

    [TestMethod] public void AMenuThatSticksOutOfTheWindow() {
        var e = Window(Yes);
        var (l, t, r, b) = StageDesk.Frame;
        var menu = new Rect(r - 40, b - 60, r + 80, b + 100);
        e.Desk.Open = [1, 2];
        e.Desk.Popup = _ => (Shots.Plain(120, 160, 0, 0, 255), menu);
        Assert.AreEqual(StageDesk.Frame, e.Snap().At);   // what is compared keeps its size
        var (img, at) = e.Snap(true);
        Assert.AreEqual((new Rect(l, t, r + 80, b + 100), (r + 80 - l, b + 100 - t)), (at, (img.Width, img.Height)));
        Assert.AreEqual((Ink.Blue, Ink.Gray), (Ink.Of(img, r + 70 - l, b + 90 - t), Ink.Of(img, 5, b + 90 - t)));
        e.Look(null, "high");
        var seen = e.Eyed!.Frame.Image;
        Assert.AreEqual((r - l, b - t), (seen.Width, seen.Height));
        int n = e.Pics.Count;
        var (shot, size) = e.Pic(n);
        int On(int v) => (int)Math.Round((double)v * size.Width / (shot.Right - shot.Left));
        var (ok, note, _) = e.Do(new JsonObject { ["do"] = "click_at", ["img"] = n, ["x"] = On(r + 20 - l), ["y"] = On(b + 50 - t), ["name"] = "撤回" });
        Assert.IsTrue(ok, note);
        Assert.IsTrue(Math.Abs(e.Desk.Last.X - r - 20) <= 2 && Math.Abs(e.Desk.Last.Y - b - 50) <= 2, e.Desk.Clicks[^1]);
        Has("不在窗口里", e.Do(new JsonObject { ["do"] = "click_at", ["img"] = n, ["x"] = 5, ["y"] = size.Height - 5, ["name"] = "空处" }).Note);
        w.Screens = new(0, 0, r + 10, b + 10);   // no further than the screen
        Assert.AreEqual(new Rect(l, t, r + 10, b + 10), e.Snap(true).At);
    }

    /// <summary>To ask a shadow to draw itself is enough to turn it white on screen.</summary>
    [TestMethod] public void AShadowIsNotAskedToDrawItself() {
        var e = Window(Yes);
        var plain = e.Snap(true);
        var (l, t, r, b) = StageDesk.Frame;
        var asked = new List<nint>();
        (e.Desk.Open, w.Shadow) = ([1, 2, 3], 2);
        e.Desk.Popup = h => {
            asked.Add(h);
            return h == 2 ? (Shots.Plain(r - l + 40, b - t + 40, 255, 255, 255), new(l - 20, t - 20, r + 20, b + 20)) : (Shots.Plain(10, 10, 0, 0, 255), new(l, t, l + 10, t + 10));
        };
        foreach (bool wide in (bool[])[false, true]) {
            var (img, at) = e.Snap(wide);
            Assert.AreEqual(plain.At, at);
            Assert.AreEqual((Ink.Blue, Ink.Of(plain.Image, 1050, 550)), (Ink.Of(img, 5, 5), Ink.Of(img, 1050, 550)));
        }
        Assert.IsFalse(asked.Contains(2));
    }

    [TestMethod] public void AChangeWhileOurWindowsStepAsideStopsTheClick() {
        foreach (var (act, yes) in ((JsonObject, string)[])[(Click, Yes), (Drag, DragYes)]) {
            var e = Window(yes);
            e.Desk.Aways = () => e.Desk.Paint.Add((Ink.Blue, All));
            var (ok, note, _) = e.Do(act);
            Assert.IsFalse(ok);
            Has("画面变了，未执行", note);
            Assert.IsTrue(e.Desk.Clicks.Count > 0 && e.Desk.Done.Count == 0);
        }
    }
}
