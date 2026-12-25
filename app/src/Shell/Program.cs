using System.Security.Cryptography;
using System.Text;
using SightPilot.Core;

namespace SightPilot.Shell;

// Usage: SightPilot.exe [--home <folder>] [--web <folder>] [--demo] [--play <scenario>] [--csharp] [--guard] [--capturable] [--selftest]
//   --demo        the stand-in core, which plays scripts and touches nothing, with sample conversations and memories
//   --play        plays a scenario of the stand-in core right away
//   --csharp      the real core in C# instead of the one in Python; "core": "csharp" in settings.json does the same
//   --guard       trying things out: keeps text with the name of the Windows account from the model
//   --capturable  debugging: the windows show up in screenshots, and the pages have developer tools
//   --selftest    checks the parts that need no desktop; prints what failed, exit code 1 if anything did
static class Program {
    [STAThread]
    static int Main(string[] args) {
        string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        if (args.Contains("--selftest")) return SelfTest.Run();

        ApplicationConfiguration.Initialize();
        Language.Use("system");   // until the settings are read
        string home = "";
        try {
            string root = Files.FindAbove(AppContext.BaseDirectory, Path.Combine("app", "Directory.Build.props")) ?? AppContext.BaseDirectory;
            string lab = Path.Combine(root, ".lab", "frontend");
            bool demo = args.Contains("--demo") || Option("--play") is not null;
            home = Path.GetFullPath(Option("--home") ?? (demo ? Path.Combine(lab, "home") : Path.Combine(root, ".lab", "home")));
            string web = Path.GetFullPath(Option("--web") ?? Path.Combine(lab, "web"));

            using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, NameFor(home), out bool first);
            if (!first) {
                wake.Set();
                return 0;
            }
            Log.Open(home);
            Log.WatchThread();
            AppDomain.CurrentDomain.UnhandledException += (_, e) => {
                Log.Write(e.ExceptionObject);
                MessageBox.Show(string.Format(Texts.Report, Texts.Crashed, Log.File), "SightPilot", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.Exit(1);   // before Windows adds a message of its own
            };
            TaskScheduler.UnobservedTaskException += (_, e) => Log.Write(e.Exception);
            Native.Capturable = args.Contains("--capturable");

            string[] csharp = App.CoreIn(root, csharp: true);
            using var app = new App(home, Path.Combine(root, "app"), demo ? null : args.Contains("--csharp") ? csharp : App.CoreIn(root), guard: args.Contains("--guard"), csharp: demo ? null : csharp);
            using var desk = new Desk(app, home, web, Option("--play"));
            var waiting = ThreadPool.RegisterWaitForSingleObject(wake, (_, _) => desk.Wake(), null, -1, false);
            Application.Run(desk);
            waiting.Unregister(null);
            return 0;
        } catch (Exception e) {
            Log.Write(e);
            MessageBox.Show(string.Format(Texts.NotStarted, e.Message, home), "SightPilot", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    /// <summary>One instance for each home folder, however its path is written.</summary>
    static string NameFor(string home) =>
        "SightPilot-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(home).ToLowerInvariant())))[..16];
}
