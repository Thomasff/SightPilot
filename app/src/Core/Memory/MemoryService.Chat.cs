using System.Text.Json.Nodes;

namespace SightPilot.Core;

// The conversations about the memories, one for each page. They live as long as the app runs and are not kept in the history.
public partial class MemoryService {
    /// <param name="Kind">One of an Item of protocol.ts: "user", "reply", "step" or "notice", so that the pages show it the way
    /// they show any conversation.</param>
    sealed class Line(int id, string kind, string text) {
        public string Kind => kind;
        public string Text { get; set; } = text;
        /// <summary>What the model is told besides the user's words.</summary>
        public string Given { get; init; } = "";
        readonly long at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        public JsonObject Item() {
            var item = new JsonObject { ["id"] = $"t{id}", ["at"] = at, ["kind"] = kind, ["text"] = Text };
            if (kind == "step") item["ok"] = true;
            return item;
        }
    }

    sealed class Talk(string page) {
        public string Page => page;
        public List<Line> Lines { get; } = [];
        /// <summary>What the model was last shown of the page, so that it gets it again only when it changed.</summary>
        public string? Shown { get; set; }
        /// <summary>Someone else changed something while the model was answering.</summary>
        public bool Stale { get; set; }
        public CancellationTokenSource? Turn { get; set; }
        /// <summary>Why the last words got no full answer.</summary>
        public string? Failure { get; set; }
    }

    readonly Dictionary<string, Talk> talks = [];
    int lastLine;

    static JsonObject ChatEvent(Talk talk) => new() {
        ["type"] = "memory.chat", ["page"] = talk.Page, ["busy"] = talk.Turn is not null, ["error"] = talk.Failure,
        ["items"] = new JsonArray([.. talk.Lines.Select(l => (JsonNode)l.Item())]),
    };

    Talk TalkOn(string page) {
        page = Usual(page);
        if (!talks.TryGetValue(page, out var talk)) talks[page] = talk = new(page);
        return talk;
    }

    Line Put(Talk talk, string kind, string text, string given = "") {
        var line = new Line(++lastLine, kind, text) { Given = given };
        talk.Lines.Add(line);
        return line;
    }

    /// <summary>Tells the user something in the conversation that made a change.</summary>
    void Note(string page, string text) {
        var talk = TalkOn(page);
        Put(talk, "notice", text);
        hub.Emit(ChatEvent(talk));
    }

    void Say(string page, string text) {
        var talk = TalkOn(page);
        if (talk.Turn is not null) throw new UserError(Texts.TalkBusy);
        if (text.Length == 0) throw new UserError(Texts.MemoryEmpty);
        talk.Failure = null;
        Put(talk, "user", text, Given(talk));
        _ = Answer(talk);
    }

    /// <summary>Answers the user's last words once more.</summary>
    void Again(string page) {
        var talk = TalkOn(page);
        if (talk.Turn is not null || talk.Failure is null) return;
        talk.Failure = null;
        _ = Answer(talk);
    }

    string Given(Talk talk) {
        string now = Describe(talk.Page), name = Named(talk.Page);
        string start = talk.Shown is null ? Language.Of($"所有的页：{Pages()}\n", $"All pages: {Pages()}\n") : "";
        if (talk.Shown == now) return Language.Of($"用户正在看：{name}，内容没有变。\n", $"The user is looking at: {name}. Its content has not changed.\n");
        talk.Shown = now;
        return start + Language.Of($"用户正在看：{name}。这一页现在是：\n{now}", $"The user is looking at: {name}. This page is now:\n{now}");
    }

    /// <summary>The changes just made belong to a conversation; those answering meanwhile in the others do not know of them.</summary>
    void Own(string page) {
        foreach (var t in Staged) t.By ??= page;
        foreach (var other in talks.Values) other.Stale |= other.Page != page;
        hub.Emit(DraftEvent());
    }

