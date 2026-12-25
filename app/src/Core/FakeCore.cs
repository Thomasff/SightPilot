using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Stands in for the real core: plays a script from scenarios\*.json and reacts to the user the way the real one is
/// meant to. It calls no model and touches no other program.
///
/// A script is { title, about, task, steps, onSay? }. One step has one of:
///   act + app? ok? ms?      an action: shown, waited for, then added to the conversation
///   wait                    milliseconds
///   status                  fields to change; null removes one
///   item                    an entry for the conversation
///   reply                   an answer, shown in the bar and kept in the conversation
///   ask + options?          a question; goes on once the user answered
///   confirm + onYes? onNo?  a Confirm without its id; goes on with the steps of the answer
///   error                   Status.error; goes on once the user retries
///   touch                   { ms, changed, away }: the user uses the mouse elsewhere for that long; `away` names the app that
///                           is then needed while they stay in another window
///   unclear                 true, or { then, ms }: a voice that cannot be made out stops the work, and after `ms` the user
///                           says `then`, which should be "继续"
///   mic | mark | panel      the event of that name
///   taken                   what was heard was meant for the assistant: the page closes its empty box
///   clear                   removes the marks
///   toast + for             { title, text }, sent if the user wants notifications for "done" or "needed"
///   call                    a message for another part of the core
///   job                     something done in the background, see FakeJobs
///   await                   waits until no job is at work any more; meanwhile another conversation may be opened
///   run + ms                a command in the background that takes this long, also after the script's end
///   end                     "ok" or "failed"; without one the script ends "ok"
/// onSay holds the steps to insert when the user speaks up in the middle.
/// </summary>
public class FakeCore : IService {
    const int QuietMs = 1500;   // after the user lets go
    const int UnclearMs = 4000;   // for the user to say it again
    const int WriteMs = 50, WriteLetters = 3;   // how fast an answer is written
    const int LevelMs = 80, RecognizeMs = 700, ShortestTalkMs = 400;
    static readonly string[] Heard = ["把第二季度也标成黄色", "字号改大一点，标题加粗", "先别保存，等我看一眼"];

    readonly Hub hub;
    readonly SettingsStore settings;
    readonly Conversations talks;
    readonly FakeUsage usage;
    readonly string scenarios;
    readonly FakeJobs jobs;
    readonly Random random = new(1);

    JsonObject status = new() { ["phase"] = "idle" };
    JsonObject mic = new() { ["state"] = "off" };
    readonly List<JsonObject> confirms = [], runs = [];

    CancellationTokenSource? run;   // the script being played
    LinkedList<JsonNode> steps = [];
    JsonArray? onSay;
    TaskCompletionSource<string>? answer;                 // a question is open
    TaskCompletionSource<bool>? decision;                 // a confirmation is open
    TaskCompletionSource? retry;                          // an error is shown
    TaskCompletionSource goOn = Done();                   // completed unless paused
    bool typing, touched, changed;
    string? away;
    CancellationTokenSource? quiet;
    object? unclear;   // set while the user may say again what could not be made out; a new one starts the wait anew
    long? goesOnAt;    // when that wait is over; null while someone is talking

    bool writing, failed;   // for the microphone
    string? talk;          // "talking" and then "recognizing", when the user holds to talk
    long talkedFrom;
    int heard;

    public FakeCore(Hub hub, SettingsStore settings, Conversations talks, FakeUsage usage, string scenarios) {
        (this.hub, this.settings, this.talks, this.usage, this.scenarios) = (hub, settings, talks, usage, scenarios);
        jobs = new(hub, talks, (task, steps) => Play(steps, null, new() { ["kind"] = "notice", ["text"] = task }));
        talks.Busy = () => run is not null && (bool?)status["waiting"] != true;
        talks.Closing = id => {
            jobs.Forget(id);
            return Task.CompletedTask;
        };
        talks.Opened += () => {
            run?.Cancel();
            run = null;
            SetStatus(new() { ["phase"] = "idle" });
            hub.Emit(jobs.Event());
        };
        ShowMic();
        hub.Event += e => {
            if ((string?)e["type"] == "settings") ShowMic();
        };
    }

    static TaskCompletionSource Done() {
        var t = new TaskCompletionSource();
        t.SetResult();
        return t;
    }

    static long Now => Conversations.Now;

    public IEnumerable<string> Handles => [
        "say", "stop", "resume", "retry", "confirm", "input", "mic.anyway", "mic.near", "mic.talk", "mic.restart", "mark.closed", "target", "run.end", "job.", "file.", "dev.",
    ];

