using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace SightPilot.Agent.Voice;

/// <summary>Which other program is recording. What the user says to it is not meant for us. All of it on one thread.</summary>
/// <param name="recording">The processes that record now, each once.</param>
/// <param name="name">What the user knows a process by.</param>
public class Others(Func<IReadOnlyCollection<uint>> recording, Func<uint, string> name) {
    const double StartS = 0.3;   // it counts once it has recorded this long: an input method may begin at every press of its key. A guess
    const double EndS = 0.5;     // it is done once it has not recorded for this long

    readonly Dictionary<uint, (double Since, double Last)> seen = [];   // when it began, and when it was last seen to record
    readonly List<(uint Process, string Name)> names = [];              // of those that count
    readonly HashSet<uint> allowed = [];                                // those that make no difference to the user

    /// <summary>The name of the program to make way for, or null. at: the time in seconds.</summary>
    public virtual string? Look(double at) {
        var now = recording();
        foreach (uint p in now) {
            double since = seen.TryGetValue(p, out var s) ? s.Since : at;
            seen[p] = (since, at);
            if (!Counts(p) && at - since >= StartS) names.Add((p, name(p)));
        }
        foreach (uint p in seen.Keys.Where(p => !now.Contains(p) && (!Counts(p) || at - seen[p].Last >= EndS)).ToList()) {
            seen.Remove(p);
            names.RemoveAll(x => x.Process == p);
            allowed.Remove(p);
        }
        foreach (var (p, called) in names)
            if (!allowed.Contains(p)) return called;
        return null;
    }

    bool Counts(uint p) => names.Exists(x => x.Process == p);

    /// <summary>The user wants to be heard all the same, for as long as these record.</summary>
    public virtual void Allow() => allowed.UnionWith(names.Select(x => x.Process));
}

/// <summary>The processes that record now, but for this one, as Windows tells. It opens no microphone. Always called on the
/// same thread.</summary>
/// <param name="flow">0 for those that play.</param>
public sealed unsafe partial class Recording(uint flow = Recording.Capture) {
    const int Capture = 1, Active = 1, All = 23;
    const int Again = 20;   // looks after which the devices are listed anew: one may have been plugged in

