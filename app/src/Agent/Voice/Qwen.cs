using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Voice;

/// <summary>
/// Qwen3-ASR in a llama-server of our own, on the CPU. Started at the first need, which takes a few seconds, and again if
/// it ended; Warm() does that ahead, and computes the names ahead. Computing the names takes longer than the sound of a
/// short sentence, so a slot of the server keeps them: slot 0 is for no names, each of the others for one list.
/// Threads: Text() and Warm() from any. Text() blocks its caller; Warm() leaves the work to one thread of its own. One of
/// them at a time uses the server, and Text() goes before Warm().
/// </summary>
/// <param name="models">Folder of the models, or the one with the two files of this one: those of now, or those that versions up to 0.1.1 downloaded.</param>
/// <param name="llama">Folder of llama-server.exe.</param>
public sealed partial class Qwen(string models, string llama, int threads) {
    const int Slots = 4;

    /// <summary>The program that was started: whether it ended by itself, and how to end it and wait for that.</summary>
    internal sealed record Server(Func<bool> Ended, Action Kill);

    Server? server;
    int port;
    List<(int Slot, string Names)> lists = [];   // the names in each slot, the least recently used first
    readonly object free = new();
    bool busy;                       // someone uses the server
    int asked;                       // sounds waiting for it
    IReadOnlyList<string>? ahead;    // names to compute when nobody uses it
    bool worker;

    internal int StartMs = 60_000, AnswerMs = 20_000;
    internal Func<string[], Server> Launch = Open;
    internal Action<Action> Begin = Daemon.Start;

    /// <summary>What the server says of the last request.</summary>
    public JsonNode? Timings { get; private set; } = new JsonObject();

    /// <summary>Whether there are names to compute and nobody is in the way.</summary>
    internal bool Due {
        get {
            lock (free) return ahead is not null && !busy && asked == 0;
        }
    }

    /// <summary>How many sounds wait for the server.</summary>
    internal int Asked {
        get {
            lock (free) return asked;
        }
    }

    internal bool Busy {
        get {
            lock (free) return busy;
        }
    }

    /// <summary>Nothing is under way or waiting.</summary>
    internal bool Idle {
        get {
            lock (free) return ahead is null && !busy && asked == 0;
        }
    }

    static string[] Command(string models, string llama, int threads) {
        string At(string folder, string name) => PyPath.Join(folder, name).Replace('/', '\\');
        (string Text, string Sound)[] kinds = [("Qwen3-ASR-0.6B.Q4_K_M.gguf", "Qwen3-ASR-0.6B.mmproj-Q8_0.gguf"), ("Qwen3-ASR-0.6B-Q8_0.gguf", "mmproj-Qwen3-ASR-0.6B-Q8_0.gguf")];
        var there = from k in kinds
                    from folder in (string[])[models, At(models, @"lightstudio\Qwen3-ASR-0.6B-Q4_K_M-GGUF"), At(models, @"ggml-org\Qwen3-ASR-0.6B-GGUF")]
                    select (Text: At(folder, k.Text), Sound: At(folder, k.Sound));
        var model = there.FirstOrDefault(m => File.Exists(m.Text) && File.Exists(m.Sound), there.Last());
        return [At(llama, "llama-server.exe"), "-m", model.Text, "-mm", model.Sound,
                "-dev", "none", "-ngl", "0", "-t", $"{threads}", "-np", $"{Slots}", "-c", $"{1024 * Slots}", "-cram", "0",
                "--no-ui", "--host", "127.0.0.1", "--port"];
    }

    public void Warm(IReadOnlyList<string>? names = null) {
        lock (free) {
            ahead = [.. names ?? []];
            if (!worker) {
                worker = true;
                Begin(() => {
                    while (true) Ahead();
                });
            }
            Monitor.PulseAll(free);
        }
    }

    /// <summary>Waits until there are names to compute and does that.</summary>
    internal void Ahead() {
        string names;
        lock (free) {
            while (ahead is null || busy || asked > 0) Monitor.Wait(free);
            (names, ahead, busy) = (string.Join(',', ahead), null, true);
        }
        try {
            Start();
            if (names != "" && !lists.Exists(l => l.Names == names)) Ask(names);
        } catch (Exception e) when (Failed(e)) {
            Console.Error.WriteLine("recognizer: " + e.Message);   // told when there is something to recognize
        } finally {
            Done();
        }
    }

    void Done() {
        lock (free) {
            busy = false;
            Monitor.PulseAll(free);
        }
    }

    /// <summary>What is said in the sound.</summary>
    public string Text(float[] sound, IReadOnlyList<string> names) {
        lock (free) {   // both uses of the microphone share it
            asked++;
            while (busy) Monitor.Wait(free);
            busy = true;
            asked--;
        }
        try {
            for (bool last = false; ; last = true)
                try {
                    Start();
                    return Ask(string.Join(',', names), sound);
                } catch (Exception e) when (Failed(e)) {
                    Stop();
                    if (last) throw;
                }
        } finally {
            Done();
        }
    }

    /// <summary>OSError and HTTPException. Send() makes them one.</summary>
    static bool Failed(Exception e) => FileErrors.Any(e) || e is SocketException;

