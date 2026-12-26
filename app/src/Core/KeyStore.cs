using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Core;

/// <summary>
/// The keys of the cloud models. There may be several for the main and several for the quick model, each under a name of
/// the user's, and one of them is in use. A key is encrypted by Windows for the current user, then base64, in a file
/// called after its id: model.key, model-2.key, quick.key. Pages only learn whether there is one, and no message here
/// may quote it.
///   "settings.key" { id?, label?, name?, url?, context?, key }   changes the one with this id, or adds one and uses it.
///                                                      What is left out stays, or is as in Models for a new one.
///   "settings.quick" { id?, label?, name, url, key }   the same for the quick model, which does small jobs such as titles.
///                                                      Without a url and a key it is where the main one is.
///   "settings.use" { quick, id }                       uses another one. With null the main model does the small jobs.
///   "settings.forget" { quick, id }                    deletes one. After the main one in use comes the next, after the
///                                                      quick one none: words must not go to another service unasked.
/// An empty key leaves the saved one, unless the address changed: it was not meant for the new one.
/// </summary>
public partial class KeyStore : IService {
    const string Main = "model", Quick = "quick";

    readonly SettingsStore settings;
    readonly string home;

    public KeyStore(SettingsStore settings, string home) {
        (this.settings, this.home) = (settings, home);
        var model = Model;
        // Files there is no entry for: from before there could be several, or the settings were lost.
        Directory.CreateDirectory(home);
        foreach (var id in Directory.GetFiles(home, "model*.key").Select(f => Path.GetFileNameWithoutExtension(f)).Where(f => IsId(f, Main)).Order())
            if (Find(Keys(false), id) is null && Load(id) is not null)
                Keys(false).Add(new JsonObject { ["id"] = id, ["label"] = Free(Keys(false), Texts.KeyDefault) });
        foreach (var k in Keys(false).Where(k => k!["name"] is null))
            (k!["name"], k["url"], k["context"]) = (Models.MainName, Models.Url, null);
        if (model["quick"] is JsonObject old && old["id"] is null)
            Keys(true).Add(new JsonObject { ["id"] = Quick, ["label"] = Texts.KeyDefault, ["name"] = (string?)old["name"], ["url"] = (string?)old["url"] });
        // Its key was for the only address there was then.
        foreach (var k in Keys(true).Where(k => (string?)k!["url"] == "" && Load((string)k["id"]!) is not null)) k!["url"] = Models.Url;
        string? main = (string?)model["key"], quick = model["quick"] is { } q ? (string?)q["id"] ?? Quick : null;
        Settle(model, Find(Keys(false), main) is null ? First() : main, quick);
    }

    public IEnumerable<string> Handles => ["settings.key", "settings.quick", "settings.use", "settings.forget"];

