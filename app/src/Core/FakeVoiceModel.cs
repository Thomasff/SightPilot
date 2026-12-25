using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Stands in for the download of the model that understands speech: takes and tells what the real one does, and gets nothing.
///   "dev.voice" { is }   "offline" and "online"; "full": the disk is; "gone": the folder is not there any more
/// </summary>
public sealed class FakeVoiceModel(Hub hub, SettingsStore settings) : IService {
    const long Total = 1019142080, Speed = 24_000_000;   // bytes, and those a second
    const int TickMs = 500, CheckMs = 1500;
    const double Full = 0.6;   // how much of it fits when the disk is full

    // Whoever has been here before has it already.
    string state = (bool)settings.Current["welcomed"]! ? "ready" : "missing";
    string? problem;
    string folder = @"C:\Users\demo\AppData\Local\SightPilot\models";
    long got = (bool)settings.Current["welcomed"]! ? Total : 0;
    bool offline, full;
    int turn;   // of the work going on; it ends once this changes
    readonly Random random = new(1);

    public IEnumerable<string> Handles => ["voiceModel.", "dev.voice"];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    JsonObject Event() {
        var e = new JsonObject {
            ["type"] = "voiceModel", ["state"] = state, ["got"] = got, ["total"] = Total, ["folder"] = folder, ["free"] = full ? (long)(Total * Full) : 166_000_000_000,
        };
        if (problem is not null) e["problem"] = problem;
        return e;
    }

    void Turn(string to, string? why = null) {
        (state, problem) = (to, why);
        hub.Emit(Event());
    }

    public Task<JsonNode?> Handle(string type, JsonObject m) {
        switch (type) {
            case "voiceModel.download":
                if (state is "missing" or "failed") Download();
                break;
            case "voiceModel.cancel":
                if (state is not ("downloading" or "checking")) break;
                turn++;
                Turn("missing");
                break;
            case "voiceModel.delete":
                turn++;
                got = 0;
                if ((bool)settings.Current["mic"]!["enabled"]!) settings.Change(new() { ["mic"] = new JsonObject { ["enabled"] = false } });
                Turn("missing");
                break;
            case "voiceModel.place": Place((string)m["folder"]!); break;
            case "dev.voice": Pretend((string)m["is"]!); break;
            default: throw new UserError(string.Format(Texts.NoFeature, type));
        }
        return Task.FromResult<JsonNode?>(null);
    }

    void Pretend(string what) {
        if (what is "offline" or "online") offline = what == "offline";
        else if (what == "full") full = !full;
        else {
            turn++;
            got = 0;
            Turn("missing", $"在 {folder} 没找到语音识别模型");
            return;
        }
        hub.Emit(Event());
    }

    async void Download() {
        if (full) {
            Turn("failed", "C 盘的空间不够，还要空出 0.5 GB");
            return;
        }
        int mine = ++turn;
        Turn("downloading");
        while (got < Total) {
            await Task.Delay(TickMs);
            if (mine != turn) return;
            if (!offline) got = Math.Min(Total, got + (long)(Speed * TickMs / 1000 * (0.7 + 0.6 * random.NextDouble())));
            Turn("downloading", offline ? "网络断了，连上后自动接着下" : null);
        }
        Turn("checking");
        await Task.Delay(CheckMs);
        if (mine == turn) Turn("ready");
    }

    async void Place(string to) {
        var (was, had) = (state, got);
        folder = Path.Combine(to, "SightPilot-voice");
        if (had == 0) {
            Turn("missing");
            return;
        }
        int mine = ++turn;
        for (got = 0; got < had; got = Math.Min(had, got + 200_000_000)) {
            Turn("moving");
            await Task.Delay(TickMs);
            if (mine != turn) return;
        }
        got = had;
        if (was == "downloading") Download();
        else Turn(was);
    }
}
