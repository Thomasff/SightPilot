using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>A task that was not done when the core broke down, or the app was closed. The Python tests of the same names have
/// a whole host write the trace, as those in LeftHostTest.cs do; here the lines it writes are put down by hand.</summary>
[TestClass]
public class LeftTest {
    static JsonObject E(string json) => PyJson.Parse(json)!.AsObject();

    static string Said(string text, string more = "") => $$"""{"kind": "user", "text": "{{text}}"{{more}}}""";
    static string Begun(string target) => $$"""{"kind": "act", "act": {"do": "click", "target": "{{target}}"}, "v": 1, "window": "预算.xlsx - Excel"}""";
    static string Done(string note) => $$"""{"kind": "acted", "ok": true, "note": "{{note}}"}""";
    static string[] Did(string what, string note = "好") => [Begun(what), Done(note)];
    static string Reply(string act) => PyJson.Write(new JsonObject {
        ["kind"] = "reply", ["layer"] = "slow", ["v"] = 1, ["raw"] = $$"""{"intent": "做事", "done_when": "做完", "plan": ["第一步", "第二步"], "act": {{act}}, "mark": null}""", ["ms"] = 5 });
    static string Status(string kind, string status) => $$"""{"kind": "{{kind}}", "status": "{{status}}"}""";
    const string Start = """{"kind": "start", "at": 5, "text": "做事", "voice": false}""", Call = """{"kind": "call", "layer": "slow", "v": 1}""", Again = """{"kind": "again"}""",
        Stop = """{"kind": "stop"}""", Closing = """{"kind": "stop", "closing": true}""";

    static string Trace(string task, params string[] entries) =>
        string.Concat(entries.Select(e => PyJson.Write(new JsonObject([new("time", 1), new("task", task), .. E(e).Select(p => new KeyValuePair<string, JsonNode?>(p.Key, p.Value?.DeepClone()))])) + "\n"));

    static Left? Read(string trace) {
        using var dir = new TempFolder();
        return Left.Read(dir.Put("trace.jsonl", trace));
    }

    static int Times(string text, string part) => text.Split(part).Length - 1;

    // The part that went wrong in all of these: the click on 崩 never got a result.
    static readonly string[] Broken = [Start, Call, Reply("""{"do": "click", "target": "崩"}"""), Begun("崩")];

    [TestMethod] public void ItGoesOnWithWhatWasDone() {
        var left = Read(Trace("t1", [Start, Call, Reply("""{"do": "click", "target": "A"}"""), """{"kind": "mark", "target": null, "text": "先点 A"}""", .. Did("A", "已点击"), .. Broken[1..]]))!;
        string told = left.Opening();
        foreach (string x in (string[])["「做事」", "\"target\": \"A\"}：已点击", "你告诉用户：先点 A", "\"plan\": [\"第一步\", \"第二步\"]", "预算.xlsx - Excel"]) Assert.AreEqual(1, Times(told, x), x);
        StringAssert.Matches(told, new("""中断时正在执行 \{"do": "click", "target": "崩"\}.*没有记下结果"""));
        Assert.AreEqual(("t1", "做事", 5), (left.Task, left.Title, left.At!.GetValue<int>()));
        CollectionAssert.AreEqual(new[] { "用户：「做事」" }, left.Said.Select(x => x.Text).ToArray());
    }

    [TestMethod] public void OneThatEndedIsNotToldOf() {
        Assert.IsNull(Read(Trace("t1", [Start, Call, .. Did("A"), Call, Status("idle", "done"), Status("end", "done")])));
        Assert.IsNull(Read(Trace("t1", [Start, Call, Begun("慢"), Stop, Status("end", "stopped")])));
        Assert.IsNull(Read(Trace("t1", Broken) + Trace("t2", Start, Call, """{"kind": "leave"}""")));   // only the latest counts
        Assert.IsNull(Read(""));
        Assert.IsNull(Left.Read(@"C:\none\trace.jsonl"));
    }

