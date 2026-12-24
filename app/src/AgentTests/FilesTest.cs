using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

[TestClass]
public class FilesTest {
    static JsonNode List(params JsonNode?[] all) => new JsonArray(all);
    static string S(JsonNode? o) => o!.GetValue<string>();

    [TestMethod] public void Paths() => Golden.Check("paths", q => {
        string a = S(q![0]), b = S(q[1]), full = S(q[2]);
        var (drive, root, tail) = PyPath.SplitRoot(a);
        var (head, name) = PyPath.Split(a);
        var (stem, ext) = PyPath.SplitExt(a);
        return List(List(drive, root, tail), PyPath.Join(a, b), List(head, name), List(stem, ext), PyPath.NormPath(a), PyPath.IsAbs(a), PyPath.NormCase(a),
            PyPath.CommonPath(a, b), FileText.FixedPart(a), PyPath.AbsPath(full));
    });

    [TestMethod] public void Lower() => Golden.Check("lower", q => PyPath.NormCase(S(q)));

    [TestMethod] public void Small() => Golden.Check("small", q => PyText.Lower(S(q)));

    [TestMethod] public void Clip() => Golden.Check("clip", q => FileText.Clip(S(q![0]), q[1]!.GetValue<int>()));

    [TestMethod] public void Decode() => Golden.Check("decode", q => {
        try {
            var (text, encoding) = FileText.Decode(Convert.FromBase64String(S(q)));
            var (plain, ends) = FileText.Split(text);
            return List(text, encoding, plain, new JsonArray([.. ends.Select(e => (JsonNode)e)]));
        } catch (ToolError e) {
            return e.Message;
        }
    });

    [TestMethod] public void WhereLinksLead() {
        using var tmp = new TempFolder();
        tmp.Put("Real/Deep/File.txt", "x");
        Cmd($"mklink /J \"{tmp.At("join")}\" \"{tmp.At("Real")}\"");
        Directory.CreateDirectory(tmp.At("gone"));
        Cmd($"mklink /J \"{tmp.At("broken")}\" \"{tmp.At("gone")}\"");
        Directory.Delete(tmp.At("gone"));
        string[] names = ["real", "REAL/deep/file.TXT", "join", "join/deep/FILE.txt", "join/new/x.txt", "join/../Real", "broken", "broken/x", "none/a/b", "real/deep/file.txt/x", "real.", "real /deep", "real/*"];
        var ask = new ProcessStartInfo(TestEnv.Python, ["-X", "utf8", Path.Combine(TestEnv.Repo, "experiments/tools/golden_files.py"), "links", tmp.Path]) {
            RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
        using var p = Process.Start(ask)!;
        p.StandardInput.Write(string.Join('\n', names));
        p.StandardInput.Close();
        var wanted = PyJson.Parse(p.StandardOutput.ReadToEnd())!;
        foreach (string n in names) Assert.AreEqual(S(wanted[n]), PyPath.RealPath(PyPath.Join(tmp.Path, n)), n);
    }

    [TestMethod] public void PutReplacesOrLeaves() {
        using var tmp = new TempFolder();
        string p = tmp.Put("a.txt", "old");
        File.SetCreationTimeUtc(p, new DateTime(2020, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        FileText.Put(p, f => f.Write("new"u8));
        Assert.AreEqual("new", File.ReadAllText(p));
        Assert.AreEqual(2020, File.GetCreationTimeUtc(p).Year);   // replaced, not another file
        Assert.ThrowsException<InvalidOperationException>(() => FileText.Put(p, f => { f.Write("half"u8); throw new InvalidOperationException(); }));
        using (File.Open(p, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.IsTrue(FileErrors.Denied(Catch(() => FileText.Put(p, f => f.Write("x"u8)))));
        Assert.AreEqual("new", File.ReadAllText(p));
        FileText.Put(tmp.At("b.txt"), f => f.Write("b"u8));
        CollectionAssert.AreEquivalent(new[] { "a.txt", "b.txt" }, Directory.GetFiles(tmp.Path).Select(Path.GetFileName).ToArray());
    }

    [TestMethod] public void ReadWhileSomebodyWrites() {
        using var tmp = new TempFolder();
        string p = tmp.Put("a.txt", "a\r\n");
        using var other = new FileStream(p, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        Assert.AreEqual(("a\n", "utf-8", true), FileText.Load(p));
    }

    [TestMethod] public void WhatIsThere() {
        using var tmp = new TempFolder();
        string file = tmp.Put("d/a.txt", "a"), gone = tmp.At("gone"), dead = tmp.At("dead"), live = tmp.At("live");
        Directory.CreateDirectory(gone);
        Cmd($"mklink /J \"{dead}\" \"{gone}\"");
        Cmd($"mklink /J \"{live}\" \"{tmp.At("d")}\"");
        Directory.Delete(gone);
        foreach (var (path, exists, isFile, isDir) in new[] { (file, true, true, false), (tmp.At("d"), true, false, true), (dead, false, false, false), (live, true, false, true),
                     (live + @"\a.txt", true, true, false), (dead + @"\a.txt", false, false, false), (gone, false, false, false), ("", false, false, false), ("a\0b", false, false, false) })
            Assert.AreEqual((exists, isFile, isDir), (PyPath.Exists(path), PyPath.IsFile(path), PyPath.IsDir(path)), path);
    }

    [TestMethod] public void TheLoopKeepsToOneThread() {
        var seen = new HashSet<int>();
        Loop.Run(async () => {
            async Task Work() {
                for (int i = 0; i < 20; i++) {
                    seen.Add(Environment.CurrentManagedThreadId);
                    await (i % 2 == 0 ? Task.Delay(1) : Task.Run(() => Thread.Sleep(1)));
                }
            }
            await Task.WhenAll(Work(), Work(), Work());
        });
        Assert.AreEqual(1, seen.Count);
        Assert.ThrowsException<ToolError>(() => Loop.Run(async () => { await Task.Yield(); throw new ToolError("x"); }));
    }

    static Exception Catch(Action act) {
        try {
            act();
        } catch (Exception e) {
            return e;
        }
        throw new AssertFailedException("nothing was thrown");
    }

    static void Cmd(string line) {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c " + line) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        Assert.AreEqual(0, p.ExitCode, line);
    }
}
