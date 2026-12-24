using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

/// <summary>The microphone as it is, with devices in place of the ones of Windows: no microphone is opened here.</summary>
[TestClass]
public class RawSoundTest {
    sealed class FakeRaw : IRaw {
        readonly RawSoundTest test;
        int n;
        public volatile bool Default = true, Closed;

        public FakeRaw(RawSoundTest test) {
            this.test = test;
            Fail("open");
            lock (test.raws) test.raws.Add(this);
        }

        void Fail(string at) {
            if (test.fails == at) throw new IOException(at);
        }

        public void Start() => Fail("start");

        public float[] Read() {
            Fail("read");
            if (test.silent) return [];
            n += 200;
            return [.. Enumerable.Range(n - 200, 200).Select(i => (float)i)];
        }

        public bool Current() => Default;
        public void Close() => Closed = true;
    }

    sealed class FakePlain : IDisposable {
        public volatile bool Closed;
        public void Dispose() => Closed = true;
    }

    readonly List<FakeRaw> raws = [];
    readonly List<FakePlain> plain = [];
    readonly List<float[]> blocks = [];
    readonly List<IDisposable> streams = [];
    volatile string? fails;   // where a raw microphone fails: "open", "start" or "read"
    volatile bool silent, none;

    IDisposable Open() {
        var stream = new RawSound(() => new FakeRaw(this), _ => {
            if (none) throw new IOException();
            var made = new FakePlain();
            lock (plain) plain.Add(made);
            return made;
        }) { Look = 100 }.Open(block => {
            lock (blocks) blocks.Add(block);
        });
        streams.Add(stream);
        return stream;
    }

    static int Count<T>(List<T> all) {
        lock (all) return all.Count;
    }

    [TestCleanup]
    public void Close() => streams.ForEach(s => s.Dispose());

    [TestMethod]
    public void The_same_blocks_as_ever_until_it_is_closed() {
        var stream = Open();
        Until.True(() => Count(blocks) >= 3);
        stream.Dispose();
        int n = blocks.Count;
        Assert.IsTrue(blocks.TrueForAll(b => b.Length == Ears.Block));
        CollectionAssert.AreEqual(Enumerable.Range(0, n * Ears.Block).Select(i => (float)i).ToArray(), Samples.Join(blocks.ToArray()));
        Thread.Sleep(50);
        Assert.AreEqual((n, true, 0), (blocks.Count, raws[0].Closed, plain.Count));
    }

    [TestMethod]
    public void Opened_the_usual_way_where_it_cannot_be_had_raw() {
        fails = "open";
        Assert.AreSame(Open(), plain[0]);
        fails = "start";
        Assert.AreSame(Open(), plain[1]);
        Assert.IsTrue(raws[0].Closed);
    }

    [TestMethod]
    public void Goes_on_with_the_new_default() {
        var stream = Open();
        Until.True(() => Count(blocks) > 0);
        raws[0].Default = false;   // a headset was plugged in
        Until.True(() => Count(raws) == 2);
        Assert.IsTrue(raws[0].Closed);
        int n = Count(blocks);
        Until.True(() => Count(blocks) > n);
        fails = "open";   // and one that is only to be had as before
        raws[1].Default = false;
        Until.True(() => Count(plain) > 0);
        stream.Dispose();
        Assert.IsTrue(raws[1].Closed && plain[0].Closed);
    }

    [TestMethod]
    public void Goes_on_as_before_when_no_sound_comes() {
        silent = true;
        var stream = Open();
        Until.True(() => Count(plain) > 0);
        fails = "read";   // nor when it breaks at once: that would go round and round
        Open();
        Until.True(() => Count(plain) == 2);
        stream.Dispose();
        Assert.AreEqual((2, true, true), (raws.Count, raws.TrueForAll(r => r.Closed), plain[0].Closed));
    }

    [TestMethod]
    public void No_microphone_left() {
        var stream = Open();
        Until.True(() => Count(blocks) > 0);
        none = true;
        fails = "open";
        raws[0].Default = false;
        Until.True(() => raws[0].Closed);
        Thread.Sleep(50);
        stream.Dispose();   // no sound comes any more, which Microphone tells
        Assert.AreEqual(0, plain.Count);
    }

