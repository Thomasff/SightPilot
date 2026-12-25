using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Agent;

// Doing what a reply says, and telling what came of it.
public sealed partial class Session {
    async Task Mark(JsonObject m) {
        Emit("mark", ("target", m["target"]?.DeepClone()), ("text", m["text"]?.DeepClone()));
        string? missed = await Ex.Mark(m);
        bool nothing = !string.IsNullOrEmpty(missed);
        if (nothing) {   // the user reads the words but cannot see where, and the model would take it as done
            Emit("missed", ("why", missed));
            Add("user", $"{missed}。用户只看到了字。要指给用户看，就照界面上的完整名称再 mark 一次；不用指就接着做，话不要重说");
            if (Missed > 0) NeedSlow = "连着两次没圈出来";
        }
        Missed = nothing ? Missed + 1 : 0;
    }

    /// <summary>The view action: the current window's view in full, changing nothing on screen.</summary>
    async Task Reread(JsonObject a) {
        string view = await Ex.View();
        Emit("act", ("act", a.DeepClone()));
        Add("user", $"已执行 {PyJson.Write(a)}\n当前界面：{Screen(view, full: true)}");
        Fresh = true;
    }

    /// <summary>Whether a reply's action must not start: the user spoke, is speaking or took over since.</summary>
    /// <param name="act">One action or a list.</param>
    bool Outdated(JsonNode act, int v) {
        if (HandsFree(Replies.StepsOf(act)!)) Unpause();   // they may be on the way to what was marked for them just before
        if (Version != v) {   // an utterance arrived after this reply: never act on it
            Emit("dropped", ("act", act.DeepClone()), ("v", v));
        } else if (Speaking) {   // listen mode: the user began talking after this reply; the slow layer decides
            Kept = PyJson.Write(act);
            Undone = (Replies.StepsOf(act)!, v, "fast");
            Emit("kept", ("act", act.DeepClone()), ("v", v));
        } else if (Paused) {   // the user took over after this reply was handled (during a mark)
            Emit("dropped", ("act", act.DeepClone()), ("v", v));
            Add("user", $"未执行 {PyJson.Write(act)}：用户开始自己操作");
        } else if (Covered || Uncovered) {
            Emit("dropped", ("act", act.DeepClone()), ("v", v));
            Add("user", $"未执行 {PyJson.Write(act)}：{CoveredText}");
        } else {
            return false;
        }
        return true;
    }

    /// <summary>One action through the executor.</summary>
    async Task<Acted> Do(JsonObject a, int v) {
        Emit("act", ("act", a.DeepClone()), ("v", v));
        Doing = a;
        var done = await Ex.Act(a, Words);
        (Doing, Cut) = (null, Paused);
        bool reads = In(Replies.Reading, a["do"]);
        if (!reads) Lately = (a, pace.Now());
        if (done.Ok) Actions++;
        Looks = done.Ok && Verb(a) == "look" ? Looks + 1 : reads ? Looks : 0;
        Emit("acted", ("ok", done.Ok), ("note", done.Note));
        return done;
    }

    /// <summary>After a wait the user may still be using the computer, and the window they are in is theirs: act only once they left it to
    /// the assistant and their hands rest. False when what was waited on changed again meanwhile; then the action, thought of
    /// before that, is not done.</summary>
    async Task<bool> HandsOff(JsonNode act, int v) {
        if (Shared is null && !Left) return true;
        if ((Shared == "agent" || Left) && Replies.StepsOf(act)!.TrueForAll(a => In(Ex.FreeVerbs, a["do"]))) return true;   // the computer stays the user's
        Yielding = true;
        try {
            return await Yield(act, v);
        } finally {
            Yielding = false;
        }
    }

