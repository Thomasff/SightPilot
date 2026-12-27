using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Core;

/// <summary>
/// The memory page's half in the core. The files are the only record, so everything is read anew for each request, and
/// whoever changes them by other means is noticed. The messages and their shapes are in web/src/memory/data.ts.
/// </summary>
public partial class MemoryService : IService, IDisposable {
    const int SettleMs = 300;   // editors save in several steps

    readonly Hub hub;
    readonly MemoryFiles files;
    readonly Preinstalled preinstalled;
    readonly Rules rules;
    readonly Words words;
    readonly IMemoryAi ai;
    readonly History history;
    readonly FileSystemWatcher watcher;
    readonly Timer settle;

    // Changes shown to the user and not yet decided on, latest last.
    readonly List<(string Id, List<Change> Changes)> offers = [];
    int lastOffer, lastCount;

    /// <param name="fixtures">Where the memories that come with this version of the app are, see <see cref="Preinstalled"/>.</param>
    /// <param name="sample">Copied on the first run, to have something to show; null in the real product.</param>
    public MemoryService(Hub hub, string home, string fixtures, string? sample, IMemoryAi ai, History history) {
        (this.hub, this.ai, this.history) = (hub, ai, history);
        files = new(Path.Combine(home, "memory"));
        if (!Directory.Exists(files.Root)) {
            Directory.CreateDirectory(files.Root);
            if (sample is not null)
                foreach (string f in Directory.GetFiles(sample, "*", SearchOption.AllDirectories)) {
                    string to = Path.Combine(files.Root, Path.GetRelativePath(sample, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to);
                }
        }
        preinstalled = new(files, fixtures, e => hub.Run(() => Task.FromException(e)));   // the hub logs it
        preinstalled.Install();
        rules = new(files);
        words = new(files);
        lastCount = ProposalFiles().Count;
        settle = new(_ => hub.Run(() => {
            Tell();
            return Task.CompletedTask;
        }));
        watcher = new(files.Root) { IncludeSubdirectories = true };
        FileSystemEventHandler touched = (_, _) => settle.Change(SettleMs, Timeout.Infinite);
        watcher.Changed += touched;
        watcher.Created += touched;
        watcher.Deleted += touched;
        watcher.Renamed += (_, _) => settle.Change(SettleMs, Timeout.Infinite);
        watcher.Error += (_, _) => settle.Change(SettleMs, Timeout.Infinite);   // too much at once to list
        watcher.EnableRaisingEvents = true;
    }

    public void Dispose() {
        watcher.Dispose();
        settle.Dispose();
        GC.SuppressFinalize(this);
    }

    public IEnumerable<string> Handles => ["memory."];

    public IEnumerable<JsonObject> Snapshot() => [ProposalsEvent(), .. talks.Values.Select(ChatEvent), DraftEvent()];

    JsonObject ProposalsEvent() => new() { ["type"] = "proposals", ["count"] = lastCount = ProposalFiles().Count };

    /// <summary>Tells the pages to read again.</summary>
    void Tell() {
        int before = lastCount;
        var count = ProposalsEvent();
        if (lastCount != before) hub.Emit(count);
        hub.Emit(new() { ["type"] = "memory.changed" });
        Refit();
    }

    public Task<JsonNode?> Handle(string type, JsonObject m) => Task.FromResult(Do(type, m));

    JsonNode? Do(string type, JsonObject m) {
        switch (type) {
            case "memory.list": return Overview();
            case "memory.open": return Open(Str(m, "page"));
            case "memory.proposals": return new JsonArray([.. ProposalFiles().Select(f => ShowProposal(ReadProposal(f)))]);
            case "memory.say": Say(Str(m, "page"), Str(m, "text").Trim()); return null;
            case "memory.again": Again(Str(m, "page")); return null;
            case "memory.stop": TalkOn(Str(m, "page")).Turn?.Cancel(); return null;
            case "memory.new": NewChat(Str(m, "page")); return null;
            // For scripts: what a tool answers the model, as if in the conversation of a page.
            case "memory.dev-tool": return new MemoryTools(this, history, default, _ => Own(TalkOn((string?)m["page"] ?? "prefs").Page)).Call(Str(m, "name"), m["args"]!.AsObject());
            case "memory.undo": Drop((string?)m["ref"]); return null;
            case "memory.restore": return Restore(Str(m, "page"), (string?)m["path"]);
            case "memory.discard":
                offers.RemoveAll(o => o.Id == Str(m, "id"));
                return null;
        }
        // The rest change files.
        JsonObject done = new() { ["ok"] = true };
        try {
            switch (type) {
                case "memory.save": Save(m); break;
                case "memory.delete": Edit(m, null); break;
                case "memory.apply": if (!Apply(Str(m, "id"))) done["gone"] = true; break;
                case "memory.commit": Commit(); break;
                case "memory.unshelve": Unshelve(m); break;
                case "memory.keep": preinstalled.Keep(files.Allowed(Str(m, "path"))); break;
                case "memory.seen": See(Str(m, "page"), (string?)m["id"]); break;
                case "memory.decide": done["path"] = Decide(m); break;
                case "memory.rule.save": SaveRule(m); break;
                case "memory.rule.delete": rules.Change(Str(m, "mark"), all => all.RemoveAt(Index(all, m))); break;
                case "memory.rule.switch":
                    rules.Change(Str(m, "mark"), all => {
                        var rule = all[Index(all, m)]!.AsObject();
                        if ((bool)m["on"]!) rule.Remove("off");
                        else rule["off"] = true;
                    });
                    break;
                case "memory.rule.default": rules.SwitchDefault(m["ids"] is JsonArray ids ? [.. ids.Select(x => (string)x!)] : [Str(m, "id")], (bool)m["on"]!); break;
                case "memory.words.save": {
                    if (words.Read().File.Mark != Str(m, "mark")) throw new ChangedError();
                    files.Commit([words.Changed([(WordsOf(Str(m, "page")), m["words"]!.AsArray().Select(w => (string)w!))])]);
                    break;
                }
                case "memory.dev-propose": Propose(m["items"]!.AsArray()); break;
                default: throw new UserError(string.Format(Texts.NoFeature, type));
            }
        } catch (ChangedError) {
            return new JsonObject { ["conflict"] = true };
        }
        preinstalled.Note();
        Tell();
        return done;
    }

    static string Str(JsonObject m, string key) => (string?)m[key] ?? throw new UserError(string.Format(Texts.MemoryIncomplete, key));

    // ---------- pages ----------

    /// <summary>The folder a page shows, and the app if it is an app's.</summary>
    static (string Folder, string? App) Place(string page) => page switch {
        "prefs" => (MemoryFiles.Prefs, null),
        "flows" => (MemoryFiles.Flows, null),
        _ when page.StartsWith("app:") && KnownApps.IdOf(page[4..]) is { Length: > 0 } app => ($"{MemoryFiles.Apps}/{app}", app),
        _ => throw new UserError(Texts.MemoryNoPage),
    };

    /// <summary>Everything readable on a page, and what is not.</summary>
    (List<AiFile> Files, JsonArray Bad) Load(string page) {
        var (folder, app) = Place(page);
        var found = new List<AiFile>();
        var bad = new JsonArray();
        // A rule may name an app by something that cannot be a folder; it has no memories then.
        var paths = page == "prefs" ? [folder] : app is null || MemoryFiles.IsName(app) ? files.List(folder) : [];
        foreach (string path in paths) {
            try {
                var file = files.Read(path);
                if (file.Mark != "") found.Add(new(file, preinstalled.Of(file)));
            } catch (UserError e) {
                bad.Add(new JsonObject { ["path"] = path, ["why"] = e.Message });
            }
        }
        return (found, bad);
    }

    JsonObject Overview() {
        int Fresh(string page) => Load(page).Files.Sum(f => f.Entries.Count(IsNew));
        var ids = files.AppFolders().Select(a => a.ToLowerInvariant())
            .Where(a => files.List($"{MemoryFiles.Apps}/{a}").Count > 0).ToHashSet();
        try {
            foreach (var r in rules.Read().Rules)
                if ((string?)r!["app"] is { Length: > 0 } app) ids.Add(KnownApps.IdOf(app));
        } catch (UserError) {
            // Shown on the pages with rules.
        }
        try {
            ids.UnionWith(words.Read().All.Select(p => p.Key).Where(a => a != Words.Common));
        } catch (UserError) {
            // Shown on the pages with words.
        }
        var apps = ids.Select(id => (Id: id, Name: KnownApps.NameOf(id))).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
        return new() {
            ["apps"] = new JsonArray([.. apps.Select(a => (JsonNode)new JsonObject {
                ["id"] = a.Id, ["name"] = a.Name, ["fresh"] = Fresh("app:" + a.Id),
            })]),
        };
    }

    JsonObject Open(string page) {
        var (folder, app) = Place(page);
        var (found, bad) = Load(page);
        var o = new JsonObject {
            ["page"] = app is null ? page : "app:" + app,
            ["name"] = app is null ? Where(folder) : KnownApps.NameOf(app),
            ["entries"] = new JsonArray([.. found.SelectMany(f => f.Entries.Select(e => (f.Source.Mark, Entry: e)))
                .OrderBy(x => x.Entry.From switch { Entry.Self => 0, Entry.User => 1, _ => 2 }).ThenByDescending(x => x.Entry.Date)
                .Select(x => (JsonNode)new JsonObject {
                    ["id"] = x.Entry.Id, ["path"] = x.Entry.Path, ["mark"] = x.Mark, ["from"] = x.Entry.From, ["kind"] = Kind(x.Entry),
                    ["title"] = x.Entry.Title, ["text"] = x.Entry.Text, ["date"] = x.Entry.Date,
                    ["fresh"] = IsNew(x.Entry), ["changed"] = preinstalled.Changed(x.Entry),
                    ["shelved"] = Shelved(x.Entry.Path) ? true : null,
                })]),
            ["bad"] = bad,
            // Memories are filed by process name, which only a task or this list can tell.
            ["canAdd"] = app is null || KnownApps.Knows(app) || found.Count > 0,
            ["title"] = app is null ? null : KnownApps.TitleOf(app),
            ["restorable"] = preinstalled.Under(folder).Any(),
        };
        if (page != "flows") {
            try {
                var (all, file) = rules.Read();
                o["rulesMark"] = file.Mark;
                o["rules"] = new JsonArray([.. ShownRules(all, app)]);
            } catch (UserError e) {
                o["rulesBad"] = e.Message;
            }
            try {
                var (all, file) = words.Read();
                o["wordsMark"] = file.Mark;
                o["words"] = new JsonArray([.. Words.Of(all, app ?? Words.Common).Select(w => (JsonNode)w)]);
                o["wordsUnused"] = new JsonArray([.. Words.Unused(all, app ?? Words.Common).Select(w => (JsonNode)w)]);
            } catch (UserError e) {
                o["wordsBad"] = e.Message;
            }
        }
        return o;
    }

    /// <summary>What the model noted and what came with the app is about operating it; the rest are the user's ways,
    /// unless the file says otherwise by its name.</summary>
    static string Kind(Entry e) => e.From != Entry.User || e.Date is not null || Path.GetFileName(e.Path).StartsWith("经验") ? "experience" : "preference";

    /// <summary>The place in the user's words.</summary>
    static string Where(string path) {
        string[] parts = path.Split('/');
        return parts[0] == MemoryFiles.Prefs ? Texts.PagePrefs : parts[0] == MemoryFiles.Flows ? Texts.PageFlows : KnownApps.NameOf(parts[1].ToLowerInvariant());
    }

    // ---------- rules ----------

    /// <summary>The rules that hold for an app, those for every app last; or only the latter.</summary>
    IEnumerable<JsonNode> ShownRules(JsonArray all, string? app) {
        var off = rules.Off();
        var keys = RuleKeys(all);
        string? AppOf(JsonObject r) => (string?)r["app"] is { Length: > 0 } a ? KnownApps.IdOf(a) : null;
        return all.Select((r, i) => (Rule: r!.AsObject(), Index: i)).Where(x => AppOf(x.Rule) is var a && (a is null || a == app))
            .Select(x => {
                var r = x.Rule.DeepClone().AsObject();
                (r["index"], r["key"]) = (x.Index, keys[x.Index]);
                r["on"] = !(r["off"] is JsonValue v && v.TryGetValue(out bool isOff) && isOff);
                r["everywhere"] = AppOf(x.Rule) is null;
                return r;
            })
            .Concat(Rules.Defaults.Where(d => d.App is null || d.App == app).Select(d => new JsonObject {
                ["id"] = d.Id, ["key"] = d.Id, ["what"] = d.What, ["also"] = d.Also, ["then"] = "ask", ["on"] = !off.Contains(d.Id), ["everywhere"] = d.App is null,
                ["names"] = new JsonArray([.. d.Names.Select(n => (JsonNode)n)]), ["keys"] = new JsonArray([.. d.Keys.Select(k => (JsonNode)k)]),
            }))
            .OrderBy(r => (bool)r["everywhere"]!);
    }

    void SaveRule(JsonObject m) => rules.Change(Str(m, "mark"), all => {
        var rule = m["index"] is null ? [] : all[Index(all, m)]!.AsObject();
        Rules.Fill(rule, m["rule"]!.AsObject());
        if (m["index"] is null) all.Add(rule);
    });

    static int Index(JsonArray all, JsonObject m) =>
        (int)m["index"]! is var i && i >= 0 && i < all.Count ? i : throw new UserError(Texts.RuleNone);

    // ---------- words ----------

    /// <summary>What the words of a page are filed under.</summary>
    static string WordsOf(string page) => page switch {
        "prefs" => Words.Common,
        _ when Place(page).App is { } app => app,
        _ => throw new UserError(Texts.WordsNotHere),
    };

    // ---------- entries ----------

    void Save(JsonObject m) {
        string text = Str(m, "text").Trim();
        if (text.Length == 0) throw new UserError(Texts.MemoryEmpty);
        if (m["id"] is not null) {
            Edit(m, text);
            return;
        }
        string page = Str(m, "page");
        var (folder, app) = Place(page);
        if (page == "prefs") {
            // Only offered while there are none. If some appeared meanwhile, the page shows them before anything is written.
            files.Commit([new(folder, "", text + "\n")]);
            return;
        }
        if (app is not null) files.Allowed(folder + "/x");
        string prefix = app is not null && (string?)m["kind"] == "experience" ? "经验-" : "";
        files.Commit([new(files.NewName(folder, Entry.TitleOf(text), prefix), "", text + "\n")]);
    }

    static bool Shelved(string path) => path.Split('/') is [MemoryFiles.Apps, _, MemoryFiles.Shelf, _, ..];

    // One put away is known by its new place, but it is not new.
    bool IsNew(Entry e) => !Shelved(e.Path) && preinstalled.IsNew(e);

    /// <summary>Puts a file the model put away back among the others.</summary>
    void Unshelve(JsonObject m) {
        var file = files.Read(files.Allowed(Str(m, "path")));
        if (file.Mark == "" || file.Mark != Str(m, "mark") || !Shelved(file.Path)) throw new ChangedError();
        const string own = "-自记";   // names a file that is all the model's
        string folder = string.Join('/', file.Path.Split('/')[..2]), name = Path.GetFileNameWithoutExtension(file.Path), end = name.EndsWith(own) ? own : "";
        string To(int n) => $"{folder}/{name[..^end.Length]}{(n > 1 ? $" {n}" : "")}{end}.md";
        string to = To(Enumerable.Range(1, 1000).First(n => files.Read(To(n)).Mark == ""));
        files.Commit([new(to, "", file.Text), new(file.Path, file.Mark, null)]);
        See(preinstalled.Of(files.Read(to)));
    }

    /// <summary>Replaces or, with a null text, deletes one entry.</summary>
    void Edit(JsonObject m, string? text) {
        var file = files.Read(files.Allowed(Str(m, "path")));
        if (file.Mark != Str(m, "mark")) throw new ChangedError();
        var entry = preinstalled.Of(file).FirstOrDefault(e => e.Id == Str(m, "id")) ?? throw new ChangedError();
        files.Commit([new(file.Path, file.Mark, EntryText.With(file, (entry, text)))]);
        if (text is null) return;
        if (entry.From == Entry.Shipped) preinstalled.Edited(file.Path, text);
        // Whoever edits a note has read it.
        if (entry.From == Entry.Self)
            See(preinstalled.Of(files.Read(file.Path)).Where(e => e.Start == entry.Start));
    }

    void See(string page, string? id) =>
        See(Load(page).Files.SelectMany(f => f.Entries).Where(e => id is null || e.Id == id));

    void See(IEnumerable<Entry> entries) {
        var all = files.AppFolders().Select(a => "app:" + a.ToLowerInvariant()).Append("flows")
            .SelectMany(p => Load(p).Files).SelectMany(f => f.Entries);
        preinstalled.See(entries, all);
    }

    // ---------- changes shown before they are saved ----------

    /// <summary>Remembers changes under an id the page can save them by. The page gets the comparison only.</summary>
    JsonObject Offer(List<(Source Old, string? Text)> changes) {
        string id = $"o{++lastOffer}";
        if (changes.Count > 0) offers.Add((id, [.. changes.Select(c => new Change(c.Old.Path, c.Old.Mark, c.Text))]));
        if (offers.Count > 20) offers.RemoveAt(0);
        return new() {
            ["id"] = id,
            ["files"] = new JsonArray([.. changes.Select(c => {
                string? before = c.Old.Mark == "" ? null : c.Old.Text;
                return (JsonNode)new JsonObject {
                    ["path"] = c.Old.Path, ["where"] = Where(c.Old.Path),
                    ["title"] = c.Old.Path == MemoryFiles.Prefs ? "" : Entry.TitleOf(c.Text ?? before ?? ""),
                    ["op"] = c.Text is null ? "delete" : before is null ? "add" : "edit",
                    ["lines"] = LineDiff.Between(before, c.Text),
                };
            })]),
        };
    }

    /// <returns>Whether it is still known.</returns>
    bool Apply(string id) {
        int at = offers.FindIndex(o => o.Id == id);
        if (at < 0) return false;
        try {
            files.Commit(offers[at].Changes);
        } catch (ChangedError) {
            offers.RemoveAt(at);
            throw;
        }
        offers.RemoveAt(at);
        return true;
    }

    JsonObject Restore(string page, string? only) {
        var changes = new List<(Source, string?)>();
        foreach (string path in preinstalled.Under(Place(page).Folder)) {
            if (only is not null && path != only) continue;
            var file = files.Read(path);
            if (preinstalled.Restored(file) is { } c) changes.Add((file, c.Text));
        }
        return Offer(changes);
    }

    // ---------- proposals ----------

    [GeneratedRegex(@"\A类别：(.*)\n位置：(.*)\n来源：([\s\S]*?)\n内容：\n([\s\S]*)\z")]
    private static partial Regex ProposalShape();

    record Proposal(Source File, string Kind, string? Path, string Why, string Text);

    /// <summary>Newest first: the names start with the time.</summary>
    List<string> ProposalFiles() {
        try {
            return [.. files.List(MemoryFiles.Proposals).Where(f => f.EndsWith(".md", StringComparison.OrdinalIgnoreCase)).Reverse()];
        } catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException) {
            return [];
        }
    }

