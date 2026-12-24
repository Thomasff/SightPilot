using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Pixels.cs and the reader in it, on made-up pictures only.</summary>
[TestClass]
public class PixelsTest {
    static GrayPicture Plain(int w, int h, byte value) {
        var data = new byte[w * h];
        Array.Fill(data, value);
        return new(w, h, data);
    }

    static GrayPicture Paste(GrayPicture on, byte value, int l, int t, int r, int b) {
        for (int y = t; y < b; y++) on.Data.AsSpan(y * on.Width + l, r - l).Fill(value);
        return on;
    }

    [TestMethod] public void RegionsAreGroupedAndOrdered() {
        var a = Plain(400, 200, 255);
        var b = Paste(Paste(Plain(400, 200, 255), 0, 10, 10, 30, 30), 0, 200, 100, 300, 180);   // small, large
        var found = Pixels.FindRegions(Pixels.Mask(a, b)!);
        Assert.AreEqual(2, found.Count);
        CollectionAssert.AreEqual(new[] { 192, 96, 304, 192 }, found[0].Box);   // grid cells of 16 around the large one
        Assert.AreEqual(100 * 80, found[0].Changed);
        Assert.IsNull(Pixels.Mask(a, Plain(10, 10, 0)));
    }

    [TestMethod] public void NoiseAndACaretAreStill() {
        var a = Plain(400, 200, 200);
        var b = Plain(400, 200, 200 + Pixels.Noise - 1);   // faint shading everywhere
        Assert.AreEqual(0, Pixels.Count(Pixels.Mask(a, b)!));
        Paste(b, 0, 50, 50, 52, 70);   // a caret
        Assert.IsTrue(Pixels.Count(Pixels.Mask(a, b)!) <= Pixels.StillPx);
    }

    // What golden_pixels.py describes and how it sums up a picture.
    static byte[] Tiled(JsonNode? tile, int size) {
        byte[] part = Convert.FromBase64String(tile!.GetValue<string>()), all = new byte[size];
        for (int i = 0; i < size; i++) all[i] = part[i % part.Length];
        return all;
    }

    static int[] Ints(JsonNode? o) => [.. o!.AsArray().Select(x => x!.GetValue<int>())];

    static GrayPicture Picture(JsonNode? o) {
        int w = o![0]!.GetValue<int>(), h = o[1]!.GetValue<int>();
        var img = new GrayPicture(w, h, Tiled(o[2], w * h));
        foreach (var b in o[3]!.AsArray().Select(Ints)) Paste(img, (byte)b[4], b[0], b[1], b[2], b[3]);
        return img;
    }

    static JsonNode Brief(GrayPicture p) =>
        new JsonArray(p.Width, p.Height, p.Data.Length <= 48 ? Convert.ToBase64String(p.Data) : Convert.ToHexStringLower(MD5.HashData(p.Data)));

    static JsonNode Told(GrayPicture m) => new JsonArray([.. Pixels.FindRegions(m).Select(f => new JsonArray(new JsonArray([.. f.Box.Select(x => (JsonNode)x)]), f.Changed))]);

    static JsonNode Tried(Func<JsonNode> ask) {
        try {
            return ask();
        } catch (ToolError e) {
            return new JsonObject { ["error"] = e.Message };
        }
    }

    [TestMethod] public void GrayAsInPython() => Golden.Check("pixels_gray", q => {
        if (q is null) return Brief(Pixels.Gray(MemoryMarshal.AsBytes(Enumerable.Range(0, 1 << 24).ToArray().AsSpan()), 4096, 4096));
        int w = q[0]!.GetValue<int>(), h = q[1]!.GetValue<int>(), stride = q[2]!.GetValue<int>();
        return Brief(Pixels.Gray(Tiled(q[3], stride * h), w, h, stride));
    });

    [TestMethod] public void ChangesAsInPython() => Golden.Check("pixels_diff", q =>
        Pixels.Mask(Picture(q![0]), Picture(q[1])) is { } m ? new JsonArray(Brief(m), Pixels.Count(m), Told(m)) : null, 4);

