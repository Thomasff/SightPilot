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
    public bool Patient { get; init; }
    /// <summary>A message from the background the task starts with, in place of the user's words, which are then those that job had.</summary>
    public string Opening { get; init; } = "";
    public IReadOnlyList<string> Words { get; init; } = [];
    /// <summary>When the user last used the computer (Clock.Now).</summary>
    public double? Touched { get; init; }
}

/// <summary>The module constants of core.py that its tests change. Everything else there is a const.</summary>
public sealed class Pace {
    public int SettleMs = 150, FirstMs = 400, SettleCapMs = 3000, PollMs = 50;
    public double QuietS = 1.5, MailS = 10, ActiveS = 30, StepGapS = 0.05;
    public double[] RetryS = [1, 4];
    public long MaxTokens = Session.MaxTokens;
    public int MaxActions = 40, MaxCalls = 80, PatientActions = 100, PatientCalls = 200;
    public int SoftTokens = 20000, HardTokens = 60000, PictureCount = 20;
    public bool FoldViews = true, Batch = true;
    public int SumTokens = 60000, SumHard = 70000, RemindEvery = 5, SumKeep = 6, SumRetry = 8000;
    public double SumGain = 0.6;
}

/// <summary>What of a Session the microphone uses; tests stand in for it.</summary>
public interface IListener {
    string? Status { get; }
    void Hear();
    void Misheard();
    void Say(string text, bool voice = false);
}

/// <summary>One task: core.Session. All on the loop.</summary>
public sealed class Session(string goal, Executor ex, AskModel model, SessionOptions? options = null, Pace? pace = null) : IListener {
    /// <summary>Tokens one instruction may use before the user is asked whether to go on.</summary>
    public const long MaxTokens = 3_000_000;
    public const string System = "";

    public string Goal => goal;
    public Executor Ex => ex;
    readonly AskModel model = model;
    readonly SessionOptions options = options ?? new();
    readonly Pace pace = pace ?? new();

    // What the host sets or looks at. The rest of the state is internal, under the names it has in Python, for the tests.
    public string? Status { get; internal set; }
    public bool Paused { get; internal set; }
    public bool Typing { get; internal set; }
    public bool Speaking { get; internal set; }
    public long Spent { get; set; }
    /// <summary>Tokens the model takes, if the user told.</summary>
    public int? Room { get; set; }
    /// <summary>What to remember of the task is asked once it is over.</summary>
    public bool Reviews { get; set; } = true;
    /// <summary>"pixels", "view" or "agent" while the computer is the user's too, else null.</summary>
    public string? Shared { get; set; }
    public string? NeedSlow { get; set; }
    public List<Said> Said { get; set; } = [];
    public bool? Accepted { get; set; }
    /// <summary>Said, and not in the trunk yet.</summary>
    public List<(string Text, bool Voice)> Inbox { get; internal set; } = [];
    /// <summary>What no slow reply has taken up yet.</summary>
    public List<string> Latest { get; internal set; } = [];
    public List<JsonObject> Log { get; } = [];
    public List<JsonObject> Trunk { get; internal set; } = [];

    /// <summary>How it ended.</summary>
    public Task<string> Run() => throw new NotImplementedException();
    public void Hear() => throw new NotImplementedException();
    public void Misheard() => throw new NotImplementedException();
    public void Say(string text, bool voice = false) => throw new NotImplementedException();
    public void Grab(string? what = null, bool elsewhere = false) => throw new NotImplementedException();
    public void Compose(bool on) => throw new NotImplementedException();
    public void GoOn() => throw new NotImplementedException();
    public void Cover(bool on) => throw new NotImplementedException();
    public void Retry() => throw new NotImplementedException();
    public void Stop(string status = "stopped") => throw new NotImplementedException();
    public void Accept(bool yes) => throw new NotImplementedException();
    /// <summary>The background has something to tell.</summary>
    public void Nudge() => throw new NotImplementedException();
}
