#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using SightPilot.Agent.Host;

namespace SightPilot.Agent.Work;

/// <summary>What the user allowed when asked, shared by all who work for a conversation.</summary>
/// <param name="trust">Has the settings remember a folder.</param>
public sealed class Granted(Action<string>? trust = null) {
    public Action<string>? Trust => trust;
    /// <summary>Real paths in lower case.</summary>
    public List<string> Files { get; } = [];
    public List<string> Folders { get; } = [];
}

/// <summary>What a tool gives back. Path: of the picture that goes with it, if there is one.</summary>
public readonly record struct Told(string Text, string? Path = null) {
    public static implicit operator Told(string text) => new(text);
}

/// <summary>Who may be asked about a place or a change, see IAsk.Allow.</summary>
public delegate Answer AskUser(string kind, string title, string about, string? detail = null, string? also = null);

public sealed class ToolsOptions {
    public IEnumerable<string> Protected { get; init; } = [];
    /// <summary>Asks the user before each command (command, cwd): only for Tools.Run, which the product does not use.</summary>
    public Func<string, string, bool>? Confirm { get; init; }
    public double TimeoutS { get; init; } = 60;
    public IEnumerable<string> Readable { get; init; } = [];
    public IEnumerable<string> Closed { get; init; } = [];
    public AskUser? Ask { get; init; }
    public Granted? Granted { get; init; }
    public Backup? Backup { get; init; }
    public IEnumerable<string> Unsaved { get; init; } = [];
    /// <summary>Shared by all who may write the same files; taken with Monitor, and it may be taken again by who has it.</summary>
    public object? Lock { get; init; }
    public int ReadChars { get; init; } = 50000;
}

/// <summary>The file tools: tools.Tools. They block, so off the loop. What cannot be done is a ToolError, written for the model.</summary>
public class Tools(IEnumerable<string> roots, ToolsOptions? options = null) {
    readonly ToolsOptions options = options ?? new();

    /// <summary>The instruction changes are made under, and who makes them (a job's id).</summary>
    public string Turn { get; set; } = "";
    public string By { get; set; } = "";
    /// <summary>Whether to write after all, once the user was asked about the place.</summary>
    public Func<bool> May { get; set; } = () => true;
    /// <summary>Told of a change taken back by Restore().</summary>
    public Action<string> Restored { get; set; } = _ => { };

    /// <summary>Real paths. The host takes folders out while tools are in use.</summary>
    public List<string> Roots { get; } = [];
    public List<string> ShownRoots { get; } = [];
    public List<string> ShownProtected { get; } = [];
    /// <summary>What was read, by real path in lower case: when it was last written, its size, and the lines read without a gap
    /// (double.PositiveInfinity for all). A job's next Tools take it over.</summary>
    public Dictionary<string, (long Time, long Size, double Lines)> Seen { get; set; } = [];

    public virtual Told Read(string path, int? start = null, int? end = null) => throw new NotImplementedException();
    public virtual string List(string path) => throw new NotImplementedException();
    public virtual string Search(string path, string text, bool regex = false) => throw new NotImplementedException();
    public virtual string Write(string path, string content) => throw new NotImplementedException();
    public virtual string Edit(string path, string old, string @new, bool all = false) => throw new NotImplementedException();
    public virtual string Restore(string path) => throw new NotImplementedException();

    /// <summary>Whether a real path may be read: what the reviewer of commands asks.</summary>
    public bool Ok(string path) => throw new NotImplementedException();
    /// <summary>Checks and backs up the files a command says it will change. Their real paths, for After().</summary>
    public virtual List<string> Before(IReadOnlyList<string> paths, string? turn = null) => throw new NotImplementedException();
    public virtual void After(IReadOnlyList<string> paths, string? turn = null) => throw new NotImplementedException();
    /// <summary>The real folder a command is to run in.</summary>
    public virtual string Place(string command, string cwd) => throw new NotImplementedException();
}
