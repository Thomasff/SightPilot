using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Voice;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>mic.Mic: the microphone as the interface sees it. Starts the process that listens, passes on what the user does with it, and
/// turns what it hears into words for the running task, a new task, or text for the input box.
/// All on the loop. Virtual so that the tests of the host can do without it.</summary>
public class Mic : Link, IListener {
    // For the tests to change.
    internal double UnclearS = 4;      // for the user to say it again
    internal double AfterTalkS = 0.5;  // for the page to say that there is text in the box now
    /// <summary>Whether Windows lets no desktop program use the microphone.</summary>
    internal Func<bool> Denied = Refused;
    internal double RetryS = 5;        // before it tries to listen again after it broke down
    internal double SoundS = 2.5;      // that long it has to work then: without any sound it breaks down again after 2 s
    const double OnsetS = 0.25;        // by when someone has been talking as the process tells of it
    const double JudgeS = 8, MainJudgeS = 15;   // for the quick model to say whether words were meant for the assistant, and for the main one

    readonly Host host;
    string[] ears;
    bool enabled;
    bool trying;             // the first steps have the user try it: what is heard is shown, and not done
    bool tried;              // they did when what is being said, or was said last, began
    bool boxed, writing;     // the caret is in our input box; and there is something in it
    string? other;           // the name of another program that records, and is what the user talks to
    bool open, failed, hearing;   // listening; broke down; someone is talking
    bool silent;             // nothing but silence comes
    IDisposable? retry;      // it broke down and goes on by itself: the timer for the next step of that
    string? held;
    int talks;               // how many the process was told of
    readonly List<(int Number, double? Since)> due = [];   // those let go whose text has not come yet, and when they began
    bool missed;             // one before the last was not made out: see Talked()
    double loud;             // how loud it got while the user held to talk, 0 to 1
    bool doubt;              // after a task could not make out what was said
    IDisposable? doubted;    // the timer; none while someone talks again
    long? until;             // when it is over
    bool recording;          // the first sound of what is held has come
    double? nearAt, since;   // when the key went down; the same for the last talk
    double? wroteAt;         // when words last went into the box
    double? onsetAt;         // when what is being said, or was said last, began
    List<string> names = [];
    JsonObject? told;
    JsonObject words = [];   // what the user wrote down
    (DateTime, long)? wordsAt;   // the state of its file
    (IReadOnlyList<Node> Nodes, string? App) seen = ([], null);   // what the task sees; without a task no nodes and null
    Listener? proc;
    CancellationTokenSource? stop;

    /// <summary>Orders for the process once it is there.</summary>
    internal List<JsonObject> Waiting = [];
    /// <summary>Runs as long as the process does; null before the first.</summary>
    internal Task? Serving;

    /// <param name="ears">The command that starts it; null: see Ears().</param>
    public Mic(Host host, string[]? ears = null) => (this.host, this.ears) = (host, ears ?? Ears(Environment.GetEnvironmentVariable("SIGHTPILOT_EARS")));

    /// <summary>This program once more, with what comes with it and the model the user downloaded.</summary>
    /// <param name="own">The command in SIGHTPILOT_EARS, a JSON list, if there is one.</param>
    internal static string[] Ears(string? own) => !string.IsNullOrEmpty(own) ? [.. PyJson.Parse(own)!.AsArray().Select(a => a!.GetValue<string>())]
        : [Shipped.Self, "--ears", "--models", Shipped.Voice, "--detector", Path.Combine(Shipped.Models, "silero_vad.onnx"), "--llama", Shipped.Llama, "--serve"];

    /// <summary>"talking" while the user holds to talk, then "recognizing" until the text of all they said has come.</summary>
    public virtual string? Held => held;
    /// <summary>When words on their way into the box were begun.</summary>
    public virtual double? Spoken { get; set; }
    /// <summary>A task could not make out what was said, and it is still open whether that was for us.</summary>
    public virtual bool Doubt => doubt;

    // ---------- what the user does ----------

