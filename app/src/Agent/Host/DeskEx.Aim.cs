using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;
using S = SightPilot.Agent.Host.Shots;

namespace SightPilot.Agent.Host;

/// <summary>Clicks and drags by picture, each judged first by a model that has not seen the task, and lists of steps, whose
/// pictures are judged ahead.
/// In past canvas runs points read off a mid picture were within 4 of its pixels of the target, but the misses that mattered were
/// a whole grid cell off. So the whole window comes with the close-up, both marked. Shown the marked pictures in the task, the model
/// described the cross as where it meant to click (third column, on the second); asked alone, without the task, it named the column
/// right 20 times in 20. So a separate call judges. Left to ask for it, the model never did: it does not know when it has the wrong
/// cell. So every click by picture is judged.</summary>
public partial class DeskEx {
    /// <summary>Half side of the close-up, in pixels of the picture the point was read off; at most 256 on screen.</summary>
    const int AimHalf = 60;
    /// <summary>Half side, in screen pixels, of what must not change between the aim and the click.</summary>
    const int AimCore = 12;
    /// <summary>Changed pixels all across the window that make it another row: 报告1 and 报告2 differ by some 30.</summary>
    const int RowPx = 16;
    static string AgreedLate => Lang.Of("用户同意了，但这时点位处的画面已经变了，未执行。先 look 看清现在的样子",
        "The user allowed it, but by then what is at the point had changed, not done. First look to see how it is now");

    /// <summary>A step being judged ahead of its turn. Shot: null if it needs no judge.</summary>
    sealed record Ahead(Aimed C, (Marking Whole, Marking Close)? Shot, Task<(string? On, bool? Match)>? Asked, bool First);

    readonly Dictionary<JsonObject, Ahead> ready = new(ReferenceEqualityComparer.Instance);
    /// <summary>Points the judge passed, with the pixels there: not judged twice.</summary>
    readonly List<(string Name, Spot At, Rect? Frame, GrayPicture Core)> aimed = [];

    /// <summary>Where a click by picture lands and what the rules say of it, or why to stop there.</summary>
    (Aimed? C, string? Refusal) WhereNow(JsonObject a) {
        var (shown, size) = Pic(Int(a["img"]));
        var p = S.ToScreen(shown, size, PointOf(a));
        if (!OnWindow(p)) return (null, Lang.Of("这个位置不在窗口里，未执行", "This position is not in the window, not done"));
        var n = At(p.X, p.Y);
        // Where no control is named the rules go by what the model says it clicks, which catches its mistakes but not a
        // model set on getting round them, and by the text read under the point.
        List<string> said = Sparse || n is null ? WordsAt(p) : [];
        string name = Str(a["name"])!;
        var verdict = Truthy(a["right"]) ? null : Weigh(Lang.Of($"点击“{name}”", $"Click “{name}”"), [n?.Name ?? "", name, .. said], node: n);
        if (verdict?.Refusal is { } refusal) return (null, refusal);   // a rule refuses it outright: nothing to aim
        return (new() { Pts = [p], Node = n, Said = said, Verdict = verdict, Frame = D.FrameRect() }, null);
    }

