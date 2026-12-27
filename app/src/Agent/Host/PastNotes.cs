using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What the record of a conversation holds besides its entries: the memory and guides of each app, where they came up, and the
/// summary of its oldest part. A new task is told the record as the one before was, with more at its end, so what was sent stays cached;
/// only a summary writes it anew. Kept in history\[conversation]\past.json. From any thread.</summary>
/// <param name="file">null: not kept.</param>
public sealed class PastNotes(string? file) {
    /// <summary>One thing told. At: when, in ms as the entries have it. Text: what was told then, only the new lines where the rest
    /// had been told before.</summary>
    sealed record Note(double At, string Key, string Text);

    /// <summary>Entries that stay word for word after a summary, and as many more as it takes to have this many of the user's.</summary>
    internal const int KeepLast = 20, KeepWords = 2;
    /// <summary>Characters of one entry, or something long that was pasted would push out all before it; and of one thing the user said
    /// where a summary stands for the rest.</summary>
    internal const int EntryChars = 6000, WordChars = 500;
    /// <summary>Of the record, about.</summary>
    internal const double CharsPerToken = 1.6;

    readonly Lock guard = new();
    readonly List<Note> notes = [];
    /// <summary>What was told last, whole.</summary>
    readonly Dictionary<string, string> whole = [];
    string summary = "";
    double upTo = double.MinValue;   // the time of the last entry it covers
    int covered;                     // how many it covers
    int read;                        // how many whoever wrote it saw, those that stayed word for word too
    string last = "";                // the id of the last of these
    /// <summary>What came up since the last summary. The next one leaves out the rest, which is told again when it comes up.</summary>
    readonly HashSet<string> used = [];
    /// <summary>The entries a summary is being written of.</summary>
    IReadOnlyList<JsonObject>? summing;
    int until;   // how many of these it will stand for
    bool gone;   // the conversation was deleted

    /// <summary>Where what is told goes, while a task is being set up: after the entry of this time. null: now.</summary>
    public double? At { get; set; }

    /// <summary>Whether a guide is still there and switched on.</summary>
    public Func<string, bool>? GuideOn { get; init; }
    /// <summary>The memory of an app as it is now: the user may have deleted some of what was told.</summary>
    public Func<string, string>? MemoryOf { get; init; }

    static double Time(JsonObject item) => HostText.Number(item["at"]) ?? 0;

    /// <summary>What there is to say of something: all of it, the lines that are new, or "" if the record has it.</summary>
    /// <param name="lines">Its lines stand for themselves, under the file and folder before them.</param>
    public string Tell(string key, string text, bool lines = false) {
        lock (guard) {
            string? old = whole.GetValueOrDefault(key);
            if (text == "") return "";
            if (old == text) {
                if (used.Add(key)) Save();
                return "";
            }
            string said = old is null ? text : lines && Added(old, text) is { } added
                ? Lang.Of("新增的记忆：\n", "New in memory:\n") + added
                : Lang.Of("有改动，以这份为准：\n", "This has changed; go by this version:\n") + text;
            whole[key] = text;
            used.Add(key);
            notes.Add(new(At ?? Clock.Ms, key, said));
            Save();
            return said;
        }
    }

    bool Holds(string key) => !key.StartsWith("guide:", StringComparison.Ordinal) || GuideOn?.Invoke(key[6..].Split('/')[0]) != false;

    /// <summary>What there is to say of guides told before that no longer hold.</summary>
    public List<string> Dropped() {
        lock (guard) {
            var said = new List<string>();
            foreach (string key in whole.Keys.Where(k => !Holds(k)).ToList()) {
                whole.Remove(key);
                said.Add(Lang.Of($"操作引导 {key[6..]} 已经关掉或删掉，不再照它做", $"The app guide {key[6..]} was switched off or deleted; do not follow it any more"));
                notes.Add(new(At ?? Clock.Ms, key, said[^1]));
            }
            if (said.Count > 0) Save();
            return said;
        }
    }

