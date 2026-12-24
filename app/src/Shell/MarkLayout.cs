namespace SightPilot.Shell;

/// <summary>Finds a place for the words of a mark.</summary>
public static class MarkLayout {
    /// <summary>Beside the targets, on the screen, covering neither them nor what is already there. When there is no
    /// such place it covers as little as it can, the targets least of all.</summary>
    /// <param name="taken">Other marks, and the bar.</param>
    /// <param name="gap">The distance to the target.</param>
    public static Rectangle Bubble(Size size, IReadOnlyList<Rectangle> targets, Rectangle work, IEnumerable<Rectangle> taken, int gap) {
        var all = targets.Aggregate(Rectangle.Union);
        var others = taken.ToList();
        double area = Math.Max(1, size.Width * size.Height);
        double Covered(Rectangle r, IEnumerable<Rectangle> by) => by.Sum(o => {
            var x = Rectangle.Intersect(r, o);
            return x.Width * (double)x.Height / area;
        });

        Rectangle best = default;
        double least = double.MaxValue;
        for (int far = 0; far < 3; far++) {
            int dx = gap + far * (size.Width + gap), dy = gap + far * (size.Height + gap);
            int middle = all.X + (all.Width - size.Width) / 2, centre = all.Y + (all.Height - size.Height) / 2;
            Point[] places = [
                new(middle, all.Bottom + dy), new(middle, all.Top - dy - size.Height),
                new(all.Right + dx, centre), new(all.Left - dx - size.Width, centre),
                new(all.Left, all.Bottom + dy), new(all.Right - size.Width, all.Bottom + dy),
                new(all.Left, all.Top - dy - size.Height), new(all.Right - size.Width, all.Top - dy - size.Height),
            ];
            for (int i = 0; i < places.Length; i++) {
                var r = Placement.Inside(new(places[i], size), work);
                double cost = 8 * Covered(r, targets) + 3 * Covered(r, others) + 0.4 * far + 0.02 * i;
                if (cost < least) (least, best) = (cost, r);
            }
        }
        return best;
    }

    /// <summary>Where words that are still being written grow: below, above, or to the right of the targets.</summary>
    public enum Side { Below, Above, Right }

    /// <summary>The side with the most room for what may come.</summary>
    /// <param name="most">As large as the bubble is expected to get.</param>
    public static Side SideFor(Size most, IReadOnlyList<Rectangle> targets, Rectangle work, IEnumerable<Rectangle> taken, int gap) {
        var others = taken.ToList();
        double Cost(Side side) {
            var r = Growing(most, side, targets, work, gap);
            double Covered(IEnumerable<Rectangle> by) => by.Sum(o => {
                var x = Rectangle.Intersect(r, o);
                return x.Width * (double)x.Height;
            });
            return 8 * Covered(targets) + 3 * Covered(others);
        }
        return Enum.GetValues<Side>().MinBy(Cost);
    }

    /// <summary>The corner next to the target stays while the size grows, so the words do not move under the reader.</summary>
    public static Rectangle Growing(Size size, Side side, IReadOnlyList<Rectangle> targets, Rectangle work, int gap) {
        var all = targets.Aggregate(Rectangle.Union);
        Point at = side switch {
            Side.Below => new(all.Left, all.Bottom + gap),
            Side.Above => new(all.Left, all.Top - gap - size.Height),
            _ => new(all.Right + gap, all.Top),
        };
        return Placement.Inside(new(at, size), work);
    }
}
