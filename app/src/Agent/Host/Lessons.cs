using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What there is to learn from the tasks of a conversation since the last time. All of it is read from the trace, so nothing is
/// lost when the app is closed. Most tasks have nothing: the model is only asked after a note of its own or enough trouble.</summary>
public sealed class Lessons {
    /// <summary>Characters of one line, and of all of them, the latest.</summary>
    const int LineChars = 400, MostChars = 30000;
    /// <summary>Notes of its own the model may replace at a time, and characters of them it is shown whole.</summary>
    const int MostReplaced = 2, OwnChars = 12000;
    /// <summary>With this many titles for an app some are put away, and how many at a time. The memory page asks the user to look through
    /// them from 100 on, so this is for those who did not.</summary>
    internal const int Many = 120, Away = 20;

    readonly List<string> rows = [];
    int helped, missed;

    /// <summary>What the slow layer noted.</summary>
    public List<string> Notes { get; } = [];
    /// <summary>Process names of the apps used.</summary>
    public List<string> Apps { get; } = [];
    /// <summary>The latest task, and when the last thing read was written.</summary>
    public string Task { get; private set; } = "";
    public double UpTo { get; private set; }
    public IReadOnlyList<string> Rows => rows;

    /// <summary>Where the fast layer called for help the app was hard to find one's way in, so less is enough then.</summary>
    public bool Enough => Notes.Count > 0 || (helped > 0 ? helped + missed >= 2 : missed >= 3);

    /// <summary>null if it cannot be read.</summary>
    public static Lessons? Read(string file) {
        string text;
        try {
            text = System.Text.Encoding.UTF8.GetString(FileText.Bytes(file));
        } catch (Exception e) when (FileErrors.Any(e)) {
            return null;
        }
        var all = new List<JsonObject>();
        double done = double.MinValue;
        foreach (string line in text.Split('\n')) {
            try {
                if (line.Trim() == "" || PyJson.Parse(line) is not JsonObject e) continue;
                if (Kind(e) is "learned") done = Math.Max(done, HostText.Number(e["upTo"]) ?? 0);
                else all.Add(e);
            } catch (Exception e) when (e is JsonException or FormatException) { }   // cut in the middle
        }
        var lessons = new Lessons();
        // The first steps are led by the app itself: nothing of them is worth keeping.
        var tours = all.Where(e => Kind(e) == "start" && Replies.Truthy(e["tour"])).Select(e => HostText.String(e["task"])).ToHashSet();
        foreach (var e in all.Where(e => HostText.Number(e["time"]) > done && !tours.Contains(HostText.String(e["task"])))) lessons.Add(e);
        return lessons;
    }

    static string? Kind(JsonObject e) => HostText.String(e["kind"]);

    JsonNode? act;
    string window = "";
    readonly List<int> fresh = [];   // rows of what the user said since the model last understood them

    void Add(JsonObject e) {
        (Task, UpTo) = (HostText.String(e["task"]) ?? Task, HostText.Number(e["time"]) ?? UpTo);
        string Of(string key) => HostText.String(e[key]) ?? "";
        switch (Kind(e)) {
            case "start":
                act = null;
                fresh.Clear();
                fresh.AddRange([rows.Count, rows.Count + 1]);
                Row(Lang.Of("—— 新的任务 ——", "-- a new task --"));
                Row(Of("opening") is { Length: > 0 } opening ? opening : Lang.Of("用户：", "The user: ") + Of("text"));
                break;
            case "user":
                fresh.Add(rows.Count);
                Row(Lang.Of("用户：", "The user: ") + Of("text"));
                break;
            case "ignored":   // not meant for the assistant
                foreach (int i in fresh.Order().Reverse()) rows.RemoveAt(i);
                fresh.Clear();
                break;
            case "understood":
                fresh.Clear();
                break;
            case "act" or "watching" or "written":
                act = e["act"]?.DeepClone();
                if (Of("window") is { Length: > 0 } now && now != window) Row(Lang.Of("窗口：", "Window: ") + (window = now));
                break;
            case "acted" or "watched" when act is not null:
                Row((!e.ContainsKey("ok") || Replies.Truthy(e["ok"]) ? Lang.Of("做了 ", "Done ") : Lang.Of("没做成 ", "Not done "))
                    + PyText.Slice(PyJson.Write(act), 0, LineChars / 2) + Lang.Of("：", ": ") + Of("note"));
                act = null;
                break;
            case "report":
                Row(Lang.Of("卡住了：", "Stuck: ") + Of("why"));
                break;
            case "mark":
                Row(Lang.Of("告诉用户：", "Told the user: ") + Of("text"));
                break;
            case "resume" when Replies.Truthy(e["changed"]):
                Row(Lang.Of("用户自己操作了一段", "The user did some things themselves"));
                break;
            case "stop" when !Replies.Truthy(e["closing"]):
                Row(Lang.Of("用户停止了任务", "The user stopped the task"));
                break;
            case "note":
                Notes.Add(Of("text"));
                break;
            case "trouble" when Of("of") == "report":
                helped++;
                break;
            case "trouble":
                missed++;
                break;
            case "used":
                foreach (string app in (e["apps"] as JsonArray ?? []).Select(HostText.String).OfType<string>())
                    if (!Apps.Contains(app)) Apps.Add(app);
                break;
        }
    }

