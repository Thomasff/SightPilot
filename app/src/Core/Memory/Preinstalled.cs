using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// The memories that come with the app, and what must be known about the memory folder besides its files: which
/// original each was installed from, what the user made of it, and which of the model's notes the user has seen. Kept in
/// rules\state.json, where the model neither reads nor writes. The originals themselves are never written.
/// </summary>
public class Preinstalled {
    readonly MemoryFiles files;
    readonly string fixtures;
    readonly Action<Exception> failed;
    readonly Dictionary<string, string> shipped = new(StringComparer.OrdinalIgnoreCase);   // in every language
    readonly HashSet<string> wanted = new(StringComparer.OrdinalIgnoreCase);               // those in the language in use
    readonly Dictionary<string, string> installed = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> edited = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> seen = [];

    /// <param name="fixtures">Has the originals in preinstalled\, laid out like the memory folder, and the English ones in en\preinstalled\.</param>
    /// <param name="failed">Told when state.json cannot be written. The memories themselves are safe then, so nobody
    /// is bothered with it.</param>
    public Preinstalled(MemoryFiles files, string fixtures, Action<Exception> failed) {
        (this.files, this.fixtures, this.failed) = (files, fixtures, failed);
        try {
            var state = JsonNode.Parse(files.Read(MemoryFiles.State) is { Mark: not "" } s ? s.Text : "{}") as JsonObject;
            foreach (var (path, hash) in state?["installed"] as JsonObject ?? []) installed[path] = (string?)hash ?? "";
            foreach (var (path, hash) in state?["edited"] as JsonObject ?? []) edited[path] = (string?)hash ?? "";
            foreach (var id in state?["seen"] as JsonArray ?? []) seen.Add((string?)id ?? "");
        } catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or UserError) {
            // Nothing here is worth stopping for: notes show as new again, edited originals count as edited.
        }
    }

    /// <summary>Takes the originals. They have other names in each language.</summary>
    void Ship() {
        string now = Path.Combine(fixtures, "preinstalled"), other = Path.Combine(fixtures, "en", "preinstalled");
        if (Language.Now == Language.English && Directory.Exists(other)) (now, other) = (other, now);
        shipped.Clear();
        wanted.Clear();
        foreach (string folder in (string[])[other, now])
            foreach (string f in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.md", SearchOption.AllDirectories) : []) {
                string path = Path.GetRelativePath(folder, f).Replace('\\', '/');
                shipped[path] = File.ReadAllText(f).Replace("\r\n", "\n");
                if (folder == now) wanted.Add(path);
            }
    }

    public List<Entry> Of(Source file) =>
        EntryText.Of(file, shipped.GetValueOrDefault(file.Path), Known(file.Path));

    string?[] Known(string path) => shipped.TryGetValue(path, out string? original)
        ? [edited.GetValueOrDefault(path), EntryText.Hash(original), installed.GetValueOrDefault(path)] : [];

    public bool Ships(string path) => shipped.ContainsKey(path);

    // ---------- installing ----------

    /// <summary>Brings the folder up to the originals of this version: adds what was never installed, updates what the
    /// user did not touch. What the user edited or deleted stays that way. Those of another language go if nothing was
    /// changed in them or added. Call again after the language changed.</summary>
    public void Install() {
        Ship();
        bool gone = false;
        foreach (var (path, original) in shipped) {
            try {
                var file = files.Read(path);
                bool first = !installed.ContainsKey(path);
                if (!wanted.Contains(path) && file.Mark != "" && !first && EntryText.Hash(file.Text) == installed[path]) {
                    files.Commit([new(path, file.Mark, null)]);
                    gone |= installed.Remove(path);   // not deleted by the user: it comes back with its language
                } else if (file.Mark == "" ? first && wanted.Contains(path) : !first && BaseHash(file) == installed[path] && !Current(path))
                    files.Commit([Restored(file)!]);
            } catch (Exception e) when (e is UserError or ChangedError) {
                // Left as it is; the next start tries again.
            }
        }
        if (gone) Save();
        Note();
    }

    bool Current(string path) => installed.GetValueOrDefault(path) == EntryText.Hash(shipped[path]);

    string? BaseHash(Source file) =>
        Of(file).FirstOrDefault(e => e.From == Entry.Shipped) is { } e ? EntryText.Hash(e.Text) : null;

    /// <summary>Records the originals that are in place now, and forgets edits of them. Call after anything was written.</summary>
    public void Note() {
        bool changed = false;
        foreach (string path in shipped.Keys) {
            if (Current(path) && !edited.ContainsKey(path)) continue;
            try {
                if (BaseHash(files.Read(path)) != EntryText.Hash(shipped[path])) continue;
            } catch (UserError) {
                continue;
            }
            installed[path] = EntryText.Hash(shipped[path]);
            edited.Remove(path);
            changed = true;
        }
        if (changed) Save();
    }

    /// <summary>The user stays with their own text though the original has a newer version.</summary>
    public void Keep(string path) {
        if (!shipped.TryGetValue(path, out string? original)) return;
        installed[path] = EntryText.Hash(original);
        Save();
    }

    /// <summary>Records what the user made of an original, so that it is not taken for something added to it.</summary>
    public void Edited(string path, string text) {
        edited[path] = EntryText.Hash(text);
        Save();
    }

    // ---------- restoring ----------

    /// <summary>The originals under a folder: those in the language in use, and what is left of others.</summary>
    public IEnumerable<string> Under(string folder) =>
        shipped.Keys.Where(p => p.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase) && (wanted.Contains(p) || Left(p))).Order();

    bool Left(string path) {
        try {
            return BaseHash(files.Read(path)) is not null;
        } catch (UserError) {
            return false;
        }
    }

    /// <summary>The file with its original back in place and everything added to it kept. Null if nothing would change.</summary>
    public Change? Restored(Source file) {
        string original = shipped[file.Path];
        int end = EntryText.BaseEnd(file.Text, original, Known(file.Path));
        if (EntryText.Hash(file.Text[..end]) == EntryText.Hash(original)) return null;
        string added = file.Text[end..].TrimStart('\r', '\n');
        return new(file.Path, file.Mark, MemoryFiles.Fit(original.TrimEnd('\n') + "\n", file.Text) + added);
    }

    /// <summary>null: as it came. "edited": by the user. "outdated": by the user, and the original is newer since.</summary>
    public string? Changed(Entry e) =>
        e.From != Entry.Shipped || EntryText.Hash(e.Text) == EntryText.Hash(shipped[e.Path]) ? null
        : Current(e.Path) || !installed.ContainsKey(e.Path) ? "edited" : "outdated";

    // ---------- new notes ----------

    public bool IsNew(Entry e) => e.From == Entry.Self && !seen.Contains(SeenKey(e));

    // Without the path in full, to keep the list short; it holds one line per note ever kept.
    static string SeenKey(Entry e) => EntryText.Hash(e.Id);

    /// <summary>Marks notes as seen, and forgets those that are gone.</summary>
    /// <param name="all">Every note there is.</param>
    public bool See(IEnumerable<Entry> notes, IEnumerable<Entry> all) {
        bool changed = false;
        foreach (var e in notes) changed |= e.From == Entry.Self && seen.Add(SeenKey(e));
        if (!changed) return false;
        seen.IntersectWith(all.Select(SeenKey));
        Save();
        return true;
    }

    void Save() {
        static JsonObject Sorted(Dictionary<string, string> d) =>
            new(d.OrderBy(x => x.Key).Select(x => KeyValuePair.Create(x.Key, (JsonNode?)x.Value)));
        var state = new JsonObject {
            ["installed"] = Sorted(installed),
            ["edited"] = Sorted(edited),
            ["seen"] = new JsonArray([.. seen.Order().Select(s => (JsonNode)s)]),
        };
        try {
            Files.Write(files.Resolve(MemoryFiles.State), state.ToJsonString(new(Hub.Json) { WriteIndented = true }));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or UserError) {
            failed(e);
        }
    }
}
