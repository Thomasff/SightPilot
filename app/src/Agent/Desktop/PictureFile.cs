using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>More pixels than Pillow opens. Not caught where a picture is only broken.</summary>
public sealed class DecompressionBombError(string message) : Exception(message);

/// <summary>Picture files as the services take them: picture() of worker.py. Which are sent as they are and to which size the others
/// are made smaller is decided as Pillow does it, and the pixels are worked out as there. Windows only decodes what is not PNG.</summary>
public static partial class PictureFile {
    const int Side = 2000, Heavy = 4 << 20;   // a picture beyond this is made smaller
    const long MostPixels = 2 * 89478485L;
    const int Bits = 22;

    /// <summary>Rows without gaps; red, green, blue and, with 4 channels, how opaque.</summary>
    internal sealed record Pixels(int Width, int Height, int Channels, byte[] Data);

    /// <summary>What the file says of itself before its pixels.</summary>
    internal sealed record Header(string Kind, int Width, int Height) {
        public byte[]? Icc;
        /// <summary>Where the pixels begin.</summary>
        public int At;
        // Of a PNG: how they are stored.
        public int Depth, Color;
        public bool Interlaced;
        /// <summary>red, green, blue of each color</summary>
        public byte[]? Palette;
        public byte[]? Clear;
        // Of a GIF: where its first picture lies.
        public int Left, Top, ClearIndex = -1;
        public long Area;
    }

    internal const string Cut = "truncated";   // said where Pillow has an OSError: it knows what the file is, and there is too little of it
    static InvalidDataException Bad(string what) => new(what);

    /// <summary>The bytes and the kind of a picture as the services take them: not every format, and none too large.
    /// InvalidDataException if it cannot be read.</summary>
    public static (byte[] Data, string Kind) Load(string path) => Prepared(FileText.Bytes(path));

    internal static (byte[] Data, string Kind) Prepared(byte[] data) {
        var head = Look(data);
        if (head.Kind is "png" or "jpeg" or "webp" or "gif" && Math.Max(head.Width, head.Height) <= Side && data.Length <= Heavy) return (data, head.Kind);
        return (Written(Smaller(Read(data, head)), head.Icc), "png");
    }

    internal static Pixels Read(byte[] data, Header head) => head.Kind == "png" ? Png(data, head) : Decoded(data, head);

    static void CheckSize(long width, long height) {
        long n = Math.Max(1, width) * Math.Max(1, height);
        if (n > MostPixels) throw new DecompressionBombError($"Image size ({n} pixels) exceeds limit of {MostPixels} pixels");
    }

    // ---------- what kind of file it is ----------

    /// <summary>Reads on from a place, and fails where there is nothing.</summary>
    ref struct Bytes(ReadOnlySpan<byte> data, int at = 0) {
        readonly ReadOnlySpan<byte> data = data;
        public int At = at;
        public readonly bool Ended => At >= data.Length;
        public ReadOnlySpan<byte> Take(int n) {
            n = Math.Max(0, n);
            if (n > data.Length - At) throw Bad(Cut);
            At += n;
            return data.Slice(At - n, n);
        }
        /// <summary>Of what says how to read the file.</summary>
        public ReadOnlySpan<byte> Few(int n) => n > data.Length - At ? throw Bad("no head") : Take(n);
        public byte One() => Few(1)[0];
        public int Two() => BinaryPrimitives.ReadUInt16BigEndian(Few(2));
        public int Little() => BinaryPrimitives.ReadUInt16LittleEndian(Few(2));
        public uint Four() => BinaryPrimitives.ReadUInt32BigEndian(Few(4));
    }

    static ReadOnlySpan<byte> PngMark => [0x89, 0x50, 0x4e, 0x47, 0xd, 0xa, 0x1a, 0xa];
    static ReadOnlySpan<byte> JpegMark => [0xff, 0xd8, 0xff];
    static ReadOnlySpan<byte> Vp8Mark => [0x9d, 1, 0x2a];

    internal static Header Look(byte[] data) {
        var s = data.AsSpan();
        var head = s.StartsWith(PngMark) ? LookPng(data)
            : s.StartsWith(JpegMark) ? LookJpeg(data)
            : s.StartsWith("GIF87a"u8) || s.StartsWith("GIF89a"u8) ? LookGif(data)
            : s.Length >= 16 && s.StartsWith("RIFF"u8) && s[8..].StartsWith("WEBPVP8"u8) && s[15] is (byte)' ' or (byte)'L' or (byte)'X' ? LookWebp(data)
            : s.Length >= 18 && s.StartsWith("BM"u8) || s.StartsWith("II*\0"u8) || s.StartsWith("MM\0*"u8)
              || s.Length > 12 && (s[4..].StartsWith("ftypavif"u8) || s[4..].StartsWith("ftypavis"u8))
                ? new("other", 1, 1)
            : throw Bad("not a picture");
        if (head.Width <= 0 || head.Height <= 0) throw Bad("no size");
        CheckSize(head.Width, head.Height);
        return head;
    }

