using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Core;

/// <summary>
/// The user's settings, kept in settings.json. The shape is Settings in web/src/protocol.ts.
///   "settings.set" { patch }   changes some of them; one wrong value and nothing is changed
///   "settings.reset-bar"       puts everything under "bar" back to the defaults
/// </summary>
public partial class SettingsStore : IService {
    const string Defaults = """
        {
          "language": "system",
          "bar": {
            "show": { "step": true, "action": true, "target": false, "tps": true, "elapsed": true, "tokens": true, "say": false },
            "theme": "system", "scale": 1, "opacity": 0.92, "colors": {}, "position": { "at": "top" }
          },
          "hotkey": { "kind": "double", "key": "Ctrl" },
          "notify": { "done": true, "needed": true },
          "mic": { "enabled": false, "known": false, "hold": { "kind": "key" } },
          "model": { "hasKey": false, "key": null, "keys": [], "quick": null, "quicks": [] },
          "marks": { "fade": true },
          "capture": { "hidden": false },
          "trustedDirs": [],
          "commands": "auto",
          "messages": "ask",
          "updates": { "auto": true },
          "core": "csharp",
          "welcomed": false,
          "tour": "off",
          "hints": []
        }
        """;

    readonly Hub hub;
    readonly string path;

    public JsonObject Current { get; private set; }

    public SettingsStore(Hub hub, string home) {
        this.hub = hub;
        path = Path.Combine(home, "settings.json");
        Current = JsonNode.Parse(Defaults)!.AsObject();
        if (File.Exists(path)) Load();
        Know(Current);
        Language.Use((string)Current["language"]!);
    }

    /// <summary>Whoever had the microphone always on has read what that means.</summary>
    static void Know(JsonObject settings) {
        if ((bool)settings["mic"]!["enabled"]!) settings["mic"]!["known"] = true;
    }

