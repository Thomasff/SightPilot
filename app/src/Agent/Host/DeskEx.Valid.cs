using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;
using S = SightPilot.Agent.Host.Shots;

namespace SightPilot.Agent.Host;

/// <summary>What an action must look like. Whatever the model wrote may stand in any field: a number, a list, nothing. Python tells
/// 3 from 3.0 and true from 1 where it asks for the type, and takes 1, 1.0 and true for the same where it compares.</summary>
public partial class DeskEx {
    public static readonly OrderedDictionary<string, string[]> Verbs = new() {
        ["click"] = ["target"], ["double"] = ["target"], ["select"] = ["target", "text"], ["type"] = ["text"], ["key"] = ["keys"],
    };
    public static readonly OrderedDictionary<string, string[]> ToolVerbs = new() {
        ["read"] = ["path"], ["list"] = ["path"], ["search"] = ["path", "text"], ["restore"] = ["path"], ["write"] = ["path", "content"],
        ["edit"] = ["path", "old", "new"], ["run"] = ["command", "cwd"],
    };
    static readonly string[] MayBeEmpty = ["text", "content", "new"], ModKeys = ["ctrl", "shift", "alt"];
    static readonly Dictionary<string, string> Dirs = new() { ["up"] = "向上", ["down"] = "向下", ["left"] = "向左", ["right"] = "向右" };

    static string? Str(JsonNode? o) => Left.Text(o);
    static bool IsInt(JsonNode? o) => Left.Whole(o);
    /// <summary>A whole number; one beyond any use becomes the largest there is.</summary>
    static long Int(JsonNode? o) => (long)BigInteger.Clamp(BigInteger.Parse(PyJson.Write(o), CultureInfo.InvariantCulture), long.MinValue, long.MaxValue);
    static int Small(JsonNode? o) => (int)Math.Clamp(Int(o), int.MinValue, int.MaxValue);
    static int? Nth(JsonObject a) => a["nth"] is { } n ? Small(n) : null;

    internal static double Number(JsonNode o) => PyJson.Write(o) switch {
        "NaN" => double.NaN,
        "Infinity" => double.PositiveInfinity,
        "-Infinity" => double.NegativeInfinity,
        var s => double.Parse(s, CultureInfo.InvariantCulture),
    };

    /// <summary>bool(o)</summary>
    internal static bool Truthy(JsonNode? o) => o?.GetValueKind() == JsonValueKind.Number ? Number(o) != 0 : Replies.Truthy(o);

    /// <summary>o in (None, True, False)</summary>
    static bool Flag(JsonNode? o) => o?.GetValueKind() switch {
        null or JsonValueKind.True or JsonValueKind.False => true,
        JsonValueKind.Number => Number(o) is 0 or 1,
        _ => false,
    };

    /// <summary>type(o) is int and 1 &lt;= o &lt;= 20, or nothing</summary>
    static bool Times(JsonNode? o) => o is null || IsInt(o) && Int(o) is >= 1 and <= 20;

    /// <summary>str(o or "")</summary>
    static string Text(JsonNode? o) => Truthy(o) ? Left.Str(o) : "";

    /// <param name="verbs">null: Verbs</param>
    public static bool Valid(JsonObject a, OrderedDictionary<string, string[]>? verbs = null) =>
        Str(a["do"]) is { } verb && (verbs ?? Verbs).TryGetValue(verb, out var needs) && Valid(a, verb, needs);

    static bool Valid(JsonObject a, string verb, string[] needs) =>
        needs.All(k => Str(a[k]) is { } s && (s != "" || MayBeEmpty.Contains(k)))
        && (a["in"] is null || Str(a["in"]) is not null)
        && (a["nth"] is null || IsInt(a["nth"]))
        && Times(a["times"])
        && (a["start"] is null || IsInt(a["start"])) && (a["end"] is null || IsInt(a["end"]))
        && ValidButton(a, verb);

    /// <summary>The modifier keys an action holds, from its "with" (e.g. "ctrl+shift"); null if it names anything else.</summary>
    internal static string[]? ModsOf(JsonObject a) {
        if (a["with"] is not { } with) return [];
        if (Str(with) is not { } keys) return null;
        string[] parts = Input.Canon(keys).Split('+');
        return parts.All(ModKeys.Contains) && parts.Length == keys.Split('+').Length ? parts : null;
    }

    /// <summary>The key a type action ends its lines with: Enter, perhaps with others held. null if it names anything else.</summary>
    internal static string? LineOf(JsonObject a) {
        if (a["newline"] is not { } newline) return "enter";
        if (Str(newline) is not { } keys) return null;
        string line = Input.Canon(keys);
        string[] parts = line.Split('+');
        return parts[^1] == "enter" && parts[..^1].All(ModKeys.Contains) ? line : null;
    }

    /// <summary>right and with, on any click; a right double-click is not a thing.</summary>
    static bool ValidButton(JsonObject a, string? verb) =>
        Flag(a["right"]) && ModsOf(a) is not null && !(Truthy(a["right"]) && (verb == "double" || Truthy(a["double"])));

