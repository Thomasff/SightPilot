using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>What a second look at the models, the microphone and the workers found, and what no other test holds on to.</summary>
[TestClass]
public class ServiceReviewTest {
    const string Stop = """data: {"choices":[{"delta":{"content":"1"},"finish_reason":"stop"}]}""" + "\n\n";

    static JsonObject User(string text) => new() { ["role"] = "user", ["content"] = text };

    // ---------- models ----------

    [TestMethod] public void BrokenBytesAreShownAsPythonShowsThem() {
        byte[] body = [.. """data: {"choices":[{"delta":{"content":"a"""u8, 0xe5, 0xa5, .. """b"},"finish_reason":"stop"}]}"""u8, .. "\n\n"u8];
        using var service = new Service(async (_, _, to) => {
            await to.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\n\r\n"), .. body]);
            return true;
        });
        using var client = Model.Client(30, 55);
        Loop.Run(async () => {
            var m = new Model(client, service.Url, "k", "m");
            Assert.AreEqual("a\ufffdb", (await m.Ask([User("x")], "off")).Raw);
            Assert.AreEqual("a\ufffdb", (await m.Chat([User("x")], null)).Message!["content"]!.GetValue<string>());
        });
    }

    /// <summary>The service sees at once that nobody listens any more; a call at the same time goes on.</summary>
    [TestMethod] public void CancelledClosesTheConnection() {
        var gone = new List<double>();
        var clock = Stopwatch.StartNew();
        using var service = new Service(async (head, _, to) => {
            if (head.StartsWith("POST /slow")) {
                await Task.Delay(1500);
                await to.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {Stop.Length}\r\n\r\n{Stop}"));
                return true;
            }
            if (head.StartsWith("POST /half")) await to.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\n\r\n5\r\ndata:\r\n"));
            try { await Service.Silent(to); } catch (IOException) { }
            lock (gone) gone.Add(clock.Elapsed.TotalSeconds);
            return false;
        });
        using var client = Model.Client(30, 55);
        Loop.Run(async () => {
            foreach (string way in (string[])["mute", "half"]) {
                using var stop = new CancellationTokenSource();
                var other = new Model(client, $"{service.Url}/slow", "k", "m").Ask([User("x")], "off");
                var call = new Model(client, $"{service.Url}/{way}", "k", "m").Ask([User("x")], "off", cancel: stop.Token);
                await Task.Delay(500);
                int before = gone.Count;
                double at = clock.Elapsed.TotalSeconds;
                stop.Cancel();
                await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => call);
                while (clock.Elapsed.TotalSeconds < at + 5) {
                    lock (gone) if (gone.Count > before) break;
                    await Task.Delay(10);
                }
                lock (gone) Assert.IsTrue(gone.Count > before && gone[^1] - at < 3, $"{way}: {string.Join(' ', gone)}, cancelled at {at}");
                Assert.AreEqual("1", (await other).Raw);
            }
        });
    }

    // ---------- the microphone ----------

    /// <summary>What it writes that is no JSON ends the listening and the process, and holding to talk starts a new one.</summary>
    [TestMethod] public void EarsThatTalkNonsense() {
        using var temp = new TempFolder();
        string note = temp.At("pids.txt");
        string ears = $"import os, sys, time\nopen({PyJson.Write(note, ascii: true)}, 'a').write(str(os.getpid())+' ')\nprint('nonsense', flush=True)\ntime.sleep(60)";
        Loop.Run(async () => {
            Mic mic = null!;
            _ = new Host(_ => { }, new Nobody(), (_, _) => null, h => mic = new(h, [TestEnv.Python, "-c", ears]));
            mic.Setup(new() { ["enabled"] = true });
            await mic.Serving!.WaitAsync(TimeSpan.FromSeconds(30));
            mic.Handle(new() { ["type"] = "mic.talk", ["on"] = true });
            await mic.Serving!.WaitAsync(TimeSpan.FromSeconds(30));
            await mic.Close();
        });
        AllGone(note, 2);
    }

    /// <summary>Closed, or started anew, while the process is only just coming up: none is left behind. The python of an environment starts the
    /// real one, which only goes with it once that is set up; before, it is the end of its input that ends it, as it does the real ears.</summary>
    [TestMethod] public void NoEarsAreLeftBehind() {
        using var temp = new TempFolder();
        string note = temp.At("pids.txt");
        string ears = $"import os, sys, time\nopen({PyJson.Write(note, ascii: true)}, 'a').write(str(os.getpid())+' ')\nsys.stdin.read()";
        Loop.Run(async () => {
            for (int i = 0; i < 6; i++) {
                Mic mic = null!;
                _ = new Host(_ => { }, new Nobody(), (_, _) => null, h => mic = new(h, [TestEnv.Python, "-c", ears]));
                mic.Setup(new() { ["enabled"] = true });
                for (int n = 0; n < i % 3; n++) mic.Handle(new() { ["type"] = "mic.restart" });
                await Task.Delay(i * 40);
                await mic.Close();
                Assert.IsTrue(mic.Serving!.IsCompleted);
            }
        });
        Thread.Sleep(1500);   // one that was let go would have written by now
        AllGone(note, 0);
    }

    static void AllGone(string note, int least) {
        string[] pids = File.Exists(note) ? File.ReadAllText(note).Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        Assert.IsTrue(pids.Length >= least, $"{pids.Length} started");
        foreach (string pid in pids) {
            for (int i = 0; Lives(int.Parse(pid)); i++) {
                Assert.IsTrue(i < 100, $"{pid} is left");
                Thread.Sleep(20);
            }
        }
        static bool Lives(int pid) {
            try {
                using var p = Process.GetProcessById(pid);
                return p.ProcessName == "python" && !p.HasExited;
            } catch (Exception e) when (e is ArgumentException or InvalidOperationException) {
                return false;
            }
        }
    }

    sealed class Nobody : IDesktop {
        public string App(nint h) => "";
        public Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model) => throw new NotSupportedException();
        public void Watch(Session session, TaskExecutor ex, Func<bool> asking) { }
        public void Unwatch() { }
        public void Halt() { }
        public void Free() { }
        public void Chime() { }
        public double? Touched() => null;
    }

    // ---------- the workers ----------

    sealed class Hooks : IHooks {
        public IModel? Model() => null;
        public int? Context() => null;
        public IKit Toolkit(Worker worker) => null!;
        public void Changed(Crew crew) { }
        public void Message(Crew crew, Message m) { }
        public bool Spend(Crew crew, JsonObject? usage) => false;
        public string About() => "";
        public void Trail(Worker worker, JsonObject entry) { }
    }

    /// <summary>The task goes on and adds to its own list of what the user said.</summary>
    [TestMethod] public void WhatIsSaidLaterIsNotPartOfItsOrder() => Loop.Run(async () => {
        var crew = new Crew(null, new Hooks());
        List<string> words = ["改端口"], files = [@"C:\a\config.ini"];
        var w = crew.Dispatch("改", files, null, words);
        words.Add("再放首歌");
        files.Add(@"C:\b.txt");
        Assert.AreEqual("改端口", string.Join('|', w.Given));
        Assert.AreEqual(@"C:\a\config.ini", string.Join('|', w.Files));
        await crew.Close();
    });
}
