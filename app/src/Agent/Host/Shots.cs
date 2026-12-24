using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>Pictures as they go to a model: scaled(), cross() and path() of office.py. Pixel by pixel as Pillow does it.</summary>
public static class Shots {
    const int Bits = 22;   // of the weights in Resize() behind the point

    /// <summary>Longest side sent per level: ~180/390/920 tokens on Flash, which scales anything larger down anyway.</summary>
    public static readonly IReadOnlyDictionary<string, int> Detail = new Dictionary<string, int> { ["low"] = 512, ["mid"] = 1024, ["high"] = 1600 };

    /// <summary>img scaled to the level's longest side, small zooms enlarged at most 2x, and its data URI. img itself stays as
    /// it is.</summary>
    /// <param name="point">A pixel of img to mark with a cross, drawn after scaling so its lines keep their width.</param>
    /// <param name="to">The end of a drag from point.</param>
    public static (Picture Image, string Uri) Scaled(Picture img, string detail, Spot? point = null, Spot? to = null) {
        int side = Math.Max(img.Width, img.Height), want = Detail[detail];
        double k = 1;
        if (side != want) {
            k = Math.Min(2.0, (double)want / side);
            img = Resize(img, Math.Max(1, (int)Math.Round(img.Width * k)), Math.Max(1, (int)Math.Round(img.Height * k)));
        } else if (point is not null) {
            img = new(img.Width, img.Height, [.. img.Data]);   // the marks must not go into the caller's frame
        }
        Spot At(Spot p) => new((int)Math.Round(p.X * k), (int)Math.Round(p.Y * k));
        if (to is { } end) {
            Path(img, At(point!.Value), At(end));
            Cross(img, At(end));
        }
        if (point is { } p) Cross(img, At(p));
        return (img, "data:image/png;base64," + Convert.ToBase64String(Png(img)));
    }

    /// <summary>One color all over.</summary>
    public static Picture Plain(int width, int height, byte r, byte g, byte b) {
        var img = new Picture(width, height, new byte[width * height * 4]);
        MemoryMarshal.Cast<byte, int>(img.Data.AsSpan()).Fill(b | g << 8 | r << 16);
        return img;
    }

    /// <summary>img.paste(part, (left, top)): what lies outside is left out.</summary>
    public static void Paste(Picture img, Picture part, int left, int top) {
        int from = Math.Max(0, -left), to = Math.Min(part.Width, img.Width - left);
        for (int y = Math.Max(0, -top); y < Math.Min(part.Height, img.Height - top) && from < to; y++)
            part.Row(y)[(from * 4)..(to * 4)].CopyTo(img.Row(top + y)[((left + from) * 4)..]);
    }

    /// <summary>A box in pixels of a picture of this size showing the part at of the screen, in screen pixels. Pixels of the
    /// picture itself: in a task Flash points that way whatever 0-1000 rule it was given.</summary>
    public static Rect ToScreen(Rect at, (int Width, int Height) size, Rect box) {
        var (a, b) = (ToScreen(at, size, new Spot(box.Left, box.Top)), ToScreen(at, size, new Spot(box.Right, box.Bottom)));
        return new(a.X, a.Y, b.X, b.Y);
    }

    public static Spot ToScreen(Rect at, (int Width, int Height) size, Spot point) =>
        new(at.Left + Floor((long)(at.Right - at.Left) * point.X, size.Width), at.Top + Floor((long)(at.Bottom - at.Top) * point.Y, size.Height));

    static int Floor(long a, int by) => (int)((a - (a % by + by) % by) / by);

    // ---------- resizing ----------

    /// <summary>img.resize((width, height), Image.LANCZOS)</summary>
    internal static Picture Resize(Picture img, int width, int height) {
        // Each direction rounds, so the order shows. Pillow 13 starts with the height where that takes away much more.
        if (height < img.Height && img.Height - height > 2 * (img.Width - width)) return Wide(High(img, height), width);
        return High(Wide(img, width), height);
    }

