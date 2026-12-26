using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Work;

/// <summary>What in a git repository makes even the git commands that only read run other programs, or read elsewhere.
/// The user's own settings, outside the repository, are not looked at.</summary>
static class Repos {
    const int Shown = 200, Most = 10;
    // By section and key, without what stands in quotes between them. remote and partialclone: git fetches what is missing.
    // objectformat: longer hashes, with which Inner() does not find the names.
    static readonly Regex Risky = PyRegex.Make(@"^(?:filter|include|includeif|hook)\.|^gpg\.program$|^merge\.driver$|^diff\.(?:external|command|textconv|process)$"
        + @"|^core\.(?:worktree|alternaterefscommand)$|^remote\.(?:promisor|partialclonefilter)$|^extensions\.(?:partialclone|objectformat)$");
    static readonly Regex Head = PyRegex.Make("""
        ^\[\s*([\w.-]+)\s*(?:"(?:\\.|[^"\\])*")?\s*\]
        """);
    static readonly HashSet<string> Switch = ["", "true", "false", "yes", "no", "on", "off", "1", "0"];

    /// <summary>One line on each after one for all, none if git only does its own work in this folder.</summary>
    public static List<string> Notes(string cwd) {
        var notes = new List<string>();
        if (!PyPath.IsDir(cwd)) return notes;   // nothing can start there
        var seen = new HashSet<string>();
        try {
            // All the way up, as git goes on where it does not like a repository it finds.
            foreach (string start in (string[])[PyPath.AbsPath(cwd), PyPath.RealPath(cwd)])
                for (string d = start, last = ""; d != last; (last, d) = (d, PyPath.DirName(d))) At(d, notes, seen);
        } catch (Exception e) when (FileErrors.Any(e)) {
            notes.Add(Lang.Of($"没能查清 git 仓库的设置：{e.Message}", $"The settings of the git repository could not be checked: {e.Message}"));
        }
        return notes.Count == 0 ? [] : [Lang.Of("git 的只读命令（status、diff、log 等）也会用到仓库自己的设置和钩子，下面这些会让它运行别的程序或读别处：",
            "Even the git commands that only read (status, diff, log and so on) go by the repository's own settings and hooks. These make it run other programs or read elsewhere:"), .. notes.Distinct().Take(Most)];
    }

    static void At(string folder, List<string> notes, HashSet<string> seen) {
        if (!seen.Add(PyPath.NormCase(folder))) return;
        // An ordinary folder that git takes for a repository: its settings can be written like any other file.
        if (PyPath.Join(folder, "HEAD") is var head && (PyPath.IsFile(head) || PyPath.IsSymlink(head))) {
            notes.Add(Lang.Of($"普通文件夹 {folder} 会被当成仓库", $"The ordinary folder {folder} will be taken for a repository"));
            Settings(folder, folder, notes, seen);
        }
        string dir = PyPath.Join(folder, ".git");
        if (PyPath.IsFile(dir)) {
            string to = File.ReadAllText(dir).Trim();
            if (!to.StartsWith("gitdir:", StringComparison.Ordinal)) return;
            dir = PyPath.Join(folder, to["gitdir:".Length..].Trim());
        }
        if (PyPath.IsDir(dir)) Settings(dir, folder, notes, seen);
    }

