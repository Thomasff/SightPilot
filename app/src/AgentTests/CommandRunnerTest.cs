using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>CommandTest of test_host.py as far as it is about running the commands, without the host; and the
/// tools of a job. The commands are real, harmless, and work in a temp folder.</summary>
[TestClass]
public class CommandRunnerTest {
    const string Pass = """{"why":"好","ok":true}""", Hold = """{"why":"会改"没提到"的文件","ok":false}""";
    static readonly Parser parse = new();

    [ClassCleanup] public static void End() => parse.Close();

    static string S(JsonNode? o) => o!.GetValue<string>();

    /// <summary>A trusted folder, the commands of an app, and a user who answers what the test says.</summary>
    sealed class Bench : IAsk {
        public readonly TempFolder Dir;
        public readonly Runs Runs = new();
        public readonly List<string> Said = [];                  // to the models that review
        public readonly List<(string Command, string Why)> Cards = [];
        public readonly List<bool> Checks = [];
        public readonly List<string> Does = [];
        public Func<string, CancellationToken, Task<string?>> Quick, Model;
        public Answer Answer = Answer.No;
        public bool Review = true, May = true, Stopped;
        public string[] Private = [];
        public readonly Backup Backup;
        public readonly Tools Tools;
        public readonly CommandRunner C;
        public readonly Shell Shell;

        public Bench(TempFolder dir) {
            Dir = dir;
            Quick = Model = (_, _) => throw new InvalidOperationException("no model was to be asked");
            Directory.CreateDirectory(dir.At("root"));
            Backup = new(dir.At("backup"), recycle: File.Delete);
            Tools = new([dir.At("root")], new() { Backup = Backup, Granted = new Granted(_ => { }) }) { Turn = "7.0" };
            var reviewer = new Reviewer(parse.Parse, Tools.Ok, Tools.Roots, [], [("quick", (m, cancel) => Say(m, cancel, () => Quick)), ("model", (m, cancel) => Say(m, cancel, () => Model))]);
            Shell = new Shell(Runs, reviewer, "k1", () => Review);
            C = Make("");
        }

        Task<string?> Say(JsonArray messages, CancellationToken cancel, Func<Func<string, CancellationToken, Task<string?>>> model) {
            string text = S(messages[1]!["content"]);
            Said.Add(text);
            return model()(text, cancel);
        }

        public CommandRunner Make(string who) => new(who, CommandRunner.MainChars, Tools, Shell, this, Private, () => "");
        public Toolkit Kit(string who = "a1") => new(who, Tools, Shell, this, Private, () => "");
        public void Replies(string? quick) => Quick = (_, _) => Task.FromResult(quick);

        public string At(string name) => Dir.At("root/" + name);
        public bool There(string name) => File.Exists(At(name));

        public JsonObject Action(string command) => new() { ["do"] = "run", ["command"] = command, ["cwd"] = At("") };

        public Task<(bool Ok, string Note, JsonObject Info)> Run(string command, Action<JsonObject>? more = null, Func<bool>? leave = null, CommandRunner? c = null) {
            var a = Action(command);
            more?.Invoke(a);
            return (c ?? C).Run((JsonObject)JsonNode.Parse(a.ToJsonString())!, ["做事"], _ => Task.FromResult(May && !Stopped), () => Stopped, leave);
        }

        Answer IAsk.Allow(string kind, string title, string about, string? detail, string? also, string? yes) => throw new InvalidOperationException("asked: " + title);
        Answer IAsk.AllowCommand(string command, string cwd, string why) {
            Assert.IsFalse(SynchronizationContext.Current is Loop, "on the loop");
            lock (Cards) Cards.Add((command, why));
            return Answer;
        }
        Answer IAsk.AllowCommand(string command, string cwd, string why, string? setting, string does) {
            Does.Add(does);
            Settings.Add(setting);
            return ((IAsk)this).AllowCommand(command, cwd, why);
        }
        public readonly List<string?> Settings = [];
        void IAsk.Checking(bool on) => Checks.Add(on);
    }