    /// <summary>For each new pixel the first of the old ones it is made of, and the share of each of them.</summary>
    static (int From, int[] Shares)[] Shares(int size, int to) {
        double scale = (double)size / to, wide = Math.Max(1, scale), reach = 3 * wide;
        var all = new (int, int[])[to];
        for (int x = 0; x < to; x++) {
            double center = (x + 0.5) * scale, sum = 0;
            int from = Math.Max(0, (int)(center - reach + 0.5)), n = Math.Min(size, (int)(center + reach + 0.5)) - from;
            var share = new double[n];
            for (int i = 0; i < n; i++) sum += share[i] = Lanczos((i + from - center + 0.5) * (1 / wide));
            var whole = new int[n];
            for (int i = 0; i < n; i++) {
                double k = (sum != 0 ? share[i] / sum : share[i]) * (1 << Bits);
                whole[i] = (int)(k < 0 ? k - 0.5 : k + 0.5);
            }
            all[x] = (from, whole);
        }
        return all;
    }

    static double Lanczos(double x) => x is >= -3 and < 3 ? Sinc(x) * Sinc(x / 3) : 0;
    static double Sinc(double x) => x == 0 ? 1 : Math.Sin(x * Math.PI) / (x * Math.PI);

    static Picture Wide(Picture img, int width) {
        if (width == img.Width) return img;
        var to = new Picture(width, img.Height, new byte[width * img.Height * 4]);
        var shares = Shares(img.Width, width);
        for (int y = 0; y < img.Height; y++) {
            var row = MemoryMarshal.Cast<byte, uint>(img.Row(y));
            var made = MemoryMarshal.Cast<byte, uint>(to.Row(y));
            for (int x = 0; x < width; x++) {
                var (from, share) = shares[x];
                var sum = Vector128.Create(1 << Bits - 1);
                var part = row.Slice(from, share.Length);
                for (int i = 0; i < share.Length; i++) sum += Four(part[i]) * share[i];
                made[x] = One(sum);
            }
        }
        return to;
    }

    static Picture High(Picture img, int height) {
        if (height == img.Height) return img;
        var to = new Picture(img.Width, height, new byte[img.Width * height * 4]);
        var shares = Shares(img.Height, height);
        var sums = new Vector128<int>[img.Width];
        for (int y = 0; y < height; y++) {
            var (from, share) = shares[y];
            sums.AsSpan().Fill(Vector128.Create(1 << Bits - 1));
            for (int i = 0; i < share.Length; i++) {
                var row = MemoryMarshal.Cast<byte, uint>(img.Row(from + i));
                for (int x = 0; x < sums.Length; x++) sums[x] += Four(row[x]) * share[i];
            }
            var made = MemoryMarshal.Cast<byte, uint>(to.Row(y));
            for (int x = 0; x < sums.Length; x++) made[x] = One(sums[x]);
        }
        return to;
    }

    static Vector128<int> Four(uint pixel) => Vector128.WidenLower(Vector128.WidenLower(Vector128.CreateScalarUnsafe(pixel).AsByte())).AsInt32();

    static uint One(Vector128<int> sum) {
        var v = Vector128.Min(Vector128.Max(sum >> Bits, Vector128<int>.Zero), Vector128.Create(255));
        return (uint)(v[0] | v[1] << 8 | v[2] << 16 | v[3] << 24);
    }

    // ---------- marks ----------

    static readonly (int Width, uint Ink)[] Pens = [(5, 0), (2, 0xffffff)];   // black, then white

    /// <summary>Marks a point with a cross open in the middle, so the pixels at the point stay visible; black and white, so it
    /// shows on any color (a red one would sit unseen on a red target).</summary>
    internal static void Cross(Picture img, Spot p) {
        foreach (var (width, ink) in Pens)
            foreach (var (dx, dy) in ((int, int)[])[(1, 0), (-1, 0), (0, 1), (0, -1)])
                Line(img, new(p.X + dx * 5, p.Y + dy * 5), new(p.X + dx * 16, p.Y + dy * 16), width, ink);
    }

