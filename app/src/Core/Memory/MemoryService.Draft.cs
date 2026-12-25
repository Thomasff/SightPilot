using System.Text;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

// What the assistant wants changed. It is kept here, memory by memory and rule by rule, the words of a page as one, and nothing reaches the files
// before the user saves it. Each change is tied to the text it was made from, not to a state of the file, so the user can
// go on changing other things by hand meanwhile.
public partial class MemoryService {
    /// <summary>A memory, a rule or the words of a page, one a line, as the model knows it, by a short name of its own.</summary>
    /// <param name="Key">What it is found by on disk; null for a new one.</param>
    /// <param name="Was">Its text on disk, for a rule its JSON; null for a new one.</param>
    sealed record Thing(string Ref, string Kind, string Page, string Group, string? Key, string? Was) {
        public const string Entry = "entry", Rule = "rule", Default = "default", Words = "words";

        string? now = Was;
        /// <summary>What it is to become; null to delete it.</summary>
        public string? Now {
            get => now;
            set {
                now = value;
                if (!Changed) By = null;
            }
        }

        /// <summary>The page in whose conversation it was changed first.</summary>
        public string? By { get; set; }

        public bool IsRule => Kind is Rule or Default;

        public bool Changed => !IsRule ? Now != Was : !JsonNode.DeepEquals(Parse(Was), Parse(Now));
        public static JsonNode? Parse(string? json) => json is null ? null : JsonNode.Parse(json);
    }

    /// <param name="Note">Where a memory comes from, for the model.</param>
    record OnDisk(string Kind, string Page, string Group, string Key, string Text, string Note);

    readonly List<Thing> things = [];   // in the order the model met them
    int lastRef;

    IEnumerable<Thing> Staged => things.Where(t => t.Changed);

    // ---------- what is there ----------

    static string PageName(string page) => page switch {
        "prefs" => Texts.PagePrefs, "flows" => Texts.PageFlows, "proposals" => Texts.PageProposals, _ => KnownApps.NameOf(page["app:".Length..]),
    };

    /// <summary>The same with what the model calls it.</summary>
    static string Named(string page) => PageName(page) + Language.Of($"（{page}）", $" ({page})");

    static string Usual(string page) => page == "proposals" ? page : Place(page).App is { } app ? "app:" + app : page;

    /// <summary>What tells the user's rules apart: their whole text, and a number for those that are alike.</summary>
    static List<string> RuleKeys(JsonArray all) {
        var keys = new List<string>();
        foreach (var r in all) {
            string text = r!.ToJsonString(Hub.Json);
            int twins = keys.Count(k => k == text || k.StartsWith(text + "~"));
            keys.Add(twins > 0 ? $"{text}~{twins}" : text);
        }
        return keys;
    }

    static string RulePage(string? app) => app is { Length: > 0 } ? "app:" + KnownApps.IdOf(app) : "prefs";

    /// <summary>Everything on a page that can be changed. On an app's page these include the rules for every app.</summary>
    /// <param name="unread">Told of what cannot be read, so that it is not taken for gone.</param>
    List<OnDisk> Things(string page, Action<string>? unread = null) {
        var (found, bad) = Load(page);
        foreach (var b in bad) unread?.Invoke((string)b!["path"]!);
        var all = found.SelectMany(f => f.Entries).Select(e => new OnDisk(Thing.Entry, page, Kind(e), e.Id, e.Text,
            e.From switch { Entry.Shipped => Language.Of("预装", "preinstalled"), Entry.Self => Language.Of($"模型自记 {e.Date}", $"noted by the model {e.Date}"), _ => Language.Of("用户写的", "written by the user") })).ToList();
        if (page == "flows") return all;
        bool Here(string at) => at == page || at == "prefs";
        try {
            var own = rules.Read().Rules;
            all.AddRange(own.Zip(RuleKeys(own), (r, key) => new OnDisk(Thing.Rule, RulePage((string?)r!["app"]), "", key, r.ToJsonString(Hub.Json), ""))
                .Where(r => Here(r.Page)));
        } catch (UserError) {
            unread?.Invoke(MemoryFiles.Rules);
        }
        try {
            all.Add(new(Thing.Words, page, "", page, string.Join('\n', Words.Of(words.Read().All, WordsOf(page))), ""));
        } catch (UserError) {
            unread?.Invoke(MemoryFiles.Words);
        }
        var off = rules.Off();
        all.AddRange(Rules.Defaults.Select(d => new OnDisk(Thing.Default, RulePage(d.App), "", d.Id, DefaultJson(d, !off.Contains(d.Id)), Language.Of("内置，", "built-in, ")))
            .Where(r => Here(r.Page)));
        return all;
    }

