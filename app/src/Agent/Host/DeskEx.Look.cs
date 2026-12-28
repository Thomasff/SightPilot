using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;
using S = SightPilot.Agent.Host.Shots;

namespace SightPilot.Agent.Host;

/// <summary>Pictures of the window: taking and numbering them, where they changed, and the text on them. In windows read mostly
/// through pictures pixels stand in for the view (see Pixels): settling waits for them to stop, the result tells where they
/// changed and the text there, and a click by coordinates is checked against the text under the point.</summary>
public partial class DeskEx {
    /// <summary>A zoomed region is at least this many screen pixels on each side.</summary>
    public const int MinZoom = 120;
    public const int SparseLines = 15;
    /// <summary>Of the user's clicks, the latest this many are read from the picture.</summary>
    public const int TouchesRead = 8;
    const int ShotsKept = 3;                      // pictures in Shots
    const int LooksKept = 6;                      // raw frames of the latest looks, to tell when another would show nothing new
    const int AroundX = 120, AroundY = 24;        // half width and height, in screen pixels, of the region read around a click point
    const int Near = 24;                          // a line of text this close beside the point (an icon next to its label) counts as under it
    const int ReadArea = 1200 * 400;              // changed regions larger than this are not read: slow, and a picture says more
    const int TextChars = 60;                     // text told per changed region

    /// <summary>Worked and the window's frame when a picture was taken.</summary>
    readonly Dictionary<int, (int Worked, Rect Frame)> taken = [];
    /// <summary>The latest looks: gray, in screen pixels. See SeenIn().</summary>
    readonly List<(int Number, GrayPicture Image, Rect At, nint Hwnd)> raws = [];

    /// <summary>Shots.Scaled, for tests to leave out.</summary>
    protected internal virtual (Picture Image, string Uri) Scaled(Picture img, string detail, Spot? point = null, Spot? to = null) => S.Scaled(img, detail, point, to);

    /// <summary>The data URI of a picture for the judge of a wait.</summary>
    protected internal virtual string Shrink(Picture img) => Scaled(img, "mid").Uri;

    /// <summary>Numbers img and holds it for the model.</summary>
    protected internal (int Number, (int Width, int Height) Size) Keep(Picture img, Rect at, string detail = "mid", Spot? point = null) {
        var (image, uri) = Scaled(img, detail, point);
        return Hold(new(image, uri, at));
    }

    /// <summary>Numbers a picture made by Scaled() and holds it for the model.</summary>
    (int Number, (int Width, int Height) Size) Hold(Marking shot) {
        var (img, uri, at) = shot;
        Images.Add(uri);
        int n = Pics.Count + 1;
        Pics[n] = new(at, (img.Width, img.Height), D.Hwnd);
        taken[n] = (Worked, D.FrameRect());
        Shots.Add((at, img));
        if (Shots.Count > ShotsKept) Shots.RemoveAt(0);
        return (n, (img.Width, img.Height));
    }

    /// <summary>What picture n shows of the screen, and its size.</summary>
    /// <param name="read">Coordinates were read off it, so it must be there to be seen.</param>
    protected internal (Rect At, (int Width, int Height) Size) Pic(long n, bool read = true) {
        if (n is < 1 or > int.MaxValue || !Pics.TryGetValue((int)n, out var shot)) throw new ToolError(Lang.Of($"没有图 {n}，先用 look 截图", $"There is no picture {n}, take a screenshot with look first"));
        if (read && Folded.Contains((int)n)) throw new ToolError(Lang.Of($"图 {n} 已折叠，看不到了，先用 look 重新截图", $"Picture {n} was folded away and can no longer be seen, take a new screenshot with look first"));
        if (shot.Window == FromFile) throw new ToolError(Lang.Of($"图 {n} 是文件里的图片，不在屏幕上，不能照着它点", $"Picture {n} is from a file, not on the screen, so it cannot be clicked by"));
        if (shot.Window != D.Hwnd)   // its coordinates would land on whatever window is in front now
            throw new ToolError(Lang.Of($"图 {n} 是“{TitleOf(shot.Window)}”窗口的，先用 use 切过去", $"Picture {n} is of the window “{TitleOf(shot.Window)}”, switch to it with use first"));
        if (taken.TryGetValue((int)n, out var then) && D.FrameRect() != then.Frame)
            throw new ToolError(Lang.Of($"图 {n} 截下之后窗口移动过或改了大小，图上的坐标对不上了，先用 look 重新截图", $"The window was moved or resized after picture {n} was taken, so its coordinates no longer fit, take a new screenshot with look first"));
        return (shot.At, shot.Size);
    }