    public virtual void Setup(JsonObject m) {
        bool on = True(m["enabled"]);
        trying = True(m["trying"]);
        if (True(m["missing"])) {   // the model was deleted, or never downloaded
            stop?.Cancel();   // it would keep the file open
            due.Clear();
            (Serving, proc, Waiting, enabled, failed, held) = (null, null, [], false, false, null);
            Listen();
            return;
        }
        if (m["model"]?.GetValue<string>() is { } at && Array.IndexOf(ears, "--models") is > 0 and var i && ears[i + 1] != at) {
            ears = [.. ears];
            ears[i + 1] = at;
            if (Serving is not null) Serve();
        }
        if (Serving is null || on && !enabled && Serving.IsCompleted) Serve();   // it may have ended by itself
        if (True(m["soon"])) Send("warm", true);
        if (on == enabled && told is not null) return;
        (enabled, failed) = (on, false);
        Listen();
    }

    /// <summary>mic.anyway, mic.near, mic.talk, mic.restart</summary>
    public virtual void Handle(JsonObject m) {
        bool on = True(m["on"]);
        switch (m["type"]!.GetValue<string>()) {
            case "mic.restart":
                failed = false;
                if (held is not null) {   // what was recorded is gone with the process
                    due.Clear();
                    held = "recognizing";
                    Over(true);
                }
                Serve();
                Listen();
                break;
            case "mic.anyway":
                Send("anyway", true);
                break;
            case "mic.near":
                nearAt = on ? Clock.Now : null;
                if (held != "talking") Send(on && due.Count > 0 ? new() { ["done"] = true, ["near"] = true } : new() { ["near"] = on });
                break;
            case "mic.talk":
                if (on) Talk();
                else LetGo(True(m["cancel"]));
                break;
        }
    }

    /// <summary>Whoever writes to us does not talk to us: what is said meanwhile is left out. So is what was said just before and is not
    /// judged yet, for it would close the box they write in. A caret in the empty box makes no difference.</summary>
    /// <param name="text">There is something in it.</param>
    public virtual void Box(bool focused, bool text) {
        boxed = focused;
        bool now = focused && text;
        if (now == writing) return;
        writing = now;
        Send("mute", now);
        if (now && Heard.Count > 0) {
            Drop();
            Heard = [];
            Show(new() { ["type"] = "ignored" });
        }
        Tell();
    }

    /// <summary>What was heard was meant for us. The empty box the caret is in closes, as after Enter: the task would wait for it.</summary>
    void Taken() {
        if (!boxed) return;
        boxed = host.Typing = false;
        host.Send(new() { ["type"] = "mic.taken" });
    }

    void Listen() {
        open = hearing = silent = false;
        other = null;
        retry?.Dispose();
        retry = null;
        Send("listen", enabled && !failed);
        Tell();
    }

    /// <summary>A sentence held before may still be on its way.</summary>
    void Talk() {
        if (held == "talking") return;
        if (Serving is null || Serving.IsCompleted) {   // it broke down before
            Serve();
            Listen();
        }
        (held, recording, loud) = ("talking", false, 0);
        (since, nearAt) = (nearAt ?? Clock.Now, null);
        if (wroteAt is null || Clock.Now > wroteAt + AfterTalkS) Spoken = null;   // else the page may not have told of those words yet
        Spell();
        talks++;
        Send(due.Count > 0 ? new() { ["done"] = true, ["talk"] = true } : new() { ["talk"] = true });
        Tell();
        host.Hold();
    }

    void LetGo(bool cancel) {
        if (held != "talking") return;
        Send(new() { ["talk"] = false, ["cancel"] = cancel });
        if (!cancel) due.Add((talks, since));
        held = "recognizing";
        Over();
    }

    /// <summary>One of those held is done with. What was not made out is told after the last: before that it is shown that they talk,
    /// or that there is more to come.</summary>
    /// <param name="unclear">See Talked().</param>
    void Over(bool unclear = false) {
        missed |= unclear;
        if (held == "talking" || due.Count > 0) Tell();
        else {
            Talked(missed);
            missed = false;
        }
    }

    /// <summary>Gives up the one an error tells of, unless that is done already.</summary>
    bool Lost(JsonObject e) => due.RemoveAll(d => d.Number == e["talk"]?["number"]?.GetValue<int>()) > 0;

    /// <param name="unclear">Something of it was not made out.</param>
    void Talked(bool unclear = false) {
        held = null;
        if (unclear) Tell(("unclear", true));
        else Tell();
        host.Loop.Later(AfterTalkS, Free);
    }

