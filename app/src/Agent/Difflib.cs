// Based on Lib/difflib.py of CPython 3.12.
// Copyright (c) 2001-2023 Python Software Foundation; All Rights Reserved. License: LICENSE-Python.txt
// Changed: written anew in C#, and only SequenceMatcher, get_close_matches and ndiff.

namespace SightPilot.Agent;

/// <summary>
/// Python's difflib, as of 3.12: how alike two texts are, and what changed between them. The thresholds of the core were
/// measured with exactly these answers, so nothing here is to be improved.
/// </summary>
public class SequenceMatcher<T> where T : notnull {
    readonly T[] a, b;
    readonly Dictionary<T, List<int>> places = [];
    readonly HashSet<T> junk = [];
    List<(int A, int B, int Size)>? blocks;

    /// <param name="autojunk">Whether what makes up more than 1% of a b of 200 or more does not start a match.</param>
    public SequenceMatcher(T[] a, T[] b, bool autojunk = true, Func<T, bool>? isJunk = null) {
        (this.a, this.b) = (a, b);
        for (int i = 0; i < b.Length; i++) {
            if (!places.TryGetValue(b[i], out var at)) places[b[i]] = at = [];
            at.Add(i);
        }
        if (isJunk is not null) {
            junk = [.. places.Keys.Where(isJunk)];
            foreach (var x in junk) places.Remove(x);
        }
        if (autojunk && b.Length >= 200)
            foreach (var x in places.Where(p => p.Value.Count > b.Length / 100 + 1).Select(p => p.Key).ToList()) places.Remove(x);
    }

    bool Same(int i, int j) => EqualityComparer<T>.Default.Equals(a[i], b[j]);

    (int A, int B, int Size) Longest(int alo, int ahi, int blo, int bhi) {
        int besti = alo, bestj = blo, best = 0;
        Dictionary<int, int> lengths = [];
        for (int i = alo; i < ahi; i++) {
            Dictionary<int, int> next = [];
            if (places.TryGetValue(a[i], out var at))
                foreach (int j in at) {
                    if (j < blo) continue;
                    if (j >= bhi) break;
                    int k = next[j] = lengths.GetValueOrDefault(j - 1) + 1;
                    if (k > best) (besti, bestj, best) = (i - k + 1, j - k + 1, k);
                }
            lengths = next;
        }
        // First over what was left out for being popular, then over junk.
        foreach (bool over in (ReadOnlySpan<bool>)[false, true]) {
            while (besti > alo && bestj > blo && junk.Contains(b[bestj - 1]) == over && Same(besti - 1, bestj - 1)) (besti, bestj, best) = (besti - 1, bestj - 1, best + 1);
            while (besti + best < ahi && bestj + best < bhi && junk.Contains(b[bestj + best]) == over && Same(besti + best, bestj + best)) best++;
        }
        return (besti, bestj, best);
    }

    public List<(int A, int B, int Size)> Blocks() {
        if (blocks is not null) return blocks;
        var found = new List<(int A, int B, int Size)>();
        var left = new Stack<(int, int, int, int)>([(0, a.Length, 0, b.Length)]);
        while (left.TryPop(out var part)) {
            var (alo, ahi, blo, bhi) = part;
            var (i, j, k) = Longest(alo, ahi, blo, bhi);
            if (k == 0) continue;
            found.Add((i, j, k));
            if (alo < i && blo < j) left.Push((alo, i, blo, j));
            if (i + k < ahi && j + k < bhi) left.Push((i + k, ahi, j + k, bhi));
        }
        found.Sort();
        blocks = [];
        var (i1, j1, k1) = (0, 0, 0);
        foreach (var (i, j, k) in found) {
            if (i1 + k1 == i && j1 + k1 == j) {
                k1 += k;
                continue;
            }
            if (k1 > 0) blocks.Add((i1, j1, k1));
            (i1, j1, k1) = (i, j, k);
        }
        if (k1 > 0) blocks.Add((i1, j1, k1));
        blocks.Add((a.Length, b.Length, 0));
        return blocks;
    }

    /// <summary>How to turn a into b: "equal", "replace", "delete" or "insert", with the range in each.</summary>
    public List<(string Tag, int A1, int A2, int B1, int B2)> Opcodes() {
        var codes = new List<(string, int, int, int, int)>();
        int i = 0, j = 0;
        foreach (var (ai, bj, size) in Blocks()) {
            string? tag = i < ai ? j < bj ? "replace" : "delete" : j < bj ? "insert" : null;
            if (tag is not null) codes.Add((tag, i, ai, j, bj));
            (i, j) = (ai + size, bj + size);
            if (size > 0) codes.Add(("equal", ai, i, bj, j));
        }
        return codes;
    }

    double Share(int matches) => a.Length + b.Length is int n and > 0 ? 2.0 * matches / n : 1;

    /// <summary>How alike they are, 0 to 1.</summary>
    public double Ratio() => Share(Blocks().Sum(x => x.Size));

    /// <summary>At least the ratio, and quicker to tell.</summary>
    public double QuickRatio() {
        var left = new Dictionary<T, int>();
        foreach (var x in b) left[x] = left.GetValueOrDefault(x) + 1;
        int matches = 0;
        foreach (var x in a) {
            int n = left.GetValueOrDefault(x);
            left[x] = n - 1;
            if (n > 0) matches++;
        }
        return Share(matches);
    }

