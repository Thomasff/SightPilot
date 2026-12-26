using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace SightPilot.Shell;

/// <summary>
/// The marks on the screen. The mouse goes through them; moving it over one brings up an X. One that points at
/// something goes away when that is no longer what the user is looking at. Each goes away once there was time to read it,
/// see <see cref="Reading"/>.
/// </summary>
public sealed class Marks : IDisposable {
    const int Tick = 80, Frame = 30;      // ms; the second while one is fading
    const int LookEvery = 320;            // ms between looks at the targets
    const int CloseLinger = 500;          // ms the X stays after the mouse left
    const int Rest = 700;                 // ms the screen gets after an action of ours, before the targets are looked at anew
    const double Noticeable = 0.06;       // share of a target that has to change; a caret or a spinner is less

    class Shown(MarkSpec spec) {
        public MarkSpec Spec = spec;
        public readonly Layer Layer = new(clicks: false);
        public Rectangle Bubble;
        public Rectangle[] Frames = [];
        public Native.Monitor Monitor;
        public IntPtr Window;             // whose content it points at
        public Glimpse[] Before = [];
        public Reading? Reading;          // null while it is being written
        public (Bitmap Picture, Point At)? Painted;
        public byte Alpha = 255;
        public MarkLayout.Side? Side;     // where it grows, for one that came while it was being written

        public bool Under(Point p) => Bubble.Contains(p) || Frames.Any(f => f.Contains(p));
        /// <summary>Everything between its parts too, so the way from a frame to the X does not count as leaving.</summary>
        public Rectangle Whole => Frames.Append(Bubble).Where(r => !r.IsEmpty).Aggregate(Rectangle.Union);
    }

    readonly ForegroundWatch foreground;
    readonly Func<IEnumerable<Rectangle>> ours;
    readonly Func<uint> lastInput;
    readonly List<Shown> shown = [];
    readonly CloseButton close = new();
    readonly System.Windows.Forms.Timer timer = new() { Interval = Tick };
    Shown? hovered;
    Rectangle closeAt;
    bool closeLit;
    long left;            // when the mouse was last over the hovered one
    long looked, aged;    // when that was last done
    bool held;            // an action of ours is under way or just over
    string? gone;         // left while it was still being written: more of it is not shown
    long? anew;           // when the targets are taken as they are then, and watched again

    /// <summary>A mark went away without the core asking for it.</summary>
    public event Action<string>? Closed;

    /// <summary>Whether they go away once there was time to read them.</summary>
    public bool Fades { get; set; } = true;

    /// <summary>The user is to answer or to do something, so what is said about it stays.</summary>
    public bool Needed { get; set; }

    /// <summary>The computer is locked, so nobody sees them.</summary>
    public bool Locked { get; set; }

    /// <param name="ours">Where windows of ours are, to keep clear of them; empty for one that is not shown.</param>
    /// <param name="lastInput">When the user last touched the mouse or keyboard, in milliseconds since Windows started.</param>
    public Marks(ForegroundWatch foreground, Func<IEnumerable<Rectangle>> ours, Func<uint> lastInput) {
        (this.foreground, this.ours, this.lastInput) = (foreground, ours, lastInput);
        foreground.Changed += OnForeground;
        close.Clicked += () => {
            if (hovered is { } s) Leave(s);
        };
        timer.Tick += (_, _) => {
            Hover();
            long now = Environment.TickCount64;
            if (now - looked >= LookEvery) {
                looked = now;
                Look();
            }
            Age((int)(now - aged));
            aged = now;
        };
    }

    // ---------- coming and going ----------

    public void Show(JsonObject mark) {
        MarkSpec? spec = null;
        try {
            spec = MarkSpec.Read(mark, SystemInformation.VirtualScreen);
        } catch (Exception e) when (e is InvalidOperationException or FormatException or NullReferenceException) { }
        if (spec is null) {
            Log.Write("A mark that cannot be drawn");
            return;
        }
        if (spec.Id == gone) {
            if (!spec.Draft) gone = null;
            return;
        }
        var s = shown.Find(x => x.Spec.Id == spec.Id) ?? new(spec);
        bool goesOn = shown.Contains(s) && spec.GoesOn(s.Spec);
        if (s == hovered && !goesOn) HideClose();
        try {
            s.Spec = spec;
            if (!goesOn) {
                s.Window = Native.RootOwner(foreground.Last);
                s.Before = See(spec);
                s.Side = null;
            }
            Settle(s);
            s.Reading = spec.Draft ? null : new(spec.Text, (uint)Environment.TickCount);
            if (s == hovered) PlaceClose(s);
        } catch (Exception e) when (e is ArgumentException or ExternalException or OutOfMemoryException) {   // what GDI+ throws
            Log.Write(e);
            Leave(s);
            return;
        }
        if (!shown.Contains(s)) shown.Add(s);
        // Words already there may now lie on what this one points at.
        foreach (var other in shown.Where(o => o != s && o.Spec.At is null && s.Frames.Any(f => f.IntersectsWith(o.Bubble))).ToList()) Settle(other);
        if (!timer.Enabled) aged = Environment.TickCount64;
        timer.Start();
    }