    /// <summary>Has the turn as soon as it is called, and lets nothing escape.</summary>
    async Task Answer(Talk talk) {
        using var mine = talk.Turn = new CancellationTokenSource();
        talk.Stale = false;
        Line? saying = null;
        void Said(string soFar) {
            if (talk.Turn != mine) return;
            if (saying is null) saying = Put(talk, "reply", soFar);
            else saying.Text = soFar;
            hub.Emit(ChatEvent(talk));
        }
        void Did(string step) {
            saying = null;
            Put(talk, "step", step);
            hub.Emit(ChatEvent(talk));
            Own(talk.Page);
        }
        hub.Emit(ChatEvent(talk));
        try {
            var messages = talk.Lines.Select(l => new AiMessage(l.Kind, l.Given + (l.Kind == "user" ? Language.Of("用户说：", "The user says: ") : "") + l.Text, l.Text)).ToList();
            string now = Language.Of(
                $"所有的页：{Pages()}\n用户正在看的页现在是：\n{Describe(talk.Page)}",
                $"All pages: {Pages()}\nThe page the user is looking at is now:\n{Describe(talk.Page)}");
            await ai.Reply(new(talk.Page, messages, now), new MemoryTools(this, history, mine.Token, Did), Said, mine.Token);
            // The model knows what it changed itself.
            if (talk.Turn == mine && !talk.Stale) talk.Shown = Describe(talk.Page);
        } catch (OperationCanceledException) when (mine.IsCancellationRequested) {
            if (talk.Turn == mine) Put(talk, "notice", Texts.TalkStopped);
        } catch (Exception e) {
            if (e is not UserError) hub.Report(e);
            if (talk.Turn == mine) talk.Failure = e is UserError ? e.Message : Texts.TalkFailed;
        } finally {
            if (talk.Turn == mine) {
                talk.Turn = null;
                hub.Emit(ChatEvent(talk));
            }
        }
    }

    /// <summary>Forgets a page's conversation and the changes made in it that were not saved.</summary>
    void NewChat(string page) {
        var old = TalkOn(page);
        old.Turn?.Cancel();
        old.Turn = null;
        talks.Remove(old.Page);
        foreach (var t in Staged.Where(t => t.By == old.Page).ToList()) t.Now = t.Was;
        if (talks.Count == 0) things.Clear();
        hub.Emit(ChatEvent(new(old.Page)));
        hub.Emit(DraftEvent());
    }

    void Drop(string? name) {
        if (name is null) {
            foreach (var made in Staged.GroupBy(t => t.By!).ToList()) {
                int count = made.Count();
                foreach (var t in made.ToList()) t.Now = t.Was;
                Note(made.Key, string.Format(Texts.TalkDropped, count));
            }
        } else if (things.FirstOrDefault(t => t.Ref == name && t.Changed) is { } t) {
            var (title, by) = (TitleOf(t), t.By!);
            t.Now = t.Was;
            Note(by, string.Format(Texts.TalkUndone, title));
        }
        hub.Emit(DraftEvent());
    }

    /// <summary>Lets go of the changes that no longer fit what is on disk, and says so. True if there were any.</summary>
    bool Refit() {
        foreach (var talk in talks.Values) talk.Stale = true;
        if (!Staged.Any()) return false;
        var lost = DropLost();
        foreach (var t in lost) Note(t.By!, string.Format(Texts.TalkLost, TitleOf(t)));
        hub.Emit(DraftEvent());
        return lost.Count > 0;
    }

    void Commit() {
        if (talks.Values.Any(t => t.Turn is not null)) throw new UserError(Texts.TalkNotYet);
        // What is left is not what the user decided on: let them look again.
        if (Refit()) throw new ChangedError();
        var made = Staged.GroupBy(t => t.By!).Select(g => (Page: g.Key, Count: g.Count())).ToList();
        if (made.Count == 0) return;
        SaveDraft();
        foreach (var (page, count) in made) Note(page, string.Format(Texts.TalkSaved, count));
        hub.Emit(DraftEvent());
    }

    internal string NameOf(string page) => PageName(Usual(page));
}
