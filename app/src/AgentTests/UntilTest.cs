using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using static SightPilot.AgentTests.Stage;

namespace SightPilot.AgentTests;

/// <summary>test_until.py: waiting on a condition with a painted window and a scripted judge. Times are shortened.</summary>
[TestClass] public class UntilTest {
    readonly Halt halt = new();
    StageWindows w = null!;
    StageEx e = null!;
    readonly List<JsonArray> asked = [];
    double took;

    public UntilTest() => Fresh();

    void Fresh() {
        w = new(halt);
        e = new(w, halt, new StageDesk(halt) { Page = Shots.Plain(800, 600, 255, 255, 255) }, new() {
            Overlay = new StageOverlay(), Reader = new StageReader(),
            Pace = new() { StillS = 0.12, AskStillS = 0.12, PollS = 0.01, IdleS = 0.01, RestlessS = 0.4, TreeS = 0.02, AskGapS = 0.05, AskGapMaxS = 0.2, AskMovingS = 0.15,
                StallS = 0.2, AppearS = 0.05, SmallS = 0.12, UnderS = 0.3, TrailS = 0.4, NoticeS = 0.12 },
        }) { Sparse = true };
        asked.Clear();
    }

    StageDesk D => e.Desk;

    /// <param name="a">What of the action is not the same every time.</param>
    /// <param name="stop">When the user cuts in.</param>
    /// <param name="script">What happens so many seconds from the start.</param>
    Waited Wait(string a, double? stop, params (double At, Action Do)[] script) => Run(async () => {
        var act = A("""{"do":"wait","max":5}""");
        foreach (var (key, value) in A(a)) act[key] = value?.DeepClone();
        var loop = Loop.Here;
        foreach (var (at, todo) in script) loop.Later(at, todo);
        double start = Clock.Now;
        var got = await e.WaitUntil(act, () => Clock.Now - start > stop);
        took = Clock.Now - start;
        return got;
    });

    Waited Wait(string a, params (double At, Action Do)[] script) => Wait(a, null, script);

    void Draw(Ink color, Rect box) => color.Fill(D.Page, box);
    Action Dot(int x = 100, int y = 100, Ink? color = null, int n = 40) => () => Draw(color ?? Ink.Blue, new(x, y, x + n, y + n));

    /// <summary>What the judge answers in turn, 否 after that.</summary>
    void Replies(params string[] says) {
        var left = new Queue<string>(says);
        e.Judge = (messages, think, cancel) => {
            asked.Add(messages[0]["content"]!.AsArray());
            string r = left.Count > 0 ? left.Dequeue() : "否";
            return Task.FromResult(new Reply(r.Contains('{') ? r : PyJson.Write(new JsonObject { ["now"] = "轮到白方", ["answer"] = r }), Usage: new() { ["prompt_tokens"] = 9 }));
        };
    }

    const string Change = """{"until":"change"}""";
    bool Drifted() => Run(e.Drifted);

    // ---------- change ----------

    [TestMethod] public void ChangeWaitsUntilItStops() {
        e.Look();
        var (ok, note, end) = Wait(Change, (0.05, Dot()), (0.13, Dot(200)), (0.21, Dot(300)));
        Assert.AreEqual((true, "met"), (ok, end));
        Assert.IsTrue(took is > 0.32 and < 2, $"{took}");   // 0.12 after the last of them
        Has("附图 2（窗口，现在的样子），和图 1 比", note);   // picture 1 is how it was: not sent again
        Has("图 2 上", note);
    }

    [TestMethod] public void ItIsToldAsAChangeBeginsAndGoesBack() {
        var seen = new List<bool>();
        e.Noticed = seen.Add;
        void Wide(Ink color) => Draw(color, new(100, 100, 400, 200));
        Assert.AreEqual("met", Wait("""{"until":"change","still":0.12}""", (0.05, () => Wide(Ink.Blue)), (0.15, () => Wide(Ink.Red)), (0.24, () => Wide(Ink.White)), (0.35, Dot(300))).End);
        Same([true, false, true], seen);
        seen.Clear();
        Fresh();
        e.Noticed = seen.Add;
        Assert.AreEqual("timeout", Wait("""{"until":"change","max":0.4}""", (0.05, () => Wide(Ink.Blue)), (0.1, () => Wide(Ink.White))).End);
        Same([], seen);   // gone too soon to tell of
    }

    [TestMethod] public void WhatThePointerBringsAboutIsNoChange() {
        Node row = Node("标准 计算器", new(100, 150, 400, 200), "列表项目"), canvas = Node("画布", new(100, 250, 900, 650));
        Rect bar = new(380, 100, 390, 400), light = new(0, 100, 300, 150), other = new(500, 300, 540, 340);
        bool pressed = false;
        void Over(int x, int y) => w.Mouse = new(x, y);
        void Bar() => Draw(Ink.Red, bar);
        void Light() => Draw(Ink.Red, light);
        void Other() => Draw(Ink.Red, other);
        foreach (var (name, change, end, sparse, box) in ((string, Action, string, bool, bool)[])[
                     ("a scroll bar", Bar, "timeout", false, false),
                     ("a row lights up beside it", () => { Over(200, 170); Bar(); Light(); }, "timeout", false, false),
                     ("a row, the pointer never moved", Light, "met", false, false),
                     ("a click", () => { pressed = true; Bar(); }, "met", false, false),
                     ("the view changed too", () => { D.Shows = () => [canvas]; Bar(); }, "met", false, false),
                     ("something else", Other, "met", false, false),
                     ("on a canvas", () => { Over(600, 400); Other(); }, "met", false, false),
                     ("where the view tells little", Bar, "met", true, false),
                     ("the box asked for", Bar, "met", false, true)]) {
            Fresh();
            pressed = false;
            var seen = new List<bool>();
            e.Nodes = [row, canvas];
            D.Shows = () => [row, canvas];
            (e.Sparse, e.Handled, e.Noticed) = (sparse, () => pressed, seen.Add);
            e.Look(null, "high");
            var got = Wait(box ? """{"until":"change","max":0.5,"img":1,"box":[0,0,800,600]}""" : """{"until":"change","max":0.5}""", (0.05, change));
            Assert.AreEqual(end, got.End, name);
            Assert.AreEqual(end == "met" && name != "the view changed too" ? "True" : "", string.Join(' ', seen), name);
        }
    }

    // ---------- lit up under the pointer, and blinking ----------

    static readonly Rect Button = new(100, 100, 240, 140);
    Action Lit(bool on, Rect? box = null) => () => Draw(on ? Ink.Gray : Ink.White, box ?? Button);
    Action Point(int x, int y, Action? and = null) => () => {
        w.Mouse = new(D.At.X + x, D.At.Y + y);
        and?.Invoke();
    };

    void Pointed(Func<bool>? handled = null) {
        Fresh();
        (e.Handled, D.At) = (handled ?? (() => false), new(100, 50));
        (e.Pace.RestlessS, e.Pace.AskMovingS, e.Pace.NoticeS) = (2, 2, 0.25);   // in proportion to the others, as they really are
        Point(600, 500)();
        e.Look();
    }

    const string Short = """{"until":"change","max":1.2}""";

    [TestMethod] public void WhatLightsUpUnderThePassingPointerIsNoChange() {
        Pointed();
        Rect next = new(100, 300, 240, 340);
        var seen = new List<bool>();
        e.Noticed = seen.Add;
        Assert.AreEqual("timeout", Wait(Short, (0.05, Point(150, 120, Lit(true))), (0.2, Point(150, 320, () => {
            Lit(false)();
            Lit(true, next)();
        })), (0.35, Point(600, 500, Lit(false, next)))).End);
        Same([], seen);
    }

    [TestMethod] public void ItPassesWhileSomethingSmallHadChangedAlready() {
        Pointed();
        e.Pace.SmallS = 0.6;
        Assert.AreEqual("timeout", Wait(Short, (0.05, Lit(true, Cursor)), (0.15, Point(150, 120, Lit(true))), (0.35, Point(600, 500, () => {
            Lit(false)();
            Lit(false, Cursor)();
        }))).End);
    }

    [TestMethod] public void WhereThePointerStaysIsToldOnce() {
        Pointed();
        Assert.AreEqual("met", Wait(Short, (0.05, Point(150, 120, Lit(true)))).End);
        Assert.IsTrue(took > 0.33, $"{took}");
        Assert.AreEqual("timeout", Wait(Short, (0.05, Point(600, 500, Lit(false))), (0.4, Point(150, 120, Lit(true)))).End);   // off, and there again
        Assert.AreEqual("met", Wait(Short, (0.05, () => Draw(Ink.Red, Button))).End);   // a third look
    }

    [TestMethod] public void WhatStaysAfterThePointerLeftIsAChange() {
        Pointed();
        Assert.AreEqual("met", Wait(Short, (0.05, Point(150, 120, Lit(true))), (0.2, Point(600, 500))).End);
        Assert.IsTrue(took > 0.5, $"{took}");
    }

    [TestMethod] public void AChangeThePointerDidNotBringIsToldAtOnce() {
        foreach (var (name, act, handled) in ((string, Action, bool)[])[
                     ("the pointer rests elsewhere", Lit(true), false),
                     ("it moved, but not there", Point(600, 400, Lit(true)), false),
                     ("it is over another window", () => { w.Above = 7; Point(150, 120, Lit(true))(); }, false),
                     ("more than a control", Point(150, 120, Lit(true, new(0, 0, 800, 300))), false),
                     ("a click", Point(150, 120, Lit(true)), true)]) {
            Pointed(() => handled);
            e.Pace.UnderS = 2;
            Assert.AreEqual("met", Wait(Short, (0.05, act)).End, name);
        }
    }

    /// <summary>A box that is all button: its share counts of the window.</summary>
    [TestMethod] public void UnderThePointerWithinABox() {
        Pointed();
        string box = $$"""{"until":"change","max":0.8,"img":1,"box":[128,128,307,179]}""";
        Assert.AreEqual("timeout", Wait(box, (0.05, Point(150, 120, Lit(true))), (0.2, Point(600, 500, Lit(false)))).End);
        Assert.AreEqual("met", Wait(box, (0.05, Point(150, 120, Lit(true)))).End);
    }

    [TestMethod] public void WhatKeepsMovingUnderThePointerIsToldInTheEnd() {
        Pointed();
        e.Pace.RestlessS = 0.8;
        Assert.AreEqual("moving", Wait("""{"until":"change","max":3}""", [(0.02, Point(150, 120)), .. Enumerable.Range(1, 140).Select(i => (0.02 * i, (Action)(() => {
            Lit(false)();
            Lit(true, new(100, 100, 110 + i % 7 * 20, 140))();
        })))]).End);
        Assert.IsTrue(took < 2.5, $"{took}");
    }

    [TestMethod] public void AClickAfterWhereItStayedCounts() {
        bool clicked = false;
        Pointed(() => clicked);
        Assert.AreEqual("met", Wait(Short, (0.05, Point(150, 120, Lit(true)))).End);
        Assert.AreEqual("met", Wait(Short, (0.05, () => {
            clicked = true;
            Lit(false)();   // a menu that closes
        })).End);
    }

    /// <summary>In whatever window, a while ago: what comes later is no more likely of their doing.</summary>
    [TestMethod] public void AClickLongAgoDoesNotMakeEverythingAChange() {
        Pointed(() => true);
        e.Rested = () => 10;
        Assert.AreEqual("timeout", Wait(Short, (0.05, Point(150, 120, Lit(true))), (0.2, Point(600, 500, Lit(false)))).End);
        e.Pace.SmallS = 0.25;
        Assert.AreEqual("timeout", Wait(Short, Blinks(0.15, 7)).End);
    }

    /// <summary>While the model was thinking.</summary>
    [TestMethod] public void ThePointerCameBeforeTheWaitBegan() {
        Pointed();
        Point(150, 120, Lit(true))();
        Assert.AreEqual("timeout", Wait(Short, (0.2, Point(600, 500, Lit(false)))).End);
    }

    [TestMethod] public void AnActionOfOursEndsWhatWasKnown() {
        Pointed();
        Assert.AreEqual("met", Wait(Short, (0.05, Point(150, 120, Lit(true)))).End);
        e.Do("""{"do":"key","keys":"down"}""");
        e.Look();
        Assert.AreEqual("met", Wait(Short, (0.05, Lit(false))).End);
    }

    /// <summary>The mark of a move just made, on a square that was empty.</summary>
    [TestMethod] public void WhatBlinksAndThenRestsOtherwiseIsAChange() {
        Pointed();
        e.Pace.SmallS = 0.25;
        Assert.AreEqual("met", Wait("""{"until":"change","max":6}""", [.. Blinks(0.15, 7)]).End);
        Assert.IsTrue(took > 3.5, $"{took}");
        Fresh();
        Pointed();
        e.Pace.SmallS = 0.25;
        Assert.AreEqual("met", Wait("""{"until":"change","max":2}""", [.. Blinks(0.15, 6), (1.0, () => Draw(Ink.Red, Cursor))]).End);
    }

    [TestMethod] public void BlinkingDoesNotVoidTheNextStep() {
        Pointed();
        e.Pace.SmallS = 0.25;
        Assert.AreEqual("met", Wait(Short, [.. Blinks(0.15, 6), (0.95, Dot(500, n: 100))]).End);
        Lit(true, Cursor)();
        Assert.IsFalse(Drifted());
        Draw(Ink.Red, Cursor);
        Assert.IsTrue(Drifted());
    }

    [TestMethod] public void AButtonThatGoesBackByItselfIsAChange() {
        Pointed();
        Assert.AreEqual("met", Wait(Short, (0.05, Lit(true))).End);    // 发送 becomes 停止
        Assert.AreEqual("met", Wait(Short, (0.05, Lit(false))).End);   // and 发送 again
    }

    static readonly Rect Cursor = new(300, 300, 312, 326);
    (double, Action)[] Blinks(double every, int times) => [.. Enumerable.Range(1, times).Select(i => (every * i, Lit(i % 2 == 1, Cursor)))];

    [TestMethod] public void ABlinkingCursorIsNoChange() {
        Pointed();
        e.Pace.SmallS = 0.25;
        var seen = new List<bool>();
        e.Noticed = seen.Add;
        Assert.AreEqual("timeout", Wait(Short, Blinks(0.15, 7)).End);   // on each time longer than something large has to rest
        Same([], seen);
        Assert.AreEqual("timeout", Wait("""{"until":"change","max":0.5}""", (0.05, Lit(false, Cursor)), (0.2, Lit(true, Cursor))).End);   // known in the next wait
        Assert.AreEqual("met", Wait("""{"until":"change","max":3}""", [.. Blinks(0.15, 7), (0.7, Dot(500, n: 100))]).End);   // nor does it hide another change
        Assert.IsTrue(took is > 0.7 and < 2, $"{took}");
    }

    /// <summary>With the times as they really are, and a cursor as a terminal draws it.</summary>
    [TestMethod] public void ACursorAndThePointerAtTheRealPace() {
        Pointed();
        DeskPace real = new();
        (e.Pace.StillS, e.Pace.PollS, e.Pace.IdleS, e.Pace.RestlessS, e.Pace.SmallS, e.Pace.UnderS, e.Pace.TrailS, e.Pace.NoticeS) =
            (real.StillS, real.PollS, real.IdleS, real.RestlessS, real.SmallS, real.UnderS, real.TrailS, real.NoticeS);
        var seen = new List<bool>();
        e.Noticed = seen.Add;
        Assert.AreEqual("timeout", Wait("""{"until":"change","max":6}""",
            [.. Blinks(0.6, 10), (0.7, Point(150, 120, Lit(true))), (1.3, Point(600, 500, Lit(false))), (3, Point(150, 120, Lit(true))), (3.7, Point(600, 500, Lit(false)))]).End);
        Same([], seen);
    }

    [TestMethod] public void ABlinkingCursorThatMovedOnIsAChange() {
        Pointed();
        e.Pace.SmallS = 0.25;
        Assert.AreEqual("met", Wait("""{"until":"change","max":2}""", [.. Blinks(0.15, 6), (1.0, Lit(true, new(400, 300, 412, 326)))]).End);
        Assert.IsTrue(took > 1.2, $"{took}");
    }

    [TestMethod] public void BlinkingAndThePointerAskNoJudge() {
        Pointed();
        e.Pace.SmallS = 0.25;
        Replies();
        Assert.AreEqual("timeout", Wait("""{"until":"ask","ask":"好了吗","max":1.2}""",
            [.. Blinks(0.15, 7), (0.32, Point(150, 120, Lit(true))), (0.5, Point(600, 500, Lit(false)))]).End);
        Assert.AreEqual(1, asked.Count);
    }

    // ---------- what the model leaves out ----------

    /// <summary>A part of the window as picture 1 has it, which is 1.28 times as large.</summary>
    static string On1(int l, int t, int r, int b) => $"[{string.Join(',', new[] { l, t, r, b }.Select(v => (int)Math.Round(v * 1.28)))}]";
    static readonly string Skip = $$"""{"until":"change","max":0.6,"img":1,"skip":[{{On1(90, 90, 210, 210)}},{{On1(290, 90, 350, 150)}}]}""";
    (double, Action)[] Clock2(int until) => [.. Flips(until).Concat(Enumerable.Range(1, until - 1).Select(i => (0.02 * i, Dot(300, color: i % 2 == 0 ? Ink.Red : Ink.Blue))))];

    [TestMethod] public void SeveralPlacesAreLeftOut() {
        e.Look();
        var (_, note, end) = Wait(Skip, Clock2(25));
        Assert.AreEqual("timeout", end);
        Has("skip 跳过的地方有变化", note);
        Assert.IsFalse(Drifted());
        Dot(300, color: Ink.Red)();
        Assert.IsFalse(Drifted());   // there
        Dot(500)();
        Assert.IsTrue(Drifted());
        Fresh();
        e.Look();
        (_, note, end) = Wait(Skip, [.. Clock2(25), (0.1, Dot(500, 400))]);
        Assert.AreEqual("met", end);
        Has("1 处", note);   // no word of the others
    }

    [TestMethod] public void ThePartIsNamedByAPictureOfIt() {
        foreach (var (name, x, end) in ((string, int, string)[])[("outside", 600, "timeout"), ("inside", 200, "met")]) {
            Fresh();
            e.Look();
            e.Look(new(128, 128, 512, 512), null, 1);
            var got = Wait("""{"until":"change","max":0.4,"img":2}""", (0.05, Dot(x, 200)));
            Assert.AreEqual(end, got.End, name);
            Has("图 3（盯的区域，现在的样子）", got.Note);
            Assert.AreEqual(e.Pics[2].At, e.Pics[3].At);
        }
        Assert.IsFalse(Wait("""{"until":"change","img":"棋盘"}""").Ok);
        Fresh();
        e.Look();
        Assert.AreEqual("met", Wait("""{"until":"change","max":0.4,"img":1}""", (0.05, Dot(600))).End);
    }

    /// <summary>What a look at a part has shown is not sent again as it was before the wait.</summary>
    [TestMethod] public void APartLookedAtIsKnown() {
        e.Look();
        e.Look(new(128, 128, 512, 512), null, 1);
        Has("和图 1 比", Wait(Change, (0.05, Dot(600))).Note);   // nothing had changed there: the whole is known still
        Fresh();
        e.Look();
        e.Look(new(128, 128, 512, 512), null, 1);
        D.Pressing = Dot(200, 200);
        e.Do("""{"do":"key","keys":"down","check":{"img":2,"detail":"low"}}""");
        Run(e.Motion);
        e.Pictured();
        string note = Wait("""{"until":"change","max":0.4,"img":2}""", (0.05, Dot(300, 200))).Note;
        Has("附图 4（盯的区域，现在的样子），和图 3 比", note);
        Lacks("等之前的样子", note);
    }

    /// <summary>A video in the middle: most of the box is left out, and what surrounds it is watched.</summary>
    [TestMethod] public void AHoleInABox() {
        foreach (var (name, x, y, end) in ((string, int, int, string)[])[("in the hole", 300, 250, "timeout"), ("around it", 104, 104, "met"), ("outside", 700, 500, "timeout")]) {
            Fresh();
            e.Look();
            Assert.AreEqual(end, Wait($$"""{"until":"change","max":0.4,"img":1,"box":{{On1(100, 100, 600, 500)}},"skip":[{{On1(150, 150, 550, 450)}}]}""", (0.05, Dot(x, y))).End, name);
        }
    }

    [TestMethod] public void WhatIsLeftOutHoldsForOneWait() {
        e.Look();
        Assert.AreEqual("timeout", Wait(Skip, (0.05, Dot())).End);
        Assert.AreEqual("met", Wait("""{"until":"change","max":0.6}""", (0.05, Dot(color: Ink.Red))).End);
    }

    [TestMethod] public void AskLeavesOutToo() {
        e.Look();
        Replies();
        Assert.AreEqual("timeout", Wait($$"""{"until":"ask","ask":"好了吗","max":0.5,"img":1,"skip":{{On1(90, 90, 210, 210)}}}""", Flips(20)).End);   // one alone needs no list around it
        Assert.AreEqual(1, asked.Count);
    }

    /// <summary>Reads a line, given where it is in the window, unless the picture is black there.</summary>
    /// <param name="left">Where the picture begins in the window; top the same.</param>
    sealed class PaintedReader(int left, int top, params (string Text, Rect Box)[] lines) : StageReader(lines), ITextReader {
        public new JsonArray Read(Picture picture) {
            base.Read(picture);
            return [.. Lines.Where(x => picture.Data[((x.Box.Top - top) * picture.Width + x.Box.Left - left) * 4] != 0)
                .Select(x => new JsonObject { ["text"] = x.Text, ["box"] = new JsonArray(x.Box.Left - left, x.Box.Top - top, x.Box.Right - left, x.Box.Bottom - top) })];
        }
    }

    [TestMethod] public void TextIsNotReadWhereItIsLeftOut() {
        string skip = $$""" "text":"完成","img":1,"skip":[{{On1(90, 90, 210, 210)}}] """, box = $$""","box":{{On1(50, 50, 600, 500)}}""";
        foreach (bool boxed in (bool[])[false, true]) {
            Fresh();
            var r = new PaintedReader(boxed ? 50 : 0, boxed ? 50 : 0, ("完成", new(110, 110, 150, 130)));
            e.Reader = r;
            e.Look();
            string a = $$"""{"max":0.5,{{skip}}{{(boxed ? box : "")}},"until":""";
            Assert.AreEqual("timeout", Wait(a + "\"text\"}", Flips(20)).End);
            Assert.AreEqual(1, r.Sizes.Count);   // nor again as it changes there
            Assert.AreEqual("already", Wait(a + "\"gone\"}").End);
            Assert.AreEqual("met", Wait(a + "\"text\"}", (0.1, () => {
                r.Lines = [.. r.Lines, ("完成", new(310, 310, 330, 330))];
                Dot(300, 300, Ink.White)();
                Dot(400, 300)();
            })).End);
        }
    }

    /// <summary>The view does not say where a text is.</summary>
    [TestMethod] public void WhatIsLeftOutIsNotTakenFromTheTree() {
        (e.Sparse, e.Tree) = (false, "按钮 完成");
        e.Look();
        Assert.AreEqual("timeout", Wait($$"""{"until":"text","text":"完成","max":0.3,"img":1,"skip":[{{On1(90, 90, 210, 210)}}]}""").End);
        e.Text.Broken = "missing";
        Assert.AreEqual("blind", Wait($$"""{"until":"text","text":"完成","max":0.3,"img":1,"skip":[{{On1(90, 90, 210, 210)}}]}""").End);
    }

    [TestMethod] public void WrongSkips() {
        e.Look();
        foreach (var (a, said) in ((string, string)[])[
                     ("""{"until":"change","skip":[[1,2,3,4]]}""", "img"),
                     ("""{"until":"change","img":1,"skip":[[1,2,3]]}""", "skip 写"),
                     ("""{"until":"change","img":1,"skip":"时钟"}""", "skip 写"),
                     ("""{"until":"change","img":1,"skip":[[0,0,9000,10]]}""", "skip 超出图"),
                     ("""{"until":"password","img":1,"skip":[[1,2,30,40]]}""", "skip 不能"),
                     ("""{"until":"change","img":1,"box":[100,100,200,200],"skip":[[90,90,150,210],[150,90,210,210]]}""", "至少留一块")]) {
            var (ok, note, _) = Wait(a);
            Assert.IsFalse(ok, a);
            Has(said, note);
        }
    }

    [TestMethod] public void TheSamePlaceTwiceIsPointedOut() {
        const string Hint = "连着两次都变了";
        string Next(int x, Ink color, int y = 100) => Wait("""{"until":"change","max":0.6}""", (0.03, Dot(x, y, color))).Note;
        e.Look();
        Assert.IsFalse(Next(100, Ink.Blue).Contains(Hint));
        string note = Next(100, Ink.Red);
        Has(Hint, note);
        string add = note[note.IndexOf("\"img\":3,\"skip\"")..];
        Assert.AreEqual("timeout", Wait($$"""{"until":"change","max":0.4,{{add}}}""", (0.03, Dot(color: Ink.Blue))).End);   // as it stands
        Assert.AreEqual("met", Wait("""{"until":"change","max":0.6}""", (0.03, Dot(color: Ink.Red))).End);
        Assert.IsFalse(Next(500, Ink.Blue).Contains(Hint));    // elsewhere
        e.Do("""{"do":"key","keys":"down"}""");
        e.Look();
        Assert.IsFalse(Next(500, Ink.Red).Contains(Hint));     // we did something in between: it may well be the answer
        e.Handled = () => true;
        Assert.IsFalse(Next(500, Ink.Blue).Contains(Hint));    // the user's click
    }

    [TestMethod] public void ThePlacesPointedOutFitTheBox() {
        e.Look();
        string box = $"\"box\":{On1(80, 80, 500, 400)}", a = $$"""{"until":"change","max":0.6,"img":1,{{box}}}""";
        Wait(a, (0.03, Dot()));
        string note = Wait(a, (0.03, Dot(color: Ink.Red))).Note, add = note[note.IndexOf("\"img\":1,\"skip\"")..];
        foreach (var (x, end) in ((int, string)[])[(100, "timeout"), (300, "met")])
            Assert.AreEqual(end, Wait($$"""{"until":"change","max":0.4,{{box}},{{add}}}""", (0.03, Dot(x, color: Ink.Blue))).End);
    }

    [TestMethod] public void ABarThatStaysDoesNotHideTheChangeAfterIt() {
        (e.Sparse, e.Handled) = (false, () => false);
        Assert.AreEqual("met", Wait(Change, (0.05, () => Draw(Ink.Red, new(380, 100, 390, 400))), (0.4, Dot())).End);
        Assert.IsTrue(took > 0.4, $"{took}");
    }

    [TestMethod] public void TextIsReadOnlyWhereTheViewTellsLittle() {
        foreach (bool sparse in (bool[])[true, false]) {
            var r = new StageReader(("科学", new(0, 0, 50, 10)));
            (e.Reader, e.Sparse) = (r, sparse);
            var (_, note, end) = Wait(Change, (0.05, Dot(sparse ? 100 : 300)));
            Assert.AreEqual(("met", sparse, sparse), (end, r.Sizes.Count > 0, note.Contains("文字：科学")));
            Has("画面：变了约", note);
        }
    }

    [TestMethod] public void AChangeSinceTheModelLastLookedCounts() {
        e.Look();
        Dot()();   // while the model was thinking
        Assert.AreEqual("met", Wait(Change).End);
    }

    [TestMethod] public void WhatComesBackIsNoChange() =>
        Assert.AreEqual("timeout", Wait("""{"until":"change","max":0.4}""", (0.05, Dot()), (0.1, Dot(color: Ink.White))).End);

    [TestMethod] public void ATitleBarIsNotWatchedWithTheWindow() {
        D.Title = 30;
        Assert.AreEqual("timeout", Wait("""{"until":"change","max":0.4}""", (0.05, () => Draw(Ink.Gray, new(0, 0, 800, 30)))).End);
        Assert.IsFalse(Drifted());
        Assert.AreEqual("met", Wait(Change, (0.05, Dot(100, 28))).End);   // from the bar into the window
        e.Look();
        Assert.AreEqual("met", Wait($$"""{"until":"change","img":{{e.Pics.Count}},"box":[0,0,400,30]}""", (0.05, Dot(100, 0, n: 20))).End);
    }

    [TestMethod] public void ATitleBarAsksNoJudge() {
        D.Title = 30;
        Replies("否", "否", "否");
        Assert.AreEqual("timeout", Wait("""{"until":"ask","ask":"好了吗","max":0.5}""", (0.05, () => Draw(Ink.Gray, new(0, 0, 800, 30)))).End);
        Assert.AreEqual(1, asked.Count);
    }

    [TestMethod] public void HalfADragIsNotDone() {
        Assert.AreEqual("met", Wait(Change, (0.02, () => w.Held = true), (0.05, Dot()), (0.4, () => w.Held = false)).End);
        Assert.IsTrue(took > 0.5, $"{took}");
    }

    /// <summary>A change every 20 ms.</summary>
    (double, Action)[] Flips(int until) => [.. Enumerable.Range(1, until - 1).Select(i => (0.02 * i, Dot(n: 100, color: i % 2 == 0 ? Ink.Blue : Ink.Red)))];

    [TestMethod] public void NeverStillIsTold() {
        var (_, note, end) = Wait("""{"until":"change","still":0.4}""", Flips(100));   // on a busy computer 0.12 s may pass between two of them
        Assert.AreEqual("moving", end);
        Has("缩小 box", note);
    }

    [TestMethod] public void AnUnseenPictureFromBeforeComesAlong() {
        var (_, note, _) = Wait(Change, (0.05, Dot()));
        Has("附图 1（窗口，等之前的样子）。附图 2（窗口，现在的样子），和图 1 比", note);
        Assert.AreEqual(2, e.Images.Count);
        Assert.AreEqual(Ink.White, Ink.Of(e.Shots[0].Image, 120 * 1024 / 800, 120 * 1024 / 800));
    }

    [TestMethod] public void AnActionNobodyLookedAtSinceIsNotTheChange() {
        e.Sparse = false;
        e.Look();
        Dot()();
        e.Do("""{"do":"key","keys":"down"}""");
        Assert.AreEqual("timeout", Wait("""{"until":"change","max":0.3}""").End);
    }

    // ---------- box ----------

    [TestMethod] public void OnlyTheBoxCountsAndTheWindowMayMove() {
        e.Look();   // 1024 wide for 800: the box is 100..300 in the window
        Assert.AreEqual("timeout", Wait("""{"until":"change","max":0.3,"img":1,"box":[128,128,384,384]}""", (0.05, Dot(500))).End);
        var (_, note, end) = Wait("""{"until":"change","img":1,"box":[128,128,384,384]}""", (0.05, () => D.At = new(300, 200)), (0.1, Dot(150, 150)));
        Assert.AreEqual("met", end);
        int n = e.Pics.Count;
        Assert.AreEqual(new Rect(400, 300, 600, 500), e.Pics[n].At);
        Has($"图 {n} 上 [{Math.Round(44.0 * e.Pics[n].Size.Width / 200)}, ", note);   // 144: the changed cells start there
    }

    [TestMethod] public void OutsideTheBoxStaysUnseenForTheNextWait() {
        e.Look();
        Wait("""{"until":"change","img":1,"box":[128,128,384,384]}""", (0.02, Dot(500)), (0.05, Dot(150, 150)));
        Assert.AreEqual("met", Wait("""{"until":"change","max":0.3}""").End);   // the one at 500 was never told
    }

    [TestMethod] public void BadOnes() {
        e.Look();
        foreach (string a in (string[])["""{"until":"x"}""", """{"until":"text"}""", """{"until":"ask","ask":" "}""", """{"until":"change","max":0}""",
                     """{"until":"change","max":true}""", """{"until":"change","still":99}""", """{"until":"ask","ask":"好了吗"}""", """{"until":"change","box":[0,0,5,5]}""",
                     """{"until":"change","img":1,"box":[0,0,5000,5]}""", """{"until":"change","img":7,"box":[0,0,5,5]}"""]) {
            var (ok, _, end) = Wait(a);
            Assert.AreEqual((false, null), (ok, end), a);
        }
    }

    // ---------- window ----------

    [TestMethod] public void ADialogAResizeAndClosingEndIt() {
        Assert.AreEqual("window", Wait("""{"until":"text","text":"完成"}""", (0.05, () => D.Open = [1, 2])).End);
        Assert.AreEqual("mid", e.WantShot);
        D.Open = [1];
        Assert.AreEqual("resized", Wait(Change, (0.05, () => D.Page = Shots.Plain(700, 600, 0, 0, 0))).End);
        w.Gone = true;
        Assert.AreEqual("closed", Wait(Change).End);
    }

    [TestMethod] public void MinimisedIsWaitedOut() {
        w.Small = true;
        Has("最小化", Wait("""{"until":"change","max":0.1}""").Note);
    }

    [TestMethod] public void TheUserCutsIt() {
        Assert.AreEqual("stopped", Wait(Change, 0.1).End);
        Assert.IsTrue(took < 0.25, $"{took}");
    }

    // ---------- password ----------

    [TestMethod] public void APasswordIsDoneOnceTheFocusLeavesIt() {
        const string Password = """{"until":"password"}""";
        Action Goes(bool? within) => () => D.Password = within;
        D.Password = true;
        var (_, note, end) = Wait(Password, (0.05, Dot()), (0.2, Goes(false)));   // what else changes does not count
        Assert.AreEqual("met", end);
        Assert.IsTrue(took > 0.19, $"{took}");
        Has("已经离开密码框", note);
        D.Password = true;
        Assert.AreEqual("timeout", Wait("""{"until":"password","max":0.4}""", (0.05, Goes(null)), (0.2, Goes(true))).End);   // to a password manager and back
        D.Password = false;
        Assert.AreEqual("already", Wait(Password).End);
    }

    // ---------- text ----------

    [TestMethod] public void TextComesAndGoes() {
        var r = new StageReader(("正在 安装", new(0, 0, 50, 10)));
        e.Reader = r;
        Action Show(string text) => () => {
            r.Lines = [(text, new(0, 0, 50, 10))];
            Dot(color: text.Contains("OK") ? Ink.Red : Ink.Blue)();
        };
        Assert.AreEqual("met", Wait("""{"until":"text","text":"安装ok"}""", (0.1, Show("安装OK"))).End);
        Assert.IsTrue(r.Sizes.Count < 5, $"{r.Sizes.Count}");   // read when the pixels change, not every frame
        Assert.AreEqual("already", Wait("""{"until":"text","text":"安装OK"}""").End);
        Assert.AreEqual("met", Wait("""{"until":"gone","text":"安装OK"}""", (0.1, Show(""))).End);
        Assert.AreEqual("already", Wait("""{"until":"gone","text":"安装OK"}""").End);
    }

    /// <summary>Its second reading finds nothing.</summary>
    sealed class FailingOnce() : StageReader(("安装OK", new(0, 0, 50, 10))), ITextReader {
        public new JsonArray Read(Picture picture) => base.Read(picture) is var read && Sizes.Count == 2 ? [] : read;
    }

    [TestMethod] public void OneReadingThatFailsIsNotGone() {
        var r = new FailingOnce();
        e.Reader = r;
        Assert.AreEqual("stalled", Wait("""{"until":"gone","text":"安装OK"}""", (0.1, Dot())).End);
        Assert.AreEqual(3, r.Sizes.Count);
    }

    /// <summary>It takes its time, as on a whole window.</summary>
    sealed class SlowReader() : StageReader(), ITextReader {
        public readonly List<(double From, double To)> Times = [];
        public new JsonArray Read(Picture picture) {
            double start = Clock.Now;
            Thread.Sleep(400);
            Times.Add((start, Clock.Now));
            return base.Read(picture);
        }
    }

    [TestMethod] public void WhatIsNotThereIsReadAgainAtOnce() {
        var r = new SlowReader();
        e.Reader = r;
        Assert.AreEqual("already", Wait("""{"until":"gone","text":"加载中"}""").End);
        double rest = r.Times[1].From - r.Times[0].To, one = r.Times[0].To - r.Times[0].From;
        Assert.IsTrue(rest < one, $"{rest} s after {one} s");   // else twice as long as it took
    }

    [TestMethod] public void AnyOfSeveralTexts() {
        e.Reader = new StageReader(("安装失败", new(0, 0, 50, 10)));
        var (_, note, end) = Wait("""{"until":"text","text":["完成","失败"]}""");
        Assert.AreEqual("already", end);
        Has("“失败”出现了", note);
        foreach (string bad in (string[])["[]", """["完成",""]""", "[1]"]) Assert.IsFalse(Wait($$"""{"until":"text","text":{{bad}}}""").Ok, bad);
    }

    [TestMethod] public void ItMovedAndThenStoodStillWithoutTheText() {
        Assert.AreEqual("stalled", Wait("""{"until":"text","text":"完成"}""", (0.1, Dot())).End);
        Assert.AreEqual("timeout", Wait("""{"until":"text","text":"完成","max":0.5}""").End);   // nothing ever moved
    }

    [TestMethod] public void TextFromTheTreeWhereThereIsOne() {
        (e.Sparse, e.Tree) = (false, "按钮 完成");
        Assert.AreEqual("already", Wait("""{"until":"text","text":"完成"}""").End);
    }

    [TestMethod] public void NoReader() {
        e.Text.Broken = "missing";
        Assert.AreEqual("blind", Wait("""{"until":"text","text":"完成"}""").End);
    }

    // ---------- question ----------

    [TestMethod] public void AQuestionIsAskedOnlyWhenThePictureChanged() {
        Replies("否", "是");
        var (_, note, end) = Wait("""{"until":"ask","ask":"轮到白方了吗"}""", (0.3, Dot()));
        Assert.AreEqual(("met", 2), (end, asked.Count));
        Has("核对为是：轮到白方", note);
        var content = asked[1];
        Same(["text", "image_url", "image_url", "text"], content.Select(c => c!["type"]!.GetValue<string>()));
        Assert.IsFalse(JsonNode.DeepEquals(content[1], content[2]));
        Assert.IsTrue(JsonNode.DeepEquals(content[1], asked[0][1]));   // before: always as the wait began
        SameJson("""["wait",false,"wait",true]""", e.Judged.SelectMany(j => (JsonNode?[])[j["kind"], j["match"]]));
    }

    [TestMethod] public void MovingAllTheTimeIsAskedLessAndLess() {
        Replies();
        Assert.AreEqual("timeout", Wait("""{"until":"ask","ask":"放完了吗","max":1}""", Flips(50)).End);
        Assert.IsTrue(asked.Count <= 6, $"{asked.Count}");
        // What flips keeps going back to what was asked about, which counts as no change. A bar that grows does not.
        (e.Pace.AskGapS, e.Pace.AskGapMaxS) = (0.4, 10);
        var (judge, at) = (e.Judge!, new List<double>());
        e.Judge = (messages, think, cancel) => {
            at.Add(Clock.Now);
            return judge(messages, think, cancel);
        };
        Wait("""{"until":"ask","ask":"放完了吗","max":3}""", [.. Enumerable.Range(1, 149).Select(i => (0.02 * i, Dot(100 + 4 * i)))]);
        Assert.IsTrue(at.Count > 2, $"{at.Count}");
        for (int i = 1; i < at.Count; i++) Assert.IsTrue(at[i] - at[i - 1] >= 0.4 * Math.Pow(1.5, i - 1), string.Join(' ', at));
    }

    [TestMethod] public void UnclearThreeTimesAndErrors() {
        Replies("看不清", "乱写", "{}");
        Assert.AreEqual("unclear", Wait("""{"until":"ask","ask":"好了吗"}""").End);
    }

    [TestMethod] public void TheUserNeedNotWaitForTheJudge() => Run(async () => {
        double? asking = null;   // from here on: the pictures for it take a while on a busy PC
        var answer = new TaskCompletionSource<Reply>();
        e.Judge = (messages, think, cancel) => {
            asking = Clock.Now;
            return answer.Task;
        };
        var got = await e.WaitUntil(A("""{"do":"wait","until":"ask","ask":"好了吗","max":5}"""), () => Clock.Now - asking > 0.1);
        Assert.AreEqual("stopped", got.End);
        Assert.IsFalse(answer.Task.IsCompleted);
        Assert.IsTrue(Clock.Now - asking < 1, $"{Clock.Now - asking}");
        answer.SetResult(new(""));
        await e.Drain();
        return 0;
    });

    // ---------- after ----------

    [TestMethod] public void DriftedOnlyWithinTheBox() {
        e.Look();
        Wait("""{"until":"change","img":1,"box":[128,128,384,384]}""", (0.05, Dot(150, 150)));
        Dot(500)();
        Assert.IsFalse(Drifted());   // outside the box
        Dot(150, 150, Ink.Red)();
        Assert.IsTrue(Drifted());
        Assert.AreEqual("mid", e.WantShot);
    }
}
