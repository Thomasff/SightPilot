using System.Runtime.InteropServices;

namespace SightPilot.Shell;

/// <summary>
/// When the user last touched the mouse or keyboard. Windows keeps such a time, but input the assistant sends counts
/// there as well. So during a task the hooks tell which input was the user's, and Windows is asked the rest of the time.
/// Times are milliseconds since Windows started, and may wrap around.
/// </summary>
public class Presence {
    readonly object gate = new();   // the hook thread writes, the window thread asks
    bool watching;
    uint last;                      // the user's last input, as far as the watching went
    uint? until;                    // when the watching ended

    /// <param name="system">The last input Windows knows of. Before the task it can only be the user's.</param>
    public void Begin(uint system) {
        lock (gate) {
            if (!watching) last = Last(system);
            watching = true;
        }
    }

    public void Input(uint time) {
        lock (gate) last = time;
    }

    public void End(uint now) {
        lock (gate) {
            if (watching) until = now;
            watching = false;
        }
    }

    public uint Last(uint system) {
        lock (gate) return watching || until is { } u && (int)(system - u) <= 0 ? last : system;
    }

    // ---------- as it is now ----------

    struct Info { public uint Size, Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref Info info);

    public static uint System {
        get {
            var i = new Info { Size = 8 };
            GetLastInputInfo(ref i);
            return i.Time;
        }
    }

    public uint IdleMs => (uint)Environment.TickCount - Last(System);
}
