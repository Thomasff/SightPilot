using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>Waits on a condition, during which the computer is the user's too.</summary>
[TestClass]
public sealed class SessionTestWaits : SessionTests {
    static JsonObject Wait => Obj("""{"do":"wait","until":"change","max":60}""");
    static readonly (string, double) Done = (Over, 0);

    public SessionTestWaits() => Pace.QuietS = 0.3;

    (Session, Scripted, string) Go(WaitEx ex, params (string, double)[] script) => Go(ex, script, []);

    (Session, Scripted, string) Go(WaitEx ex, (string, double)[] script, params (double At, Action<Session> Do)[] timed) {
        var m = Model([(Slow(Wait), 0), .. script]);
        var s = New("下棋", ex, m, new() { IdleS = 0.01 });
        return (s, m, Drive(s, [.. timed.Select(x => (x.At, (Action)(() => x.Do(s))))]));
    }

    [TestMethod]
    public void The_slow_layer_goes_on_after_it_and_may_keep_the_plan() {
        var ex = new WaitEx(Time);
        var (s, m, status) = Go(ex, (Json(Click("A")), 0), Done);
        Assert.AreEqual("done", status);
        Same("A", ex.Done);
        Same("slow slow fast", m.Layers);
        Has("等待结束（等到了）", m.Tail(1));
        Logged("same_plan", s);
    }

    [TestMethod]
    public void What_stood_still_is_not_waited_for_again() {
        foreach (var (wait, more) in new[] { ("""{"do":"wait","until":"change","max":60}""", false), ("""{"do":"wait","until":"text","max":60,"text":"完成"}""", true) }) {
            var s = New("下棋", new WaitEx(Time), Model((Slow(Obj(wait)), 0), Done), new() { IdleS = 0.01 });
            Drive(s);
            int over = Kinds(s).IndexOf("watched"), call = Kinds(s).IndexOf("call", over);
            Assert.AreEqual(more, (long)s.Log[call]["t"]! - (long)s.Log[over]["t"]! >= Pace.FirstMs, wait);
        }
    }

    [TestMethod]
    public void The_users_hands_are_their_own_and_told_afterwards() {
        var ex = new WaitEx(Time) { Waits = 0.3 };
        var (s, m, status) = Go(ex, [(Slow(Click("A")), 0), Done], (0.1, s => s.Grab("单击“e4”")));
        Assert.AreEqual("done", status);
        Same("A", ex.Done);
        NotLogged("grab", s);
        Has("等的时候用户操作过：单击“e4”", Content(m.Requests[1][^2]));
    }

    [TestMethod]
    public void It_acts_only_once_the_users_hands_rest() {
        var ex = new WaitEx(Time) { Waits = 0.1 };   // reported at 0.1 s, answered at 0.6 s; touched at 0.55 s
        var (s, _, status) = Go(ex, [(Slow(Click("A")), 0.5), Done], (0.55, s => s.Grab("打字")));
        Assert.AreEqual("done", status);
        Same("A", ex.Done);
        Logged("yielding", s);
        Assert.IsTrue(At(s, "act") > 800);
    }

    [TestMethod]
    public void What_the_user_changed_after_the_report_is_looked_at_again() {
        var ex = new WaitEx(Time) { Waits = 0.1, Drift = true };
        var (_, m, status) = Go(ex, [(Slow(Click("A")), 0.6), (Slow(Click("B")), 0), Done], (0.6, s => s.Grab("单击“悔棋”")));
        Assert.AreEqual("done", status);
        Same("B", ex.Done);
        Has("用户又操作了：单击“悔棋”", Content(m.Requests[2][^2]));
    }

    [TestMethod]
    public void Once_it_acts_again_a_touch_is_a_takeover() {
        var (s, _, _) = Go(new WaitEx(Time) { Waits = 0.05 }, [(Slow(Click("A")), 0), (Over, 0.5)], (0.6, s => s.Grab("单击“B”")));
        Logged("grab", s);
    }

    [TestMethod]
    public void Speech_and_stop_cut_it() {
        var (_, m, status) = Go(new WaitEx(Time) { Waits = 5 }, [(Slow(), 0)], (0.1, s => s.Say("算了，不下了")));
        Assert.AreEqual("waiting", status);
        Same("slow slow", m.Layers);
        Has("用户刚插话", m.Tail(1));
        Assert.AreEqual("stopped", Go(new WaitEx(Time) { Waits = 5 }, [], (0.1, s => s.Stop())).Item3);
    }

    [TestMethod]
    public void Only_what_was_waited_for_renews_the_budget() {
        foreach (var (end, calls) in new[] { ("met", 2), ("timeout", 3) })
            Assert.AreEqual(calls, Go(new WaitEx(Time) { End = end }, (Slow(Click("A")), 0), Done).Item1.Calls);
    }

    [TestMethod]
    public void A_bad_one_fails_and_ends_the_sharing() {
        var (s, m, _) = Go(new WaitEx(Time) { End = null }, (Slow(), 0));
        Has("动作未执行", m.Tail(1));
        Assert.IsNull(s.Shared);
    }

    static JsonObject Gone => Obj("""{"do":"wait","until":"gone","text":"加载中","max":30}""");