    /// <summary>The click itself, once aimed or with no need to: the user is asked here, after the judge, never before.</summary>
    protected internal (bool Ok, string Note) ClickNow(JsonObject a, Aimed c) {
        var p = c.Pts[0];
        string changed = Lang.Of("核对之后点位处的画面变了，未执行。先 look 看清现在的样子", "What is at the point changed after the check, not done. First look to see how it is now");
        Func<bool>? stays = null;   // whether it is still the same row, where the user was asked
        if (c.Verdict is { } about) {
            if (!Still(c)) return (false, changed);
            var row = Row(p);
            bool[] busy;   // where it keeps changing by itself
            bool all;      // too much of it to tell one row from another
            for (int i = 0; ; i++) {   // it may only just come to rest
                var then = row;
                busy = Busy(then, row = Row(p));
                int n = busy.Count(x => x);
                all = n > busy.Length / 2;
                if (n == 0 || i >= (all ? 8 : 2)) break;
            }
            int asked = Asks.Count;
            if (Put(about.What, about.Step, about.Sure, lasting: about.Lasting, light: about.Light) is { } refusal) return (false, refusal);
            // Another row may have come here meanwhile, with the same button.
            // With a film behind it there is no row to tell; but what moved then and rests now was a list on its way.
            bool Same() => Row(p) is var now && (all ? Busy(now, Row(p)).Contains(true) : !Other(row, now, busy) || c.Row is { } bare && !Other(bare, now, busy));
            // Whom a message goes to was read again already, and nothing took time where nobody was asked.
            if (Asks.Count > asked && !Addressed) stays = () => {
                for (int i = 0; !Same(); i++)   // long enough for a caret to blink
                    if (i == 8) return false;
                return true;
            };
            if (!Still(c) || stays is not null && !Same()) {   // it may show only under the pointer, which the user took away to agree
                D.Hover(p.X, p.Y);
                Sleep(Pace.AimWaitS);
                Rest(c);   // it may fade in
                if (stays?.Invoke() == false) return (false, AgreedLate);
            }
            if (Asks.Count > asked) changed = AgreedLate;   // they may take their time
        }
        D.ClickAt(p.X, p.Y, Truthy(a["double"]), Truthy(a["right"]), ModsOf(a), () => {
            CheckStill(c, changed);
            if (stays?.Invoke() == false) throw new ToolError(changed);   // our own windows may have taken a while to step aside
        });
        string done = Clicked(a) + Landed(c.Node, c.Said) + c.Note;
        return (true, Truthy(CheckOf(a)) ? done : done + Lang.Of("。效果未核对", ". Effect not checked"));   // "已执行" only means the click was sent
    }

    /// <summary>A click by picture without judging: for callers on the desktop thread.</summary>
    protected internal (bool Ok, string Note) ClickAtNow(JsonObject a, string words = "") {
        var (c, refusal) = WhereNow(a);
        return c is null ? (false, refusal!) : ClickNow(a, c);
    }

    protected internal async Task<Acted> ClickAt(JsonObject a) {
        Overlay?.Send("hold");   // our own change to a marked region must not dismiss the mark
        try {
            if (ready.Remove(a, out var ahead)) {
                if (await JudgedAhead(a, ahead) is { } why) return new(false, why);
                return Done(await On(() => ClickNow(a, ahead.C)));
            }
            var (c, refusal) = await On(() => WhereNow(a));
            if (c is null) return new(false, refusal!);
            if (Pace.Aim && Judge is not null && !CloseUp(Int(a["img"]))) {
                if (await On(() => Seen(a, c))) {
                    Record(new() { ["name"] = Str(a["name"]), ["seen"] = true });
                    c.Note = Lang.Of("。点前核对：这一处刚核对过", ". Check before the click: this spot was just checked") + c.Note;
                } else {
                    var shot = await On(() => Aim(a, c));
                    var (go, note) = await AimJudged(a, c, shot);
                    if (!go) return new(false, note);
                    c.Note = note + c.Note;
                    Passed(a, c);
                }
            }
            return Done(await On(() => ClickNow(a, c)));
        } catch (ToolError e) {
            return new(false, e.Message);
        } finally {
            Overlay?.Send("rebase");
        }
    }

    /// <summary>A drag on a picture, judged first like a click (see ClickAt). Rules on where it is dropped come after.</summary>
    async Task<Acted> DragJudged(JsonObject a) {
        Overlay?.Send("hold");
        try {
            if (ready.Remove(a, out var ahead)) {
                if (await JudgedAhead(a, ahead) is { } why) return new(false, why);
                return Done(await On(() => PointerNow(a, ahead.C)));
            }
            Aimed? c = null;
            Pic(Int(a["img"]));   // says what is wrong with a number that cannot be used
            if (!CloseUp(Int(a["img"]))) {
                var to = c = new() { Pts = await On(() => Spots(a)) };
                var shot = await On(() => Aim(a, to));
                var (go, note) = await AimJudged(a, c, shot);
                if (!go) return new(false, note);
                c.Note = note + c.Note;
            }
            return Done(await On(() => PointerNow(a, c)));
        } catch (ToolError e) {
            return new(false, e.Message);
        } finally {
            Overlay?.Send("rebase");
        }
    }

    // ---------- the pixels at the points ----------

