using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// rules\words.json: names and terms the user writes down for the speech recognizer to spell, { process name: [words] },
/// with those for every app under "*". Which of them are used when is decided by the executor's side (mic.py, names.py).
/// </summary>
public class Words(MemoryFiles files) {
    public const string Common = "*";
    const int Long = 40;                       // a longer one is no name
    const int Most = 20, MostChars = 200;      // as WORDS and NAME_CHARS of names.py

    static readonly JsonSerializerOptions Format = new(Hub.Json) { WriteIndented = true, IndentSize = 1, NewLine = "\n" };

    public (JsonObject All, Source File) Read() {
        var file = files.Read(MemoryFiles.Words);
        try {
            if (file.Mark == "") return ([], file);
            if (JsonNode.Parse(file.Text) is JsonObject all && all.All(p => p.Value is JsonArray a && a.All(w => w?.GetValueKind() == JsonValueKind.String)))
                return (all, file);
        } catch (Exception e) when (e is JsonException or ArgumentException) {   // the latter: a name twice
        }
        throw new UserError("常用词文件的格式坏了，读不出来。修好或删掉 rules\\words.json 后再试");
    }

    public static List<string> Of(JsonObject all, string app) => [.. (all[app] as JsonArray ?? []).Select(w => (string)w!)];

    /// <summary>The file with one or more of its lists replaced, not written yet.</summary>
    public Change Changed(IEnumerable<(string App, IEnumerable<string> Words)> lists) {
        var (all, file) = Read();
        foreach (var (app, words) in lists) {
            if (Clean(words) is { Count: > 0 } list) all[app] = new JsonArray([.. list.Select(w => (JsonNode)w)]);
            else all.Remove(app);
        }
        return new(file.Path, file.Mark, MemoryFiles.Fit(all.ToJsonString(Format), file.Text));
    }

    /// <summary>Each once, without what surrounds them.</summary>
    public static List<string> Clean(IEnumerable<string> words) {
        var list = words.Select(w => string.Join(' ', w.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))).Where(w => w.Length > 0).Distinct().ToList();
        if (list.Find(w => w.Length > Long) is { } bad) throw new UserError($"“{bad[..12]}…”太长了，一行只写一个词，最多 {Long} 个字");
        return list;
    }

    /// <summary>Those of an app, or of all, that a task has no room for: the common ones go first, each list from its top.</summary>
    public static List<string> Unused(JsonObject all, string app) {
        var used = new HashSet<string>();
        int room = MostChars;
        foreach (string w in Of(all, Common).Concat(app == Common ? [] : Of(all, app))) {
            if (used.Count == Most || w.Length > room || !used.Add(w)) continue;
            room -= w.Length;
        }
        return [.. Of(all, app).Where(w => !used.Contains(w))];
    }
}
