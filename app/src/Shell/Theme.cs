using Microsoft.Win32;

namespace SightPilot.Shell;

/// <summary>Which side of the system's light and dark setting is on.</summary>
public static class Theme {
    public static bool AppsDark => IsDark("AppsUseLightTheme");
    public static bool TaskbarDark => IsDark("SystemUsesLightTheme");

    static bool IsDark(string name) =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", name, 1) is 0;
}
