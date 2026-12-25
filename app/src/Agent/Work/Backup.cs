using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Agent.Work;

/// <summary>A change that came to something. Op: "new", "changed" or "deleted". State: "changed" or "restored". At: milliseconds since 1970.</summary>
public record Change(string Id, string Path, string Op, string State, string Turn, string By, long At);

/// <summary>A line of a difference. Op: "add", "del" or "same".</summary>
public record DiffRow(string Op, string Text);

/// <summary>Where a change stands after taking it back or putting it there again. Touched: the file is not what it should
/// have been, so nothing was done.</summary>
public record Outcome(string State, bool Touched);

/// <summary>
/// What files were before the assistant changed them, so that a change can be taken back and put there again.
/// One Backup per conversation, used by everyone who works for it.
/// The folder holds every content once, named by its hash, and index.json, the changes in order. A content is on the disk
/// before the index names it, and the index before a file is touched, so a crash at any point loses nothing.
/// </summary>
public partial class Backup {
    public const int Context = 3;        // lines around a difference
    public const int DiffRows = 400;     // of a difference shown
    public const int DiffLines = 5000;   // with more lines than this between the first and the last difference they are not matched up
    const string Unknown = "?";          // as a hash: the program ended before it could note what the file became

    static readonly UTF8Encoding Strict = new(false, true);

    /// <summary>Held by the tools too, from the check of a file to its saving.</summary>
    public object Lock { get; } = new();
    public string Folder { get; }

    readonly int days;
    readonly long most;
    readonly Action<string> recycle;
    readonly string index;

    /// <summary>Objects of id, path, turn, by, at, state, old, new, back: the last three are hashes, null where there was no
    /// file. No "new": the change is under way. No "back": it is not taken back.</summary>
    internal JsonArray Items { get; } = [];
    /// <summary>Called before each step that changes the disk, for tests to end the program there.</summary>
    internal Action<string>? Step;

    /// <summary>Only one object may use a folder at a time.</summary>
    /// <param name="folder">Made when first needed.</param>
    /// <param name="recycle">Takes away a file the assistant had made.</param>
    /// <param name="most">Bytes of a file.</param>
    public Backup(string folder, int days = 30, Action<string>? recycle = null, long most = FileText.Big) {
        (Folder, this.days, this.recycle, this.most) = (folder, days, recycle ?? RecycleBin, most);
        index = Path.Combine(folder, "index.json");
        try {
            var all = PyJson.Parse(Strict.GetString(FileText.Bytes(index))) as JsonObject;
            if (all is null || !all.TryGetPropertyValue("items", out var items)) throw new JsonException("no items");
            foreach (var r in items!.AsArray()) Items.Add(r!.DeepClone());
        } catch (Exception e) when (FileErrors.Missing(e)) {
        } catch (Exception e) when (e is DecoderFallbackException or JsonException) {   // put aside, as the originals may still be wanted
            File.Move(index, Path.Combine(folder, $"index.bad-{(DateTime.UtcNow - DateTime.UnixEpoch).Ticks}00.json"), true);
        }
        Settle();
    }

    IEnumerable<JsonObject> Rows => Items.Select(r => r!.AsObject());

    /// <summary>r[key]: with null for a key that is missing, a spoilt index would have a file taken away.</summary>
    static string? S(JsonObject r, string key) => r.TryGetPropertyValue(key, out var v) ? (string?)v : throw new KeyNotFoundException(key);

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>What was under way when the program ended: either nothing happened yet, or something did that was not noted.</summary>
    void Settle() {
        foreach (var r in Rows.Where(r => !r.ContainsKey("new")).ToList()) {
            string? now;
            try {
                now = Sum(S(r, "path")!);
            } catch (Exception e) when (FileErrors.Any(e)) {
                now = Unknown;
            }
            if (now == S(r, "old")) Items.Remove(r);
            else r["new"] = now is null ? null : Unknown;
        }
    }

    // --- around a change ---

