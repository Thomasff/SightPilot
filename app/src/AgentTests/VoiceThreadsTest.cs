using System.Diagnostics;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>The microphone with threads as it really has them: sound, orders and two recognitions at once, at random
/// moments. What does not depend on the moment has to be the same as with everything in turn on one thread.</summary>
[TestClass]
public class VoiceThreadsTest {
    [TestMethod]
    public void At_any_moment() {
        var clock = Stopwatch.StartNew();
        int seed = 1;
        for (; clock.ElapsedMilliseconds < 2500; seed += 4)
            Parallel.For(seed, seed + 4, i => new Round(i).Run());
        Console.WriteLine($"{seed - 1} rounds: {Round.Seen}");
    }

    /// <summary>Every sample tells the number of its block, and whether it is voice.</summary>
    static float[] Block(int id, bool voice) {
        var x = new float[Ears.Block];
        Array.Fill(x, (voice ? 0.125f : 0) + id / 16777216f);
        return x;
    }

    static int Id(float x) => (int)((x >= 0.125f ? x - 0.125f : x) * 16777216f);

    static uint Hash(int a, int b) {
        uint h = (uint)(a * 7919 + b) * 2654435761;
        return (h ^ h >> 15) * 2246822519 >> 8;
    }

    sealed class ListenFailed : Exception;
    sealed class TalkFailed : Exception;

    sealed class Round(int seed) {
        public static string Seen => string.Join(' ', seen.OrderBy(s => s.Key).Select(s => $"{s.Key} {s.Value}"));
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> seen = new();

        readonly object all = new();
        readonly List<object?> queue = [];          // what was put in, in this order
        readonly List<string> bad = [];
        int ids, delays;

        [ThreadStatic] static bool listens;

        void Bad(string what) {
            lock (all) bad.Add(what);
        }

        /// <summary>Up to so many microseconds. Sleep() would be far too long.</summary>
        void Pause(int most) {
            long end = Stopwatch.GetTimestamp() + Hash(seed, Interlocked.Increment(ref delays)) % most * Stopwatch.Frequency / 1_000_000;
            while (Stopwatch.GetTimestamp() < end) Thread.Yield();
        }

        /// <summary>One microphone and what came of it.</summary>
        sealed class Side {
            public required Microphone Mic;
            public readonly List<string> Told = [], Texts = [];   // what does not depend on the moment, and what was said while held
            public int Opens, Open, Writing;
        }

        /// <summary>A detector that writes down what was said since the last words, to compare them.</summary>
        sealed class Watched(Round round, List<int> fed, List<(int, int)> pending) : IDetector {
            readonly Loud loud = new();
            public Voiced Step(float[] block) {
                fed.Add(Id(block[0]));
                var got = loud.Step(block);
                foreach (var (start, length) in got.Ended) pending.Add((fed[(int)(start / Ears.Block)], fed[(int)((start + length) / Ears.Block) - 1]));
                if (!Monitor.IsEntered(round.all)) round.Pause(20);
                return got;
            }
        }

        Side Make(bool threads) {
            var pending = new List<(int First, int Last)>();   // under the lock of Ears, as is all that it tells
            var mute = new System.Collections.Concurrent.ConcurrentBag<(int First, int Last)>();   // where nothing was made out
            bool talking = false, dropped = false;
            int telling = 0;
            Side side = null!;
            string Recognized(float[] x, IReadOnlyList<string> names) {
                int first = Id(x[0]), last = Id(x[^1]), at = first;
                foreach (float v in x) {
                    if (Id(v) is var id && id != at && id != ++at) {
                        if (id < at) Bad($"block {id} after {at - 1}");
                        at = id;   // the stream was closed and opened in between
                    }
                }
                if (threads) Pause(1500);
                bool mine = threads ? listens : false;
                uint luck = Hash(first, 3) % 12;
                if (luck == 0) throw mine ? new ListenFailed() : new TalkFailed();
                if (luck == 1) mute.Add((first, last));
                return luck == 1 ? "" : $"{first}-{last};{(names.Count > 0 ? names[0] : "")}";
            }
            void Emit(JsonObject e) {
                string kind = (string)e["type"]!, text = PyJson.Write(e);
                if (threads) seen.AddOrUpdate(kind, 1, (_, n) => n + 1);
                if (kind == "text" || text.Contains(nameof(TalkFailed))) {
                    lock (side.Texts) side.Texts.Add(text);
                    return;
                }
                if (kind is "onset" or "ready" or "others" or "level" || kind == "error" && !text.Contains(nameof(ListenFailed)))
                    lock (side.Told) side.Told.Add(text);
                if (!threads || kind is "ready" or "others" or "level") return;
                if (Interlocked.Increment(ref telling) > 1) Bad("two events of Ears at once");
                Pause(kind == "draft" ? 3000 : 500);   // time for the other thread to come in between
                Interlocked.Decrement(ref telling);
                if (kind == "onset") {
                    talking = true;
                    return;
                }
                if (kind == "error" && !text.Contains(nameof(ListenFailed))) {
                    if (talking) Bad("an error while something is still to come");
                    return;
                }
                if (!talking) Bad($"{kind} without an onset");
                if (kind == "draft") return;
                if (kind == "words") {
                    var spans = ((string)e["text"]!).Split(';')[..^1].Select(s => s.TrimStart('N', 'M').Split('-').Select(int.Parse).ToArray()).ToList();
                    foreach (var (first, last) in pending)
                        if (spans.Count(s => s[0] <= first && last <= s[1]) != (mute.Any(s => s.First <= first && last <= s.Last) ? 0 : 1)) Bad($"{first}-{last} is not once in {text}");
                }
                if (kind == "words" && pending.Count == 0) Bad("words of nothing");
                talking = dropped = false;
                pending.Clear();
            }
            side = new Side {
                Mic = new Microphone(put => {
                    int n = side.Opens++;
                    if (Hash(seed, n) % 9 == 0) throw new IOException($"broken {n}");
                    if (++side.Open > 1) Bad("open twice");
                    if (!threads) return new Closed(() => side.Open--);
                    var stream = new Source(this, put, n, () => side.Open--);
                    return stream;
                }, () => {
                    if (dropped) Bad("dropped without a word");
                    pending.Clear();
                    dropped = talking;
                    return new Watched(this, [], pending);
                }, Recognized, Emit, () => {
                    int looks = 0;
                    return new Others(() => Hash(seed, looks++ / 25) % 3 == 0 ? [7u] : [], p => $"P{p}");
                }) { SilentMs = 30_000 },
            };
            side.Mic.Begin = act => {
                if (!threads) {
                    if (act.Target is not Ears) act();
                    return;
                }
                bool ears = act.Target is Ears;
                if (!ears) Interlocked.Increment(ref side.Writing);
                Daemon.Start(() => {
                    listens = ears;
                    try {
                        act();
                    } finally {
                        if (!ears) Interlocked.Decrement(ref side.Writing);
                    }
                });
            };
            return side;
        }

