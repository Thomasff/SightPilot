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
                StallS = 0.2, AppearS = 0.05 },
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
        Assert.AreEqual("met", Wait(Change, (0.05, Dot()), (0.1, Dot(color: Ink.White)), (0.2, Dot(300))).End);
        Same([true, false, true], seen);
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
    (double, Action)[] Flips(int until) => [.. Enumerable.Range(1, until - 1).Select(i => (0.02 * i, Dot(color: i % 2 == 0 ? Ink.Blue : Ink.Red)))];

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
