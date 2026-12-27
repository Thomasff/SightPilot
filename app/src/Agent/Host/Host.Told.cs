using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

// Telling the interface.
public sealed partial class Host {
    const int Speeds = 5;   // requests the shown speed is taken over

    /// <summary>A task that would go on by itself, not one that waits for the user.</summary>
    public bool AtWork() => Session is { Resting: false } && !Asking() && Text(Status["phase"]) is "working" or "paused";

    /// <summary>Why the task does not go on; null when it does.</summary>
    JsonObject? Why() => Session!.Paused || Session.WaitsForHands ? new() { ["why"] = Session.Typing ? "typing" : "touched" }
        : Session.Barred ? new() { ["why"] = "away", ["app"] = Wanted } : null;

    public void Unpause() {
        if (Text(Status["phase"]) != "paused") return;
        var why = Why();
        Patch(("phase", why is null ? "working" : "paused"), ("pause", why));
    }

    /// <summary>Words of the user. Those from the open microphone are told once the assistant took them as meant for it.</summary>
    void Said(string text, bool voice) {
        var item = new JsonObject { ["kind"] = "user", ["text"] = text };
        if (voice) item["voice"] = true;
        (item["id"], item["at"]) = (NextId("i"), Now());
        if (voice) {
            if (Unsure.Count == 0) HeardAt = Status;
            Unsure.Add(item);
            return;
        }
        Settle();
        Tell(item);
    }

    void Settle() {
        var items = Unsure;
        Unsure = [];
        foreach (var item in items) Tell(item);
    }

    /// <summary>They were meant for someone else: all is as before them.</summary>
    void TakeBack() {
        Unsure = [];
        Mic.Tell(("ignored", true));
        if (Busy() && Text(HeardAt!["phase"]) is "asking" or "error" or "done")
            Patch([.. ((string[])["phase", "question", "error", "reply", "outcome", "endedAt"]).Select(k => (k, HeardAt[k]))]);
    }

    /// <summary>The app the user is at, by the name of its process.</summary>
    public string Front() => Target is { } h && h != 0 ? desktop.App(h) : "";

    void Look() {
        var ex = Ex!;
        nint d = ex.Hwnd;
        Mic.OnScreen(ex.Nodes, d != 0 ? ex.App(d) : "");
        Patch(("phase", Session!.Paused ? "paused" : "working"), ("notice", null),
            ("target", d != 0 ? new JsonObject { ["title"] = ex.Name(d), ["app"] = ex.App(d) } : null));
    }

    void Read(JsonObject e) {
        if (Replies.Parse(Text(e["raw"])) is not { } obj) return;
        if (Text(e["layer"]) == "slow" && HostText.Number(e["v"]) == Session!.Version && obj["ignored"]?.GetValueKind() != JsonValueKind.True) Settle();
        var change = new List<(string, JsonNode?)>();
        if (obj["plan"] is JsonArray plan) Plan = [.. plan.Select(Left.Str)];
        if (Plan.Count > 0) {
            double at = Left.Whole(obj["step"]) ? HostText.Number(obj["step"])!.Value
                : obj.ContainsKey("plan") ? 1 : HostText.Number(Status["step"]?["index"]) ?? 1;
            int i = (int)Math.Clamp(at, 1, Plan.Count);
            change.Add(("step", new JsonObject { ["index"] = i, ["total"] = Plan.Count, ["title"] = Plan[i - 1] }));
        }
        if (Text(obj["say"]) is { } say && PyText.Strip(say) is { Length: > 0 } said) change.Add(("say", said));
        if (change.Count > 0) Patch([.. change]);
    }

    void Step(bool ok, string? text = null) {
        nint d = Ex!.Hwnd;
        var item = new JsonObject { ["kind"] = "step", ["text"] = !string.IsNullOrEmpty(text) ? text : Text(Status["action"]) ?? "", ["ok"] = ok };
        if (d != 0) item["app"] = Ex.App(d);
        Item(item);
    }

    static (string, JsonNode?)[] Unwritten => [("reply", null), ("writing", null)];

