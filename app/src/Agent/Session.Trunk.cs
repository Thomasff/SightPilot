using System.Text.Json.Nodes;

namespace SightPilot.Agent;

// Keeping the trunk short: folding old observations, and summing up.
public sealed partial class Session {
    // Append views: a window's view is written in full again when its changes since the last full one get hard to follow:
    // FullEvery changes, or changes as long as the view itself. A window left and come back to gets its view in full once
    // GapTokens of other content went by, less the more changes it had piled up before (see Screen()). Guesses.
    internal const int FullEvery = 10, GapTokens = 20000;
    /// <summary>A hard fold must free this share of the soft limit, so it cannot recur on every call (count aside).</summary>
    const double MinGain = 0.25;
    /// <summary>Prefix caches a fold breaks: the fast layer's (no thinking) and the slow layer's.</summary>
    const int Chains = 2;
    /// <summary>Model calls per plan step, roughly.</summary>
    const double CallsPerStep = 1.5;

    /// <summary>Tokens of these observations (view sizes are characters) and how many of them are pictures.</summary>
    (double Tokens, int Pictures) Cost(IReadOnlyCollection<Obs> obs) =>
        (Sum(obs.Select(o => o.Kind == "view" ? o.Size / pace.CharsPerToken : o.Size)), obs.Count(o => o.Kind == "pic"));

    /// <summary>sum(all), which there makes up for what is lost in rounding.</summary>
    static double Sum(IEnumerable<double> all) {
        double sum = 0, lost = 0;
        foreach (double x in all) {
            double next = sum + x;
            lost += Math.Abs(sum) >= Math.Abs(x) ? sum - next + x : x - next + sum;
            sum = next;
        }
        return sum + lost;
    }

    double Tokens(JsonObject m) => PyText.Len(TextOf(m)) / pace.CharsPerToken
        + (m["content"] is JsonArray parts ? parts.Skip(1).Sum(p => Replies.PictureTokens(UrlOf(p))) : 0);

    /// <summary>Whether folding pays for itself: kept, the R tokens it frees are sent again on each of the N calls still to come, at the
    /// cached price 1; folded, the S tokens kept after the earliest edit are sent once uncached on each of the Chains caches, at
    /// MissOverHit. Fold if N*R > Chains*(MissOverHit-1)*S. N counts only the steps of the current plan, as later instructions
    /// cannot be foreseen; the hard limit covers what that misses.</summary>
    bool Worth(List<Obs> fold, double saved) {
        int first = fold.Min(o => Trunk.FindIndex(m => m == o.Msg || JsonNode.DeepEquals(m, o.Msg)));
        double kept = Sum(Trunk.Skip(first).Select(Tokens)) - saved;
        double calls = CallsPerStep * Math.Max(0, (long)Plan - Step);
        bool ok = calls * saved > Chains * (pace.MissOverHit - 1) * kept;
        Emit("weighed", ("saved", Whole(saved)), ("kept", Whole(kept)), ("calls", calls), ("fold", ok));
        return ok;
    }

    /// <summary>Before a call: past the hard limit fold old observations; past the soft one, at a slow call, fold if that pays
    /// (Worth()). All in one edit, the only one ever made to earlier trunk messages.</summary>
    internal void Compact(bool slow) {
        var (tokens, pictures) = Cost([.. Obs.Where(o => !o.Folded)]);
        bool crowded = pictures > pace.PictureCount, hard = tokens > pace.HardTokens || crowded;
        if (!(hard || slow && tokens > pace.SoftTokens)) return;
        var recent = Obs.Select(o => o.Msg).Distinct().TakeLast(pace.Recent).ToHashSet();
        var latest = Obs.GroupBy(o => (o.Kind, o.Window)).Select(g => g.Last()).ToHashSet();
        var fold = Obs.Where(o => !o.Folded && !recent.Contains(o.Msg) && !latest.Contains(o)
            && !(o.Kind == "view" && (options.Views == "append" || !pace.FoldViews))).ToList();
        var gain = Cost(fold);
        if (fold.Count == 0) return;
        if (hard) {
            // A fold for the count frees pictures, all foldable ones at once, so it does not recur on the next call.
            if (gain.Tokens < MinGain * pace.SoftTokens && !(crowded && gain.Pictures > 0)) {
                if (!Over) {   // what must stay is itself too long: a summary's job, not a fold's
                    Over = true;
                    Emit("over_hard", ("tokens", Whole(tokens)), ("pictures", pictures));
                }
                return;
            }
        } else if (!Worth(fold, gain.Tokens)) {
            return;
        }
        Over = false;
        var own = new HashSet<JsonObject>();
        foreach (var o in fold) {
            var m = own.Contains(o.Msg!) ? o.Msg! : Copied(o.Msg!);
            own.Add(m);
            o.Folded = true;
            var parts = m["content"] as JsonArray;
            if (o.Kind == "pic") {   // a message may carry several pictures: drop this one
                string text = $"{TextOf(m)}\n" + Lang.Of($"（图 {o.N} 已折叠，要看就重新 look）", $"(picture {o.N} is folded; to see it, look again)");
                var left = parts?.Skip(1).Where(p => UrlOf(p) != o.Url).Select(p => p!.DeepClone()).ToList() ?? [];
                m["content"] = left.Count > 0 ? new JsonArray([TextPart(text), .. left]) : text;
                Ex.Fold(o.N);
                continue;
            }
            string note = Lang.En ? $"(View {o.N}{(o.Window != "" ? $", {o.Window}" : "")}, folded)" : $"（界面 {o.N}{(o.Window != "" ? $"，{o.Window}" : "")}，已折叠）", all = TextOf(m);
            int at = all.IndexOf(o.Block!, StringComparison.Ordinal);
            if (at >= 0) all = all[..at] + note + all[(at + o.Block!.Length)..];
            if (parts is not null) parts[0]!["text"] = all;
            else m["content"] = all;
        }
        Emit("folded", ("hard", hard), ("views", fold.Count(o => o.Kind == "view")), ("pictures", gain.Pictures), ("tokens", Whole(gain.Tokens)));
    }