    /// <summary>Path is null if it cannot be filed: not written as agreed, or meant for a place of no business.</summary>
    Proposal ReadProposal(string path) {
        Source file;
        try {
            file = files.Read(path);
        } catch (UserError e) {
            return new(new(path, "", files.MarkOf(path)), "", null, "", e.Message);
        }
        if (ProposalShape().Match(file.Text.Replace("\r\n", "\n")) is not { Success: true } m) return new(file, "", null, "", file.Text);
        string? to = null;
        try {
            to = files.Allowed(m.Groups[2].Value.Trim());
        } catch (UserError) {
        }
        return new(file, m.Groups[1].Value.Trim(), to, m.Groups[3].Value.Trim(), m.Groups[4].Value.Trim());
    }

    static JsonNode ShowProposal(Proposal p) => new JsonObject {
        ["name"] = Path.GetFileName(p.File.Path), ["mark"] = p.File.Mark, ["kind"] = p.Kind, ["why"] = p.Why, ["text"] = p.Text,
        ["where"] = p.Path is null ? null : Where(p.Path), ["page"] = p.Path is null ? null : PageOf(p.Path),
    };

    static string PageOf(string path) =>
        path == MemoryFiles.Prefs ? "prefs" : path.StartsWith(MemoryFiles.Flows + "/") ? "flows" : "app:" + path.Split('/')[1].ToLowerInvariant();