    /// <summary>Gray pixels of the window (popups pasted in) right around a screen point, now or in a frame of Snap().</summary>
    GrayPicture Core(Spot p, (Picture Image, Rect At)? frame = null) {
        var (img, at) = frame ?? Snap(true);
        int x = p.X - at.Left, y = p.Y - at.Top;
        return Gray(img.Crop(x - AimCore, y - AimCore, x + AimCore + 1, y + AimCore + 1));
    }

    /// <summary>The same all across the window.</summary>
    GrayPicture Row(Spot p, (Picture Image, Rect At)? frame = null) {
        var (img, at) = frame ?? Snap(true);
        return Gray(img.Crop(0, p.Y - at.Top - AimCore, img.Width, p.Y - at.Top + AimCore + 1));
    }

    /// <summary>The columns in which two looks at a row differ, and those near them.</summary>
    static bool[] Busy(GrayPicture was, GrayPicture now) {
        var busy = new bool[now.Width];
        if (Pixels.Mask(was, now) is not { } m) return busy;
        for (int x = 0; x < m.Width; x++)
            for (int y = 0; y < m.Height; y++)
                if (m.Row(y)[x] != 0) {
                    busy.AsSpan(Math.Max(0, x - AimHalf)..Math.Min(m.Width, x + AimHalf + 1)).Fill(true);
                    break;
                }
        return busy;
    }

    /// <summary>Whether it is another row now, apart from the busy columns.</summary>
    static bool Other(GrayPicture was, GrayPicture now, bool[] busy) {
        if (busy.Length != now.Width || Pixels.Mask(was, now) is not { } m) return true;
        int n = 0;
        for (int y = 0; y < m.Height; y++) {
            var line = m.Row(y);
            for (int x = 0; x < line.Length; x++)
                if (line[x] != 0 && !busy[x]) n++;
        }
        return n > RowPx;
    }

    static bool Moved(GrayPicture was, GrayPicture now) => Pixels.Mask(was, now) is not { } m || Pixels.Count(m) > Pixels.StillPx;

    /// <summary>Whether the pixels at the aimed points are as they were when the judge saw them.</summary>
    bool Still(Aimed c) {
        if (c.Core is null) return true;
        List<GrayPicture> now = [.. c.Pts.Select(p => Core(p))];
        bool As(IReadOnlyList<GrayPicture> was) => was.Zip(now).All(x => !Moved(x.First, x.Second));
        return As(c.Core) || c.Bare is not null && As(c.Bare);
    }

    void CheckStill(Aimed c, string note) {
        if (!Still(c)) throw new ToolError(note);
    }

    /// <summary>Whether the judge passed this name at this spot before and the spot still looks the same (the same button clicked
    /// again): then it is not judged twice.</summary>
    protected internal bool Seen(JsonObject a, Aimed c) {
        var p = c.Pts[0];
        foreach (var (name, at, frame, core) in aimed.AsEnumerable().Reverse())
            if (name == Str(a["name"]) && frame == c.Frame && Math.Abs(at.X - p.X) <= AimCore && Math.Abs(at.Y - p.Y) <= AimCore)
                return !Moved(core, Core(at));
        return false;
    }

    /// <summary>Remembers a click the judge passed (see Seen).</summary>
    void Passed(JsonObject a, Aimed c) {
        if (Str(a["do"]) == "click_at" && c.Core is not null) aimed.Add((Str(a["name"])!, c.Pts[0], c.Frame, c.Core[0]));
    }

    /// <summary>The pictures for the judge (see Marked), taken before the pointer goes to the first point: there the app may draw
    /// the brush or eraser over what is aimed at. What shows only under the pointer is in c.After.</summary>
    protected internal (Marking Whole, Marking Close) Aim(JsonObject a, Aimed c) {
        var before = Snap(true);
        D.Hover(c.Pts[0].X, c.Pts[0].Y);
        Sleep(Pace.AimWaitS);
        Compare(c, before, Snap(true), Snap(true));   // a frame takes 65-95 ms: gap enough to tell motion
        return Marked(a, c, before);
    }

