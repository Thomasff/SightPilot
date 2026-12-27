using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>Makes a Model from the settings, null without a key. note hears of every request.</summary>
public delegate IModel? Connect(JsonObject setup, Action<JsonObject> note);

/// <summary>A question to a model whose answer is a word or two. TimeoutException if that takes too long.</summary>
public delegate Task<string?> AskShort(IReadOnlyList<JsonObject> messages, CancellationToken cancel = default);

/// <summary>A confirmation that is open: the message, who waits for the answer, and the job in the background that asks, if it is one.</summary>
internal sealed record Question(JsonObject Card, TaskCompletionSource<Answer> Answer, (string Conversation, string Id)? Job);

/// <summary>What the assistant is still writing to the user, see Told().</summary>
/// <param name="Rects">Where it is drawn: nowhere if there are none, not known yet if null.</param>
/// <param name="Id">Of the mark.</param>
internal sealed record Telling(IReadOnlyList<Desktop.Rect>? Rects, string? Id = null) {
    public string? Text { get; set; }
}

/// <summary>What takes the user's doings as messages and tells what happens as messages, in the form of app/web/src/protocol.ts:
/// host.Host. A few more are only between this and the shell. All on the loop. Jobs and Mic
/// use what is public here.</summary>
public sealed partial class Host {
    // For the tests to change.
    internal double IdleS = 3;    // after "done" a correction still reaches the same task
    internal double ArmS = 0.6;   // a question must have been there this long before an answer counts, as ARM_MS in app/web/src/ui/armed.ts
    internal double StayS = 5;    // our windows stay away this long after a hover, unless the next click comes sooner
    /// <summary>REVIEW_S: which model reviews a command, in this order, and how long it may take.</summary>
    internal OrderedDictionary<string, double> ReviewS = new() { ["quick"] = 3, ["model"] = 15 };
    /// <summary>Of the sessions it starts.</summary>
    internal Pace? Pace;

    readonly Action<JsonObject> send;
    readonly IDesktop desktop;
    readonly Connect connect;

    public Loop Loop { get; } = Loop.Here;
    public JsonObject Setup { get; } = [];
    public List<JsonObject> Items { get; private set; } = [];
    internal string? Workspace;
    internal nint? Target;
    /// <summary>The id of the open one.</summary>
    public string? Conversation { get; internal set; }
    /// <summary>What the record of the open one holds besides its entries.</summary>
    public PastNotes Notes { get; private set; } = new(null);
    readonly Dictionary<string, PastNotes> notes = [];   // by conversation: a summary may still be written of one that was left

    /// <summary>The conversation is deleted.</summary>
    public void Forget(string conversation) {
        if (notes.Remove(conversation, out var gone)) gone.Forget();
    }
    /// <summary>The running task, once it is set up.</summary>
    public Session? Session { get; internal set; }
    public TaskExecutor? Ex { get; internal set; }
    /// <summary>While a task is being set up: what was said since.</summary>
    internal List<(string Text, bool Voice)>? Early;
    /// <summary>The user is in the input box, or left a draft; and there is something in it.</summary>
    public bool Typing { get; set; }
    public bool Words { get; set; }
    /// <summary>The latest task has let go of the desktop; also stands for that task.</summary>
    internal Signal Over = new();
    internal readonly HashSet<Task> Running = [];   // host.runs
    readonly HashSet<Task> threads = [];            // those of them that may be writing a file on another thread
    internal JsonObject About = [];                 // the task and conversation usage is noted for
    public Runs Commands { get; }
    public Parser Parser { get; } = new();
    /// <summary>Never changed, only replaced.</summary>
    public JsonObject Status { get; internal set; } = new() { ["phase"] = "idle" };
    internal List<string> Plan = [];
    internal (string Text, int Marks)? Pending;     // words said that may turn out to be a question
    internal List<Question> Confirms = [];
    internal int Decided;                           // answered since the last time none was open
    internal (object? Which, double Since) Asked;   // what Buttons() last found, and since when
    internal double? WordsAt;                       // when the user began what is in the box, by voice or by hand
    internal Trace? Trace;                          // of the task that runs, or ran last
    internal JsonObject? Draft;                     // a confirmation shown while the model still writes it: cannot be answered
    internal Telling? Telling;
    internal string LastTold = "";                  // what it told them last since they spoke
    internal readonly Dictionary<string, TaskCompletionSource<bool>> Ways = [];   // until the executor is done with it
    internal (string Id, IDisposable Timer)? Kept;  // the way a hover left open
    internal List<JsonObject> Unsure = [];          // what was heard and may not have been meant for the assistant: not told yet
    internal JsonObject? HeardAt;                   // the status before that
    internal bool HeldVoice;                        // whether all of status["held"] was heard
    internal string Wanted = "";                    // what the task waits for the user to leave to it
    internal (string? Action, JsonNode? Guiding) UncoveredTo;   // as they were before Windows asked for permission
    internal string? Waited;                        // the action shown for the wait under way
    internal Func<bool>? Renew;                     // has the task go on with the models the settings name now; false without a key
    readonly Queue<(long Tokens, long Ms)> speeds = [];
    int lastId;
    internal bool Unread;                           // the user said something the assistant has not understood yet
    /// <summary>Under which the main agent's changes to files are kept: the task.</summary>
    public string? Changed { get; set; }
    public Jobs Jobs { get; }
    public Mic Mic { get; }

