using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Commands whose words do not show where they lead: through links, or to programs a git repository names. None is run.</summary>
[TestClass]
public class CommandLinksTest {
    static readonly Parser parse = new();

    [ClassCleanup] public static void End() => parse.Close();

    /// <summary>A trusted folder with sub, sub\deep and plain, and one outside it.</summary>
    sealed class Place : IDisposable {
        public readonly TempFolder Tmp = new();
        readonly Tools tools;
        public string Root => Tmp.At("in");
        public string Out => PyPath.RealPath(Tmp.At("out"));

        public Place() {
            foreach (string name in (string[])["in/a.txt", "in/sub/a.txt", "in/sub/deep/a.txt", "in/plain/a.txt", "out/x.txt", "out/s/x.txt"]) Tmp.Put(name, "text");
            tools = new([Root]);
        }

        public void Link(string name, string to = "out") => ToolsTest.Junction(Tmp.At("in/" + name), Tmp.At(to));
        public Look Look(string command, string cwd = "in") => Commands.Look(parse.Parse, command, Tmp.At(cwd), tools.Ok, []);
        public bool Free(string command) => Look(command) is { Error: "", Danger: null, Reads: true, Inside: true };
        public Reviewer Reviewer(List<string> asked) => new(parse.Parse, tools.Ok, [Root], [], [("quick", Task<string?> (messages) => {
            asked.Add(messages[1]!["content"]!.GetValue<string>());
            return Task.FromResult<string?>("""{"why":"好","ok":true}""");
        })]);

        public void Dispose() => Tmp.Dispose();
    }

    // Each would go through "link" where it lies, given by the second.
    static readonly (string Command, string Link)[] Through = [
        (@"Get-Content *\x.txt", "link"), (@"gc *\s\x.txt", "link"), (@"gci *\*.txt", "link"), (@"gci *\*.txt | gc", "link"), (@"sls text -Path *\*.txt", "link"), (@"sls text *\*.txt", "link"),
        (@"gc sub\*\x.txt", "sub/link"), (@"gc [l]*\x.txt", "link"), (@"gc l`ink*\x.txt", "link"), ("gci | gci | gc", "link"), ("gci | gci | gci | gc", "sub/link"), ("gci sub | gci | gc", "sub/link"),
        ("gi sub | gci | gci | gc", "sub/link"), ("gci -Recurse | gci | gc", "sub/deep/link"), ("gci -r | sls text", "sub/deep/link"), ("gci -Filter *.txt -s | sls text", "sub/deep/link"), (@"gci sub\*.txt -Recurse | gc", "sub/deep/link"),
        ("findstr /s text *.txt", "sub/deep/link"), ("findstr /s/i text *.txt", "link"), ("findstr -s text *.txt", "link"), ("findstr /si /c:\"a b\" *.txt", "link"), (@"findstr /s text sub\*.txt", "sub/link"),
        (@"git diff a.txt link\x.txt", "link"), (@"git diff -- a.txt .\link\x.txt", "link"), (@"powershell -Command ""gc *\x.txt""", "link"), (@"$p='*\x.txt'; gc $p", "link"),
    ];

    [TestMethod] public void WhatGoesThroughALinkIsNotFree() {
        foreach (var (command, link) in Through) {
            using var p = new Place();
            Assert.IsTrue(p.Free(command), "without the link: " + command);
            p.Link(link);
            var got = p.Look(command);
            Assert.AreEqual(("", null, false), (got.Error, got.Danger, got.Inside), command);
            Assert.IsTrue(got.Notes.Any(n => n.Contains(p.Out, StringComparison.OrdinalIgnoreCase)), command + "\n" + string.Join('\n', got.Notes));
        }
    }

    [TestMethod] public void WhatStaysClearOfALinkIsFree() {
        using var p = new Place();
        p.Link("sub/deep/link");
        p.Link("plain/within", "in/sub/deep");   // in the trusted folder, though it holds the other
        p.Link("loop", "in");
        foreach (string command in (string[])["gci", "gci -Recurse", "gci -Recurse | select Name", "gc *.txt", @"gc *\a.txt", @"gc plain\*.txt", "gci | gc", "gci sub | sls text", "findstr text *.txt", "gc a.txt | sls text", "git diff HEAD~1 a.txt", "findstr /i text a.txt"])
            Assert.IsTrue(p.Free(command), command + "\n" + string.Join('\n', p.Look(command).Notes));
        foreach (string command in (string[])[@"gc plain\*\link\x.txt", "findstr /s text *.txt", "gci -r | sls text"]) Assert.IsFalse(p.Free(command), command);
    }

    [TestMethod] public void FindstrTakesNamesFromAFileInMoreThanOneWay() {
        using var p = new Place();
        foreach (string command in (string[])["findstr /f:a.txt x", "findstr -f:a.txt x", "findstr /if:a.txt x", "findstr /i/f:a.txt x", "findstr /g:a.txt a.txt", "findstr -d:sub x a.txt"]) Assert.IsFalse(p.Free(command), command);
    }

