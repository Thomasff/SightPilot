using System.Buffers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Voice;

/// <summary>Which names on screen help the recognizer with spelling, and in what order. names.py.</summary>
public static class Names {
    public const int Most = 32, Chars = 200;   // what the recognizer is given at most
    const int Words = 20;                      // of them the user's own during a task. A guess. Words.cs counts the same way
    const int Long = 20, LongTitle = 40;       // longer texts on screen are no names; a file name in a title may be longer
    const int Buttons = 5;                     // with English or digits in them, ahead of Chinese content such as people's names
    const int Cells = 3;                       // they would take all the room, and "C三" is understood anyway

    // UI Automation control types. What is in neither list is left out: panes, groups and tool bars, whose names nobody says,
    // and texts, which are often a state.
    const int Window = 50032, StatusBar = 50017, Cell = 50029;
    // button, check box, combo box, edit, menu item, radio button, tab, split button
    static readonly HashSet<int> Common = [50000, 50002, 50003, 50004, 50011, 50013, 50019, 50031];
    static readonly HashSet<int> Content = [50005, 50007, 50024, 50029, 50035];   // link, list item, tree item, data item, header item
    static readonly HashSet<string> Own = new(["工作表标签", "幻灯片", "sheet tab", "slide"], StringComparer.OrdinalIgnoreCase);   // content of Office under names of its own
    static readonly Regex Dash = PyRegex.Make(@"\s[-–—]\s");

    /// <summary>The names the recognizer can take, first come first.</summary>
    public static List<string> Fit(IEnumerable<string> names, int most = Most) {
        var taken = new List<string>();
        int room = Chars;
        foreach (string name in names.Select(Clean).Distinct()) {
            int n = PyText.Len(name);
            if (n == 0 || n > room || taken.Count >= most) continue;
            taken.Add(name);
            room -= n;
        }
        return taken;
    }

    /// <summary>The words the user wrote down (Words.cs) that count while they are at an app: those for every app, then the
    /// app's. With no task under way there is nothing from the screen, and those of other apps have the rest of the room.</summary>
    public static List<string> Written(JsonObject words, string app, bool task) {
        static IEnumerable<string> Texts(JsonNode? list) => (list as JsonArray ?? []).Select(w => w!.GetValue<string>());
        var own = Texts(words["*"]).Concat(Texts(words[app]));
        return task ? Fit(own, Words) : Fit(own.Concat(words.Where(p => p.Key != "*" && p.Key != app).SelectMany(p => Texts(p.Value))));
    }

    /// <summary><paramref name="first"/>, then names out of the nodes of a window. Of these what is easily misheard is taken
    /// first, but comes last: the recognizer keeps what it computed for a list up to the first difference, and buttons change
    /// less than content.</summary>
    public static List<string> Choose(IEnumerable<Node> nodes, IReadOnlyCollection<string>? first = null) {
        first ??= [];
        List<string> common = [], titles = [], content = [], cells = [];
        foreach (var n in nodes) {
            string name = Clean(n.Name);
            if (n.Control == Window || n.Parent is null)
                titles.AddRange(Dash.Split(name).Select(t => t.Trim(' ', '*', '●')).Where(t => PyText.Len(t) <= LongTitle));
            else if (PyText.Len(name) > Long || InStatusBar(n)) continue;
            else if (n.Control == Cell && View.RowOf(name) is not null) {
                if (!string.IsNullOrEmpty(n.Value) && cells.Count < Cells) cells.Add(name);
            } else if (Content.Contains(n.Control) || Own.Contains(n.Type)) content.Add(name);
            else if (Common.Contains(n.Control) && !n.Name.AsSpan().ContainsAny(",，。；")) common.Add(PyText.Strip(Body(name)));
        }
        content = [.. content.OrderBy(Plain)];
        List<string> late = [.. titles, .. content, .. cells];
        var hard = common.Where(n => !Plain(n)).Take(Buttons);
        var taken = Fit([.. first, .. titles, .. cells, .. content.Where(n => !Plain(n)), .. hard, .. content, .. common]).ToHashSet();
        return [.. first.Concat(common.Except(late)).Concat(late).Distinct().Where(taken.Contains)];
    }

    static string Clean(string name) => PyText.Strip(name.Replace(',', ' '));   // the list is written with commas

    /// <summary>Without the end that is not said: 保存(S), 查找... re.sub(r"\(&?\w\)$|(\.\.\.|…)$", "", name)</summary>
    static string Body(string name) {
        if (name.EndsWith("...", StringComparison.Ordinal)) return name[..^3];
        if (name.EndsWith('…')) return name[..^1];
        if (!name.EndsWith(')')) return name;
        if (Rune.DecodeLastFromUtf16(name.AsSpan(0, name.Length - 1), out var key, out int units) != OperationStatus.Done || !PyText.IsWord(key)) return name;
        string rest = name[..^(units + 1)];
        return rest.EndsWith("(&", StringComparison.Ordinal) ? rest[..^2] : rest.EndsWith('(') ? rest[..^1] : name;
    }

    static bool Plain(string name) => !name.Any(char.IsAsciiLetterOrDigit);   // English and digits are misheard more

    static bool InStatusBar(Node? n) {
        for (; n is not null; n = n.Parent)
            if (n.Control == StatusBar) return true;
        return false;
    }
}
