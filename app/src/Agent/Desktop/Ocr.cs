using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.ML.OnnxRuntime;
using SightPilot.Agent.Host;

namespace SightPilot.Agent.Desktop;

/// <summary>Reads the text in pictures with PP-OCRv6 small, on the CPU: one model finds the lines, the other reads them. What is
/// done around them is as in RapidOCR with the settings of experiments/ocr/ocr_server.py, but for lines that are not level: they
/// are cut out by their upright bounds instead of being turned.</summary>
public sealed class Ocr : IDisposable {
    public const string Finder = "PP-OCRv6_det_small.onnx", Recognizer = "PP-OCRv6_rec_small.onnx";

    const int Threads = 4;          // leave the rest of the CPU to the user and the model client
    const int Shortest = 30, Longest = 2000, Step = 32;   // of a side; the finder takes multiples of Step
    const double Widest = 8;        // a picture this many times as wide as high, or lower than Shortest, gets black above and below
    const float Lit = 0.3f, Sure = 0.5f, Read = 0.5f;     // a pixel belongs to text, an area is text, a line was made out
    const double Grow = 1.6;        // the finder marks the middle of a line only
    const int Least = 3;            // pixels an area or a box needs in each direction
    const int SameRow = 10;         // boxes begin in the same row if the next one is not this much lower
    const int High = 48, Wide = 320, Batch = 6;           // what the recognizer takes; at least so wide

    readonly InferenceSession finder, recognizer;
    readonly string[] characters;   // by the recognizer's numbers less one: 0 is none

