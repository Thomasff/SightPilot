using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using SightPilot.Core;

namespace SightPilot.Shell;

/// <summary>Opens the files and folders a page names. The names may come from a model or from what it read, so a click
/// on one never starts a program.</summary>
static partial class LocalFiles {
    // What the system does not list as dangerous but runs, installs or mounts all the same, or leads somewhere else.
    static readonly HashSet<string> Running = new(StringComparer.OrdinalIgnoreCase) {
        ".ps1", ".psm1", ".psd1", ".ps1xml", ".psc1", ".py", ".pyw", ".pyc", ".pyz", ".pyzw", ".jar", ".jnlp", ".rb", ".pl", ".php", ".lua", ".tcl", ".sh", ".bash",
        ".ahk", ".au3", ".r", ".jl", ".appref-ms", ".application", ".msix", ".msixbundle", ".appx", ".appxbundle", ".appinstaller", ".msu", ".settingcontent-ms",
        ".library-ms", ".search-ms", ".searchconnector-ms", ".website", ".iso", ".img", ".vhd", ".vhdx", ".xll", ".wll", ".xlam", ".rdp", ".wsb", ".diagcab",
        ".theme", ".themepack", ".deskthemepack", ".gadget", ".iqy", ".slk", ".cpl", ".sys", ".dll", ".ocx",
    };

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern bool AssocIsDangerous(string extension);

    // On a drive, and neither a stream of a file nor a device.
    [GeneratedRegex(@"^[A-Za-z]:[\\/][^:<>""|?*\x00-\x1f]*$")]
    private static partial Regex OnDrive();

    /// <summary>The full path of something that is there. It may take a while on a drive that is not at hand.</summary>
    public static string Find(string path) {
        if (Existing(path) is { } found) return found;
        if (path.Contains('%') && Existing(Uri.UnescapeDataString(path)) is { } meant) return meant;
        throw new UserError(OnDrive().IsMatch(path) ? Texts.FileGone : Texts.FileNotHere);
    }

    static string? Existing(string path) {
        if (!OnDrive().IsMatch(path)) return null;
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Path.Exists(full) ? full : null;
    }

    /// <summary>Whether opening it with its usual program could run something.</summary>
    public static bool Runs(string path) {
        if (Directory.Exists(path)) return false;
        string kind = Path.GetExtension(path);
        return kind.Length > 0 && (AssocIsDangerous(kind) || Running.Contains(kind)
            || (Environment.GetEnvironmentVariable("PATHEXT") ?? "").Split(';').Contains(kind, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>With its usual program; what would run is only shown in its folder.</summary>
    public static void Open(string path) {
        if (Directory.Exists(path)) Start(new("explorer.exe") { ArgumentList = { path } });
        else if (Runs(path)) Reveal(path);
        else if (Path.GetExtension(path).Length == 0) Choose(path);
        else {
            try {
                Launch(new(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path) });
            } catch (Win32Exception e) when (e.NativeErrorCode == 1155) {   // nothing is set to open this kind
                Choose(path);
            } catch (Win32Exception e) {
                throw Failed(e);
            }
        }
    }

    /// <summary>The system asks which program to use.</summary>
    static void Choose(string path) => Start(new(path) { UseShellExecute = true, Verb = "openas" });

    public static void Reveal(string path) => Start(new("explorer.exe") { Arguments = $"/select,\"{path}\"" });

    public static void OpenIn(string program, string path) => Start(new(program) { ArgumentList = { path } });

    static void Start(ProcessStartInfo how) {
        try {
            Launch(how);
        } catch (Win32Exception e) {
            throw Failed(e);
        }
    }

    static void Launch(ProcessStartInfo how) {
        Native.LetOthersForward();
        try {
            using var _ = Process.Start(how);
        } catch (Win32Exception e) when (e.NativeErrorCode == 1223) { }   // the user thought better of it
    }

    static UserError Failed(Win32Exception e) {
        Log.Write(e);
        return new(string.Format(Texts.FileFailed, new Win32Exception(e.NativeErrorCode).Message));   // its own goes on in English
    }

    /// <summary>Where Visual Studio Code is, null if it is not installed.</summary>
    public static string? Code() =>
        Registry.GetValue(@"HKEY_CLASSES_ROOT\Applications\Code.exe\shell\open\command", null, null) is string command
            && command.Split('"') is ["", var program, ..] && File.Exists(program) ? program : null;

    /// <summary>The path as seen from the folder; null when it is not in there.</summary>
    public static string? Within(string folder, string path) {
        if (!OnDrive().IsMatch(folder)) return null;
        string way = Path.GetRelativePath(folder, path);
        return Path.IsPathRooted(way) || way == ".." || way.StartsWith(@"..\") ? null : way;
    }

    public static void Copy(string text) {
        try {
            Clipboard.SetText(text);
        } catch (ExternalException e) {
            Log.Write(e);
            throw new UserError(Texts.NotCopied);
        }
    }
}
