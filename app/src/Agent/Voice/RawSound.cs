using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SightPilot.Agent.Voice;

/// <summary>A microphone with nothing done to its sound. Everything on one thread; IOException once it is gone.</summary>
interface IRaw {
    void Start();
    /// <summary>What was recorded since.</summary>
    float[] Read();
    /// <summary>Whether it still is the default one.</summary>
    bool Current();
    void Close();
}

/// <summary>The default microphone as it is where that can be had: what Windows does to the sound, taking out what this
/// computer plays and noise, garbles a short 停.</summary>
/// <param name="raw">Opens it.</param>
/// <param name="plain">Opens it the usual way, with what Windows does.</param>
sealed class RawSound(Func<IRaw> raw, Func<Action<float[]>, IDisposable> plain) {
    internal int Look = 1000;   // milliseconds; how often to see whether the microphone is still the default one, and any sound came
    internal Func<IRaw> Raw => raw;

    public RawSound() : this(() => new Raw(), put => new PlainStream(put)) { }

    /// <summary>microphone() of ears.py. put gets blocks of Ears.Block samples, from another thread, until the stream is
    /// disposed of.</summary>
    public IDisposable Open(Action<float[]> put) {
        try {
            return new RawStream(this, put);
        } catch (Exception e) {
            Console.Error.WriteLine("no raw sound: " + e.Message);
            return Plain(put);
        }
    }

    public IDisposable Plain(Action<float[]> put) => plain(put);
}

/// <summary>The stream of a Raw. When another microphone has become the default one, or this one is gone or gives no sound, it
/// goes on with what is opened then: a Raw stays with its microphone.</summary>
sealed class RawStream : IDisposable {
    const int PollMs = 10;   // how often new sound is asked for

    readonly RawSound sound;
    readonly Action<float[]> put;
    readonly ManualResetEvent over = new(false);
    readonly Thread thread;
    IDisposable? next;

    public RawStream(RawSound sound, Action<float[]> put) {
        (this.sound, this.put) = (sound, put);
        var opened = new TaskCompletionSource();
        thread = new Thread(() => Run(opened)) { IsBackground = true };
        thread.Start();
        opened.Task.GetAwaiter().GetResult();
    }

    void Run(TaskCompletionSource opened) {
        IRaw? mic = null;
        try {
            mic = sound.Raw();
            mic.Start();
        } catch (Exception e) {
            mic?.Close();
            opened.SetException(e);
            return;
        }
        opened.SetResult();
        var rest = new List<float>();
        bool heard = false;
        var looked = Stopwatch.StartNew();
        try {
            while (!over.WaitOne(PollMs)) {
                rest.AddRange(mic.Read());
                int at = 0;
                for (; rest.Count - at >= Ears.Block; at += Ears.Block) {
                    put([.. CollectionsMarshal.AsSpan(rest).Slice(at, Ears.Block)]);
                    heard = true;
                }
                rest.RemoveRange(0, at);
                if (looked.ElapsedMilliseconds < sound.Look) continue;
                if (!heard || !mic.Current()) break;
                looked.Restart();
            }
        } catch (Exception e) {   // it was unplugged, mostly
            Console.Error.WriteLine("microphone lost: " + e.Message);
        }
        mic.Close();
        if (over.WaitOne(0)) return;
        try {
            next = heard ? sound.Open(put) : sound.Plain(put);
        } catch (Exception e) {   // no sound comes then, and Microphone tells
            Console.Error.WriteLine("no microphone: " + e.Message);
        }
    }

    public void Dispose() {
        over.Set();
        thread.Join();   // nothing is put after this
        next?.Dispose();
    }
}

