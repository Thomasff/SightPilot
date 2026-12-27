using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>The user's own hands. A fast call runs from about 0.32 s (after the first action settles) to 0.72 s.</summary>
[TestClass]
public sealed class SessionTestTakeover : SessionTests {
    public SessionTestTakeover() => Pace.QuietS = 0.2;

    static readonly (string, double) A = (Slow(Click("A")), 0), B = (Json(Click("B")), 0.4), C = (Slow(Click("C")), 0), Done = (Over, 0);

    [TestMethod]
    public void Accidental_touch_carries_on_with_the_held_reply() {
        var m = Model(A, B, Done);
        var ex = new FakeEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("done", Drive(s, (0.45, () => s.Grab())));
        Same("A B", ex.Done);
        Same("slow fast fast", m.Layers);   // no call repeated
        Same("false", Of(s, "resume").Select(e => Json(e["changed"])));
    }

    [TestMethod]
    public void Changed_view_waits_for_go_then_slow_hears_what_the_user_did() {
        var m = Model(A, B, C, Done);
        var ex = new UserEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("done", Drive(s, (0.45, () => {
            s.Grab("单击“C”");
            s.Grab("打字");
            s.Grab("打字");
            ex.Extra = "，C 改了";
        }), (1.2, s.GoOn)));
        Same("A C", ex.Done);   // B, asked for before the user acted, never ran
        Same("slow fast slow fast", m.Layers);
        Logged("awaiting", s);
        Assert.IsTrue(At(s, "resume") > 1150);   // not before go
        StringAssert.StartsWith(Content(m.Requests[2][^2]), "你原本要做的下一步，没有执行：{\"do\": \"click\", \"target\": \"B\"}\n用户自己操作了一段：单击“C”，打字×2。");
        Has("用户自己操作过", m.Tail(2));
    }

    /// <summary>The later act counts: what they do right after saying go on, before it is heeded, takes the computer back.</summary>
    [TestMethod]
    public void Taken_over_again_right_after_go() {
        foreach (var again in (Action<Session>[])[s => s.Grab("打字"), s => s.Compose(true)]) {
            var ex = new UserEx(Time);
            var s = New(ex, Model(A, B, C, Done));
            List<string> seen = [];
            Assert.AreEqual("done", Drive(s, (0.45, () => {
                s.Grab("单击“C”");
                ex.Extra = "，C 改了";
            }), (1.2, () => {
                s.GoOn();
                again(s);
            }), (2.2, () => seen = [.. ex.Done]), (2.2, s.GoOn)));
            Same("A", seen);
            Same("A C", ex.Done);
        }
    }

    [TestMethod]
    public void Taken_over_again_right_after_words() {
        // What they changed waits for leave; a draft, with nothing changed, only for its end.
        foreach (var (again, letGo) in new (Action<Session, UserEx>, Action<Session>)[] {
            ((s, _) => s.Grab("打字"), s => s.GoOn()),
            ((s, ex) => {
                s.Compose(true);
                ex.Extra = "";
            }, s => s.Compose(false)),
        }) {
            var m = Model(A, B, C, Done);
            var ex = new UserEx(Time);
            var s = New(ex, m);
            List<string> seen = [];
            Assert.AreEqual("done", Drive(s, (0.45, () => {
                s.Grab("单击“C”");
                ex.Extra = "，C 改了";
            }), (1.2, () => {
                s.Say("改点 C");
                again(s, ex);
            }), (2.2, () => seen = [.. ex.Done]), (2.2, () => letGo(s))));
            Same("A", seen);
            Same("A C", ex.Done);
            Assert.AreEqual(1, Times("resume", s));
            Has("改点 C", m.Text(2));
        }
    }

    [TestMethod]
    public void Taken_over_again_while_it_looks() {
        var m = Model(A, B, C, Done);
        var ex = new UserEx(Time);
        var s = New(ex, m);
        List<string> seen = [];
        // Looks from about 1.25 to 1.55 s, and sees what it knew.
        Assert.AreEqual("done", Drive(s, (0.45, () => {
            ex.Delay = 0.3;
            s.Grab("单击“C”");
        }), (0.5, () => ex.Extra = "，C 改了"), (1.2, () => ex.Extra = ""), (1.2, s.GoOn), (1.4, () => {
            s.Grab("打字");
            ex.Extra = "，D 改了";
        }), (2.8, () => seen = [.. ex.Done]), (2.8, s.GoOn)));
        Same("A", seen);
        Same("A C", ex.Done);
        Assert.AreEqual(1, Times("resume", s));   // it is not shown as working in between
        Has("用户自己操作了一段：单击“C”，打字。", Content(m.Requests[2][^2]));
    }

