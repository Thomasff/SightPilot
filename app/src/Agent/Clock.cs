using System.Diagnostics;

namespace SightPilot.Agent;

/// <summary>The two clocks of the core.</summary>
public static class Clock {
    /// <summary>time.monotonic(), which is loop.time() too: seconds that never jump.</summary>
    public static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>round(1000*time.time())</summary>
    public static long Ms => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