    /// <summary>The part of the screen that picture n shows, to look at or watch once more; null if that is the whole window.</summary>
    Rect? PartOf(long n) => Pic(n, read: false).At is var at && Whole(n) ? null : at;

    /// <summary>Whether picture n shows all of a window. What sticks out of it may be there too.</summary>
    bool Whole(long n) => n is > 0 and <= int.MaxValue && taken.TryGetValue((int)n, out var then) && (Pics[(int)n].At, then.Frame) is var (at, all) && at.Left <= all.Left && at.Top <= all.Top && at.Right >= all.Right && at.Bottom >= all.Bottom;

    /// <summary>Whether picture n is at least screen resolution and nothing was done since it was taken: a point read off it
    /// needs no aiming.</summary>
    bool CloseUp(long n) => Pics[(int)n] is var shot && shot.At.Right - shot.At.Left <= shot.Size.Width
        && taken.TryGetValue((int)n, out var then) && then.Worked == Worked;

    /// <summary>The session folded a picture out of the trunk.</summary>
    public override void Fold(int picture) => Folded.Add(picture);

    IEnumerable<nint> Popups() => D.Tops().Skip(1);

    /// <summary>The window with the app's own popups (menus, lists, dialogs: windows of their own) pasted in place, back to front.
    /// Popups of other processes (an input method, some system menus) are missing. What sticks out of the window is cut off, so
    /// that frames stay comparable. Shadows are left alone: asked to draw itself, one such as QQ Music's turns into a white sheet
    /// over the window, in the picture and on screen.</summary>
    /// <param name="wide">The picture is made larger to hold it.</param>
    protected internal virtual (Picture Image, Rect At) Snap(bool wide = false) {
        var (img, at) = D.Capture();
        var parts = new List<(Picture Image, Rect At)>();
        var reach = at;
        foreach (nint h in Popups().Where(h => !Windows.ClickThrough(h)).Reverse()) {
            Rect box;
            try {
                parts.Add(D.Capture(h));
                box = parts[^1].At;
            } catch (ToolError) {
                continue;
            }
            if (!wide) continue;
            var all = Windows.DesktopRect();
            int l = Math.Max(box.Left, all.Left), t = Math.Max(box.Top, all.Top), r = Math.Min(box.Right, all.Right), b = Math.Min(box.Bottom, all.Bottom);
            if (l < r && t < b) reach = new(Math.Min(reach.Left, l), Math.Min(reach.Top, t), Math.Max(reach.Right, r), Math.Max(reach.Bottom, b));
        }
        if (reach != at) {
            var whole = S.Plain(reach.Right - reach.Left, reach.Bottom - reach.Top, 128, 128, 128);
            S.Paste(whole, img, at.Left - reach.Left, at.Top - reach.Top);
            (img, at) = (whole, reach);
        }
        foreach (var (part, box) in parts) S.Paste(img, part, box.Left - at.Left, box.Top - at.Top);
        return (img, at);
    }

    /// <summary>Whether a screen point is on the window or a popup of its own, which may stick out of it.</summary>
    bool OnWindow(Spot p) => In(D.FrameRect(), p.X, p.Y) || Popups().Any(h => !Windows.ClickThrough(h) && In(D.FrameRect(h), p.X, p.Y));

    // ---------- pixels in place of the view ----------

    /// <summary>Takes the frame before an action. tell: say afterwards where the picture changed (see Changes).</summary>
    protected internal void WatchNow(bool tell) {
        var frame = Snap();
        var g = Gray(frame.Image);
        Watch = new() { Hwnd = D.Hwnd, Tell = tell, Before = g, Last = g, Frame = frame };
    }

    protected internal bool MotionNow() {
        if (Watch is not { } w) return false;
        var frame = Snap();
        var g = Gray(frame.Image);
        var m = Pixels.Mask(w.Last, g);
        bool moved = m is null || Pixels.Count(m) > Pixels.StillPx;
        (w.Last, w.Frame, w.Moving, w.Now) = (g, frame, moved ? m : null, D.Hwnd);
        Eyed = new(D.Hwnd, frame);
        return moved;
    }