    /// <summary>Whether a part of a PNG may be called so.</summary>
    static bool Named(ReadOnlySpan<byte> name) {
        foreach (byte c in name)
            if (!char.IsAsciiLetterOrDigit((char)c) && c != '_') return false;
        return true;
    }

    static Header LookPng(byte[] data) {
        var r = new Bytes(data, 8);
        Header? head = null;
        byte[]? icc = null, palette = null, clear = null;
        while (true) {
            uint length = r.Four();
            var name = r.Few(4);
            if (!Named(name)) throw Bad("no chunk");
            int at = r.At;
            if (name.SequenceEqual("IEND"u8) || name.SequenceEqual("IDAT"u8)) {
                if (head is null) throw Bad("no header");
                if (clear is not null && clear.Length < head.Color switch { 0 => 2, 2 => 6, _ => 0 }) throw Bad("tRNS");
                (head.At, head.Icc, head.Palette, head.Clear) = (at - 8, icc, palette, clear);
                return head;
            }
            if (length > int.MaxValue) throw Bad(Cut);
            var s = r.Take((int)length);
            if (Crc(data.AsSpan(at - 4, s.Length + 4)) != r.Four()) throw Bad("checksum");
            if (name.SequenceEqual("IHDR"u8)) {
                var f = new Bytes(s);
                uint w = f.Four(), h = f.Four();
                int depth = f.One(), color = f.One();
                f.One();
                if (f.One() != 0) throw Bad("filter");
                bool interlaced = f.One() != 0;
                if (!(depth is 1 or 2 or 4 ? color is 0 or 3 : depth == 8 ? color is 0 or 2 or 3 or 4 or 6 : depth == 16 && color is (0 or 2 or 4 or 6))) throw Bad("mode");
                CheckSize(w, h);
                head = new("png", (int)w, (int)h) { Depth = depth, Color = color, Interlaced = interlaced };
            } else if (name.SequenceEqual("PLTE"u8)) {
                palette = s.ToArray();
            } else if (name.SequenceEqual("tRNS"u8) && head is { Color: 0 or 2 or 3 }) {
                clear = s.ToArray();
            } else if (name.SequenceEqual("iCCP"u8)) {
                int end = s.IndexOf((byte)0);
                if (end + 1 >= s.Length || s[end + 1] != 0) throw Bad("iCCP");
                icc = Inflated(s[(end + 2)..].ToArray(), 1 << 20);
            } else if (s.Length < Encoding.ASCII.GetString(name) switch { "gAMA" => 4, "cHRM" => 32, "sRGB" => 1, "pHYs" => 9, "acTL" => 8, "fcTL" => 26, _ => 0 }) {
                throw Bad("truncated chunk");
            }
        }
    }

    /// <summary>null if it is broken. Too large, it is refused.</summary>
    static byte[]? Inflated(byte[] packed, int most) {
        var all = new byte[most + 1];
        int n;
        try {
            using var from = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
            n = from.ReadAtLeast(all, all.Length, false);
        } catch (InvalidDataException) {
            return null;
        }
        return n > most ? throw Bad("too large") : all[..n];
    }