    [TestMethod]
    public void A_touch_while_it_looks_after_an_accidental_one() {
        var ex = new UserEx(Time);
        var s = New(ex, Model(A, B, Done));
        // The first look is from about 0.85 to 1.15 s.
        Assert.AreEqual("done", Drive(s, (0.45, () => {
            ex.Delay = 0.3;
            s.Grab();
        }), (1.0, () => s.Grab())));
        Same("A B", ex.Done);
        Assert.IsTrue((long)Of(s, "act").First(e => (string)e["act"]!["target"]! == "B")["t"]! > 1350);
    }

    [TestMethod]
    public void Double_esc_stops() {
        var ex = new FakeEx(Time);
        var s = New(ex, Model(A, B));
        Assert.AreEqual("stopped", Drive(s, (0.45, () => s.Grab("按 esc")), (0.5, () => s.Stop())));
        Same("A", ex.Done);
    }

    [TestMethod]
    public void Touch_while_resting_is_the_users_own() {
        var s = New(new FakeEx(Time), Model((Slow(null, Obj("""{"target":"A","text":"是这个吗？"}""")), 0)), 0.3);
        Assert.AreEqual("waiting", Drive(s, (0.1, () => s.Grab("单击“A”"))));
        NotLogged("grab", s);
    }

    // ---------- only the mouse was moved ----------

    [TestMethod]
    public void Moving_the_mouse_carries_on_with_the_held_reply() {
        var m = Model(A, B, Done);
        var ex = new FakeEx(Time);
        var s = New(ex, m);
        // On the move until 0.95 s.
        Assert.AreEqual("done", Drive(s, [.. Enumerable.Range(0, 6).Select(i => (0.45 + 0.1 * i, (Action)(() => s.Grab(moved: true))))]));
        Same("A B", ex.Done);
        Same("slow fast fast", m.Layers);
        Assert.AreEqual(1, Times("grab", s));
        Assert.IsTrue((long)Of(s, "act").First(e => (string)e["act"]!["target"]! == "B")["t"]! > 1100);
    }

    /// <summary>Nobody has to say go on: what changed is not the user's work.</summary>
    [TestMethod]
    public void Changed_while_only_the_mouse_moved_goes_on_by_itself() {
        var m = Model(A, B, C, Done);
        var ex = new UserEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("done", Drive(s, (0.45, () => {
            s.Grab(moved: true);
            ex.Extra = "，加载好了";
        })));
        Same("A C", ex.Done);   // B was meant for how it was before
        NotLogged("awaiting", s);
        string told = Content(m.Requests[2][^2]);
        StringAssert.StartsWith(told, "你原本要做的下一步，没有执行：{\"do\": \"click\", \"target\": \"B\"}\n用户移动了鼠标，你停了一下，没有别的操作。现在接着做，界面有变化。");
        Has("加载好了", told);
        Has("停下期间界面变了", m.Tail(2));
    }

    [TestMethod]
    public void A_click_after_moving_there_waits_for_go() {
        var ex = new UserEx(Time);
        var s = New(ex, Model(A, B, C, Done));
        List<string> seen = [];
        Assert.AreEqual("done", Drive(s, (0.45, () => s.Grab(moved: true)), (0.5, () => {
            s.Grab("单击“C”");
            ex.Extra = "，C 改了";
        }), (0.6, () => s.Grab(moved: true)), (2, () => seen = [.. ex.Done]), (2, s.GoOn)));
        Same("A", seen);
        Same("A C", ex.Done);
    }

    /// <summary>The mouse leaves the button it clicked.</summary>
    [TestMethod]
    public void Moving_away_after_go_or_words_takes_nothing_back() {
        foreach (var say in (Action<Session>[])[s => s.GoOn(), s => s.Say("改点 C")]) {
            var ex = new UserEx(Time);
            var s = New(ex, Model(A, B, C, Done));
            Assert.AreEqual("done", Drive(s, [(0.45, () => {
                s.Grab("单击“C”");
                ex.Extra = "，C 改了";
            }), (1.2, () => {
                say(s);
                s.Grab(moved: true);
            }), .. Enumerable.Range(0, 5).Select(i => (1.25 + 0.1 * i, (Action)(() => s.Grab(moved: true))))]));
            Same("A C", ex.Done);
            Assert.AreEqual(1, Times("awaiting", s));
        }
    }

