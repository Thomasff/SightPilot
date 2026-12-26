using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>What a second look at the file tools and the running of commands found or made sure of.</summary>
[TestClass]
public class ToolsReviewTest {
    /// <summary>A job that is cut short and goes on has new Tools with the same Seen, while the old call may still be at work.</summary>
    [TestMethod] public void SeenByTwoAtATime() {
        using var d = new TempFolder();
        var paths = Enumerable.Range(0, 400).Select(i => d.Put($"root/{i}.txt", "a\n")).ToArray();
        for (int round = 0; round < 20; round++) {
            var first = new Tools([d.At("root")]);
            var next = new Tools([d.At("root")]) { Seen = first.Seen };
            var errors = new ConcurrentBag<Exception>();
            var threads = Enumerable.Range(0, 4).Select(n => new Thread(() => {
                try {
                    for (int i = n; i < paths.Length; i += 4) (n % 2 == 0 ? first : next).Read(paths[i]);
                } catch (Exception e) {
                    errors.Add(e);
                }
            })).ToArray();
            foreach (var t in threads) t.Start();
            foreach (var t in threads) t.Join();
            Assert.AreEqual((null, 400), (errors.FirstOrDefault()?.ToString(), first.Seen.Count));
        }
    }

    /// <summary>The search runs in the core itself: rounds that are all empty must not take its memory until the time is over.</summary>
    [TestMethod] public void EmptyRoundsWithinRounds() {
        string line = new('a', 10000), said = "";
        foreach (string pattern in (string[])["(?:(?:(?:(a)|){9999}){9999}){9999}", "(?:(?:(?:|a){9999}){9999}){9999}b", "(?:(?:(?:(?=(a))|a){9999}){9999}){9999}", @"(?:(?:\b|a){9999}){9999}",
                                               "(?:a(?:b?){9999})*x", "(?:(?:a(?:b?){9999})*)*x", "(?:(?:(?=(a|))(?:a|)){9999}){9999}", "(?:(?=(?:(a))*)a)*x", "(?:(?=((a|b)*))a)*x", "(?:(?:(?:a|){9999}+){9999}+){9999}+b"]) {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.StartNew();
            string got;
            try {
                got = $"{new PyPattern(pattern) { Until = Clock.Now + 2 }.Search(line)}";
            } catch (Exception e) when (e is RegexMatchTimeoutException or OutOfMemoryException) {
                got = e.GetType().Name;
            }
            long took = GC.GetAllocatedBytesForCurrentThread() - before >> 20;
            said += $"{(took > 700 || got == "OutOfMemoryException" ? "TOO MUCH " : "")}{pattern}: {got}, {took} MB, {clock.Elapsed.TotalSeconds:F1} s\n";
        }
        Console.WriteLine(said);
        Assert.IsFalse(said.Contains("TOO MUCH"), said);
    }

    /// <summary>However deep it goes, it is an answer for the model and not the end of the core. The threads are like those of the pool.</summary>
    [TestMethod] public void PatternsWithinPatterns() {
        using var d = new TempFolder();
        d.Put("root/a.txt", "ab😀\n");
        var t = new Tools([d.At("root")]) { SearchS = 5 };
        foreach (var (open, close, before) in ((string, string, string)[])[("(?:", ")", ""), ("(?:b|", ")", ""), ("(?=", ")", ""), ("(?:", ")*", ""), ("(?:", "){1}", "(?<="), ("(?:", ")", "(?<=")])
            for (int n = 200; n < 2000; n += n < 800 ? 3 : 100) {
                string pattern = before + string.Concat(Enumerable.Repeat(open, n)) + "a" + string.Concat(Enumerable.Repeat(close, n)) + (before == "" ? "" : ")");
                string? wrong = null;
                var thread = new Thread(() => {
                    try {
                        t.Search(d.At("root"), pattern, true);
                    } catch (ToolError) {
                    } catch (Exception e) {
                        wrong = $"{before}{open} {n}: {e.GetType().Name}";
                    }
                }, 1536 * 1024);
                thread.Start();
                thread.Join();
                Assert.IsNull(wrong);
            }
    }

