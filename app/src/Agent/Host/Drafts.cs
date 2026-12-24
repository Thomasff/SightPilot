using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What the user will be asked or told, read from a reply still being written, so that they can read along. drafts.py.</summary>
public static class Drafts {
    // The inside of a string, which may be unfinished, but not in the middle of an escape.
    const string Inside = """((?>(?:[^"\\]|\\(?:u[0-9a-fA-F]{4}|[^u]))*))""";
    // Quotes inside a string are escaped, so this is never found in one.
    static readonly Regex Start = PyRegex.Make("""
        "do"\s*:\s*"(write|edit|run)"
        """);
    static readonly Regex Field = PyRegex.Make($"""
        \G\s*,\s*"(\w+)"\s*:\s*"{Inside}("?)
        """);
    static readonly Regex Mark = PyRegex.Make("""
        "mark"\s*:\s*(?=[{"])|"do"\s*:\s*"mark"(?=\s*,)
        """);
    static readonly Regex Name = PyRegex.Make("""
        \G[\s,{]*"(\w+)"\s*:\s*
        """);
    static readonly Regex Text = PyRegex.Make($"""
        \G"{Inside}
        """);
    static readonly Encoding Halves = Encoding.GetEncoding("utf-16", new EncoderReplacementFallback(""), new DecoderReplacementFallback(""));

    /// <summary>The first file or command action in the text of a reply so far, with the string fields that follow its "do",
    /// the last perhaps unfinished; null while there is none. A path or folder is left out until it is whole.</summary>
    public static JsonObject? Written(string raw) {
        string flat = PyRegex.Flat(raw);
        var m = Start.Match(flat);
        if (!m.Success) return null;
        var a = new JsonObject { ["do"] = m.Groups[1].Value };
        for (int at = m.Index + m.Length; Field.Match(flat, at) is { Success: true } f; at = f.Index + f.Length) {
            string text;
            try {
                text = Read(In(raw, f.Groups[2]));
            } catch (JsonException) {
                break;
            }
            string name = In(raw, f.Groups[1]);
            bool whole = f.Groups[3].Length > 0;
            if (whole || name is not ("path" or "cwd")) a[name] = text;
            if (!whole) break;
        }
        return a;
    }

    /// <summary>What a reply so far tells the user: its "text", perhaps unfinished, with the fields before it, which say where
    /// it goes; null while there is none.</summary>
    public static JsonObject? Said(string raw) {
        string flat = PyRegex.Flat(raw);
        var m = Mark.Match(flat);
        if (!m.Success) return null;
        var a = new JsonObject();
        int at = m.Index + m.Length;
        try {
            if (raw[at] != '"') {   // else words alone
                Match n;
                while ((n = Name.Match(flat, at)).Success && n.Groups[1].Value != "text") {
                    int from = n.Index + n.Length;
                    a[In(raw, n.Groups[1])] = PyJson.ParseFirst(raw[from..], out int length, strict: false);
                    at = from + length;
                    if (at == raw.Length) return null;   // a number may go on
                }
                if (!n.Success) return null;
                at = n.Index + n.Length;
            }
            var text = Text.Match(flat, at);
            a["text"] = text.Success ? Read(In(raw, text.Groups[1])) : "";
        } catch (JsonException) {
            return null;
        }
        return PyText.Strip(a["text"]!.GetValue<string>()) != "" ? a : null;
    }

    static string In(string raw, Group g) => raw.Substring(g.Index, g.Length);

    /// <summary>The text that stands between quotes as this, without half an emoji.</summary>
    static string Read(string inside) => Halves.GetString(Halves.GetBytes(PyJson.Parse($"\"{inside}\"", strict: false)!.GetValue<string>()));
}

/// <summary>Stands between a model and what the core collects a streamed reply with; hear(text so far) now and then.</summary>
/// <param name="sink">Gets every piece too.</param>
public sealed class Sink(Action<string>? sink, Action<string> hear) {
    static readonly TimeSpan Every = TimeSpan.FromSeconds(0.05);   // between two looks at the text so far

    readonly StringBuilder all = new();
    long? heard;

    public void Append(string piece) {
        all.Append(piece);
        sink?.Invoke(piece);
        if (piece == "" || heard is long last && Stopwatch.GetElapsedTime(last) < Every) return;
        heard = Stopwatch.GetTimestamp();
        hear(all.ToString());
    }
}
