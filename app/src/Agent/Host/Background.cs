using System.Text.Json.Nodes;

namespace SightPilot.Agent.Host;

/// <summary>What the main agent has to do with its jobs: mail_since to wait_agent of executor.LiveEx, for whatever executor has a crew.</summary>
/// <param name="crew">null: there is no background.</param>
public sealed class Background(Crew? crew) {
    public Crew? Crew => crew;
    public double? MailSince => throw new NotImplementedException();
    public bool MailUrgent => throw new NotImplementedException();
    public string Mail() => throw new NotImplementedException();
    public Task<(bool Ok, string Note, string? Ident)> Agent(JsonNode? a, IReadOnlyList<string> words, IReadOnlyList<string> latest) => throw new NotImplementedException();
    public string? Awaited() => throw new NotImplementedException();
    public bool AtWork(string ident) => throw new NotImplementedException();
    public string Roster() => throw new NotImplementedException();
    public Task<Waited> WaitAgent(JsonObject a, Func<bool> stopped) => throw new NotImplementedException();
}
