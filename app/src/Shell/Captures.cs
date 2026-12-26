namespace SightPilot.Shell;

/// <summary>Whether our windows are in screenshots, recordings and shared screens: they are unless the user wants them hidden, but
/// never in what the assistant takes of the whole screen. On the window thread.</summary>
public static class Captures {
    static readonly HashSet<IntPtr> windows = [];
    static bool wanted;   // hidden by the user
    static int shots;     // being taken by the assistant

    /// <summary>Whether they are left out of pictures now.</summary>
    public static bool Hidden => wanted && !Native.Capturable || shots > 0;

    /// <summary>For each window of ours, as soon as it is made.</summary>
    public static void Add(IntPtr h) {
        windows.RemoveWhere(w => !Native.IsOurs(w));   // gone since
        windows.Add(h);
        if (Hidden) Native.KeepOutOfCapture(h, true);
    }

    /// <summary>What the user set.</summary>
    public static void Hide(bool on) => Change(() => wanted = on);

    /// <summary>Until this is disposed the windows are in no picture; they stay on the screen as they are. They are out of it once
    /// this returns.</summary>
    public static IDisposable Shot() {
        if (Change(() => shots++)) Native.DwmFlush();
        return new Way(() => Change(() => shots--));
    }

    /// <summary>Where they are in a picture of the screen.</summary>
    /// <param name="but">Not these.</param>
    public static List<Rectangle> Covered(IReadOnlyCollection<IntPtr> but) => Hidden ? []
        : [.. windows.Where(w => !but.Contains(w) && Native.IsOurs(w) && !Native.Cloaked(w)).Select(Native.SeenPart).Where(r => !r.IsEmpty)];

    static bool Change(Action how) {
        bool before = Hidden;
        how();
        if (Hidden == before) return false;
        foreach (nint w in windows.Where(Native.IsOurs)) Native.KeepOutOfCapture(w, Hidden);
        return true;
    }
}
