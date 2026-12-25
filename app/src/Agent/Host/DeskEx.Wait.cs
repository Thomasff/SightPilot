using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;
using S = SightPilot.Agent.Host.Shots;
using Waiting = SightPilot.Agent.Host.Watch;

namespace SightPilot.Agent.Host;

/// <summary>Waiting for something to happen, see Watch.</summary>
public partial class DeskEx {
    public override bool HasWaits => true;

    /// <summary>The frame to compare against, the box watched in the window's own pixels, and whether that is all of it.</summary>
    protected internal ((Picture Image, Rect At) Frame, Rect Area, bool Whole) BeginWait(JsonObject a) {
        var now = Snap();
        int w = now.Image.Width, h = now.Image.Height;
        if (Eyed is not { } e || e.Hwnd != D.Hwnd || (e.Frame.Image.Width, e.Frame.Image.Height) != (w, h)) Eyed = e = new(D.Hwnd, now);
        if (a["box"] is null) return (e.Frame, new(0, 0, w, h), true);
        var (at, size) = Pic(Int(a["img"]));
        var box = BoxOf(a["box"]);
        if (!Inside(size, box)) throw new ToolError(Lang.Of($"box 超出图 {PyJson.Write(a["img"])}（宽 {size.Width} 高 {size.Height} 像素）", $"box is outside picture {PyJson.Write(a["img"])} ({size.Width} pixels wide, {size.Height} high)"));
        var (l, t, r, b) = S.ToScreen(at, size, box);
        var area = new Rect(Math.Max(0, l - now.At.Left), Math.Max(0, t - now.At.Top), Math.Min(w, r - now.At.Left), Math.Min(h, b - now.At.Top));
        if (area.Right <= area.Left || area.Bottom <= area.Top) throw new ToolError(Lang.Of("这块区域不在窗口里", "This area is not in the window"));
        return (e.Frame, area, false);
    }