    /// <param name="id">Null for all.</param>
    public void Clear(string? id) {
        foreach (var s in shown.Where(s => id is null || s.Spec.Id == id).ToList()) Remove(s);
    }

    void Remove(Shown s) {
        if (s == hovered) HideClose();
        shown.Remove(s);
        s.Layer.Dispose();
        s.Painted?.Picture.Dispose();
        if (shown.Count == 0) timer.Stop();
    }

    void Leave(Shown s) {
        Remove(s);
        if (s.Spec.Draft) gone = s.Spec.Id;
        Closed?.Invoke(s.Spec.Id);
    }

    void Settle(Shown s) {
        var m = s.Spec;
        s.Monitor = MonitorOf(m);
        var painter = new MarkPainter(s.Monitor.Scale);
        var work = s.Monitor.Work;
        s.Frames = [.. m.Targets.Select(t => painter.Frame(m, t))];
        var size = painter.Measure(m.Text, work);
        // An arrow without words still has to start somewhere.
        if (size.IsEmpty && m.Shape == "arrow") size = new(1, 1);
        if (size.IsEmpty) {
            s.Bubble = default;
        } else if (m.At is { } at) {
            s.Bubble = Placement.Inside(new(at, size), work);
        } else {
            var taken = shown.Where(o => o != s).SelectMany(o => o.Frames.Append(o.Bubble)).Concat(ours()).Where(r => !r.IsEmpty);
            // Words without a place go to the upper middle.
            Rectangle[] beside = s.Frames.Length > 0 ? s.Frames : [new(work.X + work.Width / 2, work.Y + work.Height / 10, 1, 1)];
            s.Bubble = m.Draft || s.Side is not null ? Grow(s, size, beside, work, taken, painter) : MarkLayout.Bubble(size, beside, work, taken, painter.Gap(m));
        }
        s.Painted?.Picture.Dispose();
        s.Painted = null;
        var (picture, place) = painter.Paint(m, s.Bubble);
        s.Painted = (picture, place);
        s.Alpha = 255;
        s.Layer.Show(picture, place);
    }

    static Rectangle Grow(Shown s, Size size, Rectangle[] beside, Rectangle work, IEnumerable<Rectangle> taken, MarkPainter painter) {
        int gap = painter.Gap(s.Spec);
        var usual = painter.Usual;
        Size most = new(Math.Max(size.Width, usual.Width), Math.Max(size.Height, usual.Height));
        // Without a target it starts so that it ends up in the middle.
        if (s.Frames.Length == 0) beside = [beside[0] with { X = beside[0].X - most.Width / 2 }];
        s.Side ??= MarkLayout.SideFor(most, beside, work, taken, gap);
        var r = MarkLayout.Growing(size, s.Side.Value, beside, work, gap);
        if (!beside.Any(r.IntersectsWith)) return r;
        // It became longer than there is room for.
        s.Side = MarkLayout.SideFor(most, beside, work, taken, gap);
        return MarkLayout.Growing(size, s.Side.Value, beside, work, gap);
    }

    Native.Monitor MonitorOf(MarkSpec m) {
        if (m.Targets.Length == 0) return m.At is { } at ? Native.Monitor.At(at) : Native.Monitor.Of(foreground.Last);
        var all = m.Targets.Aggregate(Rectangle.Union);
        return Native.Monitor.At(new(all.X + all.Width / 2, all.Y + all.Height / 2));
    }

    /// <summary>Screens came, went or changed: what a mark pointed at is somewhere else now.</summary>
    public void ScreensChanged() {
        foreach (var s in shown.Where(s => s.Monitor != MonitorOf(s.Spec)).ToList()) {
            if (s.Spec.Targets.Length > 0) Leave(s);
            else Settle(s);
        }
    }

    // ---------- when to go ----------

    void OnForeground() {
        IntPtr now = Native.RootOwner(foreground.Last);
        foreach (var s in shown.Where(s => s.Spec.Targets.Length > 0 && s.Window != now).ToList()) Leave(s);
    }

