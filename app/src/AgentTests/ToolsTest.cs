using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>experiments/tools/test_tools.py, without what is about Tools.run.</summary>
[TestClass]
public class ToolsTest {
    static readonly UTF8Encoding Utf8 = new(false);

    internal static void Junction(string link, string to) {
        if (Child.Run(["cmd.exe", "/c", "mklink", "/J", link, to]) != 0) Assert.Inconclusive("cannot make a junction here");
    }

    static ToolError Refused(string pattern, Action act) {
        var e = Assert.ThrowsException<ToolError>(act, pattern);
        StringAssert.Matches(e.Message, new Regex(pattern));
        return e;
    }

    static void Fails(Action act) {
        try {
            act();
        } catch (Exception e) when (FileErrors.Any(e)) {
            return;
        }
        Assert.Fail("no error");
    }

    static void Has(string part, string text) => StringAssert.Contains(text, part);
    static void HasNot(string part, string text) => Assert.IsFalse(text.Contains(part), text);
    static AskUser Never => (_, title, about, _, _, _) => throw new InvalidOperationException($"asked: {title} {about}");

    /// <summary>A trusted folder with rules in it, and one outside.</summary>
    sealed class Place : IDisposable {
        readonly TempFolder tmp = new();
        public string Root => tmp.At("trusted");
        public string Out => tmp.At("outside");
        public string Third => tmp.At("third");
        public readonly Tools T;

        public Place() {
            Directory.CreateDirectory(At("rules"));
            Directory.CreateDirectory(Out);
            T = new([Root], new() { Protected = [At("rules")] });
        }

        public string At(string name) => Path.Combine(Root, name.Replace('/', '\\'));
        public string Far(string name) => Path.Combine(Out, name.Replace('/', '\\'));
        public string Put(string name, byte[] data) => tmp.Put("trusted/" + name, data);
        public string Put(string name, string text = "") => Put(name, Utf8.GetBytes(text));
        public string PutFar(string name, string text) => tmp.Put("outside/" + name, text);

        public List<(string Kind, string Title, string About, string? Detail, string? Also, string? Yes)> Asked = [];
        public List<string> Trusted = [];

        /// <summary>Tools that ask, and what they asked.</summary>
        public (Tools T, Granted Granted) Asking(Answer[] answers, string[]? closed = null, string[]? readable = null) {
            (Asked, Trusted) = ([], []);
            var (left, asked) = (new Queue<Answer>(answers), Asked);
            var granted = new Granted(Trusted.Add);
            return (new([Root], new() { Closed = closed ?? [], Readable = readable ?? [], Granted = granted, Ask = (kind, title, about, detail, also, yes) => {
                asked.Add((kind, title, about, detail, also, yes));
                return left.Dequeue();
            } }), granted);
        }

        public void Dispose() => tmp.Dispose();
    }

    static byte[] Bytes(string path) => File.ReadAllBytes(path);
    static string Raw(string path) => Encoding.Latin1.GetString(Bytes(path));
    static string[] Names(string folder) => [.. new DirectoryInfo(folder).EnumerateFileSystemInfos().Select(f => f.Name).Order(StringComparer.Ordinal)];

    [TestMethod] public void ReadNumbersLinesAndPages() {
        using var d = new Place();
        string p = d.Put("a.txt", "one\r\ntwo\r\nthree\r\n");
        Assert.AreEqual("1| one\n2| two\n3| three", d.T.Read(p).Text);
        Assert.AreEqual("2| two\n…（共 3 行，显示到第 2 行，用 start 继续读）", d.T.Read(p, 2, 2).Text);
    }

    [TestMethod] public void EditNeedsAReadAndAUniqueMatch() {
        using var d = new Place();
        string p = d.Put("c.json", "{\r\n  \"port\": 8080,\r\n  \"alt\": 8080\r\n}\r\n");
        Refused("先用 read", () => d.T.Edit(p, "\"port\": 8080", "\"port\": 9000"));
        d.T.Read(p);
        Refused("出现 2 次", () => d.T.Edit(p, "8080", "9000"));
        Refused("没有这段原文", () => d.T.Edit(p, "\"port\": 7000", "x"));
        d.T.Edit(p, "\"port\": 8080", "\"port\": 9000");
        Assert.AreEqual("{\r\n  \"port\": 9000,\r\n  \"alt\": 8080\r\n}\r\n", Raw(p));
        d.T.Edit(p, "\"alt\": 8080", "\"alt\": 1");   // the tool's own write keeps the file usable
    }

