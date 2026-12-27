using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;
using Async = System.Threading.Tasks.Task;

namespace SightPilot.Agent.Host;

/// <summary>Tokens. On disk Python writes 12 or 12.0, by how they came about.</summary>
readonly record struct Amount(double Value, bool Whole) {
    public static Amount operator +(Amount a, Amount b) => new(a.Value + b.Value, a.Whole && b.Whole);

    public JsonNode Json() => Whole ? JsonValue.Create((long)Value) : JsonValue.Create(Value);

    /// <summary>sum(): what is lost in adding up is put back at the end.</summary>
    public static Amount Sum(IEnumerable<Amount> all) {
        double sum = 0, lost = 0;
        bool whole = true;
        foreach (var x in all) {
            double next = sum + x.Value;
            if (!whole && !x.Whole) lost += Math.Abs(sum) >= Math.Abs(x.Value) ? sum - next + x.Value : x.Value - next + sum;
            sum = next;
            whole &= x.Whole;
        }
        return new(lost != 0 && double.IsFinite(lost) ? sum + lost : sum, whole);
    }
}

/// <summary>What the model is sent, and how it is kept.</summary>
public sealed partial class Worker {
    const int LongTokens = 130_000;   // from which the context is summed up; deepseek-flash takes 1M (2026-12-24)
    const int SumRetry = 8000;        // so many more after a summary failed
    const double PerChar = 0.45;      // tokens, estimated until the service tells; Chinese text of the file tools
    const int PictureTokens = 1000;   // about what deepseek-flash counts at most

    /// <summary>Half a character becomes a question mark.</summary>
    static readonly Encoding Utf8 = Encoding.GetEncoding("utf-8", new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);
    static readonly Encoding Strict = new UTF8Encoding(false, true);

