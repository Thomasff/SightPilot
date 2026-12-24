using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>The test of TraceTest in test_host.py that also needs a Session. The others are in TraceTest.</summary>
[TestClass] public class HostTraceTest : HostPlay {
    sealed class Cutting : Executor {
        static readonly HashSet<string> Batch = ["click"];
        public override string ActionsDoc => "";
        public override IReadOnlySet<string>? BatchVerbs => Batch;
        public override Task<string> View() => Task.FromResult("界面");
        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) => Task.FromResult(new Acted(S(a["target"]) != "B", ""));
        public override Task<string?> Mark(JsonObject m) => Task.FromResult<string?>(null);
    }

    [TestMethod] public void AListCutShortDoesNotEndTheTask() {
        using var home = new TempFolder();
        Directory.CreateDirectory(home.At("history"));
        var trace = new Trace(Obj(("home", home.At("memory"))), "c1", "t1");
        var replies = new Queue<string>([Slow(new JsonArray(Click("A"), Click("B"), Click("C")), null, "做"), DONE]);
        string? end = null;
        Loop.Run(async () => end = await new Session("目标", new Cutting(), (_, _, _, _) => Task.FromResult(new Reply(replies.Dequeue())),
            new() { Hook = (_, e) => trace.Write(e), IdleS = 0.01 }, pace).Run());
        Assert.AreEqual("done", end);
        var lines = File.ReadAllLines(home.At("history/c1/trace.jsonl")).Select(x => PyJson.Parse(x)!).ToList();
        SameJson(new JsonArray(3), new JsonArray([.. lines.Where(x => S(x["kind"]) == "cut").Select(x => x["at"]!.DeepClone())]));
    }
}