    [TestMethod] public void EncodingAndBomAreKept() {
        using var d = new Place();
        string p = d.Put("b.txt", "\ufeff中文\n");
        d.T.Read(p);
        d.T.Edit(p, "中文", "汉字");
        CollectionAssert.AreEqual(Utf8.GetBytes("\ufeff汉字\n"), Bytes(p));
    }

    [TestMethod] public void NamesKeepTheirCase() {
        using var d = new Place();
        d.T.Write(d.At("NewDir/Sub/README.md"), "a");
        CollectionAssert.AreEqual((string[])["NewDir", "rules"], Names(d.Root));
        CollectionAssert.AreEqual((string[])["Sub"], Names(d.At("NewDir")));
        CollectionAssert.AreEqual((string[])["README.md"], Names(d.At("NewDir/Sub")));
        string other = d.At("newdir/SUB/readme.MD");   // the same file, written otherwise
        d.T.Edit(other, "a", "b");
        d.T.Write(other, "c");
        d.T.Write(d.At("newdir/Two.txt"), "x");
        CollectionAssert.AreEqual((string[])["Sub", "Two.txt"], Names(d.At("NewDir")));
        CollectionAssert.AreEqual((string[])["README.md"], Names(d.At("NewDir/Sub")));
        StringAssert.EndsWith(d.T.Place("(Get-Location).Path", d.At("newdir")), @"\NewDir");
        foreach (string bad in (string[])[".GIT/config", "Rules/New.json"]) Refused("已拦截", () => d.T.Write(d.At(bad), "x"));
    }

    [TestMethod] public void ASaveThatFailsLeavesTheFileAlone() {
        if (FileText.Ansi != "cp936") Assert.Inconclusive("Windows is not Chinese");
        using var d = new Place();
        var gbk = Encoding.GetEncoding(936);
        byte[] data = gbk.GetBytes("中文\r\n");
        string p = d.Put("Name.TXT", data);
        d.T.Read(p);
        foreach (Action act in (Action[])[() => d.T.Edit(p, "中文", "好😀"), () => d.T.Write(p, "😀☃😀")]) {
            Refused("GBK 编码，写不了“😀", act);
            CollectionAssert.AreEqual(data, Bytes(p));
        }
        d.T.Edit(p, "中文", "汉字");   // and it may be tried again at once
        CollectionAssert.AreEqual(gbk.GetBytes("汉字\r\n"), Bytes(p));
        Refused("无效字符", () => d.T.Write(d.At("new.txt"), "a\ud800"));
        CollectionAssert.AreEqual((string[])["Name.TXT", "rules"], Names(d.Root));   // nothing left over, and the name as it was
    }

    [TestMethod] public void AFileThatCannotBeReplacedStays() {
        using var d = new Place();
        string p = d.Put("busy.txt", "a\n");
        d.T.Read(p);
        using (FileText.Open(p)) Fails(() => d.T.Edit(p, "a", "b"));   // as an editor that lets nobody else change it
        File.SetAttributes(p, FileAttributes.ReadOnly);
        d.T.Read(p);
        Fails(() => d.T.Edit(p, "a", "b"));
        File.SetAttributes(p, FileAttributes.Normal);
        Assert.AreEqual("a\n", Raw(p));
        CollectionAssert.AreEqual((string[])["busy.txt", "rules"], Names(d.Root));
    }

    [TestMethod] public void SavingKeepsTheAttributes() {
        using var d = new Place();
        string p = d.Put("h.txt", "a\n");
        File.SetAttributes(p, FileAttributes.Hidden);
        d.T.Read(p);
        d.T.Edit(p, "a", "b");
        Assert.AreEqual(("b\n", true), (Raw(p), File.GetAttributes(p).HasFlag(FileAttributes.Hidden)));
    }

    [TestMethod] public void ChangeAfterReadIsRefused() {
        using var d = new Place();
        string p = d.Put("d.txt", "a\n");
        d.T.Read(p);
        Thread.Sleep(20);
        File.WriteAllText(p, "a\nb\n");
        Refused("被改动过", () => d.T.Edit(p, "a", "x", true));
        // What is to be replaced is still there word for word and only once.
        Has("还有别的改动", d.T.Edit(p, "a", "x"));
        Assert.AreEqual("x\nb\n", Raw(p));
        Refused("完整读", () => d.T.Write(p, "new"));   // but the rest was never seen
        d.T.Read(p);
        d.T.Write(p, "a\nb\n");
        Thread.Sleep(20);
        File.WriteAllText(p, "a\nc\n");
        Refused("被改动过", () => d.T.Write(p, "new"));
        Assert.AreEqual("a\nc\n", Raw(p));
    }

