using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

// Confirmations, what shows while the model still writes it, marks, and our windows out of the way of the mouse.
public sealed partial class Host {
    /// <summary>host.card: a confirmation as the interface shows it, still without its id.</summary>
    public static JsonObject CardOf(Card card) {
        var c = new JsonObject { ["kind"] = card.Kind, ["title"] = card.Title, ["object"] = card.About, ["yes"] = card.Yes ?? Lang.Of("同意", "Allow"), ["no"] = Lang.Of("不同意", "Don't allow") };
        if (!string.IsNullOrEmpty(card.Detail)) c["detail"] = card.Detail;
        if (!string.IsNullOrEmpty(card.Also)) c["also"] = card.Also;
        if (card.Setting is not null) c["setting"] = card.Setting;
        if (!string.IsNullOrEmpty(card.Why)) c["why"] = card.Why;
        return c;
    }

    /// <param name="does">What it does, in a sentence. The code is folded away then: few would read it.</param>
    public static Card CommandCard(string command, string cwd, string why = "", string does = "") => does != "" && why != ""
        ? new("action", Lang.Of("运行这条命令？", "Run this command?"), does, $"{Fenced(command)}\n\n{Lang.Of("在这个文件夹里运行：", "Runs in this folder: ")}\n{Fenced(cwd, "text")}", Why: why)
        : new("action", Lang.Of("运行这条命令？", "Run this command?"), cwd, Fenced(command) + (why != "" ? "\n\n" + WhyAsked(why) : ""));

    internal static string WhyAsked(string why) => Lang.Of("**为什么问你**：", "**Why you are asked**: ") + why;

    /// <summary>A command where Markdown is shown.</summary>
    internal static string Fenced(string command, string kind = "powershell") {
        string fence = "```";
        while (command.Contains(fence)) fence += "`";   // nothing in the command may end the block it is shown in
        return $"{fence}{kind}\n{command}\n{fence}";
    }

    void Decide(string? ident, Answer yes) {
        if (Confirms.Count == 0 || Text(Confirms[0].Card["id"]) != ident) return;
        var (c, answer, job) = Confirms[0];
        Confirms.RemoveAt(0);
        Decided++;
        string title = Text(c["title"])!, about = Text(c["object"]) ?? "";
        Put(job is null ? Conversation : job.Value.Conversation, new() { ["kind"] = "confirm", ["text"] = about != "" ? Lang.Of($"{title}（{about}）", $"{title} ({about})") : title, ["yes"] = yes != Answer.No });
        ShowConfirms();
        answer.SetResult(yes);
        if (job is not null || Asking()) return;
        string? held = Text(Status["held"]);
        Patch(("phase", "working"), ("held", null));
        if (!string.IsNullOrEmpty(held)) Session?.Say(held, HeldVoice);
    }

    void ShowConfirms() {
        Asks();
        if (Confirms.Count == 0) Decided = 0;
        var shown = new JsonArray();
        foreach (var c in Confirms) shown.Add(c.Card.DeepClone());
        if (Confirms.Count == 0 && Draft is not null) shown.Add(Draft.DeepClone());
        Send(new() { ["type"] = "confirms", ["confirms"] = shown, ["done"] = Decided });
    }

    /// <summary>The reply being written so far. What it will ask the user about is shown at once.</summary>
    void Drafted(Signal over, TaskExecutor ex, string raw) {
        if (!Live(over) || Confirms.Count > 0 || !ex.HasPreview) return;
        var a = Drafts.Written(raw);
        if (a is null || Text(a["do"]) == "run" && Reviewing()) return;   // it may turn out not to be asked about
        Card? what;
        try {
            what = Text(a["do"]) == "run" && a.ContainsKey("command") ? CommandCard(Text(a["command"])!, Text(a["cwd"]) ?? "") : ex.Preview(a);
        } catch (Exception e) when (FileErrors.Any(e) || e is ToolError or ArgumentException) {   // no such path can be; the action itself will say so
            return;
        }
        if (what is null) return;
        var c = CardOf(what);
        c["id"] = Draft is null ? NextId("c") : Text(Draft["id"]);
        c["draft"] = true;
        if (HostText.Same(c, Draft)) return;
        Draft = c;
        ShowConfirms();
    }

    /// <summary>The reply being written so far. What it tells the user is shown at once, where the whole of it will be.</summary>
    void Told(Signal over, TaskExecutor ex, string raw) {
        if (!Live(over) || !ex.HasSpot) return;
        if (Drafts.Said(raw) is not { } m) return;
        string text = Text(m["text"])!;
        if (LastTold.StartsWith(PyText.Strip(text), StringComparison.Ordinal)) return;   // the fast layer may say the same again
        if (Telling is null) {
            IReadOnlyList<Rect>? rects;
            try {
                rects = ex.Spot(m);
            } catch (Exception e) when (e is ToolError or ArgumentException or FormatException or OverflowException or InvalidCastException or InvalidOperationException or NullReferenceException) {
                rects = null;   // written in a way only the whole of it can be judged by
            }
            Telling = new(rects, rects is { Count: > 0 } ? NextId("m") : null);
            if (Telling.Id is not null) Send(new() { ["type"] = "mark.clear" });
        }
        var t = Telling;
        if (text == t.Text) return;
        t.Text = text;
        if (t.Rects is { Count: > 0 }) {
            var mark = new JsonObject { ["id"] = t.Id, ["text"] = HostText.Plain(text, half: true), ["draft"] = true };
            var (key, place) = HostText.Where(t.Rects);
            mark[key] = place;
            Send(new() { ["type"] = "mark", ["mark"] = mark });
        } else if (t.Rects is not null) {
            Patch(("reply", text), ("writing", true));
        }
    }

