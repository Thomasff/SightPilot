using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Voice;

/// <summary>
/// The voice as a process of its own, main() of ears.py: orders come in and events go out, one JSON object a line. ears.py tells
/// what they mean. It ends when the orders do, so when the other end is gone, and the recognizer ends with it.
///   SightPilot.Agent --ears --models DIR [--detector FILE] --llama DIR [--threads N] --serve [--play FILE] | --mic | --wav FILE
///     --detector is silero_vad.onnx, if it does not lie with the models
///     --serve waits for orders, --mic listens at once; --play is a recording in place of the microphone
///     --wav listens to a recording at its own speed and ends with it
/// </summary>
public static class Listen {
    const string Usage = "usage: --ears --models DIR [--detector FILE] --llama DIR [--threads N] (--serve | --mic | --wav FILE) [--play FILE]";

    internal sealed record Arguments(string Models, string Llama, int Threads, bool Mic, string? Wav, string? Play, string? Detector = null);

    /// <summary>What a test has others for.</summary>
    internal sealed record Parts(Func<Arguments, (Recognize Text, Action<IReadOnlyList<string>> Warm)> Recognizer, Func<Action<float[]>, IDisposable> Microphone, Func<Others> Others);

    static readonly Parts real = new(a => {
        var qwen = new Qwen(a.Models, a.Llama, a.Threads);
        return (qwen.Text, qwen.Warm);
    }, put => new RawSound().Open(put), () => new Others(new Recording().Processes, Recording.Name));

    /// <summary>The exit code. 2: the arguments are wrong.</summary>
    public static int Main(string[] args) {
        var output = Console.OpenStandardOutput();
        Console.SetOut(Console.Error);   // nothing else may write between the events
        return Run(args, Console.OpenStandardInput(), output, real);
    }

    internal static int Run(string[] args, Stream input, Stream output, Parts parts) {
        if (Read(args) is not { } a) {
            Console.Error.WriteLine(Usage);
            return 2;
        }
        try {
            Run(a, input, output, parts);
            return 0;
        } catch (Exception e) {
            Console.Error.WriteLine(e);
            return 1;
        }
    }

    internal static Arguments? Read(string[] args) {
        string? models = null, llama = null, wav = null, play = null, detector = null;
        int threads = 4;
        bool serve = false, mic = false;
        for (int i = 0; i < args.Length; i++) {
            if (args[i] == "--serve") serve = true;
            else if (args[i] == "--mic") mic = true;
            else {
                int cut = args[i].IndexOf('=');
                string name = cut < 0 ? args[i] : args[i][..cut];
                if (cut < 0 && (++i == args.Length || args[i].StartsWith("--", StringComparison.Ordinal))) return null;
                string value = args[i][(cut + 1)..];
                if (name == "--models") models = value;
                else if (name == "--detector") detector = value;
                else if (name == "--llama") llama = value;
                else if (name == "--wav") wav = value;
                else if (name == "--play") play = value;
                else if (name != "--threads" || !int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out threads)) return null;
            }
        }
        bool one = (serve ? 1 : 0) + (mic ? 1 : 0) + (wav is null ? 0 : 1) == 1;
        return one && models is not null && llama is not null ? new(models, llama, threads, mic, wav, play, detector) : null;
    }

    static void Run(Arguments a, Stream input, Stream output, Parts parts) {
        var lines = new StreamWriter(output, new UTF8Encoding(false)) { AutoFlush = true };
        void Emit(JsonObject e) {
            lock (lines) lines.WriteLine(PyJson.Write(e));
        }
        void Orders(Action<JsonNode?> take, Action? end = null) => Daemon.Start(() => {
            var orders = new StreamReader(input, new UTF8Encoding(false, true), false);
            while (orders.ReadLine() is { } line) take(PyJson.Parse(line));
            end?.Invoke();
        });
        var (text, warm) = parts.Recognizer(a);
        string model = (a.Detector ?? PyPath.Join(a.Models, "k2-fsa", "silero_vad.onnx")).Replace('/', '\\');
        Silero? last = null;
        IDetector Detector() {   // the one before is not used any more. It holds 8 MB the garbage collector knows nothing of
            var made = new Silero(model);
            last?.Dispose();
            return last = made;
        }
        if (a.Wav is not null) {
            Play(a.Wav, new Ears(Detector, text, Emit), text, warm, Emit, Orders);
            return;
        }
        var mic = new Microphone(a.Play is null ? parts.Microphone : put => new Player(a.Play, put), Detector, text, Emit, parts.Others, warm);
        Orders(m => {
            if (m is null) mic.End();
            else mic.Order(m.AsObject());
        }, mic.End);
        if (a.Mic) mic.Order(new JsonObject { ["listen"] = true });
        mic.Run();
    }

    static void Play(string wav, Ears ears, Recognize text, Action<IReadOnlyList<string>> warm, Action<JsonObject> emit, Action<Action<JsonNode?>, Action?> orders) {
        warm([]);
        text(new float[Ears.Rate], []);
        orders(m => {
            if (m!.AsObject().TryGetPropertyValue("names", out var names)) ears.Names = Names.Fit(names!.AsArray().Select(x => x!.GetValue<string>()));
        }, null);
        float[] x = [.. Player.Load(wav), .. new float[2 * Ears.Rate]];
        emit(new JsonObject { ["type"] = "ready" });
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < x.Length - Ears.Block; i += Ears.Block) {
            double left = (i + Ears.Block) / (double)Ears.Rate - Stopwatch.GetElapsedTime(start).TotalSeconds;
            Thread.Sleep(TimeSpan.FromSeconds(Math.Max(0, left)));
            ears.Feed(x[i..(i + Ears.Block)]);
        }
        Thread.Sleep(3000);   // the last words
    }
}
