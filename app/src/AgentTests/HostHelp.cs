using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>HostTest of test_host.py without its tests: a host with a scripted model and a stand-in for the desktop, which gets the
/// user's messages at their times. What Python patches is here a field to set before Play(), or a class to derive from.</summary>
public abstract class HostPlay {
    // ---------- what the model says ----------

    protected const string DONE = """{"do":"done"}""";
    protected static JsonObject SAY => Say("做事");

    /// <summary>A reply of the slow layer.</summary>
    protected static string Slow(JsonNode? act = null, JsonNode? mark = null, params string[]? plan) => PyJson.Write(SlowOf(act, mark, plan));

    protected static JsonObject SlowOf(JsonNode? act = null, JsonNode? mark = null, params string[]? plan) => new() {
        ["intent"] = "目标", ["done_when"] = "完成",
        ["plan"] = new JsonArray([.. (plan is null or [] ? ["第一步", "第二步"] : plan == NoPlan ? [] : plan).Select(p => JsonValue.Create(p))]), ["act"] = act, ["mark"] = mark,
    };

    /// <summary>For plan=(): without a plan it is the usual one.</summary>
    protected static readonly string[] NoPlan = ["-"];

    protected static JsonObject Obj(params (string Key, JsonNode? Value)[] fields) {
        var o = new JsonObject();
        foreach (var (key, value) in fields) o[key] = value;
        return o;
    }

    protected static JsonObject Do(string verb, params (string Key, JsonNode? Value)[] more) => Obj([("do", verb), .. more]);
    protected static JsonObject Click(string target) => Do("click", ("target", target));

    // ---------- what the interface says ----------

    protected static JsonObject Msg(string type, params (string Key, JsonNode? Value)[] more) => Obj([("type", type), .. more]);
    protected static JsonObject Say(string text) => Msg("say", ("text", text));
    /// <summary>The caret is in the input box, and there is something in it.</summary>
    protected static JsonObject Box(bool focused, bool text = false) => Msg("input", ("focused", focused), ("text", text));
    protected static JsonObject Conversation(string id) => Msg("conversation", ("id", id), ("items", new JsonArray()));

    /// <summary>A message or something else at a time in seconds, or shortly after a phase is first shown, or once something is so.</summary>
    protected sealed record Timed(double? Time, string? Phase, Action<Host> Act, Func<bool>? Once = null);

    protected static Timed At(double time, JsonObject m) => new(time, null, h => h.Handle(m));
    protected static Timed At(double time, Action act) => new(time, null, _ => act());
    protected static Timed At(string phase, JsonObject m) => new(null, phase, h => h.Handle(m));
    protected static Timed At(string phase, Action act) => new(null, phase, _ => act());
    /// <summary>For what takes a program its time: once so(), and after this many seconds more.</summary>
    protected static Timed Once(Func<bool> so, Action act, double after = 0) => new(after, null, _ => act(), so);
    protected static Timed Once(Func<bool> so, JsonObject m, double after = 0) => new(after, null, h => h.Handle(m), so);

    // ---------- stand-ins ----------

    /// <summary>Clicks change the view. "发送" asks the user first, on a worker thread as the real one does.</summary>
    protected class Ex(IUi ui) : TaskExecutor {
        public IUi Ui => ui;
        public List<string?> Clicks { get; } = [];
        public string Extra = "";

        public override string ActionsDoc => "";
        public override nint Hwnd => 7;
        public override string Name(nint h) => "预算.xlsx - Excel";
        public override string App(nint h) => "excel";

        public override Task<string> View() => Task.FromResult($"界面 [{string.Join(", ", Clicks.Select(c => c is null ? "None" : $"'{c}'"))}] {Extra}");

        public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            string? t = HostText.String(a["target"]);
            if (t == "发送" && await Task.Run(() => ui.Allow("action", "点击“发送”？", "邮件")) == Answer.No) return new(false, "已拦截：用户没有同意点击“发送”");
            if (t == "崩") throw new InvalidOperationException("x");
            if (t == "慢") await Task.Delay(500);
            Clicks.Add(t);
            return new(true, "已点击");
        }

