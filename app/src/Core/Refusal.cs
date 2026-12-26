using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot;

/// <summary>What a service writes about a request it did not take or broke off. For both of our clients: Agent.csproj compiles it as well.</summary>
/// <param name="Said">In its own words, cut short and without the key; null if there are none.</param>
/// <param name="Spent">The money or the quota of the account is used up. Services tell so under all kinds of statuses.</param>
/// <param name="Few">The account may only send a few requests in a minute, or one at a time: too few for any task, and waiting does not
/// help. So it is with new accounts at Kimi, where a test of the connection still passes.</param>
sealed record Refusal(string? Said, bool Spent, bool Few = false) {
    const int Bytes = 16384, Chars = 200;
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(3);

    static readonly string[] Codes = ["Arrearage", "AllocationQuota.FreeTierOnly", "exceeded_current_quota_error", "insufficient_quota", "billing_error"];
    static readonly string[] Words = ["credit balance", "insufficient balance", "balance is insufficient", "API usage limits", "余额不足", "欠费"];
    const int FewAMinute = 10;
    static readonly Regex Rate = new(@"\b(RPM|concurrency)\b.{0,20}?\blimit:? (\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Account = new(@"\baccount org-\S+( / proj-\S+)?( <ak-[^>]*>)?", RegexOptions.CultureInvariant);   // long numbers of Kimi's, before what matters

    /// <summary>Never fails: the status alone is something to tell.</summary>
    public static async Task<Refusal> Read(HttpResponseMessage answer, string host, string key, CancellationToken stop) {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(Limit);
        var body = new byte[Bytes];
        int length = 0;
        try {
            using var from = await answer.Content.ReadAsStreamAsync(limit.Token);
            length = await from.ReadAtLeastAsync(body, Bytes, throwOnEndOfStream: false, limit.Token);
        } catch (Exception) when (!stop.IsCancellationRequested) { }
        JsonNode? said = null;
        try {
            string text = Encoding.UTF8.GetString(body, 0, length);
            said = JsonNode.Parse(text.StartsWith("data:", StringComparison.Ordinal) ? text[5..].Split('\n')[0] : text);   // some of Aliyun's, as a line of a stream
        } catch (JsonException) { }   // a page of some gateway, or nothing
        var refusal = Of(said, host, key);
        // Why a key is not taken is clear, and some services quote part of it.
        return (int)answer.StatusCode == 401 ? new(null, false) : refusal;
    }

    /// <param name="body">{ error: { message, code, type } }, { error: "…" } or { message, code }, some in a list.</param>
    public static Refusal Of(JsonNode? body, string host, string key) {
        try {
            if (body is JsonArray { Count: > 0 } list) body = list[0];
            var error = (body as JsonObject)?["error"] ?? body;
            string said = Text(error) ?? Text((error as JsonObject)?["message"]) ?? "";
            var codes = error is JsonObject o ? new[] { Text(o["code"]), Text(o["type"]) } : [];
            // At Aliyun this one only means too many tokens in a minute.
            bool spent = codes.Any(c => Codes.Contains(c) && !(c == "insufficient_quota" && host.EndsWith("aliyuncs.com", StringComparison.Ordinal)))
                || Words.Any(w => said.Contains(w, StringComparison.OrdinalIgnoreCase));
            if (key.Length > 0) said = said.Replace(key, "***");
            said = string.Join(' ', said.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            said = Account.Replace(said, "account");
            bool few = Rate.Match(said) is { Success: true } rate
                && int.Parse(rate.Groups[2].Value) <= (rate.Groups[1].Value.Equals("RPM", StringComparison.OrdinalIgnoreCase) ? FewAMinute : 1);
            return new(said.Length == 0 ? null : said.Length <= Chars ? said : said[..Chars] + "…", spent, few);
        } catch (ArgumentException) {   // the same name twice
            return new(null, false);
        }
    }

    static string? Text(JsonNode? o) => o is JsonValue v && v.TryGetValue(out string? text) ? text : null;
}