    /// <summary>Whether the watched window's pixels moved since the last frame (see Session); false unwatched.</summary>
    public override async Task<bool> Motion() => Watch is not null && await On(MotionNow);

    /// <summary>For a picture, and after use and open, which watch without telling.</summary>
    public override bool LongSettle => WantShot is not null || Watch is { Tell: false };

    /// <summary>Where the picture changed over the last action, for the action result; "" when nobody needs to be told.</summary>
    public override async Task<string> Changes() {
        var (w, said) = (Watch, remark);
        (Watch, remark) = (null, "");
        if (w is not { Tell: true } || w.Now is { } now && now != w.Hwnd) return said;
        return said + await Task.Run(() => ChangesNow(w));   // text recognition: off the desktop thread
    }

    protected internal string ChangesNow(Watched w) {
        if (Pixels.Mask(w.Before, w.Last) is not { } m) return Lang.Of("\n画面：窗口大小变了", "\nScreen: the size of the window changed");
        int n = Pixels.Count(m);
        string text = Lang.Of("\n画面：没有变化", "\nScreen: no change");
        if (n > Pixels.StillPx) {
            var found = Pixels.FindRegions(m);
            var parts = new List<string>();
            foreach (var (box, _) in found.Take(Pixels.Regions)) {
                string part = Place(new(box[0], box[1], box[2], box[3]), w.Frame.At, w.On);
                if ((box[2] - box[0]) * (box[3] - box[1]) > ReadArea) part += Lang.Of("，范围大，文字没读", ", a large area, its text was not read");
                else if (w.Read && WordsIn(w.Frame.Image.Crop(box[0], box[1], box[2], box[3])) is { Length: > 0 } said) part += Lang.Of($"，文字：{said}", $", text: {said}");
                parts.Add(part);
            }
            string more = found.Count > Pixels.Regions ? Lang.Of($"；另有 {found.Count - Pixels.Regions} 处小变化", $"; and {Lang.Count(found.Count - Pixels.Regions, "more small change")}") : "";
            string share = PyText.Fixed((double)n / ((long)m.Width * m.Height) * 100, 1);
            text = Lang.Of($"\n画面：变了约 {share}% 的像素，{found.Count} 处：", $"\nScreen: about {share}% of the pixels changed, in {Lang.Count(found.Count, "place")}: ") + string.Join(Lang.Of("；", "; "), parts) + more;
        }
        if (w.Moving is not null) {   // settle ran out of time with the picture still changing
            List<string> still = [.. Pixels.FindRegions(w.Moving).Take(2).Select(f => Place(new(f.Box[0], f.Box[1], f.Box[2], f.Box[3]), w.Frame.At))];
            text += Lang.Of("。仍在变化：", ". Still changing: ") + string.Join(Lang.Of("；", "; "), still) + Lang.Of("，可能是动画、视频，或还没加载完。和任务无关就接着做",
                ", perhaps an animation, a video, or something still loading. If it has nothing to do with the task, go on");
            if (still.TrueForAll(x => x.StartsWith(Lang.Of("图", "on picture"), StringComparison.Ordinal)))   // skip is measured on a picture
                text += Lang.Of("；要等别处的变化，就用 skip 跳过这里", "; to wait for a change elsewhere, leave this out with skip");
        }
        return text;
    }