    [TestMethod]
    public void What_is_no_change_to_the_executor_is_none() {
        var m = Model(A, B, Done);
        var ex = new TipEx(Time);
        var s = New(ex, m);
        Assert.AreEqual("done", Drive(s, (0.45, () => {
            s.Grab(moved: true);
            ex.Extra = "，提示";
        }), (1, () => ex.Extra = "")));
        Same("A B", ex.Done);
        Same("slow fast fast", m.Layers);
    }

    sealed class TipEx(FakeTime time) : UserEx(time) {
        public override bool Alike(string a, string b) => a.Replace("，提示", "") == b.Replace("，提示", "");
    }

    /// <summary>A permission prompt that our own click brought up is still ours.</summary>
    [TestMethod]
    public void Moving_the_mouse_is_no_work_of_theirs() {
        var s = New(new FakeEx(Time), Model(A, B, Done));
        (bool, double, int)? seen = null;
        Drive(s, (0.1, () => s.Grab(moved: true)), (0.2, () => seen = (s.Stirred > 0, s.Touched, s.Touches.Count)));
        Assert.AreEqual((true, 0, 0), seen);
    }

    /// <summary>The user said no to B, and moves the mouse while the result is being written.</summary>
    [TestMethod]
    public void A_no_still_counts_when_the_mouse_moves_after_it() {
        foreach (bool changes in (bool[])[false, true]) {
            var ex = new UserEx(Time) { Deny = ["B"] };
            var m = Model((Slow(Click("B")), 0), C, Done);
            var s = New(ex, m);
            int acted = 0;
            Assert.AreEqual("done", Drive(s, (0.1, () => {
                acted = Times("acted", s);
                s.Grab(moved: true);
            }), (0.6, () => ex.Extra = changes ? "，加载好了" : "")));
            Assert.AreEqual(1, acted);
            Assert.AreEqual(1, s.Refused);
            Has("用户刚拒绝了这一步：不要再试", m.Tail(1));
        }
    }

    sealed class TeachEx(FakeTime time) : WaitEx(time) {
        public override async Task<string?> Mark(JsonObject m) {
            await Time.Sleep(0.1);
            return await base.Mark(m);
        }
    }

    /// <summary>They see the circle before the reply is all there, and go there at once.</summary>
    [TestMethod]
    public void On_the_way_to_what_is_marked() {
        var ex = new TeachEx(Time) { Waits = 1 };
        var s = New(ex, Model((Slow(Obj("{\"do\":\"wait\",\"until\":\"change\",\"max\":60}"), Obj("{\"target\":\"A\",\"text\":\"点这里\"}")), 0.3), Done));
        // During the call, while it is drawn, and the click itself.
        Assert.AreEqual("done", Drive(s, (0.2, () => s.Grab(moved: true)), (0.35, () => s.Grab(moved: true)), (0.6, () => s.Grab("单击“A”"))));
        Assert.AreEqual(1, Times("watching", s));
        NotLogged("awaiting", s);
        NotLogged("dropped", s);
    }

    /// <summary>They click what is marked while the model is still about to say that it waits for that, or to mark it again.</summary>
    [TestMethod]
    public void Clicked_before_it_waits_for_it() {
        foreach (string next in (string[])["{\"do\":\"wait\",\"until\":\"change\",\"max\":60}", "{\"do\":\"mark\",\"target\":\"A\",\"text\":\"点这里\"}"]) {
            var ex = new UserEx(Time);
            var m = Model((Slow(Obj("{\"do\":\"mark\",\"target\":\"A\",\"text\":\"先点这里\"}")), 0), (next, 0.4), (Slow(Obj("{\"do\":\"done\"}")), 0));
            var s = New(ex, m);
            Assert.AreEqual("done", Drive(s, (0.25, () => s.Grab(moved: true)), (0.3, () => {
                s.Grab("单击“A”");
                ex.Extra = "，菜单开了";
            }), (5, s.GoOn)));
            NotLogged("awaiting", s);
            Assert.IsTrue(At(s, "resume") < 2000);
            Assert.AreEqual("slow", m.Layers[2]);
            string told = Content(m.Requests[2][^2]);
            Has("用户自己操作了一段：单击“A”", told);
            Has("菜单开了", told);
        }
    }