    static string DefaultJson(DefaultRule d, bool on) {
        var o = new JsonObject { ["what"] = d.What, ["then"] = "ask" };
        if (d.Names.Length > 0) o["names"] = new JsonArray([.. d.Names.Select(n => (JsonNode)n)]);
        if (d.Keys.Length > 0) o["keys"] = new JsonArray([.. d.Keys.Select(k => (JsonNode)k)]);
        if (d.App is not null) o["app"] = KnownApps.TitleOf(d.App);
        if (!on) o["off"] = true;
        return o.ToJsonString(Hub.Json);
    }

    static bool IsOn(JsonNode rule) => !(rule["off"] is JsonValue v && v.TryGetValue(out bool off) && off);

    // ---------- for the model ----------

    Thing Known(OnDisk x) {
        // A default rule keeps its id while it changes.
        things.RemoveAll(t => t.Kind == x.Kind && t.Key == x.Key && t.Was != x.Text && !t.Changed);
        var known = things.FirstOrDefault(t => t.Kind == x.Kind && t.Key == x.Key);
        if (known is null) things.Add(known = new($"{(x.Kind == Thing.Entry ? "m" : x.Kind == Thing.Words ? "w" : "r")}{++lastRef}", x.Kind, x.Page, x.Group, x.Key, x.Text));
        return known;
    }

