using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>A gray picture: one byte a pixel, row by row without gaps.</summary>
public sealed class GrayPicture {
    public GrayPicture(int width, int height, byte[] data) {
        if (data.Length != width * height) throw new ArgumentException($"{data.Length} bytes for {width}x{height}");
        (Width, Height, Data) = (width, height, data);
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    internal Span<byte> Row(int y) => Data.AsSpan(y * Width, Width);

    /// <summary>Image.crop((left, top, right, bottom)): what lies outside is black.</summary>
    public GrayPicture Crop(int left, int top, int right, int bottom) {
        if (right < left) throw new ToolError("Coordinate 'right' is less than 'left'");
        if (bottom < top) throw new ToolError("Coordinate 'lower' is less than 'upper'");
        var part = new GrayPicture(right - left, bottom - top, new byte[(right - left) * (bottom - top)]);
        int from = Math.Max(0, left), to = Math.Min(Width, right);
        if (from < to)
            for (int y = Math.Max(0, top); y < Math.Min(Height, bottom); y++) Row(y)[from..to].CopyTo(part.Row(y - top)[(from - left)..]);
        return part;
    }
}

/// <summary>Pixel comparison for windows read mostly through pictures. Where a window has no useful accessibility tree, its
/// pixels stand in for the view: settle waits until frames stop changing, and the action result says where the picture changed
/// and what text is there. This tells where, never whether it is right; the model looks when it needs to. The numbers come out
/// as with PIL, which the thresholds were checked with on Excel and PowerPoint (vision README).</summary>
public static class Pixels {
    public const int Noise = 20;     // per-pixel gray difference below this is noise (subpixel text, compression, shading)
    public const int StillPx = 64;   // changed pixels between two frames still counted as still: a blinking caret is about 2x20
    public const int Cell = 16;      // changed pixels are grouped on a grid of this many pixels to find regions
    const int Gap = 2;               // changed cells this many cells apart belong to one region: the words of one text block
    public const int Regions = 3;    // regions told, the largest first; the rest are only counted
    const int Bits = 22;             // of the weights in Resize() behind the point

    /// <summary>img.convert("L") of the pixels of a screenshot, 4 bytes each: blue, green, red and one that does not count.</summary>
    /// <param name="stride">Bytes from one row to the next, if there is something between them.</param>
    public static GrayPicture Gray(ReadOnlySpan<byte> bgra, int width, int height, int? stride = null) {
        var img = new GrayPicture(width, height, new byte[width * height]);
        for (int y = 0; y < height; y++) Gray(MemoryMarshal.Cast<byte, uint>(bgra.Slice(y * (stride ?? 4 * width), 4 * width)), img.Row(y));
        return img;
    }

    static void Gray(ReadOnlySpan<uint> from, Span<byte> to) {
        int n = Vector<uint>.Count, x = 0;
        Vector<uint> low = new(0xff), red = new(19595), green = new(38470), blue = new(7471), half = new(0x8000);
        Vector<uint> Four(ReadOnlySpan<uint> at) {
            var v = new Vector<uint>(at);
            return ((v >>> 16 & low) * red + (v >>> 8 & low) * green + (v & low) * blue + half) >>> 16;
        }
        for (; x <= from.Length - 4 * n; x += 4 * n) {
            var part = from.Slice(x, 4 * n);
            Vector.Narrow(Vector.Narrow(Four(part), Four(part[n..])), Vector.Narrow(Four(part[(2 * n)..]), Four(part[(3 * n)..]))).CopyTo(to[x..]);
        }
        for (; x < from.Length; x++) to[x] = (byte)((from[x] >> 16 & 0xff) * 19595 + (from[x] >> 8 & 0xff) * 38470 + (from[x] & 0xff) * 7471 + 0x8000 >> 16);
    }

    /// <summary>Changed pixels between two gray frames of the same size, as a 0/255 image; null when the sizes differ.</summary>
    public static GrayPicture? Mask(GrayPicture a, GrayPicture b) {
        if (a.Width != b.Width || a.Height != b.Height) return null;
        byte[] one = a.Data, two = b.Data, to = new byte[one.Length];
        int x = 0;
        var noise = new Vector<byte>(Noise);
        for (; x <= to.Length - Vector<byte>.Count; x += Vector<byte>.Count) {
            Vector<byte> p = new(one, x), q = new(two, x);
            Vector.GreaterThanOrEqual(Vector.Max(p, q) - Vector.Min(p, q), noise).CopyTo(to, x);
        }
        for (; x < to.Length; x++) to[x] = Math.Abs(one[x] - two[x]) >= Noise ? (byte)255 : (byte)0;
        return new(a.Width, a.Height, to);
    }

    public static int Count(GrayPicture m) => m.Data.AsSpan().Count((byte)255);

