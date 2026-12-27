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
            Add("user", Lang.Of($"{missed}。用户只看到了字。要指给用户看，就照界面上的完整名称再 mark 一次；不用指就接着做，话不要重说",
                $"{Bare(missed)}. The user saw only the words. To point it out to them, mark once more with the full name as it is in the view; if there is no need to point, go on, and do not repeat the words"));
            if (Missed > 0) NeedSlow = Lang.Of("连着两次没圈出来", "Nothing was circled twice in a row");
        }
        Missed = nothing ? Missed + 1 : 0;
    }

    /// <summary>The view action: the current window's view in full, changing nothing on screen.</summary>
    async Task Reread(JsonObject a) {
        string view = await Ex.View();
        Emit("act", ("act", a.DeepClone()));
        Add("user", $"{Outcome(true)} {PyJson.Write(a)}\n{Now(view, full: true)}");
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
            Add("user", NotDone(act, TookOver));
        } else if (Covered || Uncovered) {
            Emit("dropped", ("act", act.DeepClone()), ("v", v));
            Add("user", NotDone(act, CoveredText));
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
        if (Ex.Writing is { } w && w.Step == a) {
            w.Close(done.Note);   // whatever else comes is not typed any more
            Emit("written", ("act", a.DeepClone()));
        }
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
        await Tell(NotDone(act, touches.Count > 0
            ? Lang.Of($"你看完之后用户又操作了{Replies.TouchSummary(touches)}，画面变了", $"after you looked the user did more{Replies.TouchSummary(touches)}; the picture changed")
            : Lang.Of("你看完之后画面变了", "the picture changed after you looked")));
        NeedSlow = Lang.Of("等到之后画面又变了", "The picture changed again after the wait");
        return false;
    }

    static string Outcome(bool ok) => ok ? Lang.Of("已执行", "Done") : Lang.Of("未执行", "Not done");

    static string Result(bool ok, string act, string note) => $"{Outcome(ok)} {act}{Lang.Of("：", ": ")}{note}";

    async Task Execute(JsonObject a, int v) {
        if (ahead is { } begun) {
            var r = begun.Round;
            r.Last = await Ex.Checked(a, r.Last);
            ahead = null;
            await Conclude(r, false, 1, v);
            return;
        }
        if (!await HandsOff(a, v) || Outdated(a, v)) return;
        double start = pace.Now();
        var (ok, note, terminal) = await Do(a, v);
        // Reading changes nothing on screen, unless the user was asked first: that took the focus from the window.
        await Tell(Result(ok, PyJson.Write(a), note), still: ok && In(Replies.Reading, a["do"]) && pace.Now() - start < pace.AskedS);
        await After(ok, note, terminal, a);
    }

    /// <summary>Several steps from one reply, in order, with one result at the end. Before each its conditions are checked; when one does
    /// not hold, or a step fails, the rest is left undone and the slow layer looks again.</summary>
    async Task ExecuteList(List<JsonObject> steps, int v) {
        var all = Listed(steps);
        if (ahead is null && (!await HandsOff(all, v) || Outdated(all, v))) return;
        steps = steps.ConvertAll(a => (JsonObject)a.DeepClone());
        if (steps.Count > 1 && Verb(steps[^1]) == "look" && !steps[^1].ContainsKey("box") && !steps[^1].ContainsKey("screen")) {
            var look = steps[^1];
            steps.RemoveAt(steps.Count - 1);
            if (!steps[^1].ContainsKey("check")) steps[^1]["check"] = Take(look, "detail") is { } detail && Replies.Truthy(detail) ? detail : true;   // to look once done is what check is for
        }
        JsonObject? wait = null;   // what the steps bring about is waited for with no call in between
        if (steps.Count > 1 && Follows(steps[^1])) {
            wait = steps[^1];
            steps.RemoveAt(steps.Count - 1);
            Take(wait, "check");   // it brings a picture anyway
            if (!wait.ContainsKey("max")) wait["max"] = ListedMaxS;
        }
        JsonNode? check = null;   // one result, so one picture, once all is done
        foreach (var step in steps)
            if (Take(step, "check") is { } c && Replies.Truthy(c)) check = c;
        if (check is not null) steps[^1]["check"] = check;
        // Only what may run: judging a step that will be cut anyway costs a call.
        var verbs = Chained();
        int fit = steps.FindIndex(s => !In(verbs, s["do"]));
        fit = Math.Min(fit < 0 ? steps.Count : fit, MaxBatch);
        var r = ahead?.Round ?? new Round();
        bool rest = ahead is null || r.At < fit && !r.Over;
        if (ahead is not null && r.At == steps.Count) {   // its check may stand after the text
            r.Last = await Ex.Checked(steps[^1], r.Last);
            r.Lines[^1] = Line(r.At, r.Last, steps[^1]);
        }
        ahead = null;
        if (rest) await Ex.Begin(steps[r.At..fit]);
        await Proceed(r, steps, v);
        if (rest) Ex.Finish();
        bool done = r.At == steps.Count && r.Last is { Ok: true, Terminal: false };
        await Conclude(r, true, steps.Count + (wait is null || done ? 0 : 1), v);
        if (wait is null || !done || Status is not null) return;
        if (Version != v) {
            Add("user", NotDone(wait, Interrupted(v)!));
        } else if (await Ex.Intruder() is { Length: > 0 } window) {   // to the wait it would be one that was there all along
            Add("user", NotDone(wait, window));
            NeedSlow = window;
        } else {
            await Watch(wait, v, listed: true);
        }
    }

    /// <summary>Whether a wait may come last in a list. Not one for a change: the steps themselves change the screen, and an answer that
    /// comes at once would be missed. Nor one for a password: the user is asked for it at the same time, and would type during the steps.</summary>
    static bool Follows(JsonObject a) => Verb(a) == "wait" && Replies.Said(a["until"]) is "text" or "gone" or "ask";

    /// <summary>Several steps under way. At: how many are done or tried. Over: the rest will not be.</summary>
    sealed class Round {
        public readonly List<string> Lines = [];
        public int At;
        public bool Over;
        public string? Cut;
        public Acted Last = new(true, "");
        public JsonObject A = [];
    }

    HashSet<string> Chained() => [.. Ex.BatchVerbs ?? new HashSet<string>(), "wait"];

    static string Line(int n, Acted done, JsonObject a) => Lang.Of($"第 {n} 步", $"Step {n}: ") + Result(done.Ok, PyJson.Write(a), done.Note);

    async Task Proceed(Round r, List<JsonObject> steps, int v) {
        var verbs = Chained();
        while (r.At < steps.Count && !r.Over) {
            int i = r.At;
            var a = r.A = steps[i];
            string? cut = null;
            if (i > 0) {
                await pace.Sleep(pace.StepGapS);
                cut = Interrupted(v) ?? Overdue() ?? await Ex.Intruder();
                if (cut == "") cut = null;
            }
            if (cut is null) {
                if (i >= MaxBatch) cut = Lang.Of($"超过一次最多 {MaxBatch} 步", $"more than the {MaxBatch} steps allowed at a time");
                else if (!In(verbs, a["do"])) cut = Str(a["do"]) + Lang.Of(" 不能放在列表里，要单独做", " cannot go in a list, do it on its own");
                else if (Follows(a)) cut = Lang.Of("带 until 的 wait 只能放在列表的最后", "a wait with until can only come last in a list");
                else if (Conditional(a)) cut = Lang.Of("等密码、change、run、agent 的 wait 不能放在列表里，要单独做", "a wait for change, password, run or agent cannot go in a list, do it on its own");
                else if (Verb(a) != "wait" && Actions >= MaxActions) cut = Lang.Of("动作数到了上限", "the limit on the number of actions was reached");
            }
            if (cut is not null) {
                (r.Cut, r.Over) = (cut, true);
                return;
            }
            r.Last = Verb(a) == "wait" ? await Ex.Checked(a, await Wait(a, v)) : await Do(a, v);
            r.At++;
            r.Lines.Add(Line(r.At, r.Last, a));
            r.Over = !r.Last.Ok || r.Last.Terminal;
        }
    }

    /// <summary>Tells the result of what was done.</summary>
    /// <param name="listed">Whether it was written as a list.</param>
    /// <param name="count">How many steps there were.</param>
    async Task Conclude(Round r, bool listed, int count, int v) {
        var (ok, note, terminal) = r.Last;
        var (lines, cut, a, i) = (r.Lines, r.Cut, r.A, r.At);
        if (!listed) lines = [Result(ok, PyJson.Write(a), note)];
        else if (i < count) {
            string rest = i + 1 == count ? Lang.Of($"第 {i + 1} 步", $"Step {i + 1}") : Lang.Of($"第 {i + 1}–{count} 步", $"Steps {i + 1}-{count}");
            string why = cut ?? (!ok ? Lang.Of($"第 {i} 步没做成", $"step {i} did not work") : Lang.Of("任务已提交", "the task has been handed in"));
            lines.Add(Lang.Of($"{rest}未执行：{why}", $"{rest} not done: {why}"));
            Emit("cut", ("at", i + 1), ("steps", count), ("why", why));
        }
        await Tell(string.Join('\n', lines));
        if (cut is not null && Interrupted(v) is null) {
            NeedSlow = Lang.Of($"动作列表从第 {i + 1} 步起没有执行：{cut}", $"The list of actions was not carried out from step {i + 1} on: {cut}");
            return;
        }
        await After(ok, note, terminal, a);
    }

    /// <summary>What the user did since the reply that stops the steps still to come; null for nothing.</summary>
    string? Interrupted(int v, bool onset = true) =>
        Status is not null ? Lang.Of("用户停止了任务", "the user stopped the task")
        : Paused ? TookOver
        : onset && (Covered || Uncovered) ? CoveredText
        : onset && Speaking || Version != v ? Lang.Of("用户开始说话", "the user began to speak") : null;

    static string TookOver => Lang.Of("用户开始自己操作", "the user took over");

    /// <summary>The wait step: at least this long, cut short by the user.</summary>
    async Task<Acted> Wait(JsonObject a, int v) {
        var s = a["s"];
        if (s?.GetValueKind() != JsonValueKind.Number || Replies.Number(s) is not (> 0 and <= MaxWaitS and var seconds))
            return new(false, Lang.Of($"s 要写大于 0、不超过 {MaxWaitS} 的秒数", $"s must be a number of seconds above 0 and at most {MaxWaitS}"));
        double start = pace.Now(), left;
        while ((left = seconds - (pace.Now() - start)) > 0 && Interrupted(v) is null) await pace.Sleep(Math.Min(left, pace.PollMs / 1000.0));
        double took = pace.Now() - start;
        Emit("waited", ("s", s.DeepClone()), ("ms", Whole(1000 * took)));
        return new(true, Lang.Of($"等了 {PyText.Fixed(took, 1)} 秒", $"waited {PyText.Fixed(took, 1)} seconds"));
    }

    /// <summary>The wait step with a condition: the executor watches for it, with no model call, while the user may use the computer. The
    /// user's words, a stop and a message from the background cut it short. Whatever ended it is news, so the slow layer goes on
    /// from there.</summary>
    /// <param name="listed">It is the last step of a list. Once it came the fast layer goes on, as after any list, unless there is something
    /// to think about: an answer, which of several endings it was, or, where it was so from the start, whether this is still the old
    /// screen, which that layer mostly did not see.</param>
    async Task Watch(JsonObject a, int v, bool listed = false) {
        if (Outdated(a, v)) return;
        string said = PyJson.Write(a);
        double? seen = null;   // what they do from then on is not in the result
        var (ok, note, end) = (false, Lang.Of("这里只能等固定秒数", "only a fixed number of seconds can be waited for here"), (string?)null);
        if (Ex.HasWaits) {
            Emit("watching", ("act", a.DeepClone()));
            Ex.Noticed = on => Emit("noticed", ("on", on));
            Ex.Handled = () => Touched > Told;
            Ex.Rested = () => pace.Now() - Touched;
            Summarize(Sums().Soft);
            Shared = a.ContainsKey("agent") || Shared == "agent" ? "agent" : a.ContainsKey("run") ? "view" : "pixels";
            Touches = [];
            double start = pace.Now();
            // An onset alone changes nothing on screen and may be a noise: only the words end the wait.
            (ok, note, end) = await Ex.WaitUntil(a, () => Interrupted(v, onset: false) is not null || Ex.MailSince is not null);
            seen = pace.Now();
            Emit("watched", ("end", end), ("note", note), ("ms", Whole(1000 * (pace.Now() - start))));
        }
        var touches = await Named(Touches);
        Touches = [];
        bool came = end is "met" or "already" or "moving";
        bool goes = listed && end == "met" && touches.Count == 0 && Replies.Said(a["until"]) != "ask" && a["text"] is not JsonArray;
        if (end == "met" && !goes) Calls = Actions = 0;
        await Tell(Result(ok, said, note) + (touches.Count > 0 ? "\n" + Lang.Of("等的时候用户操作过", "During the wait the user did something") + Replies.TouchSummary(touches) : ""),
            still: end == "met" && Replies.Said(a["until"]) == "change");
        Told = seen ?? pace.Now();
        if (ok && end != "stopped") {
            (Fails, Looks) = (0, 0);
            if (listed && end == "already") NeedSlow = Lang.Of("要等的一开始就是这样，可能还是旧画面：前面几步也许还没起作用。看得出是新画面就接着做；看不出就用 until change 短等一次（max 写 5），不要重复点",
                "What you waited for was so from the start, so this may still be the old screen: the steps before may not have taken effect yet. If you can tell that it is the new one, go on; if not, wait once with until change for a short time (max 5), and do not click again");
            else if (!goes) NeedSlow = came ? Lang.Of("等待结束（等到了）", "The wait ended (it came)") : Lang.Of("等待结束（没等到）", "The wait ended (it did not come)");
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
        await Tell(Result(ok, PyJson.Write(a), note) + (touches.Count > 0 ? "\n" + Lang.Of("这期间用户操作过", "Meanwhile the user did something") + Replies.TouchSummary(touches) : ""));
        Told = pace.Now();
        if (Replies.Truthy(info["void"])) return;   // the user cut in before it began: no failure
        if (ok && Replies.Truthy(info["left"])) NeedSlow = Lang.Of("命令还没跑完，转到了后台。看情况等它，或者先做别的", "The command is still running and was moved to the background. Wait for it or do something else first, as the case may be");
        var flop = Flop;
        await After(ok, note, false, a);
        if (!ok || !Replies.Truthy(info["code"])) return;
        // It ran, so that is no failed action; the fast layer once ran one like that six times.
        var which = (PyJson.Write(a["command"]), PyJson.Write(a["cwd"]));
        int n = flop is { } f && f.Which == which ? f.Times + 1 : 1;
        Flop = (which, n);
        string again = Lang.Of($"同一条命令连着 {n} 次都失败，再跑也一样", $"The same command failed {n} times in a row, running it again will not help");
        if (n >= MaxFails) Halt(again, WhereStuck);
        else if (n > 1) NeedSlow = again + Lang.Of("。看清报错的原因，改命令，或换别的办法", ". Find out the cause from the error, then change the command or try another way") + ThinkHint;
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
        string text = $"{said}\n{Now(view)}";
        if (restless) text += Lang.Of("\n（读的时候界面还在变，可能没加载完。和任务无关就接着做）", "\n(The view was still changing when it was read; it may not have finished loading. If that has nothing to do with the task, go on.)");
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
        NeedSlow = Halted = Lang.Of($"{why}。先停下：照完整格式写，在 mark 里{say}，act 为 null", $"{Bare(why)}. Stop here for now: write the full format; in mark, {say}; act is null");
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
        bool cut = Paused && !(OnlyMoved && (!Cut || IsBlocked(note)));   // moving the mouse cuts short no answer
        if (!ok && (cut || Covered || Uncovered)) return;   // cut short by the user's takeover (see Hold()) or by Windows: not the model's failure
        if (!ok) {
            int times = Failed(a);
            NeedSlow = Lang.Of("动作未执行：", "The action was not done: ") + Bare(note);
            bool blocked = IsBlocked(note), saidNo = blocked && SaidNo(note);
            if (!blocked && !IsMalformed(note)) Trouble("act");
            if (saidNo) Refused++;
            if (saidNo && Refused > 1)   // so that it does not try one way after another
                Halt(NeedSlow, Lang.Of("说明哪些做了、哪些没有做，问用户接下来怎么办", "explain what was done and what was not, and ask the user what to do next"));
            else if (saidNo)
                NeedSlow += Lang.Of("。用户刚拒绝了这一步：不要再试，不要换别的办法做成它，也不要再问。不受影响的部分接着做，要靠这一步的不做；"
                    + "没有别的可做，就在 mark 里说一句什么没有做，act 为 null、plan 写 []",
                    ". The user has just refused this step: do not try it again, do not get it done another way, and do not ask again. Go on with the parts it does not affect, and leave out what depends on it; "
                    + "if there is nothing else to do, say in one sentence in mark what was not done, with act null and plan []");
            else if (blocked || times >= MaxFails || Fails >= MaxRow)
                Halt(NeedSlow, WhereStuck);
            else if (times == 2)
                NeedSlow += Lang.Of("。同一个目标已经两次没做成，不要再用同样的办法试：换一条路，比如菜单、右键菜单、快捷键、输入框",
                    ". It has now failed twice on the same target, do not try the same way again: take another route, such as a menu, the right-click menu, a keyboard shortcut or an input box") + ThinkHint;
            return;
        }
        if (!In(Replies.Reading, a["do"])) {
            Flop = null;
            Fails = 0;
            string what = Replies.Subject(a);
            Tries = Tries.FindAll(t => !Replies.Alike(t.What, what));
        } else if (Looks >= MaxLooks) {
            Halt(Lang.Of($"连续看了 {Looks} 次图，什么都没做", $"You looked at pictures {Looks} times in a row and did nothing"), WhereStuck);
        } else if (Looks >= LooksTold) {
            NeedSlow = Lang.Of($"连续看了 {Looks} 次图，还没有动手。看不准的地方再看也一样：照现有的图做下一步，做完看结果再改，"
                + "或换一个不用在图上量位置的办法。只有还有没看过的内容要读时才接着看",
                $"You looked at pictures {Looks} times in a row and have not acted yet. What you cannot tell for certain will not get clearer by looking again: do the next step by the picture you have and correct it once you see the result, "
                + "or take a way that needs no measuring of positions in a picture. Go on looking only if there is content to read that you have not seen yet");
        }
        if (terminal) {
            Emit("done", ("layer", "act"));
            await Rest("proposed");
        }
    }

    /// <summary>Whether the view was still changing when Settle() gave up. Pixels are told of by Changes().</summary>
    bool restless;

    /// <summary>Wait until the view stays unchanged for SettleMs, or FirstMs while nothing changed (capped); an utterance cuts the wait
    /// short. An executor that sees pixels also tells whether they moved since its last look (Motion()), for windows the view
    /// says little of.</summary>
    async Task<string> Settle(bool still = false) {
        await Clear();
        double start = pace.Now(), last = start;
        bool changed = false;
        string prev = await Ex.View();
        restless = false;
        if (still && !Ex.LongSettle) return prev;   // reading the view may find a window that just came up
        bool reads = false;   // whether the latest change was in the view
        for (int looks = 0; Inbox.Count == 0; looks++) {
            // A view that is slow to read is still compared a few times.
            if (1000 * (pace.Now() - start) >= (Ex.LongSettle || looks < 3 ? pace.SettleLongMs : pace.SettleCapMs)) {
                restless = reads;
                break;
            }
            await Poll();
            if (await Clear()) start = last = pace.Now();
            string cur = await Ex.View();
            bool moved = await Ex.Motion();
            double now = pace.Now();
            if (cur != prev || moved) (reads, prev, last, changed) = (cur != prev, cur, now, true);
            else if (1000 * (now - last) >= (changed ? pace.SettleMs : pace.FirstMs)) break;
        }
        return prev;
    }
}
