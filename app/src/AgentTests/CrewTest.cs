using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Offline checks of the workers in the background: scripted model, stand-in tools, files in a temporary folder.</summary>
[TestClass]
public class CrewTest {
    static readonly (string, JsonObject) Read = ("read", new() { ["path"] = @"C:\a\config.ini" }),
        Write = ("write", new() { ["path"] = @"C:\a\config.ini", ["content"] = "x" });

    static (string, JsonObject) Ask(string text) => ("tell_main", new() { ["text"] = text, ["wait"] = true });
    static (string, JsonObject) Run(params string[] changes) => ("run", changes.Length == 0 ? new() { ["command"] = "x" }
        : new() { ["command"] = "x", ["changes"] = new JsonArray([.. changes.Select(c => (JsonNode)c)]) });

    static int ids;

    /// <summary>A reply as Model.Chat gives it.</summary>
    static ChatReply Say(string text, params (string Name, JsonObject Args)[] calls) => Said(text, calls);

    static ChatReply Said(string text, (string Name, JsonObject Args)[]? calls = null, string? finish = null, int tokens = 100, string thought = "想过") {
        var message = new JsonObject { ["role"] = "assistant", ["content"] = text, ["reasoning_content"] = thought };
        if (calls is { Length: > 0 })
            message["tool_calls"] = new JsonArray([.. calls.Select(c => new JsonObject {
                ["id"] = $"c{Interlocked.Increment(ref ids)}", ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = PyJson.Write(c.Args) },
            })]);
        return new(message, finish ?? (calls is { Length: > 0 } ? "tool_calls" : "stop"), 1, new() { ["prompt_tokens"] = tokens, ["completion_tokens"] = 10 });
    }

    static ChatReply Fails(string why) => new(null, why, 1);

    static string Str(JsonNode? o) => o!.GetValue<string>();
    static string Role(JsonObject m) => Str(m["role"]);
    static string Content(JsonObject m) => Str(m["content"]);

    /// <summary>Replies one after the other; what is no reply is called for one. Out of replies, it takes long.</summary>
    sealed class FakeModel(params object[] replies) : IModel {
        public List<object> Replies = [.. replies];
        public List<List<JsonObject>> Asked = [];
        public List<string> Purposes = [];
        public JsonArray? Tools;
        public string Url => "";
        public string Name => "假模型";
        public Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) => throw new NotSupportedException();

        public async Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) {
            Asked.Add([.. messages.Select(m => (JsonObject)m.DeepClone())]);
            Purposes.Add(purpose);
            Tools = tools;
            Check(messages);
            await Task.Yield();
            if (Replies.Count == 0) await Task.Delay(60000, cancel);
            object reply = Replies[0];
            Replies.RemoveAt(0);
            return reply switch { ChatReply r => r, Func<ChatReply> f => f(), Func<Task<ChatReply>> f => await f(), _ => throw new InvalidOperationException() };
        }
    }

    /// <summary>What the services refuse: a call without its result right after it, or a result without its call.</summary>
    static void Check(IReadOnlyList<JsonObject> messages) {
        List<string> want = [];
        foreach (var m in messages) {
            if (Role(m) == "tool") {
                Assert.IsTrue(want.Remove(Str(m["tool_call_id"])));
                continue;
            }
            Assert.AreEqual(0, want.Count, "no result");
            want = [.. (m["tool_calls"] as JsonArray ?? []).Select(c => Str(c!["id"]))];
        }
        Assert.AreEqual(0, want.Count, "no result");
        Assert.AreNotEqual("assistant", Role(messages[^1]));
    }

    delegate Task<(bool, string, IReadOnlyList<string>)> Act(JsonObject args, Func<bool, Task<bool>> mayStart, Func<bool> stopped);

    static Act Tool(Func<Func<bool, Task<bool>>, Func<bool>, Task<string>> act) => async (_, may, stopped) => (true, await act(may, stopped), []);
    static Act Gives(string text) => (_, _, _) => Task.FromResult((true, text, (IReadOnlyList<string>)[]));

    sealed class FakeHooks(FakeModel? model) : IHooks, IKit {
        public FakeModel? Brain = model;
        public Dictionary<string, Act> Acts = [];
        public List<string> Done = [];
        public List<(string Id, string Kind, string Text, string? Then)> Told = [];
        public List<List<(string, string, string?)>> States = [];
        public Func<bool> Full = () => false;
        public Func<Worker, IKit>? Kits;
        public string Running = "";
        public int? Most;

        public IModel? Model() => Brain;
        public IKit Toolkit(Worker worker) => Kits?.Invoke(worker) ?? this;
        public void Changed(Crew crew) => States.Add([.. crew.Workers.Select(w => (w.Id, w.State, w.Action))]);
        public void Message(Crew crew, Message m) => Told.Add((m.Worker.Id, m.Kind, m.Text, m.Then));
        public bool Spend(Crew crew, JsonObject? usage) => Full();
        public int? Context() => Most;
        public string About() => "今天是 2026-12-24";
        public void Trail(Worker worker, JsonObject entry) { }

        public JsonArray Schemas { get; } = new([.. new[] { "read", "write", "run" }.Select(n => new JsonObject {
            ["type"] = "function", ["function"] = new JsonObject { ["name"] = n, ["parameters"] = new JsonObject { ["type"] = "object" } },
        })]);
        public async Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject? args, Worker worker, Func<bool, Task<bool>> mayStart, Func<bool> stopped) {
            Done.Add(name);
            return Acts.TryGetValue(name, out var act) ? await act(args!, mayStart, stopped) : (true, "好了", []);
        }
        public string Compacted(IReadOnlyList<string> files) => string.Concat(files.Select(p => $"正文 {p}"));
        public string UnderWay() => Running;
        public Task LetGo() => Task.CompletedTask;
    }

    static CrewPace Fast() => new() { RetryS = [0.01, 0.01], GraceS = 0.3 };

    /// <summary>One conversation for one test.</summary>
    sealed class Desk {
        public required TempFolder Temp;
        public FakeModel Model = new();
        public FakeHooks Hooks = new(null);
        readonly List<Crew> crews = [];

        public string Folder => Temp.At("对话1");

        public Crew Crew(params object[] replies) => Crew(true, 0, replies);

        public Crew Crew(bool keep, int last, params object[] replies) {
            Model = new(replies);
            Hooks = new(Model);
            return Again(keep, last);
        }

        /// <summary>One more for the same files and model.</summary>
        public Crew Again(bool keep = true, int last = 0) {
            var c = new Crew(keep ? Folder : null, Hooks, last) { Pace = Fast() };
            crews.Add(c);
            return c;
        }

        public async Task Close() {
            foreach (var c in crews) await c.Close();
        }
    }

    static void With(Func<Desk, Task> test) {
        using var temp = new TempFolder();
        Loop.Run(async () => {
            var d = new Desk { Temp = temp };
            try {
                await test(d);
            } finally {
                await d.Close();
            }
        });
    }

    static async Task Until(Func<bool> true_, string what = "") {
        for (int i = 0; i < 2000; i++) {
            if (true_()) return;
            await Task.Delay(5);
        }
        Assert.Fail($"never came: {what}");
    }

    static async Task State(Worker w, string state) {
        await Until(() => w.State == state && (w.Job is null || state == "working"), $"{state}, is {w.State}: {w.Result}");
    }

    static async Task Soon(Task t) => await t.WaitAsync(TimeSpan.FromSeconds(5));

    static List<string> Results(Worker w) => [.. w.Messages.Where(m => Role(m) == "tool").Select(Content)];
    static void Same<T>(IEnumerable<T> wanted, IEnumerable<T> got) => CollectionAssert.AreEqual(wanted.ToList(), got.ToList(), string.Join(" | ", got));
    static void Has(string text, params string[] parts) {
        foreach (string p in parts) StringAssert.Contains(text, p);
    }
    static List<string> Written(IEnumerable<JsonObject> messages) => [.. messages.Select(m => PyJson.Write(m))];

    // ---------- the usual course ----------

    [TestMethod] public void FromTaskToResult() => With(async d => {
        var c = d.Crew(Say("", Read), Say("", Write), Say("改好了"));
        var w = c.Dispatch("把端口改成 8080", [@"C:\a\config.ini"], "重启软件", ["端口改一下"], "改端口");
        Assert.AreEqual(("a1", "working", "改端口"), (w.Id, w.State, w.Title));
        await w.Settled();
        Assert.AreEqual(("done", "改好了", 330L), (w.State, w.Result, w.Tokens));
        Same([@"C:\a\config.ini"], w.Changed);
        var first = d.Model.Asked[0];
        Has(Content(first[0]), "今天是 2026-12-24");
        Has(Content(first[1]), "a1", "把端口改成 8080", @"C:\a\config.ini", "「端口改一下」", "重启软件");
        Assert.AreEqual("tell_main", Str(d.Model.Tools![^1]!["function"]!["name"]));
        Assert.IsNotNull(c.Since);
        var m = c.Take().Single();
        Assert.AreEqual(("result", "改好了", "重启软件", null, 0), (m.Kind, m.Text, m.Then, c.Since, c.Waiting.Count));
        Has(m.ToString(), "a1", "改端口", "做完", "不是用户的话", "config.ini", "重启软件");
        Has(w.Told(), "改好了");
        Assert.IsTrue(d.Hooks.States.Exists(s => s.SequenceEqual([("a1", "working", "正在写 config.ini")])));
        Same([("a1", "done", null)], d.Hooks.States[^1]);
    });

    [TestMethod] public void TitleFromTheTask() => With(d => {
        var w = d.Crew().Dispatch("把这个文件夹里所有的配置文件都看一遍，再挑出端口", [], null, []);
        Assert.AreEqual("把这个文件夹里所有的配置文件都看一遍，再…", w.Title);
        return Task.CompletedTask;
    });

    [TestMethod] public void OneWorksTheOthersWait() => With(async d => {
        var go = new Signal();
        var c = d.Crew(async Task<ChatReply> () => {
            await go.Wait();
            return Say("一");
        }, Say("二"), Say("三"));
        Worker a = c.Dispatch("甲", [], null, []), b = c.Dispatch("乙", [], null, []), e = c.Dispatch("丙", [], null, []);
        await Task.Delay(20);
        Same(["working", "queued", "queued"], [a.State, b.State, e.State]);
        c.Stop("a3");
        Assert.AreEqual(("stopped", 1), (e.State, d.Model.Asked.Count));
        go.Set();
        await b.Settled();
        Assert.AreEqual(("一", "二", 2), (a.Result, b.Result, d.Model.Asked.Count));
    });

    [TestMethod] public void AQuestionLetsTheNextOneWork() => With(async d => {
        var c = d.Crew(Say("", Ask("哪个")), Say("乙好了"), Say("甲好了"));
        Worker a = c.Dispatch("甲", [], null, []), b = c.Dispatch("乙", [], null, []);
        await State(b, "done");
        Assert.AreEqual("asking", a.State);
        c.Tell("a1", "第一个");
        await State(a, "done");
    });

    // ---------- what comes in between ----------

    [TestMethod] public void ToldWhileItWasAboutToWrite() => With(async d => {
        Crew c = null!;
        c = d.Crew(() => {
            c.Tell("a1", "端口改成 8081", ["是 8081"]);
            return Say("", Read, Write);
        }, Say("", Write), Say("好了"));
        var w = c.Dispatch("改端口", [], null, []);
        await State(w, "done");
        Same(["read", "write"], d.Hooks.Done);
        Same(["好了", Worker.NewMessage], Results(w).Take(2));
        var after = d.Model.Asked[1];
        Same(["tool", "tool", "user"], after.TakeLast(3).Select(Role));
        Has(Content(after[^1]), "「是 8081」", "主 Agent 说：\n端口改成 8081");
        Same(["是 8081"], w.Words);
    });

    [TestMethod] public void ToldWhileItWroteItsResult() => With(async d => {
        Crew c = null!;
        c = d.Crew(() => {
            c.Tell("a1", "还有一处");
            return Say("好了");
        }, Say("两处都好了"));
        await State(c.Dispatch("改端口", [], null, []), "done");
        Same(["两处都好了"], d.Hooks.Told.Select(x => x.Text));
    });

    [TestMethod] public void ToldWhileACommandWaitsForItsReview() => With(async d => {
        var c = d.Crew(Say("", Run()), Say("好"));
        d.Hooks.Acts["run"] = Tool(async (may, _) => {
            c.Tell("a1", "先别");
            return await may(true) ? "开始了" : "没开始";
        });
        var w = c.Dispatch("跑", [], null, []);
        await State(w, "done");
        Same(["没开始"], Results(w));
    });

    [TestMethod] public void ToldWhileACommandRuns() => With(async d => {
        var seen = new List<(string, bool)>();
        var c = d.Crew(Say("", Run()), Say("", ("wait_run", new() { ["run"] = "r1" })), Say("好"));
        foreach (string name in (string[])["run", "wait_run"])
            d.Hooks.Acts[name] = Tool((_, stopped) => {
                c.Tell("a1", "补充");
                seen.Add((name, stopped()));
                return Task.FromResult("完");
            });
        await State(c.Dispatch("跑", [], null, []), "done");
        Same([("run", false), ("wait_run", true)], seen);   // it is not ended, but waiting for it is
    });

    [TestMethod] public void HeldWhileTheUserSpeaks() => With(async d => {
        var c = d.Crew(Say("", Read), Say("", Write), Say("好了"));
        c.Hold(true);
        var w = c.Dispatch("改", [], null, []);
        await Until(() => d.Model.Asked.Count == 2);
        await Task.Delay(30);
        Same(["read"], d.Hooks.Done);
        c.Hold(false);
        await State(w, "done");
        Same(["read", "write"], d.Hooks.Done);
    });

    [TestMethod] public void HeldThenToldOrStopped() => With(async d => {
        Crew c = null!;
        c = d.Crew(Say("", Write), () => {
            c.Hold(true);
            return Say("", Write);
        });
        c.Hold(true);
        var w = c.Dispatch("改", [], null, []);
        await Until(() => d.Model.Asked.Count > 0);
        await Task.Delay(20);
        c.Tell("a1", "换个文件");
        c.Hold(false);
        await Until(() => c.Held && Role(w.Messages[^1]) == "assistant");
        c.Stop("a1");
        await w.Ended();
        Assert.AreEqual(0, d.Hooks.Done.Count);
        Same([Worker.NewMessage, Worker.StoppedText], Results(w));
    });

    // ---------- questions ----------

    [TestMethod] public void QuestionAndAnswer() => With(async d => {
        var c = d.Crew(Say("", Read, Ask("哪个配置？"), Read), Say("好了"));
        var w = c.Dispatch("改", [], "重启", []);
        await w.Settled();
        Assert.AreEqual(("asking", "哪个配置？", null), (w.State, w.Question, w.Action));
        Has(c.Roster(), "哪个配置？");
        var m = c.Take().Single();
        Assert.AreEqual(("question", "哪个配置？", null), (m.Kind, m.Text, m.Then));
        await Soon(w.Settled());   // taken, and it still waits: nothing would come of waiting
        Has(w.Told(), "哪个配置？");
        c.Tell("a1", "用第二个");
        await State(w, "done");
        var last = d.Model.Asked[1][^1];
        Assert.AreEqual(("tool", "主 Agent 说：\n用第二个"), (Role(last), Content(last)));
        Assert.AreEqual(Str(w.Messages[2]["tool_calls"]![1]!["id"]), Str(last["tool_call_id"]));
        Assert.IsNull(w.Question);
        Assert.AreEqual(1, d.Hooks.Done.Count);
    });

    [TestMethod] public void TheUserAnswersDirectly() => With(async d => {
        var c = d.Crew(Say("", Ask("哪个？")), Say("好了"));
        var w = c.Dispatch("改", [], null, []);
        await w.Settled();
        c.Tell("a1", "旧的", ["旧的"], "user");
        Assert.AreEqual(0, c.Waiting.Count);   // the main agent need not answer it any more
        await State(w, "done");
        Assert.AreEqual("用户直接回复你：\n「旧的」", Content(d.Model.Asked[1][^1]));
        Same(["旧的"], w.Words);
    });

    [TestMethod] public void ToldBeforeTheQuestionWasSeen() => With(async d => {
        var c = d.Crew(Say("", Ask("哪个？")), Say("好了"));
        var w = c.Dispatch("改", [], null, []);
        await w.Settled();
        c.Tell("a1", "端口 8081");
        await State(w, "done");
        Has(Content(d.Model.Asked[1][^1]), "还没看到你的提问");
    });

    [TestMethod] public void NoQuestionPastWhatJustCame() => With(async d => {
        Crew c = null!;
        c = d.Crew(() => {
            c.Tell("a1", "用第二个");
            return Say("", Ask("哪个？"));
        }, Say("好了"));
        var w = c.Dispatch("改", [], null, []);
        await State(w, "done");
        Same(["result"], d.Hooks.Told.Select(x => x.Kind));
        Has(Results(w)[0], "没有发出");
    });

    [TestMethod] public void ANoteDoesNotStopIt() => With(async d => {
        var c = d.Crew(Say("", ("tell_main", new() { ["text"] = "单号是 7", ["wait"] = false }), ("tell_main", new() { ["text"] = "", ["wait"] = true })), Say("好了"));
        var w = c.Dispatch("查", [], null, []);
        await State(w, "done");
        Same([("note", "单号是 7"), ("result", "好了")], d.Hooks.Told.Select(x => (x.Kind, x.Text)));
        Has(Results(w)[1], "没有发出");
    });

    // ---------- waiting for it ----------

    [TestMethod] public void Settled() => With(async d => {
        Func<Task<ChatReply>> slow = async () => {
            await Task.Delay(100);
            return Say("好了");
        };
        var c = d.Crew(slow, slow);
        var w = c.Dispatch("改", [], null, []);
        var waits = w.Settled();
        await Task.Delay(10);
        Assert.IsFalse(waits.IsCompleted);
        await Soon(waits);
        for (int i = 0; i < 2; i++) {   // with its message there, and with it taken
            await Soon(w.Settled());
            c.Take();
        }
        c.Tell("a1", "再改");
        waits = w.Settled();
        await Task.Delay(10);
        Assert.IsFalse(waits.IsCompleted);
        c.Stop("a1");
        await Soon(waits);
    });

    // ---------- stopping and waking ----------

    [TestMethod] public void StoppedByTheUser() => With(async d => {
        var c = d.Crew(Say("", Ask("哪个？")), Say("好了"));
        Worker a = c.Dispatch("甲", [], "重启", []), b = c.Dispatch("乙", [], null, []);
        await a.Settled();
        await State(b, "done");
        d.Model.Replies = [Say("接着做好了")];
        c.Waiting[^1].Then = "看看";
        Same([a], c.Stop(by: "user"));
        Assert.AreEqual(("halted", "done"), (a.State, b.State));
        Same([null, null], c.Waiting.Select(m => m.Then));
        Has(Assert.ThrowsException<ToolError>(() => c.Tell("a1", "接着做")).Message, "用户");
        Has(c.Roster(), "用户再开口");
        c.Spoke();
        c.Tell("a1", "接着做");
        await State(a, "done");
        Assert.AreEqual("重启", a.Then);
    });

    [TestMethod] public void TheUserGoesOnWithAButton() => With(async d => {
        var c = d.Crew(Say("", Ask("哪个？")), Say("好了"));
        var w = c.Dispatch("改", [], null, []);
        await w.Settled();
        c.Stop("a1", "user");
        c.Resume("a1");
        Assert.AreEqual("哪个？", w.Question);   // still open
        await State(w, "done");
        Has(Content(d.Model.Asked[1][^1]), "还没有得到回答");
        Assert.AreEqual("tool", Role(d.Model.Asked[1][^1]));
    });

    [TestMethod] public void StoppedWhileTheModelAnswers() => With(async d => {
        var c = d.Crew();
        var w = c.Dispatch("改", [], "重启", []);
        await Until(() => d.Model.Asked.Count > 0);
        c.Stop("a1");
        Assert.AreEqual("stopped", w.State);
        await Soon(w.Ended());
        var m = c.Take().Single();
        Assert.AreEqual(("result", null, "stopped"), (m.Kind, m.Then, m.State));
        Has(m.ToString(), "被叫停");
        d.Model.Replies = [Say("好了")];
        c.Tell("a1", "接着");
        await State(w, "done");
    });

    [TestMethod] public void StoppedInTheMiddleOfACommand() => With(async d => {
        var c = d.Crew(Say("", Run(), Write), Say("乙好了"), Say("好了"));
        d.Hooks.Acts["run"] = Tool(async (_, stopped) => {
            while (!stopped()) await Task.Delay(5);
            await Task.Delay(30);   // it takes a moment to end
            return "没跑完，用户停止任务时结束了它";
        });
        var a = c.Dispatch("甲", [], null, []);
        await Until(() => d.Hooks.Done.Count > 0);
        var b = c.Dispatch("乙", [], null, []);
        c.Stop("a1");
        c.Tell("a1", "从头来");   // at once: waits for its own tool, and for its turn
        Assert.AreEqual(("queued", "queued", 1), (a.State, b.State, d.Model.Asked.Count));
        await State(b, "done");
        await State(a, "done");
        Same(["没跑完，用户停止任务时结束了它", Worker.StoppedText], Results(a));
        Same(["result", "result"], d.Hooks.Told.Select(x => x.Kind));   // that it stopped is no news any more
    });

    [TestMethod] public void AToolThatDoesNotEnd() => With(async d => {
        var c = d.Crew(Say("", Run()));
        d.Hooks.Acts["run"] = Tool(async (_, _) => {
            await Task.Delay(60000);
            return "";
        });
        var w = c.Dispatch("甲", [], null, []);
        await Until(() => d.Hooks.Done.Count > 0);
        c.Stop("a1");
        await Soon(w.Ended());
        Same([Worker.Unknown], Results(w));
    });

    /// <summary>It is not cancelled as in Python, so it must not take the worker's next piece of work for its own.</summary>
    [TestMethod] public void AToolGivenUpStaysStopped() => With(async d => {
        var go = new Signal();
        (bool May, bool Stopped)? seen = null;
        var c = d.Crew(Say("", Run()), Say("好了"));
        d.Hooks.Acts["run"] = Tool(async (may, stopped) => {
            await go.Wait();
            seen = (await may(false), stopped());
            return "";
        });
        var w = c.Dispatch("甲", [], null, []);
        await Until(() => d.Hooks.Done.Count > 0);
        c.Stop("a1");
        await Soon(w.Ended());
        c.Tell("a1", "接着");
        go.Set();
        await State(w, "done");
        Assert.AreEqual((false, true), seen);
    });

    [TestMethod] public void WokenWithAllItKnew() => With(async d => {
        var c = d.Crew(Say("", Read), Said("好了", thought: "最后想的"), Say("又好了"));
        var w = c.Dispatch("改", [], "重启", ["改一下"]);
        await State(w, "done");
        var before = Written(w.Messages);
        Assert.AreEqual("最后想的", Str(w.Messages[^1]["reasoning_content"]));
        c.Take();
        c.Tell("a1", "再改一处", ["再改一处吧"], then: "看效果");
        await State(w, "done");
        Same(before, Written(d.Model.Asked[2].SkipLast(1)));
        Assert.AreEqual(("看效果", "看效果"), (w.Then, c.Take()[0].Then));
        c.DropThen("a1");
        Assert.IsNull(w.Then);
    });

    [TestMethod] public void WhatFollowsIsToldOnce() => With(async d => {
        var c = d.Crew(Say("汇总好了"), Say("支出也列了"), Say("又改了"));
        var w = c.Dispatch("汇总", [], "把合计写进 F1", []);
        await State(w, "done");
        Has(c.Roster(), "把合计写进 F1");   // not told yet
        Assert.AreEqual("把合计写进 F1", c.Take()[0].Then);
        Assert.IsFalse(c.Roster().Contains("把合计写进 F1"));
        Assert.IsNull(d.Again().Get("a1").Then);
        c.Tell("a1", "把支出也按月列出来");
        await State(w, "done");
        c.Tell("a1", "再改一处", then: "看效果");   // while the result before is still to be told
        await State(w, "done");
        Same([null, "看效果"], c.Take().Select(m => m.Then));
    });

    [TestMethod] public void WhatFollowsStaysWhileItIsNotDone() => With(async d => {
        var c = d.Crew(Fails("http-400"), Say("好了"), Say("改完了"));
        var w = c.Dispatch("汇总", [], "写 F1", []);
        await State(w, "failed");
        c.Take();
        Assert.AreEqual("写 F1", w.Then);
        c.Tell("a1", "再试一次");
        await State(w, "done");
        c.Tell("a1", "少了一行");   // at work again when the first result is told: that is not the last one
        Assert.AreEqual(("working", "写 F1", "写 F1"), (w.State, c.Take()[0].Then, w.Then));
        await State(w, "done");
    });

    [TestMethod] public void TheMainAgentCanDropWhatFollows() => With(async d => {
        var c = d.Crew(Say("好了"));
        var main = new Background(c);
        await main.Agent(new JsonObject { ["task"] = "汇总", ["then"] = "写 F1" }, [], []);
        var w = c.Get("a1");
        await main.Agent(new JsonObject { ["to"] = "a1", ["tell"] = "金额不带单位" }, [], []);
        Assert.AreEqual("写 F1", w.Then);
        await main.Agent(new JsonObject { ["to"] = "a1", ["tell"] = "F1 用户自己填", ["then"] = "" }, [], []);
        Assert.IsNull(w.Then);
        await State(w, "done");
    });

    [TestMethod] public void TenRoundsWithoutTheUser() => With(d => {
        var c = d.Crew();
        c.Dispatch("改", [], null, []);
        for (int i = 0; i < Crew.Rounds; i++) c.Tell("a1", "补充");
        Has(Assert.ThrowsException<ToolError>(() => c.Tell("a1", "补充")).Message, "问要不要接着做");
        c.Spoke();
        c.Tell("a1", "补充");
        StringAssert.Matches(Assert.ThrowsException<ToolError>(() => c.Tell("a9", "补充")).Message, new Regex("a9.*a1"));
        return Task.CompletedTask;
    });

    [TestMethod] public void TheLimitIsForTheUserToLift() => With(async d => {
        var c = d.Crew(Say("", Write), Say("好了"));
        d.Hooks.Full = () => true;
        var w = c.Dispatch("改", [], null, []);
        await State(w, "asking");
        Assert.AreEqual((Worker.LimitText, 0), (w.Question, d.Hooks.Done.Count));
        d.Hooks.Full = () => false;
        Assert.ThrowsException<ToolError>(() => c.Tell("a1", "接着做"));
        c.Tell("a1", "继续", by: "user");
        await State(w, "done");
    });

    // ---------- trouble ----------

    [TestMethod] public void FailedRequests() => With(async d => {
        var c = d.Crew(Fails("http-503"), Fails("network:ReadTimeout"), Say("", Read), Fails("http-503"), Fails("http-503"), Fails("http-503"));
        var w = c.Dispatch("改", [], "重启", []);
        await State(w, "failed");
        Assert.AreEqual((6, 4), (d.Model.Asked.Count, w.Messages.Count));
        Has(w.Result!, "http-503");
        Assert.AreEqual("重启", d.Hooks.Told[^1].Then);
        d.Model.Replies = [Say("好了")];
        c.Tell("a1", "再试试");
        await State(w, "done");
        Same(Written(d.Model.Asked[5]), Written(d.Model.Asked[6].SkipLast(1)));
    });

    [TestMethod] public void RefusedAtOnce() => With(async d => {
        var c = d.Crew(Fails("http-402"));
        var w = c.Dispatch("改", [], null, []);
        await State(w, "failed");
        Has(w.Result!, "余额不足");
        d.Hooks.Brain = null;
        c.Tell("a1", "再试");
        await State(w, "failed");
        Has(w.Result!, "密钥");
    });

    [TestMethod] public void AnEmptyAccountIsNotTriedAgain() => With(async d => {
        var c = d.Crew(new ChatReply(null, "http-quota", 1, Said: "Recharge"));
        var w = c.Dispatch("改", [], null, []);
        await State(w, "failed");
        Has(w.Result!, "余额或额度用完了");
        Has(w.Result!, "服务商的说明：Recharge");
        Assert.AreEqual(1, d.Model.Asked.Count);
    });

    [TestMethod] public void AnAccountWithTooFewRequestsIsNotTriedAgain() => With(async d => {
        var c = d.Crew(new ChatReply(null, "http-few", 1, Said: "limit: 3"));
        var w = c.Dispatch("改", [], null, []);
        await State(w, "failed");
        Has(w.Result!, "能发的请求太少", "服务商的说明：limit: 3");
        Assert.AreEqual(1, d.Model.Asked.Count);
    });

    [TestMethod] public void OddReplies() => With(async d => {
        var cut = Said("", [Write], "length");
        var call = cut.Message!["tool_calls"]![0]!;
        cut = cut with { Broken = [Str(call["id"])] };
        call["function"]!["arguments"] = "{}";
        var c = d.Crew(cut, Said("", finish: "length"), Said("写到一半", finish: "length"), Say("好了"), Say(""), Say(""), Say(""));
        var w = c.Dispatch("改", [], null, []);
        await State(w, "done");
        Assert.AreEqual(0, d.Hooks.Done.Count);
        Has(Results(w)[0], "分几次写");
        c.Tell("a1", "再来");
        await State(w, "failed");
    });

    [TestMethod] public void AToolThatBreaksAndTheSameCallAgain() => With(async d => {
        var c = d.Crew([.. Enumerable.Range(0, 5).Select(_ => Say("", Read)), Say("不行")]);
        d.Hooks.Acts["read"] = Tool((_, _) => throw new InvalidOperationException("x"));
        var w = c.Dispatch("看", [], null, []);
        await State(w, "done");
        Same([false, false, true, false, true], Results(w).Select(r => r.Contains("连续")));
        Has(Results(w)[0], "RuntimeError");
    });

    [TestMethod] public void ABugDoesNotBlockTheOthers() => With(async d => {
        var c = d.Crew(Say("好了"));
        d.Hooks.Kits = w => w.Id == "a1" ? throw new DivideByZeroException() : d.Hooks;
        Worker a = c.Dispatch("甲", [], null, []), b = c.Dispatch("乙", [], null, []);
        await State(b, "done");
        Assert.AreEqual("failed", a.State);
    });

    // ---------- long ----------

    [TestMethod] public void SummedUp() => With(async d => {
        var c = d.Crew(Say("", ("read", new() { ["path"] = @"C:\s\docx\SKILL.md" }), Write), Say("", Ask("哪个端口？")), Said("", [Read], tokens: 200_000), Say("总结在这里"), Say("好了"));
        d.Hooks.Acts["read"] = Gives(string.Concat(Enumerable.Repeat("很长的内容", 200)));
        var w = c.Dispatch("改端口", [@"C:\a\config.ini"], "重启", ["端口改一下"]);
        await w.Settled();
        c.Stop("a1", "user");
        c.Pace.KeepRounds = 1;
        c.Spoke();
        w.Post(new("主 Agent 说：\n别动注释", "", [], true));
        w.Heard = w.Mail.Count;
        c.Resume("a1");
        await State(w, "done");
        var asked = d.Model.Asked;
        Same(["work", "work", "work", "compact", "work"], d.Model.Purposes);
        Assert.IsTrue(Content(asked[3][^1]).StartsWith("【总结】", StringComparison.Ordinal));
        Same(Written(asked[2]), Written(asked[3].SkipLast(1).Take(asked[2].Count)));   // found in the cache
        string head = Content(asked[4][1]);
        Has(head, "a1", "改端口", "config.ini", "「端口改一下」", "别动注释", "哪个端口？", @"正文 C:\s\docx\SKILL.md", "总结在这里", "重启");
        Assert.IsFalse(head.Contains("用户让你接着做"));
        Same(["assistant", "tool"], asked[4].Skip(2).Select(Role));
        Assert.IsNull(w.Question);
        var again = d.Again().Get("a1");
        Same(Written(w.Messages), Written(again.Messages));
        Same(w.Skills, again.Skills);
        Assert.AreEqual(w.Size, again.Size);
    });

    [TestMethod] public void ASummaryKeepsTheCommandsStillRunning() => With(async d => {
        var c = d.Crew(Said("", [Read], tokens: 200_000), Say("总结"), Say("好了"));
        d.Hooks.Running = "后台命令 r1（转换）：还在跑";
        await State(c.Dispatch("改", [], null, []), "done");
        Has(Content(d.Model.Asked[2][1]), "后台命令 r1（转换）");
    });

    [TestMethod] public void ASummaryThatFails() => With(async d => {
        var c = d.Crew(Said("", [Read], tokens: 200_000), Fails("http-503"), Said("", [Read], tokens: 201_000), Say("好了"));
        var w = c.Dispatch("改", [], null, []);
        await State(w, "done");
        Same(["work", "compact", "work", "work"], d.Model.Purposes);
        Assert.AreEqual(7, w.Messages.Count);
    });

    [TestMethod] public void LongResultsAndFiles() => With(async d => {
        var c = d.Crew(Say(new string('长', 2000)), Say("短"));
        var w = c.Dispatch("看", [], null, []);
        await State(w, "done");
        var m = c.Take().Single();
        Assert.IsTrue(PyText.Len(m.Text) <= 1500 + d.Folder.Length);
        string path = Regex.Match(m.Text, "全文在 (.+?)，").Groups[1].Value;
        Assert.AreEqual(w.Result, File.ReadAllText(path));
        Has(w.Told(), path);
        Assert.AreEqual(1, Directory.GetFiles(Path.GetDirectoryName(path)!).Length);
    });

    [TestMethod] public void FilesThatACommandChanges() => With(async d => {
        string one = d.Temp.Put("对话1/一.txt", "旧"), two = d.Temp.Put("对话1/二.txt", "旧");
        var c = d.Crew(Say("", Run(one, two)), Say("好了"));
        d.Hooks.Acts["run"] = Tool((_, _) => {
            File.WriteAllText(one, "新的内容");
            return Task.FromResult("好了");
        });
        var w = c.Dispatch("改", [], null, []);
        await State(w, "done");
        Same([one], w.Changed);
        Same([one], c.Take()[0].Files);
    });

    [TestMethod] public void Pictures() => With(async d => {
        var image = new byte[54 + 9000 * 30];   // a red one, 3000 by 30
        "BM"u8.CopyTo(image);
        foreach (var (at, value) in ((int, int)[])[(2, image.Length), (10, 54), (14, 40), (18, 3000), (22, 30), (26, 1 | 24 << 16)]) BitConverter.TryWriteBytes(image.AsSpan(at), value);
        for (int i = 54; i < image.Length; i += 3) image[i + 2] = 255;
        string big = d.Temp.Put("对话1/大.bmp", image), bad = d.Temp.Put("对话1/坏.png", "x");
        var c = d.Crew(Say("", Read, Ask("看到了吗？")), Say("好了"), Say("又好了"));
        d.Hooks.Acts["read"] = (_, _, _) => Task.FromResult((true, "图片", (IReadOnlyList<string>)[big, bad]));
        var w = c.Dispatch("看", [], null, []);
        await State(w, "done");
        var sent = d.Model.Asked[1][^1];
        Assert.AreEqual(("user", 2), (Role(sent), sent["content"]!.AsArray().Count));
        string url = Str(sent["content"]![1]!["image_url"]!["url"]);
        Assert.IsTrue(url.StartsWith("data:image/png;base64,", StringComparison.Ordinal));
        byte[] png = Convert.FromBase64String(url["data:image/png;base64,".Length..]);
        var shown = PictureFile.Read(png, PictureFile.Look(png));
        Assert.AreEqual((2000, 20, 3), (shown.Width, shown.Height, shown.Channels));
        Same([255, 0, 0], shown.Data.Take(3).Select(b => (int)b));
        Has(Results(w)[0], "图片打不开");
        Has(Results(w)[1], "没有发出");   // it could not go before the picture
        Assert.IsFalse(File.ReadAllText(d.Temp.At("对话1/agents/a1.jsonl")).Contains("base64"));
        await c.Close();
        var again = d.Again();
        again.Tell("a1", "再看");
        await State(again.Get("a1"), "done");
        Same(Written(d.Model.Asked[1]), Written(d.Model.Asked[2].Take(d.Model.Asked[1].Count)));
    });

    // ---------- on disk ----------

    [TestMethod] public void BackFromDisk() => With(async d => {
        var c = d.Crew(Say("", Read, Write), Say("好了"), Say("", Ask("哪个？")), Say("又好了"));
        var w = c.Dispatch("改", [@"C:\a"], "重启", ["改一下"], "改端口");
        await State(w, "done");
        await c.Close();
        var again = d.Again();
        var v = again.Get("a1");
        Assert.AreEqual((w.State, w.Then, w.Question, w.Asked, w.Result, w.Locked), (v.State, v.Then, v.Question, v.Asked, v.Result, v.Locked));
        Assert.AreEqual((w.Tokens, w.Size, w.At, w.Title, w.Task), (v.Tokens, v.Size, v.At, v.Title, v.Task));
        foreach (var (a, b) in ((IReadOnlyList<string>, IReadOnlyList<string>)[])[(w.Changed, v.Changed), (w.Fresh, v.Fresh), (w.Skills, v.Skills), (w.Files, v.Files), (w.Words, v.Words), (Written(w.Messages), Written(v.Messages))])
            Same(a, b);
        Assert.AreEqual(("done", "a2"), (v.State, again.Dispatch("新的", [], null, []).Id));
        again.Stop("a2");
        await again.Get("a2").Ended();
        again.Tell("a1", "接着");
        await Until(() => v.State == "asking" && v.Job is null);
        Same(Written(w.Messages), Written(d.Model.Asked[^1].SkipLast(1)));
    });

    [TestMethod] public void ClosedWhileItWorked() => With(async d => {
        var c = d.Crew(Say("", Read));
        var w = c.Dispatch("改", [], null, []);
        await Until(() => d.Model.Asked.Count == 2);
        var b = c.Dispatch("乙", [], null, []);
        await Soon(c.Close());
        Assert.AreEqual(("left", "left", 0), (w.State, b.State, d.Hooks.Told.Count));
        int size = d.Model.Asked.Count;
        d.Model.Replies = [Say("好了"), Say("乙好了")];
        var again = d.Again();
        await Task.Delay(30);
        Same(["left", "left"], again.Workers.Select(x => x.State));
        Assert.AreEqual((size, 0), (d.Model.Asked.Count, again.Live().Count));
        Has(again.Roster(), "上次没做完");
        again.Resume("a1");
        again.Resume("a2");   // it had not begun
        await State(again.Get("a2"), "done");
        Has(Content(d.Model.Asked[size][^1]), "用户让你接着做");
        Has(Content(d.Model.Asked[size + 1][1]), "乙");
    });

    /// <summary>As after a crash: no goodbye, the last line cut, a call without its result.</summary>
    [TestMethod] public void BrokenOffInTheMiddle() => With(async d => {
        var c = d.Crew(Say("", Read, Write));
        var w = c.Dispatch("改", [], null, []);
        await Until(() => d.Model.Asked.Count == 2);
        string file = d.Temp.At("对话1/agents/a1.jsonl");
        var lines = Encoding.UTF8.GetString(FileText.Bytes(file)).Split('\n').SkipLast(1).Select(x => Encoding.UTF8.GetBytes(x + "\n")).ToList();
        await c.Close();
        int last = lines.FindIndex(x => PyJson.Parse(Encoding.UTF8.GetString(x))!["message"]?["role"]?.GetValue<string>() == "tool");
        File.WriteAllBytes(file, [.. lines.Take(last + 1).SelectMany(x => x), .. lines[last + 1][..^9]]);   // the result of the write is torn
        d.Model.Replies = [Say("好了")];
        var again = d.Again();
        var v = again.Get("a1");
        Assert.AreEqual(("left", 1), (v.State, Results(v).Count));
        again.Tell("a1", "接着");
        await State(v, "done");
        Same(["好了", Worker.Unknown], Results(v));
        Same(Written(v.Messages), Written(d.Again().Get("a1").Messages));
        Same(Written(w.Messages.Take(4)), Written(v.Messages.Take(4)));
    });

    [TestMethod] public void AQuestionAndAMessageOutliveTheSoftware() => With(async d => {
        var c = d.Crew(Say("", Ask("哪个？")));
        var w = c.Dispatch("改", [], null, []);
        await w.Settled();
        await c.Close();
        var v = d.Again().Get("a1");
        Assert.AreEqual(("left", "哪个？"), (v.State, v.Question));
        v.Hear("第二个", [], "main", null, false);   // told, and then it crashed
        var third = d.Again();
        d.Model.Replies = [Say("好了")];
        third.Resume("a1");
        await State(third.Get("a1"), "done");
        Same(["tool", "user"], d.Model.Asked[^1].TakeLast(2).Select(Role));
        Has(Content(d.Model.Asked[^1][^2]), "第二个");
    });

    [TestMethod] public void DeletedWithTheConversation() => With(async d => {
        var c = d.Crew(Say("", Write));
        c.Dispatch("改", [], null, []);
        await Until(() => d.Hooks.Done.Count > 0);
        await c.Close();
        Directory.Delete(d.Folder, true);
        await Task.Delay(20);
        Assert.IsFalse(Directory.Exists(d.Folder));
    });

    [TestMethod] public void WhatCannotBeRead() => With(d => {
        d.Temp.Put("对话1/agents/a4.jsonl", "{\"kind\":\"head\"");
        d.Temp.Put("对话1/agents/a3.jsonl", "{\"kind\":\"message\"}\n");
        var c = d.Crew();
        Assert.AreEqual((0, "a5"), (c.Workers.Count, c.Dispatch("改", [], null, []).Id));
        Assert.AreEqual("a8", d.Crew(false, 7).Dispatch("改", [], null, []).Id);
        return Task.CompletedTask;
    });

    [TestMethod] public void NothingKept() => With(async d => {
        var c = d.Crew(false, 0, Say("", Read), Say(new string('长', 2000)));
        await State(c.Dispatch("改", [], null, []), "done");
        Has(c.Take()[0].Text, "省略");
        Assert.IsFalse(Directory.Exists(d.Folder));
    });

    [TestMethod] public void Roster() => With(async d => {
        var c = d.Crew([.. Enumerable.Range(0, 14).Select(_ => Say("好了")), Say("", Ask("哪个？"))]);
        Assert.AreEqual("", c.Roster());
        Worker w = null!;
        for (int i = 0; i < 12; i++) w = c.Dispatch($"第 {i} 件", [], null, []);
        await State(w, "done");
        string text = c.Roster();
        Assert.AreEqual((12, false, true), (PyText.Lines(text).Count, text.Contains("a1 "), text.Contains("a12 ")));
        Has(text, "还有 2 个");
    });

    [TestMethod] public void AModelThatTakesLessIsSummedUpForEarlier() {
        foreach (var (most, room) in ((int?, double)[])[(null, 130_000), (64_000, 38_400), (1_000_000, 130_000)])
            Assert.AreEqual(room, new Worker(new Crew(null, new FakeHooks(null) { Most = most }), "a1", "做", [], "", [], "做").Long);
    }
}