    [TestMethod]
    public void Windows_is_asked_to_leave_the_sound_alone() {
        using var windows = new FakeWindows();
        var raw = new Raw(windows.Devices);
        string[] asked = [
            "default 1 0", "id", "activate 726778cd-f60a-4eda-82de-e47610cd78aa 23 0",
            "properties 10000000000000000000000001000000",   // struct.pack("<IIii", 16, 0, 0, 1): no call, and raw
            "initialize 0 88000000 10000000 0 03000100803e000000fa0000040020000000 0",   // struct.pack("<HHIIHHH", 3, 1, RATE, 4*RATE, 4, 32, 0)
            "service c8adbd64-e71e-48a0-a4de-185c395cd317"];
        CollectionAssert.AreEqual(asked, windows.Asked);
        raw.Start();
        Assert.IsTrue(raw.Current());
        windows.Default = "another";
        Assert.IsFalse(raw.Current());
        raw.Close();
        raw.Close();
        CollectionAssert.AreEqual(new[] { "start", "default 1 0", "id", "default 1 0", "id", "stop" }, windows.Asked[asked.Length..]);
        Assert.AreEqual(0, windows.Held);
    }

    [TestMethod]
    public void A_microphone_that_cannot_do_it() {
        foreach (string at in new[] { "default", "id", "activate", "properties", "initialize", "service" }) {
            using var windows = new FakeWindows { Fails = at };
            Assert.AreEqual("COM 88890020", Assert.ThrowsException<IOException>(() => new Raw(windows.Devices)).Message);
            Assert.IsTrue(windows.Asked[^1].StartsWith(at, StringComparison.Ordinal), at);
            Assert.AreEqual(0, windows.Held, at);
        }
    }

    [TestMethod]
    public void The_packets_of_Windows() {
        using var windows = new FakeWindows();
        var raw = new Raw(windows.Devices);
        windows.Packets.AddRange([([0, 1, 2], 0), ([1, 1], 2), ([], 0)]);   // 2: silent, whatever is in it
        CollectionAssert.AreEqual(new float[] { 0, 1, 2, 0, 0 }, raw.Read());
        CollectionAssert.AreEqual(new[] { "given 3", "given 2", "given 0" }, windows.Asked[^3..]);
        Assert.AreEqual(0, raw.Read().Length);
        foreach (string at in new[] { "size", "packet", "given" }) {   // it was unplugged
            windows.Packets.Add(([1], 0));
            windows.Fails = at;
            Assert.ThrowsException<IOException>(raw.Read);
        }
        raw.Close();
        Assert.AreEqual(0, windows.Held);
    }

    [TestMethod]
    public unsafe void The_usual_way_gives_the_same_blocks_of_floats() {
        var windows = new FakeWaveIn();
        var stream = new PlainStream(block => {
            lock (blocks) blocks.Add(block);
        }, windows);
        Assert.AreEqual("open ffffffff 01000100803e0000007d0000020010000000 50000", windows.Asked[0]);   // whatever is the default, PCM, mono, 16 bits
        Assert.AreEqual(48, sizeof(WaveHeader));
        for (int i = 0; i < 100; i++) {   // more than there are buffers
            windows.Fill((short)(i * 100 - 5000));
            if (i % 7 == 0) Until.True(() => Count(blocks) == i + 1);
        }
        Until.True(() => Count(blocks) == 100);
        stream.Dispose();
        stream.Dispose();
        for (int i = 0; i < 100; i++) Assert.IsTrue(blocks[i].Length == Ears.Block && blocks[i].All(v => v == (i * 100 - 5000) / 32768f), $"block {i}");
        CollectionAssert.AreEqual(new[] { "start", "reset", "close" }, windows.Asked[1..]);
        Assert.AreEqual(0, windows.Prepared);
    }

    [TestMethod]
    public void The_usual_way_may_fail_too() {
        foreach (string at in new[] { "open", "prepare", "add", "start" }) {
            var windows = new FakeWaveIn { Fails = at };
            Assert.AreNotEqual("", Assert.ThrowsException<IOException>(() => new PlainStream(_ => { }, windows)).Message);
            Assert.AreEqual((0, at != "open"), (windows.Prepared, windows.Asked.Contains("close")), at);
        }
        var lost = new FakeWaveIn();
        var stream = new PlainStream(_ => { }, lost);
        lost.Fails = "add";
        lost.Fill(1);
        stream.Dispose();   // it was unplugged, and nothing hangs
        Assert.AreEqual(0, lost.Prepared);
    }

