using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentCheck;

/// <summary>The core for live.py, live_more.py and live_voice.py, held to the test windows: child() of live.py.
///   SightPilot.AgentCheck --live PID,PID... FOLDER
/// The windows of these processes may be operated, and calculators opened since. What the model was told last and what it answered
/// goes to FOLDER\calls.jsonl.</summary>
static class Live {
    public static int Run(string pids, string folder) {
        var allowed = pids.Split(',').Select(int.Parse).ToHashSet();
        var connect = Model.Connector();
        return Core.Run(() => {
            var halt = new Halt();
            var windows = new HeldWindows(halt, allowed);
            var apps = new HeldApps(windows);
            apps.Warm();
            return new RealDesktop(halt, windows, apps);
        }, (setup, note) => connect(setup, note) is { } model ? new Logged(model, Path.Combine(folder, "calls.jsonl")) : null);
    }
}

/// <summary>Only the test windows can be come at. The others are listed all the same.</summary>
class HeldWindows : Windows {
    const string Calc = "计算器";

    readonly IReadOnlySet<int> allowed;
    readonly HashSet<nint> before;

    public HeldWindows(Halt halt, IReadOnlySet<int> allowed) : base(halt) {
        this.allowed = allowed;
        before = [.. MainWindows(new HashSet<int>())];
    }

    bool Ours(nint h) => h != 0 && (allowed.Contains(PidOf(h)) || !before.Contains(h) && Title(h) == Calc);

    public sealed override Desk Window(Connection shared, nint h) => h == 0 || Ours(h) ? Open(shared, h) : throw new ToolError("这次测试不能操作这个窗口");

    protected virtual Desk Open(Connection shared, nint h) => base.Window(shared, h);

    public sealed override nint FrontWindow(IReadOnlySet<int> mine) => Front(mine) is var h && Ours(h) ? h : MainWindows(mine).Find(Ours);

    protected virtual nint Front(IReadOnlySet<int> mine) => base.FrontWindow(mine);
}

/// <summary>Nothing but calculators is started.</summary>
class HeldApps(Windows windows) : Apps(windows) {
    public sealed override void Start(string id) {
        if (!id.Contains("calculator", StringComparison.OrdinalIgnoreCase)) throw new IOException("not in this test");
        Launch(id);
    }

    protected virtual void Launch(string id) => base.Start(id);
}

sealed class Logged(IModel model, string file) : IModel {
    static readonly Encoding utf8 = Encoding.GetEncoding("utf-8", new EncoderReplacementFallback("?"), DecoderFallback.ExceptionFallback);

    readonly Lock turn = new();

    public string Url => model.Url;
    public string Name => model.Name;

    public async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
        var r = await model.Ask(messages, think, sink, purpose, cancel);
        string line = PyJson.Write(new JsonObject {
            ["think"] = think,
            ["last"] = new JsonArray([.. messages.TakeLast(2).Select(m => m["content"]).Where(c => c?.GetValueKind() == System.Text.Json.JsonValueKind.String).Select(c => c!.DeepClone())]),
            ["raw"] = r.Raw,
        });
        lock (turn) File.AppendAllBytes(file, utf8.GetBytes(line + "\r\n"));
        return r;
    }

    public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) =>
        model.Chat(messages, tools, maxTokens, purpose, think, cancel);
}
