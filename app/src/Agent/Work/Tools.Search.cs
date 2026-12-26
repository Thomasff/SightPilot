using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Work;

/// <summary>Finding files and what is in them.</summary>
public partial class Tools {
    const int ListMost = 200, SearchMost = 100;   // SearchMost: lines found
    const FileAttributes Online = (FileAttributes)(0x1000 | 0x400000);   // of what is only in the cloud: reading it would download it
    static readonly HashSet<string> Skip = [".git", "node_modules"], Nothing = [];   // Skip: not searched
    static readonly string[] Documents = [".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".pdf"];

    /// <summary>A list or search with subfolders gives what it has by then.</summary>
    internal double SearchS = 20;

    /// <summary>A folder's entries, or files matching a wildcard pattern (** for subfolders).</summary>
    public virtual string List(string path) {
        Plain(path);
        var (folder, pats) = Pattern(path);
        var once = new List<string>();
        string p = Checked(folder, look: true, folder: true, use: Lang.Of("列出这里面有什么", "list what is in here"), once: once);
        double end = Clock.Now + SearchS;   // not before: the user may have been asked
        List<string> hits;
        if (pats.Length > 0) hits = [.. Find(p, pats, end, Nothing, false, once).Distinct()];
        else if (IsDir(p)) hits = [.. Entries(p, once).Select(e => e.Path)];
        else throw new ToolError(Lang.Of($"{path} 不存在或不是目录", $"{path} does not exist or is not a folder"));
        var rows = new List<string>();
        int size = 0;
        foreach (string h in hits.Take(ListMost)) {
            size += PyText.Len(h) + 2;
            if (size > ReadChars) break;
            rows.Add(h + (IsDir(h) ? @"\" : ""));
        }
        if (hits.Count > rows.Count) rows.Add(Lang.Of($"…（共 {hits.Count} 项，只显示前 {rows.Count} 项）", $"... ({hits.Count} items in all, only the first {rows.Count} are shown)"));
        if (pats.Length > 0 && Clock.Now > end) rows.Add(Lang.Of($"…（找了 {SearchS} 秒还没找完，把范围写具体些）",
            $"... (not finished after searching for {SearchS} s; make the scope more specific)"));
        return rows.Count > 0 ? string.Join('\n', rows) : Lang.Of("（没有匹配项）", "(no matches)");
    }

    /// <summary>Lines with a text, upper and lower case alike, in a file, a folder with its subfolders, or files matching a
    /// wildcard pattern. Numbered as Read does, under the path of their file.</summary>
    public virtual string Search(string path, string text, bool regex = false) {
        if (string.IsNullOrEmpty(text) || text.Contains('\n')) throw new ToolError(Lang.Of("text 要写要找的文字，只能是一行里的",
            "text must be the text to find, and only from within one line"));
        Plain(path);
        var (folder, pats) = Pattern(path);
        var once = new List<string>();
        string p = Checked(folder, look: true, folder: true, use: Lang.Of("搜索这里面的文件", "search the files in here"), once: once);
        if (!There(p)) throw new ToolError(Lang.Of($"{path} 不存在", $"{path} does not exist"));
        double end = Clock.Now + SearchS;   // not before: the user may have been asked
        double until = regex ? end - SearchS / 2 : end;
        List<string> files = IsFile(p) ? [p] : [.. Find(p, pats.Length > 0 ? pats : ["**"], until, Skip, pats.Length == 0, once).Distinct()];
        bool late = regex && Clock.Now > until;
        var got = regex ? Expression(files, text, end) : Hits(files, PyPattern.Literal(text), false, end);
        var rows = got.Rows;
        if (got.More) rows.Add(Lang.Of($"…（还有，只显示前 {got.Found} 处，把范围或文字写具体些）",
            $"... (there are more, only the first {got.Found} are shown; make the scope or the text more specific)"));
        else if (late || got.Late) rows.Add(Lang.Of($"…（找了 {SearchS} 秒还没找完，把范围写具体些）", $"... (not finished after searching for {SearchS} s; make the scope more specific)"));
        if (got.Found == 0) rows.Insert(0, Lang.Of("（没有找到）", "(nothing found)"));
        if (got.Left > 0) rows.Add(Lang.Of($"（{got.Left} 个文件太大或只在云端，没有找）", $"({Lang.Count(got.Left, "file")} not searched: too big or only in the cloud)"));
        if (got.Shut > 0) rows.Add(Lang.Of($"（有 {got.Shut} 个 Word、Excel、PPT 或 PDF 文件没有找，search 看不到里面的内容）",
            $"({Lang.Count(got.Shut, "Word, Excel, PowerPoint or PDF file")} not searched: search cannot see what is inside)"));
        return string.Join('\n', rows);
    }

    /// <summary>The folder, and the parts of the pattern below it, none if there is no wildcard. [ is common in names, so not one.</summary>
    static (string Folder, string[] Parts) Pattern(string path) {
        var (drive, root, tail) = PyPath.SplitRoot(PyPath.AbsPath(path));
        string[] parts = tail.Split('\\');
        int n = Array.FindIndex(parts, s => s.AsSpan().ContainsAny('*', '?'));
        return n < 0 ? (path, []) : (drive + root + string.Join('\\', parts[..n]), parts[n..]);
    }

    readonly record struct Entry(string Name, string Path, bool Dir, bool Link);

    /// <summary>What a folder holds and the model may see. d: a real path that was checked.</summary>
    List<Entry> Entries(string d, List<string> once) {
        if (d.Length + 4 >= LongPath) return [];   // with \*.* behind it
        string start = d[^1] is '\\' or '/' or ':' ? d : d + '\\';   // without it a space at the end is lost, and that may be another folder
        List<(string Name, FileAttributes Kind)> every;
        try {
            every = [.. new FileSystemEnumerable<(string Name, FileAttributes Kind)>(start, (ref FileSystemEntry e) => (e.FileName.ToString(), e.Attributes),
                new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })];
        } catch (Exception e) when (FileErrors.Any(e) || e is ArgumentException) {
            return [];
        }
        every.Sort((a, b) => PyText.Compare(a.Name, b.Name));
        var seen = new List<Entry>();
        foreach (var (name, kind) in every) {
            string path = start + name;
            // Only a link leads anywhere else than its name says.
            bool link = kind.HasFlag(FileAttributes.ReparsePoint) && PyPath.IsLink(path), dir = kind.HasFlag(FileAttributes.Directory);
            if (link ? !Sees(path, once: once) : Barred(path, PyPath.NormCase(path), PyPath.NormCase(path), look: true, once: once).Why != "") continue;
            seen.Add(new(name, path, link ? IsDir(path) : dir, link));
        }
        return seen;
    }

    /// <summary>Paths under d matching the parts of a pattern. Like the shell, * leaves out names with a dot in front.</summary>
    IEnumerable<string> Find(string d, string[] pats, double end, HashSet<string> skip, bool hidden, List<string> once) {
        if (Clock.Now > end) yield break;
        string head = pats[0];
        string[] rest = pats[1..];
        if (head == "**")
            foreach (string f in Find(d, rest.Length > 0 ? rest : ["*"], end, skip, hidden, once)) yield return f;
        foreach (var e in Entries(d, once)) {
            if (skip.Contains(PyText.Lower(e.Name)) || !hidden && e.Name.StartsWith('.') && !head.StartsWith('.')) continue;
            if (head == "**") {
                if (!e.Dir || e.Link) continue;   // links may go round in circles
                foreach (string f in Find(e.Path, pats, end, skip, hidden, once)) yield return f;
            } else if (Fits(e.Name, head)) {
                if (rest.Length == 0) yield return e.Path;
                else if (e.Dir)
                    foreach (string f in Find(PyPath.RealPath(e.Path), rest, end, skip, hidden, once)) yield return f;
            }
        }
    }

    /// <summary>fnmatch.fnmatch() with [ as a plain character.</summary>
    internal static bool Fits(string name, string pattern) {
        int[] s = PyText.Chars(PyPath.NormCase(name)), p = PyText.Chars(PyPath.NormCase(pattern));
        int i = 0, j = 0, star = -1, from = 0;
        while (i < s.Length) {
            if (j < p.Length && p[j] == '*') {
                (star, from) = (j++, i);
            } else if (j < p.Length && (p[j] == '?' || p[j] == s[i])) {
                i++;
                j++;
            } else if (star >= 0) {
                (i, j) = (++from, star + 1);
            } else {
                return false;
            }
        }
        while (j < p.Length && p[j] == '*') j++;
        return j == p.Length;
    }

    /// <summary>Rows for the model, lines found, files left out, documents that are no text, whether there is more, and whether time ran out.</summary>
    readonly record struct Hit(List<string> Rows, int Found, int Left, int Shut, bool More, bool Late);

    Hit Hits(List<string> files, PyPattern want, bool regex, double end) {
        var rows = new List<string>();
        int size = 0, found = 0, left = 0, shut = 0;
        foreach (string f in files) {
            if (Clock.Now > end) break;
            string body;
            try {
                var st = Stat(f);
                if (st.Kind.HasFlag(FileAttributes.Directory)) continue;
                if (st.Size > FileText.Big || (st.Kind & Online) != 0) {
                    left++;
                    continue;
                }
                body = FileText.Load(f).Text;
            } catch (Exception e) when (FileErrors.Any(e) || e is ToolError) {   // in use, or not text
                string name = PyText.Lower(PyPath.BaseName(f));
                if (Documents.Any(d => name.EndsWith(d, StringComparison.Ordinal)) && !name.StartsWith("~$", StringComparison.Ordinal)) shut++;   // that is Office's note of who has it open
                continue;
            }
            if (!regex && want.Search(body) < 0) continue;
            bool named = false;
            int i = 0;
            foreach (string line in body.Split('\n')) {
                i++;
                int at = want.Search(regex ? PyText.Slice(line, 0, PyPattern.MostChars) : line);
                if (at < 0) continue;
                string row = $"{i}| {FileText.Clip(line, PyText.Len(line[..at]))}";
                size += PyText.Len(row) + 1 + (named ? 0 : PyText.Len(f) + 1);
                if (found == SearchMost || size > ReadChars && rows.Count > 0) return new(rows, found, left, shut, true, false);
                if (!named) rows.Add(f);
                rows.Add(row);
                found++;
                named = true;
            }
        }
        return new(rows, found, left, shut, false, Clock.Now > end);
    }

    /// <summary>Hits() for a regular expression, some of which take forever. Python has a process of its own for them, .NET can
    /// give up in the middle.</summary>
    Hit Expression(List<string> files, string text, double end) {
        string slow = Lang.Of("这个正则太慢，没有找完。换个写法（不要在重复里面再套重复），或把范围写小",
            "This regular expression is too slow, so the search did not finish. Write it differently (no repetition nested inside a repetition), or narrow the scope");
        double left = Math.Max(0.1, end - Clock.Now), last = Clock.Now + left;
        try {
            return Hits(files, new PyPattern(text) { Until = last }, true, last - Math.Min(1, left / 4));   // between two files there is time to tell what was found
        } catch (PatternError e) {
            throw new ToolError(Lang.Of($"正则表达式写错了：{e.Message}", $"The regular expression is wrong: {e.Message}"), e);
        } catch (Exception e) when (e is RegexMatchTimeoutException or ArgumentException or InsufficientExecutionStackException) {   // the second ends that process, too
            throw new ToolError(slow, e);
        }
    }
}
