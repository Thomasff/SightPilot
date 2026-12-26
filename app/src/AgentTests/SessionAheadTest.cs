using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>A text is typed while the model still writes it: what is done of such a reply is done once, and always told.</summary>
[TestClass] public sealed class SessionAheadTest : SessionTests {
    /// <summary>Types what comes, a hundredth of a second a piece.</summary>
    internal class TypeEx(FakeTime time) : ListEx(time) {
        public readonly List<string> Texts = [];
        public readonly List<double> When = [];
        /// <summary>The app takes no more once this stands there.</summary>
        public string? Jams;
        public int Checks2;
        public override bool TypesAlong => true;
        public override IReadOnlySet<string>? BatchVerbs { get; } = new HashSet<string> { "click", "key", "type" };

        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            if ((string)a["do"]! != "type") return await base.Act(a, words);
            if (Writing is not { } w || w.Step != a) {
                Texts.Add((string)a["text"]!);
                When.Add(Time.Now);
                return new(true, "已输入");
            }
            int n = Texts.Count;
            Texts.Add("");
            When.Add(Time.Now);
            while (await w.More()) {
                Texts[n] = w.Text;
                if (Jams is not null && Texts[n].Contains(Jams)) return new(false, "焦点不在原来的输入框了");
                await Time.Sleep(0.01);
            }
            return await w.Rest() ? new(true, "已输入") : new(true, $"只输入到“{Texts[n]}”：{w.Why}");
        }

        public override Task<Acted> Checked(JsonObject a, Acted done) {
            if (!Replies.Truthy(a["check"])) return Task.FromResult(done);
            Checks2++;
            return Task.FromResult(done with { Note = done.Note + "。附图" });
        }
    }

    /// <summary>Replies that come a few characters at a time.</summary>
    sealed class Streams(FakeTime time, params (string Raw, string? Finish)[] script) {
        readonly Queue<(string Raw, string? Finish)> script = new(script);
        public readonly List<IReadOnlyList<JsonObject>> Requests = [];
        public int Cancelled;

        public async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, CancellationToken cancel = default) {
            Requests.Add(messages);
            var (raw, finish) = script.Dequeue();
            for (int i = 0; i < raw.Length; i += 5) {
                await time.Sleep(0.05);
                if (cancel.IsCancellationRequested) Cancelled++;
                cancel.ThrowIfCancellationRequested();
                sink?.Invoke(raw[i..Math.Min(i + 5, raw.Length)]);
            }
            return new(raw, finish ?? "stop");
        }

        public string Told(int n) => All(Requests[n]);
        public static implicit operator AskModel(Streams m) => m.Ask;
    }

    const string Long = "第一行文字第一行文字第一行文字第一行文字第二行文字第二行文字第二行文字第二行文字";
    static string Type(string text = Long, string after = "") => $$"""{"do":"type","text":"{{text}}"{{after}}}""";
    static (string, string?) R(string raw, string? finish = null) => (raw, finish);
    static (string, string?) S(string act) => (Slow(Obj(act)), null);
    Streams Of(params (string, string?)[] script) => new(Time, script);

    [TestMethod] public void ItIsTypedOnceWhileItIsWritten() {
        var ex = new TypeEx(Time);
        var m = Of(S(Type()), R(Over));
        Assert.AreEqual("done", Run(New(ex, m)));
        Same(Long, ex.Texts);
        Has("已输入", m.Told(1));
        Assert.AreEqual(1, m.Told(1).Split("已输入").Length - 1);
    }

    [TestMethod] public void ItBeginsBeforeTheReplyIsThere() {
        var ex = new TypeEx(Time);
        var s = New(ex, Of(S(Type()), R(Over)));
        double start = Time.Now;
        Run(s);
        long reply = Of(s, "act").Any() ? At(s, "reply") : 0;
        Assert.IsTrue(At(s, "written") > 0);
        Assert.IsTrue(At(s, "act") < reply, $"{At(s, "act")} {reply}");
        Has(Long, Json(Of(s, "written").Single()["act"]));
        Assert.IsTrue(ex.When[0] > start);
    }

    [TestMethod] public void TheStepsBeforeAndAfterItAreDoneOnceEach() {
        var ex = new TypeEx(Time);
        string act = $$"""[{"do":"click","target":"框"},{{Type("你好你好你好")}},{"do":"key","keys":"enter"}]""";
        var m = Of((Slow(PyJson.Parse(act)), null), R(Over));
        Run(New(ex, m));
        Same("框 key", ex.Done);
        Same("你好你好你好", ex.Texts);
        string told = m.Told(1);
        foreach (string step in (string[])["第 1 步", "第 2 步", "第 3 步"]) Has(step, told);
        Assert.AreEqual(2, ex.Begun.Count);   // what comes after the text is only known later
        Assert.AreEqual(2, ex.Ended);
    }

    [TestMethod] public void ACheckAfterTheTextIsStillMade() {
        foreach (bool listed in (bool[])[false, true]) {
            var ex = new TypeEx(Time);
            string one = Type("你好", ""","check":true""");
            var m = Of((Slow(PyJson.Parse(listed ? $"[{one}]" : one)), null), R(Over));
            Run(New(ex, m));
            Assert.AreEqual(1, ex.Checks2);
            Has("附图", m.Told(1));
        }
    }

    [TestMethod] public void WordsCutItShort() {
        var ex = new TypeEx(Time);
        var m = Of(S(Type()), S(Over), R(Over));
        var s = New(ex, m, listen: true);
        Run(s, (1, "换个说法"));
        Assert.AreEqual(1, ex.Texts.Count);
        Assert.IsTrue(ex.Texts[0].Length is > 0 && ex.Texts[0].Length < Long.Length, ex.Texts[0]);
        string told = m.Told(1);
        Has("只输入到“" + ex.Texts[0], told);
        Has("换个说法", told);
        Assert.AreEqual(1, m.Cancelled);
        Assert.IsTrue(Kinds(s).Contains("severed"));
    }

    [TestMethod] public void SpeakingAfterAllOfItIsThereLetsItEnd() {
        var ex = new TypeEx(Time);
        var s = New(ex, Of(S(Type("短句")), S(Over), R(Over)), listen: true);
        Run(s, (0.93, null), (3, "算了"));
        Same("短句", ex.Texts);
    }

    [TestMethod] public void TakingOverAndStoppingCutItShort() {
        var ex = new TypeEx(Time);
        var m = Of(S(Type()), S(Over), R(Over));
        var s = New(ex, m);
        Drive(s, (1, () => s.Grab("点击")), (8, s.GoOn));
        Assert.AreEqual(1, ex.Texts.Count);
        Assert.IsTrue(ex.Texts[0].Length < Long.Length);
        Has("只输入到“" + ex.Texts[0], m.Told(1));
        ex = new TypeEx(Time);
        m = Of(S(Type()));
        s = New(ex, m);
        Assert.AreEqual("stopped", Drive(s, (1, () => s.Stop())));
        Assert.AreEqual((1, 1), (m.Requests.Count, ex.Texts.Count));
    }

    [TestMethod] public void ABrokenReplyIsNotAskedForAgain() {
        string whole = Slow(Obj(Type())), half = whole[..(whole.IndexOf("第二行", StringComparison.Ordinal) + 3)];
        foreach (var (raw, finish) in ((string, string?)[])[(half, "network:incomplete"), (half, "length"), (half + "\n坏\u0001", "stop")]) {
            var ex = new TypeEx(Time);
            var m = Of((raw, finish), S(Over), R(Over));
            Run(New(ex, m));
            Assert.AreEqual(1, ex.Texts.Count, finish);
            StringAssert.StartsWith(Long, ex.Texts[0]);
            Has("只输入到“" + ex.Texts[0], m.Told(1));
            // What stands there as its reply is one that can be read.
            var last = m.Requests[1].Last(x => (string)x["role"]! == "assistant");
            Assert.IsNotNull(Replies.Parse(Content(last)), Content(last));
        }
    }

    [TestMethod] public void WhereItJamsTheRestIsNotWaitedFor() {
        var ex = new TypeEx(Time) { Jams = "第二行" };
        var m = Of(S(Type()), S(Over), R(Over));
        Run(New(ex, m));
        Assert.AreEqual((1, 1), (ex.Texts.Count, m.Cancelled));
        Has("焦点不在原来的输入框了", m.Told(1));
    }

    [TestMethod] public void AReportAtTheEndLeavesWhatWasTyped() {
        var ex = new TypeEx(Time);
        var m = Of(S("""{"do":"click","target":"甲"}"""), R(Type("你好你好", ""","report":"要想想" """)), S(Over), R(Over));
        Run(New(ex, m));
        Same("你好你好", ex.Texts);
        Has("已输入", m.Told(2));
        Has("只做了上面结果里的", m.Told(2) + All(m.Requests[2]));
    }

    [TestMethod] public void WhatMayNotBeDoneYetWaitsForTheWholeReply() {
        foreach (string raw in (string[])["""{"report":"要想想","do":"type","text":"你好"}""", """{"act":[{"do":"nonsense"},{"do":"type","text":"你好"}]}"""]) {
            var ex = new TypeEx(Time);
            Run(New(ex, Of(S("""{"do":"click","target":"甲"}"""), R(raw), S(Over), R(Over), R(Over))));
            Assert.AreEqual(0, ex.Texts.Count, raw);
        }
    }

    /// <summary>Words, touches, stops and errors at random moments: nothing is typed twice, and what was typed is told.</summary>
    [TestMethod] public void AtAnyMoment() {
        var wrong = new List<string>();
        int typed = 0;
        for (int seed = 0; seed < 400; seed++) {
            var r = new Random(seed);
            var time = new FakeTime();
            var pace = new Pace { SettleMs = 300, FirstMs = 300, PollMs = 50, Now = () => time.Now, Sleep = time.Sleep };
            var ex = new TypeEx(time);
            int n = 0;
            IReadOnlyList<JsonObject> last = [];
            async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink, CancellationToken cancel) {
                last = messages;
                bool slow = Content(messages[^1]).StartsWith("【慢层】", StringComparison.Ordinal);
                string text = $"[{n++}]" + string.Concat(Enumerable.Repeat("文字", r.Next(1, 12)));
                string one = Type(text, r.Next(4) == 0 ? ""","check":true""" : ""), act = r.Next(3) == 0 ? $$"""[{"do":"click","target":"T{{n}}"},{{one}},{"do":"key","keys":"enter"}]""" : one;
                string raw = n > 6 ? slow ? Slow(Obj(Over)) : Over : slow ? Slow(PyJson.Parse(act)) : act[0] == '[' ? $$"""{"act":{{act}}}""" : act;
                int till = r.Next(6) == 0 ? r.Next(raw.Length) : raw.Length;
                for (int i = 0; i < till; i += 4) {
                    await time.Sleep(0.02);
                    cancel.ThrowIfCancellationRequested();
                    sink?.Invoke(raw[i..Math.Min(i + 4, till)]);
                }
                return new(raw[..till], till < raw.Length ? "network:incomplete" : "stop");
            }
            var s = new Session("开始", ex, Ask, new() { Listen = r.Next(2) == 0, Patient = true }, pace);
            string? end = null;
            try {
                end = time.Run(async () => {
                    var run = s.Run();
                    for (int k = r.Next(5); k > 0; k--) {
                        await time.Sleep(r.NextDouble() * 4);
                        switch (r.Next(4)) {
                            case 0: s.Say("话" + k); break;
                            case 1:
                                s.Hear();
                                await time.Sleep(r.NextDouble());
                                s.Say("说" + k, true);
                                break;
                            case 2:
                                s.Grab("点击");
                                await time.Sleep(r.NextDouble() * 3);
                                s.GoOn();
                                break;
                            case 3:
                                s.Compose(true);
                                await time.Sleep(r.NextDouble());
                                s.Compose(false);
                                break;
                        }
                    }
                    for (int k = 0; k < 40 && !run.IsCompleted; k++) {
                        await time.Sleep(5);
                        if (s.Status is null) s.GoOn();
                        if (s.Status is null && k % 8 == 7) s.Retry();
                    }
                    s.Stop();
                    return await run;
                }, 2000);
            } catch (Exception e) {
                wrong.Add($"{seed}: {e.GetType().Name} {e.Message}");
                continue;
            }
            typed += ex.Texts.Count;
            var ids = ex.Texts.Where(x => x.Contains(']')).Select(x => x[..(x.IndexOf(']') + 1)]).ToList();
            if (ids.Distinct().Count() != ids.Count) wrong.Add($"{seed}: twice {string.Join(' ', ex.Texts)}");
            if (end == "stopped") continue;
            string told = All(last);
            foreach (string id in ids) if (!told.Contains(id)) wrong.Add($"{seed}: not told {id}");
        }
        Assert.IsTrue(typed > 800, $"{typed}");
        Assert.AreEqual("", string.Join('\n', wrong.Take(8)));
    }
}
