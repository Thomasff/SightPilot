using System.Text.Json.Nodes;

namespace SightPilot.Agent;

/// <summary>What the user said as it stands in the trunk; Message is null where it came from a task that broke off.</summary>
public sealed class Said(JsonObject? message, string text) {
    public JsonObject? Message { get; set; } = message;
    public string Text => text;
}

/// <summary>How a task is to run, see Session.</summary>
public sealed class SessionOptions {
    public string SlowThink { get; init; } = "low";
    /// <summary>Sees every log entry.</summary>
    public Action<string, JsonObject>? Hook { get; init; }
    public double IdleS { get; init; } = 3.0;
    /// <summary>Keep the call running while the user talks, see Hear().</summary>
    public bool Listen { get; init; }
    /// <summary>"append" or "full"</summary>
    public string Views { get; init; } = "append";
    /// <summary>The goal came from the open microphone.</summary>
    public bool Voice { get; init; }
    public IReadOnlyList<string> Past { get; init; } = [];
    /// <summary>A real user is there: questions and errors wait for them however long it takes, and running into a limit is a
    /// question too. Otherwise the task ends once IdleS went by.</summary>
    public bool Patient { get; init; }
    /// <summary>A message from the background the task starts with, in place of the user's words, which are then those that job had.</summary>
    public string Opening { get; init; } = "";
    public IReadOnlyList<string> Words { get; init; } = [];
    /// <summary>When the user last used the computer (Clock.Now).</summary>
    public double? Touched { get; init; }
    /// <summary>Sums up the record of the conversation too, when the task is: Past from then on. With it Past is taken whole, and holds the memory of apps.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<string>>>? SumPast { get; init; }
    /// <summary>After trouble the slow layer is reminded of its notes, see NoteHint.</summary>
    public bool Noting { get; init; }
    /// <summary>Asked each time the user says something during the task: whether the slow layer is to be reminded then too.</summary>
    public Func<bool>? Interjected { get; init; }
}