    /// <summary>A drag's line, black and white like the crosses, kept off the points themselves, with an arrowhead at the end.</summary>
    internal static void Path(Picture img, Spot from, Spot to) {
        double d = Hypot(to.X - from.X, to.Y - from.Y);
        if (d < 40) return;
        double ux = (to.X - from.X) / d, uy = (to.Y - from.Y) / d;
        double x = to.X - ux * 20, y = to.Y - uy * 20;
        Spot a = new((int)(from.X + ux * 20), (int)(from.Y + uy * 20)), b = new((int)x, (int)y);
        Spot[] head = [b, new((int)(x - ux * 12 - uy * 6), (int)(y - uy * 12 + ux * 6)), new((int)(x - ux * 12 + uy * 6), (int)(y - uy * 12 - ux * 6))];
        foreach (var (width, ink) in Pens) {
            Line(img, a, b, width, ink);
            // Not to grow outwards: a line twice as wide, seen only within.
            var within = new bool[img.Width * img.Height];
            Fill(img, [.. Enumerable.Range(0, 3).Select(i => new Side(head[i], head[(i + 1) % 3]))], (at, n) => within.AsSpan(at, n).Fill(true));
            for (int i = 0; i < 3; i++) Line(img, head[i], head[(i + 1) % 3], width * 2 - 1, ink, within);
        }
    }

    static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
    static int Up(double v) => (int)(v < 0 ? -Math.Floor(-v + 0.5) : Math.Floor(v + 0.5));      // a half away from zero
    static int Down(double v) => (int)(v < 0 ? -Math.Ceiling(-v - 0.5) : Math.Ceiling(v - 0.5));   // a half towards it

    /// <summary>ImageDraw.line() with a width: the rectangle around the line, filled.</summary>
    static void Line(Picture img, Spot from, Spot to, int width, uint ink, bool[]? within = null) {
        void Draw(int at, int n) {
            var row = MemoryMarshal.Cast<byte, uint>(img.Data.AsSpan()).Slice(at, n);
            for (int i = 0; i < n; i++)
                if (within is null || within[at + i]) row[i] = ink;
        }
        int dx = to.X - from.X, dy = to.Y - from.Y;
        if (dx == 0 && dy == 0) {
            if (from.X >= 0 && from.X < img.Width && from.Y >= 0 && from.Y < img.Height) Draw(from.Y * img.Width + from.X, 1);
            return;
        }
        double big = Hypot(dx, dy), small = (width - 1) / 2.0, less = Down(small) / big, more = Up(small) / big;
        int a = Down(less * dy), b = Down(more * dy), c = Up(less * dx), d = Up(more * dx);
        Spot[] v = [new(from.X - a, from.Y + d), new(to.X - a, to.Y + d), new(to.X + b, to.Y - c), new(from.X + b, from.Y - c)];
        Fill(img, [.. Enumerable.Range(0, 4).Select(i => new Side(v[i], v[(i + 1) % 4]))], Draw);
    }

    /// <summary>One side of a figure. It is computed in single precision there, which shows.</summary>
    readonly struct Side(Spot a, Spot b) {
        public readonly int Left = Math.Min(a.X, b.X), Right = Math.Max(a.X, b.X), Top = Math.Min(a.Y, b.Y), Bottom = Math.Max(a.Y, b.Y);
        public readonly float Slope = a.Y == b.Y ? 0 : (float)(b.X - a.X) / (b.Y - a.Y);
        public float At(int y) => (y - a.Y) * Slope + a.X;
    }

    /// <summary>polygon_generic() of Pillow's Draw.c. draw gets the place of the first pixel and how many.</summary>
    static void Fill(Picture img, Side[] sides, Action<int, int> draw) {
        void Row(int from, int y, int to) {
            if (y < 0 || y >= img.Height) return;
            (from, to) = (Math.Max(0, from), Math.Min(img.Width - 1, to));
            if (from <= to) draw(y * img.Width + from, to - from + 1);
        }
        static float Whole(float v) => v < 0 ? -MathF.Floor(-v + 0.5f) : MathF.Floor(v + 0.5f);
        int top = Math.Max(0, Math.Min(img.Height - 1, sides.Min(s => s.Top))), bottom = Math.Min(img.Height, Math.Max(0, sides.Max(s => s.Bottom)));
        foreach (var s in sides)
            if (s.Top == s.Bottom) Row(s.Left, s.Top, s.Right);
        sides = [.. sides.Where(s => s.Top != s.Bottom)];
        var cuts = new List<float>();
        for (int y = top; y <= bottom; y++) {
            cuts.Clear();
            for (int i = 0; i < sides.Length; i++) {
                var s = sides[i];
                if (y < s.Top || y > s.Bottom) continue;
                float x = s.At(y);
                cuts.Add(x);
                if (y == s.Bottom && y < bottom) {
                    cuts.Add(x);
                } else if (s.Slope != 0 && cuts.Count % 2 == 1 && Whole(x) == x) {
                    // Two sides meet in a corner here: no gap to the row next to it.
                    foreach (var o in sides.AsSpan(0, i)) {
                        if (s.Slope > 0 && o.Slope <= 0 || s.Slope < 0 && o.Slope >= 0 || x != o.At(y)) continue;
                        int next = y == bottom ? y - 1 : y + 1;
                        if (next < o.Top || next > o.Bottom) continue;
                        float one = s.At(next), two = o.At(next);
                        if (x > one + 1 && x > two + 1) cuts[^1] = Whole(Math.Max(one, two)) + 1;
                        else if (x < one - 1 && x < two - 1) cuts[^1] = Whole(Math.Min(one, two)) - 1;
                        break;
                    }
                }
            }
            cuts.Sort();
            int at = cuts.Count > 0 ? (int)cuts[0] : 0;
            for (int i = 1; i < cuts.Count; i += 2) {
                int end = Down(cuts[i]), start = Math.Max(at, Up(cuts[i - 1]));
                if (end < at || end < start) continue;
                Row(start, y, end);
                at = end + 1;
            }
        }
    }

