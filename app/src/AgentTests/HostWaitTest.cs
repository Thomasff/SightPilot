using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>HostTest of test_host.py: what holds a task up, the user or a wait of its own.</summary>
[TestClass] public class HostWaitTest : HostPlay {
    static List<string?> Whys(List<JsonObject> pauses) => [.. pauses.Select(p => S(p["why"]))];

    [TestMethod] public void DraftPausesAndSendingGoesOn() {
        Play(new((Slow(Click("A")), 0.5), Slow(Click("B")), DONE), [At(0, SAY), At(0.25, Box(true)), At(0.8, Box(false, true)), At(1.2, Say("改成 B"))]);
        Same(["typing"], Whys(Pauses()).Distinct());
        Same(["B"], desk.Ex[0].Clicks);
    }

    [TestMethod] public void ClearedDraftGoesOnByItself() {
        Play(new(Slow(Click("A")), DONE), [At(0, SAY), At(0.05, Box(true)), At(0.6, Box(false))]);
        Same(["A"], desk.Ex[0].Clicks);
        Same(["working", "paused", "working", "done"], Phases());
    }

    [TestMethod] public void TheKeyThatOpensTheBoxIsNoTakeover() {
        Play(new((Slow(Click("A")), 0.6), Slow(Click("B")), DONE), [At(0, SAY), At(0.1, () => desk.Session!.Grab()), At(0.2, Box(true)), At(0.4, Say("改成 B"))]);
        Same(["touched", "typing"], Whys(Pauses()).Distinct());
    }

    sealed class Waiting(IUi ui, Func<Ex, Waited> wait) : Ex(ui) {
        public override bool HasWaits => true;
        public override Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) => Task.FromResult(wait(this));
    }

    static JsonObject UntilChange => Do("wait", ("until", "change"));

    [TestMethod] public void AWaitThatIsOverIsNotShownOn() {
        foreach (var (end, text) in ((string, string)[])[("met", "等到了，在想下一步"), ("timeout", "在想下一步")]) {
            desk.Make = ui => new Waiting(ui, _ => new(end == "met", "说明", end));
            Play(new(Slow(UntilChange), (Slow(Click("A")), 0.2), DONE), [At(0, SAY)]);
            var actions = Actions();
            string wait = actions.First(a => a?.EndsWith("画面变化") == true)!;
            Same([wait, text, "点击“A”"], actions.Skip(actions.IndexOf(wait)).Distinct().Take(3));
            Assert.IsTrue(Items().Contains(("step", wait)));
        }
    }

    [TestMethod] public void MarksAreToldToStayWhileItWaitsForTheScreen() {
        foreach (var (wait, stays) in ((JsonObject, bool)[])[(UntilChange, true), (Do("wait", ("run", "r1")), false)]) {
            desk.Make = ui => new Waiting(ui, _ => new(true, "说明", "met"));
            Play(new(Slow(wait), (Slow(Click("A")), 0.2), DONE), [At(0, SAY)]);
            Same(stays ? [false, true, false] : [false], Changes(States().Select(s => (bool?)s["guiding"] == true)));
        }
    }

    [TestMethod] public void AChangeSeenIsToldBeforeItIsOver() {
        desk.Make = ui => new Waiting(ui, ex => {
            foreach (bool on in (bool[])[true, false, true]) ex.Noticed!(on);
            return new(true, "说明", "met");
        });
        Play(new(Slow(UntilChange), (Slow(Click("A")), 0.2), DONE), [At(0, SAY)]);
        const string seen = "看到变化了，等它停下来";
        var told = Changes(Actions());
        string wait = told.First(a => a?.EndsWith("画面变化") == true)!;
        Same([wait, seen, wait, seen, "等到了，在想下一步"], told.Skip(told.IndexOf(wait)).Take(5));
        Assert.IsTrue(Items().Contains(("step", wait)));
    }

    [TestMethod] public void TakeoverWithChangesWaitsForResume() {
        Play(new(Slow(Click("A")), (PyJson.Write(Click("C")), 0.6), Slow(Click("B")), DONE), [At(0, SAY), At(0.4, () => {
            desk.Ex[0].Extra = "用户改了";
            desk.Session!.Grab("单击");
        }), At(1.6, Msg("resume"))]);
        var paused = Whys(Pauses());
        Assert.AreEqual(("touched", "changed"), (paused[0], paused[^1]));
        Same(["A", "B"], desk.Ex[0].Clicks);
    }

    /// <summary>The user may be in the window it is in.</summary>
    sealed class Left(IUi ui) : Ex(ui) {
        public bool Gone;
        public override Task<bool> Away() => Task.FromResult(Gone);
    }

    void Leave() {
        ((Left)desk.Ex[0]).Gone = true;
        desk.Session!.Grab();
    }

    [TestMethod] public void TheWindowTheUserIsInIsNotTaken() {
        desk.Make = ui => new Left(ui);
        Play(new(Slow(Click("A")), (PyJson.Write(Click("B")), 0.4), DONE), [At(0, SAY), At(0.4, Leave), At(1.2, Msg("resume"))]);
        SameJson(Obj(("why", "away"), ("app", "Excel")), Pauses()[^1]);
        Same(["A", "B"], desk.Ex[0].Clicks);
        Same(["working", "paused", "working", "paused", "working", "done"], Phases());
    }

    /// <summary>Back in the window while their mouse goes on moving: it says why nothing happens, and that it goes on by itself.</summary>
    [TestMethod] public void WaitingForTheMouseToRestIsShown() {
        desk.Make = ui => new Left(ui);
        var busy = Enumerable.Range(0, 8).Select(i => At(1.0 + 0.05 * i, () => {
            ((Left)desk.Ex[0]).Gone = false;
            desk.Session!.Grab(null, elsewhere: false, moved: true);
        }));
        Play(new(Slow(Click("A")), (PyJson.Write(Click("B")), 0.4), DONE), [At(0, SAY), At(0.4, Leave), .. busy]);
        Same(["A", "B"], desk.Ex[0].Clicks);
        Same(["touched", "away", "touched"], Changes(Whys(Pauses())));
        Same("done", Phases()[^1]);
    }

    [TestMethod] public void ANoiseWhileItWaitsForTheWindow() {
        desk.Make = ui => new Left(ui);
        makeMic = h => new StillMic(h) { UnclearS = 0.1 };
        var after = new List<JsonNode?>();
        Play(new(Slow(Click("A")), (PyJson.Write(Click("B")), 0.4), DONE), [At(0, SAY), At(0.4, Leave), At(1.0, () => host.Mic.Event(Msg("unclear"))),
            At(1.4, () => after.Add(host.Status["pause"])), At(1.5, Msg("resume"))]);
        SameJson(new JsonArray(Obj(("why", "away"), ("app", "Excel"))), new JsonArray([.. after.Select(a => a?.DeepClone())]));
        Assert.IsTrue(Whys(Pauses()).Contains("unclear"));   // else there was nothing to come back from
    }
}