/// <summary>The module constants of core.py that its tests change. Everything else there is a const.</summary>
public sealed class Pace {
    // Settled: unchanged for SettleMs once anything changed; while nothing has, wait up to FirstMs for a change to start
    // (an app that thinks before redrawing would otherwise look as if the action did nothing). What never rests, such as a
    // video, is given up after SettleCapMs, or SettleLongMs where more depends on it, see Executor.LongSettle.
    public int SettleMs = 150, FirstMs = 400, SettleCapMs = 1500, SettleLongMs = 3000, PollMs = 50;
    // QuietS: once the user's hands rest this long and the view is as it was, the task carries on unasked (an accidental
    // touch). MailS: if no call comes along for this long, the steps still to come are left and one is made for what the
    // background tells. ActiveS: who used the computer this recently is asked before a task that waited takes it from them.
    // StepGapS: between steps, for a dialog the last one opened to come up before the next goes into it.
    public double QuietS = 1.5, MailS = 10, ActiveS = 30, StepGapS = 0.05;
    /// <summary>No question on the screen can be answered sooner than this (Host.ArmS): what took less asked the user nothing.</summary>
    public double AskedS = 0.6;
    /// <summary>A model call that fails (no connection, busy server) is made again after these pauses, then the user is told.</summary>
    public double[] RetryS = [1, 4];
    public long MaxTokens = Session.MaxTokens;
    // With a real user (see SessionOptions.Patient) the counts stop nothing: a long task is no sign of trouble, and MaxTokens
    // bounds it. If they are set all the same, the assistant asks past them whether to go on.
    public int MaxActions = 40, MaxCalls = 80, PatientActions = int.MaxValue, PatientCalls = int.MaxValue;
    // Compaction folds old observations (full views, pictures) into notes; actions, results, the user's words and the
    // model's replies stay in order. Kept: the latest view and picture of each window and the observations of the last Recent
    // messages. Past the soft limit, at the next slow call (a natural boundary), it folds only if that pays for itself (see
    // Worth()); past the hard limit it folds before the next call whatever the price, since length then risks the model's
    // quality. Views and pictures share one limit in tokens; past PictureCount pictures it is hard too.
    // Hard: long Office tasks stayed right with 134k characters of trunk (57k tokens) and no fold (2026-12-20). Up to 20
    // older pictures of the same window did not mislead the model while the newest sat by the question.
    public int SoftTokens = 20000, HardTokens = 60000, PictureCount = 20, Recent = 3;
    /// <summary>Price of an uncached input token over a cached one, the same for deepseek-flash at and off peak (2026-12-20).</summary>
    public double MissOverHit = 50;
    /// <summary>Views and results, measured on the long Office tasks.</summary>
    public double CharsPerToken = 2.3;
    /// <summary>FoldViews false: only pictures fold (appended views never do). Batch: lists of steps are offered.</summary>
    public bool FoldViews = true, Batch = true;
    // A summary replaces the old part of the trunk. Simulated on a real day of use: 60,000 to 80,000 tokens cost the least,
    // all within a few percent. From SumTokens on the model is asked every RemindEvery calls whether a stage is over, and a
    // wait for the user or the screen is taken as one; at SumHard it happens regardless. SumKeep: messages before the summary
    // that stay as they are, about three steps. SumRetry: after one that failed, this many more tokens before the next.
    // SumPast: the record of the conversation before the task, apart from that; a quarter of it is enough when the task is summed up.
    // SlowAfterSum: the slow layer goes on from a summary, as the fast one does so without reading again what it has to follow.
    public bool SlowAfterSum = true;
    public int SumPast = 20000, SumTokens = 60000, SumHard = 70000, RemindEvery = 5, SumKeep = 6, SumRetry = 8000;
    /// <summary>SumPast, or less with a model that takes less.</summary>
    public int SumPastAt(int? room) => room is int most and not 0 ? Math.Min(SumPast, most / 6) : SumPast;
    /// <summary>What is left must be at most this share, or the price is not worth paying.</summary>
    public double SumGain = 0.6;
    /// <summary>What tells the model the time.</summary>
    public Func<string> Clock = Replies.Clock;
    // time.monotonic and asyncio.sleep, for tests that simulate the time. Sleep never goes on at once.
    public Func<double> Now = () => Agent.Clock.Now;
    public Func<double, Task> Sleep = s => Task.Delay(Math.Max(1, (int)Math.Ceiling(1000 * s)));
}

/// <summary>What of a Session the microphone uses; tests stand in for it.</summary>
public interface IListener {
    string? Status { get; }
    void Hear();
    void Misheard();
    void Say(string text, bool voice = false);
}

/// <summary>One task: core.Session. All on the loop.
///
/// Fast/slow controller for mid-task corrections, independent of any app.
/// Timing is local: a user utterance bumps the version, abandons the model call in flight and stops dispatch once the current
/// atomic action ends; a reply from an older version is never executed. The user's own keys, clicks and wheel pause the task
/// the same way (takeover, see Grab()). Meaning is the model's: the slow layer rewrites intent and plan from the user's own
/// words, the fast layer only follows the latest intent and reports when it cannot.
///
/// The trunk is append-only (facts only). Each request adds one trailing role message that is dropped afterwards, and
/// reasoning is never written back, so the trunk keeps hitting the prefix cache. The one exception is compaction (see
/// Splice()): the model sums up the trunk in the background while the task goes on, and the summary then takes the place of
/// what it covers, all at once.</summary>
public sealed partial class Session : IListener {
    /// <summary>Tokens one instruction may use, in and out, cached ones too, before the user is asked whether to go on. This is
    /// what bounds a long task: with a real user calls and actions are not limited.</summary>
    public const long MaxTokens = 10_000_000;
    /// <summary>Steps in one list, seconds of a plain wait, as told in BatchDoc.</summary>
    internal const int MaxBatch = 10, MaxWaitS = 10;
    /// <summary>How long a wait at the end of a list goes on if it does not say: the model has not seen what the steps before it did.</summary>
    const int ListedMaxS = 60;
    /// <summary>A permission prompt this soon after an action is taken to come from it.</summary>
    const double CauseS = 15;
    internal const int MaxInvalid = 2;
    /// <summary>The pause is as long as the service asks for, but past this the user is told at once.</summary>
    internal const int MaxAfterS = 30;
    /// <summary>What the account or the request itself is refused for is told at once: trying again changes nothing.</summary>
    static readonly HashSet<string> RefusedFor = ["http-400", "http-401", "http-402", "http-403", "http-404", "http-422", "http-quota", "http-few"];
    /// <summary>Failed actions on the same thing before the assistant must stop and ask, and in a row, whatever they were on;
    /// looking in between does not start the count anew.</summary>
    internal const int MaxFails = 3, MaxRow = 5;
    /// <summary>Looks in a row with nothing done: from the first the slow layer decides, at the second it asks.</summary>
    internal const int LooksTold = 3, MaxLooks = 8;
    /// <summary>A wait with one of these ends when something happened, see Watch().</summary>
    static readonly string[] Waits = ["until", "run", "agent"];
    /// <summary>Executors start a refusal note like this: the step needs the user's permission. SaidNo, in such a note: the user
    /// was asked and has decided.</summary>
    static bool IsBlocked(string note) => note.StartsWith("已拦截", StringComparison.Ordinal) || note.StartsWith("Blocked", StringComparison.Ordinal);
    /// <summary>What the model only wrote wrong: it says nothing about the app.</summary>
    static bool IsMalformed(string note) => ((string[])["动作格式不对", "Wrong action format", "The action is malformed", "没有执行：缺 cwd", "Not done: cwd is missing"])
        .Any(x => note.StartsWith(x, StringComparison.Ordinal));
    static bool SaidNo(string note) => note.Contains("用户没有同意", StringComparison.Ordinal) || note.Contains("the user did not allow", StringComparison.OrdinalIgnoreCase);

