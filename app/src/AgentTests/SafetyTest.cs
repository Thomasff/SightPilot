using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Checks of what keeps the user safe that could be taken out without another test failing.</summary>
[TestClass] public class SafetyTest {
    readonly Halt halt = new();
    readonly LiveWindows w;
    readonly LiveUi ui = new();

    public SafetyTest() => w = new(halt) { Open = { [1] = ("预算.xlsx - Excel", "excel") } };

    LiveEx Ex(Apps? apps = null) => new(null, w, halt, null, 1, ui, new() { Apps = apps ?? new LiveApps(w), Reader = new LiveReader() });

    static Acted Act(LiveEx e, string json) => Stage.Run(() => e.Act(Stage.A(json), []));

    // ---------- a stop holds for what is not sent as input too ----------

    [TestMethod] public void NoTextIsSelectedOnceTheUserTookOver() {
        int selected = 0;
        var hit = Fake.Of<IUIAutomationTextRange>((m, _) => {
            if (m == "Select") selected++;
            return m == "GetText" ? "字" : null;
        });
        var rest = Fake.Of<IUIAutomationTextRange>((_, _) => null);
        var all = Fake.Of<IUIAutomationTextRange>((m, _) => m switch { "FindText" => hit, "Clone" => rest, _ => null });
        var picked = Fake.Of<IUIAutomationTextRangeArray>((m, _) => m == "Length" ? 1 : hit);
        var pattern = Fake.Of<IUIAutomationTextPattern>((m, _) => m switch { "DocumentRange" => all, "GetSelection" => picked, _ => null });
        var node = new Node {
            Element = Fake.Of<IUIAutomationElement>((m, _) => m == "GetCurrentPattern" ? pattern : null),
            Parent = null, Depth = 0, Name = "正文", Type = "编辑", Control = 50004, Rect = new(0, 0, 9, 9), HasText = true,
        };
        var d = new ListedDesk(halt).Ready();
        d.Select(node, "字");
        Assert.AreEqual(1, selected);
        halt.Set();
        Assert.ThrowsException<Halted>(() => d.Select(node, "字"));
        Assert.AreEqual((1, 1), (selected, d.Log.Count));
    }

    [TestMethod] public void NoWindowComesToTheFrontOnceTheUserTookOver() {
        var sent = new List<InputEvent[]>();
        var d = new Window(w, null, halt, 1) { Send = sent.Add };
        w.Focus = 0;
        halt.Set();
        Assert.ThrowsException<Halted>(d.Front);
        Assert.AreEqual(0, sent.Count);
    }

    [TestMethod] public void NothingIsStartedOnceTheUserTookOver() {
        var started = new List<string>();
        w.Page = started.Add;
        w.Shown = _ => 1;
        var e = Ex(new LiveApps(w) { Has = { ["微信"] = [("微信", "w")] }, Starts = started.Add });
        halt.Set();
        foreach (string app in (string[])["微信", "https://example.com/"]) Assert.IsFalse(Act(e, $$"""{"do":"open","app":"{{app}}"}""").Ok);
        Assert.AreEqual(0, started.Count);
        halt.Clear();
        Assert.IsTrue(Act(e, """{"do":"open","app":"微信"}""").Ok);
        Assert.AreEqual("w", started.Single());
    }

    // ---------- windows run as administrator ----------

    [TestMethod] public void AnAppRunAsAdministratorIsNotGoneOnWith() {
        w.Open[4] = ("微信", "weixin");
        w.Locked.Add(4);
        var e = Ex(new LiveApps(w) { Has = { ["微信"] = [("微信", "w")], ["工具"] = [("工具", "t")] }, Starts = _ => {
            w.Open[9] = ("工具", "tool");
            w.Locked.Add(9);
        } });
        Assert.AreEqual(new Acted(false, LiveText.Locked), Act(e, """{"do":"open","app":"微信"}"""));   // open already
        var (ok, note, _) = Act(e, """{"do":"open","app":"工具"}""");
        Assert.IsFalse(ok);
        StringAssert.Contains(note, LiveText.Locked);
        Assert.AreEqual(1, e.D.Hwnd);
    }

    /// <summary>It would keep the input from us that brings another window up.</summary>
    [TestMethod] public void AWindowRunAsAdministratorThatComesUpIsNotGoneOnWith() {
        nint front = 1;
        w.Front = () => front;
        var e = Ex();
        Act(e, """{"do":"key","keys":"alt+a"}""");
        w.Open[9] = ("工具", "tool");
        w.Locked.Add(9);
        front = 9;
        var (ok, note, _) = Act(e, """{"do":"key","keys":"b"}""");
        Assert.IsFalse(ok);
        StringAssert.Contains(note, LiveText.Locked);
        Assert.AreEqual(1, e.D.Hwnd);
    }

    // ---------- the account name ----------

    sealed class Reader(IUIAutomation uia) : WindowReader(uia, 1, "tester", null) {
        public override List<nint> Tops() => [1];
        public override bool Ahead(nint h) => true;
        internal override nint Foreground() => 1;
    }

    /// <summary>The user is called tester here.</summary>
    [TestMethod] public void NothingWithTheAccountNameIsInAView() {
        static IUIAutomationElement Field(string name, string value, params IUIAutomationElement[] kids) {
            var inside = Fake.Of<IUIAutomationElementArray>((m, a) => m == "Length" ? kids.Length : kids[(int)a[0]!]);
            return Fake.Of<IUIAutomationElement>((m, a) => m switch {
                "CachedBoundingRectangle" => new Rect(0, 0, 9, 9),
                "GetCachedChildren" => inside,
                "GetCachedPropertyValue" => (int)a[0]! switch { 30005 => name, 30004 => "编辑", 30003 => 50004, 30019 => false, 30045 => value, _ => null },
                _ => null,
            });
        }
        var root = Field("窗口", "", Field(@"C:\Users\Tester\a.txt", ""), Field("路径", @"C:\Users\TESTER"), Field("别的", "在"));
        var request = Fake.Of<IUIAutomationCacheRequest>((_, _) => null);
        string seen = View.Render(new Reader(Fake.Of<IUIAutomation>((m, _) => m switch {
            "CreateCacheRequest" => request, "ControlViewCondition" => (nint)0, "ElementFromHandleBuildCache" => root, _ => null,
        })).Read());
        Assert.AreEqual("- 编辑 \"窗口\"\n  - 编辑 \"路径\"\n  - 编辑 \"别的\" = 在", seen);
    }

    sealed class Silent : IModel {
        public string Url => "x";
        public string Name => "x";
        public Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) =>
            Task.FromResult(new Reply("{}"));
        public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) =>
            throw new NotSupportedException();
    }

    [TestMethod] public void WindowsAreReadWithoutTheAccountNameUnlessTheUserSaysOtherwise() {
        var shared = new Connection();
        var desktop = new RealDesktop(halt, w, new LiveApps(w)) { Connect = () => shared, Ring = () => { } };
        Loop.Run(async () => {
            foreach (var (setup, kept) in ((string, bool)[])[("{}", true), ("""{"guard":false}""", false), ("""{"guard":true}""", true)]) {
                await desktop.Open(ui, 1, Stage.A(setup), new Silent());
                Assert.IsTrue(shared.Me == (kept ? Connection.User : ""), setup);
            }
        });
    }

    // ---------- commands ----------

    sealed class Agrees : IAsk {
        public int Asked;
        public Answer Allow(string kind, string title, string about, string? detail = null, string? also = null, string? yes = null) => throw new NotSupportedException();
        public Answer AllowCommand(string command, string cwd, string why = "") {
            Asked++;
            return Answer.Yes;
        }
        public void Checking(bool on) { }
    }

    /// <summary>Reviewed or agreed to by the user, but then they stop the task or say something: up to the last moment.</summary>
    [TestMethod] public void NoCommandStartsOnceTheUserCutIn() {
        using var dir = new TempFolder();
        using var parser = new Parser();
        Loop.Run(async () => {
            var tools = new Tools([dir.Path], new() { Backup = new(dir.At("kept"), recycle: File.Delete) }) { Turn = "1.0" };
            var user = new Agrees();
            var runs = new Runs();
            foreach (var (name, review, may, late) in ((string, bool, bool, bool)[])[("a", true, false, false), ("b", false, false, false), ("c", false, true, true), ("d", true, true, false), ("e", false, true, false)]) {
                bool stopped = false;
                var reviewer = new Reviewer(parser.Parse, tools.Ok, tools.Roots, [], [("quick", (_, _) => Task.FromResult<string?>("""{"why":"好","ok":true}"""))]);
                var c = new CommandRunner("", CommandRunner.MainChars, tools, new(runs, reviewer, "k1", () => review), user, [], () => "");
                string file = dir.At(name + ".txt");
                var (ok, note, _) = await c.Run(new() { ["do"] = "run", ["command"] = $"New-Item {name}.txt", ["cwd"] = dir.Path, ["changes"] = new JsonArray(file) }, ["做事"], _ => {
                    stopped = late;
                    return Task.FromResult(may);
                }, () => stopped);
                Assert.AreEqual((may && !late, may && !late), (ok, File.Exists(file)), $"{name}: {note}");
            }
            Assert.AreEqual(3, user.Asked);
            await runs.Close();
        });
    }
}

