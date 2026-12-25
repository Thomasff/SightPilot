using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>The process of the microphone and the file with the user's words. A small script stands in for the process, nothing is
/// recorded. What becomes of what is heard needs a whole host, see HostMicTest.</summary>
[TestClass]
public class MicTest {
    /// <summary>Tells its number and every order it gets, as the name of another program that records, for that is shown.</summary>
    const string Echo = """
        import json, os, sys
        out = lambda **e: (sys.stdout.buffer.write(json.dumps(e, ensure_ascii=False).encode("utf8")+b"\n"), sys.stdout.flush())
        out(type="others", app=str(os.getpid()))
        sys.stderr.write("advice "*200000)
        for line in sys.stdin.buffer:
            o = line.decode("utf8").strip()
            if "near" in o:
                sys.exit(3)
            out(type="others", app=o)
        """;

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

    /// <summary>A microphone whose process is not started.</summary>
    sealed class Still(Host host) : Mic(host, []) {
        internal override void Serve() => (Waiting, Serving) = ([], new TaskCompletionSource().Task);
    }

    static JsonObject M(string type, bool? on = null) => on is null ? new() { ["type"] = type } : new() { ["type"] = type, ["on"] = on };
    static JsonObject Enabled(bool on = true) => new() { ["enabled"] = on };

    static (Host, Mic, List<JsonObject>) Start(string[] ears) {
        Mic? mic = null;
        var sent = new List<JsonObject>();
        var host = new Host(sent.Add, new Nobody(), (_, _) => null, h => mic = new(h, ears));
        return (host, mic!, sent);
    }

    static string? S(JsonNode? o) => o?.GetValue<string>();
    static List<string> Told(List<JsonObject> sent) => [.. sent.Where(m => S(m["type"]) == "mic" && m["mic"]!["by"] is not null).Select(m => S(m["mic"]!["by"])!)];
    static string State(List<JsonObject> sent) => S(sent.LastOrDefault(m => S(m["type"]) == "mic")?["mic"]!["state"]) ?? "";

    static async Task Until(Func<bool> done) {
        for (int i = 0; !done(); i++) {
            Assert.IsTrue(i < 1500, "it did not happen");
            await Task.Delay(20);
        }
    }

    static bool Gone(string pid) {
        try {
            using var p = Process.GetProcessById(int.Parse(pid));
            return p.HasExited;
        } catch (ArgumentException) {
            return true;
        }
    }

    [TestMethod] public void OrdersWaitUntilTheProcessIsThere() => Loop.Run(async () => {
        var (_, mic, sent) = Start([TestEnv.Python, "-c", Echo]);
        var m = Enabled();
        m["soon"] = true;
        mic.Setup(m);
        Assert.AreEqual("""[{"mute": false}, {"names": []}, {"warm": true}, {"listen": true}]""", PyJson.Write(new JsonArray([.. mic.Waiting.Select(o => o.DeepClone())])));
        await Until(() => Told(sent).Count == 5);
        mic.Handle(M("mic.anyway"));
        await Until(() => Told(sent).Count == 6);
        var told = Told(sent);
        CollectionAssert.AreEqual((string[])["""{"mute": false}""", """{"names": []}""", """{"warm": true}""", """{"listen": true}""", """{"anyway": true}"""], told[1..]);
        Assert.IsFalse(Gone(told[0]));
        await mic.Close();
        Assert.IsTrue(mic.Serving!.IsCompleted);   // else it gave up waiting
        await Until(() => Gone(told[0]));
        Assert.AreEqual("automuted", State(sent));   // ended by us: no failure
    });

    [TestMethod] public void EndedAndStartedAgain() => Loop.Run(async () => {
        var (_, mic, sent) = Start([TestEnv.Python, "-c", Echo]);
        mic.Setup(Enabled());
        await Until(() => Told(sent).Count == 4);
        mic.Handle(M("mic.near", true));   // it ends by itself
        await Until(() => State(sent) == "failed");
        Assert.IsNull(sent.Last(m => S(m["type"]) == "mic")["mic"]!["retrying"]);   // only the user starts it again
        Assert.IsTrue(mic.Serving!.IsCompleted);
        string first = Told(sent)[0];
        sent.Clear();
        mic.Handle(M("mic.restart"));
        await Until(() => Told(sent).Count == 4);
        string second = Told(sent)[0];
        Assert.AreNotEqual(first, second);
        sent.Clear();
        mic.Handle(M("mic.restart"));   // while it runs: the old one goes, and is not heard any more
        await Until(() => Told(sent).Count == 4);
        await Until(() => Gone(second));
        Assert.IsFalse(sent.Any(m => S(m["type"]) == "mic" && S(m["mic"]!["state"]) == "failed"));
        await mic.Close();
    });

