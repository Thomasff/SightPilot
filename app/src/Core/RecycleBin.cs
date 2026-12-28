using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SightPilot;

static class RecycleBin {
    /// <summary>Whether what is deleted there goes to the bin. Else Windows would delete it for good, and not say so.</summary>
    internal static bool Takes(string path) {
        string root = Path.GetPathRoot(path)!;
        var name = new StringBuilder(64);
        if (root.StartsWith(@"\\") || new DriveInfo(root).DriveType != DriveType.Fixed || !GetVolumeNameForVolumeMountPoint(root, name, name.Capacity)) return false;
        const string Settings = @"\Software\Microsoft\Windows\CurrentVersion\";
        string volume = Regex.Match(name.ToString(), @"\{.*\}").Value;
        return Registry.GetValue($@"HKEY_CURRENT_USER{Settings}Explorer\BitBucket\Volume\{volume}", "NukeOnDelete", 0) is not 1
            && Registry.GetValue($@"HKEY_CURRENT_USER{Settings}Policies\Explorer", "NoRecycleFiles", 0) is not 1
            && Registry.GetValue($@"HKEY_LOCAL_MACHINE{Settings}Policies\Explorer", "NoRecycleFiles", 0) is not 1;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetVolumeNameForVolumeMountPoint(string root, StringBuilder name, int length);
}