    /// <summary>Nothing came of it.</summary>
    void Undraft() {
        if (Draft is not null) {
            Draft = null;
            ShowConfirms();
        }
        Untell();
    }

    void Untell(Telling? then = null) {
        var t = Telling;
        Telling = then;
        if (t?.Id is not null) Send(new() { ["type"] = "mark.clear", ["id"] = t.Id });
        if (True(Status["writing"])) Patch(("reply", null), ("writing", null));
    }

    /// <summary>Takes back the questions of jobs that ended.</summary>
    public void Withdraw(Func<(string Conversation, string Id), bool> which) => Refuse(Confirms.FindAll(c => c.Job is { } job && which(job)));

    void Refuse(List<Question> gone) {
        if (gone.Count == 0) return;
        Confirms = [.. Confirms.Where(c => !gone.Contains(c))];
        foreach (var c in gone) c.Answer.SetResult(Answer.No);
        ShowConfirms();
    }

    /// <summary>host.wonder, see Ui.Allow(). job: the conversation and id of the one in the background that asks, not bound to a task.</summary>
    /// <param name="card">As from CardOf(). It gets its id here.</param>
    public void Wonder(Signal? over, JsonObject card, TaskCompletionSource<Answer> answer, (string Conversation, string Id)? job = null) {
        if (job is not null) {
            card["id"] = NextId("c");
        } else {
            if (!Live(over)) {
                answer.SetResult(Answer.No);
                return;
            }
            var draft = Draft;
            Draft = null;
            card["id"] = draft is not null && Text(draft["title"]) == Text(card["title"]) ? Text(draft["id"]) : NextId("c");   // the same card goes on
        }
        Confirms.Add(new(card, answer, job));
        ShowConfirms();
        if (job is null) Patch(("phase", "asking"));
        Toast("needed", Lang.Of("需要你确认", "Needs your OK"), Text(card["title"])!);
    }

    /// <param name="mark">Still without its id.</param>
    internal void Draw(JsonObject mark) {
        var t = Telling;
        Telling = null;
        if (t?.Id is null) Send(new() { ["type"] = "mark.clear" });
        mark["id"] = t?.Id ?? NextId("m");   // the same bubble goes on
        Send(new() { ["type"] = "mark", ["mark"] = mark });
    }

    // ---------- our windows out of the way of the mouse ----------

    /// <summary>See Ui.Way().</summary>
    internal void ClearWay(Signal over, IReadOnlyList<Spot> points, TaskCompletionSource<bool> answer) =>
        AskWay(over, "way", answer, new JsonArray([.. points.Select(p => new JsonArray(p.X, p.Y))]));

    internal void AskWay(Signal over, string type, TaskCompletionSource<bool> answer, JsonArray? path = null) {
        if (!Live(over)) {
            answer.SetResult(false);
            return;
        }
        string ident = NextId("w");
        Ways[ident] = answer;
        var m = new JsonObject { ["type"] = type, ["id"] = ident };
        if (path is not null) m["path"] = path;
        Send(m);
    }

    void WayDone(string ident) => Send(new() { ["type"] = "way.done", ["id"] = ident });

    void WayClear(string ident, bool ok) {
        if (Ways.TryGetValue(ident, out var answer)) answer.TrySetResult(ok);
        else if (ok) WayDone(ident);   // too late: nobody waits for it any more
    }

    /// <summary>See Ui.Back(). After a hover our windows stay away until the next click there: a window coming back under the
    /// pointer would end the hover, and the click aimed at what it showed would be refused as changed.</summary>
    internal void LeaveWay(Task<bool> way, bool stay) {
        if (Ways.FirstOrDefault(w => w.Value.Task == way).Key is not { } ident) return;
        Ways.Remove(ident);
        if (!way.IsCompleted || !way.Result) return;
        EndStay();
        if (stay && Text(Status["phase"]) == "working") Kept = (ident, Loop.Later(StayS, EndStay));
        else WayDone(ident);
    }

    /// <summary>See Ui.Seen().</summary>
    internal void EndShot(Task<bool> way) {
        if (Ways.FirstOrDefault(w => w.Value.Task == way).Key is not { } ident) return;
        Ways.Remove(ident);
        if (way.IsCompleted && way.Result) WayDone(ident);
    }

    void EndStay() {
        if (Kept is not var (ident, timer)) return;
        Kept = null;
        timer.Dispose();
        WayDone(ident);
    }
}