    static void Go(Func<Bench, Task> test) {
        using var dir = new TempFolder();
        Loop.Run(async () => {
            var b = new Bench(dir);
            try {
                await test(b);
            } finally {
                await b.Runs.Close();
            }
        });
    }

    static async Task Until(Func<bool> done, string what, double s = 15) {
        for (double end = Clock.Now + s; !done(); await Task.Delay(20))
            if (Clock.Now > end) Assert.Fail("never: " + what);
    }

    static void Has(string part, string text) => StringAssert.Contains(text, part);
    static void HasNot(string part, string text) => Assert.IsFalse(text.Contains(part), text);

    // --- reviewed ---

    [TestMethod] public void OnlyReadingRunsAtOnce() => Go(async b => {
        var (ok, note, info) = await b.Run("Write-Output 你好");
        Assert.AreEqual((true, 0, 0), (ok, b.Said.Count, b.Cards.Count));
        Has("退出码 0\n你好", note);
        Assert.AreEqual(("local", 0L), (S(info["by"]), info["code"]!.GetValue<long>()));
        CollectionAssert.AreEqual((string[])["by", "why", "review_ms", "code"], info.Select(x => x.Key).ToArray());
    });

    [TestMethod] public void ReviewedAndLetThrough() => Go(async b => {
        b.Replies(Pass);
        foreach (string name in (string[])["one.txt", "two.txt"]) {
            var (ok, _, info) = await b.Run("New-Item " + name);
            Assert.AreEqual((true, "quick", true), (ok, S(info["by"]), b.There(name)));
        }
        Assert.AreEqual((2, 0), (b.Said.Count, b.Cards.Count));
        Has("1. 做事", b.Said[0]);
        CollectionAssert.AreEqual((bool[])[true, false, true, false], b.Checks);
    });

    [TestMethod] public void HeldBackAndRefused() => Go(async b => {
        b.Replies(Hold);
        var (ok, note, info) = await b.Run("New-Item three.txt");
        Assert.AreEqual((false, "已拦截：用户没有同意执行这条命令", "user", false), (ok, note, S(info["by"]), b.There("three.txt")));
        Assert.AreEqual(("模型拿不准能不能直接运行", "会改\"没提到\"的文件", 1), (b.Cards.Single().Why, b.Does.Single(), b.Said.Count));   // it said so when it judged
        Assert.AreEqual("模型拿不准：会改\"没提到\"的文件", S(info["why"]));
    });

    /// <summary>The model only says what it does; without that the user is asked all the same.</summary>
    [TestMethod] public void DangerousIsAlwaysAsked() => Go(async b => {
        File.WriteAllText(b.At("old.txt"), "x");
        b.Answer = Answer.Yes;
        b.Replies("会删掉 old.txt。");
        var (ok, _, info) = await b.Run("Remove-Item old.txt");
        Assert.AreEqual((true, 1, "user", false), (ok, b.Said.Count, S(info["by"]), b.There("old.txt")));
        Has("会删除", b.Cards.Single().Why);
        Assert.AreEqual("会删掉 old.txt。", b.Does.Single());
        File.WriteAllText(b.At("old.txt"), "x");
        b.Quick = (_, _) => throw new TimeoutException();
        Assert.IsTrue((await b.Run("Remove-Item old.txt")).Ok);
        Assert.AreEqual((2, ""), (b.Cards.Count, b.Does[^1]));
        Assert.AreEqual(2, b.Checks.Count(on => on));
    });

