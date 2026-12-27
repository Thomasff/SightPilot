using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

// When the model is asked what it learned: once the user has given it nothing to do for a while or went to another conversation. One
// thing to them is often several tasks, and after each of them too little would be known.
public sealed partial class Host {
    /// <summary>LearnAfterS: with no new task for this long. CatchUpS: after the start, for what was not asked before the app was closed. LeftS:
    /// after another conversation was opened, as one is opened too before the one there was is deleted.</summary>
    internal double LearnAfterS = 600, CatchUpS = 30, LeftS = 10;
    /// <summary>What the user says during a task mostly tells the next step, and seldom what is worth noting.</summary>
    const int HintEvery = 10;
    int interjections;   // in all tasks since the start
    CancellationTokenSource? resting;
    readonly HashSet<string> learning = [];
    bool caughtUp;

    /// <summary>The user said something during a task. Whether the slow layer is to be reminded of its notes.</summary>
    internal bool Interjection() => ++interjections % HintEvery == 0;

    /// <summary>The user has nothing more for us for now.</summary>
    void Rest(string? conversation) {
        resting?.Cancel();
        _ = Wait((resting = new()).Token);
        async Task Wait(CancellationToken over) {
            try {
                await Task.Delay(TimeSpan.FromSeconds(LearnAfterS), over);
            } catch (OperationCanceledException) {
                return;
            }
            Later(Learn(conversation), last: false);
        }
    }

    /// <summary>Once, for all conversations whose trace is there.</summary>
    void CatchUp() {
        if (caughtUp || Jobs.Memory is null) return;
        caughtUp = true;
        _ = Wait();
        async Task Wait() {
            await Task.Delay(TimeSpan.FromSeconds(CatchUpS));
            if (!Jobs.Closed) Later(All(), last: false);
        }
        async Task All() {
            foreach (string conversation in Jobs.Traced())
                if (!(Busy() && conversation == Conversation)) await Learn(conversation);
        }
    }

    /// <summary>The user went to another conversation.</summary>
    /// <param name="over">Of its last task, which may still be ending.</param>
    async Task LearnOnce(Signal over, string conversation) {
        await over.Wait();
        await Task.Delay(TimeSpan.FromSeconds(LeftS));
        if (!Jobs.Closed) Later(Learn(conversation), last: false);
    }

    async Task Learn(string? conversation) {
        if (Jobs.TraceFile(conversation) is not { } file || Jobs.Memory is not { } home || !learning.Add(file)) return;
        try {
            var found = await Task.Run(() => Lessons.Read(file));
            if (found?.Enough != true || !PyPath.Exists(file) || Connect(Setup, r => Note(HostText.With(r, ("task", found.Task), ("conversation", conversation)), null)) is not { } model) return;
            var reply = await model.Ask(found.Ask(home), "low");
            // Not reached: another time. An empty answer is one too, or the same would be paid for again and again.
            if (reply.Finish is { } end && (end.StartsWith("http-", StringComparison.Ordinal) || end.StartsWith("network:", StringComparison.Ordinal)) || !PyPath.Exists(file)) return;
            var written = File.GetLastWriteTimeUtc(file);
            var kept = Replies.Parse(reply.Raw ?? "") is { } answer ? found.Keep(home, answer) : [Lang.Of("整理的输出格式不对", "The answer was not in the right format")];
            new Trace(Setup, conversation, found.Task).Write(new() {
                ["kind"] = "learned", ["upTo"] = found.UpTo, ["kept"] = new JsonArray([.. kept.Select(x => JsonValue.Create(x))]), ["raw"] = reply.Raw,
                ["usage"] = reply.Usage?.DeepClone(), ["finish"] = reply.Finish,
            });
            foreach (string app in found.Apps)
                if (Lessons.TooMany(home, app) is { } many && Replies.Parse((await model.Ask(Lessons.AskAway(app, many), "low")).Raw ?? "") is { } picked && PyPath.Exists(file))
                    new Trace(Setup, conversation, found.Task).Write(new() { ["kind"] = "shelved", ["app"] = app, ["kept"] = Lessons.PutOnShelf(many, picked) });
            if (PyPath.Exists(file)) File.SetLastWriteTimeUtc(file, written);   // it tells how old an unfinished task is
        } finally {
            learning.Remove(file);
        }
    }
}
