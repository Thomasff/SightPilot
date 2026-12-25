using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>The voice process with recordings in place of the microphone and a stand-in for the recognizer, on pipes of its own.</summary>
[TestClass]
public class ListenTest {
    sealed class Process : IDisposable {
        readonly AnonymousPipeServerStream orders = new(PipeDirection.Out), events = new(PipeDirection.In);
        readonly AnonymousPipeClientStream input, output;
        readonly MemoryStream raw = new();
        readonly Task<int> run;
        readonly Task reading;
        public readonly ConcurrentQueue<IReadOnlyList<string>> Warmed = new();
        public readonly List<string> Opened = [];

        public Process(string[] args, Recognize? text = null, Func<Action<float[]>, IDisposable>? source = null) {
            input = new(PipeDirection.In, orders.ClientSafePipeHandle);
            output = new(PipeDirection.Out, events.ClientSafePipeHandle);
            var parts = new Listen.Parts(a => (text ?? ((sound, names) => Made.Sha(sound)[..6] + names.Count), Warmed.Enqueue), source ?? (put => {
                lock (Opened) Opened.Add("opened");
                throw new IOException("none here");
            }), () => new Others(() => [], p => $"P{p}"));
            run = Task.Factory.StartNew(() => {
                int code = Listen.Run(args, input, output, parts);
                output.Dispose();
                return code;
            }, TaskCreationOptions.LongRunning);
            reading = Task.Factory.StartNew(() => {
                var buffer = new byte[4096];
                for (int n; (n = events.Read(buffer)) > 0;)
                    lock (raw) raw.Write(buffer, 0, n);
            }, TaskCreationOptions.LongRunning);
        }

        public void Order(JsonNode? order) => orders.Write(Encoding.UTF8.GetBytes(PyJson.Write(order) + "\n"));

        public byte[] Bytes {
            get {
                lock (raw) return raw.ToArray();
            }
        }

        /// <summary>Whole lines only.</summary>
        public List<JsonObject> Events => [.. Encoding.UTF8.GetString(Bytes).Split('\n')[..^1].Select(line => PyJson.Parse(line)!.AsObject())];

        public void Wait(string type, int times = 1) => Until.True(() => Events.Count(e => (string)e["type"]! == type) >= times, type);

        /// <summary>The other end goes. The exit code.</summary>
        public int End() {
            orders.Dispose();
            return Ended();
        }

        public int Ended() {
            Assert.IsTrue(Task.WaitAll([run, reading], 60_000), "it does not end");
            return run.Result;
        }

        public void Dispose() {
            orders.Dispose();
            Task.WaitAll([run, reading], 60_000);
        }
    }

    static string[] Args(params string[] more) => ["--models", Recorded.Models, "--llama", ".", .. more];

    /// <summary>In their own time, so all of them at once.</summary>
    [TestMethod]
    public void Tells_what_Python_tells_of_the_same_recording() {
        Recorded.Needed();
        Golden.Check("listen", q => {
            using var folder = new TempFolder();
            string wav = folder.Put("x.wav", Samples.Wav(Recorded.Made(q!["parts"]!), Ears.Rate)), how = (string)q["how"]!;
            using var p = new Process(Args(how switch { "wav" => ["--wav", wav], "mic" => ["--mic", "--play", wav], _ => ["--serve", "--play", wav] }));
            foreach (var order in q["orders"]!.AsArray()) p.Order(order);
            if (how == "wav") {
                Assert.AreEqual(0, p.Ended());
            } else {
                p.Wait("ready");
                Thread.Sleep(TimeSpan.FromSeconds(new FileInfo(wav).Length / 2.0 / Ears.Rate + 1));
                Assert.AreEqual(0, p.End());
            }
            return new JsonArray([.. p.Events]);
        }, 8);
    }

    [TestMethod]
    public void What_is_said_while_held() {
        Recorded.Needed();
        using var folder = new TempFolder();
        var x = new float[8 * Ears.Rate];
        Array.Fill(x, 0.1f, Ears.Rate / 2, x.Length - Ears.Rate / 2);
        using var p = new Process(Args("--serve", "--play", folder.Put("x.wav", Samples.Wav(x, Ears.Rate))), (sound, names) => "说" + string.Join('|', names));
        p.Order(new JsonObject { ["names"] = new JsonArray("a,b", "王珞珈"), ["warm"] = true });
        Until.True(() => !p.Warmed.IsEmpty);
        Assert.AreEqual(0, p.Bytes.Length);
        p.Order(new JsonObject { ["talk"] = true });
        p.Wait("level", 12);
        p.Order(new JsonObject { ["talk"] = false });
        p.Wait("text");
        Assert.AreEqual(0, p.End());
        Assert.AreEqual("""{"type": "text", "text": "说a b|王珞珈"}""", PyJson.Write(p.Events[^1]));
        Assert.IsTrue(p.Events[..^1].TrueForAll(e => (string)e["type"]! == "level"));
        // UTF-8 without a mark at its start, as it is and not in \u, one a line
        string said = new UTF8Encoding(false, true).GetString(p.Bytes);
        Assert.IsTrue(said.StartsWith("{\"type\": \"level\", ", StringComparison.Ordinal) && said.EndsWith("王珞珈\"}\r\n", StringComparison.Ordinal), said);
    }

    [TestMethod]
    public void No_microphone_is_told_and_the_end_of_the_orders_ends_it() {
        using var p = new Process(Args("--serve"));
        p.Order(new JsonObject { ["talk"] = true });
        p.Wait("error");
        Assert.AreEqual("""{"type": "error", "text": "打不开麦克风：none here", "talk": {"number": 1}}""", PyJson.Write(p.Events[0]));
        Assert.AreEqual(0, p.End());
        Assert.AreEqual(1, p.Opened.Count);
    }

    [TestMethod]
    public void Without_the_model_it_ends_with_an_error() {
        using var folder = new TempFolder();
        using var p = new Process(["--models", folder.Path, "--llama", ".", "--mic"]);
        Assert.AreEqual(1, p.Ended());
        Assert.AreEqual(0, p.Opened.Count);
    }

    [TestMethod]
    public void The_arguments() {
        Assert.AreEqual(new Listen.Arguments("m", "l", 4, false, null, null), Listen.Read(["--models", "m", "--llama", "l", "--serve"]));
        Assert.AreEqual(new Listen.Arguments("m", "l", 2, true, null, "p"), Listen.Read(["--mic", "--play=p", "--threads", "2", "--llama=l", "--models=m"]));
        Assert.AreEqual(new Listen.Arguments("m", "l", 4, false, "a b.wav", null), Listen.Read(["--models", "m", "--llama", "l", "--wav", "a b.wav"]));
        Assert.AreEqual(new Listen.Arguments("m", "l", 4, true, null, null, "d"), Listen.Read(["--models", "m", "--detector", "d", "--llama", "l", "--mic"]));
        foreach (string wrong in new[] { "", "--serve", "--models m --serve", "--models m --llama l", "--models m --llama l --serve --mic", "--models m --llama l --serve --wav x",
                                         "--models m --llama l --serve --threads x", "--models m --llama l --serve --play", "--models m --llama --serve", "--models m --llama l --serve more --other x" })
            Assert.IsNull(Listen.Read(wrong.Split(' ', StringSplitOptions.RemoveEmptyEntries)), wrong);
        Assert.AreEqual(2, Listen.Run([], Stream.Null, Stream.Null, null!));
    }
}