    /// <summary>The code is folded away only where a sentence that fits stands for it.</summary>
    [TestMethod] public void HeldBackWithoutAReasonOrWithALongOne() => Go(async b => {
        b.Quick = (_, _) => Task.FromResult<string?>(b.Said.Count == 1 ? """{"ok":false}""" : "会新建 three.txt。");
        Assert.IsFalse((await b.Run("New-Item three.txt")).Ok);
        Assert.AreEqual((2, "会新建 three.txt。"), (b.Said.Count, b.Does[^1]));
        b.Quick = (_, _) => Task.FromResult<string?>(b.Said.Count == 3 ? """{"ok":false}""" : "");
        Assert.IsFalse((await b.Run("New-Item four.txt")).Ok);
        Assert.AreEqual((4, "模型拿不准能不能直接运行", ""), (b.Said.Count, b.Cards[^1].Why, b.Does[^1]));
        string most = new('长', Reviewer.TellChars);
        foreach (var (why, does) in new[] { (most, most), (most + "了", "") }) {
            b.Replies($$"""{"why":"{{why}}","ok":false}""");
            Assert.IsFalse((await b.Run("New-Item five.txt")).Ok);
            Assert.AreEqual(does, b.Does[^1]);
            Assert.AreEqual(does == "", b.Cards[^1].Why.Contains(why));
        }
    });

    [TestMethod] public void WordsWhileItIsSaidWhatItDoes() => Go(async b => {
        b.Quick = async (_, cancel) => {
            b.Stopped = true;
            await Task.Delay(20000, cancel);
            return "晚了";
        };
        double start = Clock.Now;
        Assert.IsFalse((await b.Run("Remove-Item old.txt")).Ok);
        Assert.AreEqual((0, 1, true), (b.Cards.Count, b.Said.Count, Clock.Now - start < 2.5));
        Assert.AreEqual(false, b.Checks[^1]);
    });

    [TestMethod] public void AskAboutEach() => Go(async b => {
        (b.Review, b.Answer) = (false, Answer.Yes);
        Assert.IsTrue((await b.Run("Write-Output 1")).Ok);
        Assert.AreEqual((0, 0), (b.Said.Count, b.Checks.Count));
        Assert.AreEqual(("Write-Output 1", ""), b.Cards.Single());
        File.WriteAllText(b.At("old.txt"), "x");
        Assert.IsTrue((await b.Run("Remove-Item old.txt")).Ok);
        CollectionAssert.AreEqual(new[] { "commands", null }, b.Settings);   // the second is asked about either way
    });

    [TestMethod] public void TheOtherModelAndNone() => Go(async b => {
        b.Replies("说不清");
        b.Model = (_, _) => Task.FromResult<string?>(Pass);
        Assert.IsTrue((await b.Run("New-Item four.txt")).Ok);
        Assert.AreEqual((2, 0, true), (b.Said.Count, b.Cards.Count, b.There("four.txt")));
        b.Replies("");
        b.Model = (_, _) => Task.FromResult<string?>("");
        Assert.IsFalse((await b.Run("New-Item five.txt")).Ok);
        Has("没有回应", b.Cards[0].Why);
        b.Quick = b.Model = (_, _) => throw new TimeoutException();
        Assert.IsFalse((await b.Run("New-Item five.txt")).Ok);
        Has("没有回应", b.Cards[1].Why);
        Assert.IsFalse(b.There("five.txt"));
    });

    [TestMethod] public void WordsDuringTheReviewUndoIt() => Go(async b => {
        bool off = false;
        b.Quick = async (_, cancel) => {
            b.Stopped = true;
            try {
                await Task.Delay(20000, cancel);
            } catch (OperationCanceledException) {
                off = true;
                throw;
            }
            return Pass;
        };
        double start = Clock.Now;
        var (ok, note, info) = await b.Run("New-Item six.txt");
        Assert.AreEqual((false, "用户刚说了话或停止了任务", """{"void":true}""", false), (ok, note, info.ToJsonString(), b.There("six.txt")));
        await Until(() => off, "called off");
        Assert.IsTrue(Clock.Now - start < 10);
        Assert.AreEqual((1, 0), (b.Said.Count, b.Cards.Count));   // the other model is not asked either
        Assert.IsFalse(b.Checks[^1]);
    });