    [TestMethod] public void OverwriteNeedsAWholeRead() {
        using var d = new Place();
        string p = d.Put("e.txt", "1\n2\n3\n");
        d.T.Read(p, 1, 1);
        Refused("完整读", () => d.T.Write(p, "new\n"));
        d.T.Read(p);
        d.T.Write(p, "new\n");
        Assert.AreEqual("new\n", Raw(p));
        d.T.Write(d.At("fresh.txt"), "x");   // new files need no read
        d.T.Write(d.At("new/deep/f.txt"), "x");
        Assert.IsTrue(File.Exists(d.At("new/deep/f.txt")));
    }

    [TestMethod] public void PathsOutsideTheRootsAreRefused() {
        using var d = new Place();
        d.PutFar("s.txt", "secret");
        foreach (string bad in (string[])[d.Far("s.txt"), d.Root + @"\..\outside\s.txt", @"\\server\share\a.txt", d.At("a.txt:stream")])
            Assert.ThrowsException<ToolError>(() => d.T.Read(bad), bad);
    }

    [TestMethod] public void JunctionOutOfTheRootIsRefused() {
        using var d = new Place();
        Junction(d.At("link"), d.Out);
        d.PutFar("s.txt", "secret");
        Refused("不在允许的目录", () => d.T.Read(d.At("link/s.txt")));
        HasNot("s.txt", d.T.List(d.At("**/*.txt")));
    }

    [TestMethod] public void ProtectedFilesAreReadOnly() {
        using var d = new Place();
        string p = d.Put("rules/r.json", "{}");
        d.T.Read(p);
        Refused("受保护", () => d.T.Write(p, "[]"));
    }

