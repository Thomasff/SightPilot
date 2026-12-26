using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Port of the parts of test_skills.py about skills.py.</summary>
[TestClass]
public sealed class SkillsTest : IDisposable {
    readonly TempFolder dir = new();

    public void Dispose() => dir.Dispose();

    string Skill(string place, string name, string about = "说明", string body = "正文") =>
        dir.Put($"{place}/{name}/SKILL.md", $"---\nname: {name}\ndescription: {about}\n---\n\n{body}\n");

    Skills Open(params string[] off) => new(dir.At("own"), dir.At("shared"), off);

    [TestMethod] public void OwnOnesWinOverShared() {
        string own = Skill("own", "pdf", "自己的");
        Skill("shared", "PDF", "共用的");
        Skill("shared", "mail", "写邮件");
        dir.Put("own/readme.txt");
        dir.Put("own/empty/notes.md");
        CollectionAssert.AreEqual(new[] { ("pdf", "自己的", false, true), ("mail", "写邮件", true, true) },
            Open().All().Select(s => (s.Name, s.Description, s.Shared, s.On)).ToArray());
        Assert.AreEqual(own, Open().All()[0].File);
        CollectionAssert.AreEqual(new[] { dir.At("own/pdf"), dir.At("shared/mail") }, Open().Folders());
        CollectionAssert.AreEqual(new[] { $"- pdf：自己的 {own}", $"- mail：写邮件 {dir.At("shared/mail/SKILL.md")}" }, Open().Index().Split('\n')[^2..]);
    }

    [TestMethod] public void NothingThere() {
        foreach (var s in new[] { Open(), new Skills(dir.At("own")) })
            Assert.AreEqual((0, "", 0, ""), (s.All().Count, s.Index(), s.Folders().Count, s.Loaded([dir.At("x")])));
    }

    [TestMethod] public void SwitchedOff() {
        string pdf = Skill("own", "pdf"), mail = Skill("shared", "mail");
        var s = Open("PDF");
        CollectionAssert.AreEqual(new[] { false, true }, s.All().Select(x => x.On).ToArray());
        Assert.IsFalse(s.Index().Contains("pdf"));
        CollectionAssert.AreEqual(new[] { dir.At("shared/mail") }, s.Folders());
        Assert.IsFalse(s.Loaded([pdf, mail]).Contains("pdf"));
        Assert.AreEqual("", Open("pdf", "mail").Index());
    }

    string Guide(string place, string name, string apps, string body = "正文", params (string App, string Text)[] own) {
        foreach (var (app, text) in own) dir.Put($"{place}/{name}/{app}.md", text + "\n");
        return dir.Put($"{place}/{name}/SKILL.md", $"---\nname: {name}\ndescription: 说明\nmetadata:\n  source: 自己写的\n  apps: {apps}\n---\n\n{body}\n");
    }

    static string Told(List<KeyValuePair<string, string>> guides) => string.Join('|', guides.Select(g => $"{g.Key}={g.Value}"));

    [TestMethod] public void GuidesAreFoundByTheWindow() {
        Guide("own", "sheets", "excel et wps:.xls wps:工作簿", "填表", ("excel", "点空格"));
        Guide("own", "shapes", "powerpnt wps:.ppt", "摆图形");
        Skill("own", "xlsx");
        var s = Open();
        Assert.AreEqual("sheets=【操作引导 sheets】\n填表|sheets/excel=【excel 特有的】\n点空格", Told(s.Guides("excel", "a.xlsx - Excel")));
        Assert.AreEqual("sheets=【操作引导 sheets】\n填表", Told(s.Guides("ET", "")));
        CollectionAssert.AreEqual(new[] { "sheets", "sheets", "shapes", "" },
            new[] { "a.XLSX - WPS Office", "工作簿1", "b.ppt - WPS Office", "首页" }.Select(t => string.Join(' ', s.Guides("wps", t).Select(g => g.Key))).ToArray());
        Assert.AreEqual(0, s.Guides("notepad", "excel.txt").Count);
        Assert.AreEqual(0, Open("sheets").Guides("excel", "").Count);
    }

    [TestMethod] public void GuidesOfOthersAreOnlySkills() {   // any assistant may put skills there: none of it is told unasked
        string file = Guide("shared", "sheets", "excel");
        Assert.AreEqual(0, Open().Guides("excel", "").Count);
        StringAssert.Contains(Open().Index(), file);
        Assert.AreEqual("", Open().GuideIndex());
    }

