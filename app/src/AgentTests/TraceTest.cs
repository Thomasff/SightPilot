using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>TraceTest of test_host.py.</summary>
[TestClass] public class TraceTest {
    static JsonObject Setup(TempFolder home) => new() { ["home"] = home.At("memory") };
    static JsonObject Entry(string kind) => new() { ["kind"] = kind };
    static List<JsonNode> Lines(string file) => [.. File.ReadAllText(file).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => PyJson.Parse(x)!)];

    [TestMethod] public void WrittenBesideTheHistoryOnly() {
        using var home = new TempFolder();
        new Trace(Setup(home), "c1", "t1").Write(Entry("act"));
        Assert.AreEqual(0, Directory.GetFileSystemEntries(home.Path).Length);
        home.Put("trace/c0.jsonl", "{}");   // where they were before
        home.Put("trace/c9.jsonl", "{}");
        home.Put("history/c0.json", "{}");
        new Trace(Setup(home), "c1", "t1").Write(new() { ["kind"] = "acted", ["note"] = "没做成" });
        var line = Lines(home.At("history/c1/trace.jsonl")).Single();
        Assert.AreEqual(("t1", "没做成"), ((string)line["task"]!, (string)line["note"]!));
        CollectionAssert.AreEqual(new[] { "time", "task", "kind", "note" }, line.AsObject().Select(p => p.Key).ToArray());
        Assert.AreEqual("{}", File.ReadAllText(home.At("history/c0/trace.jsonl")));
        Assert.IsTrue(File.Exists(home.At("trace/c9.jsonl")));   // of no conversation there is
    }

    [TestMethod] public void ALineCutInTheMiddleDoesNotSpoilTheNext() {
        using var home = new TempFolder();
        string file = home.Put("history/c1/trace.jsonl", "{\"kind\": \"act\"}\n{\"kind\": \"ac");
        new Trace(Setup(home), "c1", "t1").Write(Entry("acted"));
        Assert.AreEqual("acted", (string)PyJson.Parse(File.ReadAllLines(file)[^1])!["kind"]!);
    }

    [TestMethod] public void AnActionIsOnTheDiskBeforeItBegins() {
        using var home = new TempFolder();
        Directory.CreateDirectory(home.At("history"));
        int synced = 0;
        var trace = new Trace(Setup(home), "c1", "t1") { Sync = _ => synced++ };
        trace.Write(Entry("call"));
        Assert.AreEqual(0, synced);
        trace.Write(Entry("act"));
        Assert.AreEqual(1, synced);
    }

    [TestMethod] public void HalfAnEmojiDoesNotEndIt() {
        using var home = new TempFolder();
        Directory.CreateDirectory(home.At("history"));
        var trace = new Trace(Setup(home), "c1", "t1");
        trace.Write(new() { ["kind"] = "act", ["act"] = new JsonObject { ["do"] = "type", ["text"] = "好\ud83d" } });
        trace.Write(Entry("acted"));
        var lines = Lines(home.At("history/c1/trace.jsonl"));
        CollectionAssert.AreEqual(new[] { "act", "acted" }, lines.Select(x => (string)x["kind"]!).ToArray());
        Assert.AreEqual("好?", (string)lines[0]["act"]!["text"]!);
    }

    [TestMethod] public void TheLatestTwentyAreKept() {
        using var home = new TempFolder();
        for (int i = 0; i < 25; i++) File.SetLastWriteTimeUtc(home.Put($"history/k{i}/trace.jsonl", "{}\n"), new DateTime(2026, 1, 1 + i, 0, 0, 0, DateTimeKind.Utc));
        new Trace(Setup(home), "k3", "t1").Write(Entry("act"));
        var left = Directory.GetDirectories(home.At("history")).Where(d => File.Exists(Path.Combine(d, "trace.jsonl"))).Select(Path.GetFileName).ToHashSet();
        Assert.IsTrue(left.SetEquals([.. Enumerable.Range(6, 19).Select(i => $"k{i}"), "k3"]));
    }
}