    /// <summary>A page as the model reads it, the changes not saved yet included. A line that starts with [name] begins
    /// a memory or a rule; everything taken from a file is indented, so that no file can pass for another one.</summary>
    internal string Describe(string page) {
        page = Usual(page);
        var text = new StringBuilder($"# {Named(page)}\n");
        if (page == "proposals") {
            foreach (var p in ProposalFiles().Select(ReadProposal))
                text.Append(Language.Of(
                    $"- {p.Kind}，要记到：{(p.Path is null ? "（写得不完整，没法直接记下）" : Named(PageOf(p.Path)))}，来源：{p.Why}\n{Indent(p.Text)}\n",
                    $"- {InEnglish(p.Kind)}, to be saved to: {(p.Path is null ? "(incomplete, cannot be saved as it is)" : Named(PageOf(p.Path)))}, source: {p.Why}\n{Indent(p.Text)}\n"));
            return text.Append(Language.Of("这里的内容由用户自己选记或不记，你不能处理，可以帮用户判断。\n", "The user decides what is remembered here and what is skipped. You cannot do it for them, but you can help them judge.\n")).ToString();
        }
        var bad = new List<string>();
        var shown = Things(page, bad.Add).Select(x => (Thing: Known(x), x.Note)).ToList();
        shown.AddRange(things.Where(t => t.Key is null && t.Changed && (t.Page == page || t.Kind == Thing.Rule && t.Page == "prefs")).Select(t => (t, "")));
        if (page != "flows") {
            text.Append(Language.Of("## 规则\n", "## Rules\n"));
            foreach (var (t, note) in shown.Where(x => x.Thing.IsRule)) {
                var r = Thing.Parse(t.Now ?? t.Was)!;
                string app = (string?)r["app"] is { Length: > 0 } a ? Language.Of($"只管 {KnownApps.NameOf(KnownApps.IdOf(a))}", $"only {KnownApps.NameOf(KnownApps.IdOf(a))}") : Language.Of("所有软件", "all apps");
                text.Append($"[{t.Ref}] {(IsOn(r) ? Language.Of("开", "on") : Language.Of("关", "off"))} · {((string?)r["then"] == "ask" ? Language.Of("先问", "ask first") : Language.Of("拦下", "block"))} · {note}{app} · {OneLine((string)r["what"]!)}{Mark(t)}\n");
                foreach (var (key, name) in ((string, string)[])[("names", Language.Of("按钮", "Buttons")), ("keys", Language.Of("按键", "Keys"))])
                    if (r[key] is JsonArray { Count: > 0 } words) text.Append($"  {name}{Language.Of("：", ": ")}{string.Join(Language.Of("、", ", "), words.Select(w => OneLine((string)w!)))}\n");
            }
        }
        foreach (var (t, _) in shown.Where(x => x.Thing.Kind == Thing.Words))
            text.Append(Language.Of(
                $"## 常用词（{t.Ref}）{Mark(t)}\n词：{(t.Now is { Length: > 0 } w ? w.Replace("\n", "、") : "（没有）")}\n",
                $"## Vocabulary ({t.Ref}){Mark(t)}\nWords: {(t.Now is { Length: > 0 } x ? x.Replace("\n", ", ") : "(none)")}\n"));
        text.Append(Language.Of("## 记忆\n", "## Memory\n"));
        foreach (var (t, note) in shown.Where(x => x.Thing.Kind == Thing.Entry))
            text.Append($"[{t.Ref}] {(page == "flows" ? Language.Of("流程", "workflow") : t.Group == "experience" ? Language.Of("经验", "tip") : Language.Of("称呼与偏好", "names & preferences"))}{(note == "" ? "" : " · " + note)}{Mark(t)}\n{Indent(t.Now ?? t.Was!)}\n");
        foreach (string path in bad) text.Append(Language.Of($"读不出来：{path}\n", $"Cannot be read: {path}\n"));
        return text.ToString();

        // The files have it in Chinese, whatever the language.
        static string InEnglish(string kind) => kind switch { "经验" => "tip", "偏好" => "preference", "流程" => "workflow", "软件" => "app memory", _ => kind };
        static string Mark(Thing t) => !t.Changed ? "" : t.Was is null ? Language.Of("（新增，未保存）", " (added, not saved)")
            : t.Now is null ? Language.Of("（将删除，未保存）", " (to be deleted, not saved)") : Language.Of("（已改，未保存）", " (changed, not saved)");
        static string OneLine(string s) => s.ReplaceLineEndings(" ");
        static string Indent(string s) => "  " + s.ReplaceLineEndings("\n").Replace("\n", "\n  ");
    }

    /// <summary>The pages there are, for the model to choose from.</summary>
    internal string Pages() {
        var apps = Overview()["apps"]!.AsArray().Select(a => $"app:{a!["id"]}{Language.Of($"（{a["name"]}）", $" ({a["name"]})")}");
        return string.Join(Language.Of("、", ", "), apps.Prepend(Language.Of("flows（任务流程）", "flows (Workflows)")).Prepend(Language.Of("prefs（通用偏好）", "prefs (General preferences)")));
    }

    // ---------- the model's changes ----------

    /// <summary>What a name stands for. The model is told if it is no longer there.</summary>
    Thing Find(string name) {
        var t = things.FirstOrDefault(t => t.Ref == name.Trim('[', ']', ' ')) ?? throw new UserError(Language.Of($"没有编号 {name}，先用 read 看一遍", $"There is no ref {name}. Look with read first"));
        if (t.Key is null || t.Changed || Things(t.Page).Any(x => x.Kind == t.Kind && x.Key == t.Key && x.Text == t.Was)) return t;
        throw new UserError(Language.Of($"{name} 刚在别处被改过或删掉了，重新 read 再改", $"{name} was just changed or deleted elsewhere. Read again before you change it"));
    }

    /// <param name="Answer">For the model.</param>
    /// <param name="Step">For the user.</param>
    internal record Done(string Answer, string Step);

    internal Done AddEntry(string page, string? group, string text) {
        page = Usual(page);
        text = Clean(text);
        if (page == "prefs") {   // one document
            var doc = things.FirstOrDefault(t => t.Page == page && t.Kind == Thing.Entry && t.Key is null)
                ?? Things(page).Where(x => x.Kind == Thing.Entry).Select(Known).FirstOrDefault();
            if (doc is not null) {
                doc.Now = doc.Now is null ? text : doc.Now + "\n" + text;
                return Told(doc, Texts.StepExtended);
            }
        } else if (Place(page) is { App: not null } at) {
            files.Allowed(at.Folder + "/x");
        }
        var t = new Thing($"m{++lastRef}", Thing.Entry, page, group == "experience" && page != "flows" ? "experience" : "preference", null, null) { Now = text };
        things.Add(t);
        return Told(t, Texts.StepAdded);
    }

