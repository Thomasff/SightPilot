using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>How a task runs commands: toolkit.Shell. Runs: those of the whole app; Owner: the conversation. Review: whether they are
/// reviewed, as opposed to each being asked about. Out: the folder for output too long to be told, or null.</summary>
public sealed record Shell(Runs Runs, Reviewer Reviewer, string? Owner, Func<bool> Review, string? Out = null);

/// <summary>Runs commands and tells of them: toolkit.Commands, there a base class of both the executor and a job's tools.</summary>
/// <param name="who">"" for the main agent, else the id of the job: each hears only of the commands it started.</param>
/// <param name="most">Characters of a command's output told.</param>
/// <param name="personal">Text that never goes to the model.</param>
/// <param name="rules">The user's rules as told to the reviewer of commands.</param>
public class CommandRunner(string who, int most, Tools? tools, Shell? shell, IAsk ui, IReadOnlyList<string> personal, Func<string> rules) {
    public const int MainChars = 4000, JobChars = FileText.OutChars;   // of a command's output: the main agent has less room
    public static string RunDoc => Lang.Of(RunDocZh, RunDocEn);
    const string RunDocZh = """
        {"do":"run","command":"PowerShell 语句","cwd":"工作目录"} 执行命令。系统会自动检查，只有危险或拿不准的才弹窗问用户，所以命令比操作界面更直接可靠时就用它。command 本身就在 Windows PowerShell 5.1 里执行：不要再套一层 powershell -Command，也不要先写成脚本文件再运行，也没有 && 和 ||。只写任务需要的事，不要顺手多做；用户没同意的，不要换个写法再试。不涉及某个文件夹的命令不用写 cwd，会在这个对话的临时文件夹里运行，中间文件也放在那里，路径是 $PWD；不要拿记忆目录当 cwd。名称像密钥或值里带密码的环境变量不会传给命令
        命令会改已有的文件时，加 "changes":["完整路径", ...] 写明是哪些，好先存一份原文，用户才能撤回。能用 write、edit 改的就用它们
        60 秒没跑完会转到后台接着跑，结果里写明编号和已有的输出。预计很久、不用等结果的（如启动服务），加 "bg":true 直接放到后台。后台的命令跑完会告诉你
        {"do":"wait","run":"r1"} 等后台的命令跑完，最多 10 分钟，用户说话会提前返回；要单独用
        {"do":"end_run","run":"r1"} 结束后台的命令。只在用户要求，或输出表明它卡住时用；用户补充信息不是结束它的理由
        """;
    const string RunDocEn = """
        {"do":"run","command":"PowerShell statements","cwd":"working directory"} runs a command. The system checks it automatically, and a popup asks the user only if it is dangerous or in doubt, so use a command whenever it is more direct and reliable than operating the interface. command itself already runs in Windows PowerShell 5.1: do not wrap it in another powershell -Command or write it to a script file first and run that, and there is no && or ||. Write only what the task needs, and do not do extra things along the way; what the user did not allow must not be tried again in another form. A command that is not about some folder needs no cwd: it runs in the temporary folder of this chat, which is also the place for intermediate files; its path is $PWD. Do not use the memory folder as cwd. Environment variables whose name looks like a key or whose value contains a password are not passed to the command
        If the command will change existing files, add "changes":["full path", ...] to say which ones, so that the originals are saved first and the user can revert. If write or edit can make the change, use them
        If it has not finished after 60 seconds, it goes on in the background, and the result gives its id and the output so far. If it is expected to take long and you need not wait for the result (such as starting a service), add "bg":true to put it in the background right away. You are told when a background command finishes
        {"do":"wait","run":"r1"} waits for a background command to finish, 10 minutes at most, and returns early if the user speaks; use it on its own
        {"do":"end_run","run":"r1"} ends a background command. Use it only if the user asks for it or the output shows that it is stuck; the user adding information is no reason to end it
        """;
    readonly int most = most;
    const int PollMs = 50;
    const int Rechecks = 2;      // a script that changed since its review is reviewed again this often
    const int TailChars = 600;   // of a command's output, where the user cut in

