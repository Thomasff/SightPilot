using System.Text;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Desktop;

/// <summary>Turns the nodes of a window into the text view the model sees, and finds the node a target names. view.py.</summary>
public static partial class View {
    const int MaxValue = 80, MostLines = 80, LineChars = 200;
    public const int Cell = 50029;    // UIA DataItem control type
    public const int Label = 50020;   // UIA Text control type
    /// <summary>Never worth a line on its own. By its name or number, as Field.</summary>
    static bool Quiet(Node n) => n.Type == "图像" || n.Type != "" && n.Type.All(char.IsAscii) && n.Control == Controls.Image;
    /// <summary>Worth saying when empty. By what a Chinese Windows calls it, else by its number.</summary>
    static bool Field(Node n) => n.Type is "编辑" or "组合框" || n.Type != "" && n.Type.All(char.IsAscii) && n.Control is (Controls.Edit or Controls.ComboBox);

    // What an English Windows calls the types, for when the assistant speaks English and Windows does not.
    static readonly Dictionary<int, string> English = new() {
        [50000] = "button", [50001] = "calendar", [50002] = "check box", [50003] = "combo box", [50004] = "edit", [50005] = "link", [50006] = "image",
        [50007] = "list item", [50008] = "list", [50009] = "menu", [50010] = "menu bar", [50011] = "menu item", [50012] = "progress bar",
        [50013] = "radio button", [50014] = "scroll bar", [50015] = "slider", [50016] = "spinner", [50017] = "status bar", [50018] = "tab",
        [50019] = "tab item", [50020] = "text", [50021] = "tool bar", [50022] = "tool tip", [50023] = "tree", [50024] = "tree item", [50025] = "custom",
        [50026] = "group", [50027] = "thumb", [50028] = "data grid", [50029] = "data item", [50030] = "document", [50031] = "split button",
        [50032] = "window", [50033] = "pane", [50034] = "header", [50035] = "header item", [50036] = "table", [50037] = "title bar", [50038] = "separator",
    };

    /// <summary>The type of a control in the words of the assistant's language.</summary>
    public static string TypeOf(Node n) => Lang.En && !n.Type.All(char.IsAscii) ? English.GetValueOrDefault(n.Control, "control") : n.Type;

    static string StateOf(string state) => !Lang.En ? state : state switch {
        "焦点" => "focused", "已选" => "selected", "不可用" => "disabled", "开" => "on", "关" => "off", _ => state,
    };

    // List bullets that Office reports as part of the text but that are formatting: typing one would duplicate it.
    [GeneratedRegex("^([▌【]?)[•▪◦‣●]")]
    private static partial Regex Bullet();

    public static bool Shown(Node n) => n.Control == Cell   // grid cells: only those with content, or the selected one
        ? !string.IsNullOrEmpty(n.Value) || n.States.Contains("已选") || n.States.Contains("焦点")
        : (n.Name != "" || !string.IsNullOrEmpty(n.Value)) && !Quiet(n);

    /// <summary>The row in the name of a spreadsheet cell, "12" for "AB12"; null for other names. ^([A-Z]{1,3})(\d+)$</summary>
    internal static string? RowOf(string name) {
        if (name.EndsWith('\n')) name = name[..^1];
        int i = 0;
        while (i < name.Length && i < 3 && char.IsAsciiLetterUpper(name[i])) i++;
        return i > 0 && i < name.Length && name[i..].EnumerateRunes().All(Rune.IsDigit) ? name[i..] : null;
    }

    /// <summary>One line per shown node; unnamed containers are flattened so indentation follows shown ancestors.
    /// Spreadsheet-style cells (A1, B1, ...) of one row share a line.</summary>
    public static string Render(IEnumerable<Node> nodes) {
        var level = new Dictionary<Node, int>();
        var lines = new List<string>();
        (Node? Up, string Number)? row = null;
        foreach (var n in nodes) {
            var up = n.Parent;
            while (up is not null && !level.ContainsKey(up)) up = up.Parent;
            if (!Shown(n)) continue;
            int d = up is null ? 0 : level[up] + 1;
            level[n] = d;
            string pad = new(' ', 2 * d), states = n.States.Count > 0 ? $"[{string.Join(',', n.States.Select(StateOf))}]" : "";
            if (n.Control == Cell && RowOf(n.Name) is { } number) {
                string cell = $"{n.Name}=\"{PyText.Slice(OneLine(n.Value ?? ""), 0, MaxValue)}\"{states}";
                if (row is { } r && r.Up == up && r.Number == number) lines[^1] += " | " + cell;
                else {
                    lines.Add($"{pad}- {Lang.Of("单元格行", "Row")} {number}: {cell}");
                    row = (up, number);
                }
                continue;
            }
            row = null;
            string s = $"{pad}- {TypeOf(n)} \"{n.Name}\"";
            if (states != "") states = " " + states;
            if (n.Doc is { Text: not null } doc) {   // the focused text control: line by line, with caret and selection
                lines.Add(s + states);
                lines.AddRange(DocLines(doc).Select(x => $"{pad}  {x}"));
                continue;
            }
            if (!string.IsNullOrEmpty(n.Value) && n.Value != n.Name) {
                string v = OneLine(n.Value);
                s += $" = {PyText.Slice(v, 0, MaxValue)}{(PyText.Len(v) > MaxValue ? "…" : "")}";
            }
            lines.Add(s + states);
        }
        return string.Join('\n', lines);
    }