    /// <summary>A region of the window frame in the coordinates of picture on, or of the newest whole-window picture of it, if one
    /// still matches the window's place and size; else in the window's own pixels.</summary>
    protected internal string Place(Rect box, Rect at, int? on = null) {
        if (on is { } picture) {
            var ((l, t, r, b), size, _) = Pics[picture];
            double sx = (double)size.Width / (r - l), sy = (double)size.Height / (b - t);
            int x = at.Left - l, y = at.Top - t;
            static double To(int v, double scale) => Math.Round(Math.Max(0, v) * scale);
            return Lang.Of($"图 {picture} 上 ", $"on picture {picture} ") + $"[{To(box.Left + x, sx)}, {To(box.Top + y, sy)}, {To(box.Right + x, sx)}, {To(box.Bottom + y, sy)}]";
        }
        foreach (int k in Pics.Keys.OrderDescending()) {
            var (shown, size, h) = Pics[k];
            if (h != D.Hwnd || shown != at) continue;   // another window, a zoom, or moved since
            if (Folded.Contains(k)) break;   // the model cannot see it any more; an older one would be older still
            double sx = (double)size.Width / (at.Right - at.Left), sy = (double)size.Height / (at.Bottom - at.Top);
            return Lang.Of($"图 {k} 上 ", $"on picture {k} ") + $"[{Math.Round(box.Left * sx)}, {Math.Round(box.Top * sy)}, {Math.Round(box.Right * sx)}, {Math.Round(box.Bottom * sy)}]";
        }
        string where = $"[{box.Left}, {box.Top}, {box.Right}, {box.Bottom}]";
        int wide = at.Right - at.Left, high = at.Bottom - at.Top;
        return Lang.Of($"窗口内 {where}（窗口实际像素，宽 {wide} 高 {high}）", $"in the window {where} (actual pixels of the window, {wide} wide, {high} high)");
    }

    // ---------- text on pictures ----------

    /// <summary>What was read, from top to bottom and from left to right.</summary>
    internal static IEnumerable<string> InOrder(JsonArray lines) => Lines(lines).OrderBy(x => x.Box.Top >> 3).ThenBy(x => x.Box.Left).Select(x => x.Text);

    static List<(string Text, Rect Box)> Lines(JsonArray lines) => [.. lines.Select(x => (Str(x!["text"])!, BoxOf(x["box"])))];

    /// <summary>Text read in a small image, without anything personal.</summary>
    string WordsIn(Picture img) {
        string text = Reader is null ? "" : string.Join(' ', InOrder(Reader.Read(img)).Where(x => !Personal.Any(x.Contains)));
        return PyText.Len(text) <= TextChars ? text : PyText.Slice(text, 0, TextChars) + "…";
    }

    /// <summary>Lines of text under a screen point, or beside it within Near on its row (an icon by its label).</summary>
    List<string> WordsAt(Spot p) {
        if (Reader is null) return [];
        var (img, at) = Snap(true);
        var (part, x, y) = Around(img, p.X - at.Left, p.Y - at.Top);
        return WordsNear(part, x, y);
    }

    /// <summary>The part of a picture about a point, and the point in it.</summary>
    static (Picture Image, int X, int Y) Around(Picture img, int x, int y) {
        int l = Math.Max(0, x - AroundX), t = Math.Max(0, y - AroundY);
        return (img.Crop(l, t, Math.Min(img.Width, x + AroundX), Math.Min(img.Height, y + AroundY)), x - l, y - t);
    }

    List<string> WordsNear(Picture part, int x, int y) {
        List<string> hits = [], near = [];
        foreach (var (text, (l, t, r, b)) in Lines(Reader!.Read(part))) {
            if (Personal.Any(text.Contains) || y < t - 4 || y > b + 4) continue;
            if (l - 4 <= x && x <= r + 4) hits.Add(text);
            else if (Math.Min(Math.Abs(x - l), Math.Abs(x - r)) <= Near) near.Add(text);
        }
        return hits.Count > 0 ? hits : near;
    }

    // ---------- looking ----------

    /// <summary>The number of an earlier picture that shows all that one of img would, unchanged since; null if there is none. A
    /// small part of it is let through: enlarged it is easier to read.</summary>
    int? SeenIn(Picture img, Rect at, string detail) {
        var g = Gray(img);
        double fine = Math.Min(1, (double)S.Detail[detail] / Math.Max(img.Width, img.Height));   // picture pixels per screen pixel, enlarging aside
        foreach (var (n, old, was, h) in raws.AsEnumerable().Reverse()) {
            if (h != D.Hwnd || Folded.Contains(n) || !(was.Left <= at.Left && was.Top <= at.Top && at.Right <= was.Right && at.Bottom <= was.Bottom)) continue;
            if ((double)Pics[n].Size.Width / (was.Right - was.Left) < 0.95 * fine || 4 * Area(at) < Area(was)) continue;
            var m = Pixels.Mask(old.Crop(at.Left - was.Left, at.Top - was.Top, at.Right - was.Left, at.Bottom - was.Top), g);
            if (m is not null && Pixels.Count(m) <= Pixels.StillPx) return n;
        }
        return null;
    }

