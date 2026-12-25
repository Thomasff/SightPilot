using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>How the host words things, for the user and for the model: the functions of host.py that need nothing but what they
/// are given.</summary>
public static class HostText {
    public const string Tour = "（用户正在看首次引导，怎么唤出、说话、插话和停下由程序在旁边讲。你照常做任务，不用讲用法。用户问用法时看操作指南。）";
    public const string Checking = "检查命令";
    internal const int TextChars = 30;       // of typed text or a name, in the wording of a step
    internal const int ResultChars = 1500;   // of a job's result, told again in later tasks

    static readonly Dictionary<string, (string Kind, string Text)> Errors = new() {
        ["http-401"] = ("key", "模型不接受这个密钥，请在设置里检查"), ["http-403"] = ("key", "这个密钥没有使用该模型的权限"),
        ["http-402"] = ("quota", "模型账户余额不足"), ["http-429"] = ("quota", "请求太频繁，或额度用完了"),
        ["network:incomplete"] = ("network", "模型的回答传到一半断了，请检查网络"), ["network:stream"] = ("other", "模型服务答到一半出错了"),
        ["network:ProxyError"] = ("network", "通过系统代理连不上模型，请检查代理软件"),
        ["invalid"] = ("other", "模型连续几次的回答都看不懂"),
    };

    public static JsonObject ErrorOf(string why, double? after = null) {
        var (kind, text) = Errors.TryGetValue(why, out var known) ? known
            : why.StartsWith("network", StringComparison.Ordinal) ? ("network", "连不上模型，请检查网络")
            : ("other", $"模型服务出错（{(why.StartsWith("http-", StringComparison.Ordinal) ? why[5..] : why)}）");
        return new() { ["kind"] = kind, ["text"] = after is { } s && s != 0 ? $"{text}。{Asked(s)}再试" : text, ["canRetry"] = true };
    }

    /// <summary>How long the service asks to wait, see Reply.After.</summary>
    public static string Asked(double after) => $"模型服务要求等 {(after < 120 ? $"{(long)Math.Ceiling(after)} 秒" : $"{(long)Math.Ceiling(after / 60)} 分钟")}";

    public static string Short(JsonNode? text) => Replies.Truthy(text) ? Short(Left.Str(text)) : "";

    static string Short(string text) {
        text = string.Join(' ', PyText.Split(text));
        return PyText.Len(text) <= TextChars ? text : PyText.Slice(text, 0, TextChars) + "…";
    }

    /// <summary>pathlib's Path(path).name</summary>
    internal static string FileName(string path) =>
        PyPath.SplitRoot(path.Replace('/', '\\')).Tail.Split('\\').LastOrDefault(x => x is not ("" or "."), "");

