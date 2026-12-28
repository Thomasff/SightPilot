using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>CommandTest of test_host.py: commands through the host. They are real, and harmless.</summary>
public abstract class CommandPlay : HostPlay {
    protected const string PASS = """{"why":"只建一个文件","ok":true}""", HOLD = """{"why":"会改"没提到"的文件","ok":false}""";

    readonly TempFolder folder = new();
    protected readonly string root;
    /// <summary>R.WAIT_S</summary>
    protected double waitS = Runs.WaitS;
    protected Action<Host> also = _ => { };

    protected CommandPlay() => root = PyPath.RealPath(folder.Path);

    [TestCleanup] public void Clean() => folder.Dispose();

    protected override void Prepare(Host h) => also(h);

    protected string At(string name) => Path.Join(root, name);
    protected bool There(string name) => File.Exists(At(name));

    /// <summary>Runs commands the way the real one does.</summary>
    sealed class ShellEx : Ex {
        static readonly HashSet<string> Long = ["run"];
        readonly CommandRunner commands;
        readonly Tools tools;

        public ShellEx(IUi ui, string root, double waitS) : base(ui) {
            tools = new([root]);
            commands = new("", CommandRunner.MainChars, tools, ui.Shell(tools), ui, ["秘密"], RulesTold) { WaitS = waitS };
        }

        public override IReadOnlySet<string> LongVerbs => Long;
        public override Tools? Tools => tools;
        public override Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) =>
            commands.Run(a, words, mayStart, stopped, leave);
        public override string News() => commands.News();
        public override string UnderWay() => commands.UnderWay();
        public override bool HasWaits => true;
        public override Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) => commands.WaitRun(a, stopped);

        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            if (S(a["do"]) != "end_run") return await base.Act(a, words);
            var (run, wrong) = commands.FindRun(a);
            if (run is null) return new(false, wrong);
            await commands.Shell!.Runs.End(run, "model");
            return new(true, commands.Result(run));
        }
    }

    protected class Reviews(params Line[] replies) : Script(replies) {
        /// <summary>What the reviewing models answer; Model null: only the quick one is told apart.</summary>
        public string Quick = "";
        public string? Main;
        /// <summary>What they were asked, and how many seconds each takes.</summary>
        public readonly List<string> Said = [];
        public double PaceS = 0.02;
        /// <summary>Awaited before the reply of this number, from 0, is given.</summary>
        public (int Number, Func<bool> So)? Until;

        public override async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            if (purpose != "command") {
                if (Until is var (number, so) && Asked.Count == number)
                    while (!so()) await Task.Delay(20, cancel);
                return await base.Ask(messages, think, sink, purpose, cancel);
            }
            Said.Add(Content(messages[1]));
            string got = Main is not null && Said.Count % 2 == 0 ? Main : Quick;
            await Task.Delay(TimeSpan.FromSeconds(PaceS), cancel);
            return new(got);
        }
    }

    protected JsonObject Run(string command, bool? bg = null) {
        var a = Do("run", ("command", command), ("cwd", root));
        if (bg is { } on) a["bg"] = on;
        return a;
    }

    protected Reviews Go(Reviews script, Timed[]? timed = null, params (string, JsonNode?)[] setup) {
        desk.Make = ui => new ShellEx(ui, root, waitS);
        desk.OpenS = 0;
        Play(script, [At(0, Conversation("k1")), At(0.01, SAY), .. timed ?? []], setup: Obj(setup));
        return script;
    }

    protected List<JsonObject> Cards() => [.. Confirms().SelectMany(c => c)];
    /// <summary>What the model was told last before its reply of this number.</summary>
    protected string Told(int n) => string.Join('\n', model.Asked[n].TakeLast(3).Select(m => m["content"] is { } c ? S(c) ?? PyJson.Write(c) : ""));
    /// <summary>The commands in the background, each time they were sent.</summary>
    protected List<List<string>> Backs() => [.. Of("runs").Select(m => m["runs"]!.AsArray().Select(r => S(r!["command"])!).ToList())];
    protected static Line[] Refused => [Slow(null, Obj(("text", "好")), NoPlan)];
}

