using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>A task of the main agent that was not done when the core broke down or the app was closed. It is read back from
/// the trace: that is written as things happen, and before each action, so there is nothing more to keep. What the model gets
/// to go on with is what it gets once a long context was summed up: the user's words, its last plan, what was done, and the
/// window as it is now. The views of before are out of date. An entry of the trace that lacks what its kind has is an
/// exception, as in Python.</summary>
public sealed class Left {
    public const string Main = "main";   // stands for the main task where jobs have an id
    public const int LineChars = 1500;   // characters of one action with its result
    public const int Story = 12000;      // of all of them, the latest; what the user said and the plan come on top

    /// <summary>What happened. Lines are told apart by which object they are, not by their text.</summary>
    /// <param name="stays">Whether it is never left out.</param>
    /// <param name="items">How many a list or an object has that stands where a text belongs; it cannot be told.</param>
    public sealed class Line(string text, bool stays, int? items = null) {
        public string Text { get; internal set; } = text;
        public bool Stays => stays;
        internal int? Items => items;
        internal int Length => items ?? PyText.Len(Text);
    }

    readonly List<string> words = [];
    readonly List<Line> said = [];
    List<Line> lines = [], fresh = [];
    JsonNode? act;       // begun, with no result noted
    string window = "";  // where the last action was
    bool asked;          // and the user has not answered

    public string Task { get; }
    /// <summary>When it began, as noted.</summary>
    public JsonNode? At { get; }
    public string Title { get; }
    /// <summary>Of the user.</summary>
    public IReadOnlyList<string> Words => words;
    /// <summary>The same as told to the model.</summary>
    public IReadOnlyList<Line> Said => said;

    /// <summary>The latest task in a trace if it was not done, else null. Jobs write into the same file.</summary>
    public static Left? Read(string file) {
        byte[] all;
        try {
            all = FileText.Bytes(file);
        } catch (Exception e) when (FileErrors.Any(e)) {
            return null;
        }
        // Tasks are named by any plain value, and none at all is one, too.
        var tasks = new Dictionary<ValueTuple<object?>, List<JsonObject>>();
        object? last = null;
        for (int end = all.Length; end >= 0;) {   // the review of a task may be noted after the next one began: only a start tells which is the latest
            int from = all.AsSpan(0, end).LastIndexOf((byte)'\n') + 1;
            var line = all.AsSpan(from, end - from);
            end = from - 1;
            JsonObject e;
            try {
                if (Loads(line) is not JsonObject o || !o.ContainsKey("kind") || !o.ContainsKey("task")) continue;
                e = o;
            } catch (Exception x) when (x is JsonException or DecoderFallbackException) {   // cut in the middle
                continue;
            }
            string? kind = Kind(e);
            object? task = Key(e["task"]);
            if (!tasks.TryGetValue(new(task), out var entries)) tasks[new(task)] = entries = [];
            entries.Add(e);
            if (kind is "start" or "again" && last is null) {
                last = task;
                if (Ended(entries)) return null;
            }
            if (kind == "start" && Equals(task, last) && task is not double.NaN) return new(Enumerable.Reverse(entries));
        }
        return null;
    }

    /// <summary>Whether nothing was left to do.</summary>
    /// <param name="entries">The latest first.</param>
    internal static bool Ended(IEnumerable<JsonObject> entries) {
        foreach (var e in entries)
            switch (Kind(e)) {
                case "leave":
                case "stop" when !Replies.Truthy(e["closing"]):
                case "end" when Text(Need(e, "status")) != "stopped":
                    return true;
                case "idle":
                    return Text(Need(e, "status")) is "done" or "proposed";
                case "call" or "user" or "mail" or "act":
                    return false;
            }
        return false;
    }