    /// <summary>An action as the user reads it. app: whose window is watched while waiting.</summary>
    public static string Wording(JsonObject a, string app = "") {
        string Of(string key) => Short(a[key]);
        string act = Left.Str(a["do"]), at = Short(Replies.Truthy(a["target"]) ? a["target"] : a["name"]);
        string held = String(a["with"]) is { } with ? $"按住 {with} " : "";
        at = at != "" ? $"“{at}”" : "图上的位置";
        string file = Short(FileName(Replies.Truthy(a["path"]) ? Left.Str(a["path"]) : ""));
        switch (act) {
            case "click" or "click_at": return held + (Replies.Truthy(a["right"]) ? "右键点击" : Replies.Truthy(a["double"]) ? "双击" : "点击") + at;
            case "wait" when a.ContainsKey("run"): return "等命令跑完";
            case "wait" when a.ContainsKey("agent"): return "等后台做完";
            case "wait" when !a.ContainsKey("until"): return $"等 {Left.Str(a["s"])} 秒";
            case "wait":
                string? until = String(a["until"]);
                return until switch {
                    "password" => "等你输完密码",
                    "change" => app != "" ? $"等 {Short(app)} " + (Replies.Truthy(a["box"]) ? "里选定的区域变化" : "画面变化") : "等画面变化",
                    "ask" => $"等：{Of("ask")}",
                    _ => $"等“{(a["text"] is JsonArray all ? Short(string.Join('、', all.Select(Left.Str))) : Of("text"))}”" + (until == "gone" ? "消失" : "出现"),
                };
            case "look" when Replies.Truthy(a["screen"]): return "截整个屏幕";
        }
        return act switch {
            "double" => $"双击{at}",
            "scroll" => $"滚动{at}",
            "hover" => $"指向{at}",
            "drag" => $"{held}拖动：{Of("name")}",
            "select" => $"选中“{Of("text")}”",
            "type" => $"输入“{Of("text")}”",
            "key" => $"按 {Left.Str(a["keys"])}" + (Replies.Truthy(a["times"]) ? $" {Left.Str(a["times"])} 次" : ""),
            "look" => "看截图",
            "windows" => "看打开了哪些窗口",
            "unmark" => "清掉屏幕上的标注",
            "settings" => $"打开“{Of("page")}”页",
            "end_run" => "结束命令",
            "use" => $"切换到“{Of("window")}”",
            "open" => $"打开“{Of("app")}”",
            "rule" => a.ContainsKey("drop") ? "删掉一条规则" : $"记下规则“{Of("what")}”",
            "read" => $"读取 {file}",
            "list" => $"列出 {file}",
            "search" => $"在 {file} 里找“{Of("text")}”",
            "restore" => $"撤回 {file} 的修改",
            "write" => $"写入 {file}",
            "edit" => $"修改 {file}",
            "run" => $"运行 {Of("command")}",
            _ => act,
        };
    }

    static readonly Regex Dash = new(" [-–—] ", RegexOptions.CultureInvariant);

    /// <summary>What the assistant needs the user to leave to it, by a name they know: the window title mostly ends with the app's.</summary>
    /// <param name="act">One action or a list of them.</param>
    public static string Wanted(JsonNode? act, string title) {
        var a = (act is JsonArray all ? all[0] : act)!.AsObject();
        return Replies.Truthy(a["window"]) ? Short(a["window"]) : Replies.Truthy(a["app"]) ? Short(a["app"]) : Short(Dash.Split(title)[^1]);
    }

    static readonly Regex Stop = new(@"\A(?:(?:你|先|快|请|马上|立刻|赶紧)*(?:停(?:止|下来|下|手)?(?:一下)?)+[吧啊呀]?)\z", RegexOptions.CultureInvariant);

    /// <summary>Whether words only say to stop, and nothing of what, when or whether: 别停 and 停止播放 are for the model.</summary>
    public static bool SaysStop(string text) => Stop.IsMatch(PyText.WordsOnly(text));

    /// <summary>One entry of the conversation for the model; null for what it need not know.</summary>
    public static string? PastLine(JsonObject item) {
        string text = Replies.Truthy(item["text"]) ? Left.Str(item["text"]) : "";
        switch (String(item["kind"])) {
            case "user": return $"用户{(Replies.Truthy(item["voice"]) ? "（语音）" : "")}：{text}";
            case "reply" or "question": return $"助手：{text}";
            case "step": return $"助手做了：{text}" + (!item.ContainsKey("ok") || Replies.Truthy(item["ok"]) ? "" : "（没做成）");
            case "confirm": return $"用户{(Replies.Truthy(item["yes"]) ? "同意" : "不同意")}：{text}";
            case "result":
                string files = string.Join('；', (item["files"] as JsonArray ?? []).Select(f =>
                    $"{String(f!["op"]) switch { "new" => "新建", "deleted" => "删除", _ => "修改" }}了 {Left.Str(f["path"])}" + (String(f["state"]) == "restored" ? "（用户已撤回）" : "")));
                if (Replies.Truthy(item["job"]))
                    text = $"后台“{Left.Str(item["job"])}”的结果：{PyText.Slice(text, 0, ResultChars)}" + (PyText.Len(text) > ResultChars ? "…（后面省略）" : "");
                return string.Join('\n', new[] { text, files }.Where(x => x != "")) is { Length: > 0 } told ? told : null;
            case "notice": return $"（{text}）";
            default: return null;
        }
    }

