using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Voice;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>mic.Mic: the microphone as the interface sees it. Starts the process that listens, passes on what the user does with it, and
/// turns what it hears into words for the running task, a new task, or text for the input box. See the table in app/README.md.
/// All on the loop. Virtual so that the tests of the host can do without it.</summary>
public class Mic : Link, IListener {
    // For the tests to change.
    internal double UnclearS = 4;      // for the user to say it again
    internal double AfterTalkS = 0.5;  // for the page to say that there is text in the box now
    const double OnsetS = 0.25;        // by when someone has been talking as the process tells of it
    const double JudgeS = 8;           // for one model to say whether words were meant for the assistant
    const string GoOn = "继续";

    readonly Host host;
    readonly string[] ears;
    bool enabled;
    bool trying;             // the first steps have the user try it: what is heard is shown, and not done
    bool tried;              // they did when what is being said, or was said last, began
    bool boxed, writing;     // the caret is in our input box; and there is something in it
    string? other;           // the name of another program that records, and is what the user talks to
    bool open, failed, hearing;   // listening; broke down; someone is talking
    string? held;
    bool doubt;              // after a task could not make out what was said
    IDisposable? doubted;    // the timer; none while someone talks again
    long? until;             // when it is over
    bool recording;          // the first sound of what is held has come
    double? nearAt, since;   // when the key went down; the same for the last talk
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
    public Mic(Host host, string[]? ears = null) => (this.host, this.ears) = (host, ears ?? Ears(Environment.GetEnvironmentVariable("SIGHTPILOT_EARS"), Environment.ProcessPath));

