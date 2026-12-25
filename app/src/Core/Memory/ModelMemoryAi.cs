using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>
/// Answers with the main model. Each page's conversation is kept as it was sent, tool calls, results and thoughts
/// included, and only grows at its end, so that the service finds most of it in its cache.
/// The model thinks, a little: without that it changed more than was asked for in tests,
/// and here nobody waits for the next click.
/// A long conversation is summed up in the background once an answer is complete, as the tasks do it.
/// The next answer starts from the summary if it is there by then. The page shows the whole conversation all the same.
/// </summary>
/// <param name="model">The one to ask now; null while there is no key.</param>
/// <param name="note">Hears of every request, see <see cref="ModelClient"/>.</param>
public class ModelMemoryAi(Func<ModelAt?> model, Action<JsonObject> note) : IMemoryAi {
    const int MaxRounds = 20, MaxTokens = 8000, ShowMs = 50;
    /// <summary>Tokens from which a conversation is summed up, and how many more to wait for after that failed.</summary>
    const int LongTokens = 60000, RetryTokens = 8000;
    /// <summary>So many of the user's messages, with all that followed them, stay as they are.</summary>
    const int KeepTurns = 2;
    /// <summary>What is left must be at most this share, or it is not worth losing the cache.</summary>
    const double Gain = 0.6;
    static string SummaryAsk => Language.Of(SummaryAskZh, SummaryAskEn);
    const string SummaryAskZh = """
        【总结】前面的对话太长，较早的部分马上要换成你现在写的总结。之后你只看得到：用户说过的每句话原文、最近两轮对话、这一页现在的内容，还有这份总结。写给接着聊的自己看，直接写正文，不要调用工具，也不要回答用户：
        - 按先后写，由粗到细。前面已经有总结的，合成一份，更早的写得更粗。
        - 一定要写：商量出的结论和理由；你提过、用户还没答复的建议；改了哪些、原来是什么；用户撤销或不同意的改动；哪些已经保存，哪些还没有。
        - 读过的别的页和历史对话里，只写以后还用得上的内容。编号（如 m3、r1）照原样写。
        - 不超过 1000 字。
        """;
    const string SummaryAskEn = """
        [SUMMARY] The conversation so far is too long. Its earlier part is about to be replaced by the summary you write now. After that you will only see: every message of the user's word for word, the last two rounds of the conversation, what this page holds now, and this summary. Write it for yourself, who goes on with the conversation. Write the text directly, do not call any tool, and do not answer the user:
        - Write in order of time, from rough to detailed. If there already is a summary above, merge it into this one, with the older parts rougher.
        - Always include: conclusions reached and the reasons for them; suggestions you made that the user has not answered yet; what was changed and what it was before; changes the user undid or did not agree to; what has been saved and what has not.
        - Of other pages and past conversations you read, write only what will still be of use. Copy refs (such as m3, r1) exactly.
        - At most 700 words.
        """;

    sealed class Talk(string page) {
        public JsonArray Messages { get; set; } = [Message("system", IMemoryAi.Instructions(page))];
        /// <summary>The user's words, each with the place of its message; -1 once that gave way to a summary.</summary>
        public List<(int At, string Said)> Words { get; set; } = [];
        /// <summary>Being written, and the place of the first message that stays.</summary>
        public (Task<string> Text, int Keep)? Summary { get; set; }
        public CancellationTokenSource Gone { get; } = new();
        public long SumFrom { get; set; } = LongTokens;
        /// <summary>How many of the page's messages are in it.</summary>
        public int Heard { get; set; }
    }

    readonly Dictionary<string, Talk> talks = [];

    static JsonObject Message(string role, string content) => new() { ["role"] = role, ["content"] = content };