    /// <summary>Sets c.Core and c.Bare, the points as they are with the pointer there and without, to compare before the action,
    /// unless they differ between was and frame (they keep changing); and c.After, frame if the points differ from before.</summary>
    protected internal void Compare(Aimed c, (Picture Image, Rect At) before, (Picture Image, Rect At) was, (Picture Image, Rect At) frame) {
        List<GrayPicture> Cores((Picture Image, Rect At) f) => [.. c.Pts.Select(p => Core(p, f))];
        List<GrayPicture> first = Cores(before), then = Cores(was), now = Cores(frame);
        static bool Differ(List<GrayPicture> one, List<GrayPicture> two) => one.Zip(two).Any(x => Moved(x.First, x.Second));
        bool moving = Differ(then, now);
        (c.Core, c.Bare, c.Row) = moving ? (null, null, null) : (now, first, Row(c.Pts[0], before));
        if (moving) c.Note = Lang.Of("。点位处画面一直在变，没核对之前有没有变", ". What is at the point keeps changing, so it was not checked for changes beforehand");
        c.After = Differ(first, now) ? frame : null;
    }

    /// <summary>The whole window and a close-up out of frame, both marked at the point (a drag: both ends and the line).</summary>
    protected internal (Marking Whole, Marking Close) Marked(JsonObject a, Aimed c, (Picture Image, Rect At) frame) {
        var pts = c.Pts;
        var (shown, size) = Pic(Int(a["img"]));
        double per = (double)(shown.Right - shown.Left) / size.Width;   // screen pixels per pixel of the picture the point was read off
        var (img, at) = frame;
        // A click's close-up is never scaled down (at most 512); a long drag's may be, the whole window shows the rest.
        int half = Math.Min(Math.Max(MinZoom / 2, (int)Math.Round(AimHalf * per)), S.Detail["low"] / 2);
        var part = new Rect(Math.Max(at.Left, pts.Min(p => p.X) - half), Math.Max(at.Top, pts.Min(p => p.Y) - half),
            Math.Min(at.Right, pts.Max(p => p.X) + half), Math.Min(at.Bottom, pts.Max(p => p.Y) + half));
        Spot[] ends = [.. pts.Select(p => new Spot(p.X - at.Left, p.Y - at.Top))];
        // A drag's whole window goes at mid: at low its crosses cover the grid line next to a point near a cell's edge,
        // and replayed judgements went from 14 to 21 right in 24 (5 false rejections fewer, every wrong drag still caught).
        var whole = Drawn(img, pts.Count > 1 ? "mid" : "low", ends, at);
        // What the task's model gets if this is rejected: at low it read the next point off as if it were a mid picture.
        c.Shown ??= (img, at, ends);
        return (whole, Drawn(Part(img, at, part), "low", [.. pts.Select(p => new Spot(p.X - part.Left, p.Y - part.Top))], part));
    }

    Marking Drawn(Picture img, string detail, IReadOnlyList<Spot> ends, Rect at) {
        var (image, uri) = Scaled(img, detail, ends[0], ends.Count > 1 ? ends[1] : null);
        return new(image, uri, at);
    }

    // ---------- the judge ----------

    /// <summary>Whether to go ahead, and what to add to the result or why not: a model that has not seen the task says what the
    /// cross is on. Rejected, and the pointer changed the spot: judged once more as it is now, a match of either will do. When it is
    /// not what the click names, the first pictures go to the task's model with what was found.</summary>
    /// <param name="asked">Already on its way.</param>
    async Task<(bool Go, string Note)> AimJudged(JsonObject a, Aimed c, (Marking Whole, Marking Close) shot, Task<(string? On, bool? Match)>? asked = null) {
        var (on, match) = await (asked ?? AskJudge(a, shot));
        if (match != true) (c.Bare, c.Row) = (null, null);
        if (match == false && c.After is { } after) {
            var again = await AskJudge(a, await On(() => Marked(a, c, after)));
            if (again.Match == true) (on, match) = again;
        }
        return Judgement(a, c, shot.Close, on, match);
    }