    static Header LookJpeg(byte[] data) {
        var r = new Bytes(data, 3);
        Header? head = null;
        var profile = new List<byte[]>();
        byte[]? icc = null, many = null;
        bool gains = false;
        int mark = 0xff, scan = data.Length;
        while (true) {
            if (mark != 0xff) {   // junk between two parts
                if (r.Ended) break;
                mark = r.One();
                continue;
            }
            if (r.Ended) break;
            int kind = r.One();
            if (kind == 0xff) continue;
            if (kind is 0 or 0xc8 or >= 0xd0 and <= 0xd9 or >= 0xf0 and <= 0xfd) {   // these have nothing to read
                if (r.Ended) break;
                mark = r.One();
                continue;
            }
            if (kind < 0xc0) throw Bad("no marker");
            var s = r.Take(r.Two() - 2);
            if (kind is >= 0xc0 and <= 0xcf and not (0xc4 or 0xcc) or 0xde) {
                var f = new Bytes(s);
                int bits = f.One(), h = f.Two(), w = f.Two(), layers = f.One();
                if (bits != 8 || layers is not (1 or 3 or 4) || (s.Length - 6) % 3 != 0) throw Bad("mode");
                head = new("jpeg", w, h) { Color = layers };
                if (profile.Count > 0) {
                    profile.Sort((a, b) => a.AsSpan().SequenceCompareTo(b));
                    if (profile[0].Length < 14) throw Bad("profile");
                    icc = profile[0][13] == profile.Count ? [.. profile.SelectMany(p => p.Skip(14))] : null;
                    profile.Clear();
                }
            } else if (kind == 0xdb) {
                for (int i = 0; i < s.Length;) {
                    i += s[i] < 16 ? 65 : 129;
                    if (i > s.Length) throw Bad("quantization");
                }
            } else if (kind == 0xe1 && s.IndexOf(" hdrgm:Version=\""u8) >= 0) {
                gains = true;
            } else if (kind == 0xe2 && s.StartsWith("ICC_PROFILE\0"u8)) {
                profile.Add(s.ToArray());
            } else if (kind == 0xe2 && s.StartsWith("MPF\0"u8)) {
                many = s[4..].ToArray();
            } else if (kind == 0xda) {
                scan = r.At;
                break;
            }
            if (r.Ended) break;
            mark = r.One();
        }
        if (head is null) throw Bad("no frame");
        // Several pictures in one file are a format of its own there, which is not sent as it is.
        return head with { Kind = many is not null && !gains && IsMany(many) ? "mpo" : "jpeg", Icc = icc, At = scan };
    }