    /// <summary>scroll and hover at a named control or a picture point; drag between two picture points.</summary>
    public static bool ValidPointer(JsonObject a, bool vision) {
        bool spot = Str(a["do"]) == "drag" ? vision && IsInt(a["img"]) && Named(a) && ValidPoint(a["from"]) && ValidPoint(a["to"])
            : a.ContainsKey("img") ? vision && IsInt(a["img"]) && Coord(a["x"]) && Coord(a["y"])
            : Valid(a, "click", Verbs["click"]);
        return spot && ModsOf(a) is not null && (a["dir"] is null || Str(a["dir"]) is { } dir && Dirs.ContainsKey(dir)) && Times(a["times"]);
    }

    static bool Named(JsonObject a) => Str(a["name"]) is { } name && PyText.Strip(name) != "";

    /// <summary>A pixel position on a picture; its upper bound is checked against that picture's size.</summary>
    static bool Coord(JsonNode? o) => IsInt(o) && Int(o) >= 0;

    static bool ValidPoint(JsonNode? o) => o is JsonArray { Count: 2 } p && p.All(Coord);

    internal static bool ValidBox(JsonNode? o) => o is JsonArray { Count: 4 } b && b.All(Coord) && Int(b[0]) < Int(b[2]) && Int(b[1]) < Int(b[3]);

    static Rect BoxOf(JsonNode? o) => o is JsonArray b ? new(Small(b[0]), Small(b[1]), Small(b[2]), Small(b[3])) : default;
    static Spot PointOf(JsonNode? o) => o is JsonArray p ? new(Small(p[0]), Small(p[1])) : default;
    static Spot PointOf(JsonObject a) => new(Small(a["x"]), Small(a["y"]));

    /// <summary>Whether it is within the width and the height.</summary>
    internal static bool Inside((int Width, int Height) size, Spot p) => p.X <= size.Width && p.Y <= size.Height;
    internal static bool Inside((int Width, int Height) size, Rect b) => Inside(size, new Spot(b.Left, b.Top)) && Inside(size, new Spot(b.Right, b.Bottom));

    public static bool ValidVision(JsonObject a) =>
        Str(a["do"]) == "look"
            ? ValidLook(a) && Flag(a["screen"])
            : IsInt(a["img"]) && Coord(a["x"]) && Coord(a["y"]) && Flag(a["double"]) && Named(a) && ValidButton(a, Str(a["do"]));

    /// <summary>What a look and a check say of the part to show and how sharp.</summary>
    static bool ValidLook(JsonObject a) => (a["box"] is null || ValidBox(a["box"]) && IsInt(a["img"])) && (a["img"] is null || IsInt(a["img"]))
        && (a["detail"] is null || Str(a["detail"]) is { } level && S.Detail.ContainsKey(level));

    public static bool ValidRule(JsonObject a) {
        if (a.ContainsKey("drop")) return IsInt(a["drop"]);
        if (a["names"] is not (null or JsonArray) || a["keys"] is not (null or JsonArray)) return false;
        List<JsonNode?> words = [.. a["names"] as JsonArray ?? [], .. a["keys"] as JsonArray ?? []];
        return Str(a["what"]) is { } what && PyText.Strip(what) != "" && words.Count > 0 && words.All(w => Str(w) is { } s && PyText.Strip(s) != "")
            && (a["app"] is null || Str(a["app"]) is not null) && (a["then"] is null || Str(a["then"]) is "block" or "ask");
    }

    static bool Texts(JsonNode? o) => o is JsonArray all && all.All(w => Str(w) is not null);

    /// <summary>Whether v, read from the rules file, can be gone by. The page asks the same of it (Rules.cs).</summary>
    internal static bool WholeRules(JsonNode? v) => v is JsonArray all && all.All(r => r is JsonObject o && Str(o["what"]) is not null
        && (o["app"] is null || Str(o["app"]) is not null) && (o["names"] is null || Texts(o["names"])) && (o["keys"] is null || Texts(o["keys"])));

    /// <summary>a == b of what was read from JSON: the order of keys does not count, and 1, 1.0 and true are the same.</summary>
    internal static bool Same(JsonNode? a, JsonNode? b) => (a, b) switch {
        (JsonObject x, JsonObject y) => x.Count == y.Count && x.All(p => y.TryGetPropertyValue(p.Key, out var v) && Same(p.Value, v)),
        (JsonArray x, JsonArray y) => x.Count == y.Count && x.Zip(y).All(p => Same(p.First, p.Second)),
        (JsonObject or JsonArray, _) or (_, JsonObject or JsonArray) => false,
        _ => Equals(Left.Key(a), Left.Key(b)),
    };

    /// <summary>type(err).__name__, as told to the model: COMError, PermissionError, ...</summary>
    public static string TypeName(Exception e) => e switch {
        NoPicture => "UnidentifiedImageError",
        Halted => "Halted",
        ToolError => "ValueError",
        JsonException => "JSONDecodeError",
        KeyNotFoundException => "KeyError",
        IOException when FileErrors.Missing(e) => "FileNotFoundError",
        _ when FileErrors.Denied(e) => "PermissionError",
        IOException when (e.HResult & 0xffff) is 80 or 183 => "FileExistsError",
        IOException when (e.HResult & 0xffff) == 267 => "NotADirectoryError",
        _ when FileErrors.Any(e) => "OSError",
        System.Runtime.InteropServices.COMException => "COMError",
        NullReferenceException => "TypeError",
        InvalidOperationException => "RuntimeError",
        _ => e.GetType().Name,
    };
}
