using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>From Desk to the messages and back, with the input itself replaced by a list.</summary>
[TestClass] public class AsideTest {
    sealed class Near(Halt halt, nint h, AsideTest of) : Desk(null, halt, h) {
        public override void Front() => of.Note("front");
        internal override void Rest(double seconds) { }
        internal override Rect Screens() => new(0, 0, 1600, 800);
        internal override Spot? HitPoint(IUIAutomationElement el) => new(3, 4);
    }

    sealed class NoMic(Host host) : Mic(host) {
        public override string? Held => null;
        public override void Resume() { }
        public override void ShowDoubt() { }
    }

    sealed class NoDesktop : IDesktop {
        public string App(nint h) => "";
        public Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model) => throw new NotSupportedException();
        public void Watch(Session session, TaskExecutor ex, Func<bool> asking) { }
        public void Unwatch() { }
        public void Halt() { }
        public void Free() { }
        public void Chime() { }
        public double? Touched() => null;
    }

    readonly Halt halt = new();
    readonly LiveWindows windows;
    readonly Queue<bool?> answers = new(Enumerable.Repeat<bool?>(true, 9));   // per way: null for no answer
    List<JsonObject> sent = [];
    List<string> log = [];
    double wayS = 0.2, stayS = 5;
    Action<InputEvent[]> send;
    Host host = null!;

    public AsideTest() {
        send = _ => Note("input");
        windows = new(halt) { Near = true, Make = h => new Near(halt, h, this) { Send = x => send(x) } };
    }

    void Note(string what) {
        lock (halt) log.Add(what);
    }

    /// <summary>Runs each of does(window) on a worker thread. What came of each: null or the error.</summary>
    List<ToolError?> Play(Action<Desk>[] does, Action? then = null, double rest = 0.05) {
        var came = new List<ToolError?>();
        Loop.Run(async () => {
            var loop = Loop.Here;
            void Tell(JsonObject m) {
                sent.Add(m);
                string type = (string)m["type"]!;
                if (type.StartsWith("way", StringComparison.Ordinal)) Note(type);
                if (type is "way" or "way.shot" && answers.Dequeue() is { } ok)
                    loop.Later(0.02, () => host.Handle(new() { ["type"] = "way.clear", ["id"] = (string)m["id"]!, ["ok"] = ok }));
            }
            host = new(Tell, new NoDesktop(), (_, _) => null, h => new NoMic(h)) {
                Early = [], Over = new(), Status = new() { ["phase"] = "working" }, StayS = stayS,   // as if a task ran
            };
            var w = new LiveEx(null, windows, halt, null, 1, new Ui(host, host.Over),
                new() { Apps = new LiveApps(windows), Reader = new LiveReader() }) { WayS = wayS }.D;
            foreach (var act in does)
                try {
                    await Task.Run(() => act(w));
                    came.Add(null);
                } catch (ToolError e) {
                    came.Add(e);
                }
            await Task.Delay(TimeSpan.FromSeconds(rest));
            then?.Invoke();
            await Task.Yield();
        });
        return came;
    }

    ToolError? Play(Action<Desk> act) => Play([act])[0];

    List<string> Ids(string kind) => [.. sent.Where(m => (string?)m["type"] == kind).Select(m => (string)m["id"]!)];

    static void Same<T>(IEnumerable<T> wanted, IEnumerable<T> got) => Assert.AreEqual(string.Join(" ", wanted), string.Join(" ", got));

    static readonly Node Thing = new() {
        Element = null!, Parent = null, Depth = 0, Name = "", Type = "", Control = 0, Rect = default, HasText = false,
    };

    [TestMethod] public void EveryMouseActionAsksFirstAndTellsWhenDone() {
        foreach (var (act, path) in ((Action<Desk>, string)[])[(w => w.ClickAt(1, 2), "[[1, 2]]"), (w => w.Wheel(1, 2, -3), "[[1, 2]]"),
                (w => w.Click(Thing), "[[3, 4]]"),
                (w => w.Drag(1, 2, 30, 40), "[[1, 2], [30, 40]]")]) {
            (sent, log) = ([], []);
            Assert.IsNull(Play(act));
            Same(["front", "way", "front", "input"], log[..4]);
            Assert.AreEqual("way.done", log[^1]);
            Assert.AreEqual(path, PyJson.Write(sent[0]["path"]));
            Same(Ids("way"), Ids("way.done"));
            Assert.AreEqual(0, host.Ways.Count);
        }
    }

    [TestMethod] public void TheLastLookComesOnceOurWindowsAreAway() {
        void Look() => Note("look");
        void Changed() => throw new ToolError("变了");
        foreach (var act in (Action<Desk>[])[w => w.ClickAt(1, 2, last: Look), w => w.Drag(1, 2, 30, 40, last: Look)]) {
            log = [];
            Play(act);
            Same(["front", "way", "front", "look", "input"], log[..5]);
        }
        foreach (var act in (Action<Desk>[])[w => w.ClickAt(1, 2, last: Changed), w => w.Drag(1, 2, 30, 40, last: Changed)]) {
            log = [];
            Assert.AreEqual("变了", Play(act)!.Message);
            Same(["front", "way", "front", "way.done"], log);
        }
    }

    [TestMethod] public void OurWindowsAreLeftOutOfAPictureOfTheScreen() {
        Play(_ => {
            var ui = new Ui(host, host.Over);
            var way = ui.Unseen();
            Assert.IsTrue(way.Wait(1000));
            log.Add("picture");
            ui.Seen(way);
            var late = ui.Unseen();
            ui.Seen(late);   // before the answer
            Thread.Sleep(50);
        });
        Same(["way.shot", "picture", "way.done", "way.shot", "way.done"], log);
        Same(Ids("way.shot"), Ids("way.done"));
        Assert.AreEqual(0, host.Ways.Count);
    }

    [TestMethod] public void MarksAreLetGoOfEvenAfterTheTask() {
        Play(_ => {
            var ui = new Ui(host, host.Over);
            ui.HoldMarks(true);
            Thread.Sleep(50);
            host.Early = null;   // stopped meanwhile
            ui.HoldMarks(true);
            ui.HoldMarks(false);
        });
        Same([true, false], sent.Where(m => (string?)m["type"] == "mark.hold").Select(m => (bool)m["on"]!));
    }

    [TestMethod] public void Refused() {
        answers.Clear();
        answers.Enqueue(false);
        Assert.AreEqual(LiveText.InTheWay, Play(w => w.ClickAt(1, 2))!.Message);
        Same(["front", "way"], log);
    }

    [TestMethod] public void NoAnswerAndThenALateOne() {
        answers.Clear();
        answers.Enqueue(null);
        double at = Clock.Now;
        var came = Play([w => w.ClickAt(1, 2)], () => host.Handle(new() { ["type"] = "way.clear", ["id"] = Ids("way")[0], ["ok"] = true }));
        Assert.IsTrue(Clock.Now - at < 1);
        Assert.AreEqual(LiveText.InTheWay, came[0]!.Message);
        Same(["front", "way", "way.done"], log);
        Same(Ids("way"), Ids("way.done"));
    }

    [TestMethod] public void HaltEndsTheWait() {
        wayS = 5;
        answers.Clear();
        answers.Enqueue(null);
        double at = Clock.Now;
        var came = Play(w => {
            _ = Task.Delay(100).ContinueWith(_ => halt.Set(), TaskScheduler.Default);
            w.ClickAt(1, 2);
        });
        Assert.IsInstanceOfType<Halted>(came);
        Assert.IsTrue(Clock.Now - at < 2);
        Assert.IsFalse(log.Contains("input"));
    }

    [TestMethod] public void DoneIsToldAfterAFailedActionToo() {
        send = _ => throw new ToolError("x");
        Same(["x", "x"], Play([w => w.ClickAt(1, 2), w => w.Hover(1, 2)]).Select(e => e!.Message));
        Assert.AreEqual(2, Ids("way").Count);
        Same(Ids("way"), Ids("way.done"));
    }

    [TestMethod] public void NothingIsAskedWhenNoneOfOursIsNearOrWithoutAHook() {
        windows.Near = false;
        Play(w => w.ClickAt(1, 2));
        Assert.AreEqual(0, sent.Count);
        log = [];
        var alone = windows.Window(null!, 1);
        alone.ClickAt(1, 2);
        alone.Hover(1, 2);
        Same(["front", "input", "front", "input"], log);
    }

    [TestMethod] public void AfterAHoverTheyStayAwayUntilTheClick() {
        Play([w => w.Hover(1, 2), _ => Thread.Sleep(100), w => w.ClickAt(1, 2)]);
        Same(["front", "way", "front", "input", "front", "way", "front", "input", "way.done", "way.done"], log);
        Same(Ids("way"), Ids("way.done"));
    }

    [TestMethod] public void AfterAHoverTheyReturnInTimeOrWhenTheUserNeedsThem() {
        Play([w => w.Hover(1, 2)], () => {
            Assert.AreEqual(0, Ids("way.done").Count);
            host.Patch(("phase", "paused"));
        });
        Same(Ids("way"), Ids("way.done"));
        Assert.IsNull(host.Kept);
        (sent, stayS) = ([], 0.05);
        Play([w => w.Hover(1, 2)], rest: 0.4);
        Assert.AreEqual(2, sent.Count);
        Same(Ids("way"), Ids("way.done"));
    }

    [TestMethod] public void ARefusalReachesTheModelAsANote() {
        Acted came = default;
        Loop.Run(async () => {
            var e = new LiveEx(null, windows, halt, null, 1, new LiveUi(), new() { Apps = new LiveApps(windows), Reader = new LiveReader() });
            came = await e.Held(() => throw new ToolError(LiveText.InTheWay));
        });
        Assert.AreEqual(new Acted(false, LiveText.InTheWay), came);
    }
}