    /// <summary>Boxes [l, t, r, b] around groups of changed grid cells (Gap cells apart at most) with their changed pixels,
    /// most first.</summary>
    public static List<(int[] Box, int Changed)> FindRegions(GrayPicture m) {
        int w = m.Width, h = m.Height, cols = (w + Cell - 1) / Cell, rows = (h + Cell - 1) / Cell;
        var grid = w >= Cell && h >= Cell ? Reduce(m) : m;   // mean per cell: nonzero means some change
        if (grid.Width != cols || grid.Height != rows) grid = Resize(grid, cols, rows);
        byte[] px = grid.Data;
        var seen = new bool[px.Length];
        var found = new List<(int[] Box, int Changed)>();
        var stack = new Stack<(int X, int Y)>();
        for (int y = 0; y < rows; y++)
            for (int x = 0; x < cols; x++) {
                if (px[y * cols + x] == 0 || seen[y * cols + x]) continue;
                int l = x, t = y, r = x, b = y;
                seen[y * cols + x] = true;
                stack.Push((x, y));
                while (stack.TryPop(out var c)) {
                    (l, t, r, b) = (Math.Min(l, c.X), Math.Min(t, c.Y), Math.Max(r, c.X), Math.Max(b, c.Y));
                    for (int ny = Math.Max(0, c.Y - Gap); ny <= Math.Min(rows - 1, c.Y + Gap); ny++)
                        for (int nx = Math.Max(0, c.X - Gap); nx <= Math.Min(cols - 1, c.X + Gap); nx++) {
                            int at = ny * cols + nx;
                            if (seen[at] || px[at] == 0) continue;
                            seen[at] = true;
                            stack.Push((nx, ny));
                        }
                }
                int[] box = [l * Cell, t * Cell, Math.Min(w, (r + 1) * Cell), Math.Min(h, (b + 1) * Cell)];
                int changed = 0;
                for (int at = box[1]; at < box[3]; at++) changed += m.Row(at)[box[0]..box[2]].Count((byte)255);
                found.Add((box, changed));
            }
        return [.. found.OrderByDescending(f => f.Changed)];
    }

    /// <summary>m.reduce(Cell): the rounded mean of each cell. Those at the right and at the bottom may be smaller.</summary>
    internal static GrayPicture Reduce(GrayPicture m) {
        int w = m.Width, h = m.Height, cols = (w + Cell - 1) / Cell, rows = (h + Cell - 1) / Cell;
        var to = new GrayPicture(cols, rows, new byte[cols * rows]);
        var sums = new uint[cols];
        for (int top = 0; top < h; top += Cell) {
            int bottom = Math.Min(h, top + Cell);
            Array.Clear(sums);
            for (int y = top; y < bottom; y++) {
                var row = m.Row(y);
                for (int x = 0; x < cols; x++) {
                    var part = row[(x * Cell)..Math.Min(w, (x + 1) * Cell)];
                    if (!part.ContainsAnyExcept((byte)0)) continue;   // nearly all of them
                    foreach (byte v in part) sums[x] += v;
                }
            }
            for (int x = 0; x < cols; x++) {
                uint n = (uint)((Math.Min(w, (x + 1) * Cell) - x * Cell) * (bottom - top));
                to.Data[top / Cell * cols + x] = (byte)((sums[x] + n / 2) * (uint)(4294967296f / (256 * n)) >> 24);   // how PIL divides
            }
        }
        return to;
    }

    /// <summary>m.resize((width, height)), which is bicubic. Only for windows narrower or lower than a cell.</summary>
    internal static GrayPicture Resize(GrayPicture m, int width, int height) {
        if (width < 1 || height < 1) throw new ToolError("height and width must be > 0");
        // Each direction rounds, so the order shows. Pillow 13 starts with the height where that takes away much more.
        if (height < m.Height && m.Height - height > 2 * (m.Width - width)) m = Turned(Turned(m, m.Width), height);
        return Turned(Turned(m, width), height);
    }

    /// <summary>Resized to this width, with rows and columns swapped: done twice it is the picture again.</summary>
    static GrayPicture Turned(GrayPicture m, int width) {
        var to = new GrayPicture(m.Height, width, new byte[width * m.Height]);
        double scale = (double)m.Width / width, wide = Math.Max(1, scale), reach = 2 * wide;
        for (int x = 0; x < width; x++) {
            double center = (x + 0.5) * scale;
            int from = Math.Max(0, (int)(center - reach + 0.5)), n = Math.Min(m.Width, (int)(center + reach + 0.5)) - from;
            var share = new double[n];
            double all = 0;
            for (int i = 0; i < n; i++) all += share[i] = Bicubic((i + from - center + 0.5) * (1 / wide));
            var whole = new int[n];
            for (int i = 0; i < n; i++) {
                double k = (all != 0 ? share[i] / all : share[i]) * (1 << Bits);
                whole[i] = (int)(k < 0 ? k - 0.5 : k + 0.5);
            }
            for (int y = 0; y < m.Height; y++) {
                int sum = 1 << Bits - 1;
                var row = m.Row(y).Slice(from, n);
                for (int i = 0; i < n; i++) sum += row[i] * whole[i];
                to.Row(x)[y] = (byte)Math.Clamp(sum >> Bits, 0, 255);
            }
        }
        return to;
    }