    /// <summary>What they do before they answer is not told as nothing.</summary>
    [TestMethod]
    public void Work_done_before_the_answer() {
        var ex = new TeachEx(Time);
        var m = Model((Slow(null, Obj("{\"text\":\"改好了吗？\"}")), 0.3), (Slow(Obj("{\"do\":\"done\"}")), 0));
        var s = New(ex, m, 5);
        Assert.AreEqual("done", Drive(s, (0.2, () => s.Grab(moved: true)), (0.35, () => s.Grab(moved: true)), (0.6, () => {
            s.Grab("单击“C”");
            ex.Done.Add("C");   // the view tells
        }), (0.8, () => s.Say("改好了"))));
        Assert.IsFalse(m.Text(1).Contains("没有别的操作"));
    }

    sealed class ReadEx(FakeTime time) : FakeEx(time) {
        public override IReadOnlySet<string> FreeVerbs { get; } = new HashSet<string> { "read" };
        public override async Task<string?> Mark(JsonObject m) {
            await Time.Sleep(0.1);
            return await base.Mark(m);
        }
    }

    [TestMethod]
    public void What_needs_no_hands_is_done_while_it_moves() {
        var ex = new ReadEx(Time);
        var m = Model((Slow(Obj("{\"do\":\"read\",\"path\":\"x\"}"), Obj("{\"text\":\"我看看\"}")), 0.3), Done);
        var s = New(ex, m);
        Assert.AreEqual("done", Drive(s, (0.2, () => s.Grab(moved: true)), (0.35, () => s.Grab(moved: true))));
        Same("read", ex.Done);
        NotLogged("dropped", s);
    }

    sealed class RefusedEx(FakeTime time) : FakeEx(time) {
        public Session? S;
        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            if ((string?)a["target"] == "B") S!.Grab(moved: true);   // before they are asked
            return base.Act(a, words);
        }
    }

    [TestMethod]
    public void A_no_counts_when_the_mouse_moved_before_it() {
        var ex = new RefusedEx(Time) { Deny = ["B"] };
        var s = ex.S = New(ex, Model((Slow(Click("B")), 0), C, Done));
        Assert.AreEqual("done", Drive(s));
        Assert.AreEqual(1, s.Refused);
    }

    [TestMethod]
    public void On_the_way_to_answer_a_question() {
        var m = Model((Slow(null, Obj("{\"text\":\"要什么颜色？\"}")), 0.3), (Slow(Obj("{\"do\":\"done\"}")), 0));
        var s = New(new FakeEx(Time), m, 5);
        Assert.AreEqual("done", Drive(s, (0.2, () => s.Grab(moved: true)), (0.4, () => s.Say("红色"))));
        Has("要什么颜色？", PyJson.Write(new JsonArray([.. m.Requests[1].Select(x => x.DeepClone())])));
    }

    sealed class HaltEx(FakeTime time) : FakeEx(time) {
        public Session? S;
        bool cut;

        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            if ((string)a["target"]! != "B" || cut) return base.Act(a, words);
            cut = true;
            S!.Grab();
            return Task.FromResult(new Acted(false, "用户开始自己操作，这一步没有执行"));
        }
    }

    [TestMethod]
    public void Action_cut_short_is_not_a_failure() {
        var ex = new HaltEx(Time);
        var b = (Json(Click("B")), 0.0);
        var m = Model(A, b, b, Done);
        var s = ex.S = New(ex, m);
        Assert.AreEqual("done", Drive(s));
        Same("A B", ex.Done);
        Same("slow fast fast fast", m.Layers);
    }

    [TestMethod]
    public void Touch_summary() {
        Assert.AreEqual("", Replies.TouchSummary([]));
        Assert.AreEqual("：打字×2，按 enter，打字", Replies.TouchSummary(["打字", "打字", "按 enter", "打字"]));
        Assert.AreEqual("（200 下键鼠操作，太多不列）", Replies.TouchSummary([.. Enumerable.Range(0, 200).Select(i => $"单击“格{i}”")]));
    }
}

/// <summary>The user went to another window: it is not taken from them. A fast call runs from about 0.32 s to 0.72 s.</summary>
[TestClass]
public sealed class SessionTestLeft : SessionTests {
    public SessionTestLeft() => Pace.QuietS = 0.2;

    static readonly (string, double) A = (Slow(Click("A")), 0), B = (Json(Click("B")), 0.4), D = (Slow(Click("D")), 0), End = (Over, 0);