    /// <summary>As when the computer is locked and unlocked.</summary>
    [TestMethod] public void EndedThenTurnedOffAndOnItListensAgain() => Loop.Run(async () => {
        var (_, mic, sent) = Start([TestEnv.Python, "-c", Echo]);
        mic.Setup(Enabled());
        await Until(() => Told(sent).Count == 4);
        mic.Handle(M("mic.near", true));   // it ends by itself
        await Until(() => State(sent) == "failed");
        mic.Setup(Enabled(false));
        Assert.IsTrue(mic.Serving!.IsCompleted);   // nothing to start it for
        sent.Clear();
        mic.Setup(Enabled());
        await Until(() => Told(sent).Count == 4);
        Assert.AreEqual("""{"listen": true}""", Told(sent)[^1]);
        await mic.Close();
    });

    [TestMethod] public void EndedWhileTurnedOffIsNoFailure() => Loop.Run(async () => {
        var (_, mic, sent) = Start([TestEnv.Python, "-c", "pass"]);
        mic.Setup(Enabled(false));
        await Until(() => mic.Serving!.IsCompleted);
        Assert.AreEqual(("off", 0), (State(sent), mic.Waiting.Count));
        await mic.Close();
    });

    [TestMethod] public void NoSuchProgram() => Loop.Run(async () => {
        const string Missing = @"C:\no such folder\ears.exe";
        var (host, mic, sent) = Start([Missing, "--serve"]);
        host.Setup["notify"] = new JsonObject { ["needed"] = true };
        mic.Setup(Enabled());
        mic.Handle(M("mic.talk", true));
        await Until(() => State(sent) == "failed");
        var info = new ProcessStartInfo(TestEnv.Python) { RedirectStandardOutput = true, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (string a in (string[])["-X", "utf8", "-c", "import subprocess, sys\ntry: subprocess.Popen(sys.argv[1:])\nexcept OSError as e: print(e, end='')", Missing]) info.ArgumentList.Add(a);
        using var python = Process.Start(info)!;
        string why = await python.StandardOutput.ReadToEndAsync();
        StringAssert.StartsWith(why, "[WinError ");
        Assert.AreEqual("麦克风程序没能启动：" + why, S(sent.Single(m => S(m["type"]) == "toast")["text"]));
        await mic.Close();
    });

    [TestMethod] public void WhatTheUserWroteDown() {
        using var home = new TempFolder();
        Loop.Run(() => {
            Mic mic = null!;
            var host = new Host(_ => { }, new Nobody(), (_, _) => null, h => mic = new Still(h));
            host.Setup["home"] = home.Path;
            mic.Setup(Enabled());
            int day = 0;
            string Names(string? text = null, byte[]? raw = null) {
                if (text is not null || raw is not null) {
                    string file = home.Put("rules/words.json", raw ?? Encoding.UTF8.GetBytes(text!));
                    File.SetLastWriteTimeUtc(file, DateTime.UnixEpoch.AddDays(++day));   // as if time had passed
                }
                mic.Waiting.Clear();
                mic.OnScreen([], "excel");
                return mic.Waiting.Count == 0 ? "same" : PyJson.Write(mic.Waiting.Single()["names"]);
            }
            Assert.AreEqual("same", Names());   // no file
            Assert.AreEqual("""["周会", "老报表"]""", Names("""{"*": ["周会"], "excel": ["老报表"], "weixin": ["王珞珈"]}"""));
            foreach (string broken in (string[])["{坏了", "[]", """{"*": "周会"}""", """{"*": ["周会", 1]}""", ""]) Assert.AreEqual("same", Names(broken), broken);
            Assert.AreEqual("same", Names(raw: [.. "{\"*\": [\""u8, 0xd6, 0xdc, .. "\"]}"u8]));   // not UTF-8
            Assert.AreEqual("""["例会"]""", Names("\ufeff" + """{"*": ["例会"]}"""));
            Assert.AreEqual("[]", Names("{}"));
            Assert.AreEqual("""["例会"]""", Names("""{"*": ["例会"]}"""));
            File.Delete(home.At("rules/words.json"));
            Assert.AreEqual("[]", Names());
            return Task.CompletedTask;
        });
    }

    [TestMethod] public void TheCommand() {
        CollectionAssert.AreEqual((string[])["a b", "--serve"], Mic.Ears("""["a b", "--serve"]""", null));
        string[] with = ["--models", "E:/Develop/models", "--llama", Path.Combine(TestEnv.Repo, @".lab\env\llama-b13368-vulkan"), "--serve"];
        const string Self = @"C:\x\sightpilot.agent.EXE";
        CollectionAssert.AreEqual((string[])[Self, "--ears", .. with], Mic.Ears("", Self));
        foreach (string? other in (string?[])[null, @"C:\x\testhost.exe"])
            CollectionAssert.AreEqual((string[])[Path.Combine(TestEnv.Repo, @".lab\env\voice\Scripts\python.exe"), Path.Combine(TestEnv.Repo, @"experiments\voice\ears.py"), .. with], Mic.Ears(null, other));
    }
}
