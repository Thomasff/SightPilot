using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// All the assistant of the memory page can do. Reading aside, every tool changes the draft only, which the user looks at
/// and saves. A refusal is a <see cref="UserError"/>, written for the model to go by.
/// </summary>
/// <param name="stop">After it no tool does anything any more.</param>
/// <param name="done">Told of each call that worked, in words for the user.</param>
public class MemoryTools(MemoryService memory, History history, CancellationToken stop, Action<string> done) {
    const int Recent = 10, MaxItems = 60;

    /// <summary>For the model: name, description and JSON schema of each. The names and fields are those the model has
    /// during a task (office.py), with a page or an id in place of a path.</summary>
    public static JsonArray Specs => Language.Now == Language.English ? SpecsEn : SpecsZh;

    static readonly JsonArray SpecsZh = [
        Spec("read", "读一页的全部规则和记忆，包括还没保存的改动", """{"page":{"type":"string","description":"prefs、flows、proposals 或 app:进程名"}}""", "page"),
        Spec("write", "新增一条记忆", """{"page":{"type":"string"},"group":{"type":"string","enum":["experience","preference"],"description":"软件的页才需要：experience 是操作经验，preference 是称呼与偏好"},"content":{"type":"string","description":"首行一句话写清什么时候用得上，细节从第二行写起"}}""", "page", "content"),
        Spec("edit", "把一条记忆里唯一的一段原文换成新文，原文逐字取自 read 的结果", """{"id":{"type":"string"},"old":{"type":"string"},"new":{"type":"string"}}""", "id", "old", "new"),
        Spec("delete", "删除一条记忆", """{"id":{"type":"string"}}""", "id"),
        Spec("rule", "新增、修改、开关或删除一条规则。不写 id 是新增；写 id 时没写的项保持不变。内置规则只能用 on 开关", """{"id":{"type":"string"},"what":{"type":"string","description":"一句话说明"},"names":{"type":"array","items":{"type":"string"},"description":"控件名里的词"},"keys":{"type":"array","items":{"type":"string"},"description":"能做到同一件事的快捷键，要列全，例如聊天软件里回车也会发送"},"app":{"type":"string","description":"只管这个软件；空字符串表示所有软件"},"then":{"type":"string","enum":["block","ask"],"description":"拦下（默认）或先问用户"},"on":{"type":"boolean"},"drop":{"type":"boolean","description":"true 表示删除"}}"""),
        Spec("words", "增删一页的常用词：语音识别照着写对的人名、群名、产品名等。写错的词用 remove 删旧的、add 加新的", """{"page":{"type":"string","description":"prefs（在哪个软件里都会说的词）或 app:进程名"},"add":{"type":"array","items":{"type":"string"}},"remove":{"type":"array","items":{"type":"string"}}}""", "page"),
        Spec("undo", "撤回一条还没保存的改动", """{"id":{"type":"string"}}""", "id"),
        Spec("history", "查最近的任务对话，只读。不写 id 列出最近几个，写 id 看其中一个", """{"id":{"type":"string"}}"""),
    ];

    static readonly JsonArray SpecsEn = [
        Spec("read", "Read all rules and memory of a page, including changes not saved yet", """{"page":{"type":"string","description":"prefs, flows, proposals or app:process name"}}""", "page"),
        Spec("write", "Add a memory entry", """{"page":{"type":"string"},"group":{"type":"string","enum":["experience","preference"],"description":"Only needed on an app's page: experience is a tip for operating it, preference is names & preferences"},"content":{"type":"string","description":"The first line says in one sentence when it is of use; details start on the second line"}}""", "page", "content"),
        Spec("edit", "Replace a passage that occurs only once in a memory entry with new text. Copy the old passage word for word from the result of read", """{"id":{"type":"string"},"old":{"type":"string"},"new":{"type":"string"}}""", "id", "old", "new"),
        Spec("delete", "Delete a memory entry", """{"id":{"type":"string"}}""", "id"),
        Spec("rule", "Add, change, turn on or off, or delete a rule. Without id it is a new one; with id, fields left out stay as they are. Built-in rules can only be turned on or off, with on", """{"id":{"type":"string"},"what":{"type":"string","description":"What it is for, in one sentence"},"names":{"type":"array","items":{"type":"string"},"description":"Words in the names of controls"},"keys":{"type":"array","items":{"type":"string"},"description":"Shortcuts that do the same thing. List them all: in a chat app, for example, Enter sends too"},"app":{"type":"string","description":"Covers only this app; an empty string means all apps"},"then":{"type":"string","enum":["block","ask"],"description":"Block it (default) or ask the user first"},"on":{"type":"boolean"},"drop":{"type":"boolean","description":"true deletes it"}}"""),
        Spec("words", "Add to or remove from the vocabulary of a page: names of people, groups, products and so on that speech recognition is to spell this way. For a misspelled word, remove the old one and add the new one", """{"page":{"type":"string","description":"prefs (words said in every app) or app:process name"},"add":{"type":"array","items":{"type":"string"}},"remove":{"type":"array","items":{"type":"string"}}}""", "page"),
        Spec("undo", "Take back a change that is not saved yet", """{"id":{"type":"string"}}""", "id"),
        Spec("history", "Look up recent task conversations, read only. Without id it lists the latest few; with id it shows one of them", """{"id":{"type":"string"}}"""),
    ];

