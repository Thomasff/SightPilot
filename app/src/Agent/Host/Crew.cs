using System.Text.Json.Nodes;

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
    string About();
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
    public override string ToString() => throw new NotImplementedException();
}

/// <summary>The jobs of one conversation: crew.Crew. All on the loop.</summary>
/// <param name="folder">history\[conversation], or null to keep nothing.</param>
/// <param name="last">Numbers up to this one are taken.</param>
public sealed class Crew(string? folder, IHooks hooks, int last = 0) {
    public static readonly string[] Alive = ["working", "queued", "asking"];   // LIVE

    public string? Folder => folder;
    public IHooks Hooks => hooks;
    public int Last => last;
    public List<Worker> Workers { get; } = [];
    /// <summary>Messages not told yet, oldest first.</summary>
    public List<Message> Waiting { get; } = [];
    public double? Since => throw new NotImplementedException();

    public Worker Dispatch(string task, IReadOnlyList<string> files, string? then, IReadOnlyList<string> words, string title = "") => throw new NotImplementedException();
    /// <summary>ToolError where it cannot be told. then: null leaves it, "" takes it away.</summary>
    public Worker Tell(string ident, string text, IReadOnlyList<string>? words = null, string by = "main", string? then = null) => throw new NotImplementedException();
    public List<Worker> Stop(string? ident = null, string by = "main") => throw new NotImplementedException();
    public void Resume(string ident) => throw new NotImplementedException();
    public void DropThen(string ident) => throw new NotImplementedException();
    /// <summary>ToolError if there is none.</summary>
    public Worker Get(string ident) => throw new NotImplementedException();
    public void Spoke() => throw new NotImplementedException();
    public void Hold(bool on) => throw new NotImplementedException();
    public List<Message> Take() => throw new NotImplementedException();
    public List<Worker> Live() => throw new NotImplementedException();
    public string Roster() => throw new NotImplementedException();
    public Task Close() => throw new NotImplementedException();
}

/// <summary>worker.Worker: one job.</summary>
public sealed class Worker {
    public string Id => throw new NotImplementedException();
    public string Title => throw new NotImplementedException();
    public string Task => throw new NotImplementedException();
    /// <summary>working, queued, asking, done, failed, stopped, halted or left</summary>
    public string State { get; internal set; } = "queued";
    public string? Action { get; internal set; }
    public string? Question { get; internal set; }
    public string? Result { get; internal set; }
    public string? Then { get; internal set; }
    /// <summary>The user's, all so far.</summary>
    public IReadOnlyList<string> Words => throw new NotImplementedException();
    /// <summary>Paths: ever, and since it was last given something to do.</summary>
    public List<string> Changed { get; } = [];
    public List<string> Fresh { get; } = [];
    /// <summary>When its present piece of work began, in ms.</summary>
    public long At { get; internal set; }
    public long Tokens { get; internal set; }
    public bool Locked { get; internal set; }
    /// <summary>cut.is_set()</summary>
    public bool Cut => throw new NotImplementedException();
    public bool Unheard() => throw new NotImplementedException();
    /// <summary>Once it has news for the main agent, or has stopped with its tools ended.</summary>
    public Task Settled() => throw new NotImplementedException();
    /// <summary>Once none of its tools runs any more.</summary>
    public Task Ended() => throw new NotImplementedException();
    public string Told() => throw new NotImplementedException();
    /// <summary>It changed this file.</summary>
    public void Touch(string path) => throw new NotImplementedException();
}