    /// <summary>Making it ready is not timed.</summary>
    [TestMethod] public void ALongPatternIsReadySoon() {
        var clock = Stopwatch.StartNew();
        string text = string.Concat(Enumerable.Repeat("abcdefghij", 6000));
        Assert.AreEqual(1, new PyPattern(text) { Until = Clock.Now + 20 }.Search("-" + text));
        Assert.AreEqual(1, PyPattern.Literal(text).Search("-" + text.ToUpperInvariant()));
        Console.WriteLine(clock.Elapsed);
        Assert.IsTrue(clock.Elapsed.TotalSeconds < 5, $"{clock.Elapsed}");
    }

    /// <summary>"x " and "x" are two folders. Asked for the first, Python lists that one, though it cannot open what is in it by name.</summary>
    [TestMethod] public void AFolderWithASpaceAtTheEnd() {
        using var d = new TempFolder();
        string root = d.At("root"), odd = @"\\?\" + PyPath.RealPath(d.Path) + @"\root\x ";
        d.Put("out/secret.txt", "secret");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(odd);
        try {
            File.WriteAllText(odd + @"\real.txt", "real");
            ToolsTest.Junction(d.At("root/x"), d.At("out"));
            var t = new Tools([root]);
            Assert.AreEqual(PyPath.RealPath(root) + @"\x \real.txt", t.List(d.At("root/**/*.txt")));
            Assert.AreEqual("（没有找到）", t.Search(root, "secret"));
        } finally {
            Directory.Delete(d.At("root/x"));
            Directory.Delete(odd, true);
        }
    }

    /// <summary>Checking, backup and saving are one step: no change of one is lost under that of another.</summary>
    [TestMethod] public void SeveralChangeOneFile() {
        using var d = new TempFolder();
        string p = d.Put("root/a.txt", string.Concat(Enumerable.Range(0, 80).Select(i => $"line {i:00}\n")));
        var backup = new Backup(d.At("backup"), recycle: File.Delete);
        object one = new();
        var all = Enumerable.Range(0, 4).Select(n => new Tools([d.At("root")], new() { Backup = backup, Lock = one }) { By = $"a{n}", Turn = $"a{n}.0" }).ToList();
        foreach (var t in all) t.Read(p);   // not meanwhile: for a moment there is no file while it is replaced
        Parallel.For(0, 4, n => {
            for (int i = n; i < 80; i += 4) all[n].Edit(p, $"line {i:00}", $"done {i:00}");
        });
        Assert.AreEqual(string.Concat(Enumerable.Range(0, 80).Select(i => $"done {i:00}\n")), File.ReadAllText(p));
        CollectionAssert.AreEqual((string[])["a.txt"], new DirectoryInfo(d.At("root")).GetFiles().Select(f => f.Name).ToArray());
    }

    sealed class Quiet : IAsk {
        public Answer Allow(string kind, string title, string about, string? detail, string? also, string? yes) => Answer.No;
        public Answer AllowCommand(string command, string cwd, string why) => Answer.Yes;
        public void Checking(bool on) { }
    }

    /// <summary>Words that come while the user is asked about a file the command changes: it does not start, and nothing is left as under way.</summary>
    [TestMethod] public void WordsWhileTheFilesAreKept() {
        using var d = new TempFolder();
        string far = d.Put("out/a.txt", "a");
        Directory.CreateDirectory(d.At("root"));
        using var parse = new Closing(new Parser());
        Loop.Run(async () => {
            bool stopped = false;
            var backup = new Backup(d.At("backup"), recycle: File.Delete);
            var tools = new Tools([d.At("root")], new() { Backup = backup, Ask = (_, _, _, _, _, _) => {
                stopped = true;
                return Answer.Yes;
            } }) { Turn = "7.0" };
            var runs = new Runs();
            var shell = new Shell(runs, new Reviewer(parse.Parser.Parse, tools.Ok, tools.ShownRoots, [], Array.Empty<(string, Func<JsonArray, CancellationToken, Task<string?>>)>()), "k", () => false);
            var c = new CommandRunner("", 4000, tools, shell, new Quiet(), [], () => "");
            var (ok, note, _) = await c.Run(new() { ["command"] = "Write-Output 1", ["cwd"] = d.At("root"), ["changes"] = new JsonArray(far) }, [], _ => Task.FromResult(true), () => stopped);
            Assert.AreEqual((false, "没有执行：用户刚说了话或停止了任务", 0, 0), (ok, note, runs.All.Count, backup.Changes().Count));
            Assert.IsTrue(backup.Items.All(r => r!.AsObject().ContainsKey("new")));
        });
    }

    sealed class Closing(Parser parser) : IDisposable {
        public Parser Parser => parser;
        public void Dispose() => parser.Close();
    }
}
