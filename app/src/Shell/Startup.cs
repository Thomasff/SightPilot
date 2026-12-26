using System.Diagnostics;
using Microsoft.Win32;

namespace SightPilot.Shell;

/// <summary>Opening as the user signs in to Windows. Kept nowhere but in the registry, where the user can also turn it off with
/// Task Manager and the uninstaller removes it.</summary>
static class Startup {
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "SightPilot";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";   // what Task Manager writes

    /// <summary>What Windows starts then.</summary>
    static string Command => $"\"{Environment.ProcessPath}\" --startup";

    /// <summary>"on", "off", or "blocked": turned off in Windows, which we do not go against.</summary>
    public static string State {
        get {
            using var run = Registry.CurrentUser.OpenSubKey(Key);
            using var approved = Registry.CurrentUser.OpenSubKey(Approved);
            return Judge(run?.GetValue(Name) as string, approved?.GetValue(Name) as byte[], Command);
        }
    }

    /// <param name="run">What is to be started now; it may be a copy of the program elsewhere.</param>
    /// <param name="approved">Its first byte is odd if the user turned it off.</param>
    internal static string Judge(string? run, byte[]? approved, string command) =>
        !string.Equals(run, command, StringComparison.OrdinalIgnoreCase) ? "off" : approved is [var first, ..] && (first & 1) == 1 ? "blocked" : "on";

    public static void Set(bool on) {
        using var run = Registry.CurrentUser.CreateSubKey(Key);
        if (on) run.SetValue(Name, Command);
        else run.DeleteValue(Name, throwOnMissingValue: false);
    }

    /// <summary>The page of Windows where it can be turned on again.</summary>
    public static void OpenWindowsSettings() {
        using var _ = Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true });
    }
}
