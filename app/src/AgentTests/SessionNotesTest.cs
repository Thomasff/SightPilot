using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>What the slow layer notes for later, and how often a task ran into trouble.</summary>
[TestClass] public sealed class SessionNotesTest : SessionTests {
    const string Hint = "就加 \"note\"";

    Session Noting(Executor ex, AskModel model) => New("做事", ex, model, new() { IdleS = 0.05, Noting = true });

    static string Noted(string reply, string note) {
        var o = Obj(reply);
        o["note"] = note;
        return Json(o);
    }

    [TestMethod] public void A_note_of_the_slow_layer_is_kept_and_stays_as_written() {
        var ex = new FakeEx(Time);
        string first = Noted(Slow(Click("A")), " B 藏在菜单里 ");
        var m = Model((first, 0), ("""{"do":"click","target":"B","note":"快层不该写"}""", 0), (Over, 0));
        var s = Noting(ex, m);
        Assert.AreEqual("done", Run(s));
        Same("A B", ex.Done);
        Assert.AreEqual("B 藏在菜单里", (string?)Of(s, "note").Single()["text"]);
        Has("B 藏在菜单里", Content(m.Requests[1].First(x => (string?)x["role"] == "assistant")));   // taken out there the cache would begin anew
        Assert.IsFalse(Of(s, "act").Any(e => Json(e["act"]).Contains("note")));
    }

    [TestMethod] public void A_note_in_the_action_itself_or_that_is_no_text() {
        var ex = new FakeEx(Time);
        var m = Model((Slow(Obj("""{"do":"click","target":"A","note":"写在动作里"}""")), 0), ("""{"report":"看不清"}""", 0), ("""{"do":"click","target":"B","note":["x"]}""", 0), (Over, 0));
        var s = Noting(ex, m);
        Run(s);
        Same("A B", ex.Done);
        Same("写在动作里", Of(s, "note").Select(e => (string?)e["text"]));
    }

    [TestMethod] public void Failures_of_the_app_and_calls_for_help_are_counted() {
        var ex = new FakeEx(Time) { Fail = ["X"], Block = ["Y"] };
        var m = Model((Slow(Click("X")), 0), (Slow(Click("A")), 0), ("""{"report":"没有 B"}""", 0), (Slow(Click("A")), 0), ("""{"do":"report","why":"没有 C"}""", 0), (Slow(Click("Y")), 0), (Slow(null, plan: []), 0));
        var s = Noting(ex, m);
        Run(s);
        Same("act report report", Of(s, "trouble").Select(e => (string?)e["of"]));   // what is blocked says nothing about the app
        Assert.IsFalse(m.Tail(0).Contains(Hint));
        Has(Hint, m.Tail(1));
        Has(Hint, m.Tail(3));
        Has(Hint, m.Tail(5));
        Assert.IsFalse(m.Tail(6).Contains(Hint));
        Assert.IsFalse(All(s.Trunk.Skip(1)).Contains(Hint));   // only ever told with the request
    }

    sealed class Wrong(FakeTime time) : FakeEx(time) {
        public string Note = "";
        public override Task<Acted> Act(System.Text.Json.Nodes.JsonObject a, IReadOnlyList<string> words) => Task.FromResult(new Acted(false, Note));
    }

    [TestMethod] public void What_was_only_written_wrong_does_not_count() {
        foreach (string note in (string[])["动作格式不对", "动作格式不对：use 要写 window", "Wrong action format: use needs window", "The action is malformed", "没有执行：缺 cwd，写明在哪个文件夹里运行", "Not done: cwd is missing. Say in which folder"]) {
            var m = Model((Slow(Click("A")), 0), (Slow(null, plan: []), 0));
            var s = Noting(new Wrong(Time) { Note = note }, m);
            Run(s);
            NotLogged("trouble", s);
            Assert.IsFalse(m.Tail(1).Contains(Hint), note);
        }
    }

    [TestMethod] public void Words_of_the_user_are_neither_trouble_nor_a_hint_by_themselves() {
        var ex = new FakeEx(Time);
        var m = Model((Slow(Click("A")), 0), (Over, 1), (Slow(Click("B")), 0), (Over, 0));
        var s = Noting(ex, m);
        Run(s, (0.6, "再点 B"));
        Has("用户刚插话", m.Tail(2));
        Assert.IsFalse(m.Tail(2).Contains(Hint));
        NotLogged("trouble", s);
    }

    [TestMethod] public void Now_and_then_words_of_the_user_are_a_hint() {
        var ex = new FakeEx(Time);
        var m = Model((Slow(Click("A")), 0), (Over, 1), (Slow(Click("B")), 1), (Slow(Click("C")), 0), (Over, 0));
        int said = 0;
        var s = New("做事", ex, m, new() { IdleS = 0.05, Noting = true, Interjected = () => ++said == 1 });
        Run(s, (0.6, "再点 B"), (0.9, "还是点 C"));
        Assert.IsFalse(m.Tail(1).Contains(Hint));
        Has(Hint, m.Tail(2));
        Has(Hint, m.Tail(3));   // the one before was cut off by the user: it noted nothing
        Assert.IsFalse(m.Tail(4).Contains(Hint));
        NotLogged("trouble", s);
    }

    [TestMethod] public void Without_a_memory_nothing_is_asked_for() {
        var m = Model((Slow(Click("X")), 0), (Slow(null, plan: []), 0));
        Run(New(new FakeEx(Time) { Fail = ["X"] }, m));
        Assert.IsFalse(m.Tail(1).Contains(Hint));
    }

    [TestMethod] public void The_prompt_tells_each_layer() {
        string[] parts = Session.System.Split("【快层】");
        Has("\"note\":\"一句话线索\"", parts[0]);
        Has("note 只由慢层写", parts[1]);
    }
}
