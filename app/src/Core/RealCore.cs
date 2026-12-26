using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// The core that does the work: a process of its own (SightPilot.Agent.exe) that takes and gives the messages
/// of protocol.ts as lines of JSON. This side starts it, keeps the conversation, the usage and the keys, and passes the
/// rest on. It is started with the app, and again when it is needed after it broke down. It ends when its input is closed,
/// so also when this app dies.
/// </summary>
/// <param name="program">What to start, and its arguments.</param>
/// <param name="guard">For trying things out: text with the name of the Windows account is kept from the model.</param>
/// <param name="speech">The model that understands speech; null if the core is to look for it itself.</param>
public sealed class RealCore : IService, IDisposable {
    const int AnswerMs = 20000;
    const int EndMs = 12000;   // it gives its last action 5 s, and commands about as long to stop by themselves
    static readonly UTF8Encoding Utf8 = new(false);

    readonly Hub hub;
    readonly SettingsStore settings;
    readonly Models models;
    readonly Conversations talks;
    readonly UsageLog usage;
    readonly string[] program;
    readonly string memory;
    readonly bool guard;
    readonly VoiceModel? speech;

    JsonObject status = Idle();
    JsonArray confirms = [], runs = [], jobs = [];
    int decided;
    JsonObject mic = new() { ["state"] = "off" };   // until it tells
    Process? process;
    bool ready;            // it said so, since it was started
    bool ending;
    bool late;             // the conversation changed while a task ran
    long? window;          // where the user was last
    bool locked;           // the computer is: whoever talks beside it then does not talk to us
    string? sent;          // words on their way, until it tells of a task
    string? unsent;        // words that could not be passed on; the error shown offers to try again
    readonly HashSet<string> naming = [];
    readonly Dictionary<int, TaskCompletionSource<JsonNode?>> asked = [];   // what it has still to answer
    int lastAsked;
    readonly CancellationTokenSource stop = new();

    public RealCore(Hub hub, SettingsStore settings, Models models, Conversations talks, UsageLog usage, string memory, string[] program, bool guard, VoiceModel? speech = null) {
        (this.hub, this.settings, this.models, this.talks, this.usage) = (hub, settings, models, talks, usage);
        (this.memory, this.program, this.guard, this.speech) = (memory, program, guard, speech);
        talks.Busy = () => Busy && !Waiting;
        talks.Closing = Close;
        talks.Opened += () => {
            SetStatus(Idle());
            if (jobs.Count > 0) hub.Emit(JobsEvent());   // whose conversation is the open one is told with them
        };
        talks.Changed += TellConversation;
        hub.Event += e => {
            if ((string?)e["type"] == "memory.draft") drafts = e["changes"] is JsonArray { Count: > 0 };
            if ((string?)e["type"] == "voiceModel") {
                if (heard == Hears) return;   // it tells often while it downloads
            } else if ((string?)e["type"] != "settings") return;
            Tell(Setup());
        };
        hub.Run(() => {
            Start();
            return Task.CompletedTask;
        });
    }

    static JsonObject Idle() => new() { ["phase"] = "idle" };

    string Phase => (string)status["phase"]!;

    bool Busy => sent is not null || unsent is null && Phase is "working" or "paused" or "asking" or "error";

    /// <summary>The task has nothing to do but wait for a job, which goes on without it.</summary>
    bool Waiting => sent is null && (bool?)status["waiting"] == true;

    public IEnumerable<string> Handles => [
        "say", "stop", "resume", "retry", "confirm", "input", "target", "way.clear", "mic.", "mark.closed", "run.",
        "job.answer", "job.stop", "job.resume", "job.go", "file.diff", "file.restore", "file.redo",
    ];

    public IEnumerable<JsonObject> Snapshot() => [StatusEvent(), MicEvent(), ConfirmsEvent(), RunsEvent(), JobsEvent()];

    JsonObject StatusEvent() => new() { ["type"] = "status", ["status"] = status.DeepClone() };
    JsonObject ConfirmsEvent() => new() { ["type"] = "confirms", ["confirms"] = confirms.DeepClone(), ["done"] = decided };
    JsonObject RunsEvent() => new() { ["type"] = "runs", ["runs"] = runs.DeepClone() };
    JsonObject JobsEvent() => new() { ["type"] = "jobs", ["jobs"] = talks.Titled(jobs) };

