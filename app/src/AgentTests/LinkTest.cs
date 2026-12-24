using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

[TestClass]
public class LinkTest {
    static JsonObject E(string type, string? text = null) => text is null ? new() { ["type"] = type } : new() { ["type"] = type, ["text"] = text };

    sealed class S : IListener {
        public string? Status { get; set; }
        public readonly List<string> Did = [];
        public void Hear() => Did.Add("hear");
        public void Misheard() => Did.Add("misheard");
        public void Say(string text, bool voice = false) => Did.Add($"{text} {voice}");
    }

    [TestMethod] public void GoesToTheTaskOrStartsOne() {
        var started = new List<string>();
        var k = new Link(started.Add);
        k.On(E("onset"));
        k.On(E("words", "开始"));
        CollectionAssert.AreEqual((string[])["开始"], started);
        var s = new S();
        k.Session = s;
        foreach (string e in (string[])["onset", "nothing", "onset", "draft", "unclear"]) k.On(E(e));
        CollectionAssert.AreEqual((string[])["hear", "misheard", "hear"], s.Did);   // unclear: stays stopped
        k.Resume();
        k.On(E("words", "改"));
        CollectionAssert.AreEqual((string[])["misheard", "改 True"], s.Did[3..]);
        s.Status = "done";
        k.On(E("words", "再来"));
        CollectionAssert.AreEqual((string[])["开始", "再来"], started);
    }

    [TestMethod] public void WithoutATaskTheWordsAreJudgedFirst() => Loop.Run(async () => {
        List<string> asked = [], started = [], shown = [];
        Queue<bool?> answers = new([true, false, null]);
        var cut = 0;
        async Task<bool?> Judge(IReadOnlyList<string> texts, CancellationToken cancel) {
            asked.Add(string.Join('|', texts));
            try {
                await Task.Delay(100, cancel);
            } catch (OperationCanceledException) {
                cut++;
                throw;
            }
            return answers.Dequeue();
        }
        Task Quiet() => Task.Delay(1000);
        var k = new Link(started.Add, e => shown.Add(e["type"]!.GetValue<string>()), Judge);
        k.On(E("onset"));
        k.On(E("words", "帮我把"));
        Assert.AreEqual(0, asked.Count);   // not before the loop comes round to it
        await Task.Yield();
        CollectionAssert.AreEqual((string[])["帮我把"], asked);
        k.On(E("onset"));
        await Quiet();   // goes on talking: no answer is waited for
        Assert.AreEqual((0, 1), (started.Count, cut));
        k.On(E("draft", "第"));
        k.On(E("words", "第二行删掉"));
        await Quiet();
        Assert.AreEqual(("帮我把|第二行删掉", "帮我把第二行删掉"), (asked[^1], started.Single()));
        k.On(E("words", "吃饭了"));
        await Quiet();
        k.On(E("onset"));
        k.On(E("nothing"));
        await Quiet();
        Assert.AreEqual((1, "ignored onset nothing", 3), (started.Count, string.Join(' ', shown[^3..]), asked.Count));
        k.On(E("words", "关掉"));
        k.On(E("onset"));
        k.On(E("nothing"));
        await Quiet();
        Assert.AreEqual((1, "unjudged"), (started.Count, shown[^1]));
        Assert.AreEqual(4, asked.Count);   // not for the words that went on at once
    });

    /// <summary>An answer that is there, but not taken up yet, when the talk goes on does not count.</summary>
    [TestMethod] public void AnAnswerJustTooLate() => Loop.Run(async () => {
        var started = new List<string>();
        var answer = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int asked = 0;
        var k = new Link(started.Add, null, (_, _) => {
            asked++;
            return answer.Task;
        });
        k.On(E("words", "帮我把"));
        await Task.Delay(500);
        Assert.AreEqual(1, asked);
        answer.SetResult(true);
        k.On(E("onset"));
        await Task.Delay(500);
        Assert.AreEqual(0, started.Count);
        k.On(E("words", "这个删掉"));
        await Task.Delay(500);
        CollectionAssert.AreEqual((string[])["帮我把这个删掉"], started);
    });

    /// <summary>Typed while the words were judged.</summary>
    [TestMethod] public void ATaskThatCameMeanwhileGetsThem() => Loop.Run(async () => {
        var started = new List<string>();
        var k = new Link(started.Add, null, async (_, _) => {
            await Task.Delay(50);
            return true;
        });
        k.On(E("words", "改"));
        var s = new S();
        k.Session = s;
        await Task.Delay(1000);
        Assert.AreEqual((0, "改 True"), (started.Count, s.Did.Single()));
    });
}
