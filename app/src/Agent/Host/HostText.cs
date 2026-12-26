using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>How the host words things, for the user and for the model: the functions of host.py that need nothing but what they
/// are given.</summary>
public static class HostText {
    public static string Tour => Lang.Of("（用户正在看首次引导，怎么唤出、说话、插话和停下由程序在旁边讲。你照常做任务，不用讲用法。用户问用法时看操作指南。）",
        "(The user is taking the quick tour. The program explains beside it how to open the bar, speak, break in and stop. Do the task as usual, without explaining how to use SightPilot. If the user asks how to, look at the guide.)");
    public static string Checking => Lang.Of("检查命令", "Checking the command");
    internal static int TextChars => Lang.En ? 60 : 30;   // of typed text or a name, in the wording of a step. English needs about twice the letters
    internal const int ResultChars = 1500;   // of a job's result, told again in later tasks

    static readonly Dictionary<string, (string Kind, string Text, string English)> Errors = new() {
        ["http-401"] = ("key", "模型不接受这个密钥，请在设置里检查", "The model doesn't accept this key. Check it in Settings"), ["http-403"] = ("key", "这个密钥没有使用该模型的权限", "This key isn't allowed to use the model"),
        ["deepseek-401"] = ("key", "DeepSeek 官网不接受这个密钥。如果是阿里云、火山等其他平台的，请在设置里改用其他平台来填；如果是官网的，请重新复制一次",
            "DeepSeek doesn't accept this key. If it is from another provider, such as Alibaba Cloud or OpenRouter, set it up in Settings as another provider. If it is from DeepSeek's own site, copy it again"),
        ["http-402"] = ("quota", "模型账户余额不足", "The model account is out of credit"), ["http-429"] = ("quota", "请求太频繁，或额度用完了", "Too many requests, or the quota is used up"),
        ["http-quota"] = ("quota", "模型账户的余额或额度用完了", "The credit or quota of the model account is used up"),
        ["http-few"] = ("quota", "这个模型账户能发的请求太少，操作电脑不够用。通常充值后会放宽，也可以换一家模型",
            "This model account is allowed too few requests to operate a computer. Adding credit usually raises the limit, or you can use another provider"),
        ["network:incomplete"] = ("network", "模型的回答传到一半断了，请检查网络", "The model's answer broke off halfway. Check your network"), ["network:stream"] = ("other", "模型服务答到一半出错了", "The model service failed halfway through its answer"),
        ["network:ProxyError"] = ("network", "通过系统代理连不上模型，请检查代理软件", "Can't reach the model through the system proxy. Check your proxy app"),
        ["invalid"] = ("other", "模型连续几次的回答都看不懂", "The model's answers made no sense several times in a row"),
    };

    /// <summary>What the service said of it, to put after a sentence that has no full stop; see Reply.Said.</summary>
    internal static string Says(string? said) => said is null ? "" : Lang.Of($"。服务商的说明：{said}", $". The provider says: {said}");

    /// <param name="url">Of the model. Others offer the models of DeepSeek too, with keys of their own.</param>
    public static JsonObject ErrorOf(string why, double? after = null, string? said = null, string? url = null) {
        if (why == "http-401" && url is not null && Model.HostOf(url)?.EndsWith("deepseek.com", StringComparison.Ordinal) == true) why = "deepseek-401";
        string code = why.StartsWith("http-", StringComparison.Ordinal) ? why[5..] : why;
        var (kind, text) = Errors.TryGetValue(why, out var known) ? (known.Kind, Lang.Of(known.Text, known.English))
            : why.StartsWith("network", StringComparison.Ordinal) ? ("network", Lang.Of("连不上模型，请检查网络", "Can't reach the model. Check your network"))
            : ("other", Lang.Of($"模型服务出错（{code}）", $"The model service had an error ({code})"));
        if (after is { } s && s != 0) text = Lang.Of($"{text}。{Asked(s)}再试", $"{text}. {Asked(s)} before trying again");
        return new() { ["kind"] = kind, ["text"] = text + Says(said), ["canRetry"] = true };
    }

