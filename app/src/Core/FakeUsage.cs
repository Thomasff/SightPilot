using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Stands in for the record of what the models used, see docs\usage-stats.md: made up numbers for the past days, and
/// what the scripts played since. Nothing is written, so a restart brings the made up ones back after clearing.
/// </summary>
public class FakeUsage : IService {
    const int Days = 120;
    const string Host = "api.deepseek.com", QuickHost = "dashscope.aliyuncs.com";

    // How often each is asked in a day, and what one takes. A cached share of null: the service does not say.
    // "sample" is there to be unknown to the page.
    static readonly (string Purpose, double Often, int Input, double? Cached, int Output)[] Kinds = [
        ("fast", 26, 11000, 0.88, 90), ("slow", 6, 21000, 0.74, 620), ("aim", 20, 5200, 0.81, 12), ("watch", 5, 4300, 0.62, 14),
        ("wake", 22, 420, null, 6), ("title", 2, 800, null, 14), ("compact", 0.4, 38000, 0.35, 1500), ("review", 1.5, 9000, 0.4, 420),
        ("memory", 0.8, 7000, 0.5, 380), ("command", 3, 620, null, 45), ("sample", 0.3, 2600, 0.2, 60),
    ];

    readonly History history;
    readonly List<UsageEntry> asks = [];   // oldest first

    public FakeUsage(History history) {
        this.history = history;
        // Conversations that are gone have ids too.
        string[] ids = [.. history.List().Select(c => (string)c!["id"]!), "gone-1", "gone-2"];
        for (int back = Days - 1; back >= 0; back--) MakeUp(DateTime.Today.AddDays(-back), ids);
    }

    /// <summary>A date keeps its numbers from one start to the next.</summary>
    void MakeUp(DateTime day, string[] ids) {
        var random = new Random(DateOnly.FromDateTime(day).DayNumber);
        if (day != DateTime.Today && random.Next(6) == 0) return;
        double busy = 0.3 + 1.4 * random.NextDouble();
        List<(DateTime At, UsageEntry Ask)> made = [];
        foreach (var k in Kinds)
            for (double n = k.Often * busy; n > random.NextDouble(); n--) {
                bool quick = k.Cached is null;
                string result = random.Next(40) == 0 ? "cut" : random.Next(90) == 0 ? "error" : "ok";
                int input = (int)(k.Input * (0.6 + 0.8 * random.NextDouble())), output = (int)(k.Output * (0.5 + random.NextDouble()));
                int? cached = k.Cached is { } share ? (int)(input * Math.Min(0.97, share * (0.85 + 0.3 * random.NextDouble()))) : null;
                string? id = k.Purpose is "wake" or "memory" || day < UsageReport.Kept ? null : ids[random.Next(ids.Length)];
                bool ok = result == "ok";
                made.Add((day.AddSeconds(random.Next(86400)), new(DateOnly.FromDateTime(day), k.Purpose, quick ? QuickHost : Host,
                    quick ? "qwen3.5-flash" : "deepseek-flash", quick,
                    UsageSum.One(ok ? input : null, ok ? cached : null, ok ? output : null, ok && k.Purpose == "slow" ? output * 2 / 3 : null,
                        k.Purpose is "fast" or "slow" or "aim" ? 1 : 0, result), id)));
            }
        asks.AddRange(made.OrderBy(m => m.At).Select(m => m.Ask));
    }

    /// <summary>Notes one request of a script.</summary>
    public void Add(string conversation, string purpose, int input, int cached, int output) =>
        asks.Add(new(DateOnly.FromDateTime(DateTime.Now), purpose, Host, "deepseek-flash", false, UsageSum.One(input, cached, output, null, 1, "ok"), conversation));

    public IEnumerable<string> Handles => ["usage."];

    public Task<JsonNode?> Handle(string type, JsonObject m) {
        switch (type) {
            case "usage.query": return Task.FromResult<JsonNode?>(UsageReport.Make(asks, m, history));
            case "usage.clear":
                asks.Clear();
                return Task.FromResult<JsonNode?>(null);
            default: throw new UserError("没有这个功能：" + type);
        }
    }
}