    /// <param name="own">The command in SIGHTPILOT_EARS, a JSON list, if there is one.</param>
    /// <param name="self">This program: it listens itself if it is the core, or else the Python one does.</param>
    internal static string[] Ears(string? own, string? self) {
        if (!string.IsNullOrEmpty(own)) return [.. PyJson.Parse(own)!.AsArray().Select(a => a!.GetValue<string>())];
        string root = AppContext.BaseDirectory;
        for (var d = new DirectoryInfo(root); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, @"experiments\voice\ears.py"))) {
                root = d.FullName;
                break;
            }
        string[] with = ["--models", "E:/Develop/models", "--llama", Path.Combine(root, @".lab\env\llama-b13368-vulkan"), "--serve"];
        return self is not null && Path.GetFileName(self).Equals("SightPilot.Agent.exe", StringComparison.OrdinalIgnoreCase)
            ? [self, "--ears", .. with]
            : [Path.Combine(root, @".lab\env\voice\Scripts\python.exe"), Path.Combine(root, @"experiments\voice\ears.py"), .. with];
    }

    /// <summary>"talking", then "recognizing", while the user holds to talk.</summary>
    public virtual string? Held => held;
    /// <summary>When words on their way into the box were begun.</summary>
    public virtual double? Spoken { get; set; }
    /// <summary>A task could not make out what was said, and it is still open whether that was for us.</summary>
    public virtual bool Doubt => doubt;

    // ---------- what the user does ----------

    public virtual void Setup(JsonObject m) {
        bool on = True(m["enabled"]);
        trying = True(m["trying"]);
        if (Serving is null) Serve();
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
                Serve();
                Listen();
                break;
            case "mic.anyway":
                Send("anyway", true);
                break;
            case "mic.near":
                nearAt = on ? Clock.Now : null;
                if (held is null) Send("near", on);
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
        open = hearing = false;
        other = null;
        Send("listen", enabled && !failed);
        Tell();
    }

    void Talk() {
        if (held is not null) return;
        if (Serving is null || Serving.IsCompleted) {   // it broke down before
            Serve();
            Listen();
        }
        (held, recording) = ("talking", false);
        (since, nearAt, Spoken) = (nearAt ?? Clock.Now, null, null);
        Spell();
        Send("talk", true);
        Tell();
        host.Hold();
    }

    void LetGo(bool cancel) {
        if (held != "talking") return;
        Send(new() { ["talk"] = false, ["cancel"] = cancel });
        if (cancel) Talked();
        else {
            held = "recognizing";
            Tell();
        }
    }

    /// <param name="unclear">true, or "cut" if its start is missing.</param>
    void Talked(JsonNode? unclear = null) {
        held = null;
        if (unclear is null) Tell();
        else Tell(("unclear", unclear));
        host.Loop.Later(AfterTalkS, Free);
    }

    void Free() {
        host.Quiet();
        if (host.Session is { Typing: true }) host.Hold();
    }

    // ---------- the interface ----------

    /// <summary>tell(**more)</summary>
    public virtual void Tell(params (string Key, JsonNode? Value)[] more) {
        string? now = held != "talking" || recording ? held : null;   // the microphone may still have to be opened
        string? state = now ?? (!enabled ? "off" : failed ? "failed" : writing || !string.IsNullOrEmpty(other) ? "automuted" : hearing ? "hearing" : open ? "listening" : null);
        if (state is null) return;   // not open yet, which takes a moment
        var mic = new JsonObject { ["state"] = state };
        if (!string.IsNullOrEmpty(other) && state == "automuted") mic["by"] = other;
        foreach (var (key, value) in more) mic[key] = value;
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
        else Tell();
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
            if (!recording) {
                recording = true;
                Tell();
            }
            host.Send(new() { ["type"] = "mic.level", ["level"] = e["level"]?.DeepClone() });
        } else if (kind == "ready") {
            open = enabled;
            Tell();
        } else if (kind == "others") {
            other = String(e["app"]);
            Tell();
        } else if (kind == "text") {
            if (held != "recognizing") return;
            string text = Text(e);
            bool missing = Missing(e, since);
            if (!host.Words && host.Stops(text)) {   // not one to wait for Enter
                Talked();
                Taken();
                host.Stop();
                return;
            }
            if (text != "" && !missing) {
                Spoken = since;
                host.Send(new() { ["type"] = "mic.text", ["text"] = text });
            }
            Talked(missing ? "cut" : text == "" ? true : null);
        } else if (kind == "words" && doubt && PyText.WordsOnly(Text(e)) == GoOn) {
            Show(e);
            Taken();
            Resume();
        } else if (kind == "words" && host.Chosen(Text(e), onsetAt) is { } answer) {
            Show(e);
            if (host.Busy()) Misheard();   // nothing else was said
            else host.Understood();
            if (Missing(e, onsetAt)) Tell(("unclear", "cut"));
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
        } else {
            if (kind == "error") Broke(Text(e));
            On(e);
        }
    }

    /// <summary>Whether it would be a yes, but its start was not recorded: 不同意 without its first sound is 同意.</summary>
    bool Missing(JsonObject e, double? since) =>
        True(e["cut"]) && host.Chosen(Text(e), since) is not null && host.Buttons().Answers[PyText.WordsOnly(Text(e))] != Answer.No;

    void Broke(string why) {
        Console.Error.WriteLine("mic: " + why);
        (open, failed) = (false, enabled);
        Send("listen", false);
        if (held is null) return;
        Talked(true);
        host.Toast("needed", "没能录音", why);
    }

    protected override bool Judges => true;

    /// <summary>See Wake. The quick model is asked first, if there is one.</summary>
    protected override Task<bool?> Judge(IReadOnlyList<string> texts, CancellationToken cancel) {
        string? task = host.Busy() ? String(host.Status["task"]) : null;
        var calls = new List<AskShort>();
        foreach (string which in (string[])["quick", "model"])
            if (host.Asker(which, "wake", JudgeS, r => host.Send(new() { ["type"] = "usage.record", ["record"] = r.DeepClone() })) is { } call) calls.Add(call);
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
        string why = "麦克风程序退出了";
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
            why = $"麦克风程序没能启动：{Told(e)}";
        } catch (Exception e) {
            Console.Error.WriteLine(e);   // it ends the listening, not the core
            return;
        } finally {
            mine?.Kill();
        }
        if (cancel.IsCancellationRequested) return;
        (proc, Waiting) = (null, []);
        if (enabled || held is not null) Event(new() { ["type"] = "error", ["text"] = why });
    }

    /// <summary>str(OSError)</summary>
    static string Told(Exception e) => (e.HResult >> 16 & 0xffff) == 0x8007 ? $"[WinError {e.HResult & 0xffff}] {e.Message.TrimEnd(' ', '\r', '\n', '.')}" : e.Message;

    public virtual async Task Close() {
        Forget();
        Drop();
        if (stop is null) return;
        stop.Cancel();
        await Task.WhenAny(Serving!, Task.Delay(2000));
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
