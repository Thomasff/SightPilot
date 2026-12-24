#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

public sealed class LiveExOptions {
    public Tools? Tools { get; init; }
    public string? Home { get; init; }
    public Judge? Judge { get; init; }
    public Apps? Apps { get; init; }
    /// <summary>The process ids of the assistant itself.</summary>
    public IReadOnlySet<int> Mine { get; init; } = new HashSet<int>();
    public IReadOnlyList<string> Personal { get; init; } = [];
    public Shell? Shell { get; init; }
    public Crew? Crew { get; init; }
    public string Skills { get; init; } = "";
    public Func<string, string, IReadOnlyList<KeyValuePair<string, string>>>? Guides { get; init; }
    public ITextReader? Reader { get; init; }
}

/// <summary>The executor on whatever the user has open: executor.LiveEx. Commands are run by a CommandRunner, jobs by a Background.</summary>
public class LiveEx(DesktopThread? pool, Windows windows, Halt halt, Connection? shared, nint hwnd, IUi ui, LiveExOptions options)
    : DeskEx(pool, windows, halt, windows.Window(shared!, hwnd), new() { Tools = options.Tools, Home = options.Home, Judge = options.Judge, Guides = options.Guides, Reader = options.Reader }) {
    /// <summary>Whether a touch of the user's was in another window.</summary>
    public bool Elsewhere(string kind, Touch info) => throw new NotImplementedException();
}