/// <summary>WAVEFORMATEX</summary>
[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct WaveFormat {
    public ushort Tag, Channels;
    public uint Rate, BytesPerSecond;
    public ushort Align, Bits, More;

    /// <summary>One channel at our rate. Windows converts it.</summary>
    public static WaveFormat Mono(ushort tag, ushort bits) => new() {
        Tag = tag, Channels = 1, Rate = Ears.Rate, BytesPerSecond = (uint)(Ears.Rate * bits / 8), Align = (ushort)(bits / 8), Bits = bits };
}

/// <summary>The default microphone with nothing done to its sound, also where the user has the enhancements of Windows on.
/// IOException if it cannot be had so.</summary>
sealed unsafe partial class Raw : IRaw {
    const int All = 23, Capture = 1;   // CLSCTX_ALL, eCapture
    static readonly Guid Enumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), IEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6"),
        IClient = new("726778CD-F60A-4EDA-82DE-E47610CD78AA"), ISound = new("C8ADBD64-E71E-48A0-A4DE-185C395CD317");

    nint devices, client, sound;   // IMMDeviceEnumerator, IAudioClient2, IAudioCaptureClient
    readonly string id;

    public Raw() : this(Devices()) { }

    /// <param name="devices">An IMMDeviceEnumerator, which is released with this.</param>
    internal Raw(nint devices) {
        this.devices = devices;
        nint device = 0;
        try {
            device = Default();
            id = Id(device);
            nint at = 0;
            fixed (Guid* wanted = &IClient) Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Method(device, 3))(device, wanted, All, 0, &at));
            client = Some(at);
            var how = new Properties { Size = sizeof(Properties), Options = 1 };   // AUDCLNT_STREAMOPTIONS_RAW
            Check(((delegate* unmanaged[Stdcall]<nint, Properties*, int>)Method(client, 16))(client, &how));
            // Windows converts it to float, mono, at our rate; it keeps up to a second for us.
            var format = WaveFormat.Mono(3, 32);   // WAVE_FORMAT_IEEE_FLOAT
            Check(((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, WaveFormat*, Guid*, int>)Method(client, 3))(client, 0, 0x88000000, 10_000_000, 0, &format, null));
            at = 0;
            fixed (Guid* wanted = &ISound) Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Method(client, 14))(client, wanted, &at));
            sound = Some(at);
        } catch {
            Release();
            throw;
        } finally {
            Drop(ref device);
        }
    }

    static nint Devices() {
        CoInitializeEx(0, 0);
        nint at = 0;
        fixed (Guid* id = &Enumerator, wanted = &IEnumerator) CoCreateInstance(id, 0, All, wanted, &at);
        return Some(at);
    }

    /// <summary>What the user chose for everything, not the one for calls.</summary>
    nint Default() {
        nint at = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Method(devices, 4))(devices, Capture, 0, &at));
        return Some(at);
    }

    static string Id(nint device) {
        char* at = null;
        Check(((delegate* unmanaged[Stdcall]<nint, char**, int>)Method(device, 5))(device, &at));
        try {
            return new(at);
        } finally {
            Marshal.FreeCoTaskMem((nint)at);
        }
    }

    public bool Current() {
        nint device = Default();
        try {
            return Id(device) == id;
        } finally {
            Drop(ref device);
        }
    }

    public void Start() => Check(((delegate* unmanaged[Stdcall]<nint, int>)Method(client, 10))(client));

    public float[] Read() {
        var all = new List<float>();
        while (true) {
            uint more = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Method(sound, 5))(sound, &more));
            if (more == 0) return [.. all];
            float* at = null;
            uint n = 0, flags = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, float**, uint*, uint*, ulong*, ulong*, int>)Method(sound, 3))(sound, &at, &n, &flags, null, null));
            if ((flags & 2) != 0) all.AddRange(new float[n]);   // AUDCLNT_BUFFERFLAGS_SILENT, whatever is in it
            else all.AddRange(new ReadOnlySpan<float>(at, (int)n));
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)Method(sound, 4))(sound, n));
        }
    }

    public void Close() {
        if (client != 0) ((delegate* unmanaged[Stdcall]<nint, int>)Method(client, 11))(client);
        Release();
    }

    void Release() {
        Drop(ref sound);
        Drop(ref client);
        Drop(ref devices);
    }

    /// <summary>A method of a COM object by its place in the table.</summary>
    static void* Method(nint of, int n) => (*(void***)of)[n];

    static void Check(int error) {
        if (error < 0) throw new IOException($"COM {error:x8}");
    }

    static nint Some(nint at) => at != 0 ? at : throw new IOException("COM: nothing there");

    static void Drop(ref nint at) {
        if (at != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)Method(at, 2))(at);
        at = 0;
    }

    /// <summary>AudioClientProperties. Category 0 is no call.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct Properties {
        public int Size, Offload, Category, Options;
    }

    [LibraryImport("ole32")]
    private static partial int CoInitializeEx(nint reserved, uint how);
    [LibraryImport("ole32")]
    private static partial int CoCreateInstance(Guid* id, nint outer, uint context, Guid* wanted, nint* at);
}

/// <summary>WAVEHDR</summary>
[StructLayout(LayoutKind.Sequential)]
unsafe struct WaveHeader {
    public short* Data;
    public uint Size, Recorded;
    public nint User;
    public uint Flags, Loops;
    public nint Next, Reserved;
}

/// <summary>plain() of ears.py: the default microphone with what Windows does to its sound. PortAudio, which the Python has for
/// this, does the same: it opens no device but whatever Windows has as the default now, also after a headset was plugged in, takes
/// 16 bits and makes them floats.</summary>
sealed unsafe class PlainStream : IDisposable {
    internal const int Buffers = 32;   // a second, as long as a Raw keeps it for us
    const uint Mapper = 0xffffffff, ByEvent = 0x50000, Done = 1;   // WAVE_MAPPER, CALLBACK_EVENT, WHDR_DONE

