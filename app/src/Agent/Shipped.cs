namespace SightPilot.Agent;

/// <summary>What the program needs and is not built here: models\ to read text and notice speech, and llama\ to run the model that
/// understands speech. Installed they lie beside the program; in the repository app\parts.ps1 puts them in .lab\parts.</summary>
static class Shipped {
    static readonly string folder = Find(AppContext.BaseDirectory);

    /// <summary>This program, also when a test runs in another one.</summary>
    public static string Self => Path.Combine(AppContext.BaseDirectory, "SightPilot.Agent.exe");
    public static string Models => Path.Combine(folder, "models");
    public static string Llama => Path.Combine(folder, "llama");
    /// <summary>The model that understands speech, which does not come with the program, unless the shell tells where it is.</summary>
    public static string Voice => Path.Combine(folder, "voice");

    internal static string Find(string beside) {
        if (Directory.Exists(Path.Combine(beside, "models"))) return beside;
        for (var d = new DirectoryInfo(beside); d is not null; d = d.Parent)
            if (Path.Combine(d.FullName, ".lab", "parts") is var parts && Directory.Exists(parts)) return parts;
        return beside;
    }
}
