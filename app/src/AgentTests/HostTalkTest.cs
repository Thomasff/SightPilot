using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>MicTest of test_host.py: hold to talk, and words from the empty box.</summary>
[TestClass] public class HostTalkTest : MicPlay {
    [TestMethod] public void TalkingIsShownOnceThereIsSound() {
        string? seen = null;
        Hear(new(), [Ready(), Hold(0.05, true), At(0.1, () => seen = S(Mics()[^1]["state"])), Level(0.15), Hold(0.2, false), Written(0.25, "好")]);
        Assert.AreEqual("listening", seen);
        Same(["listening", "talking", "recognizing", "listening"], StatesOf(Mics()));
    }

    [TestMethod] public void HoldToTalk() {
        List<string?>? seen = null;
        Hear(new((Slow(Click("A")), 0.2), DONE), [At(0, SAY), Ready(), Hold(0.1, true), Level(0.2), Hold(0.4, false), At(0.6, () => seen = [.. desk.Ex[0].Clicks]), Written(0.65, "点 B")]);
        Same([], seen!);   // the task waits meanwhile
        Same(["A"], desk.Ex[0].Clicks);
        Same(["listening", "talking", "recognizing", "listening"], StatesOf(Mics()));
        Same(["mic.level", "mic.text"], sent.Select(Type).Where(t => t.StartsWith("mic.", StringComparison.Ordinal)));
        SameAll([Obj(("talk", true)), Obj(("talk", false), ("cancel", false))], Orders("talk"));
    }

    [TestMethod] public void HoldAndNothingComesOfIt() {
        Hear(new(), [Hold(0, true), Hold(0.05, false, cancel: true), Hold(0.1, true), Hold(0.15, false), Written(0.2, ""), Hold(0.25, true), Ear(0.3, "error", ("text", "打不开"))]);
        Assert.AreEqual("failed", S(Mics()[^1]["state"]));
        Assert.AreEqual(1, Mics().Count(m => Replies.Truthy(m["unclear"])));
        Assert.IsTrue(sent.Exists(m => HostText.Same(m, Msg("toast", ("title", "没能录音"), ("text", "打不开")))));
    }

    [TestMethod] public void SaidFromTheEmptyBox() {
        Hear(new("是", Slow(Click("A")), DONE), [Ready(), At(0.05, Box(true)), Onset(0.1), Words(0.2, "点 A")]);
        var kinds = sent.Select(Type).ToList();
        Assert.IsTrue(kinds.IndexOf("mic.taken") >= 0 && kinds.IndexOf("mic.taken") < kinds.IndexOf("status"));
        Same(["A"], desk.Ex[0].Clicks);
        Assert.IsFalse(Phases().Contains("paused"));
        Hear(new("否"), [Ready(), At(0.05, Box(true)), Onset(0.1), Words(0.2, "吃饭了")]);
        SameJson(State("listening", ("ignored", true)), Mics()[^1]);
        Assert.AreEqual((0, 0), (Taken(), Phases().Count));
    }

    [TestMethod] public void TalkBesideTheEmptyBoxInATask() {
        (int, string?, bool)? seen = null;
        Hear(new((Slow(Click("A")), 0.4), "否", "是", Slow(Click("B")), DONE), [At(0, SAY), Ready(), Onset(0.1), At(0.2, Box(true)), Words(0.25, "你先吃"),
            At(0.8, () => seen = (Taken(), S(host.Status["phase"]), host.Session!.Speaking)), Onset(0.9), Words(1.0, "不对，点 B"), At(1.1, Box(false))]);
        Assert.AreEqual((0, "paused", false), seen);
        Has("正在做的任务：用户说「做事」", Content(model.Asked[1][1]));
        Assert.AreEqual(1, Taken());
        Same(["B"], desk.Ex[0].Clicks);
        Assert.IsFalse(Items().Contains(("user", "你先吃")));
    }

    [TestMethod] public void WrittenBeforeItWasJudged() {
        Hear(new(("是", 0.3)), [Ready(), At(0.05, Box(true)), Onset(0.1), Words(0.15, "点 A"), At(0.25, Box(true, true))]);
        Assert.AreEqual((0, 0), (Taken(), Phases().Count));
        SameJson(State("automuted"), Mics()[^1]);
    }

    // ---------- to stop ----------

    /// <summary>What was heard ended the task before its first click, and no model was asked about it.</summary>
    void Stopped(params Timed[] timed) {
        var h = Hear(new((Slow(Click("A")), 0.6), DONE), [At(0, SAY), Ready(), .. timed]);
        Assert.AreEqual(("stopped", 1, 0), (S(h.Status["outcome"]), model.Asked.Count, desk.Ex[0].Clicks.Count));
        Same([("user", "做事"), ("notice", "已停止")], Items());
    }

    [TestMethod] public void StoppedByVoice() {
        Stopped(Onset(0.1), Words(0.3, "停。"));
        Assert.IsTrue(Mics().Exists(m => HostText.Same(m, State("listening", ("heard", "停。")))));
        Stopped(Onset(0.1), Ear(0.2, "unclear"), Onset(0.3), Words(0.4, "停止"));   // not made out at first
        Stopped(At(0.05, Box(true)), Onset(0.1), Words(0.3, "停吧"), At(0.35, Box(false)));
        Assert.AreEqual(1, Taken());
    }

    [TestMethod] public void StoppedByHoldingToTalk() {
        Stopped(Hold(0.05, true), At(0.06, Box(true)), Level(0.1), Hold(0.2, false), Written(0.3, "停。"), At(0.32, Box(false)));   // at once, without Enter
        Assert.AreEqual((1, 0, "listening"), (Taken(), Of("mic.text").Count, S(Mics()[^1]["state"])));
        // into words already there it goes like any other
        bool? got = null;
        Hear(new((Slow(Click("A")), 0.6), DONE), [At(0, SAY), Ready(), At(0.03, Box(true, true)), Hold(0.05, true), Level(0.1), Hold(0.2, false), Written(0.3, "停"),
            At(0.4, () => got = host.Busy()), At(0.5, Box(false))]);
        Assert.AreEqual(true, got);
        Same(["停"], Of("mic.text").Select(m => S(m["text"])));
    }

    [TestMethod] public void StopHeardWithNothingToStop() {
        Hear(new("否"), [Ready(), Onset(0.05), Words(0.1, "停")]);
        SameJson(State("listening", ("ignored", true)), Mics()[^1]);
        Assert.AreEqual(0, Items().Count);
        Hear(new(), [Ready(), Hold(0.05, true), Hold(0.1, false), Written(0.15, "停")]);
        Same(["停"], Of("mic.text").Select(m => S(m["text"])));
    }
}