/// <summary>What becomes of a command before it runs.</summary>
[TestClass] public class HostCommandsTest : CommandPlay {
    [TestMethod] public void OnlyReadingRunsAtOnce() {
        var m = Go(new(Slow(Run("Write-Output 你好")), DONE));
        Assert.AreEqual((0, 0), (m.Said.Count, Cards().Count));
        Has("退出码 0\n你好", Told(1));
        Assert.IsTrue(Items().Contains(("step", "运行 Write-Output 你好")));
    }

    [TestMethod] public void TheSameFailureTwiceGoesToTheSlowLayer() {
        JsonObject Bad() => Run("Get-Content 没有这个文件.txt -ErrorAction Stop");
        Go(new(Slow(Bad()), PyJson.Write(Bad()), Slow(null, Obj(("text", "没有这个文件")), NoPlan)));
        Lacks("都失败", Told(1));
        Has("同一条命令连着 2 次都失败", Told(2));
    }

    [TestMethod] public void ReviewedAndLetThrough() {
        var m = Go(new(Slow(Run("New-Item one.txt")), Slow(Run("New-Item two.txt")), DONE) { Quick = PASS });
        Assert.IsTrue(There("one.txt") && There("two.txt"));
        Assert.AreEqual((2, 0), (m.Said.Count, Cards().Count));
        Has("1. 做事", m.Said[0]);
        Lacks("第一步", m.Said[0]);   // nothing of what the assistant thinks
        Assert.IsTrue(Actions().Contains(HostText.Checking));
        Assert.IsTrue(Items().Contains(("step", "运行 New-Item one.txt")));
        Same(["k1"], Of("usage.record").Select(r => S(r["record"]!["conversation"])).Distinct());
    }

    [TestMethod] public void HeldBackAndRefused() {
        Go(new([Slow(Run("New-Item three.txt")), .. Refused]) { Quick = HOLD }, [At("asking", Yes(false))]);
        Assert.IsFalse(There("three.txt"));
        Assert.AreEqual(("会改\"没提到\"的文件", "模型拿不准能不能直接运行"), (S(Cards()[0]["object"]), S(Cards()[0]["why"])));
        Has("New-Item three.txt", S(Cards()[0]["detail"])!);
        Has("没有同意", Told(1));
    }

    [TestMethod] public void DangerousIsAlwaysAsked() {
        File.WriteAllText(At("old.txt"), "x");
        var m = Go(new(Slow(Run("Remove-Item old.txt")), DONE) { Quick = "会删掉 old.txt。" }, [At("asking", Yes())]);
        Assert.AreEqual(1, m.Said.Count);
        Assert.AreEqual("会删掉 old.txt。", S(Cards()[0]["object"]));
        Has("会删除", S(Cards()[0]["why"])!);
        Assert.IsFalse(There("old.txt"));
    }

    [TestMethod] public void AskAboutEach() {
        var m = Go(new(Slow(Run("Write-Output 1")), DONE), [At("asking", Yes())], ("commands", "ask"));
        Assert.AreEqual((0, 1), (m.Said.Count, Cards().Select(c => S(c["id"])).Distinct().Count()));
        Lacks("为什么", S(Cards()[^1]["detail"])!);
    }

    [TestMethod] public void TheOtherModelAndNone() {
        var m = Go(new(Slow(Run("New-Item four.txt")), DONE) { Quick = "说不清", Main = PASS });
        Assert.AreEqual((2, 0, true), (m.Said.Count, Cards().Count, There("four.txt")));
        Go(new([Slow(Run("New-Item five.txt")), .. Refused]) { Quick = "", Main = "" }, [At("asking", Yes(false))]);
        Has("没有回应", S(Cards()[0]["detail"])!);
        also = h => (h.ReviewS["quick"], h.ReviewS["model"]) = (0.05, 0.05);
        Go(new([Slow(Run("New-Item five.txt")), .. Refused]) { Quick = PASS, PaceS = 1 }, [At("asking", Yes(false))]);
        Has("没有回应", S(Cards()[0]["detail"])!);
        Assert.IsFalse(There("five.txt"));
    }

    [TestMethod] public void AfterRetryTheNewModelsReview() {
        Reviews old = new("http-401"), now = new(Slow(Run("New-Item eight.txt")), DONE) { Quick = PASS };
        connect = (setup, _) => S(setup["model"]!["name"]) == "old" ? old : now;
        JsonObject Both(string name) => Obj(("model", Obj(("name", name))), ("quick", Obj(("name", name))));
        Go(now, [At("error", () => {
            host.Handle(HostText.With(Both("new"), ("type", "setup")));
            host.Handle(Msg("retry"));
        })], [.. Both("old").Select(p => (p.Key, p.Value?.DeepClone()))]);
        Assert.AreEqual((0, 1, 0, true), (old.Said.Count, now.Said.Count, Cards().Count, There("eight.txt")));
    }

    [TestMethod] public void WordsDuringTheReviewUndoIt() {
        var m = new Reviews([Slow(Run("New-Item six.txt")), .. Refused]) { Quick = PASS, PaceS = 1 };
        Go(m, [Once(() => m.Said.Count > 0, Say("先别建"), 0.2)]);
        Assert.IsFalse(There("six.txt"));
        Has("未执行", Told(1));
        Has("先别建", Told(1));
    }

    [TestMethod] public void ANoiseDuringTheReviewOnlyHoldsItUp() {
        var m = new Reviews(Slow(Run("New-Item seven.txt")), DONE) { Quick = PASS, PaceS = 0.5 };
        bool? there = null;
        Go(m, [Once(() => m.Said.Count > 0, () => host.Session!.Hear(), 0.1), Once(() => m.Said.Count > 0, () => there = There("seven.txt"), 1.4),
            Once(() => m.Said.Count > 0, () => host.Session!.Misheard(), 1.5)]);
        Assert.AreEqual((false, true), (there, There("seven.txt")));
    }

    /// <summary>The script changes as its first review ends.</summary>
    sealed class Changing(string file, params Line[] replies) : Reviews(replies) {
        public override async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            var got = await base.Ask(messages, think, sink, purpose, cancel);
            if (purpose == "command" && Said.Count == 1) File.WriteAllText(file, "print('and second')");
            return got;
        }
    }

    [TestMethod] public void AScriptChangedSinceItsReview() {
        File.WriteAllText(At("a.py"), "print('first')");
        var m = Go(new Changing(At("a.py"), Slow(Run($"& '{TestEnv.Python}' a.py")), DONE) { Quick = PASS });
        Same([false, true], m.Said.Select(x => x.Contains("and second")));
        Has("and second", Told(1));
    }

    [TestMethod] public void RefusedBeforeAnything() {
        var loose = Run("dir");
        loose["bg"] = "yes";
        Go(new(Slow(Run("gc a |")), Slow(loose), DONE));
        Has("语法错误", Told(1));
        Has("格式不对", Told(2));
        Go(new(Slow(Do("run", ("command", "dir"))), Slow(Do("wait", ("run", "r9"))), DONE));
        Has("缺 cwd", Told(1));
        Has("没有编号为 r9", Told(2));
        var m = Go(new([Slow(Do("run", ("command", "dir"), ("cwd", @"C:\Windows"))), .. Refused]));
        Has("不在允许的目录", Told(1));
        Assert.AreEqual((0, 0), (m.Said.Count, Cards().Count));
    }
}

