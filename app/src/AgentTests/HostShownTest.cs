using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>HostTest of test_host.py: confirmations, and what shows while the model still writes it.</summary>
[TestClass] public class HostShownTest : HostPlay {
    const string TEXT = "一共三张表，都已经核对过，没有问题。";

    /// <summary>Its replies come in pieces of 8 characters.</summary>
    sealed class InPieces(double pause, params Line[] replies) : Script(replies) {
        /// <summary>Which of them; null for all.</summary>
        public string? Only;
        public override async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            var line = Next(Replies);   // gone even if it is cut short
            string raw = line.Raw;
            for (int i = 0; i < raw.Length && (Only is null || Only == raw); i += 8) {
                sink!(raw[i..Math.Min(i + 8, raw.Length)]);
                await Task.Delay(TimeSpan.FromSeconds(pause), cancel);
            }
            Replies.Insert(0, line);
            return await base.Ask(messages, think, sink, purpose, cancel);
        }
    }

    // ---------- confirmations ----------

    [TestMethod] public void ConfirmYesAndWordsMeanwhile() {
        Play(new(Slow(Click("发送")), Slow(Click("B")), DONE), [At(0, SAY), At(0.5, Say("然后点 B")), At(0.7, Yes())]);
        Assert.IsTrue(States().Exists(s => S(s["held"]) == "然后点 B" && S(s["phase"]) == "asking"));
        Same(["发送", "B"], desk.Ex[0].Clicks);
        Assert.IsTrue(Items().Contains(("confirm", "点击“发送”？（邮件）")));
        Has("然后点 B", Str(model.Asked[1].TakeLast(3)));
    }

    sealed class Writing(IUi ui) : Ex(ui) {
        public override bool HasPreview => true;
        public override Card? Preview(JsonObject a) => S(a["content"]) is { Length: > 0 } text ? new("memory", "记住这条？", S(a["path"])!, text) : null;
        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) =>
            new(await Task.Run(() => Ui.Allow("memory", "记住这条？", S(a["path"])!, S(a["content"]))) != Answer.No, "好");
    }

    [TestMethod] public void AConfirmationShowsWhileItIsWritten() {
        const string text = "第一行\n第二行";
        string raw = """{"intent":"i","done_when":"d","plan":["一"],"act":""" + PyJson.Write(Do("write", ("path", "x"), ("content", text))) + "}";
        desk.Make = ui => new Writing(ui);
        Play(new InPieces(0.06, raw, DONE) { Only = raw }, [At(0, SAY), At(0.9, () => {
            if (host.Draft is { } draft) host.Handle(Msg("confirm", ("id", S(draft["id"])), ("yes", true)));
        }), At("asking", Yes())]);
        var shown = Confirms();
        var drafts = shown.Where(c => c.Count > 0 && Replies.Truthy(c[0]["draft"])).Select(c => c[0]).ToList();
        Assert.IsTrue(drafts.Count > 1);
        foreach (var c in drafts) Assert.IsTrue(text.StartsWith(S(c["detail"])!, StringComparison.Ordinal));
        var last = shown.First(c => c.Count > 0 && !Replies.Truthy(c[0]["draft"]))[0];
        Assert.AreEqual((S(drafts[0]["id"]), text), (S(last["id"]), S(last["detail"])));
        Same([S(last["id"])], drafts.Select(c => S(c["id"])).Distinct());
        Assert.AreEqual(0, shown[^1].Count);
        Assert.AreEqual(1, Items().Count(i => i.Kind == "confirm"));   // a draft takes no answer
    }

    /// <summary>Its first reply stops in the middle.</summary>
    sealed class Stuck(string raw, params Line[] replies) : Script(replies) {
        public override async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            if (Asked.Count == 0) {
                Asked.Add(Copy(messages));
                sink!(raw);
                await Task.Delay(5000, cancel);
            }
            return await base.Ask(messages, think, sink, purpose, cancel);
        }
    }

    sealed class Showing(IUi ui) : Ex(ui) {
        public override bool HasPreview => true;
    }

    [TestMethod] public void ADraftGoesWhenTheUserSpeaks() {
        const string raw = """{"do":"run","command":"dir""";
        desk.Make = ui => new Showing(ui);
        Play(new Stuck(raw, Slow(null, null, NoPlan)), [At(0, SAY), At(0.4, Say("算了"))]);
        Assert.AreEqual(0, Of("confirms").Count);   // reviewed first: it may not be asked about
        Play(new Stuck(raw, Slow(null, null, NoPlan)), [At(0, SAY), At(0.4, Say("算了"))], setup: Obj(("commands", "ask")));
        var shown = Confirms();
        Same([1, 0], shown.Select(c => c.Count));
        Has("dir", S(shown[0][0]["detail"])!);
    }

    [TestMethod] public void ConfirmNo() {
        Play(new(Slow(Click("发送")), Slow(null, Obj(("text", "好的，不发送")), NoPlan)), [At(0, SAY), At(0.5, Yes(false))]);
        Assert.AreEqual(0, desk.Ex[0].Clicks.Count);
    }

    [TestMethod] public void ConfirmsInARowAreCounted() {
        var rows = Enumerable.Range(0, 4).Select(_ => new TaskCompletionSource<Answer>()).ToArray();
        Action Ask(int i) => () => host.Wonder(null, Host.CardOf(new("action", $"{i}？", "")), rows[i], ("k2", $"a{i}"));
        Play(new(), [At(0, Ask(0)), At(0.05, Ask(1)), At(0.1, Yes()), At(0.15, Ask(2)), At(0.2, () => host.Withdraw(job => job.Id == "a2")), At(0.25, Yes(false)),
            At(0.3, Ask(3)), At(0.35, Yes())]);
        Same([(0, 1), (0, 2), (1, 1), (1, 2), (1, 1), (0, 0), (0, 1), (0, 0)], Of("confirms").Select(m => (m["done"]!.GetValue<int>(), m["confirms"]!.AsArray().Count)));
        Assert.IsTrue(rows.All(r => r.Task.IsCompleted));
        Same([Answer.Yes, Answer.No, Answer.No, Answer.Yes], rows.Select(r => r.Task.Result));
    }

    [TestMethod] public void StopWhileAConfirmIsOpenThenANewTask() {
        Play(new(Slow(Click("发送")), Slow(Click("B")), DONE), [At(0, SAY), At(0.5, Msg("stop")), At(0.55, Say("点 B"))]);
        Assert.AreEqual(2, desk.Ex.Count);
        Assert.AreEqual(0, desk.Ex[0].Clicks.Count);
        Same(["B"], desk.Ex[1].Clicks);
        Assert.AreEqual(0, Confirms()[^1].Count);
        Assert.IsTrue(Items().Contains(("notice", "已停止")));
        Assert.IsFalse(Items().Exists(i => i.Kind == "confirm"));
    }

    // ---------- our own pages ----------

    sealed class Opening(IUi ui) : Ex(ui) {
        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            Ui.OpenPage("settings", "key");
            Ui.OpenPage("history", null);
            return Task.FromResult(new Acted(true, "已打开"));
        }
    }

    [TestMethod] public void APageOfOurOwnIsShown() {
        desk.Make = ui => new Opening(ui);
        Play(new(Slow(Click("A")), DONE), [At(0, SAY)]);
        Same(["""{"type": "panel", "panel": {"do": "open", "page": {"tab": "settings", "section": "key"}}}""", """{"type": "panel", "panel": {"do": "open", "page": {"tab": "history"}}}"""],
            Of("panel").Select(m => PyJson.Write(m)));
    }

    // ---------- answers and marks ----------

    sealed class Marking(IUi ui, Func<JsonObject, IReadOnlyList<Rect>?> spot) : Ex(ui) {
        public override bool HasSpot => true;
        public override IReadOnlyList<Rect>? Spot(JsonObject m) => spot(m);
        public override async Task<string?> Mark(JsonObject m) {
            await base.Mark(m);
            if (Replies.Truthy(m["target"])) await Task.Run(() => Ui.Mark(new(1, 2, 3, 4), S(m["text"])!));
            return null;
        }
    }

    /// <summary>Plays a task whose replies come in pieces; what was shown of marks, and the statuses.</summary>
    (List<JsonObject> Marks, List<JsonObject> States) Answers(string[] replies, Func<JsonObject, IReadOnlyList<Rect>?>? spot = null, params Timed[] during) {
        desk.Make = ui => new Marking(ui, spot ?? (m => Replies.Truthy(m["target"]) ? [new(1, 2, 3, 4)] : []));
        Play(new InPieces(0.055, [.. replies.Select(r => (Line)r)]), [At(0, SAY), .. during]);
        return ([.. sent.Where(m => Type(m).StartsWith("mark", StringComparison.Ordinal))], States());
    }

    static bool Written(JsonObject s) => Replies.Truthy(s["writing"]);
    static JsonObject MarkOf(JsonObject m) => m["mark"]!.AsObject();

    [TestMethod] public void AnAnswerShowsWhileItIsWritten() {
        var (marks, states) = Answers([Slow(null, Obj(("text", TEXT)), NoPlan)]);
        var written = states.Where(Written).Select(s => S(s["reply"])!).ToList();
        Assert.IsTrue(written.Count > 2);
        foreach (string w in written) Assert.IsTrue(TEXT.StartsWith(w, StringComparison.Ordinal), w);
        Assert.AreEqual((TEXT, false, 0), (S(states[^1]["reply"]), states[^1].ContainsKey("writing"), marks.Count));
        int item = sent.FindIndex(m => Type(m) == "item" && S(m["item"]!["kind"]) == "reply");
        Assert.AreEqual(TEXT, S(sent.Skip(item).First(m => Type(m) == "status")["status"]!["reply"]));
        Same([("user", "做事"), ("reply", TEXT)], Items());
    }

    [TestMethod] public void AMarkGrowsInItsPlace() {
        var (marks, states) = Answers([Slow(null, Obj(("target", "A"), ("text", TEXT)), NoPlan)]);
        SameJson(Msg("mark.clear"), marks[0]);
        var shown = marks.Skip(1).Select(MarkOf).ToList();
        Assert.IsTrue(shown.Count > 2);
        Same([(S(shown[0]["id"]), "[1, 2, 3, 4]")], shown.Select(m => (S(m["id"]), PyJson.Write(m["rect"]))).Distinct());
        Assert.AreEqual((true, false, TEXT), (Replies.Truthy(shown[^2]["draft"]), shown[^1].ContainsKey("draft"), S(shown[^1]["text"])));
        Assert.IsFalse(states.Exists(s => s.ContainsKey("reply")));
    }

    [TestMethod] public void AMarkWhosePlaceIsNotKnownYetWaits() {
        var (marks, _) = Answers([Slow(null, Obj(("target", "A"), ("text", TEXT)), NoPlan)], _ => null);
        Same([null, TEXT], marks.Select(m => S(m["mark"]?["text"])));
    }

    [TestMethod] public void AQuestionIsNotLeftAsAnAnswer() {
        const string ask = "要改成 120 还是 1200？请告诉我";
        var (_, states) = Answers([Slow(null, Obj(("text", ask))), DONE], null, At("asking", Msg("stop")));
        Assert.IsTrue(states.Exists(Written));
        var asking = states.First(s => S(s["phase"]) == "asking");
        Assert.AreEqual((ask, false, false), (S(asking["question"]!["text"]), asking.ContainsKey("reply"), asking.ContainsKey("writing")));
    }

    [TestMethod] public void FilesAreLinksOnlyWhereTheyCanBeClicked() {
        const string text = @"放在 [报告 (1).docx](E:/甲 乙/报告 (1).docx) 里，也看看 [说明](<D:\a\b.md>)。" + TEXT, bare = "放在 报告 (1).docx 里，也看看 说明。" + TEXT;
        var (marks, states) = Answers([Slow(null, Obj(("target", "A"), ("text", text)), NoPlan)]);
        var shown = marks.Skip(1).Select(m => S(MarkOf(m)["text"])!).ToList();
        Assert.AreEqual(bare, shown[^1]);
        Same([], shown.Where(t => t.Contains("](")));
        Assert.AreEqual(("reply", text), Items()[^1]);
        Assert.AreEqual(text, S(states[^1]["reply"]));   // there it can be
        (_, states) = Answers([Slow(null, Obj(("text", text)), NoPlan)]);
        Assert.AreEqual(text, S(states[^1]["reply"]));
        (_, states) = Answers([Slow(null, Obj(("text", text))), DONE], null, At("asking", Msg("stop")));
        Assert.AreEqual(text, S(states.First(s => S(s["phase"]) == "asking")["question"]!["text"]));
        Assert.AreEqual(bare, S(Of("toast")[0]["text"]));
    }

    [TestMethod] public void AnAnswerCutShortGoes() {
        string whole = string.Concat(Enumerable.Repeat(TEXT, 10));
        foreach (string? target in (string?[])[null, "A"]) {
            var mark = target is null ? Obj(("text", whole)) : Obj(("target", target), ("text", whole));
            var (marks, states) = Answers([Slow(null, mark, NoPlan), Slow(null, null, NoPlan)], null, At(1.2, Say("算了")));
            if (target is not null) {
                SameJson(Msg("mark.clear", ("id", S(MarkOf(marks[1])["id"]))), marks[^1]);
            } else {
                Assert.IsTrue(states.Exists(Written));
                int said = sent.FindIndex(m => Type(m) == "item" && S(m["item"]!["text"]) == "算了");
                Assert.IsFalse(sent.Skip(said + 2).Any(m => Type(m) == "status" && m["status"]!.AsObject().ContainsKey("reply")));
            }
            Assert.IsFalse(states[^1].ContainsKey("reply") || states[^1].ContainsKey("writing"));
        }
    }
}
