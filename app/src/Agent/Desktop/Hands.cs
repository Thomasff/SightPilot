#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
namespace SightPilot.Agent.Desktop;

/// <summary>Tells the user's own keys, clicks and wheel from ours: hands.py. touch and stop run on the loop.</summary>
/// <param name="touch">kind "key" with what it was as text (null for a bare modifier), or the name of a button with the point, or 滚轮.</param>
/// <param name="mine">For a point, or a key (null): whether the assistant's own window is under it or has the focus.</param>
public sealed class Hands(Loop loop, Halt halt, Action<string, Touch> touch, Action stop, Action? go = null, Func<Spot?, bool>? mine = null) : IDisposable {
    /// <summary>IOException if Windows does not let us.</summary>
    public Hands Start() => throw new NotImplementedException();
    public void Dispose() => throw new NotImplementedException();
}

/// <summary>What is known of a touch: the key in words, or the point.</summary>
public readonly record struct Touch(string? Key = null, Spot? At = null);