    /// <summary>Whether the index of a multi-picture file names more than one.</summary>
    static bool IsMany(byte[] index) {
        try {
            bool big = index.AsSpan().StartsWith("MM\0*"u8);
            if (!big && !index.AsSpan().StartsWith("II*\0"u8)) return false;
            uint Four(int at) => big ? BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(at, 4)) : BinaryPrimitives.ReadUInt32LittleEndian(index.AsSpan(at, 4));
            int Two(int at) => big ? BinaryPrimitives.ReadUInt16BigEndian(index.AsSpan(at, 2)) : BinaryPrimitives.ReadUInt16LittleEndian(index.AsSpan(at, 2));
            int from = checked((int)Four(4));
            uint? count = null;
            int? entries = null;
            uint room = 0;
            for (int i = 0, n = Two(from); i < n; i++) {
                int at = from + 2 + i * 12;
                if (Two(at) == 0xb001) count = Two(at + 2) == 3 ? (uint)Two(at + 8) : Four(at + 8);
                if (Two(at) == 0xb002) (room, entries) = (Four(at + 4), Four(at + 4) <= 4 ? at + 8 : checked((int)Four(at + 8)));
            }
            if (count is not > 1 || entries is not int first || room < count * 16L) return false;
            for (int i = 0; i < count; i++)
                if ((Four(first + i * 16) >> 24 & 7) != 0) return false;   // not a JPEG
            return true;
        } catch (Exception e) when (e is ArgumentException or OverflowException) {
            return false;
        }
    }

    static Header LookGif(byte[] data) {
        var r = new Bytes(data, 6);
        int w = r.Little(), h = r.Little(), flags = r.One(), clear = -1;
        r.Few(2);
        byte[]? palette = (flags & 128) != 0 ? r.Few(3 << (flags & 7) + 1).ToArray() : null;
        while (true) {
            int kind = r.One();
            if (kind == ';') throw Bad("no image");
            if (kind == '!') {
                int what = r.One();
                for (bool first = true; r.One() is var n and not 0; first = false) {
                    var block = r.Few(n);
                    if (what == 249 && first && (block[0] & 1) != 0) clear = block.Length > 3 ? block[3] : throw Bad("control");
                }
            } else if (kind == ',') {
                int left = r.Little(), top = r.Little(), wide = r.Little(), high = r.Little();
                flags = r.One();
                if ((flags & 128) != 0) palette = r.Few(3 << (flags & 7) + 1).ToArray();
                r.One();
                return new("gif", Math.Max(w, left + wide), Math.Max(h, top + high)) { Left = left, Top = top, Area = (long)wide * high, ClearIndex = clear, Palette = palette, At = r.At };
            }
        }
    }

    static Header LookWebp(byte[] data) {
        if (data.Length < 30) throw Bad(Cut);
        var s = data.AsSpan();
        long all = BinaryPrimitives.ReadUInt32LittleEndian(s[4..]) + 8L;
        if (all > s.Length || all < 20) throw Bad(Cut);
        int w, h;
        if (s[12..].StartsWith("VP8 "u8) && s[23..].StartsWith(Vp8Mark)) {
            (w, h) = (BinaryPrimitives.ReadUInt16LittleEndian(s[26..]) & 0x3fff, BinaryPrimitives.ReadUInt16LittleEndian(s[28..]) & 0x3fff);
        } else if (s[12..].StartsWith("VP8L"u8) && s[20] == 0x2f) {
            uint bits = BinaryPrimitives.ReadUInt32LittleEndian(s[21..]);
            (w, h) = ((int)(bits & 0x3fff) + 1, (int)(bits >> 14 & 0x3fff) + 1);
        } else if (s[12..].StartsWith("VP8X"u8)) {
            (w, h) = ((s[24] | s[25] << 8 | s[26] << 16) + 1, (s[27] | s[28] << 8 | s[29] << 16) + 1);
        } else {
            throw Bad(Cut);
        }
        var head = new Header("webp", w, h);
        for (long at = 12; at + 8 <= all;) {
            long size = BinaryPrimitives.ReadUInt32LittleEndian(s[(int)(at + 4)..]);
            if (at + 8 + size > all) throw Bad(Cut);
            if (s[(int)at..].StartsWith("ICCP"u8)) head.Icc = s.Slice((int)at + 8, (int)size).ToArray();
            at += 8 + size + (size & 1);
        }
        return head;
    }

    // ---------- PNG ----------

    static readonly (int X, int Y, int StepX, int StepY)[] Passes =
        [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];

    static Pixels Png(byte[] data, Header head) {
        int w = head.Width, h = head.Height, samples = head.Color switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 }, bits = samples * head.Depth;
        using var packed = new MemoryStream();
        var r = new Bytes(data, head.At);
        while (data.Length - r.At >= 8) {
            uint length = r.Four();
            if (!r.Take(4).SequenceEqual("IDAT"u8)) break;
            packed.Write(r.Take((int)Math.Min(length, data.Length - r.At)));
            if (data.Length - r.At < 4) break;
            r.Take(4);
        }
        if ((long)w * h * bits / 8 > packed.Length * 1032) throw Bad(Cut);   // zlib packs nothing smaller; no memory is asked for then
        packed.Position = 0;
        using var plain = new ZLibStream(packed, CompressionMode.Decompress);
        int channels = head.Color is 4 or 6 || head.Clear is not null ? 4 : 3, step = Math.Max(1, bits / 8);
        var img = new Pixels(w, h, channels, new byte[w * h * channels]);
        var colors = Colors(head);
        foreach (var (x0, y0, stepX, stepY) in head.Interlaced ? Passes : [(0, 0, 1, 1)]) {
            int across = (w - x0 + stepX - 1) / stepX, wide = (int)(((long)across * bits + 7) / 8);
            if (across <= 0) continue;
            byte[] row = new byte[wide], above = new byte[wide];
            for (int y = y0; y < h; y += stepY) {
                int filter = plain.ReadByte();
                if (filter < 0 || plain.ReadAtLeast(row, wide, false) < wide) throw Bad(Cut);
                if (filter > 4) throw Bad("filter");
                if (filter > 0) Unfilter(filter, row, above, step);
                int to = (y * w + x0) * channels;
                for (int x = 0; x < across; x++, to += stepX * channels) Put(head, colors, row, x, img.Data.AsSpan(to, channels));
                (row, above) = (above, row);
            }
        }
        for (r = new Bytes(data, head.At); data.Length - r.At >= 8;) {   // nor may it end within what comes after
            uint length = r.Four();
            var name = r.Take(4);
            if (name.SequenceEqual("IEND"u8) || name.SequenceEqual("fcTL"u8) || !Named(name)) break;   // fcTL: the next picture of a moving one
            if (length > data.Length - r.At && !name.SequenceEqual("IDAT"u8)) throw Bad(Cut);
            r.Take((int)Math.Min(length + 4L, data.Length - r.At));
        }
        return img;
    }

    static void Unfilter(int filter, byte[] row, byte[] above, int step) {
        for (int i = 0; i < row.Length; i++) {
            int a = i >= step ? row[i - step] : 0, b = above[i], c = i >= step ? above[i - step] : 0;
            row[i] += (byte)(filter switch { 1 => a, 2 => b, 3 => a + b >> 1, _ => Paeth(a, b, c) });
        }
    }

    static int Paeth(int a, int b, int c) {
        int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - c - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>red, green, blue and how opaque, of each color of a palette</summary>
    static byte[] Colors(Header head) {
        var all = new byte[1024];
        for (int i = 0; i < 256; i++) {
            bool named = head.Palette is { } p && i * 3 + 2 < p.Length;
            for (int c = 0; c < 3; c++) all[i * 4 + c] = named ? head.Palette![i * 3 + c] : head.Palette is null && head.Kind == "gif" ? (byte)i : (byte)0;
            all[i * 4 + 3] = head.Clear is { } t && i < t.Length ? t[i] : (byte)255;
        }
        return all;
    }

    /// <summary>One pixel, by the rules Pillow has for this kind.</summary>
    static void Put(Header head, byte[] colors, byte[] row, int x, Span<byte> to) {
        int depth = head.Depth;
        if (to.Length == 4) to[3] = 255;
        switch (head.Color) {
            case 0 or 3 when depth < 16: {
                int v = depth == 8 ? row[x] : row[x * depth / 8] >> 8 - depth - x * depth % 8 & (1 << depth) - 1;
                if (head.Color == 3) {
                    colors.AsSpan(v * 4, to.Length).CopyTo(to);
                    return;
                }
                v = v * 255 / ((1 << depth) - 1);
                to[..3].Fill((byte)v);
                if (head.Clear is { } t && v == (depth == 1 ? (t[0] | t[1]) != 0 ? 255 : 0 : t[1])) to[3] = 0;
                return;
            }
            case 0:   // 16 bits are cut off there, not scaled
                int gray = Math.Min(255, row[x * 2] << 8 | row[x * 2 + 1]);
                to[..3].Fill((byte)gray);
                if (head.Clear is { } clear && gray == (clear[0] << 8 | clear[1])) to[3] = 0;
                return;
            case 4:
                to[..3].Fill(row[x * depth / 4]);
                to[3] = row[x * depth / 4 + depth / 8];
                return;
            default: {
                int n = head.Color == 2 ? 3 : 4, size = depth / 8;
                for (int c = 0; c < n; c++) to[c] = row[(x * n + c) * size];
                if (n == 3 && head.Clear is { } t && to[0] == t[1] && to[1] == t[3] && to[2] == t[5]) to[3] = 0;
                return;
            }
        }
    }

    internal static byte[] Written(Pixels img, byte[]? icc) {
        using var file = new MemoryStream();
        void Chunk(string name, ReadOnlySpan<byte> data) {
            var all = new byte[data.Length + 12];
            BinaryPrimitives.WriteInt32BigEndian(all, data.Length);
            Encoding.ASCII.GetBytes(name, all.AsSpan(4));
            data.CopyTo(all.AsSpan(8));
            BinaryPrimitives.WriteUInt32BigEndian(all.AsSpan(data.Length + 8), Crc(all.AsSpan(4, data.Length + 4)));
            file.Write(all);
        }
        static byte[] Packed(Action<Stream> fill) {
            using var to = new MemoryStream();
            using (var z = new ZLibStream(to, CompressionLevel.Optimal, true)) fill(z);
            return to.ToArray();
        }
        file.Write(PngMark);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, img.Width);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), img.Height);
        (head[8], head[9]) = (8, (byte)(img.Channels == 4 ? 6 : 2));
        Chunk("IHDR", head);
        if (icc is { Length: > 0 }) Chunk("iCCP", [.. "ICC Profile\0\0"u8, .. Packed(z => z.Write(icc))]);
        Chunk("IDAT", Packed(z => {
            int step = img.Channels, wide = img.Width * step;
            byte[] none = new byte[wide], best = new byte[wide + 1], tried = new byte[wide + 1];
            for (int y = 0; y < img.Height; y++) {
                ReadOnlySpan<byte> row = img.Data.AsSpan(y * wide, wide), above = y > 0 ? img.Data.AsSpan((y - 1) * wide, wide) : none;
                long least = long.MaxValue;
                for (byte filter = 0; filter < 5; filter++) {   // the one with the smallest differences packs best
                    long sum = 0;
                    tried[0] = filter;
                    for (int i = 0; i < wide && sum < least; i++) {
                        int a = i >= step ? row[i - step] : 0, b = above[i], c = i >= step ? above[i - step] : 0;
                        byte d = (byte)(row[i] - filter switch { 0 => 0, 1 => a, 2 => b, 3 => a + b >> 1, _ => Paeth(a, b, c) });
                        tried[i + 1] = d;
                        sum += d < 128 ? d : 256 - d;
                    }
                    if (sum < least) (least, best, tried) = (sum, tried, best);
                }
                z.Write(best);
            }
        }));
        Chunk("IEND", []);
        return file.ToArray();
    }

    static readonly uint[] CrcOf = [.. Enumerable.Range(0, 256).Select(i => {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? c >> 1 ^ 0xedb88320 : c >> 1;
        return c;
    })];

    /// <summary>zlib.crc32(data)</summary>
    public static uint Crc(ReadOnlySpan<byte> data) {
        uint c = uint.MaxValue;
        foreach (byte b in data) c = CrcOf[(byte)c ^ b] ^ c >> 8;
        return ~c;
    }

    // ---------- making it smaller ----------

    /// <summary>img.thumbnail((Side, Side))</summary>
    internal static Pixels Smaller(Pixels img) {
        int w = img.Width, h = img.Height;
        if (w <= Side && h <= Side) return img;
        static int Near(double number, Func<double, double> off) {
            double a = Math.Floor(number), b = Math.Ceiling(number);
            return Math.Max(1, (int)(off(b) < off(a) ? b : a));
        }
        double aspect = (double)w / h;
        var (toWidth, toHeight) = 1 >= aspect ? (Near(Side * aspect, n => Math.Abs(aspect - n / Side)), Side)
            : (Side, Near(Side / aspect, n => n == 0 ? 0 : Math.Abs(aspect - Side / n)));
        if (img.Channels == 4) img = Weighted(img, true);
        int fx = Math.Max(1, (int)((double)w / toWidth / 2)), fy = Math.Max(1, (int)((double)h / toHeight / 2));
        if (fx > 1 || fy > 1) img = Reduced(img, fx, fy);
        double boxWidth = (double)w / fx, boxHeight = (double)h / fy;
        // Pillow 13 takes the less work first by this rule, found by trying: the rounding in between depends on the order.
        bool upright = toHeight < img.Height && 2 * (img.Width - toWidth) < img.Height - toHeight;
        foreach (bool across in (bool[])[!upright, upright])
            if (across ? toWidth != img.Width || boxWidth != img.Width : toHeight != img.Height || boxHeight != img.Height)
                img = Resized(img, across ? toWidth : toHeight, across ? boxWidth : boxHeight, across);
        return img.Channels == 4 ? Weighted(img, false) : img;
    }

    /// <summary>Has the colors count for as much as they are opaque, or takes that back.</summary>
    static Pixels Weighted(Pixels img, bool on) {
        var d = (byte[])img.Data.Clone();
        for (int i = 0; i < d.Length; i += 4) {
            int a = d[i + 3];
            if (a == 255 || a == 0 && !on) continue;
            for (int c = i; c < i + 3; c++) {
                int t = d[c] * a + 128;
                d[c] = on ? (byte)((t >> 8) + t >> 8) : (byte)Math.Min(255, 255 * d[c] / a);
            }
        }
        return img with { Data = d };
    }

    /// <summary>img.reduce((fx, fy)): the mean of so many pixels, of fewer at the right and lower edge.</summary>
    static Pixels Reduced(Pixels img, int fx, int fy) {
        int w = (img.Width + fx - 1) / fx, h = (img.Height + fy - 1) / fy, n = img.Channels;
        var to = new byte[w * h * n];
        Parallel.For(0, h, y => {
            int top = y * fy, bottom = Math.Min(img.Height, top + fy);
            for (int x = 0; x < w; x++) {
                int left = x * fx, right = Math.Min(img.Width, left + fx);
                uint count = (uint)((right - left) * (bottom - top)), share = (uint)(4294967296.0 / (256.0 * count));
                for (int c = 0; c < n; c++) {
                    uint sum = count / 2;
                    for (int j = top; j < bottom; j++)
                        for (int i = left; i < right; i++) sum += img.Data[(j * img.Width + i) * n + c];
                    to[(y * w + x) * n + c] = (byte)(sum * share >> 24);
                }
            }
        });
        return new(w, h, n, to);
    }

    /// <summary>One of the two passes of img.resize(size, Image.BICUBIC, box).</summary>
    /// <param name="from">How much of the picture counts, in pixels: a last one may be only partly there.</param>
    static Pixels Resized(Pixels img, int size, double from, bool across) {
        int length = across ? img.Width : img.Height, n = img.Channels;
        double scale = from / size, wider = Math.Max(1, scale), support = 2 * wider;
        var shares = new (int At, int[] Of)[size];
        for (int i = 0; i < size; i++) {
            double center = (i + 0.5) * scale, sum = 0, one = 1 / wider;
            int first = Math.Max(0, (int)(center - support + 0.5));
            var k = new double[Math.Min(length, (int)(center + support + 0.5)) - first];
            for (int j = 0; j < k.Length; j++) sum += k[j] = Bicubic((j + first - center + 0.5) * one);
            shares[i] = (first, [.. k.Select(v => sum != 0 ? v / sum : v).Select(v => (int)((v < 0 ? -0.5 : 0.5) + v * (1 << Bits)))]);
        }
        int w = across ? size : img.Width, h = across ? img.Height : size, step = across ? n : img.Width * n;
        var to = new byte[w * h * n];
        Parallel.For(0, h, y => {
            for (int x = 0; x < w; x++) {
                var (first, of) = shares[across ? x : y];
                int start = across ? (y * img.Width + first) * n : (first * img.Width + x) * n;
                for (int c = 0; c < n; c++) {
                    int sum = 1 << Bits - 1, at = start + c;
                    foreach (int k in of) {
                        sum += img.Data[at] * k;
                        at += step;
                    }
                    to[(y * w + x) * n + c] = (byte)Math.Clamp(sum >> Bits, 0, 255);
                }
            }
        });
        return new(w, h, n, to);
    }

    static double Bicubic(double x) {
        const double a = -0.5;
        x = Math.Abs(x);
        return x < 1 ? ((a + 2) * x - (a + 3)) * x * x + 1 : x < 2 ? (((x - 5) * x + 8) * x - 4) * a : 0;
    }

    // ---------- what Windows decodes ----------

    static readonly Guid Factory = new("cacaf262-9370-4615-a13b-9f5539da4c0a"), IFactory = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70"),
        Indexed = Format(4), Bgra = Format(0xf), Cmyk = Format(0x1c);
    /// <summary>Those with an alpha channel: BGRA, PBGRA, RGBA, PRGBA and the wider ones.</summary>
    static readonly Guid[] WithAlpha = [Bgra, Format(0x10), Format(0x16), Format(0x17),
        new("f5c7ad2d-6a8d-43dd-a7a8-a29935261ae9"), new("3cc4a650-a527-4d37-a916-3142c7ebedba")];

    static Guid Format(byte n) => new($"6fddc324-4e03-4bfe-b185-3d77768dc9{n:x2}");

    static Pixels Decoded(byte[] data, Header head) {
        if (!Whole(data, head)) throw Bad(Cut);
        var (w, h, kind, raw) = FromWindows(data, head.Kind);
        if (head.Kind == "gif") {
            int channels = head.ClearIndex >= 0 ? 4 : 3;
            var img = new Pixels(head.Width, head.Height, channels, new byte[head.Width * head.Height * channels]);
            var colors = Colors(head);
            if (head.ClearIndex >= 0) colors[head.ClearIndex * 4 + 3] = 0;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++) {
                    int i = x - head.Left, j = y - head.Top, color = i >= 0 && i < w && j >= 0 && j < h ? raw[j * w + i] : Math.Max(0, head.ClearIndex);
                    colors.AsSpan(color * 4, channels).CopyTo(img.Data.AsSpan((y * img.Width + x) * channels));
                }
            return img;
        }
        int n = WithAlpha.Contains(kind) ? 4 : 3;
        var to = new byte[w * h * n];
        for (int i = 0, o = 0; o < to.Length; i += 4, o += n) {
            if (kind == Cmyk) {
                int k = 255 - raw[i + 3];
                for (int c = 0; c < 3; c++) {
                    int t = raw[i + c] * k + 128;
                    to[o + c] = (byte)Math.Clamp(k - ((t >> 8) + t >> 8), 0, 255);
                }
                continue;
            }
            (to[o], to[o + 1], to[o + 2]) = (raw[i + 2], raw[i + 1], raw[i]);
            if (n == 4) to[o + 3] = raw[i + 3];
        }
        return new(w, h, n, to);
    }

    /// <summary>Whether the first picture is there to its end. Windows shows what there is of one that was cut or, of a GIF, damaged; Pillow
    /// refuses it.</summary>
    static bool Whole(byte[] data, Header head) {
        int at = head.At;
        if (head.Kind == "gif") {
            var codes = new List<byte>();
            for (; at < data.Length && data[at] != 0 && at + data[at] < data.Length; at += data[at] + 1) codes.AddRange(data.AsSpan(at + 1, data[at]));
            return Unpacked(codes, data[head.At - 1]) >= head.Area;
        }
        if (head.Kind is not ("jpeg" or "mpo")) return true;
        while (at + 1 < data.Length) {
            if (data[at] != 0xff || data[at + 1] is 0 or 0xff or >= 0xd0 and <= 0xd7) at += data[at] == 0xff && data[at + 1] != 0xff ? 2 : 1;
            else if (data[at + 1] == 0xd9) return true;
            else if (at + 3 < data.Length) at += 2 + BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(at + 2));   // tables of the next scan
            else return false;
        }
        return false;
    }

    /// <summary>How many pixels there are in the codes of a GIF, up to one that means nothing.</summary>
    static long Unpacked(List<byte> codes, int depth) {
        if (depth > 11) return 0;
        int clear = 1 << depth, next = clear + 2, size = depth + 1, last = 0, bits = 0;
        uint held = 0;
        long all = 0;
        var lengths = new int[4096];
        Array.Fill(lengths, 1, 0, clear);
        foreach (byte b in codes) {
            held |= (uint)b << bits;
            for (bits += 8; bits >= size;) {
                int code = (int)(held & (1u << size) - 1);
                (held, bits) = (held >> size, bits - size);
                if (code == clear) {
                    (next, size, last) = (clear + 2, depth + 1, 0);
                    continue;
                }
                if (code == clear + 1) return all;
                if (code > next || code == next && last == 0) return all;
                if (last > 0 && next < 4096) {
                    lengths[next++] = last + 1;
                    if (next == 1 << size && size < 12) size++;
                }
                all += last = lengths[code];
            }
        }
        return all;
    }

    /// <summary>The first picture of a file: its size, the format it has, and its pixels as BGRA, CMYK or, of a GIF, numbers of colors.</summary>
    static unsafe (int Width, int Height, Guid Format, byte[] Raw) FromWindows(byte[] data, string kind) {
        static void** Table(nint o) => *(void***)o;
        static void Check(int hr) {
            if (hr < 0) throw Bad($"cannot be decoded: {hr:x8}");
        }
        nint factory = 0, stream = 0, decoder = 0, frame = 0, converter = 0;
        try {
            Guid type = Factory, face = IFactory, format, to;
            Check(CoCreateInstance(&type, 0, 1, &face, &factory));
            fixed (byte* p = data) stream = SHCreateMemStream(p, (uint)data.Length);
            if (stream == 0) throw new OutOfMemoryException();
            Check(((delegate* unmanaged<nint, nint, Guid*, int, nint*, int>)Table(factory)[4])(factory, stream, null, 0, &decoder));   // CreateDecoderFromStream
            Check(((delegate* unmanaged<nint, uint, nint*, int>)Table(decoder)[13])(decoder, 0, &frame));   // GetFrame
            uint w, h;
            Check(((delegate* unmanaged<nint, uint*, uint*, int>)Table(frame)[3])(frame, &w, &h));   // GetSize
            CheckSize(w, h);
            Check(((delegate* unmanaged<nint, Guid*, int>)Table(frame)[4])(frame, &format));   // GetPixelFormat
            to = kind == "gif" ? Indexed : format == Cmyk ? Cmyk : Bgra;
            nint source = frame;
            if (format != to) {
                Check(((delegate* unmanaged<nint, nint*, int>)Table(factory)[10])(factory, &converter));   // CreateFormatConverter
                Check(((delegate* unmanaged<nint, nint, Guid*, int, nint, double, int, int>)Table(converter)[8])(converter, frame, &to, 0, 0, 0, 0));   // Initialize
                source = converter;
            }
            uint wide = w * (to == Indexed ? 1u : 4u);
            var raw = new byte[wide * h];
            fixed (byte* p = raw) Check(((delegate* unmanaged<nint, nint, uint, uint, byte*, int>)Table(source)[7])(source, 0, wide, (uint)raw.Length, p));   // CopyPixels
            return ((int)w, (int)h, format, raw);
        } finally {
            foreach (nint o in (ReadOnlySpan<nint>)[converter, frame, decoder, stream, factory])
                if (o != 0) Marshal.Release(o);
        }
    }

    [LibraryImport("ole32")] private static unsafe partial int CoCreateInstance(Guid* type, nint outer, uint context, Guid* face, nint* made);
    [LibraryImport("shlwapi")] private static unsafe partial nint SHCreateMemStream(byte* data, uint size);
}