    /// <summary>The host's MayStart waits until it is clear what was heard: nothing starts before it says so.</summary>
    [TestMethod] public void ANoiseDuringTheReviewOnlyHoldsItUp() => Go(async b => {
        b.Replies(Pass);
        var clear = new TaskCompletionSource<bool>();
        var asked = new List<bool>();
        var run = b.C.Run(b.Action("New-Item seven.txt"), ["做事"], words => {
            asked.Add(words);
            return clear.Task;
        }, () => false);
        await Until(() => asked.Count > 0, "asked");
        await Task.Delay(200);
        Assert.AreEqual((false, 0), (b.There("seven.txt"), b.Runs.All.Count));
        clear.SetResult(true);
        Assert.IsTrue((await run).Ok);
        Assert.IsTrue(b.There("seven.txt"));
        CollectionAssert.AreEqual((bool[])[true], asked);
    });

    [TestMethod] public void AScriptChangedSinceItsReview() => Go(async b => {
        string file = b.At("a.py");
        File.WriteAllText(file, "print('first')");
        b.Quick = (_, _) => {
            if (b.Said.Count == 1) File.WriteAllText(file, "print('and second')");
            return Task.FromResult<string?>(Pass);
        };
        var (_, note, _) = await b.Run($"& '{TestEnv.Python}' a.py");
        CollectionAssert.AreEqual((bool[])[false, true], b.Said.Select(x => x.Contains("and second")).ToArray());
        Has("and second", note);
        // One that never stops changing is for the user.
        int n = 0;
        b.Said.Clear();
        File.WriteAllText(file, "print()");   // what is there passed already
        b.Quick = (_, _) => {
            File.WriteAllText(file, $"print('{new string('x', ++n)}')");
            return Task.FromResult<string?>(Pass);
        };
        Assert.IsFalse((await b.Run($"& '{TestEnv.Python}' a.py")).Ok);
        Assert.AreEqual((3, "要运行的脚本一直在变"), (b.Said.Count, b.Cards.Single().Why));
    });

    // --- running ---

    [TestMethod] public void WordsWhileItRunsDoNotEndIt() => Go(async b => {
        b.Replies(Pass);
        bool leave = false;
        var run = b.Run("New-Item eight.txt; Write-Output 开始; while (!(Test-Path go.txt)) { Start-Sleep -m 50 }; Write-Output 完了", leave: () => leave);
        await Until(() => b.Runs.All.Count > 0 && b.Runs.All[0].Output().Contains("开始"), "started");
        leave = true;
        var (ok, note, info) = await run;
        Assert.AreEqual((true, true), (ok, info["left"]!.GetValue<bool>()));
        foreach (string x in (string[])["还在运行（r1", "开始"]) Has(x, note);
        Has("后台命令 r1", b.C.UnderWay());
        Assert.AreEqual("", b.C.News());
        File.WriteAllText(b.At("go.txt"), "");
        var waited = await b.C.WaitRun(new() { ["run"] = "r1" }, () => false);
        Assert.AreEqual((true, "met"), (waited.Ok, waited.End));
        Has("完了", waited.Note);
        Assert.AreEqual(("", ""), (b.C.UnderWay(), b.C.News()));   // it was told already
        Assert.AreEqual("already", (await b.C.WaitRun(new() { ["run"] = "r1" }, () => false)).End);
    });

    [TestMethod] public void ALongOneGoesToTheBackgroundAndIsEnded() => Go(async b => {
        b.Replies(Pass);
        b.C.WaitS = 0.3;
        var (_, note, info) = await b.Run("New-Item nine.txt; Start-Sleep 30");
        Has("还在运行（r1", note);   // the host adds that it went to the background
        Assert.IsTrue(info["left"]!.GetValue<bool>());
        b.C.WaitRunS = 0.1;
        Assert.AreEqual("timeout", (await b.C.WaitRun(new() { ["run"] = "r1" }, () => false)).End);
        Assert.AreEqual("stopped", (await b.C.WaitRun(new() { ["run"] = "r1" }, () => true)).End);
        var (run, _) = b.C.FindRun(new() { ["run"] = "r1" });
        await b.Runs.End(run!, "model");
        Has("半成品", b.C.Result(run!));
        Assert.AreEqual(0, b.Runs.Live().Count);
    });

