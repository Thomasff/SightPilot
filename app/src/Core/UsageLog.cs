using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace SightPilot.Core;

/// <summary>
/// The record of what the models used, see docs\usage-stats.md. In usage\: a line for each request in one file a month,
/// and days.jsonl with sums for the days that are too old to keep every request.
/// </summary>
public class UsageLog : IService {
    /// <summary>A line of a month's file. Nothing else that comes with a record is stored.</summary>
    record Ask(long At, string Purpose, string Host, string Model, string Result, bool Quick = false,
        string? Conversation = null, string? Task = null, long? Input = null, long? Cached = null, long? Output = null, long? Reasoning = null,
        int? Images = null, long? FirstMs = null, long? Ms = null, string? Error = null) {
        /// <summary>The local day it was sent.</summary>
        [JsonIgnore] public DateOnly Date { get; } = DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(At).LocalDateTime);

        public UsageEntry Entry() => new(Date, Purpose, Host, Model, Quick, UsageSum.One(Input, Cached, Output, Reasoning, Images ?? 0, Result), Conversation);
    }

    /// <summary>The first line of days.jsonl while old requests are being merged: requests sent before this time are in the sums, but may still be in the
    /// months' files too.</summary>
    record Mark(long Dropping);

    static readonly JsonSerializerOptions Json = new(Hub.Json) {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    readonly Hub hub;
    readonly History history;
    readonly string folder, days;
    List<UsageEntry> all = [];
    DateTime tidied;   // the day old requests were last looked for
    bool unsaved;   // told once, not at every request

    public UsageLog(Hub hub, History history, string home) {
        (this.hub, this.history) = (hub, history);
        folder = Path.Combine(home, "usage");
        days = Path.Combine(folder, "days.jsonl");
        Tidy();
    }

    public IEnumerable<string> Handles => ["usage."];

    public Task<JsonNode?> Handle(string type, JsonObject m) {
        switch (type) {
            case "usage.query": return Task.FromResult<JsonNode?>(UsageReport.Make(all, m, history));
            case "usage.clear":
                Clear();
                return Task.FromResult<JsonNode?>(null);
            default: throw new UserError(string.Format(Texts.NoFeature, type));
        }
    }

    /// <summary>Notes one request, with the fields of the table in docs\usage-stats.md. Call on the hub's queue only.
    /// Never throws: work goes on without its record.</summary>
    public void Note(JsonObject record) {
        try {
            var ask = record.Deserialize<Ask>(Json)!;
            all.Add(ask.Entry());
            Append(Path.Combine(folder, ask.Date.ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".jsonl"), JsonSerializer.Serialize(ask, Json));
            unsaved = false;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
            if (!unsaved) hub.Emit(new() { ["type"] = "toast", ["title"] = Texts.UsageNotSaved, ["text"] = string.Format(Texts.UsageNotSavedWhy, e.Message) });
            unsaved = true;
        } catch (Exception e) when (e is JsonException or ArgumentOutOfRangeException) {
            hub.Report(e);   // a record that makes no sense
        }
        if (tidied != DateTime.Today) Tidy();
    }

    static void Append(string path, string line) {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var f = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        // What a crash left half written must not swallow this line too.
        if (f.Length > 0) {
            f.Seek(-1, SeekOrigin.End);
            if (f.ReadByte() != '\n') line = "\n" + line;
        }
        f.Write(Encoding.UTF8.GetBytes(line + "\n"));
    }

    void Clear() {
        try {
            if (!Directory.Exists(folder)) return;
            // The sums last: they say which requests are in them already.
            foreach (string f in Directory.GetFiles(folder, "*.jsonl*").OrderBy(f => f == days)) File.Delete(f);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new UserError(string.Format(Texts.UsageNotDeleted, e.Message));
        } finally {
            Load();
        }
    }

    // ---------- reading ----------

    string[] Months() => Directory.Exists(folder) ? Directory.GetFiles(folder, "????-??.jsonl") : [];

    /// <summary>null for a line that cannot be made out: it must not hide the others.</summary>
    static T? Read<T>(string line) where T : class {
        try {
            return JsonSerializer.Deserialize<T>(line, Json);
        } catch (Exception e) when (e is JsonException or ArgumentOutOfRangeException) {
            return null;
        }
    }

    static List<Ask> Asks(string path) => [.. File.ReadLines(path).Select(Read<Ask>).OfType<Ask>()];

    (List<UsageEntry> Sums, long? Dropping) Sums() {
        if (!File.Exists(days)) return ([], null);
        string[] lines = File.ReadAllLines(days);
        return ([.. lines.Select(Read<UsageEntry>).OfType<UsageEntry>()], lines.Length > 0 ? Read<Mark>(lines[0])?.Dropping : null);
    }

    void Load() {
        List<UsageEntry> found = [];
        long from = long.MinValue;
        Try(() => {
            var (sums, dropping) = Sums();
            found.AddRange(sums);
            from = dropping ?? from;
        });
        foreach (string f in Months()) Try(() => found.AddRange(Asks(f).Where(a => a.At >= from).Select(a => a.Entry())));
        all = found;
    }

    /// <summary>Files that cannot be read or tidied now are left for the next time.</summary>
    void Try(Action work) {
        try {
            work();
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
        }
    }

    // ---------- old requests ----------

    void Tidy() {
        tidied = DateTime.Today;
        Try(Merge);
        Load();
    }

    /// <summary>Turns old requests into sums. The sums are written first, with a mark that makes everyone skip those
    /// requests until they are gone, so it can stop anywhere and be finished later.</summary>
    void Merge() {
        var (sums, dropping) = Sums();
        if (dropping is { } rest) Drop(rest, sums);
        long before = new DateTimeOffset(UsageReport.Kept).ToUnixTimeMilliseconds();
        var old = Months().SelectMany(Asks).Where(a => a.At < before).Select(a => a.Entry() with { Conversation = null }).ToList();
        if (old.Count == 0) return;
        sums = [.. sums.Concat(old).GroupBy(a => a with { Sum = null! }).Select(g => g.Key with { Sum = UsageSum.Of(g.Select(a => a.Sum)) })
            .OrderBy(a => a.Date)];
        WriteSums(sums, new(before));
        Drop(before, sums);
    }

    void Drop(long before, List<UsageEntry> sums) {
        foreach (string f in Months()) {
            var asks = Asks(f);
            var kept = asks.Where(a => a.At >= before).ToList();
            if (kept.Count == 0 && asks.Count > 0) File.Delete(f);
            else if (kept.Count < asks.Count) Files.Write(f, Lines(kept));
        }
        WriteSums(sums, null);
    }

    void WriteSums(List<UsageEntry> sums, Mark? mark) => Files.Write(days, (mark is null ? "" : Lines([mark])) + Lines(sums));

    static string Lines<T>(IEnumerable<T> list) => string.Concat(list.Select(x => JsonSerializer.Serialize(x, Json) + "\n"));
}