    /// <summary>Puts a copy in the place of a message about to be changed: the call for a summary may still be reading the old one.</summary>
    JsonObject Copied(JsonObject m) {
        var copy = (JsonObject)m.DeepClone();
        Trunk[Trunk.IndexOf(m)] = copy;
        foreach (var o in Obs)
            if (o.Msg == m) o.Msg = copy;
        foreach (var s in Said)
            if (s.Message == m) s.Message = copy;
        if (Planned?.Message == m) Planned!.Message = copy;
        return copy;
    }

    // ---------- summing up ----------

    /// <summary>Tokens of the trunk: as counted by the service at the last call, plus what was written since (estimated).</summary>
    internal double Size() => Sized is { } s ? s.Tokens + Written - s.Written : Sum(Trunk.Select(Tokens));

    /// <summary>SumTokens and SumHard, or less with a model that takes less.</summary>
    internal (int Soft, int Hard) Sums() => Room is int room and not 0
        ? ((int)Math.Min(pace.SumTokens, Math.Floor(room / 2.0)), (int)Math.Min(pace.SumHard, Math.Floor(room * 6L / 10.0))) : (pace.SumTokens, pace.SumHard);

    /// <summary>The record of the conversation. Whoever sums it up sees to its length.</summary>
    string PastText() => Replies.PastText(past, options.SumPast is not null);

    /// <summary>Have the model sum up the trunk as it is now, in the background, if it has reached this size. The task goes on with the
    /// trunk as it was; Tidy() puts the summary in place between two calls.</summary>
    internal void Summarize(double least = 0) {
        double size = Size();
        if (Summary is not null || size < Math.Max(least, SumAfter)) return;
        StageOver = false;
        long start = Ms();
        int n = Trunk.Count;
        var cancel = summaryCancel = new();
        Summary = (Write(), n);
        Emit("summarizing", ("tokens", Whole(size)));

        async Task<(Reply, long)> Write() {
            await Task.Yield();
            cancel.Token.ThrowIfCancellationRequested();
            var record = options.SumPast?.Invoke(cancel.Token);
            Reply reply;
            try {   // no thinking: that shares the cache of the fast layer, the longest one
                reply = await model([.. Trunk.Take(n), Message("user", SummaryTail)], "off", null, cancel.Token);
            } catch (Exception e) when (!cancel.IsCancellationRequested) {
                reply = new(Finish: e.GetType().Name);
            }
            try {
                if (record is not null) past = await record;
            } catch (Exception) when (!cancel.IsCancellationRequested) { }   // it stays as it was
            return (reply, Ms() - start);
        }
    }

    static long Used(JsonObject? usage) => Count(usage, "prompt_tokens") + Count(usage, "completion_tokens");

    static long Count(JsonObject? usage, string key) => usage is not null && usage.TryGetPropertyValue(key, out var n)
        ? (long)Replies.Number(n ?? throw new InvalidOperationException("no " + key)) : 0;

    /// <summary>Between two calls: put a finished summary in place, or start one. Whether one took the place of what it covers.</summary>
    internal bool Tidy() {
        bool put = false;
        if (Summary is { Task.IsCompleted: true } over) {
            Summary = null;
            var (reply, took) = over.Task.GetAwaiter().GetResult();
            Spent += Used(reply.Usage);
            string text = PyText.Strip(reply.Raw ?? "");
            double before = Size();
            bool done = text != "" && reply.Finish != "length" && Splice(text, over.N);
            Emit(done ? "summarized" : "no_summary", ("before", Whole(before)), ("after", Whole(Size())), ("text", text),
                ("ms", took), ("usage", reply.Usage?.DeepClone()), ("finish", reply.Finish));
            put = done;
            SumFailed = !done;
            SumAfter = done ? 0 : before + pace.SumRetry;
        }
        Summarize(StageOver ? Sums().Soft : Sums().Hard);
        StageOver = false;
        return put;
    }