    /// <summary>In a method of its own, so that nothing here holds the stream any more.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Closed(FakeWaveIn windows, string fails) {
        var stream = new PlainStream(_ => { }, windows);
        windows.Fails = fails;
        stream.Dispose();
    }

    [TestMethod]
    public unsafe void Nothing_is_freed_that_Windows_still_holds() {
        foreach (string at in new[] { "unprepare", "close" }) {
            var windows = new FakeWaveIn();
            Closed(windows, at);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Assert.AreEqual(PlainStream.Buffers, windows.Unprepared.Count, at);   // each was tried
            foreach (nint h in windows.Unprepared) {
                Assert.AreEqual((nint)(((WaveHeader*)windows.Unprepared[0]) + PlainStream.Buffers) + windows.Unprepared.IndexOf(h) * Ears.Block * sizeof(short), (nint)((WaveHeader*)h)->Data, at);
                windows.Write((WaveHeader*)h, 1);
            }
            Assert.IsTrue(windows.Set(), at);
        }
    }

    /// <summary>waveIn, whose sound is what Fill() gives.</summary>
    sealed unsafe class FakeWaveIn : WaveIn {
        public readonly List<string> Asked = [];
        public string? Fails;
        public int Prepared;
        public readonly List<nint> Unprepared = [];
        readonly Queue<nint> waiting = new();
        nint filled;

        int Done(string what, int error = 6) => Fails == what ? error : 0;   // MMSYSERR_NODRIVER

        public override int Open(out nint device, uint which, WaveFormat* format, nint callback, nint instance, uint how) {
            Asked.Add($"open {which:x} {Convert.ToHexStringLower(new ReadOnlySpan<byte>(format, sizeof(WaveFormat)))} {how:x}");
            (device, filled) = (7, callback);
            return Done("open");
        }

        public override int Prepare(nint device, WaveHeader* h) {
            if (Done("prepare") is not 0 and var error) return error;
            Prepared++;
            h->Flags = 2;
            return 0;
        }

        public override int Add(nint device, WaveHeader* h) {
            if (Done("add") is not 0 and var error) return error;
            Assert.AreEqual(2u, h->Flags & 2);
            lock (waiting) {
                h->Flags &= ~1u;
                waiting.Enqueue((nint)h);
            }
            return 0;
        }

        public void Fill(short value) {
            nint next = 0;
            Until.True(() => {
                lock (waiting) return waiting.TryDequeue(out next);
            });
            Write((WaveHeader*)next, value);
            Set();
        }

        public void Write(WaveHeader* h, short value) {
            new Span<short>(h->Data, (int)h->Size / 2).Fill(value);
            h->Recorded = h->Size;
            Volatile.Write(ref h->Flags, h->Flags | 1);
        }

        public bool Set() => SetEvent(filled) != 0;

        public override int Start(nint device) {
            Asked.Add("start");
            return Done("start");
        }

        public override int Reset(nint device) {
            Asked.Add("reset");
            return 0;
        }

        public override int Unprepare(nint device, WaveHeader* h) {
            if ((h->Flags & 2) != 0) Prepared--;
            Unprepared.Add((nint)h);
            return Done("unprepare", 33);   // WAVERR_STILLPLAYING
        }

        public override int Close(nint device) {
            Asked.Add("close");
            return Done("close", 33);
        }

        [DllImport("kernel32")] static extern int SetEvent(nint h);
    }

    /// <summary>The four COM objects behind the default microphone, with tables of functions as Windows has them. What is called in
    /// the wrong place fails.</summary>
    sealed unsafe class FakeWindows : IDisposable {
        const int Error = unchecked((int)0x88890020), Size = 24;
        readonly nint memory = Marshal.AllocHGlobal(4 * (2 + Size) * sizeof(nint) + 4096);
        GCHandle self;
        public readonly List<string> Asked = [];
        public string Default = "麦克风";
        public string? Fails;
        public int Held;   // references that were not released
        public readonly List<(float[] Sound, uint Flags)> Packets = [];

        public FakeWindows() {
            self = GCHandle.Alloc(this);
            for (int k = 0; k < 4; k++) {
                nint* at = At(k);
                (at[0], at[1]) = ((nint)(at + 2), GCHandle.ToIntPtr(self));
                for (int i = 0; i < Size; i++) at[2 + i] = (nint)(delegate* unmanaged[Stdcall]<nint, int>)&Wrong;
                at[2 + 2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Release;
            }
            Held = 1;
            At(0)[2 + 4] = (nint)(delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)&GetDefault;
            At(1)[2 + 3] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)&Activate;
            At(1)[2 + 5] = (nint)(delegate* unmanaged[Stdcall]<nint, nint*, int>)&GetId;
            At(2)[2 + 3] = (nint)(delegate* unmanaged[Stdcall]<nint, int, uint, long, long, byte*, nint, int>)&Initialize;
            At(2)[2 + 10] = (nint)(delegate* unmanaged[Stdcall]<nint, int>)&StartIt;
            At(2)[2 + 11] = (nint)(delegate* unmanaged[Stdcall]<nint, int>)&StopIt;
            At(2)[2 + 14] = (nint)(delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)&GetService;
            At(2)[2 + 16] = (nint)(delegate* unmanaged[Stdcall]<nint, byte*, int>)&SetProperties;
            At(3)[2 + 3] = (nint)(delegate* unmanaged[Stdcall]<nint, nint*, uint*, uint*, ulong*, ulong*, int>)&GetBuffer;
            At(3)[2 + 4] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, int>)&ReleaseBuffer;
            At(3)[2 + 5] = (nint)(delegate* unmanaged[Stdcall]<nint, uint*, int>)&NextSize;
        }

        nint* At(int k) => (nint*)memory + k * (2 + Size);
        public nint Devices => (nint)At(0);
        static FakeWindows Of(nint at) => (FakeWindows)GCHandle.FromIntPtr(((nint*)at)[1]).Target!;

        int Told(string what) {
            Asked.Add(what);
            return Fails == what.Split(' ')[0] ? Error : 0;
        }

        int Give(int error, int k, nint* got) {
            if (error == 0) (*got, Held) = ((nint)At(k), Held + 1);
            return error;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Wrong(nint at) => Of(at).Told("wrong") | unchecked((int)0x80004001);
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static uint Release(nint at) => (uint)--Of(at).Held;
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int GetDefault(nint at, int flow, int role, nint* got) => Of(at).Give(Of(at).Told($"default {flow} {role}"), 1, got);
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Activate(nint at, Guid* id, uint context, nint more, nint* got) => Of(at).Give(Of(at).Told($"activate {*id} {context} {more}"), 2, got);
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int GetId(nint at, nint* got) {
            *got = Marshal.StringToCoTaskMemUni(Of(at).Default);
            if (Of(at).Told("id") == 0) return 0;
            Marshal.FreeCoTaskMem(*got);
            return Error;
        }
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int SetProperties(nint at, byte* p) => Of(at).Told($"properties {Convert.ToHexStringLower(new ReadOnlySpan<byte>(p, 16))}");
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int Initialize(nint at, int mode, uint flags, long buffer, long period, byte* format, nint session) =>
            Of(at).Told($"initialize {mode} {flags:x} {buffer} {period} {Convert.ToHexStringLower(new ReadOnlySpan<byte>(format, 18))} {session}");
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int GetService(nint at, Guid* id, nint* got) => Of(at).Give(Of(at).Told($"service {*id}"), 3, got);
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int StartIt(nint at) => Of(at).Told("start");
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int StopIt(nint at) => Of(at).Told("stop");

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int NextSize(nint at, uint* n) {
            var me = Of(at);
            // The empty packet is one Windows announced and took back.
            *n = me.Packets.Count == 0 ? 0 : (uint)Math.Max(1, me.Packets[0].Sound.Length);
            return me.Fails == "size" ? Error : 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int GetBuffer(nint at, nint* data, uint* n, uint* flags, ulong* position, ulong* time) {
            var me = Of(at);
            if (me.Fails == "packet" || position != null || time != null) return Error;
            var (sound, how) = me.Packets[0];
            *data = sound.Length == 0 ? 0 : me.memory + 4 * (2 + Size) * sizeof(nint);
            for (int i = 0; i < sound.Length; i++) ((float*)*data)[i] = sound[i];
            (*n, *flags) = ((uint)sound.Length, how);
            return sound.Length == 0 ? 0x08890001 : 0;   // AUDCLNT_S_BUFFER_EMPTY, no error
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        static int ReleaseBuffer(nint at, uint n) {
            Of(at).Packets.RemoveAt(0);
            return Of(at).Told($"given {n}");
        }

        public void Dispose() {
            self.Free();
            Marshal.FreeHGlobal(memory);
        }
    }
}