    /// <summary>What the assistant said last: a question once the task turns out to wait for the answer, else a reply.</summary>
    void Flush(bool question = false) {
        if (Pending is not var (text, n)) return;
        Pending = null;
        LastTold = PyText.Strip(text);
        bool marked = Ex!.Marks.Skip(n).Any(m => Text(m["placed"]) is not (null or "text")), writing = True(Status["writing"]);
        if (question) {
            Item(new() { ["kind"] = "question", ["text"] = text });
            Patch([("phase", "asking"), ("question", new JsonObject { ["text"] = text }), .. writing ? Unwritten : []]);
            return;
        }
        var item = new JsonObject { ["kind"] = "reply", ["text"] = text };
        if (marked) item["marked"] = true;
        Item(item);
        if (!marked || HostText.FileLink.IsMatch(text)) Patch(("reply", text), ("writing", null));   // what is drawn on the screen cannot be clicked
        else if (writing) Patch(Unwritten);
    }

    /// <summary>One model request. The figures of its task go up; the record is the shell's to keep.</summary>
    /// <param name="over">Of the task it was for, null for none.</param>
    public void Note(JsonObject record, Signal? over) {
        Send(new() { ["type"] = "usage.record", ["record"] = HostText.Free(record) });
        if (Whole(record["input"]) is not { } input || Over != over || Status["tokens"] is not JsonObject t) return;
        long output = Whole(record["output"]) ?? 0;
        if (!True(record["quick"])) {   // another model has its own speed
            if (speeds.Count == Speeds) speeds.Dequeue();
            speeds.Enqueue((output, Whole(record["ms"])!.Value - (Whole(record["firstMs"]) ?? 0)));
        }
        long took = speeds.Sum(x => x.Ms);
        long? cached = Whole(record["cached"]);
        var tokens = new JsonObject {
            ["input"] = Whole(t["input"]) + input, ["output"] = Whole(t["output"]) + output, ["cached"] = Whole(t["cached"]) + (cached ?? 0),
            ["cachedOf"] = Whole(t["cachedOf"]) + (cached is null ? 0 : input),
        };
        if (took > 0) Patch(("tokens", tokens), ("tps", (long)Math.Round(1000.0 * speeds.Sum(x => x.Tokens) / took)));
        else Patch(("tokens", tokens));
    }

    static long? Whole(JsonNode? o) => HostText.Number(o) is { } n ? (long)n : null;

    /// <summary>An entry of the open conversation. It gets its id and time here.</summary>
    public void Item(JsonObject item) {
        if (Text(item["kind"]) == "notice") Settle();
        Tell(HostText.With(item, ("id", NextId("i")), ("at", Now())));
    }

    /// <summary>An entry for a conversation, open or not.</summary>
    public void Put(string? conversation, JsonObject item) {
        if (conversation == Conversation) Item(item);
        else Send(new() { ["type"] = "item", ["item"] = HostText.With(item, ("id", NextId("i")), ("at", Now())), ["conversation"] = conversation });
    }

    /// <summary>Changes to files were taken back or put back.</summary>
    public void Refiled(string? conversation, JsonArray files) {
        if (conversation == Conversation) {
            var now = new Dictionary<string, JsonNode>();
            foreach (var f in files) now[Text(f!["id"])!] = f;
            Notes.Refiled(Items, now);
            Items = [.. Items.Select(i => i["files"] is JsonArray { Count: > 0 } old
                ? HostText.With(i, ("files", new JsonArray([.. old.Select(f => now.GetValueOrDefault(Text(f!["id"])!, f).DeepClone())]))) : i)];
        }
        Send(new() { ["type"] = "files", ["conversation"] = conversation, ["files"] = files.DeepClone() });
    }

    void Tell(JsonObject item) {
        Items.Add(item);
        Send(new() { ["type"] = "item", ["item"] = item.DeepClone(), ["conversation"] = Conversation });
    }

    /// <summary>Changes the status; null takes a part away.</summary>
    public void Patch(params (string Key, JsonNode? Value)[] change) {
        var now = Status.DeepClone().AsObject();
        foreach (var (key, value) in change)
            if (value is null) now.Remove(key);
            else now[key] = HostText.Free(value);
        if (HostText.Same(now, Status)) return;
        Status = now;
        if (Text(now["phase"]) != "working") EndStay();   // the user needs the bar now
        TellStatus();
    }

    /// <summary>With the conversation: one that only waits may be left, and what is still said of it is not for the next.</summary>
    void TellStatus() => Send(new() { ["type"] = "status", ["status"] = Status.DeepClone(), ["conversation"] = Conversation });

    public void Toast(string what, string title, string text) {
        if (True((Setup["notify"] as JsonObject)?[what])) Send(new() { ["type"] = "toast", ["title"] = title, ["text"] = text });
    }

    public string NextId(string kind) => $"{kind}{Now():x}-{++lastId}";

    public static long Now() => Clock.Ms;
}