    void Free() {
        host.Quiet();
        if (host.Session is { Typing: true }) host.Hold();
    }

    /// <summary>The switches in the settings of Windows: for everyone, for this user, and for desktop programs. Where they are kept
    /// is not documented, so this only decides what the user is told.</summary>
    static bool Refused() {
        const string Kept = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        try {
            return new[] { @"HKEY_LOCAL_MACHINE\" + Kept, @"HKEY_CURRENT_USER\" + Kept, $@"HKEY_CURRENT_USER\{Kept}\NonPackaged" }.Any(k => Registry.GetValue(k, "Value", null) is "Deny");
        } catch (Exception e) when (FileErrors.Any(e) || e is System.Security.SecurityException) {
            return false;
        }
    }

    // ---------- the interface ----------

    /// <summary>tell(**more)</summary>
    public virtual void Tell(params (string Key, JsonNode? Value)[] more) {
        string? now = held != "talking" || recording ? held : due.Count > 0 ? "recognizing" : null;   // the microphone may still have to be opened
        string? state = now ?? (!enabled ? "off" : failed ? "failed" : writing || !string.IsNullOrEmpty(other) ? "automuted" : hearing ? "hearing" : open ? "listening" : null);
        if (state is null) return;   // not open yet, which takes a moment
        var mic = new JsonObject { ["state"] = state };
        if (!string.IsNullOrEmpty(other) && state == "automuted") mic["by"] = other;
        if (retry is not null && state == "failed") mic["retrying"] = true;
        if (silent && state == "listening") mic["silent"] = true;
        foreach (var (key, value) in more) mic[key] = value;
        if ((state == "failed" || mic.ContainsKey("silent") || mic.ContainsKey("unclear")) && Denied()) mic["denied"] = true;
        if (more.Length == 0 && JsonNode.DeepEquals(mic, told)) return;
        told = mic;
        host.Send(new() { ["type"] = "mic", ["mic"] = mic.DeepClone() });
    }

    /// <summary>See Link: every event comes here first.</summary>
    protected override void Show(JsonObject e) {
        string kind = e["type"]!.GetValue<string>();
        if (kind == "onset") {
            Spell();   // the words may have been changed
            if (!hearing) (onsetAt, tried) = (Clock.Now - OnsetS, trying);
        }
        hearing = kind is "onset" or "draft";
        bool over = kind is "ignored" or "unjudged" or "nothing" or "unclear" or "error";
        if (!host.Busy()) {   // no task hears of it, but the work in the background waits for the words, too
            if (kind == "onset") host.Listening();
            else if (over && Heard.Count == 0) host.Understood();
        }
        if (kind == "onset" && doubt) WaitAgain(null);
        else if (over && Running() is null) Misheard();   // the task may have heard how it began, before the caret went into the box
        if (kind == "unclear") {
            if (host.AtWork() && !boxed) {
                WaitAgain(UnclearS);
                Tell();
            } else {
                host.Session?.Misheard();
                Tell(("unclear", true));
            }
        } else if (kind is "words" or "draft") Tell((kind == "words" ? "heard" : "draft", Text(e)));
        else if (kind is "ignored" or "unjudged") Tell((kind, True(e["text"]) ? Text(e) : true));
        else if (kind != "error" || enabled) Tell();   // else Broke() has told what there is to tell
    }

    // ---------- not made out in the middle of a task ----------

    /// <summary>The task stays stopped for the user to say it again; null: they are saying it.</summary>
    void WaitAgain(double? s) {
        Forget();
        doubt = true;
        doubted = s is { } time ? host.Loop.Later(time, Resume) : null;
        until = s is { } more ? Host.Now() + (long)(1000 * more) : null;
        ShowDoubt();
    }

    public virtual void ShowDoubt() {
        var pause = new JsonObject { ["why"] = "unclear" };
        if (until is { } at) pause["until"] = at;
        host.Patch(("phase", "paused"), ("pause", pause));
    }

    public virtual void Forget() {
        doubted?.Dispose();
        doubted = null;
        doubt = false;
    }

    /// <summary>Go on as if nothing had been said.</summary>
    public override void Resume() {
        if (!doubt) return;
        Forget();
        if (host.Session is null) return;
        host.Session.Misheard();
        host.Unpause();
    }

    // ---------- what is heard ----------

    /// <summary>The task that hears of it, see Link.On(). With the caret in our empty box the words are judged first, as without a task:
    /// the user may be about to write there, and someone else talking must not close it.</summary>
    protected override IListener? Running() => host.Busy() && !boxed ? this : null;

    /// <summary>Words that were judged to be meant for us.</summary>
    protected override void Start(string text) {
        Taken();
        host.Say(text, voice: true);
    }

    string? IListener.Status => null;
    public void Hear() => host.Session?.Hear();

    public void Misheard() {
        if (doubt) Resume();
        else host.Session?.Misheard();
    }

    public void Say(string text, bool voice = false) => host.Say(text, voice);

    /// <summary>What the process tells.</summary>
    internal void Event(JsonObject e) {
        string kind = e["type"]!.GetValue<string>();
        if (kind == "level") {
            if (held != "talking") return;
            if (e["level"] is { } level) loud = Math.Max(loud, level.GetValue<double>());
            if (!recording) {
                recording = true;
                Tell();
            }
            host.Send(new() { ["type"] = "mic.level", ["level"] = e["level"]?.DeepClone() });
        } else if (kind == "ready") {
            silent = false;
            if (retry is not null) {
                retry.Dispose();
                retry = host.Loop.Later(SoundS, Works);
                return;
            }
            open = enabled;
            Tell();
        } else if (kind == "silent") {
            silent = True(e["on"]);
            Tell();
        } else if (kind == "others") {
            other = String(e["app"]);
            Tell();
        } else if (kind == "text") {
            if (due.Count == 0) return;
            double? began = due[0].Since;   // not since: they may hold again already
            due.RemoveAt(0);
            string text = Text(e);
            // Whether its start is missing does not matter here, unlike for what is heard while listening: they see the words before
            // they press Enter. Refusing them took noise for speech, and then no answer got through at all.
            if (host.Busy()) host.Trace?.Write(new() { ["kind"] = "talked", ["text"] = text, ["cut"] = True(e["cut"]), ["loud"] = loud, ["asking"] = host.Buttons().Which is not null });
            if (!host.Words && host.Stops(text)) {   // not one to wait for Enter
                Over();
                if (held is null) Taken();   // else there is more to come into the box
                host.Stop();
                return;
            }
            if (text != "") {
                Spoken ??= began;   // with words before these on their way, too, those count: the box is as old as the first of them
                wroteAt = Clock.Now;
                host.Send(new() { ["type"] = "mic.text", ["text"] = text });
            }
            Over(text == "");
        } else if (kind == "words" && doubt && HostText.SaysGoOn(Text(e))) {
            Show(e);
            Taken();
            Resume();
        } else if (kind == "words" && host.Chosen(Text(e), onsetAt) is { } answer) {
            Show(e);
            if (host.Busy()) Misheard();   // nothing else was said
            else host.Understood();
            if (True(e["cut"]) && host.Buttons().Answers[HostText.Spoken(Text(e))] != Answer.No) Tell(("unclear", "cut"));   // 不同意 without its first sound is 同意, "don't allow" is "allow"
            else {
                if (boxed) {
                    Taken();
                    host.Proceed();
                }
                answer();
            }
            if (Running() is null) Ask();   // what was heard before it
        } else if (kind == "words" && host.Stops(Text(e))) {
            Show(e);
            Drop();
            Heard = [];   // what was heard before it is not wanted any more, either
            Taken();
            host.Stop();
            host.Understood();
        } else if (kind == "words" && (trying || tried) && !host.Busy()) {
            Show(e);
            host.Understood();
        } else if (kind == "error" && True(e["talk"]?["recorded"])) {   // the microphone works
            Console.Error.WriteLine("mic: " + Text(e));
            if (!Lost(e)) return;
            Over(true);
            host.Toast("needed", Lang.Of("没能录音", "Could not record"), Text(e));
        } else {
            if (kind == "onset" && retry is not null) Works();
            bool again = kind == "error" && failed;
            if (kind == "error") Broke(e);
            if (again) Tell();   // it only still does not work: what was heard before would be judged each time
            else On(e);
        }
    }

    /// <summary>The microphone is gone, or the whole process is ("ended"). Then it is not started again by itself: it may end each time.</summary>
    void Broke(JsonObject e) {
        string why = Denied() ? Lang.Of("Windows 没有允许桌面软件使用麦克风", "Windows doesn't let desktop apps use the microphone") : Text(e);
        bool ended = e.ContainsKey("ended"), talking = held == "talking";
        if (!failed) Console.Error.WriteLine("mic: " + why);
        (open, failed, silent) = (false, enabled, false);
        Send("listen", false);
        retry?.Dispose();
        retry = enabled && !ended ? host.Loop.Later(RetryS, () => Send("listen", true)) : null;
        if (held is null) return;
        bool lost = Lost(e) || talking || ended;
        if (ended) due.Clear();
        else if (talking) Send(new() { ["talk"] = false, ["cancel"] = true });   // it may not have come to this one yet
        if (!lost) return;   // what was recorded before is still recognized
        held = "recognizing";
        Over(true);
        host.Toast("needed", Lang.Of("没能录音", "Could not record"), why);
    }

    /// <summary>It listens again.</summary>
    void Works() {
        retry?.Dispose();
        retry = null;
        (open, failed) = (enabled, false);
        Tell();
    }

    protected override bool Judges => true;

    /// <summary>See Wake. The quick model is asked first, if there is one.</summary>
    protected override Task<bool?> Judge(IReadOnlyList<string> texts, CancellationToken cancel) {
        string? task = host.Busy() ? String(host.Status["task"]) : null;
        var calls = new List<AskShort>();
        foreach (string which in (string[])["quick", "model"])
            if (host.Asker(which, "wake", which == "quick" ? JudgeS : MainJudgeS, r => host.Send(new() { ["type"] = "usage.record", ["record"] = r.DeepClone() })) is { } call) calls.Add(call);
        var said = host.Items.Where(i => String(i["kind"]) is "user" or "reply" or "question").ToList();
        int n = said.FindLastIndex(i => String(i["kind"]) == "user");
        (string, string)? last = n < 0 ? null : (Text(said[n]), n < said.Count - 1 ? Text(said[^1]) : "");
        return Wake.Addressed(calls, texts, last, task, cancel);
    }

    /// <summary>What the task sees now, to help with spelling. Without a task: no nodes, null.</summary>
    public virtual void OnScreen(IReadOnlyList<Node> nodes, string? app) {
        seen = (nodes, app);
        Spell();
    }

    /// <summary>Tells the recognizer what may be said now. It stays on this computer.</summary>
    public virtual void Spell() {
        ReadWords();
        bool task = seen.App is not null;
        var now = Names.Choose(seen.Nodes, Names.Written(words, seen.App ?? host.Front(), task));
        if (now.SequenceEqual(names)) return;
        names = now;
        Send("names", Listed(now));
    }

    /// <summary>rules\words.json: { process name: [words] }, "*" for every app. While it is broken the former ones stay.</summary>
    void ReadWords() {
        try {
            using var file = FileText.Open(PyPath.Join(String(host.Setup["home"]) ?? "", "rules", "words.json"));
            var at = (File.GetLastWriteTimeUtc(file.SafeFileHandle), file.Length);
            if (at == wordsAt) return;
            using var reader = new StreamReader(file, new UTF8Encoding(false, true), false);
            string text = reader.ReadToEnd();
            if (PyJson.Parse(text.StartsWith('\ufeff') ? text[1..] : text) is JsonObject got
                && got.All(p => p.Value is JsonArray all && all.All(w => String(w) is not null))) words = got;
            wordsAt = at;
        } catch (Exception e) when (FileErrors.Missing(e)) {
            (words, wordsAt) = ([], null);
        } catch (Exception e) when (FileErrors.Any(e) || e is JsonException or DecoderFallbackException) { }
    }

    // ---------- the process ----------

    /// <summary>Starts it, or starts it anew.</summary>
    internal virtual void Serve() {
        stop?.Cancel();
        stop = new();
        proc = null;
        talks = 0;
        due.Clear();
        Waiting = [new() { ["mute"] = writing }, new() { ["names"] = Listed(names) }];
        Serving = Serve(stop.Token);
    }

    void Send(string order, JsonNode? value) => Send(new() { [order] = value });

    void Send(JsonObject order) {
        if (proc is null) Waiting.Add(order);
        else proc.Write(order);
    }

    async Task Serve(CancellationToken cancel) {
        Listener? mine = null;
        string why = Lang.Of("麦克风程序退出了", "The microphone program quit");
        try {
            mine = await Task.Run(() => new Listener(ears));
            cancel.ThrowIfCancellationRequested();
            proc = mine;
            foreach (var order in Waiting) mine.Write(order);
            await foreach (string line in mine.Lines.ReadAllAsync(cancel)) {
                cancel.ThrowIfCancellationRequested();
                Event(PyJson.Parse(line)!.AsObject());
            }
        } catch (Exception) when (cancel.IsCancellationRequested) {
            return;
        } catch (Exception e) when (FileErrors.Any(e)) {
            why = Lang.Of($"麦克风程序没能启动：{Told(e)}", $"The microphone program could not start: {Told(e)}");
        } catch (Exception e) {
            Console.Error.WriteLine(e);   // it ends the listening, not the core
            return;
        } finally {
            mine?.Kill();
        }
        if (cancel.IsCancellationRequested) return;
        (proc, Waiting) = (null, []);
        if (enabled || held is not null) Event(new() { ["type"] = "error", ["text"] = why, ["ended"] = true });
    }

    /// <summary>str(OSError)</summary>
    static string Told(Exception e) => (e.HResult >> 16 & 0xffff) == 0x8007 ? $"[WinError {e.HResult & 0xffff}] {e.Message.TrimEnd(' ', '\r', '\n', '.')}" : e.Message;

    public virtual async Task Close() {
        Forget();
        Drop();
        retry?.Dispose();
        stop?.Cancel();
        if (Serving is not null) await Task.WhenAny(Serving, Task.Delay(2000));
    }

    static bool True(JsonNode? o) => Replies.Truthy(o);
    static string? String(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;
    static JsonArray Listed(List<string> names) => [.. names.Select(n => (JsonNode)n)];

    /// <summary>The process that listens, with JSON lines in and out. The recognizer writes pages of advice to its errors, which are
    /// dropped; what matters comes as an "error". Its pipes block, so each has a thread.</summary>
    sealed class Listener {
        static readonly Encoding Utf8 = Encoding.GetEncoding("utf-8", new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);

        readonly SafeProcessHandle process;
        readonly BlockingCollection<byte[]> orders = [];
        readonly Channel<string> lines = Channel.CreateUnbounded<string>();

        /// <summary>What it tells; complete once it closed its output.</summary>
        public ChannelReader<string> Lines => lines.Reader;

        public Listener(string[] command) {
            var write = Child.Pipe(out var given);
            using (given) {
                using var output = Child.Pipe(out var read);
                try {
                    process = Child.Start(command, null, output, given, errors: false).Process;
                } catch {
                    write.Dispose();
                    read.Dispose();
                    throw;
                }
                new Thread(() => Read(read)) { IsBackground = true, Name = "mic out" }.Start();
                new Thread(() => Write(write)) { IsBackground = true, Name = "mic in" }.Start();
            }
        }

        void Read(SafeFileHandle from) {
            try {
                using var text = new StreamReader(new FileStream(from, FileAccess.Read, 0), Utf8, false);
                while (text.ReadLine() is { } line) lines.Writer.TryWrite(line);
            } catch (Exception e) when (FileErrors.Any(e)) {   // it was ended
            } finally {
                lines.Writer.TryComplete();
            }
        }

        void Write(SafeFileHandle to) {
            try {
                using var pipe = new FileStream(to, FileAccess.Write, 0);
                foreach (var order in orders.GetConsumingEnumerable()) pipe.Write(order);
            } catch (Exception e) when (FileErrors.Any(e)) { }   // it ended: nobody hears any more
        }

        public void Write(JsonObject order) {
            if (!orders.IsAddingCompleted) orders.Add(Utf8.GetBytes(PyJson.Write(order) + "\n"));
        }

        public void Kill() {
            orders.CompleteAdding();
            Child.Kill(process);
            process.Dispose();
        }
    }
}
