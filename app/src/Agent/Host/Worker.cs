using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;
using Async = System.Threading.Tasks.Task;   // Task is what it was sent out to do

namespace SightPilot.Agent.Host;

/// <summary>One worker: a model with file and command tools in a loop of its own, out of sight of the screen.
/// Its context only grows at the end, is kept on disk line by line just as it is sent, and goes on from there when woken.</summary>
public sealed partial class Worker {
    internal static Dictionary<string, string> States => Lang.En ? StatesEn : StatesZh;
    static readonly Dictionary<string, string> StatesZh = new() {
        ["working"] = "在做", ["queued"] = "在排队", ["asking"] = "在等回答", ["done"] = "做完", ["failed"] = "没做成", ["stopped"] = "被叫停", ["halted"] = "被用户停掉",
        ["left"] = "上次没做完，软件关闭时停下",
    }, StatesEn = new() {
        ["working"] = "working", ["queued"] = "queued", ["asking"] = "waiting for an answer", ["done"] = "done", ["failed"] = "failed", ["stopped"] = "stopped",
        ["halted"] = "stopped by the user", ["left"] = "not finished last time, stopped when the app closed",
    };
    /// <summary>These wait while the user speaks, and for what was said.</summary>
    static readonly HashSet<string> Changing = ["write", "edit", "restore", "run", "end_run"];
    static Dictionary<string, string> DoingWhat => Lang.En ? DoingEn : DoingZh;
    static readonly Dictionary<string, string> DoingZh = new() {
        ["read"] = "正在看", ["list"] = "正在看", ["search"] = "正在搜索", ["write"] = "正在写", ["edit"] = "正在改", ["restore"] = "正在恢复", ["run"] = "正在执行命令",
        ["end_run"] = "正在结束命令", ["wait_run"] = "正在等命令跑完",
    }, DoingEn = new() {
        ["read"] = "Reading", ["list"] = "Looking at", ["search"] = "Searching", ["write"] = "Writing", ["edit"] = "Editing", ["restore"] = "Reverting",
        ["run"] = "Running a command", ["end_run"] = "Ending a command", ["wait_run"] = "Waiting for a command to finish",
    };
    internal static string NewMessage => Lang.Of("没有执行，刚收到新消息。看完再决定还要不要做", "Not done: a new message just came in. Read it, then decide whether this still needs doing");
    internal static string StoppedText => Lang.Of("没有执行，工作被叫停了", "Not done: the work was stopped");
    internal static string Unknown => Lang.Of("结果未知，可能已经执行。先检查再决定，不要直接重做",
        "Result unknown; it may already have been done. Check first, then decide; do not simply do it again");
    internal static string LimitText => Lang.Of("这项工作的用量到上限了，先停在这里。要接着做吗？（只有用户能决定）",
        "This job has reached its usage limit, so it stops here for now. Go on with it? (Only the user can decide)");
    /// <summary>The user reads it, too.</summary>
    static Dictionary<string, string> Over => Lang.En ? OverEn : OverZh;
    static readonly Dictionary<string, string> OverZh = new() { ["stopped"] = "已经停下，还没做完", ["halted"] = "已经停下，还没做完", ["left"] = "上次软件关闭时还没做完" };
    static readonly Dictionary<string, string> OverEn = new() {
        ["stopped"] = "Stopped before it was done", ["halted"] = "Stopped before it was done", ["left"] = "Not done yet when the app was last closed",
    };
    /// <summary>Trying again changes nothing.</summary>
    static Dictionary<string, string> Refused => Lang.En ? RefusedEn : RefusedZh;
    static readonly Dictionary<string, string> RefusedZh = new() {
        ["no-key"] = "还没有填模型的密钥", ["http-400"] = "模型服务不接受这次请求", ["http-401"] = "模型不接受这个密钥", ["http-402"] = "模型账户余额不足",
        ["http-403"] = "这个密钥没有使用该模型的权限", ["http-404"] = "没有找到这个模型", ["http-413"] = "模型服务不接受这次请求，内容太长",
        ["http-422"] = "模型服务不接受这次请求", ["http-quota"] = "模型账户的余额或额度用完了", ["http-few"] = "模型账户能发的请求太少，通常充值后会放宽", ["content_filter"] = "模型服务拦下了这次回答",
    }, RefusedEn = new() {
        ["no-key"] = "No key has been entered for the model", ["http-400"] = "The model service rejected this request", ["http-401"] = "The model doesn't accept this key",
        ["http-402"] = "The model account has run out of credit", ["http-403"] = "This key isn't allowed to use the model", ["http-404"] = "Model not found",
        ["http-413"] = "The model service rejected this request because it is too long", ["http-422"] = "The model service rejected this request",
        ["http-quota"] = "The credit or quota of the model account is used up", ["http-few"] = "The model account is allowed too few requests; adding credit usually raises the limit",
        ["content_filter"] = "The model service blocked this answer",
    };
    const int RemindFirst = 3, RemindAgain = 5;   // the same call so many times in a row
    const int Odds = 3;                           // replies in a row that are empty or cut
    const int MessageChars = 1500;                // to the main agent, more go into a file

