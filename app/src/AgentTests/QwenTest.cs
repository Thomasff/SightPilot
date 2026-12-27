using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>The recognizer with a small server of our own in place of llama-server, which is never started here.</summary>
[TestClass]
public class QwenTest {
    readonly List<string> asked = [];   // slot, names and whether there is sound; "stop"
    readonly ManualResetEventSlim gate = new(true);
    int broken;
    readonly float[] sound = new float[1600];
    readonly Qwen q = new(".", ".", 4);
    readonly List<FakeServer> servers = [];
    int starts;

    public QwenTest() => q.Launch = args => {
        starts++;
        var server = new FakeServer(int.Parse(args[^1]), Answer);
        servers.Add(server);
        return new(() => false, () => {
            Tell("stop");
            server.Dispose();
        });
    };

    [TestCleanup]
    public void Close() {
        gate.Set();
        foreach (var s in servers) s.Dispose();
    }

    void Tell(string what) {
        lock (asked) asked.Add(what);
    }

    string Asked() {
        lock (asked) return string.Join('|', asked);
    }

    byte[]? Answer(string method, string path, byte[] body) {
        if (method == "GET") return FakeServer.Ok("{}");
        var m = PyJson.Parse(Encoding.UTF8.GetString(body))!;
        var messages = m["messages"]!.AsArray();
        string text = (string)messages[0]!["content"]!;
        if (messages.Count > 1 && ((string)messages[1]!["content"]![0]!["input_audio"]!["data"]!).Length > 40_000) return FakeServer.Ok("""{"choices": [{"message": {"content": ""}}]}""");   // the first second of nothing
        gate.Wait();
        Tell($"{m["id_slot"]} {text}{(messages.Count > 1 ? " sound" : "")}");
        return Interlocked.Decrement(ref broken) >= 0 ? Encoding.ASCII.GetBytes("HTTP/1.1 500 x\r\nContent-Length: 0\r\n\r\n") : FakeServer.Ok("""{"choices": [{"message": {"content": " 好 "}}]}""");
    }

    string Slots() => string.Join(' ', asked.Select(a => a.Split(' ')[0]));

    [TestMethod]
    public void Every_list_keeps_its_slot() {
        foreach (var names in (string[][])[[], ["甲", "乙"], ["丙", "丁"], ["戊", "己"], ["甲", "乙"], ["庚", "辛"], ["丙", "丁"], []])
            Assert.AreEqual("好", q.Text(sound, names));
        Assert.AreEqual("0 1 2 3 1 2 3 0", Slots());   // the one not used for longest goes
        Assert.AreEqual(1, starts);
    }

    [TestMethod]
    public void A_list_a_little_changed_takes_the_slot_of_the_old_one() {
        foreach (var names in (string[][])[["保存", "撤消", "A1"], ["丙"], ["保存", "撤消", "B7"]]) q.Text(sound, names);
        Assert.AreEqual("1 2 1", Slots());
    }

    [TestMethod]
    public void Names_are_computed_ahead_once_and_after_what_waits() {
        gate.Reset();
        var t = new Thread[] { new(() => q.Text(sound, [])), new(() => q.Text(sound, [])) };
        t[0].Start();
        Until.True(() => q.Busy);
        t[1].Start();
        Until.True(() => q.Asked == 1);
        q.Warm(["旧"]); q.Warm(["甲"]);
        gate.Set();
        Until.True(() => q.Idle);
        Assert.AreEqual("0  sound|0  sound|1 甲", Asked());
        q.Warm(["甲"]);
        Until.True(() => q.Idle);
        Assert.AreEqual(3, asked.Count);
    }

    [TestMethod]
    public void Started_anew_once_when_it_fails() {
        broken = 1;
        Assert.AreEqual("好", q.Text(sound, []));
        Assert.AreEqual(1, asked.Count(a => a == "stop"));
        broken = 2;
        Assert.ThrowsException<IOException>(() => q.Text(sound, []));
        Assert.AreEqual("好", q.Text(sound, []));   // not stuck
        Assert.AreEqual(4, starts);
    }

    [TestMethod]
    public void A_server_that_does_not_get_ready_is_given_up() {
        int ended = 0;
        q.StartMs = 0;
        q.Launch = args => {
            servers.Add(new FakeServer(int.Parse(args[^1]), (_, _, _) => Encoding.ASCII.GetBytes("HTTP/1.1 503 x\r\nContent-Length: 0\r\n\r\n")));
            return new(() => false, () => ended++);
        };
        Assert.AreEqual("llama-server did not start", Assert.ThrowsException<IOException>(() => q.Text(sound, [])).Message);
        Assert.AreEqual(2, ended);
    }

    [TestMethod]
    public void A_server_that_says_nothing_is_not_waited_for_forever() {
        (q.StartMs, q.AnswerMs) = (0, 50);
        q.Launch = args => {
            servers.Add(new FakeServer(int.Parse(args[^1]), (_, _, _) => null));
            return new(() => false, () => { });
        };
        Assert.ThrowsException<IOException>(() => q.Text(sound, []));
    }

