using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Agent;

// The main loop: asking the model, reading its replies, and the user taking over.
public sealed partial class Session {
    /// <summary>How it ended.</summary>
    public async Task<string> Run() {
        string view = await Ex.View();
        string voice = options.Voice ? Lang.Of("（语音）", "(voice)") : "";
        string first = options.Opening != "" ? options.Opening : Lang.Of($"用户{voice}：", $"The user{(voice != "" ? " " + voice : "")}: ") + Quoted(Goal);
        // The record first: from task to task it only grows, so it is cached up to the time.
        Add("user", $"{PastText()}{pace.Clock()}\n{(Ex.Here != "" ? Ex.Here + "\n" : "")}{first}\n{UnderWay()}{Now(view)}");
        if (options.Opening == "") Said.Add(new(Trunk[^1], Spoken(Goal, options.Voice)));
        Fresh = true;
        while (Status is null) {
            await Heard.Wait();   // nothing new starts while the user is talking
            if (Status is not null) break;   // stopped in the middle of a sentence
            if (Again) {
                (Again, Idle) = (false, null);
                if (Inbox.Count == 0) Wake.Clear();
                Emit("retry");
            }
            if (Paused || Typing) {
                if (!Paused) {   // a draft begun while the task was resting
                    Paused = true;
                    Emit("grab", ("what", null));
                }
                await Hold();
                continue;
            }
            if (Inbox.Count > 0) {
                await Absorb();
            } else if (Unheard) {
                await CarryOn();
                continue;
            }
            if (!string.IsNullOrEmpty(Broken)) {
                await Trouble();
                continue;
            }
            HearBack();
            if (Calls >= MaxCalls || Actions >= MaxActions) {
                if (!options.Patient) {
                    Status = "limit";
                    break;
                }
                if (!Stuck) {
                    Emit("limit", ("calls", Calls), ("actions", Actions));
                    Halt(Lang.Of("已经做了很多步还没做完", "Many steps were done and it is still not finished"), HowFar);
                }
            }
            if (Spent >= pace.MaxTokens && !Stuck) {
                Emit("spent", ("tokens", Spent));
                Halt(Lang.Of("这个任务的用量到了上限", "This task has reached its usage limit"), HowFar);
            }
            if (Covered || Uncovered) {
                await Uncover();
                continue;
            }
            string layer = string.IsNullOrEmpty(NeedSlow) ? "fast" : "slow";
            if (await Ask(layer) is not { } got) continue;
            if (ahead is { } begun) {   // some of it was done as it was written, so the rest follows and none of it is held back
                await begun.Run;
                await Handle(layer, got.Reply, got.V);
                await Land();
                continue;
            }
            if (StepsIn(got.Reply) is { } said && HandsFree(said)) Unpause();   // to a question or a mark the mouse may be on its way already
            if (Paused) {   // the user took over during the call
                Held = (layer, got.Reply, got.V);
                continue;
            }
            if (Covered || Uncovered) {
                await Uncover(got.Reply);
                continue;
            }
            await Handle(layer, got.Reply, got.V);
        }
        if (Summary is not null) {
            Drop(summaryCancel!);
            Summary = null;
        }
        Emit("end", ("status", Status));
        if (Reviews && !string.IsNullOrEmpty(Ex.ReviewDoc) && Status != "ignored") await Review();
        return Status!;
    }

    /// <summary>task.cancel(): the token says so at once, for what the task may still be about to do; what the task makes of it comes
    /// only once this one waits.</summary>
    static void Drop(CancellationTokenSource cancel) => _ = cancel.CancelAsync();

    /// <summary>asyncio.wait(tasks, FIRST_COMPLETED), at most this long. Whether one was done in time. Others always get a turn.</summary>
    async Task<bool> First(double? seconds, params Task[] tasks) {
        var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        foreach (var t in tasks) _ = Tell(t, true);
        if (seconds is double s) _ = Tell(pace.Sleep(s), false);
        return await first.Task;

        async Task Tell(Task t, bool inTime) {
            if (t.IsCompleted) await Task.Yield();
            try {
                await t;
            } catch (Exception) { }   // whose task it is will see
            first.TrySetResult(inTime);
        }
    }

    /// <summary>After the task, off the user's time: one more call on the same trunk, so its prefix is cached, asking what is worth
    /// remembering. The executor decides what to do with the answer.</summary>
    async Task Review() {
        long start = Ms();
        Reply reply;
        try {
            reply = await model([.. Trunk, Message("user", Ex.ReviewDoc!)], options.SlowThink);
        } catch (Exception e) {   // the task itself is over; a failed review only loses the notes
            Emit("review", ("error", e.GetType().Name));
            return;
        }
        var notes = Replies.Parse(reply.Raw) is { } answer ? Ex.Remember(answer) : [Lang.Of("复盘输出格式不对", "The review was not in the right format")];
        Emit("review", ("ms", Ms() - start), ("notes", new JsonArray([.. notes])), ("raw", reply.Raw), ("usage", reply.Usage?.DeepClone()), ("finish", reply.Finish));
    }