    [TestMethod] public void NewsOfOneThatEnded() => Go(async b => {
        b.Replies(Pass);
        var (_, _, info) = await b.Run("New-Item ten.txt; Write-Output 结果", a => a["bg"] = true);
        Assert.IsFalse(info["left"]!.GetValue<bool>());
        await b.Runs.All[0].Over.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.AreEqual("", b.Make("a1").News());   // each hears only of its own
        string news = b.C.News();
        Has("后台命令 r1", news);
        Has("结果", news);
        Assert.AreEqual("", b.C.News());
    });

    [TestMethod] public void StopAndWhatGoesOn() => Go(async b => {
        b.Replies(Pass);
        var run = b.Run("New-Item eleven.txt; Start-Sleep 30");
        await Until(() => b.There("eleven.txt"), "started");
        b.Stopped = true;
        await b.C.LetGo();
        Assert.IsTrue((await run).Ok);
        Assert.AreEqual((1, true), (b.Runs.Live().Count, b.Runs.All[0].Away));
    });

    [TestMethod] public void StopEndsWhatOnlyReads() => Go(async b => {
        var run = b.Run("Start-Sleep 30");
        await Until(() => b.Runs.Live().Count > 0, "started");
        b.Stopped = true;
        var (_, _, info) = await run;   // it lets go by itself
        Assert.AreEqual((0, "stop"), (b.Runs.Live().Count, b.Runs.All[0].EndedBy));
        Assert.IsTrue(info["left"]!.GetValue<bool>());
    });

    [TestMethod] public void LeavingEndsAll() => Go(async b => {
        b.Replies(Pass);
        await b.Run("New-Item twelve.txt; Start-Sleep 30", a => a["bg"] = true);
        Assert.AreEqual(1, b.Runs.Live().Count);
        await b.Runs.Close();
        Assert.AreEqual(0, b.Runs.Live().Count);
    });

    /// <summary>In the folder for what only the work needs, without a question about the place. A cwd that is wrong stays wrong.</summary>
    [TestMethod] public void ACommandWithoutAFolder() => Go(async b => {
        string temp = b.Dir.At("temp/k1");
        var tools = new Tools([b.At("")], new() { Backup = b.Backup, Temp = temp }) { Turn = "7.0" };
        var shell = new Shell(b.Runs, new(parse.Parse, tools.Ok, tools.Roots, [], b.Shell.Reviewer.Asks), "k1", () => true);
        var c = new CommandRunner("", CommandRunner.MainChars, tools, shell, b, [], () => "");
        b.Replies("""{"why":"好","ok":true}""");
        foreach (Action<JsonObject> none in (Action<JsonObject>[])[a => a.Remove("cwd"), a => a["cwd"] = "", a => a["cwd"] = null]) {
            var (ok, note, _) = await b.Run("Set-Content made.txt 1; $PWD.Path", none, c: c);
            Assert.IsTrue(ok, note);
            Has($"没有写 cwd，在临时文件夹 {temp} 里运行。退出码 0\n{temp}", note);
        }
        Assert.IsTrue(File.Exists(Path.Join(temp, "made.txt")));
        Assert.AreEqual(0, b.Cards.Count);
        Assert.IsFalse(tools.ShownRoots.Contains(temp));
        Assert.AreEqual("动作格式不对", (await b.Run("dir", a => a["cwd"] = 3, c: c)).Note);
    });