    async Task<bool> Yield(JsonNode act, int v) {
        bool lately = pace.Now() - Stirred < pace.ActiveS;
        if (Shared == "agent" && (Accepted is true || lately)) {
            if (Accepted is not true && !await Offer(act, v)) return false;
        } else if ((Left || lately) && await Ex.Away() && !await Bar(act, v)) {
            return false;
        }
        Accepted = null;
        if (pace.Now() - Stirred < pace.QuietS) {
            (WaitsForHands, Go) = (true, false);
            Emit("yielding");
            while (!Go && pace.Now() - Stirred < pace.QuietS && Interrupted(v) is null) await Poll();
            (WaitsForHands, Go) = (false, Go && Paused);
            if (!Paused && Status is null) Emit("yielded");
        }
        if (Interrupted(v) is not null) return true;   // the step is dropped, see Outdated(); whose the computer is stays as it was
        string? shared = Shared;
        (Shared, Left, Yielding) = (null, false, false);
        IReadOnlyList<string> touches = Touches;
        Touches = [];
        if (Touched <= Told) return true;
        if (!(shared == "pixels" ? await Ex.Drifted() : await Ex.View() != LastView)) return true;
        Emit("drifted");
        touches = await Named(touches);
        await Tell($"未执行 {PyJson.Write(act)}：你看完之后{(touches.Count > 0 ? $"用户又操作了{Replies.TouchSummary(touches)}，" : "")}画面变了");
        NeedSlow = "等到之后画面又变了";
        return false;
    }

    static string Outcome(bool ok) => ok ? "已执行" : "未执行";

    async Task Execute(JsonObject a, int v) {
        if (!await HandsOff(a, v) || Outdated(a, v)) return;
        var (ok, note, terminal) = await Do(a, v);
        await Tell($"{Outcome(ok)} {PyJson.Write(a)}：{note}");
        await After(ok, note, terminal, a);
    }

    /// <summary>Several steps from one reply, in order, with one result at the end. Before each its conditions are checked; when one does
    /// not hold, or a step fails, the rest is left undone and the slow layer looks again.</summary>
    async Task ExecuteList(List<JsonObject> steps, int v) {
        var all = Listed(steps);
        if (!await HandsOff(all, v) || Outdated(all, v)) return;
        var verbs = new HashSet<string>(Ex.BatchVerbs ?? new HashSet<string>()) { "wait" };
        steps = steps.ConvertAll(a => (JsonObject)a.DeepClone());
        if (steps.Count > 1 && Verb(steps[^1]) == "look" && !steps[^1].ContainsKey("box") && !steps[^1].ContainsKey("screen")) {
            var look = steps[^1];
            steps.RemoveAt(steps.Count - 1);
            if (!steps[^1].ContainsKey("check")) steps[^1]["check"] = Take(look, "detail") is { } detail && Replies.Truthy(detail) ? detail : true;   // to look once done is what check is for
        }
        JsonNode? check = null;   // one result, so one picture, once all is done
        foreach (var step in steps)
            if (Take(step, "check") is { } c && Replies.Truthy(c)) check = c;
        if (check is not null) steps[^1]["check"] = check;
        // Only what may run: judging a step that will be cut anyway costs a call.
        int fit = steps.FindIndex(s => !In(verbs, s["do"]));
        await Ex.Begin(steps[..Math.Min(fit < 0 ? steps.Count : fit, MaxBatch)]);
        var lines = new List<string>();
        string? cut = null;
        var (ok, note, terminal) = (true, "", false);
        var a = steps[0];
        int i = 0;
        for (; i < steps.Count; i++) {
            a = steps[i];
            if (i > 0) {
                await pace.Sleep(pace.StepGapS);
                cut = Interrupted(v) ?? Overdue() ?? await Ex.Intruder();
                if (cut == "") cut = null;
            }
            if (cut is null) {
                if (i >= MaxBatch) cut = $"超过一次最多 {MaxBatch} 步";
                else if (!In(verbs, a["do"])) cut = $"{Str(a["do"])} 不能放在列表里，要单独做";
                else if (Conditional(a)) cut = "带 until、run 或 agent 的 wait 不能放在列表里，要单独做";
                else if (Verb(a) != "wait" && Actions >= MaxActions) cut = "动作数到了上限";
            }
            if (cut is not null) break;
            (ok, note, terminal) = Verb(a) == "wait" ? await Wait(a, v) : await Do(a, v);
            lines.Add($"第 {i + 1} 步{Outcome(ok)} {PyJson.Write(a)}：{note}");
            if (!ok || terminal) {
                i++;
                break;
            }
        }
        Ex.Finish();
        if (i < steps.Count) {
            string rest = i + 1 == steps.Count ? $"第 {i + 1} 步" : $"第 {i + 1}–{steps.Count} 步";
            string why = cut ?? (!ok ? $"第 {i} 步没做成" : "任务已提交");
            lines.Add($"{rest}未执行：{why}");
            Emit("cut", ("at", i + 1), ("steps", steps.Count), ("why", why));
        }
        await Tell(string.Join('\n', lines));
        if (cut is not null && Interrupted(v) is null) {
            NeedSlow = $"动作列表从第 {i + 1} 步起没有执行：{cut}";
            return;
        }
        await After(ok, note, terminal, a);
    }

