using System.Globalization;

namespace SightPilot.Shell;

/// <summary>What went wrong, in home\shell.log. Never what the user typed or what is on screen.</summary>
public static class Log {
    const long Largest = 1 << 20;

    static readonly object gate = new();
    static string? path;

    public static string? File => path;

    public static void Open(string home) {
        path = Path.Combine(home, "shell.log");
        try {
            Directory.CreateDirectory(home);
            if (System.IO.File.Exists(path) && new FileInfo(path).Length > Largest) System.IO.File.Move(path, path + ".old", true);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            // A log that cannot be kept is no reason not to start.
        }
    }

    /// <summary>Writes down what goes wrong in this thread's window messages, instead of a dialog, and goes on. Every
    /// thread with windows or timers has to call it, before it makes any.</summary>
    public static void WatchThread() {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Write(e.Exception);
    }

    public static void Write(object what) {
        lock (gate) {
            try {
                if (path is not null) System.IO.File.AppendAllText(path, string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {what}\r\n"));
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // Nowhere left to say it.
            }
        }
    }
}
