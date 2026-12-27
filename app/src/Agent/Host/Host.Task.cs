using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

// Commands, and a task from its start to its end.
public sealed partial class Host {
    /// <summary>Whether commands are reviewed; else the user is asked about each.</summary>
    public bool Reviewing() => Text(Setup["commands"]) != "ask";

    /// <summary>The same for messages. Read off the loop, too.</summary>
    public bool ReviewsMessages { get; private set; }

    /// <summary>The commands in the background, sent whole like the confirmations.</summary>
    void ShowRuns() => Send(new() {
        ["type"] = "runs",
        ["runs"] = new JsonArray([.. Commands.Live().Where(r => r.Away)
            .Select(r => new JsonObject { ["id"] = r.Id, ["command"] = Runs.Brief(r.Command), ["startedAt"] = r.At, ["reads"] = r.Reads })]),
    });

    /// <summary>One in the background came to its end. It is noted in the conversation it belongs to, open or not.</summary>
    void RunEnded(Run run) {
        if (run.Noted is not null) Later(Soon(() => Jobs.Noted(run)));
        if (run.EndedBy == "exit") return;
        string how = run.EndedBy switch {
            "user" => Lang.Of("已按你的要求结束", "ended as you asked"), "model" => Lang.Of("助手结束了它", "ended by the assistant"),
            "stop" => Lang.Of("随任务停止", "stopped with the task"), _ => Lang.Of($"跑完了，退出码 {run.Code}", $"finished, exit code {run.Code}"),
        };
        string brief = Runs.Brief(run.Command), took = Runs.Span(run.Seconds());
        var item = new JsonObject {
            ["kind"] = "notice", ["text"] = Lang.Of($"后台命令{how}：{brief}（用时 {took}）", $"Background command {how}: {brief} (took {took})"), ["id"] = NextId("i"), ["at"] = Now(),
        };
        if (run.Owner == Conversation) Items.Add(item);
        Send(new() { ["type"] = "item", ["item"] = item.DeepClone(), ["conversation"] = run.Owner });
        if (string.IsNullOrEmpty(run.EndedBy) && !Busy()) Toast("done", Lang.Of("命令跑完了", "Command finished"), brief);
    }

    /// <summary>Keeps a task from being forgotten; its error is told.</summary>
    /// <param name="last">Whether the end of the core waits for it.</param>
    public void Later(Task todo, bool last = true) {
        Running.Add(todo);
        if (last) threads.Add(todo);
        _ = Done();
        async Task Done() {
            try {
                await todo;
            } catch (OperationCanceledException) {
            } catch (Exception e) {
                Console.Error.WriteLine(e);
            }
            Running.Remove(todo);
            threads.Remove(todo);
        }
    }

    /// <summary>create_task: does not begin at once.</summary>
    static async Task Soon(Func<Task> act) {
        await Task.Yield();
        await act();
    }

    /// <summary>host.asker: for short questions, null without such a model.</summary>
    /// <param name="which">"quick" or "model", the main one</param>
    public AskShort? Asker(string which, string purpose, double seconds, Action<JsonObject> note) {
        if (Connect(HostText.With(Setup, ("model", Setup[which])), r => note(HostText.With(r, ("quick", which == "quick")))) is not { } model) return null;
        return async (messages, cancel) => {
            using var late = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            var reply = model.Ask(messages, "off", purpose: purpose, cancel: late.Token);
            bool there = await Task.WhenAny(reply, Task.Delay(TimeSpan.FromSeconds(seconds), late.Token)) == reply;
            late.Cancel();
            try {
                string? raw = (await reply).Raw;   // also one that is too late: until then it has not been noted
                if (there) return raw;
            } catch (OperationCanceledException) when (!there) { }
            cancel.ThrowIfCancellationRequested();
            throw new TimeoutException();
        };
    }

    /// <summary>The models that review commands, in the order to try them.</summary>
    /// <param name="note">Hears of their requests.</param>
    internal IReadOnlyList<(string Name, Func<JsonArray, CancellationToken, Task<string?>> Ask)> Reviewers(Action<JsonObject> note) {
        var asks = new List<(string, Func<JsonArray, CancellationToken, Task<string?>>)>();
        foreach (var (which, s) in ReviewS)
            if (Asker(which, "command", s, note) is { } ask) asks.Add((which, (messages, cancel) => ask([.. messages.Select(m => m!.AsObject())], cancel)));
        return asks;
    }

    // ---------- a task ----------

