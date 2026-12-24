#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using System.Text.Json.Nodes;

namespace SightPilot.Agent.Host;

/// <summary>link.Link without run() and send(), which only experiments use: connects what the microphone hears to the running task, or starts one.</summary>
/// <param name="judge">true, false, or null when no model could be asked. null: every word heard starts a task.</param>
public class Link(Action<string> start, Action<JsonObject>? show = null, Func<IReadOnlyList<string>, Task<bool?>>? judge = null) {
    public virtual IListener? Session { get; set; }
    public void On(JsonObject e) => throw new NotImplementedException();
}

/// <summary>wake.py: whether words from the open microphone were meant for the assistant.</summary>
public static class Wake {
    public static List<JsonObject> Messages(IReadOnlyList<string> texts, (string Asked, string Answered)? last = null, string? task = null) => throw new NotImplementedException();
    /// <param name="calls">Tried in order.</param>
    public static Task<bool?> Addressed(IReadOnlyList<AskShort> calls, IReadOnlyList<string> texts, (string Asked, string Answered)? last = null, string? task = null) => throw new NotImplementedException();
}
