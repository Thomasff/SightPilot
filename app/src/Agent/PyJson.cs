using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Agent;

/// <summary>
/// JSON read and written as Python's json module does it. What the model wrote and what is told to it go through here:
/// how it is spaced, escaped and numbered is part of what the model was tested with, and System.Text.Json also refuses a
/// key given twice and half a surrogate pair, which models do write.
/// Numbers keep whether they were written whole: 1.0 stays 1.0.
/// </summary>
public static class PyJson {
    /// <summary>json.loads(s). JsonException where that raises ValueError.</summary>
    public static JsonNode? Parse(string s, bool strict = true) {
        var reader = new Reader(s, strict);
        var value = reader.Value(reader.Blank(0), out int end);
        return reader.Blank(end) == s.Length ? value : throw new JsonException("extra data");
    }

    /// <summary>json.JSONDecoder(strict).raw_decode(s): the value the text starts with; anything may follow it.</summary>
    public static JsonNode? ParseFirst(string s, out int end, bool strict = true) => new Reader(s, strict).Value(0, out end);

    /// <summary>json.dumps(value)</summary>
    /// <param name="ascii">ensure_ascii, which is on unless said otherwise there and off nearly everywhere in the core.</param>
    public static string Write(JsonNode? value, bool ascii = false, bool sorted = false, int? indent = null) {
        var text = new StringBuilder();
        Write(text, value, ascii, sorted, indent, 0);
        return text.ToString();
    }

    /// <summary>json.dumps(value, ensure_ascii=False, separators=(",", ":"), allow_nan=False), as httpx sends it. JsonException
    /// where that raises ValueError.</summary>
    public static string Tight(JsonNode? value) {
        var text = new StringBuilder();
        Write(text, value, false, false, null, 0, true);
        return text.ToString();
    }

    static void Write(StringBuilder text, JsonNode? value, bool ascii, bool sorted, int? indent, int depth, bool tight = false) {
        void Break(int at) {
            if (indent is int n) text.Append('\n').Append(' ', n * at);
        }
        string between = indent is null && !tight ? ", " : ",";
        bool first = true;
        switch (value) {
            case null:
                text.Append("null");
                break;
            case JsonObject { Count: 0 }:
                text.Append("{}");
                break;
            case JsonArray { Count: 0 }:
                text.Append("[]");
                break;
            case JsonObject o:
                text.Append('{');
                foreach (var (k, v) in sorted ? o.OrderBy(p => p.Key, Comparer<string>.Create(PyText.Compare)) : o.AsEnumerable()) {
                    if (!first) text.Append(between);
                    first = false;
                    Break(depth + 1);
                    Quote(text, k, ascii);
                    text.Append(tight ? ":" : ": ");
                    Write(text, v, ascii, sorted, indent, depth + 1, tight);
                }
                Break(depth);
                text.Append('}');
                break;
            case JsonArray a:
                text.Append('[');
                foreach (var v in a) {
                    if (!first) text.Append(between);
                    first = false;
                    Break(depth + 1);
                    Write(text, v, ascii, sorted, indent, depth + 1, tight);
                }
                Break(depth);
                text.Append(']');
                break;
            default:
                if (value.GetValueKind() == JsonValueKind.String) Quote(text, value.GetValue<string>(), ascii);
                else {
                    string plain = Plain(value.GetValue<object>());
                    if (tight && plain is "NaN" or "Infinity" or "-Infinity") throw new JsonException("out of range");
                    text.Append(plain);
                }
                break;
        }
    }

    static string Plain(object value) => value switch {
        bool b => b ? "true" : "false",
        double d => Number(d),
        float f => Number(f),
        JsonElement { ValueKind: JsonValueKind.True } => "true",
        JsonElement { ValueKind: JsonValueKind.False } => "false",
        JsonElement e => e.GetRawText() is var raw && raw.AsSpan().ContainsAny('.', 'e', 'E') ? Number(e.GetDouble()) : raw,
        IFormattable n => n.ToString(null, CultureInfo.InvariantCulture),
        _ => throw new JsonException("cannot write " + value.GetType()),
    };

    static string Number(double d) => double.IsNaN(d) ? "NaN" : double.IsPositiveInfinity(d) ? "Infinity" : double.IsNegativeInfinity(d) ? "-Infinity" : PyText.Repr(d);

    static void Quote(StringBuilder text, string s, bool ascii) {
        text.Append('"');
        foreach (char c in s)
            _ = c switch {
                '"' => text.Append("\\\""),
                '\\' => text.Append("\\\\"),
                '\n' => text.Append("\\n"),
                '\r' => text.Append("\\r"),
                '\t' => text.Append("\\t"),
                '\f' => text.Append("\\f"),
                '\b' => text.Append("\\b"),
                < ' ' => text.Append($"\\u{(int)c:x4}"),
                > '~' when ascii => text.Append($"\\u{(int)c:x4}"),
                _ => text.Append(c),
            };
        text.Append('"');
    }