    /// <summary>Has every request but /health answered by hand. The stream is that of the connection.</summary>
    void By(Action<NetworkStream> answer) => q.Launch = args => {
        starts++;
        var listener = new TcpListener(IPAddress.Loopback, int.Parse(args[^1]));
        listener.Start();
        Daemon.Start(() => {
            while (true) {
                TcpClient c;
                try {
                    c = listener.AcceptTcpClient();
                } catch (Exception e) when (e is SocketException or InvalidOperationException) {   // it was closed
                    return;
                }
                using (c) {
                    c.LingerState = new(true, 0);
                    var stream = c.GetStream();
                    var line = new StringBuilder();
                    while (!line.ToString().Contains('\n')) line.Append((char)stream.ReadByte());
                    try {
                        if (line.ToString().StartsWith("GET", StringComparison.Ordinal)) stream.Write(FakeServer.Ok("{}"));
                        else answer(stream);
                        while (stream.ReadByte() >= 0) { }
                    } catch (IOException) { }   // the other end gave up
                }
            }
        });
        return new(() => false, listener.Dispose);
    };

    [TestMethod]
    public void The_time_counts_for_every_step_and_not_for_all_of_them() {
        q.AnswerMs = 400;
        By(s => {
            foreach (byte b in FakeServer.Ok("""{"choices": [{"message": {"content": "x"}}]}""")) {
                s.WriteByte(b);
                Thread.Sleep(5);   // 15 where the clock is coarse
            }
        });
        var clock = Stopwatch.StartNew();
        Assert.AreEqual("x", q.Text(sound, []));
        Assert.IsTrue(clock.ElapsedMilliseconds > 2 * q.AnswerMs, $"{clock.ElapsedMilliseconds}");
        Assert.AreEqual(1, starts);
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("HTTP/1.1 200 OK\r\nContent-Le")]
    [DataRow("HTTP/1.1 200 OK\r\nContent-Length: 50\r\n\r\n{")]
    [DataRow("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n1\r\n{\r\n")]
    public void An_answer_that_stops_in_the_middle_is_given_up(string part) {
        q.AnswerMs = 150;
        By(s => s.Write(Encoding.ASCII.GetBytes(part)));
        var clock = Stopwatch.StartNew();
        Assert.ThrowsException<IOException>(() => q.Text(sound, []));
        Assert.AreEqual(2, starts);
        Assert.IsTrue(clock.ElapsedMilliseconds < 20_000, $"{clock.ElapsedMilliseconds}");
        Assert.IsTrue(q.Idle);
    }

    [TestMethod]
    public void A_server_that_does_not_take_the_sound_is_given_up() {
        q.AnswerMs = 150;
        gate.Reset();   // until the end of the test
        By(_ => gate.Wait());
        Assert.ThrowsException<IOException>(() => q.Text(new float[4_000_000], []));
        Assert.IsTrue(q.Idle);
    }

    [TestMethod]
    public void Many_at_once_go_one_after_the_other() {
        int within = 0, most = 0;
        By(s => {
            most = Math.Max(most, Interlocked.Increment(ref within));
            Thread.Sleep(1);
            Interlocked.Decrement(ref within);
            s.Write(FakeServer.Ok("""{"choices": [{"message": {"content": "x"}}]}"""));
        });
        Parallel.For(0, 24, new() { MaxDegreeOfParallelism = 6 }, i => {
            q.Warm([$"{i}"]);
            Assert.AreEqual("x", q.Text(sound, i % 2 == 0 ? [] : [$"{i / 4}"]));
        });
        Until.True(() => q.Idle);
        Assert.AreEqual("1 1", $"{most} {starts}");
    }

    [TestMethod]
    public void Takes_whichever_of_the_two_is_there() {
        using var dir = new TempFolder();
        string Asked() {
            string[] got = [];
            var one = new Qwen(dir.Path, ".", 4) { Launch = args => throw new IOException(string.Join('|', got = args)) };
            Assert.ThrowsException<IOException>(() => one.Text(sound, []));
            return $"{Path.GetRelativePath(dir.Path, got[2])} {Path.GetRelativePath(dir.Path, got[4])}";
        }
        const string old = "Qwen3-ASR-0.6B-Q8_0.gguf mmproj-Qwen3-ASR-0.6B-Q8_0.gguf", now = "Qwen3-ASR-0.6B.Q4_K_M.gguf Qwen3-ASR-0.6B.mmproj-Q8_0.gguf";
        foreach (string name in old.Split(' ')) dir.Put(name, "");
        Assert.AreEqual(old, Asked());
        dir.Put(now.Split(' ')[0], "");   // half of it
        Assert.AreEqual(old, Asked());
        dir.Put(now.Split(' ')[1], "");
        Assert.AreEqual(now, Asked());
    }

