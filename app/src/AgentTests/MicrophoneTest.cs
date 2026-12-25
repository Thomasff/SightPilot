using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>Both uses of the microphone with a source that is none: no microphone is opened here.</summary>
[TestClass]
public class MicrophoneTest {
    sealed class Stream : IDisposable {
        public volatile bool Open = true;
        public void Dispose() => Open = false;
    }

    readonly List<JsonObject> events = [];
    readonly List<Stream> streams = [];
    readonly List<(double Seconds, string[] Names)> heard = [];
    readonly List<string> ready = [];
    volatile bool broken;
    Func<float, string> text = _ => "好";   // by the loudest sample
    int writing;
    Microphone mic;

    public MicrophoneTest() => mic = Make();

    Microphone Make(Func<Others>? others = null) {
        var made = new Microphone(_ => {
            if (broken) throw new IOException("x");
            streams.Add(new Stream());
            return streams[^1];
        }, () => new Loud(), (sound, names) => {
            lock (heard) heard.Add((sound.Length / (double)Ears.Rate, [.. names]));
            return text(sound.Max());
        }, e => {
            lock (events) events.Add(e);
        }, others, names => ready.Add(string.Join(',', names))) { SilentMs = Timeout.Infinite };
        made.Begin = act => {
            if (act.Target is Ears) {   // this one never ends
                Daemon.Start(act);
                return;
            }
            Interlocked.Increment(ref writing);
            Daemon.Start(() => {
                act();
                Interlocked.Decrement(ref writing);
            });
        };
        return made;
    }

    void Go() => Daemon.Start(mic.Run);

    [TestCleanup]
    public void Close() => mic.End();

    void Wait() => Until.True(() => mic.Left == 0 && Volatile.Read(ref writing) == 0 && (mic.Listener?.Left ?? 0) == 0);

    void Order(string order) {
        mic.Order(PyJson.Parse(order)!.AsObject());
        Wait();
    }

    void Sound(double seconds, float level = 0.1f) {
        Put(seconds, level);
        Wait();
    }

    /// <summary>Without waiting for what comes of it.</summary>
    void Put(double seconds, float level = 0.1f) {
        for (int i = 0; i < (int)Math.Round(seconds * Ears.Rate / Ears.Block); i++) {
            var block = new float[Ears.Block];
            Array.Fill(block, level);
            mic.Sound(block);
        }
    }

    /// <summary>The events but for levels and drafts: whether there is a draft depends on how fast the sound comes in.</summary>
    string[] Kinds() => [.. events.Select(e => (string)e["type"]!).Where(t => t is not ("level" or "draft"))];
    static string Text(IEnumerable<string> all) => string.Join(' ', all);
    string Last => PyJson.Write(events[^1]);

    [TestMethod]
    public void Made_ready_without_opening_it() {
        Go();
        Order("""{"names": ["A1"], "warm": true}""");
        Assert.AreEqual("A1", Text(ready));
        Assert.AreEqual(0, streams.Count);
    }

    [TestMethod]
    public void It_is_open_only_while_needed() {
        Go();
        Order("""{"names": ["A1"]}""");
        Assert.AreEqual(0, streams.Count);
        Order("""{"talk": true}"""); Sound(1.5);
        Assert.IsTrue(streams[0].Open);
        Order("""{"talk": false}""");
        Assert.AreEqual("", Text(Kinds()));   // the last sound is still on its way
        Sound(0.3, 0);
        Assert.AreEqual("text", Text(Kinds()));
        Assert.IsFalse(streams[0].Open);
        Assert.AreEqual(1.75, heard[0].Seconds, 0.1);
        Assert.AreEqual("A1", Text(heard[0].Names));
        var levels = events.Where(e => (string)e["type"]! == "level").Select(e => (double)e["level"]!).ToList();
        Assert.IsTrue(levels.Count is >= 12 and <= 17 && levels[0] is > 0.5 and < 1, Text(levels.Select(PyText.Repr)));
    }

    [TestMethod]
    public void Thrown_away() {
        Go();
        Order("""{"talk": true}"""); Sound(1); Order("""{"talk": false, "cancel": true}""");
        Assert.AreEqual("", Text(Kinds()));
        Assert.AreEqual(0, heard.Count);
        Assert.IsFalse(streams[0].Open);
    }

    [TestMethod]
    public void From_the_moment_the_key_went_down() {
        Go();
        Order("""{"near": true}"""); Sound(0.2, 0); Sound(0.2);
        Order("""{"talk": true}"""); Sound(0.3); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("text", Text(Kinds()));
        Assert.IsFalse(events[^1].ContainsKey("cut"));
        Assert.IsFalse(streams[0].Open);
        Assert.AreEqual(0.95, heard[0].Seconds, 0.1);
    }