    /// <param name="strict">Whether control characters within a string are refused.</param>
    sealed class Reader(string s, bool strict) {
        const int Deepest = 1000;   // values within values; Python gives up at about 3000, but whatever goes through them here needs more of the stack
        int nested;

        static JsonException Bad(string what, int at) => new($"{what} at {at}");

        char At(int i) => i < s.Length ? s[i] : '\0';

        public int Blank(int i) {
            while (At(i) is ' ' or '\t' or '\n' or '\r') i++;
            return i;
        }

        bool Is(string word, int i) => string.CompareOrdinal(s, i, word, 0, word.Length) == 0;

        public JsonNode? Value(int i, out int end) {
            switch (At(i)) {
                case '"':
                    return JsonValue.Create(Text(i + 1, out end));
                case '{' or '[':
                    if (++nested > Deepest) throw new InsufficientExecutionStackException();   // RecursionError there; running out ends the program here
                    JsonNode made = At(i) == '{' ? Object(i + 1, out end) : Array(i + 1, out end);
                    nested--;
                    return made;
            }
            foreach (var (word, value) in ((string, object?)[])[("null", null), ("true", true), ("false", false), ("NaN", double.NaN),
                                                               ("Infinity", double.PositiveInfinity), ("-Infinity", double.NegativeInfinity)])
                if (Is(word, i)) {
                    end = i + word.Length;
                    return value switch { bool b => JsonValue.Create(b), double d => JsonValue.Create(d), _ => null };
                }
            return Number(i, out end);
        }

        JsonNode Number(int i, out int end) {
            int from = i;
            int Digits(int at) {
                while (char.IsAsciiDigit(At(at))) at++;
                return at;
            }
            if (At(i) == '-') i++;
            if (!char.IsAsciiDigit(At(i))) throw Bad("no value", from);
            i = At(i) == '0' ? i + 1 : Digits(i);
            bool whole = true;
            if (At(i) == '.' && char.IsAsciiDigit(At(i + 1))) (i, whole) = (Digits(i + 1), false);
            if (At(i) is 'e' or 'E') {
                int e = At(i + 1) is '+' or '-' ? i + 2 : i + 1;
                if (char.IsAsciiDigit(At(e))) (i, whole) = (Digits(e), false);
            }
            end = i;
            string text = s[from..i];
            if (whole && text.TrimStart('-').Length > 4300) throw Bad("number too long", from);   // a limit of int() there
            if (!whole && double.IsInfinity(double.Parse(text, CultureInfo.InvariantCulture))) return JsonValue.Create(double.Parse(text, CultureInfo.InvariantCulture));
            return JsonNode.Parse(text == "-0" ? "0" : text)!;   // so that it reads as any kind of number
        }

        string Text(int i, out int end) {
            var text = new StringBuilder();
            for (; ; i++) {
                if (i >= s.Length) throw Bad("unfinished string", i);
                char c = s[i];
                if (c == '"') break;
                if (c < ' ' && strict) throw Bad("control character", i);
                if (c != '\\') {
                    text.Append(c);
                    continue;
                }
                c = At(++i);
                if (c == 'u') {
                    if (i + 4 >= s.Length || s.AsSpan(i + 1, 4).ContainsAnyExcept("0123456789abcdefABCDEF")) throw Bad("bad \\u", i);
                    text.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16));
                    i += 4;
                    continue;
                }
                text.Append(c switch { '"' or '\\' or '/' => c, 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => throw Bad("bad escape", i) });
            }
            end = i + 1;
            return text.ToString();
        }

        JsonObject Object(int i, out int end) {
            var o = new JsonObject();
            i = Blank(i);
            if (At(i) == '}') {
                end = i + 1;
                return o;
            }
            while (true) {
                if (At(i) != '"') throw Bad("no name", i);
                string key = Text(i + 1, out i);
                i = Blank(i);
                if (At(i) != ':') throw Bad("no colon", i);
                o[key] = Value(Blank(i + 1), out i);   // given twice, the last value counts, in the place of the first
                i = Blank(i);
                if (At(i) == '}') break;
                if (At(i) != ',') throw Bad("no comma", i);
                i = Blank(i + 1);
            }
            end = i + 1;
            return o;
        }

        JsonArray Array(int i, out int end) {
            var a = new JsonArray();
            i = Blank(i);
            if (At(i) == ']') {
                end = i + 1;
                return a;
            }
            while (true) {
                a.Add(Value(i, out i));
                i = Blank(i);
                if (At(i) == ']') break;
                if (At(i) != ',') throw Bad("no comma", i);
                i = Blank(i + 1);
            }
            end = i + 1;
            return a;
        }
    }
}