    public async Task Reply(AiTurn turn, MemoryTools tools, Action<string> say, CancellationToken stop) {
        // One user message is also there when the first answer broke off and is tried again; then more came after it.
        bool fresh = turn.Messages[^1].Kind == "user" && turn.Messages.Count(m => m.Kind == "user") == 1;
        // An answer still being stopped keeps the old one to itself.
        if (!talks.TryGetValue(turn.Page, out var talk) || fresh) {
            talk?.Gone.Cancel();
            talks[turn.Page] = talk = new(turn.Page);
        }
        TakeSummary(talk, turn.Now);
        Hear(talk, turn.Messages);
        var at = model() ?? throw new UserError(Texts.TalkNoKey);

        string before = "";   // what the page still shows in the same place
        for (int round = 0; round < MaxRounds; round++) {
            var answer = await Ask(at, talk, before, say, stop);
            var message = Message("assistant", answer.Text);
            if (answer.Reasoning != "") message["reasoning_content"] = answer.Reasoning;
            if (answer.Calls.Count > 0) {
                Run(talk, message, answer.Calls, tools, out bool any);
                before = any ? "" : before + answer.Text + (answer.Text == "" ? "" : "\n\n");
                continue;
            }
            if (answer.Text != "") talk.Messages.Add(message);
            if (!answer.Full) throw new UserError(Texts.TalkTooLong);
            if (answer.Text == "") throw new UserError(Texts.TalkNoAnswer);
            if (answer.Input >= Math.Min(talk.SumFrom, at.Context / 2 ?? long.MaxValue)) SumUp(at, talk, answer.Input.Value);
            return;
        }
        throw new UserError(Texts.TalkManySteps);
    }

    void SumUp(ModelAt at, Talk talk, long size) {
        var words = talk.Words.Where(w => w.At > 1).ToList();
        if (talk.Summary is not null || words.Count < KeepTurns || words[^KeepTurns].At < 3) return;
        talk.SumFrom = size + RetryTokens;
        talk.Summary = (Write(), words[^KeepTurns].At);

        async Task<string> Write() {
            var all = talk.Messages.DeepClone().AsArray();
            all.Add(Message("user", SummaryAsk));
            try {
                // Tools and thinking as in the conversation, to find that in the cache.
                var answer = await ModelClient.Ask(at, new("compact", all) { Tools = MemoryTools.Specs, Think = true, MaxTokens = MaxTokens }, note, null, talk.Gone.Token);
                return answer.Full && answer.Calls.Count == 0 ? answer.Text.Trim() : "";
            } catch (Exception e) when (e is UserError or OperationCanceledException) {
                return "";   // the conversation goes on as it is
            }
        }
    }

    /// <summary>Puts a finished summary in the place of what it covers.</summary>
    static void TakeSummary(Talk talk, string now) {
        if (talk.Summary is not { Text.IsCompleted: true } sum) return;
        talk.Summary = null;
        if (!sum.Text.IsCompletedSuccessfully || sum.Text.Result is not { Length: > 0 } text) return;
        string said = string.Join('\n', talk.Words.Where(w => w.At < sum.Keep).Select(w => Language.Of($"「{w.Said}」", $"“{w.Said}”")));
        JsonArray messages = [talk.Messages[0]!.DeepClone(),
            Message("user", Language.Of(
                $"（更早的对话已换成总结）\n{now}\n用户说过的话，原文，按先后：\n{said}\n\n总结：\n{text}",
                $"(The earlier conversation was replaced by a summary)\n{now}\nWhat the user said, word for word, in order:\n{said}\n\nSummary:\n{text}"))];
        foreach (var m in talk.Messages.Skip(sum.Keep)) messages.Add(m!.DeepClone());
        if (messages.ToJsonString().Length > Gain * talk.Messages.ToJsonString().Length) return;
        talk.Messages = messages;
        talk.Words = [.. talk.Words.Select(w => (w.At < sum.Keep ? -1 : w.At - sum.Keep + 2, w.Said))];
        talk.SumFrom = LongTokens;
    }