    [TestMethod] public void List() {
        using var d = new Place();
        d.Put("a.txt");
        d.Put("sub/b.txt");
        CollectionAssert.Contains(d.T.List(d.Root).Split('\n'), PyPath.RealPath(d.At("sub")) + @"\");
        Assert.AreEqual(2, d.T.List(d.At("**/*.txt")).Split('\n').Length);
    }

    /// <summary>What test_run_asks_and_stays_in_roots checks of place().</summary>
    [TestMethod] public void CommandsStayInRoots() {
        using var d = new Place();
        Refused("不在允许的目录", () => d.T.Place("dir", d.Out));
        Refused("网络路径", () => d.T.Place(@"dir \\server\share", d.Root));
        Refused("command 不能为空", () => d.T.Place(" ", d.Root));
    }

    // --- what a file is written in ---

    [TestMethod] public void LineEndsThatWereNotTouchedStay() {
        using var d = new Place();
        string p = d.Put("mix.txt", "a\r\nb\nc\r\nd\ne\n");
        d.T.Read(p);
        d.T.Edit(p, "c", "C");
        Assert.AreEqual("a\r\nb\nC\r\nd\ne\n", Raw(p));
        d.T.Edit(p, "b\nC\nd", "b\nnew\nC\nD");
        Assert.AreEqual("a\r\nb\nnew\nC\r\nD\ne\n", Raw(p));
        d.T.Write(p, "0\na\nb\nC\ne\nf\n");
        Assert.AreEqual("0\na\r\nb\nC\r\ne\nf\n", Raw(p));   // a new line is like most of them
        string q = d.Put("many.txt", "x 1\r\nx 2\nx 3\r\n");
        d.T.Read(q);
        Has("3 处", d.T.Edit(q, "x", "y", true));
        Assert.AreEqual("y 1\r\ny 2\ny 3\r\n", Raw(q));
        d.T.Edit(q, "\ny", "", true);
        Assert.AreEqual("y 1 2 3\r\n", Raw(q));
    }

    [TestMethod] public void LineEndsOfALargeMixedFile() {
        using var d = new Place();
        var rows = Enumerable.Range(0, 6000).Select(i => $"line {i}" + (i % 3 != 0 ? "\r\n" : "\n")).ToList();
        string p = d.Put("big.txt", string.Concat(rows));
        d.T.ReadChars = 10_000_000;
        string text = string.Join('\n', d.T.Read(p).Text.Split('\n').Select(r => r.Split("| ", 2)[1])) + "\n";
        var clock = Stopwatch.StartNew();
        d.T.Write(p, text.Replace("line 3000\n", "other\n").Replace("line 10\n", ""));
        Assert.IsTrue(clock.Elapsed.TotalSeconds < 5);
        rows[3000] = "other\r\n";   // like the line before
        rows.RemoveAt(10);
        Assert.AreEqual(string.Concat(rows), Raw(p));
    }

    [TestMethod] public void Utf16BothWaysRound() {
        using var d = new Place();
        foreach (var enc in (Encoding[])[new UnicodeEncoding(true, true), new UnicodeEncoding(false, true)]) {
            byte[] Of(string text) => [.. enc.GetPreamble(), .. enc.GetBytes(text)];
            string p = d.Put(enc.WebName, Of("中文\r\n二\n"));
            Assert.AreEqual("1| 中文\n2| 二", d.T.Read(p).Text);
            d.T.Edit(p, "中文", "汉字");
            CollectionAssert.AreEqual(Of("汉字\r\n二\n"), Bytes(p));
        }
    }

    [TestMethod] public void Gbk() {
        if (FileText.Ansi != "cp936") Assert.Inconclusive("Windows is not Chinese");
        using var d = new Place();
        var gbk = Encoding.GetEncoding(936);
        string p = d.Put("g.txt", gbk.GetBytes("中文\r\n"));
        Assert.AreEqual("1| 中文", d.T.Read(p).Text);
        d.T.Edit(p, "中文", "汉字");
        Has("汉字", d.T.Search(d.Root, "汉"));
        CollectionAssert.AreEqual(gbk.GetBytes("汉字\r\n"), Bytes(p));
    }

    [TestMethod] public void WhatIsNotText() {
        using var d = new Place();
        foreach (var (name, data, said) in ((string, string, string)[])[("a.docx", "PK\0\x01", "SKILL.md"), ("b.pdf", "%PDF\0", "SKILL.md"), ("c.bin", "\0\x01", "不是文本"), ("d.txt", "\xff\0\x81", "不是文本"),
                                                                         ("e.txt", "abc\xff\xff\xff", "不是文本"), ("f.txt", "\xff\xfe" + "a", "不是文本")])
            Refused(said, () => d.T.Read(d.Put(name, Encoding.Latin1.GetBytes(data))));
        var got = d.T.Read(d.Put("Pic.PNG", Encoding.Latin1.GetBytes("\x89PNG")));
        Assert.AreEqual(PyPath.RealPath(d.At("Pic.PNG")), got.Path);
        Has("图片", got.Text);
    }

    // --- limits ---

    [TestMethod] public void AVeryLongLine() {
        using var d = new Place();
        string p = d.Put("min.js", $"first\n{new string('x', 400000)}needle{new string('y', 1000)}\nlast\n");
        d.T.ReadChars = 1000;
        Has("显示到第 1 行", d.T.Read(p).Text);
        string got = d.T.Read(p, 2).Text;
        Assert.IsTrue(got.Length < 1200);
        Has("共 401006 字", got);
        Assert.AreEqual("3| last", d.T.Read(p, 3).Text);
        Refused("完整读", () => d.T.Write(p, "x"));
        got = d.T.Search(p, "NEEDLE");
        Has("needle", got);
        Assert.IsTrue(got.Length < 600);
        Assert.IsTrue(d.T.Edit(p, "needle", "thread").Length < 1500);
    }

    [TestMethod] public void ReadingPageByPageCountsAsWhole() {
        using var d = new Place();
        string p = d.Put("a.txt", string.Concat(Enumerable.Range(1, 100).Select(i => $"line {i}\n")));
        d.T.ReadChars = 500;
        d.T.Read(p, 60);
        d.T.Read(p);
        Refused("完整读", () => d.T.Write(p, "x"));
        int n = 1;
        while (Regex.Match(d.T.Read(p, n).Text, @"显示到第 (\d+) 行") is { Success: true } m) n = int.Parse(m.Groups[1].Value) + 1;
        d.T.Write(p, "x");
        Refused("没有第 9 行", () => d.T.Read(p, 9));
    }

    [TestMethod] public void AnEditDoesNotCountAsReadingTheRest() {
        using var d = new Place();
        string p = d.Put("a.txt", "1\n2\n3\n");
        d.T.Read(p, 1, 1);
        d.T.Edit(p, "1", "one");
        Refused("完整读", () => d.T.Write(p, "x"));
    }

    [TestMethod] public void ListIsLimited() {
        using var d = new Place();
        for (int i = 0; i < 250; i++) d.Put($"{i:000} {new string('n', 40)}.txt");
        Has("共 251 项，只显示前 200 项", d.T.List(d.Root));
        d.T.ReadChars = 2000;
        foreach (string path in (string[])[d.Root, d.At("**/*.txt")]) Assert.IsTrue(d.T.List(path).Length < 2100);
    }

    [TestMethod] public void BracketsInNames() {
        using var d = new Place();
        d.Put("[2024] 报告/a[1].txt", "x");
        foreach (string path in (string[])["[2024] 报告", "[2024] 报告/a[1]*", "[*/*.txt"]) Has("a[1].txt", d.T.List(d.At(path)));
    }

    // --- edit ---

    [TestMethod] public void EditShowsWhatItDid() {
        using var d = new Place();
        string p = d.Put("a.txt", string.Concat(Enumerable.Range(1, 20).Select(i => $"line {i}\n")));
        d.T.Read(p);
        Assert.AreEqual("已修改，现在是：\n7| line 7\n8| line 8\n9| line 9\n10| ten\n11| more\n12| line 11\n13| line 12\n14| line 13", d.T.Edit(p, "line 10", "ten\nmore"));
        var e = Assert.ThrowsException<ToolError>(() => d.T.Edit(p, "line 14\nline  15\nline 16", "x"));
        Has("15| line 14\n16| line 15\n17| line 16", e.Message);
        Refused("一样", () => d.T.Edit(p, "ten", "ten"));
    }

    // --- search ---

    [TestMethod] public void Search() {
        using var d = new Place();
        foreach (string x in (string[])["sub", ".git", "node_modules", ".hidden"]) d.Put(x + "/a.txt", "one\nTwo Port=1\n");
        d.Put("b.md", "port\n");
        d.Put("c.bin", "port\0");
        d.Put("d.txt", [0xff, 0xfe, .. Encoding.Unicode.GetBytes("端口 port")]);
        string real = PyPath.RealPath(d.Root);
        CollectionAssert.AreEqual((string[])[real + @"\b.md", "1| port", real + @"\d.txt", "1| 端口 port", real + @"\.hidden\a.txt", "2| Two Port=1", real + @"\sub\a.txt", "2| Two Port=1"], d.T.Search(d.Root, "port").Split('\n'));
        CollectionAssert.AreEqual((string[])[real + @"\sub\a.txt", "2| Two Port=1"], d.T.Search(d.At("**/*.txt"), @"port=\d$", true).Split('\n'));
        Assert.AreEqual("（没有找到）", d.T.Search(d.At("b.md"), "p.rt"));
        foreach (var (text, regex) in ((string, bool)[])[("", false), ("a\nb", false), ("(", true)]) Assert.ThrowsException<ToolError>(() => d.T.Search(d.Root, text, regex));
        d.Put("many.txt", string.Concat(Enumerable.Repeat("zz\n", 500)));
        Has("只显示前 100 处", d.T.Search(d.Root, "zz"));
        d.T.ReadChars = 300;
        Assert.IsTrue(d.T.Search(d.Root, "zz").Length < 500);
        d.T.SearchS = -1;
        Has("没找完", d.T.Search(d.Root, "zz"));
    }

    /// <summary>Else “not found” reads as if they had been looked into.</summary>
    [TestMethod] public void SearchTellsOfDocumentsItCannotRead() {
        using var d = new Place();
        foreach (string name in (string[])["合同.docx", "报价.XLSX", "~$合同.docx", "图.bin"]) d.Put(name, "PK\0\x01");
        d.Put("旧表.xls", "违约金 5%\n");   // text in truth, as some programs export it: that is searched
        const string said = "（有 2 个 Word、Excel、PPT 或 PDF 文件没有找，search 看不到里面的内容）";
        Assert.AreEqual("（没有找到）\n" + said, d.T.Search(d.Root, "没有的字"));
        foreach (bool regex in (bool[])[false, true]) {
            string[] got = d.T.Search(d.Root, "违约金", regex).Split('\n');
            CollectionAssert.AreEqual((string[])["1| 违约金 5%", said], got[1..]);
        }
        HasNot("PDF", d.T.Search(d.At("旧表.xls"), "违约金"));
    }

    /// <summary>Python has a process of its own for it, which is ended; here the search gives up by itself.</summary>
    [TestMethod] public void ARegexThatTakesForever() {
        using var d = new Place();
        d.Put("a.txt", new string('a', 40) + "!\n");
        d.T.SearchS = 1.5;
        foreach (string slow in (string[])["(a+)+$", "(a|aa)+$", @"(\w*)*x"]) {
            var clock = Stopwatch.StartNew();
            Refused("正则太慢", () => d.T.Search(d.Root, slow, true));
            Assert.IsTrue(clock.Elapsed.TotalSeconds < 3, slow);
        }
        Has("1| aaa", d.T.Search(d.Root, "(?:a|a)*$", true));   // slow in Python, but not here
        HasNot("没有找到", d.T.Search(d.Root, "^a+!$", true));   // the next one is fine
        if (FileText.Ansi != "cp936") return;
        d.Put("b.txt", Encoding.GetEncoding(936).GetBytes("中文 abc\n"));
        Has("1| 中文 abc", d.T.Search(d.Root, @"文\s\w{3}$", true));
    }

    /// <summary>It runs in the core itself, so it must not take all memory either, as (){4294967294} does in Python.</summary>
    [TestMethod, DoNotParallelize] public void ARegexWithHugeCounts() {
        long before = GC.GetTotalMemory(true);
        var line = new string('a', 100);
        foreach (var (pattern, at) in ((string, int)[])[("(){4294967294}", 0), ("(?:a?){4294967294}", 0), ("a{4294967294}", -1), ("(?:(?:){9999}){9999}", 0), ("a{0,4294967294}$", 0)])
            Assert.AreEqual(at, new PyPattern(pattern) { Until = Clock.Now + 10 }.Search(line), pattern);
        try {
            Assert.AreEqual(-1, new PyPattern("(?:a|){4000000000}b") { Until = Clock.Now + 0.3 }.Search(line));   // .NET 10 sees at once that there is no b
        } catch (RegexMatchTimeoutException) { }
        Assert.IsTrue(GC.GetTotalMemory(false) - before < 200_000_000);
    }

    // --- places ---

    [TestMethod] public void SearchAndListStayInside() {
        using var d = new Place();
        d.PutFar("s.txt", "secret");
        Junction(d.At("link"), d.Out);
        foreach (Func<string, string> act in (Func<string, string>[])[p => d.T.Search(p, "secret"), d.T.List])
            foreach (string p in (string[])[d.At("link"), d.At("link/*.txt"), d.At("../outside"), d.Out, d.At("../*/*.txt")])
                Refused("不在允许的目录", () => act(p));
        Assert.AreEqual("（没有找到）", d.T.Search(d.Root, "secret"));
        Assert.AreEqual("（没有匹配项）", d.T.List(d.At("*/s.txt")));
        HasNot("link", d.T.List(d.Root));
    }

    [TestMethod] public void SpellingsOfAPlace() {
        using var d = new Place();
        var t = new Tools([d.Root], new() { Ask = Never });
        foreach (string? bad in (string?[])[@"\\server\share\a", "//server/share/a", @"\/server/share/a", @"/\server\share\a", @"\\?\C:\a", @"\??\C:\a", d.At("NUL"), d.At("a.txt:s"), "", null])
            foreach (Action<string> act in (Action<string>[])[p => t.Read(p), p => t.List(p), p => t.Write(p, "x"), p => t.Search(p, "x"), p => t.Before([p]), p => t.Restore(p)])
                Assert.ThrowsException<ToolError>(() => act(bad!), $"{bad}");
        Directory.CreateDirectory(d.At(".git"));
        foreach (string bad in (string[])[".git/config", ".GIT./config", ".git /config", "a/../.git/config"]) Refused("已拦截", () => t.Write($"{d.Root}/{bad}", "x"));
        Assert.AreEqual(0, Names(d.At(".git")).Length);
        // C:name is taken from the current folder of that drive. That one belongs to all tests, so here it is trusted or not instead of changed.
        string here = Environment.CurrentDirectory, drive = here[..2], name = Path.GetFileName(Directory.EnumerateFiles(here, "*.json").First());
        foreach (Action<string> act in (Action<string>[])[p => d.T.Read(p), p => d.T.List(p)]) Refused("不在允许的目录", () => act(drive + name));
        Refused("不在允许的目录", () => d.T.List(drive + "*.json"));
        var near = new Tools([here]);
        Has("1| ", near.Read(drive + name).Text);
        Has(name, near.List(drive + "*.json"));
        foreach (string pattern in (string[])[drive + @"\*.txt", @"\*.txt", drive + @"\**\*.txt"])   // not the current folder but the whole drive
            Refused("不在允许的目录", () => near.List(pattern));
    }

    [TestMethod] public void ShortNames() {
        using var d = new Place();
        d.Put("a long folder name/file.txt", "x");
        string deep = d.At("a long folder name");
        var buffer = new char[300];
        string brief = Path.GetFileName(new string(buffer, 0, GetShortPathName(deep, buffer, buffer.Length)));
        if (!brief.Contains('~')) Assert.Inconclusive("no short names on this drive");
        Refused("已拦截", () => new Tools([d.Root], new() { Protected = [deep] }).Write(d.At(brief + "/file.txt"), "y"));
        Refused("已拦截", () => new Tools([d.Root], new() { Closed = [deep] }).Read(d.At(brief + "/file.txt")));
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, EntryPoint = "GetShortPathNameW")] static extern int GetShortPathName(string path, [Out] char[] brief, int room);

