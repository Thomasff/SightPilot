using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SightPilot.Core;

/// <summary>One thing remembered: a file, or a part of one. A file holds what came with the app or what the user wrote,
/// then each note the model added, ending with 「（模型自记，2026-12-20）」 or "(noted by the model, 2026-12-20)", whichever language it had then. Once the user
/// changed one it is theirs, and says so in that place: the model may replace its own.</summary>
/// <param name="Text">Without the model's signature.</param>
/// <param name="Date">Of the model's note, also once the user changed it.</param>
/// <param name="Start">Where the text starts in the file; it ends at TextEnd, and the entry with its signature at End.</param>
public record Entry(string Id, string Path, string From, string Text, string? Date, int Start, int TextEnd, int End) {
    public const string Shipped = "preinstalled", Self = "self", User = "user";

    /// <summary>The first line, which is all the model sees until it reads the file.</summary>
    public string Title => TitleOf(Text);

    public static string TitleOf(string text) =>
        text.Split('\n').Select(l => l.Trim().TrimStart('#', '-', '*').Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
}

public static partial class EntryText {
    [GeneratedRegex(@"[ \t]*(\r?\n)?[ \t]*(?:（(?:模型自记|用户改过)|\((?:noted by the model|changed by the user))[，,] ?(\d{4}-\d{2}-\d{2})[）)][ \t]*(\r?\n|\z)")]
    private static partial Regex Signature();

    static readonly (string From, string To)[] Changed = [("模型自记", "用户改过"), ("noted by the model", "changed by the user")];

    /// <summary>The parts of a file.</summary>
    /// <param name="shipped">The original, if the file came with the app.</param>
    /// <param name="known">Fingerprints of what may stand in its place: see <see cref="BaseEnd"/>.</param>
    public static List<Entry> Of(Source file, string? shipped = null, params string?[] known) {
        var found = new List<Entry>();
        string text = file.Text;
        void Add(string from, int start, int textEnd, int end, string? date = null) {
            while (start < textEnd && char.IsWhiteSpace(text[start])) start++;
            while (textEnd > start && char.IsWhiteSpace(text[textEnd - 1])) textEnd--;
            if (start == textEnd) return;
            string own = text[start..textEnd].Replace("\r\n", "\n");
            string id = $"{file.Path}#{Hash(own)}";
            int twin = found.Count(e => e.Text == own);
            found.Add(new(twin > 0 ? $"{id}~{twin}" : id, file.Path, from, own, date, start, textEnd, end));
        }
        if (file.Path == MemoryFiles.Prefs) {   // one document, always told in full
            Add(Entry.User, 0, text.Length, text.Length);
            return found;
        }
        int at = shipped is null ? 0 : BaseEnd(text, shipped, known);
        Add(Entry.Shipped, 0, at, at);
        foreach (Match m in Signature().Matches(text, at)) {
            bool theirs = Changed.Any(x => m.Value.Contains(x.To, StringComparison.Ordinal));
            Add(theirs ? Entry.User : Entry.Self, at, m.Index, m.Index + m.Length, m.Groups[2].Value);
            at = m.Index + m.Length;
        }
        Add(Entry.User, at, text.Length, text.Length);
        return found;
    }

    /// <summary>The same for a text however its lines end.</summary>
    public static string Hash(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n").Trim())), 0, 8);

    /// <summary>
    /// Where the part that came with the app ends. Older versions let the model add its notes to these files, and the
    /// user may have edited them, so the end is looked for: first where the text so far has a known fingerprint, the latest
    /// such place as one version may be the start of another; else after the last line that is, or resembles, one of the
    /// original's. 0 if nothing of it is left.
    /// </summary>
    public static int BaseEnd(string text, string shipped, params string?[] known) {
        var signed = Signature().Match(text);
        var ends = new List<int>();   // of each line before the first note's signature
        for (int i = 0; i < text.Length;) {
            int n = text.IndexOf('\n', i);
            i = n < 0 ? text.Length : n + 1;
            if (signed.Success && i > signed.Index + (signed.Groups[1].Success ? signed.Groups[1].Length : 0)) break;
            ends.Add(i);
        }
        var soFar = ends.Select(end => Hash(text[..end])).ToList();
        int whole = known.Select(hash => soFar.IndexOf(hash!)).DefaultIfEmpty(-1).Max();
        if (whole >= 0) return ends[whole];
        string Line(int i) => text[(i == 0 ? 0 : ends[i - 1])..ends[i]].Trim();
        var mine = Enumerable.Range(0, ends.Count).Select(Line).ToList();
        var original = LineDiff.Lines(shipped).Select(l => l.Trim()).ToList();
        var pairs = LineDiff.Matches(original, mine).Where(p => mine[p.B].Length > 0).ToList();
        var (o, last) = pairs.Count > 0 ? pairs[^1] : (-1, -1);
        for (int i = last + 1; i < mine.Count; i++)
            if (original.Skip(o + 1).Any(l => Alike(l, mine[i]) >= 0.5)) last = i;
        return last < 0 ? 0 : ends[last];
    }

    /// <summary>How much two texts share, 0 to 1, by pairs of neighbouring characters.</summary>
    public static double Alike(string a, string b) {
        static HashSet<(char, char)> Pairs(string s) {
            var letters = s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToList();
            return [.. letters.Zip(letters.Skip(1))];
        }
        var (x, y) = (Pairs(a), Pairs(b));
        return x.Count + y.Count == 0 ? 0 : 2.0 * x.Count(y.Contains) / (x.Count + y.Count);
    }

    /// <summary>The file with some of its entries replaced, or dropped where the text is null. Everything else stays to
    /// the byte. Null when nothing is left.</summary>
    public static string? With(Source file, params IEnumerable<(Entry Entry, string? Text)> edits) {
        string text = file.Text;
        foreach (var (e, to) in edits.OrderByDescending(x => x.Entry.Start))
            text = to is null ? text.Remove(e.Start, e.End - e.Start) : text[..e.Start] + MemoryFiles.Fit(to.Trim(), file.Text)
                + (e.From == Entry.Self && to.Trim() != e.Text ? Changed.Aggregate(text[e.TextEnd..e.End], (s, x) => s.Replace(x.From, x.To)) : text[e.TextEnd..e.End]) + text[e.End..];
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>The file with a text added at its end.</summary>
    public static string Plus(Source file, string more) {
        string gap = file.Text.Length == 0 || file.Text.EndsWith('\n') ? "" : "\n";
        return file.Text + MemoryFiles.Fit(gap + more.Trim() + "\n", file.Text);
    }
}