    [TestMethod]
    public void While_listening_also_from_just_before_the_key() {
        Go();
        Order("""{"listen": true}"""); Sound(0.5, 0); Sound(0.15);   // the key goes down in the middle of the first word
        Order("""{"near": true}"""); Sound(0.2); Order("""{"talk": true}"""); Sound(0.3); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("""{"type": "text", "text": "好"}""", Last);
        Assert.AreEqual(1.05, heard[^1].Seconds, 0.1);
        // Nor is the sound of the key itself taken for a word that began before.
        Sound(1, 0); Order("""{"near": true}"""); Sound(0.04); Sound(0.4, 0);
        Order("""{"talk": true}"""); Sound(0.3); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("""{"type": "text", "text": "好"}""", Last);
    }

    [TestMethod]
    public void The_key_was_meant_for_something_else() {
        Go();
        Order("""{"near": true}"""); Sound(0.3); Order("""{"near": false}""");
        Assert.AreEqual("", Text(Kinds()));
        Assert.AreEqual(0, heard.Count);
        Assert.IsFalse(streams[0].Open);
        Order("""{"near": true}"""); Sound(2.2);   // nothing followed
        Assert.IsFalse(streams[1].Open);
    }

    [TestMethod]
    public void Listening_goes_on_until_it_is_a_talk() {
        Go();
        Order("""{"listen": true}"""); Sound(0.5, 0);
        Order("""{"near": true}"""); Sound(0.3); Order("""{"near": false}"""); Sound(1, 0);
        Assert.AreEqual("ready onset words", Text(Kinds()));
        Assert.AreEqual(1, streams.Count);
    }

    [TestMethod]
    public void Talk_that_began_before_the_recording_is_told() {
        Go();
        Order("""{"talk": true}"""); Sound(0.5); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("""{"type": "text", "text": "好", "cut": true}""", Last);
        Order("""{"listen": true}"""); Sound(0.5); Sound(1, 0); Sound(0.5); Sound(1, 0);
        Assert.AreEqual("""{"type": "words", "text": "好", "cut": true} {"type": "words", "text": "好"}""",
            Text(events.Where(e => (string)e["type"]! == "words").Select(e => PyJson.Write(e))));
    }

    [TestMethod]
    public void What_is_held_is_not_heard_twice() {
        Go();
        Order("""{"listen": true}"""); Sound(0.5, 0); Sound(0.3);
        Order("""{"talk": true}"""); Sound(1); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("ready onset nothing text", Text(Kinds()));
        Sound(1, 0); Sound(0.5); Sound(1, 0);
        Assert.AreEqual("onset words", Text(Kinds()[4..]));
        Assert.IsTrue(streams.Count == 1 && streams[0].Open);
        Order("""{"listen": false}""");
        Assert.IsFalse(streams[0].Open);
    }

    string[] Texts() => [.. events.Where(e => (string)e["type"]! == "text").Select(e => (string)e["text"]!)];

    [TestMethod]
    public void Held_again_while_the_end_is_still_recorded() {
        text = level => level > 0.15f ? "二" : "一";
        Go();
        Order("""{"talk": true}"""); Sound(0.2, 0); Sound(0.5); Order("""{"talk": false}"""); Sound(0.1, 0);
        Order("""{"done": true, "talk": true}"""); Sound(0.2, 0); Sound(0.5, 0.2f); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("一 二", Text(Texts()));
        Assert.AreEqual(0.8, heard[0].Seconds, 0.1);
        Assert.AreEqual(0.95, heard[1].Seconds, 0.1);   // nothing of the first
        Assert.IsTrue(streams.Count == 1 && !streams[0].Open);
        // From the moment the key went down as well.
        Order("""{"talk": true}"""); Sound(0.2, 0); Sound(0.5); Order("""{"talk": false}"""); Sound(0.1, 0);
        Order("""{"done": true, "near": true}""");
        Assert.AreEqual("一 二 一", Text(Texts()));
        Sound(0.2, 0); Order("""{"done": true, "talk": true}"""); Sound(0.5, 0.2f); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("一 二 一 二", Text(Texts()));
        Assert.AreEqual(0.95, heard[3].Seconds, 0.1);
        Assert.AreEqual(2, streams.Count);
    }

    [TestMethod]
    public void Held_again_before_there_was_any_sound() {   // it was still being opened
        Go();
        Order("""{"talk": true}"""); Order("""{"talk": false}"""); Order("""{"done": true, "talk": true}""");
        Assert.AreEqual("""{"type": "text", "text": ""}""", Last);
        Sound(0.2, 0); Sound(0.5); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("""{"type": "text", "text": "好"}""", Last);
        Assert.AreEqual(1, heard.Count);
    }

