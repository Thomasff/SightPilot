using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>The parts put together. The shell and the development server both start from here.</summary>
public sealed class App : IDisposable {
    readonly List<IDisposable> parts = [];

    public Hub Hub { get; } = new();
    public SettingsStore Settings { get; }

    /// <param name="home">Everything the app writes goes here.</param>
    /// <param name="source">The app folder, with scenarios\ and fixtures\.</param>
    /// <param name="core">The program of the real core and its arguments; null for the stand-in with its samples.</param>
    /// <param name="releases">Where to look for a newer version instead of GitHub, for tests.</param>
    /// <param name="guard">See <see cref="RealCore"/>.</param>
    /// <param name="python">Taken instead of core if the settings ask for the one in Python.</param>
    /// <param name="voice">The folder for the model that understands speech; null in tests that do without.</param>
    /// <param name="other">Another model than that one, for tests.</param>
    /// <param name="install">See <see cref="Update"/>; null if this is not installed.</param>
    /// <param name="deaf">Has the microphone not always on, whatever it was the last time.</param>
    public App(string home, string source, string[]? core, string? releases = null, bool guard = false, string[]? python = null, string? voice = null, VoiceModel.Model? other = null, Action<string>? install = null, bool deaf = false) {
        Settings = new(Hub, home);
        if (deaf && (bool)Settings.Current["mic"]!["enabled"]!) Settings.Change(new() { ["mic"] = new JsonObject { ["enabled"] = false } });   // before the core is told
        if (python is not null && (string?)Settings.Current["core"] == "python") core = python;
        var keys = new KeyStore(Settings, home);
        var models = new Models(Settings, keys);
        UsageLog? log = null;
        Hub.Add(keys);   // these two before Settings, which takes the rest of "settings."
        Hub.Add(new ModelTest(models, record => log?.Note(record)));
        Hub.Add(Settings);
        var updates = new Updates(Hub, Settings, home, releases, install is not null);
        Hub.Add(updates);
        string fixtures = Path.Combine(source, "fixtures");
        var skills = new Skills(Hub, home, fixtures);
        Hub.Add(skills);
        Settings.Reworded += skills.Reword;
        var history = new History(home, core is null ? Path.Combine(fixtures, "history") : null);
        history.Failed += Hub.Report;
        var talks = new Conversations(Hub, Settings, history);
        Hub.Add(talks);
        if (core is null) {
            Memory(Path.Combine(fixtures, "memory"), new FakeMemoryAi());
            var usage = new FakeUsage(history);
            Hub.Add(usage);
            Hub.Add(new FakeVoiceModel(Hub, Settings));   // these two before FakeCore, which takes the rest of "dev."
            Hub.Add(new FakeUpdate(Hub));
            Hub.Add(new FakeCore(Hub, Settings, talks, usage, Path.Combine(source, "scenarios")));
        } else {
            var usage = log = new UsageLog(Hub, history, home);
            Memory(null, new ModelMemoryAi(models.Main, usage.Note));
            Hub.Add(usage);
            var speech = voice is null ? null : new VoiceModel(Hub, Settings, home, voice, other);
            if (speech is not null) {
                Hub.Add(speech);
                parts.Add(speech);
            }
            var real = new RealCore(Hub, Settings, models, talks, usage, Path.Combine(home, "memory"), core, guard, speech);
            Hub.Add(real);
            parts.Add(real);
            var update = new Update(Hub, updates, home, () => real.Occupied, install);
            Hub.Add(update);
            parts.Add(update);
        }

        void Memory(string? sample, IMemoryAi ai) {
            var memory = new MemoryService(Hub, home, fixtures, sample, ai, history);
            Hub.Add(memory);
            Settings.Reworded += memory.Reword;
            parts.Add(memory);
        }
    }

    /// <summary>The real core, which lies next to this program.</summary>
    public static string[] Core => [Path.Combine(AppContext.BaseDirectory, "SightPilot.Agent.exe"), "--host"];

    /// <summary>The one before it, in Python, as it is started on the developer's computer. It is not in the repository.</summary>
    public static string[] PythonCore(string root) =>
        [Path.Combine(root, ".lab", "env", "office", "Scripts", "python.exe"), Path.Combine(root, "experiments", "host", "host.py")];

    public void Dispose() => parts.ForEach(p => p.Dispose());
}