    /// <param name="send">Gives a message to the interface. It is not changed afterwards. From any thread.</param>
    /// <param name="desktop">Opens executors and watches the user's hands.</param>
    /// <param name="mic">null: the real one.</param>
    public Host(Action<JsonObject> send, IDesktop desktop, Connect connect, Func<Host, Mic>? mic = null) {
        (this.send, this.desktop, this.connect) = (send, desktop, connect);
        Over.Set();
        Commands = new(ShowRuns, RunEnded);
        Jobs = new(this);
        Mic = mic is null ? new(this) : mic(this);
    }

    public void Send(JsonObject m) => send(m);
    public IModel? Connect(JsonObject setup, Action<JsonObject> note) => connect(setup, note);

    static string? Text(JsonNode? o) => HostText.String(o);
    static bool True(JsonNode? o) => Replies.Truthy(o);

    // ---------- what the user does ----------

    public bool Busy() => Session is not null || Early is not null;

    /// <summary>Whether the task that over stands for is still running.</summary>
    internal bool Live(Signal? over) => Over == over && Busy();

    public void Handle(JsonObject m) {
        string kind = Text(m["type"]) ?? throw new InvalidOperationException("a message without a type");
        var s = Session;
        switch (kind) {
            case "setup":
                var gone = m["trustedDirs"] is JsonArray now ? Folders(Setup["trustedDirs"]).Except(Folders(now)).ToList() : [];
                foreach (var (key, value) in m)
                    if (key != "type") Setup[key] = value?.DeepClone();
                ReviewsMessages = Text(Setup["messages"]) == "auto";
                Speak();
                Jobs.Distrust(gone);
                if (True(m["mic"])) Mic.Setup(m["mic"]!.AsObject());
                Jobs.Sweep();
                CatchUp();
                break;
            case "mic.anyway" or "mic.near" or "mic.talk" or "mic.restart":
                Mic.Handle(m);
                break;
            case "conversation":
                // The shell only opens another one when it takes us for idle: the task is done and only still open for a
                // correction, or waits for what goes on without it, or was just now begun by the background.
                bool other = Text(m["id"]) != Conversation;
                if (s is not null && (True(Status["outcome"]) || other)) s.Stop("left");
                else if (Early is not null && other) Early = null;
                if (Busy()) break;
                Jobs.Hold(false);
                if (other && Conversation is not null) {
                    resting?.Cancel();
                    _ = LearnOnce(Over, Conversation);
                }
                Items = [.. (m["items"] as JsonArray ?? []).Select(i => i!.DeepClone().AsObject())];
                Workspace = Text(m["workspace"]);
                Conversation = Text(m["id"]);
                if (other) {
                    string chat = Conversation ?? "";
                    if (!notes.TryGetValue(chat, out var known)) notes[chat] = known = PastNotes.Load(Jobs.PastFile(Conversation),
                        name => Jobs.Skills()?.All().Exists(x => x.On && x.Name == name) == true, app => DeskEx.MemoryNow(Jobs.Memory, app));
                    Notes = known;
                }
                Notes.Check(Items);
                Status = new() { ["phase"] = "idle" };   // nothing more is told of the task before
                Jobs.Opened();
                Understood();
                break;
            case "target":
                Target = HostText.Number(m["hwnd"]) is { } h ? (nint)h : null;
                if (s is null) Mic.Spell();
                break;
            case "say":
                Say(PyText.Strip(Text(m["text"]) ?? ""));
                break;
            case "input":
                bool focused = True(m["focused"]), text = True(m["text"]);
                Mic.Box(focused, text);
                Input(focused, text);
                break;
            case "confirm":
                Decide(Text(m["id"]), !True(m["yes"]) ? Answer.No : True(m["also"]) ? Answer.Also : Answer.Yes);
                break;
            case "run.end":
                if (Commands.Get(Text(m["id"]) ?? "") is { } run) Later(Soon(() => Commands.End(run, "user")));
                break;
            case "way.clear":
                WayClear(Text(m["id"]) ?? "", True(m["ok"]));
                break;
            case "stop":
                Jobs.Closed = True(m["quitting"]);
                Stop();
                Jobs.Closed = false;
                break;
            case "resume":
                Typing = false;
                Mic.Resume();
                s?.GoOn();
                break;
            case "retry" when Text(Status["phase"]) == "error" && Renew?.Invoke() == false:
                Patch(("error", NoKey(canRetry: true)));
                break;
            case "retry":
                s?.Retry();
                break;
            default:
                if (kind.StartsWith("job.", StringComparison.Ordinal) || kind.StartsWith("file.", StringComparison.Ordinal)) Jobs.Handle(kind, m);
                break;
        }
    }

