using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>The user began to use the computer: nothing more of ours goes out.</summary>
public sealed class Halted(string message) : ToolError(message);

/// <summary>HALT and DRAGGING of desk.py. One for all windows of the core; a test has its own.</summary>
public sealed class Halt {
    volatile bool on, dragging;

    public bool On => on;
    public void Set() => on = true;
    public void Clear() => on = false;

    /// <summary>A drag of ours is under way: the user's mouse then stops it just by moving.</summary>
    public bool Dragging { get => dragging; set => dragging = value; }

    /// <summary>check_halt(note)</summary>
    public void Check(string? note = null) => throw new NotImplementedException();
}