    static JsonObject Spec(string name, string about, string fields, params string[] required) => new() {
        ["name"] = name, ["description"] = about,
        ["parameters"] = new JsonObject {
            ["type"] = "object", ["properties"] = JsonNode.Parse(fields), ["required"] = new JsonArray([.. required.Select(r => (JsonNode)r)]),
        },
    };

    /// <summary>Runs one tool. Call on the hub's queue.</summary>
    public string Call(string name, JsonObject args) {
        stop.ThrowIfCancellationRequested();
        string Need(string key) => Text(key) ?? throw new UserError(Language.Of($"缺少参数 {key}", $"The parameter {key} is missing"));
        string? Text(string key) => args[key] is null ? null : args[key] is JsonValue v && v.TryGetValue(out string? s) ? s : throw new UserError(Language.Of($"{key} 应该是文字", $"{key} should be text"));
        bool? Flag(string key) => args[key] is null ? null : args[key] is JsonValue v && v.TryGetValue(out bool b) ? b : throw new UserError(Language.Of($"{key} 应该是 true 或 false", $"{key} should be true or false"));
        var (answer, step) = name switch {
            "read" => new MemoryService.Done(memory.Describe(Need("page")), string.Format(Texts.StepRead, memory.NameOf(Need("page")))),
            "write" => memory.AddEntry(Need("page"), Text("group"), Need("content")),
            "edit" => memory.EditEntry(Need("id"), Need("old"), Need("new")),
            "delete" => memory.DeleteEntry(Need("id")),
            "rule" => memory.SetRule(Text("id"), Form(), Flag("on"), Flag("drop") == true),
            "words" => memory.SetWords(Need("page"), List("add"), List("remove")),
            "undo" => memory.Undo(Need("id")),
            "history" => new MemoryService.Done(History(Text("id")), Texts.StepHistory),
            _ => throw new UserError(Language.Of("没有这个工具：", "There is no such tool: ") + name),
        };
        done(step);
        return answer;

        List<string> List(string key) => args[key] is null ? [] : [.. AllText(key).Select(w => (string)w!)];

        JsonArray AllText(string key) =>
            args[key] is JsonArray words && words.All(w => w is JsonValue x && x.TryGetValue(out string? _)) ? words : throw new UserError(Language.Of($"{key} 应该是一组文字", $"{key} should be a list of texts"));

        JsonObject Form() {
            var form = new JsonObject();
            foreach (string key in (string[])["what", "app", "then"])
                if (Text(key) is { } s) form[key] = s;
            foreach (string key in (string[])["names", "keys"]) {
                if (args[key] is not null) form[key] = AllText(key).DeepClone();
            }
            return form;
        }
    }

    string History(string? id) {
        if (id is null) {
            var list = history.List().Where(c => c!["broken"] is null).Take(Recent).Select(c => $"{c!["id"]}  {When(c["updatedAt"]!)}  {c["title"]}").ToList();
            return list.Count == 0 ? Language.Of("还没有对话", "No chats yet") : string.Join('\n', list);
        }
        var items = history.Load(id)["items"]!.AsArray();
        var text = new StringBuilder(items.Count > MaxItems ? Language.Of($"（只列最后 {MaxItems} 条）\n", $"(only the last {MaxItems} entries)\n") : "");
        foreach (var i in items.Skip(Math.Max(0, items.Count - MaxItems))) {
            string who = (string?)i!["kind"] switch {
                "user" => Language.Of("用户", "User"), "reply" => Language.Of("助手", "Assistant"), "question" => Language.Of("助手问", "Assistant asks"),
                "step" => (bool?)i["ok"] == false ? Language.Of("操作（没成功）", "Action (failed)") : Language.Of("操作", "Action"),
                "confirm" => (bool?)i["yes"] == true ? Language.Of("用户同意了", "The user allowed") : Language.Of("用户没同意", "The user did not allow"),
                "result" => Language.Of("文件工作", "File work"), _ => Language.Of("提示", "Notice"),
            };
            text.Append($"{who}{((string?)i["app"] is { } app ? Language.Of($"（{app}）", $" ({app})") : "")}{Language.Of("：", ": ")}{Conversations.TextOf(i)}\n");
        }
        return text.ToString();
    }

    static string When(JsonNode ms) => DateTimeOffset.FromUnixTimeMilliseconds((long)ms).ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
