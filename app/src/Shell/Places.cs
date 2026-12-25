using SightPilot.Core;

namespace SightPilot.Shell;

/// <summary>Where things are. Installed, what comes with the program lies beside it and is replaced by the next version, so what
/// belongs to the user lies elsewhere. In the repository all of it is in .lab.</summary>
/// <param name="Root">The repository; null if this is installed.</param>
/// <param name="Home">Settings, keys, memories and conversations.</param>
/// <param name="Source">The folder with fixtures\ and scenarios\.</param>
/// <param name="Voice">The model that understands speech, which is downloaded only if the user wants it.</param>
record Places(string? Root, string Home, string Web, string Source, string Voice) {
    /// <param name="beside">The folder of the program.</param>
    /// <param name="demo">For the stand-in core, whose samples are kept apart.</param>
    public static Places Find(string beside, bool demo) {
        static string User(Environment.SpecialFolder f) => Environment.GetFolderPath(f, Environment.SpecialFolderOption.DoNotVerify);
        if (Files.FindAbove(beside, Path.Combine("app", "Directory.Build.props")) is not { } root)
            return new(null, Path.Combine(User(Environment.SpecialFolder.UserProfile), demo ? ".SightPilot-demo" : ".SightPilot"), Path.Combine(beside, "web"), beside,
                Path.Combine(User(Environment.SpecialFolder.LocalApplicationData), "SightPilot", "models"));
        string lab = Path.Combine(root, ".lab");
        return new(root, demo ? Path.Combine(lab, "frontend", "home") : Path.Combine(lab, "home"), Path.Combine(lab, "frontend", "web"), Path.Combine(root, "app"),
            Path.Combine(lab, "parts", "voice"));
    }
}