    [TestMethod] public void RefusedBeforeAnything() => Go(async b => {
        var (ok, note, info) = await b.Run("gc a |");
        Assert.IsFalse(ok);
        Has("命令有语法错误（Windows PowerShell 5.1），没有执行：", note);
        Assert.AreEqual("local", S(info["by"]));
        foreach (Action<JsonObject> bad in (Action<JsonObject>[])[a => a["bg"] = "yes", a => a["bg"] = 2, a => a["command"] = "", a => a["command"] = 3, a => a["cwd"] = 3, a => a["changes"] = "a.txt",
                                                                  a => a["changes"] = new JsonArray(1), a => a.Remove("command")])
            Assert.AreEqual("动作格式不对", (await b.Run("dir", bad)).Note);
        foreach (Action<JsonObject> bad in (Action<JsonObject>[])[a => a.Remove("cwd"), a => a["cwd"] = "", a => a["cwd"] = null]) Has("缺 cwd", (await b.Run("dir", bad)).Note);
        Has("不在允许的目录", (await b.Run("dir", a => a["cwd"] = @"C:\Windows")).Note);
        Has("网络路径", (await b.Run(@"dir \\server\share")).Note);
        foreach (var (run, said) in ((JsonNode?, string)[])[("r9", "没有编号为 r9 的命令"), (null, "没有编号为 None 的命令"), (9, "没有编号为 9 的命令"), (new JsonArray("r1", true), "没有编号为 ['r1', True] 的命令")]) {
            var waited = await b.C.WaitRun(new() { ["run"] = run }, () => false);
            Assert.AreEqual((false, said, null), (waited.Ok, waited.Note, waited.End));
        }
        Assert.AreEqual((0, 0, 0), (b.Said.Count, b.Cards.Count, b.Runs.All.Count));
    });

    [TestMethod] public void ThreeAtATime() => Go(async b => {
        for (int i = 0; i < Runs.Most; i++) await b.Run("Start-Sleep 30", a => a["bg"] = true);
        var (ok, note, info) = await b.Run("dir");
        Assert.AreEqual((false, "已经有 3 条命令在跑，等一条跑完或结束一条再试", 0), (ok, note, info.Count));
    });

    // --- what it changes, and what is told ---

    [TestMethod] public void WhatACommandChangesIsKept() => Go(async b => {
        b.Replies(Pass);
        string file = b.At("a.txt");
        File.WriteAllText(file, "before");
        var (ok, note, _) = await b.Run("Set-Content a.txt after -NoNewline", a => a["changes"] = new JsonArray(file));
        Assert.AreEqual((true, "after"), (ok, File.ReadAllText(file)), note);
        var c = b.Backup.Changes().Single();
        Assert.AreEqual((PyPath.RealPath(file), "7.0"), (c.Path, c.Turn));
        b.Tools.Restore(file);
        Assert.AreEqual("before", File.ReadAllText(file));
        // One that goes on in the background is noted once it ends, under the turn it began in.
        int n = b.Backup.Changes().Count;
        await b.Run("while (!(Test-Path go.txt)) { Start-Sleep -m 50 }; Set-Content a.txt later -NoNewline", a => (a["changes"], a["bg"]) = (new JsonArray(file), true));
        b.Tools.Turn = "8.0";
        Assert.IsFalse(b.Runs.All[^1].Noted!.IsCompleted);
        File.WriteAllText(b.At("go.txt"), "");
        await b.Runs.All[^1].Noted!.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.AreEqual("later", File.ReadAllText(file));
        Assert.AreEqual((n + 1, true), (b.Backup.Changes().Count, b.Backup.Changes().TrueForAll(x => x.Turn == "7.0")));
    });

    [TestMethod] public void WhatCannotBeKeptIsNotChanged() => Go(async b => {
        b.Replies(Pass);
        var (ok, note, info) = await b.Run("New-Item no.txt", a => a["changes"] = new JsonArray(b.Dir.At("outside.txt")));
        Assert.AreEqual((false, false, "quick"), (ok, b.There("no.txt"), S(info["by"])));
        StringAssert.StartsWith(note, "没有执行：");
        Has("不在允许的目录", note);
        Assert.AreEqual(0, b.Runs.All.Count);
    });