    /// <summary>The user took over. Each time their hands rest for QuietS, look: a view as it was means a touch by accident, and the
    /// task carries on as if nothing happened, with the held reply if still current. A changed view waits for the user to say go
    /// on (or to speak); then the slow layer hears what they did, sees the view and, as in listen mode, the held reply marked as
    /// not done, so it can tell whether the user did that very step or went another way. If they only moved the mouse, the change
    /// is not theirs and nobody has to say go on. Nor if it was their turn anyway. In another window their hands need not rest: nothing
    /// is done there.</summary>
    async Task Hold() {
        double looked = 0;
        string? view = null;
        while (Status is null && !Go && !Spoke) {
            await Poll();
            if (Typing || Stirred == looked) continue;
            if (!OnlyMoved) Left = await Ex.Away();   // the mouse alone takes them to no other window
            if (!Left && pace.Now() - Stirred < pace.QuietS) continue;
            looked = Stirred;
            view = await Ex.View();
            if (Stirred != looked) continue;   // they went on meanwhile
            if (OnlyMoved || AsLast(view) || TheirTurn) break;
            Emit("awaiting");
        }
        if (Go) Left = false;
        bool moved = OnlyMoved;
        (Paused, Go, OnlyMoved, Freed) = (false, false, false, pace.Now());
        var held = Held;
        Held = null;
        var touches = Touches;
        Touches = [];
        Ex.Resume();
        if (Status is not null) return;
        if (view is null || Inbox.Count > 0 || !AsLast(view)) view = await Ex.View();   // the user said go on or spoke: look again
        if (Paused) {   // they took over again meanwhile
            (Held, Touches) = (held, [.. touches, .. Touches]);
            return;
        }
        if (AsLast(view)) {
            Emit("resume", ("changed", false));
            if (held is { } h && h.V == Version) await Handle(h.Layer, h.Reply, h.V);
            return;
        }
        Emit("resume", ("changed", true), ("touches", touches.Count));
        string? meant = held is { } unused ? Replies.OwnWords(unused.Reply.Raw) : Kept;
        meant = string.IsNullOrEmpty(meant) ? "" : Lang.Of("你原本要做的下一步，没有执行：", "The next step you were going to do, not carried out: ") + meant + "\n";
        (Kept, Undone) = (null, null);
        moved = moved && touches.Count == 0;
        string did = moved ? Lang.Of("用户移动了鼠标，你停了一下，没有别的操作。现在接着做，界面有变化。",
                "The user moved the mouse and you paused for a moment; they did nothing else. Go on now; the view has changed.")
            : Lang.Of("用户自己操作了一段", "The user worked on it themselves for a while") + Replies.TouchSummary(await Named(touches)) + Lang.Of("。现在交还给你。", ". It is now handed back to you.");
        Add("user", $"{meant}{did}\n{Now(view)}");
        Fresh = true;
        if (moved) {   // what the slow layer was to hear before still stands
            if (string.IsNullOrEmpty(NeedSlow)) NeedSlow = Lang.Of("停下期间界面变了", "The view changed during the pause");
            return;
        }
        NeedSlow = Lang.Of("用户自己操作过", "The user did something themselves");
        Replan = true;
        if (Before is not null) (Before.NeedSlow, Before.Replan) = (NeedSlow, true);   // words still to be answered may be ignored, what the user did may not
    }

    /// <summary>Goes on at once although the mouse is still moving, see HandsFree().</summary>
    void Unpause() {
        (Paused, OnlyMoved, Freed) = (false, false, pace.Now());
        Ex.Resume();
        Emit("resume", ("changed", false));
    }

    /// <summary>Whether it is paused only because the mouse moved, and these steps can do with that: they talk, show, wait or do what
    /// leaves the computer to the user.</summary>
    bool HandsFree(List<JsonObject> steps) => Paused && OnlyMoved && !Typing
        && steps.TrueForAll(a => Verb(a) is "mark" or "wait" or "done" || In(Ex.FreeVerbs, a["do"]));

    /// <summary>Whether the held reply only shows them something or waits: they did what was marked for them, a little before it was
    /// waited for.</summary>
    bool TheirTurn => Held is { } h && StepsIn(h.Reply) is { Count: > 0 } steps && steps.TrueForAll(a => Verb(a) is "mark" or "wait");

    /// <summary>The end of most messages: the view as it is now, see Screen().</summary>
    string Now(string view, bool full = false) => Lang.Of("当前界面：", "Current view: ") + Screen(view, full);

    /// <summary>The user's words as they are kept, see Said.</summary>
    static string Spoken(string text, bool voice) => (voice ? Lang.Of("（语音）", "(voice) ") : "") + Quoted(text);

    static string NotDone(JsonNode act, string why) => Lang.Of($"未执行 {PyJson.Write(act)}：{why}", $"Not done {PyJson.Write(act)}: {why}");

