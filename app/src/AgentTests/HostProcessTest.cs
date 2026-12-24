using System.Diagnostics;
using System.Text;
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
}