    [TestMethod] public void NothingPersonalIsTold() => Go(async b => {
        b.Private = ["秘密"];
        var c = b.Make("");
        var (_, note, _) = await b.Run("Write-Output 一个秘密", c: c);
        HasNot("秘密", note);
        StringAssert.EndsWith(note, "\n输出含个人信息，未返回");
        File.WriteAllText(b.At("a.txt"), "一个秘密");
        var (ok, text, _) = await b.Kit().Call("read", new() { ["path"] = b.At("a.txt") }, null!, _ => Task.FromResult(true), () => false);
        Assert.AreEqual((false, "输出含个人信息，未返回"), (ok, text));
    });

    // --- a job's tools ---

    [TestMethod] public void TheToolsOfAJob() => Go(async b => {
        var kit = b.Kit();
        Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject? args) => kit.Call(name, args, null!, _ => Task.FromResult(true), () => false);
        string p = b.At("a.txt");
        foreach (var (name, args, said) in ((string, JsonObject?, string)[])[
            ("dance", [], "没有 dance 这个工具"), ("read", null, "参数不对：path"), ("read", new() { ["path"] = 3 }, "参数不对：path"), ("read", new() { ["path"] = null, ["x"] = 1 }, "参数不对：path、x"),
            ("read", new() { ["path"] = p, ["start"] = "1", ["end"] = true }, "参数不对：start、end"), ("read", new() { ["path"] = p, ["start"] = JsonNode.Parse("1.0") }, "参数不对：start"),
            ("search", new() { ["regex"] = 1, ["text"] = "a", ["path"] = p }, "参数不对：regex"), ("run", new() { ["command"] = "dir", ["cwd"] = p, ["changes"] = new JsonArray(1) }, "参数不对：changes"),
            ("wait_run", new() { ["run"] = "r5" }, "没有编号为 r5 的命令"), ("end_run", new() { ["run"] = "r5" }, "没有编号为 r5 的命令")])
            Assert.AreEqual((false, said), ((await Call(name, args)).Ok, (await Call(name, args)).Text));
        Assert.IsTrue((await Call("write", new() { ["path"] = p, ["content"] = "one\ntwo\n" })).Ok);
        Assert.AreEqual("2| two", (await Call("read", new() { ["path"] = p, ["start"] = 2, ["end"] = null })).Text);
        Assert.AreEqual((true, "1| one\n2| two"), ((await Call("read", new() { ["path"] = p, ["end"] = JsonNode.Parse("99999999999999999999") })).Ok, (await Call("read", new() { ["path"] = p })).Text));
        Assert.IsTrue((await Call("edit", new() { ["path"] = p, ["old"] = "o", ["new"] = "0", ["all"] = true })).Ok);
        Assert.AreEqual("0ne\ntw0\n", File.ReadAllText(p));
        Has("tw0", (await Call("search", new() { ["path"] = b.At(""), ["text"] = "W0" })).Text);
        kit.Compacted([]);
        Has("先用 read", (await Call("edit", new() { ["path"] = p, ["old"] = "0ne", ["new"] = "x" })).Text);
        File.WriteAllBytes(b.At("p.png"), [1, 2]);
        CollectionAssert.AreEqual((string[])[PyPath.RealPath(b.At("p.png"))], (await Call("read", new() { ["path"] = b.At("p.png") })).Pictures.ToArray());
        using (FileText.Open(p)) {
            await Call("read", new() { ["path"] = p });
            StringAssert.StartsWith((await Call("write", new() { ["path"] = p, ["content"] = "x" })).Text, "执行失败：PermissionError");
        }
        // News of a command of its own come with whatever it does next.
        await b.Run("Write-Output 结果", a => a["bg"] = true, c: kit);
        await b.Runs.All[0].Over.WaitAsync(TimeSpan.FromSeconds(15));
        string text = (await Call("list", new() { ["path"] = b.At("") })).Text;
        Has("a.txt\n", text);
        Has("\n\n后台命令 r1（Write-Output 结果）结束了", text);
        await b.Run("Start-Sleep 30", a => a["bg"] = true, c: kit);
        Has("你结束了它", (await Call("end_run", new() { ["run"] = "r2" })).Text);
    });
}