    static string Meanwhile => Lang.Of("用户说话期间你给出的回复，没有执行：", "The reply you gave while the user was speaking, not carried out: ");
    static string Reported => Lang.Of("快层上报：", "The fast layer reports: ");
    // What Halt() has the user told.
    static string HowFar => Lang.Of("告诉用户做到哪里、问要不要继续", "tell the user how far you got and ask whether to go on");
    static string WhereStuck => Lang.Of("向用户说明卡在哪里并询问", "explain to the user where you are stuck and ask them");

    /// <summary>What a reply says to do, none for a question; null if it makes no sense.</summary>
    static List<JsonObject>? StepsIn(Reply reply) =>
        Replies.Parse(reply.Raw ?? "") is { } o ? o.ContainsKey("do") ? [o] : o["act"] is null ? [] : Replies.StepsOf(o["act"]) : null;

    /// <summary>Whether the view is as the model last saw it.</summary>
    bool AsLast(string view) => LastView is not null && Ex.Alike(view, LastView);

    /// <summary>The next step needs the window, and the user is in another one: wait until they are back or give leave. False when
    /// something came up that must not wait that long.</summary>
    async Task<bool> Bar(JsonNode act, int v) {
        Left = Barred = true;
        Emit("away", ("act", act.DeepClone()));
        while (Left && Interrupted(v, onset: false) is null && Overdue() is null && await Ex.Away()) await Poll();
        Barred = false;
        if (Interrupted(v, onset: false) is not null) return true;
        Emit("taking");
        if (Left && Overdue() is not null) {
            Add("user", NotDone(act, Lang.Of("用户在用别的窗口，还没轮到这一步", "the user is in another window, it is not yet the turn of this step")));
            return false;
        }
        return true;
    }

    /// <summary>What the executor has going in the background, as told along with the user's words.</summary>
    string UnderWay() => Ex.UnderWay() is { Length: > 0 } text ? text + "\n" : "";

    // ---------- the background ----------

    /// <summary>The background has something to tell. What is under way goes on, see MailS.</summary>
    public void Nudge() => Mail.Set();

    string? Overdue() => Ex.MailSince is double since && pace.Now() - Math.Max(since, Freed) >= pace.MailS ? Lang.Of("后台来了消息，先看它", "a message came from the background, look at it first") : null;

    /// <summary>Before a call: tell what came from the background. Only the slow layer can answer it.</summary>
    void HearBack() {
        Mail.Clear();
        if (Ex.MailSince is null || Ex.Mail() is not { Length: > 0 } text) return;
        Emit("mail", ("text", text));
        Add("user", text);
        if (string.IsNullOrEmpty(NeedSlow)) NeedSlow = Lang.Of("后台来了消息", "A message came from the background");
    }

    /// <summary>The agent field of a slow reply: hand work to the background, or have a word with it. The id of the one it went to, null
    /// if it went to nobody.</summary>
    async Task<string?> Hire(JsonNode a) {
        var (ok, note, ident) = await Ex.Agent(a, Words, Latest);
        Emit("agent", ("act", a.DeepClone()), ("ok", ok), ("note", note));
        Add("user", note);
        if (ok) return ident;
        Fails++;
        NeedSlow = Lang.Of("给后台的话没有送到", "What you wrote for the background did not get there");
        if (Fails >= MaxFails) Halt(NeedSlow, WhereStuck);
        return null;
    }

    /// <summary>The user is at the computer and the task waited long enough for them to be busy with something else: have them say
    /// whether to go on. False when they did not say yes.</summary>
    async Task<bool> Offer(JsonNode act, int v) {
        Emit("offer", ("act", act.DeepClone()));
        while (Accepted is null && Status is null && Version == v) await Poll();
        Emit("offered", ("yes", Accepted));
        if (Accepted is false && Status is null && Version == v) {
            Accepted = null;
            Add("user", NotDone(act, Lang.Of("用户正在用电脑，选了“先不用”。后面的步骤不做了，等用户再说", "the user is using the computer and chose “Not now”. The steps after it are not done either, until the user says more")));
            await Rest("done");
            return false;
        }
        return Accepted is true;
    }

    /// <summary>The answer to Offer(); may also come before it is asked.</summary>
    public void Accept(bool yes) => Accepted = yes;

    /// <summary>After Misheard(): start what the onset held back if the view is as it was, else let the model look again.</summary>
    async Task CarryOn() {
        Unheard = false;
        var (held, undone, kept) = (Held, Undone, Kept);
        (Held, Undone, Kept) = (null, null, null);
        if (!string.IsNullOrEmpty(Idle)) {
            await Rest(Idle);
            return;
        }
        if (held is null && undone is null) return;
        string view = await Ex.View();
        if (view == LastView) {
            if (held is { } h) await Handle(h.Layer, h.Reply, h.V);
            else await Dispatch(undone!.Value.Steps, undone.Value.V, undone.Value.Layer);
            return;
        }
        Add("user", $"{Meanwhile}{kept ?? "None"}\n{Moved}\n{Now(view)}");
        Fresh = true;
    }

