using System.Text.RegularExpressions;

namespace SightPilot.Shell;

/// <summary>
/// How long a mark stays: the time it takes to read, from when it is whole. When the user touched nothing since then,
/// they may not have been there, so it waits for them. It fades at the end, and comes back when the mouse is moved to it.
/// </summary>
/// <param name="since">When it was whole, in milliseconds since Windows started, which may wrap around.</param>
public partial class Reading(string text, uint since) {
    const int Notice = 5000, Least = 8000, Most = 60000;   // ms; the first is to notice it and to look at what it points at
    const int PerCharacter = 250, PerWord = 400;           // ms; slower than people read, for they are in the middle of something
    public const int Linger = 3000, Fade = 1000;           // ms; after the mouse left it, or the user came back

    [GeneratedRegex(@"[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af]")] private static partial Regex Character();
    [GeneratedRegex(@"[\w-[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af]]+")] private static partial Regex Word();

    int left = Time(text), faded;
    bool present;

    public static int Time(string text) =>
        (int)Math.Clamp(Notice + (long)Character().Count(text) * PerCharacter + (long)Word().Count(text) * PerWord, Least, Most);

    public byte Alpha => (byte)(255 * Math.Max(0, Fade - faded) / Fade);

    /// <summary>Time went by. True once it is to go.</summary>
    /// <param name="stay">It is being read, or is still needed.</param>
    /// <param name="input">When the user last touched the mouse or keyboard, counted like <paramref name="since"/>.</param>
    public bool Over(int ms, bool stay, uint input) {
        bool came = !present && (int)(input - since) > 0;
        present |= came;
        if (stay) {
            (left, faded) = (Math.Max(left, Linger), 0);
        } else if (left > 0) {
            left -= ms;
        } else if (came) {
            left = Linger;
        } else if (present) {
            faded += ms;
        }
        return faded >= Fade;
    }
}