    void Start() {
        if (server is not null && !server.Ended()) return;
        using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)) {
            s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            port = ((IPEndPoint)s.LocalEndPoint!).Port;
        }
        server = Launch([.. Command(models, llama, threads), $"{port}"]);
        lists = [.. Enumerable.Range(1, Slots - 1).Select(slot => (slot, ""))];
        long end = Environment.TickCount64 + StartMs;
        while (true)
            try {
                Send(HttpMethod.Get, "/health");
                break;
            } catch (Exception e) when (Failed(e)) {
                if (server.Ended() || Environment.TickCount64 > end) {
                    Stop();
                    throw new IOException("llama-server did not start");
                }
                Thread.Sleep(100);
            }
        Ask("", new float[Ears.Rate]);   // the first one is slow
    }

    internal void Stop() {
        server?.Kill();
        server = null;
    }

    int Slot(string names) {
        if (names == "") return 0;
        int at = lists.FindIndex(l => l.Names == names);
        if (at < 0) {   // the same window a little changed, or else the list not used for longest
            var same = lists.ConvertAll(l => Same(l.Names, names));
            at = same.IndexOf(same.Max());
            if (same[at] < PyText.Len(names) / 2.0) at = 0;
        }
        int slot = lists[at].Slot;
        lists.RemoveAt(at);
        lists.Add((slot, names));
        return slot;
    }

    /// <summary>len(os.path.commonprefix([a, b]))</summary>
    static int Same(string a, string b) => PyText.Chars(a).AsSpan().CommonPrefixLength(PyText.Chars(b));

    /// <summary>What the files of now say ahead of the text. The old ones have llama-server leave it out.</summary>
    [GeneratedRegex(@"^\s*language [^<]*<asr_text>")]
    private static partial Regex Told();

    /// <summary>The text; without sound the names are only computed.</summary>
    string Ask(string names, float[]? sound = null) {
        var messages = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = names });
        if (sound is not null) {
            var audio = new JsonObject { ["data"] = Convert.ToBase64String(Samples.Wav(sound, Ears.Rate)), ["format"] = "wav" };
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "input_audio", ["input_audio"] = audio }) });
        }
        var r = Send(HttpMethod.Post, "/v1/chat/completions", new JsonObject {
            ["messages"] = messages, ["temperature"] = 0, ["max_tokens"] = sound is null ? 1 : 256, ["cache_prompt"] = true, ["id_slot"] = Slot(names) });
        if (r is not JsonObject said) throw Odd();
        Timings = said.TryGetPropertyValue("timings", out var timings) ? timings : new JsonObject();
        var first = At(r, "choices") is JsonArray { Count: > 0 } choices ? choices[0] : throw Odd();
        return At(At(first, "message"), "content") switch {
            JsonValue v when v.TryGetValue(out string? text) => PyText.Strip(Told().Replace(text, "")),
            null or JsonObject { Count: 0 } or JsonArray { Count: 0 } => "",
            JsonValue v when v.ToJsonString() is "false" or "0" or "0.0" => "",
            _ => throw Odd(),
        };
    }

    static JsonNode? At(JsonNode? from, string key) => from is JsonObject o && o.TryGetPropertyValue(key, out var value) ? value : throw Odd();

    /// <summary>An answer of another shape: KeyError, IndexError, TypeError or AttributeError there. Not a reason to start the
    /// server again.</summary>
    static KeyNotFoundException Odd() => new("the server answered something else");

    JsonNode? Send(HttpMethod method, string path, JsonObject? body = null) {
        // The time counts for every step, as with a timeout on the socket there: only blocking calls keep to that of the socket.
        async ValueTask<Stream> Connect(SocketsHttpConnectionContext c, CancellationToken stop) {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true, SendTimeout = AnswerMs, ReceiveTimeout = AnswerMs };
            try {
                await s.ConnectAsync(c.DnsEndPoint.Host, c.DnsEndPoint.Port, stop).ConfigureAwait(false);
                return new NetworkStream(s, true);
            } catch {
                s.Dispose();
                throw;
            }
        }
        using var client = new HttpClient(new SocketsHttpHandler {
            UseProxy = false, UseCookies = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromMilliseconds(AnswerMs), ConnectCallback = Connect,
        }) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(method, $"http://127.0.0.1:{port}{path}");
        if (body is not null) {
            request.Content = new ByteArrayContent(Encoding.ASCII.GetBytes(PyJson.Write(body, ascii: true)));
            request.Content.Headers.ContentType = new("application/json");
        }
        byte[] data;
        try {
            using var response = client.Send(request);
            using var all = new MemoryStream();
            response.Content.ReadAsStream().CopyTo(all);
            if (response.StatusCode != HttpStatusCode.OK) throw new IOException($"llama-server: {(int)response.StatusCode}");
            data = all.ToArray();
        } catch (Exception e) when (e is HttpRequestException or OperationCanceledException) {
            throw new IOException(e.Message, e);
        }
        int bom = data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xef, 0xbb, 0xbf]) ? 3 : 0;
        return PyJson.Parse(new UTF8Encoding(false, true).GetString(data, bom, data.Length - bom));
    }

    internal static Server Open(string[] args) {
        Job.EndTogether();
        var (process, _) = Child.Start(args);
        bool Ended() => Child.Wait(process, 0);
        return new(Ended, () => {
            if (!Ended() && !Child.Kill(process) && !Ended()) throw new IOException("llama-server cannot be ended");
            Child.Wait(process);
            process.Dispose();
        });
    }
}