    /// <summary>NeedSlow as the task begins.</summary>
    static bool Begins(string? why) => why is "任务开始" or "The task begins";

    /// <summary>Text that more is put after: notes and the model's own words in English may end with a full stop.</summary>
    static string Bare(string? text) => Lang.En ? (text ?? "").TrimEnd('.', ' ') : text ?? "";

    /// <summary>The user's words as they stand in the trunk.</summary>
    static string Quoted(string text) => Lang.Of($"「{text}」", $"“{text}”");

    public string Goal { get; }
    public Executor Ex { get; }
    readonly AskModel model;
    readonly SessionOptions options;
    readonly Pace pace;

    // What the host sets or looks at. The rest of the state is internal, under the names it has in Python, for the tests.
    public string? Status { get; internal set; }
    /// <summary>From the user's first touch until they let go, see Hold().</summary>
    public bool Paused { get; internal set; }
    /// <summary>The user is in the assistant's own input box, see Compose().</summary>
    public bool Typing { get; internal set; }
    public bool Speaking { get; internal set; }
    /// <summary>Ended, or waiting for an answer.</summary>
    public bool Resting { get; internal set; }
    public int Version { get; internal set; }
    /// <summary>Tokens since the user last spoke.</summary>
    public long Spent { get; set; }
    /// <summary>Tokens the model takes, if the user told, see Sums().</summary>
    public int? Room { get; set; }
    /// <summary>The next slow call comes with NoteHint: after trouble, and now and then after what the user said.</summary>
    bool hint;
    /// <summary>From a wait on a condition or for a command until the next action starts the computer is the user's too: touching
    /// it is no takeover (see Watch(), Command()). Set to what shows whether they changed something meanwhile, "pixels" or
    /// "view", or "agent" after a wait for the background: that may have been long, so the user is asked first if they are at
    /// the computer (see Offer(); Accepted: their answer). Else null.</summary>
    public string? Shared { get; set; }
    /// <summary>Why the slow layer is to be asked next; null or "" if it need not be.</summary>
    public string? NeedSlow { get; set; }
    /// <summary>The user's words in the trunk.</summary>
    public List<Said> Said { get; set; } = [];
    public bool? Accepted { get; set; }
    /// <summary>Said, and not in the trunk yet.</summary>
    public List<(string Text, bool Voice)> Inbox { get; internal set; } = [];
    /// <summary>What no slow reply has taken up yet.</summary>
    public List<string> Latest { get; internal set; } = [];
    public List<JsonObject> Log { get; } = [];
    public List<JsonObject> Trunk { get; internal set; } = [];
    /// <summary>What the task is, or was, resting on.</summary>
    public string? Idle { get; internal set; }
    /// <summary>A step that needs the window waits, see Left.</summary>
    public bool Barred { get; internal set; }
    /// <summary>A step waits until the user's hands rest, see Yield().</summary>
    public bool WaitsForHands { get; internal set; }