    public IEnumerable<JsonObject> Snapshot() => [StatusEvent(), MicEvent(), ConfirmsEvent(), RunsEvent(), jobs.Event()];

    JsonObject StatusEvent() => new() { ["type"] = "status", ["status"] = status.DeepClone() };
    JsonObject MicEvent() => new() { ["type"] = "mic", ["mic"] = mic.DeepClone() };
    JsonObject ConfirmsEvent() => new() {
        ["type"] = "confirms", ["confirms"] = new JsonArray([.. confirms.Select(c => c.DeepClone())]),
    };

    JsonObject RunsEvent() => new() { ["type"] = "runs", ["runs"] = new JsonArray([.. runs.Select(r => r.DeepClone())]) };

    // ---------- what the user does ----------

    public Task<JsonNode?> Handle(string type, JsonObject m) {
        JsonNode? result = null;
        switch (type) {
            case "say": Say(((string)m["text"]!).Trim()); break;
            case "stop":
                jobs.Stop();
                Stop();
                break;
            case "resume":
                // Going on also gives up a draft; the page clears its box.
                typing = false;
                GoOn();
                break;
            case "retry": retry?.TrySetResult(); break;
            case "confirm":
                if (confirms.Count > 0 && (string?)confirms[0]["id"] == (string?)m["id"])
                    decision?.TrySetResult((bool)m["yes"]!);
                break;
            case "input":
                Input((bool)m["focused"]! || (bool)m["text"]!);
                writing = (bool)m["focused"]! && (bool)m["text"]!;
                ShowMic();
                break;
            case "mic.talk":
                if ((bool)m["on"]!) Talk();
                else TalkEnds((bool?)m["cancel"] ?? false);
                break;
            case "mic.restart" or "mic.anyway":
                failed = false;
                if (run is null) ShowMic();
                else SetMic(new() { ["state"] = "listening" });   // a script may show it where the settings have it off
                break;
            case "run.end":
                if (runs.Find(r => (string?)r["id"] == (string?)m["id"]) is { } ended) RunEnds(ended, "已按你的要求结束");
                break;
            case "mark.closed" or "target": break;
            case "dev.list": result = List(); break;
            case "dev.play":
                jobs.Forget();
                Play((string)m["name"]!, null);
                break;
            case var _ when type.StartsWith("job.") || type.StartsWith("file."): result = jobs.Handle(type, m); break;
            default: throw new UserError("没有这个功能：" + type);
        }
        return Task.FromResult(result);
    }

    void Say(string text) {
        if (text.Length == 0) return;
        if (run is null) {
            Play((string?)settings.Current["tour"] == "off" ? "done" : text.StartsWith("教我") || text.StartsWith("Show me") ? "teach" : "tour", text);
            return;
        }
        talks.Add(new() { ["kind"] = "user", ["text"] = text });
        // The page empties its box and leaves it right after; that is not a pause.
        typing = touched = changed = false;
        unclear = null;
        away = null;
        if (answer is { } a) {
            a.TrySetResult(text);
            return;
        }
        // Words are no answer to a confirmation, neither yes nor no. They are kept for after it.
        if (decision is not null) Patch(new() { ["held"] = text });
        var more = onSay ?? [new JsonObject { ["reply"] = "收到，按新的要求继续。" }, new JsonObject { ["wait"] = 600 }];
        foreach (var s in more.Reverse()) steps.AddFirst(s!.DeepClone());
        retry?.TrySetResult();
        Hold();
    }

    void Stop() {
        if (run is null) return;
        run.Cancel();
        run = null;
        talks.Add(new() { ["kind"] = "notice", ["text"] = "已停止" });
        Finish("stopped");
    }

    void RunEnds(JsonObject r, string how) {
        if (!runs.Remove(r)) return;
        hub.Emit(RunsEvent());
        talks.Add(new() { ["kind"] = "notice", ["text"] = $"后台命令{how}：{(string?)r["command"]}" });
    }

    // ---------- the microphone ----------

    void SetMic(JsonObject m) {
        mic = m;
        hub.Emit(MicEvent());
    }

    void ShowMic(bool unclear = false) {
        string state = talk ?? (!(bool)settings.Current["mic"]!["enabled"]! ? "off" : failed ? "failed" : writing ? "automuted" : "listening");
        if ((string?)mic["state"] == state && !unclear && mic.Count == 1) return;
        JsonObject now = new() { ["state"] = state };
        if (unclear) now["unclear"] = true;
        SetMic(now);
    }