    [TestMethod] public void AFileTheUserAllows() {
        using var d = new Place();
        string a = d.PutFar("a.txt", "a"), b = d.PutFar("b.txt", "b");
        var (t, granted) = d.Asking([Answer.No, Answer.Yes, Answer.No]);
        Refused("^已拦截.*用户没有同意", () => t.Read(a));
        Assert.AreEqual("1| a", t.Read(a).Text);
        t.Edit(a, "a", "c");   // to change it too
        Assert.IsTrue(t.Ok(a));
        Assert.IsFalse(t.Ok(b));
        Refused("用户没有同意", () => t.Read(b));
        CollectionAssert.AreEqual((string[])["trust", "trust", "trust"], d.Asked.Select(x => x.Kind).ToArray());
        Assert.AreEqual((PyPath.RealPath(a), "本对话内同意", "一直信任这个文件夹"), (d.Asked[0].About, d.Asked[0].Yes, d.Asked[0].Also));
        Assert.AreEqual(0, d.Trusted.Count);
        var other = new Tools([d.Root], new() { Granted = granted });   // a sub-agent
        Assert.AreEqual("1| c", other.Read(a).Text);
        Refused("不在允许的目录", () => other.List(d.Out));
    }

    [TestMethod] public void AFolderTheUserAllows() {
        using var d = new Place();
        string a = d.PutFar("sub/a.txt", "a");
        d.PutFar("b.txt", "b");
        var (t, _) = d.Asking([Answer.Also]);
        t.Read(a);
        CollectionAssert.AreEqual((string[])[PyPath.RealPath(d.Far("sub"))], d.Trusted);
        t.Write(d.Far("sub/new.txt"), "x");
        Assert.AreEqual(1, d.Asked.Count);
        (t, _) = d.Asking([Answer.Yes]);
        Has("a.txt", t.Search(d.Far("**/*.txt"), "a"));
        Has("b.txt", t.List(d.Out));
        Assert.AreEqual(PyPath.RealPath(d.Out), t.Place("dir", d.Out));
        Assert.AreEqual((1, 0), (d.Asked.Count, d.Trusted.Count));
    }