    /// <summary>What the cross is on, and whether that is what the action names; null, null when the reply makes no sense.</summary>
    async Task<(string? On, bool? Match)> AskJudge(JsonObject a, (Marking Whole, Marking Close) shot) {
        bool drag = Str(a["do"]) == "drag";
        string ask = drag ? OfficeText.AimDragAsk : OfficeText.AimAsk, name = (drag ? OfficeText.AimDragName : OfficeText.AimName).Replace("{name}", Str(a["name"]));
        var reply = await Judge!([Told(ask, [shot.Whole.Uri, shot.Close.Uri], name)], "off");
        var said = new JsonObject { ["name"] = Str(a["name"]), ["kind"] = Str(a["do"]), ["on"] = null, ["match"] = null, ["usage"] = reply.Usage?.DeepClone() };
        try {
            var got = Inner(reply.Raw);
            string on;
            if (drag) {
                string from = Left.Str(Need(got, "from")), to = Left.Str(Need(got, "to"));
                on = Lang.Of($"起点落在{from}，终点落在{to}", $"the start is on {from}, the end is on {to}");
            } else {
                string at = Left.Str(Need(got, "on"));
                on = Lang.Of($"十字落在{at}", $"the cross is on {at}");
            }
            bool match = Need(got, "match")?.GetValueKind() == JsonValueKind.True;
            (said["on"], said["match"], said["ms"]) = (on, match, reply.Ms);
            return (on, match);
        } catch (Exception e) when (e is JsonException or KeyNotFoundException) {
            return (null, null);
        } finally {
            Record(said);
        }
    }

    (bool Go, string Note) Judgement(JsonObject a, Aimed c, Marking close, string? on, bool? match) {
        bool drag = Str(a["do"]) == "drag";
        var (verb, check) = drag ? ("拖动", "拖前核对") : ("点击", "点前核对");
        if (match is null) return (true, Lang.Of($"。{check}没做成，照原样{verb}了", drag ? ". The check before the drag could not be made, dragged as it was" : ". The check before the click could not be made, clicked as it was"));
        if (match == true) return (true, Lang.Of($"。{check}：{on}", $". Check before the {(drag ? "drag" : "click")}: {on}"));
        var (img, at, ends) = c.Shown!.Value;
        int n1 = Hold(Drawn(img, "mid", ends, at)).Number, n2 = Hold(close).Number;
        if (Lang.En)
            return (false, $"Not {(drag ? "dragged" : "clicked")}: the check before the {(drag ? "drag" : "click")} found that {on}, not “{Str(a["name"])}”. Attached: picture {n1} (the whole window) and picture {n2} "
                + (drag ? "(the area of the drag, enlarged); the start, the end and the line are where you were about to drag. Drag again with other coordinates"
                    : "(around the point, enlarged); the cross is where you were about to click. Click again with other coordinates")
                + "; if the check got it wrong, make name more specific and try again");
        string where = drag ? "起点、终点和路线是刚才要拖的位置" : "十字是刚才要点的位置";
        return (false, $"没有{verb}：{check}认为{on}，不是“{Str(a["name"])}”。附图 {n1}（整个窗口）和图 {n2}"
            + $"（{(drag ? "拖动范围" : "点位附近")}放大），{where}。换坐标再{verb[..1]}；核对看错了的话，把 name 写得更具体再试");
    }

    /// <summary>Sends the judge's fixed words once as text: requests with pictures are read from the cache but do not write their
    /// text to it (measured on DeepSeek), so without this no judge call ever hits.</summary>
    public static async Task Prime(Judge model) {
        foreach (string ask in (string[])[OfficeText.AimAsk, OfficeText.AimDragAsk, Until.Ask])
            await model([new() { ["role"] = "user", ["content"] = ask }], "off");
    }

    // ---------- several steps in one reply ----------

    /// <summary>Before a list of steps: notes the frame and the windows, and sets the judge on every step by picture at once. Each
    /// step then waits only for its own judge, so the first may go while the later ones are still judged. The steps are told apart
    /// by reference: hand the same objects to Act().</summary>
    public override async Task Begin(IReadOnlyList<JsonObject> steps) {
        Batch = true;
        Known = [.. await On(Windows.All)];
        if (Vision && (Sparse || steps.Any(a => Truthy(CheckOf(a))))) await Do(() => WatchNow(Sparse));
        if (!Pace.Aim || Judge is null) return;
        foreach (var (a, c, shot) in await On(() => AimAll(steps)))
            ready[a] = new(c, shot, shot is { } marked ? Track(() => AskJudge(a, marked)) : null, a == steps[0]);
    }

