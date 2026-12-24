#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using System.Text.Json.Nodes;

namespace SightPilot.Agent.Host;

/// <summary>models.Model: requests to an OpenAI-compatible address, each noted for the usage figures.</summary>
public sealed class Model(HttpClient client, string url, string key, string name, Action<JsonObject>? note = null) : IModel {
    public string Url => throw new NotImplementedException();
    public string Name => name;
    public Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) => throw new NotImplementedException();
    public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) => throw new NotImplementedException();

    /// <summary>slow, fast, compact or review: purpose_of(messages)</summary>
    public static string PurposeOf(IReadOnlyList<JsonObject> messages) => throw new NotImplementedException();
    /// <summary>host.connector(): one client for all, with its connections kept 55 s and no proxy, redirect or cookies.</summary>
    public static Connect Connector() => throw new NotImplementedException();
}
