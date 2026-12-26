using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>A rule every user starts with. Its words are for display; the check itself is the executor's.</summary>
public record DefaultRule(string Id, string What, string[] Names, string[] Keys, string? App = null, string? Also = null);

/// <summary>
/// rules\rules.json: the user's rules, an array of { what, names, keys, app, then }, plus "off": true on one switched
/// off. rules\defaults.json: { "off": [ids] }, the default rules the user switched off.
/// </summary>
public class Rules(MemoryFiles files) {
    static readonly JsonSerializerOptions Format = new(Hub.Json) { WriteIndented = true, IndentSize = 1, NewLine = "\n" };

    // The same as DEFAULT_RULES of the executor.
    public static DefaultRule[] Defaults => [
        new("send", Texts.RuleSend, Texts.RuleSendNames.Split('|'), [], null, Texts.RuleSendAlso),
        new("delete", Texts.RuleDelete, Texts.RuleDeleteNames.Split('|'), [], null, Texts.RuleDeleteAlso),
        new("close", Texts.RuleClose, Texts.RuleCloseNames.Split('|'), ["alt+f4", "ctrl+w", "ctrl+f4"], null, Texts.RuleCloseAlso),
        new("restart", Texts.RuleRestart, Texts.RuleRestartNames.Split('|'), [], null, Texts.RuleRestartAlso),
        new("install", Texts.RuleInstall, Texts.RuleInstallNames.Split('|'), []),
        new("run", Texts.RuleRun, Texts.RuleRunNames.Split('|'), []),
        new("command", Texts.RuleCommand, Texts.RuleCommandNames.Split('|'), ["win+r"], null, Texts.RuleCommandAlso),
        new("excel-delete", Texts.RuleExcel, [], ["ctrl+minus"], "excel"),
        new("pay", Texts.RulePay, Texts.RulePayNames.Split('|'), [], null, Texts.RulePayAlso),
        new("screen", Texts.RuleScreen, [], [], null, Texts.RuleScreenAlso),
    ];

    /// <summary>The user's rules and the state of their file.</summary>
    public (JsonArray Rules, Source File) Read() {
        var file = files.Read(MemoryFiles.Rules);
        try {
            if (file.Mark == "") return ([], file);
            if (JsonNode.Parse(file.Text) is JsonArray all && all.All(Whole)) return (all, file);
        } catch (JsonException) {
        }
        throw new UserError(Texts.RuleFileBroken);
    }

    static bool Whole(JsonNode? r) =>
        r is JsonObject o && Text(o["what"]) && (o["app"] is null || Text(o["app"])) && AllText(o["names"]) && AllText(o["keys"]);

    static bool Text(JsonNode? n) => n?.GetValueKind() == JsonValueKind.String;
    static bool AllText(JsonNode? n) => n is null || n is JsonArray a && a.All(Text);

    /// <summary>The user's rules after a change to them. <paramref name="mark"/> is the file as the page saw it.</summary>
    public void Change(string mark, Action<JsonArray> change) {
        if (Read().File.Mark != mark) throw new ChangedError();
        files.Commit([Changed(change)]);
    }

    /// <summary>The same, not written yet.</summary>
    public Change Changed(Action<JsonArray> change) {
        var (rules, file) = Read();
        change(rules);
        return new(file.Path, file.Mark, MemoryFiles.Fit(rules.ToJsonString(Format), file.Text));
    }

    /// <summary>Takes over what the user filled in, leaving other fields alone.</summary>
    public static void Fill(JsonObject rule, JsonObject form) {
        string what = ((string?)form["what"] ?? "").Trim();
        var names = Words(form["names"]);
        var keys = Words(form["keys"]).Select(Canon).Distinct().ToList();
        if (what.Length == 0) throw new UserError(Texts.RuleNoWhat);
        if (names.Count + keys.Count == 0) throw new UserError(Texts.RuleNothing);
        rule["what"] = what;
        Set("names", names);
        Set("keys", keys);
        if (((string?)form["app"])?.Trim() is { Length: > 0 } app) rule["app"] = app;
        else rule.Remove("app");
        rule["then"] = (string?)form["then"] == "ask" ? "ask" : "block";

        void Set(string key, List<string> words) {
            if (words.Count == 0) rule.Remove(key);
            else rule[key] = new JsonArray([.. words.Select(w => (JsonNode)w)]);
        }
        static List<string> Words(JsonNode? n) =>
            [.. (n as JsonArray ?? []).Select(w => ((string?)w ?? "").Trim()).Where(w => w.Length > 0).Distinct()];
    }

    // ---------- default rules ----------

    /// <summary>Ids of the default rules switched off. A file that cannot be read switches nothing off.</summary>
    public HashSet<string> Off() {
        try {
            var file = files.Read(MemoryFiles.Defaults);
            return file.Mark == "" ? [] : [.. (JsonNode.Parse(file.Text)?["off"] as JsonArray ?? []).Select(x => (string?)x ?? "")];
        } catch (Exception e) when (e is JsonException or InvalidOperationException or UserError) {
            return [];
        }
    }

    public void SwitchDefault(IReadOnlyList<string> ids, bool on) {
        if (!ids.All(id => Defaults.Any(d => d.Id == id))) throw new UserError(Texts.RuleNone);
        files.Commit([Switched(ids.Select(id => (id, on)))]);
    }

    /// <summary>Default rules switched on or off, not written yet.</summary>
    public Change Switched(IEnumerable<(string Id, bool On)> switches) {
        var off = Off();
        foreach (var (id, on) in switches) {
            if (on) off.Remove(id);
            else off.Add(id);
        }
        var saved = new JsonObject { ["off"] = new JsonArray([.. off.Order().Select(x => (JsonNode)x)]) };
        return new(MemoryFiles.Defaults, files.MarkOf(MemoryFiles.Defaults), saved.ToJsonString(Format));
    }

    // ---------- keys ----------

    static readonly string[] Modifiers = ["ctrl", "shift", "alt", "win"];
    static readonly HashSet<string> Named = [
        "enter", "tab", "esc", "delete", "backspace", "up", "down", "left", "right", "home", "end", "pageup", "pagedown",
        "space", "insert", "minus", "equal", "grave", .. Enumerable.Range(1, 12).Select(i => $"f{i}"),
    ];
    static readonly Dictionary<string, string> Aliases = new() {
        ["control"] = "ctrl", ["escape"] = "esc", ["del"] = "delete", ["return"] = "enter", ["windows"] = "win", ["ins"] = "insert",
        ["-"] = "minus", ["="] = "equal", ["`"] = "grave", ["backquote"] = "grave", ["backtick"] = "grave",
        ["回车"] = "enter", ["空格"] = "space", ["退格"] = "backspace", ["删除"] = "delete",
        ["上"] = "up", ["下"] = "down", ["左"] = "left", ["右"] = "right",
    };

    /// <summary>The spelling the executor compares by (canon in its desk.py), refusing what no keyboard has.</summary>
    public static string Canon(string combo) {
        var parts = combo.ToLowerInvariant().Replace(" ", "").Replace('＋', '+').Split('+').Select(p => Aliases.GetValueOrDefault(p, p)).ToList();
        var mods = Modifiers.Where(parts.Contains).ToList();
        var rest = parts.Except(Modifiers).ToList();
        if (rest.Count != 1 || !(Named.Contains(rest[0]) || rest[0].Length == 1 && rest[0][0] is > ' ' and < '\x7f'))
            throw new UserError(string.Format(Texts.RuleBadKey, combo));
        return string.Join('+', mods.Append(rest[0]));
    }
}