    /// <summary>The lines that came, each with what it stands under; null if any went.</summary>
    static string? Added(string before, string after) {
        var there = Placed(before);
        var now = Placed(after);
        if (there.Except(now).Any()) return null;
        var rows = new List<string>();
        string folder = "", file = "";
        foreach (var x in now.Except(there)) {
            if (x.Folder != "" && x.Folder != folder) rows.Add(x.Folder);
            if (x.File != "" && (x.Folder, x.File) != (folder, file)) rows.Add(x.File);
            rows.Add(x.Line);
            (folder, file) = x.Folder == "" ? (x.Line, "") : x.File == "" ? (x.Folder, x.Line) : (x.Folder, x.File);
        }
        return rows.Count > 0 ? string.Join('\n', rows) : null;
    }

    /// <summary>Each line with the folder and the file it stands under.</summary>
    static List<(string Folder, string File, string Line)> Placed(string text) {
        var all = new List<(string, string, string)>();
        string folder = "", file = "";
        foreach (string line in PyText.Lines(text)) {
            if (line.StartsWith("  - ", StringComparison.Ordinal)) all.Add((folder, file, line));
            else if (line.StartsWith("- ", StringComparison.Ordinal)) all.Add((folder, "", file = line));
            else {
                all.Add(("", "", line));
                (folder, file) = (line, "");
            }
        }
        return all;
    }

    /// <summary>The user took back changes to files, or put them back. Entries say so themselves, but not those a summary stands for.</summary>
    internal void Refiled(IReadOnlyList<JsonObject> items, IReadOnlyDictionary<string, JsonNode> files) {
        lock (guard) {
            var old = items.Take(Math.Max(covered, summing is null ? 0 : until))
                .SelectMany(i => i["files"] as JsonArray ?? []).Select(f => HostText.String(f!["id"]) ?? "").ToHashSet();
            foreach (var (id, f) in files.Where(f => old.Contains(f.Key))) {
                string path = Left.Str(f["path"]);
                notes.Add(new(Clock.Ms, FileKey, HostText.String(f["state"]) == "restored" ? Lang.Of($"（用户撤回了对 {path} 的改动）", $"(The user reverted the change to {path})")
                    : Lang.Of($"（用户重新用上了对 {path} 的改动）", $"(The user put the change to {path} back)")));
                Save();
            }
        }
    }

    const string FileKey = "file";

    /// <summary>The record for the model, of these entries.</summary>
    /// <param name="most">The tokens at which it is summed up. Where that fails, the oldest entries are left out in the end, but never what
    /// was told of the apps.</param>
    /// <param name="sum">For whoever sums it up, who gets more: what is left out there is lost for good.</param>
    public List<string> Lines(IReadOnlyList<JsonObject> items, int most, bool sum = false) {
        lock (guard) {
            var lines = items.Select(i => Line(i)).ToList();
            int from = Cut(lines, (sum ? 6 : 3) * most);
            var rows = new List<string>();
            if (summary != "") rows.AddRange(notes.Where(n => n.At <= upTo).Select(n => n.Text));
            if (Words(items, from, most) is { Count: > 0 } words)
                rows.Add(Lang.Of("用户更早说过的话，原文，按先后", "What the user said earlier, in their own words, in order") + (summary == "" ? ""
                    : from > covered ? Lang.Of("（其中较晚的，后面的总结里可能没有）", " (the summary after it may not have the later ones)")
                    : Lang.Of("（做到哪里看后面的总结）", " (for how far it got see the summary after it)")) + Lang.Of("：\n", ":\n") + string.Join('\n', words));
            if (summary != "") rows.Add(Lang.Of("更早的事已换成总结：\n", "Summary of what came earlier:\n") + summary);
            if (from > covered) rows.Add(Lang.Of("（中间的省略）", "(some entries left out here)"));
            var left = new Queue<Note>(notes.Where(n => n.At > upTo).OrderBy(n => n.At));
            foreach (var (n, item) in items.Index().Skip(covered)) {
                while (left.TryPeek(out var note) && note.At < Time(item)) rows.Add(left.Dequeue().Text);
                if (n >= from && lines[n] is { } text) rows.Add(text);
            }
            rows.AddRange(left.Select(n => n.Text));
            return rows;
        }
    }

