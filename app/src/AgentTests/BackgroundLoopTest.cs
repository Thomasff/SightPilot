using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>Work in the background as the session sees it: messages that go along with the next call, waits, and asking before the mouse
/// is taken from the user. The executor stands in for Host/TaskExecutor.</summary>
[TestClass]
public sealed class BackgroundLoopTest : SessionTests {
    public BackgroundLoopTest() =>
        (Pace.SettleMs, Pace.FirstMs, Pace.PollMs, Pace.MailS, Pace.QuietS, Pace.StepGapS) = (20, 20, 10, 0.4, 0.05, 0.01);

    /// <summary>Then: something is to follow once a1 is done. A message ends the wait for a1.</summary>
    class BackEx(FakeTime time) : ListEx(time) {
        readonly List<string> box = [];
        double? since;
        bool urgent;
        public bool Then, Refuse;
        public bool? Left;
        public readonly List<string> Sent = [];
        public HashSet<string> Long = [];
        /// <summary>What commands end with, one after another; none: they go on until something cuts the waiting for them.</summary>
        public Queue<int>? Codes;

        public override IReadOnlySet<string> FreeVerbs { get; } = new HashSet<string> { "read", "wait" };
        public override IReadOnlySet<string> LongVerbs => Long;
        public override bool HasWaits => true;
        public override bool HasAgents => true;
        public override double? MailSince => since;
        public override bool MailUrgent => urgent;

        public void Post(Session s, string text, bool urgent = true) {
            box.Add(text);
            since ??= Time.Now;
            this.urgent = urgent;
            s.Nudge();
        }

        public override string Mail() {
            string text = string.Join('\n', box);
            box.Clear();
            since = null;
            return text;
        }

        public override Task<(bool Ok, string Note, string? Ident)> Agent(JsonNode? a, IReadOnlyList<string> words, IReadOnlyList<string> latest) {
            Sent.Add($"{PyJson.Write(a)} {string.Join(',', words)} {string.Join(',', latest)}");
            Then |= !string.IsNullOrEmpty((string?)a!["then"]);
            return Task.FromResult(Refuse ? (false, "没有送到：没有 a9", (string?)null) : (true, "已派出后台工作 a1", "a1"));
        }

        public override string? Awaited() => Then ? "a1" : null;

        public override async Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) {
            if (!a.ContainsKey("agent")) {
                while (!stopped()) await Time.Sleep(0.01);
                return new(true, "没等到", "stopped");
            }
            while (box.Count == 0 && !stopped()) await Time.Sleep(0.01);
            Then = false;
            return new(true, Mail() is { Length: > 0 } text ? text : "还在做", "met");
        }

