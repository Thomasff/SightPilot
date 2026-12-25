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
    public const string RunDoc = """
        {"do":"run","command":"PowerShell 语句","cwd":"工作目录"} 执行命令。系统会自动检查，只有危险或拿不准的才弹窗问用户，所以命令比操作界面更直接可靠时就用它。command 本身就在 Windows PowerShell 5.1 里执行：不要再套一层 powershell -Command，也没有 && 和 ||。只写任务需要的事，不要顺手多做；用户没同意的，不要换个写法再试。名称像密钥或值里带密码的环境变量不会传给命令
        命令会改已有的文件时，加 "changes":["完整路径", ...] 写明是哪些，好先存一份原文，用户才能撤回。能用 write、edit 改的就用它们
        60 秒没跑完会转到后台接着跑，结果里写明编号和已有的输出。预计很久、不用等结果的（如启动服务），加 "bg":true 直接放到后台。后台的命令跑完会告诉你
        {"do":"wait","run":"r1"} 等后台的命令跑完，最多 10 分钟，用户说话会提前返回；要单独用
        {"do":"end_run","run":"r1"} 结束后台的命令。只在用户要求，或输出表明它卡住时用；用户补充信息不是结束它的理由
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
        if (!Replies.Truthy(a["cwd"]))   // models leave it out, and do so again unless told
            return (false, "没有执行：缺 cwd，写明在哪个文件夹里运行，要在能写的位置里", []);
        if (Text(a["command"]) is not { Length: > 0 } command || Text(a["cwd"]) is not { } folder || !Flag(a["bg"]) || changes is not JsonArray list || list.Any(n => Text(n) is null))
            return (false, "动作格式不对", []);
        string[] names = [.. list.Select(n => Text(n)!)];
        string place;
        try {   // off the loop: the user may have to be asked to trust the folder
            place = await Task.Run(() => tools!.Place(command, folder));
        } catch (ToolError e) {
            return (false, e.Message, []);
        }
        if (s.Runs.Live().Count >= Runs.Most) return (false, $"已经有 {Runs.Most} 条命令在跑，等一条跑完或结束一条再试", []);
        string cwd = PyPath.AbsPath(folder);
        var v = await Permit(command, cwd, words, mayStart, stopped);
        if (v is null) return (false, "用户刚说了话或停止了任务", new() { ["void"] = true });
        var info = new JsonObject { ["by"] = v.By, ["why"] = v.Why, ["review_ms"] = v.Ms };
        if (v.Error != "") return (false, $"命令有语法错误（Windows PowerShell 5.1），没有执行：{v.Error}", info);
        if (v.Ok != true) return (false, "已拦截：用户没有同意执行这条命令", info);
        string turn = tools!.Turn;
        Run run;
        try {
            if (names.Length > 0) {
                await Task.Run(() => tools.Before(names, turn));
                if (stopped()) {   // that may take a while
                    await Task.Run(() => tools.After(names, turn));
                    return (false, "没有执行：用户刚说了话或停止了任务", info);
                }
            }
            run = await s.Runs.Start(command, place, v.Reads, s.Owner, s.Out);
        } catch (Exception e) when (e is ToolError || FileErrors.Any(e)) {
            if (names.Length > 0) await Task.Run(() => tools.After(names, turn));   // nothing was changed after all
            return (false, e is ToolError ? $"没有执行：{e.Message}" : $"没能启动：{e.Message}", info);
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
        return (true, Result(run), info);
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
                v = new Verdict { Why = "要运行的脚本一直在变", Reads = v.Reads };
                break;
            }
        } else {
            v = new Verdict { Reads = (await s.Reviewer.Look(command, cwd)).Reads };
        }
        v = new Verdict { Why = v.By == "local" ? v.Why : "模型拿不准：" + v.Why, By = "user", Reads = v.Reads, Ms = v.Ms };
        v.Ok = await Task.Run(() => ui.AllowCommand(command, cwd, v.Why)) != Answer.No;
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
        return personal.Any(p => text.Contains(p, StringComparison.Ordinal)) ? text.Split('\n')[0] + "\n输出含个人信息，未返回" : text;
    }

    /// <summary>What to tell of the commands still running when the user speaks.</summary>
    public string UnderWay() =>
        string.Join('\n', OwnRuns().Where(r => !r.Over.IsCompleted).Select(r => $"后台命令 {r.Id}（{Runs.Brief(r.Command)}）：{Result(r, TailChars)}"));

    /// <summary>What to tell of commands that ended in the background, once.</summary>
    public string News() {
        var ended = OwnRuns().Where(r => r.Away && r.Over.IsCompleted && !r.Told).ToList();
        return string.Join('\n', ended.Select(r => $"后台命令 {r.Id}（{Runs.Brief(r.Command)}）结束了，用时 {Runs.Span(r.Seconds())}：{Result(r)}"));
    }

    /// <summary>The command an action names, or what is wrong with it.</summary>
    public (Run? Run, string Wrong) FindRun(JsonObject a) {
        var run = OwnRuns().Find(r => r.Id == Text(a["run"]));
        return (run, run is null ? $"没有编号为 {Text(a["run"]) ?? Repr(a["run"])} 的命令" : "");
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
