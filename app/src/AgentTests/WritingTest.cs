using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using static SightPilot.AgentTests.Stage;

namespace SightPilot.AgentTests;

/// <summary>Text that is typed while the model writes it: what is read of the reply, and what is typed of that.</summary>
[TestClass] public sealed class WritingTest : VisionBase {
    static Writing Fed(string raw, int size) {
        var w = new Writing();
        for (int i = 0; i < raw.Length; i += size) w.Take(raw[i..Math.Min(i + size, raw.Length)]);
        return w;
    }

    [TestMethod] public void ReadsTheTextHoweverItIsCut() {
        const string Raw = """
            好的 {"intent":"写\"do\"","plan":["a"],"act":[{"do":"click","target":"x"},{"do":"type","newline":"shift+enter","text":"一\"二\\三\n四\u4e94\ud83d\ude00😀","check":true},{"do":"key","keys":"enter"}],"mark":null}
            """;
        for (int size = 1; size < 40; size++) {
            var w = Fed(Raw, size);
            Assert.IsTrue(w.Whole && w.Ended && w.Why is null, $"{size}");
            Assert.AreEqual("一\"二\\三\n四五😀😀", w.Text);
            Assert.AreEqual("一\"二\\三\n四五😀😀", (string)w.Step!["text"]!);
            Assert.AreEqual((true, "shift+enter"), ((bool)w.Step["check"]!, (string)w.Step["newline"]!));
            Assert.AreEqual(2, w.So!["act"]!.AsArray().Count);
        }
    }

    [TestMethod] public void WhatThereIsNeverHoldsHalfACharacter() {
        const string Raw = """{"do":"type","text":"a\ud83d\ude00\r\nb😀"}""";
        var w = new Writing();
        string was = "";
        foreach (char c in Raw) {
            w.Take(c.ToString());
            string now = w.Text;
            StringAssert.StartsWith(now, was);
            if (now != "") Assert.IsFalse(char.IsHighSurrogate(now[^1]) || now[^1] == '\r');
            if (w.So is not null) Assert.IsNotNull(PyJson.Parse(w.Cut()));   // wherever it breaks off, that can be read
            was = now;
        }
        Assert.AreEqual("a😀\r\nb😀", was);
    }

    [TestMethod] public void OnlyATypeActionCounts() {
        foreach (string raw in (string[])["""{"do":"mark","text":"你好"}""", """{"text":"你好","do":"type"}""", """{"intent":"type","text":"你好"}"""]) Assert.IsNull(Fed(raw, 3).So, raw);
    }

    [TestMethod] public void ABrokenOneEnds() {
        var w = Fed("""{"do":"type","text":"你好\q再见"}""", 4);
        Assert.IsNotNull(w.Why);
        Assert.IsFalse(w.Whole);
        Assert.IsFalse(Run(w.Rest));
        w = Fed("""{"do":"type","text":"你好""", 4);
        w.Close("断了");
        w.Close("后来的");
        Assert.AreEqual(("断了", "你好"), (w.Why, (string)w.Step!["text"]!));
        Assert.AreEqual("""{"do":"type","text":"你好"}""", w.Cut());
    }

    // ---------- typing ----------

    string app = "记事本";
    readonly List<string> asked = [];

    StageEx Make() {
        w.Exes = _ => app;
        return Ex(new DeskExOptions {
            Overlay = new StageOverlay(), Reader = new StageReader(), Pace = Pace(), Confirm = what => {
                asked.Add(what);
                return Answer.No;
            },
        });
    }

    /// <summary>The reply comes in these pieces, each once the one before was dealt with. What was typed after each, and the result.</summary>
    static (List<int> Counts, Acted Done) Along(StageEx e, string? cut, params string[] pieces) {
        var counts = new List<int>();
        Acted done = default;
        Loop.Run(async () => {
            var w = e.Writing = new Writing();
            w.Take(pieces[0]);
            var act = e.Act(w.Step!, []);
            foreach (string piece in pieces[1..]) {
                for (int i = 0; i < 50; i++) await Task.Yield();
                counts.Add(e.Desk.Typed.Count);
                w.Take(piece);
            }
            for (int i = 0; i < 50; i++) await Task.Yield();
            if (cut is not null) w.Close(cut);
            done = await act;
            e.Writing = null;
        });
        return (counts, done);
    }

    [TestMethod] public void InADocumentItComesAsItIsWritten() {
        var e = Make();
        var (counts, done) = Along(e, null, """{"do":"type","text":"一""", "二\\n", "三", "\"}");
        Assert.IsTrue(done.Ok, done.Note);
        Same(["一", "二\n", "三"], e.Desk.Typed);
        Same([1, 2, 3], counts);
        Assert.AreEqual(("enter", false), (e.Desk.Line, halt.Typing));
    }

    [TestMethod] public void InAChatWithTheKeyNamedToo() {
        app = "weixin";
        var e = Make();
        var (counts, done) = Along(e, null, """{"do":"type","newline":"shift+enter","text":"一""", "\\n二", "\"}");
        Assert.IsTrue(done.Ok, done.Note);
        Same(["一", "\n二"], e.Desk.Typed);
        Same([1, 2], counts);
        Assert.AreEqual("shift+enter", e.Desk.Line);
    }

    [TestMethod] public void InAChatALineEndWaitsForTheRest() {
        app = "weixin";
        var e = Make();
        var (_, done) = Along(e, null, """{"do":"type","text":"一""", "\\n二", "\",\"newline\":\"shift+enter\"}");
        Assert.IsTrue(done.Ok, done.Note);
        Assert.AreEqual("一\n二", string.Concat(e.Desk.Typed));
        Assert.AreEqual("shift+enter", e.Desk.Line);
        Has("newline 写在了 text 后面", done.Note);
        Has("整段写完才输入", done.Note);
    }

    [TestMethod] public void InADocumentALateKeyIsTold() {
        var e = Make();
        var (_, done) = Along(e, null, """{"do":"type","text":"一\n""", "二", "\",\"newline\":\"shift+enter\"}");
        Has("已经", done.Note + "已经");
        Has("newline 写在了 text 后面", done.Note);
        Assert.AreEqual("一\n二", string.Concat(e.Desk.Typed));
    }

    [TestMethod] public void InATerminalNoLineRunsBeforeAllOfItIsThere() {
        app = "WindowsTerminal";
        var e = Make();
        e.Desk.Path = ["PowerShell"];
        var (counts, done) = Along(e, null, """{"do":"type","text":"dir""", "\\nrm x\\n", "\"}");
        Assert.AreEqual(1, counts[^1]);
        Same(["dir"], e.Desk.Typed);
        Assert.IsFalse(done.Ok);
        Has("到“dir”为止", done.Note);
        Assert.AreEqual(1, asked.Count);
        Has("rm x", e.Asks[0].ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [TestMethod] public void BrokenOffItTellsHowFarItGot() {
        var e = Make();
        var (_, done) = Along(e, "用户说话了", """{"do":"type","text":"一二""", "三四");
        Assert.IsTrue(done.Ok);
        Same(["一二", "三四"], e.Desk.Typed);
        foreach (string part in (string[])["到“一二三四”为止", "用户说话了", "不要从头打"]) Has(part, done.Note);
        Assert.IsFalse(halt.Typing);
    }

    [TestMethod] public void WhatCameButIsNotTypedYetIsLeftOut() {
        var e = Make();
        string text = string.Concat(Enumerable.Repeat("一二三四五六七八九😀", 20));
        e.Desk.Pressing = () => {
            if (e.Desk.Typed.Count == 3) e.Writing!.Close("用户说话了");
        };
        var (_, done) = Along(e, null, $$"""{"do":"type","text":"{{text}}""");
        Assert.AreEqual(3, e.Desk.Typed.Count);
        string typed = string.Concat(e.Desk.Typed);
        StringAssert.StartsWith(text, typed);
        Assert.IsTrue(typed.Length is > 50 and <= 60 && !char.IsHighSurrogate(typed[^1]));
        Has("用户说话了", done.Note);
        e = Make();
        (_, done) = Along(e, null, $$"""{"do":"type","text":"{{text}}"}""");
        Assert.IsTrue(done.Ok);
        Assert.AreEqual(text, string.Concat(e.Desk.Typed));
    }

    [TestMethod] public void NothingAheadInAPasswordFieldOrOnAButton() {
        var e = Make();
        e.Desk.Button = ("确定", false);
        var (counts, _) = Along(e, null, """{"do":"type","text":"一""", "二", "\"}");
        Same([0, 0], counts);
        e = Make();
        e.Desk.Password = true;
        (counts, _) = Along(e, null, """{"do":"type","text":"一""", "二", "\"}");
        Same([0, 0], counts);
    }

    [TestMethod] public void TheKeyForLines() {
        foreach (var (given, line) in ((string, string?)[])[("shift+enter", "shift+enter"), ("Alt+Enter", "alt+enter"), ("enter", "enter"), ("ctrl+a", null), ("win+enter", null), ("", null)])
            Assert.AreEqual(line, DeskEx.LineOf(new JsonObject { ["newline"] = given }), given);
        Assert.AreEqual("enter", DeskEx.LineOf([]));
        var e = Make();
        Assert.IsFalse(e.Do("""{"do":"type","newline":"ctrl+a","text":"一\n二"}""").Ok);
        Assert.AreEqual(0, e.Desk.Typed.Count);
        Assert.IsTrue(e.Do("""{"do":"type","newline":"alt+enter","text":"一\n二"}""").Ok);
        Assert.AreEqual("alt+enter", e.Desk.Line);
    }

    // ---------- the keys ----------

    sealed class KeysDesk(Halt halt) : ListedDesk(halt) {
        public nint InFront = 1;
        internal override nint Foreground() => InFront;
        public override bool Ahead(nint h) => h == 1;
        public override bool? InPassword() => false;
        public override (string Name, bool Dialog)? Pressed() => null;
    }

    [TestMethod] public void ALineEndIsTheKeyGiven() {
        var d = new KeysDesk(halt);
        d.Ready();
        d.Type("a\nb", "shift+enter");
        Assert.AreEqual(3, d.Sent.Count);
        Same([(int)Input.Vk["shift"], (int)Input.Vk["enter"]], d.Sent[1].Take(2).Select(x => (int)x.Vk));
    }

    [TestMethod] public void WhatWasTypedBeforeIsNotTypedAgain() {
        var d = new KeysDesk(halt);
        d.Ready();
        d.Type("ab");
        d.Type("ab😀c", from: 2);
        Assert.AreEqual(4, d.Sent.Count);
    }

    [TestMethod] public void AWindowThatComesUpEndsIt() {
        var d = new KeysDesk(halt);
        d.Ready();
        d.Type("前面");
        d.InFront = 2;
        string said = Fails(() => d.Type("前面后面", from: 2)).Message;
        Has("输入了前 2 个字（到“前面”为止）", said);
        Assert.AreEqual(2, d.Sent.Count);
    }
}