    /// <summary>The wait action with a condition.</summary>
    /// <param name="stopped">Tells that the user cut in.</param>
    public override async Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) {
        string? wrong = !Vision ? Lang.Of("这里看不了画面，等不了条件", "the screen cannot be seen here, so no condition can be waited for") : Until.Problem(a);
        if (wrong is null && a["box"] is not null && !(ValidBox(a["box"]) && IsInt(a["img"]))) wrong = Lang.Of("box 写 [x1,y1,x2,y2]，并用 img 写明是哪张图", "write box as [x1,y1,x2,y2], and say with img which picture it is on");
        if (wrong is null && Str(a["until"]) == "ask" && Judge is null) wrong = Lang.Of("没有核对模型，换成别的条件", "there is no model to check with, use another condition");
        if (wrong is not null) return new(false, Lang.Of("动作格式不对：", "Wrong action format: ") + wrong, null);
        (Picture, Rect) before;
        Rect area;
        bool whole;
        try {
            (before, area, whole) = await On(() => BeginWait(a));
        } catch (ToolError e) {
            return new(false, e.Message, null);
        }
        int title = whole ? await On(D.TitleHeight) : 0;
        var w = new Waiting(this, a, before, area, whole, stopped, Math.Min(Math.Max(0, title), area.Bottom - 1));
        string end = await w.Run();
        string note = await Woke(a, w, end);
        if (Handled?.Invoke() == true) Passing.Forget();   // they clicked after the last look
        return new(true, note, end);
    }

    /// <summary>What the wait came to, with the picture as it is now, and as it was if the model never got one.</summary>
    async Task<string> Woke(JsonObject a, Waiting w, string end) {
        string kind = Str(a["until"])!, seconds = PyText.Fixed(w.Took, 0), took = Lang.Of($"用时 {seconds} 秒", $"after {seconds} s"), still = PyText.Fixed(Pace.StallS, 0);
        string text = kind is "text" or "gone" ? string.Join(Lang.Of("”“", "”, “"), w.Found.Count > 0 ? w.Found : Until.Words(a)) : "";
        string note = kind switch {
            "change" => Lang.Of("画面变了，已经停住", "the screen changed and has come to rest"),
            "text" => Lang.Of($"“{text}”出现了", $"“{text}” has appeared"),
            "gone" => Lang.Of($"“{text}”不见了", $"“{text}” is gone"),
            "ask" => Lang.Of($"“{Str(a["ask"])}”核对为是：{w.Basis}", $"“{Str(a["ask"])}” was checked, the answer is yes: {w.Basis}"),
            _ => Lang.Of("焦点已经离开密码框", "the focus has left the password field"),
        };
        note = end switch {
            "met" => Lang.Of($"等到了，{took}：{note}", $"It happened, {took}: {note}"),
            "already" => Lang.Of($"不用等，现在就是：{(kind == "gone" ? $"没有“{text}”" : note)}", $"No need to wait, it is so already: {(kind == "gone" ? $"there is no “{text}”" : note)}"),
            "moving" => Lang.Of($"画面变了，但一直没停住（可能是动画），{took}：缩小 box 避开它，或换个条件", $"The screen changed but never came to rest (perhaps an animation), {took}: make box smaller to keep clear of it, or use another condition"),
            "stalled" => Lang.Of($"没等到，{took}：画面动过，但已经停住 {still} 秒，“{text}”还没出现或消失，可能是别的结局", $"It did not happen, {took}: the screen moved but has been at rest for {still} s, and “{text}” has not appeared or gone; it may have ended another way"),
            "window" => Lang.Of($"没等到，{took}：这个软件弹出了新窗口", $"It did not happen, {took}: the app opened a new window"),
            "closed" => Lang.Of($"没等到，{took}：窗口关了", $"It did not happen, {took}: the window was closed"),
            "resized" => Lang.Of($"没等到，{took}：窗口大小变了，原来的位置对不上了", $"It did not happen, {took}: the size of the window changed, so the old positions no longer fit"),
            "unclear" => Lang.Of($"没等到，{took}：核对模型几次都看不清，换个问法、换个区域，或自己看图", $"It did not happen, {took}: the model that checks could not tell several times; ask in another way, use another area, or look at the picture yourself"),
            "blind" => Lang.Of("没等到：本地文字识别用不了，换成别的条件", "It did not happen: local text recognition does not work, use another condition"),
            "timeout" => Lang.Of($"没等到，等满了 {seconds} 秒", $"It did not happen, waited the full {seconds} s"),
            "stopped" => Lang.Of($"没等到，等了 {seconds} 秒", $"It did not happen, waited {seconds} s"),
            _ => throw new KeyNotFoundException(end),
        };
        if (end is "stopped" or "closed") return note;
        if (end is "window" or "resized") {   // the window itself is not what it was: show all of it
            WantShot = "mid";
            return Lang.Of($"{note}。附图 {Pics.Count + 1}（窗口，mid）", $"{note}. Attached: picture {Pics.Count + 1} (window, mid)");
        }
        if (w.Frame is not var (img, at)) return note + Lang.Of("，窗口一直是最小化的，看不到", "; the window was minimized all along, so nothing could be seen");
        var area = w.Area;
        Guard = area with { Top = area.Top + w.Title };
        var spot = new Rect(at.Left + area.Left, at.Top + area.Top, at.Left + area.Right, at.Top + area.Bottom);
        string where = Lang.Of(w.Whole ? "窗口" : "盯的区域", w.Whole ? "window" : "the area watched");
        var old = Eyed!.Frame.Image;
        int? shown = Eyed.Shown.Where(p => p.Key is var (x0, y0, x1, y1) && x0 <= area.Left && y0 <= area.Top && area.Right <= x1 && area.Bottom <= y1
            && !Folded.Contains(p.Value)).Select(p => (int?)p.Value).FirstOrDefault();
        var now = Part(img, default, area);
        bool compare = kind is "change" or "ask" && Until.Differ(w.Base, w.Body(now));
        if (compare && shown is null) {
            shown = (await On(() => Keep(w.Before, spot))).Number;
            note += Lang.Of($"。附图 {shown}（{where}，等之前的样子）", $". Attached: picture {shown} ({where}, as it was before the wait)");
        }
        int n = (await On(() => Keep(now, spot))).Number;
        note += Lang.Of($"。附图 {n}（{where}，现在的样子）", $". Attached: picture {n} ({where}, as it is now)") + (compare ? Lang.Of($"，和图 {shown} 比", $", compare it with picture {shown}") : "");
        var merged = new Picture(old.Width, old.Height, [.. old.Data]);   // outside the box the model has seen nothing new
        S.Paste(merged, now, area.Left, area.Top);
        Eyed = new(D.Hwnd, (merged, at), new() { [area] = n }, w.At);
        if (compare) {
            // The view tells the text where there is one, and the picture comes along: starting the reader takes 1.5 s.
            var told = new Watched { Hwnd = D.Hwnd, Tell = true, Before = Gray(old), Last = Gray(merged), Frame = (merged, at), On = n, Read = Sparse };
            note += await Task.Run(() => ChangesNow(told));
        }
        return note;
    }

    /// <summary>Whether what the last wait watched no longer looks as it was reported; the result then carries a picture.</summary>
    public override async Task<bool> Drifted() {
        bool moved = await On(() => {
            if (Guard is not { } box || Eyed is not { } e || e.Hwnd != D.Hwnd) return false;
            Picture img;
            try {
                img = Snap().Image;
            } catch (ToolError) {
                return true;
            }
            var was = e.Frame.Image;
            return (img.Width, img.Height) != (was.Width, was.Height) || Passing.Changed(Gray(Part(was, default, box)), Gray(Part(img, default, box)), null) is not null;
        });
        if (moved) WantShot = "mid";
        return moved;
    }
}
