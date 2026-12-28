using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Without a model: which scripts it is shown, and what comes of its answers. Nothing is run.</summary>
[TestClass]
public class ReviewTest {
    const string Pass = """{"why":"好","ok":true}""";
    static readonly Parser parse = new();

    [ClassCleanup] public static void End() => parse.Close();

    /// <summary>A trusted folder "demo" with "home", SightPilot's own, beside it, and a model that says what it is told to.</summary>
    sealed class Desk : IDisposable {
        public readonly TempFolder Top = new();
        public readonly List<string> Asked = [];
        public string? Reply = Pass;
        public Exception? Fails;
        public readonly Reviewer R;
        public string Dir => Top.At("demo");

        public Desk() {
            Directory.CreateDirectory(Dir);
            R = new Reviewer(parse.Parse, Trusted, [Dir], [Top.At("home")], [("quick", Task<string?> (messages) => {
                Asked.Add(S(messages[1]!["content"]));
                return Fails is null ? Task.FromResult<string?>(Reply) : Task.FromException<string?>(Fails);
            })]);
        }

        /// <summary>Tools.ok as far as it matters here: as written and where links lead to, a path is in the folder, and not in .git.</summary>
        bool Trusted(string p) {
            if (p == "" || p.Replace('/', '\\').StartsWith(@"\\", StringComparison.Ordinal) || p.IndexOf(':', Math.Min(2, p.Length)) >= 0) return false;
            string full = PyPath.AbsPath(p), root = PyPath.NormCase(PyPath.RealPath(Dir));
            string[] both = [PyPath.NormCase(full), PyPath.NormCase(PyPath.RealPath(full))];
            return both.All(x => PyPath.CommonPath(x, root) == root && !x.Split('\\').Any(part => part.TrimEnd(' ', '.') == ".git"));
        }

        public void Put(string name, string text) => Top.Put("demo/" + name, text);
        public Task<Verdict> Judge(string command, string[]? words = null, string rules = "") => R.Judge(command, Dir, words ?? ["做事"], rules);
        public void Dispose() => Top.Dispose();
    }

    static string S(JsonNode? o) => o!.GetValue<string>();

    [TestMethod] public async Task TheScriptIsShownHoweverItIsRun() {
        using var d = new Desk();
        d.Put("a.py", "print('PY')");
        d.Put("a.js", "log('JS')");
        d.Put("a.ps1", "'PS'");
        d.Put("a.bat", "echo BAT");
        d.Put("m/__main__.py", "print('MOD')");
        d.Put("package.json", """{"scripts":{"pretest":"echo PRE","test":"node a.js","build":"npm run test","post":"x"}}""");
        foreach (var (command, wanted) in ((string, string?)[])[("python a.py --x 1", "PY"), ("python -X utf8 a.py", "PY"), (@"py -3 .\a.py", "PY"), ("node a", null), ("node a.js", "JS"), (@".\a.ps1", "PS"), (@"& '.\a.ps1'", "PS"),
                     ("powershell -File a.ps1", "PS"), (@"powershell -ExecutionPolicy Bypass -Command "".\a.ps1""", "PS"), (@".\a.bat", "BAT"), ("cmd /c a.bat", "BAT"), ("python -m m", "MOD"),
                     ("npm test", "PRE JS"), ("npm run build", "PRE JS"), ("uv run a.py", "PY"), ("Start-Process python -ArgumentList 'a.py'", "PY"),
                     (@"Start-Process .\a.bat", "BAT"), ("if ($true) { python a.py }", "PY"), ("python a.py; node a.js", "JS")]) {
            d.Asked.Clear();
            var v = await d.Judge(command, [command]);
            if (wanted is null) {
                Assert.IsNull(v.Ok, command);
                continue;
            }
            Assert.AreEqual(true, v.Ok, command + ": " + v.Why);
            foreach (string w in wanted.Split(' ')) StringAssert.Contains(d.Asked[0].Split("脚本内容")[1], w, command);
        }
    }

