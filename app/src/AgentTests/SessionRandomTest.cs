using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>What the user does, in random order and at random moments, against what the session promises. The clock is simulated, so a
/// schedule takes milliseconds, and a seed always gives the same one. The schedules are not those of test_random.py.</summary>
[TestClass]
public sealed class SessionRandomTest {
    const int Schedules = 400;

    static T Pick<T>(Random r, params T[] of) => of[r.Next(of.Length)];

    /// <summary>Notes every action that starts when none may.</summary>
    sealed class Ex(Random r, FakeTime time, Pace pace) : Executor {
        public Session S = null!;
        public int N, Done;
        public readonly HashSet<string> Bad = [];
        /// <summary>When the user last said something or to go on.</summary>
        public double Gave;

        public override string ActionsDoc => "";
        public override IReadOnlySet<string>? BatchVerbs { get; } = new HashSet<string> { "click" };

        public override async Task<string> View() {
            await time.Sleep(Pick(r, 0, 0.01, 0.2));
            return $"界面内容 {N}";
        }

        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            foreach (var (wrong, what) in new[] {
                (S.Paused, "while the user has the computer"), (S.Speaking, "while the user speaks"), (S.Typing, "while the user writes"),
                (S.Status is not null, "after the end"), ((int)a["v"]! != S.Version, "on a reply from before the user's words"),
                (S.Touched > Gave && time.Now - S.Touched < pace.QuietS, "right after the user's touch"),
            })
                if (wrong) Bad.Add("acts " + what);
            await time.Sleep(Pick(r, 0, 0.05, 0.5));
            Done++;
            if (r.NextDouble() < 0.7) N++;
            return new(r.NextDouble() < 0.85, "已点击");
        }

        public override Task<string?> Mark(JsonObject m) => Task.FromResult<string?>(null);
    }

    /// <summary>Replies of every kind, some that fail or make no sense. Each action carries the version it was thought of for.</summary>
    static AskModel Model(Random r, FakeTime time, Func<int> version) => async (messages, _, _, cancel) => {
        int v = version();
        bool slow = SessionTests.Content(messages[^1]).StartsWith("【慢层】");
        await time.Sleep(Pick(r, 0.05, 0.5, 1.5, 4));
        cancel.ThrowIfCancellationRequested();
        double k = r.NextDouble();
        if (k < 0.06) return new(Finish: Pick(r, "http-503", "network:incomplete"), After: Pick<int?>(r, null, 3, 90));
        if (k < 0.1) return new("不是 JSON", "stop");
        JsonNode Click() => new JsonObject { ["do"] = "click", ["target"] = $"T{r.Next(9)}", ["v"] = v };
        JsonNode o = slow
            ? new JsonObject {
                ["intent"] = "i", ["done_when"] = "d", ["plan"] = new JsonArray("a", "b"), ["act"] = Pick(r, Click(), new JsonArray(Click(), Click(), Click()), null),
                ["mark"] = Pick(r, null, null, SessionTests.Says("问一句？")),
            }
            : Pick(r, Click(), Click(), new JsonObject { ["act"] = new JsonArray(Click(), Click()) }, SessionTests.Obj(SessionTests.Over),
                SessionTests.Obj("""{"report":"看不懂"}"""), SessionTests.Obj("""{"do":"wait","s":0.5}"""));
        return new(PyJson.Write(o), "stop");
    };

    /// <summary>One schedule: what went wrong, and how many actions were done.</summary>
    static (HashSet<string> Bad, int Done) Play(int seed) {
        var r = new Random(seed);
        var time = new FakeTime();
        var pace = new Pace { SettleMs = 300, FirstMs = 300, PollMs = 50, Now = () => time.Now, Sleep = time.Sleep };
        var told = new List<string>();
        var ex = new Ex(r, time, pace);
        var bad = ex.Bad;
        Session s = ex.S = new("开始", ex, Model(r, time, () => ex.S.Version), new() { Listen = true, Patient = true }, pace);

        void Say(bool voice) {
            told.Add($"话{told.Count}号");
            ex.Gave = time.Now;
            s.Say(told[^1], voice);
        }
        void GoOn() {
            ex.Gave = time.Now;
            s.GoOn();
        }
        async Task One() {
            switch (Pick(r, "say", "say", "hear", "noise", "grab", "grab", "go", "go and grab", "draft", "retry")) {
                case "say":
                    Say(false);
                    break;
                case "hear":
                    s.Hear();
                    await time.Sleep(Pick(r, 0.01, 0.8));
                    Say(true);
                    break;
                case "noise":
                    s.Hear();
                    await time.Sleep(Pick(r, 0.01, 0.8));
                    s.Misheard();
                    break;
                case "grab":
                    s.Grab(Pick(r, null, "点击"));
                    break;
                case "draft":
                    s.Compose(true);
                    await time.Sleep(Pick(r, 0.01, 2));
                    s.Compose(false);
                    break;
                case "retry":
                    s.Retry();
                    break;
                case "go":
                    GoOn();
                    break;
                case "go and grab":
                    GoOn();
                    await time.Sleep(Pick(r, 0.01, 0.06, 0.15));
                    s.Grab("点击");
                    break;
            }
        }
        async Task<bool> Go() {
            var run = s.Run();
            for (int i = r.Next(3, 16); i > 0; i--) {
                await time.Sleep(Pick(r, 0, 0.01, 0.3, 1, 2.5));
                if (run.IsCompleted) break;
                await One();
            }
            await time.Sleep(0.02);
            bool ended = run.IsCompleted;
            int left = 400;   // let go on, it has to come to rest: ended, or waiting for the user
            for (; left > 0 && !(run.IsCompleted || s.Resting && s.Inbox.Count == 0); left--) {
                await time.Sleep(1);
                GoOn();
            }
            if (left == 0) bad.Add("never comes to rest");
            if (!ended && s.Resting) {
                string text = SessionTests.All(s.Trunk);
                if (told.Exists(t => text.Split($"「{t}」").Length != 2)) bad.Add("words lost or told twice");
            }
            s.Stop();
            int done = ex.Done;
            for (int i = 0; i < 30 && !run.IsCompleted; i++) await time.Sleep(1);
            if (!run.IsCompleted) bad.Add("does not stop");
            else await run;
            await time.Sleep(5);
            if (ex.Done > done + 1) bad.Add("goes on after a stop");   // the one under way may end
            return true;
        }
        try {
            time.Run(Go, 5000);
        } catch (Exception e) {
            bad.Add($"{e.GetType().Name}: {e.Message}");
        }
        return (bad, ex.Done);
    }

    [TestMethod]
    public void Promises_hold_whatever_the_user_does() {
        var played = Enumerable.Range(0, Schedules).AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(seed => (Seed: seed, Out: Play(seed))).ToList();
        var found = played.SelectMany(p => p.Out.Bad.Select(b => (b, p.Seed))).GroupBy(x => x.b, x => x.Seed).Select(g => $"{g.Key}: {string.Join(' ', g.Take(10))}");
        Assert.AreEqual("", string.Join('\n', found));
        Assert.IsTrue(played.Sum(p => p.Out.Done) > 2 * Schedules);   // or it would have tried nothing
    }
}