    [TestMethod] public void GuidesAreListedApart() {   // the background sees no window, so they are not in what it is told
        string file = Guide("own", "sheets", "excel"), pdf = Skill("own", "pdf");
        Assert.IsFalse(Open().Index().Contains("sheets"));
        StringAssert.Contains(Open().Index(), pdf);
        Assert.AreEqual($"- sheets：说明 {file}", Open().GuideIndex().Split('\n')[^1]);
        Assert.AreEqual("", Open("sheets").GuideIndex());
    }

    [TestMethod, DoNotParallelize] public void ReadsTheSwitches() {   // it changes where the user's folder is
        Skill("skills", "pdf");
        string? home = Environment.GetEnvironmentVariable("USERPROFILE");
        Environment.SetEnvironmentVariable("USERPROFILE", dir.Path);
        try {
            string On() => string.Join(' ', Skills.At(dir.Path).All().Select(s => $"{s.Name}:{s.On}"));
            Assert.AreEqual("pdf:True", On());
            foreach (string text in new[] { "{", "[]", "{\"off\": 1}", "{\"off\": [1]}" }) {
                dir.Put("skills.json", text);
                Assert.AreEqual("pdf:True", On(), text);
            }
            dir.Put("skills.json", """{"off": ["pdf", "gone"], "installed": {}}""");
            Skill(".agents/skills", "mail");
            Assert.AreEqual("pdf:False mail:True", On());
        } finally {
            Environment.SetEnvironmentVariable("USERPROFILE", home);
        }
    }

    [TestMethod] public void LinksLeadNowhere() {
        Skill("far", "x");
        Directory.CreateDirectory(dir.At("own"));
        Link("own/x", "far/x");
        Assert.AreEqual(0, Open().All().Count);
        Link("shared", "far");
        CollectionAssert.AreEqual(new[] { dir.At("far/x") }, Open().Folders());   // the whole place may be kept elsewhere
    }

    void Link(string from, string to) {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", dir.At(from), dir.At(to)]) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.AreEqual(0, p.ExitCode);
    }

    [TestMethod]
    [DataRow("description: 读 PDF: 文字和表格\nname: x", "读 PDF: 文字和表格")]
    [DataRow("description: \"说 \\\"好\\\"：a\\\\b\"", "说 \"好\"：a\\b")]
    [DataRow("description: 'it''s'", "it's")]
    [DataRow("description: >\n  第一行\n  second\n\n  third\nlicense: MIT", "第一行 second third")]
    [DataRow("description: |-\n  a\n  b", "a b")]
    [DataRow("description:\n  后面\n  两行\nname: y", "后面 两行")]
    [DataRow("description: 开头\n  接着\nmetadata:\n  description: 别的", "开头 接着")]
    [DataRow("metadata:\n  description: 别的", "")]
    [DataRow("description:", "")]
    [DataRow("", "")]
    public void Descriptions(string head, string want) => Assert.AreEqual(want, Skills.Description(head));

    [TestMethod] public void DescriptionsInFiles() {
        dir.Put("own/crlf/SKILL.md", "\ufeff---\r\nname: crlf\r\ndescription: 有 BOM\r\n---\r\n正文 --- 一\r\n---\r\n二");
        dir.Put("own/plain/SKILL.md", "没有开头");
        CollectionAssert.AreEqual(new[] { "有 BOM", "" }, Open().All().Select(s => s.Description).ToArray());
        StringAssert.EndsWith(Open().Loaded([dir.At("own/crlf/SKILL.md")]), "\n正文 --- 一\n---\n二");
        StringAssert.EndsWith(Open().Loaded([dir.At("own/plain/SKILL.md")]), "\n没有开头");
    }

    [TestMethod] public void TooLong() {
        string file = Skill("own", "long", new string('长', 3000), new string('x', 50000));
        Assert.IsTrue(Open().Index().Length < 1000);
        Assert.IsTrue(Open().Loaded([file]).Length < Skills.BodyChars + 300);
    }

    [TestMethod] public void Loaded() {
        string a = Skill("own", "a", body: "甲"), b = Skill("own", "b", body: "乙");
        Assert.AreEqual($"【skill a，{a}】\n甲", Open().Loaded([a.ToUpperInvariant(), a.Replace('\\', '/'), dir.At("own/b/other.md")]));
        StringAssert.Contains(Open().Loaded([b, a]), "\n\n【skill b，");
    }

