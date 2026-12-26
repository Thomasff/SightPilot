using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>HostTest of test_host.py: a task from its start to its end, and the conversation it is in.</summary>
[TestClass] public class HostTest : HostPlay {
    [TestMethod] public void ATaskFromStartToEnd() {
        var b = Click("B");
        (b["step"], b["say"]) = (2, "快好了");
        var h = Play(new(Slow(Click("A")), PyJson.Write(b), DONE), [At(0, SAY)]);
        Same(["working", "done"], Phases());
        Same([("user", "做事"), ("step", "点击“A”"), ("step", "点击“B”")], Items());
        var s = h.Status;
        Assert.AreEqual(("ok", false), (S(s["outcome"]), s.ContainsKey("action")));
        SameJson(Obj(("index", 2), ("total", 2), ("title", "第二步")), s["step"]);
        SameJson(Obj(("input", 300), ("output", 60), ("cached", 180), ("cachedOf", 300)), s["tokens"]);
        SameJson(100, s["tps"]);
        Assert.IsTrue(sent.Exists(m => HostText.Same(m, Msg("toast", ("title", "做完了"), ("text", "做事")))));
        Assert.AreEqual(3, Of("usage.record").Count);
        Assert.IsTrue(States().Exists(x => HostText.Same(x["target"], Obj(("title", "预算.xlsx - Excel"), ("app", "excel")))));
    }

    [TestMethod] public void APermissionPromptIsWaitedForAndTold() {
        // It comes up while the model is asked what to do after the click.
        var h = Play(new(Slow(Click("A")), (PyJson.Write(Click("B")), 1.5), Slow(Click("C")), DONE),
            [At(0, SAY), At(1.5, () => host.Session!.Cover(true)), At(3.5, () => host.Session!.Cover(false))]);
        Same(["A", "C"], desk.Ex[0].Clicks);
        Assert.IsTrue(desk.Log.Contains("chime"));
        Assert.IsTrue(Items().Contains(("notice", "刚才 Windows 的权限确认，可能来自这一步：点击“A”")));
        Assert.IsTrue(Actions().Contains("等你处理 Windows 的权限确认"));
        Assert.IsTrue(States().TrueForAll(x => (bool?)x["guiding"] == true == (S(x["action"]) == "等你处理 Windows 的权限确认")), "the bar tells by it that the user is waited for");
        Has("可能是这一步引起的", Str(model.Asked[2]));
        Assert.AreEqual("ok", S(h.Status["outcome"]));
    }

    sealed class Recognizing(IUi ui, ManualResetEventSlim closed) : Ex(ui) {
        public override void CloseReader() => closed.Set();
    }

    [TestMethod] public void TextRecognitionEndsWithTheTask() {
        using var closed = new ManualResetEventSlim();
        desk.Make = ui => new Recognizing(ui, closed);
        Play(new(Slow(Click("A")), DONE), [At(0, SAY), At("working", () => Assert.IsFalse(closed.IsSet))]);
        Assert.IsTrue(closed.Wait(5000));
        closed.Reset();
        Play(new(Slow(Click("崩"))), [At(0, SAY)]);
        Assert.IsTrue(closed.Wait(5000));
    }

    [TestMethod] public void NoKeyNoTask() {
        var h = Play(new(), [At(0, SAY)], key: false);
        Assert.AreEqual(("error", "key", 0), (S(h.Status["phase"]), S(h.Status["error"]!["kind"]), Items().Count));
    }

    [TestMethod] public void WordsWhileItStartsAndAfterDone() {
        Play(new(Slow(Click("A")), DONE, Slow(Click("B")), DONE), [At(0, SAY), At(0.01, Say("用 A")), At("done", Say("再点 B"))]);
        Has("用 A", Str(model.Asked[0]));
        Same(["working", "done", "working", "done"], Phases());
        Assert.AreEqual(1, desk.Ex.Count);   // still the same task
        Same(["A", "B"], desk.Ex[0].Clicks);
    }

    [TestMethod] public void TheNextTaskKnowsWhatWasSaid() {
        Play(new(Slow(Click("A"), Obj(("text", "改成红色了"))), DONE, Slow(Click("B")), DONE), [At(0, SAY), At(1.2, Say("还是蓝色吧"))]);
        Assert.AreEqual(2, desk.Ex.Count);
        string first = Content(model.Asked[2][1]);
        foreach (string x in (string[])["用户：做事", "助手：改成红色了", "助手做了：点击“A”", "用户：「还是蓝色吧」"]) Has(x, first);
        Assert.AreEqual(1, first.Split("还是蓝色吧").Length - 1);
    }

    [TestMethod] public void AnotherConversationRightAfterDone() {
        Play(new(Slow(Click("A")), DONE, Slow(Click("B")), DONE), [At(0, SAY), At("done", () => {
            host.Handle(Msg("conversation", ("items", new JsonArray(Obj(("kind", "user"), ("text", "别的事")))), ("workspace", @"D:\w")));
            host.Handle(Say("继续"));
        })]);
        string first = Content(model.Asked[2][1]);
        Has("别的事", first);
        Has(@"D:\w", first);
        Lacks("做事", first);
        Assert.IsFalse(Items().Contains(("notice", "已停止")));
    }

    sealed class Remembering(IUi ui) : Ex(ui) {
        public override string? ReviewDoc => "有什么要记住";
        public override IReadOnlyList<string> Remember(JsonObject answer) => [];
    }

    [TestMethod] public void ATaskOfTheFirstStepsIsToldSoAndLeavesNothingToRemember() {
        desk.Make = ui => new Remembering(ui);
        foreach (var (tour, asked) in ((bool, int)[])[(false, 3), (true, 2)]) {
            Play(new(Slow(Click("A")), DONE, """{"notes":[]}"""), [At(0, SAY)], setup: Obj(("tour", tour)));
            Assert.AreEqual((asked, tour), (model.Asked.Count, Str(model.Asked[0]).Contains(HostText.Tour)));
        }
    }

    [TestMethod] public void NothingOfTheOldTaskShowsInAnotherConversation() {
        var late = Obj(("input", 1), ("output", 1), ("cached", 1), ("ms", 5), ("firstMs", 1));   // a request of the review that follows a task
        Play(new(Slow(Click("A")), DONE), [At(0, SAY), At("done", () => {
            host.Handle(Msg("conversation", ("items", new JsonArray())));
            host.Note(late, host.Over);
        })]);
        Same(["working", "done"], Phases());
        Assert.AreEqual("usage.record", Type(sent[^1]));
    }

    [TestMethod] public void QuestionAndAnswer() {
        var h = Play(new(Slow(null, Obj(("text", "红还是蓝？"))), Slow(Click("红")), DONE), [At(0, SAY), At(0.8, Say("红"))]);
        Same(["working", "asking", "working", "done"], Phases());
        Assert.IsTrue(Items().Contains(("question", "红还是蓝？")));
        Assert.IsFalse(h.Status.ContainsKey("question"));
    }

    [TestMethod] public void AnswerBesideItsTargetOrInTheBar() {
        var h = Play(new(Slow(null, Obj(("text", "8"), ("target", "C4")), NoPlan)), [At(0, SAY)]);
        SameJson(true, Of("item").Select(m => m["item"]!).First(i => S(i["kind"]) == "reply")["marked"]);
        Assert.IsFalse(h.Status.ContainsKey("reply"));
        h = Play(new(Slow(null, Obj(("text", "8")), NoPlan)), [At(0, SAY)]);
        Assert.AreEqual(("8", "done"), (S(h.Status["reply"]), S(h.Status["phase"])));
    }

    [TestMethod] public void ANewTaskWaitsForTheLastActionOfTheStoppedOne() {
        Play(new(Slow(Click("慢")), Slow(Click("B")), DONE), [At(0, SAY), At(0.25, Msg("stop")), At(0.3, Say("点 B"))]);
        Assert.AreEqual(2, desk.Ex.Count);
        Same(["慢"], desk.Ex[0].Clicks);
        Same(["B"], desk.Ex[1].Clicks);
    }

    [TestMethod] public void StopWhileItStarts() {
        var h = Play(new(), [At(0, SAY), At(0.01, Msg("stop"))]);
        Assert.AreEqual(("stopped", 0), (S(h.Status["outcome"]), model.Asked.Count));
    }

    [TestMethod] public void StopInWordsIsNotToldToAModel() {
        var h = Play(new((Slow(Click("A")), 0.3), DONE), [At(0, SAY), At(0.1, Box(true, true)), At(0.2, Say("先停止")), At(0.22, Box(false, false))]);
        Assert.AreEqual(("stopped", 1, 0), (S(h.Status["outcome"]), model.Asked.Count, desk.Ex[0].Clicks.Count));
        Same([("user", "做事"), ("notice", "已停止")], Items());
        h = Play(new(Slow(Click("发送")), DONE), [At(0, SAY), At(0.5, Say("停"))]);   // with a question open
        Assert.AreEqual(("stopped", 0, 0), (S(h.Status["outcome"]), desk.Ex[0].Clicks.Count, Confirms()[^1].Count));
        h = Play(new(Slow(null, Obj(("text", "红还是蓝？")))), [At(0, SAY), At("asking", Say("停吧。"))]);
        Assert.AreEqual(("stopped", 1), (S(h.Status["outcome"]), model.Asked.Count));
    }

    [TestMethod] public void StopWithNothingToStopIsAWishLikeAnyOther() {
        Play(new(Slow(Click("音乐")), DONE), [At(0, Say("停"))]);   // it may be the music
        Same(["音乐"], desk.Ex[0].Clicks);
        Assert.AreEqual(("user", "停"), Items()[0]);
    }

    [TestMethod] public void AnErrorWithoutATaskCanBePutAway() {
        var h = Play(new(), [At(0, SAY), At(0.1, Msg("stop"))], key: false);
        Same(["error", "idle"], Phases());
        SameJson(Obj(("phase", "idle")), h.Status);
    }

    [TestMethod] public void ErrorAndRetry() {
        const string lost = "network:ConnectError";
        Play(new(lost, lost, lost, Slow(Click("A")), DONE), [At(0, SAY), At(0.9, Msg("retry"))]);
        Same(["working", "error", "working", "done"], Phases());
        var error = States().First(s => s.ContainsKey("error"))["error"]!;
        Assert.AreEqual(("network", true), (S(error["kind"]), error["canRetry"]!.GetValue<bool>()));
        Same(["A"], desk.Ex[0].Clicks);
    }

    /// <summary>The service refuses the first request.</summary>
    sealed class Refusing(int after, params Line[] replies) : Script(replies) {
        bool refused;
        public override Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            if (refused) return base.Ask(messages, think, sink, purpose, cancel);
            refused = true;
            return Task.FromResult(new Reply("", "http-429", After: after));
        }
    }

    /// <summary>The service refuses the first request and says why.</summary>
    sealed class Spent(params Line[] replies) : Script(replies) {
        bool refused;
        public override Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            if (refused) return base.Ask(messages, think, sink, purpose, cancel);
            refused = true;
            return Task.FromResult(new Reply("", "http-quota", Said: "Free tier exhausted"));
        }
    }

    [TestMethod] public void AnEmptyAccountIsToldInTheWordsOfTheService() {
        Play(new Spent(Slow(Click("A")), DONE), [At(0, SAY), At(0.5, Msg("retry"))]);
        var error = States().First(s => s["error"] is not null)["error"]!;
        Assert.AreEqual(("quota", "模型账户的余额或额度用完了。服务商的说明：Free tier exhausted"), (S(error["kind"]), S(error["text"])));
        Same(["A"], desk.Ex[0].Clicks);
    }

    [TestMethod] public void AnAccountWithTooFewRequestsIsToldWhatToDo() {
        var error = HostText.ErrorOf("http-few", null, "limit: 3");
        Assert.AreEqual(("quota", "这个模型账户能发的请求太少，操作电脑不够用。通常充值后会放宽，也可以换一家模型。服务商的说明：limit: 3"), (S(error["kind"]), S(error["text"])));
    }

    /// <summary>Refuses the key.</summary>
    sealed class Keyless() : Script {
        public override Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) =>
            Task.FromResult(new Reply("", "http-401"));
    }

    [TestMethod] public void AKeyOfAnotherProviderIsToldOfAtDeepSeek() {
        foreach (var (url, told) in ((string, string)[])[
            ("https://api.deepseek.com", "DeepSeek 官网不接受这个密钥。如果是阿里云、火山等其他平台的，请在设置里改用其他平台来填；如果是官网的，请重新复制一次"),
            ("https://dashscope.aliyuncs.com/compatible-mode/v1", "模型不接受这个密钥，请在设置里检查")]) {
            Play(new Keyless(), [At(0, new JsonObject { ["type"] = "setup", ["model"] = new JsonObject { ["key"] = "k", ["url"] = url } }), At(0.05, SAY), At("error", Msg("stop"))]);
            var error = States().First(s => s["error"] is not null)["error"]!;
            Assert.AreEqual(("key", told), (S(error["kind"]), S(error["text"])));
        }
    }

    [TestMethod] public void TheServiceAsksToWait() {
        foreach (var (after, told) in ((int, string)[])[(1, "模型服务要求等 1 秒，到时自动重试"), (300, "请求太频繁，或额度用完了。模型服务要求等 5 分钟再试")]) {
            Play(new Refusing(after, Slow(Click("A")), DONE), after > 1 ? [At(0, SAY), At(0.5, Msg("retry"))] : [At(0, SAY)]);
            Assert.IsTrue(States().SelectMany(s => (string?[])[S(s["notice"]), S(s["error"]?["text"])]).Contains(told));
            Same(["A"], desk.Ex[0].Clicks);
        }
    }

    /// <summary>Keeps the model it is given, as the one that checks before a click does.</summary>
    sealed class Keeping : Desk {
        public IModel? Model;
        public override Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model) {
            Model = model;
            return base.Open(ui, target, setup, model);
        }
    }

    /// <summary>A service that takes the key k2 only, and has a click done with it. heard: the port, key and model of each request.</summary>
    static Service Locked(List<(int Port, string? Key, string? Model)> heard) {
        var replies = new Queue<string>([Slow(Click("A")), DONE]);
        Service? its = null;
        return its = new(async (head, body, to) => {
            string? key = Service.Header(head, "authorization");
            string status = "401 Unauthorized", said = "{}";
            lock (heard) {
                heard.Add((its!.Port, key, S(PyJson.Parse(Encoding.UTF8.GetString(body))!["model"])));
                if (key == "Bearer k2")
                    (status, said) = ("200 OK", $"data: {PyJson.Write(Obj(("choices", new JsonArray(Obj(("delta", Obj(("content", replies.Dequeue()))), ("finish_reason", "stop"))))))}\n\n");
            }
            await to.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {Encoding.UTF8.GetByteCount(said)}\r\n\r\n{said}"));
            return true;
        });
    }

    static JsonObject ModelAt(Service at, string key, string name = "m1", int? context = null) => Obj(("url", at.Url), ("name", name), ("key", key), ("context", context));
    static JsonObject Settings(JsonObject? model) => Msg("setup", ("model", model));

    [TestMethod] public void RetryGoesByTheSettingsOfThatMoment() {
        connect = Model.Connector();
        foreach (bool moved in (bool[])[false, true]) {   // another key only, or another service and model too
            var heard = new List<(int, string?, string?)>();
            using Service first = Locked(heard), second = Locked(heard);
            var (to, name) = moved ? (second, "m2") : (first, "m1");
            var kept = new Keeping();
            desk = kept;
            Play(new(), [At(0, SAY), At("error", () => {
                host.Handle(Settings(ModelAt(to, "k2", name, 100_000)));
                host.Handle(Msg("retry"));
            })], setup: Obj(("model", ModelAt(first, "k1"))));
            Same(["working", "error", "working", "done"], Phases());
            Same(["A"], desk.Ex[0].Clicks);
            Same([(first.Port, "Bearer k1", "m1"), (to.Port, "Bearer k2", name), (to.Port, "Bearer k2", name)], heard);
            Assert.AreEqual((to.Url + "/chat/completions", name), (kept.Model!.Url, kept.Model.Name));
            Assert.AreEqual(100_000, desk.Session!.Room);
            var records = Of("usage.record").Select(m => m["record"]!).ToList();
            Same(["m1", name, name], records.Select(r => S(r["model"])));
            Assert.AreEqual(1, records.Select(r => S(r["task"])).Distinct().Count());
        }
    }

    [TestMethod] public void WithoutAKeyTheTaskWaitsForOne() {
        connect = Model.Connector();
        var heard = new List<(int, string?, string?)>();
        using var service = Locked(heard);
        const string none = "还没有填模型密钥";
        JsonObject? error = null;
        int asked = 0;
        Play(new(), [At(0, SAY), At("error", () => {
            host.Handle(Settings(null));
            host.Handle(Msg("retry"));
        }), Once(() => S(host.Status["error"]?["text"]) == none, () => {
            (error, asked) = (host.Status["error"]!.AsObject(), heard.Count);
            host.Handle(Settings(ModelAt(service, "k2")));
            host.Handle(Msg("retry"));
        }, 0.3)], setup: Obj(("model", ModelAt(service, "k1"))));
        SameJson(Obj(("kind", "key"), ("text", none), ("canRetry", true)), error);
        Assert.AreEqual(1, asked);
        Same(["working", "error", "working", "done"], Phases());
        Same(["A"], desk.Ex[0].Clicks);
    }

    [TestMethod] public void WordsAfterAnErrorGoByTheNewSettingsToo() {
        connect = Model.Connector();
        var heard = new List<(int, string?, string?)>();
        using var service = Locked(heard);
        Play(new(), [At(0, SAY), At("error", () => {
            host.Handle(Settings(ModelAt(service, "k2")));
            host.Handle(Say("好了，接着做"));
        })], setup: Obj(("model", ModelAt(service, "k1"))));
        Same(["Bearer k1", "Bearer k2", "Bearer k2"], heard.Select(h => h.Item2));
        Same(["working", "error", "working", "done"], Phases());
        Same(["A"], desk.Ex[0].Clicks);
    }

    [TestMethod] public void ACrashEndsTheTaskNotTheHost() {
        Play(new(Slow(Click("崩")), Slow(Click("B")), DONE), [At(0, SAY), At(0.8, Say("再来"))]);
        Same(["working", "done", "working", "done"], Phases());
        Same(["B"], desk.Ex[1].Clicks);
    }

    [TestMethod] public void UsageGoesToTheConversationTheTaskBeganIn() {
        Play(new(Slow(Click("A")), DONE, Slow(Click("B")), DONE), [At(0, Conversation("k1")), At(0.01, SAY), At("done", () => {
            host.Handle(Conversation("k2"));
            model.Note(Obj(("input", null)));
            host.Handle(Say("继续"));
        })]);
        var records = Of("usage.record").Select(m => m["record"]!).ToList();
        Same(["k1", "k1", "k1", "k2", "k2"], records.Select(r => S(r["conversation"])));
        Assert.AreEqual(2, records.Select(r => S(r["task"])).Distinct().Count());
    }
}
