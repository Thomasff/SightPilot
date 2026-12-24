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

    [TestMethod]
    public void Not_in_a_list() {
        var ex = new WaitEx(Time);
        var m = Model((Slow(List(Click("A"), Wait)), 0), (Slow(), 0));
        Run(New(ex, m, 0.01));
        Same("A", ex.Done);
        Has("要单独做", m.Tail(1));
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
