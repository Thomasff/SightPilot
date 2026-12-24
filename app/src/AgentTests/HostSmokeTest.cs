using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>No microphone: nothing is heard.</summary>
sealed class Deaf(Host h) : Mic(h, []) {
    readonly Host host = h;

    public override string? Held => null;
    public override double? Spoken { get; set; }
    public override bool Doubt => false;
    public override void Setup(JsonObject m) { }
    public override void Handle(JsonObject m) { }
    public override void Box(bool focused, bool text) { }
    public override void Resume() { }
    public override void Forget() { }
    public override void Spell() { }
    public override void OnScreen(IReadOnlyList<Node> nodes, string? app) { }
    public override void Tell(params (string Key, JsonNode? Value)[] more) => host.Send(new() { ["type"] = "mic", ["mic"] = HostText.With([], more) });
    public override void ShowDoubt() { }
    public override Task Close() => Task.CompletedTask;
}

/// <summary>Clicks change the view. "发送" asks the user first, on a thread of its own as the real one does.</summary>
class StandInEx(IUi ui) : TaskExecutor {
    public readonly IUi Ui = ui;
    public readonly List<string> Clicks = [];
    public string Extra = "";
    public bool Gone, Previews, Spots, Closed;
    public Func<JsonObject, IReadOnlyList<Rect>?> Place = m => m.ContainsKey("target") ? [new(1, 2, 3, 4)] : [];
    public Func<StandInEx, JsonObject, Task<Waited>>? Waiting;
    public string? Review;

    public override string ActionsDoc => "";
    public override nint Hwnd => 7;
    public override string Name(nint h) => "预算.xlsx - Excel";
    public override string App(nint h) => "excel";
    public override Task<string> View() => Task.FromResult($"界面 {string.Join(",", Clicks)} {Extra}");
    public override Task<bool> Away() => Task.FromResult(Gone);
    public override string? ReviewDoc => Review;
    public override bool HasWaits => Waiting is not null;
    public override Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) => Waiting!(this, a);
    public override bool HasPreview => Previews;
    public override Card? Preview(JsonObject a) => HostText.String(a["content"]) is { Length: > 0 } text ? new("memory", "记住这条？", HostText.String(a["path"])!, text) : null;
    public override bool HasSpot => Spots;
    public override IReadOnlyList<Rect>? Spot(JsonObject m) => Place(m);
    public override void CloseReader() => Closed = true;

    public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
        if (HostText.String(a["do"]) == "write") {
            var card = Preview(a)!;
            return new(await Task.Run(() => Ui.Allow(card.Kind, card.Title, card.About, card.Detail)) != Answer.No, "好");
        }
        string t = HostText.String(a["target"]) ?? "";
        if (t == "发送" && await Task.Run(() => Ui.Allow("action", "点击“发送”？", "邮件")) == Answer.No) return new(false, "已拦截：用户没有同意点击“发送”");
        if (t == "崩") throw new InvalidOperationException("x");
        if (t == "慢") await Task.Delay(500);
        Clicks.Add(t);
        return new(true, "已点击");
    }

    public override async Task<string?> Mark(JsonObject m) {
        m = m.DeepClone().AsObject();
        m["placed"] = m.ContainsKey("target") ? "box" : "text";
        Marks.Add(m);
        if (Spots && m.ContainsKey("target")) await Task.Run(() => Ui.Mark(new(1, 2, 3, 4), HostText.String(m["text"])!));
        return null;
    }
}

sealed class StandInDesk : IDesktop {
    public readonly List<StandInEx> Ex = [];
    public readonly List<string> Log = [];
    public Session? Session;
    public Action<StandInEx>? Made;
    public int Takes = 20;   // ms to open

    public string App(nint h) => h == 1 ? "weixin" : "excel";
    public async Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model) {
        await Task.Delay(Takes);
        var ex = new StandInEx(ui);
        Made?.Invoke(ex);
        Ex.Add(ex);
        return ex;
    }
    public void Watch(Session session, TaskExecutor ex, Func<bool> asking) => Session = session;
    public void Unwatch() => Log.Add("unwatch");
    public void Halt() => Log.Add("halt");
    public void Free() => Log.Add("free");
    public void Chime() => Log.Add("chime");
    public double? Touched() => null;
}

/// <summary>Replies in turn: what is said, how long it takes, and how many pieces of 8 characters it comes in, if in pieces.</summary>
sealed class ScriptModel(params (string Raw, double Delay)[] replies) : IModel {
    public readonly Queue<(string Raw, double Delay)> Replies = new(replies);
    public readonly List<List<JsonObject>> Asked = [];
    public Action<JsonObject> Note = _ => { };
    public double Piece;   // seconds
    public int? After;
    public string Url => "x";
    public string Name => "x";

