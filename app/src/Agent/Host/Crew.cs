using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What a crew needs of the host, see crew.Crew and jobs.Hooks.</summary>
public interface IHooks {
    /// <summary>null without a key.</summary>
    IModel? Model();
    /// <summary>Tokens the model takes, if the user told.</summary>
    int? Context();
    IKit Toolkit(Worker worker);
    void Changed(Crew crew);
    void Message(Crew crew, Message m);
    /// <summary>Whether the limit is reached.</summary>
    bool Spend(Crew crew, JsonObject? usage);
    /// <summary>For the system message: the same in every conversation, or it and the tools after it are not cached.</summary>
    string About();
    /// <summary>The day, the folders and what is kept of them.</summary>
    string Here() => "";
    /// <summary>The user's preferences and rules, "" for none.</summary>
    string Wishes() => "";
    void Trail(Worker worker, JsonObject entry);
}

/// <summary>From a worker to the main agent. ToString() is how it is told.</summary>
public sealed class Message(Worker worker, string kind, string text, string? then = null) {
    public Worker Worker => worker;
    /// <summary>note, question or result</summary>
    public string Kind => kind;
    public string Text => text;
    /// <summary>What the main agent still has to do, with a result it can act on.</summary>
    public string? Then { get; set; } = then;
    public string State { get; } = worker.State;
    public IReadOnlyList<string> Files { get; } = kind == "result" ? [.. worker.Fresh] : [];
    public double At { get; } = Clock.Now;

    public override string ToString() {
        string who = Lang.Of($"子 Agent {worker.Id}（{worker.Title}）", $"Helper agent {worker.Id} ({worker.Title})");
        string head = kind switch { "note" => Lang.Of($"{who}说", $"{who} says"), "question" => Lang.Of($"{who}提问，停下来等回答",
            $"{who} has a question and has stopped to wait for the answer"), _ => Lang.Of($"{who}{Worker.States[State]}了，它说", $"{who}: {Worker.States[State]}. It says") };
        var rows = new List<string> { Lang.Of($"{head}（不是用户的话）：\n{text}", $"{head} (not the user's words):\n{text}") };
        if (kind == "result") rows.Add(Files.Count > 0 ? Lang.Of($"它这次改过的文件（程序记录）：{Crew.Named(Files)}",
            $"Files it changed this time (recorded by the program): {Crew.Named(Files)}") : Lang.Of("它这次没有改过文件（没声明的命令改动记录不到）",
                "It changed no files this time (changes that a command made without declaring them cannot be recorded)"));
        if (Crew.Hints.TryGetValue(State, out string? hint)) rows.Add(hint);
        if (!string.IsNullOrEmpty(Then)) rows.Add(Lang.Of($"派它时定好你接着要做的：{Then}", $"When you sent it out, this was set as what you do next: {Then}"));
        else if (kind == "result") rows.Add(Lang.Of("用户已经看到这个结果，不用转述。你没有别的要做就结束",
            "The user has already seen this result; no need to repeat it. If you have nothing else to do, finish"));
        return string.Join('\n', rows);
    }
}

/// <summary>What tests change, to be in less of a hurry or more.</summary>
public sealed class CrewPace {
    /// <summary>Nobody waits for the next click here, so longer than the main agent.</summary>
    public double[] RetryS = [2, 8, 30];
    /// <summary>For a tool to end by itself once stopped.</summary>
    public double GraceS = 5;
    /// <summary>The last rounds stay as they are when the context is summed up, if they are not longer than this.</summary>
    public int KeepRounds = 3, KeepChars = 60_000;
}

