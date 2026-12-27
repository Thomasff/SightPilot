using System.Collections.Concurrent;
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
        bool deepSeek = DeepSeek(host, model);   // takes anyone's, and has to have some
        foreach (var m in messages) {
            var message = m!.AsObject();
            bool own = message[By] is JsonValue by && by.TryGetValue(out string? from) && from == Of(host, model);
            message.Remove(By);
            if (!deepSeek && (!own || host.EndsWith("aliyuncs.com", StringComparison.Ordinal))) message.Remove("reasoning_content");
            if (own || message["tool_calls"] is not JsonArray calls) continue;
            foreach (var c in calls) (c as JsonObject)?.Remove("extra_content");
        }
    }

    /// <summary>Models that refused the switch for thinking, since the program was started; true for those that cannot but think.</summary>
    static readonly ConcurrentDictionary<string, bool> refused = new();

    static bool Aliyun(string host) => host.EndsWith("aliyuncs.com", StringComparison.Ordinal);

    static bool Official(string host) => host.EndsWith("deepseek.com", StringComparison.Ordinal);

    /// <summary>Whether a model is asked in the words of DeepSeek: at its own address, and at one that passes requests on, which is
    /// told by the name the model has there. Those who host it themselves mostly name it another way ("deepseek-ai/..."), and one
    /// that refuses these words is asked without them.</summary>
    public static bool DeepSeek(string host, string model) => Official(host) || Passed(host, model) && !refused.ContainsKey(Of(host, model));

    static bool Passed(string host, string model) => !Official(host) && !Aliyun(host) && model.StartsWith("deepseek-", StringComparison.OrdinalIgnoreCase)
        && !model.AsSpan().ContainsAny('/', ':');

    /// <summary>Whether a model of Aliyun thinks whatever it is told.</summary>
    public static bool Always(string host, string model) => Aliyun(host) && (refused.TryGetValue(Of(host, model), out bool thinks) ? thinks
        : model.StartsWith("MiniMax/MiniMax-M4", StringComparison.OrdinalIgnoreCase) || model.StartsWith("MiniMax/MiniMax-M3.1", StringComparison.OrdinalIgnoreCase));   // these do not refuse

    /// <summary>Whether to tell a model with enable_thinking to think or not.</summary>
    public static bool Switch(string host, string model) => Aliyun(host) && !refused.ContainsKey(Of(host, model)) && !Always(host, model);

    /// <summary>After a request was refused: true if it is worth asking again, now without the switch.</summary>
    /// <param name="said">Why, in the words of the service.</param>
    public static bool Learn(string host, string model, string? said) {
        if (Passed(host, model)) {   // also when another request was refused a moment before
            bool Names(string word) => said.Contains(word, StringComparison.OrdinalIgnoreCase);
            // Thoughts that are missing are another matter.
            if (said is not null && (Names("reasoning_content") || !Names("thinking") && !Names("reasoning_effort"))) return false;
            refused[Of(host, model)] = false;
            return true;
        }
        if (!Aliyun(host) || said?.Contains("enable_thinking", StringComparison.Ordinal) != true) return false;
        refused[Of(host, model)] = said.Contains("restricted to True", StringComparison.OrdinalIgnoreCase);
        return true;
    }

    /// <summary>The word for how hard to think where it cannot be turned off, null for all others: they may not know it.</summary>
    public static string? Effort(string host, string model, bool hard) =>
        host.EndsWith("googleapis.com", StringComparison.Ordinal) && model.Contains("gemini", StringComparison.OrdinalIgnoreCase)
        || (host.EndsWith("moonshot.ai", StringComparison.Ordinal) || host.EndsWith("moonshot.cn", StringComparison.Ordinal)) && model.StartsWith("kimi-k3", StringComparison.OrdinalIgnoreCase)
        || host.EndsWith("mistral.ai", StringComparison.Ordinal) && model.StartsWith("mistral-large", StringComparison.OrdinalIgnoreCase) && !model.StartsWith("mistral-large-2", StringComparison.OrdinalIgnoreCase)   // with a date: an older one
            ? hard ? "high" : "low"
        : !hard && Always(host, model) && !model.StartsWith("kimi/", StringComparison.OrdinalIgnoreCase) ? "low" : null;   // those only take "max"
}
