using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32.SafeHandles;
using SightPilot.Agent;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Port of test_backup.py. Nothing goes to the real recycle bin.</summary>
[TestClass]
public sealed class BackupTest : IDisposable {
    /// <summary>The program ends here.</summary>
    sealed class Crash : Exception;

    static readonly Exception Busy = new UnauthorizedAccessException("正被使用");
    static readonly Outcome Changed = new("changed", false), Restored = new("restored", false), Since = new("changed", true);

    readonly TempFolder tmp = new();
    readonly string root, folder;
    readonly List<byte[]> bin = [];
    Backup b;
    Hands t;

    public BackupTest() {
        (root, folder) = (tmp.At("trusted"), tmp.At("history/files"));
        Directory.CreateDirectory(root);
        b = Open();
        t = new(b);
    }

    public void Dispose() => tmp.Dispose();

    void Recycle(string path) {
        bin.Add(File.ReadAllBytes(path));
        File.Delete(path);
    }

    Backup Open(long most = FileText.Big) => new(folder, recycle: Recycle, most: most);

    string F(string name, string data = "") => tmp.Put("trusted/" + name, data);

    static string Read(string path) => File.ReadAllText(path);
    static void Write(string path, string data) => File.WriteAllText(path, data);

    static string Said(Backup b, string? turn = null, string? by = null) =>
        string.Join(' ', b.Changes(turn, by).Select(c => $"{Path.GetFileName(c.Path)}/{c.Op}/{c.State}"));

    string Said(string? turn = null, string? by = null) => Said(b, turn, by);
    string Last() => b.Changes()[^1].Id;

    static T Throws<T>(string part, Action act) where T : Exception {
        var e = Assert.ThrowsException<T>(act);
        StringAssert.Contains(e.Message, part);
        return e;
    }

    static Exception OsError(Action act) {
        try {
            act();
        } catch (Exception e) when (FileErrors.Any(e)) {
            return e;
        }
        throw new AssertFailedException("no OSError");
    }

    /// <summary>What tools.py does with a backup around its changes: the lock, Keep, saving, Done.</summary>
    sealed class Hands(Backup b, string by = "") {
        public string Turn = "t1";
        /// <summary>Whether to go on without a backup, or to take back what was changed since.</summary>
        public Func<bool>? Ask;
        readonly HashSet<string> large = [];
        readonly Dictionary<string, (DateTime, long)> seen = [];

        static (DateTime, long) Stamp(string p) => new FileInfo(p) is var f ? (f.LastWriteTimeUtc, f.Length) : default;

        public string Read(string p) {
            seen[p] = Stamp(p);
            return FileText.Load(p).Text;
        }

        public void Write(string p, string text) => Change(p, () => {
            if (File.Exists(p) && (!seen.TryGetValue(p, out var was) || was != Stamp(p))) throw new ToolError("在读取后被改动过");
            return new UTF8Encoding(false).GetBytes(text);
        });

        public void Edit(string p, string old, string with) => Change(p, () => {
            byte[] raw = File.ReadAllBytes(p);
            var (text, encoding) = FileText.Decode(raw);
            int i = text.IndexOf(old, StringComparison.Ordinal);
            if (i < 0) throw new ToolError("文件里没有这段原文");
            text = text[..i] + with + text[(i + old.Length)..];
            return encoding == FileText.Utf16 ? [0xff, 0xfe, .. Encoding.Unicode.GetBytes(text)] : new UTF8Encoding(false).GetBytes(text);
        });

        void Change(string p, Func<byte[]> make) {
            while (true) {
                try {
                    lock (b.Lock) {
                        byte[] raw = make();
                        Keep(p, Turn);
                        try {
                            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                            FileText.Put(p, f => f.Write(raw));
                        } finally {
                            Done(p, Turn);
                        }
                        seen[p] = Stamp(p);
                    }
                    return;
                } catch (TooBig e) {
                    WithoutBackup(e);
                }
            }
        }

        void Keep(string p, string turn) {
            if (large.Contains(PyPath.NormCase(p))) return;
            try {
                b.Keep(turn, p, by);
            } catch (Exception e) when (FileErrors.Any(e)) {
                throw new ToolError($"没有改：备份不了 {p}", e);
            }
        }

        void Done(string p, string turn) {
            try {
                b.Done(turn, p, by);
            } catch (Exception e) when (FileErrors.Any(e)) { }   // the original is safe, and the change itself went well
        }

        void WithoutBackup(TooBig e) {
            if (Ask is null || !Ask()) throw new ToolError($"已拦截：{e.Message}，用户没有同意", e);
            large.Add(PyPath.NormCase(e.Path));
        }

        public void Before(string[] paths, string? turn = null) {
            foreach (string p in paths)
                while (true) {
                    try {
                        lock (b.Lock) Keep(p, turn ?? Turn);
                        break;
                    } catch (TooBig e) {
                        WithoutBackup(e);
                    }
                }
        }

        public void After(string[] paths, string? turn = null) {
            foreach (string p in paths)
                lock (b.Lock) Done(PyPath.RealPath(PyPath.AbsPath(p)), turn ?? Turn);
        }

        public Change Restore(string p) {
            var last = b.Changes().LastOrDefault(c => PyPath.NormCase(c.Path) == PyPath.NormCase(p) && c.State == "changed") ?? throw new ToolError("没有能撤回的改动");
            if (b.Restore(last.Id).Touched) {
                if (Ask is null || !Ask()) throw new ToolError("没有撤回：用户没有同意去掉它们");
                b.Restore(last.Id, true);
            }
            return last;
        }
    }

    // --- through the tools ---

    [TestMethod] public void BackAndForth() {
        byte[] data = [0xff, 0xfe, .. Encoding.Unicode.GetBytes("一\r\n二\n")];
        string p = tmp.Put("trusted/a.txt", data);
        t.Edit(p, "一", "1");
        t.Edit(p, "二", "2");
        byte[] made = File.ReadAllBytes(p);
        Assert.AreEqual("a.txt/changed/changed", Said());   // one for the whole turn
        t.Restore(p);
        CollectionAssert.AreEqual(data, File.ReadAllBytes(p));
        Assert.AreEqual("a.txt/changed/restored", Said());
        Throws<ToolError>("没有能撤回", () => t.Restore(p));
        Assert.AreEqual(Changed, b.Redo(Last()));
        CollectionAssert.AreEqual(made, File.ReadAllBytes(p));
        Assert.AreEqual(Restored, b.Restore(Last()));
        CollectionAssert.AreEqual(data, File.ReadAllBytes(p));
    }