    /// <summary>Before a change. Only the first in a turn is kept, unless someone else changed the file in between: taking back
    /// must not take theirs along. TooBig if it is too big for that; the file must not be changed if this fails.</summary>
    public void Keep(string turn, string path, string by = "") {
        lock (Lock) {
            long size = PyPath.IsFile(path) ? Size(path) : 0;
            if (size > most) throw new TooBig(path, size);
            var last = Last(path);
            if (last is not null && (S(last, "turn"), S(last, "by"), S(last, "state")) == (turn, by, "changed")
                && (!last.ContainsKey("new") || S(last, "new") == Sum(path))) return;
            string? old = Store(path);
            long now = Now;
            // Never used again, even after all of them were dropped: old entries of the conversation still name theirs.
            long number = Rows.Select(r => long.Parse(S(r, "id")![1..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture) + 1).Append(now).Max();
            Items.Add(new JsonObject {
                ["id"] = $"f{number:x}", ["path"] = path, ["turn"] = turn, ["by"] = by, ["at"] = now, ["state"] = "changed", ["old"] = old,
            });
            try {
                Write();
            } catch {
                Items.RemoveAt(Items.Count - 1);
                throw;
            }
        }
    }

    /// <summary>After every change, and also if it did not come to one.</summary>
    public void Done(string turn, string path, string? by = null) {
        lock (Lock) {
            var r = Last(path, r => S(r, "turn") == turn && (by is null || by == S(r, "by")) && S(r, "state") == "changed");
            if (r is null) return;
            try {
                r["new"] = Sum(path);
                if (r["new"] is not null && (!PyPath.IsFile(path) || Size(path) <= most)) r["new"] = Store(path);   // to tell later what the user changed since
            } catch (Exception e) when (FileErrors.Any(e)) {
                r["new"] = Unknown;
            }
            r["at"] = Now;
            Write();
        }
    }

    // --- what was changed ---

    /// <summary>Oldest first, without those that came to nothing.</summary>
    public List<Change> Changes(string? turn = null, string? by = null) {
        lock (Lock)
            return [.. Rows.Where(r => r.ContainsKey("new") && S(r, "new") != S(r, "old") && (turn is null || turn == S(r, "turn")) && (by is null || by == S(r, "by")))
                .Select(r => new Change(S(r, "id")!, S(r, "path")!, S(r, "old") is null ? "new" : S(r, "new") is null ? "deleted" : "changed",
                    S(r, "state")!, S(r, "turn")!, S(r, "by")!, (long)r["at"]!))];
    }

    /// <summary>What the assistant changed, or since: what was changed after that. With some lines around them.</summary>
    public List<DiffRow> Diff(string ident, bool since = false) {
        List<DiffRow> note;
        Content a, b;
        lock (Lock) {
            var r = Get(ident);
            string path = S(r, "path")!;
            string? made = S(r, "new") is null ? null : Blob(S(r, "new")!), old = S(r, "old") is null ? null : Blob(S(r, "old")!);
            bool known = made is null || PyPath.Exists(made);
            note = known ? [] : [new("same", Lang.Of("（没有存下助手改完时的样子，下面是改之前和现在的区别）",
                "(How it was right after the assistant's change was not kept. Below is the difference between before the change and now)"))];
            if (!known) made = path;
            var (from, to) = since && known ? (made, path) : (old, made);
            try {
                (a, b) = (Text(from, most), Text(to, most));
            } catch (ToolError e) {
                return [new("same", Lang.Of($"（{e.Message}）", $"({e.Message})"))];
            } catch (Exception e) when (FileErrors.Any(e)) {
                return [new("same", Lang.Of($"（打不开文件：{FileErrors.Why(e)}）", $"(Can't open the file: {FileErrors.Why(e)})"))];
            }
        }
        return [.. note, .. Compare(a, b)];
    }

    // --- taking back ---

    /// <summary>The file as it was before. Touched: it is not what the assistant left, so without force nothing was done.</summary>
    public Outcome Restore(string ident, bool force = false) {
        lock (Lock) {
            var r = Get(ident);
            if (S(r, "state") == "restored") return new("restored", false);
            string path = Place(r);
            string? now = Sum(path), old = S(r, "old"), made = S(r, "new");
            if (now == old) {   // someone else did it, or the program ended before it was noted
                if (!r.ContainsKey("back")) r["back"] = made is null || PyPath.Exists(Blob(made)) ? made : old;
            } else {
                if (now != made && !force) return new("changed", true);
                string? back = Store(path);
                if (back != now && !force) return new("changed", true);
                r["back"] = back;
                Write();
                try {
                    Bring(path, old);
                } catch {
                    r.Remove("back");
                    throw;
                }
            }
            r["state"] = "restored";
            Write();
            return new("restored", false);
        }
    }

    /// <summary>Puts back what Restore() took away. Touched: the file was changed since, so nothing was done.</summary>
    public Outcome Redo(string ident) {
        lock (Lock) {
            var r = Get(ident);
            if (S(r, "state") == "changed") return new("changed", false);
            string path = Place(r);
            string? now = Sum(path), back = S(r, "back");
            if (now != back) {
                if (now != S(r, "old")) return new("restored", true);
                Bring(path, back);
            }
            // "new" stays what the assistant had made: if the user's own changes came back too, restoring asks again.
            r["state"] = "changed";
            r.Remove("back");
            Write();
            return new("changed", false);
        }
    }

    /// <summary>Drops what is older than days, and the folder once it is empty.</summary>
    public void Prune() {
        lock (Lock) {
            if (!PyPath.IsDir(Folder)) return;
            var since = DateTime.UtcNow.AddDays(-days);
            double oldest = (since - DateTime.UnixEpoch).TotalMilliseconds;
            foreach (var r in Rows.Where(r => (long)r["at"]! < oldest || r.ContainsKey("new") && S(r, "new") == S(r, "old")).ToList()) Items.Remove(r);
            if (Items.Count > 0) Write();
            else File.Delete(index);
            var used = Rows.SelectMany(r => new[] { r["old"], r["new"], r["back"] }).Select(n => (string?)n).ToHashSet();
            var files = new DirectoryInfo(Folder).GetFileSystemInfos()
                .Where(f => !f.Name.Equals("index.json", StringComparison.OrdinalIgnoreCase) && !used.Contains(f.Name)).ToList();
            bool spoilt = files.Any(f => f.Name.StartsWith("index.bad-", StringComparison.Ordinal));   // it is not known what is still wanted
            foreach (var f in files)
                if (!spoilt || f.LastWriteTimeUtc < since) File.Delete(f.FullName);
            if (!Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
        }
    }

    // --- inside ---

    JsonObject Get(string ident) =>
        Rows.FirstOrDefault(r => S(r, "id") == ident && r.ContainsKey("new")) ?? throw new ToolError(Lang.Of("没有这条改动的备份，可能已经过期",
            "There is no backup of this change. It may have expired"));

    JsonObject? Last(string path, Func<JsonObject, bool>? fits = null) {
        string key = PyPath.NormCase(path);
        return Rows.Reverse().FirstOrDefault(r => PyPath.NormCase(S(r, "path")!) == key && (fits is null || fits(r)));
    }

    string Blob(string name) => Path.Combine(Folder, name == Unknown ? "unknown" : name);

    /// <summary>The file, unless its path leads somewhere else by now.</summary>
    static string Place(JsonObject r) {
        string path = S(r, "path")!;
        if (PyPath.NormCase(PyPath.RealPath(path)) != PyPath.NormCase(path)) throw new ToolError(Lang.Of($"{path} 现在指向别的位置，没有动它",
            $"{path} now leads to another place, so it was left alone"));
        return PyPath.IsDir(path) ? throw new ToolError(Lang.Of($"{path} 现在是文件夹，没有动它", $"{path} is now a folder, so it was left alone")) : path;
    }

    /// <summary>Copies a file here and returns its hash, null without a file.</summary>
    string? Store(string path) {
        Step?.Invoke("store");
        if (!PyPath.IsFile(path)) return null;
        Directory.CreateDirectory(Folder);
        string tmp = Path.Combine(Folder, $"~{Guid.NewGuid():n}.tmp"), name;
        var f = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write);
        try {
            using (f)
            using (var src = FileText.Open(path))
            using (var sum = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)) {
                var piece = new byte[1 << 20];
                while (src.Read(piece) is int n and > 0) {
                    sum.AppendData(piece, 0, n);
                    f.Write(piece, 0, n);
                }
                Flush(f);
                name = Convert.ToHexStringLower(sum.GetHashAndReset());
            }
            Move(tmp, Blob(name));
        } catch {
            File.Delete(tmp);
            throw;
        }
        return name;
    }