    public double RealQuickRatio() => Share(Math.Min(a.Length, b.Length));
}

public static class Difflib {
    /// <summary>How alike two texts are, 0 to 1.</summary>
    public static double Ratio(string a, string b, bool autojunk = true) => new SequenceMatcher<int>(PyText.Chars(a), PyText.Chars(b), autojunk).Ratio();

    /// <summary>The best of those at least this much like the word, most alike first.</summary>
    public static List<string> CloseMatches(string word, IEnumerable<string> possible, int most = 3, double cutoff = 0.6) {
        var b = PyText.Chars(word);
        var found = new List<(double Score, string Text)>();
        foreach (string x in possible) {
            var m = new SequenceMatcher<int>(PyText.Chars(x), b);
            if (m.RealQuickRatio() >= cutoff && m.QuickRatio() >= cutoff && m.Ratio() >= cutoff) found.Add((m.Ratio(), x));
        }
        found.Sort((x, y) => y.Score.CompareTo(x.Score) is int c and not 0 ? c : PyText.Compare(y.Text, x.Text));
        return [.. found.Take(most).Select(x => x.Text)];
    }

    /// <summary>All lines of both, marked "- ", "+ " or "  ", with "? " lines pointing at what differs within a line.</summary>
    public static List<string> Ndiff(IReadOnlyList<string> a, IReadOnlyList<string> b) {
        var diff = new List<string>();
        foreach (var (tag, alo, ahi, blo, bhi) in new SequenceMatcher<string>([.. a], [.. b]).Opcodes()) {
            if (tag == "replace") Replace(diff, a, alo, ahi, b, blo, bhi);
            else if (tag == "insert") Dump(diff, "+ ", b, blo, bhi);
            else Dump(diff, tag == "delete" ? "- " : "  ", a, alo, ahi);
        }
        return diff;
    }

    static void Dump(List<string> diff, string mark, IReadOnlyList<string> lines, int from, int to) {
        for (int i = from; i < to; i++) diff.Add(mark + lines[i]);
    }

    static bool Blank(int c) => c is ' ' or '\t';

    /// <summary>Finds the two lines most alike and goes on from there on both sides.</summary>
    static void Replace(List<string> diff, IReadOnlyList<string> a, int alo, int ahi, IReadOnlyList<string> b, int blo, int bhi) {
        if (alo >= ahi || blo >= bhi) {
            Dump(diff, "- ", a, alo, ahi);
            Dump(diff, "+ ", b, blo, bhi);
            return;
        }
        double best = 0.74;
        int besti = -1, bestj = -1;
        (int I, int J)? same = null;
        var old = Enumerable.Range(alo, ahi - alo).Select(i => PyText.Chars(a[i])).ToList();
        for (int j = blo; j < bhi; j++) {
            var line = PyText.Chars(b[j]);
            for (int i = alo; i < ahi; i++) {
                if (a[i] == b[j]) {
                    same ??= (i, j);
                    continue;
                }
                var m = new SequenceMatcher<int>(old[i - alo], line, isJunk: Blank);
                if (m.RealQuickRatio() > best && m.QuickRatio() > best && m.Ratio() > best) (best, besti, bestj) = (m.Ratio(), i, j);
            }
        }
        bool alike = best >= 0.75;
        if (!alike) {
            if (same is null) {
                if (bhi - blo < ahi - alo) {
                    Dump(diff, "+ ", b, blo, bhi);
                    Dump(diff, "- ", a, alo, ahi);
                } else {
                    Dump(diff, "- ", a, alo, ahi);
                    Dump(diff, "+ ", b, blo, bhi);
                }
                return;
            }
            (besti, bestj) = same.Value;
        }
        Replace(diff, a, alo, besti, b, blo, bestj);
        if (alike) Within(diff, a[besti], b[bestj]);
        else diff.Add("  " + a[besti]);
        Replace(diff, a, besti + 1, ahi, b, bestj + 1, bhi);
    }

    static void Within(List<string> diff, string a, string b) {
        int[] from = PyText.Chars(a), to = PyText.Chars(b);
        string atags = "", btags = "";
        foreach (var (tag, a1, a2, b1, b2) in new SequenceMatcher<int>(from, to, isJunk: Blank).Opcodes()) {
            atags += new string(tag switch { "replace" => '^', "delete" => '-', _ => ' ' }, a2 - a1);
            btags += new string(tag switch { "replace" => '^', "insert" => '+', _ => ' ' }, b2 - b1);
        }
        diff.Add("- " + a);
        if (Pointers(from, atags) is { Length: > 0 } x) diff.Add($"? {x}\n");
        diff.Add("+ " + b);
        if (Pointers(to, btags) is { Length: > 0 } y) diff.Add($"? {y}\n");
    }

    static string Pointers(int[] line, string tags) =>
        PyText.RightStrip(string.Concat(line.Zip(tags, (c, t) => t == ' ' && c <= char.MaxValue && PyText.IsSpace((char)c) ? (char)c : t)));
}
