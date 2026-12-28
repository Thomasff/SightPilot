using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using SightPilot.Agent.Host;

namespace SightPilot.Agent.Work;

/// <summary>What the user allowed when asked, shared by all who work for a conversation: take a lock on it to look or change.</summary>
/// <param name="trust">Has the settings remember a folder.</param>
public sealed class Granted(Action<string>? trust = null) {
    public Action<string>? Trust => trust;
    /// <summary>Real paths in lower case.</summary>
    public List<string> Files { get; } = [];
    public List<string> Folders { get; } = [];
    /// <summary>Files to be changed without a backup, too big for one.</summary>
    public HashSet<string> Large { get; } = [];
    /// <summary>What the main agent need not ask about again: messages by whom they go to, other steps by Lasting.Key. Without a lock,
    /// as only its tasks use them, one after another.</summary>
    public HashSet<(string App, string To)> Messages { get; } = [];
    public HashSet<string> Steps { get; } = [];
    /// <summary>How many messages in a row could not be reviewed. As those.</summary>
    public int Unreviewed { get; set; }
}

/// <summary>What a tool gives back. Path: of the picture that goes with it, if there is one.</summary>
public readonly record struct Told(string Text, string? Path = null) {
    public static implicit operator Told(string text) => new(text);
}

/// <summary>Who may be asked about a place or a change, see IAsk.Allow.</summary>
public delegate Answer AskUser(string kind, string title, string about, string? detail = null, string? also = null, string? yes = null);

public sealed class ToolsOptions {
    /// <summary>Files or folders inside the roots that stay read-only (rules and permission settings).</summary>
    public IEnumerable<string> Protected { get; init; } = [];
    /// <summary>These two were for Tools.run, which nothing in the product uses: it is not here.</summary>
    public Func<string, string, bool>? Confirm { get; init; }
    public double TimeoutS { get; init; } = 60;
    /// <summary>More folders, only to be read.</summary>
    public IEnumerable<string> Readable { get; init; } = [];
    /// <summary>Folders asking cannot open; only a root or readable inside one does.</summary>
    public IEnumerable<string> Closed { get; init; } = [];
    /// <summary>Waits for the user, so it is never called with the lock held; without it what would need it is refused.</summary>
    public AskUser? Ask { get; init; }
    public Granted? Granted { get; init; }
    public Backup? Backup { get; init; }
    /// <summary>Folders the backup is not used for.</summary>
    public IEnumerable<string> Unsaved { get; init; } = [];
    /// <summary>Whether a deleted file goes to the recycle bin there.</summary>
    public Func<string, bool> Bin { get; init; } = RecycleBin.Takes;
    /// <summary>One more root, for commands that name no folder: made when needed, not backed up, and not in ShownRoots.</summary>
    public string? Temp { get; init; }
    /// <summary>Shared by all who may write the same files; taken with Monitor, and it may be taken again by who has it.</summary>
    public object? Lock { get; init; }
    public int ReadChars { get; init; } = 50000;
}

/// <summary>
/// File and command tools for the model, limited to folders the user trusts: tools.Tools. They block, so off the loop.
/// What cannot be done is a ToolError, written for the model.
/// Reads and writes inside the roots need no confirmation, and what is written can be taken back (Backup.cs). Commands are
/// reviewed and go on by themselves (Reviewer.cs, Runs.cs). This is not a sandbox: a command runs with the user's full rights.
/// </summary>
public partial class Tools {
    const int LongPath = 260;   // from here on nothing is there for Python; .NET would open it, past links that were not followed

    readonly List<string> guarded, readable, readableNames, closed, unsaved;
    readonly Granted granted;
    readonly Backup? backup;
    readonly object alone;
    readonly Func<string, bool> bin;