    /// <summary>What came after the task.</summary>
    /// <param name="Words">Of the user's.</param>
    /// <param name="Keep">Whether it stays when the context is summed up.</param>
    internal sealed record Letter(string Text, string Note, IReadOnlyList<string> Words, bool Keep);

    readonly Crew crew;
    readonly List<string> words;
    readonly OrderedDictionary<string, (long, long)?> declared = [];   // files a command said it would change, as they were
    Signal cut = new();
    IKit? kit;
    FileStream? file;
    bool limit;
    int odd;
    (string? Key, int Times) same;

    internal Worker(Crew crew, string ident, string task, IReadOnlyList<string> files, string? then, IReadOnlyList<string> words, string title) {
        this.crew = crew;
        (Id, Title, Task, Files, Then, Given) = (ident, title, task, files, then, words);
        this.words = [.. words];
        At = Clock.Ms;
        Long = Room();
    }

    public string Id { get; }
    public string Title { get; }
    public string Task { get; }
    internal IReadOnlyList<string> Files { get; }
    /// <summary>working, queued, asking, done, failed, stopped, halted or left</summary>
    public string State { get; internal set; } = "queued";
    public string? Action { get; internal set; }
    public string? Question { get; internal set; }
    public string? Result { get; internal set; }
    public string? Then { get; internal set; }
    /// <summary>The user's, when it was sent out.</summary>
    internal IReadOnlyList<string> Given { get; }
    /// <summary>The user's, all so far.</summary>
    public IReadOnlyList<string> Words => words;
    /// <summary>Paths: ever, and since it was last given something to do.</summary>
    public List<string> Changed { get; } = [];
    public List<string> Fresh { get; } = [];
    /// <summary>When its present piece of work began, in ms.</summary>
    public long At { get; internal set; }
    public long Tokens { get; internal set; }
    /// <summary>Only the user's words let the main agent wake it.</summary>
    public bool Locked { get; internal set; }
    /// <summary>cut.is_set()</summary>
    public bool Cut => cut.IsSet;
    internal bool Live => Crew.Alive.Contains(State);
    internal List<JsonObject> Messages { get; private set; } = [];
    internal Amount Size { get; private set; } = new(0, true);
    internal List<Letter> Mail { get; } = [];
    /// <summary>So many of the mail are in the context.</summary>
    internal int Heard { get; set; }
    /// <summary>Id of the tell_main call whose result is the answer to come.</summary>
    internal string? Asked { get; private set; }
    /// <summary>SKILL.md files it read.</summary>
    internal List<string> Skills { get; } = [];
    /// <summary>Tokens from which the context is summed up.</summary>
    internal double Long { get; private set; }
    internal Async? Job { get; private set; }

    // ---------- for the crew ----------

    /// <summary>Returns once it has news for the main agent, or has stopped with its tools ended. One that still waits for an
    /// answer returns at once, too: waiting for it would lead nowhere.</summary>
    public async Async Settled() {
        while (!crew.Waiting.Exists(m => m.Worker == this) && (Job is not null || State is "working" or "queued")) await crew.Moved.Wait();
    }

    /// <summary>Returns once none of its tools runs any more, such as before its changes are undone.</summary>
    public async Async Ended() {
        while (Job is not null) await crew.Moved.Wait();
    }

    /// <summary>How it stands, for the main agent, whose message may have been taken long ago.</summary>
    public string Told() {
        if (State is "working" or "queued") return Lang.Of($"子 Agent {Id}（{Title}）{States[State]}",
            $"Helper agent {Id} ({Title}): {States[State]}") + (string.IsNullOrEmpty(Action) ? "" : Lang.Of($"，{Action}", $" ({Action})"));
        if (State == "asking") return new Message(this, "question", Short(Question!)).ToString();
        return new Message(this, "result", Over.GetValueOrDefault(State) ?? Short(Result!)).ToString();
    }