    static string? Text(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;

    /// <summary>A number of tokens; 0 where there is none.</summary>
    static long Count(JsonNode? o) => o?.GetValueKind() == JsonValueKind.Number ? (long)double.Parse(PyJson.Write(o), CultureInfo.InvariantCulture) : 0;

    static List<JsonObject> Calls(JsonObject message) => message["tool_calls"] is JsonArray calls ? [.. calls.Cast<JsonObject>()] : [];

    static JsonArray Json(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode?)t)]);

    static JsonObject Said(string role, string text) => new() { ["role"] = role, ["content"] = text };

    static JsonObject Answer(string call, string text) => new() { ["role"] = "tool", ["tool_call_id"] = call, ["content"] = text };

    // ---------- context ----------

    /// <summary>Tokens from which to sum up, with a model that may take less than ours.</summary>
    int Room() => crew.Room is int most and not 0 ? (int)Math.Min(LongTokens, most * 6L / 10) : LongTokens;

    /// <summary>What it was sent out with.</summary>
    string Order() {
        var parts = new List<string> { Lang.Of($"你的编号是 {Id}。主 Agent 派给你的任务：\n{Task}", $"Your id is {Id}. The task the main agent gave you:\n{Task}") };
        if (Files.Count > 0) parts.Add(Lang.Of("会用到的文件：\n", "Files you will need:\n") + string.Join('\n', Files));
        if (Given.Count > 0) parts.Add(Quoted(Given) + Lang.Of("\n原话是整件事，供你理解用意。里面没有写进上面任务的部分由主 Agent 做，你不要做。",
            "\nThese words are about the whole matter, so that you understand the intention. Whatever in them is not part of the task above is done by the main agent; do not do it."));
        if (!string.IsNullOrEmpty(Then)) parts.Add(Lang.Of($"你做完以后主 Agent 会接着做：{Then}。这一步不归你做",
            $"Once you are done, the main agent goes on with: {Then}. That step is not yours to do"));
        if (crew.Hooks.Here() is { Length: > 0 } here) parts.Add(here);
        if (crew.Hooks.Wishes() is { Length: > 0 } wishes) parts.Add(wishes);
        return string.Join("\n\n", parts);
    }

    /// <summary>Put a summary in the place of all but the last rounds. What must stay word for word does not depend on it.</summary>
    async Async Compact() {
        var reply = await Request(Said("user", SummaryTail), "compact");
        var message = reply?.Message ?? [];
        string text = PyText.Strip(Text(message["content"]) ?? "");
        if (text == "" || Calls(message).Count > 0 || reply!.Finish == "length") {
            Long = Size.Value + SumRetry;
            return;
        }
        // Whatever it read before does not count as read any more, and what it read of skills is put back.
        string skills = kit!.Compacted(Skills);
        List<string> told = [.. Mail.Take(Heard).Where(t => t.Keep).Select(t => t.Text)], parts = [Lang.Of("（更早的内容已换成总结）",
            "(Earlier content has been replaced by a summary)"), Order()];
        if (told.Count > 0) parts.Add(Lang.Of("派出后收到的消息，原文，按先后：\n", "Messages received since you were sent out, word for word, in order:\n") + string.Join('\n', told));
        if (!string.IsNullOrEmpty(Question)) parts.Add(Lang.Of($"你问过、还没有得到回答的：\n{Question}", $"What you asked and has not been answered yet:\n{Question}"));
        if (Changed.Count > 0) parts.Add(Lang.Of("你改过的文件（程序记录）：\n", "Files you have changed (recorded by the program):\n") + string.Join('\n', Changed));
        if (skills != "") parts.Add(Lang.Of($"已读过的 skill：\n{skills}", $"Skills already read:\n{skills}"));
        if (kit.UnderWay() is { Length: > 0 } runs) parts.Add(runs);
        parts.AddRange([Lang.Of($"到最近几步为止的总结：\n{text}", $"Summary of everything up to the last few steps:\n{text}"), Lang.Of("要改的文件先重新读，不要凭总结改。",
            "Read a file again before you change it; do not change it going by the summary.")]);
        List<JsonObject> head = [Messages[0], Said("user", string.Join("\n\n", parts))];
        int keep = Tail();
        Messages = [.. head, .. Messages.TakeLast(keep)];
        (Size, Long) = (Amount.Sum(Messages.Select(Weigh)), Room());
        Write($"{{\"kind\": \"compact\", \"head\": [{string.Join(", ", head.Select(m => PyJson.Write(m)))}], \"keep\": {keep}}}");
        crew.Hooks.Trail(this, new() { ["kind"] = "compact", ["text"] = text, ["tokens"] = (long)Math.Round(Size.Value) });
    }

    /// <summary>How many messages at the end stay: whole rounds, so that no result is without its call.</summary>
    int Tail() {
        int keep = 0;
        var starts = Enumerable.Range(0, Messages.Count).Where(i => i > 1 && Text(Messages[i]["role"]) == "assistant");
        foreach (int i in starts.TakeLast(crew.Pace.KeepRounds).Reverse()) {
            if (Amount.Sum(Messages.Skip(i).Select(Weigh)).Value > crew.Pace.KeepChars * PerChar) break;
            keep = Messages.Count - i;
        }
        return keep;
    }

    /// <summary>For the main agent: what is too long goes into a file.</summary>
    string Short(string text) {
        if (PyText.Len(text) <= MessageChars) return text;
        string head = PyText.Slice(text, 0, MessageChars - 200);
        string rest = Lang.Of("……\n（太长，后面省略了）", "...\n(Too long; the rest is left out)");
        if (crew.Folder is null) return head + rest;
        byte[] data = Utf8.GetBytes(text);
        string path = PyPath.Join(crew.Folder, "outputs", $"{Id}-{PictureFile.Crc(data):x8}.txt");   // the same text again, the same file
        try {
            Directory.CreateDirectory(PyPath.DirName(path));
            File.WriteAllBytes(path, data);
        } catch (Exception e) when (FileErrors.Any(e)) {
            return head + rest;
        }
        return head + Lang.Of($"……\n（太长，全文在 {path}，要看就用 read）", $"...\n(Too long; all of it is in {path}, use read to see it)");
    }

    /// <summary>Keep a picture as it is sent, and return its name; null if it cannot be read.</summary>
    async Task<string?> Shot(string path) {
        byte[] data;
        string kind;
        try {
            (data, kind) = await Async.Run(() => PictureFile.Load(path));
        } catch (Exception e) when (FileErrors.Any(e) || e is ToolError or InvalidDataException) {
            return null;
        }
        string? folder = crew.Folder is null ? null : PyPath.Join(crew.Folder, "outputs");
        int n = 1;
        while (crew.Shots.ContainsKey($"{Id}-{n}.{kind}") || folder is not null && PyPath.Exists(PyPath.Join(folder, $"{Id}-{n}.{kind}"))) n++;
        string name = $"{Id}-{n}.{kind}";
        crew.Shots[name] = DataUrl(data, kind);
        if (folder is not null)
            try {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(PyPath.Join(folder, name), data);
            } catch (Exception e) when (FileErrors.Any(e)) { }   // there until the software is closed
        return name;
    }

    /// <summary>A message as the service takes it: the context names pictures only.</summary>
    JsonObject Sendable(JsonObject message) {
        if (message["content"] is not JsonArray parts) return message;
        var sent = new JsonObject();
        foreach (var (k, v) in message)
            sent[k] = k == "content" ? new JsonArray([.. parts.Select(p => Text(p!["type"]) == "image_url" ? LoadShot(p) : p.DeepClone())]) : v?.DeepClone();
        return sent;
    }

    JsonObject LoadShot(JsonNode part) {
        string name = Text(part["image_url"]!["url"])!;
        if (name.StartsWith("file:", StringComparison.Ordinal)) name = name[5..];
        if (!crew.Shots.ContainsKey(name) && crew.Folder is not null)
            try {
                crew.Shots[name] = DataUrl(FileText.Bytes(PyPath.Join(crew.Folder, "outputs", name)), name[(name.LastIndexOf('.') + 1)..]);
            } catch (Exception e) when (FileErrors.Any(e)) { }
        return crew.Shots.TryGetValue(name, out string? url) ? new() { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = url } }
            : new() { ["type"] = "text", ["text"] = Lang.Of("（这张图片已经不在了，要看就重新读）", "(This picture is no longer there; read it again if you need to see it)") };
    }

    // ---------- on disk ----------

    void Add(JsonObject message) {
        Messages.Add(message);
        Size += Weigh(message);
        if (crew.Folder is not null) Write($"{{\"kind\": \"message\", \"message\": {PyJson.Write(message)}, \"heard\": {Heard}}}");
    }

    internal void Found() {
        if (crew.Folder is not null)
            try {
                Directory.CreateDirectory(PyPath.Join(crew.Folder, "agents"));
            } catch (Exception e) when (FileErrors.Any(e)) { }   // told when it is written
        Write(new JsonObject {
            ["kind"] = "head", ["v"] = 1, ["id"] = Id, ["title"] = Title, ["task"] = Task, ["files"] = Json(Files), ["then"] = Then, ["words"] = Json(Given),
            ["model"] = crew.Hooks.Model()?.Name, ["at"] = At,
        });
    }

    internal void Save() => Write(new JsonObject {
        ["kind"] = "state", ["state"] = State, ["then"] = Then, ["question"] = Question, ["asked"] = Asked, ["result"] = Result, ["changed"] = Json(Changed),
        ["fresh"] = Json(Fresh), ["skills"] = Json(Skills), ["locked"] = Locked, ["tokens"] = Tokens, ["size"] = Size.Json(), ["at"] = At,
    });

    void Write(JsonObject entry) {
        if (crew.Folder is not null) Write(PyJson.Write(entry));
    }

    void Write(string line) {
        if (crew.Folder is null) return;
        string path = PyPath.Join(crew.Folder, "agents", $"{Id}.jsonl");
        try {
            // Stays open while it works: opening may take long, and holds up the loop.
            file ??= new(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 0);
            file.Seek(0, SeekOrigin.End);
            file.Write(Utf8.GetBytes(line + "\n"));
            if (Job is null) Close();
        } catch (Exception e) when (FileErrors.Any(e)) {   // it can do its work all the same
            Console.Error.WriteLine($"{path}: {FileErrors.Why(e)}");
        }
    }

    void Close() {
        var f = file;
        file = null;
        f?.Dispose();
    }

    /// <summary>One from an earlier time, or null if there is nothing to be made of it. It does not go on by itself.</summary>
    internal static Worker? Load(Crew crew, string path) {
        Worker? w = null;
        static JsonNode? Of(JsonObject e, string key) => e.TryGetPropertyValue(key, out var v) ? v : throw new KeyNotFoundException(key);
        static string Str(JsonObject e, string key) => Of(e, key)!.GetValue<string>();
        static string? Maybe(JsonObject e, string key) => Of(e, key)?.GetValue<string>();
        static List<string> All(JsonObject e, string key) => [.. Of(e, key)!.AsArray().Select(x => x!.GetValue<string>())];
        static JsonObject Taken(JsonNode? message) {
            var m = message!.AsObject();
            Of(m, "content");
            return (JsonObject)m.DeepClone();   // it belongs to its line
        }
        try {
            byte[] data = FileText.Bytes(path);
            int whole = data.AsSpan().LastIndexOf((byte)'\n') + 1;
            if (whole < data.Length)   // it was cut in the middle of a line
                using (var f = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) f.SetLength(whole);
            for (int from = 0, to; from < whole; from = to + 1) {
                to = from + data.AsSpan(from).IndexOf((byte)'\n');
                JsonNode? line;
                try {
                    line = PyJson.Parse(Strict.GetString(data, from, to - from).TrimStart('\ufeff'));
                } catch (Exception e) when (e is JsonException or DecoderFallbackException) {
                    continue;
                }
                var x = line!.AsObject();
                switch (Text(Of(x, "kind"))) {
                    case "head":
                        string ident = PyPath.SplitExt(PyPath.BaseName(path)).Root;
                        w = new(crew, ident, Str(x, "task"), All(x, "files"), Maybe(x, "then"), All(x, "words"), Str(x, "title")) {
                            At = Of(x, "at")!.GetValue<long>(),
                        };
                        break;
                    case "message":
                        var m = Taken(Of(x, "message"));
                        w!.Messages.Add(m);
                        w.Heard = Of(x, "heard")!.GetValue<int>();
                        w.Size += Weigh(m);
                        break;
                    case "told":
                        w!.Mail.Add(new(Str(x, "text"), Str(x, "note"), All(x, "words"), Of(x, "keep")!.GetValue<bool>()));
                        w.words.AddRange(w.Mail[^1].Words);
                        break;
                    case "compact":
                        int start = w!.Messages.Count - Of(x, "keep")!.GetValue<int>();
                        w.Messages = [.. Of(x, "head")!.AsArray().Select(Taken), .. w.Messages.Skip(start < 0 ? start + w.Messages.Count : start)];
                        w.Size = Amount.Sum(w.Messages.Select(Weigh));
                        break;
                    case "state":
                        (w!.State, w.Then, w.Question) = (Str(x, "state"), Maybe(x, "then"), Maybe(x, "question"));
                        (w.Asked, w.Result) = (Maybe(x, "asked"), Maybe(x, "result"));
                        foreach (var (key, list) in ((string, List<string>)[])[("changed", w.Changed), ("fresh", w.Fresh), ("skills", w.Skills)]) {
                            list.Clear();
                            list.AddRange(All(x, key));
                        }
                        (w.Locked, w.Tokens) = (Of(x, "locked")!.GetValue<bool>(), Of(x, "tokens")!.GetValue<long>());
                        var size = Of(x, "size")!;
                        w.Size = new(size.GetValue<double>(), !PyJson.Write(size).AsSpan().ContainsAny('.', 'e'));
                        w.At = Of(x, "at")!.GetValue<long>();
                        break;
                }
            }
        } catch (Exception e) when (FileErrors.Any(e) || e is KeyNotFoundException or NullReferenceException or InvalidOperationException or FormatException) {
            Console.Error.WriteLine($"{path}: {Kind(e)}");
            return null;
        }
        if (w is null) return null;
        if (!string.IsNullOrEmpty(w.Asked) && w.Messages.Exists(m => Text(m["tool_call_id"]) == w.Asked))
            w.Asked = w.Question = null;   // answered, and closed before that was noted
        if (w.Live) w.State = "left";
        return w;
    }

    static string Quoted(IEnumerable<string> words) => Lang.Of("用户的原话，按先后：\n", "The user's own words, in order:\n") + string.Join('\n', words.Select(w => Lang.Of($"「{w}」",
        $"“{w}”")));

    /// <summary>When a file or folder was last changed and its size; null if it is not there.</summary>
    static (long, long)? Stamp(string path) {
        if (path == "" || path.Contains('\0')) return null;
        try {
            string real = PyPath.RealPath(path);
            var f = new FileInfo(real);
            return f.Exists ? (f.LastWriteTimeUtc.Ticks, f.Length) : Directory.Exists(real) ? (Directory.GetLastWriteTimeUtc(real).Ticks, 0) : null;
        } catch (Exception e) when (FileErrors.Any(e) || e is ArgumentException or NotSupportedException) {
            return null;
        }
    }

    /// <summary>Tokens, estimated.</summary>
    static Amount Weigh(JsonObject message) {
        static Amount Chars(long n) => new(PerChar * n, false);
        if (message["content"] is JsonArray parts)
            return Amount.Sum(parts.Select(p => Text(p!["type"]) == "image_url" ? new(PictureTokens, true) : Chars(PyText.Len(p["text"]!.GetValue<string>()))));
        long calls = Calls(message).Sum(c => (long)PyText.Len(c["function"]!["arguments"]!.GetValue<string>()));
        return Chars(PyText.Len(message["content"]?.GetValue<string>() ?? "") + PyText.Len(Text(message["reasoning_content"]) ?? "") + calls);
    }

    static string DataUrl(byte[] data, string kind) => $"data:image/{kind};base64," + Convert.ToBase64String(data);
}
