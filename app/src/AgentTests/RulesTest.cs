using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;
using static SightPilot.AgentTests.Stage;

namespace SightPilot.AgentTests;

/// <summary>The rules and memory files, which the front-end also writes.</summary>
public abstract class RulesBase : IDisposable {
    internal const string Send = """{"what":"不许发送","names":["发送"],"then":"block","note":"页面写的"}""";
    internal const string Save = """{"what":"不许保存","names":["保存"],"keys":["ctrl+s"],"then":"block"}""";
    internal const string Print = """{"what":"不许打印","names":["打印"],"then":"block"}""";
    internal const string Shipped = "apps/excel/空单元格(Excel)必读.md";

    internal readonly TempFolder home = new();
    internal (string Title, string Exe) window = ("预算.xlsx - Excel", "excel");
    internal bool answer = true;
    internal Action? meanwhile;

    public void Dispose() => home.Dispose();

    internal static string Off(string rule) => PyJson.Write(A(rule).With("off", true));

    internal void PutRules(params string[] rules) => home.Put(DeskEx.RulePath, $"[{string.Join(',', rules)}]");

    internal void SavedAre(params string[] rules) => SameJson($"[{string.Join(',', rules)}]", PyJson.Parse(File.ReadAllText(home.At(DeskEx.RulePath)))!.AsArray());

    internal DeskEx Make(bool kept = true, bool tools = false, Func<string, string, IReadOnlyList<KeyValuePair<string, string>>>? guides = null) {
        var halt = new Halt();
        Tools? given = null;
        if (tools) {
            given = new([home.Path]);
            given.ShownRoots.Clear();
            given.ShownRoots.Add(home.Path);
        }
        return new(null, new StageWindows(halt) { Titles = _ => window.Title, Exes = _ => window.Exe }, halt, new StageDesk(halt), new() {
            Tools = given, Home = kept ? home.Path : null, Vision = false, Guides = guides, Confirm = _ => {
                meanwhile?.Invoke();
                return answer ? Answer.Yes : Answer.No;
            },
        });
    }

    internal static (bool Ok, string Note) Add(DeskEx e, string what = "不许打印", string name = "打印") =>
        e.Rule(new() { ["do"] = "rule", ["what"] = what, ["names"] = new JsonArray(name) });

    internal static (bool Ok, string Note) Drop(DeskEx e, int n) => e.Rule(new() { ["drop"] = n });

    internal static string? Named(DeskEx e, string name) => e.Gate("x", [name]);
}

