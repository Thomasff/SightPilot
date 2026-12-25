using SightPilot.Agent.Desktop;

namespace SightPilot.Agent.Host;

/// <summary>What comes and goes in a window without anything having happened there: a cursor that blinks, and what lit up under the
/// user's pointer once that was told. Each is a spot with its two looks, and one that goes from one to the other has not
/// changed; a third look is a change. Kept from one wait to the next, for what the model saw is then one of the two.</summary>
sealed class Passing {
    public const int Small = 64;      // pixels on a side: a block cursor on a screen at 200% is about 20x48
    const int Flips = 3;              // times it goes between the same two looks
    const double WithinS = 3;         // in which it does so. Once it rests that long it blinks no more, and how it is then counts
    const int Edge = 8, Alike = 16;   // pixels around a spot that belong to it; and that may differ in it

    sealed class Place(Rect box, GrayPicture one, GrayPicture two) {
        public readonly Rect Box = box;
        public GrayPicture One = one, Two = two;
        public List<double>? Flipped;   // null for what lit up under the pointer
        public bool Blinks;
    }

    readonly List<Place> known = [];
    List<Place> maybe = [];
    (nint Window, (int, int) Size, Rect Area, int Title) of;

    public bool Blinking => known.Exists(s => s.Blinks);

    /// <summary>A wait begins. What was known holds for the same part of the same window only.</summary>
    public void Begin(nint window, (int, int) size, Rect area, int title, double now) {
        if (of != (window, size, area, title)) known.Clear();
        of = (window, size, area, title);
        maybe = [];
        foreach (var s in known) if (s.Blinks) s.Flipped = [now];
    }

    /// <summary>The user or the assistant did something: what is under the pointer now may be of their doing.</summary>
    public void Forget() => known.RemoveAll(s => !s.Blinks);

    /// <summary>These parts lit up under the pointer, and the model is told now.</summary>
    public void Know(IEnumerable<Rect> parts, GrayPicture before, GrayPicture now) {
        foreach (var p in parts) {
            var box = Wide(p, now);
            known.Add(new(box, Cut(before, box), Cut(now, box)));
        }
    }

    /// <summary>Whether anything moved between two pictures taken one after the other, but for what blinks.</summary>
    public bool Moved(GrayPicture last, GrayPicture g, double now) {
        if (Pixels.Mask(last, g) is not { } m) return true;
        foreach (var s in known)
            if (s.Blinks && Pixels.Count(Cut(m, s.Box)) > Alike && Has(s, g)) s.Flipped = [now];
        Clear(m, last, g, now);
        if (Pixels.Count(m) <= Pixels.StillPx) return false;
        maybe.RemoveAll(s => now - s.Flipped![^1] > WithinS);
        foreach (var (at, changed) in Pixels.FindRegions(m)) {
            if (changed <= Alike || at[2] - at[0] > Small || at[3] - at[1] > Small) continue;
            var box = Wide(new(at[0], at[1], at[2], at[3]), g);
            if (maybe.Find(s => Meet(s.Box, box)) is { } s && Same(Cut(last, s.Box), s.Two) && Same(Cut(g, s.Box), s.One)) {   // back to how it was
                (s.One, s.Two) = (s.Two, s.One);
                s.Flipped!.RemoveAll(t => now - t > WithinS);
                s.Flipped.Add(now);
                if (s.Flipped.Count < Flips) continue;
                maybe.Remove(s);
                s.Blinks = true;
                known.Add(s);
            } else {
                maybe.RemoveAll(x => Meet(x.Box, box));
                maybe.Add(new(box, Cut(last, box), Cut(g, box)) { Flipped = [now] });
            }
        }
        return true;
    }

    /// <summary>Where a picture differs from the one before, as in Pixels.Mask(), without what only comes and goes. Null when nothing
    /// is left; the sizes are the same.</summary>
    /// <param name="now">Null: also what has not been watched blinking lately.</param>
    public GrayPicture? Changed(GrayPicture before, GrayPicture g, double? now) {
        var m = Pixels.Mask(before, g)!;
        if (Pixels.Count(m) <= Pixels.StillPx) return null;
        Clear(m, before, g, now);
        return Pixels.Count(m) > Pixels.StillPx ? m : null;
    }

    void Clear(GrayPicture m, GrayPicture before, GrayPicture g, double? now) {
        foreach (var s in known)
            if (!(s.Blinks && now - s.Flipped![^1] > WithinS) && Has(s, before) && Has(s, g))
                for (int y = s.Box.Top; y < s.Box.Bottom; y++) m.Row(y)[s.Box.Left..s.Box.Right].Clear();
    }

    static bool Has(Place s, GrayPicture g) => Cut(g, s.Box) is var part && (Same(part, s.One) || Same(part, s.Two));
    static bool Same(GrayPicture a, GrayPicture b) => Pixels.Mask(a, b) is { } m && Pixels.Count(m) <= Alike;
    static GrayPicture Cut(GrayPicture g, Rect r) => g.Crop(r.Left, r.Top, r.Right, r.Bottom);
    static bool Meet(Rect a, Rect b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;
    static Rect Wide(Rect r, GrayPicture g) => new(Math.Max(0, r.Left - Edge), Math.Max(0, r.Top - Edge), Math.Min(g.Width, r.Right + Edge), Math.Min(g.Height, r.Bottom + Edge));
}
