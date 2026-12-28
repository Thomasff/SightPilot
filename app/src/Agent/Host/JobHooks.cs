using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What a job's tools need of the interface, see Ui: jobs.Asking. Its confirmations do not end with the main task.</summary>
sealed class Asking(Host host, JobHooks hooks, Worker worker) : IAsk {
    /// <summary>Blocks the thread of a tool until the user answered, or the job ended.</summary>
    public Answer Allow(string kind, string title, string about, string? detail = null, string? also = null, string? yes = null) => Allow(new(kind, title, about, detail, also, yes));

    public Answer AllowCommand(string command, string cwd, string why = "") => Allow(Host.CommandCard(command, cwd, why));

    public Answer AllowCommand(string command, string cwd, string why, string? setting, string does = "") => Allow(Host.CommandCard(command, cwd, why, does) with { Setting = setting });

    Answer Allow(Card card) {
        var answer = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Loop.Soon(() => hooks.Wonder(worker, card, answer));
        return answer.Task.GetAwaiter().GetResult();
    }

    public void Checking(bool on) { }
}

/// <summary>What a crew needs, see Crew: jobs.Hooks. One per conversation.</summary>
sealed class JobHooks(Host host, Jobs jobs, string conversation) : IHooks {
    /// <summary>By the job's id.</summary>
    internal readonly Dictionary<string, Toolkit> Kits = [];
    /// <summary>Tokens since the user last spoke, while no main task counts them.</summary>
    internal long Spent;
    internal Func<string> Rules = () => "";

    public IModel? Model() => host.Connect(host.Setup, r => host.Send(new() {
        ["type"] = "usage.record", ["record"] = HostText.With(r, ("task", null), ("conversation", conversation)),
    }));

    public int? Context() => (int?)HostText.Number((host.Setup["model"] as JsonObject)?["context"]);

    /// <summary>Under which its changes are kept: one per piece of work, up to its result.</summary>
    internal static string Turn(Worker worker) => $"{worker.Id}.{worker.At}";

    public IKit Toolkit(Worker worker) {
        var ui = new Asking(host, this, worker);
        var tools = jobs.Tools(conversation, ui, worker.Id);
        if (Kits.TryGetValue(worker.Id, out var kit)) tools.Seen = kit.Tools!.Seen;   // what it read stays known; the folders the user trusts may have changed
        tools.Turn = Turn(worker);
        tools.May = () => !worker.Unheard() && !worker.Cut;
        return Kits[worker.Id] = new(worker.Id, tools, jobs.Shell(conversation, tools), ui, jobs.Personal(), () => Rules(), jobs.Skills());
    }

    /// <summary>A job's tool asks the user.</summary>
    internal void Wonder(Worker worker, Card what, TaskCompletionSource<Answer> answer) {
        if (!jobs.Crews.TryGetValue(conversation, out var crew) || !crew.Live().Contains(worker)) {
            answer.SetResult(Answer.No);
            return;
        }
        string by = Lang.Of($"后台：{worker.Title}", $"Background job: {worker.Title}");
        host.Wonder(null, Host.CardOf(what with { About = what.About != "" ? $"{what.About}\n{by}" : by }), answer, (conversation, worker.Id));
    }

    public void Changed(Crew crew) => jobs.Changed(conversation, crew);

    public void Message(Crew crew, Message m) => jobs.Message(conversation, m);

    public bool Spend(Crew crew, JsonObject? usage) {
        long n = (long)((HostText.Number(usage?["prompt_tokens"]) ?? 0) + (HostText.Number(usage?["completion_tokens"]) ?? 0));
        if (host.Session is { } s && host.Conversation == conversation) Spent = s.Spent += n;   // one limit for the instruction and what it started
        else Spent += n;
        return Spent >= (host.Pace?.MaxTokens ?? Session.MaxTokens);
    }

    public string About() => jobs.About();

    public string Here() => jobs.Here(conversation);

    public string Wishes() => jobs.Wishes(Rules());

    public void Trail(Worker worker, JsonObject entry) => jobs.Trail(conversation, worker.Id, entry);
}