    /// <summary>The user may be in another window (Gone). "read" needs no window.</summary>
    sealed class AwayEx(FakeTime time) : UserEx(time) {
        public bool Gone;
        public override IReadOnlySet<string> FreeVerbs { get; } = new HashSet<string> { "read" };
        public override Task<bool> Away() => Task.FromResult(Gone);
    }

    AwayEx ex = null!;
    Scripted m = null!;
    Session s = null!;
    List<string> seen = [];

    /// <summary>Leaves at 0.45 s.</summary>
    string Go((string, double)[] script, params (double, Action)[] timed) => Go(script, false, timed);

    string Go((string, double)[] script, bool listen, params (double, Action)[] timed) {
        (ex, m, seen) = (new(Time), Model(script), []);
        s = New(ex, m, listen: listen);
        return Drive(s, [(0.45, () => {
            ex.Gone = true;
            s.Grab();
        }), .. timed]);
    }

    void Back() => (seen, ex.Gone) = ([.. ex.Done], false);

    long First(string kind) => (long)Of(s, kind).First(e => (string?)e["act"]?["target"] != "A")["t"]!;

    [TestMethod]
    public void It_waits_until_the_user_gives_leave() {
        Assert.AreEqual("done", Go([A, B, End], (1.5, () => {
            seen = [.. ex.Done];
            s.GoOn();
        })));
        Same("A", seen);
        Same("A B", ex.Done);
        Same("slow fast fast", m.Layers);   // the step it stopped at is done, with no call repeated
        Assert.IsTrue(First("act") > 1450);
        Assert.IsTrue(First("away") < 1000);
    }

    [TestMethod]
    public void It_goes_on_once_they_are_back() {
        Assert.AreEqual("done", Go([A, B, End], (1.5, Back)));
        Same("A", seen);
        Same("A B", ex.Done);
        Same("slow fast fast", m.Layers);
    }

    [TestMethod]
    public void What_they_do_there_is_no_takeover() {
        var busy = Enumerable.Range(0, 8).Select(i => (0.6 + 0.1 * i, (Action)(() => s.Grab(null, elsewhere: true))));
        Assert.AreEqual("done", Go([A, ("""{"do": "read", "path": "x"}""", 0.4), B, End], [.. busy, (2.2, Back)]));
        Same("A read", seen);   // what needs no window went on
        Same("A read B", ex.Done);
        Assert.AreEqual(1, Times("grab", s));
        Assert.IsTrue(First("act") < 1200);
    }

    [TestMethod]
    public void Back_at_work_in_the_window_is_a_takeover() {
        Assert.AreEqual("done", Go([A, B, D, End], (1.3, () => {
            Back();
            ex.Extra = "，C 改了";
            s.Grab("单击“C”");
        }), (2.2, () => s.GoOn())));
        Same("A D", ex.Done);
        Logged("awaiting", s);
        Has("用户自己操作了一段：单击“C”", Content(m.Requests[2][^2]));
    }

    [TestMethod]
    public void Changed_before_they_left() {
        var busy = Enumerable.Range(0, 4).Select(i => (0.8 + 0.1 * i, (Action)(() => s.Grab(null, elsewhere: true))));
        Assert.AreEqual("done", Go([A, B, D, End], [(0.4, () => ex.Extra = "，C 改了"), .. busy, (1.6, () => s.GoOn())]));
        Same("A D", ex.Done);
        Assert.AreEqual(1, Times("awaiting", s));
    }

    [TestMethod]
    public void Words_give_leave() {
        Assert.AreEqual("done", Go([A, B, (Slow(Click("B")), 0), End], (1.3, () => s.Say("用吧"))));
        Same("A B", ex.Done);
        Assert.IsTrue(ex.Gone);
    }

    [TestMethod]
    public void Words_not_meant_for_it_do_not() {
        Go([A, B, ("""{"ignored":true}""", 0), (Json(Click("B")), 0), End], true, (1.3, () => s.Say("晚上吃什么", voice: true)), (2.6, Back));
        Same("A", seen);
        Same("A B", ex.Done);
        Assert.AreEqual(2, Times("away", s));
    }

    /// <summary>Gone again after it: asked again.</summary>
    [TestMethod]
    public void Leave_holds_for_one_step() {
        Go([A, B, (Json(Click("C")), 0.4), End], (1.3, () => s.GoOn()), (1.9, () => s.Grab()), (3.2, Back));
        Same("A B", seen);
        Same("A B C", ex.Done);
    }