    internal static readonly Regex FileLink = new(@"\[([^\[\]\n]+)\]\((?:<(?:file:///)?[A-Za-z]:[\\/][^<>\n]*>|(?:file:///)?[A-Za-z]:[\\/](?:[^()\n]|\([^()\n]*\))*)\)", RegexOptions.CultureInvariant);
    static readonly Regex HalfLink = new(@"\[([^\[\]\n]*)\]\((?:[^()\n]|\([^()\n]*\))*(?:\([^()\n]*)?\z", RegexOptions.CultureInvariant);

    /// <summary>With the names of files alone, for where a link cannot be clicked. half: its end may still be being written.</summary>
    public static string Plain(string text, bool half = false) {
        text = FileLink.Replace(text, "$1");
        return half ? HalfLink.Replace(text, "$1") : text;
    }

    /// <summary>For the interface: what a mark points at.</summary>
    internal static (string Key, JsonNode Value) Where(IReadOnlyList<Rect> rects) =>
        rects.Count > 1 ? ("boxes", new JsonArray([.. rects.Select(Box)])) : ("rect", Box(rects[0]));

    static JsonArray Box(Rect r) => [r.Left, r.Top, r.Right, r.Bottom];

    /// <summary>What calls the assistant, as the user has set it, for when they ask.</summary>
    public static string Keys(JsonObject setup) {
        if (!Replies.Truthy(setup["hotkey"]) || !Replies.Truthy(setup["hold"])) return "";
        JsonNode call = setup["hotkey"]!, hold = setup["hold"]!;
        string held = String(hold["kind"]) switch { "key" => "是右 Ctrl", "off" => "没有设，按住输入框或麦克风图标也能说", _ => $"是 {Left.Str(hold["keys"])}" };
        return $"现在的快捷键：唤出键是{(String(call["kind"]) == "double" ? "双击 " + Left.Str(call["key"]) : " " + Left.Str(call["keys"]))}，按住说话的说话键{held}，双击 Esc 停止。";
    }

    /// <summary>Which models are in use, for when the user asks.</summary>
    public static string Models(JsonObject setup) {
        string? Name(string which) => String((setup[which] as JsonObject)?["name"]);
        return Name("model") is not { } main ? "" : $"SightPilot 现在用的模型：主模型是 {main}，{(Name("quick") is { } quick ? $"快速模型是 {quick}" : "没有设快速模型")}。";
    }

    // ---------- JSON ----------

    /// <summary>The text, if it is one.</summary>
    internal static string? String(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;

    /// <summary>The number, if it is one, however it got there.</summary>
    internal static double? Number(JsonNode? o) => o?.GetValueKind() == JsonValueKind.Number ? Replies.Number(o) : null;

    /// <summary>one == two for what the host compares. JsonNode.DeepEquals minds what type a number has.</summary>
    internal static bool Same(JsonNode? one, JsonNode? two) => (one, two) switch {
        (null, null) => true,
        (null, _) or (_, null) => false,
        (JsonObject a, JsonObject b) => a.Count == b.Count && a.All(p => b.TryGetPropertyValue(p.Key, out var v) && Same(p.Value, v)),
        (JsonArray a, JsonArray b) => a.Count == b.Count && a.Zip(b).All(p => Same(p.First, p.Second)),
        (JsonValue, JsonValue) => one.GetValueKind() == two.GetValueKind() && one.GetValueKind() switch {
            JsonValueKind.String => String(one) == String(two),
            JsonValueKind.Number => Number(one) == Number(two),
            _ => true,
        },
        _ => false,
    };

    /// <summary>dict(o, **more): a new one. null stays in, as None there.</summary>
    internal static JsonObject With(JsonObject o, params ReadOnlySpan<(string Key, JsonNode? Value)> more) {
        o = o.DeepClone().AsObject();
        foreach (var (key, value) in more) o[key] = Free(value);
        return o;
    }

    /// <summary>To be put in a second place.</summary>
    internal static JsonNode? Free(JsonNode? o) => o?.Parent is null ? o : o.DeepClone();
}
