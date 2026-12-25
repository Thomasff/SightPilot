using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Stands in for getting and installing a newer version: tells what the real one does, and changes nothing.
///   "dev.update" { is }   "offline" and "online"; "done": as after an update
/// </summary>
public sealed class FakeUpdate : IService {
    const long Total = 80_000_000, Speed = 12_000_000;   // bytes, and those a second
    const int TickMs = 500, CheckMs = 800, CountMs = 10_000, InstallMs = 3000;

    readonly Hub hub;
    string state = "none";
    string? problem;
    long got, until;
    bool offline, busy;   // busy: a task is worked on
    int turn;             // of the work going on; it ends once this changes

    public FakeUpdate(Hub hub) {
        this.hub = hub;
        hub.Event += e => {
            if ((string?)e["type"] == "status") busy = (string?)e["status"]!["phase"] is not ("idle" or "done");
        };
    }

    public IEnumerable<string> Handles => ["update.", "dev.update"];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    JsonObject Event() {
        var e = new JsonObject { ["type"] = "update", ["state"] = state, ["got"] = got, ["total"] = Total };
        if (problem is not null) e["problem"] = problem;
        if (state == "counting") e["until"] = until;
        return e;
    }

    void Turn(string to, string? why = null) {
        (state, problem) = (to, why);
        hub.Emit(Event());
    }

    public Task<JsonNode?> Handle(string type, JsonObject m) {
        switch (type) {
            case "update.install":
                if (state is "none" or "failed" or "done") Install();
                break;
            case "update.cancel":
                if (state == "installing") break;
                turn++;
                Turn("none");
                break;
            case "dev.update":
                if ((string?)m["is"] == "done") Turn("done");
                else offline = (string?)m["is"] == "offline";
                break;
            default: throw new UserError(string.Format(Texts.NoFeature, type));
        }
        return Task.FromResult<JsonNode?>(null);
    }

    async void Install() {
        int mine = ++turn;
        Turn("downloading");
        while (got < Total) {
            await Task.Delay(TickMs);
            if (mine != turn) return;
            if (offline) {
                Turn("failed", "连不上 GitHub，没有下载成功");
                return;
            }
            got = Math.Min(Total, got + Speed * TickMs / 1000);
            Turn("downloading");
        }
        Turn("checking");
        await Task.Delay(CheckMs);
        while (mine == turn) {
            if (busy) {
                if (state != "waiting") Turn("waiting");
            } else if (state != "counting") {
                until = Conversations.Now + CountMs;
                Turn("counting");
            } else if (Conversations.Now >= until) break;
            await Task.Delay(100);
        }
        if (mine != turn) return;
        Turn("installing");
        await Task.Delay(InstallMs);
        Turn("done");
    }
}
