using System.Text.Json.Nodes;

namespace SightPilot.Agent.Host;

/// <summary>wake.py: whether words heard are meant for the assistant, asked while no task runs, and during one while the caret is in
/// our empty input box. Only the words are sent, never the screen.</summary>
public static class Wake {
    const string System = """
        你是电脑助手的“听筒”。助手能替用户操作这台电脑，也能回答问题。麦克风一直开着，现在没有任务在进行。下面是刚听到、由程序自动识别的话，可能有同音错字、漏字，也可能因停顿分成几行。判断它是不是对助手说的，只输出一个字：是 或 否。

        - 是：要在电脑上做一件事，或在问电脑、软件、屏幕上的内容，或接着上一个任务往下说。话没说全、有错字，但看得出是这类意思，也算。
        - 否：和别人聊天、打电话，自言自语或感叹，视频、歌曲里的人声，语气词，以及叫别人做电脑以外的事。
        - 提到电脑或软件，但只是在议论，没有要求也没有提问，是否。
        - 拿不准时看有没有要助手做或回答的事：有就是，没有就否。
        """;
    static readonly string Busy = System.Replace("现在没有任务在进行", "助手正在做一个任务").Replace(
        "或接着上一个任务往下说", "或在改正、补充、叫停、催促、问起正在做的任务");

    /// <param name="texts">What was heard, in order.</param>
    /// <param name="last">The task that just ended, if any: what was asked, and what was answered.</param>
    /// <param name="task">What was asked, where it is still being done.</param>
    public static List<JsonObject> Messages(IReadOnlyList<string> texts, (string Asked, string Answered)? last = null, string? task = null) {
        bool busy = !string.IsNullOrEmpty(task);
        string before = busy ? $"正在做的任务：用户说「{task}」\n"
            : last is var (asked, answered) ? $"上一个任务：用户说「{asked}」，助手最后说「{(answered != "" ? answered : "（没有说话）")}」\n" : "";
        return [new() { ["role"] = "system", ["content"] = busy ? Busy : System },
                new() { ["role"] = "user", ["content"] = before + "听到：\n" + string.Join('\n', texts) }];
    }

    /// <summary>true or false, or null if no model gave an answer.</summary>
    /// <param name="calls">Tried in order.</param>
    public static async Task<bool?> Addressed(IReadOnlyList<AskShort> calls, IReadOnlyList<string> texts, (string Asked, string Answered)? last = null, string? task = null, CancellationToken cancel = default) {
        foreach (var call in calls) {
            string? reply;
            try {
                reply = await call(Messages(texts, last, task), cancel);
            } catch (Exception) when (!cancel.IsCancellationRequested) {
                continue;
            }
            cancel.ThrowIfCancellationRequested();
            reply = PyText.Strip(reply ?? "");
            if (reply.StartsWith('是')) return true;
            if (reply.StartsWith('否')) return false;
        }
        return null;
    }
}