    /// <summary>It changed this file.</summary>
    public void Touch(string path) {
        path = PyPath.AbsPath(path);
        string name = PyPath.NormCase(path);
        foreach (var paths in (List<string>[])[Changed, Fresh])
            if (!paths.Exists(p => PyPath.NormCase(p) == name)) paths.Add(path);
        Save();
    }

    internal void Hear(string text, IReadOnlyList<string> words, string by, string? then, bool early) {
        var parts = new List<string>();
        if (by == "user") parts.Add(Lang.Of($"用户直接回复你：\n「{text}」", $"The user answers you directly:\n“{text}”"));
        if (words.Count > 0 && by != "user") parts.Add(Quoted(words));
        if (by != "user" && text != "") parts.Add(Lang.Of($"主 Agent 说：\n{text}", $"The main agent says:\n{text}"));
        if (!string.IsNullOrEmpty(then)) parts.Add(Lang.Of($"你做完以后主 Agent 接着要做的改成：{then}。这一步不归你做",
            $"What the main agent does next once you are done has changed to: {then}. That step is not yours to do"));
        string note = early ? Lang.Of("\n（发这条时主 Agent 还没看到你的提问。如果它没有回答到，又非知道不可，就再问一次）",
            "\n(When this was sent, the main agent had not seen your question yet. If this does not answer it and you cannot do without the answer, ask again)") : "";
        Post(new(string.Join('\n', parts), note, words.Count > 0 ? [.. words] : by == "user" ? [text] : [], true));
    }

    /// <summary>The user has it go on, with nothing more to say.</summary>
    internal void Again() {
        string text = Lang.Of("（程序提示，不是用户的话）用户让你接着做。文件可能已经变了，先检查再往下做",
            "(Note from the program, not the user's words) The user wants you to go on. Files may have changed; check first, then continue");
        if (!string.IsNullOrEmpty(Question)) text += Lang.Of("。你的提问还没有得到回答：能自己判断就接着做，不能就再问一次",
            ". Your question has not been answered yet: if you can judge for yourself, go on; if not, ask again");
        Post(new(text, "", [], false));
    }

    internal void Post(Letter letter) {
        Mail.Add(letter);
        words.AddRange(letter.Words);
        Write(new JsonObject { ["kind"] = "told", ["text"] = letter.Text, ["note"] = letter.Note, ["words"] = Json(letter.Words), ["keep"] = letter.Keep });
    }

    internal void Stop(string state) {
        (State, Locked, Action) = (state, state == "halted" || Locked, null);
        Save();
        cut.Set();
        if (Job is null) Stopped();
        crew.Stir();
    }

    void Stopped() => crew.Push(this, "result", Over[State]);

    internal void Begin() {
        (cut, limit, odd, State) = (new(), false, 0, "working");
        Save();
        Job = Work();
    }

    // ---------- the loop ----------

    async Async Work() {
        await Async.Yield();   // who called Begin() is done first
        try {
            kit = crew.Hooks.Toolkit(this);   // anew each time: what the user trusts may have changed
            Prepare();
            while (await Round()) { }
        } catch (Exception e) {   // a bug of ours must not take the others along
            Console.Error.WriteLine(e);
            if (!Cut) Finish("failed", Lang.Of($"内部出错，停下了：{Kind(e)}", $"Stopped because of an internal error: {Kind(e)}"));
        } finally {
            Job = null;
            Close();
            if (Cut && State is "stopped" or "halted") Stopped();
            crew.Next();
            crew.Stir();
        }
    }

    /// <summary>The beginning of the context, or what is missing at the end of one that broke off.</summary>
    void Prepare() {
        if (Messages.Count == 0) Add(Said("system", PyText.RightStrip($"{Sys}\n\n{crew.Hooks.About()}")));
        if (Messages.Count == 1) Add(Said("user", Order()));
        // Without a result for every call the service refuses the whole conversation.
        int i = Messages.FindLastIndex(m => Text(m["role"]) == "assistant");
        if (i < 0) return;
        var have = Messages.Skip(i + 1).Select(m => Text(m["tool_call_id"])).Append(Asked).ToHashSet();
        foreach (var c in Calls(Messages[i]))
            if (Text(c["id"]) is var id && !have.Contains(id)) Add(Answer(id!, Unknown));
    }

