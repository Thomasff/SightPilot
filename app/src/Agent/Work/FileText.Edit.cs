using System.Text;

namespace SightPilot.Agent.Work;

/// <summary>Changing a text and saving it, with everything that is not touched as it was: the other half of the helpers of tools.py.</summary>
public static partial class FileText {
    const int CarryMost = 4_000_000, Near = 1000;
    const int LongPath = 260;   // Python opens nothing from here on, see Reviewer

    /// <summary>The text with \n line ends, its encoding, and the line ends as in Split.</summary>
    internal static (string Text, string Encoding, List<bool> Ends) Lines(string path) {
        var (raw, encoding) = Decode(Bytes(path));
        var (text, ends) = Split(raw);
        return (text, encoding, ends);
    }

    internal static string Join(string text, List<bool> ends) {
        if (!ends.Contains(true)) return text;
        var to = new StringBuilder(text.Length + ends.Count);
        int line = 0;
        foreach (char c in text) to.Append(c == '\n' && ends[line++] ? "\r\n" : $"{c}");
        return to.ToString();
    }

    internal static int Count(string text, char c) => text.AsSpan().Count(c);

    /// <summary>Line ends for new, which takes the place of old: a line that stays keeps its own, others are like those around.</summary>
    internal static List<bool> Carry(string old, string @new, List<bool> ends, bool usual) {
        int n = Count(@new, '\n');
        if (!ends.Contains(true) || !ends.Contains(false)) return [.. Enumerable.Repeat(ends.Count > 0 ? ends[0] : usual, n)];
        string[] a = old.Split('\n'), b = @new.Split('\n');
        var got = new bool?[n];
        int few = Math.Min(a.Length, b.Length), head = 0, tail = 0;
        while (head < few && a[head] == b[head]) head++;
        while (tail < few - head && a[^(1 + tail)] == b[^(1 + tail)]) tail++;
        void Pair(int i, int j) {
            if (i < ends.Count && j < n) got[j] = ends[i];
        }
        for (int i = 0; i < head; i++) Pair(i, i);
        for (int i = 1; i <= tail; i++) Pair(a.Length - i, b.Length - i);
        string[] from = a[head..^tail], to = b[head..^tail];
        if ((long)from.Length * to.Length < CarryMost) {   // comparing takes time with the square of the length
            foreach (var (_, i, i2, j, j2) in new SequenceMatcher<string>(from, to, false).Opcodes())
                for (int k = 0; k < Math.Min(i2 - i, j2 - j); k++) Pair(head + i + k, head + j + k);
        } else {
            var where = new Dictionary<string, List<int>>();
            for (int i = 0; i < from.Length; i++) {
                if (!where.TryGetValue(from[i], out var same)) where[from[i]] = same = [];
                same.Add(i);
            }
            int at = 0;
            for (int j = 0; j < to.Length; j++) {   // the next one that is the same, unless that is far off
                if (!where.TryGetValue(to[j], out var same)) continue;
                int k = same.BinarySearch(at);
                if (k < 0) k = ~k;
                if (k >= same.Count || same[k] - at >= Near) continue;
                Pair(head + same[k], head + j);
                at = same[k] + 1;
            }
        }
        var all = new List<bool>(n);
        for (int j = 0; j < n; j++) all.Add(got[j] ?? (j > 0 ? all[j - 1] : usual));
        return all;
    }

    /// <summary>Every old by new, with the line ends of all the rest as they were.</summary>
    internal static (string Text, List<bool> Ends) Replace(string text, List<bool> ends, string old, string @new) {
        var parts = new StringBuilder();
        var all = new List<bool>();
        int at = 0, line = 0, k = Count(old, '\n');
        for (int i; (i = text.IndexOf(old, at, StringComparison.Ordinal)) >= 0; at = i + old.Length) {
            parts.Append(text, at, i - at).Append(@new);
            int n = text.AsSpan(at, i - at).Count('\n');
            all.AddRange(ends[line..(line + n)]);
            line += n;
            bool near = line > 0 ? ends[line - 1] : ends.Count > 0 && ends[0];
            all.AddRange(Carry(old, @new, ends[line..(line + k)], near));
            line += k;
        }
        return (parts.Append(text, at, text.Length - at).ToString(), [.. all, .. ends[line..]]);
    }