    /// <summary>Takes up the language of the interface, but not in the middle of a task: its prompt is in one already.</summary>
    void Speak() {
        if (!Busy() && Text(Setup["language"]) is { } language) Lang.En = language == "en";
    }

    static IEnumerable<string> Folders(JsonNode? all) => (all as JsonArray ?? []).Select(d => Text(d) ?? "");

    public void Say(string text, bool voice = false) {
        if (text == "") return;
        if (!voice) {
            Typing = Words = false;   // the page empties its box
            var answer = Chosen(text, WordsAt);
            if (Asking()) Trace?.Write(new() { ["kind"] = "typed", ["text"] = text, ["answer"] = answer is not null });
            WordsAt = null;
            if (answer is not null) {
                Quiet();
                Proceed();
                answer();
                return;
            }
        }
        if (Stops(text)) {
            Stop();
            return;
        }
        Mic.Forget();
        Jobs.Spoke();
        Unread = true;
        Quiet();
        if (!Busy()) {
            Start(text, voice);
            return;
        }
        Said(text, voice);
        if (Session is null) {
            Early!.Add((text, voice));
        } else if (Asking()) {   // words are no answer to a confirmation; they are taken up after it
            string? held = Text(Status["held"]);
            Patch(("held", string.IsNullOrEmpty(held) ? text : $"{held}\n{text}"));
            HeldVoice = voice && (HeldVoice || string.IsNullOrEmpty(held));
        } else {
            Session.Say(text, voice);
        }
    }

    /// <summary>Whether words are to do what the button for stopping does. Without anything it would stop they are a wish like
    /// any other: it may be the music.</summary>
    public bool Stops(string text) => HostText.SaysStop(text) && (Text(Status["phase"]) is not ("idle" or "done") || Jobs.Here()?.Live().Count > 0);

    /// <summary>The user answered from the box: the task need not wait for them to have left it.</summary>
    public void Proceed() {
        if (Session is null) return;
        Session.GoOn();
        desktop.Free();
    }

    /// <summary>Whether the main task waits for a confirmation.</summary>
    internal bool Asking() => Confirms.Exists(c => c.Job is null);