        sealed class Closed(Action close) : IDisposable {
            int closed;
            public void Dispose() {
                if (closed++ == 0) close();
                else throw new InvalidOperationException("closed twice");
            }
        }

        /// <summary>Gives sound on a thread of its own, and one more block while it is being closed.</summary>
        sealed class Source : IDisposable {
            readonly Action close;
            volatile bool over;

            public Source(Round round, Action<float[]> put, int n, Action close) {
                this.close = close;
                new Thread(() => {
                    var r = new Random(round.Seed * 1000 + n);
                    while (true) {
                        bool voice = r.Next(2) == 0;
                        for (int i = r.Next(voice ? 25 : 40); i >= 0; i--) {
                            lock (round.all) {
                                var block = Block(++round.ids, voice);
                                round.queue.Add(block);
                                put(block);
                            }
                            if (over) return;
                            round.Pause(60);
                        }
                    }
                }) { IsBackground = true }.Start();
            }

            public void Dispose() {
                if (over) throw new InvalidOperationException("closed twice");
                over = true;
                close();
            }
        }

        int Seed => seed;

        void Order(Side side, Random r) {
            bool Yes(double p) => r.NextDouble() < p;
            var m = new JsonObject();
            switch (r.Next(10)) {
                case 0 or 1: m["listen"] = Yes(0.75); break;
                case 2: m["mute"] = Yes(0.4); break;
                case 3: m["near"] = Yes(0.6); break;
                case 4: m["talk"] = true; break;
                case 5: (m["done"], m[Yes(0.7) ? "talk" : "near"]) = (true, true); break;
                case 6: m["talk"] = false; break;
                case 7: (m["talk"], m["cancel"]) = (false, true); break;
                case 8: m["anyway"] = true; break;
                case 9: m["names"] = new JsonArray(Yes(0.5) ? "N" : "M"); break;
            }
            Put(side, m);
        }

        void Put(Side side, JsonObject? m) {
            lock (all) {
                queue.Add(m);
                if (m is null) side.Mic.End();
                else side.Mic.Order(m);
            }
        }

        public void Run() {
            var side = Make(true);
            var run = new Thread(side.Mic.Run) { IsBackground = true };
            run.Start();
            var r = new Random(seed);
            Put(side, new JsonObject { ["listen"] = true });
            bool calm = seed % 3 == 0;   // time to talk
            for (int i = 0; i < (calm ? 12 : 60); i++) {
                Order(side, r);
                if (r.Next(3) > 0) Pause(calm ? 25_000 : 4000);   // else right after one another
            }
            if (seed % 2 == 0) {   // else it ends in the middle of whatever there is
                Put(side, new JsonObject { ["listen"] = false, ["near"] = false, ["talk"] = false, ["cancel"] = true });
                Until.True(() => side.Mic.Left == 0);
                if (side.Open != 0) Bad("open though nobody needs it");
            }
            Put(side, null);
            if (!run.Join(30_000)) Bad("it does not end");
            if (side.Open != 0) Bad("left open");
            Until.True(() => side.Writing == 0 && (side.Mic.Listener?.Left ?? 0) == 0, "a recognition does not end");

            var again = Make(false);   // the same in turn on this thread
            again.Mic.Prepare();
            object?[] done;
            lock (all) done = [.. queue.TakeWhile(m => m is not null)];
            foreach (var m in done) again.Mic.Do(m is JsonObject o ? o.DeepClone() : m!);
            Same("told", side.Told, again.Told);
            Same("texts", [.. side.Texts.Order(StringComparer.Ordinal)], [.. again.Texts.Order(StringComparer.Ordinal)]);
            if (side.Opens != again.Opens) Bad($"opened {side.Opens} times, not {again.Opens}");
            Assert.AreEqual("", string.Join('\n', bad.Take(5)), $"round {seed}");
        }

        void Same(string what, List<string> got, List<string> wanted) {
            int i = 0;
            while (i < got.Count && i < wanted.Count && got[i] == wanted[i]) i++;
            if (i < got.Count || i < wanted.Count) Bad($"{what} {i}: {got.ElementAtOrDefault(i)}, not {wanted.ElementAtOrDefault(i)}; {got.Count} and {wanted.Count}");
        }
    }
}