/// <summary>MicTest of test_host.py: a question on a button, answered without the mouse.</summary>
[TestClass] public class HostAnswerTest : MicPlay {
    const string ASKED = "点击“发送”？（邮件）";

    /// <summary>A task that asks before its click on 发送, some 0.1 s after its start, and what the user then said or did.</summary>
    /// <param name="yes">What came of it, null for no answer at all.</param>
    void Answer(bool yes, params Timed[] timed) {
        Line then = Slow(null, Obj(("text", "好")), NoPlan);
        Hear(new([Slow(Click("发送")), .. yes ? [DONE] : (Line[])[then, then]]), [At(0, SAY), Ready(), .. timed]);
        Same([(ASKED, yes)], Of("item").Select(m => m["item"]!).Where(i => S(i["kind"]) == "confirm").Select(i => (S(i["text"])!, i["yes"]!.GetValue<bool>())));
        Same(yes ? ["发送"] : [], desk.Ex[0].Clicks);
    }

    bool Held(string? words = null) => States().Exists(s => words is null ? Replies.Truthy(s["held"]) : S(s["held"]) == words);

    [TestMethod] public void AnsweredByVoice() {
        Answer(true, Onset(1.2), Words(1.3, "同意。"));
        Same(["做事"], Items().Where(i => i.Kind == "user").Select(i => i.Text));
        Assert.AreEqual(2, model.Asked.Count);   // no model hears of it
        Answer(false, Onset(1.2), Words(1.3, "不同意"));
    }

    [TestMethod] public void OnlyJustWhatTheButtonSays() {
        foreach (string words in (string[])["我不同意", "同意吧", "可以"]) {
            Answer(false, Onset(1.2), Words(1.3, words), At(2, Yes(false)));
            Assert.IsTrue(Held(words));
        }
    }

    [TestMethod] public void NoAnswerByVoice() {
        Answer(false, Onset(0.45), Words(1.2, "同意"), At(1.5, Yes(false)));   // begun before they could read it
        Answer(false, Onset(1.2), Ear(1.3, "words", ("text", "同意"), ("cut", true)), At(1.5, Yes(false)));   // it may have been 不同意
        Assert.IsTrue(Mics().Exists(m => Replies.Truthy(m["unclear"])));
        Assert.IsFalse(Held());
    }

    [TestMethod] public void GoingOnByVoice() {
        foreach (string words in (string[])["继续", "先不用。"]) {
            bool on = words == "继续";
            Hear(on ? new(Slow(Click("A")), DONE) : new(), [At(0, Conversation("k1")), Ready(), At(0.05, () => {
                var crew = host.Jobs.Crew("k1")!;   // one that is done, after which there was more to do
                crew.Workers.Add(new(crew, "a1", "装驱动", [], "重启", ["装好就重启"], "装驱动") { State = "done", Result = "装好了" });
                host.Jobs.Offers[("k1", "a1")] = "重启";
                host.Jobs.Opened();
            }), Onset(1.2), Words(1.3, words)]);
            Assert.AreEqual(0, host.Jobs.Offers.Count);
            Assert.IsFalse(Items().Exists(i => i.Kind == "user"));   // an answer, not words for a model
            Assert.AreEqual(on ? 2 : 0, model.Asked.Count);
            if (on) {
                Has("原本要接着做：重启", Content(model.Asked[0][1]));
                Same(["A"], desk.Ex[0].Clicks);
            } else {
                Same([("notice", "先不接着做：重启")], Items());
            }
        }
    }

    static Timed[] Enter(double at, string text = "同意") => [At(at, Say(text)), At(at + 0.02, Box(false))];
    Timed[] Talked(string text, bool cut = false) => [At(1.2, Msg("mic.near", ("on", true))), Hold(1.6, true), Level(1.7), Hold(1.9, false),
        cut ? Ear(2, "text", ("text", text), ("cut", true)) : Written(2, text)];

    [TestMethod] public void AnsweredFromTheBoxByHoldingToTalk() {
        Answer(true, [.. Talked("同意"), At(2.05, Box(true, true)), .. Enter(2.3)]);
        Assert.AreEqual("free", desk.Log.Last(x => x != "unwatch"));   // the click must not find itself held up
        SameAll([Obj(("near", true))], Orders("near"));
        // the recognizer likes to add a full stop
        Answer(true, [.. Talked("同意。"), At(2.05, Box(true, true)), .. Enter(2.3, "同意。")]);
    }

    [TestMethod] public void AnsweredFromTheBoxWithoutItsStart() {
        // its start is missing: it does not even get into the box
        Answer(false, [.. Talked("同意", cut: true), At(2.3, Yes(false))]);
        Assert.AreEqual(0, Of("mic.text").Count);
        Assert.IsTrue(Mics().Exists(m => S(m["unclear"]) == "cut"));   // and the user is told why
        // a no is a no without its start as well
        Answer(false, [.. Talked("不同意。", cut: true), At(2.05, Box(true, true)), .. Enter(2.3, "不同意。")]);
    }

    [TestMethod] public void AnsweredFromTheBoxByHand() {
        Answer(true, [At(1.1, Box(true)), At(1.2, Box(true, true)), .. Enter(1.4)]);
        // begun as it had only just come up
        Answer(false, [At(0.5, Box(true)), At(0.55, Box(true, true)), .. Enter(1.4), At(1.8, Yes(false))]);
    }

    [TestMethod] public void AnsweredByVoiceFromTheEmptyBox() {
        Answer(true, At(1.1, Box(true)), Onset(1.2), Words(1.3, "同意"), At(1.35, Box(false)));
        Assert.AreEqual(1, Taken());
    }
}