    /// <summary>What is asked of the user, and what they can say or write in place of pressing a button: just what stands on it,
    /// or would in the other language, as Spoken() has it. "Agree" is what 同意 is taken for as well.
    /// Which: the id of a confirmation, or the conversation and id of a job; null if nothing is asked.</summary>
    public (object? Which, IReadOnlyDictionary<string, Answer> Answers) Buttons() {
        var answers = new Dictionary<string, Answer>();
        if (Confirms.Count > 0) {
            var c = Confirms[0].Card;
            foreach (string no in (string[])[Text(c["no"])!, "不同意", "Don't allow"]) answers[HostText.Spoken(no)] = Answer.No;
            foreach (string yes in (string[])[Text(c["yes"])!, "同意", "Allow", "Agree", "I agree"]) answers[HostText.Spoken(yes)] = Answer.Yes;
            if (Text(c["also"]) is { } also) answers[HostText.Spoken(also)] = Answer.Also;
            return (Text(c["id"]), answers);
        }
        var jobs = Jobs.Shown.Select(j => j!.AsObject()).ToList();
        if (jobs.Find(j => Text(j["state"]) == "offer") is { } offer && Text(offer["conversation"]) == Conversation && (!Busy() || True(Status["waiting"]))
            && !jobs.Exists(j => j.ContainsKey("question"))) {
            (answers["先不用"], answers["继续"], answers["notnow"], answers["goon"]) = (Answer.No, Answer.Yes, Answer.No, Answer.Yes);
            return ((Text(offer["conversation"])!, Text(offer["id"])!), answers);
        }
        return (null, answers);
    }

    /// <summary>Something else may be asked now.</summary>
    public void Asks() {
        var which = Buttons().Which;
        if (!Equals(which, Asked.Which)) Asked = (which, Clock.Now);
    }

    /// <summary>What to do about words that are just what stands on a button; null for all others.</summary>
    /// <param name="since">When the user began them. They must have had the question before their eyes by then, as for the mouse.</param>
    public Action? Chosen(string text, double? since) {
        var (which, answers) = Buttons();
        if (!answers.TryGetValue(HostText.Spoken(text), out var yes) || since is null || !Equals(which, Asked.Which) || since < Asked.Since + ArmS) return null;
        if (which is ValueTuple<string?, string> job)   // the conversation may have no id yet
            return () => Jobs.Handle("job.go", new() { ["conversation"] = job.Item1, ["id"] = job.Item2, ["yes"] = yes != Answer.No });
        return () => Decide((string)which!, yes);
    }

    /// <summary>Nothing is changed in the background while the user speaks or writes, nor before their words are understood.
    /// A caret in the empty box does not count: only the main task takes the keyboard away from there.</summary>
    public void Quiet() => Jobs.Hold(Words || !string.IsNullOrEmpty(Mic.Held) || Unread);

    /// <summary>The user began to speak.</summary>
    public void Listening() {
        Unread = true;
        Quiet();
    }

    public void Understood() {
        Unread = false;
        Quiet();
    }

    internal void Input(bool focused, bool words) {
        if (words && !Words) {
            WordsAt = Mic.Spoken ?? Clock.Now;
            Mic.Spoken = null;
        }
        (Typing, Words) = (focused || words, words);
        Hold();
    }

    /// <summary>Nothing goes on while the user is in the box, left a draft or holds to talk.</summary>
    public void Hold() {
        bool busy = Typing || !string.IsNullOrEmpty(Mic.Held);
        Quiet();
        if (Session is not { } s) return;
        if (busy) desktop.Halt();
        s.Compose(busy);
        if (!s.Paused) desktop.Free();   // nothing under way to hold
        else if (Text(Status["phase"]) == "paused") {
            if (!busy) Patch(("pause", new JsonObject { ["why"] = "touched" }));
            else if (Text(Status["pause"]?["why"]) == "touched") Patch(("pause", new JsonObject { ["why"] = "typing" }));   // by the very key that opened the box
        }
    }

    public void Stop() {
        Jobs.Stop();
        if (Session is not null) {
            desktop.Halt();   // also what is being typed
            Session.Stop();   // told through On()
        } else if (Early is not null) {
            Early = null;
            Understood();
            Item(new() { ["kind"] = "notice", ["text"] = Lang.Of("已停止", "Stopped") });
            Ended("stopped");
        } else if (Text(Status["phase"]) == "error") {   // no task came of it
            Patch(("phase", "idle"), ("task", null), ("error", null));
        }
    }

    public async Task Close() {
        Jobs.Closed = true;
        Stop();
        desktop.Halt();
        await Task.Yield();   // what the stop set going comes first, as with asyncio.gather()
        await Jobs.Close();
        await Task.WhenAll(Mic.Close(), Commands.Close());   // the shell asked the user before, if any run
        Parser.Close();
        var most = TimeSpan.FromSeconds(5);
        // As asyncio.run() waits for its threads: a file may just be put back, or what a command changed be noted.
        await Task.WhenAll(Over.Wait().WaitAsync(most), Task.WhenAny(Task.WhenAll(threads), Task.Delay(most)));
    }
}
