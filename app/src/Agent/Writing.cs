using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Agent;

/// <summary>A reply still being written, read up to its first type action and on through the text of that, which can be typed as it
/// comes. All of it on the loop.</summary>
public sealed class Writing {
    /// <summary>An object or a list not closed yet: where it began, the field it is at, and the "do" it has.</summary>
    sealed class Level(int at, bool named) {
        public int At => at;
        public bool Named => named;   // an object
        public bool AtKey;
        public string? Key, Verb;
    }

    readonly StringBuilder raw = new();   // from the first brace on
    readonly List<Level> open = [];
    readonly StringBuilder text = new();
    readonly Signal more = new();
    readonly TaskCompletionSource<bool> rest = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int next;            // the first character not looked at
    int start = -1;      // of the string it is in
    int escape;          // characters that still belong to an escape; -1 right after the backslash
    int from = -1, safe, read, end = -1, level;   // the text: its first character, up to where it is sure, was read, its last; and whose it is
    string shut = "";    // what closes all that was open where the text began
    bool over;

    /// <summary>The reply up to where the text began, with nothing in that; null while there is none.</summary>
    public JsonObject? So { get; private set; }
    /// <summary>The action, a part of So: it gets its text and what follows that once both are there, or as much of the text as came.</summary>
    public JsonObject? Step { get; private set; }
    /// <summary>What there is of the text.</summary>
    public string Text => Ended || text.Length == 0 || !(char.IsHighSurrogate(text[^1]) || text[^1] == '\r') ? text.ToString() : text.ToString(0, text.Length - 1);
    /// <summary>All of the text is there.</summary>
    public bool Ended => end >= 0;
    /// <summary>The whole action is.</summary>
    public bool Whole { get; private set; }
    /// <summary>Why nothing more will come of it; null while it may.</summary>
    public string? Why { get; private set; }

    /// <summary>The next piece of the reply.</summary>
    public void Take(string piece) {
        if (over || Why is not null) return;
        if (raw.Length == 0) {
            int brace = piece.IndexOf('{');
            if (brace < 0) return;
            piece = piece[brace..];
        }
        raw.Append(piece);
        try {
            for (; next < raw.Length && !over; next++) Look(raw[next]);
            if (from >= 0) Read();
        } catch (JsonException) {
            Close(Lang.Of("回复的格式坏了", "the reply is malformed"));
        }
    }

    void Look(char c) {
        if (start >= 0) {
            if (escape != 0) escape = escape > 0 ? escape - 1 : c == 'u' ? 4 : 0;
            else if (c == '\\') escape = -1;
            else if (c == '"') Finished(raw.ToString(start, next - start));
            if (from >= 0 && !Ended && escape == 0) safe = next + 1;
            return;
        }
        var top = open.Count > 0 ? open[^1] : null;
        switch (c) {
            case '"':
                start = next + 1;
                if (from < 0 && top is { AtKey: false, Key: "text", Verb: "type" }) Begin();
                break;
            case '{' or '[':
                open.Add(new(next, c == '{') { AtKey = c == '{' });
                break;
            case '}' or ']' when top is not null:
                open.RemoveAt(open.Count - 1);
                if (from >= 0 && !Whole && open.Count == level) Complete(raw.ToString(top.At, next + 1 - top.At));
                over = open.Count == 0;   // what follows is ignored, as in Replies.Parse()
                break;
            case ',' when top is not null:
                top.AtKey = top.Named;
                break;
        }
    }

    /// <summary>A string came to its end.</summary>
    void Finished(string said) {
        start = -1;
        if (from >= 0 && !Ended) {
            end = next;
            return;
        }
        if (open.Count == 0 || open[^1] is not { Named: true } top) return;
        if (top.AtKey) (top.Key, top.AtKey) = (said, false);
        else if (top.Key == "do") top.Verb = said;
    }

    void Begin() {
        shut = string.Concat(open.AsEnumerable().Reverse().Select(x => x.Named ? '}' : ']'));
        JsonNode? o = PyJson.Parse(raw.ToString(0, next) + "\"\"" + shut);
        (from, safe, read, level) = (start, start, start, open.Count - 1);
        So = o as JsonObject;
        Step = So is null ? null : So.ContainsKey("do") ? So : Replies.StepsOf(So["act"])?.LastOrDefault();
    }

    void Read() {
        int to = Ended ? end : safe;
        if (to <= read) return;
        text.Append(PyJson.Parse($"\"{raw.ToString(read, to - read)}\"")!.GetValue<string>());
        read = to;
        more.Set();
    }

    void Complete(string action) {
        Read();
        foreach (var (k, v) in PyJson.Parse(action) as JsonObject ?? [])
            if (Step is not null) Step[k] = v?.DeepClone();
        Whole = true;
        more.Set();
        rest.TrySetResult(true);
    }

    /// <summary>Nothing more will be taken.</summary>
    /// <param name="why">For the model.</param>
    public void Close(string why) {
        if (Whole || Why is not null) return;
        Why = why;
        if (Step is not null) Step["text"] = Text;
        more.Set();
        rest.TrySetResult(false);
    }

    /// <summary>Waits until there is more of the text than when this was last asked. False: there will be no more.</summary>
    public async Task<bool> More() {
        if (Why is not null || Ended && !more.IsSet) return false;
        await more.Wait();
        more.Clear();
        return true;
    }

    /// <summary>Waits until the whole action is there. False: it will not be.</summary>
    public Task<bool> Rest() => rest.Task;

    /// <summary>The reply as if it had ended with what there is of this action.</summary>
    public string Cut() => raw.ToString(0, read) + '"' + shut;
}
