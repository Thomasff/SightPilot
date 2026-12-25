namespace SightPilot.Agent;

/// <summary>Which language the core speaks, to the user and to the model: that of the interface. What it understands does not
/// depend on it: buttons, spoken commands and what is read back are taken in both.</summary>
public static class Lang {
    /// <summary>English instead of Chinese. Changed between tasks only (see Host.Speak), so that no prompt mixes the two.
    /// Texts are chosen when they are used: nothing may keep one in a static field.</summary>
    public static bool En { get; set; }

    public static string Of(string chinese, string english) => En ? english : chinese;

    /// <summary>"1 step", "2 steps"; for other plurals the whole word is given.</summary>
    public static string Count(long n, string one, string? many = null) => $"{n} {(n == 1 ? one : many ?? one + "s")}";
}
