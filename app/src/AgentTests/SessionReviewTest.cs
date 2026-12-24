using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>The main loop on the real loop and clock, where golden_core.py's simulated time shows nothing.</summary>
[TestClass]
public class SessionReviewTest {
    static readonly Pace Quick = new() { SettleMs = 4, FirstMs = 6, SettleCapMs = 40, PollMs = 2, QuietS = 0.01, MailS = 0.05, ActiveS = 0.05, StepGapS = 0.002, RetryS = [0.002, 0.004] };

    sealed class Hands(Random r, bool bad) : Executor {
        public int Views;
        public override string ActionsDoc => "";
        public override IReadOnlySet<string>? BatchVerbs => new HashSet<string> { "click" };
        public override IReadOnlySet<string> LongVerbs => new HashSet<string> { "run" };
        public override bool HasWaits => true;
        async Task Some() {
            switch (r.Next(6)) {
                case 0: await Task.Yield(); break;
                case 1: await Task.Delay(r.Next(8)); break;
                case 2: await Task.Run(() => Thread.SpinWait(200)); break;
                case 3: await Task.Delay(1).ConfigureAwait(false); break;
            }
            if (bad && r.Next(60) == 0) throw r.Next(2) == 0 ? new OperationCanceledException("not ours") : new InvalidOperationException("boom");
        }
        public override async Task<string> View() {
            await Some();
            return $"界面 {(r.Next(3) == 0 ? ++Views : Views)}";
        }
        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            await Some();
            return new(r.Next(4) > 0, "已点击");
        }
        public override async Task<string?> Mark(JsonObject m) {
            await Some();
            return null;
        }
        public override async Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) {
            for (int i = 0; i < 20 && !stopped(); i++) await Task.Delay(2);
            return new(true, "结果", stopped() ? "stopped" : "met");
        }
        public override async Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) {
            await mayStart(true);
            for (int i = 0; i < 10 && !stopped() && !leave!(); i++) await Task.Delay(2);
            return (true, "退出码", new() { ["code"] = r.Next(2) });
        }
        public override async Task<bool> Away() {
            await Some();
            return r.Next(3) == 0;
        }
        public override Task<bool> Drifted() => Task.FromResult(r.Next(2) == 0);
    }

    static readonly string[] Written = [
        """{"intent":"i","plan":["a","b"],"act":{"do":"click","target":"A"}}""", """{"intent":"i","plan":["a"],"act":[{"do":"click","target":"A"},{"do":"click","target":"B"}],"think":true}""",
        """{"intent":"i","plan":["a"],"act":null,"mark":{"text":"继续吗？"}}""", """{"do":"click","target":"B"}""", """{"do":"done"}""", """{"do":"wait","until":"change"}""", """{"do":"run","command":"a"}""",
        """{"do":"mark","text":"好了"}""", "不是 JSON", """{"intent":"i","plan":[],"act":null}""", """{"ignored":true,"act":null}""", """{"do":"view"}""", """{"report":"不对"}""", """{"do":"wait","s":0.01}""", "",
    ];

    /// <summary>Whatever the user, the model and the executor do and whenever: after a stop the task ends, and it never runs hot.</summary>
    [TestMethod]
    public void AlwaysEndsAfterAStop() {
        var bad = new ConcurrentQueue<string>();
        int stopped = 0, failed = 0, other = 0, calls = 0;
        void Play(int seed) {
            var r = new Random(seed);   // only used on the loop, or while it waits for who uses it
            var ex = new Hands(new Random(seed + 1), seed % 5 == 0);
            Session? s = null;
            string end = "";
            var log = new List<string>();
            Loop.Run(async () => {
                var loop = Loop.Here;
                s = new Session("做事", ex, async (messages, think, sink, cancel) => {
                    calls++;
                    string raw = Written[r.Next(Written.Length)];
                    int how = r.Next(8), ms = r.Next(12);
                    var usage = r.Next(2) == 0 ? new JsonObject { ["prompt_tokens"] = r.Next(100000), ["completion_tokens"] = 5 } : null;
                    if (how == 0) await Task.Delay(ms).ConfigureAwait(false);          // ignores its cancellation, ends on another thread
                    else if (how == 1) await Task.Delay(ms, cancel).ConfigureAwait(false);
                    else if (how > 2) await Task.Delay(ms, cancel);                     // 2: done at once
                    sink?.Invoke(raw);
                    if (seed % 7 == 0 && how == 4) throw new OperationCanceledException("a time limit of its own");
                    return raw == "" ? new Reply("", "http-503") : new Reply(raw, "stop", 5, usage);
                }, new() { IdleS = 0.02, Patient = seed % 3 > 0, Listen = seed % 4 > 0, Voice = seed % 6 == 0, Hook = (kind, e) => log.Add(kind) }, Quick);
                var run = s.Run();
                _ = Task.Run(async () => {   // the user, from a thread of their own
                    var u = new Random(seed + 2);
                    for (int i = u.Next(60); i > 0; i--) {
                        Action act = u.Next(14) switch {
                            0 => () => s.Say("改成 B"), 1 or 2 => s.Hear, 3 or 4 => s.Misheard, 5 => () => s.Say("嗯", true), 6 or 7 => () => s.Grab("单击", u.Next(4) == 0), 8 => s.GoOn,
                            9 => () => s.Compose(true), 10 => () => s.Compose(false), 11 => () => s.Cover(true), 12 => () => s.Cover(false), _ => s.Retry,
                        };
                        loop.Soon(act);
                        if (u.Next(3) > 0) await Task.Delay(u.Next(10));
                    }
                    await Task.Delay(u.Next(30));
                    loop.Soon(() => s.Stop());
                });
                try {
                    end = await run.WaitAsync(TimeSpan.FromSeconds(20));
                } catch (TimeoutException) {
                    end = "hangs: " + string.Join(' ', log.TakeLast(15));
                } catch (Exception e) {
                    end = "failed " + e.GetType().Name + (seed % 5 > 0 && seed % 7 > 0 ? " unasked " + e : "");
                }
                if (s.Resting) end += " still resting";
            });
            if (end == "stopped") Interlocked.Increment(ref stopped);
            else if (end.StartsWith("failed") && !end.Contains("unasked")) Interlocked.Increment(ref failed);
            else if (s!.Status == end) Interlocked.Increment(ref other);
            else bad.Enqueue($"{seed}: {end}");
            if (s!.Log.Count > 20000) bad.Enqueue($"{seed}: runs hot, {s.Log.Count} entries: " + string.Join(' ', log.TakeLast(15)));
        }
        // Threads of their own: a loop holds the one it runs on, and other tests need those of the pool.
        var threads = Enumerable.Range(0, 8).Select(k => new Thread(() => {
            for (int seed = k; seed < 150; seed += 8) Play(seed);
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        Console.WriteLine($"stopped {stopped}, failed {failed}, ended before {other}, calls {calls}");
        Assert.AreEqual(0, bad.Count, string.Join('\n', bad.Take(10)));
    }

    /// <summary>What the model still writes when it was given up no longer counts: task.cancel() lets nothing more of it run.</summary>
    [TestMethod]
    public void NothingIsHeardOfACallGivenUp() {
        var late = new List<string>();
        for (int gap = 0; gap < 12; gap++) {
            Loop.Run(async () => {
                var loop = Loop.Here;
                var piece = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                bool gone = false;
                Session? s = null;
                s = new Session("做事", new Hands(new Random(1), false), async (messages, think, sink, cancel) => {
                    await piece.Task;
                    if (gone && !cancel.IsCancellationRequested) late.Add($"after {gap} turns");
                    await Task.Delay(-1, cancel);
                    return new Reply();
                }, new() { Listen = true, Hook = (kind, e) => gone |= kind == "preempted" }, Quick);
                var run = s.Run();
                while (!s.Log.Exists(e => e["kind"]!.GetValue<string>() == "call")) await Task.Delay(1);
                await Task.Delay(20);
                s.Stop();
                for (int i = 0; i < gap; i++) await Task.Yield();
                piece.SetResult();
                await run;
                for (int i = 0; i < 20; i++) await Task.Yield();
            });
        }
        Assert.AreEqual(0, late.Count, string.Join(", ", late));
    }
}
