using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>MicTest of test_host.py. What is heard comes in as the events of the process that listens; no process, no sound.</summary>
public abstract class MicPlay : HostPlay {
    protected MicPlay() => makeMic = h => new StillMic(h) { UnclearS = 0.4, AfterTalkS = 0.1 };

    protected Host Hear(Script script, Timed[] timed, bool key = true) => Play(script, timed, key, Obj(("mic", Obj(("enabled", true)))));

    // What the process tells.
    protected Timed Ear(double at, string type, params (string, JsonNode?)[] more) => At(at, () => host.Mic.Event(Msg(type, more)));
    protected Timed Ready(double at = 0) => Ear(at, "ready");
    protected Timed Onset(double at) => Ear(at, "onset");
    protected Timed Words(double at, string text) => Ear(at, "words", ("text", text));
    protected Timed Written(double at, string text) => Ear(at, "text", ("text", text));
    protected Timed Level(double at) => Ear(at, "level", ("level", 0.5));
    protected static Timed Hold(double at, bool on, bool cancel = false) =>
        At(at, cancel ? Msg("mic.talk", ("on", on), ("cancel", true)) : Msg("mic.talk", ("on", on)));

    protected List<JsonObject> Mics() => [.. Of("mic").Select(m => m["mic"]!.AsObject())];
    protected List<JsonObject> Orders() => host.Mic.Waiting;
    /// <summary>What was ordered under this name.</summary>
    protected List<JsonObject> Orders(string name) => [.. Orders().Where(o => o.ContainsKey(name))];
    protected int Taken() => Of("mic.taken").Count;
    protected static JsonObject State(string state, params (string, JsonNode?)[] more) => Obj([("state", state), .. more]);
    protected static List<string?> StatesOf(IEnumerable<JsonObject> mics) => [.. mics.Select(m => S(m["state"]))];
    protected static void SameAll(JsonObject[] wanted, IEnumerable<JsonObject> got) => Same(wanted.Select(w => PyJson.Write(w)), got.Select(g => PyJson.Write(g)));
    protected static Line Ignored => """{"ignored":true,"act":null}""";
}