    /// <summary>Move pending utterances into the trunk with a fresh view; the slow layer answers next.</summary>
    async Task Absorb() {
        var texts = Inbox;
        Inbox = [];
        Wake.Clear();
        if (!texts.TrueForAll(t => t.Voice)) Before = null;
        else Before ??= new() {   // else the words before these are still unanswered: go back to before them all
            Calls = Calls, Actions = Actions, Invalid = Invalid, Fails = Fails, Tries = Tries, Flop = Flop, Looks = Looks, Stuck = Stuck, Halted = Halted,
            Refused = Refused, Spent = Spent, Shared = Shared, Left = Left, NeedSlow = NeedSlow, Replan = Replan, Idle = Idle, Asked = Asked, Accepted = Accepted,
            Words = [.. Words.SkipLast(texts.Count)], Said = [.. Said],
        };
        (Unheard, Held, Undone, Idle) = (false, null, null, null);
        Calls = Actions = Invalid = 0;   // budgets count per instruction: a new request gets a fresh one
        (Fails, Stuck, Refused, Spent, Shared, Left) = (0, false, 0, 0, null, false);
        Flop = null;
        (Latest, Asked, Accepted, Freed) = ([.. Latest, .. texts.Select(t => t.Text)], false, null, pace.Now());
        (Tries, Looks) = ([], 0);
        (Broken, Troubles) = (null, 0);   // a call follows anyway
        string view = await Ex.View();
        string said = string.Join('\n', texts.Select(t => Lang.Of($"用户插话{(t.Voice ? "（语音）" : "")}：", $"The user says{(t.Voice ? " (voice)" : "")}: ") + Quoted(t.Text)));
        string kept = string.IsNullOrEmpty(Kept) ? "" : $"{Meanwhile}{Kept}\n";
        Kept = null;
        string moved = !Fresh && view != LastView ? Moved + "\n" : "";
        Add("user", $"{kept}{said}\n{UnderWay()}{moved}{Now(view)}");
        Said.AddRange(texts.Select(t => new Said(Trunk[^1], Spoken(t.Text, t.Voice))));
        Fresh = true;
        NeedSlow = Lang.Of("用户刚插话", "The user just cut in");
        Replan = true;
    }

    /// <summary>The slow layer took the words from the open microphone as not meant for it: all is as before them, with the plan there
    /// was. What still waited for the slow layer then, it is asked again.</summary>
    async Task Ignore(JsonObject obj, int v) {
        var b = Before!;
        Before = null;
        (Calls, Actions, Invalid, Fails, Tries, Flop, Looks, Stuck, Halted) = (b.Calls, b.Actions, b.Invalid, b.Fails, b.Tries, b.Flop, b.Looks, b.Stuck, b.Halted);
        (Refused, Spent, Shared, Left, NeedSlow, Replan, Idle, Asked, Accepted) = (b.Refused, b.Spent + Spent, b.Shared, b.Left, b.NeedSlow, b.Replan, b.Idle, b.Asked, b.Accepted);
        (Words, Said) = (b.Words, b.Said);
        Latest = [];
        Emit("ignored");
        if (!string.IsNullOrEmpty(Idle)) {
            await Rest(Idle);
            return;
        }
        var steps = Replies.Truthy(obj["act"]) ? Replies.StepsOf(obj["act"]) : null;
        if (!(Replan || Stuck || steps is { Count: > 0 }) && Ex.Awaited() is { Length: > 0 } ident) steps = [WaitFor(ident)];   // that is what the words cut short
        if (Replan || Stuck || steps is not { Count: > 0 }) return;
        NeedSlow = null;
        await Dispatch(steps, v, "slow");
    }

    static JsonObject WaitFor(string ident) => new() { ["do"] = "wait", ["agent"] = ident };