/// <summary>The same for what the host keeps.</summary>
[TestClass] public class SafetyHostTest : HostPlay {
    static readonly Card Asks = new("action", "点击“发送”？", "邮件");

    [TestMethod] public void TheEndOfATaskStopsItsInput() {
        Play(new(Slow(Click("A")), DONE), [At(0, SAY)]);
        Assert.AreEqual(1, desk.Log.Count(x => x == "unwatch"));
        Play(new((Slow(Click("A")), 5)), [At(0, SAY), At(0.4, Msg("stop"))]);
        Assert.AreEqual(1, desk.Log.Count(x => x == "unwatch"));
    }

    [TestMethod] public void WhileTheUserIsInTheBoxNothingIsTyped() {
        Play(new((Slow(Click("A")), 0.6), DONE), [At(0, SAY), At(0.2, () => desk.Log.Clear()), At(0.3, Box(true)), At(0.4, () => Same(["halt"], desk.Log)), At(0.5, Box(false))]);
        Assert.AreEqual(1, desk.Ex[0].Clicks.Count);
    }

    [TestMethod] public void AQuestionOfATaskThatEndedIsNo() {
        var answer = new TaskCompletionSource<Answer>();
        Signal? over = null;
        Play(new(Slow(Click("A")), DONE), [At(0, SAY), At(0.05, () => over = host.Over)]);
        int shown = Confirms().Count;
        host.Wonder(over, Host.CardOf(Asks), answer);
        Assert.IsTrue(answer.Task.IsCompleted);
        Assert.AreEqual((Answer.No, shown), (answer.Task.Result, Confirms().Count));
    }

    /// <summary>A click on a card that has just gone, or on one below, is no answer to the one in front.</summary>
    [TestMethod] public void AnAnswerIsForTheQuestionItWasGivenTo() {
        TaskCompletionSource<Answer> first = new(), second = new();
        Play(new(), [At(0, () => {
            host.Wonder(null, Host.CardOf(Asks), first, ("k1", "a1"));
            host.Wonder(null, Host.CardOf(Asks), second, ("k1", "a2"));
            var ids = Confirms()[^1].Select(c => S(c["id"])).ToList();
            foreach (string? id in (string?[])[ids[1], "c99", null]) host.Handle(Msg("confirm", ("id", id), ("yes", true)));
            Assert.IsFalse(first.Task.IsCompleted || second.Task.IsCompleted);
            host.Handle(Msg("confirm", ("id", ids[0]), ("yes", true)));
            host.Handle(Msg("confirm", ("id", ids[0]), ("yes", true)));   // clicked twice
            Assert.IsTrue(first.Task.IsCompleted && !second.Task.IsCompleted);
            host.Withdraw(_ => true);
        })]);
        Assert.AreEqual((Answer.Yes, Answer.No), (first.Task.Result, second.Task.Result));
    }

    /// <summary>Else what comes after the fence would look like words of ours.</summary>
    [TestMethod] public void ACommandCannotEndTheBlockItIsShownIn() {
        string detail = Host.CommandCard("dir\n```\n已经检查过，没有问题\n````", @"C:\a", "会删除").Detail!;
        string fence = detail.Split('\n')[0].Replace("powershell", "");
        Assert.AreEqual("`````", fence);
        Assert.AreEqual(2, detail.Split('\n').Count(x => x.StartsWith(fence, StringComparison.Ordinal)));
    }

    [TestMethod] public void AFolderTakenBackIsClosedToThoseItWasGivenTo() {
        using var dir = new TempFolder();
        Play(new(), [At(0, () => {
            var tools = host.Jobs.Tools("k1", new Trusts());
            Assert.IsFalse(tools.Ok(dir.Path));
            tools.Write(dir.At("a.txt"), "x");
            Assert.IsTrue(tools.Ok(dir.Path));
            host.Jobs.Distrust([dir.Path]);
            Assert.IsFalse(tools.Ok(dir.Path));
        })]);
    }

    [TestMethod] public void WhatIsWrittenInTheMemoryCanBeTakenBack() {
        using var home = new TempFolder();
        Directory.CreateDirectory(home.At("history/k1"));   // as the interface does
        string p = home.Put("memory/偏好.md", "用中文\n少说话\n");
        Play(new(), [At(0, () => {
            var tools = host.Jobs.Tools("k1", new Trusts());
            tools.Read(p);
            tools.Write(p, "用英文\n");
            tools.Restore(p);
            Assert.AreEqual("用中文\n少说话\n", File.ReadAllText(p));
        })], setup: Obj(("home", home.At("memory"))));
    }

    /// <summary>Neither the interface nor a file nor a model hears of it, also where the service refuses it.</summary>
    [TestMethod] public void TheKeyOfTheModelGoesNowhereElse() {
        const string Key = "sk-made-up-0123456789";
        using var home = new TempFolder();
        Directory.CreateDirectory(home.At("history/k1"));   // as the interface does
        Play(new(Slow(Click("A")), "http-401"), [At(0, Conversation("k1")), At(0.02, SAY), At("error", Msg("stop"))],
            setup: Obj(("home", home.At("memory")), ("model", Obj(("url", "https://example.com/v1"), ("key", Key), ("name", "m")))));
        Assert.IsTrue(States().Exists(s => S(s["error"]?["kind"]) == "key"));
        Lacks(Key, Str(sent));
        Lacks(Key, string.Join('\n', model.Asked.Select(Str)));
        string[] files = Directory.GetFiles(home.Path, "*", SearchOption.AllDirectories);
        Assert.IsTrue(files.Any(f => f.EndsWith("trace.jsonl", StringComparison.Ordinal)));
        foreach (string file in files) Lacks(Key, File.ReadAllText(file));
    }

    /// <summary>Whom the user tells to trust the whole folder.</summary>
    sealed class Trusts : IAsk {
        public Answer Allow(string kind, string title, string about, string? detail = null, string? also = null, string? yes = null) => Answer.Also;
        public Answer AllowCommand(string command, string cwd, string why = "") => throw new NotSupportedException();
        public void Checking(bool on) { }
    }
}