    /// <summary>Files a proposal where it said, or drops it. Returns where it went.</summary>
    string? Decide(JsonObject m) {
        string path = ProposalFiles().FirstOrDefault(f => Path.GetFileName(f) == Str(m, "name")) ?? throw new ChangedError();
        var p = ReadProposal(path);
        if (p.File.Mark != Str(m, "mark")) throw new ChangedError();
        var gone = new Change(path, p.File.Mark, null);
        if (!(bool)m["yes"]!) {
            files.Commit([gone]);
            return null;
        }
        if (p.Path is null) throw new UserError(Texts.ProposalPartial);
        string text = ((string?)m["text"] ?? p.Text).Trim();
        if (text.Length == 0) throw new UserError(Texts.MemoryEmpty);
        // Originals stay as they came, so that they can be restored.
        string to = preinstalled.Ships(p.Path) ? files.NewName(p.Path[..p.Path.LastIndexOf('/')], Entry.TitleOf(text)) : p.Path;
        var file = files.Read(to);
        files.Commit([new(to, file.Mark, EntryText.Plus(file, text)), gone]);
        return PageOf(to);
    }

    /// <summary>For scripts: what the review after a task would leave behind.</summary>
    void Propose(JsonArray items) {
        for (int i = 0, n = 1; i < items.Count; n++) {
            string path = string.Create(CultureInfo.InvariantCulture, $"{MemoryFiles.Proposals}/{DateTime.Now:yyyyMMdd-HHmmss}-{n}.md");
            if (File.Exists(files.Resolve(path))) continue;
            var it = items[i++]!;
            files.Commit([new(path, "", $"类别：{it["kind"]}\n位置：{it["path"]}\n来源：{it["why"]}\n内容：\n{it["text"]}\n")]);
        }
    }
}
