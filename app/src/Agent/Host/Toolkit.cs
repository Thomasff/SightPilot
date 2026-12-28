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
    static string PathAbout => Lang.Of("完整路径", "Full path");

    /// <summary>Made anew each time, as they follow the language, and for whoever puts them into a request.</summary>
    static JsonArray All => [
        Tool("read", Lang.Of("读文本文件，返回带行号的内容（“3| ”是行号，不是内容）。也能看图片文件，图会附在后面",
                "Read a text file; returns its content with line numbers (“3| ” is the line number, not content). It can also show picture files; the picture is attached after the results"),
            ["path"], ("path", "string", PathAbout),
            ("start", "integer", Lang.Of("从第几行", "First line to read")), ("end", "integer", Lang.Of("到第几行", "Last line to read"))),
        Tool("list", Lang.Of("列出目录，或按 * 和 ** 通配符找文件", "List a folder, or find files with the wildcards * and **"),
            ["path"], ("path", "string", Lang.Of("目录或通配符", "Folder or wildcard pattern"))),
        Tool("search", Lang.Of("在文件内容里找，返回文件、行号和那一行", "Search inside files; returns the file, the line number and that line"),
            ["path", "text"], ("path", "string", Lang.Of("目录、文件或通配符", "Folder, file or wildcard pattern")), ("text", "string", Lang.Of("要找的文字", "Text to find")),
            ("regex", "boolean", Lang.Of("text 是正则", "text is a regular expression"))),
        Tool("write", Lang.Of("新建文件（缺的上级目录会自动建好）或整体覆写。覆写前要完整 read 过",
                "Create a file (missing parent folders are created automatically) or overwrite one as a whole. Before overwriting, you must have read all of it with read"),
            ["path", "content"], ("path", "string", PathAbout), ("content", "string", Lang.Of("全部内容", "The whole content"))),
        Tool("edit", Lang.Of("把文件里唯一的一段原文换成新文", "Replace a passage that occurs only once in the file with new text"),
            ["path", "old", "new"], ("path", "string", PathAbout),
            ("old", "string", Lang.Of("原文，逐字取自 read 的结果，不含行号", "The original passage, copied word for word from the result of read, without line numbers")),
            ("new", "string", Lang.Of("新文", "The new text")), ("all", "boolean", Lang.Of("原文出现多次时全部换掉", "If the passage occurs several times, replace them all"))),
        Tool("restore", Lang.Of("把文件恢复到最近一次修改之前。要撤回时用它，不要凭记忆改回去",
                "Put a file back to how it was before its latest change. Use this to revert; do not change it back from memory"),
            ["path"], ("path", "string", PathAbout)),
        Tool("run", Lang.Of("执行命令。系统会自动检查，只有危险或拿不准的才弹窗问用户。60 秒没跑完会转到后台接着跑，结果里写明编号。只写任务需要的事；"
                + "用户没同意的，不要换个写法再试。名称像密钥或值里带密码的环境变量不会传给命令",
                "Run a command. The system checks it automatically, and a popup asks the user only if it is dangerous or in doubt. If it has not finished after 60 seconds, it goes on "
                + "in the background, and the result gives its id. Write only what the task needs; what the user did not allow must not be tried again in another form. "
                + "Environment variables whose name looks like a key or whose value contains a password are not passed to the command"),
            ["command", "cwd"],
            ("command", "string", Lang.Of("PowerShell 语句，本身就在 Windows PowerShell 5.1 里执行：不要再套一层 powershell -Command，也不要先写成脚本文件再运行，也没有 && 和 ||",
                "PowerShell statements, which already run in Windows PowerShell 5.1: do not wrap them in another powershell -Command or write them to a script file first and run that, and there is no && or ||")),
            ("cwd", "string", Lang.Of("在哪个文件夹里运行", "The folder to run it in")),
            ("changes", "array", Lang.Of("会改动的已有文件的完整路径，好先存一份原文。能用 write、edit 改的就用它们",
                "Full paths of the existing files it will change, so that the originals are saved first. If write or edit can make the change, use them")),
            ("bg", "boolean", Lang.Of("不用等结果，直接放到后台", "No need to wait for the result; put it in the background right away"))),
        Tool("wait_run", Lang.Of("等后台的命令跑完，最多 10 分钟", "Wait for a background command to finish, 10 minutes at most"),
            ["run"], ("run", "string", Lang.Of("命令编号，如 r1", "The id of the command, such as r1"))),
        Tool("end_run", Lang.Of("结束后台的命令。只在它卡住或不再需要时用", "End a background command. Use it only if the command is stuck or no longer needed"),
            ["run"], ("run", "string", Lang.Of("命令编号", "The id of the command"))),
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

    public JsonArray Schemas => All;

    /// <summary>The context is about to be summed up.</summary>
    public string Compacted(IReadOnlyList<string> files) {
        Tools!.Seen.Clear();
        return skills?.Loaded(files) ?? "";
    }

    public async Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject? args, Worker worker, Func<bool, Task<bool>> mayStart, Func<bool> stopped) {
        var want = All.Select(t => t!["function"]!).FirstOrDefault(f => f["name"]!.GetValue<string>() == name)?["parameters"];
        if (want is null) return (false, Lang.Of($"没有 {name} 这个工具", $"There is no tool named {name}"), []);
        var given = new JsonObject((args ?? []).Where(p => p.Value is not null).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value!.DeepClone())));
        var props = want["properties"]!.AsObject();
        string[] wrong = [.. want["required"]!.AsArray().Select(k => k!.GetValue<string>()).Where(k => !given.ContainsKey(k)),
            .. given.Where(p => props[p.Key] is not { } about || !Fits(p.Value!, about["type"]!.GetValue<string>())).Select(p => p.Key)];
        if (wrong.Length > 0) return (false, Lang.Of("参数不对：", "Wrong parameters: ") + string.Join(Lang.Of("、", ", "), wrong), []);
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
            return (false, Lang.Of("执行失败：", "Failed: ") + Tools.ErrorName(e), []);
        }
        if (Personal.Any(p => got.Text.Contains(p, StringComparison.Ordinal))) return (false, Lang.Of("输出含个人信息，未返回",
            "The output contains personal information and is not returned"), []);
        return (true, got.Text, got.Path is { } path ? [path] : []);
    }
}