    JsonObject MicEvent() => new() { ["type"] = "mic", ["mic"] = mic.DeepClone() };

    void SetStatus(JsonObject s) {
        status = s;
        hub.Emit(StatusEvent());
    }

    // ---------- what the user does ----------

    public async Task<JsonNode?> Handle(string type, JsonObject m) {
        switch (type) {
            case "say": Say(((string)m["text"]!).Trim()); break;
            case "retry" when unsent is { } again: Say(again); break;
            case "stop" when unsent is not null:
                unsent = null;
                SetStatus(Idle());
                break;
            case "target":
                window = (long)m["hwnd"]!;
                Tell(m);
                break;
            case "mark.closed": break;
            case "input":
                typing = (bool?)m["text"] ?? false;
                Tell(m);
                break;
            case "mic.locked":
                locked = (bool)m["on"]!;
                Tell(Setup());
                break;
            case "file.diff" or "file.restore" or "file.redo": return await Ask(m);
            case "job.go" or "job.resume" when ((bool?)m["yes"] ?? true) && (string)m["conversation"]! is var its && its != (string?)talks.Current["id"]:
                talks.Open(its);   // refused while another task is worked on
                Tell(m);
                break;
            case "mic.talk" when !Hears:
                break;   // the bar offers to download it
            case "mic.restart" or "mic.talk":
                Start();   // it may have broken down
                Tell(m);
                break;
            default: Tell(m); break;
        }
        return null;
    }

    sealed class Gone() : UserError(Texts.CoreGone);

    /// <summary>Has the process do something and gives what it answers. Its errors are for the user to read.</summary>
    async Task<JsonNode?> Ask(JsonObject m) {
        Start();   // it may have broken down
        if (process is null) throw new UserError(Texts.CoreNotStarted);
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        int n = ++lastAsked;
        asked[n] = answer;
        m = m.DeepClone().AsObject();
        m["req"] = n;   // the page's own number means nothing there
        Tell(m);
        try {
            return await answer.Task.WaitAsync(TimeSpan.FromMilliseconds(AnswerMs));
        } catch (TimeoutException) {
            throw new UserError(Texts.CoreSilent);
        } finally {
            asked.Remove(n);
        }
    }

    async Task Close(string conversation) {
        if (process is null) return;   // and with it whoever worked
        try {
            await Ask(new() { ["type"] = "job.close", ["conversation"] = conversation });
        } catch (Gone) {
        } catch (UserError e) {
            throw new UserError(string.Format(Texts.JobsNotStopped, e.Message));
        }
    }

    void Say(string text) {
        if (text.Length == 0) return;
        if (!Busy) {
            unsent = null;
            if (models.Main() is null) {
                Fail(text, "key", Texts.NoModelKey);
                return;
            }
            Start();
            if (process is null) {
                Fail(text, "other", Texts.CoreNotStarted);
                return;
            }
            if (late) TellConversation();
            sent = text;
        }
        Tell(new() { ["type"] = "say", ["text"] = text });
    }

    /// <summary>The words did not get through. They stay with the error, to be tried again.</summary>
    void Fail(string text, string kind, string why) {
        unsent = text;
        SetStatus(new() {
            ["phase"] = "error", ["task"] = text,
            ["error"] = new JsonObject { ["kind"] = kind, ["text"] = why, ["canRetry"] = true },
        });
    }

    // ---------- the process ----------

    void Start() {
        if (process is not null || ending) return;
        var p = new Process {
            StartInfo = new(program[0], program[1..]) {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardInputEncoding = Utf8, StandardOutputEncoding = Utf8, StandardErrorEncoding = Utf8,
                Environment = { ["PYTHONIOENCODING"] = "utf8" },
            },
        };
        try {
            p.Start();
        } catch (Exception e) when (e is Win32Exception or InvalidOperationException) {
            hub.Report(e);
            p.Dispose();
            return;
        }
        (process, ready) = (p, false);
        _ = Read(p);
        _ = Log(p);
        Tell(Setup());
        TellConversation();
        if (window is { } h) Tell(new() { ["type"] = "target", ["hwnd"] = h });
    }