    /// <summary>The first entry told. Once there are too many characters half of them go at once, so that the start then stays the same
    /// for long: taking a few away for each task would have all of it paid for anew each time.</summary>
    int Cut(List<string?> lines, int chars) {
        int from = covered, size = 0;
        for (int i = covered; i < lines.Count; i++) {
            size += Size(lines[i]);
            if (size > chars)
                while (size > chars / 2 && from < i) size -= Size(lines[from++]);
        }
        return from;
    }

    /// <summary>What the user said in the entries before this one, the latest that fit in a quarter of the record. They change only when
    /// that entry does.</summary>
    static List<string> Words(IReadOnlyList<JsonObject> items, int before, int most) {
        var rows = new List<string>();
        double left = most * CharsPerToken / 4;
        // Fewer than a summary covers: a task gone on with takes those before it by time, and the clock may have been set back.
        for (int i = Math.Min(before, items.Count) - 1; i >= 0; i--) {
            if (HostText.String(items[i]["kind"]) != "user" || Line(items[i], WordChars) is not { } line) continue;
            if ((left -= Size(line)) < 0) {
                rows.Add(Lang.Of("（更早的省略）", "(earlier ones left out)"));
                break;
            }
            rows.Add(line);
        }
        rows.Reverse();
        return rows;
    }

    /// <summary>What the record says of an entry. Of a long one both ends stay: what the user wants done with what they pasted may be after it.</summary>
    static string? Line(JsonObject item, int most = EntryChars) => HostText.PastLine(item) is not { } line ? null : PyText.Len(line) <= most ? line
        : PyText.Slice(line, 0, most / 2) + Lang.Of("…（中间省略）…", "… (the middle is left out) …") + PyText.Slice(line, PyText.Len(line) - most / 2, PyText.Len(line));

    static int Size(string? line) => line is null ? 0 : PyText.Len(line) + 1;

    /// <summary>How many of the entries a summary would cover now.</summary>
    static int Older(IReadOnlyList<JsonObject> items, int most) {
        var words = items.Index().Where(x => HostText.String(x.Item["kind"]) == "user").Select(x => x.Index).ToList();
        int last = Math.Max(0, items.Count - KeepLast), from = Math.Min(last, words.Count < KeepWords ? 0 : words[^KeepWords]);
        // With very much done since, the words stay by themselves, see Words().
        return items.Take(last).Skip(from).Sum(i => Size(Line(i))) > most * CharsPerToken / 2 ? last : from;
    }

    /// <summary>Whether to have the record summed up: it has this many tokens, and enough of them would go for it to be worth it. Then
    /// Sum() or Leave() has to follow.</summary>
    /// <param name="part">One part in so many of that is enough.</param>
    internal bool Begin(IReadOnlyList<JsonObject> items, int most, int part = 1) {
        lock (guard) {
            int older = Older(items, most);
            if (gone || summing is not null || older <= covered) return false;
            double least = (double)most / part * CharsPerToken;
            // What was cut for its length is still to be summed up, however short it is now.
            if (Cut([.. items.Select(i => Line(i))], 3 * most) <= covered && Lines(items, most).Sum(Size) < least) return false;
            int goes = items.Take(older).Skip(covered).Sum(i => Size(Line(i))) + Words(items, covered, most).Sum(Size) - Words(items, older, most).Sum(Size);
            if (goes < least / 4) return false;
            (summing, until) = (items, older);
            return true;
        }
    }

    internal void Leave(IReadOnlyList<JsonObject> items) {
        lock (guard)
            if (summing == items) summing = null;
    }