    void Row(string text) => rows.Add(PyText.Len(text) <= LineChars ? text : PyText.Slice(text, 0, LineChars) + "…");

    // ---------- what the model is asked ----------

    /// <param name="home">The memory folder.</param>
    public List<JsonObject> Ask(string home) {
        int from = rows.Count, size = 0;
        while (from > 0 && (size += PyText.Len(rows[from - 1]) + 1) <= MostChars) from--;
        string record = Lang.Of("下面是你在用户电脑上做事的记录，按先后。\n", "This is the record of what you did on the user's computer, in order.\n")
            + (from > 0 ? Lang.Of("（更早的省略）\n", "(earlier ones left out)\n") : "") + string.Join('\n', rows.Skip(from));
        var own = new List<string>();
        size = 0;
        foreach (var x in Apps.SelectMany(app => Owned(home, app).Select(x => (App: app, x.Text))).Reverse())
            if ((size += PyText.Len(x.Text)) <= OwnChars) own.Insert(0, $"[{x.App}] {x.Text}");
        string none = Lang.Of("（没有）", "(none)");
        string ask = OfficeText.LearnDoc
            + (Notes.Count > 0 ? Lang.Of("- 你当时留的线索，只是提醒：不合要求的不记，没列的也可以记：\n", "- The clues you left at the time are only reminders: do not note what is not as required; what is not listed may be noted too:\n") + string.Concat(Notes.Select(n => $"  - {n}\n")) : "")
            + Lang.Of("\n用到的软件（每条经验的 app 从这里选）：", "\nApps used (the app of each tip is one of these): ") + (Apps.Count > 0 ? string.Join(Lang.Of("、", ", "), Apps) : none)
            + Lang.Of("\n\n你以前自己记的经验，可以换掉：\n", "\n\nTips you noted yourself before, which may be replaced:\n") + (own.Count > 0 ? string.Join("\n\n", own) : none)
            + Lang.Of("\n\n现有的全部记忆，偏好以外只列标题，不要重复：\n", "\n\nAll memories there are now, only the titles but for preferences; do not repeat them:\n") + DeskEx.MemoryIndex(home)
            + string.Concat(Apps.Select(app => DeskEx.Listing(home, $"apps/{app}")).Where(x => x != "").Select(x => "\n" + x));
        return [Session.Message("user", record), Session.Message("user", ask)];
    }

    // ---------- what becomes of the answer ----------

    /// <summary>One thing the model noted by itself, without the signature. It is all there is in its file.</summary>
    internal sealed record Own(string Path, string Text) {
        public string Title => TitleOf(Text);
    }

    static string TitleOf(string text) => PyText.Strip(PyText.Lines(PyText.Strip(text)).FirstOrDefault() ?? "").TrimStart('#', '-', '*', ' ');

    static readonly Regex Dated = new(@"（模型自记，\d{4}-\d\d-\d\d）|\(noted by the model, \d{4}-\d\d-\d\d\)");

