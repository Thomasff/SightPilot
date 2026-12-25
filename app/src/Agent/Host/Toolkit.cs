using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What a job needs of the tools it works with; tests stand in for it.</summary>
public interface IKit {
    JsonArray Schemas { get; }
    /// <summary>What it read must be read again before it is written. The skills among the files are returned, to stay in the context.</summary>
    string Compacted(IReadOnlyList<string> files);
    /// <summary>args: null where the model wrote no JSON object.</summary>
    Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject? args, Worker worker, Func<bool, Task<bool>> mayStart, Func<bool> stopped);
    string UnderWay();
    Task LetGo();
}

/// <summary>What one job works with, see Crew: toolkit.Toolkit.</summary>
/// <param name="rules">The user's rules as told to the reviewer of commands.</param>
public sealed class Toolkit(string who, Tools tools, Shell shell, IAsk ui, IReadOnlyList<string> personal, Func<string> rules, Skills? skills = null)
    : CommandRunner(who, JobChars, tools, shell, ui, personal, rules), IKit {
    const string PathAbout = "完整路径";

    static readonly JsonArray All = [
        Tool("read", "读文本文件，返回带行号的内容（“3| ”是行号，不是内容）。也能看图片文件，图会附在后面", ["path"], ("path", "string", PathAbout),
            ("start", "integer", "从第几行"), ("end", "integer", "到第几行")),
        Tool("list", "列出目录，或按 * 和 ** 通配符找文件", ["path"], ("path", "string", "目录或通配符")),
        Tool("search", "在文件内容里找，返回文件、行号和那一行", ["path", "text"], ("path", "string", "目录、文件或通配符"), ("text", "string", "要找的文字"),
            ("regex", "boolean", "text 是正则")),
        Tool("write", "新建文件（缺的上级目录会自动建好）或整体覆写。覆写前要完整 read 过", ["path", "content"], ("path", "string", PathAbout), ("content", "string", "全部内容")),
        Tool("edit", "把文件里唯一的一段原文换成新文", ["path", "old", "new"], ("path", "string", PathAbout), ("old", "string", "原文，逐字取自 read 的结果，不含行号"),
            ("new", "string", "新文"), ("all", "boolean", "原文出现多次时全部换掉")),
        Tool("restore", "把文件恢复到最近一次修改之前。要撤回时用它，不要凭记忆改回去", ["path"], ("path", "string", PathAbout)),
        Tool("run", "执行命令。系统会自动检查，只有危险或拿不准的才弹窗问用户。60 秒没跑完会转到后台接着跑，结果里写明编号。只写任务需要的事；"
            + "用户没同意的，不要换个写法再试。名称像密钥或值里带密码的环境变量不会传给命令", ["command", "cwd"],
            ("command", "string", "PowerShell 语句，本身就在 Windows PowerShell 5.1 里执行：不要再套一层 powershell -Command，也没有 && 和 ||"),
            ("cwd", "string", "在哪个文件夹里运行"), ("changes", "array", "会改动的已有文件的完整路径，好先存一份原文。能用 write、edit 改的就用它们"),
            ("bg", "boolean", "不用等结果，直接放到后台")),
        Tool("wait_run", "等后台的命令跑完，最多 10 分钟", ["run"], ("run", "string", "命令编号，如 r1")),
        Tool("end_run", "结束后台的命令。只在它卡住或不再需要时用", ["run"], ("run", "string", "命令编号")),
    ];

    static JsonObject Tool(string name, string about, string[] needs, params (string Name, string Kind, string About)[] fields) {
        var props = new JsonObject();
        foreach (var (field, kind, text) in fields) {
            var one = new JsonObject { ["type"] = kind, ["description"] = text };
            if (kind == "array") one["items"] = new JsonObject { ["type"] = "string" };
            props[field] = one;
        }
        return new() {
            ["type"] = "function",
            ["function"] = new JsonObject {
                ["name"] = name,
                ["description"] = about,
                ["parameters"] = new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = new JsonArray([.. needs.Select(n => JsonValue.Create(n))]) },
            },
        };
    }

    /// <summary>A copy each time, for whoever puts it into a request.</summary>
    public JsonArray Schemas => (JsonArray)All.DeepClone();

    /// <summary>The context is about to be summed up.</summary>
    public string Compacted(IReadOnlyList<string> files) {
        Tools!.Seen.Clear();
        return skills?.Loaded(files) ?? "";
    }

    public async Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject? args, Worker worker, Func<bool, Task<bool>> mayStart, Func<bool> stopped) {
        var want = All.Select(t => t!["function"]!).FirstOrDefault(f => f["name"]!.GetValue<string>() == name)?["parameters"];
        if (want is null) return (false, $"没有 {name} 这个工具", []);
        var given = new JsonObject((args ?? []).Where(p => p.Value is not null).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value!.DeepClone())));
        var props = want["properties"]!.AsObject();
        string[] wrong = [.. want["required"]!.AsArray().Select(k => k!.GetValue<string>()).Where(k => !given.ContainsKey(k)),
            .. given.Where(p => props[p.Key] is not { } about || !Fits(p.Value!, about["type"]!.GetValue<string>())).Select(p => p.Key)];
        if (wrong.Length > 0) return (false, "参数不对：" + string.Join('、', wrong), []);
        var (ok, text, pictures) = await Do(name, given, worker, mayStart, stopped);
        return (ok, News() is { Length: > 0 } news ? $"{text}\n\n{news}" : text, pictures);
    }

    static bool Fits(JsonNode value, string kind) => kind switch {
        "string" => value.GetValueKind() == JsonValueKind.String,
        "integer" => Whole(value),
        "boolean" => value.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        _ => value is JsonArray a && a.All(x => x?.GetValueKind() == JsonValueKind.String),
    };

    /// <summary>Written as a whole number: 1.0 is none.</summary>
    static bool Whole(JsonNode value) => value.GetValueKind() == JsonValueKind.Number && !PyJson.Write(value).AsSpan().ContainsAny(".eENI");

    /// <summary>A line number; beyond int no file has any.</summary>
    static int? Line(JsonNode? value) => value is null ? null : (int)BigInteger.Min(int.MaxValue, BigInteger.Max(int.MinValue, BigInteger.Parse(PyJson.Write(value))));

    async Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Do(string name, JsonObject args, Worker worker, Func<bool, Task<bool>> mayStart, Func<bool> stopped) {
        string S(string key) => args[key]!.GetValue<string>();
        bool B(string key) => args[key]?.GetValue<bool>() == true;
        switch (name) {
            case "run":
                var (ran, note, _) = await Run(args, worker.Words, mayStart, stopped);
                return (ran, note, []);
            case "wait_run":
                var waited = await WaitRun(args, stopped);
                return (waited.Ok, waited.Note, []);
            case "end_run":
                var (run, wrong) = FindRun(args);
                if (run is null) return (false, wrong, []);
                await Shell!.Runs.End(run, "model");
                return (true, Result(run), []);
        }
        Told got;
        try {
            got = await Task.Run(() => name switch {
                "read" => Tools!.Read(S("path"), Line(args["start"]), Line(args["end"])),
                "list" => Tools!.List(S("path")),
                "search" => Tools!.Search(S("path"), S("text"), B("regex")),
                "write" => Tools!.Write(S("path"), S("content")),
                "edit" => Tools!.Edit(S("path"), S("old"), S("new"), B("all")),
                _ => Tools!.Restore(S("path")),
            });
        } catch (ToolError e) {
            return (false, e.Message, []);
        } catch (Exception e) when (FileErrors.Any(e)) {
            return (false, "执行失败：" + Tools.ErrorName(e), []);
        }
        if (Personal.Any(p => got.Text.Contains(p, StringComparison.Ordinal))) return (false, "输出含个人信息，未返回", []);
        return (true, got.Text, got.Path is { } path ? [path] : []);
    }
}