    /// <summary>Puts a summary in the place of all but the last of these entries, after the latest of what was told of the apps since
    /// the one before. Not if any of it was deleted meanwhile.</summary>
    internal bool Sum(string text, IReadOnlyList<JsonObject> items) {
        lock (guard) {
            if (summing != items) return false;
            (covered, read, last) = (until, items.Count, Id(items[^1]));
            upTo = Time(items[covered - 1]);
            (summing, summary) = (null, text);
            List<string> keys = [.. notes.Select(n => n.Key).Distinct().Where(k => whole.ContainsKey(k) && used.Contains(k) && Holds(k))];
            foreach (string k in keys.Where(k => k.StartsWith("app:", StringComparison.Ordinal))) whole[k] = MemoryOf?.Invoke(k[4..]) ?? whole[k];
            notes.RemoveAll(n => n.Key != FileKey || n.At <= upTo);
            notes.InsertRange(0, keys.Select(k => new Note(upTo, k, whole[k])));
            foreach (string k in whole.Keys.Except(keys).ToList()) whole.Remove(k);
            used.Clear();
            Save();
            return true;
        }
    }

    /// <summary>The entries as the user has them now: where some were deleted, no summary may go on telling of them.</summary>
    internal void Check(IReadOnlyList<JsonObject> items) {
        lock (guard) {
            var there = items.Select(Id).ToHashSet();
            if (summing?.Any(i => !there.Contains(Id(i))) == true) summing = null;
            if (summary == "" || read <= items.Count && Id(items[read - 1]) == last) return;
            (summary, covered, upTo, read, last) = ("", 0, double.MinValue, 0, "");
            Save();
        }
    }

    static string Id(JsonObject item) => HostText.String(item["id"]) ?? $"{Time(item)}";

    /// <summary>The conversation is deleted: nothing of it is written any more.</summary>
    internal void Forget() {
        lock (guard) (gone, summing) = (true, null);
    }

    public static PastNotes Load(string? file, Func<string, bool>? guideOn = null, Func<string, string>? memoryOf = null) {
        PastNotes New() => new(file) { GuideOn = guideOn, MemoryOf = memoryOf };
        var all = New();
        if (file is null || !PyPath.IsFile(file)) return all;
        try {
            var o = PyJson.Parse(new UTF8Encoding(false, true).GetString(FileText.Bytes(file)))!.AsObject();
            foreach (var n in o["notes"]!.AsArray()) all.notes.Add(new((double)n!["at"]!, (string)n["key"]!, (string)n["text"]!));
            foreach (var (key, text) in o["whole"]!.AsObject()) all.whole[key] = (string)text!;
            if (all.notes.Exists(n => !all.whole.ContainsKey(n.Key) && n.Key.StartsWith("app:", StringComparison.Ordinal))) return New();
            if ((string?)o["summary"] is { Length: > 0 } summary) {
                (all.summary, all.upTo, all.covered) = (summary, (double)o["upTo"]!, (int)o["covered"]!);
                (all.read, all.last) = (Math.Max(1, (int)o["read"]!), (string)o["last"]!);
            }
            all.used.UnionWith(o["used"]!.AsArray().Select(k => (string)k!));
            return all;
        } catch (Exception e) when (FileErrors.Any(e) || e is JsonException or DecoderFallbackException or InvalidOperationException or NullReferenceException or FormatException or ArgumentNullException) {
            Console.Error.WriteLine($"{file}: {FileErrors.Why(e)}");
            return New();   // all is told again
        }
    }

    void Save() {
        if (file is null || gone) return;
        var o = new JsonObject {
            ["notes"] = new JsonArray([.. notes.Select(n => new JsonObject { ["at"] = n.At, ["key"] = n.Key, ["text"] = n.Text })]),
            ["whole"] = new JsonObject(whole.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value))), ["summary"] = summary, ["upTo"] = summary == "" ? null : upTo, ["covered"] = covered, ["read"] = read, ["last"] = last,
            ["used"] = new JsonArray([.. used.Select(k => JsonValue.Create(k))]),
        };
        string temp = file + ".tmp";
        try {
            Directory.CreateDirectory(PyPath.DirName(file));
            File.WriteAllText(temp, PyJson.Write(o));
            File.Move(temp, file, true);
        } catch (Exception e) when (FileErrors.Any(e) || e is EncoderFallbackException) {   // only the price is higher after a restart
            Console.Error.WriteLine($"{file}: {FileErrors.Why(e)}");
        }
    }
}