    internal int MaxActions, MaxCalls;
    // A model call that failed, see Trouble().
    internal string? Broken;
    internal int? BusyFor;
    /// <summary>What the service said of it.</summary>
    internal string? BrokenSaid;
    internal int Troubles;
    internal bool Again;
    internal readonly Signal Heard = new(), Wake = new();
    // Kept: a reply of which nothing was done, for the slow layer to see. Doing: the action under way.
    internal string? Kept;
    internal JsonObject? Doing;
    /// <summary>The view last written into the trunk.</summary>
    internal string? LastView;
    /// <summary>What was last written of each window. "full" writes each changed view whole; "append" writes it as its changes
    /// against the same window's last view, never editing what was sent. Under append views are never folded: later changes
    /// build on them.</summary>
    internal readonly OrderedDictionary<string, Seen> Seen = [];
    /// <summary>Tokens written into the trunk so far.</summary>
    internal double Written;
    /// <summary>Observations in the trunk, oldest first, and those made for the next message. Views are numbered here; pictures by
    /// the executor, which numbers them in the order Picture() hands them over.</summary>
    internal List<Obs> Obs = [], NewObs = [];
    internal int Views, Pics;
    /// <summary>Whether the view was read just now, after an action or with the user's words. Otherwise a model call went by with
    /// no action, and a view that changed since then was changed by someone else (see Ask()).</summary>
    internal bool Fresh;
    /// <summary>Steps in the latest slow plan, and the step the fast layer last said it was on.</summary>
    internal int Plan, Step;
    /// <summary>That step as it is told: true counts as 1 but reads "True", and it may be longer than an int.</summary>
    string? stepTold;
    /// <summary>Past the hard limit with nothing worth folding, already logged.</summary>
    internal bool Over;
    /// <summary>Input tokens of the last call, and Written then, see Size().</summary>
    internal (double Tokens, double Written)? Sized;
    /// <summary>The last full slow reply.</summary>
    internal Said? Planned;
    /// <summary>Summing up: the task under way with the trunk's length when it began.</summary>
    internal (Task<(Reply Reply, long Took)> Task, int N)? Summary;
    CancellationTokenSource? summaryCancel;
    /// <summary>The record of the conversation before this task.</summary>
    IReadOnlyList<string> past;
    /// <summary>The model called a stage over; the last summary failed.</summary>
    internal bool StageOver, SumFailed;
    /// <summary>Calls since it was last asked whether one is.</summary>
    internal int Unasked;
    /// <summary>The size to reach before trying again after a failure.</summary>
    internal double SumAfter;
    /// <summary>Everything the user said, for the executor's scope checks.</summary>
    internal List<string> Words;
    /// <summary>The last slow reply neither did nor said anything, though its plan went on, see Pause().</summary>
    internal bool Silent;
    /// <summary>Marks in a row that named something that could not be circled.</summary>
    internal int Missed;
    /// <summary>The goal may have changed: the next slow reply must write intent and plan anew.</summary>
    internal bool Replan = true;
    /// <summary>The last slow reply was all thinking, cut at the cap: the next one goes without.</summary>
    internal bool Overthought;
    internal int Calls, Actions, Invalid, Fails;
    internal bool Stuck;
    /// <summary>Command and folder, and how many times, of the last command where it failed and nothing was done since.</summary>
    internal ((string Command, string Folder) Which, int Times)? Flop;
    /// <summary>What the slow layer was told when it had to stop, see Halt().</summary>
    internal string Halted = "";
    /// <summary>Already told that it stopped without telling the user why.</summary>
    internal bool NeedWords;
    /// <summary>Steps the user said no to since they last spoke.</summary>
    internal int Refused;
    /// <summary>What an action was on and how often it failed since the user last spoke, see Failed().</summary>
    internal List<(string What, int Times)> Tries = [];
    /// <summary>Looks in a row with nothing done in between.</summary>
    internal int Looks;
    // Takeover. Touches: what they did; Held: the reply of the call that was in flight, used only if nothing changed meanwhile.
    // Go, Spoke: they said to carry on, or said something, and did not touch anything since; the later act counts.
    // Touched: when they last did something; Stirred: or moved the mouse. OnlyMoved: that is all they did in this takeover.
    // Yielding: a step waits for their hands to rest. Cut: they had taken over by the end of the last action.
    internal bool Spoke, Go;
    internal List<string> Touches = [];
    internal double Touched;
    double movedAt;
    internal double Stirred => Math.Max(Touched, movedAt);
    internal bool OnlyMoved, Yielding, Cut;
    internal (string Layer, Reply Reply, int V)? Held;
    /// <summary>When the last wait saw how things are, or the result of a command was written.</summary>
    internal double Told;
    /// <summary>The user took over and went to another window: that one is theirs until they come back, speak or give leave. What
    /// they do there is no takeover, and what needs no window goes on.</summary>
    internal bool Left;
    /// <summary>The background has something to tell.</summary>
    internal readonly Signal Mail = new();
    /// <summary>When the user last stopped speaking or using the computer: MailS counts from there.</summary>
    internal double Freed;
    /// <summary>A question to the user is still open though the background woke the task.</summary>
    internal bool Asked;
    /// <summary>Speech that came to nothing (see Misheard()), and what the user's onset kept from starting, to start after all.</summary>
    internal bool Unheard;
    internal (List<JsonObject> Steps, int V, string Layer)? Undone;
    /// <summary>How things stood before words from the open microphone, to go back to if they were not meant for us, see Ignore().</summary>
    internal Before? Before;
    /// <summary>Windows asks the user for permission, where we neither see nor reach anything, see Cover(). Uncovered: it did
    /// since the model was last told.</summary>
    internal bool Covered, Uncovered;
    /// <summary>The latest action and when it was, which may be what Windows asks about; and what it is taken to be.</summary>
    internal (JsonObject? Act, double At) Lately;
    internal JsonObject? Blame;
    readonly double t0;