/// <summary>The workers of one conversation: who works, who waits, and what goes between them and the main agent.
/// All on the loop. The conversation owns them, not a task: a task may end while one goes on.</summary>
public sealed partial class Crew {
    internal const int Rounds = 10;    // messages from the main agent without a new word of the user's
    const int Listed = 10;             // in the roster, besides those that are live
    const int NamedFiles = 20;         // changed files named in one message or row
    public static int TitleChars => Lang.En ? 40 : 20;  // taken from the task where none was given. English needs about twice the letters
    public static readonly string[] Alive = ["working", "queued", "asking"];   // LIVE
    internal static Dictionary<string, string> Hints => Lang.En ? HintsEn : HintsZh;
    static readonly Dictionary<string, string> HintsZh = new() {
        ["stopped"] = "上下文留着，可以叫醒它接着做", ["halted"] = "是用户停掉的，用户再开口之前不能叫醒它",
        ["left"] = "上下文留着，用户要接着做时可以叫醒它",
    }, HintsEn = new() {
        ["stopped"] = "Its context is kept; you can wake it to go on", ["halted"] = "The user stopped it; it cannot be woken until the user speaks again",
        ["left"] = "Its context is kept; you can wake it when the user wants it to go on",
    };

    readonly IHooks? hooks;
    int rounds;
    bool closed;