    [TestMethod] public void WhatALinkShowsWhenAsking() {
        using var d = new Place();
        d.PutFar("s.txt", "secret");
        Junction(d.At("link"), d.Out);
        var (t, _) = d.Asking([Answer.Yes]);
        t.Read(d.At("link/s.txt"));
        Assert.AreEqual(PyPath.RealPath(d.Far("s.txt")), d.Asked[0].About);
        Has("实际指向", d.Asked[0].Detail!);
        // It leads elsewhere once the user has answered.
        Directory.CreateDirectory(d.Third);
        File.WriteAllText(Path.Combine(d.Third, "s.txt"), "other");
        var moved = new Tools([d.Root], new() { Ask = (_, _, _, _, _, _) => {
            Directory.Delete(d.At("link"));
            Junction(d.At("link"), d.Third);
            return Answer.Yes;
        } });
        Refused("不在允许的目录", () => moved.Read(d.At("link/s.txt")));
    }

    [TestMethod] public void PlacesThatCannotBeAllowed() {
        using var d = new Place();
        foreach (string x in (string[])["memory", "skills/x", "history", "skills2"]) d.PutFar($".SightPilot/{x}/a.txt", "text");
        d.PutFar(".git/config", "text");
        string home = d.Far(".SightPilot"), skills = d.Far(".SightPilot/skills"), a = d.Far(".SightPilot/skills/x/a.txt");
        var t = new Tools([d.Root, d.Far(".SightPilot/memory")], new() { Closed = [home], Readable = [skills], Protected = [d.Far("rules")], Ask = Never });
        foreach (string bad in (string[])[home, d.Far(".SightPilot/history/a.txt"), d.Far(".SightPilot/skills2/a.txt"), d.Far(".SightPilot/MEMORY/../history/a.txt"), d.Far(".git/config"), d.Far("rules/r.json")])
            Refused("已拦截", () => t.Read(bad));
        t.Write(d.Far(".SightPilot/memory/b.txt"), "x");
        Assert.AreEqual("1| text", t.Read(a).Text);
        Has("a.txt", t.Search(skills, "text"));
        Assert.IsFalse(t.Ok(a));   // commands look here for what may be changed
        foreach (Action act in (Action[])[() => t.Write(a, "x"), () => t.Edit(a, "text", "x"), () => t.Before([a]), () => t.Restore(a)]) Refused("只能读", act);
        Refused("只能读", () => t.Place("dir", skills));
        // Trusting the folder around it opens the rest only.
        (t, _) = d.Asking([Answer.Yes], [home], [skills]);
        d.PutFar("c.txt", "text");
        string got = t.Search(d.Out, "text");
        Has("c.txt", got);
        HasNot("history", got);
        Refused("已拦截", () => t.Read(d.Far(".SightPilot/history/a.txt")));
        HasNot(".SightPilot", new Tools([d.Out], new() { Closed = [home] }).List(d.Out));
    }