    /// <summary>One model call that a user utterance can pre-empt; null if it did, or the call failed.</summary>
    async Task<(Reply Reply, int V)?> Ask(string layer) {
        if (!Fresh) {   // the last call led to no action: has the view moved meanwhile?
            string view = await Ex.View();
            if (view != LastView) {
                Emit("moved");
                Add("user", $"{Moved}\n{Now(view)}");
            }
        }
        Fresh = false;
        if (Ex.News() is { Length: > 0 } news) Add("user", news);   // something in the background came to its end
        if (Ex.RuleNews() is { Length: > 0 } rules) Add("user", rules);
        int v = Version;
        string tail = layer == "slow" ? Lang.Of($"【慢层】{NeedSlow}。按慢层格式输出。", $"[SLOW LAYER] {Bare(NeedSlow)}. Output in the format of the slow layer.") : FastTail;
        bool overthought = Overthought;
        Overthought = false;
        string think = layer == "slow" && !overthought ? options.SlowThink : "off";
        if (Tidy() && layer == "fast" && pace.SlowAfterSum) {
            NeedSlow = Lang.Of("前面的内容刚换成总结。流程、记忆和 skill 里还要照着做的先重新 read；再核对做到哪、还剩什么，把 plan 写全",
                "The earlier content has just been replaced by a summary. Read again whatever you still have to follow of workflows, memories and skills; then check how far you are and what is left, and write plan in full");
            (Fresh, Overthought) = (true, overthought);
            return null;
        }
        Calls++;
        if (options.Views == "full" || SumFailed) Compact(layer == "slow");   // what needs no model, where a summary is not to be had
        Emit("call", ("layer", layer), ("v", v));
        double written = Written;
        List<JsonObject> messages = [.. Trunk, Message("user", tail + Remind() + Speech(Words))];
        var sink = new List<string>();   // listen mode: the streamed text so far, in case the words arrive before the reply
        var cancel = new CancellationTokenSource();
        var draft = Ex.TypesAlong ? new Writing() : null;
        var severed = new Signal();
        var call = Call();
        await (draft is null ? First(null, call, Wake.Wait()) : First(null, call, Wake.Wait(), severed.Wait()));
        if (ahead is { } begun && !(call.IsCompleted && Version == v && draft!.Whole && !Failed((await call).Finish))) {   // not to be asked for or done again
            if (!call.IsCompleted) Drop(cancel);
            await Sever(begun, layer, v, Interrupted(v) ?? Lang.Of("回复到这里就断了", "the reply broke off here"));
            return null;
        }
        (string, JsonNode?)[] About(Reply r) => [("layer", layer), ("v", v), ("raw", r.Raw), ("ms", r.Ms), ("usage", r.Usage?.DeepClone()), ("finish", r.Finish)];
        if (call.IsCompleted && Version == v) {
            var reply = await call;
            if (string.IsNullOrEmpty(reply.Raw) && Failed(reply.Finish)) {
                Calls--;
                (Broken, BusyFor, BrokenSaid, Overthought) = (reply.Finish, reply.After, reply.Said, overthought);
                return null;
            }
            Troubles = 0;
            Spent += Used(reply.Usage);
            if (Count(reply.Usage, "prompt_tokens") is not 0 and var prompt) Sized = (prompt, written);
            if (Speaking && ahead is null) {   // listen mode: done before the words
                (Kept, Held) = (Replies.OwnWords(reply.Raw), (layer, reply, v));
                Emit("kept", About(reply));
                return null;
            }
            Emit("reply", About(reply));
            return (reply, v);
        }
        if (call.IsCompleted) {
            string? raw = (await call).Raw;
            if (options.Listen) Kept = Replies.OwnWords(raw);
            Emit("stale", ("layer", layer), ("v", v), ("raw", raw));
        } else {
            Drop(cancel);
            if (options.Listen && sink.Count > 0) Kept = Replies.OwnWords(string.Concat(sink)) + Lang.Of("……（输出到这里被打断）", "... (the output was cut off here)");
            Emit("preempted", ("layer", layer), ("v", v), ("raw", options.Listen ? string.Concat(sink) : null));
        }
        return null;

        async Task<Reply> Call() {
            await Task.Yield();   // after a summary begun just before, whose messages are taken then
            return await model(messages, think, draft is not null ? Hear : options.Listen ? sink.Add : null, cancel.Token);
        }

        void Hear(string piece) {
            if (cancel.IsCancellationRequested) return;
            if (options.Listen) sink.Add(piece);
            bool begins = draft!.So is null;
            draft.Take(piece);
            if (begins && draft.So is not null && MayBegin(layer, draft, v)) Begin(draft, v, severed);
            if (ahead is not null && Interrupted(v) is { } why) {
                draft.Close(why);
                severed.Set();
            }
        }

        static bool Failed(string? finish) => finish is not null && (finish.StartsWith("http-", StringComparison.Ordinal) || finish.StartsWith("network", StringComparison.Ordinal));
    }

    /// <summary>The last model call failed, with nothing lost: the loop makes it again after a pause, or once the user says to retry.
    /// They may also say something new, or stop.</summary>
    async Task Trouble() {
        string why = Broken!;
        var (after, said) = (BusyFor, BrokenSaid);
        (Broken, BusyFor, BrokenSaid) = (null, null, null);
        Emit("failed", ("why", why), ("after", after));
        if (Troubles < pace.RetryS.Length && !RefusedFor.Contains(why) && (after ?? 0) <= MaxAfterS) {
            Troubles++;
            await First(Math.Max(pace.RetryS[Troubles - 1], after ?? 0), Wake.Wait());
            return;
        }
        Troubles = 0;
        await Rest("error", [("why", why), ("after", after), .. said is null ? [] : ((string, JsonNode?)[])[("said", said)]]);
    }