    /// <summary>One request and what it asks for. False: it has ended, for now.</summary>
    async Task<bool> Round() {
        Absorb();
        if (Size.Value >= Long) {
            await Compact();
            if (limit && !Cut) return Pause();
        }
        var reply = Cut ? null : await Think();
        if (reply is null || Cut) return false;
        var (message, usage) = (reply.Message!, reply.Usage ?? []);
        var calls = Calls(message);
        string text = PyText.Strip(Text(message["content"]) ?? "");
        if (calls.Count > 0 || text != "") Add(message);
        if (Count(usage["prompt_tokens"]) is not 0 and var sent) Size = new(sent + Count(usage["completion_tokens"]), true);
        crew.Hooks.Trail(this, new() {
            ["kind"] = "reply", ["message"] = message.DeepClone(), ["finish"] = reply.Finish, ["ms"] = reply.Ms, ["usage"] = usage.DeepClone(),
        });
        if (calls.Count > 0) {
            odd = 0;
            if (await Use(calls, reply.Broken ?? [])) return false;
        } else if (Unheard()) {
            // It was not told of that when it wrote its result.
        } else if (text != "" && reply.Finish != "length") {
            return Finish("done", text);
        } else {
            if (++odd == Odds) return Finish("failed", Lang.Of("模型几次都没有给出完整的回答，停下了", "Stopped because the model failed several times to give a complete answer"));
            Add(Said("user", Lang.Of($"（程序提示，不是用户的话）刚才的输出{(reply.Finish == "length" ? "太长，没有写完" : "是空的")}。"
                + "还没做完就接着做，长内容分几次写；做完了就用一小段话说明结果",
                $"(Note from the program, not the user's words) Your last output was {(reply.Finish == "length" ? "too long and was cut off" : "empty")}. "
                + "If you are not done, go on, and write long content in several parts; if you are done, state the result in a short paragraph")));
        }
        return !limit || Cut || Pause();
    }

    bool Finish(string state, string text) {
        (State, Result, Action) = (state, text, null);
        if (state == "done") Question = null;
        Look();
        Save();
        crew.Push(this, "result", Short(text), Then);
        return false;
    }

    void Ask(string question, string? call = null) {
        (State, Question, Asked, Action) = ("asking", question, call, null);
        Save();
        crew.Push(this, "question", Short(question));
    }

    bool Pause() {
        Locked = true;
        Ask(LimitText);
        return false;
    }

    public bool Unheard() => Mail.Count > Heard;

    /// <summary>What it was told goes after the results of a round; the first of it is the answer it waits for.</summary>
    void Absorb() {
        List<Letter> news = [.. Mail.Skip(Heard)];
        if (news.Count == 0) return;
        if (news.Exists(t => t.Keep)) Question = null;
        if (!string.IsNullOrEmpty(Asked)) {
            var (first, call) = (news[0], Asked);
            news.RemoveAt(0);
            Asked = null;
            Heard++;
            Add(Answer(call, first.Text + first.Note));
        }
        if (news.Count == 0) return;
        Heard += news.Count;
        Add(Said("user", string.Join("\n\n", news.Select(t => t.Text))));
    }

