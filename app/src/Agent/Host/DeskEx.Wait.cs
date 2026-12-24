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
        if (!Inside(size, box)) throw new ToolError($"box 超出图 {PyJson.Write(a["img"])}（宽 {size.Width} 高 {size.Height} 像素）");
        var (l, t, r, b) = S.ToScreen(at, size, box);
        var area = new Rect(Math.Max(0, l - now.At.Left), Math.Max(0, t - now.At.Top), Math.Min(w, r - now.At.Left), Math.Min(h, b - now.At.Top));
        if (area.Right <= area.Left || area.Bottom <= area.Top) throw new ToolError("这块区域不在窗口里");
        return (e.Frame, area, false);
    }

    /// <summary>The wait action with a condition.</summary>
    /// <param name="stopped">Tells that the user cut in.</param>
    public override async Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) {
        string? wrong = !Vision ? "这里看不了画面，等不了条件" : Until.Problem(a);
        if (wrong is null && a["box"] is not null && !(ValidBox(a["box"]) && IsInt(a["img"]))) wrong = "box 写 [x1,y1,x2,y2]，并用 img 写明是哪张图";
        if (wrong is null && Str(a["until"]) == "ask" && Judge is null) wrong = "没有核对模型，换成别的条件";
        if (wrong is not null) return new(false, "动作格式不对：" + wrong, null);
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
        return new(true, await Woke(a, w, end), end);
    }

    /// <summary>What the wait came to, with the picture as it is now, and as it was if the model never got one.</summary>
    async Task<string> Woke(JsonObject a, Waiting w, string end) {
        string kind = Str(a["until"])!, took = $"用时 {PyText.Fixed(w.Took, 0)} 秒";
        string text = kind is "text" or "gone" ? string.Join("”“", w.Found.Count > 0 ? w.Found : Until.Words(a)) : "";
        string note = kind switch {
            "change" => "画面变了，已经停住",
            "text" => $"“{text}”出现了",
            "gone" => $"“{text}”不见了",
            "ask" => $"“{Str(a["ask"])}”核对为是：{w.Basis}",
            _ => "焦点已经离开密码框",
        };
        note = end switch {
            "met" => $"等到了，{took}：{note}",
            "already" => $"不用等，现在就是：{(kind == "gone" ? $"没有“{text}”" : note)}",
            "moving" => $"画面变了，但一直没停住（可能是动画），{took}：缩小 box 避开它，或换个条件",
            "stalled" => $"没等到，{took}：画面动过，但已经停住 {PyText.Fixed(Pace.StallS, 0)} 秒，“{text}”还没出现或消失，可能是别的结局",
            "window" => $"没等到，{took}：这个软件弹出了新窗口",
            "closed" => $"没等到，{took}：窗口关了",
            "resized" => $"没等到，{took}：窗口大小变了，原来的位置对不上了",
            "unclear" => $"没等到，{took}：核对模型几次都看不清，换个问法、换个区域，或自己看图",
            "blind" => "没等到：本地文字识别用不了，换成别的条件",
            "timeout" => $"没等到，等满了 {PyText.Fixed(w.Took, 0)} 秒",
            "stopped" => $"没等到，等了 {PyText.Fixed(w.Took, 0)} 秒",
            _ => throw new KeyNotFoundException(end),
        };
        if (end is "stopped" or "closed") return note;
        if (end is "window" or "resized") {   // the window itself is not what it was: show all of it
            WantShot = "mid";
            return $"{note}。附图 {Pics.Count + 1}（窗口，mid）";
        }
        if (w.Frame is not var (img, at)) return note + "，窗口一直是最小化的，看不到";
        var area = w.Area;
        Guard = area with { Top = area.Top + w.Title };
        var spot = new Rect(at.Left + area.Left, at.Top + area.Top, at.Left + area.Right, at.Top + area.Bottom);
        string where = w.Whole ? "窗口" : "盯的区域";
        var old = Eyed!.Frame.Image;
        int? shown = Eyed.Shown.Where(p => p.Key is var (x0, y0, x1, y1) && x0 <= area.Left && y0 <= area.Top && area.Right <= x1 && area.Bottom <= y1
            && !Folded.Contains(p.Value)).Select(p => (int?)p.Value).FirstOrDefault();
        var now = Part(img, default, area);
        bool compare = kind is "change" or "ask" && Until.Differ(w.Base, w.Body(now));
        if (compare && shown is null) {
            shown = (await On(() => Keep(w.Before, spot))).Number;
            note += $"。附图 {shown}（{where}，等之前的样子）";
        }
        int n = (await On(() => Keep(now, spot))).Number;
        note += $"。附图 {n}（{where}，现在的样子）" + (compare ? $"，和图 {shown} 比" : "");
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
            return (img.Width, img.Height) != (was.Width, was.Height) || Until.Differ(Gray(Part(was, default, box)), Gray(Part(img, default, box)));
        });
        if (moved) WantShot = "mid";
        return moved;
    }
}
