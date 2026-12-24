using System.Runtime.InteropServices;

namespace SightPilot.Agent;

/// <summary>The core as a program of its own. So far it only has the errand below; the rest is still in Python.</summary>
static partial class Program {
    /// <summary>--press [pid]: Ctrl+C for all on the console of that process. It reaches every program on a console, so one
    /// of its own has to go there. Not Ctrl+Break: PowerShell takes that for a wish to debug and goes on with the next command.</summary>
    static int Main(string[] args) {
        if (args is ["--ears", .. var rest]) return Voice.Listen.Main(rest);
        if (args is not ["--press", var pid]) return 2;
        FreeConsole();
        bool there = AttachConsole(uint.Parse(pid));
        SetConsoleCtrlHandler(0, true);
        return there && GenerateConsoleCtrlEvent(0, 0) ? 0 : 1;
    }

    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FreeConsole();
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool AttachConsole(uint pid);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetConsoleCtrlHandler(nint handler, [MarshalAs(UnmanagedType.Bool)] bool add);
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GenerateConsoleCtrlEvent(uint what, uint group);
}