    /// <param name="dir">Where git keeps its own files.</param>
    /// <param name="tree">Where the user's files are.</param>
    static void Settings(string dir, string tree, List<string> notes, HashSet<string> seen) {
        string shared = PyPath.Join(dir, "commondir"), common = PyPath.IsFile(shared) ? PyPath.Join(dir, File.ReadAllText(shared).Trim()) : dir;
        var hooks = new List<string> { PyPath.Join(common, "hooks") };
        foreach (string file in (string[])[PyPath.Join(common, "config"), PyPath.Join(dir, "config.worktree")]) {
            if (!PyPath.IsFile(file)) continue;
            foreach (var (key, value) in Entries(File.ReadAllText(file))) {
                bool risky = Risky.IsMatch(key) || key == "core.fsmonitor" && !Switch.Contains(PyText.Lower(value));
                if (key == "core.hookspath") {
                    if (value.AsSpan().ContainsAny("\"\\~%#;")) risky = true;   // it means another place than it says
                    else hooks.Add(PyPath.Join(tree, value));
                }
                if (risky) notes.Add(Lang.Of($"{file}：{key} = {Short(value)}", $"{file}: {key} = {Short(value)}"));
            }
        }
        // The only hook that commands which read may run.
        foreach (string hook in hooks.SelectMany(h => (string[])["", ".exe"], (h, end) => PyPath.Join(h, "post-index-change" + end)).Where(PyPath.IsFile))
            notes.Add(Lang.Of($"会执行钩子 {hook}，内容没有看过", $"The hook {hook} will be run; its content was not looked at"));
        foreach (string file in Directory.EnumerateFiles(dir, "*index*").Where(f => PyPath.BaseName(f) is var n && (n == "index" || n.StartsWith("sharedindex.", StringComparison.Ordinal))))
            foreach (string sub in Inner(File.ReadAllBytes(file))) {
                string place = PyPath.Join(tree, sub);
                if (sub != "" && PyPath.IsDir(place)) At(place, notes, seen);
                else if (sub == "") notes.Add(Lang.Of($"{file} 没能读懂，会执行什么无法确认", $"{file} could not be read, so what will be run cannot be told"));
            }
    }

    static string Short(string text) => PyText.Len(text) <= Shown ? text : PyText.Slice(text, 0, Shown) + "…";

    /// <summary>The settings in a file, as "section.key" in lower case. Every line counts as one, also what only goes on from the line before.</summary>
    static IEnumerable<(string Key, string Value)> Entries(string text) {
        string section = "";
        foreach (string row in text.TrimStart('\ufeff').Split('\n')) {
            string line = row.Trim();
            while (line.StartsWith('[')) {   // several may stand on one line
                var m = Head.Match(line);
                if (!m.Success) {
                    yield return ("include.", line);   // not understood, so it may be anything
                    line = "";
                    break;
                }
                section = PyText.Lower(m.Groups[1].Value).Split('.')[0];
                line = line[m.Length..].Trim();
            }
            if (line == "" || line[0] is '#' or ';') continue;
            string[] parts = line.Split('=', 2);
            yield return ($"{section}.{PyText.Lower(parts[0].Trim())}", parts.Length > 1 ? parts[1].Trim() : "");
        }
    }

    /// <summary>The folders in an index that are repositories of their own: git goes into them. "" if it cannot be told.</summary>
    static List<string> Inner(byte[] index) {
        const int Mode = 24, Flags = 60, Name = 62;   // where they stand in an entry
        var inner = new List<string>();
        try {
            int version = BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(4)), at = 12;
            if (version is < 2 or > 4) return [""];
            byte[] name = [];
            for (int left = BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(8)); left > 0; left--) {
                int from = at + Name + ((index[at + Flags] & 0x40) != 0 ? 2 : 0), cut = name.Length;   // more flags
                if (version == 4) {   // how much of the last name to drop, then what follows instead
                    int drop = index[from] & 0x7f;
                    while ((index[from++] & 0x80) != 0) drop = (drop + 1 << 7) | index[from] & 0x7f;
                    cut = drop;
                }
                int length = index.AsSpan(from).IndexOf((byte)0);
                name = [.. name[..^cut], .. index.AsSpan(from, length)];
                if ((index[at + Mode + 2] & 0xf0) == 0xe0) inner.Add(System.Text.Encoding.UTF8.GetString(name));
                at = version == 4 ? from + length + 1 : at + (from - at + length + 8 & ~7);
            }
        } catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException) {
            inner.Add("");
        }
        return inner;
    }
}
