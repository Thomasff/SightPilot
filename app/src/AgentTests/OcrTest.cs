using SightPilot.Agent;
using SightPilot.Agent.Desktop;

namespace SightPilot.AgentTests;

/// <summary>The steps around the models that read text. That lines are read is in PixelsTest; how well, was compared with RapidOCR
/// on 24 pages, see docs/installer.md.</summary>
[TestClass]
public class OcrTest {
    static string Areas(params string[] rows) => string.Join(' ', Ocr.Areas(string.Concat(rows).Select(c => c == '#').ToArray(), rows[0].Length, rows.Length)
        .OrderBy(a => a.L).ThenBy(a => a.T).Select(a => $"{a.L},{a.T}-{a.R},{a.B}"));

    [TestMethod] public void WhatHangsTogether() {
        Assert.AreEqual("", Areas("...", "..."));
        Assert.AreEqual("0,0-2,1", Areas("###", "###"));
        Assert.AreEqual("0,0-3,3", Areas("#...", ".#..", "..#.", "...#"));      // over corners
        Assert.AreEqual("0,0-4,2", Areas("#...#", "#...#", "#####"));           // two that turn out to be one
        Assert.AreEqual("0,0-4,2", Areas("#.#.#", "#.#.#", "#####"));
        Assert.AreEqual("0,0-0,1 2,0-2,1 4,1-4,1", Areas("#.#..", "#.#.#"));
        Assert.AreEqual("0,0-6,4 3,2-3,2", Areas("#######", "#.....#", "#..#..#", "#.....#", "#######"));   // one inside another
    }

    /// <summary>The same as filling, whatever the picture.</summary>
    [TestMethod] public void LikeFillingThem() {
        var random = new Random(1);
        for (int n = 0; n < 300; n++) {
            int w = random.Next(1, 24), h = random.Next(1, 16);
            double share = random.NextDouble();
            bool[] lit = [.. Enumerable.Range(0, w * h).Select(_ => random.NextDouble() < share)];
            var wanted = new List<(int, int, int, int)>();
            var left = lit.ToArray();
            for (int start = 0; start < left.Length; start++) {
                if (!left[start]) continue;
                var (l, t, r, b) = (w, h, 0, 0);
                var todo = new Stack<int>([start]);
                left[start] = false;
                while (todo.TryPop(out int at)) {
                    var (x, y) = (at % w, at / w);
                    (l, t, r, b) = (Math.Min(l, x), Math.Min(t, y), Math.Max(r, x), Math.Max(b, y));
                    for (int ny = Math.Max(0, y - 1); ny <= Math.Min(h - 1, y + 1); ny++)
                        for (int nx = Math.Max(0, x - 1); nx <= Math.Min(w - 1, x + 1); nx++)
                            if (left[ny * w + nx]) {
                                left[ny * w + nx] = false;
                                todo.Push(ny * w + nx);
                            }
                }
                wanted.Add((l, t, r, b));
            }
            CollectionAssert.AreEquivalent(wanted, Ocr.Areas(lit, w, h), $"{w}x{h}");
        }
    }

    [TestMethod] public void InReadingOrder() {
        static int[] At(int x, int y) => [x, y, x + 5, y + 5];
        var got = Ocr.Ordered([At(50, 104), At(0, 30), At(90, 21), At(10, 100), At(20, 12)]);
        Assert.AreEqual("0,30 20,12 90,21 10,100 50,104", string.Join(' ', got.Select(b => $"{b[0]},{b[1]}")));   // each less than 10 below the one before
    }

    static Ocr.Image Numbered(int w, int h) => new(w, h, [.. Enumerable.Range(0, w * h).SelectMany(i => new[] { (byte)i, (byte)(100 + i), (byte)(200 + i) })]);
    static string Blue(Ocr.Image i) => string.Join('/', Enumerable.Range(0, i.Height).Select(y => string.Join(' ', Enumerable.Range(0, i.Width).Select(x => i.Row(y)[x * 3]))));

    [TestMethod] public void CutOut() {
        var img = Numbered(4, 4);   // 0 1 2 3/4 5 6 7/8 9 10 11/12 13 14 15
        Assert.AreEqual("5 6/9 10", Blue(Ocr.Cut(img, [1, 1, 3, 3])));
        Assert.AreEqual("2 6 10/1 5 9", Blue(Ocr.Cut(img, [1, 0, 3, 3])));   // a high one is laid down
    }

    [TestMethod] public void OtherSizes() {
        var img = new Ocr.Image(2, 1, [0, 10, 20, 100, 110, 120]);
        Assert.AreEqual("0 25 75 100", Blue(Ocr.Resize(img, 4, 1)));
        Assert.AreEqual("50", Blue(Ocr.Resize(img, 1, 1)));
        Assert.AreEqual("0 100/0 100", Blue(Ocr.Resize(img, 2, 2)));
        Assert.AreSame(img, Ocr.Resize(img, 2, 1));
    }

    [TestMethod] public void WhatIsReadInOddPictures() {
        if (!File.Exists(Path.Combine(Shipped.Models, Ocr.Finder))) Assert.Inconclusive("run app/parts.ps1 first");
        using var ocr = new Ocr(Shipped.Models);
        foreach (var (w, h) in new[] { (1, 1), (3, 2), (10, 300), (3000, 4), (2500, 40), (33, 31) }) Assert.AreEqual(0, ocr.Lines(new(w, h)).Count, $"{w}x{h}");
    }
}