    static readonly Guid Enumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), IEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6"),
        IManager = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), IControl = new("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D");

    List<Com>? devices;
    int looks;

    public IReadOnlyCollection<uint> Processes() {
        if (looks == 0) CoInitializeEx(0, 0);
        looks++;
        if (devices is null || looks % Again == 0) devices = Devices();
        var found = new HashSet<uint>();
        if (devices is null) throw new InvalidOperationException("no sound on this computer");   // a TypeError there, which ends the program too
        try {
            foreach (var device in devices) {
                using var sessions = device.Get(5);
                uint count = sessions.Number(3);
                for (uint i = 0; i < count; i++) {
                    using var s = sessions.Get(4, i);
                    if (s.Number(3) != Active) continue;
                    using var control = s.Query(IControl);
                    found.Add(control.Number(14));
                }
            }
        } catch (IOException) {   // it was unplugged
            devices = null;
        }
        found.Remove(0);
        found.Remove((uint)Environment.ProcessId);
        return found;
    }

    List<Com>? Devices() {
        var all = new List<Com>();
        try {
            nint at = 0;
            fixed (Guid* id = &Enumerator, wanted = &IEnumerator) CoCreateInstance(id, 0, All, wanted, &at);
            using var enumerator = new Com(at);
            using var list = enumerator.Get(3, flow, 1);
            uint count = list.Number(3);
            for (uint i = 0; i < count; i++) {
                using var device = list.Get(4, i);
                all.Add(device.Activate(IManager));
            }
            return all;
        } catch (IOException) {   // no sound on this computer, or just now
            return devices;
        }
    }

    /// <summary>A COM object. Its methods are called by their place in its table; the first three are the same for all.</summary>
    sealed class Com(nint at) : IDisposable {
        nint at = at != 0 ? at : throw new IOException("COM: nothing there");

        void* Method(int n) => (*(void***)at)[n];

        static void Check(int error) {
            if (error < 0) throw new IOException($"COM {error:x8}");
        }

        public uint Number(int n) {
            uint got = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Method(n))(at, &got));
            return got;
        }

        public Com Get(int n) {
            nint got = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Method(n))(at, &got));
            return new(got);
        }

        public Com Get(int n, uint which) {
            nint got = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Method(n))(at, which, &got));
            return new(got);
        }

        public Com Get(int n, uint a, uint b) {
            nint got = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, nint*, int>)Method(n))(at, a, b, &got));
            return new(got);
        }

        public Com Query(Guid id) {
            nint got = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Method(0))(at, &id, &got));
            return new(got);
        }

        /// <summary>IMMDevice::Activate</summary>
        public Com Activate(Guid id) {
            nint got = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Method(3))(at, &id, All, 0, &got));
            return new(got);
        }

        void Release() {
            nint was = Interlocked.Exchange(ref at, 0);
            if (was != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)(*(void***)was)[2])(was);
        }

        public void Dispose() {
            Release();
            GC.SuppressFinalize(this);
        }

        ~Com() => Release();
    }

    /// <summary>name() of others.py, what the program calls itself: 微信输入法, not wetype_update.</summary>
    public static string Name(uint process) {
        const int room = 1024;
        char* path = stackalloc char[room];
        uint size = room;
        nint h = OpenProcess(0x1000, false, process);   // PROCESS_QUERY_LIMITED_INFORMATION
        bool known = h != 0 && QueryFullProcessImageName(h, 0, path, &size);
        if (h != 0) CloseHandle(h);
        return known ? Name(new string(path)) : Lang.Of("别的软件", "another app");
    }

    internal static string Name(string path) {
        int n = GetFileVersionInfoSize(path, 0);
        var data = new byte[Math.Max(n, 1)];
        fixed (byte* p = data) {
            byte* at;
            uint size;
            if (n > 0 && GetFileVersionInfo(path, 0, n, p) && VerQueryValue(p, @"\VarFileInfo\Translation", &at, &size) && size >= 4) {
                int language = BinaryPrimitives.ReadUInt16LittleEndian(new(at, 2)), page = BinaryPrimitives.ReadUInt16LittleEndian(new(at + 2, 2));
                if (VerQueryValue(p, $@"\StringFileInfo\{language:x4}{page:x4}\FileDescription", &at, &size) && size > 1) {
                    string text = PyText.Strip(new string((char*)at, 0, (int)size).Split('\0')[0]);
                    if (text != "") return text;
                }
            }
        }
        string file = path[(path.LastIndexOf('\\') + 1)..];   // Path(path).stem
        int dot = file.LastIndexOf('.');
        return dot > 0 && dot < file.Length - 1 ? file[..dot] : file;
    }

    [LibraryImport("ole32")]
    private static partial int CoInitializeEx(nint reserved, uint how);
    [LibraryImport("ole32")]
    private static partial int CoCreateInstance(Guid* id, nint outer, uint context, Guid* wanted, nint* at);
    [LibraryImport("kernel32")]
    private static partial nint OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);
    [LibraryImport("kernel32", EntryPoint = "QueryFullProcessImageNameW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryFullProcessImageName(nint h, uint flags, char* path, uint* size);
    [LibraryImport("kernel32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint h);
    [LibraryImport("version", EntryPoint = "GetFileVersionInfoSizeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetFileVersionInfoSize(string path, nint none);
    [LibraryImport("version", EntryPoint = "GetFileVersionInfoW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileVersionInfo(string path, uint none, int size, byte* data);
    [LibraryImport("version", EntryPoint = "VerQueryValueW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VerQueryValue(byte* data, string what, byte** at, uint* size);
}
