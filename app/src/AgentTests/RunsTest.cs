using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using SightPilot.Agent;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Checks of Runs.cs with real but harmless commands of its own.</summary>
[TestClass]
public class RunsTest {
    /// <summary>One test on the loop: its folder, its commands, and what they said of themselves.</summary>
    sealed class Bench(TempFolder dir) {
        public readonly TempFolder Dir = dir;
        public readonly List<string> Seen = [];
        public Runs Runs = null!;
        public readonly List<int> Pids = [];

        public async Task<Run> Start(string command, bool reads = true, string owner = "a", string? folder = null, int most = Runs.FullMost) {
            var r = await Runs.Start(command, Dir.Path, reads, owner, folder, most);
            Pids.Add(r.Pid);
            return r;
        }

        public string Script(string first = "") {
            Dir.Put("a.py", $"""
                import sys, time
                {first}
                print('ready', flush=True)
                try:
                    time.sleep(30)
                except KeyboardInterrupt:
                    open('clean.txt', 'w').write('yes')

                """);
            return $"& '{TestEnv.Python}' a.py; 'next'";
        }
    }

    static void Go(Func<Bench, Task> test) {
        using var dir = new TempFolder();
        Loop.Run(async () => {
            var b = new Bench(dir);
            b.Runs = new Runs(() => b.Seen.Add(string.Join(',', b.Runs.Live().Where(r => r.Away).Select(r => r.Id))), r => b.Seen.Add("ended " + r.Id));
            try {
                await test(b);
            } finally {
                await b.Runs.Close();
            }
            foreach (int pid in b.Pids) Assert.IsFalse(Alive(pid), $"{pid} is left");
        });
    }

    static bool Alive(int pid) {
        try {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        } catch (ArgumentException) {
            return false;
        }
    }

    /// <summary>Its process may be there already though Start() has not returned.</summary>
    [TestMethod] public void OneThatWasJustStartingIsEndedToo() => Go(async b => {
        var start = b.Runs.Start("Start-Sleep 30", null, true, "a");
        await b.Runs.Close();
        var run = await start;
        Assert.AreEqual("exit", run.EndedBy);
        Assert.IsFalse(Alive(run.Pid));
        await Assert.ThrowsExceptionAsync<ToolError>(() => b.Runs.Start("1", null, true, "a"));
    });

