using System.Text;

namespace SightPilot;

/// <summary>Takes out what a model thought where its service writes it before the answer, as &lt;think&gt;…&lt;/think&gt;, instead of in a
/// field of its own: drafts of actions in there are not to be acted on. For both of our clients: Agent.csproj compiles it as well.</summary>
sealed class Thoughts {
    const string Open = "<think>", Close = "</think>";
    enum At { Begin, Within, Over, Answer }

    readonly StringBuilder held = new();
    At at;

    /// <summary>What there is of the answer in the next piece of the text.</summary>
    public string Take(string piece) {
        if (at == At.Answer || at == At.Begin && held.Length == 0 && string.IsNullOrWhiteSpace(piece)) return piece;
        held.Append(piece);
        string text = held.ToString();
        if (at == At.Begin) {
            string start = text.TrimStart();
            if (Open.StartsWith(start, StringComparison.Ordinal) && start != Open) return "";   // may still become one
            if (!start.StartsWith(Open, StringComparison.Ordinal)) return Rest();
            (at, text) = (At.Within, start[Open.Length..]);
        }
        if (at == At.Within) {
            int end = text.IndexOf(Close, StringComparison.Ordinal);
            if (end < 0) {
                held.Clear().Append(text.AsSpan(Math.Max(0, text.Length - Close.Length)));
                return "";
            }
            (at, text) = (At.Over, text[(end + Close.Length)..]);
        }
        held.Clear().Append(text.TrimStart());
        return held.Length > 0 ? Rest() : "";
    }

    /// <summary>What was held back at the end, for it could have been the beginning of thoughts.</summary>
    public string Rest() {
        string text = at == At.Within ? "" : held.ToString();
        held.Clear();
        at = At.Answer;
        return text;
    }

    /// <summary>The whole answer, also where the service began the thoughts itself, so that only their end is in the text. It is on a
    /// line of its own then; in the JSON of an answer there is no such line.</summary>
    public static string After(string text) {
        int end = text.StartsWith(Close, StringComparison.Ordinal) ? 0 : text.IndexOf("\n" + Close, StringComparison.Ordinal) + 1;
        return end == 0 && !text.StartsWith(Close, StringComparison.Ordinal) ? text : text[(end + Close.Length)..].TrimStart();
    }
}