    public Session(string goal, Executor ex, AskModel model, SessionOptions? options = null, Pace? pace = null) {
        (Goal, Ex, this.model, this.options, this.pace) = (goal, ex, model, options ??= new(), pace ??= new());
        past = options.Past;
        bool opening = options.Opening != "";
        (MaxActions, MaxCalls) = options.Patient ? (pace.PatientActions, pace.PatientCalls) : (pace.MaxActions, pace.MaxCalls);
        Heard.Set();
        Trunk.Add(Message("system", System + ex.ActionsDoc + (pace.Batch && ex.BatchVerbs is { Count: > 0 } ? BatchDoc : "")));
        Unasked = pace.RemindEvery;
        Words = opening ? [.. options.Words] : [goal];
        if (!opening) Latest.Add(goal);
        NeedSlow = opening ? Lang.Of("后台来了消息", "A message came from the background") : Lang.Of("任务开始", "The task begins");
        if (opening) Shared = "agent";
        Told = pace.Now();
        Touched = options.Touched ?? 0;
        t0 = pace.Now();
    }

    // ---------- user side ----------

    /// <summary>The user started talking; the words are not known yet. Dispatch stops once the atomic action in flight ends. By
    /// default the model call is abandoned now. With Listen it runs on, the moment is written into the trunk where it happened,
    /// and whatever the call produced while the user talked goes to the slow layer, unexecuted, together with the words.</summary>
    public void Hear() {
        if (Speaking) return;
        (Speaking, Unheard) = (true, false);
        Heard.Clear();
        Emit("onset");
        if (options.Listen) {
            string during = Doing is { Count: > 0 } ? Lang.Of("，此时正在执行 ", ", while this was being done: ") + PyJson.Write(Doing) : "";
            Add("user", Lang.Of($"（用户开始说话，还没听清{during}）", $"(The user began to speak, the words are not known yet{during})"));
        } else {
            Version++;
            Wake.Set();
        }
    }

