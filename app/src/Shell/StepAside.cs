namespace SightPilot.Shell;

/// <summary>
/// Lets the executor click through where our windows are. Marks need nothing: the mouse goes through them anyway.
/// <code>
/// using var way = await aside.Clear(point);
/// if (way is null) return "现在不行";
/// // click, or drag along the points
/// </code>
/// </summary>
public class StepAside {
    const int Soon = 250, Later = 1500;   // ms until the windows come back: usually, and in a run of clicks
    const int Run = 3000;                 // ms between clicks that still make a run
    const int Margin = 4;                 // pixels around a window

    readonly BarWindow bar;
    readonly ManagerWindow manager;
    readonly Marks marks;
    readonly SynchronizationContext ui;
    readonly System.Windows.Forms.Timer back = new();
    int using_;
    long lastHit = -Run;
    bool inRun, confirming;

    /// <summary>A confirmation is open in the bar. It has to stay where the user can answer it.</summary>
    public bool Confirming {
        get => confirming;
        set {
            confirming = value;
            if (value && back.Enabled) Return();   // the user is waited for
        }
    }

    /// <summary>Make it on the window thread.</summary>
    public StepAside(BarWindow bar, ManagerWindow manager, Marks marks) {
        (this.bar, this.manager, this.marks) = (bar, manager, marks);
        ui = SynchronizationContext.Current!;
        back.Tick += (_, _) => Return();
    }

    /// <summary>Takes our windows off a point, or off a path the mouse is dragged along. They come back some time after
    /// the result is disposed. May be called from any thread.</summary>
    /// <param name="path">Screen pixels.</param>
    /// <returns>Null when it cannot be done now: a confirmation or a dialog is open there, or the user is typing there. Otherwise
    /// the windows are already gone, for the eye and for the mouse.</returns>
    public Task<IDisposable?> Clear(params Point[] path) {
        var done = new TaskCompletionSource<IDisposable?>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Post(_ => {
            try {
                done.SetResult(Go(path));
            } catch (Exception e) {
                done.SetException(e);
            }
        }, null);
        return done.Task;
    }

    IDisposable? Go(Point[] path) {
        bool onBar = bar.OnScreen && Crosses(bar.Area, path), onManager = manager.Covers && Crosses(manager.Bounds, path)
            // Behind another window it is in nobody's way, and what shows of it beside that one would flash with every click.
            && (manager.IsAside || Along(path).Any(p => Native.IsAt(manager.Handle, p)));
        if (onBar && (Confirming || bar.Typing)) return null;
        marks.StepAside(path);
        if (!onBar && !onManager) return path.Any(Native.OursAt) ? null : new Way(() => { });   // a dialog, or the tray menu
        long now = Environment.TickCount64;
        inRun = now - lastHit < Run;
        lastHit = now;
        back.Stop();
        using_++;
        if (onBar) bar.StepAside(true);
        if (onManager) manager.StepAside(true);
        Native.DwmFlush();   // until the screen was drawn without them
        var way = new Way(() => ui.Post(_ => {
            if (--using_ > 0) return;
            if (confirming) {
                Return();
                return;
            }
            back.Interval = inRun ? Later : Soon;
            back.Start();
        }, null));
        if (!path.Any(Native.OursAt)) return way;
        way.Dispose();
        return null;
    }

    void Return() {
        back.Stop();
        if (bar.OnScreen) bar.StepAside(false);
        if (manager.Covers) manager.StepAside(false);
    }

    /// <summary>The points of a path and those between them, close enough together to meet any window on the way, each with the
    /// margin around it.</summary>
    public static IEnumerable<Point> Along(IReadOnlyList<Point> path) {
        for (int i = 0; i < path.Count; i++) {
            var (a, b) = (path[Math.Max(i - 1, 0)], path[i]);
            int steps = Math.Max(1, Math.Max(Math.Abs(b.X - a.X), Math.Abs(b.Y - a.Y)) / Margin);
            for (int s = 1; s <= steps; s++) {
                Point p = new(a.X + (int)((long)(b.X - a.X) * s / steps), a.Y + (int)((long)(b.Y - a.Y) * s / steps));
                yield return p;
                foreach (int x in (int[])[-Margin, Margin])
                    foreach (int y in (int[])[-Margin, Margin]) yield return new(p.X + x, p.Y + y);
            }
        }
    }

    /// <summary>Whether a point, or the line through several, touches a rectangle.</summary>
    public static bool Crosses(Rectangle r, IReadOnlyList<Point> path) {
        r.Inflate(Margin, Margin);
        if (path.Any(r.Contains)) return true;
        Point[] c = [new(r.Left, r.Top), new(r.Right, r.Top), new(r.Right, r.Bottom), new(r.Left, r.Bottom)];
        static long Side(Point a, Point b, Point p) => (long)(b.X - a.X) * (p.Y - a.Y) - (long)(b.Y - a.Y) * (p.X - a.X);
        for (int i = 1; i < path.Count; i++) {
            var (a, b) = (path[i - 1], path[i]);
            // The segment's box meets the rectangle, and the corners are not all on one side of its line.
            if (Math.Max(a.X, b.X) < r.Left || Math.Min(a.X, b.X) > r.Right || Math.Max(a.Y, b.Y) < r.Top || Math.Min(a.Y, b.Y) > r.Bottom) continue;
            var sides = c.Select(p => Math.Sign(Side(a, b, p))).ToList();
            if (sides.Min() < 1 && sides.Max() > -1) return true;
        }
        return false;
    }
}

/// <summary>Does something once when it is over.</summary>
class Way(Action done) : IDisposable {
    Action? done = done;
    public void Dispose() => Interlocked.Exchange(ref done, null)?.Invoke();
}
