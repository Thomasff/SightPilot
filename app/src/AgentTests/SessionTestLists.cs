using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>Several steps in one reply.</summary>
[TestClass]
public sealed class SessionTestLists : SessionTests {
    static readonly (string, double) Done = (Over, 0);
    (Session S, Scripted Model, string Status) Go(Executor ex, JsonNode? first, params (string, double)[] rest) => Go(ex, first, rest, []);

    (Session S, Scripted Model, string Status) Go(Executor ex, JsonNode? first, (string, double)[] rest, (double, string?)[] timed, bool listen = false) {
        var model = Model([(Slow(first), 0), .. rest]);
        var s = New("目标", ex, model, new() { IdleS = 0.01, Listen = listen });
        return (s, model, Run(s, timed));
    }

    static string LastResult(Session s) => Content(s.Trunk.FindLast(m => (string)m["role"]! == "user" && Content(m).Contains("第 1 步"))!);

    [TestMethod]
    public void Both_layers_do_a_list_with_one_result() {
        var ex = new ListEx(Time);
        string fast = """{"act": [{"do": "click", "target": "C"}, {"do": "click", "target": "D"}], "say": "继续", "step": 2}""";
        var (s, model, status) = Go(ex, List(Click("A"), Click("B")), (fast, 0), Done);
        Assert.AreEqual("done", status);
        Same("A B C D", ex.Done);
        Same("slow fast fast", model.Layers);
        Assert.AreEqual((4, 2, 2), (s.Actions, s.Step, ex.Ended));
        string said = LastResult(s);
        Has("第 1 步已执行", said);
        Has("第 2 步已执行", said);
        Assert.AreEqual(2, said.Split("当前界面").Length);
    }

    [TestMethod]
    public void A_failed_step_leaves_the_rest_to_the_slow_layer() {
        var ex = new ListEx(Time) { Fail = ["B"] };
        var (s, model, _) = Go(ex, List(Click("A"), Click("B"), Click("C"), Click("D")), (Slow(), 0));
        Same("A", ex.Done);
        Same("slow slow", model.Layers);
        Assert.AreEqual(1, s.Fails);
        Has("第 2 步未执行", LastResult(s));
        Has("第 3–4 步未执行：第 2 步没做成", LastResult(s));
    }

    [TestMethod]
    public void The_same_thing_failing_twice_is_told_and_three_times_stops() {
        var ex = new ListEx(Time) { Fail = ["确定按钮", "工具栏的确定按钮", "取消"] };
        var (s, model, _) = Go(ex, Click("确定按钮"), (Slow(Obj("""{"do":"look"}""")), 0), (Slow(Click("工具栏的确定按钮")), 0), (Slow(Click("取消")), 0),
            (Slow(Click("确定按钮")), 0), (Slow(), 0));
        HasNot("换一条路", model.Tail(1));
        Has("换一条路", model.Tail(3));   // looking in between is no progress, another wording the same thing
        HasNot("先停下", model.Tail(4));   // the third in a row, but on something else
        Has("先停下", model.Tail(5));
        Assert.IsTrue(s.Stuck);
    }