    /// <summary>Nothing was said after all: a noise, or speech that could not be made out. The task goes on where it stopped, with
    /// no model call if the view is as it was (see CarryOn()).</summary>
    public void Misheard() {
        if (!Speaking) return;
        (Speaking, Unheard, Freed) = (false, true, pace.Now());
        if (options.Listen) Add("user", Lang.Of("（没有听清内容）", "(could not make out any words)"));
        if (Inbox.Count == 0) Wake.Clear();
        Emit("misheard");
        Heard.Set();
    }

    /// <summary>A user utterance, heard in full.</summary>
    /// <param name="voice">Recognized from the open microphone, unseen by the user, so the model is told it may be wrong or meant
    /// for someone else.</param>
    public void Say(string text, bool voice = false) {
        Speaking = Typing = false;
        Spoke = true;
        Heard.Set();
        Version++;
        Words.Add(text);
        Inbox.Add((text, voice));
        if (options.Interjected?.Invoke() == true) hint = true;
        Emit("user", [("text", text), ("v", Version), .. voice ? [("voice", true)] : Array.Empty<(string, JsonNode?)>()]);
        Wake.Set();
    }

    /// <summary>The user's own key, click or wheel. Nothing new is dispatched until they let go; a model call in flight runs on and
    /// its reply is held. The executor drops its own input not yet sent by itself. Ignored once the task is resting (ended, or
    /// waiting for an answer): the user's hands are their own then. So they are during a wait on a condition, and in another
    /// window they went to.</summary>
    /// <param name="what">Tells the model what it was; null: nothing worth telling, such as a bare Shift.</param>
    /// <param name="elsewhere">This was not in the window the task is in.</param>
    /// <param name="moved">They only moved the mouse. That changes nothing, so it takes back no leave they gave, such as when the
    /// mouse leaves the button for it, and the task carries on by itself.</param>
    public void Grab(string? what = null, bool elsewhere = false, bool moved = false) {
        if (Resting || Status is not null || Paused && Left && elsewhere) return;
        if (moved) movedAt = pace.Now();
        else Touched = pace.Now();
        if (!moved || !Paused && !WaitsForHands) Go = Spoke = false;
        if (!moved) OnlyMoved = false;
        if (!string.IsNullOrEmpty(what)) Touches.Add(what);
        Left = Left && elsewhere;
        if (Shared is not null || Left) return;
        if (Paused || moved && Yielding) return;
        Paused = true;
        OnlyMoved = moved;
        Emit("grab", [("what", what), .. moved ? [("moved", true)] : Array.Empty<(string, JsonNode?)>()]);
    }

    /// <summary>The user's touches as they are told: an executor may still have to read what some were on.</summary>
    Task<IReadOnlyList<string>> Named(IReadOnlyList<string> touches) => touches.Count > 0 ? Ex.Named(touches) : Task.FromResult(touches);

    /// <summary>The user is in the assistant's own input box or left a draft there: nothing goes on until they send it or clear the
    /// box. After that the usual quiet spell follows, as after a touch.</summary>
    public void Compose(bool on) {
        if (on == Typing) return;
        Typing = on;
        if (on) Go = Spoke = false;
        if (Resting || Status is not null) return;
        Touched = pace.Now();
        if (!on || Shared is not null || Paused) return;
        Paused = true;
        Emit("grab", ("what", null));
    }

    /// <summary>The user says to carry on after a takeover (the product's continue button). It gives up a draft too, and leaves the
    /// window to the assistant.</summary>
    public void GoOn() {
        Typing = Left = false;
        Go = Paused || WaitsForHands;
    }

    /// <summary>Windows' permission prompt came up or went. Nothing is done and no model asked while it is there; only what is being
    /// waited for goes on.</summary>
    public void Cover(bool on) {
        if (on == Covered) return;
        Covered = on;
        if (Status is not null) return;
        if (on && !Resting) {
            var ours = Doing is { Count: > 0 } && !In(Replies.Reading, Doing["do"]) ? Doing
                : pace.Now() - Lately.At < CauseS && Touched < Lately.At ? Lately.Act : null;
            (Uncovered, Blame) = (true, ours);
            Emit("covered", ("act", ours?.DeepClone()));
        } else if (!on && Uncovered) {
            Emit("uncovered", ("act", Blame?.DeepClone()));
        }
    }