    public string Who => who;
    public Tools? Tools => tools;
    public Shell? Shell => shell;
    protected IReadOnlyList<string> Personal => personal;
    /// <summary>R.WAIT_S and WAIT_RUN_S; tests are in more of a hurry.</summary>
    internal double WaitS = Runs.WaitS, WaitRunS = 600;

    /// <summary>The run action: whether it ran, a note for the model, and info for the log.</summary>
    /// <param name="mayStart">See Session.MayStart; true stands for words, as is the default there.</param>
    /// <param name="stopped">The user cut in.</param>
    /// <param name="leave">Something else needs looking at, so once it runs it goes on in the background.</param>
    public async Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) {
        var s = shell!;
        var changes = Replies.Truthy(a["changes"]) ? a["changes"] : new JsonArray();
        bool loose = !Replies.Truthy(a["cwd"]);   // models leave it out, and do so again unless told
        if (loose && tools!.Temp is null)
            return (false, Lang.Of("没有执行：缺 cwd，写明在哪个文件夹里运行，要在能写的位置里", "Not done: cwd is missing. Say in which folder to run it; it must be in a place you can write to"), []);
        if (Text(a["command"]) is not { Length: > 0 } command || (loose ? tools!.Temp : Text(a["cwd"])) is not { } folder || !Flag(a["bg"]) || changes is not JsonArray list || list.Any(n => Text(n) is null))
            return (false, Lang.Of("动作格式不对", "The action is malformed"), []);
        string[] names = [.. list.Select(n => Text(n)!)];
        string place;
        try {   // off the loop: the user may have to be asked to trust the folder
            place = await Task.Run(() => {
                if (loose) Directory.CreateDirectory(folder);
                return tools!.Place(command, folder);
            });
        } catch (Exception e) when (e is ToolError || FileErrors.Any(e)) {
            return (false, e.Message, []);
        }
        if (s.Runs.Live().Count >= Runs.Most) return (false, Lang.Of($"已经有 {Runs.Most} 条命令在跑，等一条跑完或结束一条再试",
            $"{Runs.Most} commands are already running. Wait for one to finish or end one, then try again"), []);
        string cwd = PyPath.AbsPath(folder);
        var v = await Permit(command, cwd, words, mayStart, stopped);
        if (v is null) return (false, Lang.Of("用户刚说了话或停止了任务", "The user has just spoken or stopped the task"), new() { ["void"] = true });
        var info = new JsonObject { ["by"] = v.By, ["why"] = v.Why, ["review_ms"] = v.Ms };
        if (v.Error != "") return (false, Lang.Of($"命令有语法错误（Windows PowerShell 5.1），没有执行：{v.Error}",
            $"The command has a syntax error (Windows PowerShell 5.1); not done: {v.Error}"), info);
        if (v.Ok != true) return (false, Lang.Of("已拦截：用户没有同意执行这条命令", "Blocked: the user did not allow: running this command"), info);
        string turn = tools!.Turn;
        Run run;
        try {
            if (names.Length > 0) {
                await Task.Run(() => tools.Before(names, turn));
                if (stopped()) {   // that may take a while
                    await Task.Run(() => tools.After(names, turn));
                    return (false, Lang.Of("没有执行：用户刚说了话或停止了任务", "Not done: the user has just spoken or stopped the task"), info);
                }
            }
            run = await s.Runs.Start(command, place, v.Reads, s.Owner, s.Out);
        } catch (Exception e) when (e is ToolError || FileErrors.Any(e)) {
            if (names.Length > 0) await Task.Run(() => tools.After(names, turn));   // nothing was changed after all
            return (false, e is ToolError ? Lang.Of($"没有执行：{e.Message}", $"Not done: {e.Message}") : Lang.Of($"没能启动：{e.Message}", $"Could not be started: {e.Message}"), info);
        }
        (run.By, run.Turn) = (who, turn);
        if (names.Length > 0) run.Noted = Note(run, names, turn);
        await FollowRun(run, () => stopped() || leave?.Invoke() == true, Replies.Truthy(a["bg"]) ? 0 : WaitS);
        if (!run.Over.IsCompleted) {
            if (await mayStart(false)) s.Runs.Leave(run);
            else await LetGo();   // the host did the same, but maybe before this one had started
            info["left"] = !Replies.Truthy(a["bg"]);
        } else {
            if (run.Noted is { } noted) await noted;
            if (string.IsNullOrEmpty(run.EndedBy)) info["code"] = run.Code is { } code ? (long)code : null;
        }
        return (true, (loose ? Lang.Of($"没有写 cwd，在临时文件夹 {place} 里运行。", $"No cwd was given, so it ran in the temporary folder {place}. ") : "") + Result(run), info);
    }

    static string? Text(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;

    /// <summary>in (None, True, False), to which 0 and 1 belong as well.</summary>
    static bool Flag(JsonNode? o) => o is null || o.GetValueKind() switch {
        JsonValueKind.True or JsonValueKind.False => true,
        JsonValueKind.Number => double.Parse(PyJson.Write(o), CultureInfo.InvariantCulture) is 0 or 1,
        _ => false,
    };

    /// <summary>Also when it ends long after Run() returned.</summary>
    async Task Note(Run run, string[] names, string turn) {
        await run.Over;
        await Task.Run(() => tools!.After(names, turn));
    }

    /// <summary>What the task comes to, or null if stopped() before; it is called off then.</summary>
    static async Task<T?> Unless<T>(Func<CancellationToken, Task<T>> todo, Func<bool> stopped) where T : class {
        using var off = new CancellationTokenSource();
        var task = todo(off.Token);
        try {
            while (!task.IsCompleted) {
                if (stopped()) return null;
                await Task.WhenAny(task, Task.Delay(PollMs));
            }
            return await task;
        } finally {
            off.Cancel();
            _ = task.ContinueWith(t => t.Exception, TaskScheduler.Default);   // nobody else looks at it any more
        }
    }

    /// <summary>A Verdict with Ok set if the command may run, by itself or since the user agreed; null if the user cut in.</summary>
    async Task<Verdict?> Permit(string command, string cwd, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped) {
        var s = shell!;
        Verdict? v = null;
        string? setting = null;
        if (s.Review()) {
            for (int left = Rechecks; ; left--) {
                try {
                    v = await Unless(cancel => s.Reviewer.Judge(command, cwd, words, rules(), () => ui.Checking(true), cancel), stopped);
                } finally {
                    ui.Checking(false);
                }
                if (v is null || v.Error != "") return v;
                if (v.Ok != true) break;
                if (!await mayStart(true)) return null;
                if (!Reviewer.Changed(v.Files)) return v;
                if (left > 0) continue;
                v = new Verdict { Why = Lang.Of("要运行的脚本一直在变", "The script to run keeps changing"), Reads = v.Reads };
                break;
            }
        } else {
            var look = await s.Reviewer.Look(command, cwd);
            v = new Verdict { Reads = look.Reads };
            if (look.Danger is null) setting = "commands";   // others are asked about either way
        }
        string why = v.Why, does = "";
        if (v.By != "local" && PyText.Len(v.Why) <= Reviewer.TellChars) (why, does) = (Lang.Of("模型拿不准能不能直接运行", "The model isn't sure whether it may run directly"), v.Why);
        if (v.Untold) {
            ui.Checking(true);
            try {
                if (await Unless(cancel => s.Reviewer.Tell(command, cwd, cancel), stopped) is not { } said) return null;
                does = said;
            } finally {
                ui.Checking(false);
            }
        }
        v = new Verdict { Why = v.By == "local" ? v.Why : Lang.Of("模型拿不准：", "The model isn't sure: ") + v.Why, By = "user", Reads = v.Reads, Ms = v.Ms };
        v.Ok = await Task.Run(() => ui.AllowCommand(command, cwd, why, setting, does)) != Answer.No;
        // What was said meanwhile is taken up afterwards; the user agreed all the same.
        return await mayStart(false) ? v : null;
    }

    /// <summary>Waits for a command, at most this long.</summary>
    static async Task FollowRun(Run run, Func<bool> stopped, double seconds) {
        double end = Clock.Now + seconds;
        while (!run.Over.IsCompleted && Clock.Now < end && !stopped()) await Task.WhenAny(run.Over, Task.Delay(PollMs));
    }

    public List<Run> OwnRuns() => shell is null ? [] : [.. shell.Runs.All.Where(r => r.Owner == shell.Owner && r.By == who)];

    /// <summary>Stopped: what only reads ends, the rest goes on in the background.</summary>
    public async Task LetGo() {
        foreach (var r in OwnRuns()) {
            if (r.Over.IsCompleted) continue;
            if (r.Reads) await shell!.Runs.End(r, "stop");
            else shell!.Runs.Leave(r);
        }
    }

    /// <summary>How a command stands, for the model.</summary>
    public string Result(Run run, int? most = null) {
        run.Told = run.Told || run.Over.IsCompleted;
        string text = run.Tell(most ?? this.most);
        // The same rule as for the view: nothing personal goes to the model.
        return personal.Any(p => text.Contains(p, StringComparison.Ordinal)) ? text.Split('\n')[0] + Lang.Of("\n输出含个人信息，未返回",
            "\nThe output contains personal information and is not returned") : text;
    }

    /// <summary>What to tell of the commands still running when the user speaks.</summary>
    public string UnderWay() =>
        string.Join('\n', OwnRuns().Where(r => !r.Over.IsCompleted).Select(r => Lang.Of($"后台命令 {r.Id}（{Runs.Brief(r.Command)}）：{Result(r, TailChars)}",
            $"Background command {r.Id} ({Runs.Brief(r.Command)}): {Result(r, TailChars)}")));

    /// <summary>What to tell of commands that ended in the background, once.</summary>
    public string News() {
        var ended = OwnRuns().Where(r => r.Away && r.Over.IsCompleted && !r.Told).ToList();
        return string.Join('\n', ended.Select(r => Lang.Of($"后台命令 {r.Id}（{Runs.Brief(r.Command)}）结束了，用时 {Runs.Span(r.Seconds())}：{Result(r)}",
            $"Background command {r.Id} ({Runs.Brief(r.Command)}) has ended after {Runs.Span(r.Seconds())}: {Result(r)}")));
    }

    /// <summary>The command an action names, or what is wrong with it.</summary>
    public (Run? Run, string Wrong) FindRun(JsonObject a) {
        var run = OwnRuns().Find(r => r.Id == Text(a["run"]));
        return (run, run is null ? Lang.Of($"没有编号为 {Text(a["run"]) ?? Repr(a["run"])} 的命令", $"There is no command with the id {Text(a["run"]) ?? Repr(a["run"])}") : "");
    }

    /// <summary>repr() of what json.loads() makes of it.</summary>
    static string Repr(JsonNode? o) => o switch {
        null => "None",
        JsonArray x => $"[{string.Join(", ", x.Select(Repr))}]",
        JsonObject x => $"{{{string.Join(", ", x.Select(p => $"{PyPattern.Repr(p.Key)}: {Repr(p.Value)}"))}}}",
        _ => o.GetValueKind() switch {
            JsonValueKind.String => PyPattern.Repr(o.GetValue<string>()),
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            _ => PyJson.Write(o) switch { "NaN" => "nan", "Infinity" => "inf", "-Infinity" => "-inf", var n => n },
        },
    };

    /// <summary>As Executor.WaitUntil.</summary>
    public async Task<Waited> WaitRun(JsonObject a, Func<bool> stopped) {
        var (run, wrong) = FindRun(a);
        if (run is null) return new(false, wrong, null);
        bool was = run.Over.IsCompleted;
        await FollowRun(run, stopped, WaitRunS);
        return new(true, Result(run), was ? "already" : run.Over.IsCompleted ? "met" : stopped() ? "stopped" : "timeout");
    }
}