    /// <summary>The model's reply; null if stopped or, with the state set, given up.</summary>
    async Task<ChatReply?> Think() {
        string why = "";
        string? said = null;
        foreach (double? pause in (double?[])[.. crew.Pace.RetryS, null]) {
            var reply = await Request();
            if (reply is null or { Message.Count: > 0 }) return reply;
            (why, said) = (reply.Finish ?? "None", reply.Said);
            crew.Hooks.Trail(this, new() { ["kind"] = "failed", ["why"] = why });
            if (Refused.ContainsKey(why) || pause is not double s) break;
            await UnlessCut(async cancel => {
                await Async.Delay(TimeSpan.FromSeconds(s), cancel);
                return true;
            });
            if (Cut) return null;
        }
        Finish("failed", Lang.Of($"{Refused.GetValueOrDefault(why, "连不上模型服务，或它一直太忙")}（{why}），停下了，还没做完。做过的都留着，可以接着做{HostText.Says(said)}",
            $"{Refused.GetValueOrDefault(why, "Can't reach the model service, or it is still too busy")} ({why}). Stopped before it was done. What was done is kept, and it can go on from there{HostText.Says(said)}"));
        return null;
    }

    async Task<ChatReply?> Request(JsonObject? more = null, string purpose = "work") {
        if (crew.Hooks.Model() is not { } model) return new(Finish: "no-key");
        List<JsonObject> messages = [.. Messages.Select(Sendable)];
        if (more is not null) messages.Add(more);
        var tools = new JsonArray([.. kit!.Schemas.Select(s => s?.DeepClone()), TellMain()]);
        var (_, reply) = await UnlessCut(cancel => model.Chat(messages, tools, purpose: purpose, cancel: cancel));
        if (reply?.Usage is { Count: > 0 } usage) {
            Tokens += Count(usage["prompt_tokens"]) + Count(usage["completion_tokens"]);
            limit = crew.Hooks.Spend(crew, usage) || limit;
        }
        return reply;
    }

    /// <summary>What it returns, or nothing if this was stopped and it did not end within the grace.</summary>
    /// <param name="grace">Seconds. With them it is a tool: it sees by itself that it is stopped, and is not cancelled.</param>
    async Task<(bool Done, T? Value)> UnlessCut<T>(Func<CancellationToken, Task<T>> todo, double grace = 0) {
        var cancel = new CancellationTokenSource();
        var task = todo(cancel.Token);
        try {
            await Async.WhenAny(task, cut.Wait());
            if (!task.IsCompleted && grace > 0) await Async.WhenAny(task, Async.Delay(TimeSpan.FromSeconds(grace), cancel.Token));
            if (task.IsCompleted) return (true, await task);
        } finally {
            cancel.Cancel();
        }
        if (grace == 0) await Async.WhenAny(task, Async.Delay(1000));
        return default;
    }

    // ---------- tools ----------

    /// <summary>Every call gets a result, but for a question: its answer will be that. True if it asked one.</summary>
    async Task<bool> Use(List<JsonObject> calls, IReadOnlyList<string> broken) {
        (string Call, string Text)? asked = null;
        var shots = new List<string>();
        foreach (var c in calls) {
            string id = Text(c["id"])!, name = Text(c["function"]!["name"])!, result;
            var args = (JsonObject)PyJson.Parse(Text(c["function"]!["arguments"])!)!;
            if (Cut) {
                result = StoppedText;
            } else if (asked is not null) {
                result = Lang.Of("没有执行，先等提问的回答", "Not done: wait for the answer to your question first");
            } else if (limit) {
                result = Lang.Of("没有执行，用量到上限了", "Not done: the usage limit was reached");
            } else if (broken.Contains(id)) {
                result = Lang.Of("没有执行：参数不是完整的 JSON 对象。内容太长时分几次写",
                    "Not done: the parameters are not a complete JSON object. If the content is too long, write it in several parts");
            } else if (name == "tell_main") {
                var wait = args["wait"]?.GetValueKind();
                if (Text(args["text"]) is not { } text || PyText.Strip(text) == "" || wait is not (JsonValueKind.True or JsonValueKind.False)) {
                    result = Lang.Of("没有发出：text 要写内容，wait 要填 true 或 false", "Not sent: text must have content, and wait must be true or false");
                } else if (wait == JsonValueKind.False) {
                    crew.Push(this, "note", Short(text));
                    result = Lang.Of("已告诉主 Agent，接着做", "The main agent has been told; go on");
                } else if (Unheard()) {
                    result = Lang.Of("没有发出，刚收到新消息。看完还需要问再问", "Not sent: a new message just came in. Read it, and ask only if you still need to");
                } else if (shots.Count > 0) {   // they can only follow after all results, and this one would be missing
                    result = Lang.Of("没有发出，先看这次的附图，还需要问再问", "Not sent: look at the pictures attached this time first, and ask only if you still need to");
                } else {
                    asked = (id, text);
                    continue;
                }
            } else {
                (result, var pictures) = await Call(name, args);
                foreach (string p in pictures) {
                    var shot = await Shot(p);
                    if (shot is not null) shots.Add(shot);
                    result += shot is not null ? Lang.Of($"\n（附图 {shots.Count}）", $"\n(Attached: picture {shots.Count})") : Lang.Of($"\n（图片打不开：{p}）",
                        $"\n(The picture cannot be opened: {p})");
                }
            }
            Add(Answer(id, result));
        }
        if (shots.Count > 0)
            Add(new() {
                ["role"] = "user",
                ["content"] = new JsonArray([
                    new JsonObject { ["type"] = "text", ["text"] = Lang.Of($"上面工具结果的附图，共 {shots.Count} 张，按编号排列",
                        $"Attached to the tool results above: {Lang.Count(shots.Count, "picture")}, in the order of their numbers") },
                    .. shots.Select(s => new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "file:" + s } }),
                ]),
            });
        if (asked is { } q) Ask(q.Text, q.Call);   // nothing was awaited since, so it has not been stopped either
        return asked is not null;
    }