    /// <summary>Wait until the prompt is gone. Whether there was one.</summary>
    async Task<bool> Clear() {
        bool was = Covered;
        while (Covered && Status is null) await Poll();
        return was && !Covered;
    }

    /// <summary>Tell the model of the prompt once it is gone.</summary>
    /// <param name="reply">What it answered meanwhile, not done.</param>
    async Task Uncover(Reply? reply = null) {
        await Clear();
        if (Status is not null || !Uncovered) return;
        var by = Blame;
        Uncovered = false;
        string meant = reply is not null ? Lang.Of("你刚才的回复没有执行：", "Your last reply was not carried out: ") + Replies.OwnWords(reply.Raw) + "\n" : "";
        string cause = by is { Count: > 0 } ? Lang.Of("可能是这一步引起的：", "possibly because of this step: ") + PyJson.Write(by)
            : Lang.Of("不确定是什么引起的，也可能是用户自己的操作", "it is not certain why, it may also have been something the user did");
        Add("user", meant + Lang.Of($"Windows 刚才弹出了权限确认，{cause}。用户已经处理完，但不知道选了“是”还是“否”，按现在的界面判断。",
            $"Windows just showed a permission prompt, {cause}. The user has dealt with it, but it is not known whether they chose “Yes” or “No”: judge by the view as it is now."));
        Fresh = false;   // the view may have changed: see Ask()
        if (string.IsNullOrEmpty(NeedSlow)) NeedSlow = Lang.Of("Windows 刚弹过权限确认", "Windows just showed a permission prompt");
    }

    /// <summary>The user says to try again after an error.</summary>
    public void Retry() {
        if (!Resting || Idle != "error") return;
        Again = true;
        Wake.Set();
    }

    /// <summary>Esc twice: the task ends now; a call in flight is abandoned.</summary>
    /// <param name="status">"left": it only waited for the background and the user went to another conversation.</param>
    public void Stop(string status = "stopped") {
        if (Status is not null) return;
        Status = status;
        Version++;
        Emit(status == "stopped" ? "stop" : "leave");
        Wake.Set();
        Heard.Set();   // also in the middle of a sentence
    }

    // ---------- bookkeeping ----------

    internal long Ms() => Whole(1000 * (pace.Now() - t0));

    /// <summary>round(v)</summary>
    static long Whole(double v) => (long)Math.Round(v, MidpointRounding.ToEven);

    Task Poll() => pace.Sleep(pace.PollMs / 1000.0);

    void Emit(string kind, params (string Key, JsonNode? Value)[] info) {
        var entry = new JsonObject { ["t"] = Ms(), ["kind"] = kind };
        foreach (var (key, value) in info) entry[key] = value;
        Log.Add(entry);
        options.Hook?.Invoke(kind, entry);
    }

    internal static JsonObject Message(string role, JsonNode content) => new() { ["role"] = role, ["content"] = content };

    /// <summary>What a message says: with pictures, its first part.</summary>
    static string TextOf(JsonObject m) => (m["content"] is JsonArray parts ? parts[0]!["text"]! : m["content"]!).GetValue<string>();

    static JsonObject TextPart(string text) => new() { ["type"] = "text", ["text"] = text };