    /// <param name="roots">Folders the tools may touch.</param>
    public Tools(IEnumerable<string> roots, ToolsOptions? options = null) {
        options ??= new();
        string[] given = [.. roots], shut = [.. options.Protected], more = [.. options.Readable];
        Temp = options.Temp;
        string[] temp = Temp is null ? [] : [Real(Temp)];
        Roots = [.. given.Select(Real), .. temp];
        ShownRoots = [.. given.Select(PyPath.AbsPath)];
        guarded = [.. shut.Select(Real)];
        ShownProtected = [.. shut.Select(PyPath.AbsPath)];
        readable = [.. more.Select(Real)];
        readableNames = [.. readable, .. more.Select(r => PyPath.NormCase(PyPath.AbsPath(r)))];
        closed = [.. options.Closed.Select(Real)];
        unsaved = [.. options.Unsaved.Select(Real), .. temp];
        bin = options.Bin;
        (Ask, granted, backup, alone, ReadChars) = (options.Ask, options.Granted ?? new(), options.Backup, options.Lock ?? new(), options.ReadChars);
        Wide = IsWide;
    }

    /// <summary>The instruction changes are made under, and who makes them (a job's id).</summary>
    public string Turn { get; set; } = "";
    public string By { get; set; } = "";
    /// <summary>Whether to write after all, once the user was asked about the place.</summary>
    public Func<bool> May { get; set; } = () => true;
    /// <summary>Told of a change taken back by Restore().</summary>
    public Action<string> Restored { get; set; } = _ => { };

    /// <summary>Real paths. The host takes folders out while tools are in use.</summary>
    public List<string> Roots { get; }
    /// <summary>As given, for telling the model.</summary>
    public List<string> ShownRoots { get; }
    public List<string> ShownProtected { get; }
    /// <summary>See ToolsOptions.</summary>
    public string? Temp { get; }
    /// <summary>What was read, by real path in lower case: when it was last written, its size, and the lines read without a gap
    /// (double.PositiveInfinity for all). A job's next Tools take it over, while a call that was given up may still go on.</summary>
    public ConcurrentDictionary<string, (long Time, long Size, double Lines)> Seen { get; set; } = [];

    public Granted Granted => granted;

    /// <summary>One read, list or search returns at most about this much text.</summary>
    internal int ReadChars;
    internal AskUser? Ask;
    /// <summary>Whether a folder holds too much to be trusted by one click.</summary>
    internal Func<string, bool> Wide;

    // --- paths ---

    static string Real(string path) => PyPath.NormCase(PyPath.RealPath(PyPath.AbsPath(path)));