    /// <param name="entries">All of one task, the oldest first.</param>
    public Left(IEnumerable<JsonObject> entries) {
        var first = entries.First();
        (Task, At, Title) = (Str(Need(first, "task")), Need(first, "at"), Str(Need(first, "text")));
        Line? plan = null, summary = null, mark = null;
        string step = "0";
        foreach (var e in entries) {
            string? kind = Kind(e);
            switch (kind) {
                case "start" when Replies.Truthy(e["opening"]):   // the background began it
                    foreach (string w in Each(Need(e, "words"))) Say(w);
                    Add(e["opening"]);
                    break;
                case "start" or "user":
                    fresh.Add(Say(Str(Need(e, "text")), Replies.Truthy(e["voice"])));
                    asked = false;
                    break;
                case "ignored":   // they were not meant for us
                    foreach (var line in fresh) {
                        int i = said.IndexOf(line);
                        words.RemoveAt(i);
                        said.RemoveAt(i);
                    }
                    lines.RemoveAll(fresh.Contains);
                    fresh = [];
                    break;
                case "understood":
                    fresh = [];
                    break;
                case "again":
                    Add(Unknown());
                    Add(Lang.Of("（程序中断过一次，之后接着做）", "(The program was interrupted once here, then the task went on)"));
                    act = null;
                    break;
                case "reply":
                    var o = Replies.Parse(Raw(e["raw"]));
                    if (o is not null && Text(e["layer"]) == "slow" && o["plan"] is JsonArray && o["ignored"]?.GetValueKind() != JsonValueKind.True) {
                        lines.RemoveAll(x => x == plan);
                        var kept = new JsonObject();
                        foreach (string k in (string[])["intent", "done_when", "plan"])
                            if (o.TryGetPropertyValue(k, out var v)) kept[k] = v?.DeepClone();
                        (plan, step) = (Add(Lang.Of("你的意图和计划：", "Your intent and plan: ") + PyJson.Write(kept), true), "0");
                    } else if (Whole(o?["step"])) {
                        step = PyJson.Write(o!["step"]);
                    }
                    break;
                case "act" or "written" or "watching":
                    act = Need(e, "act");
                    if (Replies.Truthy(e["window"])) window = Str(e["window"]);
                    break;
                case "acted" or "watched" when Replies.Truthy(act):
                    Add((!e.ContainsKey("ok") || Replies.Truthy(e["ok"]) ? Lang.Of("已执行", "Done") : Lang.Of("未执行", "Not done")) + $" {PyJson.Write(act)}{Lang.Of("：", ": ")}{Str(Need(e, "note"))}");
                    act = null;
                    break;
                case "mark":
                    Add(Lang.Of("你告诉用户：", "You told the user: ") + Str(Need(e, "text")));
                    break;
                case "agent":
                    Add(Need(e, "note"));
                    break;
                case "mail":
                    Add(Lang.Of("后台来的消息：", "Message from the background: ") + Str(Need(e, "text")));
                    break;
                case "resume" when Replies.Truthy(Need(e, "changed")):
                    Add(Lang.Of("用户自己操作了一段", "The user did some things themselves"));
                    break;
                case "idle":
                    asked = Text(Need(e, "status")) == "waiting";
                    break;
                case "summarizing":
                    mark = Add("");   // what came before this is what will be summed up
                    break;
                case "summarized":
                    int to = mark is null ? -1 : lines.IndexOf(mark);
                    if (to < 0) throw new InvalidOperationException("summed up without a beginning");
                    List<Line> old = [.. lines[..to].Where(x => x.Stays && x != summary)];
                    summary = new(Lang.Of("（更早的内容已换成总结）\n", "(What came earlier has been replaced by a summary)\n") + Str(Need(e, "text")), true);
                    lines = [.. old, summary, .. lines[(to + 1)..]];
                    break;
            }
        }
        if (plan is not null && step != "0") plan.Text += Lang.Of($"，做到第 {step} 步", $", at step {step}");
    }

    Line Add(string text, bool stays = false) =>
        Add(new Line(stays || PyText.Len(text) <= LineChars ? text : PyText.Slice(text, 0, LineChars) + Lang.Of("…（后面省略）", "… (the rest is left out)"), stays));

    Line Add(Line line) {
        lines.Add(line);
        return line;
    }

    /// <summary>What should be a text, but may be anything: Python takes the length of a list, too.</summary>
    void Add(JsonNode? o) {
        int? items = (o as JsonArray)?.Count ?? (o as JsonObject)?.Count;
        if (Text(o) is { } text) Add(text);
        else if (items <= LineChars) Add(new Line("", false, items));
        else throw new InvalidOperationException("no text");
    }

    Line Say(string text, bool voice = false) {
        words.Add(text);
        said.Add(Add(Lang.Of($"用户{(voice ? "（语音）" : "")}：「{text}」", $"The user{(voice ? " (voice)" : "")}: “{text}”"), true));
        return said[^1];
    }