    [TestMethod] public void ANewFileGoesToTheRecycleBin() {
        string p = Path.Combine(root, "deep", "new.txt");
        t.Write(p, "x");
        Assert.AreEqual("new.txt/new/changed", Said());
        Assert.AreEqual("new", t.Restore(p).Op);
        Assert.AreEqual("x", Encoding.UTF8.GetString(bin.Single()));
        Assert.IsFalse(File.Exists(p));
        b.Redo(Last());
        Assert.AreEqual("x", Read(p));
    }

    [TestMethod] public void WhatTheUserChangedSinceIsAskedAbout() {
        string p = F("a.txt", "one\ntwo\n");
        t.Edit(p, "one", "1");
        Write(p, "1\ntwo\n```\nmine\n");
        Assert.AreEqual(Since, b.Restore(Last()));
        var since = b.Diff(Last(), true);
        CollectionAssert.Contains(since, new DiffRow("add", "mine"));
        Assert.IsFalse(since.Any(r => r.Text.Contains("one")));
        t.Ask = () => false;
        Throws<ToolError>("没有同意", () => t.Restore(p));
        Assert.AreEqual("1\ntwo\n```\nmine\n", Read(p));
        t.Ask = () => true;
        t.Restore(p);
        Assert.AreEqual("one\ntwo\n", Read(p));
        b.Redo(Last());
        Assert.AreEqual("1\ntwo\n```\nmine\n", Read(p));   // theirs is there again
        Assert.IsTrue(b.Restore(Last()).Touched);          // and not lost without a question the next time
        b.Restore(Last(), true);
        Write(p, "later");
        Assert.AreEqual(new Outcome("restored", true), b.Redo(Last()));
        Assert.AreEqual("later", Read(p));
        t.Ask = null;
        t.Read(p);
        t.Write(p, "x");
        Write(p, "later still");
        Throws<ToolError>("没有撤回", () => t.Restore(p));
        Assert.AreEqual("later still", Read(p));
    }

    [TestMethod] public void ChangesOfTheUserWithinATurn() {
        string p = F("a.txt", "0");
        t.Edit(p, "0", "1");
        Write(p, "1 mine");
        t.Edit(p, "1", "2");
        Assert.AreEqual("a.txt/changed/changed a.txt/changed/changed", Said());
        t.Restore(p);
        Assert.AreEqual("1 mine", Read(p));
    }

    [TestMethod] public void TurnsAndAgents() {
        string p = F("a.txt", "0"), q = F("b.txt", "0");
        var sub = new Hands(b, "a1");
        t.Read(p);
        t.Write(p, "1");
        sub.Read(p);
        sub.Write(p, "2");
        sub.Read(q);
        sub.Write(q, "2");
        Throws<ToolError>("被改动过", () => t.Write(p, "3"));
        t.Read(p);
        t.Turn = "t2";
        t.Write(p, "3");
        Assert.AreEqual("t1/ t1/a1 t1/a1 t2/", string.Join(' ', b.Changes().Select(c => $"{c.Turn}/{c.By}")));
        Assert.AreEqual("a.txt/changed/changed b.txt/changed/changed", Said(by: "a1"));
        Assert.AreEqual(3, b.Changes("t1").Count);
        Assert.IsTrue(b.Restore(b.Changes()[0].Id).Touched);   // changed again since
        foreach (string want in new[] { "2", "1", "0" }) {
            t.Restore(p);
            Assert.AreEqual(want, Read(p));
        }
        Assert.AreEqual(4, b.Changes().Select(c => c.Id).Distinct().Count());
    }

    [TestMethod] public void Commands() {
        string p = F("a.txt", "0"), q = F("same.txt", "0"), gone = F("gone.txt", "0"), made = Path.Combine(root, "new.txt");
        t.Before([p, q, gone, made], "t0");
        Assert.AreEqual("", Said());
        Write(p, "1");
        File.Delete(gone);
        Write(made, "1");
        t.Turn = "t2";   // the command went on in the background
        var th = new Thread(() => t.After([$"{root}/x/../a.txt", q.ToUpperInvariant(), gone, made], "t0"));   // as the model wrote them
        th.Start();
        th.Join();
        Assert.AreEqual("a.txt/changed/changed gone.txt/deleted/changed new.txt/new/changed", Said("t0"));
        t.Restore(gone);
        Assert.AreEqual("0", Read(gone));
        b.Redo(b.Changes()[1].Id);
        Assert.IsFalse(File.Exists(gone));
    }

    [TestMethod] public void TooBigForABackup() {
        b = Open(10);
        t = new(b);
        string p = F("a.txt", "0123456789 more");
        Assert.ThrowsException<TooBig>(() => b.Keep("t", p));
        int asked = 0;
        t.Ask = () => ++asked > 1;
        Throws<ToolError>("没有同意", () => t.Edit(p, "more", "x"));
        Assert.AreEqual("0123456789 more", Read(p));
        t.Edit(p, "more", "less and less");
        t.Edit(p, "less and", "even less and");   // not asked again
        Assert.AreEqual((2, ""), (asked, Said()));
        t.Ask = null;
        Throws<ToolError>("已拦截", () => t.Before([F("b.txt", "0123456789 more")]));
    }

    /// <summary>What a file became is known by its hash alone if it is too big by then.</summary>
    [TestMethod] public void GrownTooBig() {
        b = Open(10);
        string p = F("a.txt", "0123456789");   // just fits
        b.Keep("t", p);
        Write(p, "0123456789 more");
        b.Done("t", p);
        Assert.AreEqual(Hash(p), (string?)b.Items[0]!["new"]);
        Assert.IsFalse(File.Exists(Path.Combine(folder, Hash(p))));
        b.Restore(Last(), true);
        Assert.AreEqual("0123456789", Read(p));
    }

    [TestMethod] public void IdsWhenTheClockWasPutBack() {
        b.Keep("t", F("a.txt"));
        b.Items[0]!["id"] = "ffffffffffff";
        b.Keep("t", F("b.txt"));
        Assert.AreEqual("f100000000000", (string?)b.Items[1]!["id"]);
    }