    static string NotWords => Language.Of("这是常用词，用 words 改", "This is vocabulary, change it with words");
    static string Dropped(string? name) => Language.Of($"{name} 已经标为删除，要改先 undo", $"{name} is marked as deleted. To change it, undo that first");

    internal Done EditEntry(string name, string old, string to) {
        var t = Find(name);
        if (t.Kind != Thing.Entry) throw new UserError(t.IsRule ? Language.Of("这是规则，用 rule 改", "This is a rule, change it with rule") : NotWords);
        if (t.Now is null) throw new UserError(Dropped(name));
        old = old.ReplaceLineEndings("\n");
        int at = old.Length == 0 ? -1 : t.Now.IndexOf(old, StringComparison.Ordinal);
        if (at < 0) throw new UserError(Language.Of("找不到这段原文，要和 read 看到的一字不差（不含每行开头的缩进）", "This passage was not found. It must be exactly what read showed (without the indent at the start of each line)"));
        if (t.Now.IndexOf(old, at + 1, StringComparison.Ordinal) >= 0) throw new UserError(Language.Of("这段原文不止一处，多带上几个字", "This passage occurs more than once. Include a few more words"));
        t.Now = Clean(t.Now[..at] + to.ReplaceLineEndings("\n") + t.Now[(at + old.Length)..]);
        return Told(t, Texts.StepChanged);
    }

    internal Done DeleteEntry(string name) {
        var t = Find(name);
        if (t.Kind != Thing.Entry) throw new UserError(t.IsRule ? Language.Of("这是规则，用 rule 的 drop 删", "This is a rule, delete it with drop of rule") : Language.Of("这是常用词，用 words 的 remove 删", "This is vocabulary, delete from it with remove of words"));
        return Delete(t);
    }

    static Done Delete(Thing t) {
        t.Now = null;
        return Told(t, Texts.StepDeleted);
    }

    /// <param name="form">The fields to set, spelled as in the file; those left out stay as they are. An app is meant by
    /// any of its names; an empty one stands for every app.</param>
    internal Done SetRule(string? name, JsonObject form, bool? on, bool drop) {
        var t = name is null ? null : Find(name);
        if (t is { IsRule: false }) throw new UserError(t.Kind == Thing.Entry ? Language.Of("这是记忆，用 edit 改", "This is a memory entry, change it with edit") : NotWords);
        if (t is not null && t.Now is null) throw new UserError(Dropped(name));
        if (t?.Kind == Thing.Default && (drop || form.Count > 0)) throw new UserError(Language.Of("内置规则不能修改或删除，只能用 on 开关", "Built-in rules cannot be changed or deleted, only turned on or off with on"));
        rules.Read();   // refused while the file is broken: it could not be saved
        if (drop) return Delete(t ?? throw new UserError(Language.Of("删除规则要写 id", "Deleting a rule needs its id")));
        var rule = Thing.Parse(t?.Now)?.AsObject() ?? [];
        if (t is null || form.Count > 0) {
            var all = new JsonObject { ["then"] = "block" };
            foreach (string key in (string[])["what", "names", "keys", "app", "then"])
                if ((form[key] ?? rule[key])?.DeepClone() is { } value) all[key] = value;
            if ((string?)all["app"] is { Length: > 0 } app) all["app"] = KnownApps.TitleOf(KnownApps.Meant(app));
            Rules.Fill(rule, all);
        }
        if (on == true) rule.Remove("off");
        if (on == false) rule["off"] = true;
        bool added = t is null;
        if (t is null) things.Add(t = new($"r{++lastRef}", Thing.Rule, RulePage((string?)rule["app"]), "", null, null));
        t.Now = rule.ToJsonString(Hub.Json);
        return Told(t, added ? Texts.StepAdded : form.Count > 0 ? Texts.StepChanged : on == true ? Texts.StepOn : Texts.StepOff);
    }