    [TestMethod] public void DoneButStillOpenForACorrection() {
        string[] entries = [Start, Call, Status("idle", "done")];
        Assert.IsNull(Read(Trace("t1", entries)));
        Assert.IsNull(Read(Trace("t1", [.. entries, Closing, Status("end", "stopped")])));
        Assert.IsNotNull(Read(Trace("t1", [.. entries, Said("再改改")])));
    }

    [TestMethod] public void ClosingTheAppInTheMiddle() => Assert.IsNotNull(Read(Trace("t1", Start, Call, Begun("慢"), Closing, Status("end", "stopped"))));

    [TestMethod] public void WhileSomebodyElseHasItOpen() {
        using var dir = new TempFolder();
        string file = dir.Put("trace.jsonl", Trace("t1", Broken));
        using (new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) Assert.IsNotNull(Left.Read(file));   // as the core writes to it
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.IsNull(Left.Read(file));
        Assert.IsNull(Left.Read(dir.Path));
    }

    [TestMethod] public void TheUserDoesNotWantIt() => Assert.IsNull(Read(Trace("t1", [.. Broken, Stop])));

    [TestMethod] public void NewWordsTakeItsPlace() {
        StringAssert.Matches(Read(Trace("t1", Broken))!.Brief(), new("这件事没做完.*\"target\": \"崩\""));
        Assert.IsNull(Read(Trace("t1", Broken) + Trace("t2", [Start, Call, .. Did("B"), Status("idle", "done"), Status("end", "done")])));
    }

    [TestMethod] public void BrokenOffTwice() {
        string Write(string file) => $$$"""{"kind": "act", "act": {"do": "write", "path": "{{{file}}}", "content": "一"}}""";
        string told = Read(Trace("t1", [Start, Call, Reply("null"), Write("a.txt"), Done("写好了"), .. Broken[1..], Again, Call, Reply("null"), Write("b.txt"), Done("写好了"), .. Broken[1..]]))!.Opening();
        CollectionAssert.AreEqual(new[] { 1, 1, 1, 1, 2 }, new[] { "「做事」", "a.txt", "b.txt", "\"plan\"", "没有记下结果" }.Select(x => Times(told, x)).ToArray());
    }

    [TestMethod] public void WordsNobodyTookUp() {
        string told = Read(Trace("t1", Start, Call, """{"kind": "understood"}""", Begun("慢"), Said("改点 B"), Call, Closing, Status("end", "stopped")))!.Opening();
        Assert.IsTrue(told.IndexOf("「做事」", StringComparison.Ordinal) < told.IndexOf("「改点 B」", StringComparison.Ordinal));
        StringAssert.Contains(told, "最后说的话你还没有照着做");
    }

    [TestMethod] public void AJobInTheSameFileAndALineCutInTheMiddle() {
        string told = Read(Trace("t1", Broken[..2]) + Trace("a1", Did("后台的")) + "{\"time\": 1, \"task\": \"t1\", \"ki\n" + Trace("t1", Did("发送", "已点击")) + Trace("a1", Status("end", "done")) + "{\"time\"")!.Opening();
        StringAssert.Contains(told, "\"target\": \"发送\"}：已点击");
        Assert.IsFalse(told.Contains("后台的"));
    }

    static string Told(params string[] entries) => new Left([.. new[] { """{"kind": "start", "text": "整理表格", "at": 5}""" }.Concat(entries).Select(x => {
        var e = E(x);
        e["task"] = "t1";
        return e;
    })]).Opening();

    static void Has(string told, params (string Text, bool Is)[] wanted) {
        foreach (var (text, there) in wanted) Assert.AreEqual(there, told.Contains(text), text);
    }

