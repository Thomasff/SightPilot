using System.Globalization;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// The conversation the user is in, and what they do to it and to the past ones. The core adds to it.
///   "conversation.new" { workspace? }, "conversation.open" { id }, "workspace" { path }
///   "history.list", "history.get" { id }, "history.delete" { id, item? } or { ids }, "history.rename" { id, title },
///   "history.pin" { id, on }, "history.workspace" { ids, path }, "history.fork" { id }
/// Besides the fields of Conversation in protocol.ts a file may have "named": true, once its title is more than the first
/// words of the user: it was given by the user or by <see cref="Name"/>.
/// </summary>
public class Conversations(Hub hub, SettingsStore settings, History history) : IService {
    readonly Random random = new();
    int lastId;
    bool unsaved;   // told once, not at every entry

    public JsonObject Current { get; private set; } = New(NewId(new()));

    /// <summary>Whether a task is being worked on, so that its conversation has to stay.</summary>
    public Func<bool> Busy { get; set; } = () => false;

    /// <summary>Ends what is still done for a conversation, which is about to be deleted. If that fails it is not deleted.</summary>
    public Func<string, Task> Closing { get; set; } = _ => Task.CompletedTask;

    readonly HashSet<string> closing = [];

    /// <summary>Another conversation is open.</summary>
    public event Action? Opened;

    /// <summary>What was said in the open one, or where it works, is not what it was: also when another is open.</summary>
    public event Action? Changed;

    public static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    static JsonObject New(string id, string? workspace = null) => new() {
        ["id"] = id, ["title"] = Texts.NewChat, ["workspace"] = workspace, ["updatedAt"] = Now, ["items"] = new JsonArray(),
    };

    static string NewId(Random random) => string.Create(CultureInfo.InvariantCulture, $"{DateTime.Now:yyyyMMdd-HHmmss}-{random.Next(0x1000, 0x10000):x}");

    public IEnumerable<string> Handles => ["conversation.", "workspace", "history."];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    JsonObject Event() => new() { ["type"] = "conversation", ["conversation"] = Current.DeepClone() };

    public async Task<JsonNode?> Handle(string type, JsonObject m) {
        JsonNode? result = null;
        switch (type) {
            case "workspace":
                // Trusted first: a path that is refused there is no workspace either.
                if ((string?)m["path"] is { } dir) settings.Trust(dir);
                WorkIn((string?)m["path"]);
                break;
            case "conversation.new":
                // In the same place as the open one, unless told where.
                Open(New(NewId(random), (string?)(m.ContainsKey("workspace") ? m["workspace"] : Current["workspace"])));
                result = (string)Current["id"]!;
                break;
            case "conversation.open": Open((string)m["id"]!); break;
            case "history.list": result = history.List(); break;
            case "history.get": result = history.Load((string)m["id"]!); break;
            case "history.delete" when m["ids"] is JsonArray ids: await Delete(Each(ids)); break;
            case "history.delete": await Delete((string)m["id"]!, (string?)m["item"]); break;
            case "history.rename":
                string title = string.Join(' ', ((string)m["title"]!).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (title.Length == 0) throw new UserError(Texts.ChatNoName);
                Change((string)m["id"]!, c => (c["title"], c["named"]) = (title, true));
                break;
            case "history.pin": Change((string)m["id"]!, c => c["pinned"] = (bool)m["on"]!); break;
            case "history.fork": result = Fork((string)m["id"]!); break;
            case "history.workspace":
                string path = (string)m["path"]!;
                settings.Trust(path);
                await ForEach(Each(m["ids"]!), id => {
                    if (id == (string?)Current["id"]) WorkIn(path);
                    else Change(id, c => c["workspace"] = path);
                    return Task.CompletedTask;
                });
                break;
            default: throw new UserError(string.Format(Texts.NoFeature, type));
        }
        return result;
    }

    static string[] Each(JsonNode ids) => [.. ids.AsArray().Select(i => (string)i!)];

    /// <summary>One that is refused does not hold up the others.</summary>
    static async Task ForEach(string[] ids, Func<string, Task> what) {
        UserError? failed = null;
        foreach (string id in ids) {
            try {
                await what(id);
            } catch (UserError e) {
                failed ??= e;
            }
        }
        if (failed is not null) throw failed;
    }

    /// <summary>Where the open conversation works from now on.</summary>
    void WorkIn(string? path) {
        Current["workspace"] = path;
        Save();
        hub.Emit(Event());
        Changed?.Invoke();
    }

    void IdleOnly() {
        if (Busy()) throw new UserError(Texts.ChatBusy);
    }

    public void Open(string id) =>
        Open(closing.Contains(id) ? throw new UserError(Texts.ChatGoing) : history.Load(id));

    void Open(JsonObject c) {
        IdleOnly();
        Current = c;
        Opened?.Invoke();
        hub.Emit(Event());
        Changed?.Invoke();
    }

    /// <summary>A conversation with all that is kept for it.</summary>
    async Task Remove(string id, string? workspace = null) {
        History.Checked(id);
        // Left first: a task that waits for a job of it would take the end of that for news.
        if (id == (string?)Current["id"]) Open(New(NewId(random), workspace));
        closing.Add(id);
        try {
            await Closing(id);
            history.Delete(id);
        } finally {
            closing.Remove(id);
        }
    }

    async Task Delete(string[] ids) {
        if (ids.Contains((string?)Current["id"])) IdleOnly();
        await ForEach(ids, id => Remove(id));
    }

    async Task Delete(string id, string? item) {
        bool open = id == (string?)Current["id"];
        if (open) IdleOnly();
        if (item is null) {
            await Remove(id);
            return;
        }
        var c = open ? Current : history.Load(id);
        var items = c["items"]!.AsArray();
        if (items.FirstOrDefault(i => (string?)i!["id"] == item) is { } gone) items.Remove(gone);
        if (items.Count > 0) {
            history.Save(c);
            if (!open) return;
            hub.Emit(Event());
            Changed?.Invoke();
        } else {
            await Remove(id, (string?)c["workspace"]);
        }
    }

    /// <summary>Changes what is noted about a conversation, not what was said. The one being worked on may be changed too.</summary>
    void Change(string id, Action<JsonObject> how) {
        bool open = id == (string?)Current["id"];
        var c = open ? Current : history.Load(id);
        how(c);
        history.Save(c);
        if (open) hub.Emit(Event());
    }

    /// <summary>A copy to go on from in another direction. It is not opened.</summary>
    string Fork(string id) {
        var c = id == (string?)Current["id"] ? Current.DeepClone().AsObject() : history.Load(id);
        c["id"] = NewId(random);
        c["title"] = "fork · " + (string?)c["title"];
        c["named"] = true;
        c["updatedAt"] = Now;
        c.Remove("pinned");
        // What the files were before belongs to the original.
        foreach (var i in c["items"]!.AsArray().OfType<JsonObject>().Where(i => i.ContainsKey("files"))) {
            i["text"] = TextOf(i);
            i.Remove("files");
        }
        history.Save(c);
        history.CopyPast(id, (string)c["id"]!);
        return (string)c["id"]!;
    }

    /// <summary>Gives a conversation a title in place of the user's first words, unless it is gone or has one by now.</summary>
    public void Name(string id, string title) {
        try {
            if ((bool?)(id == (string?)Current["id"] ? Current : history.Load(id))["named"] == true) return;
        } catch (UserError) {
            return;
        }
        Change(id, c => (c["title"], c["named"]) = (title, true));
    }

    /// <summary>What an entry says. A result may have only files.</summary>
    public static string TextOf(JsonNode item) =>
        (string?)item["text"] ?? (item["files"] is JsonArray files ? string.Format(Texts.FilesChanged, files.Count) : "");

    /// <summary>The jobs as the pages get them: one of another conversation comes with the title of that.</summary>
    public JsonArray Titled(JsonArray jobs) {
        jobs = jobs.DeepClone().AsArray();
        foreach (var j in jobs) {
            string id = (string)j!["conversation"]!;
            if (id == (string?)Current["id"]) continue;
            try {
                j["from"] = (string?)history.Load(id)["title"];
            } catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException) {
                j["from"] = Texts.AnotherChat;
            }
        }
        return jobs;
    }