    /// <summary>An action of ours begins or is over: what it changes on a target does not make the mark go away.</summary>
    public void Hold(bool on) {
        held = true;
        anew = on ? null : Environment.TickCount64 + Rest;
    }

    void Look() {
        if (held) {
            if (anew is not { } at || Environment.TickCount64 < at) return;
            foreach (var s in shown) s.Before = See(s.Spec);
            (held, anew) = (false, null);
            return;
        }
        foreach (var s in shown.ToList())
            if (Changed(s, Glance(s.Spec)) && (Captures.Hidden || Changed(s, See(s.Spec)))) Leave(s);
    }

    static bool Changed(Shown s, Glimpse[] now) => s.Before.Zip(now).Any(p => p.First.Changed(p.Second) > Noticeable);

    /// <summary>What the targets look like. Windows of ours that have just moved may still be where they were.</summary>
    Glimpse[] Glance(MarkSpec m) {
        if (Captures.Hidden) return [.. m.Targets.Select(t => new Glimpse(t, [], []))];
        var windows = Captures.Covered([.. shown.Select(s => s.Layer.Handle)]);
        var pictures = shown.Where(s => s.Painted is not null).Select(s => s.Painted!.Value).ToList();
        return [.. m.Targets.Select(t => new Glimpse(t, windows, pictures))];
    }

    /// <summary>The same once the screen shows all of ours as they are now, which takes a moment.</summary>
    Glimpse[] See(MarkSpec m) {
        if (!Captures.Hidden && m.Targets.Length > 0) Native.DwmFlush();
        return Glance(m);
    }

    void Age(int ms) {
        Point p = Cursor.Position;
        uint input = lastInput();
        foreach (var s in shown.ToList()) {
            if (s.Reading is not { } r) continue;
            // Not the frames: the mouse may be at work in there.
            bool reads = s.Bubble.Contains(p) || s == hovered && closeAt.Contains(p);
            if (r.Over(ms, !Fades || Needed || Locked || reads, input)) {
                Leave(s);
            } else if (s.Alpha != r.Alpha) {
                s.Alpha = r.Alpha;
                try {
                    s.Layer.Show(s.Painted!.Value.Picture, s.Painted.Value.At, s.Alpha);
                } catch (Exception e) when (e is ArgumentException or ExternalException) {
                    Log.Write(e);
                    Leave(s);
                }
            }
        }
        int every = shown.Exists(s => s.Alpha < 255) ? Frame : Tick;
        if (timer.Interval != every) timer.Interval = every;
    }

    // ---------- the X ----------

    // The cursor is polled: windows the mouse goes through are never told about it.
    void Hover() {
        Point p = Cursor.Position;
        long now = Environment.TickCount64;
        if (hovered is { } h && (h.Whole.Contains(p) || closeAt.Contains(p))) {
            left = now;
            if (closeLit != closeAt.Contains(p)) DrawClose(!closeLit);
            return;
        }
        if (shown.FindLast(s => s.Under(p)) is { } s) {
            hovered = s;
            left = now;
            PlaceClose(s);
        } else if (hovered is not null && now - left > CloseLinger) {
            HideClose();
        }
    }

    void PlaceClose(Shown s) {
        int d = new MarkPainter(s.Monitor.Scale).CloseSize;
        var on = s.Bubble.Width > 1 ? s.Bubble : s.Whole;
        // On a corner of the words, but never on the thing the user is about to click.
        Point[] corners = [new(on.Right, on.Top), new(on.Right, on.Bottom), new(on.Left, on.Bottom), new(on.Left, on.Top)];
        var places = corners.Select(c => Placement.Inside(new(c.X - d / 2, c.Y - d / 2, d, d), s.Monitor.Work)).ToList();
        int free = places.FindIndex(r => !shown.Any(o => o.Spec.Targets.Any(t => t.IntersectsWith(r))));
        closeAt = places[Math.Max(free, 0)];
        DrawClose(closeAt.Contains(Cursor.Position));
    }

    void DrawClose(bool lit) {
        closeLit = lit;
        using var picture = new MarkPainter(hovered!.Monitor.Scale).Close(lit);
        close.Show(picture, closeAt.Location);
        Native.Place(close.Handle, closeAt);   // above the marks that came after it
    }

    void HideClose() {
        hovered = null;
        closeAt = default;
        close.Hide();
    }

    /// <summary>Takes the X away if a click of ours is about to land on it.</summary>
    public void StepAside(IReadOnlyList<Point> path) {
        if (hovered is not null && Shell.StepAside.Crosses(closeAt, path)) HideClose();
    }

    public void Dispose() {
        foreground.Changed -= OnForeground;
        timer.Dispose();
        Clear(null);
        close.Dispose();
    }
}
