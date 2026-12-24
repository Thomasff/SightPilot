using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;
using SightPilot.AgentCheck;

namespace SightPilot.AgentTests;

/// <summary>What keeps a test on the real desktop to its own windows, see Live.cs of AgentCheck. All of it with stand-ins.</summary>
[TestClass] public class LiveTest {
    const int Ours = 10, Theirs = 20;
    const string Refused = "这次测试不能操作这个窗口";

    /// <summary>Windows as told: handle -> title, exe and process, front to back.</summary>
    sealed class Fake(Halt halt) : HeldWindows(halt, new HashSet<int> { Ours }) {
        public readonly OrderedDictionary<nint, (string Title, string Exe, int Pid)> All2 = new() {
            [1] = ("信 - 微信", "weixin", Theirs), [2] = ("记事 - 测试", "powershell", Ours), [3] = ("计算器", "calculator", Theirs), [4] = ("记事 - 别人", "notepad", Theirs),
        };
        public readonly List<nint> Opened2 = [];
        public readonly List<string> Pages = [];
        public nint InFront = 1;

        protected override Desk Open(Connection shared, nint h) {
            Opened2.Add(h);
            return new LiveDesk(Halt, h);
        }
        protected override nint Front(IReadOnlySet<int> mine) => mine.Contains(PidOf(InFront)) ? 0 : InFront;
        public override string Title(nint h) => All2.TryGetValue(h, out var w) ? w.Title : "";
        public override string ExeOf(nint h) => All2.TryGetValue(h, out var w) ? w.Exe : "";
        public override int PidOf(nint h) => All2.TryGetValue(h, out var w) ? w.Pid : 0;
        public override List<nint> All() => [.. All2.Keys];
        public override List<nint> MainWindows(IReadOnlySet<int> mine) => [.. All2.Keys.Where(h => !mine.Contains(PidOf(h)))];
        public override nint Foreground() => InFront;
        public override bool Flyout(nint h) => false;
        public override bool Alive(nint h) => All2.ContainsKey(h);
        public override bool Exists(nint h) => All2.ContainsKey(h);
        public override bool Minimised(nint h) => false;
        public override bool Elevated(nint h) => false;
        public override nint MainOf(nint h) => h;
        public override nint At(Spot? point = null) => InFront;
        public override double LastInput() => 0;
        public override string DefaultBrowser() => "chrome";
        public override void Browse(string url) {
            Pages.Add(url);
            All2[9] = ("新标签页", "chrome", Theirs);
        }
        public override nint Opened(IReadOnlySet<nint> before, nint was, IReadOnlySet<int> mine, Func<bool>? stop = null, string page = "") =>
            MainWindows(mine).Find(h => !before.Contains(h));
    }

    sealed class Starts(Fake windows) : HeldApps(windows) {
        public readonly List<string> Begun = [];
        public override void Warm() { }
        public override List<(string Name, string Id)> Find(string name) => [(name, name == "计算器" ? "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App" : "x." + name)];
        protected override void Launch(string id) {
            Begun.Add(id);
            windows.All2[8] = ("计算器", "calculator", Theirs);
        }
    }

    readonly Halt halt = new();
    readonly Fake w;
    readonly Starts apps;

    public LiveTest() {
        w = new(halt);
        apps = new(w);
    }

    LiveEx Ex(nint h) => new(null, w, halt, null, h, new LiveUi(), new() { Apps = apps, Reader = new LiveReader() });

    static Acted Act(LiveEx e, string verb, string key, string value, bool another = false) {
        Acted got = default;
        var a = new JsonObject { ["do"] = verb, [key] = value };
        if (another) a["new"] = true;
        Loop.Run(async () => got = await e.Act(a, []));
        return got;
    }

    [TestMethod] public void NoOtherWindowIsSwitchedTo() {
        var e = Ex(2);
        foreach (string name in (string[])["微信", "weixin", "计算器", "别人", "notepad"]) {   // the calculator was there before
            var (ok, note, _) = Act(e, "use", "window", name);
            Assert.AreEqual((false, Refused, 2), (ok, note, (int)e.D.Hwnd), name);
        }
        Assert.IsTrue(Act(e, "use", "window", "测试").Ok);
        CollectionAssert.AreEqual(new nint[] { 2 }, w.Opened2);
        StringAssert.Contains(Act(e, "windows", "x", "").Note, "微信");   // listed all the same
    }

    [TestMethod] public void NorOneThatOpens() {
        var e = Ex(2);
        foreach (string url in (string[])["https://example.com/", "https://example.com/b"]) {
            Assert.AreEqual(new Acted(false, Refused), Act(e, "open", "app", url));
            w.All2.Remove(9);
        }
        Assert.AreEqual(2, w.Pages.Count);   // the page itself is opened, as in live.py
        Assert.AreEqual(new Acted(false, Refused), Act(e, "open", "app", "信 - 微信"));   // open already
        var (ok, note, _) = Act(e, "open", "app", "画图");
        Assert.IsFalse(ok);
        StringAssert.StartsWith(note, "打开失败：");
        Assert.AreEqual(0, apps.Begun.Count);
        CollectionAssert.AreEqual(new nint[] { 2 }, w.Opened2);
        Assert.AreEqual((nint)2, e.D.Hwnd);
    }

    [TestMethod] public void ACalculatorOpenedSinceIsOurs() {
        var e = Ex(2);
        Assert.AreEqual(Refused, Act(e, "open", "app", "计算器").Note);   // the one of the user
        Assert.IsTrue(Act(e, "open", "app", "计算器", another: true).Ok);
        Assert.AreEqual((nint)8, e.D.Hwnd);
        Assert.AreEqual(1, apps.Begun.Count);
    }

    [TestMethod] public void InFront() {
        var none = new HashSet<int>();
        Assert.AreEqual((nint)2, w.FrontWindow(none));
        w.InFront = 2;
        Assert.AreEqual((nint)2, w.FrontWindow(none));
        Assert.AreEqual((nint)0, w.FrontWindow(new HashSet<int> { Ours }));
        w.InFront = 3;
        w.All2.Remove(2);
        Assert.AreEqual((nint)0, w.FrontWindow(none));
        w.All2[7] = ("计算器", "calculator", Theirs);
        Assert.AreEqual((nint)7, w.FrontWindow(none));
    }

    [TestMethod] public void AClosedWindowIsNotFollowedByTheirs() {
        var e = Ex(2);
        w.All2.Remove(2);
        w.InFront = 4;
        e.ViewNow();
        Assert.IsFalse(w.Opened2.Exists(h => h is not (0 or 2)));
        Assert.IsFalse(Act(e, "key", "keys", "a").Ok);
    }

    [TestMethod] public void ATaskDoesNotBeginInTheirs() => Loop.Run(async () => {
        var desk = new RealDesktop(halt, w, apps) { Connect = () => new Connection() };
        var error = await Assert.ThrowsExceptionAsync<ToolError>(() => desk.Open(new LiveUi(), 1, [], new ScriptModel()));
        Assert.AreEqual(Refused, error.Message);
        Assert.AreEqual((nint)2, (await desk.Open(new LiveUi(), null, [], new ScriptModel(("[]", 0), ("[]", 0)))).Hwnd);
    });

    [TestMethod] public void WhatTheModelWasToldIsKept() {
        using var dir = new TempFolder();
        string file = dir.At("calls.jsonl");
        JsonObject M(JsonNode? content) => new() { ["role"] = "user", ["content"] = content };
        Loop.Run(async () => {
            var m = new Logged(new ScriptModel(("""{"do":"done"}""", 0), ("好\n", 0)), file);
            await m.Ask([M("甲"), M("乙\"é"), M(new JsonArray("x"))], "low");
            await m.Ask([M("一"), M("二"), M("half \ud83d")], "off", purpose: "aim");
        });
        Assert.AreEqual("""
            {"think": "low", "last": ["乙\"é"], "raw": "{\"do\":\"done\"}"}
            {"think": "off", "last": ["二", "half ?"], "raw": "好\n"}

            """.ReplaceLineEndings("\r\n"), File.ReadAllText(file));
    }
}