    async Task Handle(string layer, Reply reply, int v) {
        string raw = reply.Raw ?? "";
        if (Replies.OwnWords(raw) is { Length: > 0 } said) Add("assistant", said);   // reasoning is never written back
        var obj = Replies.Parse(raw);
        bool think = false;
        string by = layer;
        if (obj is not null) {   // said beside whatever else there is to do
            Replies.FoldCheck(obj);
            foreach (var o in (List<JsonObject>)[obj, .. Replies.StepsOf(obj["act"]) ?? []]) {
                StageOver = Take(o, "compact") is JsonValue c && c.GetValueKind() == JsonValueKind.True || StageOver;
                think = Take(o, "think") is JsonValue t && t.GetValueKind() == JsonValueKind.True && layer == "slow" || think;
            }
        }
        bool ignored = obj?["ignored"]?.GetValueKind() == JsonValueKind.True;
        if (layer == "slow" && Before is not null && ignored) {
            Invalid = 0;
            await Ignore(obj!, v);
            return;
        }
        if (options.Voice && Begins(NeedSlow) && ignored) {
            Emit("ignored");
            Status = "ignored";   // nobody asked for anything: there is no task
            return;
        }
        if (layer == "slow" && obj is not null && Replies.Said(obj["mark"]) is { } words)
            obj["mark"] = PyText.Strip(words) != "" ? new JsonObject { ["text"] = words } : null;   // words alone: nothing to point at
        if (layer == "slow" && !Replies.ValidSlow(obj)) {
            if (!KeepsPlan(obj)) {
                Overthought = reply.Finish == "length" && raw == "";
                string why = Overthought ? Lang.Of("上次想得太久，没写出答案，这次直接写", "Last time you thought too long and wrote no answer, write it straight away this time")
                    : Lang.Of("慢层输出格式不对，重写", "The output was not in the format of the slow layer, write it again");
                Bad(Stuck ? Lang.Of($"{why}。{Halted}", $"{why}. {Halted}") : why);
                return;
            }
            NeedSlow = null;
            Emit("same_plan");
            layer = "fast";   // from here on it is the next step of the plan there is
        }
        string? hired = null;
        if (by == "slow") {
            var hers = Ex.HasAgents && !Replies.Awaits(obj!) ? Take(obj!, "agent") : null;
            bool asked = Replies.Truthy(hers);
            if (layer == "slow") NeedSlow = null;
            if (asked) hired = await Hire(hers!) is { Length: > 0 } ident ? ident : null;
            if (hired is not null || !asked) {
                Latest = [];
                Emit("understood");   // what was said to the background is there: it may go on writing
            }
            if (asked && hired is null && !Replies.Truthy(obj!["act"]) && !obj.ContainsKey("do")) {
                (Invalid, Replan, Before) = (0, false, null);
                return;
            }
            if (hired is not null && obj!["act"] is JsonObject waits && Verb(waits) == "wait" && Replies.Said(waits["agent"]) == "new")
                waits["agent"] = hired;   // it had no name yet when this was written
        }
        List<JsonObject>? steps;
        if (layer == "slow") {
            Invalid = 0;
            (Replan, Before) = (false, null);
            int plan = obj!["plan"]!.AsArray().Count;
            (Plan, Step, stepTold) = (plan, 0, null);
            Planned = new(Trunk[^1], Replies.OwnWords(raw));
            var mark = obj["mark"] as JsonObject;
            if (mark is { Count: > 0 }) {
                await Mark(mark);
                steps = Replies.StepsOf(obj["act"]) ?? [];
                if (steps.Count > 0 && Verb(steps[0]) == "mark"
                    && new[] { "text", "target" }.Any(k => Replies.Truthy(steps[0][k]) && JsonNode.DeepEquals(steps[0][k], mark[k]))) {
                    // written twice, said once
                    if (obj["act"] is JsonArray all) all.RemoveAt(0);
                    else obj["act"] = new JsonArray();
                    steps.RemoveAt(0);
                    if (steps.Count == 0) return;
                }
                if (Missed == 1 && plan > 0 && hired is null && steps.TrueForAll(a => Verb(a) == "wait")) {
                    NeedSlow = Lang.Of("刚才没圈出来", "Nothing was circled just now");   // the user would be waited for and not see where to click
                    return;
                }
            }
            if (!Replies.Truthy(obj["act"])) {
                await Pause(obj, hired, v);
                return;
            }
            steps = Replies.StepsOf(obj["act"])!;
            if (Stuck && steps.Exists(a => Verb(a) != "mark")) {   // only talking to the user, until they answer
                Emit("held", ("act", obj["act"]!.DeepClone()));
                if (mark is not { Count: > 0 } && !NeedWords) {   // the user would be waited for and not know why
                    NeedWords = true;
                    NeedSlow = Lang.Of("刚才的动作没有执行。", "The action just now was not carried out. ") + Halted;
                    return;
                }
                await Rest("waiting");
                return;
            }
        } else {
            // A report may come with an action, written before the fast layer saw it needed thinking: it is not done.
            steps = obj is not null && !obj.ContainsKey("do") && Replies.Truthy(obj["act"]) ? Replies.StepsOf(obj["act"]) : null;
            // Written into one of several steps, it holds for all of them.
            var report = obj is null ? null : Replies.Truthy(obj["report"]) ? obj["report"]
                : steps?.Select(a => a["report"]).FirstOrDefault(Replies.Truthy)
                ?? (Replies.Truthy(obj["agent"]) && !Replies.Awaits(obj) ? Lang.Of("要给后台派活或传话", "there is work or a message for the background") : null);
            if (report is not null) {
                string why = Replies.Said(report) ?? "";
                bool drafted = steps is { Count: > 0 } || obj!.ContainsKey("do") && Verb(obj) is not ("report" or "stop"), some = drafted && ahead is not null;
                Invalid = 0;
                Emit("report", ("why", why), ("act", drafted ? obj!.DeepClone() : null));
                NeedSlow = Reported + Bare(why) + (some ? Lang.Of("（它写下的动作只做了上面结果里的）", " (of what it wrote, only what the result above says was carried out)")
                    : drafted ? Lang.Of("（它写下的动作没有执行）", " (the action it wrote was not carried out)") : "") + ThinkHint;
                return;
            }
            if (hired is not null && steps is not { Count: > 0 } && !obj!.ContainsKey("do")) {
                await Pause(obj, hired, v);
                return;
            }
            if (steps is not { Count: > 0 } && (obj is null || !obj.ContainsKey("do"))) {
                Bad(null);
                return;
            }
            Invalid = 0;
            if (StepIn(obj!["step"]) is int step) (Step, stepTold) = (step, Str(obj["step"]));
            if (steps is not { Count: > 0 }) steps = [obj];
            var a = steps[0];
            if (steps.Count == 1 && Verb(a) is "report" or "stop") {   // the older form
                NeedSlow = Reported + Bare(Replies.Truthy(a["why"]) ? Str(a["why"]) : Replies.Truthy(a["reason"]) ? Str(a["reason"]) : "") + ThinkHint;
                return;
            }
        }
        await Dispatch(steps, v, layer);
        // The slow layer asked to judge the result itself. What went wrong meanwhile is a reason of its own.
        if (think && string.IsNullOrEmpty(NeedSlow) && Verb(steps[0]) is not ("done" or "mark")) {
            Emit("think");
            NeedSlow = Lang.Of("上一步的结果由你来看。看明白了就把后面交给快层", "The result of the last step is for you to judge. Once you understand it, leave the rest to the fast layer");
        }
    }