    [TestMethod] public void PartsAsInPython() => Golden.Check("pixels_parts", q => {
        var img = Picture(q![0]);
        int[] box = Ints(q[1]), size = Ints(q[2]);
        return new JsonArray(Brief(Pixels.Reduce(img)), Pixels.Count(img), Told(img), Tried(() => Brief(img.Crop(box[0], box[1], box[2], box[3]))), Brief(Pixels.Resize(img, size[0], size[1])));
    }, 4);

    [TestMethod] public void NothingAsInPython() => Golden.Check("pixels_empty", q => Tried(() => Told(Plain(q![0]!.GetValue<int>(), q[1]!.GetValue<int>(), 255))));

    /// <summary>A server that tells what it was sent, and leaves a file once its input ends.</summary>
    static Reader Fake(TempFolder dir, string ready = """print('{"ready": true}', flush=True)""", string answer = """print(json.dumps({"lines": [{"text": f"{n} é😀 {raw.hex()}", "box": [1, 2, 3, 4], "score": 0.5}]}), flush=True)""") =>
        new(TestEnv.Python, dir.Put("a b.py", $"""
            import base64, json, pathlib, sys
            here = pathlib.Path(sys.argv[1])
            open(here/"started", "a").write("x")
            print("not for you", file=sys.stderr, flush=True)
            {ready}
            for n, line in enumerate(sys.stdin):
                raw = base64.b64decode(json.loads(line)["png"])
                {answer}
            (here/"ended").write_text("")

            """), dir.Path);