    /// <summary>They clicked "use it now", and the mouse goes on: that takes nothing back, but it waits until the mouse rests.</summary>
    [TestMethod]
    public void Moving_away_after_giving_leave() {
        Assert.AreEqual("done", Go([A, B, End], [(1.5, () => s.GoOn()),
            .. Enumerable.Range(0, 6).Select(i => (1.5 + 0.1 * i, (Action)(() => s.Grab(null, elsewhere: true, moved: true))))]));
        Same("A B", ex.Done);
        Assert.IsTrue(ex.Gone);
        Assert.AreEqual(1, Times("away", s));
        Assert.AreEqual(1, Times("grab", s));
        Assert.IsTrue(First("act") > 2150);
    }

    /// <summary>Back in the window with the mouse still moving, no click there: a takeover like any other, over once it rests.</summary>
    [TestMethod]
    public void Moving_the_mouse_back_in_the_window_is_a_takeover() {
        var busy = Enumerable.Range(0, 10).Select(i => (0.95 + 0.1 * i, (Action)(() => {   // from the middle of the call for B
            Back();
            s.Grab(null, elsewhere: false, moved: true);
        })));
        Assert.AreEqual("done", Go([A, ("""{"do": "read", "path": "x"}""", 0.4), B, End], [.. busy]));
        Same("A read", seen);
        Same("A read B", ex.Done);
        Same("slow fast fast fast", m.Layers);   // the answer that came meanwhile is used
        Assert.AreEqual(2, Times("grab", s));
        NotLogged("away", s);
        NotLogged("yielding", s);
        Assert.IsTrue((long)Of(s, "act").First(e => (string?)e["act"]?["target"] == "B")["t"]! > 2000);
    }

    /// <summary>The step waited for them to come back; it goes on waiting until the mouse rests, and says so.</summary>
    [TestMethod]
    public void Moving_the_mouse_back_in_the_window_a_step_waits_for() {
        var busy = Enumerable.Range(0, 10).Select(i => (1.3 + 0.1 * i, (Action)(() => {
            Back();
            s.Grab(null, elsewhere: false, moved: true);
        })));
        Assert.AreEqual("done", Go([A, B, End], [.. busy]));
        Same("A", seen);
        Same("A B", ex.Done);
        List<string> told = [.. Kinds(s).Where(k => k is "away" or "taking" or "yielding" or "yielded")];
        Same("away taking yielding yielded", told);
        Assert.IsTrue(First("act") > 2350);
    }

    [TestMethod]
    public void Going_on_need_not_wait_for_the_mouse() {
        var busy = Enumerable.Range(0, 10).Select(i => (1.3 + 0.1 * i, (Action)(() => {
            Back();
            s.Grab(null, elsewhere: false, moved: true);
        })));
        Assert.AreEqual("done", Go([A, B, End], [.. busy, (1.65, () => s.GoOn())]));
        Same("A B", ex.Done);
        Assert.IsTrue(First("act") < 1800);
    }

    [TestMethod]
    public void Moving_the_mouse_there_is_no_takeover() {
        var busy = Enumerable.Range(0, 8).Select(i => (0.6 + 0.1 * i, (Action)(() => s.Grab(null, elsewhere: true, moved: true))));
        Assert.AreEqual("done", Go([A, ("""{"do": "read", "path": "x"}""", 0.4), B, End], [.. busy, (2.2, Back)]));
        Same("A read", seen);
        Same("A read B", ex.Done);
        Assert.AreEqual(1, Times("grab", s));
    }

    [TestMethod]
    public void It_can_be_stopped_there() {
        Assert.AreEqual("stopped", Go([A, B], (1.3, () => s.Stop())));
        Same("A", ex.Done);
    }

    sealed class GoneEx(FakeTime time) : WaitEx(time) {
        public bool Gone = true;
        public override Task<bool> Away() => Task.FromResult(Gone);
    }

    /// <summary>Only who used the computer lately is waited for: a user who left it to the assistant would be waited for in vain.</summary>
    [TestMethod]
    public void After_a_wait() {
        foreach (bool lately in (bool[])[true, false]) {
            var ex = new GoneEx(Time) { Waits = 0.3 };
            var s = New("下棋", ex, Model((Slow(Obj("""{"do":"wait","until":"change","max":60}""")), 0), A, End), new() { IdleS = 0.01 });
            List<string> seen = [];
            Drive(s, lately ? [(0.1, () => s.Grab(null, elsewhere: true)), (1.5, () => (seen, ex.Gone) = ([.. ex.Done], false))] : []);
            Same("", seen);
            Same("A", ex.Done);
            Assert.AreEqual(lately, Kinds(s).Contains("away"));
        }
    }
}