    static Picture Part(Picture img, Rect at, Rect part) => img.Crop(part.Left - at.Left, part.Top - at.Top, part.Right - at.Left, part.Bottom - at.Top);

    /// <param name="img">The picture box was measured on; without box, the same part as it shows.</param>
    /// <param name="sparing">No new picture when an earlier one shows the same.</param>
    protected internal string Look(Rect? box = null, string? detail = null, long? img = null, bool sparing = false) {
        var (shown, at) = Snap(true);
        Rect? near = null;
        if (box is { } part) {
            var (from, size) = Pic(img ?? 0);
            var (l, t, r, b) = S.ToScreen(from, size, part);
            int x = l + r >> 1, y = t + b >> 1;   // too small a region tells the model nothing: widen it around its centre
            int w = Math.Max(r - l, MinZoom) / 2, h = Math.Max(b - t, MinZoom) / 2;
            near = new Rect(x - w, y - h, x + w, y + h);
        } else if (img is { } same) {
            near = PartOf(same);
        }
        if (near is var (nl, nt, nr, nb)) {
            var cut = new Rect(Math.Max(at.Left, nl), Math.Max(at.Top, nt), Math.Min(at.Right, nr), Math.Min(at.Bottom, nb));
            if (cut.Right <= cut.Left || cut.Bottom <= cut.Top) throw new ToolError(Lang.Of("这块区域不在窗口里", "This area is not in the window"));
            (shown, at) = (Part(shown, at, cut), cut);
        }
        if (string.IsNullOrEmpty(detail)) detail = "mid";   // coordinates read off a 512-pixel picture missed a 50-pixel toolbar
        if (sparing && SeenIn(shown, at, detail) is { } old) {
            var was = Pics[old];
            bool full = was.Size.Width >= 0.95 * (was.At.Right - was.At.Left);
            if (Lang.En)
                return $"No new picture attached: this is the same as in picture {old}, nothing has changed, so use picture {old}. "
                    + (full ? "It already has the full resolution of the screen, and neither another screenshot nor enlarging will make it any clearer; if you still cannot place it, find a way that needs no measuring on the picture"
                        : "To see more clearly, frame a smaller area with box, or set detail to high");
            return $"没有再附图：这里和图 {old} 一样，没有变过，直接用图 {old}。"
                + (full ? "它已经是屏幕原来的清晰度，再截、再放大都不会更清楚；还是看不准，就换个不用在图上量位置的办法"
                    : "要看得更清楚，用 box 框小一点的区域，或 detail 写 high");
        }
        var (n, (width, height)) = Keep(shown, at, detail);
        if (raws.Count >= LooksKept) raws.RemoveAt(0);
        raws.Add((n, Gray(shown), at, D.Hwnd));
        if (wide >= 0) wide = near is null && detail != "low" ? wide + 1 : 0;
        if (wide == 2) {   // told in the prompt alone, it goes on writing true
            wide = -1;
            string area = $"\"img\":{n},\"box\":[x1,y1,x2,y2],\"detail\":\"low\"";
            remark += Lang.Of($"\n连着两次截了整个窗口。接下来要看的如果都在一处，就把那一处整个框进去，只截那里，更省也更清楚：在最后一步操作里加 \"check\":{{{area}}}，或单独 {{\"do\":\"look\",{area}}}",
                $"\nThat was the whole window twice in a row. If all you need to see next is in one place, frame all of that place and capture only that, which costs less and is clearer: add \"check\":{{{area}}} to the last operation, or on its own {{\"do\":\"look\",{area}}}");
        }
        if (near is null) {
            var own = D.FrameRect();   // waits compare the window alone, see Snap()
            var frame = Part(shown, at, own);
            Eyed = new(D.Hwnd, (frame, own), new() { [new(0, 0, frame.Width, frame.Height)] = n }, Windows.Pointer());
        } else {
            SeenPart(shown, at, n);
        }
        return Lang.Of($"已截图：图 {n}（{(near is null ? "窗口" : "区域")}，{detail}，宽 {width} 高 {height}）", $"Screenshot taken: picture {n} ({(near is null ? "window" : "area")}, {detail}, {width} wide, {height} high)");
    }