    // ---------- PNG ----------

    static readonly uint[] Crc = [.. Enumerable.Range(0, 256).Select(i => {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xedb88320 ^ c >> 1 : c >> 1;
        return c;
    })];

    /// <summary>The picture as a PNG file, without its fourth byte.</summary>
    public static byte[] Png(Picture img) {
        if (img.Width == 0 || img.Height == 0) throw new ToolError("cannot write empty image as PNG");
        using var file = new MemoryStream();
        file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, img.Width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), img.Height);
        (head[8], head[9]) = (8, 2);   // bits a color; red, green, blue
        Chunk(file, "IHDR"u8, head);
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Optimal, true)) {
            int n = img.Width * 3;
            byte[] row = new byte[n], above = new byte[n];
            var tries = Enumerable.Range(0, 5).Select(i => { var t = new byte[n + 1]; t[0] = (byte)i; return t; }).ToArray();
            for (int y = 0; y < img.Height; y++) {
                var from = img.Row(y);
                for (int x = 0; x < img.Width; x++) (row[3 * x], row[3 * x + 1], row[3 * x + 2]) = (from[4 * x + 2], from[4 * x + 1], from[4 * x]);
                z.Write(Filtered(row, above, tries));
                (row, above) = (above, row);
            }
        }
        Chunk(file, "IDAT"u8, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        Chunk(file, "IEND"u8, []);
        return file.ToArray();
    }

    /// <summary>The row told by what is left of it and above it, in the one of the five ways that gives the smallest numbers.</summary>
    static byte[] Filtered(byte[] row, byte[] above, byte[][] tries) {
        Span<int> sums = stackalloc int[5];
        byte[] none = tries[0], sub = tries[1], up = tries[2], mean = tries[3], paeth = tries[4];
        for (int i = 0; i < row.Length; i++) {
            int v = row[i], a = i < 3 ? 0 : row[i - 3], b = above[i], c = i < 3 ? 0 : above[i - 3];
            int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - 2 * c);
            none[i + 1] = (byte)v;
            sub[i + 1] = (byte)(v - a);
            up[i + 1] = (byte)(v - b);
            mean[i + 1] = (byte)(v - (a + b >> 1));
            paeth[i + 1] = (byte)(v - (pa <= pb && pa <= pc ? a : pb <= pc ? b : c));
            for (int k = 0; k < 5; k++) sums[k] += Math.Abs((int)(sbyte)tries[k][i + 1]);
        }
        int best = 0;
        for (int k = 1; k < 5; k++)
            if (sums[k] < sums[best]) best = k;
        return tries[best];
    }

    static void Chunk(MemoryStream file, ReadOnlySpan<byte> kind, ReadOnlySpan<byte> data) {
        Span<byte> four = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(four, data.Length);
        file.Write(four);
        file.Write(kind);
        file.Write(data);
        uint c = uint.MaxValue;
        foreach (byte v in kind) c = Crc[(byte)(c ^ v)] ^ c >> 8;
        foreach (byte v in data) c = Crc[(byte)(c ^ v)] ^ c >> 8;
        BinaryPrimitives.WriteUInt32BigEndian(four, ~c);
        file.Write(four);
    }
}
