using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>A clock that jumps to the next timer whenever there is nothing else to do: waits cost no time, and what happens
/// at which moment is the same on a busy computer. For Pace.Now and Pace.Sleep.</summary>
sealed class FakeTime {
    readonly PriorityQueue<TaskCompletionSource, (double At, int N)> timers = new();
    double now = 100000;
    int n;
    /// <summary>Turns of the loop since anybody began to wait.</summary>
    int quiet;

    public double Now => now;

    public Task Sleep(double s) {
        var timer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        timers.Enqueue(timer, (now + Math.Max(0, s), n++));
        quiet = 0;
        return timer.Task;
    }

    /// <summary>call_later</summary>
    public async void Later(double s, Action act) {
        await Sleep(s);
        act();
    }

    /// <summary>To the next timer. For tests that run on the real clock.</summary>
    public void Pass() {
        if (!timers.TryDequeue(out var timer, out var due)) return;
        now = Math.Max(now, due.At);
        timer.SetResult();
    }

    /// <summary>asyncio.run(asyncio.wait_for(main(), limit)). Everything main starts has to wait by this clock only.</summary>
    public T Run<T>(Func<Task<T>> main, double limit = 1000) {
        T? got = default;
        double end = now + limit;
        Loop.Run(async () => {
            var task = main();
            while (true) {
                // First everything that is ready, and what that makes ready in turn.
                for (quiet = 0; quiet < 30 && !task.IsCompleted; quiet++) {
                    now += 1e-6;   // or a wait for the tiniest rest of a second would never end
                    await Task.Yield();
                }
                if (task.IsCompleted) break;
                if (!timers.TryDequeue(out var timer, out var due)) throw new TimeoutException("waits for something that never comes");
                now = Math.Max(now, due.At);
                if (now > end) throw new TimeoutException($"not over after {limit} s");
                timer.SetResult();
            }
            got = await task;
        });
        return got!;
    }
}

/// <summary>What most sessions here act through. The view tells how much was done.</summary>
class FakeEx(FakeTime time) : Executor {
    protected readonly FakeTime Time = time;
    /// <summary>Targets of clicks that find nothing, that need the user's permission, and that the user said no to.</summary>
    public HashSet<string> Fail = [], Block = [], Deny = [];
    public List<string> Done = [];
    public List<JsonObject> Marks = [];
    public List<int> Folded = [];
    public Func<string> Window = () => "";
    public string Going = "";

    public override string ActionsDoc => """{"do":"click","target":"名称"}""";
    public override Task<string> View() => Task.FromResult($"界面 {Done.Count}");

    public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
        await Time.Sleep(0.01);
        string? target = (string?)a["target"];
        if (target is not null) {
            if (Fail.Contains(target)) return new(false, "没有唯一的可点击项");
            if (Block.Contains(target)) return new(false, "已拦截：需用户明确要求");
            if (Deny.Contains(target)) return new(false, $"已拦截：用户没有同意点击“{target}”");
        }
        Done.Add(string.IsNullOrEmpty(target) ? (string)a["do"]! : target);
        return new(true, "已点击");
    }

    public override Task<string?> Mark(JsonObject m) {
        Marks.Add((JsonObject)m.DeepClone());
        return Task.FromResult<string?>(null);
    }

    public override string Where() => Window();
    public override string UnderWay() => Going;
    public override void Fold(int picture) => Folded.Add(picture);
}

/// <summary>Takes lists. PopupAfter: a new window comes up after this many actions.</summary>
class ListEx(FakeTime time) : FakeEx(time) {
    public int? PopupAfter;
    public List<string> Begun = [];
    public int Ended;
    /// <summary>The check of every action, null for none.</summary>
    public List<string?> Checks = [];

    public override IReadOnlySet<string>? BatchVerbs { get; } = new HashSet<string> { "click", "click_at" };

    public override Task Begin(IReadOnlyList<JsonObject> steps) {
        Begun.Add(string.Join(' ', steps.Select(a => (string?)a["do"])));
        return Task.CompletedTask;
    }

    public override void Finish() => Ended++;
    public override Task<string?> Intruder() => Task.FromResult(Done.Count == PopupAfter ? "弹出了新窗口“保存”" : null);

    public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
        Checks.Add(a["check"] is { } check ? PyJson.Write(check) : null);
        return base.Act(a, words);
    }
}

/// <summary>Waits on a condition for Waits seconds or until cut, then ends as told.</summary>
class WaitEx(FakeTime time) : ListEx(time) {
    public double Waits = 0.2;
    public string? End = "met";
    public bool Drift;

    public override bool HasWaits => true;

    public override async Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) {
        double till = Time.Now + Waits;
        while (Time.Now < till) {
            if (stopped()) return new(true, "没等到", "stopped");
            await Time.Sleep(0.01);
        }
        return End is null ? new(false, "动作格式不对", null) : new(true, "结果", End);
    }

    public override Task<bool> Drifted() {
        bool drift = Drift;
        Drift = false;
        return Task.FromResult(drift);
    }
}

/// <summary>A view the user can change by hand (Extra), which takes a while to look at (Delay).</summary>
class UserEx(FakeTime time) : FakeEx(time) {
    public string Extra = "";
    public double Delay;

    public override async Task<string> View() {
        if (Delay > 0) await Time.Sleep(Delay);
        return await base.View() + Extra;
    }
}

