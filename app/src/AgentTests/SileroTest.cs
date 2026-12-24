using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>What golden_listen.py has too: the recordings and the model, neither of which is in the repository.</summary>
static class Recorded {
    public const string Models = "E:/Develop/models", Model = Models + "/k2-fsa/silero_vad.onnx";
    static readonly string voice = Path.Combine(TestEnv.Repo, @".lab\runs\voice");

    public static void Needed() {
        if (!File.Exists(Model) || !Directory.Exists(Path.Combine(voice, "tts"))) Assert.Inconclusive("no model, or no recordings: see experiments/voice/README.md");
    }

    public static float[] Made(JsonNode parts) => [.. parts.AsArray().SelectMany(p => {
        if ((string)p![0]! != "wav") return AgentTests.Made.Sound(new JsonArray(p.DeepClone()));
        var x = Player.Load(Path.Combine(voice, (string)p[1]!));
        float gain = (float)p[2]!;
        for (int i = 0; i < x.Length; i++) x[i] *= gain;
        if ((double)p[3]! == 0) return x;
        var noise = AgentTests.Made.Sound(new JsonArray(new JsonArray("noise", x.Length, p[3]!.DeepClone(), p[4]!.DeepClone())));
        for (int i = 0; i < x.Length; i++) x[i] += noise[i];
        return x;
    })];
}

/// <summary>The voice detector on recordings of voices that were made, and on what is none.</summary>
[TestClass]
public class SileroTest {
    [TestMethod]
    public void Finds_what_Python_finds_at_the_same_block() {
        Recorded.Needed();
        Golden.Check("silero", parts => {
            var x = Recorded.Made(parts!);
            using var vad = new Silero(Recorded.Model);
            var found = new JsonArray();
            bool was = false;
            for (int i = 0; i < x.Length / Ears.Block; i++) {
                var (on, ended, paused) = vad.Step(x[(i * Ears.Block)..((i + 1) * Ears.Block)]);
                if (on != was || ended.Count > 0 || paused.Count > 0) found.Add(new JsonArray(i, on, Pieces(ended), Pieces(paused)));
                was = on;
            }
            return found;
        }, 4);
    }

    static JsonArray Pieces(IEnumerable<(long, long)> all) => [.. all.Select(p => new JsonArray(p.Item1, p.Item2))];

    /// <summary>Without a word the library would only never find a voice.</summary>
    [TestMethod]
    public void No_model_is_an_error() {
        using var folder = new TempFolder();
        foreach (string path in new[] { folder.At("silero_vad.onnx"), folder.Put("other.onnx", "nonsense"), "" })
            Assert.ThrowsException<InvalidOperationException>(() => new Silero(path), path);
    }

    [TestMethod]
    public void The_model_may_lie_in_a_folder_of_any_name() {
        Recorded.Needed();
        using var folder = new TempFolder();
        using var vad = new Silero(folder.Put("模型 한국é/silero_vad.onnx", File.ReadAllBytes(Recorded.Model)));
        var x = Recorded.Made(PyJson.Parse("""[["wav", "tts/huihui_chat.wav", 1, 0, 0]]""")!);
        Assert.IsTrue(x.Chunk(Ears.Block).Where(b => b.Length == Ears.Block).Count(b => vad.Step(b).Talking) > 50);
    }

    [TestMethod]
    public void Nothing_is_asked_of_it_once_it_is_gone() {
        Recorded.Needed();
        var vad = new Silero(Recorded.Model);
        vad.Dispose();
        vad.Dispose();
        Assert.ThrowsException<ObjectDisposedException>(() => vad.Step(new float[Ears.Block]));
    }
}