/// <summary>Commands that go on.</summary>
[TestClass] public class HostRunsTest : CommandPlay {
    static Action Nothing => () => { };

    [TestMethod] public void WordsWhileItRunsDoNotEndIt() {
        Go(new(Slow(Run("New-Item eight.txt; Write-Output 开始; Start-Sleep 3; Write-Output 完了")), Slow(Do("wait", ("run", "r1"))), DONE) { Quick = PASS },
            [Once(() => There("eight.txt"), Say("顺便说一句"), 0.7)]);
        string said = Told(1);
        foreach (string x in (string[])["还在运行（r1", "开始", "顺便说一句", "后台命令 r1"]) Has(x, said);
        Has("完了", Told(2));
        Same([1, 0], Backs().Select(b => b.Count));
        Assert.AreEqual(1, Items().Count(i => i.Text!.Contains("后台命令跑完了")));
    }

    [TestMethod] public void ALongOneGoesToTheBackgroundAndIsEnded() {
        waitS = 1.2;
        Go(new(Slow(Run("New-Item nine.txt; Start-Sleep 30")), Slow(Do("end_run", ("run", "r1"))), DONE) { Quick = PASS });
        Has("转到了后台", Told(1));
        Has("半成品", Told(2));
        Assert.AreEqual(0, host.Commands.Live().Count);
    }

    [TestMethod] public void NewsOfOneThatEnded() {
        Go(new(Slow(Run("New-Item ten.txt; Write-Output 结果", bg: true)), PyJson.Write(Click("A")), DONE) {
            Quick = PASS, Until = (1, () => host.Commands.All.Count > 0 && host.Commands.Live().Count == 0),
        });
        Has("后台命令 r1", Told(2));
        Has("结果", Told(2));
    }

    [TestMethod] public void StopAndWhatGoesOn() {
        bool stopped = false;
        Go(new(Slow(Run("New-Item eleven.txt; Start-Sleep 30"))) { Quick = PASS }, [Once(() => There("eleven.txt"), () => {
            host.Handle(Msg("stop"));
            stopped = true;
        }, 0.5), Once(() => stopped, Conversation("k2"), 0.3), Once(() => stopped, Msg("run.end", ("id", "r1")), 0.4),
            Once(() => stopped && Backs().Count > 0 && host.Commands.Live().Count == 0, Nothing, 0.1)]);
        Same(["New-Item eleven.txt; Start-Sleep 30"], Backs()[0]);
        Assert.AreEqual(0, Backs()[^1].Count);
        var note = Of("item")[^1];
        Assert.AreEqual("k1", S(note["conversation"]));
        Has("按你的要求结束", S(note["item"]!["text"])!);
    }

    [TestMethod] public void StopEndsWhatOnlyReads() {
        bool stopped = false;
        Go(new(Slow(Run("Start-Sleep 30"))), [Once(() => host.Commands.Live().Count > 0, () => {
            host.Handle(Msg("stop"));
            stopped = true;
        }, 0.5), Once(() => stopped && host.Commands.Live().Count == 0, Nothing, 0.1)]);
        Assert.AreEqual((0, 0), (host.Commands.Live().Count, Backs().Count));
    }

    [TestMethod] public void LeavingEndsAll() {
        bool left = false;
        Go(new(Slow(Run("New-Item twelve.txt; Start-Sleep 30", bg: true)), DONE) { Quick = PASS }, [Once(() => There("twelve.txt"), () => {
            host.Later(host.Commands.Close());
            left = true;
        }), Once(() => left && host.Commands.Live().Count == 0, Nothing)]);
        Assert.AreEqual(0, host.Commands.Live().Count);
    }
}