    async Task Read(Process p) {
        try {
            while (await p.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                _ = hub.Run(() => {
                    if (p == process) Take(line);
                    return Task.CompletedTask;
                });
        } catch (Exception e) when (e is IOException or ObjectDisposedException) {
        }
        await hub.Run(() => {
            if (p == process) Ended();
            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    async Task Log(Process p) {
        try {
            while (await p.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                hub.Report("core: " + line);
        } catch (Exception e) when (e is IOException or ObjectDisposedException) {
        }
    }

    void Tell(JsonObject m) {
        try {
            process?.StandardInput.Write(m.ToJsonString(Hub.Json) + "\n");
            process?.StandardInput.Flush();
        } catch (Exception e) when (e is IOException or ObjectDisposedException) {
            // It is gone; Read() sees to that.
        }
    }

    bool typing, drafts;   // there is something in the input box; changes to memories that are not saved yet

    /// <summary>What would be lost or cut off if the program ended now, for the user to read.</summary>
    public string? Occupied => Busy || jobs.Any(j => (string?)j!["state"] is "working" or "queued" or "asking") ? Texts.UpdateAfterTask
        : runs.Any(r => !(bool)r!["reads"]!) ? Texts.UpdateAfterRuns
        : typing ? Texts.UpdateAfterText
        : drafts ? Texts.UpdateAfterDrafts : null;

    bool Listens => (bool)settings.Current["mic"]!["enabled"]! && !locked && Hears;

    /// <summary>The model that understands speech is there.</summary>
    bool Hears => speech is null or { Ready: true };
    bool heard = true;   // as the process was told last

    JsonObject Setup() {
        static JsonNode? At(ModelAt? m) => m is null ? null : new JsonObject { ["url"] = m.Url, ["name"] = m.Name, ["key"] = m.Key, ["context"] = m.Context };
        string? tour = (string?)settings.Current["tour"];
        heard = Hears;
        // The first steps have the user try the microphone: what is heard then is only shown. It takes a while to be ready.
        var mic = new JsonObject { ["enabled"] = Listens, ["trying"] = tour is "hold" or "listen", ["soon"] = tour is "try" or "hold" or "listen" };
        if (!heard) mic["missing"] = true;
        else if (speech is not null) mic["model"] = speech.Folder;
        return new() {
            ["type"] = "setup", ["home"] = memory, ["guard"] = guard,
            ["trustedDirs"] = settings.Current["trustedDirs"]!.DeepClone(), ["notify"] = settings.Current["notify"]!.DeepClone(),
            ["commands"] = (string?)settings.Current["commands"], ["messages"] = (string?)settings.Current["messages"],
            ["pids"] = new JsonArray(Environment.ProcessId),
            ["model"] = At(models.Main()), ["quick"] = At(models.Quick()),
            ["mic"] = mic,
            ["hotkey"] = settings.Current["hotkey"]!.DeepClone(), ["hold"] = settings.Current["mic"]!["hold"]!.DeepClone(),
            ["tour"] = tour != "off", ["language"] = Language.Now,
        };
    }

    void TellConversation() {
        if (late = Busy) return;   // it takes no other while it works
        Tell(new() {
            ["type"] = "conversation", ["id"] = (string?)talks.Current["id"],
            ["items"] = talks.Current["items"]!.DeepClone(), ["workspace"] = (string?)talks.Current["workspace"],
        });
    }

    /// <summary>It broke down: nobody else will end what it was doing.</summary>
    void Ended() {
        process!.Dispose();
        process = null;
        if (ending) return;
        hub.Report("The core process ended by itself");
        hub.Emit(new() { ["type"] = "way.done" });
        hub.Emit(new() { ["type"] = "mark.hold", ["on"] = false });
        mic = new() { ["state"] = Listens ? "failed" : "off" };
        hub.Emit(MicEvent());
        if (confirms.Count > 0) {
            confirms = [];
            decided = 0;
            hub.Emit(ConfirmsEvent());
        }
        if (runs.Count > 0) {   // they go on, but nobody can tell of them or end them any more
            runs = [];
            hub.Emit(RunsEvent());
        }
        if (jobs.Count > 0) {
            jobs = [];
            hub.Emit(JobsEvent());
        }
        foreach (var a in asked.Values) a.TrySetException(new Gone());
        if (sent is { } text) {
            sent = null;
            Fail(text, "other", Texts.CoreNotStarted);
        } else if (Busy) {
            talks.Add(new() { ["kind"] = "notice", ["text"] = Texts.CoreGoneTask });
            SetStatus(new() {
                ["phase"] = "done", ["outcome"] = "failed", ["task"] = status["task"]?.DeepClone(), ["tokens"] = status["tokens"]?.DeepClone(),
                ["startedAt"] = status["startedAt"]?.DeepClone(), ["endedAt"] = Conversations.Now,
            });
        }
        if (ready) Start();   // one that never came up would not do so now
    }

    // ---------- what the process tells ----------

    void Take(string line) {
        JsonObject m;
        try {
            m = JsonNode.Parse(line)!.AsObject();
        } catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException) {
            hub.Report("core: not a message, " + line.Length + " characters");
            return;
        }
        switch ((string?)m["type"]) {
            case "ready": ready = true; break;
            // Of a task that ended because another conversation was opened.
            case "status" when (string?)m["conversation"] is { } its && its != (string?)talks.Current["id"]: break;
            case "status":
                bool over = Phase != "done";
                sent = null;
                SetStatus(m["status"]!.DeepClone().AsObject());
                if (late) TellConversation();   // before what is heard next can start another task
                if (over && Phase == "done") _ = Name();
                break;
            case "confirms":
                confirms = m["confirms"]!.DeepClone().AsArray();
                decided = (int?)m["done"] ?? 0;
                hub.Emit(m);
                break;
            case "mic":
                mic = m["mic"]!.DeepClone().AsObject();
                hub.Emit(m);
                break;
            case "runs":
                runs = m["runs"]!.DeepClone().AsArray();
                hub.Emit(m);
                break;
            case "jobs":
                jobs = m["jobs"]!.DeepClone().AsArray();
                hub.Emit(JobsEvent());
                break;
            case "files":
                talks.Note((string)m["conversation"]!, m["files"]!.AsArray());
                hub.Emit(m);
                break;
            case "trust": settings.Trust((string)m["path"]!); break;
            case "answer":
                if (!asked.TryGetValue((int)m["req"]!, out var a)) break;   // too late
                if ((string?)m["error"] is { } error) a.TrySetException(new UserError(error));
                else a.TrySetResult(m["data"]?.DeepClone());
                break;
            case "item" when (string?)m["conversation"] is { } id: talks.Add(m["item"]!.DeepClone().AsObject(), id); break;
            case "item":
                sent = null;
                talks.Add(m["item"]!.DeepClone().AsObject());
                break;
            case "usage.record": usage.Note(m["record"]!.AsObject()); break;
            default: hub.Emit(m); break;
        }
    }

    /// <summary>A title once the first task is over, when it is known what was done. Without one the first words stay.</summary>
    async Task Name() {
        string id = (string)talks.Current["id"]!;
        if ((bool?)talks.Current["named"] == true || (models.Quick() ?? models.Main()) is not { } model || !naming.Add(id)) return;
        try {
            if (await Titles.Make(talks.Current["items"]!.DeepClone().AsArray(), model, usage.Note, id, stop.Token) is { } title) talks.Name(id, title);
        } catch (OperationCanceledException) {
        } catch (Exception e) {
            hub.Report(e);
        } finally {
            naming.Remove(id);
        }
    }

    /// <summary>Lets it finish its last action. Not on the hub's queue.</summary>
    public void Dispose() {
        stop.Cancel();
        Process? p = null;
        hub.Run(() => {
            (ending, p) = (true, process);
            process = null;
            return Task.CompletedTask;
        }).Wait(EndMs);
        if (p is null) return;
        try {
            p.StandardInput.Close();
            if (!p.WaitForExit(EndMs)) p.Kill(entireProcessTree: true);
        } catch (Exception e) when (e is IOException or InvalidOperationException or Win32Exception) {
        }
        p.Dispose();
    }
}