    /// <summary>An action of which nobody knows whether it was done. One that only looks or waits may as well be done again.</summary>
    string Unknown() {
        if (!Replies.Truthy(act)) return "";
        var verb = act!.AsObject()["do"];
        if (verb is JsonArray or JsonObject) throw new InvalidOperationException("no verb");
        return Text(verb) is { } name && (name == "wait" || Replies.Reading.Contains(name)) ? "" : Lang.Of($"中断时正在执行 {PyJson.Write(act)}，没有记下结果，可能做成了，也可能没有",
            $"When it was interrupted, {PyJson.Write(act)} was being done. No result was noted: it may have worked or not");
    }

    /// <summary>What a task that goes on with this one starts with, see Session.</summary>
    public string Opening() {
        var told = new List<string>();
        int room = Story, gone = 0;
        foreach (var line in Enumerable.Reverse(lines)) {
            room -= line.Stays ? 0 : line.Length;
            if (!line.Stays && room < 0) gone++;
            else if (line.Items > 0) throw new InvalidOperationException("no text");
            else if (line.Text != "") told.Add(line.Text);
        }
        var end = new List<string>();
        if (window != "") end.Add(Lang.Of($"最后在窗口“{window}”里", $"The last window was “{window}”"));
        if (Unknown() is { Length: > 0 } unknown) end.Add(Lang.Of($"{unknown}。先看界面判断：做成了就不要再做；看不出来，而重做会有后果的，如发送、提交、付款、删除，先问用户",
            $"{unknown}. Judge from the view first: if it worked, do not do it again; if you cannot tell and doing it again would have consequences, such as sending, submitting, paying or deleting, ask the user first"));
        if (fresh.Count > 0 && words.Count > 1) end.Add(Lang.Of("用户最后说的话你还没有照着做", "You have not yet acted on what the user said last"));
        if (asked) end.Add(Lang.Of("你问了用户，还没有回答", "You asked the user something and they have not answered yet"));
        end.Add(Lang.Of("界面可能和那时不一样，以当前界面为准。已经做成的不要重做，从没做完的地方接着做", "The view may differ from then; go by the current view. Do not redo what already worked; go on from where it was left unfinished"));
        told.Reverse();
        if (gone > 0) told.Insert(0, Lang.Of($"（更早的 {gone} 条省略）", $"({Lang.Count(gone, "earlier entry", "earlier entries")} left out)"));
        return Lang.Of("【接着做】这件事做到一半，程序中断了，现在用户要你接着做。以下是程序的记录，按先后：\n",
            "[GO ON] The program was interrupted halfway through this task, and now the user wants you to go on with it. This is the program's record, in order:\n")
            + string.Concat(told.Select(t => t + "\n")) + string.Join(Lang.Of("。\n", ".\n"), end) + Lang.Of("。", ".");
    }

    /// <summary>For another task, should the user mean this one.</summary>
    public string Brief() {
        string unknown = Unknown();
        return Lang.Of("（上面最后这件事没做完，程序就中断了" + (unknown != "" ? $"。{unknown}，要接着做就先看界面" : "") + "）",
            "(The program was interrupted before the last task above was finished" + (unknown != "" ? $". {unknown}. To go on with it, look at the view first" : "") + ")");
    }