    internal Done SetWords(string page, List<string> add, List<string> remove) {
        page = Usual(page);
        if (WordsOf(page) is not Words.Common and var app) files.Allowed($"{MemoryFiles.Apps}/{app}/x");
        words.Read();   // refused while the file is broken
        if (add.Count + remove.Count == 0) throw new UserError(Language.Of("add 和 remove 至少写一个", "Give at least one of add and remove"));
        var t = Known(Things(page).First(x => x.Kind == Thing.Words));
        var list = t.Now!.Split('\n').ToList();
        foreach (string w in Words.Clean(remove))
            if (!list.Remove(w)) throw new UserError(Language.Of($"常用词里没有“{w}”", $"“{w}” is not in the vocabulary"));
        t.Now = string.Join('\n', Words.Clean(list.Concat(add)));
        return Told(t, Texts.StepChanged);
    }

    internal Done Undo(string name) {
        var t = things.FirstOrDefault(t => t.Ref == name.Trim('[', ']', ' ') && t.Changed) ?? throw new UserError(Language.Of($"{name} 没有未保存的改动", $"{name} has no unsaved change"));
        string title = TitleOf(t);
        t.Now = t.Was;
        return new(Language.Of("已撤回", "Undone"), string.Format(Texts.Step, Texts.StepUndone, title));
    }

    static Done Told(Thing t, string what) =>
        new(t.Changed ? Language.Of($"[{t.Ref}] 已改到草稿，等用户保存", $"[{t.Ref}] changed in the draft, waiting for the user to save") : Language.Of($"[{t.Ref}] 和原来一样，没有改动", $"[{t.Ref}] same as before, nothing changed"), string.Format(t.IsRule ? Texts.StepRule : Texts.Step, what, TitleOf(t)));

    static string Clean(string text) =>
        text.ReplaceLineEndings("\n").Trim() is { Length: > 0 } s ? s : throw new UserError(Language.Of("内容是空的。要删除整条用 delete", "The content is empty. To delete the whole entry, use delete"));

    // ---------- for the page ----------

    static string TitleOf(Thing t) =>
        t.Kind == Thing.Words ? Texts.TitleWords : t.Kind == Thing.Entry ? Entry.TitleOf(t.Now ?? t.Was ?? "") : (string?)Thing.Parse(t.Now ?? t.Was)?["what"] ?? "";

    /// <summary>DraftChange[] of data.ts.</summary>
    JsonObject DraftEvent() => new() {
        ["type"] = "memory.draft",
        ["changes"] = new JsonArray([.. Staged.Select(t => {
            var o = new JsonObject {
                ["ref"] = t.Ref, ["by"] = t.By, ["key"] = t.Key, ["kind"] = t.IsRule ? "rule" : t.Kind, ["page"] = t.Page, ["where"] = PageName(t.Page),
                ["group"] = t.Group, ["title"] = TitleOf(t), ["op"] = t.Was is null ? "add" : t.Now is null ? "delete" : "edit",
            };
            if (!t.IsRule) {
                o["lines"] = LineDiff.Between(t.Was, t.Now);
                return (JsonNode)o;
            }
            foreach (var (key, json) in ((string, string?)[])[("was", t.Was), ("now", t.Now)]) {
                if (Thing.Parse(json) is not JsonObject r) continue;
                r["on"] = IsOn(r);
                r.Remove("off");
                if ((string?)r["app"] is { Length: > 0 } app) r["appName"] = KnownApps.NameOf(KnownApps.IdOf(app));
                o[key] = r;
            }
            return o;
        })]),
    };

    /// <summary>After the language changed: the default rules are told in it, and so are the changes to them. What came with
    /// the app is put there in it.</summary>
    public void Reword() {
        for (int i = 0; i < things.Count; i++) {
            if (things[i] is not { Kind: Thing.Default } t) continue;
            string Told(string rule) => DefaultJson(Rules.Defaults.First(d => d.Id == t.Key), IsOn(JsonNode.Parse(rule)!));
            things[i] = t with { Was = Told(t.Was!), Now = Told(t.Now!) };
        }
        hub.Emit(DraftEvent());
        preinstalled.Install();
        Tell();
    }

