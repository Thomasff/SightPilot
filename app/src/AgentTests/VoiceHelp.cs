using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>A detector by loudness, with the timing of the real one.</summary>
sealed class Loud : IDetector {
    sealed class One(double gap) {
        long n, start;
        int quiet, run;
        bool on;

        public (bool, List<(long, long)>) Step(float[] block) {
            n++;
            var ended = new List<(long, long)>();
            if (block.Max(Math.Abs) > 0.01f) {
                (run, quiet) = (run + 1, 0);
                if (!on && run * Ears.Block >= Ears.NeedS * Ears.Rate) (on, start) = (true, (n - run) * Ears.Block);
            } else {
                (quiet, run) = (quiet + 1, 0);
                if (on && quiet * Ears.Block >= gap * Ears.Rate) {
                    on = false;
                    ended.Add((start, (n - quiet) * Ears.Block - start));
                }
            }
            return (on, ended);
        }
    }

    readonly One full = new(Ears.GapS), brief = new(Ears.DraftS);

    public Voiced Step(float[] block) {
        var (talking, ended) = full.Step(block);
        return new(talking, ended, brief.Step(block).Item2);
    }
}

/// <summary>What golden_ears.py has too: sound by recipe, and what is told of it.</summary>
static class Made {
    public static float[] Sound(JsonNode recipe) {
        var all = new List<float>();
        foreach (var p in recipe.AsArray()) {
            string kind = (string)p![0]!;
            int n = (int)p[1]!;
            double level = (double)p[2]!;
            uint more = p.AsArray().Count > 3 ? (uint)p[3]! : 0;
            for (uint i = 0; i < n; i++)
                all.Add((float)(kind switch {
                    "flat" => level,
                    "noise" => (Mixed(i * 2654435761 + more) / 2147483648.0 - 1) * level,
                    "wave" => Bow((i * more & 0xffff) / 32768.0 - 1) * level,
                    "click" => i % more == 0 ? level : 0.0,
                    _ => throw new ArgumentException(kind),
                }));
        }
        return [.. all];
    }

    static double Bow(double p) => 4 * p * (1 - Math.Abs(p));

    static uint Mixed(uint h) {
        h = (h ^ h >> 15) * 2246822519;
        h = (h ^ h >> 13) * 3266489917;
        return h ^ h >> 16;
    }

    public static string Sha(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data))[..16];
    public static string Sha(float[] x) => Sha(MemoryMarshal.AsBytes(x.AsSpan()));
    public static JsonNode Bits(float x) => float.IsNaN(x) ? "nan" : BitConverter.SingleToUInt32Bits(x);
    public static JsonArray Names(IEnumerable<string> names) => [.. names.Select(n => (JsonNode)n)];
}

/// <summary>Waits for what is on its way, however long this computer takes; the limit is for a test that hangs.</summary>
static class Until {
    public static void True(Func<bool> done, string what = "it did not happen") {
        if (!SpinWait.SpinUntil(done, 30_000)) Assert.Fail(what);
    }
}

/// <summary>Stands in for llama-server on this computer: tells of each request and sends back the bytes it is given, then
/// closes the connection. No bytes, and it says nothing.</summary>
sealed class FakeServer : IDisposable {
    readonly Socket listener = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    readonly Func<string, string, byte[], byte[]?> answer;
    readonly List<Socket> silent = [];
    volatile bool over;

    public FakeServer(int port, Func<string, string, byte[], byte[]?> answer) {
        this.answer = answer;
        listener.Bind(new IPEndPoint(IPAddress.Loopback, port));
        listener.Listen();
        new Thread(Serve) { IsBackground = true }.Start();
    }

    void Serve() {
        while (!over)
            try {
                var c = listener.Accept();
                if (Answer(c)) c.Dispose();
                else lock (silent) silent.Add(c);
            } catch (Exception e) when (e is SocketException or ObjectDisposedException or IOException) { }   // it was closed, or the other side was
    }

    bool Answer(Socket c) {
        using var stream = new NetworkStream(c);
        string Line() {
            var line = new StringBuilder();
            for (int b; (b = stream.ReadByte()) is not ('\n' or -1);) line.Append((char)b);
            return line.ToString().TrimEnd('\r');
        }
        var first = Line().Split(' ');
        int size = 0;
        for (string line; (line = Line()) != "";)
            if (line.StartsWith("content-length:", StringComparison.OrdinalIgnoreCase)) size = int.Parse(line[15..]);
        var body = new byte[size];
        stream.ReadExactly(body);
        if (answer(first[0], first[1], body) is not { } raw) return false;
        c.Send(raw);
        string said = Encoding.Latin1.GetString(raw);
        int end = said.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (said.EndsWith("\r\n0\r\n\r\n", StringComparison.Ordinal) || end > 0 && said[..end].EndsWith($"Content-Length: {said.Length - end - 4}", StringComparison.Ordinal)) {
            // Complete, so the other end closes first and the connection leaves nothing behind. Windows keeps the port of one
            // closed from here for minutes, and thousands of them use up the ports of the computer.
            stream.ReadByte();
            c.LingerState = new(true, 0);
        }
        return true;
    }

    public static byte[] Ok(string body) => Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}");

    public void Dispose() {
        over = true;
        listener.Dispose();
        lock (silent) silent.ForEach(s => s.Dispose());
    }
}