/// <summary>Rules of test_rules.py</summary>
[TestClass] public class RulesTest : RulesBase {
    string[] InFolder() => [.. Directory.GetFileSystemEntries(home.At("rules")).Select(Path.GetFileName)!];

    [TestMethod] public void ARuleSwitchedOff() {
        PutRules(Send, Off(Save));
        var e = Make();
        Has("1. 不许发送\n2. 不许保存（已关闭）", e.ActionsDoc);
        Assert.IsNull(e.Gate("x", ["保存"], ["ctrl+s"]));
        Has("不许发送", Named(e, "发送")!);
    }

    [TestMethod] public void WhatChangesIsToldAfterWhatDoesNot() {
        string Doc(string prefs, params string[] rules) {
            home.Put("偏好.md", prefs);
            PutRules(rules);
            var e = Make(tools: true);
            Has(prefs, e.IndexDoc);
            Has(e.IndexDoc + e.RulesDoc + e.RootsDoc, e.ActionsDoc);
            return e.ActionsDoc[..e.ActionsDoc.IndexOf(e.IndexDoc, StringComparison.Ordinal)];
        }
        string before = Doc("叫我老王", Send);
        Assert.AreEqual(before, Doc("金额留两位小数", Save));
        Has("任务结束后会让你复盘", before);
        foreach (string part in (string[])["老王", "不许保存", "{roots}", "{index}"]) Lacks(part, before);
    }

    [TestMethod] public void RulesChangedOnThePageAreToldOnce() {
        PutRules(Send);
        var e = Make();
        Assert.AreEqual("", e.RuleNews());
        Assert.AreEqual("", e.Lost());
        PutRules(Send, Print);
        Has("1. 不许发送\n2. 不许打印", e.RuleNews());
        Assert.AreEqual("", e.RuleNews());
        Has("2. 不许打印", e.Lost());   // the system message still has the old ones
        Assert.IsTrue(Add(e, "不许保存", "保存").Ok);
        Assert.AreEqual("", e.RuleNews());   // its own
        Has("3. 不许保存", e.Lost());
        PutRules();
        Has("（暂无）", e.RuleNews());
    }

    [TestMethod] public void WhatMayBeClosedWithoutAskingAgain() {
        string? Key(string? name, string[]? keys = null, Node? node = null) {
            var found = Make().Weigh("x", name is null ? [] : [name], keys, node);
            Assert.IsNotNull(found, name);   // asked about either way
            return found.Lasting?.Key;
        }
        foreach (string name in (string[])["关闭", "关闭(C)", "关闭窗口", "关闭标签页", "Close", "Close tab", "關閉"]) Assert.AreEqual("close:excel", Key(name), name);
        foreach (string keys in (string[])["alt+f4", "ctrl+w", "ctrl+f4"]) Assert.AreEqual("close:excel", Key(null, [keys]), keys);
        foreach (string name in (string[])["关闭订单", "关闭全部窗口", "关闭并不保存", "重启", "关机", "重置", "Close account", "Restart", "删除", "立即支付"]) Assert.IsNull(Key(name), name);
        foreach (string exe in (string[])["explorer", "startmenuexperiencehost", "systemsettings", ""]) {
            window.Exe = exe;
            Assert.IsNull(Key("关闭"), exe);
            Assert.IsNull(Key(null, ["alt+f4"]), exe);
        }
        window.Exe = "msedge";
        Node page = Node("订单", new(0, 0, 90, 90), "文档", Controls.Document), tab = Node("关闭", new(0, 0, 9, 9));
        Node onPage = new() { Element = null!, Parent = page, Depth = 1, Name = "关闭", Type = "按钮", Control = 0, Rect = new(0, 0, 9, 9), HasText = false };
        Assert.AreEqual("close:msedge", Key("关闭", node: tab));
        Assert.IsNull(Key("关闭", node: onPage));
        Assert.IsNull(Key("关闭"));   // no telling where it is
        window.Exe = "excel";
        PutRules("""{"what":"先问我","names":["关闭"],"then":"ask"}""");
        Assert.IsNull(Key("关闭"));   // the user's own rule
    }

    [TestMethod] public void DefaultRulesSwitchedOff() {
        Same(["send", "delete", "close", "restart", "install", "run", "command", "excel-delete", "pay", "screen"], DeskEx.DefaultRuleIds);
        answer = false;
        var e = Make();
        Assert.IsNotNull(Named(e, "发送"));
        home.Put(DeskEx.OffPath, """{"off":["send","excel-delete","没有这条"]}""");
        Assert.IsNull(Named(e, "发送"));
        Assert.IsNull(e.Gate("x", keys: ["ctrl+-"]));
        Assert.IsNotNull(Named(e, "删除"));
        foreach (string bad in (string[])["{", "[]", """{"off": "send"}""", """{"off": [["send"]]}""", "{}"]) {
            home.Put(DeskEx.OffPath, bad);
            Assert.IsNotNull(Named(e, "发送"), bad);
            Assert.IsNotNull(Named(Make(), "发送"), bad);
        }
    }

    [TestMethod] public void AKindSwitchedOffTakesAllItsWordsAlong() {
        answer = false;
        var words = new Dictionary<string, string[]> {
            ["send"] = ["发送", "发表", "Post", "傳送", "送出", "發佈"], ["delete"] = ["删除", "刪除", "清空", "抹掉", "不保存", "Don't Save", "格式化", "Erase"],
            ["close"] = ["关闭", "關閉"], ["restart"] = ["重启", "重新啟動", "关机", "关闭订单"], ["install"] = ["安装", "安裝", "卸载", "Uninstall"], ["run"] = ["运行", "執行", "调试"],
            ["command"] = ["以管理员身份运行", "仍要运行", "Run anyway"], ["pay"] = ["支付", "立即支付", "确认付款", "转账", "Pay now"],
        };
        var e = Make();
        foreach (string id in words.Keys) {
            home.Put(DeskEx.OffPath, $$"""{"off":["{{id}}"]}""");   // as someone may have it from before there was "pay"
            foreach (var (kind, names) in words)
                foreach (string name in names) Assert.AreEqual(kind == id, Named(e, name) is null, $"{name} without {id}");
        }
        home.Put(DeskEx.OffPath, """{"off":["pay"]}""");
        Assert.IsNotNull(Named(e, "确认付款并发送"));   // still sends
    }

    /// <summary>What 仅重要操作 in the settings comes to.</summary>
    [TestMethod] public void WhatIsStillAskedAboutWithTheLesserOnesOff() {
        StageWindows Windows(DeskEx e) => (StageWindows)e.Windows;
        bool Asks(DeskEx e, string? name, string[]? keys = null, bool runs = false) => e.Weigh("x", name is null ? [] : [name], keys, runs: runs) is not null;
        foreach (bool off in (bool[])[false, true]) {
            home.Put(DeskEx.OffPath, off ? """{"off":["close","run","screen"]}""" : """{"off":[]}""");
            window.Exe = "excel";
            var e = Make();
            foreach (string name in (string[])["关闭", "Close tab", "运行", "调试", "Debug"]) Assert.AreEqual(!off, Asks(e, name), name);
            Assert.AreEqual(!off, Asks(e, null, ["alt+f4"]));
            foreach (string name in (string[])["重启", "关闭订单", "安装", "卸载", "删除", "立即支付", "仍要运行", "以管理员身份运行"]) Assert.IsTrue(Asks(e, name), name);
            Assert.IsTrue(Asks(e, null, ["win+r"]));
            Assert.IsTrue(Asks(e, "运行", runs: true));   // Enter in a terminal
            window.Exe = "explorer";   // the taskbar and the desktop, where Alt+F4 shuts down
            Assert.IsTrue(Asks(e, "关闭"));
            Assert.IsTrue(Asks(e, null, ["alt+f4"]));
            Assert.IsTrue(Asks(e, "运行"));   // the Run dialog
            Windows(e).Folder = true;
            Assert.AreEqual(!off, Asks(e, "关闭"));
        }
        home.Put(DeskEx.OffPath, """{"off":[]}""");
        window.Exe = "excel";
        var all = Make();
        Same([true, true, false, false, false], ((string[])["关闭", "运行", "重启", "安装", "仍要运行"]).Select(name => all.Weigh("x", [name])!.Light));
    }

    [TestMethod] public void AChangeOnThePageHoldsAtOnce() {
        var e = Make();
        Assert.IsNull(Named(e, "保存"));
        PutRules(Save);
        Has("不许保存", Named(e, "保存")!);
        File.Delete(home.At(DeskEx.RulePath));
        Assert.IsNull(Named(e, "保存"));
    }

    [TestMethod] public void AnUnchangedFileIsNotParsedAgain() {
        PutRules(Save);
        var e = Make();
        Assert.AreEqual(1, e.RuleFile!.Parsed);
        Named(e, "保存");
        Assert.AreEqual(1, e.RuleFile.Parsed);
    }

    [TestMethod] public void AddingKeepsWhatThePageWrote() {
        PutRules(Send);
        var e = Make();
        Assert.AreEqual((true, "已记下规则 2：不许打印"), Add(e));
        SavedAre(Send, Print);
        PutRules(Off(Send), Save, Print);
        var (ok, note) = Add(e, "不许剪切", "剪切");
        Assert.IsTrue(ok);
        Has("已记下规则 4：不许剪切。用户改过规则，现有规则：\n1. 不许发送（已关闭）\n2. 不许保存", note);
        SavedAre(Off(Send), Save, Print, """{"what":"不许剪切","names":["剪切"],"then":"block"}""");
        Same(["rules.json"], InFolder());
    }

    [TestMethod] public void DroppingGoesByWhatTheModelWasTold() {
        PutRules(Send, Save);
        var e = Make();
        PutRules(Print, Send, Off(Save));   // number 2 is another rule by now
        var (ok, note) = Drop(e, 2);
        Assert.AreEqual((true, "删除规则“不许保存”"), (ok, e.What()));
        Has("现有规则：\n1. 不许打印\n2. 不许发送", note);
        SavedAre(Print, Send);
        Assert.AreEqual((true, "已删除规则“不许发送”"), Drop(e, 2));   // by the new numbers
    }

    [TestMethod] public void DroppingARuleThatIsGoneOrEdited() {
        PutRules(Send, Save);
        var e = Make();
        PutRules(Send);
        var (ok, note) = Drop(e, 2);
        Assert.AreEqual((false, 0), (ok, e.Asks.Count));
        Has("没有删除", note);
        PutRules(PyJson.Write(A(Send).With("names", new JsonArray("发送", "提交"))));
        Assert.IsFalse(Drop(e, 1).Ok);
        Assert.AreEqual(1, PyJson.Parse(File.ReadAllText(home.At(DeskEx.RulePath)))!.AsArray().Count);
        Has("没有第 5 条规则", Drop(e, 5).Note);
    }

    [TestMethod] public void AChangeWhileTheUserIsAsked() {
        PutRules(Send, Save);
        var e = Make();
        meanwhile = () => PutRules(Print, Send, Save);
        Assert.IsTrue(Drop(e, 1).Ok);
        SavedAre(Print, Save);
        meanwhile = () => PutRules(Print);
        Assert.IsFalse(Drop(e, 2).Ok);
        SavedAre(Print);
        (meanwhile, answer) = (null, false);
        Assert.IsFalse(Drop(e, 1).Ok);
        SavedAre(Print);
    }

    [TestMethod] public void ADamagedFile() {
        answer = false;
        DeskEx e = null!;
        foreach (string bad in (string[])["[{", "{}", "[1]", """[{"names":["发送"]}]""", """[{"what":"a","names":"发送"}]""", ""]) {
            home.Put(DeskEx.RulePath, bad);
            e = Make();
            Has("用户定的规则没有生效", e.ActionsDoc);
            Assert.IsNotNull(Named(e, "发送"));   // the default rules hold
            foreach (var (ok, note) in ((bool, string)[])[Add(e, "a", "b"), Drop(e, 1)]) {
                Assert.IsFalse(ok);
                Has("读不出来", note);
            }
            Assert.AreEqual(bad, File.ReadAllText(home.At(DeskEx.RulePath)));
        }
        PutRules(Save);
        Has("不许保存", Named(e, "保存")!);   // mended
        home.Put(DeskEx.RulePath, "[{");
        Has("不许保存", Named(e, "保存")!);   // the last good rules hold
        Has("仍按之前", Drop(e, 1).Note);
        Assert.AreEqual(2, e.Notices.Count);
        home.Put(DeskEx.RulePath, [0xff, 0xfe, (byte)'[']);   // not UTF-8
        Has("不许保存", Named(e, "保存")!);
    }

    [TestMethod] public void AFileThatCannotBeWritten() {
        PutRules(Send);
        var e = Make();
        e.RuleFile!.Replace = (_, _) => throw new UnauthorizedAccessException();
        var (ok, note) = Add(e);
        Assert.IsFalse(ok);
        Has("写不进去", note);
        SameJson($"[{Send}]", e.Rules);
        SavedAre(Send);
        Same(["rules.json"], InFolder());
    }

    [TestMethod] public void ARuleForAnAppGoesByTitleOrProcess() {
        var e = Make(kept: false);
        foreach (var (app, title, exe, hit) in ((string, string, string, bool)[])[("Excel", "a - Excel", "x", true), ("excel", "无标题", "excel", true),
                     ("微信", "张三", "weixin", true), ("PowerPoint", "a", "powerpnt", true), ("Visual Studio Code", "a", "code", true),
                     ("cloudmusic", "歌名", "cloudmusic", true), ("微信", "张三", "qq", false), ("Word", "a - Excel", "excel", false)]) {
            window = (title, exe);
            e.Rules = [A(Save).With("app", app)];
            Assert.AreEqual(hit, Named(e, "保存") is not null, app);
        }
        (answer, e.Rules, window) = (false, [], ("无标题", "excel"));
        Assert.IsNotNull(e.Gate("x", keys: ["ctrl+minus"]));
        window = ("无标题", "chrome");
        Assert.IsNull(e.Gate("x", keys: ["ctrl+minus"]));
    }

    [TestMethod] public void WithoutAFolder() {
        var e = Make(kept: false);
        Assert.AreEqual((true, "已记下规则 1：不许打印"), Add(e));
        Has("不许打印", Named(e, "打印")!);
        Assert.AreEqual((true, "已删除规则“不许打印”"), Drop(e, 1));
        Assert.AreEqual(0, e.Rules.Count);
    }
}

