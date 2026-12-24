using System.Runtime.InteropServices;

namespace SightPilot.Agent.Voice;

/// <summary>Sums over sound to the last bit as numpy does them. All of it is float32 there as well: the square, the sum,
/// the mean, + 1e-9, log10 and what is compared with a limit.</summary>
static class Samples {
    /// <summary>10*np.log10(np.mean(x**2)+1e-9)</summary>
    public static float Db(ReadOnlySpan<float> x) => 10 * MathF.Log10(Power(x) + 1e-9f);

    /// <summary>np.mean(x**2), NaN for nothing. Only the division is done in double precision.</summary>
    public static float Power(ReadOnlySpan<float> x) => (float)((double)Squares(x) / x.Length);

    /// <summary>np.sum(x**2). numpy adds up pairwise, and rounding depends on the order.</summary>
    static float Squares(ReadOnlySpan<float> x) {
        int n = x.Length;
        if (n > 128) {
            int half = n / 2 - n / 2 % 8;
            return Squares(x[..half]) + Squares(x[half..]);
        }
        float sum = 0;
        int i = 0;
        if (n >= 8) {
            Span<float> r = stackalloc float[8];
            r.Clear();
            for (; i < n - n % 8; i++) r[i % 8] += x[i] * x[i];
            sum = r[0] + r[1] + (r[2] + r[3]) + (r[4] + r[5] + (r[6] + r[7]));
        }
        for (; i < n; i++) sum += x[i] * x[i];
        return sum;
    }

    /// <summary>max() of Python, which leaves out a NaN unless it comes first.</summary>
    public static float Max(IEnumerable<float> all) => all.Aggregate((best, x) => x > best ? x : best);

    /// <summary>int(np.argmin(all)): the first of the smallest; a NaN counts as smaller than anything.</summary>
    public static int Least(ReadOnlySpan<float> all) {
        int at = 0;
        for (int i = 1; i < all.Length && !float.IsNaN(all[at]); i++)
            if (all[i] < all[at] || float.IsNaN(all[i])) at = i;
        return at;
    }

    /// <summary>np.concatenate(blocks), which refuses to do it with none.</summary>
    public static float[] Join(ReadOnlySpan<float[]> blocks) {
        if (blocks.IsEmpty) throw new ArgumentException("need at least one array to concatenate");
        int n = 0;
        foreach (var b in blocks) n += b.Length;
        var all = new float[n];
        n = 0;
        foreach (var b in blocks) {
            b.CopyTo(all, n);
            n += b.Length;
        }
        return all;
    }

    /// <summary>all[from:to], negative places counting from the end.</summary>
    public static ReadOnlySpan<T> Slice<T>(ReadOnlySpan<T> all, long from, long to) {
        int n = all.Length;
        int a = (int)Math.Clamp(from < 0 ? from + n : from, 0, n), b = (int)Math.Clamp(to < 0 ? to + n : to, 0, n);
        return a < b ? all[a..b] : [];
    }

    /// <summary>A WAV file of it: one channel, 16 bits.</summary>
    public static byte[] Wav(ReadOnlySpan<float> sound, int rate) {
        int size = sound.Length * 2;
        var file = new MemoryStream(44 + size);
        var w = new BinaryWriter(file);
        w.Write("RIFF"u8);
        w.Write(36 + size);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);   // PCM
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(size);
        var data = new short[sound.Length];
        for (int i = 0; i < data.Length; i++) data[i] = (short)(int)(Math.Clamp(sound[i], -1f, 1f) * 32767);
        w.Write(MemoryMarshal.AsBytes(data.AsSpan()));   // little-endian, as is every Windows
        return file.ToArray();
    }
}