    static JsonObject PicturePart(string url) => new() { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = url } };

    static string UrlOf(JsonNode? part) => part!["image_url"]!["url"]!.GetValue<string>();

    internal void Add(string role, JsonNode content) {
        var m = Message(role, content);
        Trunk.Add(m);
        Written += Tokens(m);
        foreach (var o in NewObs) {   // observations made for this message
            o.Msg = m;
            Obs.Add(o);
        }
        NewObs = [];
    }

    string Window() => Ex.Where();

    /// <summary>The view for the trunk: numbered, in full or (append) as changes against the same window's last view, or a note when it
    /// is the same as the last one written there.</summary>
    /// <param name="full">In full whatever the rules say.</param>
    internal string Screen(string view, bool full = false) {
        if (view == LastView && !full) return Lang.Of("无变化", "no change");
        LastView = view;
        Views++;
        string window = Window(), block;
        Seen? prev = Seen.GetValueOrDefault(window), now;
        string? delta = null;
        if (options.Views == "append" && prev is not null && !full) {
            // Share of the changes allowance used: past it, or after a gap that shrinks as it fills, start over in full.
            double used = Math.Max(prev.K / (double)FullEvery, prev.Chars / (double)prev.Full);
            double gap = Written - prev.At;
            if (used < 1 && gap <= GapTokens * (1 - used)) delta = Replies.ViewDelta(prev.View, view);
        }
        if (delta is null) {
            block = Lang.Of("界面", "View") + $" {Views}\n{view}";
            now = new(Views, view, 0, 0, Math.Max(1, PyText.Len(view)), 0);
        } else {
            block = delta != "" ? Lang.Of($"界面 {Views}：界面 {prev!.N} 按下面改动（- 去掉，+ 加上）\n{delta}", $"View {Views}: View {prev.N} with these changes (- gone, + new)\n{delta}")
                : Lang.Of($"界面 {Views}：与界面 {prev!.N} 相同", $"View {Views}: the same as View {prev.N}");
            now = prev with { N = Views, View = view, K = prev.K + (delta != "" ? 1 : 0), Chars = prev.Chars + PyText.Len(delta) };
        }
        Seen[window] = now with { At = Written + PyText.Len(block) / pace.CharsPerToken };   // its message is written right after
        NewObs.Add(new("view", Views, window, PyText.Len(block)) { Block = block, View = view, Delta = delta is not null });
        return block;
    }

    /// <summary>Record a picture that goes into the next message.</summary>
    internal void Pictured(string uri) {
        Pics++;
        NewObs.Add(new("pic", Pics, Window(), Replies.PictureTokens(uri)) { Url = uri });
    }

    // Reading what the model wrote, where a field may hold anything.

    static string? Verb(JsonObject a) => Replies.Said(a["do"]);

    /// <summary>o in set, which there is an error for what cannot be in one.</summary>
    static bool In(IReadOnlySet<string> set, JsonNode? o) => set.Count > 0 && (o is JsonArray or JsonObject
        ? throw new InvalidOperationException("unhashable: " + PyJson.Write(o)) : Replies.Said(o) is { } s && set.Contains(s));

    static bool Conditional(JsonObject a) => Waits.Any(a.ContainsKey);

    /// <summary>str(o)</summary>
    static string Str(JsonNode? o) => Host.Left.Str(o);

    static bool Asks(JsonNode? text) => Replies.Truthy(text) && Str(text).AsSpan().ContainsAny('?', '？');

    static JsonArray Listed(IEnumerable<JsonNode> steps) => [.. steps.Select(a => a.DeepClone())];
}

/// <summary>What was last written of a window: its view and number; since its last full view the changes written (K), their length
/// (Chars) and the full view's length (Full); and the trunk tokens written up to it (At).</summary>
sealed record Seen(int N, string View, int K, int Chars, int Full, double At);

/// <summary>A view or picture in the trunk. Size: characters of a view, tokens of a picture. Block: how the view stands there.
/// Delta: only as changes.</summary>
sealed class Obs(string kind, int n, string window, int size) {
    public string Kind => kind;
    public int N => n;
    public string Window => window;
    public int Size { get; set; } = size;
    public JsonObject? Msg { get; set; }
    public string? Block { get; set; }
    public bool Folded { get; set; }
    public string? View { get; init; }
    public bool Delta { get; init; }
    public string? Url { get; init; }
}

/// <summary>What of a Session goes back to how it was when words were not meant for it.</summary>
sealed class Before {
    public required int Calls, Actions, Invalid, Fails, Looks, Refused;
    public required List<(string What, int Times)> Tries;
    public required ((string Command, string Folder) Which, int Times)? Flop;
    public required bool Stuck, Left, Replan, Asked;
    public required string Halted;
    public required long Spent;
    public required string? Shared, NeedSlow, Idle;
    public required bool? Accepted;
    public required List<string> Words;
    public required List<Said> Said;
}