    /// <summary>Has the file hold a content kept here, or be gone.</summary>
    void Bring(string path, string? name) {
        Step?.Invoke("bring");
        if (name is null) {
            recycle(path);
            return;
        }
        string blob = Blob(name);
        if (Sum(blob) != name) throw new ToolError(Lang.Of("存的备份丢了或坏了，没有动文件", "The backup is lost or damaged, so the file was left alone"));
        Directory.CreateDirectory(PyPath.DirName(path));
        using var src = FileText.Open(blob);
        FileText.Put(path, f => src.CopyTo(f, 1 << 20));
    }

    void Write() {
        Step?.Invoke("write");
        Directory.CreateDirectory(Folder);
        string text = PyJson.Write(new JsonObject { ["version"] = 1, ["items"] = Items.DeepClone() }, indent: 1), tmp = Path.Combine(Folder, "index.tmp");
        byte[] raw;
        try {
            raw = Strict.GetBytes(text.Replace("\n", "\r\n"));   // as Python writes text on Windows
        } catch (EncoderFallbackException e) {   // half a character in a file's name; a ValueError there too
            throw new ToolError($"'utf-8' codec can't encode character '\\u{(int)e.CharUnknown:x4}': surrogates not allowed", e);
        }
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write)) {
            f.Write(raw);
            Flush(f);
        }
        Move(tmp, index);
    }

    /// <summary>All the way to the disk: a move may outlive a power cut that what was moved does not.</summary>
    void Flush(FileStream f) {
        Step?.Invoke("flush");
        f.Flush(true);
    }

    void Move(string tmp, string to) {
        Step?.Invoke("move");
        for (int left = 5; ; left--)
            try {
                File.Move(tmp, to, true);
                return;
            } catch (Exception e) when (left > 0 && FileErrors.Denied(e)) {   // a virus scanner or the indexer looks at it
                Thread.Sleep(50);
            }
    }

    /// <summary>Of the file a link leads to, where .NET would tell of the link itself.</summary>
    static long Size(string path) {
        var f = new FileInfo(path);
        return (f.LinkTarget is null ? f : f.ResolveLinkTarget(true) as FileInfo ?? f).Length;
    }

    /// <summary>The hash of a file, null without one.</summary>
    static string? Sum(string path) {
        try {
            using var f = FileText.Open(path);
            return Convert.ToHexStringLower(SHA256.HashData(f));
        } catch (Exception e) when (FileErrors.Missing(e)) {
            return null;
        }
    }

    // --- differences ---

    /// <summary>The lines, and everything that is not in them, null without a file: the encoding, the line ends, and whether the last line has one.</summary>
    internal record struct Content(string[] Lines, (string Encoding, List<bool> Ends, bool Ended)? Form);

    /// <summary>Nothing where there is no file.</summary>
    internal static Content Text(string? path, long most) {
        if (path is null || !PyPath.ExistsOrThrow(path)) return new([], null);
        if (PyPath.IsFile(path) && Size(path) > most) throw new ToolError(Lang.Of("文件太大，看不了区别", "The file is too big to show the difference"));
        byte[] raw = FileText.Bytes(path);
        string text, encoding;
        try {
            (text, encoding) = FileText.Decode(raw);
        } catch (ToolError) {
            throw new ToolError(Lang.Of("不是文本文件，看不了区别", "Not a text file, so the difference can't be shown"));
        }
        (text, var ends) = FileText.Split(text);
        var lines = text.Split('\n');
        bool ended = lines[^1] == "";
        return new(ended ? lines[..^1] : lines, (encoding, ends, ended));
    }

    static bool SameForm(Content a, Content b) =>
        a.Form is { } x && b.Form is { } y ? x.Encoding == y.Encoding && x.Ended == y.Ended && x.Ends.SequenceEqual(y.Ends) : a.Form is null && b.Form is null;

    internal static List<DiffRow> Compare(Content before, Content after) {
        string[] a = before.Lines, b = after.Lines;
        if (a.AsSpan().SequenceEqual(b)) return SameForm(before, after) ? [] : [new("same", Lang.Of("（文字没有变，只有编码、换行符，或文件是空的还是没有，不一样）",
            "(The text is the same. Only the encoding, the line endings, or whether the file is empty or missing differs)"))];
        int few = Math.Min(a.Length, b.Length), head = 0, tail = 0;
        while (head < few && a[head] == b[head]) head++;
        while (tail < few - head && a[^(1 + tail)] == b[^(1 + tail)]) tail++;
        int i2 = a.Length - tail, j2 = b.Length - tail;
        List<(string Tag, int A1, int A2, int B1, int B2)> blocks = i2 - head + j2 - head > DiffLines ? [("replace", head, i2, head, j2)]
            : [.. new SequenceMatcher<string>(a[head..i2], b[head..j2], false).Opcodes().Select(x => (x.Tag, x.A1 + head, x.A2 + head, x.B1 + head, x.B2 + head))];
        var rows = new List<DiffRow>();
        int shown = 0;   // lines of a dealt with
        void Add(string op, string[] lines, int from, int to) {
            for (int i = from; i < to; i++) rows.Add(new(op, FileText.Clip(lines[i])));
        }
        foreach (var (op, i, iEnd, j, jEnd) in blocks) {
            if (op == "equal") continue;
            int start = Math.Max(shown, i - Context);
            if (rows.Count > 0) {   // what follows the one before, as far as the two do not meet
                int stop = Math.Min(start, shown + Context);
                Add("same", a, shown, stop);
                shown = stop;
            }
            if (start > shown) rows.Add(new("same", "…"));
            Add("same", a, start, i);
            Add("del", a, i, iEnd);
            Add("add", b, j, jEnd);
            shown = iEnd;
            if (rows.Count > DiffRows) return [.. rows.Take(DiffRows), new("same", Lang.Of("…（太多，后面的没有显示）", "... (too much; the rest is not shown)"))];
        }
        Add("same", a, shown, Math.Min(a.Length, shown + Context));
        if (shown + Context < a.Length) rows.Add(new("same", "…"));
        return rows;
    }

    // --- the recycle bin ---

    /// <summary>IOException if it could not be moved there.</summary>
    public static void RecycleBin(string path) => ShellDelete(path, 0x40);   // FOF_ALLOWUNDO

    internal static unsafe void ShellDelete(string path, ushort how) {
        int code;
        ShellOp op;
        fixed (char* source = PyPath.AbsPath(path) + "\0") {   // a list of paths, which a second null ends
            op = new() { Func = 3, Source = source, Flags = (ushort)(how | 0x414) };   // FO_DELETE; no window, question or message
            code = SHFileOperation(&op);
        }
        if (code != 0 || op.Aborted != 0 || PyPath.Exists(path)) throw new IOException(Lang.Of($"没能放进回收站（0x{code:x}）", $"Couldn't be moved to the Recycle Bin (0x{code:x})"));
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct ShellOp {
        public nint Window;
        public uint Func;
        public char* Source, Target;
        public ushort Flags;
        public int Aborted;
        public nint Names;
        public char* Title;
    }

    [LibraryImport("shell32", EntryPoint = "SHFileOperationW")]
    private static unsafe partial int SHFileOperation(ShellOp* op);
}
