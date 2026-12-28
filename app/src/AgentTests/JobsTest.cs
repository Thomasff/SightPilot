using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Work in the background through the host: test_jobs.py. Real crew, tools, backup and session; scripted models, stand-in
/// desktop. All files are made here, in a temporary folder, and nothing is put in the user's recycle bin.</summary>
[TestClass] public partial class JobsTest : HostPlay {
    /// <summary>What the model of the jobs says, made when it is asked for, and how many seconds that takes.</summary>
    readonly record struct Word(Func<JsonObject> Said, double Delay = 0.02) {
        public static implicit operator Word(string text) => new(() => Obj(("content", text)));
        public static implicit operator Word(JsonObject message) => new(() => message);
        public Word After(double delay) => this with { Delay = delay };
    }

    sealed class Both(Line[] replies, params Word[] job) : Script(replies) {
        readonly List<Word> job = [.. job];
        public readonly List<List<JsonObject>> Heard = [];

        public override async Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) {
            Heard.Add(Copy(messages));
            var (said, delay) = Next(job);
            await Task.Delay(TimeSpan.FromSeconds(delay), cancel);
            var message = Obj([("role", "assistant"), .. said().Select(p => (p.Key, p.Value?.DeepClone()))]);
            Note(Usage());
            return new(message, message.ContainsKey("tool_calls") ? "tool_calls" : "stop", 1, Obj(("prompt_tokens", 100), ("completion_tokens", 20)));
        }

        /// <summary>The latest result a job was given.</summary>
        public string Latest => Content(Heard[^1][^1]);
    }

    /// <summary>Hands work over and runs commands the way the real one does.</summary>
    class JobEx : Ex {
        static readonly HashSet<string> Long = ["run"], Free = ["wait"];
        readonly Tools tools;
        readonly CommandRunner commands;
        readonly Background background;

        public JobEx(IUi ui) : base(ui) {
            tools = ui.Tools();
            background = new(ui.Crew());
            commands = new("", CommandRunner.MainChars, tools, ui.Shell(tools), ui, [], RulesTold);
        }

        public override IReadOnlySet<string> LongVerbs => Long;
        public override IReadOnlySet<string> FreeVerbs => Free;
        public override Tools? Tools => tools;
        public override Crew? Crew { get => background.Crew; set => background.Crew = value; }

        public override Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) =>
            commands.Run(a, words, mayStart, stopped, leave);
        public override string News() => commands.News();
        public override string UnderWay() => commands.UnderWay();

        public override bool HasAgents => true;
        public override double? MailSince => background.MailSince;
        public override bool MailUrgent => background.MailUrgent;
        public override string Mail() => background.Mail();
        public override Task<(bool Ok, string Note, string? Ident)> Agent(JsonNode? a, IReadOnlyList<string> words, IReadOnlyList<string> latest) => background.Agent(a, words, latest);
        public override string? Awaited() => background.Awaited();
        public override bool AtWork(string ident) => background.AtWork(ident);

        public override bool HasWaits => true;
        public override Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) => background.WaitAgent(a, stopped);

        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            if (HostText.String(a["do"]) != "write") return await base.Act(a, words);
            try {
                return new(true, await Task.Run(() => tools.Write(HostText.String(a["path"])!, HostText.String(a["content"])!)));
            } catch (ToolError e) {
                return new(false, e.Message);
            }
        }
    }

    // ---------- a pretended window for the executor of the desktop: SimEx of live_jobs.py ----------

    /// <summary>No windows but the pretended one: what would look at those of the user fails, as SHUT there.</summary>
    sealed class Shut(Halt halt) : Windows(halt) {
        static InvalidOperationException No => new("the desktop is not part of this test");
        public override SightPilot.Agent.Desktop.Desk Window(Connection shared, nint h) => new(null, Halt, h);
        public override string ExeOf(nint h) => "";   // so that nothing is recalled of an app, which SimEx overrides
        public override string Title(nint h) => throw No;
        public override List<nint> All() => throw No;
        public override List<nint> MainWindows(IReadOnlySet<int> mine) => throw No;
        public override nint FrontWindow(IReadOnlySet<int> mine) => throw No;
        public override bool IsMine(Spot? point, IReadOnlySet<int> mine) => throw No;
        public override bool OursNear(IReadOnlyList<Spot> points, IReadOnlySet<int> mine) => throw No;
        public override bool Alive(nint h) => throw No;
        public override nint Foreground() => throw No;
        public override nint At(Spot? point = null) => throw No;
        public override int PidOf(nint h) => throw No;
        public override Picture Screenshot(Rect at) => throw No;
    }

    sealed class NoReader : ITextReader {
        public string? Broken => null;
        public void Warm() { }
        public JsonArray Read(Picture picture) => [];
        public void Close() { }
    }

    /// <summary>A settings dialog: options to click, boxes to type in. What the user sees otherwise is not there.</summary>
    sealed class SimEx(Halt halt, IUi ui, Tools tools, string home, Dictionary<string, string> state) : LiveEx(null, new Shut(halt), halt, null, 1, ui, new() {
        Tools = tools, Home = home, Shell = ui.Shell(tools), Crew = ui.Crew(), Skills = ui.Skills(), Reader = new NoReader(),
    }) {
        public override string Name(nint h) => "设置 - 小工具";
        public override string App(nint h) => "tool";
        public override string Where() => "";

        public override Task<string> View() => Task.FromResult(string.Join('\n', (string[])["""- 窗口 "设置 - 小工具" """.TrimEnd(),
            .. ((string[])["浅色", "深色"]).Select(x => $"  - 单选按钮 \"{x}\"" + (state["主题"] == x ? "[已选中]" : "")),
            .. ((string[])["端口", "版本号"]).Select(k => $"  - 编辑框 \"{k}\"=\"{state[k]}\""), "  - 按钮 \"保存\"", "  - 按钮 \"重启\"", $"  - 文本 \"{state["状态"]}\""]));

        public override Task Begin(IReadOnlyList<JsonObject> steps) => Task.CompletedTask;
        public override Task<bool> Motion() => Task.FromResult(false);
        public override Task<string> Changes() => Task.FromResult("");
        public override Task<IReadOnlyList<string>?> Picture() => Task.FromResult<IReadOnlyList<string>?>(null);
        public override Task<string?> Intruder() => Task.FromResult<string?>(null);

        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            string verb = HostText.String(a["do"]) ?? "", at = HostText.String(a["target"]) ?? "";
            if (ToolVerbs.ContainsKey(verb) || verb == "end_run") return await base.Act(a, words);
            await Task.Delay(300);
            if (verb == "click" && at is "浅色" or "深色") state["主题"] = at;
            else if (verb == "click" && at is "保存" or "重启") state["状态"] = "已" + at;
            else if (verb == "type" && at != "" && state.ContainsKey(at)) state[at] = HostText.String(a["text"]) ?? "";   // where the caret was before is not needed here
            else if (verb is not ("click" or "type" or "key" or "wait")) return new(false, "这个窗口只能点击和输入");
            return new(true, "已完成");
        }

        public override IReadOnlyList<Rect>? Spot(JsonObject m) => [];
        public override Task<string?> Mark(JsonObject m) {
            m = m.DeepClone().AsObject();
            m["placed"] = "text";
            Marks.Add(m);
            return Task.FromResult<string?>(null);
        }
    }

    // ---------- a run ----------

    readonly TempFolder folder = new();
    readonly string home, work, ini;
    readonly List<string> bin = [];
    int calls;
    string was = "";
    List<string> offer = [];
    Action<Host> also = _ => { };

    public JobsTest() {
        string top = PyPath.RealPath(folder.Path);
        (home, work) = (Path.Join(top, ".SightPilot"), Path.Join(top, "work"));
        ini = Path.Join(work, "a.ini");
        foreach (string d in (string[])["memory", "history"]) Directory.CreateDirectory(Path.Join(home, d));
        Directory.CreateDirectory(Path.Join(top, "temp"));
        folder.Put("work/a.ini", "port=80\r\n");   // as write_text() does
        (pace.ActiveS, pace.MailS) = (0, 0.6);
    }

    [TestCleanup] public void Clean() => folder.Dispose();

    protected override void Prepare(Host h) {
        h.Jobs.Describe = _ => "Python：没有";
        h.Jobs.Temp = Path.Join(Path.GetDirectoryName(home), "temp");
        h.Jobs.Recycle = p => {
            lock (bin) bin.Add(p);
            File.Delete(p);
        };
        also(h);
    }

    /// <param name="start">In place of what the user says at the start.</param>
    Both Go(Both script, Timed[]? timed = null, bool trusted = true, Func<IUi, TaskExecutor>? make = null, JsonObject? say = null, Action? start = null, params (string, JsonNode?)[] more) {
        (desk.Make, desk.OpenS) = (make ?? (ui => new JobEx(ui)), 0);
        Play(script, [At(0, Msg("conversation", ("id", "k1"), ("items", new JsonArray()))), start is null ? At(0.01, say ?? SAY) : At(0.01, start), .. timed ?? []],
            setup: Obj([("home", Path.Join(home, "memory")), ("trustedDirs", trusted ? new JsonArray(work) : new JsonArray()), .. more]));
        return script;
    }

    /// <summary>A reply that gives work to the background.</summary>
    static string Hand(params (string, JsonNode?)[] agent) => HandOf(null, NoPlan, agent);
    static string HandOf(JsonNode? act, string[]? plan, params (string, JsonNode?)[] agent) {
        var o = SlowOf(act, null, plan);
        o["agent"] = Obj(agent);
        return PyJson.Write(o);
    }

    JsonObject Use(string name, params (string, JsonNode?)[] args) => Obj(("content", ""), ("tool_calls", new JsonArray(
        Obj(("id", $"c{++calls}"), ("type", "function"), ("function", Obj(("name", name), ("arguments", PyJson.Write(Obj(args)))))))));

    Word Read() => Use("read", ("path", ini));
    Word Edit(string to = "port=81") => Use("edit", ("path", ini), ("old", "port=80"), ("new", to));
    Word Ask() => Use("tell_main", ("text", "改成几？"), ("wait", true));

    static JsonObject Job(string what, string id, string conversation = "k1") => Msg("job." + what, ("conversation", conversation), ("id", id));
    static JsonObject Open(string conversation) => Msg("conversation", ("id", conversation), ("items", new JsonArray()));
    static Action Nothing => () => { };

    /// <summary>As read_text() gives it.</summary>
    static string Read(string path) => File.ReadAllText(path).Replace("\r\n", "\n");

    /// <summary>The jobs and their states, each time they were sent.</summary>
    List<List<string>> Jobs() => [.. Of("jobs").Select(m => m["jobs"]!.AsArray().Select(j => $"{j!["id"]} {j["state"]}").ToList())];
    List<JsonObject> Entries(string kind) => [.. Of("item").Select(m => m["item"]!.AsObject()).Where(i => HostText.String(i["kind"]) == kind)];
    List<JsonObject> Results() => Entries("result");
    static List<string> Paths(JsonObject result, string key = "path") => [.. (result["files"] as JsonArray ?? []).Select(f => f![key]!.GetValue<string>())];
    JsonNode? Answered(int req) {
        var m = Of("answer").Single(a => a["req"]!.GetValue<int>() == req);
        return m.ContainsKey("data") ? m["data"] : m["error"];
    }
    JsonNode FirstFile() => Results()[0]["files"]![0]!["id"]!.DeepClone();
    Action File_(string what, int req) => () => host.Handle(Msg("file." + what, ("conversation", "k1"), ("id", FirstFile()), ("req", req)));
    Action Seen => () => was = Read(ini);
    Action Offered => () => offer = Jobs()[^1];
    Crew TheCrew => host.Jobs.Crews["k1"];
    List<string?> Clicks => [.. desk.Ex.SelectMany(ex => ex.Clicks)];
    string? Outcome => HostText.String(host.Status["outcome"]);

    readonly Dictionary<string, (bool Held, string Text)> looks = [];
    /// <summary>Notes whether the jobs are held back and what the file is.</summary>
    Action Look(string name) => () => looks[name] = (TheCrew.Held, Read(ini));

    Action Leave => () => {
        async Task Out() {
            await Task.Yield();
            host.Jobs.Closed = true;
            host.Stop();
            await host.Jobs.Close();
        }
        host.Later(Out());
    };

    // ---------- the tests ----------

    [TestMethod] public void SentOutDoneAndTakenBack() {
        var m = Go(new([Hand(("task", "端口改成 81"), ("title", "改端口"))], Read(), Edit(), "改好了：端口 81"), [
            At(2.2, () => {
                File_("diff", 1)();
                File_("restore", 2)();
            }), At(2.7, Seen), At(2.8, File_("redo", 3))]);
        var r = Results()[0];
        Assert.AreEqual(("改好了：端口 81", "改端口"), (r["text"]!.GetValue<string>(), r["job"]!.GetValue<string>()));
        Same([ini], Paths(r));
        Same(["changed"], Paths(r, "op"));
        Assert.AreEqual(("port=80\n", "port=81\n"), (was, Read(ini)));
        SameJson(Obj(("state", "restored"), ("touched", false)), Answered(2));
        SameJson(Obj(("state", "changed"), ("touched", false)), Answered(3));
        Assert.IsTrue(Answered(1)!.AsArray().Any(d => HostText.String(d!["op"]) == "add" && d["text"]!.GetValue<string>().Contains("81")));
        Same(["restored", "changed"], Of("files").Select(x => x["files"]![0]!["state"]!.GetValue<string>()));
        Same([], Jobs()[^1]);
        Same(["后台做完了"], Of("toast").Select(x => x["title"]!.GetValue<string>()));   // not twice
        Has("「做事」", Str(m.Heard[0]));
        Assert.IsTrue(File.Exists(Path.Join(home, "history", "k1", "agents", "a1.jsonl")));
    }

    [TestMethod] public void TheDayIsToldTheSameInAnyRegion() {
        var usual = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");   // where it is the year 2569 in 2026
        try {
            var m = Go(new([Hand(("task", "端口改成 81"), ("title", "改端口"))], Read(), Edit(), "改好了"), []);
            string today = $"今天是 {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";
            Has(today, Content(m.Heard[0][1]));
            foreach (string part in (string[])[today, "k1", work]) Lacks(part, Content(m.Heard[0][0]));   // the system message is the same in every conversation
        } finally {
            CultureInfo.CurrentCulture = usual;   // the next test may run on this thread
        }
    }

    [TestMethod] public void PreferencesAndRulesGoWithTheWork() {
        folder.Put(".SightPilot/memory/偏好.md", "金额留两位小数");
        folder.Put(".SightPilot/memory/rules/rules.json", """[{"what":"不许改端口","names":["端口"],"then":"block"}]""");
        var m = Go(new([Hand(("task", "看端口")), DONE], "看过了"), make: ui => new SimEx(new Halt(), ui, ui.Tools(), Path.Join(home, "memory"),
            new() { ["主题"] = "浅色", ["端口"] = "80", ["版本号"] = "", ["状态"] = "" }));
        Has("金额留两位小数", Content(m.Heard[0][1]));
        Has("1. 不许改端口", Content(m.Heard[0][1]));
    }

    [TestMethod] public void WhatFollowsIsDoneByTheMainOne() {
        var m = Go(new([HandOf(null, ["改", "重启"], ("task", "改端口"), ("then", "重启软件")), Slow(Click("重启")), DONE], Read(), Edit(), "改好了"));
        Same(["重启"], Clicks);
        Assert.AreEqual(1, desk.Ex.Count);   // it waited
        Has("改好了", Str(m.Asked[1].TakeLast(3)));
        Assert.IsTrue(Of("status").Exists(x => Replies.Truthy(x["status"]!["waiting"])));
        Same(["working", "done"], Phases());
    }

    [TestMethod] public void WhatFollowsIsNotLostWhenOnlyThePlanTellsOfIt() {
        var m = Go(new([HandOf(null, ["改", "重启"], ("task", "改端口")), Slow(Do("wait", ("agent", "a1")), null, "改", "重启"), Slow(Click("重启")), DONE],
            Read().After(0.6), Edit(), "改好了"));
        Same(["重启"], Clicks);
        Has("没写 then", Str(m.Asked[1].TakeLast(3)));
    }

    [TestMethod] public void AQuestionStartsATaskThatAnswersIt() {
        var m = Go(new([Hand(("task", "改端口")), Hand(("to", "a1"), ("tell", "81")), Slow(null, Obj(("text", "在改")), NoPlan)], Ask().After(0.6), Read(), Edit(), "改好了"),
            [At(2.2, Nothing)]);
        Assert.AreEqual("port=81\n", Read(ini));
        Has("改成几？", Content(m.Asked[1][1]));
        Assert.AreEqual(1, Entries("user").Count);
        Assert.IsTrue(Jobs().Exists(j => j.SequenceEqual(["a1 asking"])));
    }

    void StoppedInWords(Timed how) {
        also = h => h.Jobs.Deaf = true;
        var m = Go(new([Hand(("task", "改端口"))], Ask().After(0.6), new Word(() => Obj(("content", "x")), 5)), [how]);   // the main one is done by then
        Assert.AreEqual("halted", TheCrew.Get("a1").State);
        Same([], Jobs()[^1]);
        Assert.AreEqual((1, 1), (m.Asked.Count, m.Heard.Count));
        Same(["做事"], Entries("user").Select(i => i["text"]!.GetValue<string>()));
    }

    [TestMethod] public void StoppedByTyping() => StoppedInWords(At(1.2, Say("停")));

    [TestMethod] public void StoppedInPlaceOfAnAnswer() => StoppedInWords(At(1.2, HostText.With(Job("answer", "a1"), ("text", "停止"))));

    [TestMethod] public void StoppedByVoice() => StoppedInWords(At(1.2, () => host.Mic.Event(Msg("words", ("text", "先停")))));

    [TestMethod] public void TheUserAnswersItAndStopsIt() {
        also = h => h.Jobs.Deaf = true;
        var m = Go(new([Hand(("task", "改端口")), Hand()], Ask().After(0.6), new Word(() => Obj(("content", "x")), 5)),
            [At(1.2, HostText.With(Job("answer", "a1"), ("text", "82"))), At(1.6, Msg("stop"))]);
        Assert.AreEqual(1, Content(m.Heard[1][^1]).Split("82").Length - 1);
        Assert.IsTrue(Items().SkipLast(1).Contains(("user", "82")));
        Assert.AreEqual("halted", TheCrew.Get("a1").State);
        Same([], Jobs()[^1]);
    }

    [TestMethod] public void DoneWhileAnotherConversationIsOpen() {
        Go(new([Hand(("task", "改端口"), ("then", "重启软件")), Slow(Click("重启")), DONE], Read().After(0.6), Edit(), "改好了"),
            [At(0.4, Open("k2")), At(1.6, Offered), At(1.7, Open("k1")), At(1.8, HostText.With(Job("go", "a1"), ("yes", true)))]);
        Same(["a1 offer"], offer);
        Assert.AreEqual("k1", HostText.String(Of("item").First(m => HostText.String(m["item"]!["kind"]) == "result")["conversation"]));
        Same(["重启"], Clicks);
        Assert.IsFalse(Items().Contains(("notice", "已停止")));
    }

    [TestMethod] public void LeavingTheAppIsNoStopOfTheUsers() {
        Go(new([Hand(("task", "t")), (Slow(null, null, NoPlan), 5)], Read().After(5)),
            [At(0.4, Say("另外")), At(0.6, Msg("stop", ("quitting", true))), At(0.7, Offered), At(0.8, Msg("stop")), At(1.0, Nothing)]);
        Same(["a1 working"], offer);
        Assert.AreEqual("halted", TheCrew.Get("a1").State);
    }

    [TestMethod] public void NotToBeGoneOnWith() {
        Go(new([Hand(("task", "改端口"), ("then", "重启软件"))], Read().After(0.6), Edit(), "改好了"),
            [At(0.4, Open("k2")), At(1.6, HostText.With(Job("go", "a1"), ("yes", false)))]);
        Same([], Jobs()[^1]);
        Assert.AreEqual(0, TheCrew.Waiting.Count);
        Assert.IsTrue(Items().Exists(i => i.Text?.Contains("先不接着做") == true));
    }

    [TestMethod] public void NothingIsWrittenWhileTheUserWrites() {
        Go(new([Hand(("task", "改端口"))], Read().After(0.4), Edit(), "改好了"),
            [At(0.3, Msg("input", ("focused", true), ("text", true))), At(1.0, Seen), At(1.1, Msg("input", ("focused", false))), At(1.6, Nothing)]);
        Assert.AreEqual(("port=80\n", "port=81\n"), (was, Read(ini)));
    }

    [TestMethod] public void ACaretInTheEmptyBoxHoldsNothingBack() {
        Go(new([Hand(("task", "改端口"))], Read().After(0.4), Edit(), "改好了"), [At(0.3, Msg("input", ("focused", true), ("text", false))), At(1.6, Nothing)]);
        Assert.AreEqual("port=81\n", Read(ini));
    }

    [TestMethod] public void AFolderNotTrustedIsAskedFor() {
        Go(new([Hand(("task", "改端口"))], Read(), Edit(), "改好了"), [At(1.0, Yes(also: true)), At(1.5, Nothing)], trusted: false);
        var card = Of("confirms").First(m => m["confirms"]!.AsArray().Count > 0)["confirms"]![0]!;
        Assert.AreEqual("port=81\n", Read(ini));
        Assert.IsTrue(Replies.Truthy(card["also"]));
        Has("后台：", card["object"]!.GetValue<string>());
        Assert.IsTrue(Of("trust").Exists(x => x.Count == 2 && PyPath.RealPath(x["path"]!.GetValue<string>()) == work));
    }

    [TestMethod] public void TheQuestionOfAStoppedOneGoesAway() {
        Go(new([Hand(("task", "改端口"))], Read(), Edit(), "改好了"), [At(1.0, Job("stop", "a1")), At(1.4, Nothing)], trusted: false);
        Assert.AreEqual(0, Of("confirms")[^1]["confirms"]!.AsArray().Count);
        Assert.AreEqual("port=80\n", Read(ini));
    }

    [TestMethod] public void WhatTheMainOneWrote() {
        string made = Path.Join(work, "b.txt");
        var m = Go(new([Slow(Do("write", ("path", made), ("content", "x"))), DONE, Slow(null, null, NoPlan)]), [At(0.9, File_("restore", 1)), Once(() => Of("files").Count > 0, Say("还在吗"))]);
        var r = Results();
        Assert.AreEqual(1, r.Count);
        Assert.IsNull(HostText.String(r[0]["text"]));
        Same(["new"], Paths(r[0], "op"));
        Assert.IsFalse(File.Exists(made));
        Same([made], bin);
        Has($"新建了 {made}（用户已撤回）", Content(m.Asked[2][1]));
    }

    JsonObject Later() => Do("run", ("command", $"Start-Sleep 1; Set-Content -LiteralPath '{ini}' new"), ("cwd", work), ("changes", new JsonArray(ini)), ("bg", true));

    /// <summary>What it said it would change is listed once it did.</summary>
    [TestMethod] public void ACommandThatEndsAfterTheTask() {
        Go(new([Slow(Later()), DONE]), [At("asking", Yes()), Once(() => Results().Count > 0, Nothing)], more: ("commands", "ask"));
        Same([$"{ini} changed"], Results().SelectMany(r => Paths(r).Zip(Paths(r, "op"), (path, op) => $"{path} {op}")));
        Assert.AreEqual("ok", Outcome);
    }

    [GeneratedRegex(@"还在运行（(\w+)")] private static partial Regex Number();
    [GeneratedRegex(@"[A-Z]:\\[^\n]*?outputs\\[^\s，。）]+\.txt")] private static partial Regex Full();

    /// <summary>Its long output is kept as a file it can read; one left running is waited for, and what it changed is listed.</summary>
    [TestMethod] public void AJobRunsCommands() {
        string command = $"1..3000 | % {{ 'line ' + $_ + (' ' * 20) }}; Start-Sleep 1; Set-Content -LiteralPath '{ini}' new";
        Both m = null!;
        m = new([Hand(("task", "跑一下"))], Use("run", ("command", command), ("cwd", work), ("changes", new JsonArray(ini)), ("bg", true)),
            new Word(() => Use("wait_run", ("run", Number().Match(m.Latest).Groups[1].Value))),   // made once it is known what the one before gave
            new Word(() => Use("read", ("path", Full().Match(m.Latest).Value), ("start", 1500), ("end", 1501))), "跑完了");
        Go(m, [Once(() => Confirms().LastOrDefault()?.Count > 0, Yes()), Once(() => Results().Count > 0, Nothing)], more: [("commands", "ask"), ("guard", false)]);
        Has("line 1500", Content(m.Heard[3][^1]));
        Same([$"跑一下 {ini}"], Results().Select(r => $"{r["job"]} {string.Join(' ', Paths(r))}"));
    }

    [TestMethod] public void OldOnesAreDropped() {
        string[] files = [.. ((string[])["old.txt", "new.txt"]).Select(n => folder.Put($".SightPilot/history/k0/outputs/{n}", "x"))];
        File.SetLastWriteTimeUtc(files[0], DateTime.UnixEpoch.AddSeconds(1));
        Go(new([Slow(null, null, NoPlan)]));
        Assert.AreEqual((false, true), (File.Exists(files[0]), File.Exists(files[1])));
    }

    /// <summary>All in the folder was written and made long ago, also the folders.</summary>
    static void Age(string at) {
        foreach (string f in Directory.GetFileSystemEntries(at, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).OrderByDescending(f => f.Length).Append(at)) {
            FileSystemInfo info = Directory.Exists(f) ? new DirectoryInfo(f) : new FileInfo(f);
            info.CreationTimeUtc = info.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-31);
        }
    }

    /// <summary>A folder for temporary files goes once nothing was put into it for long, whatever is in it, and nothing beyond it.</summary>
    [TestMethod] public void OldTemporaryFoldersAreDropped() {
        string At(string name) => folder.At("temp/SightPilot/" + name);
        string theirs = folder.Put("work/keep/x.txt", "x");
        foreach (string f in (string[])["old/sub/deep/a.txt", "old/b.txt", "fresh/sub/a.txt", "copied/sub/old.docx", "moved/there/a.txt", "linked/a.txt", "not ours/a.txt"]) folder.Put("temp/SightPilot/" + f, "x");
        Directory.CreateDirectory(At("empty"));
        Directory.CreateDirectory(At("young"));
        ToolsTest.Junction(At("linked/link"), folder.At("work/keep"));
        ToolsTest.Junction(At("alink"), folder.At("work/keep"));
        new FileInfo(At("old/b.txt")).IsReadOnly = true;
        foreach (string name in (string[])["old", "fresh", "copied", "moved", "empty", "not ours"]) Age(At(name));
        File.SetLastWriteTimeUtc(At("fresh/sub/a.txt"), DateTime.UtcNow);
        File.SetCreationTimeUtc(At("copied/sub/old.docx"), DateTime.UtcNow);   // it keeps the time it was written
        Directory.SetLastWriteTimeUtc(At("moved"), DateTime.UtcNow);
        foreach (var f in (FileSystemInfo[])[new FileInfo(At("linked/a.txt")), new DirectoryInfo(At("linked/link")), new DirectoryInfo(At("alink")), new DirectoryInfo(At("linked"))])
            f.CreationTimeUtc = f.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-31);
        Go(new([Slow(null, null, NoPlan)]));
        Same(["copied", "fresh", "moved", "not ours", "young"], Directory.GetFileSystemEntries(folder.At("temp/SightPilot")).Select(d => Path.GetFileName(d)).Where(d => d != "k1").Order());
        Assert.IsTrue(File.Exists(At("copied/sub/old.docx")) && File.Exists(At("moved/there/a.txt")) && File.Exists(theirs));
    }

    [TestMethod] public void WithoutAKeyTheBackgroundIsNotHeld() => Assert.IsFalse(Play(new Both([]), [At(0, SAY)], key: false).Unread);

    [TestMethod] public void HoldingToTalkAndLettingGo() {
        also = h => h.Mic.AfterTalkS = 0.05;
        Go(new([Hand(("task", "t"))], Read().After(0.5), Edit(), "好了"), [
            At(0.35, () => host.Mic.Handle(Msg("mic.talk", ("on", true)))), At(0.9, Look("held")),
            At(0.95, () => host.Mic.Handle(Msg("mic.talk", ("on", false), ("cancel", true)))), At(1.6, Look("after"))]);
        Assert.AreEqual((true, "port=80\n"), looks["held"]);
        Assert.AreEqual((false, "port=81\n"), looks["after"]);
    }

    [TestMethod] public void ADraftLeftBehindInAnotherConversation() {
        Go(new([Hand(("task", "t"))], Read().After(0.5), Edit(), "好了"), [At(0.35, Msg("input", ("text", true))), At(0.5, Open("k2")), At(1.5, Look("after"))]);
        Assert.AreEqual((false, "port=81\n"), looks["after"]);
    }

    [TestMethod] public void ANoiseBeforeTheWordsAreUnderstood() {
        Go(new([Hand(("task", "t")), (Hand(("to", "a1"), ("tell", "8081")), 1.0)], Read().After(0.6), Edit(), Edit("port=8081"), "好了"),
            [At(0.4, Say("用 8081")), At(0.7, () => host.Session!.Hear()), At(0.8, () => host.Session!.Misheard()), At(1.1, Look("noise")), At(2.2, Nothing)]);
        Assert.AreEqual((true, "port=80\n"), looks["noise"]);
        Assert.AreEqual("port=8081\n", Read(ini));
    }

    [TestMethod] public void WordsThatGoToNobodyKeepItHeld() {
        var m = Go(new([Hand(("task", "t")), Hand(("to", "a9"), ("tell", "8081")), (Hand(("to", "a1"), ("tell", "8081")), 0.6), Slow(null, null, NoPlan)],
            Read().After(0.6), Edit("port=8081"), "好了"), [At(0.4, Say("用 8081")), At(0.9, Look("failed")), At(2.0, Nothing)]);
        Assert.AreEqual((true, "port=80\n"), looks["failed"]);
        Has("「用 8081」", Str(m.Heard[^1]));
    }

    [TestMethod] public void AQuestionWaitsForTheUserToComeBack() {
        Go(new([Hand(("task", "t")), Hand(("to", "a1"), ("tell", "81")), Slow(null, null, NoPlan)], Ask().After(0.6), Read(), Edit(), "好了"),
            [At(0.4, Open("k2")), At(1.0, Offered), At(1.1, Open("k1")), At(2.2, Nothing)]);
        Same(["a1 asking"], offer);
        Assert.AreEqual("port=81\n", Read(ini));
    }

    [TestMethod] public void WhatWasChangedBeforeTheAppClosedIsListed() {
        Go(new([Hand(("task", "t"))], Read(), Edit(), new Word(() => Obj(("content", "x")), 5)), [At(0.9, Leave)]);
        Go(new([], "接着做完了"), [At(0.6, Nothing)], say: Job("resume", "a1"));
        Same([ini], Results().Select(r => string.Join(' ', Paths(r))));
    }

    [TestMethod] public void AnotherConversationEndsWhatGoesOn() {
        var m = Go(new([(Slow(Click("A")), 1.5), Slow(Click("B")), DONE]), [At(0.4, Open("k2")), At(0.5, Say("点 B"))]);
        Same(["B"], desk.Ex[^1].Clicks);
        Lacks("做事", Str(m.Asked[1].Skip(1)));
    }

    [TestMethod] public void DeletingIsRefusedWhileACommandRuns() {
        JsonObject Close(int req) => Msg("job.close", ("conversation", "k1"), ("req", req));
        Go(new([Slow(Later()), DONE]), [At("asking", Yes()), Once(() => host.Commands.All.Any(r => !r.Over.IsCompleted), Close(7)), Once(() => Results().Count > 0, Close(8))], more: ("commands", "ask"));
        Has("还有命令在跑", Answered(7)!.GetValue<string>());
        Assert.IsNull(Answered(8));
    }

    [TestMethod] public void AFolderNoLongerTrusted() {
        Go(new([Hand(("task", "t"))], Read().After(0.3), Edit().After(0.4), "好了"),
            [At(0.45, Msg("setup", ("trustedDirs", new JsonArray()))), At(1.2, Job("stop", "a1")), At(1.4, Nothing)]);
        Assert.AreEqual("port=80\n", Read(ini));
    }

    /// <summary>Its own class over a pretended window.</summary>
    [TestMethod] public void TheExecutorOfTheDesktop() {
        var state = new Dictionary<string, string> { ["主题"] = "浅色", ["端口"] = "8080", ["版本号"] = "", ["状态"] = "" };
        string other = Path.Join(work, "b.txt");
        Line dark = HandOf(Click("深色"), null, ("task", "端口改成 81"), ("title", "改端口"), ("then", "点重启"));
        Go(new([Slow(Do("run", ("command", $"Set-Content -LiteralPath '{other}' new"), ("cwd", work), ("changes", new JsonArray(other)))),
                dark, dark,   // the fast layer may not, so it is asked again
                Slow(Do("wait", ("agent", "a1"), ("s", 20))), Slow(Click("重启")), DONE, DONE, DONE, DONE], Read().After(0.4), Edit(), "改好了"),
            [At("asking", Yes()), At(4.0, Nothing)], make: ui => new SimEx(new(), ui, ui.Tools(), Path.Join(home, "memory"), state), more: ("commands", "ask"));
        Assert.AreEqual(("深色", "已重启", true, "port=81\n"), (state["主题"], state["状态"], File.Exists(other), Read(ini)));
        Same(((string[])[ini, other]).Order(), Results().SelectMany(r => Paths(r)).Distinct().Order());
    }

    /// <summary>With no folder chosen a command that names none does not end up in the memory, where the user is always asked.</summary>
    [TestMethod] public void ACommandOfTheMainOneWithoutAFolder() {

        Tools? main = null;
        var m = Go(new([Slow(Do("run", ("command", "$PWD.Path"))), DONE], []), trusted: false, make: ui => {
            main = ui.Tools();
            return new SimEx(new(), ui, main, Path.Join(home, "memory"), new() { ["主题"] = "浅色", ["端口"] = "80", ["版本号"] = "", ["状态"] = "" });
        });
        string at = Path.Join(Path.GetDirectoryName(home), "temp", "SightPilot", "k1");
        Assert.AreEqual(at, main!.Temp, ignoreCase: true);
        Has($"没有写 cwd，在临时文件夹 {at} 里运行。退出码 0\n{at}", Content(m.Asked[1][^2]));
        Same([], Confirms().SelectMany(c => c));
    }

    [TestMethod] public void AConversationAboutToBeDeleted() {
        Go(new([Hand(("task", "改端口"))], Read().After(5)), [At(0.6, Msg("job.close", ("conversation", "k1"), ("req", 7))), At(0.9, Nothing)]);
        Assert.IsNull(Answered(7));
        Assert.IsFalse(host.Jobs.Crews.ContainsKey("k1"));
        Same([], Jobs()[^1]);
    }

    [TestMethod] public void ItsTemporaryFilesGoWithAConversation() {
        string mine = folder.Put("temp/SightPilot/k1/sub/a.txt", "x"), other = folder.Put("temp/SightPilot/k2/a.txt", "x"), theirs = folder.Put("work/keep/x.txt", "x");
        ToolsTest.Junction(folder.At("temp/SightPilot/k1/link"), folder.At("work/keep"));
        Go(new([Slow(null, null, NoPlan)]), [At(0.3, Msg("job.close", ("conversation", "../SightPilot"), ("req", 6))), At(0.4, Msg("job.close", ("conversation", ""), ("req", 6))),
            At(0.5, () => bin.Add($"{File.Exists(mine)}")), At(0.6, Msg("job.close", ("conversation", "k1"), ("req", 7))), At(1.0, Nothing)]);
        Assert.IsNull(Answered(7));
        Same(["True"], bin);
        Assert.AreEqual((false, true, true), (Directory.Exists(folder.At("temp/SightPilot/k1")), File.Exists(other), File.Exists(theirs)));
    }

    [TestMethod] public void WhatIsInUseIsLeftAndTheRestDeleted() {
        string busy = folder.Put("temp/SightPilot/k1/sub/m.txt", "x");
        foreach (string f in (string[])["a.txt", "sub/a.txt", "sub/z.txt", "z.txt"]) folder.Put("temp/SightPilot/k1/" + f, "x");
        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.Read))
            Go(new([Slow(null, null, NoPlan)]), [At(0.3, Msg("job.close", ("conversation", "k1"), ("req", 7))), At(1.0, Nothing)]);
        Assert.IsNull(Answered(7));
        Same([busy], Directory.GetFiles(folder.At("temp/SightPilot/k1"), "*", SearchOption.AllDirectories));
    }

    [TestMethod] public void NotesThatWereReplacedAreKeptForAWhile() {
        string Put(int days) => folder.Put($".SightPilot/memory-replaced/{DateTime.Now.AddDays(-days):yyyyMMdd}-120000-1 标题.md", "x");
        string old = Put(40), fresh = Put(20), other = folder.Put(".SightPilot/memory-replaced/别的.md", "x");
        Go(new([Slow(null, null, NoPlan)]), [At(1.0, Nothing)]);
        Assert.AreEqual((false, true, true), (File.Exists(old), File.Exists(fresh), File.Exists(other)));
    }

    [TestMethod] public void ClosingTheAppLeavesItToBeGoneOnWith() {
        Go(new([Hand(("task", "改端口"))], Read().After(5)), [At(0.6, Leave)]);
        Assert.AreEqual("left", new Crew(Path.Join(home, "history", "k1"), null).Get("a1").State);
    }

    [TestMethod] public void WhatWasLeftIsToldOfInANewConversation() {
        void Kept(string conversation, string state, int days = 0) {
            JsonObject[] rows = [
                Obj(("kind", "head"), ("v", 1), ("id", "a1"), ("title", "改端口"), ("task", "改端口"), ("files", new JsonArray()), ("then", null), ("words", new JsonArray()), ("at", 1)),
                Obj(("kind", "state"), ("state", state), ("then", null), ("question", null), ("asked", null), ("result", null), ("changed", new JsonArray()), ("fresh", new JsonArray()),
                    ("skills", new JsonArray()), ("locked", false), ("tokens", 0), ("size", 0), ("at", 1))];
            string f = folder.Put($".SightPilot/history/{conversation}/agents/a1.jsonl", string.Concat(rows.Select(e => PyJson.Write(e, ascii: true) + "\r\n")));   // as write_text() does
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-days));
        }
        Kept("k2", "working");   // the app broke down
        Kept("k3", "left");
        Kept("k4", "done");
        Kept("k5", "left", days: SightPilot.Agent.Host.Jobs.LeftDays + 1);
        Go(new([Slow(null, Obj(("text", "好")), NoPlan)], "改好了"), [At(0.3, Job("resume", "a1", "k3")), At(1.0, Nothing)]);
        var first = Of("jobs").Select(m => m["jobs"]!.AsArray()).First(jobs => jobs.Count > 0);
        Same(["k2 left", "k3 left"], first.Select(j => $"{j!["conversation"]} {j["state"]}"));
        Same(["k3 改好了"], Of("item").Where(m => HostText.String(m["item"]!["kind"]) == "result").Select(m => $"{m["conversation"]} {m["item"]!["text"]}"));
        Same(["a1 left"], Jobs()[^1]);
    }

    [DataRow("""{"task": "t1", "kind": "start"}""")]   // valid, but without its words
    [DataRow("""{"task": "t1", "kind": "start", "t": "x", "text": 5}""")]
    [DataRow("""{"task": "t1", "kind": "start", "t": 1, "text": ["a", 5]}""")]
    [DataRow("""{"task": "t1", "kind": "start", "t": 1, "text": null}""")]
    [DataRow("""{"task": "t1", "kind": "start", "t": 1, "text": "做事", "opening": 7, "messages": [3, null], "items": "x"}""")]
    [DataRow("""{"task": {"a": 1}, "kind": "start", "t": 1, "text": "做事"}""")]
    [DataRow("[1, 2]")]
    [DataRow("7")]
    [TestMethod] public void ADamagedTraceDoesNotKeepAFailedTaskGoing(string line) {
        folder.Put(".SightPilot/history/k1/trace.jsonl", line + "\n");
        Go(new([]), make: _ => throw new IOException("no window"));
        Assert.AreEqual(("done", "failed", 0), (S(host.Status["phase"]), Outcome, Jobs().Count));
        Assert.IsTrue(Items().Exists(i => i.Text?.StartsWith("出错了") == true));
    }
}