    /// <summary>How long the service asks to wait, see Reply.After.</summary>
    public static string Asked(double after) {
        bool brief = after < 120;
        long n = (long)Math.Ceiling(brief ? after : after / 60);
        return Lang.Of($"模型服务要求等 {n} {(brief ? "秒" : "分钟")}", $"The model service asks to wait {Lang.Count(n, brief ? "second" : "minute")}");
    }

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
        if (Lang.En) return WordingEn(a, app);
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
            "type" => Of("text") is { Length: > 0 } text ? $"输入“{text}”" : "输入文字",   // not written yet, see Writing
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

    /// <summary>The same in English. The introduction of the interface reads some of them: "Click “", "Type “", "Wait".</summary>
    static string WordingEn(JsonObject a, string app) {
        string Of(string key) => Short(a[key]);
        string act = Left.Str(a["do"]), at = Short(Replies.Truthy(a["target"]) ? a["target"] : a["name"]);
        string Held(string doing) => String(a["with"]) is { } with ? $"Hold {with} and {char.ToLowerInvariant(doing[0])}{doing[1..]}" : doing;
        bool named = at != "";
        at = named ? $"“{at}”" : "at a point in the picture";
        string file = Short(FileName(Replies.Truthy(a["path"]) ? Left.Str(a["path"]) : ""));
        string? until = String(a["until"]);
        return act switch {
            "click" or "click_at" => Held((Replies.Truthy(a["right"]) ? "Right-click " : Replies.Truthy(a["double"]) ? "Double-click " : "Click ") + at),
            "wait" when a.ContainsKey("run") => "Wait for the command to finish",
            "wait" when a.ContainsKey("agent") => "Wait for the background job",
            "wait" when !a.ContainsKey("until") => $"Wait {Left.Str(a["s"])} s",
            "wait" => until switch {
                "password" => "Wait for you to enter the password",
                "change" => app == "" ? "Wait for the picture to change" : Replies.Truthy(a["box"]) ? $"Wait for the selected area in {Short(app)} to change" : $"Wait for {Short(app)} to change",
                "ask" => $"Wait: {Of("ask")}",
                _ => $"Wait for “{(a["text"] is JsonArray all ? Short(string.Join(", ", all.Select(Left.Str))) : Of("text"))}”" + (until == "gone" ? " to disappear" : ""),
            },
            "look" when Replies.Truthy(a["screen"]) => "Take a screenshot of the whole screen",
            "double" => $"Double-click {at}",
            "scroll" => $"Scroll {at}",
            "hover" => named ? $"Point to {at}" : "Point to a place in the picture",
            "drag" => Held($"Drag: {Of("name")}"),
            "select" => $"Select “{Of("text")}”",
            "type" => Of("text") is { Length: > 0 } text ? $"Type “{text}”" : "Type text",
            "key" => $"Press {Left.Str(a["keys"])}" + (!Replies.Truthy(a["times"]) ? "" : Left.Str(a["times"]) is "1" ? " once" : $" {Left.Str(a["times"])} times"),
            "look" => "Look at a screenshot",
            "windows" => "See which windows are open",
            "unmark" => "Clear the marks on the screen",
            "settings" => $"Open the page “{Of("page")}”",
            "end_run" => "End the command",
            "use" => $"Switch to “{Of("window")}”",
            "open" => $"Open “{Of("app")}”",
            "rule" => a.ContainsKey("drop") ? "Delete a rule" : $"Note the rule “{Of("what")}”",
            "read" => $"Read {file}",
            "list" => $"List {file}",
            "search" => $"Find “{Of("text")}” in {file}",
            "restore" => $"Revert changes to {file}",
            "write" => $"Write {file}",
            "edit" => $"Edit {file}",
            "run" => $"Run {Of("command")}",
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

    // In what Spoken() leaves, so without spaces. The recognizer writes what comes before it in either language, a hey as "A" and an
    // OK as "K", and leaves out the S when the start is cut off.
    static readonly Regex StopEnglish = new(@"\A(?:(?:o?k(?:ay)?|hey|a|please|just|now|no|oh|请|快|先|诶|哎|可以|好)*s?top(?:it|that|this|now|here|(?:right)?(?:here|there)|thetask|everything|please)*)+\z", RegexOptions.CultureInvariant);

    /// <summary>Whether words only say to stop, and nothing of what, when or whether: 别停 and 停止播放 are for the model. In
    /// both languages, whichever the interface has.</summary>
    public static bool SaysStop(string text) => Stop.IsMatch(PyText.WordsOnly(text)) || StopEnglish.IsMatch(Spoken(text));

    /// <summary>Words to compare with a command or a button: "Don't allow." is "dontallow".</summary>
    public static string Spoken(string text) => PyText.Lower(PyText.WordsOnly(text));

    static readonly HashSet<string> Onward = ["继续", "continue", "goon", "resume", "résumé", "keepgoing"];

    /// <summary>Whether words only say to go on.</summary>
    public static bool SaysGoOn(string text) => Onward.Contains(Spoken(text));

    /// <summary>One entry of the conversation for the model; null for what it need not know.</summary>
    public static string? PastLine(JsonObject item) {
        string text = Replies.Truthy(item["text"]) ? Left.Str(item["text"]) : "";
        switch (String(item["kind"])) {
            case "user":
                bool voice = Replies.Truthy(item["voice"]);
                return Lang.Of($"用户{(voice ? "（语音）" : "")}：{text}", $"The user{(voice ? " (voice)" : "")}: “{text}”");
            case "reply" or "question": return Lang.Of("助手：", "The assistant: ") + text;
            case "step": return Lang.Of("助手做了：", "The assistant did: ") + text + (!item.ContainsKey("ok") || Replies.Truthy(item["ok"]) ? "" : Lang.Of("（没做成）", " (it did not work)"));
            case "confirm": return (Replies.Truthy(item["yes"]) ? Lang.Of("用户同意：", "The user allowed: ") : Lang.Of("用户不同意：", "The user did not allow: ")) + text;
            case "result":
                string files = string.Join(Lang.Of("；", "; "), (item["files"] as JsonArray ?? []).Select(f =>
                    String(f!["op"]) switch { "new" => Lang.Of("新建了 ", "Created "), "deleted" => Lang.Of("删除了 ", "Deleted "), _ => Lang.Of("修改了 ", "Changed ") } + Left.Str(f["path"])
                    + (String(f["state"]) == "restored" ? Lang.Of("（用户已撤回）", " (the user reverted this)") : "")));
                if (Replies.Truthy(item["job"]))
                    text = Lang.Of($"后台“{Left.Str(item["job"])}”的结果：", $"Result of the background job “{Left.Str(item["job"])}”: ") + PyText.Slice(text, 0, ResultChars)
                        + (PyText.Len(text) > ResultChars ? Lang.Of("…（后面省略）", "… (the rest is left out)") : "");
                return string.Join('\n', new[] { text, files }.Where(x => x != "")) is { Length: > 0 } told ? told : null;
            case "notice": return Lang.Of($"（{text}）", $"({text})");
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
        string? twice = String(call["kind"]) == "double" ? Left.Str(call["key"]) : null;
        if (Lang.En) {
            string talk = String(hold["kind"]) switch { "key" => "Right Ctrl" + (twice is null ? "" : $" (or double-tap {twice} and hold the second tap)"), "off" => "not set (holding the input box or the microphone icon works too)", _ => Left.Str(hold["keys"]) };
            string open = twice is not null ? "double-tap " + twice : Left.Str(call["keys"]);
            return $"The current shortcuts: the summon key is {open}, the talk key (hold it to talk) is {talk}, and double-tapping Esc stops.";
        }
        string held = String(hold["kind"]) switch { "key" => "是右 Ctrl" + (twice is null ? "" : $"，也可以双击 {twice}、第二下按住"), "off" => "没有设，按住输入框或麦克风图标也能说", _ => $"是 {Left.Str(hold["keys"])}" };
        return $"现在的快捷键：唤出键是{(twice is not null ? "双击 " + twice : " " + Left.Str(call["keys"]))}，按住说话的说话键{held}，双击 Esc 停止。";
    }

    /// <summary>Which models are in use, for when the user asks.</summary>
    public static string Models(JsonObject setup) {
        string? Name(string which) => String((setup[which] as JsonObject)?["name"]);
        return Name("model") is not { } main ? "" : Lang.Of($"SightPilot 现在用的模型：主模型是 {main}，{(Name("quick") is { } quick ? $"快速模型是 {quick}" : "没有设快速模型")}。",
            $"The models SightPilot uses now: the main model is {main}, {(Name("quick") is { } fast ? $"the quick model is {fast}" : "no quick model is set")}.");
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