    [TestMethod] public async Task TheReviewerHearsWhereAChangeGoes() {
        using var p = new Place();
        p.Link("link");
        foreach (string command in (string[])[@"Set-Content link\new.txt x", @"Copy-Item a.txt link", @"$d='link'; Copy-Item a.txt ""$d\b.txt""", @"cmd /c copy a.txt link\b.txt", @"tool.exe --out=link\b.txt", @"Set-Content *\x.txt y", "cd link; Set-Content b.txt x"]) {
            var asked = new List<string>();
            await p.Reviewer(asked).Judge(command, p.Root, ["做事"]);
            StringAssert.Contains(asked.Single(), p.Out, command);
            if (command.StartsWith("cd ", StringComparison.Ordinal)) Assert.AreEqual(2, asked.Single().Split("实际是").Length, asked.Single());   // once is enough
        }
        var none = new List<string>();
        await p.Reviewer(none).Judge(@"Set-Content sub\new.txt x", p.Root, ["做事"]);
        Assert.IsFalse(none.Single().Contains("程序查出"), none.Single());
    }

    [TestMethod] public async Task WhatWasLetThroughIsReviewedAgainOnceItLeadsElsewhere() {
        using var p = new Place();
        var asked = new List<string>();
        var r = p.Reviewer(asked);
        for (int i = 0; i < 2; i++) await r.Judge(@"Set-Content new\a.txt x", p.Root, ["做事"]);
        Assert.AreEqual(1, asked.Count);
        p.Link("new");
        await r.Judge(@"Set-Content new\a.txt x", p.Root, ["做事"]);
        Assert.AreEqual(2, asked.Count);
    }

    // ---------- git ----------

    static void Repo(Place p, string at = "in", string config = "", byte[]? index = null) {
        p.Tmp.Put(at + "/.git/HEAD", "ref: refs/heads/main\n");
        p.Tmp.Put(at + "/.git/config", "[core]\n\trepositoryformatversion = 0\n\tfilemode = false\n\tfsmonitor = true\n[remote \"origin\"]\n\turl = https://x/y.git\n\tfetch = +refs/heads/*:refs/remotes/origin/*\n"
            + "[branch \"main\"]\n\tremote = origin\n[diff]\n\talgorithm = histogram\n[user]\n\tname = filter.x\n" + config);
        if (index is not null) p.Tmp.Put(at + "/.git/index", index);
    }

    [TestMethod] public void AnOrdinaryRepositoryIsFree() {
        using var p = new Place();
        Repo(p, config: "[core]\n\thooksPath = .husky/_\n[lfs]\n\trepositoryformatversion = 0\n");
        p.Tmp.Put("in/.git/hooks/pre-commit", "x");
        p.Tmp.Put("in/.git/hooks/post-index-change.sample", "x");
        foreach (string command in (string[])["git status", "git diff", "git log --oneline -3", "git show HEAD:a.txt", "git branch -a"]) Assert.IsTrue(p.Free(command), command + "\n" + string.Join('\n', p.Look(command).Notes));
        Assert.IsTrue(p.Look("git status", "in/sub").Inside);
    }

    [TestMethod] public void SettingsThatRunProgramsAreNotFree() {
        foreach (string config in (string[])["[core]\n\tfsmonitor = evil.exe", "[CORE]\r\n\tFsMonitor=\"evil.exe\"", "[user][core] fsmonitor = evil.exe", "[filter \"x\"]\n\tclean = evil.exe", "[filter \"a]\\\"b\"] process = evil.exe", "[filter.x]\n\tclean = evil",
                     "[diff \"x\"]\n\ttextconv = evil.exe", "[diff \"x\"]\n\tcommand = evil.exe", "[diff]\n\texternal = evil.exe", "[include]\n\tpath = ../a.txt", "[includeIf \"gitdir:x\"]\n\tpath = a", "[core]\n\talternateRefsCommand = evil",
                     "[core]\n\tworktree = C:/", "[gpg]\n\tprogram = evil.exe", "[gpg \"ssh\"]\n\tprogram = evil.exe", "[merge \"x\"]\n\tdriver = evil.exe", "[remote \"o\"]\n\tpromisor = true", "[extensions]\n\tpartialClone = o",
                     "[core]\n\thooksPath = \"a b\"", "[core]\n\thooksPath = ~/x", "[hook \"x\"]\n\tcommand = evil.exe", "[broken"]) {
            using var p = new Place();
            Repo(p, config: config);
            foreach (string command in (string[])["git status", "powershell -Command \"git status\"", "cd sub; git diff"]) {
                var got = p.Look(command);
                Assert.AreEqual(("", null, true, false), (got.Error, got.Danger, got.Reads, got.Inside), $"{config}: {command}");
                Assert.IsTrue(got.Notes.Count > 0, config);
            }
        }
    }