    /// <param name="folder">history\[conversation], or null to keep nothing.</param>
    /// <param name="hooks">null where the workers are only read from the disk.</param>
    /// <param name="last">Numbers up to this one are taken, such as by the old records of a copied conversation.</param>
    public Crew(string? folder, IHooks? hooks, int last = 0) {
        Folder = string.IsNullOrEmpty(folder) ? null : PyPath.NormPath(folder);
        this.hooks = hooks;
        foreach (string path in Kept()) {
            if (FileName().Match(PyPath.SplitExt(PyPath.BaseName(path)).Root) is not { Success: true } m) continue;
            last = Math.Max(last, int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            if (Worker.Load(this, path) is { } w) Workers.Add(w);
        }
        Workers.Sort((a, b) => Number(a).CompareTo(Number(b)));
        Last = last;
        static int Number(Worker w) => int.Parse(w.Id[1..], CultureInfo.InvariantCulture);
    }

    [GeneratedRegex(@"^a([0-9]{1,9})\z")] private static partial Regex FileName();

    List<string> Kept() {
        try {
            return Folder is null ? [] : [.. Directory.EnumerateFileSystemEntries(PyPath.Join(Folder, "agents"), "a*.jsonl")];
        } catch (Exception e) when (FileErrors.Any(e)) {
            return [];
        }
    }

    public string? Folder { get; private set; }
    public IHooks Hooks => hooks!;
    /// <summary>Tokens the model takes, if anybody told.</summary>
    internal int? Room => hooks?.Context();
    public CrewPace Pace { get; init; } = new();
    public int Last { get; private set; }
    public List<Worker> Workers { get; } = [];
    /// <summary>Those of the workers that wait for a turn.</summary>
    internal List<Worker> Line { get; private set; } = [];
    /// <summary>Messages not told yet, oldest first.</summary>
    public List<Message> Waiting { get; } = [];
    /// <summary>Pictures by name, as they are sent.</summary>
    internal Dictionary<string, string> Shots { get; } = [];
    public bool Held { get; private set; }
    /// <summary>Set, and replaced, whenever something is not what it was.</summary>
    internal Signal Moved { get; private set; } = new();

    // ---------- for the main agent ----------

    public Worker Dispatch(string task, IReadOnlyList<string>? files, string? then, IReadOnlyList<string>? words, string title = "") {
        Last++;
        string name = Clip(title, 2 * TitleChars);
        var w = new Worker(this, $"a{Last}", task, [.. files ?? []], then == "" ? null : then, [.. words ?? []], name != "" ? name : Clip(task, TitleChars));
        w.Found();
        Workers.Add(w);
        Queue(w);
        return w;
    }

    /// <summary>ToolError where it cannot be told. then: null leaves it, "" takes it away.</summary>
    public Worker Tell(string ident, string text, IReadOnlyList<string>? words = null, string by = "main", string? then = null) {
        var w = Get(ident);
        if (by == "main") {
            if (w.Locked) throw new ToolError(Lang.Of($"{w.Id} 要等用户开口才能接着做，你不能自己叫它。需要的话先问用户",
                $"{w.Id} can only go on once the user speaks; you cannot wake it yourself. If you need it, ask the user first"));
            if (rounds >= Rounds) throw new ToolError(Lang.Of($"用户没有说新的话，你们已经来回 {Rounds} 次，这条没有发。先告诉用户现在的情况，问要不要接着做",
                $"The user has said nothing new and you two have gone back and forth {Rounds} times, so this was not sent. First tell the user how things stand and ask whether to go on"));
            rounds++;
        } else {
            (w.Locked, rounds) = (false, 0);
        }
        // Sent before its question was seen, so it need not be an answer.
        bool early = by == "main" && Waiting.Exists(m => m.Worker == w && m.Kind == "question");
        Forget(w);
        if (then is not null) w.Then = then == "" ? null : then;
        w.Hear(text, words ?? [], by, then, early);
        Wake(w);
        return w;
    }

    /// <summary>Those it stopped. Their tools may take a moment to end, see Worker.Ended().</summary>
    public List<Worker> Stop(string? ident = null, string by = "main") {
        if (ident is null && by == "user")
            foreach (var m in Waiting) m.Then = null;   // nothing is to go on by itself now
        if (!string.IsNullOrEmpty(ident) && by == "user" && Get(ident) is { State: "left" } left) {   // nothing goes on: there is nobody to tell
            (left.State, left.Locked) = ("halted", true);
            left.Save();
            Stir();
            return [];
        }
        List<Worker> stopped = [.. (string.IsNullOrEmpty(ident) ? Workers : [Get(ident)]).Where(w => w.Live)];
        Line = [.. Line.Except(stopped)];
        foreach (var w in stopped) {
            Forget(w);
            w.Stop(by == "user" ? "halted" : "stopped");
        }
        return stopped;
    }

    public void Resume(string ident) {
        var w = Get(ident);
        if (w.Live) return;
        (w.Locked, rounds) = (false, 0);
        w.Again();
        Wake(w);
    }

    public void DropThen(string ident) {
        var w = Get(ident);
        w.Then = null;
        foreach (var m in Waiting)
            if (m.Worker == w) m.Then = null;
        w.Save();
        Stir();
    }

    /// <summary>ToolError if there is none.</summary>
    public Worker Get(string ident) {
        if (Workers.Find(w => w.Id == ident) is { } found) return found;
        string there = string.Join(Lang.Of("、", ", "), Workers.Select(w => w.Id));
        throw new ToolError(Lang.Of($"没有编号为 {ident} 的子 Agent。", $"There is no helper agent with the id {ident}. ") + (there != "" ? Lang.Of($"现有的：{there}",
            $"Existing ones: {there}") : Lang.Of("还没有派出过", "None has been sent out yet")));
    }

    public void Spoke() {
        rounds = 0;
        foreach (var w in Workers)
            if (w.Locked) {
                w.Locked = false;
                w.Save();
            }
    }

    public void Hold(bool on) {
        Held = on;
        Pulse();
    }

    public List<Message> Take() {
        List<Message> all = [.. Waiting];
        Waiting.Clear();
        foreach (var m in all)   // told once: what followed is done by the time that worker is called for something else
            if (!string.IsNullOrEmpty(m.Then) && m.State == "done" && m.Worker.State == "done") {
                m.Worker.Then = null;
                m.Worker.Save();
            }
        return all;
    }

    public double? Since => Waiting.Count > 0 ? Waiting[0].At : null;

    public List<Worker> Live() => [.. Workers.Where(w => w.Live)];

    public string Roster() {
        if (Workers.Count == 0) return "";
        List<Worker> recent = [.. Workers.OrderBy(w => w.At).TakeLast(Listed)], rows = [.. Workers.Where(w => w.Live || recent.Contains(w))];
        var all = new List<string> { Lang.Of("子 Agent 名单（程序记录，不是用户的话）：", "Helper agents (recorded by the program, not the user's words):") };
        foreach (var w in rows) {
            string row = Lang.Of($"{w.Id} {w.Title}：{Worker.States[w.State]}", $"{w.Id} {w.Title}: {Worker.States[w.State]}");
            if (!string.IsNullOrEmpty(w.Action)) row += Lang.Of($"，{w.Action}", $" ({w.Action})");
            if (w.Locked) row += Lang.Of("，用户再开口后才能叫醒", "; can only be woken after the user speaks again");
            if (w.Changed.Count > 0) row += Lang.Of($"；改过 {Named(w.Changed)}", $"; has changed {Named(w.Changed)}");
            if (!string.IsNullOrEmpty(w.Question)) row += Lang.Of($"；还没得到回答的问题：{w.Question}", $"; question not answered yet: {w.Question}");
            if (!string.IsNullOrEmpty(w.Then)) row += Lang.Of($"；它做完后你要接着做：{w.Then}", $"; once it is done, you go on with: {w.Then}");
            all.Add(row);
        }
        if (rows.Count < Workers.Count) all.Add(Lang.Of($"更早的还有 {Workers.Count - rows.Count} 个没列出，编号仍然有效",
            $"{Workers.Count - rows.Count} earlier ones are not listed; their ids are still valid"));
        return string.Join('\n', all);
    }

    /// <summary>Nothing is written any more once this returns, so the folder may be deleted.</summary>
    public async Task Close() {
        (closed, Line) = (true, []);
        List<Task> jobs = [.. Workers.Select(w => w.Job).OfType<Task>()];
        foreach (var w in Live()) w.Stop("left");
        foreach (var job in jobs) await job.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        Folder = null;
    }

    // ---------- for the workers ----------

    internal void Push(Worker worker, string kind, string text, string? then = null) {
        if (closed) return;
        var m = new Message(worker, kind, text, then);
        Waiting.Add(m);
        Pulse();
        Hooks.Message(this, m);
    }

    /// <summary>Something to be seen is not what it was.</summary>
    internal void Stir() {
        Pulse();
        Hooks.Changed(this);
    }

    void Pulse() {
        Moved.Set();
        Moved = new();
    }

    /// <summary>One at a time, and only once the tools of the one before have ended.</summary>
    internal void Next() {
        if (Line.Count == 0 || closed || Workers.Exists(w => w.Job is not null)) return;
        var w = Line[0];
        Line.RemoveAt(0);
        w.Begin();
    }

    void Wake(Worker w) {
        if (w.State is "working" or "queued") {
            Stir();
            return;
        }
        if (w.State is not ("asking" or "left")) {   // else it is still the same piece of work
            w.Fresh.Clear();
            (w.At, w.Result) = (Clock.Ms, null);
        }
        Queue(w);
    }

    void Queue(Worker w) {
        w.State = "queued";
        w.Save();
        Line.Add(w);
        Next();
        Stir();
    }

    /// <summary>Its question is answered or void.</summary>
    void Forget(Worker w) => Waiting.RemoveAll(m => m.Worker == w && m.Kind == "question");

    internal static string Named(IReadOnlyList<string> paths) =>
        string.Join(Lang.Of("、", ", "), paths.Take(NamedFiles)) + (paths.Count > NamedFiles ? Lang.Of($" 等 {paths.Count} 个", $" and others, {paths.Count} in all") : "");

    /// <summary>In one line, and no longer than this.</summary>
    public static string Clip(string text, int most) {
        text = string.Join(' ', PyText.Split(text));
        return PyText.Len(text) <= most ? text : PyText.Slice(text, 0, most) + "…";
    }
}