/// <summary>The open microphone.</summary>
[TestClass] public class HostHearTest : MicPlay {
    [TestMethod] public void HeardWithoutATask() {
        Hear(new("是", Slow(Click("A")), DONE), [Ready(), Onset(0.05), Ear(0.1, "draft", ("text", "点")), Words(0.15, "点 A")]);
        SameAll([State("listening"), State("hearing"), State("hearing", ("draft", "点")), State("listening", ("heard", "点 A"))], Mics().Take(4));
        Has("听到：\n点 A", Content(model.Asked[0][1]));
        Has("用户（语音）：「点 A」", Content(model.Asked[1][1]));
        Same([("user", "点 A"), ("step", "点击“A”")], Items());
        SameJson(true, Of("item")[0]["item"]!["voice"]);
        SameAll([Obj(("quick", false))], Of("usage.record").Select(x => x["record"]!.AsObject()).Where(r => r.ContainsKey("quick")).Select(r => Obj(("quick", r["quick"]!.DeepClone()))));
    }

    [TestMethod] public void NotMeantForIt() {
        Hear(new("否"), [Ready(), Words(0.05, "吃饭了")]);
        SameJson(State("listening", ("ignored", true)), Mics()[^1]);
        Assert.AreEqual((0, 0), (Items().Count, Phases().Count));
        var h = Hear(new("是", Ignored), [Ready(), Words(0.05, "吃饭了")]);
        SameJson(true, Mics()[^1]["ignored"]);
        Assert.AreEqual(0, Items().Count);
        Same(["working", "idle"], Phases());
        SameJson(Obj(("phase", "idle")), h.Status);
    }

    [TestMethod] public void OnlyShownWhileTheUserTriesIt() {
        JsonObject First() => Msg("setup", ("mic", Obj(("enabled", true), ("trying", true), ("soon", true))));
        JsonObject Over() => Msg("setup", ("mic", Obj(("enabled", true))));
        Hear(new(), [At(0, First()), Ready(), Onset(0.05), Words(0.1, "点 A"), Onset(0.3), Ear(0.35, "unclear")]);
        Assert.AreEqual((0, 0, 0), (model.Asked.Count, Items().Count, Phases().Count));
        SameAll([State("listening", ("heard", "点 A")), State("hearing"), State("listening", ("unclear", true))], Mics().TakeLast(3));
        SameAll([Obj(("warm", true))], Orders("warm"));   // loaded before it is needed
        Hear(new(), [At(0, First()), Ready(), Onset(0.05), At(0.1, Over()), Words(0.2, "点 A")]);   // begun before it was over
        Assert.AreEqual((0, 0), (model.Asked.Count, Items().Count));
        Hear(new("是", Slow(Click("A")), DONE), [At(0, First()), Ready(), At(0.05, Over()), Words(0.1, "点 A")]);   // and done again afterwards
        Same([("user", "点 A"), ("step", "点击“A”")], Items());
    }

    [TestMethod] public void NobodyToAsk() {
        Hear(new(), [Ready(), Words(0.05, "点 A")], key: false);
        SameJson(State("listening", ("unjudged", "点 A")), Mics()[^1]);
        Assert.AreEqual(0, Phases().Count);
    }

    [TestMethod] public void ChangedByVoice() {
        Hear(new((Slow(Click("A")), 0.3), Slow(Click("B")), DONE), [At(0, SAY), Ready(), Onset(0.1), Words(0.5, "点 B")]);
        Same(["B"], desk.Ex[0].Clicks);
        Same([("user", "做事"), ("user", "点 B"), ("step", "点击“B”")], Items());
    }

    [TestMethod] public void TalkBesideAQuestionLeavesItOpen() {
        JsonObject? seen = null;
        Hear(new(Slow(null, Obj(("text", "红还是蓝？"))), Ignored, Slow(Click("红")), DONE), [At(0, SAY), Onset(0.5), Words(0.55, "你先吃"),
            At(1.0, () => seen = host.Status), At(1.05, Say("红"))]);
        Assert.AreEqual("asking", S(seen!["phase"]));
        SameJson(Obj(("text", "红还是蓝？")), seen["question"]);
        Assert.IsFalse(Items().Contains(("user", "你先吃")));
        Assert.AreEqual(1, Items().Count(i => i.Kind == "question"));
    }

    /// <summary>What the task told of its pauses.</summary>
    List<JsonObject> Unclear(params Timed[] then) {
        Hear(new((Slow(Click("A")), 0.3), DONE), [At(0, SAY), Ready(), Onset(0.1), Ear(0.45, "unclear"), .. then]);
        Same(["A"], desk.Ex[0].Clicks);
        Same([("user", "做事"), ("step", "点击“A”")], Items());
        return [.. States().Where(s => S(s["phase"]) == "paused").Select(s => s["pause"]!.AsObject())];
    }

    [TestMethod] public void NotMadeOutGoesOnByItself() {
        var p = Unclear();
        Assert.AreEqual((1, "unclear", true), (p.Count, S(p[0]["why"]), p[0].ContainsKey("until")));
        Assert.IsFalse(Mics().Exists(m => Replies.Truthy(m["unclear"])));
    }

    [TestMethod] public void NotMadeOutThenGoOn() {
        Unclear(At(0.5, Msg("resume")));
        var p = Unclear(Onset(0.5), Words(1.2, "继续。"));   // longer than the wait: they are talking
        Same([true, false], p.Select(x => x.ContainsKey("until")));
    }

    [TestMethod] public void NotMadeOutWithoutATask() {
        Hear(new(), [Ready(), Onset(0.05), Ear(0.1, "unclear")]);
        SameJson(State("listening", ("unclear", true)), Mics()[^1]);
        Assert.AreEqual(0, Phases().Count);
    }

    [TestMethod] public void WordsWaitForAConfirmation() {
        Hear(new(Slow(Click("发送")), Slow(Click("B")), DONE), [At(0, SAY), Onset(0.4), Words(0.5, "然后点 B"), At(0.7, Yes())]);
        Same(["发送", "B"], desk.Ex[0].Clicks);
        Has("（语音）：「然后点 B」", Str(model.Asked[1].TakeLast(3)));
        Assert.IsTrue(Items().Contains(("user", "然后点 B")));
    }

    [TestMethod] public void FailedAndAgain() {
        List<bool>? seen = null;
        Hear(new(), [Ready(), At(0.1, Box(true)), At(0.15, Box(true, true)), At(0.2, Box(false, true)), At(0.25, Box(false)),
            At(0.28, () => seen = [.. Orders("mute").Select(o => o["mute"]!.GetValue<bool>())]),
            Ear(0.3, "error", ("text", "拔掉了")), At(0.4, Msg("mic.restart")), Ready(0.45), At(0.5, Msg("setup", ("mic", Obj(("enabled", false)))))]);
        Same(["listening", "automuted", "listening", "failed", "listening", "off"], StatesOf(Mics()));
        Same([true, false], seen!);
    }

    static readonly JsonObject Failed = State("failed", ("retrying", true));

    /// <summary>As Hear(), but it does not take long to try again.</summary>
    /// <param name="soundS">How long it has to work then.</param>
    void Broken(double soundS, params Timed[] then) {
        makeMic = h => new StillMic(h) { RetryS = 0.1, SoundS = soundS };
        Hear(new(), [Ready(), Ear(0.1, "error", ("text", "拔掉了")), .. then]);
    }

    List<bool> Listens() => [.. Orders("listen").Select(o => o["listen"]!.GetValue<bool>())];

    [TestMethod] public void TriesAgainByItself() {
        string? seen = null;
        Broken(0.2, Ear(0.4, "error", ("text", "打不开")), Ready(0.7), At(0.7, () => seen = S(Mics()[^1]["state"])), At(1.2, () => { }));
        Same([true, false, true, false, true], Listens());
        Assert.AreEqual("failed", seen);   // there may be no sound yet
        SameAll([State("listening"), Failed, State("listening")], Mics());   // told once
    }

    [TestMethod] public void ItWorksAgainOnceSomeoneIsHeard() {
        Broken(30, Ready(0.4), Onset(0.5), Ear(0.6, "nothing"));
        SameAll([State("listening"), Failed, State("listening"), State("hearing"), State("listening")], Mics());
    }

    [TestMethod] public void BreaksDownAgainWithoutASound() {
        Broken(30, Ready(0.4), Ear(0.5, "error", ("text", "没有声音")), At(0.9, () => { }));
        SameAll([State("listening"), Failed], Mics());
        Same([true, false, true, false, true], Listens());
    }

    [TestMethod] public void TurnedOffItDoesNotTryAgain() {
        Broken(30, At(0.1, Msg("setup", ("mic", Obj(("enabled", false))))), At(0.5, () => { }));
        Same([true, false, false], Listens());
        SameAll([State("listening"), Failed, State("off")], Mics());
    }

    [TestMethod] public void NothingButSilenceIsShown() {
        Hear(new(), [Ready(), Ear(0.05, "silent", ("on", true)), Ear(0.1, "silent", ("on", false)), Onset(0.15), Ear(0.2, "nothing"), Ear(0.25, "silent", ("on", true)), Ear(0.3, "error", ("text", "拔掉了"))]);
        var silent = State("listening", ("silent", true));
        SameAll([State("listening"), silent, State("listening"), State("hearing"), State("listening"), silent, Failed], Mics());
    }

    [TestMethod] public void WindowsDoesNotAllowIt() {
        bool denied = true;
        makeMic = h => new StillMic(h) { RetryS = 0.1, SoundS = 0.1, Denied = () => denied };
        Hear(new(), [Ready(), Ear(0.05, "silent", ("on", true)), Ear(0.1, "error", ("text", "打不开")), At(0.15, () => denied = false), Ready(0.3), At(0.6, () => { })]);
        SameAll([State("listening"), State("listening", ("silent", true), ("denied", true)), State("failed", ("retrying", true), ("denied", true)), State("listening")], Mics());
        denied = true;
        Play(new(), [Hold(0.05, true), Level(0.1), Hold(0.15, false), Ear(0.2, "error", ("text", "打不开"), ("talk", Obj(("number", 1))))]);   // only held
        SameJson(State("off", ("unclear", true), ("denied", true)), Mics()[^1]);
        Assert.IsTrue(sent.Exists(m => HostText.Same(m, Msg("toast", ("title", "没能录音"), ("text", "Windows 没有允许桌面软件使用麦克风")))));
    }

    [TestMethod] public void AnotherProgramRecords() {
        Hear(new(), [Ready(), Onset(0.05), Ear(0.1, "others", ("app", "微信输入法")), Ear(0.1, "nothing"), At(0.15, Box(true, true)), At(0.2, Msg("mic.anyway")),
            Ear(0.25, "others", ("app", null)), At(0.3, Box(true))]);
        SameAll([State("listening"), State("hearing"), State("automuted", ("by", "微信输入法")), State("automuted"), State("listening")], Mics());
        SameAll([Obj(("anyway", true))], Orders("anyway"));
    }

    static Node Named(string name) => new() {
        Element = null!, Depth = 1, Name = name, Type = "列表项", Control = Controls.ListItem, Rect = default, HasText = false,
        Parent = new() { Element = null!, Depth = 0, Name = "", Type = "", Control = Controls.Pane, Rect = default, HasText = false, Parent = null },
    };

    [TestMethod] public void TheNamesOnScreenHelpOnlyDuringTheTask() {
        Hear(new((Slow(Click("A")), 0.3), DONE), [At(0, SAY), At(0.2, () => desk.Ex[0].Nodes = [.. ((string[])["Sheet2", "", new string('长', 40), "Sheet2"]).Select(Named)])]);
        SameAll([Obj(("names", new JsonArray("Sheet2"))), Obj(("names", new JsonArray()))], Orders("names"));
    }

    [TestMethod] public void TheWordsTheUserWroteDown() {
        using var home = new TempFolder();
        Action Put(string text) => () => home.Put("rules/words.json", text);
        Put("""{"*": ["周会"], "weixin": ["王珞珈"], "excel": ["老报表"]}""")();
        static JsonObject Target(int h) => Msg("target", ("hwnd", h));
        Hear(new((Slow(Click("A")), 0.2), DONE), [At(0, Msg("setup", ("home", home.Path))), At(0.02, Target(1)), At(0.04, Target(2)), At(0.06, SAY),
            At(0.5, Put("{坏了")), Onset(0.52), At(0.54, Put("""{"weixin": ["李慕白"]}""")), Onset(0.56), Ear(0.6, "nothing")]);
        var got = Orders("names").Select(o => PyJson.Write(o["names"])).ToList();
        Same(["""["周会", "王珞珈", "老报表"]""", """["周会", "老报表", "王珞珈"]""", """["周会", "老报表"]"""], got.Take(3));   // during a task only this app's
        Assert.IsTrue(got.Contains("""["李慕白"]"""));   // broken in between: nothing changed
    }
}
