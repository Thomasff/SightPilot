using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>One task from goal to end: calls, corrections by the user, what may not be done, replies of the wrong kind.</summary>
[TestClass]
public sealed class SessionTest : SessionTests {
    [TestMethod]
    public void Plain_task_keeps_trunk_free_of_tails() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("done", Run(s));
        Same("A B", ex.Done);
        Same("slow fast fast", m.Layers);
        Assert.IsFalse(s.Trunk.Exists(x => Content(x).StartsWith("【")));
        // Each request is the previous trunk plus new facts plus one tail: append-only prefix.
        var (first, second) = (m.Requests[0], m.Requests[1]);
        Same(string.Join(' ', first.SkipLast(1).Select(x => Json(x))), second.Take(first.Count - 1).Select(x => Json(x)));
    }

    [TestMethod]
    public void Real_clock_will_do_too() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        var s = new Session("做事", ex, m, new() { IdleS = 0.05 }, new() { SettleMs = 20, FirstMs = 20, PollMs = 10 });
        string? end = null;
        Loop.Run(async () => {
            var task = s.Run();
            while (!task.IsCompleted) {   // moves the clock of the stand-ins, nothing more
                await Task.Delay(5);
                Time.Pass();
            }
            end = await task;
        });
        Assert.AreEqual("done", end);
        Same("A B", ex.Done);
    }

    [TestMethod]
    public void Utterance_preempts_call_and_wakes_slow() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")), 0.5), (Slow(Click("C")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("done", Run(s, (0.6, "不对，改成 C")));
        Same("A C", ex.Done);   // B came from the abandoned call
        Logged("preempted", s);
        Same("slow fast slow fast", m.Layers);
        Has("用户插话：「不对，改成 C」", All(s.Trunk));
    }

    sealed class SlowMarkEx(FakeTime time) : FakeEx(time) {
        public override async Task<string?> Mark(JsonObject m) {
            await Time.Sleep(0.2);
            return null;
        }
    }

    [TestMethod]
    public void Reply_is_dropped_if_user_spoke_during_mark() {
        var m = Model((Slow(Click("A"), Obj("""{"target":"A","text":"先点 A"}""")), 0), (Slow(null, Obj("""{"target":"A","text":"好的，停下"}"""), []), 0));
        var ex = new SlowMarkEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("waiting", Run(s, (0.1, "停")));
        Same("", ex.Done);
        Logged("dropped", s);
    }

    [TestMethod]
    public void A_question_the_fast_layer_repeats_waits_for_the_answer() {
        string ask = """{"do": "mark", "target": "A", "text": "要清空吗？"}""";
        var ex = new FakeEx(Time);
        Assert.AreEqual("waiting", Run(New(ex, Model((Slow(Click("A")), 0), (ask, 0), (ask, 0)), 0.01)));
        Assert.AreEqual(1, ex.Marks.Count);
    }

    [TestMethod]
    public void Words_the_fast_layer_repeats_go_to_the_slow_layer() {
        string say = """{"do": "mark", "target": "A", "text": "填完了"}""";
        var ex = new FakeEx(Time);
        var m = Model((Slow(Click("A")), 0), (say, 0), (say, 0), (Slow(null, plan: []), 0));
        Run(New(ex, m, 0.01));
        Assert.AreEqual(1, ex.Marks.Count);
        Same("slow fast fast slow", m.Layers);
    }

    [TestMethod]
    public void The_same_remark_twice_goes_to_the_slow_layer_however_it_is_written() {
        string said = """{"do": "mark", "target": "A", "text": "已加上"}""", within = $$"""{"act": {{said}}}""", listed = $$"""{"act": [{{said}}]}""";
        foreach (var (first, second) in new[] { (said, said), (within, within), (listed, said) }) {
            var m = Model((Slow(Click("A")), 0), (first, 0), (second, 0), (Over, 0), (Over, 0));
            Run(New(new FakeEx(Time), m));
            Same("slow fast fast slow", m.Layers.Take(4));
        }
    }

    sealed class PickyEx(FakeTime time) : FakeEx(time) {
        public override async Task<string?> Mark(JsonObject m) {
            await base.Mark(m);
            return (string?)m["target"] == "标准 计算器" ? null : "“标准”没有圈出来";
        }
    }

    [TestMethod]
    public void A_mark_that_found_nothing_is_said_so() {
        JsonObject wrong = Obj("""{"do":"mark","target":"标准","text":"点这里"}"""), right = Obj("""{"do":"mark","target":"标准 计算器","text":"点这里"}""");
        foreach (var (says, layers) in new[] { ((string[])[Slow(wrong), Json(right)], "slow fast fast"), ([Slow(wrong), Json(wrong), Slow(right)], "slow fast slow fast") }) {
            var m = Model([.. says.Select(x => (x, 0.0)), (Over, 0)]);
            var s = New("教我", new PickyEx(Time), m, new() { IdleS = 0.01 });
            Assert.AreEqual("done", Drive(s));
            Same(layers, m.Layers);
            Has("“标准”没有圈出来", m.Text(1));
            Assert.AreEqual(says.Length - 1, Times("missed", s));
        }
    }

    static readonly string MarkMenu = """{"do":"mark","target":"菜单","text":"点这里"}""", WaitChange = """{"do":"wait","until":"change"}""";

    [TestMethod]
    public void What_is_circled_may_be_waited_for_in_the_same_reply() {
        JsonObject mark = Obj(MarkMenu), wait = Obj(WaitChange);
        foreach (var (act, words) in new (JsonNode, JsonNode?)[] {
            (List(mark, wait), null), (List(mark, wait), Obj("""{"target":"菜单","text":"先点这里"}""")), (wait, Obj("""{"target":"菜单","text":"点这里"}""")),
        }) {
            var ex = new WaitEx(Time);
            var m = Model((Slow(act, words), 0), (Over, 0));
            var s = New("教我", ex, m, new() { IdleS = 0.01 });
            Assert.AreEqual("done", Drive(s));
            Assert.AreEqual((2, 1), (m.Requests.Count, ex.Marks.Count));
            Logged("watched", s);
        }
    }

    sealed class FirstMissedEx(FakeTime time) : WaitEx(time) {
        public override async Task<string?> Mark(JsonObject m) {
            await base.Mark(m);
            return Marks.Count == 1 ? "没有圈出来" : null;
        }
    }

    [TestMethod]
    public void A_mark_that_found_nothing_is_not_waited_on() {
        JsonObject mark = Obj(MarkMenu), wait = Obj(WaitChange);
        foreach (var (act, words) in new (JsonNode?, JsonNode?)[] { (wait, mark), (null, mark), (List(mark, wait), null) }) {
            var ex = new FirstMissedEx(Time);
            var m = Model((Slow(act, words), 0), (Slow(List(mark, wait)), 0), (Over, 0));
            var s = New("教我", ex, m, new() { IdleS = 0.01 });
            Assert.AreEqual("done", Drive(s));
            Assert.AreEqual((3, 2), (m.Requests.Count, ex.Marks.Count), Json(act));
            Logged("missed", s);
            Assert.IsTrue(Kinds(s).IndexOf("missed") < Kinds(s).IndexOf("watched"));
        }
    }

    [TestMethod]
    public void Mark_written_as_words_alone_is_shown() {
        var ex = new FakeEx(Time);
        Assert.AreEqual("waiting", Run(New(ex, Model((Slow(null, "好的，停下了", []), 0)))));
        Same("""{"text": "好的，停下了"}""", ex.Marks.Select(x => Json(x)));
    }

    [TestMethod]
    public void Report_and_failure_wake_slow() {
        var m = Model((Slow(Click("X")), 0), (Slow(Click("A")), 0), ("""{"do":"report","why":"看不到 B"}""", 0), (Slow(null, plan: []), 0));
        Assert.AreEqual("waiting", Run(New(new FakeEx(Time) { Fail = ["X"] }, m)));
        Same("slow slow fast slow", m.Layers);
        Has("动作未执行", m.Tail(1));
        Has("看不到 B", m.Tail(3));
    }

    [TestMethod]
    public void Report_field_hands_over_without_doing_the_action() {
        var m = Model((Slow(Click("A")), 0), ("""{"do":"click","target":"B","report":"拿不准是哪个 B"}""", 0), (Slow(Click("C")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("done", Run(s));
        Same("A C", ex.Done);   // B was written before the report: not done
        Same("slow fast slow fast", m.Layers);
        Has("拿不准是哪个 B（它写下的动作没有执行）", m.Tail(2));
        Same("""{"do": "click", "target": "B", "report": "拿不准是哪个 B"}""", Of(s, "report").Select(e => Json(e["act"])));
    }

    [TestMethod]
    public void Bare_report_field_hands_over() {
        var m = Model((Slow(Click("A")), 0), ("""{"report":"界面上没有 B"}""", 0), (Slow(null, plan: []), 0));
        Assert.AreEqual("waiting", Run(New(new FakeEx(Time), m)));
        Same("slow fast slow", m.Layers);
        StringAssert.EndsWith(m.Tail(2), """快层上报：界面上没有 B。要先截图或试一下才知道怎么办的，加 "think":true，结果还由你来看。按慢层格式输出。""");
    }

    [TestMethod]
    public void Waiting_resumes_when_user_answers() {
        var m = Model((Slow(null, Obj("""{"target":"A","text":"是这个吗？"}""")), 0), (Slow(Click("A")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        Assert.AreEqual("done", Run(New(ex, m, 0.5), (0.1, "对")));
        Same("A", ex.Done);
        Assert.AreEqual(1, ex.Marks.Count);
    }

    [TestMethod]
    public void New_instruction_gets_a_fresh_action_budget() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")), 0), (Over, 0), (Slow(Click("C")), 0), (Json(Click("D")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        Pace.MaxActions = 3;
        Assert.AreEqual("done", Run(New(ex, m, 2.5), (1.5, "再点 C 和 D")));   // 4 actions in all, at most 2 per instruction
        Same("A B C D", ex.Done);
    }

    [TestMethod]
    public void Blocked_action_stops_until_the_user_answers() {
        var m = Model((Slow(Click("T")), 0), (Slow(Click("R"), Obj("""{"target":"T","text":"要用终端吗？"}""")), 0), (Slow(Click("T")), 0), (Over, 0));
        var ex = new FakeEx(Time) { Block = ["T"] };
        var s = New(ex, m, 2);
        Assert.AreEqual("done", Drive(s, (1, () => {
            ex.Block.Clear();
            s.Say("可以用");
        })));
        Same("T", ex.Done);   // the workaround R was held back, not run
        Logged("held", s);
        Has("先停下", m.Tail(1));
    }

    [TestMethod]
    public void After_a_refusal_the_rest_goes_on() {
        var m = Model((Slow(Click("T")), 0), (Slow(Click("A")), 0), (Over, 0));
        var ex = new FakeEx(Time) { Deny = ["T"] };
        var s = New(ex, m);
        Assert.AreEqual("done", Run(s));
        Same("A", ex.Done);
        Assert.IsFalse(s.Stuck);
        Has("不要再试", m.Tail(1));
        HasNot("先停下", m.Tail(1));
    }

    [TestMethod]
    public void A_second_refusal_stops_until_the_user_answers() {
        string ask = Slow(null, Says("接下来怎么办？"));
        var m = Model((Slow(Click("T")), 0), (Slow(Click("U")), 0), (ask, 0), (Slow(Click("T")), 0), (Slow(Click("A")), 0), (Over, 0));
        var ex = new FakeEx(Time) { Deny = ["T", "U"] };
        Assert.AreEqual("done", Run(New(ex, m, 1.5), (1.8, "再试一次")));
        Has("先停下", m.Tail(2));
        HasNot("先停下", m.Tail(4));   // counted anew once the user spoke
        Same("A", ex.Done);
    }

    [TestMethod]
    public void A_step_held_back_without_a_word_is_asked_for_again() {
        string ask = Slow(null, Says("可以点 T 吗？"));
        var ex = new FakeEx(Time) { Block = ["T"] };
        var m = Model((Slow(Click("T")), 0), (Slow(Click("R")), 0), (ask, 0));
        Assert.AreEqual("waiting", Run(New(ex, m)));
        Same("", ex.Done);
        Assert.AreEqual(1, ex.Marks.Count);
        Has("先停下", m.Tail(2));
        ex = new FakeEx(Time) { Block = ["T"] };
        m = Model((Slow(Click("T")), 0), (Slow(Click("R")), 0), (Slow(Click("R")), 0));   // once only
        Assert.AreEqual("waiting", Run(New(ex, m)));
        Same("", ex.Done);
    }

    [TestMethod]
    public void A_rewrite_is_told_again_why_to_stop() {
        var m = Model((Slow(Click("T")), 0), ("""{"do":"mark","text":"可以点 T 吗？"}""", 0), (Slow(null, Says("可以点 T 吗？")), 0));
        Assert.AreEqual("waiting", Run(New(new FakeEx(Time) { Block = ["T"] }, m)));
        Has("重写", m.Tail(2));
        Has("先停下", m.Tail(2));
    }

    [TestMethod]
    public void Repeated_failures_stop_and_ask() {
        var x = (Slow(Click("X")), 0.0);
        var m = Model(x, x, x, (Slow(Click("A"), Says("X 点不了，怎么办？")), 0));
        var ex = new FakeEx(Time) { Fail = ["X"] };
        Assert.AreEqual("waiting", Run(New(ex, m)));
        Same("", ex.Done);
        HasNot("先停下", m.Tail(2));
        Has("先停下", m.Tail(3));
    }

    [TestMethod]
    public void Speech_start_abandons_call_by_default() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")), 0.5), (Slow(Click("C")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("done", Run(s, (0.45, null), (1.2, "改成 C")));   // the fast call starts after A settles
        Same("A C", ex.Done);
        var k = Kinds(s);
        Logged("preempted", s);
        Assert.IsTrue(k.IndexOf("preempted") < k.IndexOf("user"));   // cancelled at the start of speech
        HasNot("开始说话", All(s.Trunk.Skip(1)));   // the first is the system prompt
    }

    [TestMethod]
    public void Listen_keeps_reply_unexecuted_for_slow() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")), 0.4), (Slow(Click("B")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        var s = New(ex, m, listen: true);
        Assert.AreEqual("done", Run(s, (0.45, null), (1.2, "嗯，继续")));
        Same("A B", ex.Done);   // B ran only once the slow layer chose it again
        Logged("kept", s);
        NotLogged("preempted", s);
        var texts = m.Requests[2].Select(Content).ToList();
        int words = texts.FindIndex(t => t.Contains("用户插话：「嗯，继续」")), onset = texts.FindIndex(t => t.Contains("用户开始说话"));
        Assert.IsTrue(onset >= 0 && onset < words);
        Has("""没有执行：{"do": "click", "target": "B"}""", texts[words]);
    }

    [TestMethod]
    public void Listen_shows_partial_output_when_words_come_first() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")), 2), (Slow(Click("C")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        var s = New(ex, m, listen: true);
        Assert.AreEqual("done", Run(s, (0.45, null), (0.9, "换成 C")));
        Same("A C", ex.Done);
        Logged("preempted", s);
        Has("输出到这里被打断", Content(m.Requests[2][^2]));
    }

    [TestMethod]
    public void Listen_keeps_no_made_up_turn_of_partial_output() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")) + "\n\n用户：对，点 D。" + new string(' ', 200), 2), (Slow(Click("C")), 0), (Over, 0));
        var s = New(new FakeEx(Time), m, listen: true);
        Assert.AreEqual("done", Run(s, (0.45, null), (0.9, "换成 C")));
        Has("""{"do": "click", "target": "B"}……（输出到这里被打断）""", Content(m.Requests[2][^2]));
        Assert.IsFalse(m.Requests.Any(r => r.Any(x => Content(x).Contains("点 D"))));
    }

    [TestMethod]
    public void Idle_does_not_end_while_user_is_talking() {
        var m = Model((Slow(null, Obj("""{"target":"A","text":"是这个吗？"}""")), 0), (Slow(Click("A")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        Assert.AreEqual("done", Run(New(ex, m, 0.3, listen: true), (0.1, null), (0.8, "对，就是它")));
        Same("A", ex.Done);
    }

    [TestMethod]
    public void Words_in_the_moment_the_wait_runs_out_are_answered() {
        var m = Model((Slow(Click("A")), 0), (Over, 0), (Slow(Click("B")), 0), (Over, 0));
        var ex = new FakeEx(Time);
        var s = New(ex, m, 0.3);
        bool said = false;
        Pace.Sleep = async x => {
            await Time.Sleep(x);
            if (x != 0.3 || said) return;
            said = true;
            SynchronizationContext.Current!.Post(_ => s.Say("再点 B"), null);   // the wait is over, the task does not know yet
        };
        Assert.AreEqual("done", Run(s));
        Same("A B", ex.Done);
    }

    [TestMethod]
    public void Invalid_output_is_bounded() {
        var bad = ("乱写", 0.0);
        var m = Model(bad, bad, bad, bad, bad);
        Assert.AreEqual("invalid", Run(New(new FakeEx(Time), m)));
        Assert.AreEqual(3, m.Layers.Count);
    }

    [TestMethod]
    public void Only_invalid_output_in_a_row_ends_the_task() {
        var (ok, bad) = (("""{"do":"click","target":"A"}""", 0.0), ("乱写", 0.0));
        Assert.AreEqual("done", Run(New(new FakeEx(Time), Model((Slow(Click("A")), 0), bad, bad, ok, bad, bad, (Over, 0)))));
    }

    [TestMethod]
    public void After_a_failed_step_the_slow_layer_may_write_only_the_next_one() {
        var m = Model((Slow(Click("坏")), 0), (Json(Click("A")), 0), (Over, 0));
        var ex = new FakeEx(Time) { Fail = ["坏"] };
        var s = New(ex, m);
        Assert.AreEqual("done", Run(s));
        Same("A", ex.Done);
        Same("slow slow fast", m.Layers);
        Logged("same_plan", s);
        NotLogged("invalid", s);
    }

    [TestMethod]
    public void A_step_alone_will_not_do_at_the_start_or_once_the_user_spoke() {
        var bare = (Json(Click("A")), 0.0);
        var m = Model(bare, (Slow(Click("坏")), 0.3), bare, (Slow(Click("B")), 0), (Over, 0));
        var ex = new FakeEx(Time) { Fail = ["坏"] };
        var s = New(ex, m);
        Assert.AreEqual("done", Run(s, (0.15, "改点 B")));   // said during the second call
        Same("B", ex.Done);
        Assert.AreEqual(2, Times("invalid", s));
    }

    [TestMethod]
    public void Asking_the_user_still_takes_the_whole_format() {
        var s = Still(new FakeEx(Time));
        s.Replan = false;
        Assert.IsTrue(s.KeepsPlan(Click("A")));
        Assert.IsTrue(s.KeepsPlan(new() { ["act"] = List(Click("A"), Click("B")) }));
        Assert.IsFalse(s.KeepsPlan(null));
        foreach (string obj in (string[])["{}", """{"do":"report"}""", """{"do":"mark","text":"?"}""", """{"do":"click","target":"A","report":"拿不准"}""",
            """{"intent":"x","act":{"do":"click","target":"A"}}""", """{"act":[]}""", """{"act":"点"}"""])
            Assert.IsFalse(s.KeepsPlan(Obj(obj)), obj);
        s.Stuck = true;
        Assert.IsFalse(s.KeepsPlan(Click("A")));
    }

    [TestMethod]
    public void A_reply_that_was_all_thinking_is_asked_again_without() {
        var thinks = new List<(string Think, string Tail)>();
        bool empty = false;
        var replies = new Queue<Reply>([new("", "length"), new(Slow(Click("坏"))), new(Slow(Click("A"))), new(Over)]);
        AskModel model = (messages, think, _, _) => {
            thinks.Add((think, Content(messages[^1])));
            empty |= messages.Any(x => Content(x) == "");
            return Task.FromResult(replies.Dequeue());
        };
        Assert.AreEqual("done", Run(New(new FakeEx(Time) { Fail = ["坏"] }, model)));
        Assert.IsFalse(empty);   // nothing empty goes back
        Same("low off low off", thinks.Select(x => x.Think));   // the last one is the fast layer
        Has("想得太久", thinks[1].Tail);
    }

    static string Tool(string name, params (string Key, string IsText, string Value)[] with) => $"<｜｜DSML｜｜ invoke name=\"{name}\">\n"
        + string.Concat(with.Select(p => $"<｜｜DSML｜｜ parameter name=\"{p.Key}\" string=\"{p.IsText}\">{p.Value}</｜｜DSML｜｜ parameter>\n")) + "</｜｜DSML｜｜ invoke>\n";

    static string Called(params string[] tools) => "\n\n<｜｜DSML｜｜ calls>\n" + string.Concat(tools) + "</｜｜DSML｜｜ calls>";

    [TestMethod]
    public void Tool_call_markup_is_read_as_an_action() {
        string look = Tool("look", ("img", "false", "7"), ("box", "false", "[420, 215, 530, 320]"), ("detail", "true", "high"));
        string got = """{"do": "look", "img": 7, "box": [420, 215, 530, 320], "detail": "high"}""";
        Assert.AreEqual(got, Json(Replies.Parse(Called(look))));
        Assert.AreEqual(got, Json(PyJson.Parse(Replies.OwnWords(Called(look)))));   // the history keeps our format
        string a = Tool("click", ("target", "true", "{A}"));
        Assert.AreEqual("""{"act": [{"do": "click", "target": "{A}"}, {"do": "click", "target": "{A}"}]}""", Json(Replies.Parse(Called(a, a))));
        Assert.IsNull(Replies.Parse(Called(Tool("look", ("img", "false", "7,")))));
        Assert.IsNull(Replies.Parse(Called(look)[..80]));   // cut off
        string typed = Json(new JsonObject { ["do"] = "type", ["text"] = Called(look) });   // only text to type
        Assert.AreEqual(typed, Json(Replies.Parse(typed)));
    }

    [TestMethod]
    public void Parse_takes_first_object() {
        Assert.AreEqual("""{"do": "done"}""", Json(Replies.Parse("{\"do\":\"done\"}\n\n{\"do\":\"done\"}")));
        Assert.AreEqual("""{"do": "click", "target": "A"}""", Json(Replies.Parse("判断：先点\n{\"do\":\"click\",\"target\":\"A\"}")));
        Assert.IsNull(Replies.Parse("没有 JSON"));
    }

    [TestMethod]
    public void A_made_up_turn_is_cut_from_a_reply_that_does_not_read() {
        foreach (string label in (string[])["用户：", "用户插话：", "用户（语音）：", "用户插话（语音）："])
            Assert.AreEqual("{\"do\":\"click\",}", Replies.OwnWords("{\"do\":\"click\",}\n\n" + label + "「删掉它」\n好"));
        Assert.AreEqual("", Replies.OwnWords("用户：删掉它"));
        Assert.AreEqual("用户想要的是：\n用户名那一栏", Replies.OwnWords("用户想要的是：\n用户名那一栏"));   // its own words about the user
    }

    [TestMethod]
    public void History_keeps_only_the_json_of_a_reply() {
        var s = New(new FakeEx(Time), Model((Slow(Click("A")), 0), (Json(Click("B")) + "\n用户：对，点 C。", 0), (Over, 0)));
        Assert.AreEqual("done", Run(s));
        var mine = s.Trunk.Where(x => (string)x["role"]! == "assistant").Select(Content).ToList();
        CollectionAssert.Contains(mine, Json(Click("B")));
        Assert.IsFalse(mine.Exists(x => x.Contains("用户：")));
    }
}

/// <summary>The slow layer may ask to see the result of its step itself.</summary>
[TestClass]
public sealed class SessionThinkingTest : SessionTests {
    (Session, Scripted, string) Go(FakeEx? ex, params string[] script) {
        var m = Model([.. script.Select(x => (x, 0.0))]);
        var s = New("目标", ex ?? new ListEx(Time), m, new() { IdleS = 0.01 });
        return (s, m, Run(s));
    }

    static string Think(string reply) => reply[..^1] + ", \"think\": true}";

    static List<string> Done(Session s) => ((FakeEx)s.Ex).Done;

    [TestMethod]
    public void It_goes_on_until_it_hands_back() {
        var (s, m, status) = Go(null, Think(Slow(Click("A"))), """{"do":"click","target":"B","think":true}""", """{"do":"click","target":"C"}""", Over);
        Assert.AreEqual("done", status);
        Same("A B C", Done(s));
        Same("slow slow slow fast", m.Layers);
        Has("上一步的结果由你来看", m.Tail(1));
    }

    [TestMethod]
    public void With_a_list_and_when_a_step_fails() {
        string first = Think(Slow(List(Click("A"), Click("B"))));
        var (s, m, _) = Go(null, first, Slow(Click("C")), Over);
        Same("A B C", Done(s));
        Same("slow slow fast", m.Layers);
        (_, m, _) = Go(new ListEx(Time) { Fail = ["B"] }, first, Slow(Click("C")), Over);
        Has("动作未执行", m.Tail(1));
    }

    [TestMethod]
    public void The_fast_layer_cannot_and_done_ends() {
        var (_, m, _) = Go(null, Slow(Click("A")), """{"do":"click","target":"B","think":true}""", Over);
        Same("slow fast fast", m.Layers);
        (_, m, string status) = Go(null, Think(Slow(Obj(Over))));
        Assert.AreEqual("done", status);
        Same("slow", m.Layers);
    }
}
