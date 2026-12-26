using System.Text.Json.Nodes;

namespace SightPilot.Agent;

/// <summary>What came of one request for text. A failure is one too: Finish is "http-503" or "network:ReadTimeout" then, without
/// Raw, After is how many seconds the service asks to wait, and Said why, in its words. "http-quota" is an account with nothing
/// left, whatever the status was, "http-few" one that may only send a few requests in a minute.</summary>
public sealed record Reply(string? Raw = null, string? Finish = null, long? Ms = null, JsonObject? Usage = null, int? After = null, string? Said = null);

/// <summary>What came of one turn of a worker. Message goes back as it is; Broken has the ids of calls whose arguments were no
/// JSON object. A failure has no message, and Said as in Reply.</summary>
public sealed record ChatReply(JsonObject? Message = null, string? Finish = null, long? Ms = null, JsonObject? Usage = null, IReadOnlyList<string>? Broken = null, string? Said = null);

/// <summary>A model as the main loop has it. sink gets the text piece by piece as it comes. Cancelling abandons the call.
/// The messages must not be changed by who is asked, and may grow once this returned its task.</summary>
public delegate Task<Reply> AskModel(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, CancellationToken cancel = default);

/// <summary>One address with its key and model name, see Host/Model of models.py.</summary>
public interface IModel {
    string Url { get; }
    string Name { get; }
    Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default);
    Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default);
}
