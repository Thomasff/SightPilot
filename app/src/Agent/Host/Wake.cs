using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SightPilot.Agent.Host;

/// <summary>wake.py: whether words heard are meant for the assistant, asked while no task runs, and during one while the caret is in
/// our empty input box. Only the words are sent, never the screen.</summary>
public static partial class Wake {
    const string SystemZh = """
        你是电脑助手的“听筒”。助手能替用户操作这台电脑，也能回答问题。麦克风一直开着，现在没有任务在进行。下面是刚听到、由程序自动识别的话，可能有同音错字、漏字，也可能因停顿分成几行。判断它是不是对助手说的，只输出一个字：是 或 否。

        - 是：要在电脑上做一件事，或在问电脑、软件、屏幕上的内容，或接着上一个任务往下说。话没说全、有错字，但看得出是这类意思，也算。
        - 否：和别人聊天、打电话，自言自语或感叹，视频、歌曲里的人声，语气词，以及叫别人做电脑以外的事。
        - 提到电脑或软件，但只是在议论，没有要求也没有提问，是否。
        - 拿不准时看有没有要助手做或回答的事：有就是，没有就否。
        """;
    static readonly string BusyZh = SystemZh.Replace("现在没有任务在进行", "助手正在做一个任务").Replace(
        "或接着上一个任务往下说", "或在改正、补充、叫停、催促、问起正在做的任务");
    const string IdleNow = "no task is running now", IdleWish = "or carrying on from the last task";
    const string SystemEn = $"""
        You are the "ears" of a computer assistant. The assistant can operate this computer for the user and can also answer questions. The microphone is always on, and {IdleNow}. Below is what was just heard, recognized automatically by the program. It may have wrong words that sound alike or missing words, and a pause may have split it into several lines. Judge whether it was said to the assistant, and output only one word: yes or no.

        - yes: asking for something to be done on the computer, or asking about the computer, an app or what is on the screen, {IdleWish}. It also counts when the sentence is incomplete or has wrong words, as long as you can tell that it is of this kind.
        - no: chatting with someone else, being on the phone, talking to oneself or exclaiming, voices in videos or songs, filler sounds, and telling someone to do things that have nothing to do with the computer.
        - If a computer or an app is mentioned but only talked about, with no request and no question, the answer is no.
        - When unsure, see whether there is something for the assistant to do or answer: if so yes, if not no.
        """;
    static readonly string BusyEn = SystemEn.Replace(IdleNow, "the assistant is doing a task").Replace(
        IdleWish, "or correcting, adding to, stopping, hurrying or asking about the task that is being done");
    static string System => Lang.Of(SystemZh, SystemEn);
    static string Busy => Lang.Of(BusyZh, BusyEn);

    /// <param name="texts">What was heard, in order.</param>
    /// <param name="last">The task that just ended, if any: what was asked, and what was answered.</param>
    /// <param name="task">What was asked, where it is still being done.</param>
    public static List<JsonObject> Messages(IReadOnlyList<string> texts, (string Asked, string Answered)? last = null, string? task = null) {
        bool busy = !string.IsNullOrEmpty(task);
        string before = busy ? Lang.Of($"正在做的任务：用户说「{task}」\n", $"The task being done: the user said “{task}”\n")
            : last is var (asked, answered) ? Lang.Of($"上一个任务：用户说「{asked}」，助手最后说「{(answered != "" ? answered : "（没有说话）")}」\n",
                $"The last task: the user said “{asked}”, and the assistant said last “{(answered != "" ? answered : "(nothing)")}”\n") : "";
        return [new() { ["role"] = "system", ["content"] = busy ? Busy : System },
                new() { ["role"] = "user", ["content"] = before + Lang.Of("听到：\n", "Heard:\n") + string.Join('\n', texts) }];
    }

    [GeneratedRegex(@"\A\W*yes\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Yes();
    [GeneratedRegex(@"\A\W*no\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex No();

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
            if (reply.StartsWith('是') || Yes().IsMatch(reply)) return true;
            if (reply.StartsWith('否') || No().IsMatch(reply)) return false;
        }
        return null;
    }
}
