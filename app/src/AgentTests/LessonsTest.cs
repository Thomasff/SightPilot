using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>What is learned from the tasks of a conversation: when the model is asked, what it is told and what is written.</summary>
[TestClass] public sealed class HostLessonsTest : HostPlay, IDisposable {
    readonly TempFolder home = new();
    int clock = 1000;

    public void Dispose() => home.Dispose();

    string Home => home.At("memory");
    string Trace(string conversation = "c1") => home.At($"history/{conversation}/trace.jsonl");
    JsonObject E(string kind, params (string Key, JsonNode? Value)[] more) => Obj([("time", clock++), ("task", "t1"), ("kind", kind), .. more]);
    JsonObject Trouble(string of) => E("trouble", ("of", of));
    JsonObject Used(params string[] apps) => E("used", ("apps", new JsonArray([.. apps.Select(a => JsonValue.Create(a))])));
    Lessons Read(params JsonObject[] entries) => Lessons.Read(home.Put("history/c1/trace.jsonl", string.Join('\n', entries.Select(e => PyJson.Write(e))) + "\n"))!;
    static JsonObject Items(params JsonObject[] items) => Obj(("items", new JsonArray([.. items])));
    static JsonObject Tip(string title, string text = "- 细节", string? app = "excel", string? replace = null) =>
        Obj(("kind", "经验"), ("app", app), ("title", title), ("text", text), ("replace", replace));
    string[] Files(string folder) => Directory.Exists(home.At(folder)) ? [.. Directory.GetFiles(home.At(folder)).Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase)!] : [];

    [TestMethod] public void EnoughTroubleOrANote() {
        foreach (var (reports, misses, enough) in ((int, int, bool)[])[(0, 0, false), (1, 0, false), (1, 1, true), (2, 0, true), (0, 2, false), (0, 3, true)])
            Assert.AreEqual(enough, Read([.. Enumerable.Range(0, reports).Select(_ => Trouble("report")), .. Enumerable.Range(0, misses).Select(_ => Trouble("act"))]).Enough, $"{reports} {misses}");
        Assert.IsTrue(Read(E("note", ("text", "线索"))).Enough);
        Assert.IsFalse(Read(E("start", ("text", "a")), E("user", ("text", "b")), E("user", ("text", "c")), E("user", ("text", "d"))).Enough);   // giving the next step is no trouble
    }

    [TestMethod] public void OnlyWhatCameSinceTheLastTime() {
        var before = E("note", ("text", "旧的"));
        var late = E("start", ("text", "整理时开始的"));
        var l = Read(before, late, E("learned", ("upTo", before["time"]!.DeepClone())), E("note", ("text", "新的")));
        Same(["新的"], l.Notes);
        Has("整理时开始的", string.Join('\n', l.Rows));   // it began while the model was still being asked
        Assert.AreEqual(1003.0, l.UpTo);
        Assert.IsNull(Lessons.Read(home.At("history/没有/trace.jsonl")));
    }

    [TestMethod] public void WhatTheModelIsTold() {
        home.Put("memory/偏好.md", "叫我老王");
        home.Put("memory/apps/excel/a.md", "用户写的标题\n用户写的细节\n");
        home.Put("memory/apps/excel/b-自记.md", "旧经验\n- 旧细节\n（模型自记，2026-12-20）\n");
        var l = Read(E("start", ("text", "调列宽")), E("understood"), E("act", ("act", Click("A")), ("window", "预算 - Excel")), E("acted", ("ok", false), ("note", "点错了")),
            E("report", ("why", "找不到")), Trouble("report"), E("note", ("text", "用格式菜单")), E("user", ("text", "闲聊")), E("ignored"), Used("excel"), E("start", ("text", "再来")));
        var asked = l.Ask(Home).ConvertAll(Content);
        string record = asked[0], ask = asked[1];
        foreach (string part in (string[])["用户：调列宽", "窗口：预算 - Excel", "没做成 {\"do\": \"click\"", "点错了", "卡住了：找不到", "用户：再来"]) Has(part, record);
        Lacks("闲聊", record);
        StringStarts("【整理经验】", ask);
        foreach (string part in (string[])["  - 用格式菜单", "选）：excel", "[excel] 旧经验\n- 旧细节", "叫我老王", "用户写的标题"]) Has(part, ask);
        Lacks("用户写的细节", ask);
        Assert.AreEqual("review", Model.PurposeOf(l.Ask(Home)));
    }

    [TestMethod] public void ALongRecordKeepsItsEnd() {
        var l = Read([.. Enumerable.Range(0, 200).Select(i => E("user", ("text", $"{i}#" + new string('长', 1000))))]);
        string record = Content(l.Ask(Home)[0]);
        Assert.IsTrue(record.Length < 31000, $"{record.Length}");
        Has("更早的省略", record);
        Has("199#", record);
        Lacks("：0#", record);
    }

    [TestMethod] public void WhatWasNotMeantForItIsLeftOut() {
        var rows = Read(E("start", ("text", "a")), E("understood"), E("user", ("text", "旁人一")), E("mark", ("text", "好的")), E("user", ("text", "旁人二")), E("ignored"), E("user", ("text", "b"))).Rows;
        Same(["—— 新的任务 ——", "用户：a", "告诉用户：好的", "用户：b"], rows);
    }

    [TestMethod] public void OneThatCannotBeWrittenDoesNotStopTheOthers() {
        home.Put("memory/apps/word", "x");
        var told = Read(Used("word", "excel")).Keep(Home, Items(Tip("一", app: "word"), Tip("二")));
        Has("第 1 条没写成", told[0]);
        Same(["二-自记.md"], Files("memory/apps/excel"));
    }

    [TestMethod] public void TheFirstStepsTeachNothing() => Assert.IsFalse(Read(E("start", ("text", "a"), ("tour", true)), E("note", ("text", "x")), Trouble("report"), Trouble("act")).Enough);

    [TestMethod] public void EachTipIsAFileAndTheRestIsProposed() {
        var l = Read(Used("excel", "chrome"));
        var told = l.Keep(Home, Items(Tip("调列宽：用格式菜单", app: "EXCEL.EXE"), Tip("调列宽：用格式菜单", "- 另一条"), Tip("a/b:c?"), Tip("没人用过", app: "../x"), Tip("没写软件", app: null), Tip("", "x"),
            Obj(("kind", "偏好"), ("title", "合计写成总计"), ("text", "- 都这样"), ("why", "改口\n两次")), Obj(("kind", "流程"), ("title", "周报"), ("text", "1. 打开")), Obj(("kind", "x"), ("title", "y"), ("text", "z"))));
        Same(["a b c-自记.md", "调列宽：用格式菜单 2-自记.md", "调列宽：用格式菜单-自记.md"], Files("memory/apps/excel"));
        StringStarts("调列宽：用格式菜单\n- 细节\n（模型自记，", File.ReadAllText(home.At("memory/apps/excel/调列宽：用格式菜单-自记.md")));
        Assert.AreEqual(4, told.Count(x => x.Contains("未写入")));
        var proposed = Files("memory/提案").Select(f => File.ReadAllText(home.At("memory/提案/" + f))).ToList();
        Assert.AreEqual("类别：偏好\n位置：偏好.md\n来源：改口 两次\n内容：\n合计写成总计\n- 都这样\n", proposed[0]);
        Has("位置：flows/周报.md", proposed[1]);
        Same(["整理的输出格式不对"], l.Keep(Home, Obj(("items", "x"))));
        Has("- 调列宽：用格式菜单-自记.md：调列宽：用格式菜单", DeskEx.AppMemory(Home, "excel"));
    }

    [TestMethod] public void OnlyItsOwnAreReplacedAndTheOldOnesKept() {
        home.Put("memory/apps/excel/a.md", "用户的\n- x\n");
        home.Put("memory/apps/excel/b.md", "用户写在前面\n接着自记的\n（模型自记，2026-12-20）\n后一条\n- y\n（模型自记，2026-12-21）\n");
        home.Put("memory/apps/excel/c-自记.md", "单独一条\n（模型自记，2026-12-22）\n");
        home.Put("memory/apps/excel/e-自记.md", "改过的\n（用户改过，2026-12-22）\n");
        home.Put("memory/apps/excel/d-自记.md", "第三条\n（模型自记，2026-12-22）\n");
        home.Put("memory/apps/excel/f-自记.md", "第一条\n（模型自记，2026-12-22）\n用户补的\n");
        var l = Read(Used("excel"));
        l.Keep(Home, Items(Tip("新0", replace: "第一条"), Tip("新1", replace: "用户的"), Tip("新2", replace: "用户写在前面"), Tip("新3", replace: "后一条"), Tip("新4", replace: "单独一条"), Tip("新5", replace: "第三条"), Tip("新6", replace: "改过的")));
        Same(["a.md", "b.md", "e-自记.md", "f-自记.md", "新0-自记.md", "新1-自记.md", "新2-自记.md", "新3-自记.md", "新4-自记.md", "新5-自记.md", "新6-自记.md"], Files("memory/apps/excel"));
        Assert.AreEqual("用户写在前面\n接着自记的\n（模型自记，2026-12-20）\n后一条\n- y\n（模型自记，2026-12-21）\n", File.ReadAllText(home.At("memory/apps/excel/b.md")));
        Assert.AreEqual(2, Files("memory-replaced").Length);
        Has("单独一条\n（模型自记，2026-12-22）", File.ReadAllText(home.At("memory-replaced/" + Files("memory-replaced")[0])));
    }

    static void StringStarts(string part, string text) => Assert.IsTrue(text.StartsWith(part, StringComparison.Ordinal), text);

    [TestMethod] public void WhatTheUserChangedIsTheirs() {
        home.Put("memory/apps/excel/e-自记.md", "改过的\n（用户改过，2026-12-22）\n自记的\n（模型自记，2026-12-22）\nMine\n(changed by the user, 2026-12-22)\n");
        Same([], Lessons.Owned(Home, "excel").Select(x => x.Title));
        home.Put("memory/apps/excel/g.md", "用户写的一行（用户改过）\n第二行\n");
        Has("- g.md：用户写的一行（用户改过）", DeskEx.AppMemory(Home, "excel"));
        Lacks("  - 第二行", DeskEx.AppMemory(Home, "excel"));
        Has("- e-自记.md：改过的\n  - 自记的\n  - Mine", DeskEx.AppMemory(Home, "excel"));
        Read(Used("excel")).Keep(Home, Items(Tip("新", replace: "改过的")));
        Has("改过的", File.ReadAllText(home.At("memory/apps/excel/e-自记.md")));
    }

    [TestMethod] public void HowMuchOfItIsShown() {
        string title = string.Concat(Enumerable.Repeat("长", 79)) + "𠀀";
        home.Put("memory/apps/word/a.md", title + "多的\n");
        Assert.AreEqual($"M\\apps\\word\\：\n- a.md：{title}", DeskEx.Listing(Home, "apps/word"));
        for (int i = 1; i <= 125; i++) home.Put($"memory/apps/excel/{i:000}.md", $"第 {i:000} 条\n");
        string all = DeskEx.Listing(Home, "apps/excel");
        Has("第 125 条", all);
        Lacks("其余用 list", all);
        home.Put("memory/apps/excel/126.md", "第 126 条\n");
        all = DeskEx.Listing(Home, "apps/excel");
        Lacks("第 126 条", all);
        Has("…（共 126 个，其余用 list 查看）", all);
        home.Put("memory/apps/ppt/b.md", string.Concat(Enumerable.Range(1, 122).Select(i => $"第 {i:000} 条\n（模型自记，2026-12-20）\n")));
        all = DeskEx.Listing(Home, "apps/ppt");
        foreach (string there in (string[])["第 001 条", "第 003 条", "第 122 条"]) Has(there, all);
        Lacks("第 002 条", all);
    }

    [TestMethod] public void WhenThereAreTooManySomeArePutAway() {
        for (int i = 1; i <= 118; i++) home.Put($"memory/apps/excel/{i:000}-自记.md", $"第 {i:000} 条\n（模型自记，2026-12-20）\n");
        home.Put("memory/apps/excel/a.md", "用户的\n");
        Assert.IsNull(Lessons.TooMany(Home, "excel"));
        home.Put("memory/apps/excel/b.md", "用户的 2\n");
        var own = Lessons.TooMany(Home, "excel")!;
        Assert.AreEqual(118, own.Count);
        Has("\n118. 第 118 条", Content(Lessons.AskAway("excel", own)[0]));
        Lacks("用户的", Content(Lessons.AskAway("excel", own)[0]));
        Lacks("其余用 list", DeskEx.AppMemory(Home, "excel"));
        home.Put("memory/apps/excel/收起/001-自记.md", "早先收起的\n（模型自记，2026-12-01）\n");
        home.Put("memory/apps/excel/005-自记.md", "第 005 条\n（用户改过，2026-12-21）\n");   // meanwhile
        File.Delete(home.At("memory/apps/excel/006-自记.md"));
        var picks = new JsonArray([0, 119, "x", 1.5, 1, .. Enumerable.Range(1, 30).Select(i => JsonValue.Create(i))]);
        Assert.AreEqual("收起了 18 条", Lessons.PutOnShelf(own, Obj(("away", picks))));
        Assert.AreEqual(19, Files("memory/apps/excel/收起").Length);
        string told = DeskEx.AppMemory(Home, "excel");
        Has(@"另有 19 条收起的，在 M\apps\excel\收起\，需要时用 list 查看", told);
        Lacks("第 020 条", told);
        Has("第 021 条", told);
        Assert.IsNull(Lessons.TooMany(Home, "excel"));
    }

    // ---------- when ----------

    double after = 0.3, catchUp = 60, left = 0;
    protected override void Prepare(Host h) => (h.LearnAfterS, h.CatchUpS, h.LeftS) = (after, catchUp, left);

    const string Learned = """{"items":[{"kind":"经验","app":"excel","title":"学到的","text":"- 细节"}]}""";
    static readonly string Noted = Slow(Click("A")).TrimEnd('}') + ""","note":"线索"}""";

    sealed class InExcel(IUi ui) : Ex(ui) {
        public override IEnumerable<string> Apps => ["excel"];
    }

    Host Go(Script script, bool tour, params Timed[] timed) {
        Directory.CreateDirectory(home.At("history"));
        desk.Make = ui => new InExcel(ui);
        return Play(script, [At(0, Conversation("c1")), .. timed], setup: Obj(("home", Home), ("tour", tour)));
    }

    List<JsonObject> Logged(string conversation = "c1") => [.. File.ReadAllLines(Trace(conversation)).Select(x => PyJson.Parse(x)!.AsObject()).Where(e => S(e["kind"]) == "learned")];

    [TestMethod] public void OnceTheUserHasNothingMore() {
        Go(new(Noted, DONE, Slow(Click("B")), DONE, Learned), false, At(0.05, SAY), At("done", Say("再做")), Once(() => File.Exists(Trace()) && Logged().Count > 0, () => { }));
        Assert.AreEqual(5, model.Asked.Count);   // one time for both tasks
        Has("用户：再做", Content(model.Asked[4][0]));
        Same(["学到的-自记.md"], Files("memory/apps/excel"));
        Assert.IsFalse(Lessons.Read(Trace())!.Enough);
    }

    [TestMethod] public void EveryTenthTimeTheUserSpeaksUpItIsReminded() {
        after = 60;
        Go(new(Slow(Click("B")), DONE), false, At(0.01, () => {
            for (int i = 0; i < 9; i++) Assert.IsFalse(host.Interjection());
        }), At(0.05, SAY), At("working", Say("点 B")));
        string[] tails = [.. model.Asked.Select(x => Content(x[^1]))];
        Assert.AreEqual(1, tails.Count(x => x.Contains("就加 \"note\"")), string.Join('\n', tails));
        Assert.IsFalse(host.Interjection());
    }

    [TestMethod] public void NotAskedWithoutAReasonOrAfterTheFirstSteps() {
        Go(new(Slow(Click("A")), DONE), false, At(0.05, SAY), At(1.2, () => { }));
        Assert.AreEqual(2, model.Asked.Count);
        Go(new(Noted, DONE), true, At(0.05, SAY), At(1.2, () => { }));
        Assert.AreEqual(2, model.Asked.Count);
    }

    [TestMethod] public void WhenAnotherConversationIsOpened() {
        after = 60;
        Go(new(Noted, DONE, Learned), false, At(0.05, SAY), At("done", Conversation("c2")), Once(() => File.Exists(Trace()) && Logged().Count > 0, () => { }));
        Assert.AreEqual(1, Logged().Count);
        Same(["学到的-自记.md"], Files("memory/apps/excel"));
    }

    [TestMethod] public void NotSentOnceTheConversationIsDeleted() {
        (after, left) = (60, 0.3);
        Go(new(Noted, DONE, Learned), false, At(0.05, SAY), At("done", Conversation("c2")), Once(() => host.Conversation == "c2", () => Directory.Delete(Path.GetDirectoryName(Trace())!, true)), At(1.5, () => { }));
        Assert.AreEqual(2, model.Asked.Count);
        Assert.IsFalse(File.Exists(Trace()));
    }

    [TestMethod] public void AnEmptyAnswerIsNotPaidForAgain() {
        catchUp = 0.1;
        Read(E("start", ("text", "a")), E("note", ("text", "线索")), Used("excel"));
        Go(new(""), false, Once(() => Logged().Count > 0, () => { }));
        Assert.IsFalse(Lessons.Read(Trace())!.Enough);
    }

    [TestMethod] public void WhatWasLeftWhenTheAppWasClosed() {
        catchUp = 0.1;
        Read(E("start", ("text", "a")), E("note", ("text", "线索")), Used("excel"));
        Go(new(Learned), false, Once(() => Logged().Count > 0, () => { }));
        Same(["学到的-自记.md"], Files("memory/apps/excel"));
    }

    [TestMethod] public void WithoutAnAnswerItIsAskedAnotherTime() {
        catchUp = 0.1;
        Read(E("start", ("text", "a")), E("note", ("text", "线索")), Used("excel"));
        Go(new("http-500"), false, At(0.6, () => { }));
        Assert.AreEqual((1, 0), (model.Asked.Count, Logged().Count));
        Assert.IsTrue(Lessons.Read(Trace())!.Enough);
    }
}