    /// <summary>What to tell the model, and the paths of pictures.</summary>
    async Task<(string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject args) {
        string key = name + PyJson.Write(args, ascii: true, sorted: true);
        same = (key, same.Key == key ? same.Times + 1 : 1);
        if (Changing.Contains(name) && !await MayStart()) return (Cut ? StoppedText : NewMessage, []);
        Doing(name, args);
        if (name == "run" && args["changes"] is JsonArray changes)
            foreach (var (p, was) in changes.Select(Text).OfType<string>().Select(p => (p, Stamp(p))).ToList()) declared[p] = was;
        // What is only waited for can be left at once, a command that has begun is not cut short by what was said.
        // One that did not end in time stays stopped, also once the worker is at something else.
        var mine = cut;
        Func<bool> stopped = name != "wait_run" ? () => mine.IsSet : () => mine.IsSet || Unheard();
        (bool Ok, string Text, IReadOnlyList<string> Pictures) done;
        try {
            Func<bool, Task<bool>> mayStart = async words => !mine.IsSet && await MayStart(words);
            (bool ended, done) = await UnlessCut(_ => kit!.Call(name, args, this, mayStart, stopped), crew.Pace.GraceS);
            if (!ended) done = (false, Unknown, []);
        } catch (Exception e) {
            Console.Error.WriteLine(e);
            done = (false, Lang.Of($"执行失败：{Kind(e)}", $"Failed: {Kind(e)}"), []);
        }
        var (ok, text, pictures) = done;
        if (ok && Text(args["path"]) is { } path) {
            if (name is "write" or "edit" or "restore") {
                Touch(path);
            } else if (name == "read" && PyText.Lower(LastPart(path)) == "skill.md" && !Skills.Contains(path)) {
                Skills.Add(path);
                Save();
            }
        }
        Look();
        if (same.Times is RemindFirst or RemindAgain && name != "wait_run")
            text += Lang.Of($"\n（程序提示：同样的调用已经连续 {same.Times} 次。结果不会因为重复而改变，换个办法，或说明卡在哪里）",
                $"\n(Note from the program: this is the same call {same.Times} times in a row. Repeating it will not change the result; try another way, or say where you are stuck)");
        text = Encoding.UTF8.GetString(Utf8.GetBytes(text));   // half a character of a file name could not be sent
        crew.Hooks.Trail(this, new() { ["kind"] = "tool", ["name"] = name, ["args"] = args.DeepClone(), ["ok"] = ok, ["text"] = text });
        return (text, pictures);
    }

    static string LastPart(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    /// <summary>Which of the files its commands named did change. One in the background may get to it later.</summary>
    void Look() {
        foreach (string path in declared.Keys.ToList())
            if (Stamp(path) is var now && now != declared[path]) {
                declared[path] = now;
                Touch(path);
            }
    }

    /// <summary>Whether something that changes things may begin now.</summary>
    /// <param name="words">What came in meanwhile counts against it, so whoever is speaking or typing is heard out first
    /// (as Session.MayStart).</param>
    async Task<bool> MayStart(bool words = true) {
        while (words && crew.Held && !Unheard() && !Cut) await crew.Moved.Wait();
        return !Cut && !(words && Unheard());
    }

    void Doing(string name, JsonObject args) {
        string action = DoingWhat.GetValueOrDefault(name, Lang.Of("正在做", "Working"));
        if (Text(args["path"]) is { } path) action += " " + (LastPart(path.TrimEnd('\\', '/')) is { Length: > 0 } last ? last : path);
        if (action == Action) return;
        Action = action;
        crew.Stir();
    }

    /// <summary>type(e).__name__, for what Python has another name for.</summary>
    internal static string Kind(Exception e) => e switch {
        ToolError => "ValueError",
        _ when FileErrors.Missing(e) => "FileNotFoundError",
        _ when FileErrors.Denied(e) => "PermissionError",
        _ when FileErrors.Any(e) => "OSError",
        TimeoutException => "TimeoutError",
        KeyNotFoundException => "KeyError",
        InvalidOperationException => "RuntimeError",
        _ => e.GetType().Name,
    };
}
