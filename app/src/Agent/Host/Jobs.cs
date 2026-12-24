#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>The work in the background as the host sees it: jobs.Jobs. All on the loop but for what says otherwise.</summary>
public sealed class Jobs(Host host) {
    /// <summary>The core is ending: what stops now is no stop of the user's.</summary>
    public bool Closed { get; set; }
    /// <summary>The jobs as last sent.</summary>
    public JsonArray Shown => throw new NotImplementedException();

    public Skills? Skills() => throw new NotImplementedException();
    public IReadOnlyList<string> Personal() => throw new NotImplementedException();
    public Tools Tools(string? conversation, IAsk ui, string who = "") => throw new NotImplementedException();
    public Shell Shell(string? conversation, Tools tools) => throw new NotImplementedException();
    /// <summary>null where the conversation has no id.</summary>
    public Crew? Crew(string? conversation) => throw new NotImplementedException();
    /// <summary>The one of the open conversation, if there is any.</summary>
    public Crew? Here() => throw new NotImplementedException();
    /// <summary>jobs.hooks[conversation].rules = ...</summary>
    public void RulesFrom(string conversation, Func<string> rules) => throw new NotImplementedException();
    public void Sweep() => throw new NotImplementedException();
    public void Distrust(IReadOnlyList<string> folders) => throw new NotImplementedException();
    public void Opened() => throw new NotImplementedException();
    public bool FindLeft(string? conversation) => throw new NotImplementedException();
    public Left? TakeLeft() => throw new NotImplementedException();
    public void Hold(bool on) => throw new NotImplementedException();
    public void Spoke(string? conversation = null) => throw new NotImplementedException();
    public void Stop() => throw new NotImplementedException();
    public void Ended() => throw new NotImplementedException();
    public void Offer(bool on) => throw new NotImplementedException();
    public void Handle(string kind, JsonObject m) => throw new NotImplementedException();
    /// <summary>What was changed in a turn, for the entry about it.</summary>
    public JsonArray Files(string? conversation, string turn, string by = "") => throw new NotImplementedException();
    public Task Noted(Run run) => throw new NotImplementedException();
    public Task Close() => throw new NotImplementedException();
}