    readonly WaveIn api;
    readonly Action<float[]> put;
    static readonly List<AutoResetEvent> kept = [];   // those Windows may still set
    readonly AutoResetEvent filled = new(false);
    readonly WaveHeader* headers;
    readonly Thread thread;
    volatile bool over;
    nint device;

    public PlainStream(Action<float[]> put) : this(put, new WaveIn()) { }

    internal PlainStream(Action<float[]> put, WaveIn api) {
        (this.put, this.api) = (put, api);
        thread = new Thread(Run) { IsBackground = true };
        var format = WaveFormat.Mono(1, 16);   // WAVE_FORMAT_PCM
        api.Check(api.Open(out device, Mapper, &format, filled.SafeWaitHandle.DangerousGetHandle(), 0, ByEvent));
        headers = (WaveHeader*)NativeMemory.AllocZeroed(Buffers, (nuint)(sizeof(WaveHeader) + Ears.Block * sizeof(short)));
        try {
            for (int i = 0; i < Buffers; i++) {
                var h = headers + i;
                h->Data = (short*)(headers + Buffers) + i * Ears.Block;
                h->Size = Ears.Block * sizeof(short);
                api.Check(api.Prepare(device, h));
                api.Check(api.Add(device, h));
            }
            api.Check(api.Start(device));
        } catch {
            Close();
            throw;
        }
        thread.Start();
    }

    void Run() {
        try {
            for (int i = 0; ;) {
                filled.WaitOne();
                for (; !over && (Volatile.Read(ref headers[i].Flags) & Done) != 0; i = (i + 1) % Buffers) {   // they are filled in turn
                    var h = headers + i;
                    var block = new float[Ears.Block];
                    int n = (int)h->Recorded / sizeof(short);
                    for (int k = 0; k < n; k++) block[k] = h->Data[k] / 32768f;
                    api.Check(api.Add(device, h));
                    put(block);
                }
                if (over) return;
            }
        } catch (Exception e) {   // no sound comes then, and Microphone tells
            Console.Error.WriteLine("microphone lost: " + e.Message);
        }
    }

    public void Dispose() {
        if (over) return;
        over = true;
        filled.Set();
        thread.Join();   // nothing is put after this
        Close();
    }

    void Close() {
        api.Reset(device);   // gives back the buffers
        bool done = true;
        for (int i = 0; i < Buffers; i++) done &= api.Unprepare(device, headers + i) == 0;
        done &= api.Close(device) == 0;
        if (!done) {   // it was unplugged, and Windows may still write there
            lock (kept) kept.Add(filled);
            return;
        }
        NativeMemory.Free(headers);
        filled.Dispose();
    }
}

/// <summary>The waveIn functions of Windows.</summary>
unsafe partial class WaveIn {
    public virtual int Open(out nint device, uint which, WaveFormat* format, nint callback, nint instance, uint how) => waveInOpen(out device, which, format, callback, instance, how);
    public virtual int Prepare(nint device, WaveHeader* h) => waveInPrepareHeader(device, h, sizeof(WaveHeader));
    public virtual int Add(nint device, WaveHeader* h) => waveInAddBuffer(device, h, sizeof(WaveHeader));
    public virtual int Start(nint device) => waveInStart(device);
    public virtual int Reset(nint device) => waveInReset(device);
    public virtual int Unprepare(nint device, WaveHeader* h) => waveInUnprepareHeader(device, h, sizeof(WaveHeader));
    public virtual int Close(nint device) => waveInClose(device);

    public void Check(int error) {
        if (error == 0) return;
        const int room = 256;   // MAXERRORLENGTH
        char* text = stackalloc char[room];
        throw new IOException(waveInGetErrorText(error, text, room) == 0 ? new string(text) : $"waveIn {error}");
    }

    [LibraryImport("winmm")] private static partial int waveInOpen(out nint device, uint which, WaveFormat* format, nint callback, nint instance, uint how);
    [LibraryImport("winmm")] private static partial int waveInPrepareHeader(nint device, WaveHeader* h, int size);
    [LibraryImport("winmm")] private static partial int waveInAddBuffer(nint device, WaveHeader* h, int size);
    [LibraryImport("winmm")] private static partial int waveInStart(nint device);
    [LibraryImport("winmm")] private static partial int waveInReset(nint device);
    [LibraryImport("winmm")] private static partial int waveInUnprepareHeader(nint device, WaveHeader* h, int size);
    [LibraryImport("winmm")] private static partial int waveInClose(nint device);
    [LibraryImport("winmm", EntryPoint = "waveInGetErrorTextW")] private static partial int waveInGetErrorText(int error, char* text, int room);
}
