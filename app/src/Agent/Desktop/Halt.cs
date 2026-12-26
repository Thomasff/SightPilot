using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>The user began to use the computer: nothing more of ours goes out.</summary>
public sealed class Halted(string message) : ToolError(message);

/// <summary>HALT and DRAGGING of desk.py. One for all windows of the core; a test has its own. It is set the moment the user
/// touches a key, a button or the wheel (see Hands), and what we have not sent by then is dropped until the session carries on
/// and clears it.</summary>
public sealed class Halt {
    volatile bool on, dragging, typing;

    public bool On => on;
    public void Set() => on = true;
    public void Clear() => on = false;

    /// <summary>A drag of ours is under way: the user's mouse then stops it just by moving, as it would steer it.</summary>
    public bool Dragging { get => dragging; set => dragging = value; }
    /// <summary>A text is being typed over some seconds: moving the mouse is not in its way and stops nothing.</summary>
    public bool Typing { get => typing; set => typing = value; }

    /// <summary>check_halt(note)</summary>
    public void Check(string? note = null) {
        if (on) throw new Halted(string.IsNullOrEmpty(note) ? Lang.Of("用户开始自己操作，这一步没有执行", "The user took over, this step was not done") : note);
    }
}