    [TestMethod]
    [DataRow("language Chinese<asr_text>停。", "停。")]
    [DataRow("language None<asr_text>", "")]
    [DataRow("language Chinese,English<asr_text> 打开 README。 ", "打开 README。")]
    [DataRow("language Chinese 是什么意思", "language Chinese 是什么意思")]
    [DataRow("他说 language Chinese<asr_text>", "他说 language Chinese<asr_text>")]
    public void The_language_told_ahead_is_left_out(string said, string text) {
        By(s => s.Write(FakeServer.Ok($$$"""{"choices": [{"message": {"content": "{{{said}}}"}}]}""")));
        Assert.AreEqual(text, q.Text(sound, []));
    }

    [TestMethod]
    public void The_program_is_ended_for_good() {
        var server = Qwen.Open(["ping", "-n", "60", "127.0.0.1"]);
        Assert.IsFalse(server.Ended());
        var clock = Stopwatch.StartNew();
        server.Kill();   // waits for it
        Assert.IsTrue(clock.ElapsedMilliseconds < 20_000);
        var gone = Qwen.Open(["whoami"]);
        Until.True(gone.Ended);
        gone.Kill();
    }

    [TestMethod]
    public void A_program_that_ends_at_once_is_not_waited_for() {
        using var dir = new TempFolder();
        File.Copy(Path.Join(Environment.SystemDirectory, "whoami.exe"), dir.At("llama-server.exe"));   // it does not know these arguments
        var real = new Qwen(".", dir.Path, 4);
        Assert.AreEqual("llama-server did not start", Assert.ThrowsException<IOException>(() => real.Text(sound, [])).Message);
        Assert.IsTrue(real.Idle);
        Assert.ThrowsException<IOException>(() => new Qwen(".", dir.At("none"), 4).Text(sound, []));
    }

    [TestMethod]
    public void As_Python_asks() => Golden.Check("ears_qwen", q => new QwenCase(q!).Run(), 8);
}

/// <summary>The server answers what was written down for it, byte by byte, and closes the connection.</summary>
sealed class QwenCase(JsonNode q) {
    const string Head = "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\n";
    static readonly byte[] Good = Raw("{\"choices\": [{\"message\": {\"content\": \" 好 \"}}]}"), GoodHealth = Raw("{\"status\":\"ok\"}");

    readonly JsonArray log = [];
    readonly Queue<JsonNode> posts = new(q["posts"]!.AsArray()!), healths = new(q["healths"]!.AsArray()!), starts = new(q["starts"]!.AsArray()!);
    bool told;

    static byte[] Raw(string body) => Encoding.UTF8.GetBytes($"{Head}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}");

    byte[] Answer(string method, string path, byte[] body) {
        if (method == "GET") {
            log.Add(new JsonArray(method, path, body.Length));
            return healths.TryDequeue(out var h) ? Encoding.Latin1.GetBytes((string)h!) : GoodHealth;
        }
        var m = PyJson.Parse(Encoding.UTF8.GetString(body))!;
        log.Add(new JsonArray(method, path, (int)m["id_slot"]!, (string)m["messages"]![0]!["content"]!, (int)m["max_tokens"]!, Made.Sha(body)));
        return posts.TryDequeue(out var p) ? Encoding.Latin1.GetBytes((string)p!) : Good;
    }

    public JsonArray Run() {
        var qwen = new Qwen((string)q["models"]!, (string)q["llama"]!, (int)q["threads"]!);
        FakeServer? server = null;
        bool ended = false, dead = false;
        qwen.Launch = args => {
            string how = starts.TryDequeue(out var s) ? (string)s! : "ok";
            log.Add(told ? new JsonArray("start") : new JsonArray([(JsonNode)"start", .. Made.Names(args[..^1]).Select(a => a!.DeepClone())]));
            told = true;
            if (how == "missing") throw new FileNotFoundException();
            var mine = server = new FakeServer(int.Parse(args[^1]), Answer);
            ended = how == "dead";
            return new(() => ended, () => {
                log.Add("kill");
                mine.Dispose();
                if (server == mine) server = null;
            });
        };
        qwen.Begin = _ => { };
        foreach (var step in q["steps"]!.AsArray())
            switch ((string)step![0]!) {
                case "ask":
                    try {
                        log.Add(new JsonArray("said", qwen.Text(Made.Sound(step[1]!), [.. step[2]!.AsArray().Select(n => (string)n!)])));
                    } catch (IOException) {
                        log.Add(new JsonArray("raised", "os"));
                    } catch (Exception e) when (e is KeyNotFoundException or System.Text.Json.JsonException or DecoderFallbackException) {
                        log.Add(new JsonArray("raised", "other"));
                    }
                    log.Add(new JsonArray("timings", qwen.Timings?.DeepClone()));
                    break;
                case "warm":
                    qwen.Warm([.. step[1]!.AsArray().Select(n => (string)n!)]);
                    try {
                        while (!dead && qwen.Due) qwen.Ahead();
                    } catch (Exception e) when (e is KeyNotFoundException or System.Text.Json.JsonException or DecoderFallbackException) {
                        dead = true;
                        log.Add("warm ended");
                    }
                    break;
                case "ends":
                    ended = true;
                    break;
            }
        qwen.Stop();
        server?.Dispose();
        return log;
    }
}