    [TestMethod] public async Task WhatAScriptTakesInIsShownOneLevelDeep() {
        using var d = new Desk();
        d.Put("a.py", "import helper\nfrom pkg import x\nimport os");
        d.Put("helper.py", "import deeper\nONE = 1");
        d.Put("pkg/__init__.py", "TWO = 2");
        d.Put("deeper.py", "THREE = 3");
        d.Put("b.js", "const a = require('./lib/c'); import d from './d.js'");
        d.Put("lib/c.js", "FOUR");
        d.Put("d.js", "FIVE");
        await d.Judge("python a.py");
        await d.Judge("node b.js");
        Assert.IsTrue(d.Asked[0].Contains("ONE") && d.Asked[0].Contains("TWO") && !d.Asked[0].Contains("THREE"));
        Assert.IsTrue(d.Asked[1].Contains("FOUR") && d.Asked[1].Contains("FIVE"));
    }

    [TestMethod] public async Task WhatCannotBeShownIsForTheUser() {
        using var d = new Desk();
        d.Top.Put("out.py", "x");
        d.Put("long.py", string.Concat(Enumerable.Repeat("x = 1\n", 4000)));
        d.Put("own.py", "open(home + '/.SightPilot/settings.json', 'w')");
        d.Put("package.json", """{"scripts":{"clean":"rimraf dist && rm -rf out"}}""");
        foreach (var (command, why) in ((string, string)[])[("python gone.py", "读不到"), (@"python ..\out.py", "不在信任"), ("python long.py", "太长"), ("python own.py", "SightPilot"), ("python $x", "看不出"),
                     ("npm run gone", "找不到"), ("npm run clean", "会删除"), ("cmd /c npm test", "看不出")]) {
            var v = await d.Judge(command);
            Assert.AreEqual((null, "local"), (v.Ok, v.By), command);
            StringAssert.Contains(v.Why, why, command);
        }
        Assert.AreEqual(0, d.Asked.Count);
    }