/// <summary>Memory of test_rules.py</summary>
[TestClass] public class RulesMemoryTest : RulesBase {
    static IReadOnlyList<string> Review(DeskEx e, string path = Shipped, string text = "新经验") => e.Remember(new() {
        ["items"] = new JsonArray(new JsonObject { ["kind"] = "经验", ["path"] = path, ["text"] = text }),
    });

    string Read(string name) => File.ReadAllText(home.At(name));

    [TestMethod] public void ByteOrderMarks() {
        void Marked(string name, string text) => home.Put(name, [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(text)]);
        Marked(DeskEx.RulePath, $"[{Save}]");
        Marked(DeskEx.OffPath, """{"off":["send"]}""");
        Marked("偏好.md", "叫我老王");
        Marked("apps/excel/a.md", "表头在第 2 行");
        var e = Make(tools: true);
        Lacks("\ufeff", e.ActionsDoc);
        Has("- a.md：表头在第 2 行", e.ActionsDoc);
        Has("不许保存", Named(e, "保存")!);
        Assert.IsNull(Named(e, "发送"));
    }

    [TestMethod] public void NotesOnAShippedFileGoBesideIt() {
        home.Put(Shipped, "点空单元格\n");
        home.Put("apps/excel/空单元格.md", "别的\n");
        home.Put(DeskEx.StatePath, $$"""{"installed":{"{{Shipped}}":"ab"},"edited":{},"seen":[]}""");
        var e = Make(tools: true);
        const string own = "apps/excel/空单元格(Excel)必读-自记.md";
        Same(["经验写入 " + own], Review(e));
        Review(e, "M\\" + Shipped.Replace('/', '\\').Replace("excel", "Excel"), "又一条");
        Review(e, own, "第三条");
        Assert.AreEqual("点空单元格\n", Read(Shipped));
        Starts("新经验\n（模型自记，", Read(own));
        Assert.AreEqual(4, Read(own).Split("（模型自记，").Length);
        Same(["经验写入 apps/excel/空单元格.md"], Review(e, "apps/excel/空单元格.md"));
        Has("- 空单元格(Excel)必读.md：点空单元格\n- 空单元格(Excel)必读-自记.md（补充上一个文件）：新经验", DeskEx.AppMemory(home.Path, "excel"));
    }

    [TestMethod] public void HalfACharacterDoesNotEmptyTheFile() {
        home.Put("apps/excel/a.md", "表头在第 2 行\n");
        Assert.ThrowsException<EncoderFallbackException>(() => Review(Make(tools: true), "apps/excel/a.md", "新经验\ud83d"));
        Assert.AreEqual("表头在第 2 行\n", Read("apps/excel/a.md"));
    }

    [TestMethod] public void GuidesComeWithTheWindowAndOnlyOnce() {
        static IReadOnlyList<KeyValuePair<string, string>> Guides(string app, string title) {   // one process may have windows of several kinds, and one kind several apps
            string? kind = app switch { "excel" or "et" => "sheets", "wps" => title.Contains(".ppt") ? "shapes" : "sheets", _ => null };
            return kind is null ? [] : [new(kind, $"{kind} 的做法"), new($"{kind}/{app}", $"{app} 的特点")];
        }
        var e = Make(tools: true, guides: Guides);
        string doc = e.ActionsDoc.Split("软件：excel。它的记忆：")[1];
        Assert.IsTrue(doc.EndsWith("\n\nsheets 的做法\n\nexcel 的特点", StringComparison.Ordinal), doc);
        string Switch(string title, string app) {
            window = (title, app);
            return e.Recall(e.D);
        }
        Assert.AreEqual("", Switch("a.xlsx - Excel", "excel"));
        string told = Switch("a.xls - WPS Office", "wps");
        Assert.IsTrue(told.EndsWith("\n\nwps 的特点", StringComparison.Ordinal), told);
        Assert.AreEqual("shapes 的做法\n\nwps 的特点", Switch("b.ppt - WPS Office", "wps"));
        Assert.AreEqual("", Switch("b.ppt - WPS Office", "wps"));
        Lacks("做法", Switch("c.txt", "notepad"));
        Lacks("shapes 的做法", e.ReviewDoc!);   // what is reviewed are the notes on the apps
    }

    [TestMethod] public async Task InstructionsReadAreNamedOnceTheyAreSummedUp() {
        string flow = home.Put("flows/周报.md", "写周报\n1. 等我看过再发"), skill = home.Put("skills/x/SKILL.md", "做法"), other = Path.Combine(Path.GetTempPath(), "不存在.md");
        var e = Make(tools: true);
        foreach (string path in (string[])[flow, flow, skill, other]) await e.Tool(new() { ["do"] = "read", ["path"] = path });
        Assert.AreEqual(2, e.Lost().Split('\n').Count(x => x.StartsWith("- ", StringComparison.Ordinal)), e.Lost());
        Has("周报.md", e.Lost());
        Lacks("等我看过", e.Lost());
        Assert.AreNotEqual(0, e.Tools!.Seen.Count);
        e.Compacted();
        Assert.AreEqual(0, e.Tools.Seen.Count);
        Has("周报.md", e.Lost());   // also with the next summary
    }

    [TestMethod] public void NoGuidesWithoutTheToolsTheyNeed() => Lacks("做法", Make(guides: (_, _) => [new("sheets", "做法")]).ActionsDoc);

    [TestMethod] public void NotesAreFiledByProcessNameAndListedOneByOne() {
        var e = Make(tools: true);
        Same(["经验写入 apps/powerpnt/经验.md"], Review(e, "apps/PowerPoint/经验.md", "# 移动形状：填坐标\n- 细节\n（模型自记，2026-12-30 画图时）"));
        Review(e, "apps/powerpnt/经验.md", "换图片：用右键菜单\n- 细节");
        Same(["powerpnt"], Directory.GetDirectories(home.At("apps")).Select(Path.GetFileName)!);
        Assert.AreEqual(3, Read("apps/powerpnt/经验.md").Split("（模型自记").Length);
        Has("- 经验.md：移动形状：填坐标\n  - 换图片：用右键菜单", DeskEx.AppMemory(home.Path, "powerpnt"));
        Lacks("动手前", e.ReviewDoc!);   // nothing is done any more
        Lacks("换图片", e.ReviewDoc!);   // PowerPoint has not come up in this task
        e.Recalled["powerpnt"] = "";
        Has("换图片", e.ReviewDoc!);   // as it is now, not as told earlier
    }

    [TestMethod] public void WithoutAReadableStateNotesAreAppended() {
        foreach (string? state in (string?[])[null, "{", "[]", """{"installed": 1}"""]) {
            home.Put(Shipped, "点空单元格\n");
            if (state is not null) home.Put(DeskEx.StatePath, state);
            Same(["经验写入 " + Shipped], Review(Make(tools: true)));
        }
    }
}

