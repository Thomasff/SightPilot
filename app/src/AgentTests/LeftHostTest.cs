using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>A task that was not done when the core broke down, or the app was closed, and going on with it: LeftTest of
/// test_left.py. The host, session, trace and files are real.</summary>
public partial class JobsTest {
    static JsonObject Resuming => Job("resume", "main");
    static readonly string End = Slow(null, null, NoPlan);
    static readonly string Break = Slow(Click("崩"));   // the executor throws in the middle of it

    string TraceOf(string conversation = "k1") => Path.Join(home, "history", conversation, "trace.jsonl");

    /// <summary>What the model is told at the start.</summary>
    static string First(Both m) => Content(m.Asked[0][1]);

    static int Times(string text, string part) => text.Split(part).Length - 1;

    /// <summary>The app is started again and the user presses the button.</summary>
    Both Resume(Line[] replies, params JsonNode[] items) => Go(new(replies), start: () => {
        host.Handle(Msg("conversation", ("id", "k1"), ("items", new JsonArray(items))));
        host.Handle(Resuming);
    });

    void Broken(params Line[] replies) {
        Go(new([.. replies, Break]));
        Same(["main left"], Jobs()[^1]);
    }

    /// <summary>The app is started again, and nothing more.</summary>
    void Again() => Go(new([]), start: Nothing);

    List<string> JobsNow => Jobs().LastOrDefault() ?? [];

    [TestMethod] public void LeftGoesOnWithWhatWasDone() {
        Broken(Slow(Click("A"), Obj(("text", "先点 A"))));
        Assert.AreEqual("做事", S(Of("jobs")[^1]["jobs"]![0]!["title"]));
        var m = Resume([Slow(Click("B")), DONE]);
        string told = First(m);
        foreach (string x in (string[])["「做事」", "\"target\": \"A\"}：已点击", "你告诉用户：先点 A", "\"plan\": [\"第一步\", \"第二步\"]", "预算.xlsx - Excel"]) Assert.AreEqual(1, Times(told, x), x);
        StringAssert.Matches(told, new Regex("""中断时正在执行 \{"do": "click", "target": "崩"\}.*没有记下结果"""));
        Same(["B"], desk.Ex[^1].Clicks);
        Same(["working", "done"], Phases());
        Assert.AreEqual(("ok", "做事"), (Outcome, S(host.Status["task"])));
        Assert.AreEqual(0, Entries("user").Count);   // nobody said anything
        Same([], Jobs()[^1]);
    }

    [TestMethod] public void LeftWaitsForAnAnswerLikeAnyTaskOfTheUser() {
        Broken();
        string? phase = null;
        Go(new([Slow(null, Obj(("text", "看不出发没发，请你看一下")))]), [At("asking", () => {
            phase = S(host.Status["phase"]);
            host.Handle(Msg("stop"));
        })], say: Resuming);
        Assert.AreEqual("asking", phase);
    }

    [TestMethod] public void LeftDoesNotTellItsOwnEntriesAsOver() {
        Broken();
        long at = PyJson.Parse(FileText.Load(TraceOf()).Text.Split('\n')[0])!["at"]!.GetValue<long>();
        string told = First(Resume([End], Obj(("kind", "user"), ("text", "更早的话"), ("at", at - 5)), Obj(("kind", "user"), ("text", "做事"), ("at", at)),
            Obj(("kind", "step"), ("text", "点过了"), ("ok", true), ("at", at + 9))));
        Has("更早的话", told);
        Lacks("点过了", told);
    }

    [TestMethod] public void LeftIsNothingOnceItEnded() {
        foreach (var (replies, timed) in ((Line[], Timed[])[])[([Slow(Click("A")), DONE], []), ([Slow(Click("慢"))], [At(0.2, Msg("stop"))])]) {
            Go(new(replies), timed);
            Assert.AreEqual(0, Jobs().Count);
            Again();
            Assert.AreEqual(0, Jobs().Count);
        }
    }

    [TestMethod] public void LeftByClosingTheAppInTheMiddle() {
        Go(new([Slow(Click("慢"))]), [At(0.2, Msg("stop", ("quitting", true)))]);
        Again();
        Assert.AreEqual("main left", string.Join('|', Jobs().Select(j => string.Join(',', j))));
    }

    [TestMethod] public void LeftButTheUserDoesNotWantIt() {
        Broken();
        Go(new([]), say: Job("stop", "main"));
        Same([], JobsNow);
        Again();
        Same([], JobsNow);
    }

