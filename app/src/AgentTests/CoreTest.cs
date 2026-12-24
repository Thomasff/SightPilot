using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>main() of host.py: lines in, lines out. And the short questions of the host.</summary>
[TestClass] public class CoreTest {
    /// <summary>Gives lines when they are due, then its end.</summary>
    static List<string> Serve(ScriptModel model, params (double At, byte[] Line)[] lines) {
        var pipe = new Pipe();
        var output = new MemoryStream();
        Loop.Run(async () => {
            var end = Give();
            await Core.Serve(pipe.Reader.AsStream(), output, send => new(send, new StandInDesk(), (setup, note) => {
                model.Note = note;
                return model;
            }, h => new Deaf(h)) { IdleS = 0.1, Pace = new() { SettleMs = 50, FirstMs = 50, PollMs = 20 } });
            await end;
        });
        return [.. Encoding.UTF8.GetString(output.ToArray()).Split('\n')];
        async Task Give() {
            double now = 0;
            foreach (var (at, line) in lines) {
                await Task.Delay((int)(1000 * (at - now)));
                now = at;
                await pipe.Writer.WriteAsync(line);
            }
            pipe.Writer.Complete();
        }
    }

    static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [TestMethod] public void LinesInAndOut() {
        var got = Serve(new(("""{"intent":"i","done_when":"d","plan":["一"],"act":{"do":"click","target":"A"}}""", 0), ("""{"do":"done"}""", 0)),
            (0, [0xef, 0xbb, 0xbf, .. Bytes("{\"type\": \"setup\"}\r\n{\"type\": \"sa")]), (0.05, Bytes("y\", \"te")), (0.1, Bytes("xt\": \"好\\ud83d\"}\nnot json\n{\"text\": 1}\n")),
            (0.12, [.. Bytes("{\"type\": \"say\", \"text\": \""), 0xff, .. Bytes("\"}\n")]), (1.5, Bytes("{\"type\": \"conversation\", \"items\": []}")));
        Assert.AreEqual("""{"type": "ready"}""", got[0]);
        Assert.AreEqual("", got[^1]);
        Assert.IsFalse(got.Exists(x => x.Contains('\r') || x.Contains('\ufeff')));
        var all = got.SkipLast(1).Select(x => PyJson.Parse(x)!).ToList();   // each a line of its own
        Assert.AreEqual("好?", (string)all.First(m => (string)m["type"]! == "item")["item"]!["text"]!);   // half an emoji cannot be sent
        Assert.IsTrue(all.Exists(m => (string?)m["status"]?["outcome"] == "ok"));
        Assert.AreEqual(1, all.Count(m => (string?)m["item"]?["kind"] == "user"));
    }

    [TestMethod] public void EndsWithATaskUnderWay() {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var got = Serve(new(("", 60)), (0, Bytes("{\"type\": \"setup\"}\n{\"type\": \"say\", \"text\": \"做事\"}\n")), (0.4, []));
        Assert.IsTrue(clock.Elapsed.TotalSeconds < 5);
        Assert.IsTrue(got.Exists(x => x.Contains("已停止")));
    }

    /// <summary>A shell that crashes closes both ends of its pipes at once. The first message then is that the task was stopped.</summary>
    [TestMethod] public void ACrashedShellLeavesNoCommandRunning() {
        using var dir = new TempFolder();
        var input = new Pipe();
        using var output = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
        var reader = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, output.ClientSafePipeHandle);
        Host? host = null;
        Loop.Run(async () => {
            var core = Core.Serve(input.Reader.AsStream(), output, send => host = new(send, new StandInDesk(), (_, note) => new ScriptModel(("", 60)) { Note = note }, h => new Deaf(h)));
            await input.Writer.WriteAsync(Bytes("{\"type\": \"setup\"}\n{\"type\": \"say\", \"text\": \"做事\"}\n"));
            var run = await host!.Commands.Start("Start-Sleep 60", dir.Path, true, "k1");
            host.Commands.Leave(run);
            await Task.Delay(500);
            Assert.IsFalse(host.Over.IsSet);
            reader.Dispose();
            input.Writer.Complete();
            await core.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.IsTrue(run.Over.IsCompleted);
        });
    }

    /// <summary>While the shell is there, a message that cannot be sent is not passed over in silence.</summary>
    [TestMethod] public void AMessageThatCannotBeSentIsAnError() {
        var output = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
        new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, output.ClientSafePipeHandle).Dispose();
        var input = new Pipe();
        Assert.ThrowsException<IOException>(() => Loop.Run(() => Core.Serve(input.Reader.AsStream(), output, send => new(send, new StandInDesk(), (_, _) => null, h => new Deaf(h)))));
        input.Writer.Complete();
    }

    [TestMethod] public void ShortQuestions() => Loop.Run(async () => {
        var model = new ScriptModel(("是", 0.02), ("是", 5), ("是", 5));
        var asked = new List<JsonObject>();
        var noted = new List<JsonObject>();
        var host = new Host(_ => { }, new StandInDesk(), (setup, note) => {
            asked.Add(setup);
            model.Note = note;
            return setup["model"] is null ? null : model;
        }, h => new Deaf(h));
        host.Setup["model"] = new JsonObject { ["name"] = "big" };
        Assert.IsNull(host.Asker("quick", "x", 1, noted.Add));
        host.Setup["quick"] = new JsonObject { ["name"] = "small" };
        Assert.AreEqual("是", await host.Asker("quick", "x", 1, noted.Add)!([]));
        Assert.AreEqual(("small", true), ((string)asked[^1]["model"]!["name"]!, (bool)noted[^1]["quick"]!));
        Assert.AreEqual("big", (string)host.Setup["model"]!["name"]!);
        await Assert.ThrowsExceptionAsync<TimeoutException>(() => host.Asker("model", "x", 0.05, noted.Add)!([]));
        using var off = new CancellationTokenSource(50);
        try {
            await host.Asker("model", "x", 9, noted.Add)!([], off.Token);
            Assert.Fail();
        } catch (OperationCanceledException) { }
        Assert.AreEqual(2, host.Reviewers(noted.Add).Count);
    });

    [TestMethod] public void CommandsInTheBackground() {
        using var dir = new TempFolder();
        var sent = new List<JsonObject>();
        Loop.Run(async () => {
            var host = new Host(sent.Add, new StandInDesk(), (_, _) => null, h => new Deaf(h));
            host.Handle(new() { ["type"] = "setup", ["notify"] = new JsonObject { ["done"] = true } });
            host.Handle(new() { ["type"] = "conversation", ["id"] = "k1", ["items"] = new JsonArray() });
            var one = await host.Commands.Start("exit 3", dir.Path, true, "k1");
            var two = await host.Commands.Start("Start-Sleep 60", dir.Path, true, "k0");
            host.Commands.Leave(one);
            host.Commands.Leave(two);
            await one.Over;
            await Task.Delay(50);
            host.Handle(new() { ["type"] = "run.end", ["id"] = two.Id });
            await two.Over;
            await Task.Delay(50);
            Assert.AreEqual(1, host.Items.Count);   // the other is of a conversation that is not open
            await host.Close();
        });
        string S(JsonNode? o) => o is null ? "" : HostText.String(o) ?? PyJson.Write(o);
        var runs = sent.Where(m => S(m["type"]) == "runs").Select(m => m["runs"]!.AsArray()).ToList();
        Assert.IsTrue(runs.Exists(r => r.Count == 2));
        Assert.AreEqual(0, runs[^1].Count);
        var items = sent.Where(m => S(m["type"]) == "item").ToList();
        StringAssert.StartsWith(S(items[0]["item"]!["text"]), "后台命令跑完了，退出码 3：exit 3（用时 ");
        StringAssert.StartsWith(S(items[1]["item"]!["text"]), "后台命令已按你的要求结束：Start-Sleep 60（用时 ");
        Assert.AreEqual(("k1", "k0"), (S(items[0]["conversation"]), S(items[1]["conversation"])));
        Assert.AreEqual(1, sent.Count(m => S(m["type"]) == "toast"));
    }
}