    /// <summary>Takes in what is new on the page. Replies and steps are here already, in full.</summary>
    static void Hear(Talk talk, IReadOnlyList<AiMessage> messages) {
        var told = new StringBuilder();
        bool asked = false;
        foreach (var m in messages.Skip(talk.Heard)) {
            if (m.Kind == "notice") told.Append(Language.Of($"（页面对用户说：{m.Text}）\n", $"(The page tells the user: {m.Text})\n"));
            if (m.Kind != "user") continue;
            talk.Words.Add((talk.Messages.Count, m.Said));
            talk.Messages.Add(Message("user", told + m.Text));
            told.Clear();
            asked = true;
        }
        talk.Heard = messages.Count;
        // Tried again. After words of the user's or the result of a tool it can simply go on.
        if (!asked && (told.Length > 0 || (string?)talk.Messages[^1]!["role"] == "assistant"))
            talk.Messages.Add(Message("user", told + Language.Of("（刚才的回答中断了，请接着答完用户的上一句话。）", "(Your answer was just cut off. Please go on and finish answering the user's last message.)")));
    }

    async Task<ModelAnswer> Ask(ModelAt at, Talk talk, string before, Action<string> say, CancellationToken stop) {
        string text = "", shown = "";
        long last = 0;
        void Show() {
            if (shown == text) return;
            say(before + (shown = text));
            last = Stopwatch.GetTimestamp();
        }
        try {
            var request = new ModelRequest("memory", talk.Messages) { Tools = MemoryTools.Specs, Think = true, MaxTokens = MaxTokens };
            var answer = await ModelClient.Ask(at, request, note, soFar => {
                text = soFar;
                // Every time all of the conversation goes to the page.
                if (Stopwatch.GetElapsedTime(last).TotalMilliseconds >= ShowMs) Show();
            }, stop);
            Show();
            return answer;
        } catch (Exception e) {
            // The user has read it and may refer to it.
            Show();
            if (text != "") talk.Messages.Add(Message("assistant", text));
            if (e is ModelError { Code: "400" or "413" } && talk.Messages.Any(m => (string?)m!["role"] == "assistant"))
                throw new UserError(string.Format(Texts.TalkMaybeLong, e.Message));
            throw;
        }
    }

    /// <summary>Whatever happens, every call gets a result: without one the service refuses the conversation from then on.</summary>
    /// <param name="any">Whether one of them worked, which the page shows.</param>
    static void Run(Talk talk, JsonObject message, IReadOnlyList<ToolCall> calls, MemoryTools tools, out bool any) {
        var read = calls.Select(c => (c.Id, c.Name, Args: Arguments(c.Arguments))).ToList();
        message["tool_calls"] = new JsonArray([.. read.Select((c, i) => (JsonNode)new JsonObject {
            ["id"] = c.Id, ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Args is null ? "{}" : calls[i].Arguments },
        })]);
        talk.Messages.Add(message);
        any = false;
        int done = 0;
        void Answer(string result) => talk.Messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = read[done++].Id, ["content"] = result });
        try {
            foreach (var c in read) {
                string result;
                try {
                    result = tools.Call(c.Name, c.Args ?? throw new UserError(Language.Of("参数不是完整的 JSON 对象", "The arguments are not a complete JSON object")));
                    any = true;
                } catch (UserError e) {
                    result = Language.Of("没有做成：", "Not done: ") + e.Message;
                }
                Answer(result);
            }
        } finally {
            while (done < read.Count) Answer(Language.Of("没有执行，回答中断了", "Not run: the answer was cut off"));
        }
    }

    static JsonObject? Arguments(string json) {
        try {
            var args = JsonNode.Parse(json.Trim() is { Length: > 0 } s ? s : "{}") as JsonObject;
            _ = args?.Count;   // a key given twice shows only now
            return args;
        } catch (Exception e) when (e is JsonException or ArgumentException) {
            return null;
        }
    }
}