    /// <summary>Those of one app. Only files with one note and nothing else: what stands beside a note in any other may be the user's.</summary>
    internal static List<Own> Owned(string home, string app) {
        string folder = PyPath.Join(home, "apps", app);
        return !PyPath.IsDir(folder) ? [] : [.. Directory.GetFiles(folder, "*.md").Order(StringComparer.OrdinalIgnoreCase).Select(OwnIn).OfType<Own>()];
    }

    static Own? OwnIn(string path) {
        if (DeskEx.NotedOn(path) == path) return null;
        try {
            string text = DeskEx.ReadText(path, true);
            return DeskEx.Signed.Matches(text) is [var m] && Dated.IsMatch(m.Value) && PyText.Strip(text[(m.Index + m.Length)..]) == ""
                && PyText.Strip(text[..m.Index]) is { Length: > 0 } own ? new(path, own) : null;
        } catch (Exception e) when (FileErrors.Any(e) || e is System.Text.DecoderFallbackException) {
            return null;
        }
    }

    /// <summary>Writes down what the model answered: tips at once, each in a file of its own; all else is proposed to the user. A line on
    /// each item.</summary>
    public List<string> Keep(string home, JsonObject answer) {
        if (answer["items"] is not JsonArray items) return [Lang.Of("整理的输出格式不对", "The answer was not in the right format")];
        var told = new List<string>();
        int replaced = 0;
        var stamp = DateTime.Now;
        string Stamp(string format) => stamp.ToString(format, CultureInfo.InvariantCulture);
        foreach (var (i, item) in items.Index()) {
            var it = item as JsonObject;
            string Of(string key) => PyText.Strip(HostText.String(it?[key]) ?? "");
            string? kind = DeskEx.Kinds.GetValueOrDefault(Of("kind")), app = AppOf(home, Of("app"));
            string title = TitleOf(DeskEx.Signed.Replace(Of("title"), "\n")), text = PyText.Strip(DeskEx.Signed.Replace(Of("text"), "\n"));
            if (kind is null || title == "" || text == "" || kind is "经验" or "软件" && app is null) {
                told.Add(Lang.Of($"第 {i + 1} 条不合要求，未写入", $"Item {i + 1} is not as required, not written"));
                continue;
            }
            string name = NameOf(title), whole = title + "\n" + text;
            try {
                if (kind == "经验") {
                    string folder = PyPath.Join(home, "apps", app!), path = Free(folder, name);
                    Directory.CreateDirectory(folder);
                    DeskEx.WriteText(path, whole + Lang.Of($"\n（模型自记，{Stamp("yyyy-MM-dd")}）\n", $"\n(noted by the model, {Stamp("yyyy-MM-dd")})\n"));
                    told.Add(Lang.Of("经验写入 ", "Tip written to ") + $"apps/{app}/{PyPath.BaseName(path)}");
                    if (Of("replace") is { Length: > 0 } old && replaced < MostReplaced && Owned(home, app!).Find(x => x.Path != path && Same(x.Title, old)) is { } gone) {
                        PutAway(home, gone, $"{Stamp("yyyyMMdd-HHmmss")}-{i + 1} {NameOf(gone.Title)}.md");
                        replaced++;
                        told.Add(Lang.Of("换掉了 ", "Replaced ") + gone.Title);
                    }
                } else {
                    string to = kind switch { "偏好" => "偏好.md", "流程" => $"flows/{name}.md", _ => $"apps/{app}/{name}.md" }, file = $"{Stamp("yyyyMMdd-HHmmss")}-{i + 1}.md";
                    Directory.CreateDirectory(PyPath.Join(home, "提案"));
                    // The front-end finds the parts by these words, whatever the language.
                    DeskEx.WriteText(PyPath.Join(home, "提案", file), $"类别：{kind}\n位置：{to}\n来源：{Of("why").Replace('\n', ' ')}\n内容：\n{whole}\n");
                    told.Add(Lang.Of($"提案 {file}（{kind} → {to}）", $"Proposal {file} ({Of("kind")} -> {to})"));
                }
            } catch (Exception e) when (FileErrors.Any(e)) {   // the others are written all the same
                told.Add(Lang.Of($"第 {i + 1} 条没写成：{FileErrors.Why(e)}", $"Item {i + 1} could not be written: {FileErrors.Why(e)}"));
            }
        }
        return told;
    }

    // ---------- too many ----------