    /// <param name="folder">Where the two models lie.</param>
    public Ocr(string folder) {
        using var options = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = Threads, EnableCpuMemArena = false, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_FATAL };
        finder = new(Path.Combine(folder, Finder), options);
        recognizer = new(Path.Combine(folder, Recognizer), options);
        characters = [.. recognizer.ModelMetadata.CustomMetadataMap["character"].TrimEnd('\n').Split('\n').Select(c => c.TrimEnd('\r')), " "];
    }

    public void Dispose() {
        finder.Dispose();
        recognizer.Dispose();
    }

    /// <summary>A line of text; the box in the picture's pixels: left, top, right, bottom.</summary>
    public sealed record Line(string Text, int[] Box, double Score);

    /// <summary>Three bytes a pixel, blue first, which the models were trained with.</summary>
    internal sealed record Image(int Width, int Height, byte[] Data) {
        public Image(int width, int height) : this(width, height, new byte[width * height * 3]) { }
        public Span<byte> Row(int y) => Data.AsSpan(y * Width * 3, Width * 3);
    }

    // ---------- as a process of its own ----------

    /// <summary>SightPilot.Agent.exe --ocr folder. {"ready": true} once it can read; then for each line {"png": base64} on stdin one
    /// on stdout: {"lines": [{"text", "box", "score"}]} or {"error": "..."}. Ends with stdin.</summary>
    public static int Main(string[] args) {
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.ASCII);
        using var output = new StreamWriter(Console.OpenStandardOutput(), Encoding.ASCII) { AutoFlush = true, NewLine = "\n" };
        Console.SetOut(Console.Error);   // nothing else may write between the answers
        using var ocr = new Ocr(args[0]);
        ocr.Lines(White());   // so that the first real one does not take longer
        output.WriteLine("""{"ready": true}""");
        while (input.ReadLine() is { } line) {
            JsonObject answer;
            try {
                byte[] png = Convert.FromBase64String(PyJson.Parse(line)!.AsObject()["png"]!.GetValue<string>());
                answer = new() { ["lines"] = new JsonArray([.. ocr.Lines(Decoded(png)).Select(l => new JsonObject {
                    ["text"] = l.Text, ["box"] = new JsonArray([.. l.Box.Select(v => (JsonNode)v)]), ["score"] = Math.Round(l.Score, 3),
                })]) };
            } catch (Exception e) {   // one bad request must not end it
                answer = new() { ["error"] = $"{e.GetType().Name}: {e.Message}" };
            }
            output.WriteLine(PyJson.Write(answer, ascii: true));
        }
        return 0;
    }

    static Image White() {
        var img = new Image(64, 32);
        img.Data.AsSpan().Fill(255);
        return img;
    }

    internal static Image Decoded(byte[] file) {
        var p = PictureFile.Read(file, PictureFile.Look(file));
        var img = new Image(p.Width, p.Height);
        for (int i = 0, at = 0; i < img.Data.Length; i += 3, at += p.Channels)
            (img.Data[i], img.Data[i + 1], img.Data[i + 2]) = (p.Data[at + 2], p.Data[at + 1], p.Data[at]);
        return img;
    }

    // ---------- the steps ----------

    /// <summary>The lines from top to bottom, those of a row from left to right.</summary>
    internal List<Line> Lines(Image whole) {
        var img = Within(whole);
        double wider = (double)whole.Width / img.Width, higher = (double)whole.Height / img.Height;
        int above = 0;
        if (img.Height <= Shortest || (double)img.Width / img.Height > Widest) {
            above = Math.Abs(Math.Max((int)(img.Width / Widest), Shortest) * 2 - img.Height) / 2;
            var padded = new Image(img.Width, img.Height + 2 * above);
            img.Data.CopyTo(padded.Data, above * img.Width * 3);
            img = padded;
        }
        var boxes = Ordered(Find(img));
        var read = Recognize([.. boxes.Select(b => Cut(img, b))]);
        var lines = new List<Line>();
        for (int i = 0; i < boxes.Count; i++) {
            var ((text, score), b) = (read[i], boxes[i]);
            if (score < Read || string.IsNullOrWhiteSpace(text)) continue;
            int X(int v) => (int)Math.Round(Math.Clamp(v * wider, 0, whole.Width));
            int Y(int v) => (int)Math.Round(Math.Clamp((v - above) * higher, 0, whole.Height));
            lines.Add(new(text, [X(b[0]), Y(b[1]), X(b[2]), Y(b[3])], score));
        }
        return lines;
    }

    /// <summary>With no side longer than Longest and none shorter than Shortest.</summary>
    static Image Within(Image img) {
        if (Math.Max(img.Width, img.Height) > Longest) img = Scaled(img, (double)Longest / Math.Max(img.Width, img.Height));
        if (Math.Min(img.Width, img.Height) < Shortest) img = Scaled(img, (double)Shortest / Math.Min(img.Width, img.Height));
        return img;
    }

    /// <summary>To sizes the finder takes.</summary>
    static Image Scaled(Image img, double by) {
        int Side(int n) => Math.Max(Step, (int)Math.Round((int)(n * by) / (double)Step) * Step);
        return Resize(img, Side(img.Width), Side(img.Height));
    }

    /// <summary>Boxes around the lines of text.</summary>
    List<int[]> Find(Image img) {
        var small = Scaled(img, Math.Min(1, (double)Longest / Math.Max(img.Width, img.Height)));
        int w = small.Width, h = small.Height;
        var values = new float[3 * w * h];
        Values(small, values, w);
        using var results = Run(finder, values, [1, 3, h, w]);
        var p = results[0].GetTensorDataAsSpan<float>();   // for each pixel, how sure it is of text there
        var lit = new bool[w * h];
        for (int i = 0; i < lit.Length; i++) lit[i] = p[i] > Lit;
        // Each lit one also lights those to its right and below, which joins what only just is not one.
        for (int y = h - 1; y >= 0; y--)
            for (int x = w - 1; x >= 0; x--) {
                int at = y * w + x;
                lit[at] = lit[at] || x > 0 && lit[at - 1] || y > 0 && (lit[at - w] || x > 0 && lit[at - w - 1]);
            }
        var found = new List<int[]>();
        foreach (var (l, t, r, b) in Areas(lit, w, h)) {
            int wide = r - l, high = b - t;
            if (Math.Min(wide, high) < Least) continue;
            double sum = 0;
            for (int y = t; y <= b; y++)
                foreach (float v in p.Slice(y * w + l, wide + 1)) sum += v;
            if (sum / ((wide + 1) * (high + 1)) < Sure) continue;
            double more = wide * high * Grow / (2 * (wide + high));
            int X(double v) => (int)Math.Clamp(Math.Round(v / w * img.Width), 0, img.Width - 1);
            int Y(double v) => (int)Math.Clamp(Math.Round(v / h * img.Height), 0, img.Height - 1);
            int[] box = [X(l - more), Y(t - more), X(r + more), Y(b + more)];
            if (box[2] - box[0] > Least && box[3] - box[1] > Least) found.Add(box);
        }
        return found;
    }

    /// <summary>The bounds of what hangs together, also over corners. The last column and row belong to them.</summary>
    internal static List<(int L, int T, int R, int B)> Areas(ReadOnlySpan<bool> lit, int w, int h) {
        var parent = new List<int>();
        var bounds = new List<(int L, int T, int R, int B)>();
        List<(int From, int End, int Area)> before = [], now = [];
        int Root(int i) {
            while (parent[i] != i) i = parent[i] = parent[parent[i]];
            return i;
        }
        for (int y = 0; y < h; y++, (before, now) = (now, before)) {
            now.Clear();
            var row = lit.Slice(y * w, w);
            int first = 0;   // of the runs above, those before it end too far left for all that follow
            for (int x = 0; x < w;) {
                int skip = row[x..].IndexOf(true);
                if (skip < 0) break;
                int from = x + skip, n = row[from..].IndexOf(false), end = n < 0 ? w : from + n, area = parent.Count;
                parent.Add(area);
                bounds.Add((from, y, end - 1, y));
                while (first < before.Count && before[first].End < from) first++;
                for (int i = first; i < before.Count && before[i].From <= end; i++) {
                    int a = Root(area), b = Root(before[i].Area);
                    if (a == b) continue;
                    parent[a] = b;
                    var (p, q) = (bounds[a], bounds[b]);
                    bounds[b] = (Math.Min(p.L, q.L), Math.Min(p.T, q.T), Math.Max(p.R, q.R), Math.Max(p.B, q.B));
                }
                now.Add((from, end, area));
                x = end;
            }
        }
        return [.. Enumerable.Range(0, parent.Count).Where(i => parent[i] == i).Select(i => bounds[i])];
    }

    internal static List<int[]> Ordered(List<int[]> boxes) {
        var down = boxes.OrderBy(b => b[1]).ToList();
        int row = 0;
        var rows = down.Select((b, i) => i > 0 && b[1] - down[i - 1][1] >= SameRow ? ++row : row).ToList();
        return [.. down.Zip(rows).OrderBy(x => x.Second).ThenBy(x => x.First[0]).Select(x => x.First)];
    }

    /// <summary>That part of the picture. A high one is taken for a line that runs upwards and laid down.</summary>
    internal static Image Cut(Image img, int[] box) {
        int w = box[2] - box[0], h = box[3] - box[1];
        if (h < 1.5 * w) {
            var part = new Image(w, h);
            for (int y = 0; y < h; y++) img.Row(box[1] + y).Slice(box[0] * 3, w * 3).CopyTo(part.Row(y));
            return part;
        }
        var laid = new Image(h, w);   // turned to the left
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) img.Row(box[1] + y).Slice((box[0] + x) * 3, 3).CopyTo(laid.Row(w - 1 - x)[(y * 3)..]);
        return laid;
    }

    /// <summary>What each of them says, and how sure that is.</summary>
    (string Text, double Score)[] Recognize(Image[] lines) {
        var read = new (string, double)[lines.Length];
        // Those of about the same shape together: each is as wide as the widest it is read with.
        foreach (int[] some in Enumerable.Range(0, lines.Length).OrderBy(i => (double)lines[i].Width / lines[i].Height).Chunk(Batch)) {
            int width = (int)(High * Math.Max((double)Wide / High, some.Max(i => (double)lines[i].Width / lines[i].Height))), size = 3 * High * width;
            var values = new float[some.Length * size];
            for (int n = 0; n < some.Length; n++) {
                var line = lines[some[n]];
                Values(Resize(line, Math.Min(width, (int)Math.Ceiling(High * ((double)line.Width / line.Height))), High), values.AsSpan(n * size, size), width);
            }
            using var results = Run(recognizer, values, [some.Length, 3, High, width]);
            var shape = results[0].GetTensorTypeAndShape().Shape;   // lines, places along the line, characters
            int places = (int)shape[1], kinds = (int)shape[2];
            var p = results[0].GetTensorDataAsSpan<float>();
            for (int n = 0; n < some.Length; n++) read[some[n]] = Text(p.Slice(n * places * kinds, places * kinds), kinds);
        }
        return read;
    }

    /// <summary>The likeliest character at each place. One that goes on over several places is one; the same twice has none between.</summary>
    (string, double) Text(ReadOnlySpan<float> p, int kinds) {
        var text = new StringBuilder();
        double sum = 0;
        int before = 0, count = 0;
        for (; !p.IsEmpty; p = p[kinds..]) {
            float best = Most(p[..kinds]);
            int kind = p[..kinds].IndexOf(best);
            if (kind != 0 && kind != before) {
                text.Append(characters[kind - 1]);
                sum += best;
                count++;
            }
            before = kind;
        }
        return (text.ToString(), count == 0 ? 0 : sum / count);
    }

    static float Most(ReadOnlySpan<float> v) {
        int x = 0;
        float most = v[0];
        if (v.Length >= Vector<float>.Count) {
            var all = new Vector<float>(v);
            for (; x <= v.Length - Vector<float>.Count; x += Vector<float>.Count) all = Vector.Max(all, new(v[x..]));
            for (int i = 0; i < Vector<float>.Count; i++) most = Math.Max(most, all[i]);
        }
        for (; x < v.Length; x++) most = Math.Max(most, v[x]);
        return most;
    }

    static IDisposableReadOnlyCollection<OrtValue> Run(InferenceSession model, float[] values, long[] shape) {
        using var given = OrtValue.CreateTensorValueFromMemory(values, shape);
        using var options = new RunOptions();
        return model.Run(options, model.InputNames, [given], model.OutputNames);
    }

    /// <summary>The picture as the models take it: each color by itself, from -1 to 1. What is right of it in a wider row stays 0.</summary>
    static void Values(Image img, Span<float> to, int width) {
        for (int color = 0; color < 3; color++)
            for (int y = 0; y < img.Height; y++) {
                var from = img.Row(y);
                var row = to.Slice((color * img.Height + y) * width, img.Width);
                for (int x = 0, at = color; x < row.Length; x++, at += 3) row[x] = from[at] / 127.5f - 1;
            }
    }

    /// <summary>Each pixel is mixed from the four around its place, also when it gets smaller: cv2.resize().</summary>
    internal static Image Resize(Image img, int width, int height) {
        if (width == img.Width && height == img.Height) return img;
        static (int At, int Next, float Share)[] Places(int n, int of) => [.. Enumerable.Range(0, n).Select(i => {
            double v = Math.Clamp((i + 0.5) * of / n - 0.5, 0, of - 1);
            return ((int)v, Math.Min((int)v + 1, of - 1), (float)(v - (int)v));
        })];
        var to = new Image(width, height);
        var across = Places(width, img.Width);
        var down = Places(height, img.Height);
        for (int y = 0; y < height; y++) {
            var (at, next, low) = down[y];
            Span<byte> a = img.Row(at), b = img.Row(next), row = to.Row(y);
            for (int x = 0; x < width; x++) {
                var (l, r, right) = across[x];
                for (int c = 0; c < 3; c++) {
                    float top = a[l * 3 + c] * (1 - right) + a[r * 3 + c] * right, bottom = b[l * 3 + c] * (1 - right) + b[r * 3 + c] * right;
                    row[x * 3 + c] = (byte)MathF.Round(top * (1 - low) + bottom * low);
                }
            }
        }
        return to;
    }
}
