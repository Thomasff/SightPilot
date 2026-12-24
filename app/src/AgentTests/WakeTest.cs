using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

[TestClass]
public class WakeTest {
    static (bool? Meant, List<List<JsonObject>> Seen) Ask(string?[] replies, (string, string)? last = null, string? task = null) {
        var seen = new List<List<JsonObject>>();
        bool? meant = null;
        Loop.Run(async () => meant = await Wake.Addressed([.. replies.Select(reply => (AskShort)(async (messages, _) => {
            seen.Add([.. messages]);
            await Task.Yield();
            return reply ?? throw new IOException();
        }))], ["喂"], last, task));
        return (meant, seen);
    }

    static string Said(List<JsonObject> messages, int i) => messages[i]["content"]!.GetValue<string>();

    [TestMethod] public void TheNextModelIsAskedWhenOneFailsOrTalksNonsense() =>
        CollectionAssert.AreEqual((bool?[])[true, false, true, false, null, null],
            ((string?[][])[["是。"], ["否"], [null, "是"], ["好的", "否"], [null, ""], []]).Select(r => Ask(r).Meant).ToArray());

    [TestMethod] public void TheLastTaskGoesAlong() => StringAssert.Contains(Said(Ask(["是"], ("删掉", "好了")).Seen[0], 1), "「删掉」，助手最后说「好了」");

    /// <summary>Of a call that was cancelled no other model is asked.</summary>
    [TestMethod] public void CancelledGoesUp() => Loop.Run(async () => {
        using var stop = new CancellationTokenSource();
        int asked = 0;
        AskShort slow = async (_, cancel) => {
            asked++;
            await Task.Delay(30_000, cancel);
            return "是";
        };
        var answer = Wake.Addressed([slow, slow], ["喂"], cancel: stop.Token);
        await Task.Yield();
        stop.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => answer);
        Assert.AreEqual(1, asked);
        AskShort late = (_, _) => throw new TimeoutException();   // its own time is up: the next one
        Assert.AreEqual(false, await Wake.Addressed([late, (_, _) => Task.FromResult<string?>("否")], ["喂"]));
    });

    [TestMethod] public void TheSameAsPython() => Golden.Check("wake", q => {
        var last = q!["last"] is JsonArray { Count: 2 } l ? (l[0]!.GetValue<string>(), l[1]!.GetValue<string>()) : ((string, string)?)null;
        return new JsonArray([.. Wake.Messages([.. q["texts"]!.AsArray().Select(t => t!.GetValue<string>())], last, q["task"]?.GetValue<string>())]);
    });
}
