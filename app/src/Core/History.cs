using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Core;

/// <summary>Conversations as files, one each, on this computer only. The shape is Conversation in protocol.ts. A folder of the
/// same name holds what the core keeps for it: what its jobs know, files as they were before a change (files\), long outputs.</summary>
public partial class History {
    readonly string folder, traces;
    readonly HashSet<string> told = [];

    /// <summary>A file that cannot be made out, for a log. Told once for each.</summary>
    public event Action<string>? Failed;

    /// <param name="sample">Copied on the first run, to have something to show; null in the real product.</param>
    public History(string home, string? sample) {
        (folder, traces) = (Path.Combine(home, "history"), Path.Combine(home, "trace"));
        if (Directory.Exists(folder)) return;
        try {
            Directory.CreateDirectory(folder);   // the core notes nothing of a task without it, and may begin before the first save
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {   // told when something is to be saved
            return;
        }
        if (sample is null) return;
        foreach (string f in Directory.GetFiles(sample)) File.Copy(f, Path.Combine(folder, Path.GetFileName(f)));
    }

    [GeneratedRegex(@"^[0-9a-z-]{1,40}\z")]
    private static partial Regex Id();

    // An id comes from a page and becomes a file name.
    string PathOf(string id) => Path.Combine(folder, Checked(id) + Suffix);

    const string Suffix = ".json";

    /// <summary>The id, if it can be one.</summary>
    public static string Checked(string id) => Id().IsMatch(id) ? id : throw new UserError(Texts.NoChat);

    public void Save(JsonObject conversation) =>
        Files.Write(PathOf((string)conversation["id"]!), conversation.ToJsonString(Hub.Json));

    public JsonObject Load(string id) {
        string path = PathOf(id);
        if (!File.Exists(path)) throw new UserError(Texts.NoChat);
        try {
            return Read(path).Whole;
        } catch (Exception e) when (IsBroken(e)) {
            Tell(path, e);
            throw new UserError(Texts.ChatBroken);
        }
    }

    /// <summary>Newest first, without the entries. One that cannot be made out is "broken": it must not hide the others, nor
    /// be missing without a word.</summary>
    public JsonArray List() {
        if (!Directory.Exists(folder)) return [];
        return new JsonArray([.. Directory.GetFiles(folder, "*.json").Select(Outline).OfType<JsonObject>()
            .OrderByDescending(c => (long)c["updatedAt"]!)]);
    }

    JsonObject? Outline(string path) {
        try {
            return Read(path).Outline;
        } catch (FileNotFoundException) {   // deleted just now
            return null;
        } catch (Exception e) when (IsBroken(e) || e is IOException or UnauthorizedAccessException) {
            Tell(path, e);
            var o = Outline(path, Texts.ChatUnreadable, null, new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds(), 0, false);
            o["broken"] = true;
            return o;
        }
    }

    static JsonObject Outline(string path, string title, string? workspace, long updatedAt, int count, bool pinned) => new() {
        ["id"] = Path.GetFileNameWithoutExtension(path), ["title"] = title, ["workspace"] = workspace, ["updatedAt"] = updatedAt,
        ["count"] = count, ["pinned"] = pinned,
        ["undoable"] = Path.Combine(path[..^Suffix.Length], "files") is var kept && Directory.Exists(kept) && Directory.EnumerateFileSystemEntries(kept).Any(),
    };

    /// <summary>Throws what <see cref="IsBroken"/> knows if a part is missing that every conversation has.</summary>
    static (JsonObject Whole, JsonObject Outline) Read(string path) {
        var c = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        return (c, Outline(path, (string?)c["title"] ?? throw new FormatException("no title"), (string?)c["workspace"],
            (long)c["updatedAt"]!, c["items"]!.AsArray().Count, (bool?)c["pinned"] ?? false));
    }

    static bool IsBroken(Exception e) =>
        e is JsonException or InvalidOperationException or NullReferenceException or FormatException or ArgumentException;

    void Tell(string path, Exception e) {
        if (told.Add(path)) Failed?.Invoke($"cannot read {Path.GetFileName(path)}: {e}");
    }

    /// <summary>Everything something is kept of, also where only a part is left.</summary>
    public List<string> Ids() {
        IEnumerable<string> found = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*" + Suffix).Select(f => Path.GetFileNameWithoutExtension(f)).Concat(Directory.GetDirectories(folder).Select(d => Path.GetFileName(d)))
            : [];
        if (Directory.Exists(traces)) found = found.Concat(Directory.GetFiles(traces, "*.jsonl").Select(f => Path.GetFileNameWithoutExtension(f)));
        return [.. found.Where(id => Id().IsMatch(id)).Distinct()];
    }

    static bool IsLink(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    /// <summary>Takes away what would keep a folder from being deleted: a copy of a read-only file is read-only too, and a link
    /// to a folder is refused. Links are removed, never followed.</summary>
    static void Loosen(DirectoryInfo folder) {
        foreach (var f in folder.GetFiles())
            if (f.IsReadOnly && !IsLink(f.FullName)) f.IsReadOnly = false;
        foreach (var d in folder.GetDirectories())
            if (IsLink(d.FullName)) d.Delete();
            else Loosen(d);
    }

    /// <summary>With all that is kept for it.</summary>
    public void Delete(string id) {
        string path = PathOf(id), kept = Path.Combine(folder, id), trace = Path.Combine(traces, id + ".jsonl");
        try {
            // The conversation itself last: should something be in use, it is still listed and can be deleted again.
            if (Directory.Exists(kept)) {
                bool link = IsLink(kept);
                if (!link) Loosen(new DirectoryInfo(kept));
                Directory.Delete(kept, recursive: !link);
            }
            if (File.Exists(trace)) File.Delete(trace);
            if (File.Exists(path)) File.Delete(path);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            throw new UserError(string.Format(Texts.ChatNotDeleted, e.Message));
        }
    }
}