    /// <summary>What the user did since the reply that stops the steps still to come; null for nothing.</summary>
    string? Interrupted(int v, bool onset = true) =>
        Status is not null ? "用户停止了任务"
        : Paused ? "用户开始自己操作"
        : onset && (Covered || Uncovered) ? CoveredText
        : onset && Speaking || Version != v ? "用户开始说话" : null;

    /// <summary>The wait step: at least this long, cut short by the user.</summary>
    async Task<Acted> Wait(JsonObject a, int v) {
        var s = a["s"];
        if (s?.GetValueKind() != JsonValueKind.Number || Replies.Number(s) is not (> 0 and <= MaxWaitS and var seconds))
            return new(false, $"s 要写大于 0、不超过 {MaxWaitS} 的秒数");
        double start = pace.Now(), left;
        while ((left = seconds - (pace.Now() - start)) > 0 && Interrupted(v) is null) await pace.Sleep(Math.Min(left, pace.PollMs / 1000.0));
        double took = pace.Now() - start;
        Emit("waited", ("s", s.DeepClone()), ("ms", Whole(1000 * took)));
        return new(true, $"等了 {PyText.Fixed(took, 1)} 秒");
    }

    /// <summary>The wait step with a condition: the executor watches for it, with no model call, while the user may use the computer. The
    /// user's words, a stop and a message from the background cut it short. Whatever ended it is news, so the slow layer goes on
    /// from there.</summary>
    async Task Watch(JsonObject a, int v) {
        if (Outdated(a, v)) return;
        string said = PyJson.Write(a);
        var (ok, note, end) = (false, "这里只能等固定秒数", (string?)null);
        if (Ex.HasWaits) {
            Emit("watching", ("act", a.DeepClone()));
            Ex.Noticed = on => Emit("noticed", ("on", on));
            Ex.Handled = () => Touched > Told;
            Summarize(Sums().Soft);
            Shared = a.ContainsKey("agent") || Shared == "agent" ? "agent" : a.ContainsKey("run") ? "view" : "pixels";
            Touches = [];
            double start = pace.Now();
            // An onset alone changes nothing on screen and may be a noise: only the words end the wait.
            (ok, note, end) = await Ex.WaitUntil(a, () => Interrupted(v, onset: false) is not null || Ex.MailSince is not null);
            Emit("watched", ("end", end), ("note", note), ("ms", Whole(1000 * (pace.Now() - start))));
        }
        var touches = await Named(Touches);
        Touches = [];
        bool came = end is "met" or "already" or "moving";
        if (end == "met") Calls = Actions = 0;
        await Tell($"{Outcome(ok)} {said}：{note}" + (touches.Count > 0 ? $"\n等的时候用户操作过{Replies.TouchSummary(touches)}" : ""),
            still: end == "met" && Replies.Said(a["until"]) == "change");
        Told = pace.Now();
        if (ok && end != "stopped") {
            (Fails, Looks) = (0, 0);
            NeedSlow = $"等待结束（{(came ? "等到了" : "没等到")}）";
        } else if (!ok) {
            Shared = null;
            await After(ok, note, false, a);
        }
    }

