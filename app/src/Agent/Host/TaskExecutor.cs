using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What the user is asked: the arguments of IAsk.Allow. Setting: the one that would save them the question, as in Confirm in protocol.ts;
/// Why: why they are asked, and with it the detail is only shown if they want to see it.</summary>
public sealed record Card(string Kind, string Title, string About, string? Detail = null, string? Also = null, string? Yes = null, string? Setting = null, string? Why = null);

/// <summary>What the host asks of the executor of a task besides what the main loop does. Tests stand in for it.</summary>
public abstract class TaskExecutor : Executor {
    /// <summary>The window the task is in, 0 for none: ex.d.hwnd</summary>
    public abstract nint Hwnd { get; }
    public abstract string Name(nint h);
    public abstract string App(nint h);
    /// <summary>The controls of the last view.</summary>
    public List<Node> Nodes { get; protected internal set; } = [];
    /// <summary>Everything said to the user with mark so far, each with "placed": "box" or "text".</summary>
    public List<JsonObject> Marks { get; } = [];

    /// <summary>Whether Preview() can tell anything; without it nothing being written is shown early.</summary>
    public virtual bool HasPreview => false;
    /// <summary>What the user will be asked about a write or edit still being written by the model.</summary>
    public virtual Card? Preview(JsonObject a) => null;
    public virtual bool HasSpot => false;
    /// <summary>Where a mark still being written will be drawn: none for one that will not be, null where that cannot be told yet.</summary>
    public virtual IReadOnlyList<Rect>? Spot(JsonObject m) => null;

    public virtual Tools? Tools => null;
    /// <summary>Process names of the apps that came up in this task and may have memories.</summary>
    public virtual IEnumerable<string> Apps => [];
    public virtual Crew? Crew { get => null; set { } }
    /// <summary>The user's rules as told to the reviewer of commands.</summary>
    public virtual string RulesTold() => "";
    /// <summary>Ends the program that recognizes text; waits for what is being read. Off the loop.</summary>
    public virtual void CloseReader() { }
}

/// <summary>host.Desktop: opens executors and watches the user's hands. Tests stand in for it.</summary>
public interface IDesktop {
    string App(nint h);
    /// <param name="target">The window the user is at, as the shell has it.</param>
    Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model);
    /// <param name="asking">Whether a confirmation is open.</param>
    void Watch(Session session, TaskExecutor ex, Func<bool> asking);
    void Unwatch();
    void Halt();
    void Free();
    void Chime();
    /// <summary>When the user last used the computer (Clock.Now), null if the last input was that of the task before.</summary>
    double? Touched();
}