    /// <summary>What to add to a call's tail: now and then, the question whether a stage is over.</summary>
    internal string Remind() {
        if (Summary is not null || Size() < Math.Max(Sums().Soft, SumAfter)) {
            Unasked = pace.RemindEvery;   // so the first call past the limit asks
            return "";
        }
        Unasked++;
        if (Unasked < pace.RemindEvery) return "";
        Unasked = 0;
        return RemindTail;
    }

    /// <summary>Put the summary of the first n messages in their place, but for the system message and the last SumKeep of them. With it
    /// go what must stay word for word: what the user said, the latest intent and plan, memory told on the way, and the view that
    /// later changes build on. False, with nothing changed, if that would not free enough.</summary>
    internal bool Splice(string text, int n) {
        var kept = Trunk.Skip(Math.Max(1, n - pace.SumKeep)).ToList();
        var ids = kept.ToHashSet();
        bool Stays(JsonObject? m) => m is not null && ids.Contains(m);
        List<Obs> old = [.. Obs.Where(o => !Stays(o.Msg))], now = [.. Obs.Where(o => Stays(o.Msg))], stay = [];
        string here = Window();
        var gone = new List<string>();
        foreach (string w in Seen.Keys) {
            var later = now.Find(o => o.Kind == "view" && o.Window == w);
            var from = old.FindLast(o => o.Kind == "view" && o.Window == w);
            if (from is not null && (later?.Delta ?? w == here)) stay.Add(from);
            else if (later is null) gone.Add(w);   // written in full when it comes up again
        }
        if (!now.Exists(o => o.Kind == "pic" && o.Window == here)
            && old.FindLast(o => o.Kind == "pic" && o.Window == here && !o.Folded) is { } last) stay.Add(last);
        List<string> texts = [TextOf(Trunk[0]), .. kept.Select(TextOf)], parts = [Lang.Of("（更早的内容已换成总结）", "(The earlier content has been replaced by a summary)"), pace.Clock()];
        if (!Stays(Trunk[1]) && PastText() is { Length: > 0 } record) {
            parts.Add(PyText.RightStrip(record));
            texts.Add(record);
        }
        parts.AddRange(Ex.Recalled.Values.Concat(Ex.Guided.Values).Where(x => !string.IsNullOrEmpty(x) && !texts.Exists(t => t.Contains(x, StringComparison.Ordinal))));
        if (!Stays(Trunk[1]) && Ex.Here != "") parts.Add(Ex.Here);
        var words = Said.Where(s => !Stays(s.Message)).ToList();
        if (words.Count > 0) parts.Add(Lang.Of("用户说过的话，原文，按先后：\n", "What the user said, in their own words, in order:\n") + string.Join('\n', words.Select(s => s.Text)));
        // Else neither the commands nor the jobs could be named again, even those that are over.
        if (UnderWay() is { Length: > 0 } going) parts.Add(PyText.RightStrip(going));
        parts.Add(Lang.Of("到最近几步为止的总结：\n", "Summary of everything up to the last few steps:\n") + text);
        if (Ex.Lost() is { Length: > 0 } lost) parts.Add(lost);
        var planned = Planned is { } p && !Stays(p.Message) ? p : null;
        if (planned is not null) parts.Add(Lang.En
            ? $"Intent and plan of the latest slow layer reply{(Step != 0 ? $", now at step {stepTold ?? $"{Step}"}" : "")}:\n{planned.Text}"
            : $"最近一次慢层的意图和计划{(Step != 0 ? $"，做到第 {stepTold ?? $"{Step}"} 步" : "")}：\n{planned.Text}");
        string Block(Obs o) {
            string where = o.Window != "" ? $"“{o.Window}”" : Lang.Of("当前窗口", "the current window");
            return o.Kind == "view" ? Lang.Of($"界面 {o.N}（{where}，最近几步之前）\n{o.View}", $"View {o.N} ({where}, from before the last few steps)\n{o.View}")
                : Lang.Of($"附图是图 {o.N}（{where}）", $"Attached: picture {o.N} ({where})");
        }
        var blocks = stay.ConvertAll(Block);
        string said = string.Join("\n\n", parts.Concat(blocks));
        var urls = stay.Where(o => o.Kind == "pic").Select(o => PicturePart(o.Url!)).ToList();
        var head = Message("user", urls.Count > 0 ? new JsonArray([TextPart(said), .. urls]) : said);
        List<JsonObject> trunk = [Trunk[0], head, .. kept];
        double left = Sum(trunk.Select(Tokens));
        if (left > pace.SumGain * Size()) return false;
        Trunk = trunk;
        foreach (string w in gone) Seen.Remove(w);
        if (!Seen.ContainsKey(here)) LastView = null;
        foreach (var (o, block) in stay.Zip(blocks)) {
            o.Msg = head;
            if (o.Kind == "view") (o.Block, o.Size) = (block, PyText.Len(block));
        }
        foreach (var o in old)
            if (o.Kind == "pic" && !o.Folded && !stay.Contains(o)) Ex.Fold(o.N);
        Obs = [.. stay, .. now];
        foreach (var s in words) s.Message = head;
        if (planned is not null) planned.Message = head;
        Sized = (left, Written);
        Ex.Compacted();
        return true;
    }
}
