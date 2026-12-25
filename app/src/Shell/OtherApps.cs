using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Reflection;
using Microsoft.Win32;
using SightPilot.Core;

namespace SightPilot.Shell;

/// <summary>Finds the icons of the user's other apps. Memories know an app only by its process name.</summary>
public static class OtherApps {
    const int Size = 48;   // pixels, enough for a small icon at any scaling

    /// <summary>The app's icon as a data: URL, or null if there is none to be found, as for an app not installed.</summary>
    public static Task<string?> Icon(string name) {
        var done = new TaskCompletionSource<string?>();
        // The shortcuts are read through the shell's COM objects, which want such a thread.
        var thread = new Thread(() => {
            try {
                done.SetResult(Files(name).Select(Picture).FirstOrDefault(p => p is not null));
            } catch (Exception e) {
                Log.Write(e);
                done.SetResult(null);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Program files that may be the app, the likeliest and quickest to find first.</summary>
    static IEnumerable<string> Files(string name) {
        if (!MemoryFiles.IsName(name)) yield break;
        if (Running(name) is { } running) yield return running;
        foreach (var root in (RegistryKey[])[Registry.CurrentUser, Registry.LocalMachine]) {
            using var key = root.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{name}.exe");
            if (key?.GetValue(null) is string path) yield return path.Trim('"');
        }
        foreach (string path in Shortcuts(name)) yield return path;
    }

    static string? Running(string name) {
        string? found = null;
        foreach (var p in Process.GetProcessesByName(name)) {
            using (p) {
                try {
                    found ??= p.MainModule?.FileName;
                } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }   // runs as administrator, or just ended
            }
        }
        return found;
    }

    /// <summary>What the start menu's shortcuts to the app lead to.</summary>
    static IEnumerable<string> Shortcuts(string name) {
        // Not as `dynamic`: that keeps what it learns of an object for every thread, and it is dead once this one ends.
        static object? Of(object it, string member, BindingFlags how, params object[] args) => it.GetType().InvokeMember(member, how, null, it, args);
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var all = new EnumerationOptions { RecurseSubdirectories = true };   // which skips what cannot be read
        foreach (var menu in (Environment.SpecialFolder[])[Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu]) {
            foreach (string file in Directory.EnumerateFiles(Environment.GetFolderPath(menu), "*.lnk", all)) {
                string? target;
                try {
                    target = (string?)Of(Of(shell, "CreateShortcut", BindingFlags.InvokeMethod, file)!, "TargetPath", BindingFlags.GetProperty);
                } catch (TargetInvocationException) {   // the shortcut cannot be read
                    continue;
                }
                if (Path.GetFileNameWithoutExtension(target)?.Equals(name, StringComparison.OrdinalIgnoreCase) is true) yield return target!;
            }
        }
    }

    static string? Picture(string path) {
        try {
            using var icon = System.Drawing.Icon.ExtractIcon(path, 0, Size);
            if (icon is null) return null;
            using var picture = icon.ToBitmap();
            using var png = new MemoryStream();
            picture.Save(png, ImageFormat.Png);
            return "data:image/png;base64," + Convert.ToBase64String(png.ToArray());
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) {
            return null;   // the file is gone or closed to us
        }
    }
}