/// <summary>The open microphone: speech that came to nothing, and words not meant for the assistant.</summary>
[TestClass]
public sealed class SessionTestVoice : SessionTests {
    static readonly (string, double) Done = (Over, 0);

    (Session, FakeEx, string) Go(Scripted m, params (double, Action<Session>)[] timed) => Go(m, null, timed);

    (Session, FakeEx, string) Go(Scripted m, FakeEx? ex, (double At, Action<Session> Do)[] timed, double idle = 0.05, bool voice = false) {
        ex ??= new(Time);
        var s = New(ex, m, idle, listen: true, voice: voice);
        string status = Time.Run(() => {
            foreach (var (at, act) in timed) Time.Later(at, () => act(s));
            return s.Run();
        }, 8);
        return (s, ex, status);
    }

    static void Hear(Session s) => s.Hear();
    static void Misheard(Session s) => s.Misheard();

    [TestMethod]
    public void Noise_during_a_call_goes_on_with_the_reply_it_held() {
        var m = Model((Slow(Click("A")), 0.3), Done);
        var (s, ex, status) = Go(m, (0.1, Hear), (0.6, Misheard));
        Assert.AreEqual("done", status);
        Same("A", ex.Done);
        Same("slow fast", m.Layers);   // no call more than without
        Logged("kept", s);
        var said = s.Trunk.ConvertAll(Content);
        int heard = said.FindIndex(1, t => t.Contains("还没听清"));
        Assert.IsTrue(heard > 0 && heard < said.IndexOf("（没有听清内容）"));
    }

    [TestMethod]
    public void Noise_shorter_than_the_call_changes_nothing() {
        var m = Model((Slow(Click("A")), 0.5), Done);
        var (_, ex, status) = Go(m, (0.1, Hear), (0.2, Misheard));
        Assert.AreEqual("done", status);
        Same("A", ex.Done);
        Same("slow fast", m.Layers);
    }

    sealed class SlowMarkEx(FakeTime time) : FakeEx(time) {
        public override async Task<string?> Mark(JsonObject m) {
            await Time.Sleep(0.2);
            return null;
        }
    }

    [TestMethod]
    public void Noise_as_an_action_was_about_to_start() {
        var m = Model((Slow(Click("A"), Obj("""{"target":"A","text":"先点 A"}""")), 0), Done);
        var (_, ex, status) = Go(m, new SlowMarkEx(Time), [(0.1, Hear), (0.5, Misheard)]);
        Assert.AreEqual("done", status);
        Same("A", ex.Done);
        Same("slow fast", m.Layers);
    }

    [TestMethod]
    public void View_that_moved_during_the_noise_is_looked_at_again() {
        var m = Model((Slow(Click("A")), 0.2), (Slow(Click("B")), 0), Done);
        var ex = new FakeEx(Time);
        var (_, _, status) = Go(m, ex, [(0.1, Hear), (0.4, _ => ex.Done.Add("别处")), (0.5, Misheard)]);
        Assert.AreEqual("done", status);
        Same("别处 B", ex.Done);
        Has("用户说话期间你给出的回复，没有执行", Content(m.Requests[1][^2]));
    }

    [TestMethod]
    public void Noise_while_resting_does_not_start_anything() {
        var m = Model((Slow(null, Obj("""{"target":"A","text":"哪个？"}""")), 0));
        var (_, _, status) = Go(m, null, [(0.1, Hear), (0.6, Misheard)], 0.3);
        Assert.AreEqual("waiting", status);
        Same("slow", m.Layers);
    }

    [TestMethod]
    public void Stop_in_the_middle_of_a_sentence() {
        var (_, ex, status) = Go(Model((Slow(Click("A")), 0.2)), (0.1, Hear), (0.5, s => s.Stop()));
        Assert.AreEqual("stopped", status);
        Same("", ex.Done);
    }

    [TestMethod]
    public void Words_after_a_held_reply_drop_it() {
        var m = Model((Slow(Click("A")), 0.2), (Slow(Click("B")), 0), Done);
        var (_, ex, status) = Go(m, (0.1, Hear), (0.5, s => s.Say("点 B", voice: true)));
        Assert.AreEqual("done", status);
        Same("B", ex.Done);
        Has("用户插话（语音）：「点 B」", Content(m.Requests[1][^2]));
    }