    /// <summary>Whoever started it does not wait for it any more.</summary>
    [TestMethod] public void OneThatWasJustStartingIsEndedThoughGivenUp() => Go(async b => {
        using var given = new CancellationTokenSource();
        var start = b.Runs.Start("Start-Sleep 30", null, true, "a").WaitAsync(given.Token);
        given.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => start);
        Assert.AreEqual(0, b.Runs.All.Count);
        await b.Runs.Close();
        var run = b.Runs.All.Single();
        Assert.AreEqual("exit", run.EndedBy);
        Assert.IsFalse(Alive(run.Pid));
    });

    static Task Ended(Run r, double s = 10) => r.Over.WaitAsync(TimeSpan.FromSeconds(s));

    static async Task Ready(Run r) {
        for (int i = 0; i < 200; i++) {
            if (r.Output().Contains("ready")) return;
            await Task.Delay(50);
        }
        Assert.Fail("never ready: " + r.Output());
    }

    /// <summary>A process with all that it started and what those started.</summary>
    static List<int> Tree(int pid) {
        var ask = new ProcessStartInfo("powershell.exe", ["-NoProfile", "-NonInteractive", "-Command", "Get-CimInstance Win32_Process | % { \"$($_.ProcessId) $($_.ParentProcessId)\" }"]) {
            RedirectStandardOutput = true, CreateNoWindow = true };
        using var p = Process.Start(ask)!;
        var all = p.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')).Select(l => (Id: int.Parse(l[0]), By: int.Parse(l[1]))).ToList();
        var tree = new List<int> { pid };
        for (int i = 0; i < tree.Count; i++) tree.AddRange(all.Where(x => x.By == tree[i] && !tree.Contains(x.Id)).Select(x => x.Id));
        return tree;
    }

    [TestMethod] public void Short() => Go(async b => {
        var r = await b.Start("Write-Output 你好; exit 3", false);
        await Ended(r);
        Assert.AreEqual("退出码 3\n你好", r.Tell());
        Assert.AreEqual(0, b.Seen.Count);   // it never went to the background
    });

    /// <summary>Windows runs no scripts until told otherwise, and npm is one. What the user chose stays.</summary>
    [TestMethod] public void ScriptsRunWhereNothingWasChosen() {
        using var dir = new TempFolder();
        dir.Put("a.ps1", "\"ran $args\"");
        string Out(params string?[] chosen) {
            var line = Run.Line("& .\\a.ps1 x", chosen);
            var how = new ProcessStartInfo(line[0], line[1..]) { WorkingDirectory = dir.Path, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
            how.Environment["PSExecutionPolicyPreference"] = "Restricted";   // as on a new computer, whatever this one has
            using var p = Process.Start(how)!;
            _ = p.StandardError.ReadToEndAsync();
            return p.StandardOutput.ReadToEnd().Trim();
        }
        Assert.AreEqual("ran x", Out(null, null, "Undefined"));
        Assert.AreEqual("", Out(null, "AllSigned"));
        Assert.AreEqual("", Out("Restricted", null));
    }

    [TestMethod] public void KeysOfTheUserAreNotHandedOn() => Go(async b => {
        (string, string)[] all = [("SOME_API_KEY1", "k-1"), ("MY_TOKEN", "k-2"), ("API_TOKENS", "k-12"), ("DB_PASSWORD", "k-3"), ("KEYBOARD", "k-4"), ("TOKENIZERS_PARALLELISM", "no"), ("MY_CREDENTIALS", @"C:\a\b.json"), ("GITHUB_PAT", "k-5"),
            ("SSH_PASSPHRASE", "k-6"), ("NPM_AUTH", "k-7"), ("PAT", "k-9"), ("GIT_URL", "https://k-10@github.com"), ("DB", "Server=x;Password=k-11"), ("DATABASE_URL", "postgres://me:k-8@host/db"), ("SITE_URL", "http://host:80/a@b")];
        var had = all.ToDictionary(v => v.Item1, v => Environment.GetEnvironmentVariable(v.Item1));
        foreach (var (name, value) in all) Environment.SetEnvironmentVariable(name, value);
        try {
            var run = await b.Start("$env:SOME_API_KEY1; $env:MY_TOKEN; $env:API_TOKENS; $env:DB_PASSWORD; $env:KEYBOARD; $env:GITHUB_PAT; $env:SSH_PASSPHRASE; $env:NPM_AUTH; $env:PAT; $env:GIT_URL; $env:DB; $env:DATABASE_URL; $env:SITE_URL; $env:TOKENIZERS_PARALLELISM; $env:MY_CREDENTIALS; [bool]$env:PATH");
            await Ended(run);
            CollectionAssert.AreEqual((string[])["k-4", "http://host:80/a@b", "no", @"C:\a\b.json", "True"], PyText.Split(Encoding.UTF8.GetString([.. run.Head])));
        } finally {
            foreach (var (name, value) in had) Environment.SetEnvironmentVariable(name, value);
        }
    });

    [TestMethod] public void VariablesKeepTheirNames() => Go(async b => {
        Environment.SetEnvironmentVariable("Mixed_Name", "1");
        try {
            var run = await b.Start("(Get-ChildItem env:mixed_name).Name");
            await Ended(run);
            CollectionAssert.AreEqual((string[])["Mixed_Name"], PyText.Split(Encoding.UTF8.GetString([.. run.Head])));
        } finally {
            Environment.SetEnvironmentVariable("Mixed_Name", null);
        }
    });

    [TestMethod] public void ALotOfOutput() => Go(async b => {
        var r = await b.Start("'first'; 'x'*400000; 'last'");
        await Ended(r);
        string text = r.Output();
        Assert.IsTrue(text.StartsWith("first") && text.EndsWith("last") && text.Contains("省略") && text.Length < FileText.OutChars + 50);
    });

    [TestMethod] public void LongOutputIsKeptInAFile() => Go(async b => {
        string folder = b.Dir.At("outputs");
        var small = await b.Start("'x'*3900", folder: folder);
        var r = await b.Start("'开始'; 'x'*300000; [char]0; '中间'; 'y'*300000; 'last'", folder: folder);
        var slow = await b.Start("'z'*5000; 'ready'; Start-Sleep 20", folder: folder);
        await Ended(small);
        await Ended(r);
        Assert.IsNull(small.Full);
        Assert.AreEqual(new string('x', 3900), small.Output(4000));
        string text = File.ReadAllText(r.Full!);
        Assert.AreEqual((300000, 300000), (text.Count(c => c == 'x'), text.Count(c => c == 'y')));
        Assert.IsTrue(text.Contains("中间") && text.StartsWith("开始") && text.TrimEnd().EndsWith("last") && !text.Contains('\0'));
        StringAssert.Matches(Path.GetFileName(r.Full!), new Regex(@"^\d{8}-\d{6}-r2\.txt$"));
        StringAssert.Contains(r.Tell(4000), $"全文在 {r.Full}，用 read 看");
        Assert.IsTrue(r.Output(4000).Length < 4300);
        await Ready(slow);
        Assert.IsTrue(Shared(slow.Full!).Contains("ready"));   // while it goes on
        Assert.AreEqual(2, Directory.GetFileSystemEntries(folder).Length);
        await b.Runs.End(slow, "model");
    });

    static string Shared(string path) {
        using var f = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        return f.ReadToEnd();
    }

    [TestMethod] public void OutputThatCannotBeWrittenOrNeverEnds() => Go(async b => {
        var r = await b.Start("'x'*300000; 'last'", folder: b.Dir.Put("file"));
        await Ended(r);
        Assert.IsTrue(r.Full is null && r.Output().EndsWith("last"));
        r = await b.Start("'x'*300000; 'last'", folder: b.Dir.At("outputs"), most: 10000);
        await Ended(r);
        Assert.IsTrue(File.ReadAllText(r.Full!).Length < 10100);
        Assert.IsTrue(r.Output().EndsWith("last"));
    });

    [TestMethod] public void WhatAProgramLeavesOpenIsNotWaitedFor() => Go(async b => {
        var t = Stopwatch.StartNew();
        var r = await b.Start("(Start-Process ping -ArgumentList '-n 60 127.0.0.1' -NoNewWindow -PassThru).Id; 'done'", false);
        await Ended(r, 30);   // PowerShell alone may take seconds while all other tests run
        Assert.IsTrue(t.Elapsed.TotalSeconds < 30);
        StringAssert.Contains(r.Output(), "done");
        int ping = int.Parse(Regex.Match(r.Output(), @"^\d+\r?$", RegexOptions.Multiline).Value);
        Assert.IsTrue(Alive(ping));
        using var p = Process.GetProcessById(ping);
        p.Kill();
        p.WaitForExit();
    });

    [TestMethod] public void EndedGently() => Go(async b => {
        var r = await b.Start(b.Script(), false);
        await Ready(r);
        b.Runs.Leave(r);
        StringAssert.Contains(r.Tell(), "还在运行（r1，已");
        await b.Runs.End(r, "user");
        Assert.IsTrue(File.Exists(b.Dir.At("clean.txt")));
        Assert.IsFalse(r.Output().Contains("next"));
        StringAssert.Contains(r.Tell(), "半成品");
        await Task.Yield();
        CollectionAssert.AreEqual(new[] { "r1", "", "ended r1" }, b.Seen);
    });

    [TestMethod] public void OneThatIgnoresItIsEndedByForce() => Go(async b => {
        var r = await b.Start(b.Script("import os, signal; signal.signal(signal.SIGINT, signal.SIG_IGN); print('pid', os.getpid(), flush=True)"), false);
        await Ready(r);
        int pid = int.Parse(PyText.Split(r.Output())[1]);
        await b.Runs.End(r, "model");
        Assert.IsTrue(r.Over.IsCompleted);
        await Task.Delay(300);
        Assert.IsFalse(Alive(pid));
    });

    /// <summary>The core always waits for the shell's next message. A helper that is given the same input hangs until one
    /// comes. Here this process gets such an input for a moment, so nothing else may run meanwhile.</summary>
    [TestMethod, DoNotParallelize] public void EndedWhileTheProcessReadsItsInput() {
        using var said = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        using var input = new AnonymousPipeClientStream(PipeDirection.In, said.GetClientHandleAsString());
        nint before = GetStdHandle(-10);
        var reader = new Thread(() => input.ReadByte()) { IsBackground = true };
        reader.Start();
        Assert.IsTrue(SetStdHandle(-10, input.SafePipeHandle.DangerousGetHandle()));
        try {
            Go(async b => {
                var r = await b.Start(b.Script(), false);
                await Ready(r);
                var t = Stopwatch.StartNew();
                await b.Runs.End(r, "user").WaitAsync(TimeSpan.FromSeconds(15));
                Assert.IsTrue(r.Over.IsCompleted);
                Assert.IsTrue(t.Elapsed.TotalSeconds < 2, $"{t.Elapsed}");
                Assert.IsTrue(File.Exists(b.Dir.At("clean.txt")));
                // Our own helper does not look at its input; Python does as it starts.
                Assert.AreEqual(0u, await Task.Run(() => Child.Run([TestEnv.Python, "-c", "pass"])).WaitAsync(TimeSpan.FromSeconds(10)));
            });
        } finally {
            SetStdHandle(-10, before);
            said.WriteByte(1);   // lets go of what hangs
            reader.Join();
        }
    }

    [DllImport("kernel32")] static extern nint GetStdHandle(int which);
    [DllImport("kernel32")] static extern bool SetStdHandle(int which, nint handle);

    [TestMethod] public void StopEndsOnlyWhatReads() => Go(async b => {
        var one = await b.Start("Start-Sleep 20");
        var two = await b.Start("Start-Sleep 20", false);
        var other = await b.Start("Start-Sleep 20", owner: "other");
        await b.Runs.Stop("a");
        Assert.AreEqual((true, false, false), (one.Over.IsCompleted, two.Over.IsCompleted, other.Over.IsCompleted));
        Assert.IsFalse(one.Tell().Contains("半成品"));
        CollectionAssert.AreEqual(new[] { "r2" }, b.Seen);
        await b.Runs.Close();
        Assert.AreEqual(0, b.Runs.Live().Count);
    });

    // From here on: not in the Python tests.

    [TestMethod] public void BothOutputsInOrder() => Go(async b => {
        var r = await b.Start("cmd /c \"for /l %i in (1,1,300) do @(echo 1& echo 2 1>&2& echo 3)\"");
        await Ended(r, 20);
        Assert.AreEqual(string.Concat(Enumerable.Repeat("123", 300)), PyText.NoSpaces(r.Output()));
    });

    [TestMethod] public void TwoAtOnce() => Go(async b => {
        string Say(char c) => $"1..40 | % {{ '{c}'*500; Start-Sleep -Milliseconds 5 }}; exit {(int)c}";
        var both = await Task.WhenAll(b.Start(Say('x')), b.Start(Say('y')));
        foreach (var r in both) b.Runs.Leave(r);
        await Task.WhenAll(both.Select(r => Ended(r, 20)));
        foreach (var (r, c) in both.Zip("xy")) {
            Assert.AreEqual(new string(c, 20000), PyText.NoSpaces(r.Output()));
            Assert.AreEqual((uint)c, r.Code);
        }
        CollectionAssert.AreEquivalent(new[] { "ended r1", "ended r2" }, b.Seen.Where(s => s.StartsWith("ended")).ToArray());
    });

    [TestMethod] public void NoneOfItsProcessesIsLeft() => Go(async b => {
        var all = new List<Process>();   // not by number: another may have it soon
        foreach (bool reads in new[] { true, false }) {
            var r = await b.Start(b.Script(), reads);
            await Ready(r);
            var tree = await Task.Run(() => Tree(r.Pid));
            Assert.IsTrue(tree.Count >= 2, "PowerShell and Python");
            var held = tree.ConvertAll(Process.GetProcessById);
            // One with the number of a program that ended long ago as its parent is not of this tree.
            all.AddRange(held.Where(p => p.StartTime >= held[0].StartTime));
            Assert.IsTrue(all.Count >= (reads ? 2 : 4), "PowerShell and Python");
            await b.Runs.End(r, "user");
        }
        for (int i = 0; i < 40 && all.Any(p => !p.HasExited); i++) await Task.Delay(50);
        Assert.AreEqual("", string.Join(", ", all.Where(p => !p.HasExited).Select(p => $"{p.ProcessName} {p.Id}")));
    });

    /// <summary>The output of one ends with it, though others were started at the same moment and go on.</summary>
    [TestMethod, DoNotParallelize] public void NoHandleGoesToAnother() {
        var slow = new List<(SafeProcessHandle Process, int Pid)>();
        try {
            var quick = new List<Task<string>>();
            for (int i = 0; i < 12; i++) {
                string text = $"{i}";
                quick.Add(Task.Run(() => {
                    using var write = Child.Pipe(out var read);
                    using var from = new StreamReader(new FileStream(read, FileAccess.Read, 0));
                    using var p = Child.Start(["cmd.exe", "/c", "echo " + text], null, write).Process;
                    write.Dispose();
                    return from.ReadToEnd().Trim();
                }));
                Task.Run(() => {
                    var p = Child.Start(["ping", "-n", "20", "127.0.0.1"]);
                    lock (slow) slow.Add(p);
                }).Wait();
            }
            Assert.IsTrue(Task.WaitAll([.. quick], 8000));
            CollectionAssert.AreEqual(Enumerable.Range(0, 12).Select(i => $"{i}").ToArray(), quick.Select(q => q.Result).ToArray());
            Assert.IsTrue(slow.All(p => Alive(p.Pid)));
        } finally {
            foreach (var (process, pid) in slow) {
                using (process) {
                    using (var p = Process.GetProcessById(pid)) p.Kill();
                    Child.Wait(process);
                }
            }
        }
    }

    /// <summary>As with asyncio: the error is noted, and everything else goes on.</summary>
    [TestMethod] public void AnErrorInACallbackDoesNotEndTheLoop() {
        bool on = false;
        Loop.Run(async () => {
            var runs = new Runs(ended: _ => throw new InvalidOperationException("made up"));
            var r = await runs.Start("Start-Sleep 1", null, true, "a");
            runs.Leave(r);
            await Ended(r);
            await Task.Delay(50);
            on = true;
        });
        Assert.IsTrue(on);
    }

    [TestMethod] public void LookedAtWhileItComes() {
        var r = new Run("r1", "", null, true, null);
        var writer = new Thread(() => {
            for (int i = 0; i < 400000; i++) r.Take(Encoding.ASCII.GetBytes($"{i:0000000}\n"));
        });
        writer.Start();
        int looks = 0;
        try {
            for (; writer.IsAlive; looks++) {
                var last = r.Output(4000).Split('\n').TakeLast(100).Where(l => l.Length == 7).Select(int.Parse).ToList();
                for (int i = 1; i < last.Count; i++) Assert.AreEqual(last[i - 1] + 1, last[i]);
            }
        } finally {
            writer.Join();
        }
        Assert.IsTrue(looks > 10, $"{looks}");
    }

    [TestMethod] public void WhatCannotBeStarted() => Go(async b => {
        var e = await Assert.ThrowsExceptionAsync<IOException>(() => b.Runs.Start("'x'", b.Dir.At("none"), true, "a"));
        Assert.IsTrue(FileErrors.Any(e) && e.Message != "" && (e.HResult & 0xffff) == 267, e.ToString());   // as Python has it
        Assert.AreEqual("embedded null character", (await Assert.ThrowsExceptionAsync<ToolError>(() => b.Start("'x\0'"))).Message);
        await Assert.ThrowsExceptionAsync<IOException>(() => b.Start(new string('x', 40000)));
        Assert.AreEqual("r4", (await b.Start("'x'")).Id);
    });

    [TestMethod] public void ExitCodesAreUnsigned() => Go(async b => {
        var r = await b.Start("exit -1");
        await Ended(r);
        Assert.AreEqual("退出码 4294967295", r.Tell());
    });

    [TestMethod] public void BrokenTextCutAtEveryPlace() {
        byte[] whole = [.. "a字é😀"u8, 0xff, 0xe4, 0xbd, .. "b"u8, 0xf0, 0x9f, 0x98, 0xc0, 0x80, 0xed, 0xa0, 0x80, .. "字"u8];
        using var dir = new TempFolder();
        byte[] start = [.. Enumerable.Repeat((byte)'x', 4001)];
        for (int i = 0; i <= whole.Length; i++) {
            var r = new Run($"r{i}", "", null, true, null, dir.Path);
            foreach (byte[] piece in new[] { start, whole[..i], whole[i..] }) r.Take(piece);
            r.CloseFile();
            Assert.AreEqual(new string('x', 4001) + "a字é😀\ufffd\ufffdb\ufffd\ufffd\ufffd\ufffd\ufffd\ufffd字", r.Output(), $"{i}");
            Assert.AreEqual(r.Output(), File.ReadAllText(r.Full!), $"{i}");
        }
    }

    static JsonNode List(params JsonNode?[] all) => new JsonArray(all);
    static JsonNode List<T>(IEnumerable<T> all) => new JsonArray([.. all.Select(x => JsonValue.Create(x))]);
    static string S(JsonNode? o) => o!.GetValue<string>();
    static byte[] Raw(JsonNode? o) => Convert.FromBase64String(S(o));
    static double N(JsonNode? o) => double.Parse(o!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
    static bool Yes(JsonNode? o) => o!.GetValue<bool>();

    [TestMethod] public void Span() => Golden.Check("runs_span", q => Runs.Span(N(q)));

    [TestMethod] public void Brief() => Golden.Check("runs_brief", q => Runs.Brief(S(q)));

    [TestMethod] public void Line() => Golden.Check("runs_line", q => Child.Line([.. q!.AsArray().Select(S)]));

    [TestMethod] public void Output() => Golden.Check("runs_output", q => {
        var r = new Run("r7", "", null, Yes(q![8]), null);
        r.Head.AddRange(Raw(q[0]));
        r.Tail.AddRange(Raw(q[1]));
        (r.Size, r.Full, r.EndedBy, r.Code) = ((long)N(q[2]), q[4]?.GetValue<string>(), q[5]?.GetValue<string>(), (uint)N(q[7]));
        if (Yes(q[6])) r.Finish();
        r.Took = N(q[9]);
        int most = (int)N(q[3]);
        return List(r.Output(most), r.Tell(most));
    });

    [TestMethod] public void Pieces() => Golden.Check("runs_take", q => {
        using var dir = new TempFolder();
        var r = new Run("r7", "", null, true, null, dir.At("out"), (int)N(q![1]));
        var sizes = new List<long>();
        foreach (var p in q[0]!.AsArray()) {
            byte[] unit = Raw(p![0]);
            r.Take([.. Enumerable.Repeat(unit, (int)N(p[1])).SelectMany(x => x)]);
            sizes.Add(r.Full is null ? -1 : new FileInfo(r.Full).Length);
        }
        r.CloseFile();
        byte[] text = r.Full is null ? [] : File.ReadAllBytes(r.Full);
        string said = r.Output((int)N(q[2]));
        if (r.Full is not null) said = said.Replace(r.Full, "FILE");
        return List(List(sizes), text.Length, Convert.ToBase64String(text[^Math.Min(60, text.Length)..]), r.Room, r.Size, r.Head.Count,
            Convert.ToBase64String([.. r.Tail.Take(30)]), List(PyText.Len(said), Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(said)))));
    });

    [TestMethod] public void Decoding() => Golden.Check("runs_decode", q => {
        var r = new Run("r7", "", null, true, null);
        var pieces = q!.AsArray().Select(Raw).ToList();
        var parts = pieces.Select(p => r.Decode(p)).ToList();
        byte[] whole = [.. pieces.SelectMany(p => p)];
        return List(List(parts), Run.Utf8.GetString(whole), Run.Whole.GetString(whole));
    });
}
