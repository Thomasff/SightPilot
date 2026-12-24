using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>From the review of the host and the jobs: what is under way when the app closes.</summary>
public partial class JobsTest {
    /// <summary>A host that is closed once act is done with it, as when the shell is gone. What is kept of the changes to files then.</summary>
    List<JsonObject> Closed(JsonObject step, Func<Host, Task> act) {
        sent = [];
        Loop.Run(async () => {
            var script = new Both([Slow(step), DONE, DONE]);
            host = new Host(sent.Add, new Desk { Make = ui => new JobEx(ui) }, (_, note) => {
                script.Note = note;
                return script;
            }, makeMic) { Pace = pace, IdleS = 0.2 };
            Prepare(host);
            host.Handle(Msg("setup", ("home", Path.Join(home, "memory")), ("trustedDirs", new JsonArray(work)), ("commands", "ask"), ("guard", false)));
            host.Handle(Conversation("k1"));
            host.Handle(SAY);
            await act(host);
            await host.Close();
        });
        return [.. PyJson.Parse(File.ReadAllText(Path.Join(home, "history", "k1", "files", "index.json")))!["items"]!.AsArray().Select(i => i!.AsObject())];
    }

    static async Task Until(Func<bool> so) {
        for (double end = Clock.Now + 30; !so(); await Task.Delay(20))
            if (Clock.Now > end) throw new TimeoutException();
    }

    [TestMethod] public void WhatACommandChangedIsNotedWhenTheAppCloses() {
        var kept = Closed(Do("run", ("command", $"Set-Content -LiteralPath '{ini}' new; Start-Sleep 30"), ("cwd", work), ("changes", new JsonArray(ini))), async _ => {
            await Until(() => Of("confirms").Exists(m => m["confirms"]!.AsArray().Count > 0));
            Yes()();
            await Until(() => new FileInfo(ini) is { Length: > 0 and < 8 });
        });
        Assert.AreEqual(64, S(kept.Single()["new"])?.Length);   // the hash of what it became
    }

    [TestMethod] public void AFileBeingTakenBackIsDoneWhenTheAppCloses() {
        string made = Path.Join(work, "b.txt");
        also = h => h.Jobs.Recycle = p => {
            Thread.Sleep(1000);
            File.Delete(p);
        };
        var kept = Closed(Do("write", ("path", made), ("content", "x")), async h => {
            await Until(() => Results().Count > 0);
            File_("restore", 1)();
            await Task.Delay(200);
        });
        Assert.AreEqual(("restored", false), (S(kept.Single()["state"]), File.Exists(made)));
    }
}
