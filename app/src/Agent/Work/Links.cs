using System.IO.Enumeration;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Work;

/// <summary>Finds where a command would leave the trusted folders through a link that its words do not show. For one command.</summary>
/// <param name="trusted">See Commands.Look.</param>
sealed class Links(Func<string, bool> trusted) {
    /// <summary>For Walk: subfolders to any depth.</summary>
    public const int All = int.MaxValue;
    const double ScanS = 2;
    const int Most = 10;

    static readonly Regex Pieces = PyRegex.Make("""
        "[^"]*"|'[^']*'|[^\s=]+
        """);
    readonly double end = Clock.Now + ScanS;
    readonly HashSet<(string, int, int)> seen = [];
    readonly OrderedDictionary<string, string> found = [];   // by where it says it is
    bool late;

    /// <summary>Whether what a path with wildcards stands for stays in the trusted folders.</summary>
    /// <param name="exact">Whether names are matched by what they are; else the short ones count too, and all are looked at.</param>
    public bool Stays(string path, bool exact = true, int more = 0) {
        string fixedPart = FileText.FixedPart(path);
        string[] parts = [.. PyPath.SplitRoot(PyPath.NormPath(path)).Tail.Split('\\').SkipWhile(s => !FileText.Wild(s))];
        return Walk(fixedPart, exact ? parts : [.. parts.Select(_ => "*")], more, false);
    }

    /// <summary>Goes through a folder; false if a link there leads out, or if there is too much to tell.</summary>
    /// <param name="parts">The parts of a pattern still to match.</param>
    /// <param name="more">How many levels to go on below what matched.</param>
    /// <param name="visible">Whether hidden files are left out.</param>
    public bool Walk(string folder, ReadOnlySpan<string> parts, int more, bool visible) {
        if (parts.Length == 0 && more == 0) return true;
        if (Clock.Now > end) return !(late = true);
        string want = parts.Length > 0 ? parts[0] : "*";
        var rest = parts.Length > 0 ? parts[1..] : parts;
        int left = parts.Length > 0 || more == All ? more : more - 1;
        List<(string Path, FileAttributes Kind)> every;
        try {
            every = [.. new FileSystemEnumerable<(string, FileAttributes)>(PyPath.Join(folder, ""), (ref FileSystemEntry e) => (e.ToFullPath(), e.Attributes),
                new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })];
        } catch (Exception e) when (FileErrors.Any(e) || e is ArgumentException) {
            return true;   // the command cannot look into it either
        }
        bool stays = true;
        foreach (var (path, kind) in every) {
            if (visible && kind.HasFlag(FileAttributes.Hidden)) continue;
            // [ and ` have a meaning in PowerShell only: whatever they may stand for is looked at.
            if (!want.AsSpan().ContainsAny('[', '`') && !Tools.Fits(PyPath.BaseName(path), want)) continue;
            bool link = kind.HasFlag(FileAttributes.ReparsePoint) && PyPath.IsLink(path);
            if (link && !trusted(path)) {
                Add(path, PyPath.RealPath(path));
                stays = false;
            } else if (kind.HasFlag(FileAttributes.Directory) && (!link || seen.Add((PyPath.NormCase(PyPath.RealPath(path)), rest.Length, left)))) {   // links may go round in circles
                stays &= Walk(path, rest, left, visible);
            }
            if (late || found.Count >= Most) return false;
        }
        return stays;
    }

    /// <summary>Notes where the paths among the words of a command really are, if links take them out of the trusted folders.</summary>
    public void Look(string cwd, IEnumerable<string> words) {
        foreach (string word in words.SelectMany(w => Pieces.FindAll(w).Select(p => p.Trim('"', '\'', ',', ';')).Prepend(w)).Distinct()) {
            if (word == "" || word.Contains('\0') || Clock.Now > end || found.Count >= Most) continue;
            string path = PyPath.AbsPath(PyPath.Join(cwd, word));
            if (path.StartsWith('\\')) continue;   // on the network, where already looking tells others who asks
            try {
                if (FileText.Wild(word)) {
                    if (trusted(FileText.FixedPart(path))) Stays(path);
                    path = FileText.FixedPart(path);
                }
                string real = PyPath.RealPath(path);
                if (PyPath.NormCase(real) != PyPath.NormCase(path) && !trusted(real) && !found.Any(f => Below(path, f.Key) is { } rest && rest == Below(real, f.Value))) Add(path, real);
            } catch (Exception e) when (FileErrors.Any(e) || e is ArgumentException) { }   // no path
        }
    }

    /// <summary>The rest of a path below a folder, null if it is not there.</summary>
    static string? Below(string path, string folder) =>
        PyPath.NormCase(path) is var p && PyPath.Join(PyPath.NormCase(folder), "") is var f && p.StartsWith(f, StringComparison.Ordinal) ? p[f.Length..] : null;

    void Add(string path, string real) => found.TryAdd(path, real);

    /// <summary>For the reviewer, one line on each.</summary>
    public IEnumerable<string> Notes() => found.Select(f => Lang.Of($"{f.Key} 经过链接，实际是 {f.Value}", $"{f.Key} goes through a link and is really {f.Value}"))
        .Concat(late ? [Lang.Of("文件太多，没能查清里面有没有通到信任目录外的链接", "There are too many files to tell whether links among them lead out of the trusted folders")] : []);
}