    /// <summary>Its actions take a while.</summary>
    sealed class SlowEx(FakeTime time, double takes) : ListEx(time) {
        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            await Time.Sleep(takes);
            return await base.Act(a, words);
        }
    }

    [TestMethod]
    public void Only_what_changes_the_screen_is_waited_for() {
        long Waited(JsonNode act, double takes = 0, params string[] fail) {
            var (s, _, _) = Go(new SlowEx(Time, takes) { Fail = [.. fail] }, act, Done, (Slow(), 0));
            int acted = Kinds(s).IndexOf("acted");
            return (long)s.Log[Kinds(s).IndexOf("call", acted)]["t"]! - (long)s.Log[acted]["t"]!;
        }
        foreach (string read in (string[])["look", "windows", "read", "list", "search"]) Assert.IsTrue(Waited(new JsonObject { ["do"] = read }) < 100, read);
        Assert.IsTrue(Waited(Click("A")) >= Pace.FirstMs);
        Assert.IsTrue(Waited(Obj("""{"do":"look"}"""), 1) >= Pace.FirstMs, "the user may have been asked");
        Assert.IsTrue(Waited(Obj("""{"do":"look","target":"B"}"""), 0, "B") >= Pace.FirstMs, "a new window may have come up");
        Assert.IsTrue(Waited(List(Click("A"), Obj("""{"do":"look","img":1,"box":[0,0,9,9]}"""))) >= Pace.FirstMs, "the click before the cut");
    }

    /// <summary>Its view changes at every look for a while, and takes some time to read.</summary>
    sealed class RestlessEx(FakeTime time, double lasts, double takes = 0) : ListEx(time) {
        double? since;
        public int Views;
        public bool Slow;
        public override bool LongSettle => Slow;
        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            (since, Views) = (Time.Now, 0);
            return await base.Act(a, words);
        }
        public override async Task<string> View() {
            if (since is null) return "界面";
            await Time.Sleep(takes);
            Views++;
            return Time.Now - since < lasts ? $"界面 {Views}" : "界面";
        }
    }

    [TestMethod]
    public void A_screen_that_does_not_rest_is_not_waited_for_long() {
        (double Took, string Told, int Views) Go(RestlessEx ex) {
            Pace.SettleMs = 150;
            var (s, m, _) = this.Go(ex, Click("A"), Done);
            int acted = Kinds(s).IndexOf("acted");
            return ((long)s.Log[Kinds(s).IndexOf("call", acted)]["t"]! - (long)s.Log[acted]["t"]!, Content(m.Requests[1][^2]), ex.Views);
        }
        var (took, told, _) = Go(new(Time, 100));
        Assert.IsTrue(took is >= 1500 and < 1800, $"{took}");
        Has("界面还在变", told);
        (took, told, _) = Go(new(Time, 100) { Slow = true });   // a window just opened, or a picture to be taken
        Assert.IsTrue(took is >= 3000 and < 3300, $"{took}");
        Has("界面还在变", told);
        (took, _, int views) = Go(new(Time, 100, 0.7));   // slow to read: compared three times all the same
        Assert.IsTrue(took < 3300 && views >= 4, $"{took}, {views}");
        (took, told, _) = Go(new(Time, 0.8));
        Assert.IsTrue(took < 1300, $"{took}");
        HasNot("界面还在变", told);
    }

    [TestMethod]
    public void A_window_that_comes_up_as_it_looks_may_draw_itself() {
        var (s, _, _) = Go(new RestlessEx(Time, 0.8) { Slow = true }, Obj("""{"do":"look"}"""), Done);
        int acted = Kinds(s).IndexOf("acted");
        Assert.IsTrue((long)s.Log[Kinds(s).IndexOf("call", acted)]["t"]! - (long)s.Log[acted]["t"]! > 800);
    }

    [TestMethod]
    public void Looking_again_and_again() {
        var look = Obj("""{"do":"look"}""");
        var (_, model, _) = Go(new ListEx(Time), look, (Json(look), 0), (Json(look), 0), (Slow(Click("A")), 0), (Json(look), 0), Done);
        Same("slow fast fast slow fast fast", model.Layers);
        Has("连续看了 3 次图", model.Tail(3));
        var (s, _, _) = Go(new ListEx(Time), look, [.. Enumerable.Repeat((Slow(look), 0.0), 20)]);
        Assert.AreEqual((true, 8), (s.Stuck, s.Looks));
    }

    [TestMethod]
    public void A_blocked_step_still_stops_until_the_user_answers() {
        var ex = new ListEx(Time) { Block = ["B"] };
        var (s, _, _) = Go(ex, List(Click("A"), Click("B"), Click("C")), (Slow(List(Click("X"), Click("Y")), Says("可以点 B 吗？")), 0));
        Assert.IsTrue(s.Stuck);
        Same("A", ex.Done);
    }

    [TestMethod]
    public void A_new_window_cuts_the_list() {
        var ex = new ListEx(Time) { PopupAfter = 1 };
        var (s, model, _) = Go(ex, List(Click("A"), Click("B")), (Slow(), 0));
        Same("A", ex.Done);
        Same("slow slow", model.Layers);
        Assert.AreEqual(0, s.Fails);
        Has("第 2 步未执行：弹出了新窗口“保存”", LastResult(s));
    }

    [TestMethod]
    public void Too_long_and_what_may_not_be_in_a_list() {
        var ex = new ListEx(Time);
        var (s, _, _) = Go(ex, List([.. Enumerable.Range(0, 12).Select(i => Click(i.ToString()))]), (Slow(), 0));
        Same("0 1 2 3 4 5 6 7 8 9", ex.Done);
        Assert.AreEqual(10, ex.Begun[0].Split(' ').Length);
        Has("第 11–12 步未执行：超过一次最多 10 步", LastResult(s));
        ex = new ListEx(Time);
        (s, _, _) = Go(ex, List(Click("A"), Obj("""{"do":"look"}"""), Click("B")), (Slow(), 0));
        Same("A", ex.Done);
        CollectionAssert.AreEqual(new[] { "click" }, ex.Begun);
        Has("look 不能放在列表里", LastResult(s));
    }

    [TestMethod]
    public void A_check_written_as_a_last_step_goes_to_the_step_before() {
        string good = Slow(List(Click("A"), Click("B"), Obj("""{"do":"check"}""")));
        foreach (string raw in (string[])[good, good.Replace("""{"do": "check"}""", """{"do":"check":true}"""), good.Replace("""{"do": "check"}""", """{"check":true}""")]) {
            var ex = new ListEx(Time);
            Assert.AreEqual("done", Run(New("目标", ex, Model((raw, 0), Done), new() { IdleS = 0.01 })));
            Same("A B", ex.Done);
            Same("- true", ex.Checks);
        }
    }

    [TestMethod]
    public void A_check_beside_the_steps_goes_to_the_last_one() {
        foreach (var (steps, checks) in new (JsonNode, string)[] { (List(Click("A"), Click("B")), "- {\"img\": 1}"), (Click("A"), "{\"img\": 1}"),
            (List(Click("A"), Obj("""{"do":"click","target":"B","check":"low"}""")), "- \"low\"") }) {
            var ex = new ListEx(Time);
            var reply = Obj(Slow(steps));
            reply["check"] = Obj("""{"img":1}""");
            Assert.AreEqual("done", Run(New("目标", ex, Model((Json(reply), 0), Done), new() { IdleS = 0.01 })));
            Same(checks, ex.Checks);
        }
    }

    [TestMethod]
    public void A_look_shows_what_its_check_names() {
        foreach (var (look, becomes) in new[] {
            ("""{"do":"look","check":{"img":2,"box":[0,0,9,9],"detail":"low"}}""", """{"do": "look", "img": 2, "box": [0, 0, 9, 9], "detail": "low"}"""),
            ("""{"do":"look","detail":"high","check":{"img":2,"detail":"low"}}""", """{"do": "look", "detail": "high", "img": 2}"""),
            ("""{"do":"look","check":"low"}""", """{"do": "look", "detail": "low"}"""),
            ("""{"do":"look","check":true}""", """{"do": "look"}"""),
            ("""{"do":"look","img":3,"check":{"img":2,"box":[0,0,9,9]}}""", """{"do": "look", "img": 3}"""),   // its own come first
            ("""{"do":"look","screen":true,"check":{"img":2}}""", """{"do": "look", "screen": true}"""),
            ("""{"do":"click","target":"A","check":"low"}""", """{"do": "click", "target": "A", "check": "low"}"""),
        }) {
            foreach (string reply in (string[])[look, $$"""{"act":{{look}}}""", $$"""{"act":[{{look}}]}"""]) {   // the fast layer writes any of these
                var said = Obj(reply);
                Replies.FoldCheck(said);
                Assert.AreEqual(becomes, Json(Replies.StepsOf(said["act"])?[0] ?? said));
            }
        }
        var ex = new ListEx(Time);
        Go(ex, List(Click("A"), Click("B"), Obj("""{"do":"look","check":{"img":1,"detail":"low"}}""")), Done);
        Same("- {\"img\": 1, \"detail\": \"low\"}", ex.Checks);
    }

    [TestMethod]
    public void The_action_budget_holds_inside_a_list() {
        Pace.MaxActions = 2;
        var ex = new ListEx(Time);
        var (_, _, status) = Go(ex, List(Click("A"), Click("B"), Click("C")));
        Same("A B", ex.Done);
        Assert.AreEqual("limit", status);
    }

    [TestMethod]
    public void The_user_speaking_stops_the_steps_left() {
        foreach (bool listen in (bool[])[false, true]) {
            var ex = new ListEx(Time);
            var (s, model, _) = Go(ex, List(Click("A"), Obj("""{"do":"wait","s":1}"""), Click("B")), [(Slow(), 0)], [(0.3, null), (0.5, "不要 B")], listen);
            Same("A", ex.Done);
            Same("slow slow", model.Layers);
            Has("第 1 步已执行", s.Trunk.Select(Content).First(x => x.Contains("第 3 步未执行：用户开始说话")));
        }
    }

    [TestMethod]
    public void Wait_alone_and_a_bad_one() {
        var ex = new ListEx(Time);
        var (s, _, status) = Go(ex, Obj("""{"do":"wait","s":0.2}"""), Done);
        Assert.AreEqual(("done", 0), (status, s.Actions));
        CollectionAssert.AreEqual(new[] { "wait" }, ex.Begun);
        Assert.IsTrue((long)Of(s, "waited").First()["ms"]! >= 200);
        foreach (string bad in (string[])["0", "\"1\"", "true", "99", "null"]) {
            (s, _, _) = Go(new ListEx(Time), Obj($$"""{"do":"wait","s":{{bad}}}"""), (Slow(), 0));
            Has("第 1 步未执行", LastResult(s));
        }
    }

    [TestMethod]
    public void A_check_moves_to_the_last_step() {
        var ex = new ListEx(Time);
        Go(ex, List(Obj("""{"do":"click","target":"A","check":"low"}"""), Click("B")), Done);
        Same("- \"low\"", ex.Checks);
    }

    [TestMethod]
    public void A_check_is_not_lost_when_a_wait_comes_last() {
        foreach (var steps in new[] { List(Obj("""{"do":"click","target":"A","check":true}"""), Obj("""{"do":"wait","s":0.1}""")),
            List(Click("A"), Obj("""{"do":"wait","s":0.1}"""), Obj("""{"do":"look"}""")) }) {
            var ex = new SessionAheadTest.TypeEx(Time);
            var (s, _, _) = Go(ex, steps, Done);
            Same("A", ex.Done);
            Assert.AreEqual(1, ex.Checks2);
            Has("秒。附图", LastResult(s));   // the picture is of after the wait
        }
    }

    [TestMethod]
    public void A_look_at_the_end_is_a_check() {
        ListEx ex;
        foreach (var (look, check) in new[] { ("""{"do":"look","detail":"high"}""", "\"high\""), ("""{"do":"look"}""", "true") }) {
            ex = new ListEx(Time);
            var (_, model, _) = Go(ex, List(Click("A"), Click("B"), Obj(look)), Done);
            Same("A B", ex.Done);
            Same("- " + check, ex.Checks);
            Same("slow fast", model.Layers);
        }
        foreach (string part in (string[])[""" "img": 1, "box": [0, 0, 9, 9] """, """ "img": 1, "detail": "low" """]) {
            ex = new ListEx(Time);
            var (s, _, _) = Go(ex, List(Click("A"), Click("B"), Obj($$"""{"do":"look",{{part}}}""")), Done);
            Same("- {" + part.Trim() + "}", ex.Checks);
            NotLogged("cut", s);
            ex = new ListEx(Time);
            Assert.AreEqual("done", Run(New("目标", ex, Model((Slow(List(Click("A"), Click("B"), Obj($$"""{"do":"check",{{part}}}"""))), 0), Done), new() { IdleS = 0.01 })));
            Same("- {" + part.Trim() + "}", ex.Checks);
        }
    }

    [TestMethod]
    public void Report_in_or_beside_a_list_does_none_of_it() {
        foreach (string obj in (string[])["""{"act": [{"do":"click","target":"B"}, {"do":"click","target":"C"}], "report": "拿不准"}""",
            """{"act": [{"do":"click","target":"B"}, {"do":"click","target":"C","report":"拿不准"}]}"""]) {
            var ex = new ListEx(Time);
            var (_, model, _) = Go(ex, Click("A"), (obj, 0), (Slow(), 0));
            Same("A", ex.Done);
            Assert.AreEqual("slow", model.Layers[^1]);
            Has("没有执行", model.Tail(model.Requests.Count - 1));
        }
    }

    [TestMethod]
    public void One_step_list_is_a_plain_action_and_an_empty_one_waits() {
        var ex = new ListEx(Time);
        Assert.AreEqual("done", Go(ex, List(Click("A")), Done).Status);
        Assert.AreEqual(0, ex.Begun.Count);
        Assert.AreEqual("waiting", Go(new ListEx(Time), List()).Status);
    }

    [TestMethod]
    public void Told_only_to_executors_that_take_lists() {
        Has("动作列表", Content(Still(new ListEx(Time)).Trunk[0]));
        HasNot("动作列表", Content(Still(new FakeEx(Time)).Trunk[0]));
    }
}