    async void Talk() {
        if (talk is not null) return;
        (talk, talkedFrom) = ("talking", Now);
        ShowMic();
        Hold();
        long mine = talkedFrom;
        for (double at = 0; talk == "talking" && talkedFrom == mine; at += 0.55) {
            // Roughly how speech goes: syllables, with a breath now and then.
            double level = Math.Max(0, Math.Sin(at * 0.35) + 0.6) * (0.35 + 0.3 * Math.Abs(Math.Sin(at * 1.7)) + 0.2 * random.NextDouble());
            hub.Emit(new() { ["type"] = "mic.level", ["level"] = Math.Round(Math.Min(1, level), 2) });
            await Task.Delay(LevelMs);
        }
    }

    async void TalkEnds(bool cancel) {
        if (talk != "talking") return;
        bool unclear = !cancel && Now - talkedFrom < ShortestTalkMs;
        if (!cancel && !unclear) {
            talk = "recognizing";
            ShowMic();
            await Task.Delay(RecognizeMs);
            hub.Emit(new() { ["type"] = "mic.text", ["text"] = Heard[heard++ % Heard.Length] });
        }
        talk = null;
        ShowMic(unclear);
        if (Paused) {
            // Time for the page to say that there are words in the box now.
            touched = true;
            LetGo(QuietMs);
        }
        Hold();
    }

    // ---------- pausing ----------

    void Input(bool active) {
        bool was = typing;
        typing = active;
        if (was && !active && Paused) {
            // Left the box with nothing in it: the usual wait after a touch.
            touched = true;
            LetGo(QuietMs);
        }
        Hold();
    }

    bool Paused => (string?)status["phase"] == "paused";

    /// <summary>After this long without another touch, go on by itself.</summary>
    async void LetGo(int ms) {
        quiet?.Cancel();
        var mine = quiet = new();
        try {
            await Task.Delay(ms, mine.Token);
        } catch (OperationCanceledException) {
            return;
        }
        touched = false;
        Hold();
    }

    /// <summary>The user says to go on. A draft in the box still holds the work.</summary>
    void GoOn() {
        touched = changed = false;
        unclear = null;
        away = null;
        Hold();
    }

    /// <summary>Someone clearly spoke, but there are no words. Goes on by itself unless they say it again.</summary>
    async void Unclear() {
        var mine = unclear = new();
        goesOnAt = Now + UnclearMs;
        Hold();
        await Task.Delay(UnclearMs);
        if (unclear != mine) return;
        unclear = null;
        Hold();
    }

    /// <summary>Pauses or goes on, whichever the user's hands call for. Only work can be paused.</summary>
    void Hold() {
        string? why = typing || talk is not null ? "typing" : changed ? "changed" : away is not null ? "away" : unclear is not null ? "unclear" : touched ? "touched" : null;
        if (run is null || !(Paused || (string?)status["phase"] == "working")) return;
        if (why is null) {
            if (Paused) Patch(new() { ["phase"] = "working", ["pause"] = null });
            goOn.TrySetResult();
        } else {
            if (goOn.Task.IsCompleted) goOn = new();
            JsonObject pause = new() { ["why"] = why };
            if (why == "unclear" && goesOnAt is { } at) pause["until"] = at;
            if (why == "away") pause["app"] = away;
            Patch(new() { ["phase"] = "paused", ["pause"] = pause });
        }
    }

    // ---------- playing a script ----------

    JsonArray List() => new([.. Directory.GetFiles(scenarios, "*.json").Order().Select(f => {
        var s = Read(f);
        return (JsonNode)new JsonObject {
            ["name"] = Path.GetFileNameWithoutExtension(f), ["title"] = (string?)s["title"], ["about"] = (string?)s["about"],
        };
    })]);