    /// <summary>Drops the changes whose memory or rule is no longer what they were made from, and returns them.</summary>
    List<Thing> DropLost() {
        var lost = new List<Thing>();
        foreach (var page in Staged.Where(t => t.Key is not null).GroupBy(t => t.Page).ToList()) {
            var unread = new List<string>();
            var there = Things(page.Key, unread.Add);
            foreach (var t in page) {
                if (there.FirstOrDefault(x => x.Kind == t.Kind && x.Key == t.Key) is { } x) {
                    // The user switched a default rule by hand to what was asked for.
                    if (x.Text == t.Was) continue;
                    things.Remove(t);
                    if (t.Kind == Thing.Words) lost.Add(t);
                } else if (!unread.Any(p => t.Kind == Thing.Entry ? t.Key!.StartsWith(p + "#") : p == (t.IsRule ? MemoryFiles.Rules : MemoryFiles.Words))) {
                    things.Remove(t);
                    lost.Add(t);
                }
            }
        }
        return lost;
    }

    /// <summary>Writes every change, or none.</summary>
    void SaveDraft() {
        var todo = Staged.ToList();
        var changes = new List<Change>();
        var after = new List<Action>();
        foreach (var file in todo.Where(t => t.Kind == Thing.Entry && t.Key is not null).GroupBy(t => t.Key![..t.Key!.LastIndexOf('#')])) {
            var source = files.Read(files.Allowed(file.Key));
            var entries = preinstalled.Of(source);
            var edits = file.Select(t => (Entry: entries.FirstOrDefault(e => e.Id == t.Key) ?? throw new ChangedError(), Text: t.Now)).ToList();
            changes.Add(new(source.Path, source.Mark, EntryText.With(source, edits)));
            foreach (var (e, text) in edits.Where(x => x.Text is not null)) {
                if (e.From == Entry.Shipped) after.Add(() => preinstalled.Edited(source.Path, text!));
                // It was shown before it was saved.
                if (e.From == Entry.Self) after.Add(() => See(preinstalled.Of(files.Read(source.Path)).Where(n => n.Text == text)));
            }
        }
        foreach (var t in todo.Where(t => t.Kind == Thing.Entry && t.Key is null)) {
            var (folder, app) = Place(t.Page);
            if (t.Page == "prefs") {
                var file = files.Read(folder);
                changes.Add(new(folder, file.Mark, EntryText.Plus(file, t.Now!)));
                continue;
            }
            string prefix = app is not null && t.Group == "experience" ? "经验-" : "";
            changes.Add(new(files.NewName(folder, Entry.TitleOf(t.Now!), prefix, changes.Select(c => c.Path)), "", t.Now + "\n"));
        }
        if (todo.Any(t => t.Kind == Thing.Rule))
            changes.Add(rules.Changed(all => {
                var keys = RuleKeys(all);
                var at = todo.Where(t => t.Kind == Thing.Rule && t.Key is not null).Select(t => (Index: keys.IndexOf(t.Key!), t.Now)).ToList();
                if (at.Any(x => x.Index < 0)) throw new ChangedError();
                foreach (var (index, now) in at.OrderByDescending(x => x.Index)) {
                    if (now is null) all.RemoveAt(index);
                    else all[index] = Thing.Parse(now);
                }
                foreach (var t in todo.Where(t => t.Kind == Thing.Rule && t.Key is null)) all.Add(Thing.Parse(t.Now));
            }));
        if (todo.Any(t => t.Kind == Thing.Default))
            changes.Add(rules.Switched(todo.Where(t => t.Kind == Thing.Default).Select(t => (t.Key!, IsOn(Thing.Parse(t.Now)!)))));
        if (todo.Any(t => t.Kind == Thing.Words))
            changes.Add(words.Changed(todo.Where(t => t.Kind == Thing.Words).Select(t => (WordsOf(t.Page), (IEnumerable<string>)t.Now!.Split('\n')))));
        files.Commit(changes);
        foreach (var t in todo) things.Remove(t);
        foreach (var act in after) act();
    }
}