    [TestMethod]
    public void Ignored_words_keep_plan_counts_and_scope() {
        var m = Model((Slow(Click("A"), plan: ["一", "二"]), 0), (Json(Click("B")), 0.5), ("""{"ignored": true, "act": {"do": "click", "target": "B"}}""", 0), Done);
        var (s, ex, status) = Go(m, (0.5, s => s.Say("晚饭吃什么", voice: true)));
        Assert.AreEqual("done", status);
        Same("A B", ex.Done);
        Same("slow fast slow fast", m.Layers);
        Assert.AreEqual((2, 2), (s.Plan, s.Actions));
        Same("做事", s.Words);
        Logged("ignored", s);
    }

    [TestMethod]
    public void Typed_words_cannot_be_ignored() {
        var m = Model((Slow(Click("A")), 0), (Json(Click("B")), 0.5), ("""{"ignored": true, "act": {"do": "click", "target": "B"}}""", 0), (Slow(Click("C")), 0), Done);
        var (s, ex, status) = Go(m, (0.5, s => s.Say("改成 C")));
        Assert.AreEqual("done", status);
        Same("A C", ex.Done);
        NotLogged("ignored", s);
    }

    [TestMethod]
    public void Noise_does_not_answer_a_question() {
        var m = Model((Slow(Click("T")), 0), (Slow(null, Obj("""{"target":"T","text":"可以吗？"}""")), 0), ("""{"ignored": true, "act": {"do": "click", "target": "T"}}""", 0));
        var (s, ex, status) = Go(m, new FakeEx(Time) { Block = ["T"] }, [(0.6, s => s.Say("嗯嗯", voice: true))], 0.6);
        Assert.AreEqual("waiting", status);
        Same("", ex.Done);
        Assert.IsTrue(s.Stuck);
        Assert.AreEqual(3, m.Layers.Count);
    }

    [TestMethod]
    public void Noise_does_not_undo_a_refusal() {
        var m = Model((Slow(Click("T")), 0), (Slow(Click("A")), 0.5), ("""{"ignored": true, "act": {"do": "click", "target": "U"}}""", 0),
            (Slow(null, Says("接下来怎么办？")), 0));
        var (s, ex, status) = Go(m, new FakeEx(Time) { Deny = ["T", "U"] }, [(0.6, s => s.Say("嗯嗯", voice: true))]);
        Assert.AreEqual("waiting", status);
        Same("", ex.Done);
        Assert.IsTrue(s.Stuck);
    }

    [TestMethod]
    public void Words_before_there_is_a_plan_leave_the_plan_to_be_made() {
        var m = Model((Slow(Click("A")), 0.5), ("""{"ignored": true, "act": null}""", 0), (Slow(Click("A")), 0), Done);
        var (_, ex, status) = Go(m, null, [(0.1, s => s.Say("喂，你好", voice: true))], voice: true);
        Assert.AreEqual("done", status);
        Same("A", ex.Done);
        Same("slow slow slow fast", m.Layers);
        Has("任务开始", m.Tail(2));
        Has("用户（语音）：「做事」", Content(m.Requests[0][1]));
    }

    [TestMethod]
    public void Words_that_were_no_request_start_no_task() {
        foreach (bool voice in (bool[])[true, false]) {
            var (_, ex, status) = Go(Model(("""{"ignored": true, "act": null}""", 0), (Slow(Click("A")), 0), Done), null, [], voice: voice);
            Assert.AreEqual(voice ? "ignored" : "done", status);
            Same(voice ? "" : "A", ex.Done);
        }
    }

    sealed class ChangeEx(FakeTime time) : FakeEx(time) {
        public override bool HasWaits => true;
        public override async Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) {
            for (int i = 0; i < 8; i++) {
                if (stopped()) return new(true, "用户开始说话", "stopped");
                await Time.Sleep(0.1);
            }
            return new(true, "变了", "met");
        }
    }

    [TestMethod]
    public void Noise_does_not_end_a_wait() {
        var m = Model((Slow(Obj("""{"do":"wait","until":"change"}""")), 0), (Slow(Obj(Over)), 0));
        var (s, _, status) = Go(m, new ChangeEx(Time), [(0.2, Hear), (0.5, Misheard)]);
        Assert.AreEqual("done", status);
        Same("met", Of(s, "watched").Select(e => (string?)e["end"]));
    }
}