/// <summary>Reading and StoreApps of test_rules.py: what is about desk.py there.</summary>
[TestClass] public partial class RulesDeskTest {
    static IUIAutomationElement Element(string name, Rect at, bool offscreen = false, bool focus = false, params IUIAutomationElement[] kids) {
        var inside = Fake.Of<IUIAutomationElementArray>((m, a) => m == "Length" ? kids.Length : kids[(int)a[0]!]);
        return Fake.Of<IUIAutomationElement>((m, a) => m switch {
            "CachedBoundingRectangle" => at,
            "GetCachedChildren" => inside,
            "GetCachedPropertyValue" => (int)a[0]! switch { 30005 => name, 30003 => 50007, 30022 => offscreen, 30008 => focus, 30019 => false, _ => null },
            _ => null,
        });
    }

    sealed class Behind(IUIAutomation uia) : WindowReader(uia, 1, "") {
        public override List<nint> Tops() => [1];
        public override bool Ahead(nint h) => false;
        internal override nint Foreground() => 0;
    }

    [TestMethod] public void WhatIsOffscreenShowsOnlyInAnOpenList() {
        var opened = Element("字体", new(0, 0, 100, 200), focus: true, kids: [Element("宋体", new(10, 20, 90, 40), offscreen: true), Element("楷体", new(10, 220, 90, 240), offscreen: true)]);
        var shut = Element("字号", new(100, 0, 200, 200), kids: Element("五号", new(110, 20, 190, 40), offscreen: true));
        var root = Element("窗口", new(0, 0, 300, 300), kids: [opened, shut]);
        var request = Fake.Of<IUIAutomationCacheRequest>((_, _) => null);
        var d = new Behind(Fake.Of<IUIAutomation>((m, _) => m switch { "CreateCacheRequest" => request, "ControlViewCondition" => (nint)0, "ElementFromHandleBuildCache" => root, _ => null }));
        Same(["窗口", "字体", "宋体", "字号"], d.Read().Select(n => n.Name));
    }

    // Every store app shows in a window of the same process, which is not the app's own. These windows are real, as the search for
    // the one inside cannot be stood in for, but never shown, and on a desktop of their own.
    const string Frame = "applicationframehost", Core = "Windows.UI.Core.CoreWindow", Title = "SightPilot test 7f3a", Within = "SightPilot test frame";

    sealed class Running(Dictionary<nint, string> all) : Windows(new Halt()) {
        internal override string Process(nint h) => all.GetValueOrDefault(h, "");
    }

    /// <summary>Runs test on a thread whose windows nobody sees.</summary>
    static void Unseen(Action test) {
        Exception? wrong = null;
        nint desktop = 0;
        var thread = new Thread(() => {
            desktop = CreateDesktopW("sightpilot-" + Guid.NewGuid().ToString("N"), 0, 0, 0, 0x10000000, 0);
            try {
                Assert.IsTrue(desktop != 0 && SetThreadDesktop(desktop), "no desktop");
                test();
            } catch (Exception e) {
                wrong = e;
            }
        });
        thread.Start();
        thread.Join();   // its windows end with it
        CloseDesktop(desktop);
        if (wrong is not null) throw new AssertFailedException(wrong.ToString());
    }

    static unsafe nint Window(string kind, string title, nint within = 0) {
        fixed (char* name = kind) {
            var c = new WindowClass { Proc = NativeLibrary.GetExport(NativeLibrary.Load("user32"), "DefWindowProcW"), Name = (nint)name };
            RegisterClassW(ref c);   // fails if it is there already
        }
        nint h = CreateWindowExW(0, kind, title, within != 0 ? 0x40000000u : 0x80000000, 0, 0, 9, 9, within, 0, 0, 0);   // WS_CHILD, WS_POPUP
        Assert.AreNotEqual(0, h);
        return h;
    }

    [TestMethod] public void EachStoreAppGoesByItsOwnName() => Unseen(() => {
        nint one = Window(Within, "a"), two = Window(Within, "b"), plain = Window(Within, "c");
        var w = new Running(new() { [one] = Frame, [two] = Frame, [plain] = "excel", [Window(Core, "", one)] = "systemsettings", [Window(Core, "", two)] = "calculatorapp" });
        Same(["systemsettings", "calculatorapp", "excel"], ((nint[])[one, two, plain]).Select(w.ExeOf));
    });

    [TestMethod] public void MinimizedOrJustStartedItsWindowIsNotInsideYet() => Unseen(() => {
        nint frame = Window(Within, Title);
        Assert.AreEqual("calculatorapp", new Running(new() { [frame] = Frame, [Window(Core, Title)] = "calculatorapp" }).ExeOf(frame));
    });

    [TestMethod] public void TheSharedNameIsNeverGiven() => Unseen(() => {
        nint frame = Window(Within, Title);
        Assert.AreEqual("", new Running(new() { [frame] = Frame }).ExeOf(frame));
    });

    [TestMethod] public void NamesPeopleUse() => Assert.AreEqual(("calculatorapp", "systemsettings"), (DeskEx.AppExe["计算器"], DeskEx.AppExe["设置"]));

    struct WindowClass {
        public uint Style;
        public nint Proc;
        public int Extra, WindowExtra;
        public nint Instance, Icon, Cursor, Background, Menu, Name;
    }

    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetThreadDesktop(nint desktop);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseDesktop(nint desktop);
    [LibraryImport("user32")] private static partial ushort RegisterClassW(ref WindowClass c);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint ex, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint with);
}