    [TestMethod] public async Task TheReviewerHearsWhatGitWouldRun() {
        using var p = new Place();
        Repo(p, config: "[core]\n\tfsmonitor = evil.exe");
        var asked = new List<string>();
        await p.Reviewer(asked).Judge("git status", p.Root, ["做事"]);
        StringAssert.Contains(asked.Single(), "core.fsmonitor = evil.exe");
    }

    [TestMethod] public void HooksAndOtherPlacesOfTheSettings() {
        foreach (Action<Place> make in (Action<Place>[])[
                     p => { Repo(p); p.Tmp.Put("in/.git/hooks/post-index-change", "x"); },
                     p => { Repo(p, config: "[core]\n\thooksPath = plain"); p.Tmp.Put("in/plain/post-index-change.exe", "x"); },
                     p => { Repo(p); p.Tmp.Put("in/.git/config.worktree", "[diff]\n\texternal = evil.exe"); },
                     p => { Repo(p, "in/other", "[diff]\n\texternal = evil.exe"); p.Tmp.Put("in/.git", "gitdir: other/.git\n"); },
                     p => { p.Tmp.Put("in/.git", "gitdir: w\n"); p.Tmp.Put("in/w/commondir", "../c\n"); p.Tmp.Put("in/c/config", "[diff]\n\texternal = evil.exe"); },
                     p => Repo(p, ".", "[diff]\n\texternal = evil.exe"),   // above the trusted folder
                     // Written with the file tools, which only keep out of .git.
                     p => { p.Tmp.Put("in/HEAD", "ref: refs/heads/main"); p.Tmp.Put("in/config", "[core]\n\tfsmonitor = evil.exe"); }]) {
            using var p = new Place();
            Assert.IsTrue(p.Free("git status"));
            make(p);
            var got = p.Look("git status");
            Assert.IsTrue(got is { Reads: true, Inside: false, Notes.Count: > 0 });
        }
    }

    /// <summary>An index with one repository within this one, as git writes it.</summary>
    static byte[] Index(string name, byte version = 2, bool more = false) =>
        [.. "DIRC"u8, 0, 0, 0, version, 0, 0, 0, 1, .. new byte[24], 0, 0, 0xe0, 0, .. new byte[12], .. Enumerable.Repeat((byte)0xab, 20), (byte)(more ? 0x40 : 0), (byte)name.Length, .. more ? [0x20, 0] : Array.Empty<byte>(), .. version == 4 ? [0] : Array.Empty<byte>(), .. Encoding.UTF8.GetBytes(name), 0, 0, 0];

    [TestMethod] public void ARepositoryWithinGoesByItsOwnSettings() {
        using var p = new Place();
        Repo(p, index: Index("sub/deep"));
        Repo(p, "in/sub/deep");
        Assert.IsTrue(p.Free("git status"));
        foreach (var (version, more) in ((byte, bool)[])[(2, false), (3, true), (4, false)]) {
            Repo(p, index: Index("sub/deep", version, more));
            Repo(p, "in/sub/deep", "[core]\n\tfsmonitor = evil.exe");
            StringAssert.Contains(string.Join('\n', p.Look("git status").Notes), "evil.exe");
        }
        Repo(p, "in/sub/deep");
        Repo(p, index: Index("sub/deep")[..40]);   // broken
        Assert.IsFalse(p.Free("git status"));
    }

    /// <summary>The same with what git itself writes.</summary>
    [TestMethod] public void RepositoriesMadeByGit() {
        using var p = new Place();
        void Git(string at, params string[] args) {
            try {
                if (Child.Run(["git", "-C", p.Tmp.At(at), "-c", "user.name=t", "-c", "user.email=t@t", .. args]) == 0) return;
            } catch (Exception e) when (FileErrors.Any(e)) { }
            Assert.Inconclusive("git is missing here");
        }
        foreach (string at in (string[])["in/sub", "in"]) {
            Git(at, "init", "-q");
            Git(at, "add", ".");
            Git(at, "commit", "-q", "-m", "x");
        }
        Assert.IsTrue(p.Free("git status"), string.Join('\n', p.Look("git status").Notes));
        Git("in/sub", "config", "diff.external", "evil.exe");
        StringAssert.Contains(string.Join('\n', p.Look("git status").Notes), "evil.exe");
        Git("in/sub", "config", "--unset", "diff.external");
        Assert.IsTrue(p.Free("git status"));
        Git("in", "update-index", "--index-version", "4");   // which shortens the names
        Assert.IsTrue(p.Free("git status"), string.Join('\n', p.Look("git status").Notes));
        Git("in/sub", "config", "diff.external", "evil.exe");
        StringAssert.Contains(string.Join('\n', p.Look("git status").Notes), "evil.exe");
    }
}