    [TestMethod]
    public void At_the_end_of_a_list_it_follows_at_once() {
        var ex = new WaitEx(Time);
        var m = Model((Slow(List(Click("A"), Click("B"), Gone)), 0), Done);
        var s = New(ex, m, 0.01);
        Assert.AreEqual("done", Run(s));
        Same("A B", ex.Done);
        Same("slow fast", m.Layers);   // no call before the wait, and none that has to think after it
        Assert.AreEqual(1, ex.Ended);
        Same("click click", ex.Begun[0].Split(' '));
        Has("第 2 步已执行", Content(m.Requests[1][^3]));
        Has("加载中", Content(m.Requests[1][^2]));
        Assert.AreEqual((2, 2), (s.Calls, s.Actions));   // the fast layer could go on like that for ever
    }

    [TestMethod]
    public void What_needs_a_thought_goes_to_the_slow_layer() {
        foreach (string wait in (string[])["""{"do":"wait","until":"ask","ask":"轮到我了吗"}""", """{"do":"wait","until":"text","text":["完成","失败"]}"""]) {
            var m = Model((Slow(List(Click("A"), Obj(wait))), 0), Done);
            var s = New(new WaitEx(Time), m, 0.01);
            Run(s);
            Same("slow slow", m.Layers, wait);
            Assert.AreEqual(60, (int)Of(s, "watching").Single()["act"]!["max"]!);   // an error on the page would go unseen for minutes
        }
    }

    [TestMethod]
    public void A_window_the_last_step_brought_up_is_looked_at_first() {
        var m = Model((Slow(List(Click("A"), Gone)), 0), (Slow(), 0));
        var s = New(new WaitEx(Time) { PopupAfter = 1 }, m, 0.01);
        Run(s);
        NotLogged("watching", s);
        Has("弹出了新窗口“保存”", m.Tail(1));
    }

    [TestMethod]
    public void A_noise_or_the_mouse_does_not_lose_it() {
        foreach (var stir in (Action<Session>[])[s => s.Grab(moved: true), s => { s.Hear(); Time.Later(0.5, s.Misheard); }]) {
            var ex = new WaitEx(Time);
            var m = Model((Slow(List(Click("A"), Gone)), 0), Done);
            var s = New(ex, m, 0.01, listen: true);
            Drive(s, (0.1, () => stir(s)));
            Logged("watched", s);
            HasNot("未执行", All(m.Requests[1]));
            Assert.AreEqual(2, m.Layers.Count);
        }
    }

    [TestMethod]
    public void What_was_so_at_once_may_be_the_old_screen() {
        // The fast layer took it for the new one 4 times of 6 although it was told.
        var m = Model((Slow(List(Click("A"), Gone)), 0), Done);
        Run(New(new WaitEx(Time) { End = "already" }, m, 0.01));
        Same("slow slow", m.Layers);
        Has("可能还是旧画面", m.Tail(1));
        m = Model((Slow(Gone), 0), Done);
        Run(New(new WaitEx(Time) { End = "already" }, m, 0.01));
        HasNot("可能还是旧画面", m.Tail(1));
    }

    [TestMethod]
    public void What_did_not_come_in_a_list_is_for_the_slow_layer() {
        foreach (string end in (string[])["timeout", "stalled", "window"]) {
            var m = Model((Slow(List(Click("A"), Gone)), 0), (Slow(), 0));
            Run(New(new WaitEx(Time) { End = end }, m, 0.01));
            Same("slow slow", m.Layers, end);
            Has("没等到", m.Tail(1));
        }
    }

    [TestMethod]
    public void It_does_not_begin_when_the_list_was_cut() {
        var ex = new WaitEx(Time) { Fail = ["A"] };
        var m = Model((Slow(List(Click("A"), Gone)), 0), (Slow(), 0));
        var s = New(ex, m, 0.01);
        Run(s);
        NotLogged("watching", s);
        Has("第 2 步未执行：第 1 步没做成", Content(m.Requests[1][^2]));
        // The user speaks while the screen comes to rest after the click.
        ex = new WaitEx(Time);
        m = Model((Slow(List(Click("A"), Gone)), 0), (Slow(), 0));
        s = New(ex, m, 0.01);
        Run(s, (0.1, "算了"));
        Same("A", ex.Done);
        NotLogged("watching", s);
        Has("未执行 {\"do\": \"wait\"", All(m.Requests[1]));
    }

    [TestMethod]
    public void Not_in_a_list() {
        foreach (var (steps, why) in new[] { (List(Click("A"), Wait), "要单独做"), (List(Click("A"), Obj("""{"do":"wait","agent":"a1"}""")), "要单独做"), (List(Click("A"), Obj("""{"do":"wait","until":"password"}""")), "要单独做"), (List(Click("A"), Gone, Click("B")), "放在列表的最后") }) {
            var ex = new WaitEx(Time);
            var m = Model((Slow(steps), 0), (Slow(), 0));
            Run(New(ex, m, 0.01));
            Same("A", ex.Done);
            Has(why, m.Tail(1));
        }
    }

    [TestMethod]
    public void Past_the_token_limit_the_user_is_asked() {
        var tails = new List<string>();
        var ex = new WaitEx(Time) { Fail = ["A"] };
        AskModel model = (messages, _, _, _) => {
            if (Content(messages[^1]).StartsWith("【总结】")) return Task.FromResult(new Reply(""));   // asked for too, at such a size
            tails.Add(Content(messages[^1]));
            return Task.FromResult(new Reply(tails.Count < 3 ? Slow(Click("A")) : Slow(null, Obj("""{"target":"A","text":"继续吗"}""")),
                Usage: new() { ["prompt_tokens"] = Session.MaxTokens / 2, ["completion_tokens"] = 1 }));
        };
        Assert.AreEqual("waiting", Run(New(ex, model, 0.01)));
        Has("用量到了上限", tails[2]);
        Assert.AreEqual(1, ex.Marks.Count);
    }
}
