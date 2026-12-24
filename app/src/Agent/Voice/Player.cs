using System.Buffers.Binary;
using System.Diagnostics;

namespace SightPilot.Agent.Voice;

/// <summary>A recording in place of the microphone: played from its start whenever it is opened, then silence. It calls put
/// from a thread of its own.</summary>
public sealed class Player : IDisposable {
    readonly float[] x;
    readonly Action<float[]> put;
    readonly ManualResetEvent over = new(false);

    public Player(string path, Action<float[]> put) {
        (x, this.put) = (Load(path), put);
        Daemon.Start(Play);
    }

    void Play() {
        long start = Stopwatch.GetTimestamp();
        for (long i = 0; ; i += Ears.Block) {
            double left = (i + Ears.Block) / (double)Ears.Rate - Stopwatch.GetElapsedTime(start).TotalSeconds;
            if (over.WaitOne(TimeSpan.FromSeconds(Math.Max(0, left)))) return;
            var block = new float[Ears.Block];
            if (i < x.Length) x.AsSpan((int)i, (int)Math.Min(Ears.Block, x.Length - i)).CopyTo(block);
            put(block);
        }
    }

    public void Dispose() => over.Set();

    /// <summary>load() of bench.py: the first channel of a WAV file with 16 bits, at Ears.Rate.</summary>
    internal static float[] Load(string path) {
        var (channels, rate, bytes) = Parse(File.ReadAllBytes(path));
        var data = bytes.Span;
        int count = data.Length / (2 * channels);
        var all = new double[count];
        for (int i = 0; i < count; i++) all[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(2 * channels * i)..]) / 32768.0;
        if (rate == Ears.Rate) return Array.ConvertAll(all, v => (float)v);
        // Linear is enough here: speech energy sits well below 8 kHz.
        double step = rate / (double)Ears.Rate;
        var sound = new float[(int)Math.Ceiling(count / step)];
        for (int i = 0; i < sound.Length; i++) {
            double at = i * step;
            int j = (int)at;
            sound[i] = (float)(j >= count - 1 ? all[^1] : j == at ? all[j] : (all[j + 1] - all[j]) * (at - j) + all[j]);
        }
        return sound;
    }

    static (int Channels, int Rate, ReadOnlyMemory<byte> Data) Parse(byte[] file) {
        static InvalidDataException Bad(string what) => new(what);
        if (file.Length < 12 || !file.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !file.AsSpan(8, 4).SequenceEqual("WAVE"u8)) throw Bad("not a WAVE file");
        int channels = 0, rate = 0;
        for (long at = 12; at + 8 <= file.Length;) {
            var head = file.AsSpan((int)at);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(head[4..]);
            var body = file.AsMemory((int)at + 8, (int)Math.Min(size, file.Length - at - 8));
            if (head[..4].SequenceEqual("fmt "u8)) {
                var f = body.Span;
                if (f.Length < 16) throw Bad("bad fmt chunk");
                int tag = BinaryPrimitives.ReadUInt16LittleEndian(f);
                if (tag == 0xfffe && f.Length >= 26) tag = BinaryPrimitives.ReadUInt16LittleEndian(f[24..]);   // WAVE_FORMAT_EXTENSIBLE
                channels = BinaryPrimitives.ReadUInt16LittleEndian(f[2..]);
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(f[4..]);
                if (tag != 1 || channels == 0 || (BinaryPrimitives.ReadUInt16LittleEndian(f[14..]) + 7) / 8 != 2) throw Bad("not PCM with 16 bits");
            } else if (head[..4].SequenceEqual("data"u8)) {
                return channels > 0 ? (channels, rate, body) : throw Bad("data chunk before fmt chunk");
            }
            at += 8 + size + size % 2;
        }
        throw Bad("fmt chunk and/or data chunk missing");
    }
}