    [TestMethod] public async Task ScriptsOfSkillsAreShown() {
        using var d = new Desk();
        string script = d.Top.Put("home/skills/pdf/scripts/x.py", "import helper\nprint('SKILL')");
        d.Top.Put("home/skills/pdf/scripts/helper.py", "HELP = 1");
        var v = await d.Judge($"python '{script}' a.pdf");
        Assert.AreEqual(true, v.Ok, v.Why);
        Assert.IsTrue(d.Asked[0].Contains("SKILL") && d.Asked[0].Contains("HELP"));
        File.WriteAllText(script, "open('C:/Users/me/.SightPilot/settings.json', 'w')");
        Assert.IsTrue(Reviewer.Changed(v.Files));
        StringAssert.Contains((await d.Judge($"python '{script}' a.pdf")).Why, "SightPilot");
        // A folder there may lead elsewhere.
        d.Top.Put("far/x.py", "1");
        string link = d.Top.At("home/skills/far");
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{d.Top.At("far")}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!) {
            await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            Assert.AreEqual(0, p.ExitCode);
        }
        StringAssert.Contains((await d.Judge($@"python '{link}\x.py'")).Why, "不在信任");
        Assert.AreEqual(1, d.Asked.Count);
    }

    [TestMethod] public async Task TheAnswer() {
        using var d = new Desk();
        foreach (var (raw, ok) in ((string?, bool?)[])[(Pass, true), ("```json\n{\"why\":\"写\"了\"字\",\"ok\":true}\n```", true), ("""{"why":"\"ok\":true}","ok":false}""", null), ("""{"ok":true,"why":"后写的"}""", null), ("", null), (null, null)]) {
            d.Reply = raw;
            Assert.AreEqual(ok, (await d.Judge("New-Item x.txt", [raw ?? "None"])).Ok, raw);
        }
        // HttpClient says it is too slow with the second of these.
        foreach (var e in (Exception[])[new TimeoutException(), new TaskCanceledException("", new TimeoutException())]) {
            (d.Reply, d.Fails) = (Pass, e);
            Assert.AreEqual((null, "没能审查这条命令，模型没有回应"), await d.Judge("New-Item x.txt", ["TimeoutError"]) is var v ? (v.Ok, v.Why) : default);
        }
        d.Fails = new OperationCanceledException();
        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => d.Judge("New-Item x.txt", ["off"]));
    }

    [TestMethod] public async Task PassedOnceIsPassedUntilSomethingChanges() {
        using var d = new Desk();
        d.Put("a.py", "1");
        await d.Judge("python a.py");
        var v = await d.Judge("python a.py");
        Assert.AreEqual(1, d.Asked.Count);
        Assert.IsFalse(Reviewer.Changed(v.Files));
        await d.Judge("python a.py", ["做事", "别做了"]);
        await d.Judge("python a.py", rules: "不要运行脚本");
        d.Put("a.py", "22");
        Assert.IsTrue(Reviewer.Changed(v.Files));
        await d.Judge("python a.py");
        Assert.AreEqual(4, d.Asked.Count);
        StringAssert.Contains(d.Asked[1], "2. 别做了");
        StringAssert.Contains(d.Asked[2], "不要运行脚本");
        d.Reply = """{"why":"不行","ok":false}""";
        await d.Judge("New-Item y");
        await d.Judge("New-Item y");   // a refusal is not kept
        Assert.AreEqual(6, d.Asked.Count);
    }

    // ---------- not in Python's tests ----------

    [TestMethod] public async Task WhatCannotBeTakenApartIsForTheUser() {
        foreach (var parse in (Func<string, JsonObject>[])[_ => throw new IOException("gone"), _ => [], _ => new JsonObject { ["error"] = "", ["commands"] = "x" },
                     _ => new JsonObject { ["error"] = "", ["commands"] = new JsonArray((JsonNode?)null) }, _ => new JsonObject { ["error"] = null, ["commands"] = null }]) {
            var v = await new Reviewer(parse, _ => true, [], [], [("x", _ => Task.FromResult<string?>(Pass))]).Judge("dir", @"D:\", ["x"]);
            Assert.AreEqual((null, Commands.Why["opaque"]), (v.Ok, v.Why));
        }
        using var d = new Desk();
        Assert.AreEqual(Commands.Why["opaque"], (await d.Judge("cmd /c " + string.Concat(Enumerable.Repeat("wsl ", 1200)))).Why);
    }

    [TestMethod] public async Task ADeepPackageFileDoesNotEndTheProgram() {
        using var d = new Desk();
        d.Put("package.json", new string('[', 2_000_000));
        await Assert.ThrowsExceptionAsync<InsufficientExecutionStackException>(() => d.Judge("npm test"));
        d.Put("package.json", new JsonObject { ["scripts"] = new JsonObject([.. Enumerable.Range(0, 1500).Select(i => KeyValuePair.Create($"{i}", (JsonNode?)$"npm run {i + 1}"))]) }.ToJsonString());
        await Assert.ThrowsExceptionAsync<InsufficientExecutionStackException>(() => d.Judge("npm run 0"));
    }

    [TestMethod] public async Task ANumberTooLongForPythonIsForTheUser() {
        using var d = new Desk();
        d.Put("package.json", "{\"n\":-" + new string('1', 4300) + ",\"scripts\":{\"test\":\"echo a\"}}");
        Assert.AreEqual(true, (await d.Judge("npm test")).Ok);
        d.Put("package.json", "{\"n\":" + new string('1', 4301) + ",\"scripts\":{\"test\":\"echo a\"}}");
        StringAssert.Contains((await d.Judge("npm test")).Why, "找不到");
    }

    [TestMethod] public async Task APathTooLongForPythonIsForTheUser() {
        using var d = new Desk();
        foreach (int n in (int[])[259, 260]) {
            string folder = Path.Combine(d.Dir, new string('d', 100)), script = Path.Combine(folder, new string('e', n - folder.Length - 4) + ".py");
            Directory.CreateDirectory(folder);
            File.WriteAllText(script, "x = 1");
            string deep = Path.Combine(folder, new string('f', n - folder.Length - @"\\package.json".Length)), file = Path.Combine(deep, "package.json");
            Directory.CreateDirectory(deep);
            File.WriteAllText(file, """{"scripts":{"test":"echo a"}}""");
            Assert.AreEqual((n, n), (script.Length, file.Length));
            var (one, two) = (await d.Judge($"python '{script}'"), await d.R.Judge("npm test", deep, ["x"]));
            Assert.AreEqual((n < 260 ? true : (bool?)null, n < 260 ? true : (bool?)null), (one.Ok, two.Ok), $"{n}: {one.Why} {two.Why}");
        }
    }

    [TestMethod] public async Task ALinkedScriptChangesWithWhatItLeadsTo() {
        using var d = new Desk();
        d.Put("a.py", "1");
        try {
            File.CreateSymbolicLink(Path.Combine(d.Dir, "b.py"), Path.Combine(d.Dir, "a.py"));
        } catch (Exception e) when (FileErrors.Any(e)) {
            Assert.Inconclusive("this user may not make links");
        }
        var v = await d.Judge("python b.py");
        Assert.IsTrue(v.Ok);
        Assert.IsFalse(Reviewer.Changed(v.Files));
        d.Put("a.py", "22");
        Assert.IsTrue(Reviewer.Changed(v.Files));
    }

    [TestMethod] public void ThePromptIsTheOneOfPython() {
        string python = TestEnv.Tool("review.py");
        StringAssert.Contains(File.ReadAllText(python).ReplaceLineEndings("\n"), "SYS = \"\"\"" + Reviewer.Sys + "\"\"\"");
    }

    [TestMethod] public void TakesAnswersAsPython() => Golden.Check("review_answers", q =>
        Reviewer.Answer(S(q)) is var (ok, why) ? new JsonArray(ok, why) : null);

    [TestMethod] public void FindsImportsAsPython() {
        using var tmp = new TempFolder(@"x\y");
        string file = Path.Combine(AppContext.BaseDirectory, "golden", "review_files.jsonl");
        if (File.Exists(file)) foreach (var name in PyJson.Parse(File.ReadAllText(file))!.AsArray()) tmp.Put(S(name));
        Golden.Check("review_imports", q => new JsonArray([.. Reviewer.Imports(tmp.At(S(q![0])), S(q[1])).Select(p => (JsonNode)p.Replace(tmp.Path, "."))]));
    }

    static readonly Regex NotesOf = new(@"\n\n程序查出、命令里看不出来的情况：(\n[^\n]+)+");

    /// <summary>Steps in small folders, one after the other with the same Reviewer: see golden_review.py. In parts, each with folders
    /// of its own, as it takes a minute in one.</summary>
    [TestMethod, DataRow(0), DataRow(1), DataRow(2), DataRow(3), DataRow(4), DataRow(5)] public void GoesOnAsInPython(int part) {
        using var tmp = new TempFolder(@"x\y");
        using var own = new Parser();
        string top = PyPath.RealPath(tmp.Path), low = PyText.Lower(top), above = PyPath.DirName(PyPath.DirName(top));
        JsonNode? Hide(string s) => s.Replace(top, "<T>").Replace(low, "<t>").Replace(top.Replace('\\', '/'), "<T/>").Replace(above, "<A>").Replace(PyText.Lower(above), "<a>");
        string Fill(JsonNode? s) => S(s).Replace("<T>", top);

        // In the folder demo as written and where links lead to, and not in .git.
        bool Trusted(string p) {
            if (PyText.Slice(p, 2).Contains(':') || p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal)) return false;
            string full = PyPath.AbsPath(p);
            return new[] { full, PyPath.RealPath(full) }.Select(x => PyText.Lower(x) + "\\").All(x => x.StartsWith(low + @"\demo\", StringComparison.Ordinal) && !x.Contains(@"\.git\"));
        }

        JsonArray Run(JsonNode q) {
            var asked = new JsonArray();
            var replies = new Queue<JsonNode?>();
            var r = new Reviewer(own.Parse, Trusted, [.. q["roots"]!.AsArray().Select(Fill)], [.. q["own"]!.AsArray().Select(Fill)], [.. q["models"]!.AsArray().Select(m => (S(m), (Func<JsonArray, Task<string?>>)(messages => {
                Assert.AreEqual(Reviewer.Sys, S(messages[0]!["content"]));
                Assert.AreEqual("system user", string.Join(' ', messages.Select(x => S(x!["role"]))));
                string text = S(Hide(NotesOf.Replace(S(messages[1]!["content"]), "")));   // Python has no notes on links and git
                asked.Add(new JsonArray(S(m), PyText.Len(text) < 2000 ? text : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))));
                var reply = replies.Count > 0 ? replies.Dequeue() : null;
                return reply?.GetValueKind() == JsonValueKind.Number
                    ? throw new Exception[] { new TimeoutException(), new IOException(), new ToolError("x"), new KeyNotFoundException() }[reply.GetValue<int>()] : Task.FromResult((string?)reply);
            })))]);
            var made = new HashSet<string>();
            var grown = new Dictionary<string, int>();   // by how much a file is longer for the name of the folder
            var before = new List<Verdict?>();
            var steps = new JsonArray();
            foreach (var step in q["steps"]!.AsArray()) {
                foreach (var put in step!["put"]!.AsArray()) {
                    using var data = new MemoryStream();
                    using (var packed = new ZLibStream(new MemoryStream(Convert.FromBase64String(S(put![1]))), CompressionMode.Decompress)) packed.CopyTo(data);
                    // Byte by byte, as what is there need not be text.
                    byte[] raw = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(data.ToArray()).Replace("<T/>", Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(top.Replace('\\', '/')))));
                    string path = tmp.At(S(put[0]));
                    File.WriteAllBytes(path, raw);
                    File.SetLastWriteTimeUtc(path, new DateTime(put[2]!.GetValue<long>(), DateTimeKind.Utc));
                    made.Add(path);
                    grown[PyText.Lower(PyPath.RealPath(path))] = raw.Length - (int)data.Length;
                }
                foreach (var gone in step["gone"]!.AsArray()) File.Delete(tmp.At(S(gone)));
                asked.Clear();
                replies = new(step["replies"]!.AsArray());
                int times = 0;
                JsonNode got;
                // There nobody looks whether it can go to a folder.
                string? into = S(step["command"]).StartsWith("cd far;", StringComparison.Ordinal) ? PyPath.Join(Fill(step["cwd"]), "far") : null;
                if (into is not null && PyPath.Exists(into)) into = null;
                if (into is not null) Directory.CreateDirectory(into);
                using (step["hold"] is not { } hold ? null : hold[1]!.GetValue<bool>()
                           ? new FileStream(tmp.At(S(hold[0])), FileMode.Open, FileAccess.Read, FileShare.None) : new FileStream(tmp.At(S(hold[0])), FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                    try {
                        var v = r.Judge(Fill(step["command"]), Fill(step["cwd"]), [.. step["words"]!.AsArray().Select(S)], S(step["rules"]), () => times++).GetAwaiter().GetResult();
                        int same = before.IndexOf(v);
                        before.Add(v);
                        got = new JsonArray(v.Ok, Hide(v.Why), v.By, v.Reads, v.Error != "",
                            new JsonArray([.. v.Files.Select(f => new JsonArray(Hide(f.Key), f.Value is { } at ? new JsonArray(at.Time, at.Size - grown.GetValueOrDefault(PyText.Lower(PyPath.RealPath(f.Key)))) : null))]), same < 0 ? null : same);
                    } catch (Exception e) when (e is not UnitTestAssertException) {
                        before.Add(null);
                        got = "error";
                    }
                if (into is not null) Directory.Delete(into);
                steps.Add(new JsonArray(got, times, asked.DeepClone(), new JsonArray([.. before.Select(v => v is null ? null : (JsonNode)Reviewer.Changed(v.Files))])));
            }
            foreach (string path in made) File.Delete(path);
            return steps;
        }

        Golden.Check("review_steps", q => {
            if (q!["folders"] is not { } folders) return Run(q);
            foreach (var f in folders.AsArray()) Directory.CreateDirectory(tmp.At(S(f)));
            Directory.CreateDirectory(tmp.At("gone"));
            foreach (var link in q["links"]!.AsArray()) {
                using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{tmp.At(S(link![0]))}\" \"{tmp.At(S(link[1]))}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                Assert.AreEqual(0, p.ExitCode);
            }
            Directory.Delete(tmp.At("gone"));
            return null;
        }, part: part, parts: 6);
    }
}