        public override Task<string?> Mark(JsonObject m) {
            m = m.DeepClone().AsObject();
            m["placed"] = Replies.Truthy(m["target"]) ? "box" : "text";
            Marks.Add(m);
            return Task.FromResult<string?>(null);
        }
    }

    protected class Desk : IDesktop {
        /// <summary>Makes the executor of a task.</summary>
        public Func<IUi, TaskExecutor> Make = ui => new Ex(ui);
        /// <summary>How long that takes, in seconds.</summary>
        public double OpenS = 0.02;
        public readonly List<TaskExecutor> All = [];
        public List<Ex> Ex => [.. All.OfType<Ex>()];
        public readonly List<string> Log = [];
        public Session? Session;

        public virtual string App(nint h) => h switch { 1 => "weixin", 2 => "excel", _ => throw new KeyNotFoundException() };

        public virtual async Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model) {
            if (OpenS > 0) await Task.Delay(TimeSpan.FromSeconds(OpenS));
            All.Add(Make(ui));
            return All[^1];
        }

        public virtual void Watch(Session session, TaskExecutor ex, Func<bool> asking) => Session = session;
        public void Unwatch() => Log.Add("unwatch");
        public void Halt() => Log.Add("halt");
        public void Free() => Log.Add("free");
        /// <summary>Makes no sound.</summary>
        public void Chime() => Log.Add("chime");
        public virtual double? Touched() => null;
    }

    /// <summary>What the model says next, and how many seconds it takes.</summary>
    protected readonly record struct Line(string Raw, double Delay = 0.02) {
        public static implicit operator Line(string raw) => new(raw);
        public static implicit operator Line((string Raw, double Delay) x) => new(x.Raw, x.Delay);
    }

    protected class Script(params Line[] replies) : IModel {
        public string Url => "x";
        public string Name => "x";
        public readonly List<Line> Replies = [.. replies];
        /// <summary>The messages of each request, as they were then.</summary>
        public readonly List<List<JsonObject>> Asked = [];
        /// <summary>Whoever connected last hears of the requests.</summary>
        public Action<JsonObject> Note = _ => { };

        protected static List<JsonObject> Copy(IReadOnlyList<JsonObject> messages) => [.. messages.Select(m => m.DeepClone().AsObject())];

        public virtual async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            Asked.Add(Copy(messages));
            var (raw, delay) = Next(Replies);
            await Task.Delay(TimeSpan.FromSeconds(delay), cancel);
            Note(Usage());
            return raw.StartsWith("http-", StringComparison.Ordinal) || raw.StartsWith("network", StringComparison.Ordinal) ? new("", raw) : new(raw);
        }

        public virtual Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) =>
            throw new NotSupportedException();

        protected static JsonObject Usage() => Obj(("at", 1), ("input", 100), ("cached", 60), ("output", 20), ("ms", 300), ("firstMs", 100));

        /// <summary>list.pop(0)</summary>
        protected static T Next<T>(List<T> list) {
            if (list.Count == 0) throw new InvalidOperationException("the script is at its end");
            var first = list[0];
            list.RemoveAt(0);
            return first;
        }
    }

    /// <summary>The real one, but for the process that listens: that is never started.</summary>
    protected class StillMic(Host host) : Mic(host, []) {
        internal override void Serve() => (Waiting, Serving) = ([], new TaskCompletionSource().Task);
    }

    // ---------- to set before Play() ----------

    protected Desk desk = new();
    /// <summary>What test_host.py sets in core.py. A new one for each host: it may be changed.</summary>
    protected Pace pace = new() { SettleMs = 100, FirstMs = 100, PollMs = 20, QuietS = 0.2, RetryS = [0.02, 0.02] };
    protected Func<Host, Mic> makeMic = h => new StillMic(h);
    /// <summary>null: the script, whatever the settings.</summary>
    protected Connect? connect;

    // ---------- what came of it ----------

    protected List<JsonObject> sent = [];
    protected Script model = null!;
    protected Host host = null!;
    bool early;   // an answer waits for its question

    public TestContext TestContext { get; set; } = null!;

    /// <summary>What to change on the host before its first message.</summary>
    protected virtual void Prepare(Host h) { }

    /// <summary>Runs a host with user messages at their times until all is quiet, and returns it.</summary>
    protected Host Play(Script script, IEnumerable<Timed> timed, bool key = true, JsonObject? setup = null) {
        Timed[] all = [.. timed];
        (sent, model, early) = ([], script, false);
        desk.All.Clear();
        desk.Log.Clear();
        Loop.Run(async () => {
            var loop = Loop.Here;
            var waiting = all.Where(t => t.Phase is not null).ToDictionary(t => t.Phase!);
            int unmet = 0;
            Exception? wrong = null;
            void Act(Timed t) {
                try {
                    t.Act(host);
                } catch (Exception e) {   // the loop would only print it
                    wrong ??= e;
                }
            }
            async Task InOrder(IEnumerable<Timed> due) {   // a timer for each would not keep the order of those at the same time
                double zero = Clock.Now;
                foreach (var t in due) {
                    if (zero + t.Time!.Value - Clock.Now is > 0 and var left) await Task.Delay(TimeSpan.FromSeconds(left));
                    Act(t);
                    await Task.Yield();   // what it set going comes first
                }
            }
            async Task Await(Timed t) {
                double end = Clock.Now + 40;
                while (!t.Once!() && Clock.Now < end) await Task.Delay(20);
                if (Clock.Now < end) {
                    await Task.Delay(TimeSpan.FromSeconds(t.Time!.Value));
                    Act(t);
                } else {
                    wrong ??= new TimeoutException("what was waited for did not happen");
                }
                unmet--;
            }
            Host h = null!;
            void Send(JsonObject m) {
                sent.Add(m);
                if (Type(m) == "status" && waiting.Remove(Phase(m), out var more)) loop.Later(0.05, () => Act(more));
            }
            host = h = new Host(Send, desk, connect ?? ((_, note) => {
                script.Note = note;
                return key ? script : null;
            }), makeMic) { Pace = pace, IdleS = 0.2 };
            Prepare(h);
            var first = Msg("setup", ("notify", Obj(("done", true), ("needed", true))));
            foreach (var (name, value) in setup ?? []) first[name] = value?.DeepClone();
            h.Handle(first);
            foreach (var t in all.Where(t => t.Once is not null)) {
                unmet++;
                _ = Await(t);
            }
            await InOrder(all.Where(t => t.Once is null && t.Time is not null).OrderBy(t => t.Time));
            await Task.Delay(100);
            for (double end = Clock.Now + 10; wrong is null && (h.Busy() || h.Running.Count > 0 || waiting.Count > 0 || unmet > 0 || early); await Task.Delay(50))
                if (unmet > 0) end = Clock.Now + 10;
                else if (Clock.Now > end) Assert.Fail($"still busy: {PyJson.Write(h.Status)}");
            if (wrong is not null) throw new AssertFailedException(wrong.ToString());
        });
        host.Parser.Close();
        return host;
    }

    protected static string Type(JsonObject m) => m["type"]!.GetValue<string>();
    static string Phase(JsonObject m) => m["status"]!["phase"]!.GetValue<string>();

    protected List<JsonObject> Of(string type) => [.. sent.Where(m => Type(m) == type)];

    protected List<JsonObject> States() => [.. Of("status").Select(m => m["status"]!.AsObject())];
    protected List<string> Phases() => Changes(Of("status").Select(Phase));
    /// <summary>The action of each status, null for none.</summary>
    protected List<string?> Actions() => [.. States().Select(s => HostText.String(s["action"]))];
    /// <summary>The pause of each status that has one.</summary>
    protected List<JsonObject> Pauses() => [.. States().Select(s => s["pause"]).OfType<JsonObject>()];
    /// <summary>What was open each time the confirmations were sent.</summary>
    protected List<List<JsonObject>> Confirms() => [.. Of("confirms").Select(m => m["confirms"]!.AsArray().Select(c => c!.AsObject()).ToList())];

    /// <summary>Without what is the same as the one before it.</summary>
    protected static List<T> Changes<T>(IEnumerable<T> all) {
        var kept = new List<T>();
        foreach (var x in all)
            if (kept.Count == 0 || !Equals(kept[^1], x)) kept.Add(x);
        return kept;
    }

    /// <summary>The entries told, in whichever conversation.</summary>
    protected List<(string Kind, string? Text)> Items() => [.. Of("item").Select(m => (m["item"]!["kind"]!.GetValue<string>(), HostText.String(m["item"]!["text"])))];

    /// <summary>Answers the confirmation that is open, or the next one: on a busy computer it may not be there yet.</summary>
    protected Action Yes(bool yes = true, bool also = false) => () => {
        var open = Of("confirms").LastOrDefault()?["confirms"]!.AsArray();
        early = open is not { Count: > 0 };
        if (early) {
            Loop.Here.Later(0.05, Yes(yes, also));
            return;
        }
        var m = Msg("confirm", ("id", open![0]!["id"]!.DeepClone()), ("yes", yes));
        if (also) m["also"] = true;
        host.Handle(m);
    };

    // ---------- to compare ----------

    /// <summary>As str() of a list of messages, to look for something in it.</summary>
    protected static string Str(IEnumerable<JsonObject> messages) => string.Join('\n', messages.Select(m => PyJson.Write(m)));

    protected static string? S(JsonNode? o) => HostText.String(o);

    protected static string Content(JsonObject message) => message["content"]!.GetValue<string>();

    protected static void Has(string part, string text) => Assert.IsTrue(text.Contains(part, StringComparison.Ordinal), $"no “{part}” in: {text}");
    protected static void Lacks(string part, string text) => Assert.IsFalse(text.Contains(part, StringComparison.Ordinal), $"“{part}” in: {text}");

    protected static void Same<T>(IEnumerable<T> wanted, IEnumerable<T> got) {
        T[] a = [.. wanted], b = [.. got];
        Assert.IsTrue(a.SequenceEqual(b), $"wanted [{string.Join(", ", a)}], got [{string.Join(", ", b)}]");
    }

    protected static void SameJson(JsonNode? wanted, JsonNode? got) => Assert.AreEqual(PyJson.Write(wanted), PyJson.Write(got));
}