    static void Plain(string? path) {
        if (string.IsNullOrEmpty(path)) throw new ToolError(Lang.Of("path 不能为空", "path must not be empty"));
        if (path.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal)) throw new ToolError(Lang.Of("不允许网络路径或设备路径", "Network paths and device paths are not allowed"));
        if (PyText.Slice(path, 2).Contains(':')) throw new ToolError(Lang.Of("路径里不能有冒号（只允许盘符后的冒号）", "A path must not contain a colon (except the one after the drive letter)"));
    }

    /// <summary>The full path as written, in lower case, and where it really leads.</summary>
    static (string Name, string Real) Resolve(string path) {
        Plain(path);
        string full = PyPath.AbsPath(path);
        return (PyPath.NormCase(full), PyPath.RealPath(full));
    }

    static bool There(string path) => path.Length < LongPath && PyPath.Exists(path);
    static bool IsFile(string path) => path.Length < LongPath && PyPath.IsFile(path);
    static bool IsDir(string path) => path.Length < LongPath && PyPath.IsDir(path);

    /// <summary>os.stat(), of what a link leads to.</summary>
    static (long Time, long Size, FileAttributes Kind) Stat(string path) {
        if (path.Length >= LongPath) throw new PathTooLongException();
        var f = new FileInfo(path);
        if (f.Exists && f.Attributes.HasFlag(FileAttributes.ReparsePoint) && PyPath.IsLink(path)) f = new FileInfo(PyPath.RealPath(path));
        var kind = File.GetAttributes(f.FullName);   // unlike the others an error if there is nothing
        return (f.LastWriteTimeUtc.Ticks, kind.HasFlag(FileAttributes.Directory) ? 0 : f.Length, kind);
    }

    /// <summary>Where a path really leads, with upper and lower case as on the disk, or as given for what is not there yet.
    /// Asks the user about a place that is not allowed, unless they were just asked. A folder that holds too much is
    /// allowed for this one use only: use says what for, and once gets the folder.</summary>
    /// <param name="look">It is only read, so the readable folders count too.</param>
    /// <param name="folder">What is meant if it is not there.</param>
    string Checked(string path, bool write = false, bool look = false, bool folder = false, string? use = null, List<string>? once = null, bool asked = false) {
        var (name, real) = Resolve(path);
        var (why, open) = Barred(path, name, real, write, look, once);
        if (why == "") return real;
        if (asked || !open || Ask is null) throw new ToolError(why);
        string key = PyPath.NormCase(real);
        bool there = There(real);
        if (there) folder = IsDir(real);
        string place = folder ? real : PyPath.DirName(real);
        bool wide = Wide(place);
        if (folder && wide && use is null) throw new ToolError(Lang.Of($"{why}。它是文件夹，范围太大，写明具体的文件", $"{why}. It is a folder and covers too much; name the exact file"));
        string? also = wide ? null : Lang.Of("一直信任这个文件夹", "Always trust this folder");
        string what = Lang.Of(folder ? "文件夹" : "文件", folder ? "folder" : "file");
        string title = folder && wide ? Lang.Of($"让助手{use}？", $"Let the assistant {use}?") : Lang.Of($"让助手读写这个{what}？", $"Let the assistant read and change this {what}?");
        List<string> detail = folder && wide
            ? [Lang.Of("它不在信任的文件夹里，而且范围很大。同意只管这一次，下次会再问，也不会放开修改里面的文件。",
                "It isn't in a trusted folder, and it covers a lot. Allowing it counts only this once: you'll be asked again next time, and it doesn't allow changing the files inside.")
                + (look ? "" : Lang.Of("命令本身照常检查。", " The command itself is checked as usual."))]
            : [Lang.Of($"它不在信任的文件夹里。同意后，助手在这个对话里可以读和改这个{what}",
                $"It isn't in a trusted folder. If you allow it, the assistant can read and change this {what} in this chat")
                + (folder ? Lang.Of("里的所有内容，包括子文件夹。", " and everything in it, including subfolders.") : Lang.Of("。", "."))];
        if (name != key) detail.Add(Lang.Of($"助手写的是 {path}，实际指向上面的位置。", $"The assistant wrote {path}, which actually leads to the place above."));
        if (!there) detail.Add(Lang.Of($"这个{what}现在还不存在。", $"This {what} doesn't exist yet."));
        if (also is not null) detail.Add(Lang.Of($"“{also}”指的是 {place}，包括里面的所有文件和子文件夹，以后都不再问。",
            $"“{also}” means {place} is always trusted from now on, including all files and subfolders in it."));
        var got = Ask("trust", title, real, string.Join("\n\n", detail), also, folder && wide ? null : InChat);
        if (got == Answer.No) throw new ToolError(Lang.Of($"已拦截：用户没有同意使用 {path}", $"Blocked: the user did not allow: using {path}"));
        if (folder && wide) {
            once!.Add(key);
        } else if (got == Answer.Also && also is not null) {
            lock (granted) granted.Folders.Add(PyPath.NormCase(place));
            granted.Trust?.Invoke(place);
        } else {
            lock (granted) (folder ? granted.Folders : granted.Files).Add(key);
        }
        // Checked anew: only the place that was shown is allowed, whatever the path leads to by now.
        return Checked(path, write, look, folder, use, once, true);
    }

    /// <summary>The yes that holds for the rest of the conversation.</summary>
    static string InChat => Lang.Of("本对话内同意", "Allow in this chat");

    /// <summary>Why a path may not be used or "", and whether the user could allow it.</summary>
    /// <param name="name">As written, in lower case.</param>
    /// <param name="once">Folders the user allowed for this one use, never to write.</param>
    (string Why, bool Open) Barred(string path, string name, string real, bool write = false, bool look = false, List<string>? once = null) {
        string key = PyPath.NormCase(real);
        if (name.StartsWith(@"\\", StringComparison.Ordinal) || key.StartsWith(@"\\", StringComparison.Ordinal)) return (Lang.Of("已拦截：不允许网络路径或设备路径",
            "Blocked: network paths and device paths are not allowed"), false);
        // git runs what its settings name, even to tell the status, and that counts as only reading (Commands.cs).
        bool git = name.Split('\\').Concat(key.Split('\\')).Any(part => part.TrimEnd(' ', '.') == ".git");
        if (write && Inside(key, guarded)) return (Lang.Of($"已拦截：{path} 受保护，不能用文件工具修改", $"Blocked: {path} is protected and cannot be changed with the file tools"), false);
        if (write && git) return (Lang.Of($"已拦截：{path} 在 .git 目录里，不能用文件工具修改", $"Blocked: {path} is in a .git folder and cannot be changed with the file tools"), false);
        string[] files, folders;
        lock (granted) (files, folders) = ([.. granted.Files], [.. granted.Folders]);
        if (files.Contains(key) || Opened(key, folders) || !write && once is not null && Opened(key, once)) return ("", false);
        // Both the path as written and where links resolve to must stay inside.
        string[] roots = Now(Roots);
        if (Opened(key, roots)) return Inside(name, roots) ? ("", false) : (Lang.Of($"已拦截：{path} 要写成完整的实际路径 {real}",
            $"Blocked: {path} must be written as the full actual path {real}"), false);
        if (Opened(key, readable)) return look && Inside(name, readableNames) ? ("", false) : (Lang.Of($"已拦截：{path} 只能读，也不能在里面运行命令",
            $"Blocked: {path} can only be read, and no commands can be run in it either"), false);
        if (Inside(key, closed)) return (Lang.Of($"已拦截：{path} 在 SightPilot 自己的文件夹里，不能放开", $"Blocked: {path} is in SightPilot's own folder, which cannot be opened up"), false);
        return (Lang.Of($"已拦截：{path} 不在允许的目录里，需要用户先信任该目录",
            $"Blocked: {path} is not in an allowed folder; the user has to trust that folder first"), !(git || Inside(key, guarded)));
    }

    /// <summary>What a list holds while another thread may take something out, which leaves an empty place for a moment.</summary>
    static string[] Now(List<string> list) => [.. list.ToArray().Where(x => x is not null)];

    /// <summary>Whether a path is in one of the folders, and that one opens it: a closed folder in between keeps it shut.</summary>
    bool Opened(string path, IReadOnlyList<string> folders) {
        var shut = closed.Where(c => Inside(path, c)).ToList();
        return folders.Any(f => Inside(path, f) && shut.TrueForAll(c => Inside(f, c)));
    }

    static bool Inside(string path, string folder) => PyPath.CommonPath(path, folder) == folder;
    static bool Inside(string path, IEnumerable<string> folders) => folders.Any(f => Inside(path, f));

    static bool IsWide(string folder) {
        string p = PyPath.NormCase(folder), home = Real(Home());
        var system = new[] { "SystemRoot", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ProgramData" }.Select(Environment.GetEnvironmentVariable).Where(x => !string.IsNullOrEmpty(x)).Select(x => Real(x!));
        return PyPath.DirName(p) == p || Inside(home, p) || Inside(p, system)
            || new[] { "", "Local", "LocalLow", "Roaming" }.Any(n => p == Real(PyPath.Join(home, "AppData", n)));
    }

    /// <summary>os.path.expanduser("~")</summary>
    static string Home() => Environment.GetEnvironmentVariable("USERPROFILE")
        ?? (Environment.GetEnvironmentVariable("HOMEPATH") is { } path ? PyPath.Join(Environment.GetEnvironmentVariable("HOMEDRIVE") ?? "", path) : "~");

    /// <summary>Whether commands may use it as a trusted place. Never asks.</summary>
    public bool Ok(string path) => Sees(path, false);

    bool Sees(string path, bool look = true, List<string>? once = null) {
        try {
            var (name, real) = Resolve(path);
            return Barred(path, name, real, look: look, once: once).Why == "";
        } catch (ToolError) {
            return false;
        }
    }

    // --- files ---

    /// <summary>Lines numbered "n| " like the screen view; numbers are not file content. For a picture where it is.</summary>
    public virtual Told Read(string path, int? start = null, int? end = null) {
        string p = Checked(path, look: true);
        if (!IsFile(p)) throw new ToolError(Lang.Of($"{path} 不存在或不是文件", $"{path} does not exist or is not a file"));
        long bytes = Stat(p).Size;
        string kind = PyText.Lower(PyPath.SplitExt(p).Ext);
        if (kind is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp") return new(Lang.Of($"图片 {p}（{Math.Max(1, bytes >> 10)} KB）",
            $"Picture {p} ({Math.Max(1, bytes >> 10)} KB)"), p);
        if (bytes > FileText.Big) throw new ToolError(Lang.Of($"{path} 有 {bytes >> 20} MB，太大，不能整个读。用命令只取需要的部分",
            $"{path} is {bytes >> 20} MB, too big to read as a whole. Use a command to get only the part you need"));
        var st = Stat(p);   // before it is read, so that a change meanwhile counts as one
        string text;
        try {
            text = FileText.Load(p).Text;
        } catch (ToolError e) when (Documents.Contains(kind)) {
            throw new ToolError(Lang.Of($"{path} 是 {kind[1..]} 文档，不能直接读。看看有没有对应的 skill，有就先 read 它的 SKILL.md 再照着做",
                $"{path} is a {kind[1..]} document and cannot be read directly. See whether there is a skill for it; if so, first read its SKILL.md with read, then follow it"), e);
        }
        string[] lines = text.Split('\n');
        if (lines[^1] == "") lines = lines[..^1];
        int a = Math.Max(1, start is null or 0 ? 1 : start.Value), b = Math.Min(lines.Length, end is null or 0 ? lines.Length : end.Value);
        if (a > lines.Length && lines.Length > 0) throw new ToolError(Lang.Of($"{path} 共 {lines.Length} 行，没有第 {a} 行",
            $"{path} has {Lang.Count(lines.Length, "line")}; there is no line {a}"));
        var rows = new List<string>();
        int size = 0;
        bool part = false;
        for (int i = a; i <= b; i++) {
            string row = $"{i}| {lines[i - 1]}";
            if (size + PyText.Len(row) > ReadChars) {
                if (rows.Count > 0) {
                    b = i - 1;
                    break;
                }
                part = true;
                row = Lang.Of($"{PyText.Slice(row, 0, ReadChars)}…（这一行共 {PyText.Len(lines[i - 1])} 字，后面的没有显示）",
                    $"{PyText.Slice(row, 0, ReadChars)}... (this line has {PyText.Len(lines[i - 1])} characters; the rest is not shown)");
            }
            rows.Add(row);
            size += PyText.Len(row) + 1;
        }
        string key = PyPath.NormCase(p);
        double upto = Seen.TryGetValue(key, out var old) && (old.Time, old.Size) == (st.Time, st.Size) ? old.Lines : 0;
        if (a <= upto + 1 && !part) upto = Math.Max(upto, b);
        Seen[key] = (st.Time, st.Size, upto >= lines.Length ? double.PositiveInfinity : upto);
        if (lines.Length == 0) return Lang.Of("（空文件）", "(empty file)");
        if (b < lines.Length) rows.Add(Lang.Of($"…（共 {lines.Length} 行，显示到第 {b} 行，用 start 继续读）",
            $"... ({lines.Length} lines in all, shown up to line {b}; use start to read on)"));
        return string.Join('\n', rows);
    }

    /// <summary>Creates a file (and missing folders), or replaces one that was read whole and has not changed since.</summary>
    public virtual string Write(string path, string content) {
        Change(path, p => {
            string text = content.Replace("\r\n", "\n");
            bool crlf = content.Contains("\r\n", StringComparison.Ordinal);
            if (!There(p)) return (text, FileText.Utf8, [.. Enumerable.Repeat(crlf, FileText.Count(text, '\n'))], double.PositiveInfinity);
            if (!IsFile(p)) throw new ToolError(Lang.Of($"{path} 是目录", $"{path} is a folder"));
            Fresh(p, path);
            var (old, encoding, ends) = FileText.Lines(p);
            bool usual = ends.Count > 0 ? ends.Count(e => e) * 2 > ends.Count : crlf;
            return (text, encoding, FileText.Carry(old, text, ends, usual), double.PositiveInfinity);
        });
        return Lang.Of("已写入", "Written");
    }

    /// <summary>Replaces the one place where old appears, or every one; old must be copied from the read result.</summary>
    public virtual string Edit(string path, string old, string @new, bool all = false) {
        if (old == "") throw new ToolError(Lang.Of("old 不能为空", "old must not be empty"));
        (old, @new) = (old.Replace("\r\n", "\n"), @new.Replace("\r\n", "\n"));
        if (old == @new) throw new ToolError(Lang.Of("old 和 new 一样，没有要改的", "old and new are the same; there is nothing to change"));
        List<string> said = [];
        Change(path, p => {
            if (!IsFile(p)) throw new ToolError(Lang.Of($"{path} 不存在或不是文件", $"{path} does not exist or is not a file"));
            if (!Seen.TryGetValue(PyPath.NormCase(p), out var got)) throw new ToolError(Lang.Of($"请先用 read 读 {path}", $"First read {path} with read"));
            var st = Stat(p);
            bool other = (got.Time, got.Size) != (st.Time, st.Size);
            if (other && all) throw new ToolError(Lang.Of($"{path} 在读取后被改动过，请重新 read",
                $"{path} was changed after it was read; read it again"));   // it may have come to stand in places the model never saw
            var (text, encoding, ends) = FileText.Lines(p);
            int k = 0;
            if (!FileText.Broken(old))
                for (int i = 0; (i = text.IndexOf(old, i, StringComparison.Ordinal)) >= 0; i += old.Length) k++;
            if (k == 0) throw new ToolError(Lang.Of("文件里没有这段原文，要逐字取自 read 的结果（不含行号）",
                "This passage is not in the file; it must be copied word for word from the result of read (without line numbers)") + (other ? Lang.Of("。文件在读取后被改动过",
                    ". The file was changed after it was read") : "") + FileText.Closest(text, old));
            if (k > 1 && !all) throw new ToolError(Lang.Of($"这段原文出现 {k} 次，请多带几行上下文使它唯一",
                $"This passage occurs {k} times; include a few more lines around it to make it unique") + (other ? "" : Lang.Of("，或用 all 全部替换",
                    ", or use all to replace every one")));
            int first = text.IndexOf(old, StringComparison.Ordinal);
            (text, ends) = FileText.Replace(text, ends, old, @new);
            said = [Lang.Of("已修改" + (k > 1 ? $" {k} 处，第一处" : "") + "，现在是：",
                "Changed" + (k > 1 ? $" in {k} places. The first is now:" : ". It is now:")), FileText.Around(text, first, @new.Length)];
            if (other) said.Add(Lang.Of("注意：这个文件在你读过之后还有别的改动，要看就重新 read", "Note: this file has other changes since you read it; read it again if you need to see them"));
            return (text, encoding, ends, double.IsInfinity(got.Lines) && !other ? double.PositiveInfinity : 0);
        });
        return string.Join('\n', said);
    }

    /// <summary>make has the real path and gives the text, its encoding and line ends, and the lines the model knows. Checking,
    /// backup and saving are one step for everyone who shares the lock.</summary>
    void Change(string path, Func<string, (string Text, string Encoding, List<bool> Ends, double Lines)> make) {
        while (true) {
            string p = Checked(path, write: true);
            if (!May()) throw new ToolError(Lang.Of("没有执行，刚收到新消息。看完再决定还要不要做",
                "Not done: a new message just came in. Read it, then decide whether this still needs doing"));   // asking the user takes a while
            try {
                using (Alone()) {
                    var (text, encoding, ends, lines) = make(p);
                    string turn = Turn;   // another may begin while the file is saved
                    Keep(p, turn);
                    try {
                        MakeFolders(PyPath.DirName(p));   // p is checked, so its parents are allowed too
                        FileText.Save(p, FileText.Join(text, ends), encoding);
                    } finally {
                        Done(p, turn);
                    }
                    var st = Stat(p);
                    Seen[PyPath.NormCase(p)] = (st.Time, st.Size, lines);
                }
                return;
            } catch (TooBig e) {
                WithoutBackup(e);
            }
        }
    }

    /// <summary>os.makedirs(folder, exist_ok=True), with the limit it has there.</summary>
    static void MakeFolders(string folder) {
        const int longest = 248, exists = 183;
        if (folder.Contains('\0')) throw new ToolError("mkdir: embedded null character in path");
        string above = PyPath.DirName(folder);
        if (above != folder && !There(above))
            try {
                MakeFolders(above);
            } catch (IOException e) when ((e.HResult & 0xffff) == exists) { }
        if (IsDir(folder)) return;
        if (folder.Length >= longest) throw new PathTooLongException();
        if (CreateDirectory(folder, 0)) return;
        int error = Marshal.GetLastPInvokeError();
        if (!IsDir(folder)) throw new IOException(Marshal.GetPInvokeErrorMessage(error), unchecked((int)0x80070000) | error);
    }

    [LibraryImport("kernel32", EntryPoint = "CreateDirectoryW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateDirectory(string path, nint security);

    /// <summary>The page takes changes back through the backup itself, so that has to wait too.</summary>
    Both Alone() => new(alone, backup?.Lock);

    readonly struct Both : IDisposable {
        readonly object first;
        readonly object? second;

        public Both(object first, object? second) {
            (this.first, this.second) = (first, second);
            Monitor.Enter(first);
            if (second is not null) Monitor.Enter(second);
        }

        public void Dispose() {
            if (second is not null) Monitor.Exit(second);
            Monitor.Exit(first);
        }
    }

    void Fresh(string p, string path) {
        string key = PyPath.NormCase(p);
        if (!Seen.TryGetValue(key, out var got) || !double.IsInfinity(got.Lines)) throw new ToolError(Lang.Of($"请先用 read 完整读一遍 {path}", $"First read all of {path} with read"));
        var st = Stat(p);
        if ((got.Time, got.Size) == (st.Time, st.Size)) return;
        Seen.TryRemove(key, out _);
        throw new ToolError(Lang.Of($"{path} 在读取后被改动过，请重新 read", $"{path} was changed after it was read; read it again"));
    }

    // --- taking back ---

    void Keep(string p, string turn) {
        string key = PyPath.NormCase(p);
        if (backup is null || Inside(key, unsaved)) return;
        lock (granted)
            if (granted.Large.Contains(key)) return;
        try {
            backup.Keep(turn, p, By);
        } catch (Exception e) when (FileErrors.Any(e)) {
            throw new ToolError(Lang.Of($"没有改：备份不了 {p}（{FileErrors.Why(e)}）", $"Not changed: {p} cannot be backed up ({FileErrors.Why(e)})"), e);
        }
    }

    void Done(string p, string turn) {
        try {
            backup?.Done(turn, p, By);
        } catch (Exception e) when (FileErrors.Any(e)) { }   // the original is safe, and the change itself went well
    }

    void WithoutBackup(TooBig e) {
        if (Ask is null || Ask("action", Lang.Of("改了不能撤回，仍要改吗？", "This change can't be reverted. Make it anyway?"), e.Path, Lang.Of($"这个文件有 {e.Size >> 20} MB，太大，不存备份。",
            $"This file is {e.Size >> 20} MB, too big to keep a backup."), yes: InChat) == Answer.No)
            throw new ToolError(Lang.Of($"已拦截：{e.Message}，用户没有同意在不能撤回的情况下修改", $"Blocked: {e.Message}; the user did not allow: changing it without being able to revert"), e);
        lock (granted) granted.Large.Add(PyPath.NormCase(e.Path));
    }

    /// <summary>Checks and backs up the files a command says it will change. Their real paths, for After(), which is to be
    /// called even if the command does not run in the end.</summary>
    /// <param name="turn">Turn if null.</param>
    public virtual List<string> Before(IReadOnlyList<string> paths, string? turn = null) {
        turn ??= Turn;
        var real = new List<string>();
        foreach (string path in paths) {
            string p = Checked(path, write: true);
            if (path.AsSpan().ContainsAny('*', '?') || IsDir(p)) throw new ToolError(Lang.Of($"{path} 不是文件，要写明会改哪几个文件",
                $"{path} is not a file; say exactly which files will be changed"));
            real.Add(p);
        }
        foreach (string p in real)
            while (true)
                try {
                    using (Alone()) Keep(p, turn);
                    break;
                } catch (TooBig e) {
                    WithoutBackup(e);
                }
        return real;
    }

    /// <summary>The command ended.</summary>
    /// <param name="turn">The one given to Before(), as another may have begun since.</param>
    public virtual void After(IReadOnlyList<string> paths, string? turn = null) {
        foreach (string path in paths) {
            string p;
            try {
                p = Resolve(path).Real;
            } catch (ToolError) {   // Before() did not take it either
                continue;
            }
            using (Alone()) Done(p, turn ?? Turn);
        }
    }

    /// <summary>Takes back the latest change of a file that was not taken back yet.</summary>
    public virtual string Restore(string path) {
        string p = Checked(path, write: true), key = PyPath.NormCase(p);
        if (backup?.Changes().FindLast(c => PyPath.NormCase(c.Path) == key && c.State == "changed") is not { } last) throw new ToolError(Lang.Of($"{path} 没有能撤回的改动",
            $"{path} has no change that can be reverted"));
        Outcome got;
        using (Alone()) got = backup.Restore(last.Id);
        if (got.Touched) {
            string lines = string.Join('\n', backup.Diff(last.Id, true).Select(x => x.Op switch { "add" => "+ ", "del" => "- ", _ => "  " } + x.Text));
            int ticks = 0, most = 0;
            foreach (char c in lines) most = Math.Max(most, ticks = c == '`' ? ticks + 1 : 0);
            string fence = new('`', Math.Max(3, 1 + most));
            if (Ask is null || Ask("action", Lang.Of("这个文件后来又改过，仍要撤回吗？",
                "This file was changed again later. Revert anyway?"), p, Lang.Of($"撤回会连后来的改动一起去掉，之后还能恢复。后来的改动：\n\n{fence}diff\n{lines}\n{fence}",
                    $"Reverting also removes the later changes. They can be brought back afterwards. The later changes:\n\n{fence}diff\n{lines}\n{fence}")) == Answer.No)
                throw new ToolError(Lang.Of($"没有撤回：{path} 在助手改过之后又有别的改动，用户没有同意去掉它们",
                    $"Not reverted: {path} has other changes made after the assistant's, and the user did not allow: removing them"));
            Checked(path, write: true);
            using (Alone()) backup.Restore(last.Id, true);
        }
        Seen.TryRemove(key, out _);
        Restored(last.Id);
        return last.Op == "new" && !bin(p) ? Lang.Of("已撤回，这个新建的文件已经删除，没有进回收站", "Reverted; the newly created file was deleted, not moved to the Recycle Bin")
            : last.Op == "new" ? Lang.Of("已撤回，这个新建的文件放进了回收站", "Reverted; the newly created file was moved to the Recycle Bin") : Lang.Of("已恢复到这次改动之前，要再改先重新 read",
            "Put back to how it was before this change; read it again before changing it further");
    }

    // --- commands ---

    /// <summary>The real folder a command is to run in, checked like the command itself.</summary>
    public virtual string Place(string command, string cwd) {
        if (PyText.Strip(command ?? "") == "") throw new ToolError(Lang.Of("command 不能为空", "command must not be empty"));
        if (command!.Contains(@"\\", StringComparison.Ordinal) || command.Replace("://", "").Contains("//", StringComparison.Ordinal)) throw new ToolError(Lang.Of("命令里不允许网络路径",
            "Network paths are not allowed in a command"));
        string d = Checked(cwd, folder: true, use: Lang.Of("在这里运行一条命令", "run a command here"), once: []);
        return IsDir(d) ? d : throw new ToolError(Lang.Of($"{cwd} 不存在或不是目录", $"{cwd} does not exist or is not a folder"));
    }

    /// <summary>type(err).__name__ of what is an OSError there.</summary>
    public static string ErrorName(Exception e) => FileErrors.Missing(e) ? "FileNotFoundError"
        : FileErrors.Denied(e) ? "PermissionError"
        : (e.HResult & 0xffff) switch {
            16 or >= 19 and <= 36 or 65 or 82 or 83 or 108 or 132 or 158 or 167 => "PermissionError",
            80 or 183 => "FileExistsError",
            267 => "NotADirectoryError",
            _ => "OSError",
        };
}