    public string Seen(int call) => PyJson.Write(new JsonArray([.. Asked[call].Select(m => m.DeepClone())]));

    public async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
        Asked.Add([.. messages.Select(m => m.DeepClone().AsObject())]);
        var (raw, delay) = Replies.Dequeue();
        for (int i = 0; Piece > 0 && i < raw.Length; i += 8) {
            sink!(raw[i..Math.Min(i + 8, raw.Length)]);
            await Task.Delay((int)(1000 * Piece), cancel);
        }
        await Task.Delay((int)(1000 * delay), cancel);
        Note(new() { ["at"] = 1, ["input"] = 100, ["cached"] = 60, ["output"] = 20, ["ms"] = 300, ["firstMs"] = 100 });
        return raw.StartsWith("http-") || raw.StartsWith("network") ? new("", raw, After: After) : new(raw);
    }

    public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) =>
        throw new NotSupportedException();
}

/// <summary>Tasks from start to end with a scripted model and a stand-in for the desktop: the ones of HostTest in test_host.py that
/// need neither the background nor the microphone.</summary>
[TestClass] public class HostSmokeTest {
    const string Done = """{"do":"done"}""", Text = "一共三张表，都已经核对过，没有问题。";
    static readonly JsonObject say = Say("做事");

    List<JsonObject> sent = [];
    StandInDesk desk = new();
    ScriptModel model = new();
    Host host = null!;
    Action<StandInEx>? made;
    int opens = 20;
    bool early;   // an answer waits for its question

    static JsonObject Msg(string type, params (string, JsonNode?)[] more) => HostText.With(new() { ["type"] = type }, more);
    static JsonObject Say(string text) => Msg("say", ("text", text));
    static JsonObject Click(string target) => new() { ["do"] = "click", ["target"] = target };
    static JsonObject Told(string text, string? target = null) => target is null ? new() { ["text"] = text } : new() { ["target"] = target, ["text"] = text };
    static (string, double) Slow(JsonNode? act = null, JsonObject? mark = null, string[]? plan = null, double delay = 0.02) => (PyJson.Write(new JsonObject {
        ["intent"] = "目标", ["done_when"] = "完成", ["plan"] = new JsonArray([.. (plan ?? ["第一步", "第二步"]).Select(x => JsonValue.Create(x))]), ["act"] = act?.DeepClone(), ["mark"] = mark,
    }), delay);
    static (string, double) Fast(string raw, double delay = 0.02) => (raw, delay);
    static (string, double) Fast(JsonObject act, double delay = 0.02) => (PyJson.Write(act), delay);

    /// <summary>Runs a host with the user's messages at their times until all is quiet. A time may also be a phase: shortly after it is first shown.</summary>
    void Play((string, double)[] replies, (object At, object Do)[] timed, bool key = true, JsonObject? setup = null, Action<ScriptModel>? also = null) => Loop.Run(async () => {
        (sent, desk, model, early) = ([], new() { Made = made, Takes = opens }, new(replies), false);
        also?.Invoke(model);
        Exception? wrong = null;
        var loop = Loop.Here;
        var waiting = timed.Where(t => t.At is string).ToDictionary(t => (string)t.At, t => t.Do);
        void Do(object m) {
            try {
                if (m is JsonObject o) host.Handle(o);
                else ((Action)m)();
            } catch (Exception e) {   // the loop would only note it
                wrong ??= e;
            }
        }
        host = new(m => {
            sent.Add(m);
            if (HostText.String(m["type"]) == "status" && waiting.Remove(HostText.String(m["status"]!["phase"])!, out var more)) loop.Later(0.05, () => Do(more));
        }, desk, (_, note) => {
            model.Note = note;
            return key ? model : null;
        }, h => new Deaf(h)) { IdleS = 0.2, Pace = new() { SettleMs = 100, FirstMs = 100, PollMs = 20, QuietS = 0.2, RetryS = [0.02, 0.02] } };
        host.Handle(HostText.With(Msg("setup", ("notify", new JsonObject { ["done"] = true, ["needed"] = true })), [.. (setup ?? []).Select(p => (p.Key, p.Value))]));
        double start = 0;
        foreach (var (at, m) in timed)
            if (at is not string) {
                double s = Convert.ToDouble(at);
                loop.Later(s, () => Do(m));
                start = Math.Max(start, s);
            }
        await Task.Delay((int)(1000 * (start + 0.1)));
        for (int i = 0; host.Busy() || host.Running.Count > 0 || waiting.Count > 0 || early; i++) {
            Assert.IsTrue(i < 200, $"still busy: {host.Status}");
            await Task.Delay(50);
        }
        if (wrong is not null) throw new AssertFailedException(wrong.ToString());
    });

    static string S(JsonNode? o) => o is null ? "" : HostText.String(o) ?? PyJson.Write(o);
    IEnumerable<JsonObject> Of(string type) => sent.Where(m => S(m["type"]) == type);
    IEnumerable<JsonObject> States => Of("status").Select(m => m["status"]!.AsObject());
    static List<string> Runs(IEnumerable<string> all) {
        var o = new List<string>();
        foreach (string x in all)
            if (o.Count == 0 || o[^1] != x) o.Add(x);
        return o;
    }
    List<string> Phases => Runs(States.Select(s => S(s["phase"])));
    List<string> Items => [.. Of("item").Select(m => $"{S(m["item"]!["kind"])}:{S(m["item"]!["text"])}")];
    List<string> Whys => [.. States.Where(s => s["pause"] is JsonObject).Select(s => S(s["pause"]!["why"]))];
    /// <summary>Answers what is asked, or will be: on a busy computer it may not be there yet.</summary>
    Action Answers(bool yes) => () => {
        var open = Of("confirms").LastOrDefault()?["confirms"]!.AsArray();
        early = open is not { Count: > 0 };
        if (early) Loop.Here.Later(0.05, Answers(yes));
        else host.Handle(Msg("confirm", ("id", S(open![0]!["id"])), ("yes", yes)));
    };
    static void Same(IEnumerable<string> wanted, IEnumerable<string> got) => Assert.AreEqual(string.Join(" | ", wanted), string.Join(" | ", got));

    [TestMethod] public void FromStartToEnd() {
        Play([Slow(Click("A")), Fast(HostText.With(Click("B"), ("step", 2), ("say", "快好了"))), Fast(Done)], [(0, say)]);
        Same(["working", "done"], Phases);
        Same(["user:做事", "step:点击“A”", "step:点击“B”"], Items);
        var s = host.Status;
        Same(["ok", """{"index": 2, "total": 2, "title": "第二步"}""", "False"], [S(s["outcome"]), S(s["step"]), s.ContainsKey("action").ToString()]);
        Same(["""{"input": 300, "output": 60, "cached": 180, "cachedOf": 300}""", "100"], [S(s["tokens"]), S(s["tps"])]);
        Assert.IsTrue(sent.Any(m => PyJson.Write(m) == """{"type": "toast", "title": "做完了", "text": "做事"}"""));
        Assert.AreEqual(3, Of("usage.record").Count());
        Assert.IsTrue(States.Any(x => S(x["target"]) == """{"title": "预算.xlsx - Excel", "app": "excel"}"""));
        Assert.IsTrue(SpinWait.SpinUntil(() => desk.Ex[0].Closed, 5000));
        Assert.IsTrue(host.Over.IsSet);
    }

    [TestMethod] public void PermissionPrompt() {
        Play([Slow(Click("A")), Fast(Click("B"), 1.5), Slow(Click("C")), Fast(Done)], [(0, say), (1.5, () => host.Session!.Cover(true)), (3.5, () => host.Session!.Cover(false))]);
        Same(["A", "C"], desk.Ex[0].Clicks);
        CollectionAssert.Contains(desk.Log, "chime");
        CollectionAssert.Contains(Items, "notice:刚才 Windows 的权限确认，可能来自这一步：点击“A”");
        Assert.IsTrue(States.Any(s => S(s["action"]) == "等你处理 Windows 的权限确认"));
        StringAssert.Contains(model.Seen(2), "可能是这一步引起的");
    }

    [TestMethod] public void NoKeyAndPuttingTheErrorAway() {
        Play([], [(0, say)], key: false);
        Same(["error", "key"], [S(host.Status["phase"]), S(host.Status["error"]!["kind"])]);
        Assert.AreEqual(0, Items.Count);
        Play([], [(0, say), (0.1, Msg("stop"))], key: false);
        Same(["error", "idle"], Phases);
        Assert.AreEqual("""{"phase": "idle"}""", PyJson.Write(host.Status));
    }

    [TestMethod] public void WordsWhileItStartsAndAfterDone() {
        opens = 100;
        Play([Slow(Click("A")), Fast(Done), Slow(Click("B")), Fast(Done)], [(0, say), (0.01, Say("用 A")), ("done", Say("再点 B"))]);
        StringAssert.Contains(model.Seen(0), "用 A");
        Same(["working", "done", "working", "done"], Phases);
        Same(["A", "B"], desk.Ex.Single().Clicks);
    }

    [TestMethod] public void TheNextTaskKnowsWhatWasSaid() {
        Play([Slow(Click("A"), Told("改成红色了")), Fast(Done), Slow(Click("B")), Fast(Done)], [(0, say), (1.2, Say("还是蓝色吧"))]);
        Assert.AreEqual(2, desk.Ex.Count);
        string first = S(model.Asked[2][1]["content"]);
        foreach (string x in (string[])["用户：做事", "助手：改成红色了", "助手做了：点击“A”", "用户：「还是蓝色吧」"]) StringAssert.Contains(first, x);
        Assert.AreEqual(2, first.Split("还是蓝色吧").Length);
    }

    [TestMethod] public void AnotherConversationRightAfterDone() {
        Play([Slow(Click("A")), Fast(Done), Slow(Click("B")), Fast(Done)], [(0, say), ("done", () => {
            host.Handle(Msg("conversation", ("items", new JsonArray(new JsonObject { ["kind"] = "user", ["text"] = "别的事" })), ("workspace", @"D:\w")));
            host.Handle(Say("继续"));
        })]);
        string first = S(model.Asked[2][1]["content"]);
        Assert.IsTrue(first.Contains("别的事") && first.Contains(@"D:\w") && !first.Contains("做事"));
        CollectionAssert.DoesNotContain(Items, "notice:已停止");
    }

    [TestMethod] public void TheTour() {
        made = ex => ex.Review = "有什么要记住";
        foreach (bool tour in (bool[])[false, true]) {
            Play([Slow(Click("A")), Fast(Done), Fast("""{"notes":[]}""")], [(0, say)], setup: new() { ["tour"] = tour });
            Assert.AreEqual((tour ? 2 : 3, tour), (model.Asked.Count, model.Asked[0].Exists(m => S(m["content"]).Contains(HostText.Tour))));
        }
    }

    [TestMethod] public void NothingOfTheOldTaskInAnotherConversation() {
        Play([Slow(Click("A")), Fast(Done)], [(0, say), ("done", () => {
            host.Handle(Msg("conversation", ("items", new JsonArray())));
            host.Note(new() { ["input"] = 1, ["output"] = 1, ["cached"] = 1, ["ms"] = 5, ["firstMs"] = 1 }, host.Over);
        })]);
        Same(["working", "done"], Phases);
        Assert.AreEqual("usage.record", S(sent[^1]["type"]));
    }

    [TestMethod] public void QuestionAndAnswer() {
        Play([Slow(null, Told("红还是蓝？")), Slow(Click("红")), Fast(Done)], [(0, say), (0.8, Say("红"))]);
        Same(["working", "asking", "working", "done"], Phases);
        CollectionAssert.Contains(Items, "question:红还是蓝？");
        Assert.IsFalse(host.Status.ContainsKey("question"));
    }

    [TestMethod] public void AnswerBesideItsTargetOrInTheBar() {
        Play([Slow(null, Told("8", "C4"), [])], [(0, say)]);
        Assert.IsTrue((bool)Of("item").First(m => S(m["item"]!["kind"]) == "reply")["item"]!["marked"]!);
        Assert.IsFalse(host.Status.ContainsKey("reply"));
        Play([Slow(null, Told("8"), [])], [(0, say)]);
        Same(["8", "done"], [S(host.Status["reply"]), S(host.Status["phase"])]);
    }

    [TestMethod] public void ConfirmYesAndWordsMeanwhile() {
        Play([Slow(Click("发送")), Slow(Click("B")), Fast(Done)], [(0, say), (0.5, Say("然后点 B")), (0.7, Answers(true))]);
        Assert.IsTrue(States.Any(s => S(s["held"]) == "然后点 B" && S(s["phase"]) == "asking"));
        Same(["发送", "B"], desk.Ex[0].Clicks);
        CollectionAssert.Contains(Items, "confirm:点击“发送”？（邮件）");
        StringAssert.Contains(model.Seen(1), "然后点 B");
    }

    [TestMethod] public void ConfirmNo() {
        Play([Slow(Click("发送")), Slow(null, Told("好的，不发送"), [])], [(0, say), (0.5, Answers(false))]);
        Assert.AreEqual(0, desk.Ex[0].Clicks.Count);
    }

    [TestMethod] public void AConfirmationShowsWhileItIsWritten() {
        made = ex => ex.Previews = true;
        string raw = """{"intent":"i","done_when":"d","plan":["一"],"act":{"do": "write", "path": "x", "content": "第一行\n第二行"}}""";
        Play([Fast(raw), Fast(Done)], [(0, say), (0.9, () => {
            if (host.Draft is { } d) host.Handle(Msg("confirm", ("id", S(d["id"])), ("yes", true)));
        }), ("asking", Answers(true))], also: m => m.Piece = 0.06);
        var shown = Of("confirms").Select(m => m["confirms"]!.AsArray()).ToList();
        var drafts = shown.Where(c => c.Count > 0 && c[0]!.AsObject().ContainsKey("draft")).Select(c => c[0]!).ToList();
        Assert.IsTrue(drafts.Count > 1);
        Assert.IsTrue(drafts.All(c => "第一行\n第二行".StartsWith(S(c["detail"]), StringComparison.Ordinal)));
        var last = shown.First(c => c.Count > 0 && !c[0]!.AsObject().ContainsKey("draft"))[0]!;
        Assert.AreEqual("第一行\n第二行", S(last["detail"]));
        Same([S(last["id"])], drafts.Select(c => S(c["id"])).Distinct());
        Assert.AreEqual(0, shown[^1].Count);
        Assert.AreEqual(1, Items.Count(i => i.StartsWith("confirm:")));   // a draft takes no answer
    }

    [TestMethod] public void ADraftGoesWhenTheUserSpeaks() {
        made = ex => ex.Previews = true;
        foreach (bool ask in (bool[])[false, true]) {
            Play([Fast("""{"do":"run","command":"dir""", 5), Slow(plan: [])], [(0, say), (0.4, Say("算了"))], setup: ask ? new() { ["commands"] = "ask" } : null, also: m => m.Piece = 0.055);
            var shown = Of("confirms").Select(m => m["confirms"]!.AsArray()).ToList();
            if (!ask) {
                Assert.AreEqual(0, shown.Count);   // reviewed first: it may not be asked about
                continue;
            }
            Same(["1", "0"], Runs(shown.Select(c => c.Count.ToString())));
            StringAssert.Contains(S(shown.Last(c => c.Count > 0)[0]!["detail"]), "dir");
        }
    }

    (List<JsonObject> Marks, List<JsonObject> States) Written((string, double)[] replies, Func<JsonObject, IReadOnlyList<Rect>?>? spot = null, params (object, object)[] during) {
        made = ex => (ex.Spots, ex.Place) = (true, spot ?? ex.Place);
        Play(replies, [(0, say), .. during], also: m => m.Piece = 0.055);
        return ([.. sent.Where(m => S(m["type"]).StartsWith("mark"))], [.. States]);
    }

    [TestMethod] public void AnAnswerShowsWhileItIsWritten() {
        var (marks, states) = Written([Slow(null, Told(Text), [])]);
        var written = states.Where(s => s.ContainsKey("writing")).Select(s => S(s["reply"])).ToList();
        Assert.IsTrue(written.Count > 2 && written.All(w => Text.StartsWith(w, StringComparison.Ordinal)));
        Assert.AreEqual((Text, false, 0), (S(states[^1]["reply"]), states[^1].ContainsKey("writing"), marks.Count));
        Same(["user:做事", "reply:" + Text], Items);
    }

    [TestMethod] public void AMarkGrowsInItsPlace() {
        var (marks, states) = Written([Slow(null, Told(Text, "A"), [])]);
        Assert.AreEqual("""{"type": "mark.clear"}""", PyJson.Write(marks[0]));
        var shown = marks.Skip(1).Select(m => m["mark"]!.AsObject()).ToList();
        Assert.IsTrue(shown.Count > 2);
        Same([S(shown[0]["id"]) + "[1, 2, 3, 4]"], shown.Select(m => S(m["id"]) + S(m["rect"])).Distinct());
        Assert.IsTrue(shown[^2].ContainsKey("draft") && !shown[^1].ContainsKey("draft"));
        Assert.AreEqual(Text, S(shown[^1]["text"]));
        Assert.IsFalse(states.Exists(s => s.ContainsKey("reply")));
        (marks, _) = Written([Slow(null, Told(Text, "A"), [])], _ => null);   // the place is not known yet
        Same(["", Text], marks.Select(m => S(m["mark"]?["text"])));
    }

    [TestMethod] public void AQuestionIsNotLeftAsAnAnswer() {
        var (_, states) = Written([Slow(null, Told("要改成 120 还是 1200？请告诉我")), Fast(Done)], null, ("asking", Msg("stop")));
        Assert.IsTrue(states.Exists(s => s.ContainsKey("writing")));
        var asking = states.Find(s => S(s["phase"]) == "asking")!;
        Assert.AreEqual(("要改成 120 还是 1200？请告诉我", false, false), (S(asking["question"]!["text"]), asking.ContainsKey("reply"), asking.ContainsKey("writing")));
    }

    [TestMethod] public void FilesAreLinksOnlyWhereTheyCanBeClicked() {
        string text = @"放在 [报告 (1).docx](E:/甲 乙/报告 (1).docx) 里，也看看 [说明](<D:\a\b.md>)。" + Text, bare = "放在 报告 (1).docx 里，也看看 说明。" + Text;
        var (marks, states) = Written([Slow(null, Told(text, "A"), [])]);
        Assert.AreEqual(bare, S(marks[^1]["mark"]!["text"]));
        Assert.IsFalse(marks.Skip(1).Any(m => S(m["mark"]?["text"]).Contains("](")));
        Same(["reply:" + text, text], [Items[^1], S(states[^1]["reply"])]);
        (_, states) = Written([Slow(null, Told(text)), Fast(Done)], null, ("asking", Msg("stop")));
        Assert.AreEqual(text, S(states.Find(s => S(s["phase"]) == "asking")!["question"]!["text"]));
        Assert.AreEqual(bare, S(Of("toast").First()["text"]));
    }

    [TestMethod] public void AnAnswerCutShortGoes() {
        foreach (string? target in (string?[])[null, "A"]) {
            var (marks, states) = Written([Slow(null, Told(string.Concat(Enumerable.Repeat(Text, 10)), target), []), Slow(plan: [])], null, (1.2, Say("算了")));
            if (target is not null) {
                Assert.AreEqual((S(marks[1]["mark"]!["id"]), "mark.clear"), (S(marks[^1]["id"]), S(marks[^1]["type"])));
            } else {
                Assert.IsTrue(states.Exists(s => s.ContainsKey("writing")));
                int said = sent.FindIndex(m => S(m["item"]?["text"]) == "算了");
                Assert.IsFalse(sent.Skip(said + 2).Any(m => m["status"] is JsonObject s && s.ContainsKey("reply")));
            }
            Assert.IsFalse(states[^1].ContainsKey("reply") || states[^1].ContainsKey("writing"));
        }
    }

    [TestMethod] public void ConfirmsInARowAreCounted() {
        var rows = Enumerable.Range(0, 4).Select(_ => new TaskCompletionSource<Answer>()).ToArray();
        Action Ask(int i) => () => host.Wonder(null, Host.CardOf(new("action", $"{i}？", "")), rows[i], ("k2", $"a{i}"));
        Play([], [(0, Ask(0)), (0.1, Ask(1)), (0.2, Answers(true)), (0.3, Ask(2)), (0.4, () => host.Withdraw(job => job.Id == "a2")), (0.5, Answers(false)), (0.6, Ask(3)), (0.7, Answers(true))]);
        Same(["0/1", "0/2", "1/1", "1/2", "1/1", "0/0", "0/1", "0/0"], Of("confirms").Select(m => $"{S(m["done"])}/{m["confirms"]!.AsArray().Count}"));
        Same(["Yes", "No", "No", "Yes"], rows.Select(r => r.Task.Result.ToString()));
    }

    [TestMethod] public void StopWhileAConfirmIsOpenThenANewTask() {
        Play([Slow(Click("发送")), Slow(Click("B")), Fast(Done)], [(0, say), (0.5, Msg("stop")), (0.55, Say("点 B"))]);
        Same(["", "B"], desk.Ex.Select(e => string.Join(",", e.Clicks)));
        Assert.AreEqual(0, Of("confirms").Last()["confirms"]!.AsArray().Count);
        CollectionAssert.Contains(Items, "notice:已停止");
        Assert.IsFalse(Items.Exists(i => i.StartsWith("confirm:")));
    }

    [TestMethod] public void ANewTaskWaitsForTheLastActionOfTheStoppedOne() {
        Play([Slow(Click("慢")), Slow(Click("B")), Fast(Done)], [(0, say), (0.25, Msg("stop")), (0.3, Say("点 B"))]);
        Same(["慢", "B"], desk.Ex.Select(e => string.Join(",", e.Clicks)));
    }

    [TestMethod] public void StopWhileItStarts() {
        opens = 100;
        Play([], [(0, say), (0.01, Msg("stop"))]);
        Assert.AreEqual(("stopped", 0), (S(host.Status["outcome"]), model.Asked.Count));
    }

    [TestMethod] public void StopInWords() {
        Play([Slow(Click("A"), delay: 0.3), Fast(Done)], [(0, say), (0.1, Msg("input", ("focused", true), ("text", true))), (0.2, Say("先停止")), (0.22, Msg("input", ("focused", false), ("text", false)))]);
        Assert.AreEqual(("stopped", 1, 0), (S(host.Status["outcome"]), model.Asked.Count, desk.Ex[0].Clicks.Count));
        Same(["user:做事", "notice:已停止"], Items);
        Play([Slow(Click("发送")), Fast(Done)], [(0, say), (0.5, Say("停"))]);   // with a question open
        Assert.AreEqual(("stopped", 0, 0), (S(host.Status["outcome"]), desk.Ex[0].Clicks.Count, Of("confirms").Last()["confirms"]!.AsArray().Count));
        Play([Slow(null, Told("红还是蓝？"))], [(0, say), ("asking", Say("停吧。"))]);
        Assert.AreEqual(("stopped", 1), (S(host.Status["outcome"]), model.Asked.Count));
        Play([Slow(Click("音乐")), Fast(Done)], [(0, Say("停"))]);   // nothing to stop: it may be the music
        Same(["音乐", "user:停"], [desk.Ex[0].Clicks[0], Items[0]]);
    }

    [TestMethod] public void ErrorAndRetry() {
        Play([Fast("network:ConnectError"), Fast("network:ConnectError"), Fast("network:ConnectError"), Slow(Click("A")), Fast(Done)], [(0, say), (0.9, Msg("retry"))]);
        Same(["working", "error", "working", "done"], Phases);
        var error = States.First(s => s.ContainsKey("error"))["error"]!;
        Same(["network", "true"], [S(error["kind"]), S(error["canRetry"])]);
        Same(["A"], desk.Ex[0].Clicks);
    }

    [TestMethod] public void TheServiceAsksToWait() {
        foreach (var (after, told) in ((int, string)[])[(1, "模型服务要求等 1 秒，到时自动重试"), (300, "请求太频繁，或额度用完了。模型服务要求等 5 分钟再试")]) {
            Play([Fast("http-429"), Slow(Click("A")), Fast(Done)], after > 1 ? [(0, say), (0.5, Msg("retry"))] : [(0, say)], also: m => m.After = after);
            Assert.IsTrue(States.Any(s => S(s["notice"]) == told || S(s["error"]?["text"]) == told));
            Same(["A"], desk.Ex[0].Clicks);
        }
    }

    [TestMethod] public void ACrashEndsTheTaskNotTheHost() {
        Play([Slow(Click("崩")), Slow(Click("B")), Fast(Done)], [(0, say), (0.8, Say("再来"))]);
        Same(["working", "done", "working", "done"], Phases);
        Same(["B"], desk.Ex[1].Clicks);
        CollectionAssert.Contains(Items, "notice:出错了，任务没能继续（InvalidOperationException）");
    }

    [TestMethod] public void ADraftPauses() {
        Play([Slow(Click("A"), delay: 0.3), Slow(Click("B")), Fast(Done)], [(0, say), (0.15, Msg("input", ("focused", true), ("text", false))), (0.8, Msg("input", ("focused", false), ("text", true))), (1.2, Say("改成 B"))]);
        Same(["typing"], Whys.Distinct());
        Same(["B"], desk.Ex[0].Clicks);
        Play([Slow(Click("A")), Fast(Done)], [(0, say), (0.05, Msg("input", ("focused", true), ("text", false))), (0.6, Msg("input", ("focused", false), ("text", false)))]);
        Same(["A"], desk.Ex[0].Clicks);
        Same(["working", "paused", "working", "done"], Phases);
        Play([Slow(Click("A"), delay: 0.6), Slow(Click("B")), Fast(Done)], [(0, say), (0.1, () => desk.Session!.Grab()), (0.2, Msg("input", ("focused", true), ("text", false))), (0.4, Say("改成 B"))]);
        Same(["touched", "typing"], Whys.Distinct());   // the key that opens the box is no takeover
        opens = 200;   // before there is a task: nothing is asked until the words are sent
        Play([Slow(Click("A")), Slow(Click("B")), Fast(Done)], [(0, say), (0.05, Msg("input", ("focused", true), ("text", false))), (0.8, Msg("input", ("focused", false), ("text", true))), (1.2, Say("改成 B"))]);
        Same(["A", "B"], desk.Ex[0].Clicks);
        StringAssert.Contains(model.Seen(0), "改成 B");
    }

    [TestMethod] public void WaitsAreShown() {
        JsonObject wait = new() { ["do"] = "wait", ["until"] = "change" };
        foreach (var (end, told) in ((string, string)[])[("met", "等到了，在想下一步"), ("timeout", "在想下一步")]) {
            made = ex => ex.Waiting = (_, _) => Task.FromResult(new Waited(end == "met", "说明", end));
            Play([Slow(wait), Slow(Click("A"), delay: 0.2), Fast(Done)], [(0, say)]);
            Same(["等 Excel 画面变化", told, "点击“A”"], States.Select(s => S(s["action"])).SkipWhile(a => !a.EndsWith("画面变化")).Distinct().Take(3));
            CollectionAssert.Contains(Items, "step:等 Excel 画面变化");
        }
        made = ex => ex.Waiting = (x, _) => {
            foreach (bool on in (bool[])[true, false, true]) x.Noticed!(on);
            return Task.FromResult(new Waited(true, "说明", "met"));
        };
        Play([Slow(wait), Slow(Click("A"), delay: 0.2), Fast(Done)], [(0, say)]);
        Same(["等 Excel 画面变化", "看到变化了，等它停下来", "等 Excel 画面变化", "看到变化了，等它停下来", "等到了，在想下一步"],
            Runs(States.Select(s => S(s["action"]))).SkipWhile(a => !a.EndsWith("画面变化")).Take(5));
    }

    [TestMethod] public void Takeover() {
        Play([Slow(Click("A")), Fast(Click("C"), 0.6), Slow(Click("B")), Fast(Done)], [(0, say), (0.4, () => {
            desk.Ex[0].Extra = "用户改了";
            desk.Session!.Grab("单击");
        }), (1.6, Msg("resume"))]);
        Same(["touched", "changed", "A,B"], [Whys[0], Whys[^1], string.Join(",", desk.Ex[0].Clicks)]);
        Play([Slow(Click("A")), Fast(Click("B"), 0.4), Fast(Done)], [(0, say), (0.4, () => {
            desk.Ex[0].Gone = true;
            desk.Session!.Grab();
        }), (1.2, Msg("resume"))]);
        Assert.AreEqual("""{"why": "away", "app": "Excel"}""", S(States.Last(s => s["pause"] is JsonObject)["pause"]));
        Same(["A,B", "working", "paused", "working", "paused", "working", "done"], [string.Join(",", desk.Ex[0].Clicks), .. Phases]);
    }

    [TestMethod] public void UsageGoesToTheConversationTheTaskBeganIn() {
        Play([Slow(Click("A")), Fast(Done), Slow(Click("B")), Fast(Done)], [(0, Msg("conversation", ("id", "k1"), ("items", new JsonArray()))), (0.05, say), ("done", () => {
            host.Handle(Msg("conversation", ("id", "k2"), ("items", new JsonArray())));
            model.Note(new() { ["input"] = null });
            host.Handle(Say("继续"));
        })]);
        Same(["k1", "k1", "k1", "k2", "k2"], Of("usage.record").Select(m => S(m["record"]!["conversation"])));
        Assert.AreEqual(2, Of("usage.record").Select(m => S(m["record"]!["task"])).Distinct().Count());
    }

    [TestMethod] public void OurWindowsOutOfTheWay() {
        // Asked of the interface, answered by it, and told once the mouse is done; after a hover only later.
        var all = new List<Task<bool>>();
        Action Way(bool stay) => () => {
            var way = desk.Ex[0].Ui.Way([new(1, 2)]);
            all.Add(way);
            host.Loop.Soon(() => host.Loop.Soon(() => {
                host.Handle(Msg("way.clear", ("id", S(Of("way").Last()["id"])), ("ok", true)));
                desk.Ex[0].Ui.Back(way, stay);
            }));
        };
        Play([Slow(Click("A"), delay: 1.5), Fast(Done)], [(0, say), (0.1, () => { host.StayS = 0.4; }), (0.3, Way(false)), (0.5, () => Assert.AreEqual(1, Of("way.done").Count())), (0.6, Way(true)),
            (0.8, () => Assert.AreEqual(1, Of("way.done").Count())), (1.2, () => Assert.AreEqual(2, Of("way.done").Count())), (1.25, Msg("way.clear", ("id", "w0"), ("ok", true)))]);
        Assert.IsTrue(all.TrueForAll(w => w.Result));
        Same([.. Of("way").Select(m => S(m["id"])), "w0"], Of("way.done").Select(m => S(m["id"])));   // the last came too late
        Assert.AreEqual("[[1, 2]]", S(Of("way").First()["path"]));
    }

    [TestMethod] public void WhatWasSentNeverChanges() {
        var kept = new List<(JsonObject, string)>();
        Play([Slow(Click("发送"), Told("好", "A")), Slow(Click("B")), Fast(Done)], [(0, say), (0.02, () => kept.AddRange(sent.Select(m => (m, PyJson.Write(m))))),
            (0.4, () => kept.AddRange(sent.Select(m => (m, PyJson.Write(m))))), (0.5, Say("然后点 B")), (0.7, Answers(true))]);
        Assert.IsTrue(kept.Count > 5 && kept.TrueForAll(k => PyJson.Write(k.Item1) == k.Item2));
    }
}