    static string Started(TempFolder dir) {
        if (!File.Exists(dir.At("started"))) return "";
        using var file = new StreamReader(new FileStream(dir.At("started"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite));   // it may still be writing
        return file.ReadToEnd();
    }

    [TestMethod] public void OneServerForAllCalls() {
        using var dir = new TempFolder();
        var r = Fake(dir);
        r.Warm();
        r.Warm();
        Assert.IsTrue(SpinWait.SpinUntil(() => Started(dir) != "", 20000));
        var got = new string[8];
        Parallel.For(0, got.Length, i => got[i] = PyJson.Write(r.Read([(byte)i, 0xff])));
        for (int i = 0; i < got.Length; i++) StringAssert.EndsWith(got[i], $" é😀 0{i}ff\", \"box\": [1, 2, 3, 4], \"score\": 0.5}}]");
        CollectionAssert.AreEquivalent(Enumerable.Range(0, 8).ToArray(), got.Select(x => x["[{\"text\": \"".Length] - '0').ToArray());
        byte[] big = new byte[6_000_000];   // more than a pipe holds
        Assert.AreEqual(2 * big.Length + "0 é😀 ".Length, r.Read(big)[0]!["text"]!.GetValue<string>().Length);
        r.Close();
        Assert.IsTrue(File.Exists(dir.At("ended")));
        Assert.AreEqual("closed", r.Broken);
        Assert.AreEqual(0, r.Read([1]).Count);
        r.Close();
        var unused = Fake(dir);
        unused.Close();
        Assert.AreEqual(0, unused.Read(null).Count);
        Assert.AreEqual("x", Started(dir));
    }

    [TestMethod] public void NobodyElseHoldsItsPipes() {
        using var dir = new TempFolder();
        var r = Fake(dir);
        r.Read(null);
        using var other = Child.Start(["ping", "-n", "30", "127.0.0.1"]).Process;   // started later: with our end of the input it would keep the server waiting
        try {
            r.Close();
            Assert.IsTrue(File.Exists(dir.At("ended")));
        } finally {
            Child.Kill(other);
        }
    }

    [TestMethod] public void NorDoesAParserStartedMeanwhile() {
        for (int i = 0; i < 4; i++) {
            using var dir = new TempFolder();
            using var parser = new Parser();
            using var go = new Barrier(2);
            var r = Fake(dir, answer: "sys.exit()");
            Task.WaitAll(Task.Run(() => { go.SignalAndWait(); parser.Parse("dir"); }), Task.Run(() => { go.SignalAndWait(); r.Read(null); }));
            var last = Task.Run(() => r.Read([1]));   // with the server's end of the output the parser would keep this waiting
            Assert.IsTrue(last.Wait(10000));
            r.Close();
        }
    }

    [TestMethod] public void WhatDoesNotWork() {
        using var dir = new TempFolder();
        void Off(Reader r, string why, bool first = false) {
            if (first) {
                Assert.AreEqual(0, r.Read([1]).Count);
                Assert.IsNull(r.Broken);
            }
            Assert.AreEqual(0, r.Read([1]).Count);
            StringAssert.Contains(r.Broken, why);
            Assert.AreEqual(0, r.Read([1]).Count);
            r.Close();
        }
        Off(new Reader(dir.At("none.exe")), "missing " + dir.At("none.exe"));
        Off(new Reader(dir.Put("text.exe", "no program")), "");
        Off(Fake(dir, "sys.exit()"), "ocr server did not start");
        Off(Fake(dir, "print('{\"ready\": false}', flush=True)"), "ocr server did not start");
        Off(Fake(dir, "print('Traceback', flush=True)"), "");
        Off(Fake(dir, answer: "print('{', flush=True)"), "");
        Off(Fake(dir, answer: "sys.stdout.buffer.write(b'{\"lines\": \"\\xe9\"}\\n'); sys.stdout.flush()"), "");
        Off(Fake(dir, answer: "sys.exit()"), "", true);   // the first time it only has nothing to say
        Assert.AreEqual("xxxxxx", Started(dir));   // each of them once
    }

    [TestMethod] public void ABadPictureDoesNotEndIt() {
        using var dir = new TempFolder();
        var r = Fake(dir, answer: """print('{"error": "bad"}' if raw == b"x" else '{"lines": []}', flush=True)""");
        Assert.AreEqual(0, r.Read("x"u8.ToArray()).Count);
        Assert.AreEqual(0, r.Read("y"u8.ToArray()).Count);
        Assert.IsNull(r.Broken);
        r.Close();
    }

    static bool Runs(int pid) {
        try {
            using var p = System.Diagnostics.Process.GetProcessById(pid);
            return !p.HasExited;
        } catch (ArgumentException) {
            return false;
        }
    }

    [TestMethod] public void OneThatDoesNotEndIsKilled() {
        using var dir = new TempFolder();
        var r = Fake(dir, "import os, time; (here/'pid').write_text(str(os.getpid())); print('{\"ready\": true}', flush=True); time.sleep(60)");
        r.Read(null);
        int pid = int.Parse(File.ReadAllText(dir.At("pid")));
        Assert.IsTrue(Runs(pid));
        r.Close();
        Assert.IsTrue(SpinWait.SpinUntil(() => !Runs(pid), 5000));
        var last = Task.Run(() => r.Read([1]));
        Assert.IsTrue(last.Wait(10000));
        Assert.AreEqual(0, last.Result.Count);
        Assert.IsFalse(File.Exists(dir.At("ended")));
    }

    [TestMethod] public void TheRealOne() {
        string python = Path.Combine(TestEnv.Repo, @".lab\env\rapidocr\Scripts\python.exe"), server = Path.Combine(TestEnv.Repo, @"experiments\ocr\ocr_server.py");
        if (!File.Exists(python) || !File.Exists(server) || !Directory.Exists(@"E:\Develop\models\RapidAI\RapidOCR")) Assert.Inconclusive("no local text recognition here");
        using var dir = new TempFolder();
        string png = dir.At("a.png");
        string draw = dir.Put("draw.py", """
            import sys
            from PIL import Image, ImageDraw, ImageFont
            img = Image.new("RGB", (400, 120), "white")
            ImageDraw.Draw(img).text((40, 40), "Total 4275", "black", ImageFont.truetype("arial.ttf", 36))
            img.save(sys.argv[1])
            """);
        Assert.AreEqual(0u, Child.Run([TestEnv.Python, draw, png]));
        var r = new Reader(python, server);
        try {
            var lines = r.Read(File.ReadAllBytes(png));
            Assert.IsNull(r.Broken);
            Assert.AreEqual("Total4275", string.Concat(lines.Select(x => x!["text"]!.GetValue<string>())).Replace(" ", ""));
            int[] box = Ints(lines[0]!["box"]);
            Assert.IsTrue(box[0] is > 20 and < 50 && box[1] is > 25 and < 55 && box[2] is > 180 and < 260 && box[3] is > 65 and < 95, PyJson.Write(lines));
        } finally {
            r.Close();
        }
    }
}
