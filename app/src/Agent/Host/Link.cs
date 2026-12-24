using System.Text.Json.Nodes;

namespace SightPilot.Agent.Host;

/// <summary>link.Link without run() and send(), which only experiments use: connects what the microphone hears to the running task, or starts one.</summary>
/// <param name="start">Begins a task from what was heard while none runs.</param>
/// <param name="show">Hears of every event, for the interface; "unclear" keeps the task stopped until the user speaks or Resume().</param>
/// <param name="judge">Awaited while no task runs, before anything is started, see Wake.Addressed(): true, false, or null when no
/// model could be asked. The interface then also gets {"type":"ignored"} when the words were not for the assistant, or
/// {"type":"unjudged","text":...} when no model could be asked; neither starts anything. null: every word heard starts a task.</param>
public class Link(Action<string>? start = null, Action<JsonObject>? show = null, Func<IReadOnlyList<string>, CancellationToken, Task<bool?>>? judge = null) {
    /// <summary>Words not judged yet.</summary>
    internal List<string> Heard = [];
    CancellationTokenSource? judging;

    /// <summary>The running task, if any.</summary>
    public virtual IListener? Session { get; set; }

    // What Mic has its own of.
    protected virtual void Start(string text) => start?.Invoke(text);
    protected virtual void Show(JsonObject e) => show?.Invoke(e);
    protected virtual bool Judges => judge is not null;
    protected virtual Task<bool?> Judge(IReadOnlyList<string> texts, CancellationToken cancel) => judge!(texts, cancel);
    /// <summary>The task that hears of it.</summary>
    protected virtual IListener? Running() => Session is { Status: null } s ? s : null;

    public void On(JsonObject e) {
        var s = Running();
        string kind = e["type"]!.GetValue<string>();
        Show(e);
        if (s is null && Judges) {
            if (kind == "onset") Drop();   // there is more to come
            else if (kind != "draft") {
                if (kind == "words") Heard.Add(Text(e));
                Ask();
            }
        } else if (kind == "words") {
            if (s is not null) s.Say(Text(e), voice: true);
            else Start(Text(e));
        } else if (s is not null && kind == "onset") s.Hear();
        else if (s is not null && kind is "nothing" or "error") s!.Misheard();
    }

    protected static string Text(JsonObject e) => e["text"]!.GetValue<string>();

    protected void Drop() {
        judging?.Cancel();
        judging = null;
    }

    protected void Ask() {
        Drop();
        if (Heard.Count == 0) return;
        judging = new();
        _ = Ruling(judging.Token);
    }

    async Task Ruling(CancellationToken cancel) {
        try {
            await Task.Yield();
            if (cancel.IsCancellationRequested) return;
            bool? meant = await Judge([.. Heard], cancel);
            if (cancel.IsCancellationRequested) return;
            string text = string.Concat(Heard);
            (Heard, judging) = ([], null);
            if (meant is false) Show(new() { ["type"] = "ignored" });
            else if (meant is null) Show(new() { ["type"] = "unjudged", ["text"] = text });
            else if (Running() is { } s) s.Say(text, voice: true);   // typed in the meantime
            else Start(text);
        } catch (Exception) when (cancel.IsCancellationRequested) {
        } catch (Exception e) {
            Console.Error.WriteLine(e);   // it ends the judging, not the core
        }
    }

    /// <summary>The user says to go on after "unclear".</summary>
    public virtual void Resume() => Session?.Misheard();
}