    [TestMethod] public void WideFoldersAreNotTrustedAsAWhole() {
        using var d = new Place();
        string home = Environment.GetEnvironmentVariable("USERPROFILE")!, system = Environment.GetEnvironmentVariable("SystemRoot")!;
        foreach (string x in (string[])[@"C:\", home, Path.GetDirectoryName(home)!, system, system + @"\System32", Environment.GetEnvironmentVariable("ProgramFiles")!, home + @"\AppData\Roaming"]) Assert.IsTrue(d.T.Wide(x), x);
        foreach (string x in (string[])[home + @"\Documents", d.Out]) Assert.IsFalse(d.T.Wide(x), x);
        foreach (Action<Tools> act in (Action<Tools>[])[t => t.Read(home), t => t.Write(home, "x"), t => t.Before([home])]) Refused("范围太大", () => act(new([d.Root], new() { Ask = Never })));
        var (asking, granted) = d.Asking([Answer.Also]);
        Assert.ThrowsException<ToolError>(() => asking.Read(Path.Combine(home, "no such file 1f.txt")));
        Assert.AreEqual((null, 0, 0), (d.Asked[0].Also, d.Trusted.Count, granted.Folders.Count));
    }

    [TestMethod] public void WideFoldersAreAllowedForOneUse() {
        using var d = new Place();
        string a = d.PutFar("sub/a.txt", "text");
        d.PutFar("sub/.SightPilot/b.txt", "text");
        string real = PyPath.NormCase(PyPath.RealPath(d.Out));
        bool Wide(string folder) => PyPath.NormCase(folder) == real;
        var (t, granted) = d.Asking([Answer.Also, Answer.Yes, Answer.Yes, Answer.Yes, Answer.Yes, Answer.No], [d.Far("sub/.SightPilot")]);
        t.Wide = Wide;
        Has(@"sub\", t.List(d.Out));
        Has("a.txt", t.List(d.Far("**/*.txt")));
        foreach (bool regex in (bool[])[false, true]) {
            string got = t.Search(d.Out, "text", regex);
            Has("a.txt", got);
            HasNot("b.txt", got);
        }
        Assert.AreEqual(PyPath.RealPath(d.Out), t.Place("dir", d.Out));
        Refused("用户没有同意", () => t.List(d.Out));
        CollectionAssert.AreEqual((string[])["让助手列出这里面有什么？", "让助手列出这里面有什么？", "让助手搜索这里面的文件？", "让助手搜索这里面的文件？", "让助手在这里运行一条命令？", "让助手列出这里面有什么？"], d.Asked.Select(x => x.Title).ToArray());
        Assert.IsTrue(d.Asked.TrueForAll(x => x.Detail!.Contains("只管这一次") && x.Also is null));
        Assert.AreEqual((0, 0, 0), (d.Trusted.Count, granted.Folders.Count, granted.Files.Count));
        t.Ask = null;
        Assert.IsFalse(t.Ok(d.Out) || t.Ok(a));
        foreach (Action act in (Action[])[() => t.Read(a), () => t.Write(a, "x"), () => t.Before([a]), () => t.Place("dir", d.Out)]) Refused("不在允许的目录", act);
        // A file in it, and a folder that is not wide, as ever.
        (t, _) = d.Asking([Answer.Yes, Answer.Yes]);
        t.Wide = Wide;
        string c = d.PutFar("c.txt", "c");
        t.Read(c);
        t.Edit(c, "c", "d");
        t.List(d.Far("sub"));
        t.Write(d.Far("sub/new.txt"), "x");
        Assert.AreEqual(2, d.Asked.Count);
    }

    [TestMethod] public void TheTimeTheUserTakesDoesNotCount() {
        using var d = new Place();
        d.PutFar("a.txt", "text");
        foreach (Func<Tools, string> act in (Func<Tools, string>[])[t => t.Search(d.Out, "text"), t => t.List(d.Far("*.txt"))]) {
            string got = act(new([d.Root], new() { Ask = (_, _, _, _, _, _) => {
                Thread.Sleep(600);
                return Answer.Yes;
            } }) { SearchS = 0.5 });
            Has("a.txt", got);
            HasNot("没找完", got);
        }
    }
}