    /// <summary>o.pop(key, None)</summary>
    static JsonNode? Take(JsonObject o, string key) {
        o.Remove(key, out var value);
        return value;
    }

    /// <summary>The step told, if it is an int there, which true and false are too.</summary>
    static int? StepIn(JsonNode? o) => o?.GetValueKind() switch {
        JsonValueKind.True => 1,
        JsonValueKind.False => 0,
        JsonValueKind.Number when Host.Left.Whole(o) => (int)Math.Clamp(Replies.Number(o!), int.MinValue, int.MaxValue),
        _ => null,
    };

    /// <summary>A slow reply with nothing to do.</summary>
    /// <param name="hired">Whom it gave work or a word in the background.</param>
    async Task Pause(JsonObject obj, string? hired, int v) {
        bool marked = Replies.Truthy(obj["mark"]);
        bool asks = Asked || marked && Asks((obj["mark"] as JsonObject ?? throw new InvalidOperationException("mark is no object"))["text"]);
        bool plan = obj.TryGetPropertyValue("plan", out var written) ? Replies.Truthy(written) : Plan != 0;
        if (!asks && plan && Ex.Awaited() is { Length: > 0 } ident) {
            await Watch(WaitFor(ident), v);   // something is to follow once that is done
            return;
        }
        if (!asks && plan && hired is not null && Ex.AtWork(hired)) {
            Emit("loose_end");   // ended here, what the plan still says would never be done
            NeedSlow = Lang.Of($"{hired} 没写 then，plan 里却还有步骤。它做完后还要你操作界面，就现在单独用 wait 等它；没有就 plan 写 []、act 为 null",
                $"There was no then for {hired}, yet plan still has steps. If there is something for you to do on screen once it is done, wait for it now with wait, on its own; if not, write plan as [] and act as null");
            return;
        }
        if (options.Patient && plan && !(asks || hired is not null || marked || Silent || Shared == "agent")) {
            Silent = true;   // the user would be waited for and not know why; once is enough, it may insist
            Emit("loose_end");
            NeedSlow = Lang.Of("上次没写动作，也没对用户说话，plan 里却还有步骤。", "Last time you wrote no action and said nothing to the user, yet plan still has steps. ") + (
                Stuck ? Lang.Of("act 仍为 null，在 mark 里告诉用户卡在哪里并询问", "act stays null; in mark, tell the user where you are stuck and ask them")
                : Lang.Of("能接着做，就现在写出 act；真要等用户，包括用户让你先等等，就在 mark 里说一声在等什么",
                    "If you can go on, write act now; if you really have to wait for the user, also because they told you to wait, say in mark what you are waiting for"));
            return;
        }
        // No plan and nothing asked: a question was answered, or the user wanted it to stop. Nor is anything asked of them by words
        // on what came from the background, whatever the plan still says.
        await Rest(asks || plan && hired is null && Shared != "agent" || !options.Patient ? "waiting" : "done");
    }