    static double Bicubic(double x) {
        const double A = -0.5;
        x = Math.Abs(x);
        return x < 1 ? ((A + 2) * x - (A + 3)) * x * x + 1 : x < 2 ? (((x - 5) * x + 8) * x - 4) * A : 0;
    }
}

/// <summary>The child process for local text recognition (experiments/ocr/ocr_server.py), started on first use. Calls are
/// serialised. If the environment is missing or the process fails, Broken says so and nothing is read from then on.</summary>
/// <param name="command">The program and what it is given.</param>
public sealed class Reader(params string[] command) : ITextReader {
    const int CloseMs = 5000;

    /// <summary>The process with our ends of its pipes.</summary>
    sealed record Server(SafeProcessHandle Process, FileStream Input, StreamReader Output);

    readonly Lock one = new();
    volatile Server? server;
    volatile string? broken;
    bool warming;

    /// <summary>For one answer. The desktop thread may be waiting for it, and with it every task from then on.</summary>
    internal int AnswerMs = 60000;

    public string? Broken => broken;

    /// <summary>Ends the process unless disposed of in time. Its output ends with it, and so does the wait.</summary>
    Timer Limit(Server s) => new(_ => Child.Kill(s.Process), null, AnswerMs, Timeout.Infinite);

    /// <summary>The one of this project, found from where the program lies: pixels.Reader() without arguments.</summary>
    public static Reader Local() {
        const string Python = @".lab\env\rapidocr\Scripts\python.exe", Server = @"experiments\ocr\ocr_server.py";
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (at.Parent is { } up && !File.Exists(Path.Combine(at.FullName, Server))) at = up;
        return new(Path.Combine(at.FullName, Python), Path.Combine(at.FullName, Server));
    }

    void Start() {
        if (!PyPath.Exists(command[0])) throw new IOException($"missing {command[0]}");
        var write = Child.Pipe(out var given);
        using (given) {
            using var output = Child.Pipe(out var read);
            try {
                var ascii = Encoding.GetEncoding("us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                var process = Child.Start(command, null, output, given, errors: false).Process;
                server = new(process, new(write, FileAccess.Write, 0), new(new FileStream(read, FileAccess.Read, 0), ascii, false));
            } catch {
                write.Dispose();
                read.Dispose();
                throw;
            }
        }
        using var limit = Limit(server);
        if (!Replies.Truthy(PyJson.Parse(server.Output.ReadLine() ?? "{}")!.AsObject()["ready"])) throw new IOException("ocr server did not start");
    }

    /// <summary>Starts the process in the background so the first click does not wait for the models to load.</summary>
    public void Warm() {
        if (warming) return;
        warming = true;
        new Thread(() => {
            try {
                Read(null);
            } catch (Exception e) {
                Console.Error.WriteLine(e);   // it ends this thread, not the core
            }
        }) { IsBackground = true }.Start();
    }

    JsonArray ITextReader.Read(Picture picture) => broken is null ? Read(Shots.Png(picture)) : [];

    /// <summary>Lines of text in a picture: [{"text", "box", "score"}], boxes in its pixels. [] when unavailable.</summary>
    /// <param name="png">null: only have the process ready.</param>
    public JsonArray Read(byte[]? png) {
        lock (one) {
            if (broken is not null) return [];
            JsonNode? reply;
            try {
                if (server is null) Start();
                if (png is null) return [];
                using var limit = Limit(server!);
                server!.Input.Write(Encoding.ASCII.GetBytes($"{{\"png\": \"{Convert.ToBase64String(png)}\"}}\n"));
                reply = PyJson.Parse(server.Output.ReadLine() ?? """{"error": "ocr server ended"}""");
            } catch (Exception e) when (FileErrors.Any(e) || e is JsonException or ToolError or DecoderFallbackException or ObjectDisposedException) {
                broken = e.Message;
                return [];
            }
            return reply!.AsObject()["lines"]?.AsArray() ?? [];
        }
    }

    /// <summary>For good: it reads nothing from then on.</summary>
    public void Close() {
        lock (one) {
            broken ??= "closed";
            if (server is not { } s) return;
            try {
                s.Input.Dispose();
                if (Child.Wait(s.Process, CloseMs)) return;
            } catch (Exception e) when (FileErrors.Any(e)) { }
            Child.Kill(s.Process);
        }
    }
}
