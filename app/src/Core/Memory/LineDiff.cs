using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>What changed between two texts, by line.</summary>
public static class LineDiff {
    const int Around = 3;   // unchanged lines kept beside a change

    public static string[] Lines(string text) => text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');

    /// <summary>The longest run of pairs that are equal in both, in order.</summary>
    public static List<(int A, int B)> Matches<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) {
        var same = EqualityComparer<T>.Default;
        var best = new int[a.Count + 1, b.Count + 1];
        for (int i = a.Count - 1; i >= 0; i--)
            for (int j = b.Count - 1; j >= 0; j--)
                best[i, j] = same.Equals(a[i], b[j]) ? best[i + 1, j + 1] + 1 : Math.Max(best[i + 1, j], best[i, j + 1]);
        var pairs = new List<(int, int)>();
        for (int i = 0, j = 0; i < a.Count && j < b.Count;) {
            if (same.Equals(a[i], b[j])) pairs.Add((i++, j++));
            else if (best[i + 1, j] >= best[i, j + 1]) i++;
            else j++;
        }
        return pairs;
    }

    /// <summary>DiffLine[] of protocol.ts. A null text is a missing file. Long unchanged stretches are cut out.</summary>
    public static JsonArray Between(string? before, string? after) {
        string[] a = before is null ? [] : Lines(before), b = after is null ? [] : Lines(after);
        var all = new List<(string Op, string Text)>();
        int i = 0, j = 0;
        foreach (var (x, y) in Matches(a, b).Append((a.Length, b.Length))) {
            while (i < x) all.Add(("del", a[i++]));
            while (j < y) all.Add(("add", b[j++]));
            if (x < a.Length) all.Add(("same", a[i++]));
            j = Math.Min(y + 1, b.Length);
        }
        var near = new bool[all.Count];
        for (int k = 0; k < all.Count; k++)
            if (all[k].Op != "same")
                for (int n = Math.Max(0, k - Around); n <= Math.Min(all.Count - 1, k + Around); n++) near[n] = true;
        var lines = new JsonArray();
        for (int k = 0; k < all.Count; k++) {
            if (near[k]) lines.Add(new JsonObject { ["op"] = all[k].Op, ["text"] = all[k].Text });
            else if (k == 0 || near[k - 1]) lines.Add(new JsonObject { ["op"] = "same", ["text"] = "…" });
        }
        return lines;
    }
}
