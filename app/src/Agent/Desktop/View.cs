using System.Text;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Desktop;

/// <summary>Turns the nodes of a window into the text view the model sees, and finds the node a target names. view.py.</summary>
public static partial class View {
    const int MaxValue = 80, MostLines = 80, LineChars = 200;
    public const int Cell = 50029;    // UIA DataItem control type
    public const int Label = 50020;   // UIA Text control type
    static readonly HashSet<string> Quiet = ["图像"];            // localized types never worth a line on their own
    static readonly HashSet<string> Fields = ["编辑", "组合框"];   // worth saying when empty

    // List bullets that Office reports as part of the text but that are formatting: typing one would duplicate it.
    [GeneratedRegex("^([▌【]?)[•▪◦‣●]")]
    private static partial Regex Bullet();

    public static bool Shown(Node n) => n.Control == Cell   // grid cells: only those with content, or the selected one
        ? !string.IsNullOrEmpty(n.Value) || n.States.Contains("已选") || n.States.Contains("焦点")
        : (n.Name != "" || !string.IsNullOrEmpty(n.Value)) && !Quiet.Contains(n.Type);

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
            string pad = new(' ', 2 * d), states = n.States.Count > 0 ? $"[{string.Join(',', n.States)}]" : "";
            if (n.Control == Cell && RowOf(n.Name) is { } number) {
                string cell = $"{n.Name}=\"{PyText.Slice(OneLine(n.Value ?? ""), 0, MaxValue)}\"{states}";
                if (row is { } r && r.Up == up && r.Number == number) lines[^1] += " | " + cell;
                else {
                    lines.Add($"{pad}- 单元格行 {number}: {cell}");
                    row = (up, number);
                }
                continue;
            }
            row = null;
            string s = $"{pad}- {n.Type} \"{n.Name}\"";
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
        if (rows is [""]) return ["（空）"];
        var made = new List<string>();
        foreach (string row in rows.Take(MostLines)) {
            string r = Bullet().Replace(row, "$1");
            made.Add($"{made.Count + 1}| {PyText.Slice(r, 0, LineChars)}{(PyText.Len(r) > LineChars ? "…" : "")}");
        }
        if (rows.Count > MostLines) made.Add($"…（共 {rows.Count} 行，只显示前 {MostLines} 行）");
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
                : (null, $"{(string.IsNullOrEmpty(within) ? "界面上" : $"“{within}”里")}只有 {inside.Count} 个同名项，nth 超出范围，未执行");
        var hits = inside;
        void Prefer(Func<Node, bool> better) {
            if (hits.Count > 1 && hits.Where(better).ToList() is { Count: > 0 } some) hits = some;
        }
        Prefer(n => !n.States.Contains("不可用"));
        Prefer(n => n.Control != Label);   // a dialog label usually carries the name of the field next to it: take the field
        Prefer(n => !hits.Any(m => n != m && Under(m, n)));   // a combo box and the edit inside it often share a name: take the inner one
        string Around(Node n) => Ancestors(n).FirstOrDefault("");
        if (hits.Count == 0 && every.Count > 0) {   // say so: "not on screen" here sent the model looking for a workaround
            var where = every.Take(6).Select(n => n.Type + (Around(n) is { Length: > 0 } around ? $"，在 {around} 里" : ""));
            return (null, $"界面上有这个名称，但不在“{within}”里（{string.Join('；', where)}），未执行");
        }
        if (hits.Count == 0) return (null, "名称不在当前界面上，未执行");
        if (hits.Count > 1) {
            var each = hits.Take(6).Select(n => $"nth={inside.IndexOf(n) + 1} {n.Type}"
                + (!string.IsNullOrEmpty(n.Value) ? $" = {PyText.Slice(OneLine(n.Value), 0, MaxValue)}" : Fields.Contains(n.Type) ? "（空）" : ""));
            var where = hits.Select(Around).Where(x => x != "").Distinct().Order(Comparer<string>.Create(PyText.Compare)).ToList();
            string hint = where.Count > 1 ? $"，或只用 in 指明所在区域，如：{string.Join('、', where.Take(4))}" : "";
            string counted = string.IsNullOrEmpty(within) ? "" : $"（在“{within}”里数，in 照写）";
            return (null, $"有 {hits.Count} 个同名项（{string.Join('；', each)}），请用 nth 指明{counted}{hint}");
        }
        return (hits[0], null);
    }
}