    /// <summary>Whether half of a surrogate pair stands alone in it. Python never finds such a text in a file; .NET would find it
    /// within a character.</summary>
    internal static bool Broken(string text) {
        for (int i = 0; i < text.Length; i++) {
            if (!char.IsSurrogate(text[i])) continue;
            if (i + 1 >= text.Length || !char.IsSurrogatePair(text[i], text[i + 1])) return true;
            i++;
        }
        return false;
    }

    /// <summary>The lines of a change with three before and after, numbered; of a long one the ends. at, length: in units.</summary>
    internal static string Around(string text, int at, int length) {
        string[] lines = text.Split('\n');
        if (lines[^1] == "") lines = lines[..^1];
        int first = text.AsSpan(0, at).Count('\n'), last = first + text.AsSpan(at, length).Count('\n');
        int col = PyText.Len(text[(text.AsSpan(0, at).LastIndexOf('\n') + 1)..at]);
        var rows = new List<string>();
        for (int i = Math.Max(0, first - 3); i < Math.Min(lines.Length, last + 4); i++) rows.Add($"{i + 1}| {Clip(lines[i], i == first ? col : 0)}");
        return string.Join('\n', rows.Count <= 20 ? rows : [.. rows[..10], "…", .. rows[^10..]]);
    }

    /// <summary>The passage most like the one that was not found, for the model to copy.</summary>
    internal static string Closest(string text, string old) {
        string[] want = old.Split('\n'), lines = text.Split('\n');
        int k = Enumerable.Range(0, want.Length).MaxBy(i => PyText.Len(PyText.Strip(want[i])));   // the line that says most
        string line = PyText.Strip(want[k]);
        if (line == "" || PyText.Len(want[k]) > 1000 || PyText.Len(text) > 2_000_000) return "";
        var near = Difflib.CloseMatches(line, lines.Where(s => PyText.Len(s) <= 1000).Select(PyText.Strip).Where(s => s != "").Distinct(), 1, 0.6);
        if (near.Count == 0) return "";
        int a = Math.Max(0, Array.FindIndex(lines, s => PyText.Strip(s) == near[0]) - k);
        var rows = new List<string>();
        for (int j = a; j < Math.Min(lines.Length, a + Math.Min(want.Length, 20)); j++) rows.Add($"{j + 1}| {Clip(lines[j])}");
        return Lang.Of("。最像的是：\n", ". The closest passage is:\n") + string.Join('\n', rows);
    }

    internal static byte[] Encode(string text, string encoding) {
        byte[] bom = Boms.FirstOrDefault(b => b.Name == encoding).Bom ?? [];
        if (Unassigned(encoding, text)) throw new EncoderFallbackException();
        return [.. bom, .. Codec(encoding).GetBytes(text)];
    }

    static bool Fits(string c, string encoding) {
        try {
            Encode(c, encoding);
            return true;
        } catch (EncoderFallbackException) {
            return false;
        }
    }

    /// <summary>Either all of it is written or the file stays as it was. text: with the line ends it is to have.</summary>
    internal static void Save(string path, string text, string encoding) {
        byte[] raw;
        try {
            raw = Encode(text, encoding);
        } catch (EncoderFallbackException e) {
            string bad = string.Concat(PyText.Chars(text).Distinct().Select(c => c is >= 0xd800 and < 0xe000 ? $"{(char)c}" : char.ConvertFromUtf32(c)).Where(c => !Fits(c, encoding)).Take(10));
            if (encoding.StartsWith("utf", StringComparison.Ordinal))
                throw new ToolError(Lang.Of($"没有写入，文件没有变：内容里有无效字符 '{string.Concat(bad.Select(c => $"\\u{(int)c:x4}"))}'",
                    $"Not written, the file is unchanged: the content has invalid characters '{string.Concat(bad.Select(c => $"\\u{(int)c:x4}"))}'"), e);
            string name = encoding == "cp936" ? "GBK" : encoding;
            throw new ToolError(Lang.Of($"没有写入，文件没有变：它是 {name} 编码，写不了“{bad}”。换掉这些字，或问用户要不要把文件转成 UTF-8",
                $"Not written, the file is unchanged: its encoding is {name}, which cannot hold “{bad}”. Replace these characters, or ask the user whether to convert the file to UTF-8"), e);
        }
        if (path.Contains('\0')) throw new ToolError("replace: embedded null character in dst");
        // As Python, whose name for the new file is as long: Windows would take it, but without the attributes of the old one.
        if (path.Length >= LongPath || PyPath.DirName(path).Length + 14 >= LongPath) throw new PathTooLongException();
        Put(path, f => f.Write(raw));
    }
}
