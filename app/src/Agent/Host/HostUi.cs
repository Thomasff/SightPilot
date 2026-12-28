using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What one task's executor needs of the interface: host.Ui. Called on any thread. Once the task is over nothing is asked
/// or shown any more.</summary>
public sealed class Ui(Host host, Signal over) : IUi {
    readonly string? owner = host.Conversation;
    public PastNotes? Notes { get; } = host.Notes;
    string? action;   // what the checking of a command stands in for
    Shell? shell;

    /// <summary>Asks the user and waits for as long as they take.</summary>
    public Answer Allow(string kind, string title, string about, string? detail = null, string? also = null, string? yes = null) => Allow(new(kind, title, about, detail, also, yes));

    public Answer Allow(Card card) {
        var answer = new TaskCompletionSource<Answer>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Loop.Soon(() => host.Wonder(over, Host.CardOf(card), answer));
        return answer.Task.GetAwaiter().GetResult();
    }

    public Answer AllowCommand(string command, string cwd, string why = "") => Allow(Host.CommandCard(command, cwd, why));

    public Answer AllowCommand(string command, string cwd, string why, string? setting, string does = "") => Allow(Host.CommandCard(command, cwd, why, does) with { Setting = setting });

    public bool ReviewsMessages => host.ReviewsMessages;

    public void Checking(bool on) {
        if (on && host.Live(over)) {
            action = HostText.String(host.Status["action"]);
            host.Patch(("action", HostText.Checking));
        } else if (!on && !string.IsNullOrEmpty(action)) {
            string was = action;
            action = null;
            if (host.Live(over)) host.Patch(("action", was));
        }
    }

    /// <summary>See Shell. Its models' requests count for the task.</summary>
    public Shell Shell(Tools tools) {
        shell = host.Jobs.Shell(owner, tools);
        Renew();
        return shell;
    }

    /// <summary>Commands are reviewed by the models the settings name now.</summary>
    public void Renew() {
        if (shell is not null) shell.Reviewer.Asks = host.Reviewers(r => host.Note(HostText.With(r, [.. host.About.Select(p => (p.Key, p.Value))]), over));
    }

    public Tools Tools() => host.Jobs.Tools(owner, this);

    public Crew? Crew() => host.Jobs.Crew(owner);

    public string Skills() {
        var found = host.Jobs.Skills();
        string index = found is not null && !string.IsNullOrEmpty(owner) ? found.Index(Work.Skills.MainHead) : "";   // without a conversation there is no background
        return string.Join("\n\n", new[] { HostText.Keys(host.Setup), HostText.Models(host.Setup), index, found?.GuideIndex() ?? "" }.Where(x => x != ""));
    }

    /// <summary>What to tell of a window, see Skills.Guides. Asked anew each time: the user may have switched one off.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Guides(string app, string title) => host.Jobs.Skills()?.Guides(app, title) ?? [];

    public void Notice(string text) => Later(() => host.Patch(("notice", text)));

    public void Mark(Rect? rect, string text, IReadOnlyList<Rect>? many = null) => Later(() => {
        var (key, place) = HostText.Where(many is { Count: > 0 } ? many : [rect!.Value]);
        host.Draw(new() { ["text"] = HostText.Plain(text), [key] = place });
    });

    public void Unmark() => Later(() => host.Send(new() { ["type"] = "mark.clear" }));

    public void OpenPage(string tab, string? section) => Later(() => {
        var page = new JsonObject { ["tab"] = tab };
        if (section is not null) page["section"] = section;
        host.Send(new() { ["type"] = "panel", ["panel"] = new JsonObject { ["do"] = "open", ["page"] = page } });
    });

    /// <summary>Our own action must not make a mark go away as out of date. Let go of even once the task is over.</summary>
    public void HoldMarks(bool on) => host.Loop.Soon(() => {
        if (!on || host.Live(over)) host.Send(new() { ["type"] = "mark.hold", ["on"] = on });
    });

    public Task<bool> Way(IReadOnlyList<Spot> points) {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Loop.Soon(() => host.ClearWay(over, points, answer));
        return answer.Task;
    }

    public void Back(Task<bool> way, bool stay = false) => host.Loop.Soon(() => host.LeaveWay(way, stay));

    public Task<bool> Unseen() {
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Loop.Soon(() => host.AskWay(over, "way.shot", answer));
        return answer.Task;
    }

    public void Seen(Task<bool> way) => host.Loop.Soon(() => host.EndShot(way));

    void Later(Action act) => host.Loop.Soon(() => {
        if (host.Live(over)) act();
    });
}