    [TestMethod] public void ASummaryTakesThePlaceOfWhatItSumsUp() {
        const string begun = """{"kind": "summarizing"}""";
        string Summary(string text) => $$"""{"kind": "summarized", "text": "{{text}}"}""";
        Has(Told([begun, Summary("第一份"), .. Did("甲"), Said("用蓝色"), begun, .. Did("乙"), Summary("第二份"), .. Did("丙")]),
            ("第一份", false), ("甲", false), ("「用蓝色」", true), ("第二份", true), ("乙", true), ("丙", true), ("「整理表格」", true));
        Has(Told(begun, """{"kind": "no_summary", "text": ""}""", """{"kind": "act", "act": {"do": "click"}}"""), ("没有记下", true));
    }

    [TestMethod] public void LongOnesLoseTheOldestButNoWords() {
        string told = Told([.. Did("最早"), Said("用蓝色"), .. Enumerable.Range(0, 40).SelectMany(i => Did($"第{i}个", new('长', 1000))), .. Did("最后", new('很', 9000))]);
        Assert.IsTrue(PyText.Len(told) < Left.Story + 2000);
        Has(told, ("最早", false), ("「整理表格」", true), ("「用蓝色」", true), ("最后", true), ("省略", true));
    }

    [TestMethod] public void WordsThatWereNotMeantForUs() => Has(
        Told("""{"kind": "understood"}""", Said("晚上吃什么", ", \"voice\": true"), """{"kind": "ignored"}""", Said("快点", ", \"voice\": true")), ("晚上吃什么", false), ("（语音）：「快点」", true));

    [TestMethod] public void WhatTheUserWasAsked() {
        string[] ask = ["""{"kind": "mark", "text": "删哪一行？"}""", Status("idle", "waiting")];
        Has(Told(ask), ("还没有回答", true));
        Has(Told([.. ask, Said("第二行")]), ("还没有回答", false));
    }

    [TestMethod] public void LookingAndWaitingDoNoHarm() {
        foreach (string act in (string[])["""{"do": "look"}""", """{"do": "view"}""", """{"do": "wait", "s": 3}"""]) Has(Told($$"""{"kind": "act", "act": {{act}}}"""), ("没有记下", false));
    }

    [TestMethod] public void ATaskTheBackgroundBegan() {
        var left = new Left([E("""{"task": "t1", "kind": "start", "text": "重启软件", "at": 5, "opening": "后台 a1 做完了", "words": ["改端口，再重启"]}""")]);
        CollectionAssert.AreEqual(new[] { "改端口，再重启" }, left.Words.ToArray());
        Assert.AreEqual("重启软件", left.Title);
        Has(left.Opening(), ("后台 a1 做完了", true), ("「改端口，再重启」", true));
    }

    static JsonNode? Tried(Func<JsonNode?> ask) {
        try {
            return ask();
        } catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException) {
            return new JsonObject { ["raises"] = true };
        }
    }

    /// <summary>A long text as its length and hash.</summary>
    static JsonNode Short(string s) => PyText.Len(s) <= 40 ? s : new JsonArray(PyText.Len(s), Convert.ToHexStringLower(MD5.HashData(MemoryMarshal.AsBytes(s.AsSpan()))));

    static JsonNode Texts(IEnumerable<string> all) => new JsonArray([.. all.Select(Short)]);

    [TestMethod] public void AsInPython() {
        using var dir = new TempFolder();
        Golden.Check("left", q => {
            using var raw = new MemoryStream();
            using (var packed = new ZLibStream(new MemoryStream(Convert.FromBase64String(q!.GetValue<string>())), CompressionMode.Decompress)) packed.CopyTo(raw);
            string file = dir.Put($"{Guid.NewGuid():n}.jsonl", raw.ToArray());
            return Tried(() => Left.Read(file) is not { } left ? null : new JsonObject {
                ["task"] = left.Task, ["at"] = left.At?.DeepClone(), ["title"] = Short(left.Title), ["words"] = Texts(left.Words), ["said"] = Texts(left.Said.Select(x => x.Text)),
                ["opening"] = Tried(() => Short(left.Opening())), ["brief"] = Tried(() => Short(left.Brief())),
            });
        }, 4);
    }
}