        public override async Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) {
            if (Codes is not null) {
                int code = Codes.Dequeue();
                return (true, $"退出码 {code}", new() { ["code"] = code });
            }
            while (!stopped() && leave?.Invoke() is not true) await Time.Sleep(0.01);
            Left = leave?.Invoke() is true;
            return (true, "转到了后台", new() { ["left"] = true });
        }
    }

    Scripted m = null!;
    Session s = null!;

    static (string, double) R(string raw, double delay = 0) => (raw, delay);

    string Go(Executor ex, (string, double)[] replies, params (double, Action)[] timed) => Go(ex, replies, null, timed);

    string Go(Executor ex, (string, double)[] replies, SessionOptions? options, (double At, Action Do)[] timed) {
        m = Model(replies);
        s = New("做事", ex, m, options ?? new() { IdleS = 0.05, Listen = true, Patient = true });
        return Time.Run(() => {
            foreach (var (at, act) in timed) Time.Later(at, act);
            return s.Run();
        }, 8);
    }

    static (string, double)[] All(params string[] raws) => [.. raws.Select(x => (x, 0.0))];

    /// <summary>A slow reply with an agent field.</summary>
    static string Reply(string? agent = null, JsonNode? act = null, JsonNode? mark = null, string[]? plan = null) {
        var o = Obj(Slow(act, mark, plan));
        if (agent is not null) o["agent"] = Obj(agent);
        return Json(o);
    }

    string Told(int n) => m.Text(n, 4);

    const string Restart = """{"task":"x","then":"重启"}""";
    static JsonObject WaitFor(string whom) => new() { ["do"] = "wait", ["agent"] = whom };

    [TestMethod]
    public void Work_is_handed_over_beside_an_action() {
        var ex = new BackEx(Time);
        Assert.AreEqual("done", Go(ex, All(Reply("""{"task":"改配置"}""", Click("A")), Over)));
        CollectionAssert.AreEqual(new[] { """{"task": "改配置"} 做事 做事""" }, ex.Sent);
        Same("A", ex.Done);
        Has("已派出后台工作 a1", Told(1));
        Logged("agent", s);
        Assert.IsTrue(Kinds(s).IndexOf("agent") < Kinds(s).IndexOf("understood"));
    }

    [TestMethod]
    public void Nothing_else_to_do_ends_the_task_or_waits() {
        // Nothing is to follow: the task is over.
        Assert.AreEqual("done", Go(new BackEx(Time), All(Reply("""{"task":"改配置"}"""))));
        var ex = new BackEx(Time);   // something is: not taken for a question to the user
        Go(ex, All(Reply("""{"task":"改配置","then":"重启"}"""), Slow(Click("重启")), Over), (0.3, () => ex.Post(s, "a1 做完了")));
        Same("重启", ex.Done);
        Same("slow slow fast", m.Layers);
        Assert.IsFalse(s.Log.Exists(e => (string?)e["status"] == "waiting"));
    }

    [TestMethod]
    public void A_command_that_fails_again_just_as_it_was() {
        BackEx Runs(params int[] codes) => new(Time) { Codes = new(codes), Long = ["run"] };
        string cmd = """{"do": "run", "command": "a", "cwd": "C:/"}""", other = """{"do": "run", "command": "b", "cwd": "C:/"}""", first = Slow(Obj(cmd));
        Assert.AreEqual("done", Go(Runs(1, 1), All(first, cmd, Slow(Click("A")), Over)));
        Same("slow fast slow fast", m.Layers);
        Has("同一条命令连着 2 次都失败", Told(2));
        // a third time, and the user is asked
        Go(Runs(1, 1, 1), All(first, cmd, first, Reply(mark: Says("这条命令跑不通，怎么办？"))), (1, () => s.Stop()));
        Has("先停下", Told(3));
        // not the same: another command, one that worked, or something done in between
        Go(Runs(1, 1), All(first, other, Over));
        Same("slow fast fast", m.Layers);
        Go(Runs(0, 0), All(first, cmd, Over));
        Same("slow fast fast", m.Layers);
        Go(Runs(1, 1), All(first, Json(Click("A")), cmd, Over));
        Same("slow fast fast fast", m.Layers);
    }

    [TestMethod]
    public void Only_words_for_the_background_keep_the_plan() {
        var ex = new BackEx(Time);
        // The script ends there, as it does in the Python test: nothing is to follow, so the task is over.
        Go(ex, All(Slow(Click("A")), """{"report":"要告诉它"}""", """{"agent":{"to":"a1","tell":"端口 8081"}}"""));
        Assert.AreEqual("""{"to": "a1", "tell": "端口 8081"} 做事 """, ex.Sent[0]);
    }

    [TestMethod]
    public void The_fast_layer_hands_it_to_the_slow_one() {
        var ex = new BackEx(Time);
        Go(ex, All(Slow(Click("A")), """{"do": "click", "target": "B", "agent": {"task": "x"}}""", Slow(Click("C")), Over));
        Assert.AreEqual(0, ex.Sent.Count);
        Same("A C", ex.Done);
        Same("slow fast slow fast", m.Layers);
    }

    [TestMethod]
    public void Words_that_did_not_get_there() {
        Go(new BackEx(Time) { Refuse = true }, All(Reply("""{"to":"a9","tell":"x"}"""), Slow(Click("A")), Over));
        Has("没有 a9", Told(1));
        Same("slow slow", m.Layers.Take(2));
    }

    [TestMethod]
    public void Wait_for_the_one_just_sent() {
        var ex = new BackEx(Time);
        Go(ex, All(Reply("""{"task":"x"}""", WaitFor("new")), Slow(Click("A")), Over), (0.2, () => ex.Post(s, "a1 做完了")));
        Assert.AreEqual("""{"do": "wait", "agent": "a1"}""", Json(Of(s, "watching").First()["act"]));
        Has("a1 做完了", Told(1));
    }

    /// <summary>Its agent names whom to wait for. Told that way it is the shortest reply, so both layers write it.</summary>
    [TestMethod]
    public void The_wait_written_alone_is_no_work_to_hand_over() {
        string wait = Json(WaitFor("a1"));
        var ex = new BackEx(Time);
        Go(ex, All(Slow(Click("A")), wait, Slow(Click("B")), Over), (0.3, () => ex.Post(s, "a1 做完了")));
        Same("slow fast slow fast", m.Layers);   // the third because of the message
        Has("a1 做完了", Told(2));
        var failing = new BackEx(Time) { Fail = ["A"] };
        Go(failing, All(Slow(Click("A")), wait, Slow(Click("B")), Over), (0.3, () => failing.Post(s, "a1 做完了")));
        Same("slow slow slow", m.Layers.Take(3));
        Assert.AreEqual(0, failing.Sent.Count);
        Same("B", failing.Done);
        HasNot("未执行", m.Text(2, 3));
        Has("a1 做完了", Told(2));
    }

    /// <summary>A reply being written is not cut off, its action is done, and only then the slow layer sees the message.</summary>
    [TestMethod]
    public void A_message_goes_along_with_the_next_call() {
        var ex = new BackEx(Time);
        Go(ex, [R(Slow(Click("A"))), R(Json(Click("B")), 0.3), R(Slow(Click("C"))), R(Over)], (0.2, () => ex.Post(s, "a1 说：x")));
        Same("A B C", ex.Done);
        Same("slow fast slow fast", m.Layers);
        Has("a1 说：x", Told(2));
        NotLogged("preempted", s);
    }

    [TestMethod]
    public void A_long_list_is_left_after_a_while() {
        var ex = new BackEx(Time);
        var steps = List([.. Enumerable.Repeat(Obj("""{"do":"wait","s":0.3}"""), 5)]);
        Go(ex, All(Slow(steps), Slow(Click("C")), Over), (0.1, () => ex.Post(s, "a1 说：x")));
        Has("未执行：后台来了消息", Told(1));
        Assert.IsTrue((int)Of(s, "cut").First()["at"]! is 3 or 4);
    }

    [TestMethod]
    public void A_command_goes_on_without_it() {
        var ex = new BackEx(Time) { Long = ["run"] };
        Go(ex, All(Slow(Obj("""{"do":"run","command":"x","cwd":"y"}""")), Slow(Click("C")), Over), (0.1, () => ex.Post(s, "a1 说：x")));
        Assert.IsTrue(ex.Left);
        Assert.IsTrue(At(s, "acted") > 450);
    }

    [TestMethod]
    public void A_wait_ends_at_once() {
        var ex = new BackEx(Time);
        Go(ex, All(Slow(Obj("""{"do":"wait","until":"change"}""")), Slow(Click("C")), Over), (0.1, () => ex.Post(s, "a1 说：x")));
        Assert.IsTrue(At(s, "watched") < 300);
        Has("a1 说：x", Told(1));
    }

    [TestMethod]
    public void A_question_to_the_user_stays_open() {
        var ex = new BackEx(Time);
        Go(ex, All(Slow(null, Says("红还是蓝？")), Reply("""{"to":"a1","tell":"8080"}""", plan: []), Slow(Click("红")), Over),
            (0.2, () => ex.Post(s, "a1 问端口")), (0.6, () => s.Say("红")));
        Same("waiting waiting done", Of(s, "idle").Select(e => (string?)e["status"]));
        Same("红", ex.Done);
    }

    /// <summary>The plan is still written down, yet the task is over, unless it does ask.</summary>
    [TestMethod]
    public void Words_on_a_result_ask_nothing() {
        foreach (var (text, end) in new[] { ("改好了", "done"), ("改好了，要重启吗？", "waiting") }) {
            var ex = new BackEx(Time);
            Go(ex, All(Reply("""{"task":"x"}""", WaitFor("a1")), Slow(null, Says(text))), (0.2, () => ex.Post(s, "a1 做完了")), (0.6, () => s.Stop()));
            Assert.AreEqual(end, (string?)Of(s, "idle").First()["status"]);
        }
    }

    [TestMethod]
    public void After_the_end_only_what_needs_something_done() {
        var ex = new BackEx(Time);
        Assert.AreEqual("done", Go(ex, [R(Slow(Click("A"))), R(Over, 0.2)], (0.15, () => ex.Post(s, "a1 做完了", urgent: false))));
        Assert.AreEqual(2, m.Requests.Count);
    }

    Action Used(BackEx ex) => () => {
        s.Grab("点击");
        ex.Post(s, "a1 做完了");
    };

    [TestMethod]
    public void The_user_is_asked_before_the_mouse_is_taken() {
        foreach (bool yes in (bool[])[true, false]) {
            var ex = new BackEx(Time);
            Go(ex, All(Reply(Restart), Slow(Click("重启")), Over), (0.15, Used(ex)), (0.7, () => s.Accept(yes)));
            Same(yes ? "重启" : "", ex.Done);
            Logged("offer", s);
            if (yes) Assert.IsTrue(At(s, "act") > 650);
        }
    }

    [TestMethod]
    public void Not_asked_when_they_were_away_or_for_what_needs_no_mouse() {
        var ex = new BackEx(Time);
        Go(ex, All(Reply(Restart), Slow(Click("重启")), Over), (0.1, () => ex.Post(s, "a1 做完了")));
        NotLogged("offer", s);
        ex = new BackEx(Time);
        Go(ex, All(Reply("""{"task":"x","then":"看一眼"}"""), Slow(Obj("""{"do":"read","path":"x"}""")), Over), (0.1, Used(ex)));
        Same("read", ex.Done);
        NotLogged("offer", s);
    }

    sealed class AwayEx(FakeTime time) : BackEx(time) {
        public override Task<bool> Away() => Task.FromResult(true);
    }

    [TestMethod]
    public void A_message_is_taken_while_it_waits_for_the_window() {
        var ex = new AwayEx(Time);
        // 0.01 in Python, where on Windows that is at once: before the reply, or the click would be under way.
        Go(ex, All(Slow(Click("A")), Slow(null, Says("等你用完"))), (0, () => s.Grab()), (0.3, () => ex.Post(s, "a1 做完了")), (1.2, () => s.Stop()));
        Same("", ex.Done);
        Assert.AreEqual(1, Times("mail", s));
        Has("用户在用别的窗口", Content(m.Requests[1][^3]));
    }

    [TestMethod]
    public void Words_instead_of_an_answer() {
        var ex = new BackEx(Time);
        Go(ex, All(Reply(Restart), Slow(Click("重启")), Slow(Click("别的")), Over), (0.1, Used(ex)), (0.5, () => s.Say("先做别的")));
        Same("别的", ex.Done);
    }

    [TestMethod]
    public void A_task_begun_by_the_background() {
        var ex = new BackEx(Time);
        Go(ex, All(Slow(Click("重启")), Over),
            new() { IdleS = 0.05, Listen = true, Patient = true, Opening = "后台工作 a1 做完了（不是用户的话）", Words = ["改配置"], Touched = 0 }, []);
        string first = Content(s.Trunk[1]);
        StringAssert.StartsWith(first.Split('\n', 2)[1], "后台工作 a1 做完了");   // after the time
        HasNot("用户：", first);
        Same("改配置", s.Words);
        Same("重启", ex.Done);
        Assert.AreEqual(0, s.Said.Count);
    }

    [TestMethod]
    public void Leaving_while_it_only_waits() {
        Assert.AreEqual("left", Go(new BackEx(Time), All(Reply(Restart)), (0.2, () => s.Stop("left"))));
        Logged("leave", s);
        NotLogged("stop", s);
    }

    [TestMethod]
    public void Words_not_meant_for_us_reach_nobody() {
        var ex = new BackEx(Time);
        Go(ex, All(Reply(Restart), """{"ignored":true,"act":null,"agent":{"to":"a1","tell":"x"}}""", Slow(Click("B")), Over),
            (0.2, () => s.Say("吃了吗", voice: true)), (0.6, () => ex.Post(s, "a1 做完了")));
        Assert.AreEqual(1, ex.Sent.Count);
        Logged("ignored", s);
    }
}
