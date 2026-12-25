using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Stands in for the download of the model that understands speech: takes and tells what the real one does, and gets nothing.
///   "dev.voice" { state, got?, offline?, full?, problem? }   has it be like that, however it was; `got` is from 0 to 1
/// </summary>
public sealed class FakeVoiceModel(Hub hub, SettingsStore settings) : IService {
    const long Total = 1019142080, Speed = 8_000_000;   // bytes, and those a second
    const int TickMs = 500, CheckMs = 1500;
    const double Full = 0.6;   // how much of it fits when the disk is full

    // Whoever has been here before has it already.
    string state = (bool)settings.Current["welcomed"]! ? "ready" : "missing";
    string? problem;
    const string Usual = @"C:\Users\demo\AppData\Local\SightPilot\models";
    string folder = Usual;
    long got = (bool)settings.Current["welcomed"]! ? Total : 0;
    bool offline, full;
    long? moving;   // so much
    int turn;   // of the work going on; it ends once this changes
    readonly Random random = new(1);

    public IEnumerable<string> Handles => ["voiceModel.", "dev.voice"];

    public IEnumerable<JsonObject> Snapshot() => [Event()];

    JsonObject Event() {
        var e = new JsonObject {
            ["type"] = "voiceModel", ["state"] = state, ["got"] = got, ["total"] = moving ?? Total, ["folder"] = folder, ["free"] = full ? (long)(Total * Full) : 166_000_000_000,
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
            case "voiceModel.place":
                full = false;   // another disk
                Place((string)m["folder"]!, state);
                break;
            case "dev.voice": Pretend((string)m["state"]!, m); break;
            default: throw new UserError(string.Format(Texts.NoFeature, type));
        }
        return Task.FromResult<JsonNode?>(null);
    }

    void Pretend(string what, JsonObject m) {
        turn++;
        (folder, moving) = (Usual, null);
        (offline, full) = ((bool?)m["offline"] ?? false, (bool?)m["full"] ?? false);
        got = (long)(Total * ((double?)m["got"] ?? (what == "ready" ? 1 : 0)));
        if (what == "downloading") Download();
        else if (what == "moving") Place(@"D:\Models", "ready");
        else Turn(what, (string?)m["problem"] switch {
            "lost" => string.Format(Texts.VoiceLost, folder),
            "room" => string.Format(Texts.DownloadNoRoom, "C:", "0.5"),
            "wrong" => Texts.DownloadWrong,
            _ => null,
        });
    }

    async void Download() {
        if (full) {
            Turn("failed", string.Format(Texts.DownloadNoRoom, "C:", "0.5"));
            return;
        }
        int mine = ++turn;
        Turn("downloading");
        while (got < Total) {
            await Task.Delay(TickMs);
            if (mine != turn) return;
            if (!offline) got = Math.Min(Total, got + (long)(Speed * TickMs / 1000 * (0.7 + 0.6 * random.NextDouble())));
            Turn("downloading", offline ? Texts.DownloadWaits : null);
        }
        Turn("checking");
        await Task.Delay(CheckMs);
        if (mine == turn) Turn("ready");
    }

    async void Place(string to, string was) {
        long had = got;
        folder = Path.Combine(to, "SightPilot-voice");
        if (had == 0) {
            Turn("missing");
            return;
        }
        int mine = ++turn;
        moving = had;
        for (got = 0; got < had; got = Math.Min(had, got + 60_000_000)) {
            Turn("moving");
            await Task.Delay(TickMs);
            if (mine != turn) return;
        }
        (got, moving) = (had, null);
        if (was == "downloading") Download();
        else Turn(was == "failed" ? "missing" : was);
    }
}
