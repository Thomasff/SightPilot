using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What the main agent has to do with its jobs: mail_since to wait_agent of executor.LiveEx, for whatever executor has a crew.</summary>
/// <param name="crew">null: there is no background.</param>
public sealed class Background(Crew? crew) {
    const int PollMs = 50;

    /// <summary>Set to null once the task is over: a wait still under way takes no message with it then.</summary>
    public Crew? Crew {
        get => crew;
        set => crew = value;
    }

    /// <summary>Since when a message of a job waits to be told, or null.</summary>
    public double? MailSince => crew?.Since;

    /// <summary>Whether one of them needs something done, as opposed to only being known.</summary>
    public bool MailUrgent => crew is not null && crew.Waiting.Exists(m => m.Kind != "result" || !string.IsNullOrEmpty(m.Then));

    public string Mail() => crew is null ? "" : string.Join("\n\n", crew.Take());

    static string? Said(JsonNode? value) => value?.GetValueKind() == JsonValueKind.String ? PyText.Strip(value.GetValue<string>()) : null;

    /// <summary>The agent field of a slow reply. Ident: the job it went to.</summary>
    public Task<(bool Ok, string Note, string? Ident)> Agent(JsonNode? a, IReadOnlyList<string> words, IReadOnlyList<string> latest) =>
        Task.FromResult(Told(a as JsonObject, words, latest));

    (bool, string, string?) Told(JsonObject? a, IReadOnlyList<string> words, IReadOnlyList<string> latest) {
        string? Text(string key) => Said(a?[key]) is { Length: > 0 } text ? text : null;
        var (title, task, to, tell) = (Text("title"), Text("task"), Text("to"), Text("tell"));
        string? then = Said(a?["then"]);   // "": nothing any more
        var files = a is null ? null : Replies.Truthy(a["files"]) ? a["files"] as JsonArray : [];
        if (crew is null || files is null || files.Any(f => f?.GetValueKind() != JsonValueKind.String)) return (false, "agent 格式不对，没有送到", null);
        try {
            if (to is not null && a!["stop"]?.GetValueKind() == JsonValueKind.True) {
                crew.Stop(to);
                return (true, $"已叫停子 Agent {to}，它的上下文留着，以后还能接着做", to);
            }
            if (to is not null && tell is not null) {
                crew.Tell(to, tell, latest, then: then);
                return (true, $"已告诉子 Agent {to}", to);
            }
            if (task is not null && to is null) {
                var w = crew.Dispatch(task, [.. files.Select(f => f!.GetValue<string>())], Text("then"), words, title ?? "");
                return (true, $"已派出子 Agent {w.Id}：{w.Title}" + (w.State == "queued" ? "（前面还有一项在做，排在它后面）" : ""), w.Id);
            }
        } catch (ToolError e) {
            return (false, $"没有送到：{e.Message}", null);
        }
        return (false, "agent 格式不对，没有送到：派出写 task，补充写 to 和 tell，叫停写 to 和 stop", null);
    }

    /// <summary>The job under way after which there is something left to do, if any. Not one that waits for an answer itself.</summary>
    public string? Awaited() => crew?.Live().Find(w => !string.IsNullOrEmpty(w.Then) && w.State != "asking")?.Id;

    public bool AtWork(string ident) => crew is not null && crew.Live().Exists(w => w.Id == ident && w.State != "asking");

    public string Roster() => crew?.Roster() ?? "";

    /// <summary>As DeskEx.WaitUntil, for a job. stopped() is also true once there is a message.</summary>
    public async Task<Waited> WaitAgent(JsonObject a, Func<bool> stopped) {
        if (crew is null) return new(false, "这里没有子 Agent", null);
        Worker w;
        try {
            // Whatever else was written there is no job's id either.
            w = crew.Get(a["agent"] is { } ident ? ident.GetValueKind() == JsonValueKind.String ? ident.GetValue<string>() : PyJson.Write(ident) : "None");
        } catch (ToolError e) {
            return new(false, e.Message, null);
        }
        bool Idle() => w.State == "asking" || crew?.Live().Contains(w) == false;
        var news = w.Settled();
        bool was = MailSince is not null || Idle();
        while (!news.IsCompleted && !stopped()) await Task.WhenAny(news, Task.Delay(PollMs));
        if (Mail() is { Length: > 0 } text) return new(true, text, was ? "already" : "met");
        return Idle() ? new(true, w.Told(), was ? "already" : "met")   // it was told before
            : new(true, $"{w.Id} 还在做", "stopped");
    }
}
