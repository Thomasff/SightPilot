using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>A real user at the other end: failed calls, questions, limits, drafts and the conversation so far.</summary>
[TestClass]
public sealed class SessionTestPatient : SessionTests {
    public SessionTestPatient() => Pace.RetryS = [0.05, 0.05];

    readonly List<IReadOnlyList<JsonObject>> asked = [];

    /// <summary>Replies in order; one that starts with http- or network is a call that failed.</summary>
    AskModel Replying(params string[] script) {
        var left = new Queue<string>(script);
        asked.Clear();
        return async (messages, _, _, cancel) => {
            asked.Add(messages);
            string raw = left.Dequeue();
            await Time.Sleep(0.01);
            cancel.ThrowIfCancellationRequested();
            return raw.StartsWith("http-") || raw.StartsWith("network") ? new(Finish: raw) : new(raw);
        };
    }

    Session Made(Executor ex, AskModel model, bool patient = true) => New(ex, model, patient: patient);

    static readonly string A = Slow(Click("A"));

    [TestMethod]
    public void A_failed_call_is_made_again_and_costs_nothing() {
        var ex = new FakeEx(Time);
        var s = Made(ex, Replying("network:ReadTimeout", "http-503", A, Over), patient: false);
        Assert.AreEqual("done", Drive(s));
        Same("A", ex.Done);
        Assert.AreEqual((2, 2, 0), (s.Calls, Times("failed", s), s.Invalid));
        Same(string.Join(' ', asked[0].Select(x => Json(x))), asked[2].Select(x => Json(x)));   // the same request
    }

    [TestMethod]
    public void A_plan_left_without_an_action_or_a_word_is_asked_about_once() {
        var ex = new FakeEx(Time);
        Assert.AreEqual("done", Drive(Made(ex, Replying(Slow(), A, Slow(), Over))));
        Same("A", ex.Done);
        Has("没写动作，也没对用户说话", Content(asked[1][^1]));
        foreach (var (replies, calls) in new[] { ((string[])[Slow(), Slow()], 2), ([Slow(null, Says("你说好了我再继续"))], 1) }) {
            var s = Made(new FakeEx(Time), Replying(replies));
            Drive(s, (0.5, () => s.Stop()));
            Same("waiting", Of(s, "idle").Select(e => (string?)e["status"]));
            Assert.AreEqual(calls, asked.Count);
        }
    }

    [TestMethod]
    public void Error_waits_for_retry() {
        var ex = new FakeEx(Time);
        string down = "network:ConnectError";
        var s = Made(ex, Replying(down, down, down, A, Over));
        s.Retry();   // too early: nothing to retry
        Assert.AreEqual("done", Drive(s, (1.5, s.Retry)));
        Same("A", ex.Done);
        var idle = Of(s, "idle").First();
        Assert.AreEqual(("error", down), ((string?)idle["status"], (string?)idle["why"]));
        Assert.IsTrue(At(s, "retry") > 1400);
    }

    /// <summary>Too many requests, once; the service says how long to wait.</summary>
    AskModel Busy(int after) {
        var more = Replying(A, Over);
        bool first = true;
        return (messages, think, sink, cancel) => {
            if (!first) return more(messages, think, sink, cancel);
            first = false;
            return Task.FromResult(new Reply(Finish: "http-429", After: after));
        };
    }

    [TestMethod]
    public void Waits_as_long_as_the_service_asks() {
        var ex = new FakeEx(Time);
        var s = Made(ex, Busy(1));
        Assert.AreEqual("done", Drive(s));
        Same("A", ex.Done);
        var failed = Of(s, "failed").First();
        Assert.AreEqual("1", Json(failed["after"]));
        Assert.IsTrue((long)Of(s, "call").ElementAt(1)["t"]! - (long)failed["t"]! > 950);
    }

    [TestMethod]
    public void Too_long_a_wait_is_told_at_once() {
        var s = Made(new FakeEx(Time), Busy(31));
        Assert.AreEqual("done", Drive(s, (0.5, s.Retry)));
        var idle = Of(s, "idle").First();
        Assert.AreEqual(("error", "http-429", "31"), ((string?)idle["status"], (string?)idle["why"], Json(idle["after"])));
        Assert.IsTrue((long)idle["t"]! < 300);
    }

    [TestMethod]
    public void Refused_is_told_at_once_and_words_go_on() {
        var ex = new FakeEx(Time);
        var s = Made(ex, Replying("http-402", Slow(Click("B")), Over));
        Assert.AreEqual("done", Drive(s, (0.5, () => s.Say("改点 B"))));
        Same("B", ex.Done);
        Assert.AreEqual(1, Times("failed", s));
    }

