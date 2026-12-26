using System.Text.Json.Nodes;

namespace SightPilot;

/// <summary>What a model thought, given back to it with what it said: Gemini and DeepSeek refuse to go on after a tool call without,
/// and Kimi asks for it. Only to that model, as others may refuse what they did not write. For both of our clients: Agent.csproj
/// compiles it as well.</summary>
static class OwnThoughts {
    /// <summary>In a message of ours, never sent: the model it is from.</summary>
    public const string By = "by";

    public static string Of(string host, string model) => $"{host} {model}";

    /// <summary>Leaves in the messages what the model they go to may have.</summary>
    public static void Keep(JsonArray messages, string host, string model) {
        bool deepSeek = host.EndsWith("deepseek.com", StringComparison.Ordinal);   // takes anyone's, and has to have some
        foreach (var m in messages) {
            var message = m!.AsObject();
            bool own = message[By] is JsonValue by && by.TryGetValue(out string? from) && from == Of(host, model);
            message.Remove(By);
            if (!deepSeek && (!own || host.EndsWith("aliyuncs.com", StringComparison.Ordinal))) message.Remove("reasoning_content");
            if (own || message["tool_calls"] is not JsonArray calls) continue;
            foreach (var c in calls) (c as JsonObject)?.Remove("extra_content");
        }
    }

    /// <summary>The word for how hard to think where it cannot be turned off, null for all others: they may not know it.</summary>
    public static string? Effort(string host, string model, bool hard) =>
        host.EndsWith("googleapis.com", StringComparison.Ordinal) && model.Contains("gemini", StringComparison.OrdinalIgnoreCase)
        || (host.EndsWith("moonshot.ai", StringComparison.Ordinal) || host.EndsWith("moonshot.cn", StringComparison.Ordinal)) && model.StartsWith("kimi-k3", StringComparison.OrdinalIgnoreCase)
            ? hard ? "high" : "low" : null;
}
