using System.Text.Json.Nodes;

namespace SightPilot.Agent;

/// <summary>What became of an action. Terminal: the task is handed in with it.</summary>
public readonly record struct Acted(bool Ok, string Note, bool Terminal = false);

/// <summary>What ended a wait: met, already, moving, stalled, window, closed, resized, unclear, blind, timeout or stopped; null
/// if it never began.</summary>
public readonly record struct Waited(bool Ok, string Note, string? End);

/// <summary>What a Session acts through. What Python asks with hasattr() is here a member that does nothing unless overridden;
/// where the loop goes another way without it, a Has... tells.</summary>
public abstract class Executor {
    static readonly HashSet<string> None = [];

    public abstract string ActionsDoc { get; }
    /// <summary>What it can do several of in one go; null for none.</summary>
    public virtual IReadOnlySet<string>? BatchVerbs => null;
    /// <summary>What takes a while and needs neither screen nor hands, see Run().</summary>
    public virtual IReadOnlySet<string> LongVerbs => None;
    /// <summary>What needs no input to the window.</summary>
    public virtual IReadOnlySet<string> FreeVerbs => None;

    /// <summary>What the window shows, as text.</summary>
    public abstract Task<string> View();
    public abstract Task<Acted> Act(JsonObject a, IReadOnlyList<string> words);
    /// <summary>Whether Act() can begin a type action whose text is still being written, see Writing.</summary>
    public virtual bool TypesAlong => false;
    /// <summary>What the action in it is taken from while it is done; null when all of it was there before.</summary>
    public Writing? Writing { get; set; }
    /// <summary>After such an action, whose fields after the text came too late for Act(), or after a wait, which does not go through
    /// Act(): the picture its check asks for.</summary>
    public virtual Task<Acted> Checked(JsonObject a, Acted done) => Task.FromResult(done);
    /// <summary>Says something to the user. Why it could not be circled, or null.</summary>
    public abstract Task<string?> Mark(JsonObject m);
    /// <summary>The window the task is in.</summary>
    public virtual string Where() => "";

    // Lists of steps.
    public virtual Task Begin(IReadOnlyList<JsonObject> steps) => Task.CompletedTask;
    public virtual void Finish() { }
    /// <summary>Why the steps to come must not be done, or null.</summary>
    public virtual Task<string?> Intruder() => Task.FromResult<string?>(null);

    // Pictures.
    /// <summary>Data URIs that go with the result just told; null or empty for none.</summary>
    public virtual Task<IReadOnlyList<string>?> Picture() => Task.FromResult<IReadOnlyList<string>?>(null);
    /// <summary>Where the picture changed, to add to the result.</summary>
    public virtual Task<string> Changes() => Task.FromResult("");
    /// <summary>Whether the pixels moved since the last look.</summary>
    public virtual Task<bool> Motion() => Task.FromResult(false);
    /// <summary>Whether what was just done is given longer to come to rest, see Settle(): a window that opens is still drawing itself, and a
    /// picture taken too early shows half of it.</summary>
    public virtual bool LongSettle => false;
    /// <summary>Whether what a wait watched changed since.</summary>
    public virtual Task<bool> Drifted() => throw new NotSupportedException();
    public virtual void Fold(int picture) { }

    // The user's own hands.
    public virtual Task<bool> Away() => Task.FromResult(false);
    public virtual void Resume() { }
    /// <summary>Whether two views say the same, but for what comes and goes as the mouse passes.</summary>
    public virtual bool Alike(string a, string b) => a == b;
    public virtual Task<IReadOnlyList<string>> Named(IReadOnlyList<string> touches) => Task.FromResult(touches);

    // Waits and commands.
    public virtual bool HasWaits => false;
    public virtual Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) => throw new NotSupportedException();
    /// <summary>Called as a wait for a change sees one begin (true), or go back to how it was (false).</summary>
    public Action<bool>? Noticed { get; set; }
    /// <summary>Tells a wait whether the user pressed anything since the model was last told how things are.</summary>
    public Func<bool>? Handled { get; set; }
    /// <summary>How many seconds ago they last did.</summary>
    public Func<double>? Rested { get; set; }
    /// <summary>One of LongVerbs. The object has more for the log: by, why, review_ms, void, left, code.</summary>
    public virtual Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) =>
        throw new NotSupportedException();

    // The background.
    /// <summary>Whether there is an agent field in what the slow layer writes.</summary>
    public virtual bool HasAgents => false;
    /// <summary>The agent field of a slow reply, whatever was written there. Ident: the job it went to.</summary>
    public virtual Task<(bool Ok, string Note, string? Ident)> Agent(JsonNode? a, IReadOnlyList<string> words, IReadOnlyList<string> latest) => throw new NotSupportedException();
    /// <summary>What it has going, as told along with the user's words.</summary>
    public virtual string UnderWay() => "";
    /// <summary>What came to its end since the last call.</summary>
    public virtual string News() => "";
    /// <summary>Since when (Clock.Now) a message waits to be told, or null.</summary>
    public virtual double? MailSince => null;
    public virtual bool MailUrgent => false;
    public virtual string Mail() => "";
    /// <summary>The job under way after which there is something left to do, if any.</summary>
    public virtual string? Awaited() => null;
    public virtual bool AtWork(string ident) => false;

    // Memory.
    /// <summary>Where the record has the memory of the app the task starts in; "" if that is in the prompt, or there is none.</summary>
    public virtual string Here => "";
    /// <summary>Told on the way, by what it is about, in the order told: it stays word for word when the rest is summed up.</summary>
    public virtual OrderedDictionary<string, string> Recalled { get; } = [];
    public virtual OrderedDictionary<string, string> Guided { get; } = [];
    /// <summary>The user's rules, if they are not what the model was told last; else "".</summary>
    public virtual string RuleNews() => "";
    /// <summary>What to tell with a summary, as it does not stay by itself: which instructions to read again, and rules that changed.</summary>
    public virtual string Lost() => "";
    /// <summary>A summary took the place of what was read: files must be read again before they are written.</summary>
    public virtual void Compacted() { }
    /// <summary>What to ask once the task is over; null to ask nothing.</summary>
    public virtual string? ReviewDoc => null;
    /// <summary>Takes the answer to that. Notes on what was kept.</summary>
    public virtual IReadOnlyList<string> Remember(JsonObject answer) => [];
}