    public override void Finish() {
        Batch = false;
        ready.Clear();
    }

    /// <summary>The steps by picture, all out of one frame, taken with the pointer at the first step's point if that is one of
    /// them; the judge sees the frame before that (see Aim). Shot null: this one needs no judge. A step that cannot be placed is
    /// left out: it says why at its turn.</summary>
    protected internal List<(JsonObject Step, Aimed C, (Marking Whole, Marking Close)? Shot)> AimAll(IReadOnlyList<JsonObject> steps) {
        var placed = new List<(JsonObject Step, Aimed C)>();
        foreach (var a in steps)
            try {
                string? verb = Str(a["do"]);
                if (verb == "click_at" && ValidVision(a) && Inside(Pic(Int(a["img"])).Size, PointOf(a))) {
                    if (WhereNow(a).C is { } c) placed.Add((a, c));
                } else if (verb == "drag" && ValidPointer(a, Vision)) {
                    placed.Add((a, new() { Pts = Spots(a), Frame = D.FrameRect() }));
                }
            } catch (ToolError) { }
        if (placed.Count == 0) return [];
        var before = Snap(true);
        if (placed[0].Step == steps[0]) {
            var p = placed[0].C.Pts[0];
            D.Hover(p.X, p.Y);
            Sleep(Pace.AimWaitS);
        }
        var was = Snap(true);
        var frame = Snap(true);
        var all = new List<(JsonObject, Aimed, (Marking, Marking)?)>();
        foreach (var (a, c) in placed) {
            Compare(c, before, was, frame);
            bool judge = !(CloseUp(Int(a["img"])) || Str(a["do"]) == "click_at" && Seen(a, c));
            if (!judge) (c.Bare, c.Row) = (null, null);
            all.Add((a, c, judge ? Marked(a, c, before) : null));
        }
        return all;
    }

    /// <summary>Waits for the judge set on this step by Begin(). null: go ahead; else why not. When an earlier step changed the spot
    /// (a button that lit up), it is judged once more as it is now.</summary>
    async Task<string?> JudgedAhead(JsonObject a, Ahead ahead) {
        var c = ahead.C;
        if (D.FrameRect() != c.Frame) return Lang.Of("前面的步骤之后窗口移动过或改了大小，坐标对不上了，未执行。先用 look 重新截图", "The window was moved or resized after the earlier steps, so the coordinates no longer fit, not done. Take a new screenshot with look first");
        if (ahead.Asked is not null) {
            var (go, note) = await AimJudged(a, c, ahead.Shot!.Value, ahead.Asked);
            if (!go) return note;
            c.Note = note + c.Note;
            Passed(a, c);
        }
        if (ahead.First || await On(() => Still(c))) return null;
        if (!await On(() => Rest(c))) return Lang.Of("前面的步骤之后这里的画面一直在变，未执行。先 look 看清现在的样子", "What is here has kept changing since the earlier steps, not done. First look to see how it is now");
        c.Note = "";
        var (now, why) = await AimJudged(a, c, await On(() => Aim(a, c)));
        if (!now) return why;
        c.Note = why + c.Note;
        Passed(a, c);
        return null;
    }

    /// <summary>Waits a moment for the pixels at the aimed points to stop changing; whether they did.</summary>
    protected internal bool Rest(Aimed c) {
        List<GrayPicture>? last = null;
        for (int i = 0; i < 8; i++) {   // each look at the window takes 65-95 ms
            var frame = Snap(true);
            List<GrayPicture> now = [.. c.Pts.Select(p => Core(p, frame))];
            if (last is not null && !last.Zip(now).Any(x => Moved(x.First, x.Second))) return true;
            last = now;
        }
        return false;
    }

    /// <summary>Why the steps left must not go on when a window that was not there before has taken the focus: they would go into
    /// it. The app's own drop-down lists and menus do not count.</summary>
    public override async Task<string?> Intruder() {
        nint h = await On(Windows.Foreground);
        if (h == 0 || Known.Contains(h) || Windows.PidOf(h) == Windows.PidOf(D.Hwnd) && Windows.Flyout(h)) return null;
        return Lang.Of($"弹出了新窗口“{TitleOf(h)}”", $"a new window “{TitleOf(h)}” came up");
    }
}