    [TestMethod] public void LeftJobTheUserDoesNotWant() {
        Go(new([Hand(("task", "改端口"))], Read().After(5)), [At(0.6, Leave)]);
        foreach (var start in (Action[])[() => host.Handle(Job("stop", "a1")), Nothing]) {
            Go(new([]), start: start);
            Same([], JobsNow);
            Assert.AreEqual(0, Items().Count);
        }
    }

    [TestMethod] public void LeftGivesWayToNewWords() {
        Broken();
        var m = Go(new([Slow(Click("B")), DONE]), say: Say("接着弄"));
        StringAssert.Matches(First(m), new Regex("这件事没做完.*\"target\": \"崩\""));
        Assert.AreEqual("main left|", string.Join('|', Jobs().Select(j => string.Join(',', j))));
    }

    [TestMethod] public void LeftTwice() {
        string Write(string name, string text) => Slow(Do("write", ("path", Path.Join(work, name)), ("content", text)));
        Broken(Write("a.txt", "一"));
        Resume([Write("b.txt", "二"), Break]);
        Same(["main left"], Jobs()[^1]);
        string told = First(Resume([End]));
        Same([1, 1, 1, 1, 2], ((string[])["「做事」", "a.txt", "b.txt", "\"plan\"", "没有记下结果"]).Select(x => Times(told, x)));
        Same(["a.txt", "b.txt"], Paths(Results().Single()).Select(p => Path.GetFileName(p)));   // to be taken back
    }

    [TestMethod] public void LeftWithWordsNobodyTookUp() {
        Go(new([Slow(Click("慢")), (End, 5)]), [At(0.2, Say("改点 B")), At(0.9, Msg("stop", ("quitting", true)))]);
        string told = First(Resume([End]));
        Has("「做事」", told);
        Assert.IsTrue(told.IndexOf("「做事」", StringComparison.Ordinal) < told.IndexOf("「改点 B」", StringComparison.Ordinal));
        Has("最后说的话你还没有照着做", told);
    }

    [TestMethod] public void LeftIsToldOfInANewConversation() {
        Broken();
        foreach (var (name, days) in new[] { ("k2", 1), ("k3", SightPilot.Agent.Host.Jobs.LeftDays + 1) }) {
            Directory.CreateDirectory(Path.GetDirectoryName(TraceOf(name))!);
            File.WriteAllBytes(TraceOf(name), File.ReadAllBytes(TraceOf()));
            File.SetLastWriteTimeUtc(TraceOf(name), DateTime.UtcNow.AddDays(-days));
        }
        Go(new([]), [At(0.3, Nothing)], say: Open("k9"));
        Same(["k1", "k2"], Of("jobs")[^1]["jobs"]!.AsArray().Select(j => S(j!["conversation"])).Distinct().Order());
    }

    [TestMethod] public void LeftIsNoTaskThatRuns() {
        Go(new([(Slow(Click("A")), 0.5), DONE]));
        Assert.AreEqual(0, Jobs().Count);
    }

    /// <summary>In the middle of an action but for A, home is put aside as a killed process would leave it.</summary>
    sealed class Killed(IUi ui, Action photo) : JobEx(ui) {
        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            if (HostText.String(a["target"]) == "A") return base.Act(a, words);
            photo();
            throw new InvalidOperationException("killed");
        }
    }

    /// <summary>In Python a process that ends itself. Here the files are copied at that moment: a copy has what was handed to
    /// Windows, and nothing else outlives a process.</summary>
    [TestMethod] public void LeftByAProcessKilledInTheMiddleOfAnAction() {
        string aside = home + ".then";
        Go(new([Slow(Click("A")), Slow(Click("发送"))]), make: ui => new Killed(ui, () => CopyAll(home, aside)));
        Directory.Delete(home, true);
        Directory.Move(aside, home);
        string told = First(Resume([End]));
        Has("\"target\": \"A\"}：已点击", told);
        StringAssert.Matches(told, new Regex("""中断时正在执行 \{"do": "click", "target": "发送"\}"""));
    }

    static void CopyAll(string from, string to) {
        foreach (string d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Join(to, Path.GetRelativePath(from, d)));
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) {
            using var src = FileText.Open(f);   // the host has some of them open
            using var dst = File.Create(Path.Join(to, Path.GetRelativePath(from, f)));
            src.CopyTo(dst);
        }
    }
}