    static JsonObject Read(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    void Play(string name, string? task) {
        string path = Path.Combine(scenarios, name + ".json");
        if (Path.GetFileName(name) != name || !File.Exists(path)) throw new UserError("没有这个剧本：" + name);
        if (run is not null) Stop();
        var script = Read(path);
        // A draft in the box holds up a task that starts; words just sent from it do not.
        typing = typing && task is null;
        Play(script["steps"]!.AsArray(), script["onSay"]?.AsArray(), new() { ["kind"] = "user", ["text"] = task ?? (string)script["task"]! });
    }

    /// <param name="first">The entry the task starts with.</param>
    void Play(JsonArray list, JsonArray? whenSaid, JsonObject first) {
        if (run is not null) Stop();
        run = new();
        (steps, onSay) = (new(list.Select(s => s!)), whenSaid);
        (touched, changed, away, unclear, answer, decision, retry, goOn) = (false, false, null, null, null, null, null, Done());
        string task = (string)first["text"]!;
        talks.Add(first);
        SetStatus(new() {
            ["phase"] = "working", ["task"] = task, ["startedAt"] = Now,
            ["tokens"] = new JsonObject { ["input"] = 0, ["output"] = 0, ["cached"] = 0, ["cachedOf"] = 0 },
        });
        var token = run.Token;
        Hold();
        _ = hub.Run(async () => {
            string outcome = "ok";
            while (steps.First is { } first) {
                await goOn.Task.WaitAsync(token);
                if (steps.First != first) continue;   // the user spoke up while it was paused
                steps.RemoveFirst();
                if (first.Value["end"] is { } end) {
                    outcome = (string)end!;
                    break;
                }
                await Step(first.Value.AsObject(), token);
                token.ThrowIfCancellationRequested();
            }
            await goOn.Task.WaitAsync(token);
            run = null;
            Finish(outcome);
        });
    }

    async Task Step(JsonObject s, CancellationToken token) {
        if ((string?)s["act"] is { } act) {
            Patch(new() { ["action"] = act });
            await Task.Delay((int?)s["ms"] ?? 900, token);
            await goOn.Task.WaitAsync(token);
            bool ok = (bool?)s["ok"] ?? true;
            talks.Add(new() { ["kind"] = "step", ["text"] = act, ["ok"] = ok, ["app"] = s["app"]?.DeepClone() });
            var t = status["tokens"]!;
            int input = random.Next(1800, 3200), cached = input * random.Next(70, 92) / 100, output = random.Next(30, 140);
            usage.Add((string)talks.Current["id"]!, "fast", input, cached, output);
            Patch(new() {
                ["tps"] = random.Next(72, 118),
                ["tokens"] = new JsonObject {
                    ["input"] = (int)t["input"]! + input, ["output"] = (int)t["output"]! + output,
                    ["cached"] = (int)t["cached"]! + cached, ["cachedOf"] = (int)t["cachedOf"]! + input,
                },
            });
        } else if (s["wait"] is { } ms) {
            await Task.Delay((int)ms, token);
        } else if (s["status"] is JsonObject patch) {
            Patch(patch);
        } else if (s["item"] is JsonObject item) {
            talks.Add(item.DeepClone().AsObject());
        } else if ((string?)s["reply"] is { } reply) {
            await Write(reply, token, part => Patch(new() { ["reply"] = part, ["writing"] = true }), () => Patch(new() { ["reply"] = null, ["writing"] = null }));
            talks.Add(new() { ["kind"] = "reply", ["text"] = reply });
            Patch(new() { ["reply"] = reply, ["writing"] = null });
        } else if ((string?)s["ask"] is { } question) {
            answer = new();
            talks.Add(new() { ["kind"] = "question", ["text"] = question, ["options"] = s["options"]?.DeepClone() });
            Patch(new() {
                ["phase"] = "asking",
                ["question"] = new JsonObject { ["text"] = question, ["options"] = s["options"]?.DeepClone() },
            });
            await answer.Task.WaitAsync(token);
            answer = null;
            Patch(new() { ["phase"] = "working", ["question"] = null });
            Hold();   // a draft may have been left meanwhile
        } else if (s["confirm"] is JsonObject wanted) {
            var c = wanted.DeepClone().AsObject();
            c["id"] = talks.NextId("c");
            decision = new();
            confirms.Add(c);
            Patch(new() { ["phase"] = "asking" });
            hub.Emit(ConfirmsEvent());
            bool yes = await decision.Task.WaitAsync(token);
            decision = null;
            confirms.Remove(c);
            hub.Emit(ConfirmsEvent());
            talks.Add(new() { ["kind"] = "confirm", ["text"] = $"{(string?)c["title"]}（{(string?)c["object"]}）", ["yes"] = yes });
            Patch(new() { ["phase"] = "working", ["held"] = null });
            Hold();
            if (s[yes ? "onYes" : "onNo"] is JsonArray next)
                foreach (var n in next.Reverse()) steps.AddFirst(n!);
        } else if (s["error"] is JsonObject error) {
            retry = new();
            Patch(new() { ["phase"] = "error", ["error"] = error.DeepClone() });
            await retry.Task.WaitAsync(token);
            retry = null;
            Patch(new() { ["phase"] = "working", ["error"] = null });
            Hold();   // a draft may have been left meanwhile
        } else if (s["touch"] is JsonObject touch) {
            touched = true;
            quiet?.Cancel();
            Hold();
            await Task.Delay((int)touch["ms"]!, token);
            changed = (bool?)touch["changed"] ?? false;
            away = (string?)touch["away"];
            Hold();
            if (!changed && away is null) LetGo(QuietMs);
        } else if (s["unclear"] is { } u) {
            await Speak();
            SetMic(new() { ["state"] = "listening" });
            Unclear();
            if (u is JsonObject again) {
                await Task.Delay((int)again["ms"]!, token);
                unclear = new();
                goesOnAt = null;
                Hold();
                await Speak();
                SetMic(new() { ["state"] = "listening", ["heard"] = (string?)again["then"] });
                GoOn();
            }
        } else if (s["mic"] is JsonObject m) {
            failed = (string?)m["state"] == "failed";
            SetMic(m.DeepClone().AsObject());
        } else if (s.ContainsKey("taken")) {
            typing = false;
            hub.Emit(new() { ["type"] = "mic.taken" });
            Hold();
        } else if (s["mark"] is JsonObject mark) {
            mark = mark.DeepClone().AsObject();
            mark["id"] ??= talks.NextId("m");
            var text = (string?)mark["text"];
            if (text is not null)
                await Write(text, token, part => {
                    var draft = mark.DeepClone().AsObject();
                    (draft["text"], draft["draft"]) = (part, true);
                    hub.Emit(new() { ["type"] = "mark", ["mark"] = draft });
                }, () => hub.Emit(new() { ["type"] = "mark.clear", ["id"] = mark["id"]!.DeepClone() }));
            hub.Emit(new() { ["type"] = "mark", ["mark"] = mark });
            if (text is not null)
                talks.Add(new() { ["kind"] = "reply", ["text"] = text, ["marked"] = true });
        } else if (s.ContainsKey("clear")) {
            hub.Emit(new() { ["type"] = "mark.clear" });
        } else if (s["panel"] is JsonObject panel) {
            if (panel["position"] is JsonObject to)
                settings.Change(new() { ["bar"] = new JsonObject { ["position"] = to.DeepClone() } });
            hub.Emit(new() { ["type"] = "panel", ["panel"] = panel.DeepClone() });
        } else if (s["toast"] is JsonObject toast) {
            if ((bool)settings.Current["notify"]![(string)s["for"]!]!)
                hub.Emit(new() { ["type"] = "toast", ["title"] = (string?)toast["title"], ["text"] = (string?)toast["text"] });
        } else if (s["call"] is JsonObject call) {
            await hub.Call((string)call["type"]!, call);
        } else if (s["job"] is JsonObject job) {
            jobs.Start(job);
        } else if (s.ContainsKey("await")) {
            Patch(new() { ["action"] = "等后台做完", ["waiting"] = true });
            while (jobs.Live) await Task.Delay(100, token);
            Patch(new() { ["waiting"] = null });
        } else if ((string?)s["run"] is { } command) {
            JsonObject r = new() { ["id"] = talks.NextId("r"), ["command"] = command, ["startedAt"] = Now, ["reads"] = false };
            runs.Add(r);
            hub.Emit(RunsEvent());
            _ = hub.Run(async () => {
                await Task.Delay((int)s["ms"]!);
                RunEnds(r, "跑完了，退出码 0");
            });
        } else {
            throw new InvalidDataException("Unknown step: " + s.ToJsonString(Hub.Json));
        }

        Task Speak() {
            SetMic(new() { ["state"] = "hearing" });
            return Task.Delay(700, token);
        }
    }

    /// <summary>Shows how a text begins, more and more of it, but not yet all; takes it back when stopped.</summary>
    static async Task Write(string text, CancellationToken token, Action<string> show, Action takeBack) {
        try {
            for (int n = WriteLetters; n < text.Length; n += WriteLetters) {
                show(text[..n]);
                await Task.Delay(WriteMs, token);
            }
        } catch (OperationCanceledException) {
            takeBack();
            throw;
        }
    }

    void Finish(string outcome) {
        if (confirms.Count > 0) {
            confirms.Clear();
            hub.Emit(ConfirmsEvent());
        }
        // Speed and usage stay readable after the end; what it was doing does not.
        foreach (string k in (string[])["action", "target", "say", "notice", "pause", "question", "error", "held", "waiting"]) status.Remove(k);
        Patch(new() { ["phase"] = "done", ["outcome"] = outcome, ["endedAt"] = Now });
        ShowMic();   // a script may have changed it
    }

    // ---------- telling the pages ----------

    void SetStatus(JsonObject s) {
        status = s;
        hub.Emit(StatusEvent());
    }

    void Patch(JsonObject patch) {
        foreach (var (key, value) in patch) {
            if (value is null) status.Remove(key);
            else status[key] = value.DeepClone();
        }
        hub.Emit(StatusEvent());
    }
}
