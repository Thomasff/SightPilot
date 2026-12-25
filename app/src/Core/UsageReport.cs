using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>Sums over some requests, Usage in docs\usage-stats.md.</summary>
public record UsageSum(long Requests, long Cut, long Failed, long Input, long Output, long Reasoning, long Images, long Cached, long CachedOf) {
    /// <summary>One request. Counts are null where the service gave none; those are never guessed.</summary>
    public static UsageSum One(long? input, long? cached, long? output, long? reasoning, long images, string result) =>
        new(1, result == "cut" ? 1 : 0, result == "error" ? 1 : 0, input ?? 0, output ?? 0, reasoning ?? 0, images,
            cached ?? 0, cached is null ? 0 : input ?? 0);

    public static UsageSum Of(IEnumerable<UsageSum> those) => those.Aggregate(new UsageSum(0, 0, 0, 0, 0, 0, 0, 0, 0), (a, b) =>
        new(a.Requests + b.Requests, a.Cut + b.Cut, a.Failed + b.Failed, a.Input + b.Input, a.Output + b.Output,
            a.Reasoning + b.Reasoning, a.Images + b.Images, a.Cached + b.Cached, a.CachedOf + b.CachedOf));
}

/// <summary>One request, or many of the same day and kind.</summary>
public record UsageEntry(DateOnly Date, string Purpose, string Host, string Model, bool Quick, UsageSum Sum, string? Conversation = null);

/// <summary>Answers usage.query.</summary>
public static class UsageReport {
    const int KeptDays = 90;

    /// <summary>The first day whose requests are kept one by one; earlier ones do not tell conversations apart.</summary>
    public static DateTime Kept => DateTime.Today.AddDays(1 - KeptDays);

    public static JsonObject Make(IReadOnlyCollection<UsageEntry> all, JsonObject query, History history) {
        DateOnly from = Date(query["from"]), to = Date(query["to"]), kept = DateOnly.FromDateTime(Kept);
        if (from > to) throw new UserError(Texts.UsageBackwards);
        var those = all.Where(a => a.Date >= from && a.Date <= to).ToList();
        var titles = history.List().ToDictionary(c => (string)c!["id"]!, c => (string)c!["title"]!);
        return new() {
            ["first"] = all.Count > 0 ? Text(all.Min(a => a.Date)) : null,
            ["total"] = Sum(those),
            ["days"] = Each(those.GroupBy(a => a.Date).OrderBy(g => g.Key), (day, o) => o["date"] = Text(day)),
            ["purposes"] = Each(Most(those.GroupBy(a => a.Purpose)), (purpose, o) => o["purpose"] = purpose),
            ["models"] = Each(Most(those.GroupBy(a => (a.Host, a.Model, a.Quick))), (k, o) => (o["host"], o["model"], o["quick"]) = (k.Host, k.Model, k.Quick)),
            ["conversations"] = Each(Most(those.Where(a => a.Date >= kept)
                .GroupBy(a => a.Conversation is not { } id ? "idle" : titles.ContainsKey(id) ? id : "deleted")).Take(10), (id, o) => {
                    o["kind"] = id is "idle" or "deleted" ? id : "open";
                    if (titles.TryGetValue(id, out string? title)) (o["id"], o["title"]) = (id, title);
                }),
            ["conversationsFrom"] = Text(kept),
        };
    }

    static DateOnly Date(JsonNode? n) =>
        DateOnly.TryParseExact((string?)n, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : throw new UserError(Texts.UsageBadDate);

    static string Text(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    static IOrderedEnumerable<IGrouping<K, UsageEntry>> Most<K>(IEnumerable<IGrouping<K, UsageEntry>> groups) =>
        groups.OrderByDescending(g => g.Sum(a => a.Sum.Input));

    static JsonArray Each<K>(IEnumerable<IGrouping<K, UsageEntry>> groups, Action<K, JsonObject> name) => new([.. groups.Select(g => {
        var o = Sum(g);
        name(g.Key, o);
        return (JsonNode)o;
    })]);

    static JsonObject Sum(IEnumerable<UsageEntry> those) =>
        JsonSerializer.SerializeToNode(UsageSum.Of(those.Select(a => a.Sum)), Hub.Json)!.AsObject();
}
