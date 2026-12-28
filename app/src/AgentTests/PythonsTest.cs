using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SightPilot.Agent;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

[TestClass]
public class PythonsTest {
    static JsonNode List(IEnumerable<JsonNode?> all) => new JsonArray([.. all]);
    static JsonNode Texts(IEnumerable<string> all) => List(all.Select(s => (JsonNode?)s));
    static string S(JsonNode? o) => o!.GetValue<string>();
    static JsonNode Rows(IEnumerable<Pythons.Found> found) => List(found.Select(p => Texts([p.Path, p.Version, p.Source])));

    static string Python(TempFolder dir, string name, string? version, string? dll = null, bool lib = true) {
        dir.Put($"{name}/python.exe");
        dir.Put($"{name}/python3.dll");
        if (version is not null) dir.Put($"{name}/include/patchlevel.h", $"#define PY_VERSION              \"{version}\"\n#define PY_VERSION_HEX 1\n");
        dir.Put($"{name}/python{dll ?? string.Concat(version!.Split('.')[..2])}.dll");
        if (lib) {
            dir.Put($"{name}/Lib/venv/__init__.py");
            dir.Put($"{name}/Lib/ensurepip/__init__.py");
        }
        return dir.At($"{name}/python.exe");
    }

    static void Same(string wanted, List<Pythons.Found> found) => Assert.AreEqual(wanted, string.Join('\n', found.Select(p => $"{p.Path}|{p.Version}|{p.Source}")));

    [TestMethod] public void NewestFirst() {
        using var dir = new TempFolder();
        string a = Python(dir, "a", "3.9.13"), b = Python(dir, "b", "3.12.4"), c = Python(dir, "c", "3.15.0a2"), d = Python(dir, "d", null, "310");
        Same($"{b}|3.12.4|PATH\n{d}|3.10|conda\n{a}|3.9.13|registry\n{c}|3.15.0a2|registry", Pythons.Find([a, c], [b, a.ToUpperInvariant()], [b, d]));
    }

    [TestMethod] public void WhatDoesNotCount() {
        using var dir = new TempFolder();
        string store = Python(dir, "Microsoft/WindowsApps", "3.13.1");
        string old = Python(dir, "old", "3.8.10"), bare = Python(dir, "bare", "3.12.1", lib: false), free = Python(dir, "free", "3.14.0", "314t");
        Same("", Pythons.Find([old, bare, free], [store, dir.At("none/python.exe"), @"\\server\share\python.exe"], []));
    }

    [TestMethod] public void Places() {
        using var dir = new TempFolder();
        string made = Python(dir, "base", "3.12.4");
        dir.Put("env/pyvenv.cfg", $"home = {dir.At("base")}\nversion = 3.12.4\n");
        dir.Put("env/Scripts/python.exe");
        dir.Put(".conda/environments.txt", $"{dir.At("conda")}\n{dir.At("conda/envs/work")}\n\n");
        string path = string.Join(';', $"\"{dir.At("env/Scripts")}\"", "", ".", @"\\server\share", dir.At("plain") + "\\");
        string? Env(string name) => name switch { "USERPROFILE" => dir.Path, "PATH" => path, _ => null };
        CollectionAssert.AreEqual(new[] { made, dir.At("plain/python.exe") }, Pythons.FromPath(Env).ToArray());
        CollectionAssert.AreEqual(new[] { "conda", "miniconda3", "anaconda3", "miniforge3" }.Select(x => dir.At(x + "/python.exe")).ToArray(), Pythons.FromConda(Env).ToArray());
    }