    [TestMethod] public void WhileItIsBeingWritten() {
        string a = Skill("own", "a", body: "甲");
        using (File.Open(a, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) Assert.AreEqual($"【skill a，{a}】\n甲", Open().Loaded([a]));
        using (File.Open(a, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.AreEqual(0, Open().All().Count);
    }

    // --- those that come with the app ---

    [TestMethod] public void ThoseOfTheApp() {
        var all = new Skills(Path.Combine(TestEnv.Repo, @"app\fixtures\skills")).All();
        CollectionAssert.AreEqual(new[] { "docx", "pdf", "pptx", "sightpilot-guide", "xlsx" }, all.Where(s => s.Apps.Length == 0).Select(s => s.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "documents", "messages", "shapes", "sheets", "webpages" }, all.Where(s => s.Apps.Length > 0).Select(s => s.Name).ToArray());
        var code = new JsonArray();
        foreach (var s in all.Where(s => s.Apps.Length == 0 && s.Name != "sightpilot-guide")) {
            string text = File.ReadAllText(s.File).Replace("\r\n", "\n");
            StringAssert.StartsWith(text, $"---\nname: {s.Name}\n");
            Assert.IsTrue(PyText.Len(s.Description) is > 10 and < 200, s.Name);
            StringAssert.Contains(File.ReadAllText(Path.Combine(s.Folder, "LICENSE.txt")), s.Name == "pdf" ? "Apache License" : "Copyright (c) 2026 DeepSeek");
            StringAssert.Contains(text, "SightPilot 的改动");
            foreach (Match m in Regex.Matches(text, "```python\n(.*?)```", RegexOptions.Singleline)) {
                Assert.IsFalse(m.Groups[1].Value.Contains('"'), s.Name);   // lost on the way to python -c
                code.Add(m.Groups[1].Value);
            }
        }
        // Compiled, not run.
        var start = new ProcessStartInfo(TestEnv.Python, ["-X", "utf8", "-c", "import json, sys\nfor x in json.load(sys.stdin): compile(x, 'skill', 'exec')\nprint('fine')"]) {
            CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        using var p = Process.Start(start)!;
        p.StandardInput.Write(PyJson.Write(code, ascii: true));
        p.StandardInput.Close();
        Assert.AreEqual("fine", p.StandardOutput.ReadToEnd().Trim());
    }

    [TestMethod] public void GuidesOfTheApp() {
        var skills = new Skills(Path.Combine(TestEnv.Repo, @"app\fixtures\skills"));
        var guides = skills.All().Where(s => s.Apps.Length > 0).ToList();
        CollectionAssert.AreEqual(new[] { "documents", "messages", "shapes", "sheets", "webpages" }, guides.Select(s => s.Name).ToArray());
        foreach (var g in guides) {
            string[] files = Directory.GetFiles(g.Folder, "*.md");
            Assert.IsTrue(PyText.Len(g.Description) is > 10 and < 200, g.Name);
            foreach (string f in files) Assert.IsFalse(File.ReadAllText(f).Replace("\r\n", "\n").Contains('\r'), f);
            string[] first = g.Apps[0].Split(':', 2);
            string whole = string.Concat(skills.Guides(first[0], first.Length > 1 ? first[1] : "").Select(x => x.Value));
            Assert.IsTrue(whole != "" && PyText.Len(whole) < 3000, g.Name);   // told whole, each time such a window comes up
            var apps = g.Apps.Select(a => a.Split(':')[0]).ToHashSet();
            foreach (string f in files)
                if (Path.GetFileNameWithoutExtension(f) is var own && own != "SKILL") Assert.IsTrue(apps.Contains(own), f);   // else never told
        }
        foreach (var (app, title, want) in new[] { ("excel", "", "sheets"), ("winword", "", "documents"), ("powerpnt", "", "shapes"), ("wps", "a.pptx - WPS Office", "shapes"),
                     ("wps", "a.docx - WPS Office", "documents"), ("wps", "a.xlsx - WPS Office", "sheets"), ("weixin", "微信", "messages"), ("chrome", "", "webpages") })
            Assert.AreEqual(want, string.Join(' ', skills.Guides(app, title).Select(x => x.Key).Where(k => !k.Contains('/'))), $"{app} {title}");
    }

    // --- the guide to SightPilot itself must not fall behind what the user sees: GuideTest ---

    /// <summary>The files of the guide by name.</summary>
    static Dictionary<string, string> GuideTexts() => Directory.GetFiles(Path.Combine(TestEnv.Repo, @"app\fixtures\skills\sightpilot-guide"))
        .ToDictionary(f => Path.GetFileName(f), f => File.ReadAllText(f).Replace("\r\n", "\n"));

    /// <summary>The source of what is on the screen.</summary>
    static string Interface() {
        static bool Real(string f) => !f.Split('\\').Contains("dev") && !Path.GetFileName(f).StartsWith("Fake", StringComparison.Ordinal);
        string app = Path.Combine(TestEnv.Repo, "app");
        var web = Directory.GetFiles(Path.Combine(app, @"web\src"), "*.ts*", SearchOption.AllDirectories).Where(f => Path.GetExtension(f) is ".ts" or ".tsx");
        return string.Join('\n', web.Concat(Directory.GetFiles(Path.Combine(app, @"src\Shell"), "*.cs")).Concat(Directory.GetFiles(Path.Combine(app, @"src\Core"), "*.cs"))
            .Concat(Directory.GetFiles(Path.Combine(app, @"src\Agent\Host"), "*.cs"))   // the popups about messages
            .Concat(Directory.GetFiles(Path.Combine(app, @"src\Agent\Work"), "*.cs"))   // and files
            .Append(Path.Combine(app, @"web\src\text\zh-CN.json")).Append(Path.Combine(app, @"src\Shell\Texts.resx"))
            .Where(Real).Select(File.ReadAllText));
    }

    [TestMethod] public void TheIndexNamesEveryFile() {
        var texts = GuideTexts();
        CollectionAssert.AreEquivalent(texts.Keys, Regex.Matches(texts["SKILL.md"], @"^\| (\S+\.md) \|", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Append("SKILL.md").Distinct().ToList());
        foreach (var (name, text) in texts) {
            Assert.IsTrue(PyText.Len(text) < 2000, name);   // read whole, each time
            if (name != "SKILL.md") Assert.IsFalse(text.Contains(".md"), name);   // one step from the index, no further
        }
    }

    [TestMethod] public void NamesAreThoseOnTheScreen() {
        // What the user may say, and how they may call us.
        string[] said = ["你", "这个软件", "助手", "帮我点", "清掉", "以后不许点发送", "删整行前先问我", "点 Installieren 之前先问我", "刚才改的不要了", "可以", "周报", "把刚才的步骤记成‘周报’",
            "教我怎么……，我自己点", "记住……", "现在的快捷键", "状态条最左边的麦克风"];
        var texts = GuideTexts();
        string code = Interface();
        foreach (var (name, text) in texts)
            foreach (string quoted in text.Split('\n').SelectMany(row => Regex.Matches(row, "“(.*?)”")).Select(m => m.Groups[1].Value).Except(said))
                foreach (string part in quoted.Split(" → ")) Assert.IsTrue(code.Contains(part.Replace("有几条", "条")), $"{name}: {part}");
        string[] Rows(string name) => [.. Regex.Matches(texts[name], @"^\| (\S.*?) \| ", RegexOptions.Multiline).Select(m => m.Groups[1].Value)];
        string[] pages = Rows("settings.md");
        Assert.IsTrue(pages.Length > 7);
        foreach (string word in pages[1..].Concat(Rows("pauses.md")[1..]))
            if (word != "---") Assert.IsTrue(code.Contains(word.Replace("某软件", "")), word);
    }

    // --- the same answers as Python: golden_backup.py ---

    static string S(JsonNode? o) => o!.GetValue<string>();
    static JsonArray List(IEnumerable<string> all) => new([.. all.Select(s => (JsonNode)s)]);

    [TestMethod] public void GoldenSkills() => Golden.Check("skills", q => {
        switch (S(q![0])) {
            case "text": {
                var (head, body) = Skills.Split(S(q[1]));
                return new JsonArray(head, body, Skills.Description(S(q[1])), Skills.Description(head));
            }
            case "cut":
                return Skills.Cut(S(q[1]), (int)q[2]!);
            case "heads":
                return new JsonArray(Skills.Head, Skills.MainHead);
            case "file": {
                string file = dir.Put("own/x/SKILL.md", Convert.FromBase64String(S(q[1])));
                var s = new Skills(dir.At("own"));
                return new JsonArray(s.Index().Replace(dir.Path, "~"), s.Loaded([file.ToUpperInvariant()]).Replace(dir.Path, "~"));
            }
            default: {
                using var home = new TempFolder();
                foreach (var (place, names) in new[] { ("skills", q[1]), (".agents/skills", q[2]) })
                    foreach (var n in names!.AsArray()) home.Put($"{place}/{S(n)}/SKILL.md", $"---\ndescription: {place}\n---\n");
                if (q[3] is { } state) home.Put("skills.json", S(state));
                var off = Skills.At(home.Path).Off;
                var all = new Skills(home.At("skills"), home.At(".agents/skills"), off).All();
                return new JsonArray(List(off.Order(Comparer<string>.Create(PyText.Compare))), new JsonArray([.. all.Select(s =>
                    (JsonNode)new JsonArray(s.Name, s.Description, Path.GetRelativePath(home.Path, s.Folder), Path.GetRelativePath(home.Path, s.File), s.Shared, s.On))]));
            }
        }
    });
}