    [TestMethod]
    public void The_texts_come_in_the_order_it_was_said() {
        using var first = new ManualResetEventSlim();
        text = level => {
            if (level > 0.15f) return "二";
            first.Wait();
            return "一";
        };
        Go();
        foreach (float level in (float[])[0.1f, 0.2f]) {
            mic.Order(new() { ["talk"] = true }); Put(0.2, 0); Put(0.5, level); mic.Order(new() { ["talk"] = false }); Put(0.3, 0);
        }
        Until.True(() => mic.Left == 0);
        Thread.Sleep(100);   // time for the second to be first
        lock (events) Assert.AreEqual(0, Texts().Length);
        first.Set();
        Wait();
        Assert.AreEqual("一 二", Text(Texts()));
    }

    [TestMethod]
    public void An_error_tells_which_talk_it_ends() {
        text = _ => throw new InvalidOperationException();
        Go();
        Order("""{"talk": true}"""); Order("""{"talk": false, "cancel": true}""");
        Order("""{"talk": true}"""); Sound(0.5); Order("""{"talk": false}"""); Sound(0.3, 0);
        Assert.AreEqual("""{"type": "error", "text": "识别失败：InvalidOperationException", "talk": {"number": 2, "recorded": true}}""", Last);
        broken = true;
        Order("""{"talk": true}""");
        Assert.AreEqual("""{"type": "error", "text": "打不开麦克风：x", "talk": {"number": 3}}""", Last);
        Order("""{"listen": true}""");
        Assert.AreEqual("""{"type": "error", "text": "打不开麦克风：x"}""", Last);
    }

    [TestMethod]
    public void Nothing_but_zeros_is_told() {
        Go();
        Order("""{"listen": true}"""); Sound(9.9, 0);
        Assert.AreEqual("ready", Text(Kinds()));
        Sound(0.3, 0);
        Assert.AreEqual("""{"type": "silent", "on": true}""", Last);
        Sound(3, 0);
        Assert.AreEqual("ready silent", Text(Kinds()));   // once
        Sound(0.1, 0.0001f);   // it need not be a voice
        Assert.AreEqual("""{"type": "silent", "on": false}""", Last);
        Sound(11, 0.0001f);
        Assert.AreEqual("ready silent silent", Text(Kinds()));
        Sound(0.5); Sound(1, 0); Sound(10, 0);
        Assert.AreEqual("onset words silent", Text(Kinds()[3..]));
        Order("""{"listen": false}"""); Order("""{"listen": true}"""); Sound(5, 0);
        Assert.AreEqual("ready", Text(Kinds()[6..]));   // counted anew
    }

    sealed class Beside() : Others(() => [], _ => "") {
        public volatile string? Other;
        public override string? Look(double at) => Other;
        public override void Allow() => Other = null;
    }

    [TestMethod]
    public void What_is_said_to_another_program_is_left_out() {
        var beside = new Beside();
        mic = Make(() => beside);
        Go();
        Order("""{"listen": true}"""); Sound(0.5, 0); Sound(0.3);
        beside.Other = "微信输入法";
        Sound(0.5); Sound(1, 0);
        Assert.AreEqual("""{"type": "ready"} {"type": "onset"} {"type": "others", "app": "微信输入法"} {"type": "nothing"}""", Text(events.Select(e => PyJson.Write(e))));
        Order("""{"talk": true}"""); Sound(0.5, 0); Sound(0.5); Order("""{"talk": false}"""); Sound(0.5, 0);   // to us, beyond doubt
        Assert.AreEqual("""{"type": "text", "text": "好"}""", Last);
        Order("""{"anyway": true}"""); Sound(0.5, 0); Sound(0.5); Sound(1, 0);
        Assert.AreEqual("others onset words", Text(Kinds()[5..]));
        beside.Other = "会议";
        Sound(0.2, 0); Order("""{"listen": false}"""); Order("""{"listen": true}"""); Sound(0.2, 0);
        Assert.AreEqual("others ready others", Text(Kinds()[^3..]));
    }

    [TestMethod]
    public void Failure_and_again() {
        mic.SilentMs = 2000;
        broken = true;
        Go();
        Order("""{"listen": true}"""); Order("""{"talk": true}""");
        Assert.AreEqual("error error", Text(Kinds()));
        broken = false;
        mic.Order(new JsonObject { ["listen"] = true });
        Until.True(() => {   // no sound comes
            lock (events) return events.Count == 4;
        });
        Assert.AreEqual("error error ready error", Text(Kinds()));
        Assert.IsFalse(streams[0].Open);
    }

