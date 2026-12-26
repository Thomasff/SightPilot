using System.Security.Cryptography;
using System.Text;
using SightPilot.Core;

namespace SightPilot.Shell;

// Usage: SightPilot.exe [--home <folder>] [--web <folder>] [--demo] [--play <scenario>] [--python] [--guard] [--capturable] [--startup] [--selftest]
//   --demo        the stand-in core, which plays scripts and touches nothing, with sample conversations and memories
//   --play        plays a scenario of the stand-in core right away
//   --python      the core before this one, in Python, on the developer's computer only; "core": "python" in settings.json does the same
//   --guard       trying things out: keeps text with the name of the Windows account from the model
//   --capturable  debugging: the windows show up in screenshots, and the pages have developer tools
//   --startup     Windows opens it as the user signs in: only the bar is shown, and nothing is listened to yet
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
            bool startup = args.Contains("--startup");
            bool demo = args.Contains("--demo") || Option("--play") is not null;
            var at = Places.Find(AppContext.BaseDirectory, demo);
            home = Path.GetFullPath(Option("--home") ?? at.Home);
            string web = Path.GetFullPath(Option("--web") ?? at.Web);

            // The installer looks for this one, for it cannot replace a program that runs.
            using var installed = at.Root is null ? new Mutex(false, "SightPilot-installed") : null;
            using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, NameFor(home), out bool first);
            if (!first) {
                if (!startup) wake.Set();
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

            string[]? python = demo || at.Root is null ? null : App.PythonCore(at.Root);
            Desk? open = null;
            using var app = new App(home, at.Source, demo ? null : args.Contains("--python") && python is not null ? python : App.Core, guard: args.Contains("--guard"), python: python, voice: at.Voice, install: at.Root is null ? setup => open!.Install(setup) : null, deaf: startup);
            using var desk = open = new Desk(app, home, web, Option("--play"), startup, installed: at.Root is null && !demo);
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