    [TestMethod] public void WhatSomebodyIsWriting() {
        using var dir = new TempFolder();
        using var file = new FileStream(dir.At("pyvenv.cfg"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        file.Write("home = C:\\x\n"u8);
        file.Flush();
        Assert.AreEqual(@"C:\x", Pythons.Base(dir.Path));
    }

    [TestMethod] public void ALinkThatLeadsNowhere() {
        using var dir = new TempFolder();
        string folder = Path.GetDirectoryName(Python(dir, "a", "3.12.4"))!, lib = dir.At("a/Lib/venv"), moved = dir.At("moved");
        Directory.Move(lib, moved);
        using (var p = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", lib, moved]) { RedirectStandardOutput = true, CreateNoWindow = true })!) p.WaitForExit();
        Assert.AreEqual("3.12.4", Pythons.Version(folder));
        Directory.Delete(moved, true);
        Assert.IsTrue(Path.Exists(lib));   // the link itself is still there
        Assert.IsNull(Pythons.Version(folder));
    }

    [TestMethod] public void AnEnvironmentWhosePythonIsALinkThatLeadsNowhere() {
        using var dir = new TempFolder();
        string made = Python(dir, "base", "3.12.4"), moved = dir.Put("moved.exe");
        Directory.CreateDirectory(dir.At("env/Scripts"));
        Directory.CreateDirectory(dir.At("env/Lib/site-packages/pip-25.0.dist-info"));
        dir.Put("env/pyvenv.cfg", $"home = {dir.At("base")}\n");
        try {
            File.CreateSymbolicLink(dir.At("env/Scripts/python.exe"), moved);
        } catch (Exception e) when (FileErrors.Any(e)) {
            Assert.Inconclusive("links to files are not allowed here: " + e.Message);
        }
        string Say() => Pythons.Describe(dir.At("env"), () => [new(made, "3.12.4", "PATH")]);
        StringAssert.Contains(Say(), "跑脚本用这个 Python");
        File.Delete(moved);
        StringAssert.Contains(Say(), "还没建");
    }

    /// <summary>In a registry file of its own; the values wanted are what winreg.QueryValue says.</summary>
    [TestMethod] public void RegistryValues() {
        using var dir = new TempFolder();
        Assert.AreEqual(0, RegLoadAppKey(dir.At("hive"), out var hive, 0xf003f, 0, 0));
        using var root = RegistryKey.FromHandle(hive);
        foreach (var (kind, text, wanted) in new[] { (1, "C:\\a\0", "C:\\a"), (1, "C:\\a", "C:\\a"), (1, "C:\\a\0\0", "C:\\a"), (1, "C:\\a\0b\0", "C:\\a"), (1, "", ""), (2, "%A%\0", null), (7, "C:\\a\0\0", null) }) {
            byte[] raw = Encoding.Unicode.GetBytes(text);
            using (var k = root.CreateSubKey("x")) Assert.AreEqual(0, RegSetValueEx(k.Handle, null, 0, kind, raw, raw.Length));
            Assert.AreEqual(wanted, Pythons.Default(root, "x"), $"{kind} {text}");
        }
        root.CreateSubKey("bare").Dispose();
        Assert.AreEqual("", Pythons.Default(root, "bare"));
        Assert.IsNull(Pythons.Default(root, "none"));
    }

    [DllImport("advapi32", CharSet = CharSet.Unicode, EntryPoint = "RegLoadAppKeyW")]
    static extern int RegLoadAppKey(string file, out SafeRegistryHandle key, int access, int options, int reserved);
    [DllImport("advapi32", CharSet = CharSet.Unicode, EntryPoint = "RegSetValueExW")]
    static extern int RegSetValueEx(SafeRegistryHandle key, string? name, int reserved, int kind, byte[] data, int size);

    [TestMethod] public void Describe() {
        using var dir = new TempFolder();
        string made = Python(dir, "it's", "3.12.4"), env = dir.At("home/python");
        var found = new List<Pythons.Found> { new(made, "3.12.4", "PATH") };
        string Say(string folder) => Pythons.Describe(folder, () => found);
        string text = Say(env);
        StringAssert.Contains(text, "还没建");
        string make = Regex.Match(text, "`(& .* -m venv .*?)`").Groups[1].Value;
        StringAssert.Contains(make, "it''s");
        dir.Put("home/python/Scripts/python.exe");
        dir.Put("home/python/pyvenv.cfg", $"home = {dir.At("gone")}\n");
        foreach (string d in new[] { "pip-25.0.dist-info", "python_docx-1.2.0.dist-info" }) Directory.CreateDirectory(Path.Combine(env, @"Lib\site-packages", d));
        StringAssert.Contains(Say(env), "还没建", "what it was made from is gone");
        dir.Put("home/python/pyvenv.cfg", $"home = {Path.GetDirectoryName(made)}\n");
        text = Say(env);
        StringAssert.Contains(text, "已装的库：python-docx 1.2.0\n");
        string install = Regex.Match(text, "`(& .* -m pip .*?)`").Groups[1].Value, code = Short().Match(text).Value;
        found.Clear();
        StringAssert.Contains(Say(dir.At("other")), "没有找到");
        string winget = Regex.Match(Say(dir.At("other")), "`(winget .*?)`").Groups[1].Value;
        string run = $@"& '{Path.Combine(env, @"Scripts\python.exe").Replace("'", "''")}' -X utf8 '{dir.Path}\.SightPilot\skills\x\a.py' '{dir.Path}\b.docx'";
        using var parser = new Parser();
        foreach (var (line, danger) in new[] { (make, "install"), (install, "install"), (winget, "install"), (code, null), (run, null) }) {
            var look = Commands.Look(parser.Parse, line, dir.Path, _ => true, [dir.At(".SightPilot")]);
            Assert.AreEqual((danger, ""), (look.Danger, look.Error), line);
        }
    }

    static Regex Short() => new(@"^& .* -c @'\n.*?\n'@$", RegexOptions.Singleline | RegexOptions.Multiline);

    [TestMethod] public void ShortCodeRunsAsTold() {
        using var dir = new TempFolder();
        // With the Python at hand in place of the environment's.
        string text = Pythons.Describe(dir.At("python"), () => [new(TestEnv.Python, "3.12.4", "PATH")]);
        string code = Short().Match(text).Value.Replace(dir.At("python/Scripts/python.exe"), TestEnv.Python);
        var ask = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + code]) {
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true };
        ask.Environment.Remove("PYTHONUTF8");
        using var p = Process.Start(ask)!;
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        Assert.AreEqual("你好", p.StandardOutput.ReadToEnd().Trim());
        p.WaitForExit();
    }

    [TestMethod] public void ThisComputer() {
        foreach (var p in Pythons.Find())
            Assert.IsTrue(File.Exists(p.Path) && Regex.IsMatch(p.Version, @"^3\.\d+") && !p.Path.Contains("WindowsApps"), p.ToString());
    }

    /// <summary>The registry cannot be made up here, so both look at the real one.</summary>
    [TestMethod] public void ThisComputerAsInPython() {
        var ask = new ProcessStartInfo(TestEnv.Python, ["-X", "utf8", TestEnv.Tool("golden_runs.py"), "here"]) {
            RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8, CreateNoWindow = true };
        using var p = Process.Start(ask)!;
        string[] said = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var mine = new[] { Rows(Pythons.Find()), Texts(Pythons.FromRegistry()), Texts(Pythons.FromPath()), Texts(Pythons.FromConda()) };
        CollectionAssert.AreEqual(said, mine.Select(m => PyJson.Write(m, ascii: true)).ToArray());
    }

    [TestMethod] public void Order() => Golden.Check("pythons_order", q => Math.Sign(Pythons.Order(S(q![0]), S(q[1]))));

    [TestMethod] public void Quoted() => Golden.Check("pythons_quoted", q => Pythons.Quoted(S(q)));

    [TestMethod] public void Expand() => Golden.Check("pythons_expand", q => Pythons.ExpandVars(S(q![0]), Given(q[1]!)));

    /// <summary>The variables of a question; upper and lower case are the same, as Windows has it.</summary>
    static Func<string, string?> Given(JsonNode env) {
        var all = env.AsObject().ToDictionary(v => v.Key, v => S(v.Value), StringComparer.OrdinalIgnoreCase);
        return all.GetValueOrDefault;
    }

    /// <summary>There the user is asked before anything is installed.</summary>
    static string AsPython(string text) => text.Replace("要用的一次装齐：", "要用的一次装齐，会弹窗问用户：").Replace("只要一次。", "只要一次，会弹窗问用户。");

    [TestMethod] public void MadeUpFolders() => Golden.Check("pythons_find", q => {
        using var dir = new TempFolder();
        JsonNode Swap(JsonNode o, string from, string to) => PyJson.Parse(PyJson.Write(o, ascii: false).Replace(from.Replace("\\", "\\\\"), to.Replace("\\", "\\\\")))!;
        q = Swap(q!, "<dir>", dir.Path);
        foreach (var (name, text) in q[0]!.AsObject()) dir.Put(name, S(text));
        var env = Given(q[1]!);
        string made = dir.At("env");
        List<Pythons.Found> Find() => Pythons.Find(q[2]!.AsArray().Select(S), Pythons.FromPath(env), Pythons.FromConda(env));
        return Swap(List([Texts(Pythons.FromPath(env)), Texts(Pythons.FromConda(env)), Rows(Find()), Pythons.Base(made),
            List(Pythons.Libs(made).OrderBy(l => l.Key, Comparer<string>.Create(PyText.Compare)).Select(l => Texts([l.Key, l.Value]))),
            Texts([AsPython(Pythons.Describe(made, Find)), AsPython(Pythons.Describe(dir.At("none"), Find))])]), dir.Path, "<dir>");
    });
}
