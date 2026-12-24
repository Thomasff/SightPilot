using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>ProcessTest of test_host.py: the program itself. Without a key it opens nothing and asks nobody.</summary>
[TestClass] public class HostProcessTest {
    [TestMethod] public async Task LinesInAndOut() {
        using var p = Process.Start(new ProcessStartInfo(Path.Join(AppContext.BaseDirectory, "SightPilot.Agent.exe")) {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
        })!;
        Task<string> output = p.StandardOutput.ReadToEndAsync(), errors = p.StandardError.ReadToEndAsync();
        await p.StandardInput.WriteAsync("不是 JSON\n{\"type\":\"say\",\"text\":\"做事\"}\n");
        p.StandardInput.Close();
        using var limit = new CancellationTokenSource(20_000);
        try {
            await p.WaitForExitAsync(limit.Token);
        } finally {
            if (!p.HasExited) p.Kill();
        }
        var lines = (await output).Split('\n')[..^1].Select(x => PyJson.Parse(x)!).ToList();
        CollectionAssert.AreEqual(new[] { "ready", "status", "status" }, lines.Select(x => x["type"]!.GetValue<string>()).ToArray());   // the last one puts the error away
        Assert.AreEqual("key", lines[1]["status"]!["error"]!["kind"]!.GetValue<string>());
        StringAssert.Contains(await errors, "Json");
        Assert.AreEqual(0, p.ExitCode);
    }

    /// <summary>ShellGoneTest of test_jobs.py: the shell crashes, so both pipes break at once.</summary>
    [TestMethod] public async Task ACommandIsEndedWhenTheShellIsGone() {
        string home = Directory.CreateTempSubdirectory("sightpilot-").FullName, work = Path.Join(home, "work");
        string began = Path.Join(work, "began"), over = Path.Join(work, "over");
        foreach (string d in (string[])[Path.Join(home, ".SightPilot", "memory"), Path.Join(home, ".SightPilot", "history"), work]) Directory.CreateDirectory(d);
        using var p = Process.Start(new ProcessStartInfo(Path.Join(AppContext.BaseDirectory, "SightPilot.AgentCheck.exe"),
            ["--command", $"Set-Content '{began}' 1; Start-Sleep 5; Set-Content '{over}' 1", work]) {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
        })!;
        using var limit = new CancellationTokenSource(40_000);
        try {
            Task<string> errors = p.StandardError.ReadToEndAsync();
            async Task Send(JsonObject m) {
                await p.StandardInput.WriteAsync(PyJson.Write(m) + "\n");
                await p.StandardInput.FlushAsync();
            }
            await Send(new() { ["type"] = "setup", ["home"] = Path.Join(home, ".SightPilot", "memory"), ["trustedDirs"] = new JsonArray(work) });
            await Send(new() { ["type"] = "conversation", ["id"] = "k1", ["items"] = new JsonArray() });
            await Send(new() { ["type"] = "say", ["text"] = "x" });
            while (await p.StandardOutput.ReadLineAsync(limit.Token) is { } line) {
                var m = PyJson.Parse(line)!;
                string type = m["type"]!.GetValue<string>();
                if (type == "confirms")
                    foreach (var c in m["confirms"]!.AsArray()) await Send(new() { ["type"] = "confirm", ["id"] = c!["id"]!.DeepClone(), ["yes"] = true });
                if (type == "runs" && m["runs"]!.AsArray().Count > 0) break;
            }
            while (!File.Exists(began)) await Task.Delay(50, limit.Token);
            p.StandardOutput.Close();
            p.StandardInput.Close();
            await p.WaitForExitAsync(limit.Token);
            Assert.AreEqual(("", 0), (await errors, p.ExitCode));
            await Task.Delay(6000);
            Assert.IsFalse(File.Exists(over));
        } finally {
            if (!p.HasExited) p.Kill();
            try {
                Directory.Delete(home, true);
            } catch (IOException) { }
        }
    }
}