    /// <summary>The model of a task: that of the settings when it began, or when it was last renewed.</summary>
    sealed class TaskModel(IModel first, Func<IModel?> connect) : IModel {
        IModel now = first;

        public string Url => now.Url;
        public string Name => now.Name;

        /// <summary>False, with the one before kept, if there is no key.</summary>
        public bool Renew() {
            if (connect() is not { } model) return false;
            now = model;
            return true;
        }

        public Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) =>
            now.Ask(messages, think, sink, purpose, cancel);
        public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) =>
            now.Chat(messages, tools, maxTokens, purpose, think, cancel);
    }

    static JsonObject NoKey(bool canRetry) => new() { ["kind"] = "key", ["text"] = Lang.Of("还没有填模型密钥", "There's no model key yet"), ["canRetry"] = canRetry };

    /// <summary>Tokens the model takes, if the user told.</summary>
    int? Room() => (int?)HostText.Number((Setup["model"] as JsonObject)?["context"]);

    /// <param name="left">Goes on with this one. It stays the same task, so that what was changed before it broke off is listed at the end, too.</param>
    /// <param name="opening">With one it is a job in the background that starts it, see SessionOptions.Opening. words are the user's that job had.</param>
    public void Start(string text, bool voice = false, Left? left = null, string? opening = null, IReadOnlyList<string>? words = null, bool? accepted = null) {
        Speak();
        Signal before = Over, over = new();
        JsonNode? at = left is null ? Now() : left.At?.DeepClone();
        string ident = left?.Task ?? NextId("t");
        if (left is not null) (opening, words) = (left.Opening(), left.Words);
        string? conversation = Conversation;
        About = new() { ["task"] = ident, ["conversation"] = conversation };
        IModel? To() => Connect(Setup, r => Note(HostText.With(r, ("task", ident), ("conversation", conversation)), over));
        if (To() is not { } model) {
            Understood();
            Status = new() { ["phase"] = "error", ["task"] = text, ["error"] = NoKey(canRetry: false) };
            TellStatus();
            return;
        }
        List<JsonObject> earlier = [.. Items.Where(i => left is null || (HostText.Number(i["at"]) ?? 0) < HostText.Number(at))];
        var past = new List<string>();   // what follows the entries
        if (!string.IsNullOrEmpty(Workspace)) past.Add(Lang.Of($"（这个对话的工作区：{Workspace}）", $"(The workspace of this chat: {Workspace})"));
        if (Jobs.TakeLeft() is { } gone && left is null) past.Add(gone.Brief());
        bool tour = opening is null && True(Setup["tour"]);
        if (tour) past.Add(HostText.Tour);
        (Over, Early) = (over, []);
        resting?.Cancel();
        (Plan, Pending) = ([], null);
        speeds.Clear();
        Changed = ident;
        if (opening is null) Said(text, voice);
        Status = new() {
            ["phase"] = "working", ["task"] = text, ["startedAt"] = Now(),
            ["tokens"] = new JsonObject { ["input"] = 0, ["output"] = 0, ["cached"] = 0, ["cachedOf"] = 0 },
        };
        TellStatus();
        Later(Soon(() => Run(text, voice, earlier, past, new(model, To), before, over, ident, at, left, opening ?? "", words ?? [], accepted, tour)), last: false);
    }

    async Task Run(string text, bool voice, List<JsonObject> earlier, List<string> last, TaskModel model, Signal before, Signal over, string task, JsonNode? at, Left? left,
                   string opening, IReadOnlyList<string> words, bool? accepted, bool tour) {
        Session? s = null;
        TaskExecutor? ex = null;
        try {
            await before.Wait();   // the task before this one may still be ending its last action
            if (!Live(over)) return;
            var ui = new Ui(this, over);
            var notes = Notes;
            string? conversation = Conversation;
            notes.At = earlier.Select(i => HostText.Number(i["at"]) ?? 0).DefaultIfEmpty().Max();   // before the user's words
            try {
                ex = await desktop.Open(ui, Target, Setup, model);
            } finally {
                notes.At = null;
            }
            if (!Live(over)) return;   // stopped meanwhile
            var trace = Trace = new Trace(Setup, Conversation, task);
            if (left is not null) {
                trace.Write(new() { ["kind"] = "again" });
            } else {
                var start = new JsonObject { ["kind"] = "start", ["at"] = at, ["text"] = text, ["voice"] = voice };
                if (opening != "") {
                    start["opening"] = opening;
                    start["words"] = new JsonArray([.. words.Select(w => JsonValue.Create(w))]);
                }
                if (tour) start["tour"] = true;
                trace.Write(start);
            }
            bool closing = false;
            int used = 0;
            void Heard(string kind, JsonObject e) {
                if (kind == "act" && ex.Hwnd != 0) e = HostText.With(e, ("window", ex.Name(ex.Hwnd)));
                else if (kind == "stop" && Jobs.Closed) {   // not the user's stop: it can be gone on with
                    closing = true;
                    e = HostText.With(e, ("closing", true));
                }
                if (kind is "acted" or "end" && ex.Apps.ToList() is var apps && apps.Count > used) {
                    used = apps.Count;
                    trace.Write(new() { ["kind"] = "used", ["apps"] = new JsonArray([.. apps.Select(a => JsonValue.Create(a))]) });
                }
                trace.Write(e);
                if (kind == "end") over.Set();   // what may follow needs no desktop
                On(s!, kind, e);
            }
            async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink, CancellationToken cancel) {
                if (Model.PurposeOf(messages) is not ("slow" or "fast"))   // nobody is asked about the others
                    return await model.Ask(messages, think, sink, cancel: cancel);
                void Hear(string raw) {
                    if (cancel.IsCancellationRequested) return;   // there nothing goes on after that, here a piece may be on its way
                    Drafted(over, ex, raw);
                    Told(over, ex, raw);
                }
                var reply = await model.Ask(messages, think, new Sink(sink, Hear).Append, cancel: cancel);
                Hear(reply.Raw ?? "");
                return reply;
            }
            int Most() => (Pace ?? new()).SumPastAt(Room());   // the user may change the model meanwhile
            List<string> Record() => [.. notes.Lines(earlier, Most()), .. last];
            s = new Session(text, ex, Ask, new() {
                Hook = Heard, IdleS = IdleS, Listen = true, Voice = voice, Past = Record(), Patient = true, Opening = opening, Words = words,
                Touched = opening != "" ? desktop.Touched() : null,
                Noting = !tour && !string.IsNullOrEmpty(Jobs.Memory), Interjected = tour ? null : Interjection,
                SumPast = async cancel => {
                    await SumPast(notes, earlier, s!.Trunk[0], model, Most(), 4, cancel);
                    return Record();   // shorter too if one begun after the task before was finished during this one
                },
            }, Pace) { Accepted = accepted, Room = Room() };
            if (left is not null)   // the user wants it, as if they had just asked for it
                (s.Shared, s.NeedSlow, s.Said) = (null, Lang.Of("程序中断过，接着做", "The program was interrupted, go on with the task"), [.. left.Said.Select(line => new Said(null, line.Text))]);
            if (ex.Tools is { } tools) tools.Turn = $"{task}.0";
            if (Jobs.Here() is not null) Jobs.RulesFrom(Conversation!, ex.RulesTold);
            var early = Early!;
            (Early, Session, Ex) = (null, s, ex);
            Renew = () => {
                if (!model.Renew()) return false;
                s.Room = Room();
                ui.Renew();
                return true;
            };
            foreach (var (more, spoken) in early) s.Say(more, spoken);
            desktop.Watch(s, ex, Asking);
            if (Typing || !string.IsNullOrEmpty(Mic.Held)) Hold();
            await s.Run();
            if (!closing && Over == over && Conversation == conversation) Rest(conversation);
            if (Conversation == conversation && s.Status != "ignored" && !closing) Later(SumPast(notes, [.. Items], s.Trunk[0], model, Most(), 1, default), last: false);
        } catch (Exception e) {
            Console.Error.WriteLine(e);
            if (Live(over)) {
                Jobs.FindLeft(Conversation);
                Item(new() { ["kind"] = "notice", ["text"] = Lang.Of($"出错了，任务没能继续（{e.GetType().Name}）", $"Something went wrong and the task could not go on ({e.GetType().Name})") });
                Finish("failed");
            }
        } finally {
            over.Set();
            if (ex is not null) Voice.Daemon.Start(ex.CloseReader);   // it waits for what is being read
        }
    }

    /// <summary>Sums up the record of the conversation once it is this long, off the user's time. Whether it did.</summary>
    /// <param name="system">That of the task before: with the record after it, most of this is cached.</param>
    /// <param name="part">Of that length, one part in so many is enough: when the task is summed up, the cache begins anew anyway.</param>
    static async Task SumPast(PastNotes notes, List<JsonObject> items, JsonObject system, IModel model, int most, int part, CancellationToken cancel) {
        if (!notes.Begin(items, most, part)) return;
        try {
            string record = Replies.PastText(notes.Lines(items, most, true), true);
            var reply = await model.Ask([system, Session.Message("user", record), Session.Message("user", Session.PastTail)], "off", cancel: cancel);
            string text = PyText.Strip(reply.Raw ?? "");
            if (text != "" && reply.Finish != "length") notes.Sum(text, items);
        } finally {
            notes.Leave(items);
        }
    }

    /// <summary>Everything the session logs, turned into what the user sees.</summary>
    internal void On(Session s, string kind, JsonObject e) {
        if (s != Session) return;
        if (kind is not ("held" or "onset" or "misheard" or "covered" or "uncovered") && !True(e["moved"])) Flush(question: kind == "idle" && Text(e["status"]) == "waiting");
        if (kind is "call" or "stale" or "preempted" or "kept" or "held" or "idle" or "severed") Undraft();
        if (kind is "understood" or "ignored") {
            Understood();
        } else if (kind == "misheard") {   // a noise, though there may be words before it that are not understood yet
            Unread = s.Inbox.Count > 0 || s.Latest.Count > 0;
            Quiet();
        }
        var ex = Ex!;
        switch (kind) {
            case "call":
                Look();
                break;
            case "reply":
                Read(e);
                break;
            case "ignored":
                TakeBack();
                break;
            case "act":
                Look();
                Patch(("action", HostText.Wording(e["act"]!.AsObject())));
                break;
            case "written":
                Patch(("action", HostText.Wording(e["act"]!.AsObject())));
                break;
            case "watching":
                var watch = e["act"]!.AsObject();
                string title = ex.Name(ex.Hwnd), app = title.StartsWith('（') || title == LiveText.Private ? "" : HostText.Wanted(watch, title);   // a private one, see LiveEx.Name()
                Patch(("action", HostText.Wording(watch, app)), ("waiting", watch.ContainsKey("agent") ? true : null),
                    ("guiding", watch.ContainsKey("agent") || watch.ContainsKey("run") ? null : true));
                Waited = Text(Status["action"]);
                break;
            case "noticed":
                Patch(("action", True(e["on"]) ? Lang.Of("看到变化了，等它停下来", "Saw a change, waiting for it to settle") : Waited));
                break;
            case "mail":
                Patch(("outcome", null), ("endedAt", null), ("phase", Text(Status["phase"]) is "done" ? "working" : Text(Status["phase"])));
                break;
            case "onset":
                Listening();
                break;
            case "offer" or "offered":
                Jobs.Offer(kind == "offer");
                Patch(("waiting", kind == "offer" ? true : null));
                break;
            case "covered":
                UncoveredTo = (Text(Status["action"]), Status["guiding"]?.DeepClone());
                Patch(("action", Lang.Of("等你处理 Windows 的权限确认", "Waiting for you to answer the Windows permission prompt")), ("guiding", true));
                if (True(e["act"]) && True((Setup["notify"] as JsonObject)?["needed"])) desktop.Chime();   // the bar cannot be seen now, only heard
                break;
            case "uncovered":
                Patch(("action", UncoveredTo.Action), ("guiding", UncoveredTo.Guiding));
                if (!True(e["act"])) break;
                string by = Lang.Of("刚才 Windows 的权限确认，可能来自这一步：", "The Windows permission prompt just now may have come from this step: ") + HostText.Wording(e["act"]!.AsObject());
                Patch(("notice", by));
                Tell(new() { ["kind"] = "notice", ["text"] = by, ["id"] = NextId("i"), ["at"] = Now() });
                break;
            case "yielding":
                Patch(("phase", "paused"), ("pause", Why()));
                break;
            case "away":
                Wanted = HostText.Wanted(e["act"], ex.Name(ex.Hwnd));
                Patch(("phase", "paused"), ("pause", Why()));
                break;
            case "taking" or "yielded":
                Patch(("phase", "working"), ("pause", null));
                break;
            case "acted":
                Step(True(e["ok"]));
                break;
            case "watched":
                bool ok = Text(e["end"]) is "met" or "already" or "moving";
                Step(ok, Waited);
                Patch(("waiting", null), ("guiding", null), ("action", ok ? Lang.Of("等到了，在想下一步", "It happened, thinking about the next step") : Lang.Of("在想下一步", "Thinking about the next step")));   // it would look stuck otherwise
                break;
            case "mark":
                Pending = (True(e["text"]) ? Left.Str(e["text"]) : "", ex.Marks.Count);
                break;
            case "grab":
                Patch(("phase", "paused"), ("pause", new JsonObject { ["why"] = s.Typing ? "typing" : "touched" }));
                break;
            case "awaiting":
                Patch(("phase", "paused"), ("pause", new JsonObject { ["why"] = "changed" }));
                break;
            case "resume":
                Patch(("phase", "working"), ("pause", null));
                if (Mic.Doubt) Mic.ShowDoubt();
                break;
            case "failed":
                Patch(("notice", HostText.Number(e["after"]) is { } after && after != 0 ? Lang.Of($"{HostText.Asked(after)}，到时自动重试", $"{HostText.Asked(after)}, then it will try again by itself") : Lang.Of("模型没有回应，正在重试", "The model did not respond, trying again")));
                break;
            case "retry":
                Patch(("phase", "working"), ("error", null));
                break;
            case "user":
                if (Text(Status["phase"]) == "error") Renew?.Invoke();   // as good as saying to retry
                LastTold = "";
                Untell(new(null));   // what still comes of a reply under way is out of date
                if (ex.Tools is { } tools) tools.Turn = $"{Changed}.{s.Version}";
                Patch([("phase", s.Paused ? "paused" : "working"), ("question", null), ("error", null), .. Unwritten, ("outcome", null), ("endedAt", null),
                    .. s.Paused ? [] : ((string, JsonNode?)[])[("pause", null)]]);
                break;
            case "idle":
                Idle(Text(e["status"]), Text(e["why"]), HostText.Number(e["after"]), Text(e["said"]));
                break;
            case "stop":
                if (!True(Status["outcome"])) Item(new() { ["kind"] = "notice", ["text"] = Lang.Of("已停止", "Stopped") });
                Jobs.Stop();
                string? its = Conversation;
                Later(Soon(() => Commands.Stop(its)));   // before the end: the shell may be waiting for that to quit
                Finish("stopped");
                break;
            case "leave":
                Finish(null);
                break;
            case "end":
                Finish(s.Status is "done" or "proposed" ? "ok" : s.Status != "ignored" ? "failed" : null);
                break;
        }
    }

    void Idle(string? status, string? why, double? after, string? said) {
        if (status == "error") {
            Patch(("phase", "error"), ("error", !string.IsNullOrEmpty(why) ? HostText.ErrorOf(why, after, said, Text(Setup["model"]?["url"])) : Status["error"]), ("notice", null));
            Toast("needed", Lang.Of("任务停下了", "The task stopped"), Text(Status["error"]!["text"])!);
        } else if (status == "waiting") {
            Patch(("phase", "asking"));
            Toast("needed", Lang.Of("等你回答", "Waiting for your answer"), HostText.Plain(Text(Status["question"]?["text"]) ?? ""));
        } else if (status is "done" or "proposed") {
            Ended("ok");
        }
    }

    /// <summary>The task is over for the user.</summary>
    void Finish(string? outcome) {
        Flush();
        Settle();
        Mic.Forget();
        Mic.OnScreen([], null);
        (Session, Early, Renew) = (null, null, null);
        if (Ex is not null) Ex.Crew = null;   // it may still be waiting, and must not take a message with it
        EndStay();
        desktop.Unwatch();
        Undraft();
        Refuse(Confirms.FindAll(c => c.Job is null));
        Understood();
        Report();
        Jobs.Ended();
        if (outcome is null && !True(Status["outcome"])) {   // the words were not meant for the assistant: as if nothing had been
            Status = new() { ["phase"] = "idle" };
            TellStatus();
            return;
        }
        Ended(outcome);
    }

    /// <summary>The files the main agent changed since this was last done, for the user to look at and take back.</summary>
    void Report() {
        if (!string.IsNullOrEmpty(Changed) && Jobs.Files(Conversation, Changed) is { Count: > 0 } files) Item(new() { ["kind"] = "result", ["files"] = HostText.Free(files) });
    }

    void Ended(string? outcome) {
        if (True(Status["outcome"])) return;
        Report();
        Patch([("phase", "done"), ("outcome", outcome), ("endedAt", Now()),
            .. ((string[])["action", "target", "say", "notice", "pause", "question", "error", "held", "waiting", "guiding"]).Select(k => (k, (JsonNode?)null))]);
        if (outcome != "stopped" && !(outcome == "ok" && Jobs.Here()?.Live().Count > 0))   // what was asked for is not done yet
            Toast("done", outcome == "ok" ? Lang.Of("做完了", "Done") : Lang.Of("没能做完", "Not finished"), Text(Status["task"]) ?? "");
    }
}