    [TestMethod]
    public void What_the_service_says_is_told_and_an_empty_account_at_once() {
        foreach (string why in (string[])["http-quota", "http-few"]) {
            var more = Replying(A, Over);
            bool first = true;
            var s = Made(new FakeEx(Time), (messages, think, sink, cancel) => {
                if (!first) return more(messages, think, sink, cancel);
                first = false;
                return Task.FromResult(new Reply(Finish: why, Said: "Recharge"));
            });
            Assert.AreEqual("done", Drive(s, (0.5, s.Retry)));
            Assert.AreEqual((why, "Recharge", 1), ((string?)Of(s, "idle").First()["why"], (string?)Of(s, "idle").First()["said"], Times("failed", s)));
        }
    }

    [TestMethod]
    public void Noise_during_an_error_keeps_the_error() {
        var ex = new FakeEx(Time);
        var s = New(ex, Replying("http-401", A, Over), patient: true, listen: true);
        Assert.AreEqual("done", Drive(s, (0.3, s.Hear), (0.5, s.Misheard), (0.9, s.Retry)));
        Same("A", ex.Done);
    }

    [TestMethod]
    public void Error_ends_an_experiment() => Assert.AreEqual("error", Drive(Made(new FakeEx(Time), Replying("http-401"), patient: false)));

    [TestMethod]
    public void Stop_ends_an_error() {
        var s = New("做事", new FakeEx(Time), Replying("http-401"), new() { Patient = true });
        Assert.AreEqual("stopped", Drive(s, (0.4, () => s.Stop())));
    }

    [TestMethod]
    public void Unusable_replies_become_an_error() {
        var s = Made(new FakeEx(Time), Replying("?", "?", "?", A, Over));
        Assert.AreEqual("done", Drive(s, (0.8, s.Retry)));
        Assert.AreEqual("invalid", (string?)Of(s, "idle").First()["why"]);
    }

    [TestMethod]
    public void Question_waits_and_answer_ends() {
        var ex = new FakeEx(Time);
        var s = New("上色", ex, Replying(Slow(null, Says("红色还是蓝色？")), Slow(Click("红")), Over), new() { IdleS = 0.05, Patient = true });
        Assert.AreEqual("done", Drive(s, (1.0, () => s.Say("红色"))));
        Same("红", ex.Done);
        s = New("3 加 5 是几", new FakeEx(Time), Replying(Slow(null, Says("8"), [])), new() { IdleS = 0.05, Patient = true });
        Assert.AreEqual("done", Drive(s));
    }

    [TestMethod]
    public void Limit_asks() {
        var ex = new FakeEx(Time);
        var s = Made(ex, Replying(A, Json(Click("B")), Slow(null, Says("做了两步，继续吗？")), Slow(Click("C")), Over));
        s.MaxActions = 2;
        Assert.AreEqual("done", Drive(s, (3.5, () => s.Say("继续"))));
        Same("A B C", ex.Done);
        Logged("limit", s);
    }

    [TestMethod]
    public void A_long_task_is_not_stopped_for_its_many_steps() {
        const int steps = 210;   // one to a call
        var ex = new FakeEx(Time);
        var s = Made(ex, Replying([A, .. Enumerable.Range(1, steps - 1).Select(i => Json(Click("B" + i))), Over]));
        Assert.AreEqual("done", Drive(s));
        Assert.AreEqual(steps, ex.Done.Count);
        NotLogged("limit", s);
    }

    [TestMethod]
    public void Draft_holds_the_task_until_the_box_is_cleared() {
        var ex = new FakeEx(Time);
        var s = Made(ex, Replying(A, Json(Click("B")), Over));
        Assert.AreEqual("done", Drive(s, (0, () => s.Compose(true)), (2.5, () => s.Compose(false))));
        Same("A B", ex.Done);
        Assert.IsTrue(At(s, "act") > 2500);
    }

    [TestMethod]
    public void Draft_begun_while_asked_still_holds() {
        var s = Made(new FakeEx(Time), Replying("http-401", A, Over));
        Assert.AreEqual("done", Drive(s, (0.3, () => s.Compose(true)), (0.5, s.Retry), (1.5, s.GoOn)));
        Assert.IsTrue(At(s, "act") > 1450);
    }

    [TestMethod]
    public void A_task_begins_with_the_time() {
        Pace.Clock = () => "现在是 2026-12-24 周四 20:16。";
        foreach (string opening in (string[])["", "子 Agent a1 做完了"]) {
            var s = New("填今天的日期", new FakeEx(Time), Replying(Slow(null, plan: [])), new() { IdleS = 0.05, Patient = true, Opening = opening });
            Drive(s);
            StringAssert.StartsWith(Content(s.Trunk[1]), "现在是 2026-12-24 周四 20:16。\n");
            HasNot("现在是", Content(s.Trunk[0]));   // there it would cost the cache of every task
        }
    }