    static int Titles(string home, string app) => PyPath.IsDir(PyPath.Join(home, "apps", app))
        ? Directory.GetFiles(PyPath.Join(home, "apps", app), "*.md", SearchOption.AllDirectories).Where(p => !p.Contains($@"\{DeskEx.Shelf}\", StringComparison.Ordinal)).Sum(p => DeskEx.NotesIn(p).Count) : 0;

    /// <summary>The model's own notes on an app, if there are too many of all; else null.</summary>
    internal static List<Own>? TooMany(string home, string app) => Titles(home, app) >= Many && Owned(home, app) is { Count: > Away } own ? own : null;

    internal static List<JsonObject> AskAway(string app, List<Own> own) => [Session.Message("user", Lang.Of(
        $"下面是你以前自己记的 {app} 的操作经验，太多了。挑出最用不上的 {Away} 条收起来：过时的、只对一次有用的、和别的重复的、很少会遇到的。收起来不是删除，以后还能翻到。只输出一个 JSON 对象：{{\"away\":[编号, ...]}}\n",
        $"Below are the tips on operating {app} that you noted yourself. There are too many. Pick the {Away} of least use to be put away: out of date, useful only once, the same as another one, or rarely needed. They are not deleted and can still be looked up. Output only one JSON object: {{\"away\":[number, ...]}}\n")
        + string.Join('\n', own.Index().Select(x => $"{x.Index + 1}. {PyText.Slice(x.Item.Text.Replace('\n', ' '), 0, 200)}")))];

    /// <summary>Moves what the model picked, unless it was changed since it was asked. A line on it.</summary>
    internal static string PutOnShelf(List<Own> own, JsonObject answer) {
        int moved = 0;
        foreach (int n in (answer["away"] as JsonArray ?? []).Select(HostText.Number).Where(n => n >= 1 && n <= own.Count && n % 1 == 0).Select(n => (int)n!).Distinct().Take(Away)) {
            string path = own[n - 1].Path, shelf = PyPath.Join(PyPath.DirName(path), DeskEx.Shelf), name = PyPath.BaseName(path);
            if (OwnIn(path) != own[n - 1]) continue;
            try {
                Directory.CreateDirectory(shelf);
                File.Move(path, PyPath.Exists(PyPath.Join(shelf, name)) ? Free(shelf, name[..^(DeskEx.Own.Length + 3)]) : PyPath.Join(shelf, name));
                moved++;
            } catch (Exception e) when (FileErrors.Any(e)) { }   // open somewhere: another time
        }
        return Lang.Of($"收起了 {moved} 条", $"Put away {moved}");
    }

    /// <summary>The process name, however the model writes it; the only app there was if it says none. null for one nobody used.</summary>
    string? AppOf(string home, string app) {
        if (app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) app = app[..^4];
        if (app == "") return Apps.Count == 1 ? Apps[0] : null;
        return Apps.Find(a => a.Equals(app, StringComparison.OrdinalIgnoreCase))
            ?? (NameOf(app) == app && PyPath.IsDir(PyPath.Join(home, "apps", app)) ? PyText.Lower(app) : null);
    }

    static bool Same(string title, string said) =>
        TitleOf(said) is { Length: > 0 } x && (title.Equals(x, StringComparison.OrdinalIgnoreCase) || PyText.Len(x) >= 8 && title.StartsWith(x, StringComparison.OrdinalIgnoreCase));

    static string NameOf(string title) {
        string name = PyText.Slice(string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c)), 0, 40).Trim(' ', '.');
        return name == "" ? Lang.Of("经验", "tip") : name;
    }

    /// <summary>A file name nobody has yet. It ends as those that are the model's alone.</summary>
    static string Free(string folder, string name) {
        for (int n = 1; ; n++)
            if (PyPath.Join(folder, name + (n > 1 ? $" {n}" : "") + DeskEx.Own + ".md") is var path && !PyPath.Exists(path)) return path;
    }

    /// <summary>Takes away a note of the model's. It is kept beside the memory folder, where nobody reads it by themselves.</summary>
    static void PutAway(string home, Own gone, string name) {
        string aside = PyPath.Join(PyPath.DirName(home), "memory-replaced");
        Directory.CreateDirectory(aside);
        File.Move(gone.Path, PyPath.Join(aside, name));
    }
}