    /// <summary>Start what a reply says to do.</summary>
    async Task Dispatch(List<JsonObject> steps, int v, string layer) {
        var a = steps[0];
        Silent = false;
        string? verb = Verb(a);
        if (steps.Count == 1 && verb == "wait" && Conditional(a)) {
            await Watch(a, v);
        } else if (steps.Count == 1 && In(Ex.LongVerbs, a["do"])) {
            await Command(a, v);
        } else if (steps.Count == 2 && verb == "mark" && Verb(steps[1]) == "wait" && Conditional(steps[1])) {
            await Mark(a);   // another call in between, and the user's click would come before anything waits for it
            if (Missed == 0) await Watch(steps[1], v);
        } else if (steps.Count > 1 || verb == "wait") {
            await ExecuteList(steps, v);
        } else if (verb == "done") {
            Emit("done", ("layer", layer));
            await Rest("done");
        } else if (verb == "mark") {
            // Nothing comes back from a mark, so the fast layer may say the same again and again. It has no way to wait for an
            // answer either: a question said twice is taken as that.
            var last = Trunk.Count > 1 ? Trunk[^2] : null;
            var before = last is not null && Replies.Said(last["role"]) == "assistant" ? Replies.Parse(TextOf(last)) : null;
            if (before is not null && !before.ContainsKey("do")) before = Replies.StepsOf(before["act"])?.FirstOrDefault();   // written as an act
            if (layer == "fast" && before is not null && Verb(before) == "mark" && JsonNode.DeepEquals(before["text"], a["text"])) {
                Emit("said_twice", ("text", a["text"]?.DeepClone()));
                if (Asks(a["text"])) await Rest("waiting");
                else NeedSlow = Lang.Of("同一句话快层说了两遍，用户已经看到了，不要再说", "The fast layer said the same thing twice; the user has seen it, do not say it again");
                return;
            }
            await Mark(a);
        } else if (verb == "view") {
            await Reread(a);
        } else {
            await Execute(a, v);
        }
    }

    /// <summary>Whether a slow reply without intent and plan will do: a step after one that failed, with the plan as it was. Not once the
    /// user spoke or acted, nor when the user has to be asked.</summary>
    internal bool KeepsPlan(JsonObject? obj) {
        if (Replan || Stuck || obj is null || Replies.Truthy(obj["report"]) || obj.ContainsKey("intent")) return false;
        bool one = obj.ContainsKey("do"), acts = Replies.Truthy(obj["act"]);
        if (obj["agent"] is JsonObject && Ex.HasAgents && !one && !acts) return true;
        var steps = !one && acts ? Replies.StepsOf(obj["act"]) : [obj];
        return steps is { Count: > 0 } && steps.TrueForAll(a => Replies.Truthy(a["do"]) && Verb(a) is not ("report" or "stop" or "mark"));
    }

    /// <summary>A reply that cannot be used. Only so many in a row: one that can be used starts the count anew.</summary>
    void Bad(string? why) {
        Invalid++;
        Emit("invalid");
        if (Invalid > MaxInvalid) {
            if (options.Patient) (Invalid, Broken, Troubles) = (0, "invalid", pace.RetryS.Length);   // tell the user at once
            else Status = "invalid";
        } else if (why is not null) {
            NeedSlow = why;
        } else {
            Add("user", Lang.Of("上条输出无效：只输出一个 JSON 对象。", "The last output was not valid: output only one JSON object."));
        }
    }

    /// <summary>Nothing to do until the user speaks again; end if they stay quiet. With a patient session only a finished task ends that
    /// way: a question or an error stays until the user says something, retries or stops.</summary>
    async Task Rest(string status, params (string, JsonNode?)[] info) {
        if (HandsFree([])) {   // from here on nobody tells what else they do; no "resume", or the question would be shown as told
            (Paused, OnlyMoved) = (false, false);
            Ex.Resume();
        }
        Emit("idle", [("status", status), .. info]);
        Idle = status;
        bool mail = status == "waiting" || status == "done" && Ex.MailUrgent;
        if (status == "done" && !mail) Mail.Clear();   // nothing has to be done about what came
        if (status == "waiting") Summarize(Sums().Soft);
        if (Inbox.Count > 0) return;
        Resting = true;
        try {
            // Until the user does something, or the background has something to tell.
            Task[] stirred = status != "error" ? [Wake.Wait(), Mail.Wait()] : [Wake.Wait()];
            if (await First(options.Patient && status is "waiting" or "error" ? null : options.IdleS, stirred)) Asked = status == "waiting" && !Wake.IsSet;
            else if (!Speaking && Inbox.Count == 0 && Status is null) Status = status;   // someone mid-sentence is not a quiet user
        } finally {
            Resting = false;
        }
    }
}