    /// <summary>Notes that picture n showed a part of the window, for waits to compare with. Around it all is as it was last seen.</summary>
    void SeenPart(Picture img, Rect at, int n) {
        if (Eyed is not { } e || e.Hwnd != D.Hwnd || e.Frame.At != D.FrameRect()) return;
        var ((old, own), all) = (e.Frame, e.Frame.At);
        var box = new Rect(Math.Max(at.Left, all.Left), Math.Max(at.Top, all.Top), Math.Min(at.Right, all.Right), Math.Min(at.Bottom, all.Bottom));
        if (box.Left >= box.Right || box.Top >= box.Bottom) return;   // all of it on a popup that sticks out
        var area = new Rect(box.Left - all.Left, box.Top - all.Top, box.Right - all.Left, box.Bottom - all.Top);
        var now = Part(img, at, box);
        if (Until.Differ(Gray(Part(old, default, area)), Gray(now))) {   // what showed it before no longer does
            old = new(old.Width, old.Height, [.. old.Data]);
            S.Paste(old, now, area.Left, area.Top);
            Eyed = e = new(D.Hwnd, (old, own), null, Windows.Pointer());
        }
        e.Shown.TryAdd(area, n);
    }

    protected internal virtual async Task<Acted> See(JsonObject a, IReadOnlyList<string> words) {
        bool click = Str(a["do"]) == "click_at";
        if (!ValidVision(a)) return new(false, Lang.Of($"动作格式不对：{(click ? "click_at 要写 img、x、y 和 name" : "带 box 时要写 img")}，坐标是像素整数", $"Wrong action format: {(click ? "click_at needs img, x, y and name" : "with box, img is needed too")}; coordinates are whole pixels"));
        if (Truthy(a["screen"])) return new(false, OfficeText.Screen);   // experiments never capture the whole screen: other windows may be the user's own
        try {
            Rect? box = ValidBox(a["box"]) ? BoxOf(a["box"]) : null;
            if (box is not null || click) {
                var size = Pic(Int(a["img"])).Size;
                if (!(box is { } b ? Inside(size, b) : Inside(size, PointOf(a)))) return new(false, OffPicture(a, size));
            }
            if (!click) return new(true, await On(() => Look(box, Str(a["detail"]), a["img"] is null ? null : Int(a["img"]), true)));
        } catch (ToolError e) {
            return new(false, e.Message);
        }
        return await ClickAt(a);
    }

    static string OffPicture(JsonObject a, (int Width, int Height) size) => Lang.Of($"坐标超出图 {PyJson.Write(a["img"])}（宽 {size.Width} 高 {size.Height} 像素），未执行",
        $"The coordinates are outside picture {PyJson.Write(a["img"])} ({size.Width} pixels wide, {size.Height} high), not done");

    /// <summary>The picture to send with the latest action result, if any (see Session).</summary>
    public override async Task<IReadOnlyList<string>?> Picture() {
        if (WantShot is { } level) {
            var check = wanted;
            WantShot = null;
            await On(() => LookOnce(level, check));   // settling watched the pixels too (see Act)
        }
        var all = Images;
        Images = [];
        return all.Count > 0 ? all : null;
    }

    /// <summary>The picture for a check: of the part it names, or of the window if that part is no longer to be found.</summary>
    string LookOnce(string level, JsonObject? check) {
        if (check is not null)
            try {
                long n = Int(check["img"]);
                if (check["box"] is null) return Look(null, level, n);
                if (Inside(Pic(n).Size, BoxOf(check["box"]))) return Look(BoxOf(check["box"]), level, n);
            } catch (ToolError) { }
        if (check is not null)
            remark = Lang.Of($"\n图 {PyJson.Write(check["img"])} 上的那块现在对不上了（没有这张图，或窗口换了、移动过、改了大小），图 {Pics.Count + 1} 截的是整个窗口",
                $"\nThat part of picture {PyJson.Write(check["img"])} no longer fits (there is no such picture, or the window is another one, was moved or resized), so picture {Pics.Count + 1} shows the whole window");
        return Look(detail: level);
    }

    /// <summary>Numbers a picture from a file and holds it for the model. The number.</summary>
    int KeepFile(string path) {
        var (img, uri) = Scaled(ImageFile.Load(path), "high");
        Images.Add(uri);
        int n = Pics.Count + 1;
        Pics[n] = new(new(0, 0, img.Width, img.Height), (img.Width, img.Height), FromFile);
        return n;
    }
}