    /// <summary>An action of the executor's that takes a while and needs neither screen nor hands, such as a command: the user may use the
    /// computer meanwhile. Their words or a stop end the waiting for it, not the thing itself.</summary>
    async Task Command(JsonObject a, int v) {
        if (!await HandsOff(a, v) || Outdated(a, v)) return;
        Emit("act", ("act", a.DeepClone()), ("v", v));
        (Doing, Shared, Touches) = (a, Shared == "agent" ? "agent" : "view", []);
        var (ok, note, info) = await Ex.Run(a, Words, words => MayStart(v, words), () => Interrupted(v, onset: false) is not null, () => Overdue() is not null);
        (Doing, Looks, Lately) = (null, 0, (a, pace.Now()));
        if (ok) Actions++;
        Emit("acted", [("ok", ok), ("note", note), .. info.Select(p => (p.Key, p.Value?.DeepClone()))]);
        var touches = await Named(Touches);
        Touches = [];
        await Tell($"{Outcome(ok)} {PyJson.Write(a)}：{note}" + (touches.Count > 0 ? $"\n这期间用户操作过{Replies.TouchSummary(touches)}" : ""));
        Told = pace.Now();
        if (Replies.Truthy(info["void"])) return;   // the user cut in before it began: no failure
        if (ok && Replies.Truthy(info["left"])) NeedSlow = "命令还没跑完，转到了后台。看情况等它，或者先做别的";
        var flop = Flop;
        await After(ok, note, false, a);
        if (!ok || !Replies.Truthy(info["code"])) return;
        // It ran, so that is no failed action; the fast layer once ran one like that six times.
        var which = (PyJson.Write(a["command"]), PyJson.Write(a["cwd"]));
        int n = flop is { } f && f.Which == which ? f.Times + 1 : 1;
        Flop = (which, n);
        string again = $"同一条命令连着 {n} 次都失败，再跑也一样";
        if (n >= MaxFails) Halt(again, "向用户说明卡在哪里并询问");
        else if (n > 1) NeedSlow = $"{again}。看清报错的原因，改命令，或换别的办法{ThinkHint}";
    }

    /// <summary>Whether what was decided for version v may begin now.</summary>
    /// <param name="words">What the user said since counts against it, so whoever is speaking or typing is heard out first.</param>
    async Task<bool> MayStart(int v, bool words = true) {
        while (words && (Speaking || Typing) && Status is null && Version == v) await Poll();
        return Status is null && (Version == v || !words);
    }

    /// <summary>Write the result of what was just done, with the settled view and any pictures, into the trunk.</summary>
    /// <param name="still">The screen is known to have come to rest.</param>
    async Task Tell(string said, bool still = false) {
        string view = await Settle(still);
        string text = $"{said}\n当前界面：{Screen(view)}";
        // An executor that sees pixels may attach screenshots (data URIs) to the result; they stay in the trunk ...
        var pictures = await Ex.Picture() ?? [];
        // ... and say where the picture changed, for windows whose view tells little (after Picture(): it may refer to it).
        text += await Ex.Changes();
        foreach (string p in pictures) Pictured(p);
        Add("user", pictures.Count > 0 ? new JsonArray([TextPart(text), .. pictures.Select(PicturePart)]) : text);
        Fresh = true;
    }

    /// <summary>Nothing more is done until the user answers.</summary>
    /// <param name="say">What they are to be told.</param>
    void Halt(string why, string say) {
        (Stuck, NeedWords) = (true, false);
        NeedSlow = Halted = $"{why}。先停下：照完整格式写，在 mark 里{say}，act 为 null";
    }

