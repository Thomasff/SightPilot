using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Host;

namespace SightPilot.Agent;

/// <summary>Reading what the model wrote, and the small texts told to it. The functions of the same names in core.py.</summary>
public static partial class Replies {
    const double JumpKeep = 0.5, SameName = 0.6;
    internal const int PastChars = 6000, TouchChars = 200;
    /// <summary>These get nothing done, so they are no progress either.</summary>
    public static readonly FrozenSet<string> Reading = ["look", "windows", "view", "read", "list", "search"];

    [GeneratedRegex("""<[^<>]*DSML[^<>]*invoke name="([^"]+)"[^<>]*>(.*?)</[^<>]*DSML[^<>]*invoke>""", RegexOptions.Singleline)]
    private static partial Regex Invoke();
    [GeneratedRegex("""<[^<>]*DSML[^<>]*parameter name="([^"]+)" string="(true|false)">(.*?)</[^<>]*DSML[^<>]*parameter>""", RegexOptions.Singleline)]
    private static partial Regex Parameter();
    [GeneratedRegex(""" "do"\s*:\s*"check"\s*: """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex CheckSlip();
    [GeneratedRegex(@"(?:^|\n)\s*用户(?:插话)?(?:（语音）)?[：:].*|(?:^|\n)\s*(?:The user|[Uu]ser)(?: says)?(?: ?\(voice\))?:.*", RegexOptions.Singleline)]
    private static partial Regex MadeUp();
    [GeneratedRegex(@"^( *)\d+\| ")]
    private static partial Regex LineNumber();

    /// <summary>The lines that went (- ) and came (+ ), in order; null when that is no shorter than the text after, or
    /// when that keeps too few of its lines: a new page reads better whole. Lines of a text (see View.DocLines) are the same
    /// whatever their numbers: one more at the top moves those of all others, which is told in a word.</summary>
    public static string? ViewDelta(string before, string after) {
        List<string> old = PyText.Lines(before), now = PyText.Lines(after);
        List<string> was = old.ConvertAll(Unnumbered), are = now.ConvertAll(Unnumbered);
        var left = was.CountBy(x => x).ToDictionary();
        // Comparing pages with little in common is slow, and the lines they share bound what can be kept.
        if (are.CountBy(x => x).Sum(x => Math.Min(x.Value, left.GetValueOrDefault(x.Key))) < JumpKeep * now.Count) return null;
        int i = 0, j = 0, kept = 0;
        bool moved = false;
        var lines = new List<string>();
        foreach (string x in Difflib.Ndiff(was, are)) {
            string mark = x[..2];
            if (mark == "- ") lines.Add(mark + old[i++]);
            else if (mark == "+ ") lines.Add(mark + now[j++]);
            else if (mark == "  ") {
                kept++;
                moved |= old[i++] != now[j++];
            }
        }
        if (moved) lines.Add(Lang.Of("（其余带行号的行只是行号变了，文字没变）", "(Of the other numbered lines only the numbers changed, not the text)"));
        string text = string.Join('\n', lines);
        return PyText.Len(text) >= PyText.Len(after) || kept < JumpKeep * now.Count ? null : text;
    }

    static string Unnumbered(string line) => LineNumber().Replace(line, "$1| ");

    /// <summary>What was said and done earlier in the conversation, the latest that fits; "" for nothing.</summary>
    /// <param name="whole">Nothing is left out, and it holds what else was told of the apps and a summary, see PastNotes.</param>
    public static string PastText(IReadOnlyList<string> lines, bool whole = false) {
        var kept = new List<string>();
        int size = 0;
        foreach (string line in lines.Reverse()) {
            size += PyText.Len(line) + 1;
            if (size > PastChars && !whole) {
                kept.Add(Lang.Of("（更早的省略）", "(earlier ones left out)"));
                break;
            }
            kept.Add(line);
        }
        if (kept.Count == 0) return "";
        kept.Reverse();
        // A task that is done need not be all of what the user is after: that may take them several.
        return (whole ? Lang.Of("这个对话里之前的记录，用来理解用户说的“刚才”“那个”，也用来接着做：用户常把一件事分几次说，前面为这件事提过的要求仍然算数。做过的不要重做，用户没再提的旧事不要自己去做；界面可能变了，以当前界面为准。里面的软件记忆、操作引导，和用户说以后都要照做的，仍然有效：\n",
                "The record of what came earlier in this chat, for understanding what the user means by “just now” or “that one”, and for going on from there: users often ask for one thing in several goes, and what they asked for it before still counts. Do not do again what was done, nor take up by yourself older things the user has not come back to; the view may have changed, go by the current view. The app memory and app guides in it, and what the user wants done from now on, still hold:\n")
            : Lang.Of("这个对话里之前的记录，用来理解用户说的“刚才”“那个”。里面的事已经结束，不要重做；界面可能变了，以当前界面为准：\n",
                "The record of what came earlier in this chat, for understanding what the user means by “just now” or “that one”. What is in it is over, do not do it again; the view may have changed, go by the current view:\n"))
            + string.Join('\n', kept) + Lang.Of("\n（记录结束）\n", "\n(end of the record)\n");
    }

    /// <summary>For the model, which has no clock.</summary>
    public static string Clock() {
        var t = DateTime.Now;
        if (Lang.En) return string.Create(CultureInfo.InvariantCulture, $"It is now {t:yyyy-MM-dd}, {t:dddd}, {t:HH:mm}.");
        return string.Create(CultureInfo.InvariantCulture, $"现在是 {t:yyyy-MM-dd} 周{"日一二三四五六"[(int)t.DayOfWeek]} {t:HH:mm}。");
    }

    /// <summary>Rough token cost of a PNG data URI, from its size: ~1650 pixels a token, at least 180, at most 1000.</summary>
    public static int PictureTokens(string uri) {
        string data = uri[(uri.IndexOf(',') + 1)..];
        byte[] head = Convert.FromBase64String(data[..Math.Min(44, data.Length)]);
        ulong Side(int at) => head.Skip(at).Take(4).Aggregate(0UL, (n, b) => n << 8 | b);
        return (int)Math.Clamp(Side(16) * Side(20) / 1650, 180, 1000);
    }

    /// <summary>What the user did during a takeover, repeats merged ("打字×12"); "" for nothing.</summary>
    public static string TouchSummary(IReadOnlyList<string> touches) {
        var runs = new List<(string What, int Times)>();
        foreach (string t in touches) {
            if (runs.Count > 0 && runs[^1].What == t) runs[^1] = (t, runs[^1].Times + 1);
            else runs.Add((t, 1));
        }
        string text = string.Join(Lang.Of("，", ", "), runs.Select(r => r.Times == 1 ? r.What : $"{r.What}×{r.Times}"));
        return PyText.Len(text) > TouchChars ? Lang.Of($"（{touches.Count} 下键鼠操作，太多不列）", $" ({touches.Count} keys and clicks, too many to list)")
            : text == "" ? "" : Lang.Of("：", ": ") + text;
    }

    /// <summary>The action in a reply written in DeepSeek's own tool-call markup instead of JSON. Several make a list.</summary>
    static JsonObject? ToolCall(string raw) {
        var acts = new List<JsonObject>();
        foreach (Match call in Invoke().Matches(raw)) {
            var a = new JsonObject { ["do"] = call.Groups[1].Value };
            foreach (Match p in Parameter().Matches(call.Groups[2].Value))
                try {
                    a[p.Groups[1].Value] = p.Groups[2].Value == "true" ? p.Groups[3].Value : PyJson.Parse(p.Groups[3].Value);
                } catch (JsonException) {
                    return null;
                }
            acts.Add(a);
        }
        return acts.Count switch { 0 => null, 1 => acts[0], _ => new() { ["act"] = new JsonArray([.. acts]) } };
    }

    /// <summary>The first JSON object in the reply, and the text it was read from.</summary>
    static (JsonObject? Read, string Text) First(string? reply) {
        string raw = CheckSlip().Replace(reply ?? "", "\"check\":");   // a slip seen at the end of long lists, see FoldCheck()
        int i = raw.IndexOf('{');
        if ((i < 0 ? raw : raw[..i]).Contains("DSML")) return ToolCall(raw) is { } call ? (call, PyJson.Write(call)) : (null, "");
        if (i < 0) return (null, "");
        try {
            var read = (JsonObject)PyJson.ParseFirst(raw[i..], out int end)!;
            return (read, raw[i..(i + end)]);
        } catch (JsonException) {
            return (null, "");
        }
    }

    /// <summary>The first JSON object in the reply; anything after it, even a repeat, is ignored.</summary>
    public static JsonObject? Parse(string? raw) => First(raw).Read;

    /// <summary>What goes back into the history for a reply: only its JSON object. Text after it once held a made-up user
    /// turn that the next call took as real; a reply without valid JSON is kept up to such a turn, so a rewrite can see it.</summary>
    public static string OwnWords(string? raw) => First(raw).Text is { Length: > 0 } text ? text : MadeUp().Replace(raw ?? "", "");

    internal static string? Said(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;

    /// <summary>What an action is on, to tell a second try at the same thing: its target as the model words it.</summary>
    public static string Subject(JsonObject a) {
        foreach (string key in (string[])["target", "name", "window", "app", "path", "command", "keys", "text"])
            if (Said(a[key]) is { } s && PyText.Strip(s) is { Length: > 0 } text) return text;
        return a["do"] is { } verb ? Said(verb) ?? PyJson.Write(verb) : "None";
    }

    /// <summary>Whether two wordings mean the same target: the model rewords it when it tries again.</summary>
    public static bool Alike(string one, string two) => one == two
        || Math.Min(PyText.Len(one), PyText.Len(two)) > 1 && (one.Contains(two) || two.Contains(one)) || Difflib.Ratio(one, two, false) >= SameName;

    /// <summary>The steps of an "act" that is one action or a list of them; null when it is neither.</summary>
    public static List<JsonObject>? StepsOf(JsonNode? act) =>
        act is JsonObject one ? [one] : act is JsonArray all && all.All(a => a is JsonObject) ? [.. all.Cast<JsonObject>()] : null;

    /// <summary>Whether the agent field says whom a wait is for, instead of handing work over.</summary>
    public static bool Awaits(JsonObject o) => Said(o["do"]) == "wait" && Said(o["agent"]) is not null;

    /// <summary>bool(o)</summary>
    internal static bool Truthy(JsonNode? o) => o switch {
        null => false,
        JsonObject x => x.Count > 0,
        JsonArray x => x.Count > 0,
        _ => o.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.String => o.GetValue<string>() != "", JsonValueKind.Number => Number(o) != 0, _ => false },
    };

    /// <summary>float(o) of a number, however it is held.</summary>
    internal static double Number(JsonNode o) => o.GetValue<object>() is JsonElement e ? e.GetDouble() : Convert.ToDouble(o.GetValue<object>(), CultureInfo.InvariantCulture);

    /// <summary>A check written as a last step of its own belongs to the step before it, one beside the steps to the last of them.</summary>
    public static void FoldCheck(JsonObject reply) {
        if (reply["check"] is { } beside && StepsOf(reply["act"]) is { Count: > 0 } done && !done[^1].ContainsKey("check")) {
            reply.Remove("check");
            done[^1]["check"] = beside;
        }
        foreach (var o in (List<JsonObject>)[reply, .. StepsOf(reply["act"]) ?? []]) FoldLook(o);
        if (reply["act"] is not JsonArray { Count: >= 2 } acts || StepsOf(acts) is not { } steps) return;
        var last = steps[^1];
        if (Said(last["do"]) != "check" && (last.ContainsKey("do") || !last.ContainsKey("check"))) return;
        acts.RemoveAt(acts.Count - 1);
        if (!steps[^2].ContainsKey("check")) steps[^2]["check"] = Truthy(last["check"]) ? last["check"]!.DeepClone() : CheckOf(last);
    }

    /// <summary>A look takes the picture itself, so what is written as its check is what it is to show.</summary>
    static void FoldLook(JsonObject step) {
        if (Said(step["do"]) != "look" || step["check"] is not { } check) return;
        step.Remove("check");
        if (step.ContainsKey("img") || step.ContainsKey("box") || step.ContainsKey("screen")) return;
        var part = check as JsonObject ?? (Said(check) is { } level && Shots.Detail.ContainsKey(level) ? new() { ["detail"] = level } : []);
        foreach (string k in (string[])["img", "box", "detail"])
            if (part[k] is { } v && !step.ContainsKey(k)) step[k] = v.DeepClone();
    }

    /// <summary>The check that asks for the same picture as a look.</summary>
    internal static JsonNode CheckOf(JsonObject look) {
        if (look["img"] is null) return Truthy(look["detail"]) ? look["detail"]!.DeepClone() : true;
        return new JsonObject(((string[])["img", "box", "detail"]).Where(k => look[k] is not null).Select(k => KeyValuePair.Create(k, (JsonNode?)look[k]!.DeepClone())));
    }

    /// <summary>Whether a reply of the slow layer has all it must: intent and plan, and nothing of the wrong kind.</summary>
    public static bool ValidSlow(JsonObject? o) => o is not null && Said(o["intent"]) is { } intent && PyText.Strip(intent) != ""
        && o["plan"] is JsonArray && (o["act"] is null || StepsOf(o["act"]) is not null) && o["mark"] is null or JsonObject;
}
