using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>Listening all the time, with made-up sound and a recognizer that answers what a test wants.</summary>
[TestClass]
public class EarsTest {
    readonly List<JsonObject> events = [];
    readonly List<(double Seconds, string[] Names)> heard = [];
    readonly ManualResetEventSlim gate = new(true);
    int within;   // recognitions that wait at the gate
    Func<IReadOnlyList<string>, string> reply = _ => "好";
    readonly Ears ears;

    public EarsTest() => ears = new Ears(() => new Loud(), (sound, names) => {
        lock (heard) heard.Add((sound.Length / (double)Ears.Rate, [.. names]));
        string text = reply(names);
        Interlocked.Increment(ref within);
        gate.Wait();
        Interlocked.Decrement(ref within);
        return text;
    }, e => {
        lock (events) events.Add(e);
    });

    [TestCleanup]
    public void Open() => gate.Set();

    void Sound(double seconds, float level = 0.1f) {
        var block = new float[Ears.Block];
        Array.Fill(block, level);
        for (int i = 0; i < (int)Math.Round(seconds * Ears.Rate / Ears.Block); i++) ears.Feed(block);
    }

    void Quiet(double seconds) => Sound(seconds, 0);

    /// <summary>Until nothing more comes by itself; the events but for drafts.</summary>
    string Wait() {
        Until.True(() => ears.Left == 0 || !gate.IsSet && Volatile.Read(ref within) > 0);
        lock (events) return string.Join(' ', events.Select(e => (string)e["type"]!).Where(t => t != "draft"));
    }

    string[] Drafts() => [.. events.Where(e => (string)e["type"]! == "draft").Select(e => (string)e["text"]!)];
    string Last => PyJson.Write(events[^1]);

    [TestMethod]
    public void One_sentence() {
        Quiet(1); Sound(0.5); Quiet(1);
        Assert.AreEqual("onset words", Wait());
        Assert.AreEqual(0.5 + 2 * Ears.PadS, heard[0].Seconds, 0.1);
    }

    [TestMethod]
    public void Click_is_no_voice() {
        Quiet(1); Sound(0.1); Quiet(1);
        Assert.AreEqual("", Wait());
    }

    [TestMethod]
    public void Recognized_once_from_the_short_pause_and_handed_over_after_the_long_one() {
        Quiet(1); Sound(0.5); Quiet(0.4); Wait();
        Assert.AreEqual("""{"type": "onset"} {"type": "draft", "text": "好"}""", string.Join(' ', events.Select(e => PyJson.Write(e))));
        Quiet(0.4);
        Assert.AreEqual("onset words", Wait());
        Assert.AreEqual(1, heard.Count);
    }

    [TestMethod]
    public void Going_on_after_a_short_pause_is_the_same_speech() {
        reply = _ => PyText.Fixed(heard[^1].Seconds - 2 * Ears.PadS, 0);
        Quiet(1); Sound(1); Quiet(0.4); Wait();
        Sound(1.6); Quiet(0.4); Wait(); Quiet(0.4);
        Assert.AreEqual("onset words", Wait());
        CollectionAssert.AreEqual((string[])["1", "3"], Drafts());
        Assert.AreEqual("3", (string)events[^1]["text"]!);
    }

    [TestMethod]
    public void Slow_recognition_of_a_draft_is_waited_for() {
        gate.Reset();
        Quiet(1); Sound(0.5); Quiet(1);
        Assert.AreEqual("onset", Wait());
        gate.Set();
        Assert.AreEqual("onset words", Wait());
        Assert.AreEqual(1, heard.Count);
    }

    [TestMethod]
    public void Drafts_that_came_too_late_are_skipped() {
        gate.Reset();
        Quiet(1);
        for (int i = 0; i < 4; i++) {
            Sound(1); Quiet(0.4);
        }
        Quiet(0.4); gate.Set();
        Assert.AreEqual("onset words", Wait());
        Assert.IsTrue(heard.Count <= 2);
    }

    [TestMethod]
    public void Going_on_before_the_words_came_makes_one() {
        gate.Reset();
        Quiet(1); Sound(1); Quiet(0.8); Sound(1); Quiet(1);
        gate.Set();
        Assert.AreEqual("onset onset words", Wait());
        Assert.AreEqual(2.8 + 2 * Ears.PadS, heard[^1].Seconds, 0.1);
    }

    [TestMethod]
    public void Talk_after_a_longer_pause_leaves_the_part_before_as_it_is() {
        gate.Reset();
        Quiet(1); Sound(3); Quiet(2); Sound(1); Quiet(0.2);
        gate.Set(); Wait();   // the first part gets done while the second is being said
        Quiet(1); Wait();
        Assert.AreEqual("""{"type": "words", "text": "好好"}""", Last);
        Assert.AreEqual("4 2", string.Join(' ', heard.Select(h => PyText.Fixed(h.Seconds, 0))));   // each once
    }

    [TestMethod]
    public void Going_on_after_the_words_came_makes_two() {
        Quiet(1); Sound(1); Quiet(0.8); Wait();
        Sound(1); Quiet(1);
        Assert.AreEqual("onset words onset words", Wait());
        Assert.AreEqual(1 + 2 * Ears.PadS, heard[^1].Seconds, 0.1);
    }

    [TestMethod]
    public void Long_talk_is_recognized_in_parts() {
        gate.Reset();
        Quiet(1); Sound(12); Quiet(0.8); Sound(12); Quiet(1);
        gate.Set();
        Wait();
        Assert.AreEqual("""{"type": "words", "text": "好好"}""", Last);
    }

    [TestMethod]
    public void Names_only_for_longer_speech() {
        ears.Names = ["Sheet2"];
        Quiet(1); Sound(0.5); Quiet(1); Wait();
        Sound(2); Quiet(1); Wait();
        Assert.AreEqual("|Sheet2", string.Join('|', heard.Select(h => string.Join(',', h.Names))));
    }