    [TestMethod]
    public void The_record_of_the_chat_comes_before_the_time() {
        Pace.Clock = () => "现在是 2026-12-24 周四 20:16。";
        var s = New("填今天的日期", new FakeEx(Time), Replying(Slow(null, plan: [])), new() { IdleS = 0.05, Patient = true, Past = ["用户：你好"] });
        Drive(s);
        StringAssert.StartsWith(Content(s.Trunk[1]), Replies.PastText(["用户：你好"]) + "现在是 2026-12-24 周四 20:16。\n用户：「填今天的日期」\n");
    }

    [TestMethod]
    public void The_time_as_told() => StringAssert.Matches(Replies.Clock(), new(@"^现在是 \d{4}-\d\d-\d\d 周[一二三四五六日] \d\d:\d\d。$"));

    [TestMethod]
    public void Past_comes_before_the_goal() {
        var s = New("改成蓝色", new FakeEx(Time), Replying(Slow(null, plan: [])),
            new() { IdleS = 0.05, Patient = true, Past = ["用户：把标题改成红色", "助手：改好了"] });
        Drive(s);
        string first = Content(s.Trunk[1]);
        int past = first.IndexOf("把标题改成红色", StringComparison.Ordinal);
        Assert.IsTrue(past > 0 && past < first.IndexOf("用户：「改成蓝色」", StringComparison.Ordinal));
        string text = Replies.PastText([.. Enumerable.Range(0, 20).Select(i => i + new string('字', 999))]);
        Has("（更早的省略）", text);
        Has("19字", text);
        string before = text.Split("19字")[0];
        HasNot("0字字", before[..Math.Min(30, before.Length)]);
        Assert.IsTrue(text.Length < 6000 + 200);
        Assert.AreEqual("", Replies.PastText([]));
    }
}

/// <summary>Windows asks the user for permission, see Session.Cover().</summary>
[TestClass]
public sealed class SessionTestPermissionPrompt : SessionTests {
    static readonly (string, double) A = (Slow(Click("A")), 0), Done = (Over, 0);

    [TestMethod]
    public void Nothing_is_done_while_it_is_there() {
        var m = Model(A, (Json(Click("B")), 0), Done);
        var ex = new FakeEx(Time);
        var s = New(ex, m, 0.2);
        Drive(s, (0.1, () => s.Cover(true)), (1.5, () => s.Cover(false)));
        Same("A B", ex.Done);
        Assert.IsTrue((long)Of(s, "call").ElementAt(1)["t"]! >= (long)Of(s, "uncovered").Last()["t"]!);
        Assert.AreEqual("slow", m.Layers[1]);
        Has("可能是这一步引起的：" + Json(Click("A")), m.Text(1));
    }

    [TestMethod]
    public void An_answer_that_came_meanwhile_is_not_done() {
        var m = Model(A, (Json(Click("B")), 1), (Slow(Click("C")), 0), Done);
        var ex = new FakeEx(Time);
        var s = New(ex, m, 0.2);
        Drive(s, (0.8, () => s.Cover(true)), (2.2, () => s.Cover(false)));
        Same("A C", ex.Done);
        Has("你刚才的回复没有执行", m.Text(2));
    }

    sealed class CoveredEx(FakeTime time) : FakeEx(time) {
        public Session? S;
        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            S!.Cover(true);
            Time.Later(0.5, () => S.Cover(false));
            return Task.FromResult(new Acted(false, "没能把这个窗口切到前面，未执行"));
        }
    }

    [TestMethod]
    public void A_step_it_kept_from_being_done_is_no_failure() {
        var ex = new CoveredEx(Time);
        var s = ex.S = New(ex, Model(A, Done, Done, Done), 0.2);
        Drive(s, (2.5, () => s.Stop()));
        Assert.AreEqual((0, 0), (s.Fails, s.Tries.Count));
    }

    [TestMethod]
    public void The_users_own_is_not_blamed_on_the_task() {
        var s = New(new FakeEx(Time), Model(A, ("""{"do":"wait","s":1}""", 0), (Slow(Click("B")), 0), Done), 0.2);
        Drive(s, (0.7, () => s.Grab("单击", true)), (0.9, () => s.Cover(true)), (1.4, () => s.Cover(false)), (1.5, s.GoOn), (5, () => s.Stop()));
        Assert.IsNull(Of(s, "covered").First()["act"]);
    }

    [TestMethod]
    public void It_can_be_stopped() {
        var s = New(new FakeEx(Time), Model(A), 0.2);
        Assert.AreEqual("stopped", Drive(s, (0.1, () => s.Cover(true)), (0.6, () => s.Stop())));
    }
}