    internal static string? Text(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;

    static string? Kind(JsonObject e) => Text(e["kind"]);

    /// <summary>e[key]</summary>
    static JsonNode? Need(JsonObject e, string key) => e.TryGetPropertyValue(key, out var v) ? v : throw new KeyNotFoundException(key);

    static string? Raw(JsonNode? o) => Text(o) ?? (Replies.Truthy(o) ? throw new InvalidOperationException("no text") : null);

    /// <summary>What a for loop gets, as text.</summary>
    internal static IEnumerable<string> Each(JsonNode? o) => o switch {
        JsonArray a => a.Select(Str),
        JsonObject x => x.Select(p => p.Key),
        _ => PyText.Chars(Text(o) ?? throw new InvalidOperationException("no list")).Select(Char),
    };

    /// <summary>What a dictionary there tells a plain value by: 1, 1.0 and true are the same.</summary>
    internal static object? Key(JsonNode? o) {
        switch (o?.GetValueKind()) {
            case null:
                return null;
            case JsonValueKind.String:
                return Text(o);
            case JsonValueKind.True or JsonValueKind.False:
                return new BigInteger(Replies.Truthy(o) ? 1 : 0);
            case JsonValueKind.Number:
                if (Whole(o)) return BigInteger.Parse(PyJson.Write(o), CultureInfo.InvariantCulture);
                double d = o.GetValue<double>();
                return double.IsInteger(d) ? new BigInteger(d) : d;
            default:
                throw new InvalidOperationException("unhashable");
        }
    }

    /// <summary>type(o) is int</summary>
    internal static bool Whole(JsonNode? o) => o?.GetValueKind() == JsonValueKind.Number && !PyJson.Write(o).AsSpan().ContainsAnyExcept("-0123456789");

    /// <summary>str(o): the model may have written anything where a text belongs.</summary>
    internal static string Str(JsonNode? o) => Text(o) ?? Repr(o);

    static string Repr(JsonNode? o) => o switch {
        null => "None",
        JsonArray a => $"[{string.Join(", ", a.Select(Repr))}]",
        JsonObject x => $"{{{string.Join(", ", x.Select(p => $"{Quoted(p.Key)}: {Repr(p.Value)}"))}}}",
        _ => o.GetValueKind() switch {
            JsonValueKind.String => Quoted(Text(o)!),
            JsonValueKind.True => "True",
            JsonValueKind.False => "False",
            _ => Whole(o) ? PyJson.Write(o) : PyText.Repr(o.GetValue<double>()),
        },
    };

    static string Quoted(string s) {
        char mark = s.Contains('\'') && !s.Contains('"') ? '"' : '\'';
        var text = new StringBuilder().Append(mark);
        foreach (int c in PyText.Chars(s))
            text.Append(c switch {
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when c == mark => $"\\{mark}",
                _ when Shown(c) => Char(c),
                < 0x100 => $"\\x{c:x2}",
                < 0x10000 => $"\\u{c:x4}",
                _ => $"\\U{c:x8}",
            });
        return text.Append(mark).ToString();
    }

    /// <summary>chr(c).isprintable()</summary>
    static bool Shown(int c) => c == ' ' || CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
        or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator
        or UnicodeCategory.ParagraphSeparator or UnicodeCategory.SpaceSeparator);

    static string Char(int c) => c < 0x10000 ? ((char)c).ToString() : char.ConvertFromUtf32(c);

    /// <summary>json.loads(raw), which looks at the first bytes to tell how it is encoded.</summary>
    internal static JsonNode? Loads(ReadOnlySpan<byte> raw) => PyJson.Parse(raw switch {
        [0, 0, 0xfe, 0xff, ..] => Utf32(raw[4..], true),
        [0xff, 0xfe, 0, 0, ..] => Utf32(raw[4..], false),
        [0xfe, 0xff, ..] => Utf16(raw[2..], true),
        [0xff, 0xfe, ..] => Utf16(raw[2..], false),
        [0xef, 0xbb, 0xbf, ..] => Utf8(raw[3..]),
        [0, 0, _, _, ..] => Utf32(raw, true),
        [0, _, _, _, ..] or [0, _] => Utf16(raw, true),
        [_, 0, 0, 0, ..] => Utf32(raw, false),
        [_, 0, _, _, ..] or [_, 0] => Utf16(raw, false),
        _ => Utf8(raw),
    });

    static string Utf32(ReadOnlySpan<byte> raw, bool big) => new UTF32Encoding(big, false, true).GetString(raw);

    static string Utf16(ReadOnlySpan<byte> raw, bool big) {
        if (raw.Length % 2 != 0) throw new DecoderFallbackException();
        var chars = MemoryMarshal.Cast<byte, char>(raw).ToArray();
        var units = MemoryMarshal.Cast<char, ushort>(chars.AsSpan());
        if (big) BinaryPrimitives.ReverseEndianness(units, units);
        return new(chars);
    }

    /// <summary>Halves of a surrogate pair are let through ("surrogatepass").</summary>
    static string Utf8(ReadOnlySpan<byte> raw) {
        var strict = new UTF8Encoding(false, true);
        try {
            return strict.GetString(raw);
        } catch (DecoderFallbackException) {
            var text = new StringBuilder();
            int from = 0;
            for (int i = 0; i < raw.Length - 2; i++) {
                if (raw[i] != 0xed || raw[i + 1] is < 0xa0 or > 0xbf || raw[i + 2] is < 0x80 or > 0xbf) continue;
                text.Append(strict.GetString(raw[from..i])).Append((char)(0xd000 | (raw[i + 1] & 0x3f) << 6 | raw[i + 2] & 0x3f));
                from = i + 3;
                i += 2;
            }
            if (from == 0) throw;
            return text.Append(strict.GetString(raw[from..])).ToString();
        }
    }
}