    public Task<JsonNode?> Handle(string type, JsonObject message) {
        bool quick = type == "settings.quick" || message["quick"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
        string id = Text(message, "id");
        if (id.Length > 0 && Find(Keys(quick), id) is null) throw new UserError(Texts.KeyGone);
        switch (type) {
            case "settings.key" or "settings.quick":
                Put(quick, id, message);
                break;
            case "settings.use":
                if (id.Length == 0 && !quick) throw new UserError(Texts.KeyWhichUse);
                Save(quick, Keys(quick), id.Length == 0 ? null : id);
                break;
            case "settings.forget":
                if (id.Length == 0) throw new UserError(Texts.KeyWhichDelete);
                File.Delete(PathOf(id));
                var left = new JsonArray([.. Keys(quick).Where(k => (string?)k!["id"] != id).Select(k => k!.DeepClone())]);
                Save(quick, left, InUse(quick) != id ? InUse(quick) : quick ? null : (string?)left.FirstOrDefault()?["id"]);
                break;
        }
        return Task.FromResult<JsonNode?>(null);
    }

    void Put(bool quick, string id, JsonObject message) {
        string label = Text(message, "label").Trim(), key = Checked(Text(message, "key"));
        if (label.Length > 40) throw new UserError(Texts.KeyNameLong);
        var all = Keys(quick).DeepClone().AsArray();
        string Field(string field, string usual) =>
            quick || message.ContainsKey(field) ? Text(message, field).Trim() : (string?)Find(all, id)?[field] ?? usual;
        string name = Field("name", Models.MainName), url = Field("url", Models.Url).TrimEnd('/');
        if (name.Length == 0) throw new UserError(Texts.KeyNoModel);
        if (!quick && url.Length == 0) throw new UserError(Texts.KeyNoUrl);
        if (url.Contains('?')) throw new UserError(Azure().IsMatch(url) ? string.Format(Texts.KeyAzure, Texts.KeyUrlQuery) : Texts.KeyUrlQuery);
        if (!SettingsStore.IsAddress(url)) throw new UserError(Texts.KeyBadUrl);
        if (TooFar().Match(url) is { Success: true } far) throw new UserError(string.Format(Texts.KeyUrlEnd, far.Groups[1].Value, far.Groups[2].Value));
        if (!SettingsStore.IsContext(message["context"])) throw new UserError(Texts.KeyBadContext);
        if (!quick && key.Length == 0) {
            if (id.Length == 0) throw new UserError(Texts.KeyMissing);
            if ((string?)Find(all, id)!["url"] != url) throw new UserError(Texts.KeyAgain);
        }
        // A key goes to one address only, also after the main model moved to another.
        if (quick && url.Length == 0 && key.Length > 0) url = MainUrl;

        var others = new JsonArray([.. all.Where(k => (string?)k!["id"] != id).Select(k => k!.DeepClone())]);
        if (label.Length > 0 && Has(others, label)) throw new UserError(string.Format(Texts.KeyNameTaken, label));
        var entry = Find(all, id);
        bool moved = entry is null || quick && (string?)entry["url"] != url;
        if (label.Length == 0) label = (string?)entry?["label"] ?? Free(others, quick || url != Models.Url ? name[..Math.Min(name.Length, 40)] : Texts.KeyDefault);
        if (entry is null) {
            string kind = quick ? Quick : Main;
            id = Enumerable.Range(1, int.MaxValue).Select(n => n == 1 ? kind : $"{kind}-{n}").First(i => Find(all, i) is null);
            all.Add(entry = new JsonObject { ["id"] = id });
        }
        entry["label"] = label;
        (entry["name"], entry["url"]) = (name, url);
        if (!quick && (message.ContainsKey("context") || !entry.ContainsKey("context"))) entry["context"] = message["context"]?.DeepClone();
        if (key.Length > 0) Files.Write(PathOf(id), Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser)));
        else if (moved) File.Delete(PathOf(id));
        Save(quick, all, Find(Keys(quick), id) is null ? id : InUse(quick));
    }

    [GeneratedRegex(@"^https://[^/?]+\.azure\.com[/?]", RegexOptions.IgnoreCase)]
    private static partial Regex Azure();

    /// <summary>The address of something other than chat, as in the examples of a service. Only after a version: elsewhere it may be right.</summary>
    [GeneratedRegex(@"(/v[0-9][0-9a-z]*)(/(?:responses|messages|models|completions))\z", RegexOptions.IgnoreCase)]
    private static partial Regex TooFar();

    // ---------- the entries, in the settings ----------

    JsonObject Model => settings.Current["model"]!.AsObject();
    JsonArray Keys(bool quick) => Model[quick ? "quicks" : "keys"]!.AsArray();
    string? InUse(bool quick) => (string?)(quick ? Model["quick"]?["id"] : Model["key"]);
    string? First() => (string?)Keys(false).FirstOrDefault()?["id"];

    static JsonObject? Find(JsonArray all, string? id) => all.FirstOrDefault(k => (string?)k!["id"] == id)?.AsObject();
    static bool Has(JsonArray all, string label) => all.Any(k => string.Equals((string?)k!["label"], label, StringComparison.CurrentCultureIgnoreCase));
    static string Free(JsonArray all, string label) =>
        Enumerable.Range(1, int.MaxValue).Select(n => n == 1 ? label : $"{label} {n}").First(l => !Has(all, l));

    void Save(bool quick, JsonArray all, string? use) {
        var model = Model.DeepClone().AsObject();
        model[quick ? "quicks" : "keys"] = all.DeepClone();
        Settle(model, quick ? InUse(false) : use, quick ? use : InUse(true));
        settings.Change(new() { ["model"] = model });
    }

    /// <summary>Fills in what follows from the lists, the ones in use and the files.</summary>
    void Settle(JsonObject model, string? main, string? quick) {
        foreach (var list in new[] { "keys", "quicks" })
            foreach (var k in model[list]!.AsArray()) k!["hasKey"] = Load((string)k["id"]!) is not null;
        model["key"] = main;
        model["hasKey"] = main is not null && Load(main) is not null;
        model["quick"] = Find(model["quicks"]!.AsArray(), quick)?.DeepClone();
    }

    [GeneratedRegex(@"^(model|quick)(-[1-9][0-9]{0,5})?\z")]
    private static partial Regex Id();

    /// <summary>It becomes a file name.</summary>
    public static bool IsId(string? id, string kind) => id is not null && Id().IsMatch(id) && id.StartsWith(kind);

    // ---------- the keys, in their files ----------

    string PathOf(string id) => Path.Combine(home, id + ".key");

    static string Text(JsonObject message, string name) =>
        message[name] is null ? "" : message[name] is JsonValue v && v.TryGetValue(out string? text) ? text : throw new UserError(string.Format(Texts.KeyBadField, name));

    static string Checked(string key) {
        if (key.Length == 0) return key;
        key = key.Trim();
        if (key.Length == 0) throw new UserError(Texts.KeyEmpty);
        // It goes into an HTTP header.
        if (key.Any(c => c is <= ' ' or > '~')) throw new UserError(Texts.KeyBadLetters);
        return key;
    }

    /// <summary>The main model in use as it is in the settings.</summary>
    public JsonObject? InUse() => Find(Keys(false), InUse(false));

    public string MainUrl => (string?)InUse()?["url"] ?? Models.Url;

    /// <summary>The key of the main model in use, or null if there is none this user can decrypt.</summary>
    public string? Read() => InUse(false) is { } id ? Load(id) : null;

    /// <summary>The key to send to the quick model in use; null for none. The main one goes to its own address only.</summary>
    public string? ReadQuick() =>
        (InUse(true) is { } id ? Load(id) : null) ?? ((string?)Model["quick"]?["url"] is { Length: > 0 } ? null : Read());

    string? Load(string id) {
        if (!File.Exists(PathOf(id))) return null;
        try {
            byte[] secret = Convert.FromBase64String(File.ReadAllText(PathOf(id)));
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(secret, null, DataProtectionScope.CurrentUser));
        } catch (Exception e) when (e is CryptographicException or FormatException) {
            return null;
        }
    }
}