/// <summary>Scripted replies in call order, each with the seconds it takes. Records which layer each call was.</summary>
sealed class Scripted(FakeTime time, IEnumerable<(string Raw, double Delay)> script) {
    readonly Queue<(string Raw, double Delay)> script = new(script);
    public readonly List<string> Layers = [];
    public readonly List<IReadOnlyList<JsonObject>> Requests = [];
    /// <summary>How it was told to think.</summary>
    public readonly List<string> Thinks = [];

    public async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, CancellationToken cancel = default) {
        Layers.Add(SessionTests.Content(messages[^1]).StartsWith("【慢层】") ? "slow" : "fast");
        Requests.Add(messages);
        Thinks.Add(think);
        var (raw, delay) = script.Dequeue();
        sink?.Invoke(raw[..(raw.Length / 2)]);   // the first half at once
        await time.Sleep(delay);
        cancel.ThrowIfCancellationRequested();
        return new(raw);
    }

    /// <summary>The last message of a request: why it was asked.</summary>
    public string Tail(int n) => SessionTests.Content(Requests[n][^1]);

    public string Text(int n, int last = int.MaxValue) => string.Join('\n', Requests[n].TakeLast(last).Select(SessionTests.Content));

    public static implicit operator AskModel(Scripted m) => m.Ask;
}

/// <summary>What the tests of Session share. Every test has its own clock and paces.</summary>
public abstract class SessionTests {
    internal const string Over = """{"do":"done"}""";
    internal readonly FakeTime Time = new();
    /// <summary>The scripted timings assume that an unchanged view settles in about 0.3 s.</summary>
    internal readonly Pace Pace;

    protected SessionTests() => Pace = new() { SettleMs = 300, FirstMs = 300, PollMs = 100, Now = () => Time.Now, Sleep = Time.Sleep };

    internal Session New(string goal, Executor ex, AskModel model, SessionOptions options) => new(goal, ex, model, options, Pace);
    internal Session New(Executor ex, AskModel model, double idle = 0.05, bool listen = false, bool patient = false, bool voice = false) =>
        New("做事", ex, model, new() { IdleS = idle, Listen = listen, Patient = patient, Voice = voice });
    /// <summary>One that is not run.</summary>
    internal Session Still(Executor ex, string goal = "做事", string views = "append", IReadOnlyList<string>? past = null) =>
        New(goal, ex, (_, _, _, _) => throw new NotSupportedException(), new() { Views = views, Past = past ?? [] });

    internal Scripted Model(params (string Raw, double Delay)[] script) => new(Time, script);

    /// <summary>Runs a session while doing each thing after so many seconds.</summary>
    internal string Drive(Session s, params (double At, Action Do)[] timed) => Time.Run(() => {
        foreach (var (at, act) in timed) Time.Later(at, act);
        return s.Run();
    });

    /// <summary>Runs a session while saying each text after so many seconds; null marks the start of speech.</summary>
    internal string Run(Session s, params (double At, string? Text)[] timed) =>
        Drive(s, [.. timed.Select(x => (x.At, (Action)(x.Text is null ? s.Hear : () => s.Say(x.Text))))]);

    internal static string Slow(JsonNode? act = null, JsonNode? mark = null, string[]? plan = null) => PyJson.Write(new JsonObject {
        ["intent"] = "目标", ["done_when"] = "完成", ["plan"] = new JsonArray([.. plan ?? ["步骤"]]), ["act"] = act?.DeepClone(), ["mark"] = mark?.DeepClone(),
    });

    internal static JsonObject Click(string target) => new() { ["do"] = "click", ["target"] = target };
    internal static JsonArray List(params JsonNode[] steps) => new([.. steps.Select(a => a.DeepClone())]);
    internal static JsonObject Obj(string json) => (JsonObject)PyJson.Parse(json)!;
    internal static JsonObject Says(string text) => new() { ["text"] = text };
    internal static string Json(JsonNode? o) => PyJson.Write(o);

    internal static string Content(JsonObject m) => (m["content"] is JsonArray parts ? parts[0]!["text"]! : m["content"]!).GetValue<string>();
    internal static string All(IEnumerable<JsonObject> messages) => string.Join('\n', messages.Select(Content));
    internal static List<string> Kinds(Session s) => s.Log.ConvertAll(e => (string)e["kind"]!);
    internal static IEnumerable<JsonObject> Of(Session s, string kind) => s.Log.Where(e => (string)e["kind"]! == kind);
    /// <summary>When something was first logged.</summary>
    internal static long At(Session s, string kind) => (long)Of(s, kind).First()["t"]!;

    /// <summary>The words of a list, with spaces between them.</summary>
    internal static void Same(string want, IEnumerable<string?> got, string? about = null) => Assert.AreEqual(want, string.Join(' ', got.Select(x => x ?? "-")), about);
    internal static void Has(string part, string text) => StringAssert.Contains(text, part);
    internal static void HasNot(string part, string text) => Assert.IsFalse(text.Contains(part), $"“{part}” is in {text}");
    internal static void Logged(string kind, Session s) => CollectionAssert.Contains(Kinds(s), kind);
    internal static void NotLogged(string kind, Session s) => CollectionAssert.DoesNotContain(Kinds(s), kind);
    internal static int Times(string kind, Session s) => Of(s, kind).Count();
}
