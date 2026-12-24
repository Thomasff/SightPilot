using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SightPilot.Agent.Voice;

/// <summary>Ties the programs we start to this process.</summary>
static unsafe partial class Job {
    static readonly object gate = new();
    static bool done;

    /// <summary>What this process starts from now on ends with it, however it ends.</summary>
    public static void EndTogether() {
        lock (gate) {
            if (done) return;
            nint job = CreateJobObject(0, null);
            var limits = new Limits { Flags = 0x2000 };   // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (job == 0 || !SetInformationJobObject(job, 9, &limits, sizeof(Limits)) || !AssignProcessToJobObject(job, -1)) {   // -1: this process
                var why = new Win32Exception(Marshal.GetLastPInvokeError());
                throw new IOException(why.Message, why);
            }
            done = true;   // the job is never closed: Windows does it when this process is gone
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Limits {   // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        public fixed long Times[2];
        public uint Flags;
        public fixed ulong Sizes[2];
        public uint Active;
        public nuint Affinity;
        public fixed uint Classes[2];
        public fixed ulong Io[6];
        public fixed ulong Memory[4];
    }

    [LibraryImport("kernel32", EntryPoint = "CreateJobObjectW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateJobObject(nint security, string? name);
    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(nint job, int what, Limits* limits, int size);
    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(nint job, nint process);
}