    [TestMethod]
    public void List_of_names_written_out_is_not_believed() {
        ears.Names = ["Sheet2"];
        reply = names => names.Count > 0 ? string.Concat(Enumerable.Repeat("Sheet2", 20)) : "停一下";
        Quiet(1); Sound(1.2); Quiet(1); Wait();
        Assert.AreEqual("""{"type": "words", "text": "停一下"}""", Last);
    }

    [TestMethod]
    public void No_words_loud_or_faint() {
        reply = _ => "";
        Quiet(1); Sound(0.5); Quiet(1); Wait();
        Sound(0.5, 0.012f); Quiet(1);
        Assert.AreEqual("onset unclear onset nothing", Wait());
    }

    [TestMethod]
    public void Mute_drops_what_was_being_said() {
        gate.Reset();
        Quiet(1); Sound(0.5); Quiet(1);
        ears.Mute(true); gate.Set();
        Sound(1);
        Assert.AreEqual("onset nothing", Wait());
        ears.Mute(false); Quiet(1); Sound(0.5); Quiet(1);
        Assert.AreEqual("onset nothing onset words", Wait());
    }

    [TestMethod]
    public void Recognizer_failure_is_told() {
        reply = _ => throw new InvalidOperationException();
        Quiet(1); Sound(0.5); Quiet(1);
        Assert.AreEqual("onset error", Wait());
        reply = _ => "好";
        Sound(0.5); Quiet(1);
        Assert.AreEqual("onset error onset words", Wait());
    }

    [TestMethod]
    public void As_Python_measures_and_cuts() => Golden.Check("ears_sound", q => {
        var x = Made.Sound(q!);
        float db = Samples.Db(x);
        double level = PyText.Round(Math.Clamp((db + 50) / 35, 0f, 1f), 2);   // as Microphone.Hear() has it, which ears_mic checks
        return new JsonArray(Made.Sha(x), Made.Bits(Samples.Power(x)), Made.Bits(db), level, new JsonArray([.. Ears.Parts(x).Select(p => (JsonNode)p.Length)]),
                             Microphone.Cut(x), Made.Sha(Samples.Wav(x.AsSpan(0, Math.Min(x.Length, Ears.Rate)), Ears.Rate)));
    }, 4);

    [TestMethod]
    public void As_Python_hears() => Golden.Check("ears_steps", q => new EarsCase(q!).Run(), 4);
}

/// <summary>A detector that says what was written down for it, whatever it hears.</summary>
sealed class Told(Queue<JsonNode> answers) : IDetector {
    public Voiced Step(float[] block) {
        static List<(long, long)> Spans(JsonNode? all) => [.. all!.AsArray().Select(s => ((long)s![0]!, (long)s[1]!))];
        return answers.TryDequeue(out var a) ? new((bool)a[0]!, Spans(a[1]), Spans(a[2])) : new(false, [], []);
    }
}

/// <summary>One line of golden_ears.py done again: its steps in turn on this thread, and what happened.</summary>
abstract class VoiceCase {
    protected readonly JsonNode q;
    protected readonly JsonArray log = [];
    protected readonly Func<IDetector> detector;
    readonly Queue<JsonNode> replies;

    protected VoiceCase(JsonNode q) {
        this.q = q;
        replies = new(q["replies"]!.AsArray()!);
        if (q["answers"] is JsonArray all) {
            var answers = new Queue<JsonNode>(all!);
            detector = () => new Told(answers);
        } else {
            detector = () => new Loud();
        }
    }

    protected string Recognize(float[] x, IReadOnlyList<string> names) {
        log.Add(new JsonArray("heard", x.Length, Made.Sha(x), Made.Names(names)));
        var reply = replies.TryDequeue(out var r) ? r : new JsonArray("say", "好");
        if ((string)reply[0]! == "during") {
            Steps(reply[1]!);
            reply = reply[2]!;
        }
        return (string)reply[0]! == "fail" ? throw new RuntimeError() : (string)reply[1]!;
    }

    sealed class RuntimeError : Exception;   // so that it is called as in Python

    protected void Steps(JsonNode steps) {
        foreach (var step in steps.AsArray())
            try {
                Step((string)step![0]!, step.AsArray());
            } catch (Exception e) when (e is ArgumentException or InvalidOperationException or NullReferenceException) {
                log.Add("raised");
            }
    }

    protected static IEnumerable<float[]> Blocks(JsonArray step) => Made.Sound(new JsonArray(new JsonArray([.. step.Skip(1).Select(x => x!.DeepClone())]))).Chunk(Ears.Block);

    protected static void Drain(Ears? ears) {
        while (ears?.Left > 0) ears.Next();
    }

    protected abstract void Step(string kind, JsonArray step);
}

sealed class EarsCase : VoiceCase {
    readonly Ears ears;

    public EarsCase(JsonNode q) : base(q) => ears = new Ears(detector, Recognize, log.Add, _ => { });

    public JsonArray Run() {
        Steps(q["steps"]!);
        Drain(ears);
        return log;
    }

    protected override void Step(string kind, JsonArray step) {
        switch (kind) {
            case "sound":
                foreach (var b in Blocks(step)) ears.Feed(b);
                break;
            case "same":
                var block = new float[Ears.Block];
                for (int i = 0; i < (int)step[1]!; i++) ears.Feed(block);
                break;
            case "mute":
                ears.Mute((bool)step[1]!);
                break;
            case "names":
                ears.Names = [.. step[1]!.AsArray().Select(n => (string)n!)];
                break;
            case "drain":
                Drain(ears);
                break;
            default:
                throw new NotSupportedException(kind);
        }
    }
}