    /// <summary>Counts a failed action. How often the same thing failed since the user last spoke.</summary>
    int Failed(JsonObject a) {
        Fails++;
        string what = Replies.Subject(a);
        int i = Tries.FindIndex(t => Replies.Alike(t.What, what));
        if (i < 0) {
            Tries.Add((what, 1));
            return 1;
        }
        Tries[i] = (what, Tries[i].Times + 1);
        return Tries[i].Times;
    }

    /// <summary>What the outcome of the last action a means for the next call.</summary>
    async Task After(bool ok, string note, bool terminal, JsonObject a) {
        bool cut = Paused && !(OnlyMoved && (!Cut || note.StartsWith(Blocked, StringComparison.Ordinal)));   // moving the mouse cuts short no answer
        if (!ok && (cut || Covered || Uncovered)) return;   // cut short by the user's takeover (see Hold()) or by Windows: not the model's failure
        if (!ok) {
            int times = Failed(a);
            NeedSlow = "动作未执行：" + note;
            bool blocked = note.StartsWith(Blocked, StringComparison.Ordinal), saidNo = blocked && note.Contains(SaidNo, StringComparison.Ordinal);
            if (saidNo) Refused++;
            if (saidNo && Refused > 1)   // so that it does not try one way after another
                Halt(NeedSlow, "说明哪些做了、哪些没有做，问用户接下来怎么办");
            else if (saidNo)
                NeedSlow += "。用户刚拒绝了这一步：不要再试，不要换别的办法做成它，也不要再问。不受影响的部分接着做，要靠这一步的不做；"
                    + "没有别的可做，就在 mark 里说一句什么没有做，act 为 null、plan 写 []";
            else if (blocked || times >= MaxFails || Fails >= MaxRow)
                Halt(NeedSlow, "向用户说明卡在哪里并询问");
            else if (times == 2)
                NeedSlow += "。同一个目标已经两次没做成，不要再用同样的办法试：换一条路，比如菜单、右键菜单、快捷键、输入框" + ThinkHint;
            return;
        }
        if (!In(Replies.Reading, a["do"])) {
            Flop = null;
            Fails = 0;
            string what = Replies.Subject(a);
            Tries = Tries.FindAll(t => !Replies.Alike(t.What, what));
        } else if (Looks >= MaxLooks) {
            Halt($"连续看了 {Looks} 次图，什么都没做", "向用户说明卡在哪里并询问");
        } else if (Looks >= LooksTold) {
            NeedSlow = $"连续看了 {Looks} 次图，还没有动手。看不准的地方再看也一样：照现有的图做下一步，做完看结果再改，"
                + "或换一个不用在图上量位置的办法。只有还有没看过的内容要读时才接着看";
        }
        if (terminal) {
            Emit("done", ("layer", "act"));
            await Rest("proposed");
        }
    }

    /// <summary>Wait until the view stays unchanged for SettleMs, or FirstMs while nothing changed (capped); an utterance cuts the wait
    /// short. An executor that sees pixels also tells whether they moved since its last look (Motion()), for windows the view
    /// says little of.</summary>
    async Task<string> Settle(bool still = false) {
        await Clear();
        double start = pace.Now(), last = start;
        bool changed = false;
        string prev = await Ex.View();
        if (still) return prev;
        while (1000 * (pace.Now() - start) < pace.SettleCapMs && Inbox.Count == 0) {
            await Poll();
            if (await Clear()) start = last = pace.Now();
            string cur = await Ex.View();
            bool moved = await Ex.Motion();
            double now = pace.Now();
            if (cur != prev || moved) (prev, last, changed) = (cur, now, true);
            else if (1000 * (now - last) >= (changed ? pace.SettleMs : pace.FirstMs)) break;
        }
        return prev;
    }
}
