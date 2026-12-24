using System.Text.Json.Nodes;

namespace SightPilot.Shell;

/// <summary>Where the bar's window goes. It has room for all the bar may take, `Down` telling which edge the bar is at, and may
/// stick out of the screen at its sides: only from `From` to `To` is it on it.</summary>
public readonly record struct Placement(Rectangle Bounds, bool Down, int From, int To) {
    /// <summary>Works out the window's place from the setting (BarPosition in web/src/protocol.ts), in pixels. The setting is
    /// where the middle of it belongs.</summary>
    public static Placement Of(JsonObject position, int width, Rectangle work) {
        string at = (string?)position["at"] ?? "top";
        double x = at.EndsWith("left") ? 0 : at.EndsWith("right") ? 1 : 0.5, y = at.StartsWith("bottom") ? 1 : 0;
        if (at == "custom") {
            x = Math.Clamp((double?)position["x"] ?? 0.5, 0, 1);
            y = Math.Clamp((double?)position["y"] ?? 0, 0, 1);
        }
        bool down = y < 0.5;
        int edge = work.Top + (int)Math.Round(y * work.Height);
        int room = down ? work.Bottom - edge : edge - work.Top;
        int left = work.Left + (int)Math.Round(x * work.Width - width / 2.0);
        return new(new(left, down ? edge : edge - room, width, room), down, Math.Max(0, work.Left - left), Math.Min(width, work.Right - left));
    }

    /// <summary>The setting for a bar dropped at <paramref name="bounds"/>.</summary>
    /// <param name="down">Which way it was open, so which end of the window the bar itself is at.</param>
    /// <param name="bar">The height of the bar without its panel.</param>
    /// <param name="middle">What the setting is about, from the left of <paramref name="bounds"/>.</param>
    public static JsonObject Dropped(Rectangle bounds, bool down, int bar, int middle, Rectangle work) {
        int top = down ? bounds.Top : bounds.Bottom - bar;
        bool upper = top + bar / 2.0 < work.Top + work.Height / 2.0;
        double y = (upper ? top : top + bar) - work.Top;
        // Just around the middle the edge can be on the other side of 0.5 than the centre, which is what tells the two apart.
        y = upper ? Math.Clamp(y / work.Height, 0, 0.4999) : Math.Clamp(y / work.Height, 0.5, 1);
        double x = Math.Clamp(((double)bounds.Left + middle - work.Left) / work.Width, 0, 1);
        return new() { ["at"] = "custom", ["x"] = Math.Round(x, 4), ["y"] = Math.Round(y, 4) };
    }

    /// <summary>Where a window goes to leave another one free: no larger than it is, and no farther from where it is than
    /// needed.</summary>
    /// <returns>Null when no side of the other one has room for the least size.</returns>
    public static Rectangle? Beside(Rectangle r, Rectangle other, Size least, Rectangle work, int gap) {
        if (!r.IntersectsWith(other)) return r;
        Rectangle[] sides = [
            Rectangle.FromLTRB(work.Left, work.Top, other.Left - gap, work.Bottom), Rectangle.FromLTRB(other.Right + gap, work.Top, work.Right, work.Bottom),
            Rectangle.FromLTRB(work.Left, work.Top, work.Right, other.Top - gap), Rectangle.FromLTRB(work.Left, other.Bottom + gap, work.Right, work.Bottom),
        ];
        return sides.Where(s => s.Width >= least.Width && s.Height >= least.Height)
            .Select(s => Inside(new(r.X, r.Y, Math.Min(r.Width, s.Width), Math.Min(r.Height, s.Height)), s))
            .OrderByDescending(s => (long)s.Width * s.Height).ThenBy(s => Math.Abs(s.X - r.X) + Math.Abs(s.Y - r.Y))
            .Cast<Rectangle?>().FirstOrDefault();
    }

    public static Rectangle Inside(Rectangle r, Rectangle work) => new(
        Math.Clamp(r.X, work.Left, Math.Max(work.Left, work.Right - r.Width)),
        Math.Clamp(r.Y, work.Top, Math.Max(work.Top, work.Bottom - r.Height)), r.Width, r.Height);
}