    [TestMethod]
    public void It_is_closed_when_something_breaks_that_nobody_expects() {
        mic = Make(() => new Others(() => throw new InvalidOperationException(), _ => ""));
        var run = new Thread(() => Assert.ThrowsException<InvalidOperationException>(mic.Run)) { IsBackground = true };
        run.Start();
        mic.Order(new JsonObject { ["listen"] = true });
        for (int i = 0; i < 3; i++) mic.Sound(new float[Ears.Block]);
        Assert.IsTrue(run.Join(30_000));
        Assert.AreEqual("1 False", $"{streams.Count} {streams[0].Open}");
    }

    [TestMethod]
    public void An_error_ends_only_its_thread() {   // else it ends the program, and this test with all the others
        bool done = false;
        Daemon.Start(() => {
            Volatile.Write(ref done, true);
            throw new InvalidOperationException("only a test");
        });
        Until.True(() => Volatile.Read(ref done));
        Thread.Sleep(50);
    }

    [TestMethod]
    public void Long_ones_are_cut_where_it_is_quiet() {
        var x = new float[45 * Ears.Rate];
        Array.Fill(x, 0.1f);
        x.AsSpan(15 * Ears.Rate, Ears.Rate / 5).Clear();
        var got = Ears.Parts(x);
        Assert.AreEqual(x.Length, got.Sum(p => p.Length));
        Assert.IsTrue(got.All(p => p.Length <= Ears.JoinS * Ears.Rate));
        Assert.AreEqual(15.1, got[0].Length / (double)Ears.Rate, 0.11);
    }

    [TestMethod]
    public void A_recording_is_played_and_then_silence() {
        using var dir = new TempFolder();
        var sound = Made.Sound(new JsonArray(new JsonArray("noise", 700, 0.5, 7u)));
        string path = dir.Put("a.wav", Samples.Wav(sound, Ears.Rate));
        var got = new List<float[]>();
        int Count() {
            lock (got) return got.Count;
        }
        using (new Player(path, b => {
            lock (got) got.Add(b);
        }))
            Until.True(() => Count() >= 4);
        Thread.Sleep(50);   // one may be on its way
        int then = Count();
        Thread.Sleep(150);
        Assert.AreEqual(then, Count());
        var played = Player.Load(path);
        Assert.AreEqual(sound.Length, played.Length);
        CollectionAssert.AreEqual((float[])[.. played, .. new float[4 * Ears.Block - 700]], Samples.Join(got.ToArray().AsSpan(0, 4)));
    }

    [TestMethod]
    public void As_Python_loads_recordings() {
        using var dir = new TempFolder();
        Golden.Check("ears_load", q => {
            string path = dir.Put("a.wav", Convert.FromBase64String((string)q!));
            try {
                var x = Player.Load(path);
                return new JsonArray(x.Length, Made.Sha(x));
            } catch (InvalidDataException) {
                return "raised";
            }
        });
    }

    [TestMethod]
    public void As_Python_does_with_orders() => Golden.Check("ears_mic", q => new MicCase(q!).Run(), 4);
}

sealed class MicCase : VoiceCase {
    sealed class Stream(Action close) : IDisposable {
        public void Dispose() => close();
    }

    readonly Microphone mic;
    readonly List<Action> waiting = [];
    bool broken, open;
    uint[] now = [];

    public MicCase(JsonNode q) : base(q) {
        Func<Others>? others = (bool)q["others"]! ? () => new Others(() => now, p => $"P{p}") : null;
        Action<IReadOnlyList<string>>? warm = (bool)q["warm"]! ? names => log.Add(new JsonArray("warm", Made.Names(names))) : null;
        mic = new Microphone(_ => {
            if (broken) throw new IOException("坏了");
            log.Add("opened");
            open = true;
            return new Stream(() => {
                log.Add("closed");
                open = false;
            });
        }, detector, Recognize, e => {
            if ((string)e["type"]! == "error") e.Remove("talk");   // Python does not tell which talk an error ends
            log.Add(e);
        }, others, warm);
        mic.Begin = act => {
            if (act.Target is not Ears) waiting.Add(act);
        };
        mic.Prepare();
    }

    public JsonArray Run() {
        Steps(q["steps"]!);
        Drain(mic.Listener);
        Write();
        return log;
    }

    void Write() {
        var all = waiting.ToList();
        waiting.Clear();
        foreach (var act in all) act();
    }

    protected override void Step(string kind, JsonArray step) {
        switch (kind) {
            case "sound":
                foreach (var b in Blocks(step)) mic.Do(b);
                break;
            case "order":
                mic.Do(step[1]!.DeepClone());
                break;
            case "silence":
                if (open) mic.Silent();   // without a stream it is not waited for
                break;
            case "breaks":
                broken = (bool)step[1]!;
                break;
            case "records":
                now = [.. step[1]!.AsArray().Select(p => (uint)p!)];
                break;
            case "drain":
                Drain(mic.Listener);
                break;
            case "write":
                Write();
                break;
            default:
                throw new NotSupportedException(kind);
        }
    }
}