    /// <summary>Numbered lines of a text control; ▌ marks the caret and 【】 the selection.</summary>
    public static List<string> DocLines((string Text, int? From, int? To) doc) {
        var (text, from, to) = doc;
        int all = PyText.Len(text);
        if (from is int a && a <= all) {
            int b = Math.Min(to!.Value, all);
            text = PyText.Slice(text, 0, a) + (a == b ? "▌" : "【" + PyText.Slice(text, a, b) + "】") + PyText.Slice(text, b);
        }
        var rows = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        if (rows.Count > 1 && rows[^1] == "") rows.RemoveAt(rows.Count - 1);
        if (rows is [""]) return [Lang.Of("（空）", "(empty)")];
        var made = new List<string>();
        foreach (string row in rows.Take(MostLines)) {
            string r = Bullet().Replace(row, "$1");
            made.Add($"{made.Count + 1}| {PyText.Slice(r, 0, LineChars)}{(PyText.Len(r) > LineChars ? "…" : "")}");
        }
        if (rows.Count > MostLines) made.Add(Lang.Of($"…（共 {rows.Count} 行，只显示前 {MostLines} 行）", $"… ({rows.Count} lines in all, only the first {MostLines} are shown)"));
        return made;
    }

    /// <summary>The names of what a node is in, from the inside out.</summary>
    public static List<string> Ancestors(Node n) {
        var names = new List<string>();
        for (var up = n.Parent; up is not null; up = up.Parent)
            if (up.Name != "") names.Add(up.Name);
        return names;
    }

    static bool Under(Node n, Node top) {
        for (var up = n.Parent; up is not null; up = up.Parent)
            if (up == top) return true;
        return false;
    }

    /// <summary>Of a name: a page could write lines of its own into what the model is told.</summary>
    public static string OneLine(string text) => text.Replace("\r\n", "⏎").Replace('\r', '⏎').Replace('\n', '⏎');

    /// <summary>Exact-name match among shown nodes; <paramref name="within"/> must be the name of a named ancestor.
    /// <paramref name="nth"/> (from 1) counts the same-named shown nodes from the top of the view, or of within when given: a
    /// model that writes both means "the nth inside `in`". Counted over the whole view, slide thumbnail 4 was the third
    /// slide, with no error. Either the node or the reason why not is null.</summary>
    public static (Node? Node, string? Why) Find(IEnumerable<Node> nodes, string target, string? within = null, int? nth = null) {
        target = OneLine(target);
        if (within is not null) within = OneLine(within);
        var every = nodes.Where(n => Shown(n) && n.Name == target).ToList();
        var inside = every.Where(n => within is null || Ancestors(n).Contains(within)).ToList();
        if (nth is int k && inside.Count > 0)
            return k >= 1 && k <= inside.Count ? (inside[k - 1], null)
                : (null, Lang.Of($"{(string.IsNullOrEmpty(within) ? "界面上" : $"“{within}”里")}只有 {inside.Count} 个同名项，nth 超出范围，未执行",
                    $"This name appears only {Lang.Count(inside.Count, "time")} {(string.IsNullOrEmpty(within) ? "in the view" : $"within “{within}”")}, nth is out of range, not done"));
        var hits = inside;
        void Prefer(Func<Node, bool> better) {
            if (hits.Count > 1 && hits.Where(better).ToList() is { Count: > 0 } some) hits = some;
        }
        Prefer(n => !n.States.Contains("不可用"));
        Prefer(n => n.Control != Label);   // a dialog label usually carries the name of the field next to it: take the field
        Prefer(n => !hits.Any(m => n != m && Under(m, n)));   // a combo box and the edit inside it often share a name: take the inner one
        string Around(Node n) => Ancestors(n).FirstOrDefault("");
        if (hits.Count == 0 && every.Count > 0) {   // say so: "not on screen" here sent the model looking for a workaround
            var where = every.Take(6).Select(n => TypeOf(n) + (Around(n) is { Length: > 0 } around ? Lang.Of($"，在 {around} 里", $", in {around}") : ""));
            return (null, Lang.Of($"界面上有这个名称，但不在“{within}”里（{string.Join('；', where)}），未执行", $"This name is in the view, but not within “{within}” ({string.Join("; ", where)}), not done"));
        }
        if (hits.Count == 0) return (null, Lang.Of("名称不在当前界面上，未执行", "This name is not in the view, not done"));
        if (hits.Count > 1) {
            var each = hits.Take(6).Select(n => $"nth={inside.IndexOf(n) + 1} {TypeOf(n)}"
                + (!string.IsNullOrEmpty(n.Value) ? $" = {PyText.Slice(OneLine(n.Value), 0, MaxValue)}" : Field(n) ? Lang.Of("（空）", " (empty)") : ""));
            var where = hits.Select(Around).Where(x => x != "").Distinct().Order(Comparer<string>.Create(PyText.Compare)).ToList();
            string hint = where.Count > 1 ? Lang.Of($"，或只用 in 指明所在区域，如：{string.Join('、', where.Take(4))}", $", or only use \"in\" to name the area it is in, such as: {string.Join(", ", where.Take(4))}") : "";
            string counted = string.IsNullOrEmpty(within) ? "" : Lang.Of($"（在“{within}”里数，in 照写）", $" (counted within “{within}”, keep \"in\" as it is)");
            return (null, Lang.Of($"有 {hits.Count} 个同名项（{string.Join('；', each)}），请用 nth 指明{counted}{hint}", $"There are {hits.Count} items with the same name ({string.Join("; ", each)}), use nth to say which{counted}{hint}"));
        }
        return (hits[0], null);
    }
}
