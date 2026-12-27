using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>The memory folder: what is told of it, and what is written to it after a task.</summary>
public partial class DeskEx {
    const int IndexMax = 50;
    const int NotesMax = 30;             // of one file, the latest
    const string Prefs = "偏好.md";      // global preferences under the memory folder, told in full
    const int PrefsChars = 1500;
    const string Proposals = "提案";     // under the memory folder: proposals wait here for the user; the client files them
    const string Own = "-自记";          // what the model learns about a memory that came with the app goes to a file beside it, named so
    /// <summary>As the model may write them, and as they stand in the files.</summary>
    static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase) {
        ["经验"] = "经验", ["偏好"] = "偏好", ["流程"] = "流程", ["软件"] = "软件", ["tip"] = "经验", ["preference"] = "偏好", ["workflow"] = "流程", ["app"] = "软件",
    };
    /// <summary>Ends each note of the model's own, in either language, as in the front-end's Entries.cs.</summary>
    static readonly Regex Signed = PyRegex.Make(@"\s*(?:（模型自记[^）]*）|\(noted by the model[^)]*\))[ \t]*(?:\r?\n|$)");

    // ---------- paths as pathlib has them ----------

    static string Under(string home, string sub) => PyPath.NormPath(PyPath.Join(home, sub));

    static string[] Parts(string path) {
        var (drive, root, tail) = PyPath.SplitRoot(path.Replace('/', '\\'));
        string[] names = [.. tail.Split('\\').Where(x => x is not ("" or "."))];
        return drive + root == "" ? names : [drive + root, .. names];
    }

    /// <summary>path.relative_to(home).parts; null if it is not under it. Upper and lower case do not count.</summary>
    static string[]? PartsUnder(string home, string path) {
        string[] top = Parts(home), all = Parts(path);
        return all.Length >= top.Length && top.Zip(all).All(p => PyText.Lower(p.First) == PyText.Lower(p.Second)) ? all[top.Length..] : null;
    }

    static (string Stem, string Suffix) StemOf(string path) {
        string name = PyPath.BaseName(path);
        int dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 ? (name[..dot], name[dot..]) : (name, "");
    }

    static string WithName(string path, string name) => PyPath.Join(PyPath.DirName(path), name);

    /// <summary>path.read_text("utf-8-sig"), with \n line ends.</summary>
    /// <param name="strict">DecoderFallbackException for what is no UTF-8, instead of a sign in its place.</param>
    static string ReadText(string path, bool strict = false) {
        string text = new UTF8Encoding(false, strict).GetString(FileText.Bytes(path));
        return (text.StartsWith('\ufeff') ? text[1..] : text).Replace("\r\n", "\n").Replace('\r', '\n');
    }

    static void WriteText(string path, string text) => File.WriteAllBytes(path, new UTF8Encoding(false, true).GetBytes(text));

    // ---------- what is told of it ----------

    internal static string FirstLine(string path) => PyText.Lines(ReadText(path)).Select(PyText.Strip).FirstOrDefault(x => x != "") ?? "";

    /// <summary>The first line of each note in a file, as the front-end shows them; one for a file without the model's notes.</summary>
    internal static List<string> NotesIn(string path) {
        string[] parts = [.. Signed.Split(ReadText(path)).Select(PyText.Strip)];
        if (parts.Length < 2) return [FirstLine(path)];
        List<string> notes = [.. parts.Where(x => x != "").Select(x => PyText.Lines(x)[0].TrimStart('#', '-', '*', ' '))];
        return notes.Count > 0 ? notes : [""];
    }

    /// <summary>The memories that came with the app, as lower-case paths under home; empty where no front-end keeps count.</summary>
    internal static HashSet<string> Shipped(string home) {
        try {
            var state = PyJson.Parse(ReadText(Under(home, StatePath), true)) as JsonObject;
            return state?["installed"] is JsonObject there ? [.. there.Select(p => PyText.Lower(p.Key))] : [];
        } catch (Exception e) when (FileErrors.Any(e) || e is JsonException or DecoderFallbackException) {
            return [];
        }
    }

    /// <summary>The file that path, named with Own, adds to; else path itself.</summary>
    internal static string NotedOn(string path) {
        var (stem, suffix) = StemOf(path);
        return stem.EndsWith(Own, StringComparison.Ordinal) && stem.Length > Own.Length ? WithName(path, stem[..^Own.Length] + suffix) : path;
    }

    static IEnumerable<string> FilesIn(string folder) {
        List<string> inside;
        try {
            inside = [.. Directory.EnumerateFileSystemEntries(folder)];
        } catch (UnauthorizedAccessException) {
            yield break;
        }
        foreach (string path in inside) {
            if (PyPath.IsFile(path)) yield return path;
            else if (Directory.Exists(path) && !PyPath.IsSymlink(path))
                foreach (string file in FilesIn(path)) yield return file;
        }
    }

    /// <summary>Files under home\sub, one line each with the first line (and one per further note), grouped under their folder
    /// written once as M\...: a shared prefix is not repeated on every line. Rules and app folders are left out of the top-level
    /// listing.</summary>
    public static string Listing(string home, string sub = "") {
        string root = Under(home, sub);
        // The model's notes right after the file they add to.
        var files = (PyPath.IsDir(root) ? FilesIn(root) : []).Where(p => StemOf(p).Suffix != ".tmp")
            .Select(p => (Path: p, Order: Parts(PyText.Lower(NotedOn(p))), Added: PyText.Lower(p) != PyText.Lower(NotedOn(p))))
            .OrderBy(f => f.Order, Comparer<string[]>.Create(ComparePaths)).ThenBy(f => f.Added).Select(f => f.Path).ToList();
        if (sub == "") files = [.. files.Where(p => PartsUnder(root, p)![0] is not ("rules" or "apps" or Proposals or Prefs))];
        var rows = new List<string>();
        string? folder = null, last = null;
        string colon = Lang.Of("：", ":"), space = Lang.Of("", " ");
        foreach (string p in files.Take(IndexMax)) {
            if (folder is null || PyText.Lower(PyPath.DirName(p)) != PyText.Lower(folder)) {
                folder = PyPath.DirName(p);
                rows.Add("M\\" + string.Concat(PartsUnder(Under(home, ""), folder)!.Select(x => x + "\\")) + colon);
            }
            var notes = NotesIn(p);
            bool adds = last is not null && PyText.Lower(last) == PyText.Lower(NotedOn(p));
            rows.Add($"- {PyPath.BaseName(p)}{(adds ? Lang.Of("（补充上一个文件）", " (adds to the file before)") : "")}{colon}{space}{PyText.Slice(notes[0], 0, 60)}");
            rows.AddRange(notes.Skip(1).TakeLast(NotesMax).Select(x => $"  - {PyText.Slice(x, 0, 60)}"));
            last = p;
        }
        if (files.Count > IndexMax) rows.Add(Lang.Of($"…（共 {files.Count} 个，其余用 list 查看）", $"... ({files.Count} in all; use list to see the rest)"));
        return string.Join('\n', rows);
    }

    static int ComparePaths(string[] a, string[] b) {
        for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            if (PyText.Compare(a[i], b[i]) is var c and not 0) return c;
        return a.Length - b.Length;
    }

    /// <summary>The global preferences, "" for none.</summary>
    /// <param name="more">Ends them where they are too long.</param>
    internal static string Preferences(string home, string more) {
        string prefs = Under(home, Prefs), text = PyPath.IsFile(prefs) ? PyText.Strip(ReadText(prefs)) : "";
        return PyText.Len(text) > PrefsChars ? PyText.Slice(text, 0, PrefsChars) + more : text;
    }

    /// <summary>Preferences in full, then every other memory file but the apps' (see AppMemory). Fixed for the whole task, so it
    /// sits in the system message, after what is the same in every task.</summary>
    public static string MemoryIndex(string? home) {
        string none = Lang.Of("（暂无）", "(none yet)");
        if (string.IsNullOrEmpty(home)) return none;
        string text = Preferences(home, Lang.Of("\n…（以下省略，需要时 read）", "\n... (the rest is left out; read it when you need it)"));
        string told = string.Join('\n', new[] { text != "" ? $"M\\{Prefs}{Lang.Of("：", ":")}\n{text}" : "", Listing(home) }.Where(x => x != ""));
        return told != "" ? told : none;
    }

    static string ReadFirst => Lang.Of("，首行和这次要做的事对得上的，动手前先 read", ". Those whose first line fits what is to be done now: read them before you act");

    /// <summary>What is kept for one app.</summary>
    /// <param name="hint">What to do with it, told with the index.</param>
    public static string AppMemory(string? home, string app, string hint = "") {
        string rows = !string.IsNullOrEmpty(home) && app != "" ? Listing(home, $"apps/{app}") : "";
        return Lang.Of($"软件：{app}。它的记忆" + (rows != "" ? $"{hint}：\n{rows}" : $"：暂无，要记时写在 M\\apps\\{app}\\ 下"),
            $"App: {app}. Its memory" + (rows != "" ? $"{hint}:\n{rows}" : $": none yet; anything to note goes under M\\apps\\{app}\\"));
    }

    /// <summary>As Recall() tells it.</summary>
    internal static string MemoryNow(string? home, string app) => AppMemory(home, app, ReadFirst);

    static string InRecord(string app) => Lang.Of($"软件：{app}。它的记忆和操作引导在前面的记录里，现在仍然有效{ReadFirst}",
        $"App: {app}. Its memory and guides are in the record above and still hold{ReadFirst}");

    /// <summary>The memory of d's app the first time it comes up in this task, and the guides to such a window not told yet; else
    /// "". Appended where it comes up, so the prefix stays cached. What the record of the conversation has already is only pointed to.</summary>
    protected internal string Recall(Desktop.Desk d) {
        string app = Windows.ExeOf(d.Hwnd);
        if (Home is null || app == "") return "";
        var told = new List<string>();
        bool known = false;
        void Tell(string key, string text, bool lines) {
            string said = notes?.Tell(key, text, lines) ?? text;
            if (!said.EndsWith(text, StringComparison.Ordinal)) known = true;   // at least some of it is only there
            if (said != "") told.Add(said);
        }
        if (!Recalled.ContainsKey(app)) Tell("app:" + app, Recalled[app] = MemoryNow(Home, app), true);
        foreach (var (what, text) in Guides?.Invoke(app, TitleOf(d.Hwnd)) ?? [])
            if (Guided.TryAdd(what, text)) Tell("guide:" + what, text, false);
        if (known) told.Insert(0, InRecord(app));
        if (notes is not null) told.AddRange(notes.Dropped());
        return string.Join("\n\n", told);
    }

    // ---------- when the context is summed up ----------

    /// <summary>Memories and files of skills the model read in this task.</summary>
    List<string> Instructions { get; } = [];

    /// <summary>The path itself if it is one that tells how to do things, else null.</summary>
    string? Instructs(string path) =>
        Home is not null && PartsUnder(PyPath.RealPath(Home), path) is not null || PyPath.IsFile(WithName(path, "SKILL.md")) ? path : null;

    public override string Lost() {
        var parts = new List<string>();
        if (Instructions.Count > 0) parts.Add(Lang.Of("读过的流程、记忆和 skill，正文已随总结去掉。没做完、还要照着做的，下一步先重新 read，再接着做，不要凭总结或印象做：\n",
            "Workflows, memories and skills you have read; their text went when the summary took its place. For those not finished that you still have to follow, read them again as the next step and only then go on; do not work from the summary or from what you remember:\n") + string.Join('\n', Instructions.Select(p => "- " + p)));
        if (RuleRows() is var rules && rules != firstRules) parts.Add(Lang.Of("用户定的规则在任务中改过，以这份为准：\n", "The rules the user set were changed during the task; go by this list:\n") + RuleList());
        return string.Join("\n\n", parts);
    }

    public override void Compacted() => Tools?.Seen.Clear();

    /// <summary>What apps opened from the start menu are called there, in lower case, and their process names.</summary>
    protected readonly Dictionary<string, string> Called = [];

    /// <summary>The process name of an app, whatever the model calls it: its memory is kept under that.</summary>
    string ProcessOf(string app) {
        app = PyText.Lower(app);
        return AppExe.GetValueOrDefault(app) ?? (!Recalled.ContainsKey(app) && Called.GetValueOrDefault(app) is { Length: > 0 } exe ? exe : app);
    }

    /// <summary>A path among the memories of an app, with the folder the app's are in; any other as it is.</summary>
    protected string Filed(string path) {
        if (Home is null || path.Contains('\0') || PyPath.Exists(path)) return path;
        string home = PyPath.RealPath(Home);
        if (PartsUnder(home, PyPath.RealPath(path)) is not { Length: > 1 } parts || PyText.Lower(parts[0]) != "apps") return path;
        string app = ProcessOf(parts[1]);
        if (app == PyText.Lower(parts[1])) return path;
        parts[1] = app;
        return PyPath.Join(home, parts);
    }

    // ---------- after the task ----------

    /// <summary>What the review is asked, with the memory of the apps used as it is now; null without a memory folder.</summary>
    public override string? ReviewDoc => Home is null ? null
        : OfficeText.ReviewDoc + (Recalled.Count > 0 ? string.Join('\n', Recalled.Keys.Select(app => AppMemory(Home, app))) : Lang.Of("（没有）", "(none)"));

    /// <summary>The review's answer: experience is appended where the model said, marked as its own; anything else goes to the
    /// proposals folder for the user to confirm. A note per item.</summary>
    public override IReadOnlyList<string> Remember(JsonObject answer) {
        if (answer["items"] is not JsonArray items) return [Lang.Of("复盘输出格式不对", "The output of the review is not in the right format")];
        var notes = new List<string>();
        string home = PyPath.RealPath(Home!);
        var stamp = DateTime.Now;
        string Stamp(string format) => stamp.ToString(format, CultureInfo.InvariantCulture);
        for (int i = 1; i <= items.Count; i++) {
            var it = items[i - 1] as JsonObject;
            string? kind = Str(it?["kind"]) is { } word ? Kinds.GetValueOrDefault(word) : null, path = Str(it?["path"]), text = Str(it?["text"]);
            string[] parts = [];
            string target = "";
            if (kind is not null && path is not null && PyText.Strip(path) != "" && text is not null && PyText.Strip(text) != "") {
                path = PyText.Strip(path);
                if (path.StartsWith("M\\", StringComparison.Ordinal) || path.StartsWith("M/", StringComparison.Ordinal)) path = path[2..];   // also as M\apps\...
                target = PyPath.RealPath(PyPath.Join(home, path));
                parts = PartsUnder(home, target) ?? [];
            }
            if (parts.Length > 2 && parts[0] == "apps") {   // filed by process name, whatever the model calls the app
                parts[1] = ProcessOf(parts[1]);
                target = PyPath.Join(home, parts);
            }
            if (parts.Length == 0 || parts[0] is "rules" or Proposals || kind == "经验" && parts[0] != "apps") {
                notes.Add(Lang.Of($"第 {i} 条不合要求，未写入", $"Item {i} is not as required, not written"));
                continue;
            }
            if (kind == "经验") {
                if (Shipped(home).Contains(PyText.Lower(string.Join('/', parts)))) {   // updates replace these, so nothing is added to them
                    var (stem, suffix) = StemOf(target);
                    target = WithName(target, parts[^1] = stem + Own + suffix);
                }
                Directory.CreateDirectory(PyPath.DirName(target));
                string old = PyPath.Exists(target) ? ReadText(target, true) : "";
                string note = PyText.Strip(Signed.Replace(text!, "\n")) + Lang.Of($"\n（模型自记，{Stamp("yyyy-MM-dd")}）\n", $"\n(noted by the model, {Stamp("yyyy-MM-dd")})\n");
                WriteText(target, old + (old != "" && !old.EndsWith('\n') ? "\n" : "") + note);
                notes.Add(Lang.Of("经验写入 ", "Tip written to ") + string.Join('/', parts));
            } else {
                string name = $"{Stamp("yyyyMMdd-HHmmss")}-{i}.md";
                Directory.CreateDirectory(PyPath.Join(home, Proposals));
                string why = PyText.Strip(Text(it!["why"]));
                // The front-end finds the parts by these words, whatever the language.
                WriteText(PyPath.Join(home, Proposals, name), $"类别：{kind}\n位置：{string.Join('/', parts)}\n来源：{why}\n内容：\n{PyText.Strip(text!)}\n");
                notes.Add(Lang.Of($"提案 {name}（{kind} → {string.Join('/', parts)}）", $"Proposal {name} ({Str(it["kind"])} -> {string.Join('/', parts)})"));
            }
            var kept = (JsonObject)it!.DeepClone();
            kept["note"] = notes[^1];
            Remembered.Add(kept);
        }
        return notes;
    }

    /// <summary>What the popup says when a write or edit lands in the memory folder during the task, else null. The review after
    /// the task writes through Remember(), not here.</summary>
    public string? MemoryWrite(JsonObject a) {
        string? verb = Str(a["do"]);
        if (Home is null || verb is not ("write" or "edit")) return null;
        if (Str(a["path"])!.Contains('\0')) throw new ToolError("stat: embedded null character in path");   // before the user is asked about it
        if (PartsUnder(PyPath.RealPath(Home), PyPath.RealPath(Str(a["path"])!)) is not { } parts) return null;
        string text = Str(a[verb == "write" ? "content" : "new"])!;
        if (PyText.Len(text) > 200) text = PyText.Slice(text, 0, 200) + Lang.Of("…", "...");
        string to = "M\\" + (parts.Length > 0 ? string.Join('\\', parts) : ".");
        return Lang.Of($"记住（写入 {to}）：{text}", $"Remember ({to}): {text}");
    }
}