    [TestMethod] public void NothingIsChangedWithoutABackup() {
        string p = F("a.txt", "0");
        void Fail(string name) => b.Step = s => {
            if (s == name) throw Busy;
        };
        foreach (string name in new[] { "store", "write" }) {
            Fail(name);
            Throws<ToolError>("没有改", () => t.Edit(p, "0", "1"));
            Assert.AreEqual(("0", 0), (Read(p), b.Items.Count));
        }
        b.Step = null;
        using (File.Open(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) OsError(() => t.Edit(p, "0", "1"));   // and a change that failed is none
        Assert.AreEqual("", Said());
        Fail("store");   // the original is there already, what it became could not be kept
        t.Edit(p, "0", "1");
        b.Step = null;
        Assert.AreEqual("1", Read(p));
        Assert.IsTrue(b.Restore(Last()).Touched);
    }

    /// <summary>Each reads and writes in turns; no change of the other's may get lost.</summary>
    [TestMethod] public void TwoAtOnce() {
        string p = F("a.txt", "0\n");
        var sub = new Hands(b, "a1");
        void Work(Hands hands, string name) {
            for (int i = 0; i < 15; i++)
                while (true) {
                    try {
                        hands.Write(p, $"{hands.Read(p)}{name}{i}\n");
                        break;
                    } catch (Exception e) when (e is ToolError || FileErrors.Any(e)) { }
                }
        }
        Thread[] each = [new(() => Work(t, "m")), new(() => Work(sub, "s"))];
        foreach (var th in each) th.Start();
        foreach (var th in each) th.Join();
        var want = new[] { "0" }.Concat("ms".SelectMany(n => Enumerable.Range(0, 15).Select(i => $"{n}{i}"))).ToArray();
        CollectionAssert.AreEquivalent(want, Read(p).Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [TestMethod] public void TheLockIsOneForAll() {
        string p = F("a.txt", "0"), q = F("b.txt", "0");
        Action[] all = [() => b.Keep("t", q), () => b.Done("t", q), () => b.Changes(), () => b.Diff("f0"), () => b.Restore("f0"), () => b.Redo("f0"), () => b.Prune()];
        var through = new bool[all.Length];
        using var begun = new CountdownEvent(all.Length);
        var threads = all.Select((act, i) => new Thread(() => {
            begun.Signal();
            try {
                act();
            } catch (ToolError) { }   // f0 is not there
            through[i] = true;
        })).ToArray();
        lock (b.Lock) {   // held by the tools
            b.Keep("t", p);   // which come back in
            foreach (var th in threads) th.Start();
            begun.Wait();
            Thread.Sleep(300);
            Assert.AreEqual("", string.Join(' ', Enumerable.Range(0, all.Length).Where(i => through[i])));
        }
        foreach (var th in threads) th.Join();
        Assert.IsTrue(through.All(x => x));
    }

    // --- the folder ---

    [TestMethod] public void AfterARestart() {
        string p = F("a.txt", "0");
        t.Edit(p, "0", "1");
        var again = Open();
        CollectionAssert.AreEqual(b.Changes(), again.Changes());
        again.Restore(again.Changes()[0].Id);
        again = Open();
        Assert.AreEqual("a.txt/changed/restored", Said(again));
        again.Redo(again.Changes()[0].Id);
        Assert.AreEqual("1", Read(p));
    }

    /// <summary>Ends at step number at, of these. Whether it got that far.</summary>
    bool Run(Action act, int at, params string[] steps) {
        int n = 0;
        b.Step = s => {
            if (steps.Contains(s) && ++n == at) throw new Crash();
        };
        try {
            act();
        } catch (Crash) {
            return true;
        } finally {
            b.Step = null;
        }
        return false;
    }

    /// <summary>The program ends before each step in turn that changes the disk; what was there can always be had back.</summary>
    [TestMethod]
    [DataRow("store", "write", "bring")]                    // as in Python
    [DataRow("store", "write", "bring", "flush", "move")]   // and within them
    public void ACrashAtAnyStep(params string[] steps) {
        int k;
        for (k = 1; k < 20; k++) {   // while changing
            string p = F($"a{k}.txt", "old");
            t = new(b);
            bool crashed = Run(() => t.Edit(p, "old", "new"), k, steps);
            b = Open();
            if (Read(p) == "new") b.Restore(Last(), true);
            else Assert.IsFalse(b.Changes().Any(c => c.Path == p));
            Assert.AreEqual("old", Read(p));
            if (!crashed) break;
        }
        Assert.IsTrue(k > 4);
        foreach (bool force in new[] { false, true }) {   // while taking back, also with changes of the user's in it, and while putting there again
            for (k = 1; k < 20; k++) {
                string p = F($"b{force}{k}.txt", "old"), want = "new";
                t = new(b);
                t.Edit(p, "old", "new");
                if (force) Write(p, want = "new mine");
                string ident = Last();
                bool crashed = Run(() => b.Restore(ident, force), k, steps);
                Assert.IsTrue(Read(p) == "old" || Read(p) == want);
                b = Open();
                b.Restore(ident, force);
                Assert.AreEqual("old", Read(p));
                Run(() => b.Redo(ident), k, steps);
                b = Open();
                b.Redo(ident);
                Assert.AreEqual(want, Read(p));
                if (!crashed) break;
            }
            Assert.IsTrue(k > 3);
        }
    }

    static void Copy(string from, string to) {
        if (Directory.Exists(to)) Directory.Delete(to, true);
        Directory.CreateDirectory(to);
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) {
            string at = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            using var src = FileText.Open(f);
            using var dst = File.Create(at);
            src.CopyTo(dst);
        }
    }

    static string Hash(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>The same with a program that is killed, so that nothing cleans up after it: at every step the disk is put aside
    /// as it is, and later a new program starts from each of these.</summary>
    [TestMethod] public void KilledAtAnyStep() {
        string p = F("a.txt", "old"), made = Path.Combine(root, "new.txt"), gone = F("gone.txt", "old");
        var states = new List<(string At, string During)>();
        string during = "";
        void Photo(string step) {
            string at = tmp.At($"photo{states.Count}");
            Copy(root, Path.Combine(at, "trusted"));
            if (Directory.Exists(folder)) Copy(folder, Path.Combine(at, "files"));
            states.Add((at, $"{during}, {step}"));
            // Whatever the index names is on the disk by then, whole.
            if (!File.Exists(Path.Combine(folder, "index.json"))) return;
            foreach (var r in PyJson.Parse(Read(Path.Combine(folder, "index.json")))!["items"]!.AsArray())
                foreach (string key in new[] { "old", "new", "back" })
                    if ((string?)r![key] is { } name && name != "?") Assert.AreEqual(name, Hash(Path.Combine(folder, name)), $"{during}, {step}");
        }
        b.Step = Photo;
        void Do(string what, Action act) {
            during = what;
            act();
            Photo("end");
        }
        Do("edit", () => t.Edit(p, "old", "new"));
        Do("create", () => t.Write(made, "new"));
        Do("command", () => {
            t.Before([gone]);
            Photo("kept");
            File.Delete(gone);
            Photo("deleted");
            t.After([gone]);
        });
        var ids = b.Changes().Select(c => c.Id).ToArray();
        Assert.AreEqual(3, ids.Length);
        Do("restore", () => b.Restore(ids[0]));
        Do("redo", () => b.Redo(ids[0]));
        Do("theirs", () => Write(p, "new mine"));
        Do("force", () => b.Restore(ids[0], true));
        Do("redo theirs", () => b.Redo(ids[0]));
        Do("bin", () => b.Restore(ids[1]));
        Do("redo new", () => b.Redo(ids[1]));
        Do("undelete", () => b.Restore(ids[2]));
        Do("delete", () => b.Redo(ids[2]));
        Do("prune", () => b.Prune());
        b.Step = null;
        Assert.IsTrue(states.Count > 50, $"{states.Count}");
        foreach (var (at, name) in states) {
            Copy(Path.Combine(at, "trusted"), root);
            if (Directory.Exists(Path.Combine(at, "files"))) Copy(Path.Combine(at, "files"), folder);
            else if (Directory.Exists(folder)) Directory.Delete(folder, true);
            string? now = Read(p), mine = File.Exists(made) ? Read(made) : null;
            b = Open();
            // All back to what it was before the assistant came.
            foreach (var c in b.Changes().AsEnumerable().Reverse()) {
                b.Redo(c.Id);   // ended while putting it there again, it counts as restored though the file is there already
                b.Restore(c.Id, true);
            }
            Assert.AreEqual("old", Read(p), name);
            Assert.IsFalse(File.Exists(made), name);
            Assert.AreEqual("old", Read(gone), name);
            // And what was there when it ended is not lost either.
            foreach (var c in b.Changes()) b.Redo(c.Id);
            if (now != "old") Assert.AreEqual(now, Read(p), name);
            if (mine is not null) Assert.AreEqual(mine, Read(made), name);
            b.Prune();
            Assert.IsFalse(Directory.Exists(folder) && Directory.EnumerateFiles(folder, "~*").Any(), name);   // what was left half written goes
        }
    }

    /// <summary>The order that makes it safe, step by step.</summary>
    [TestMethod] public void TheOrderOfSteps() {
        string p = F("a.txt", "old"), log = "", shown = "";
        string index = Path.Combine(folder, "index.json");
        b.Step = s => {
            log += s + " ";
            if (s == "bring") shown = Read(index);
        };
        b.Keep("t", p);
        Assert.AreEqual("store flush move write flush move ", log);
        Assert.AreEqual("old", Read(Path.Combine(folder, Hash(p))));
        StringAssert.Contains(Read(index), Hash(p));
        Write(p, "new");
        log = "";
        b.Done("t", p);
        Assert.AreEqual("store flush move write flush move ", log);
        Write(p, "new mine");
        string mine = Hash(p);
        log = "";
        b.Restore(Last(), true);
        Assert.AreEqual("store flush move write flush move bring write flush move ", log);
        StringAssert.Contains(shown, $"\"back\": \"{mine}\"");   // it is known where theirs went before the file is touched
        log = "";
        b.Redo(Last());
        Assert.AreEqual("bring write flush move ", log);
    }

    [TestMethod] public void EndedWhileACommandRan() {
        string p = F("a.txt", "0"), q = F("b.txt", "0");
        t.Before([p, q]);
        Write(p, "1");
        b = Open();
        Assert.AreEqual("a.txt/changed/changed", Said());
        Assert.IsTrue(b.Restore(Last()).Touched);   // nobody knows who changed it last
        CollectionAssert.Contains(b.Diff(Last()), new DiffRow("add", "1"));
        b.Restore(Last(), true);
        Assert.AreEqual("0", Read(p));
    }

    [TestMethod] public void ARestoreThatFails() {
        string p = F("a.txt", "0");
        t.Edit(p, "0", "1");
        using (File.Open(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) OsError(() => b.Restore(Last()));
        Assert.AreEqual(("1", "a.txt/changed/changed", false), (Read(p), Said(), b.Items[0]!.AsObject().ContainsKey("back")));
        foreach (string f in Directory.GetFiles(folder))
            if (Path.GetFileName(f) != "index.json") Write(f, "broken");
        Throws<ToolError>("坏了", () => b.Restore(Last()));
        Assert.AreEqual("1", Read(p));
        Assert.ThrowsException<ToolError>(() => b.Restore("f0"));
    }

    [TestMethod] public void AFolderThatBecameALink() {
        string p = F("d/a.txt", "0"), outside = tmp.Put("out/a.txt", "1");
        t.Edit(p, "0", "1");
        Directory.Move(Path.Combine(root, "d"), Path.Combine(root, "e"));
        if (Start("cmd.exe", "/c", "mklink", "/J", Path.Combine(root, "d"), tmp.At("out")).Code != 0) Assert.Inconclusive("cannot make a junction here");
        Throws<ToolError>("指向别的位置", () => b.Restore(Last(), true));
        Assert.AreEqual("1", Read(outside));
    }

    [TestMethod] public void Prune() {
        string p = F("a.txt", "0"), q = F("b.txt", "0");
        foreach (string x in new[] { p, q }) {
            t.Read(x);
            t.Write(x, x);
        }
        string old = b.Changes()[0].Id;
        void Age() => b.Items[0]!["at"] = (long)b.Items[0]!["at"]! - 31L * 86400 * 1000;
        Age();
        b.Prune();
        Assert.AreEqual("b.txt/changed/changed", Said());
        Assert.AreEqual(3, Directory.GetFiles(folder).Length);   // index, before, after
        b.Restore(Last());
        Assert.AreEqual("0", Read(q));
        Age();
        b.Prune();
        Assert.IsFalse(Directory.Exists(folder));
        b = Open();
        b.Prune();
        t = new(b);
        t.Read(p);
        t.Write(p, "x");
        Assert.AreNotEqual(old, Last());
    }

    [TestMethod] public void ASpoiltIndex() {
        foreach (string text in new[] { "{", "[]", "{}", "\ufeff{\"items\": []}", "" }) {
            string p = F("a.txt", "0");
            t = new(b);
            t.Edit(p, "0", "1");
            Write(Path.Combine(folder, "index.json"), text);
            b = Open();
            Assert.AreEqual(0, b.Changes().Count);
            b.Prune();
            Assert.IsTrue(Directory.GetFiles(folder).Any(f => Read(f) == "0"), text);   // may still be found by hand
            File.SetLastWriteTimeUtc(Directory.GetFiles(folder).Single(f => Read(f) == "0"), DateTime.UtcNow.AddDays(-31));
            b.Prune();
            Assert.IsFalse(Directory.GetFiles(folder).Any(f => Read(f) == "0"), text);   // but not for ever
            Directory.Delete(folder, true);
            b = Open();
        }
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, "index.json"), [0xff, 0x7b]);   // no text at all
        Assert.AreEqual(0, Open().Changes().Count);
        Assert.AreEqual(1, Directory.GetFiles(folder, "index.bad-*").Length);
    }

    [TestMethod] public void AFileThatIsBeingWritten() {
        string p = F("a.log", "0");
        using (var f = File.Open(p, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) {
            b.Keep("t1", p);
            f.Write("1"u8);
            f.Flush();
            b.Done("t1", p);
            Assert.AreEqual("del 0 add 1", string.Join(' ', b.Diff(Last()).Select(r => $"{r.Op} {r.Text}")));
        }
        b.Restore(Last());
        Assert.AreEqual("0", Read(p));
    }

    // --- what goes wrong ---

    [TestMethod] public void ChangedWhileItIsTakenBack() {
        string p = F("a.txt", "0");
        t.Edit(p, "0", "1");
        b.Step = s => {
            if (s == "store") Write(p, "mine");   // after it was looked at
        };
        Assert.AreEqual(Since, b.Restore(Last()));
        b.Step = null;
        Assert.AreEqual(("mine", "a.txt/changed/changed"), (Read(p), Said()));
        File.Delete(p);
        Directory.CreateDirectory(p);
        Throws<ToolError>("现在是文件夹", () => b.Restore(Last(), true));
    }

    /// <summary>Also where the path is longer than most of Windows takes.</summary>
    [TestMethod] public void ALinkFarDown() {
        string far = string.Join('/', Enumerable.Repeat(new string('d', 60), 5)), p = F(far + "/x/a.txt", "0"), x = Path.GetDirectoryName(p)!, outside = tmp.Put("out/a.txt", "1");
        t.Edit(p, "0", "1");
        Assert.AreEqual(p, PyPath.RealPath(p));
        Directory.Move(x, x + "2");
        try {
            Directory.CreateSymbolicLink(x, tmp.At("out"));
        } catch (Exception e) when (FileErrors.Any(e)) {
            Assert.Inconclusive("cannot make a link here");
        }
        Assert.AreEqual(outside, PyPath.RealPath(p));
        Throws<ToolError>("指向别的位置", () => b.Restore(Last(), true));
        Assert.AreEqual("1", Read(outside));
    }

    /// <summary>A virus scanner may look at it for a moment, so it is tried for a quarter of a second.</summary>
    [TestMethod] public void AnIndexInUse() {
        string p = F("a.txt", "0"), index = Path.Combine(folder, "index.json");
        b.Keep("t", p);
        string was = Read(index);
        using (File.Open(index, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) {
            var time = Stopwatch.StartNew();
            OsError(() => b.Keep("t2", p));
            Assert.IsTrue(time.ElapsedMilliseconds > 200);
        }
        Assert.AreEqual((was, 1), (Read(index), b.Items.Count));
    }

    /// <summary>A key that is missing is not the same as null, which would have the file taken away.</summary>
    [TestMethod] public void ASpoiltRecordTakesNothingAway() {
        string p = F("a.txt", "0");
        t.Edit(p, "0", "1");
        b.Restore(Last());
        b.Items[0]!.AsObject().Remove("back");
        Assert.ThrowsException<KeyNotFoundException>(() => b.Redo("" + b.Items[0]!["id"]));
        Write(p, "1");
        b.Items[0]!["state"] = "changed";
        b.Items[0]!.AsObject().Remove("old");
        Assert.ThrowsException<KeyNotFoundException>(() => b.Restore("" + b.Items[0]!["id"]));
        Assert.AreEqual(("1", 0), (Read(p), bin.Count));
    }

    [DllImport("kernel32")]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] from, int size, nint to, int room, out int got, nint overlapped);

    [DllImport("kernel32")]
    static extern bool LockFile(SafeFileHandle h, uint at, uint atHigh, uint size, uint sizeHigh);

    /// <summary>A file that only a program which is not there can read, as files kept in a cloud may be.</summary>
    static void MakeUnreadable(string p, uint tag) {
        using var f = File.Open(p, FileMode.Open, FileAccess.Write);
        byte[] point = [.. BitConverter.GetBytes(tag), 4, 0, 0, 0, .. Guid.NewGuid().ToByteArray(), 1, 2, 3, 4];
        Assert.IsTrue(DeviceIoControl(f.SafeFileHandle, 0x900A4, point, point.Length, 0, 0, out _, 0));   // FSCTL_SET_REPARSE_POINT
    }

    [TestMethod] public void AFileNobodyCanRead() {
        string p = F("a.txt", "0"), link = F("b.txt", "0");
        MakeUnreadable(p, 0x123);
        Assert.IsTrue(PyPath.IsFile(p));
        OsError(() => b.Keep("t", p));   // not taken for a new file
        Assert.AreEqual(0, b.Items.Count);
        // What could not be looked at is not shown as deleted.
        b.Keep("t", link);
        Write(link, "1");
        b.Done("t", link);
        File.Delete(link);
        F("b.txt");
        MakeUnreadable(link, 0x20000123);   // a kind of link
        Assert.IsFalse(PyPath.IsFile(link));
        StringAssert.StartsWith(b.Diff(Last(), true).Single().Text, "（打不开文件：");
    }

    /// <summary>Other names for "not there", and for what is no file at all.</summary>
    [TestMethod] public void OddPlaces() {
        foreach (string p in new[] { @"\\localhost\no-such-share-77\a.txt", "", @"\\.\NUL" }) {
            b.Keep(p, p);
            b.Done(p, p);
            Assert.IsTrue(b.Items[^1]!.AsObject().TryGetPropertyValue("new", out var made) && made is null, p);
        }
        Assert.AreEqual("", Said());
        Assert.ThrowsException<ToolError>(() => {
            b.Keep("t", "a\0b");
            b.Done("t", "a\0b");
        });
    }

    /// <summary>A write that fails, here at a part somebody has locked, as on a full disk.</summary>
    [TestMethod] public void WhatCannotBeWritten() {
        string p = F("a.txt", "0");
        using (var f = File.Open(p, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite)) {
            Assert.IsTrue(LockFile(f.SafeFileHandle, 0, 0, 100, 0));
            OsError(() => b.Keep("t", p));
        }
        Assert.AreEqual((0, 0), (b.Items.Count, Directory.GetFiles(folder).Length));
        FileStream? other = null;
        OsError(() => FileText.Put(p, f => {
            f.Write("1"u8);   // still in the buffer, so that only closing the file fails
            other = new(Directory.GetFiles(root, "~*").Single(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Assert.IsTrue(LockFile(other.SafeFileHandle, 0, 0, 100, 0));
        }));
        other!.Dispose();
        Assert.AreEqual("0", Read(p));
        Assert.AreEqual(1, Directory.GetFiles(root).Length);
    }

    // --- differences ---

    [TestMethod] public void Diff() {
        string p = F("a.txt", string.Join('\n', Enumerable.Range(1, 40).Select(i => $"line {i}")));
        t.Edit(p, "line 5\n", "five\nmore\n");
        t.Edit(p, "line 30\n", "");
        string got = string.Join('\n', b.Diff(Last()).Select(r => (r.Op switch { "add" => "+", "del" => "-", _ => " " }) + r.Text));
        Assert.AreEqual(" …\n line 2\n line 3\n line 4\n-line 5\n+five\n+more\n line 6\n line 7\n line 8\n …\n line 27\n line 28\n line 29\n-line 30\n line 31\n line 32\n line 33\n …", got);
        Assert.AreEqual(0, b.Diff(Last(), true).Count);
        Write(p, "mine\n" + Read(p));
        Assert.AreEqual(new DiffRow("add", "mine"), b.Diff(Last(), true)[0]);
        Assert.IsFalse(b.Diff(Last()).Any(r => r.Text == "mine"));
        t.Write(Path.Combine(root, "new.txt"), "a\nb\n");
        CollectionAssert.AreEqual(new DiffRow[] { new("add", "a"), new("add", "b") }, b.Diff(Last()));
        string q = F("b.bin", "\0");
        t.Before([q]);
        Write(q, "\0\u0001");
        t.After([q]);
        StringAssert.Contains(b.Diff(Last()).Single().Text, "不是文本");
    }

    [TestMethod] public void DiffOfMuch() {
        string p = F("a.txt", string.Concat(Enumerable.Range(0, 20000).Select(i => $"a{i % 7}\n")));
        t.Before([p]);
        Write(p, string.Concat(Enumerable.Range(0, 20000).Select(i => $"a{i % 5}\r\n")));
        t.After([p]);
        var time = Stopwatch.StartNew();
        Assert.AreEqual(Backup.DiffRows + 1, b.Diff(Last()).Count);
        Assert.IsTrue(time.Elapsed.TotalSeconds < 3);
        string q = F("c.txt", "a\n");
        t.Before([q]);
        Write(q, "a\r\n");
        t.After([q]);
        StringAssert.Contains(b.Diff(Last())[0].Text, "换行符");
    }

    // --- deleting through the shell, for good: never with the flag for the recycle bin ---

    [TestMethod] public void TheShellDeletes() {
        // As ctypes lays it out: natural packing on x64.
        Assert.AreEqual(56, Marshal.SizeOf<Backup.ShellOp>());
        foreach (var (name, at) in new[] { ("Window", 0), ("Func", 8), ("Source", 16), ("Target", 24), ("Flags", 32), ("Aborted", 36), ("Names", 40), ("Title", 48) })
            Assert.AreEqual(at, (int)Marshal.OffsetOf<Backup.ShellOp>(name), name);
        string p = F("一 a.txt", "x"), other = F("一 a.txt2", "x");
        Backup.ShellDelete(p.Replace('\\', '/'), 0);
        Assert.IsFalse(File.Exists(p));
        Assert.IsTrue(File.Exists(other));
        string none = Assert.ThrowsException<IOException>(() => Backup.ShellDelete(p, 0)).Message;
        string held;
        using (File.Open(other, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) held = Assert.ThrowsException<IOException>(() => Backup.ShellDelete(other, 0)).Message;
        Assert.IsTrue(File.Exists(other));
        Assert.AreEqual($"{none}|{held}", Python("""
            for path, hold in ((sys.argv[2], False), (sys.argv[3], True)):
                f = open(path, "rb") if hold else None
                try:
                    B._shell_delete(path, 0)
                except OSError as err:
                    out.append(str(err))
            print("|".join(out), end="")
            """, p, other));
    }

    // --- the two versions on one folder ---

    static (int Code, string Out, string Error) Start(string exe, params string[] args) {
        using var p = Process.Start(new ProcessStartInfo(exe, args) {
            CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 })!;
        var error = p.StandardError.ReadToEndAsync();
        string said = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return (p.ExitCode, said, error.Result);
    }

    static string Python(string script, params string[] args) {
        var got = Start(TestEnv.Python, ["-X", "utf8", "-c", $"import os, sys\nsys.path.insert(0, sys.argv[1])\nimport backup as B\nout = []\n{script}", Path.Combine(TestEnv.Repo, @"experiments\tools"), .. args]);
        Assert.AreEqual(0, got.Code, got.Error);
        return got.Out;
    }

    /// <summary>Runs lines of Python with its Backup b on the same folder, and r the folder of the files.</summary>
    string There(string script) => Python($"r, b = sys.argv[2], B.Backup(sys.argv[3], recycle=os.remove)\ndef put(n, s): open(os.path.join(r, n), 'wb').write(s)\n{script}", root, folder);

    [TestMethod] public void WrittenByPythonUsedHere() {
        There("""
            for turn, name, new in (("t1", "a.txt", b"1"), ("t2", "文 \U0001f600.txt", b"1"), ("t2", "gone.txt", None), ("t3", "open.txt", b"1"), ("t3", "back.txt", b"1")):
                p = os.path.join(r, name)
                if name != "a.txt":
                    put(name, b"0")
                b.keep(turn, p, "a1")
                os.remove(p) if new is None else put(name, new)
                if name != "open.txt":
                    b.done(turn, p)
            b.restore(b.changes()[-1]["id"])
            """);
        string index = Path.Combine(folder, "index.json"), written = Read(index);
        b = Open();
        Assert.AreEqual("a.txt/new/changed 文 😀.txt/changed/changed gone.txt/deleted/changed open.txt/changed/changed back.txt/changed/restored", Said());
        // Written anew nothing changes but the hash that is now known to be unknown.
        var before = PyJson.Parse(written)!;
        Assert.IsFalse(before["items"]![3]!.AsObject().ContainsKey("new"));
        b.Redo(b.Changes()[4].Id);
        b.Restore(b.Changes()[4].Id);
        before["items"]![3]!["new"] = "?";
        Assert.AreEqual(PyJson.Write(before, indent: 1).Replace("\n", "\r\n"), Read(index));
        foreach (var c in b.Changes()) b.Restore(c.Id, true);
        Assert.IsFalse(File.Exists(Path.Combine(root, "a.txt")));
        foreach (string name in new[] { "文 😀.txt", "gone.txt", "open.txt", "back.txt" }) Assert.AreEqual("0", Read(Path.Combine(root, name)), name);
        // And taken on there: null and missing kept apart.
        Assert.AreEqual("restored|restored|restored|restored|restored|[('changed', False), ('changed', False), ('changed', False), ('changed', False), ('changed', False)]", There("""
            print("|".join(c["state"] for c in b.changes()), end="|")
            print([tuple(b.redo(c["id"]).values()) for c in b.changes()], end="")
            """));
        foreach (string name in new[] { "a.txt", "文 😀.txt", "open.txt", "back.txt" }) Assert.AreEqual("1", Read(Path.Combine(root, name)), name);
        Assert.IsFalse(File.Exists(Path.Combine(root, "gone.txt")));
        CollectionAssert.AreEqual(b.Changes().Select(c => c with { State = "changed" }).ToList(), Open().Changes());
    }

    [TestMethod] public void WrittenHereUsedByPython() {
        string p = F("a.txt", "0"), q = F("文 😀.txt", "0"), made = Path.Combine(root, "new.txt"), open = F("open.txt", "0");
        t.Edit(p, "0", "1");
        t.Edit(q, "0", "1");
        t.Write(made, "1");
        b.Restore(b.Changes()[1].Id);
        b.Keep("t9", open);
        Write(open, "1");
        string index = Path.Combine(folder, "index.json"), written = Read(index);
        Assert.AreEqual("same", There("""
            raw = open(b.index, "rb").read()
            del b.items[3]["new"]
            b._write()
            print("same" if open(b.index, "rb").read() == raw else "other", end="")
            """));
        Assert.AreEqual(written, Read(index));
        Assert.AreEqual("changed restored changed changed|1 1 0 1|True False True True|{'state': 'changed', 'touched': False}", There("""
            print(*[c["state"] for c in b.changes()], end="|")
            print(*[os.path.exists(os.path.join(r, c["path"])) and open(c["path"]).read() for c in (b.changes()[0], b.changes()[2], b.changes()[1], b.changes()[3])], end="|")
            print(*["back" not in x for x in b.items], end="|")
            print(b.redo(b.changes()[1]["id"]), end="")
            for c in b.changes():
                b.restore(c["id"], True)
            """));
        Assert.AreEqual(("0", "0", "0", false), (Read(p), Read(q), Read(open), File.Exists(made)));
        b = Open();
        Assert.IsTrue(b.Changes().All(c => c.State == "restored"));
        Assert.IsTrue(b.Items[2]!.AsObject().TryGetPropertyValue("old", out var none) && none is null);
        foreach (var c in b.Changes()) Assert.AreEqual(Changed, b.Redo(c.Id));
        Assert.AreEqual(("1", "1", "1", "1"), (Read(p), Read(q), Read(open), Read(made)));
    }

    // --- the same answers as Python: golden_backup.py ---

    static string G(JsonNode? o) => o!.GetValue<string>();

    /// <summary>A file as golden_backup.py describes it: null, base64, or [encoding, [start, number, repeat after, end]...] for many lines.</summary>
    static byte[]? Raw(JsonNode? side) {
        if (side is null) return null;
        if (side is not JsonArray parts) return Convert.FromBase64String(G(side));
        string text = string.Concat(parts.Skip(1).SelectMany(p => Enumerable.Range(0, (int)p![1]!).Select(i => $"{G(p[0])}{i % (int)p[2]!}{G(p[3])}")));
        return G(parts[0]) == "utf-16-le" ? [0xff, 0xfe, .. Encoding.Unicode.GetBytes(text)] : new UTF8Encoding(false).GetBytes(text);
    }

    [TestMethod] public void GoldenDiff() => Golden.Check("backup_diff", q => {
        string? Put(string name, JsonNode? side) => Raw(side) is { } raw ? tmp.Put(name, raw) : null;
        try {
            long most = (long)q![2]!;
            var rows = Backup.Compare(Backup.Text(Put("a", q[0]), most), Backup.Text(Put("b", q[1]), most));
            var all = new JsonArray([.. rows.Select(r => (JsonNode)new JsonArray(r.Op, r.Text))]);
            if (rows.Count <= 40) return all;
            string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(PyJson.Write(all, ascii: true))));
            return new JsonArray([rows.Count, hash, .. all.Take(10).Select(r => r!.DeepClone())]);
        } catch (ToolError e) {
            return e.Message;
        }
    });

    [TestMethod] public void GoldenSequences() => Golden.Check("backup_steps", q => new Replay((long)q![0]!).Run(q[1]!.AsArray()), threads: 8);

    /// <summary>golden_backup.py has the same class.</summary>
    sealed class Replay {
        readonly TempFolder tmp = new();
        readonly string root, folder;
        readonly long most;
        readonly List<string> ids = [];
        Backup b = null!;
        int binned;
        bool stuck;

        public Replay(long most) {
            this.most = most;
            (root, folder) = (tmp.At("r"), tmp.At("h/f"));
            Directory.CreateDirectory(root);
            Open();
        }

        void Open() => b = new(folder, recycle: path => {
            if (stuck) throw new IOException("stuck");
            File.Delete(path);
            binned++;
        }, most: most);

        string P(JsonNode? name) => Path.Combine(root, G(name));

        string Id(JsonNode? n) => (int)n! < ids.Count ? ids[(int)n!] : "f0";

        string Number(string id) {
            if (!ids.Contains(id)) ids.Add(id);
            return "#" + ids.IndexOf(id);
        }

        static string? Short(JsonNode? hash) => hash is null ? null : G(hash) is { Length: > 8 } s ? s[..8] : G(hash);

        public JsonNode Run(JsonArray steps) {
            using (tmp) {
                var all = new JsonArray();
                foreach (var op in steps) {
                    JsonNode? got;
                    try {
                        got = Do(op!.AsArray());
                    } catch (ToolError e) {
                        got = "ValueError " + e.Message.Replace(root, "~");
                    } catch (Exception e) when (FileErrors.Any(e)) {
                        got = "OSError";
                    }
                    all.Add(new JsonArray(got, State()));
                    var end = DateTime.UtcNow.AddMilliseconds(2);   // ids come from the clock and may be given twice within a millisecond
                    while (DateTime.UtcNow < end) { }
                }
                return all;
            }
        }

        JsonNode? Do(JsonArray op) {
            switch (G(op[0])) {
                case "put":
                    if (op[2] is null) File.Delete(P(op[1]));
                    else File.WriteAllText(P(op[1]), G(op[2]));
                    return null;
                case "mkdir":
                    File.Delete(P(op[1]));
                    Directory.CreateDirectory(P(op[1]));
                    return null;
                case "rmdir":
                    if (Directory.Exists(P(op[1]))) Directory.Delete(P(op[1]));
                    return null;
                case "keep":
                    b.Keep(G(op[1]), P(op[2]), G(op[3]));
                    return null;
                case "done":
                    b.Done(G(op[1]), P(op[2]), (string?)op[3]);
                    return null;
                case "change":
                    b.Keep(G(op[1]), P(op[2]), G(op[3]));
                    try {
                        if (op[4] is null) File.Delete(P(op[2]));
                        else FileText.Put(P(op[2]), f => f.Write(new UTF8Encoding(false).GetBytes(G(op[4]))));
                    } finally {
                        b.Done(G(op[1]), P(op[2]), G(op[3]));
                    }
                    return null;
                case "restore":
                    return Told(b.Restore(Id(op[1]), (bool)op[2]!));
                case "redo":
                    return Told(b.Redo(Id(op[1])));
                case "diff":
                    return new JsonArray([.. b.Diff(Id(op[1]), (bool)op[2]!).Select(r => (JsonNode)new JsonArray(r.Op, r.Text))]);
                case "changes":
                    return new JsonArray([.. b.Changes((string?)op[1], (string?)op[2]).Select(c =>
                        (JsonNode)new JsonArray(Number(c.Id), Path.GetFileName(c.Path), c.Op, c.State, c.Turn, c.By))]);
                case "prune":
                    b.Prune();
                    return null;
                case "open":
                    Open();
                    return null;
                case "age":
                    if ((int)op[1]! < b.Items.Count) b.Items[(int)op[1]!]!["at"] = (long)b.Items[(int)op[1]!]!["at"]! - 31L * 86400 * 1000;
                    return null;
                case "spoil":
                    if (Directory.Exists(folder)) File.WriteAllText(Path.Combine(folder, "index.json"), G(op[1]));
                    Open();
                    return null;
                case "break":
                    if (Directory.Exists(folder))
                        foreach (string f in Directory.GetFiles(folder))
                            if (Path.GetFileName(f).StartsWith(G(op[1]), StringComparison.Ordinal)) {
                                if (op[2] is null) File.Delete(f);
                                else File.WriteAllText(f, G(op[2]));
                            }
                    return null;
                case "stuck":
                    stuck = (bool)op[1]!;
                    return null;
                case "hold": {
                    using var held = File.Exists(P(op[1])) ? File.Open(P(op[1]), FileMode.Open, FileAccess.Read, FileShare.ReadWrite) : null;
                    return Do(op[2]!.AsArray());
                }
                case "crash": {
                    int left = (int)op[1]!;
                    b.Step = s => {
                        if (s is "store" or "write" or "bring" && --left == 0) throw new Crash();
                    };
                    try {
                        return Do(op[2]!.AsArray());
                    } catch (Crash) {
                        return "crash";
                    } finally {
                        Open();
                    }
                }
                default:
                    throw new InvalidOperationException(G(op[0]));
            }
        }

        static JsonArray Told(Outcome o) => new(o.State, o.Touched);

        JsonArray State() {
            var files = new JsonArray([.. new DirectoryInfo(root).GetFileSystemInfos().OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => (JsonNode)new JsonArray(f.Name, f is DirectoryInfo ? "dir" : Read(f.FullName)))]);
            var items = new JsonArray([.. b.Items.Select(r => {
                var o = r!.DeepClone().AsObject();
                o["id"] = Number(G(o["id"]));
                o["path"] = Path.GetFileName(G(o["path"]));
                o["at"] = (long)o["at"]! > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - 86400 * 1000L;
                foreach (string key in new[] { "old", "new", "back" })
                    if (o.ContainsKey(key)) o[key] = Short(o[key]);
                return (JsonNode)o;
            })]);
            var kept = Directory.Exists(folder)
                ? new JsonArray([.. Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Select(n => n.StartsWith("index.bad-") ? "index.bad" : n.Length == 64 ? n[..8] : n).Order(StringComparer.Ordinal).Select(n => (JsonNode)n)])
                : null;
            return new(files, items, kept, binned);
        }
    }
}
