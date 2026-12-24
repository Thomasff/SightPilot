#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>A picture as sent: where it is on screen, its size, and the window.</summary>
public readonly record struct Shot(Rect At, (int Width, int Height) Size, nint Window);

/// <summary>What draws marks: office.Overlay there, the interface in the product.</summary>
public interface IOverlay {
    void Show(Rect? rect, bool boxed, string text, IReadOnlyList<Rect>? many = null);
    /// <summary>"hold" or "rebase"</summary>
    void Send(string line);
}

/// <summary>A model asked about something apart from the task.</summary>
public delegate Task<Reply> Judge(IReadOnlyList<JsonObject> messages, string think, CancellationToken cancel = default);

public sealed class DeskExOptions {
    public IOverlay? Overlay { get; init; }
    public Tools? Tools { get; init; }
    /// <summary>The memory folder.</summary>
    public string? Home { get; init; }
    public bool Vision { get; init; } = true;
    /// <summary>Further windows the task may switch to with use.</summary>
    public IReadOnlyList<Desk> Others { get; init; } = [];
    public Func<string, bool>? Confirm { get; init; }
    public Judge? Judge { get; init; }
    public Func<string, string, IReadOnlyList<KeyValuePair<string, string>>>? Guides { get; init; }
    /// <summary>What recognizes text; null starts the real one on first use. The tests always give one.</summary>
    public ITextReader? Reader { get; init; }
}

/// <summary>pixels.Reader, for tests to stand in for.</summary>
public interface ITextReader {
    string? Broken { get; }
    void Warm();
    /// <summary>[{"text":..., "box":[l, t, r, b]}, ...]</summary>
    JsonArray Read(Picture picture);
    void Close();
}

/// <summary>Executor over one window: office.DeskEx without what only experiments use. Every desktop call goes through the one
/// desktop thread. Where Python has both x() and _x(), the latter is XNow() here: it runs on the desktop thread.</summary>
/// <param name="pool">null in tests: On() runs what it is given at once then.</param>
public partial class DeskEx(DesktopThread? pool, Windows windows, Halt halt, Desk d, DeskExOptions options) : TaskExecutor {
    protected DesktopThread? Pool => pool;
    public Windows Windows => windows;
    protected Halt Halt => halt;
    /// <summary>The window it acts in now.</summary>
    public Desk D { get; protected internal set; } = d;
    /// <summary>Text that never goes to the model.</summary>
    public IReadOnlyList<string> Personal { get; protected internal set; } = [];
    public string? Home { get; protected internal set; } = options.Home;

    public override nint Hwnd => D.Hwnd;
    public override string ActionsDoc => throw new NotImplementedException();
    public override Task<string> View() => throw new NotImplementedException();
    public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) => throw new NotImplementedException();
    public override Task<string?> Mark(JsonObject m) => throw new NotImplementedException();
    public override string Name(nint h) => throw new NotImplementedException();
    public override string App(nint h) => throw new NotImplementedException();

    /// <summary>What the user touched, for the model: touch(kind, info). null for nothing worth telling.</summary>
    public virtual string? Touch(string kind, Touch info) => throw new NotImplementedException();

    /// <summary>What an action writes into the memory, as the user is asked about it; null if it does not.</summary>
    public string? MemoryWrite(JsonObject a) => throw new NotImplementedException();
}