    /// <summary>Notes what became of changed files, in the entries that tell of them.</summary>
    public void Note(string id, JsonArray files) {
        bool open = id == (string?)Current["id"];
        try {
            var c = open ? Current : history.Load(id);
            var told = c["items"]!.AsArray().Where(i => i!["files"] is JsonArray old && Renew(old, files)).ToList();
            if (told.Count == 0) return;
            if (!open) history.Save(c);
            else {
                Save();
                foreach (var i in told) hub.Emit(new() { ["type"] = "item", ["item"] = i!.DeepClone() });
            }
        } catch (UserError) {
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
        }

        static bool Renew(JsonArray old, JsonArray files) {
            bool any = false;
            for (int n = 0; n < old.Count; n++) {
                if (files.FirstOrDefault(f => (string?)f!["id"] == (string?)old[n]!["id"]) is not { } now) continue;
                old[n] = now.DeepClone();
                any = true;
            }
            return any;
        }
    }

    public string NextId(string kind) => $"{kind}{Now:x}-{++lastId}";

    /// <summary>Puts an entry into the open conversation, with an id and a time unless it has them. The user's first words
    /// become the title, unless they gave it one already.</summary>
    public void Add(JsonObject item) {
        var items = Current["items"]!.AsArray();
        if (items.Count == 0 && (string?)item["kind"] == "user" && (bool?)Current["named"] != true) {
            Current["title"] = (string?)item["text"];
            hub.Emit(Event());
        }
        item["id"] ??= NextId("i");
        item["at"] ??= Now;
        items.Add(item.DeepClone());
        Current["updatedAt"] = Now;
        Save();
        hub.Emit(new() { ["type"] = "item", ["item"] = item });
    }

    /// <summary>Puts an entry into the conversation it belongs to, open or not, unless that is gone by now.</summary>
    public void Add(JsonObject item, string id) {
        if (id == (string?)Current["id"]) {
            Add(item);
            return;
        }
        try {
            var c = history.Load(id);
            c["items"]!.AsArray().Add(item);
            history.Save(c);
        } catch (UserError) {
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
        }
    }

    /// <summary>A history that cannot be written is no reason to stop working, or not to stop when told.</summary>
    void Save() {
        if (Current["items"]!.AsArray().Count == 0) return;
        try {
            history.Save(Current);
            unsaved = false;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            hub.Report(e);
            if (!unsaved) hub.Emit(new() { ["type"] = "toast", ["title"] = Texts.ChatNotSaved, ["text"] = string.Format(Texts.ChatNotSavedWhy, e.Message) });
            unsaved = true;
        }
    }
}