    /// <summary>Takes what is usable from the file. If that is not all of it, the file is kept under another name.</summary>
    void Load() {
        bool whole = false;
        try {
            var saved = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            whole = Strip(saved).Count == 0;
            Merge(Current, saved);
        } catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or NullReferenceException) {
            // Not JSON, not an object, or a key twice.
        }
        if (!whole) File.Copy(path, Path.ChangeExtension(path, string.Create(CultureInfo.InvariantCulture, $"bad-{DateTime.Now:yyyyMMdd-HHmmss}.json")), overwrite: true);
    }

    /// <summary>The interface is in another language now.</summary>
    public event Action? Reworded;

    public IEnumerable<string> Handles => ["settings."];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    public Task<JsonNode?> Handle(string type, JsonObject message) {
        switch (type) {
            case "settings.set":
                if (message["patch"] is not JsonObject patch) throw new UserError(Texts.SettingsNone);
                // Changed through KeyStore, which knows whether there is a key.
                if (patch.ContainsKey("model")) throw new UserError(Texts.SettingsNotModel);
                Change(patch);
                break;
            case "settings.reset-bar":
                Change(new() { ["bar"] = JsonNode.Parse(Defaults)!["bar"]!.DeepClone() });
                break;
            default: throw new UserError(string.Format(Texts.NoFeature, type));
        }
        return Task.FromResult<JsonNode?>(null);
    }

    /// <summary>Merges a patch in, saves, and tells everyone. Call on the hub's queue only. The values may come from a
    /// page or the model, so a <see cref="UserError"/> refuses the whole patch if any is not allowed.</summary>
    public void Change(JsonObject patch) {
        var wrong = Strip(patch.DeepClone().AsObject());
        if (wrong.Count > 0) throw new UserError(string.Format(Texts.SettingsWrong, string.Join(Texts.Comma, wrong)));
        var next = Current.DeepClone().AsObject();
        Merge(next, patch);
        Know(next);
        Files.Write(path, next.ToJsonString(new(Hub.Json) { WriteIndented = true }));
        Current = next;
        string before = Language.Now;
        Language.Use((string)Current["language"]!);
        hub.Emit(Event());
        if (Language.Now != before) Reworded?.Invoke();
    }

    /// <summary>Lets the assistant use a folder without asking from now on.</summary>
    public void Trust(string dir) {
        var dirs = Current["trustedDirs"]!.AsArray();
        if (!dirs.Any(d => (string?)d == dir)) Change(new() { ["trustedDirs"] = new JsonArray([.. dirs.Select(d => d!.DeepClone()), dir]) });
    }

    JsonObject Event() => new() { ["type"] = "settings", ["settings"] = Current.DeepClone(), ["language"] = Language.Now };

    static void Merge(JsonObject into, JsonObject patch, string at = "") {
        foreach (var (key, value) in patch) {
            if (Allowed.ContainsKey(at + key)) into[key] = value?.DeepClone();
            else Merge(into[key]!.AsObject(), value!.AsObject(), at + key + ".");
        }
    }

    // ---------- what may be set ----------

    // Every setting and its test. One that is an object here is replaced whole: it has one of several shapes, or a
    // free set of keys.
    static readonly Dictionary<string, Func<JsonNode?, bool>> Allowed = new() {
        ["language"] = v => Text(v) is "system" or Language.Chinese or Language.English,
        ["bar.show.step"] = Bool, ["bar.show.action"] = Bool, ["bar.show.target"] = Bool, ["bar.show.tps"] = Bool,
        ["bar.show.elapsed"] = Bool, ["bar.show.tokens"] = Bool, ["bar.show.say"] = Bool,
        ["bar.theme"] = v => Text(v) is "system" or "light" or "dark",
        ["bar.scale"] = v => Within(v, 0.85, 1.3),
        ["bar.opacity"] = v => Within(v, 0.8, 1),
        ["bar.colors"] = v => v is JsonObject o && o.All(c =>
            c.Key is "working" or "paused" or "asking" or "done" or "error" && Color().IsMatch(Text(c.Value) ?? "")),
        ["bar.position"] = Position,
        ["hotkey"] = Hotkey,
        ["notify.done"] = Bool, ["notify.needed"] = Bool,
        ["mic.enabled"] = Bool, ["mic.known"] = Bool, ["mic.hold"] = Hold,
        ["model.hasKey"] = Bool,
        ["model.key"] = v => v is null || KeyStore.IsId(Text(v), "model"), ["model.keys"] = v => Each(v, Key),
        ["model.quick"] = v => v is null || Quick(v) || OldQuick(v), ["model.quicks"] = v => Each(v, Quick),
        ["marks.fade"] = Bool,
        ["capture.hidden"] = Bool,
        ["trustedDirs"] = v => v is JsonArray a && a.All(Folder),
        ["commands"] = v => Text(v) is "auto" or "ask",
        ["messages"] = v => Text(v) is "auto" or "ask",
        ["updates.auto"] = Bool,
        ["core"] = v => Text(v) is "python" or "csharp",
        ["welcomed"] = Bool,
        ["tour"] = v => Text(v) is "off" or "try" or "hold" or "listen" or "say" or "do",
        ["hints"] = v => v is JsonArray a && a.All(h => Text(h) is { Length: > 0 and < 20 }),
    };

    /// <summary>Removes everything that may not be set, and returns the names of it.</summary>
    static List<string> Strip(JsonObject patch, string at = "") {
        List<string> wrong = [];
        foreach (var (key, value) in patch.ToList()) {
            string name = at + key;
            if (Allowed.TryGetValue(name, out var test) ? test(value) : value is JsonObject && Allowed.Keys.Any(k => k.StartsWith(name + "."))) {
                if (test is null) wrong.AddRange(Strip(value!.AsObject(), name + "."));
            } else {
                patch.Remove(key);
                wrong.Add(name);
            }
        }
        return wrong;
    }

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}\z")]
    private static partial Regex Color();

    // Ctrl or Alt is needed: Shift with a letter is ordinary typing. The key names are those of WinForms' Keys, but
    // digits stand alone. Settings has the same list in web/src/settings/hotkey.ts.
    [GeneratedRegex(@"^(?=Ctrl|Alt)(Ctrl\+)?(Alt\+)?(Shift\+)?([A-Z0-9]|F([1-9]|1[0-9]|2[0-4])|Space|Insert|Home|End|PageUp|PageDown|Up|Down|Left|Right)\z")]
    private static partial Regex Combo();

    static bool Bool(JsonNode? v) => v?.GetValueKind() is JsonValueKind.True or JsonValueKind.False;

    static string? Text(JsonNode? v) => v?.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    // By way of its text: a number made in C# only converts to the type it was made from.
    static bool Within(JsonNode? v, double min, double max) =>
        v?.GetValueKind() == JsonValueKind.Number
        && double.Parse(v.ToJsonString(), CultureInfo.InvariantCulture) is var n && n >= min && n <= max;

    static bool Position(JsonNode? v) => v is JsonObject o && Text(o["at"]) switch {
        "top-left" or "top" or "top-right" or "bottom-left" or "bottom" or "bottom-right" => o.Count == 1,
        "custom" => o.Count == 3 && Within(o["x"], 0, 1) && Within(o["y"], 0, 1),
        _ => false,
    };

    static bool IsCombo(JsonNode? v) => Text(v) is { } keys && keys != "Alt+F4" && Combo().IsMatch(keys);

    static bool Hold(JsonNode? v) => v is JsonObject o && Text(o["kind"]) switch {
        "key" or "off" => o.Count == 1,
        "combo" => o.Count == 2 && IsCombo(o["keys"]),
        _ => false,
    };

    /// <summary>A list of these, no two with the same id.</summary>
    static bool Each(JsonNode? v, Func<JsonNode?, bool> test) =>
        v is JsonArray a && a.All(test) && a.Select(k => Text(k!["id"])).Distinct().Count() == a.Count;

    /// <summary>Those from before there could be other services have no name, address and context; KeyStore adds them.</summary>
    static bool Key(JsonNode? v) => v is JsonObject o && Named(o, "model")
        && (o.Count == 3 || o.Count == 6 && Asked(o) && Text(o["url"]) != "" && o.ContainsKey("context") && IsContext(o["context"]));

    /// <summary>Tokens a model takes, null for unknown. With fewer, what a task needs at the least would not fit.</summary>
    public static bool IsContext(JsonNode? v) => v is null || Within(v, 64_000, 100_000_000) && long.TryParse(v.ToJsonString(), out _);

    static bool Quick(JsonNode? v) => v is JsonObject { Count: 5 } o && Named(o, "quick") && Asked(o);

    /// <summary>From before there could be several. KeyStore makes it the first of them.</summary>
    static bool OldQuick(JsonNode? v) => v is JsonObject { Count: 3 } o && Bool(o["hasKey"]) && Asked(o);

    static bool Named(JsonObject o, string kind) => KeyStore.IsId(Text(o["id"]), kind) && Text(o["label"]) is { Length: > 0 } && Bool(o["hasKey"]);

    static bool Asked(JsonObject o) => Text(o["name"]) is { Length: > 0 } && Text(o["url"]) is { } url && IsAddress(url);

    /// <summary>Of a model. Encrypted on its way, unless it stays close by. Empty for the usual one.</summary>
    public static bool IsAddress(string url) => url.Length == 0 || Uri.TryCreate(url, UriKind.Absolute, out var u)
        && (u.Scheme == "https" || u.Scheme == "http" && Near.Is(u)) && u.UserInfo.Length == 0 && u.Query.Length == 0 && u.Fragment.Length == 0;

    static bool Hotkey(JsonNode? v) => v is JsonObject { Count: 2 } o && Text(o["kind"]) switch {
        "double" => Text(o["key"]) is "Ctrl" or "Alt" or "Shift",
        "combo" => IsCombo(o["keys"]),
        _ => false,
    };

    /// <summary>A full path in its plain form, so that what is trusted is what the user reads. It need not exist now: it
    /// may be on a drive that is not plugged in.</summary>
    static bool Folder(JsonNode? v) => Text(v) is { } dir && Path.IsPathFullyQualified(dir)
        && !dir.StartsWith(@"\\?\") && !dir.StartsWith(@"\\.\") && !dir.Contains('\0') && Path.GetFullPath(dir) == dir;
}
