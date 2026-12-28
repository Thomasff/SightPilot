using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

public sealed class LiveExOptions {
    public Tools? Tools { get; init; }
    public string? Home { get; init; }
    public Judge? Judge { get; init; }
    public Apps? Apps { get; init; }
    /// <summary>The process ids of the assistant itself.</summary>
    public IReadOnlySet<int> Mine { get; init; } = new HashSet<int>();
    public IReadOnlyList<string> Personal { get; init; } = [];
    public Shell? Shell { get; init; }
    /// <summary>The jobs of this conversation in the background.</summary>
    public Crew? Crew { get; init; }
    /// <summary>Their index, for the prompt.</summary>
    public string Skills { get; init; } = "";
    public Func<string, string, IReadOnlyList<KeyValuePair<string, string>>>? Guides { get; init; }
    public PastNotes? Notes { get; init; }
    public ITextReader? Reader { get; init; }
    public DeskPace Pace { get; init; } = new();
}

/// <summary>The executor on whatever the user has open: executor.LiveEx. Starts in one window, may switch to the others and open apps,
/// and tells the interface instead of drawing by itself. Commands are run by a CommandRunner, jobs by a Background.</summary>
public partial class LiveEx : DeskEx, IOverlay {
    const int TitleChars = 80;
    internal const double FollowS = 5;   // a window that comes to the front this soon after an action of ours is taken to come from it

    static readonly HashSet<string> Free = ["look", "wait", "rule", "unmark", "settings", "end_run", "windows", .. ToolVerbs.Keys];
    static readonly HashSet<string> Long = ["run"];
    /// <summary>The pages of our own window by what they are called there, as Page in protocol.ts.</summary>
    internal static readonly OrderedDictionary<string, (string Tab, string? Section)> OwnPages = new() {
        ["权限"] = ("settings", "permissions"), ["界面"] = ("settings", "bar"), ["快捷键"] = ("settings", "hotkey"), ["通知和麦克风"] = ("settings", "notify"), ["模型 API"] = ("settings", "key"),
        ["用量"] = ("settings", "usage"), ["隐私"] = ("settings", "privacy"), ["关于"] = ("settings", "about"),
        ["对话"] = ("history", null), ["记忆与规则"] = ("memory", null), ["Skill"] = ("skills", null),
    };
    /// <summary>The same in English, in that order.</summary>
    static readonly string[] OwnPagesEn = ["Permissions", "Interface", "Shortcuts", "Notifications & mic", "Model API", "Usage", "Privacy", "About", "Chats", "Memory & rules", "Skills"];
    static string PageNames => Lang.Of(string.Join('、', OwnPages.Keys), string.Join(", ", OwnPagesEn));
    internal static string OwnDoc => LiveText.OwnDoc.Replace("{pages}", PageNames).Replace("{desktop}", LiveText.Desktop);

    /// <summary>What else the desktop may be asked for by.</summary>
    static readonly HashSet<string> DesktopNames =
        ["桌面和任务栏", "桌面", "任务栏", "托盘", "系统托盘", "通知区域", "任务栏和桌面", "program manager", "desktop", "taskbar", "system tray",
            "desktop and taskbar", "taskbar and desktop", "tray", "notification area"];

    /// <summary>When the latest input of ours was, and the main windows and all windows then.</summary>
    internal sealed record Input(double At, HashSet<nint> Windows, HashSet<nint> All);

    readonly Connection? shared;
    readonly IUi ui;
    readonly Apps apps;
    readonly IReadOnlySet<int> mine;
    readonly CommandRunner commands;
    readonly Background background;
    readonly Dictionary<nint, Desk> open = [];
    readonly Dictionary<nint, string> labels = [];
    readonly ConcurrentDictionary<nint, bool> above = [];
    /// <summary>What is to be told of a window that took the place of one that closed.</summary>
    string late = "";
    /// <summary>A menu that was followed: its process, the window to go back to once it closes, and the click it came from if the same one
    /// would bring it up again. Lead: the step before that, in the taskbar, where the icons fold away along with the menu.</summary>
    sealed record Unfold(nint Menu, int Pid, Desk From, JsonObject? By, JsonObject? Lead);
    Unfold? unfolded;
    /// <summary>What the user agreed to in a menu, which may close as they answer: it is not asked about again when the same menu is opened
    /// once more for it, with nothing done in between that may change what it is about. At: Clock.Now.</summary>
    sealed record Consent(string What, Unfold Menu, double At);
    Consent? agreed;
    const double AgreedS = 60;
    JsonObject? latest, earlier;   // the action done last, and the one before
    /// <summary>What changes nothing in any window.</summary>
    static readonly HashSet<string> Harmless = ["look", "wait", "windows", "use", "unmark", "read", "list", "search"];

    /// <summary>See Follow().</summary>
    internal Input? Since { get; set; }
    /// <summary>The shell gets this long to take our windows away.</summary>
    internal double WayS = 2;

    public LiveEx(DesktopThread? pool, Windows windows, Halt halt, Connection? shared, nint hwnd, IUi ui, LiveExOptions options)
        : base(pool, windows, halt, windows.Window(shared!, hwnd), new() {
            Tools = options.Tools, Home = options.Home, Judge = options.Judge, Guides = options.Guides, Notes = options.Notes, Reader = options.Reader,
            Personal = options.Personal, Pace = options.Pace,
            RunDoc = options.Shell is null ? OfficeText.RunDoc : CommandRunner.RunDoc, WhereDoc = LiveText.WhereDoc,
        }) {
        (this.shared, this.ui, mine) = (shared, ui, options.Mine);
        apps = options.Apps ?? new Apps(windows);
        commands = new("", CommandRunner.MainChars, options.Tools, options.Shell, ui, options.Personal, RulesTold);
        background = new(options.Crew);
        D.Aside = Aside;
        open[hwnd] = D;
        Overlay = this;
        Doc += LiveText.LiveDoc + OwnDoc + (options.Crew is null ? "" : LiveText.AgentDoc) + (options.Skills != "" ? "\n\n" + options.Skills : "");
        Tell();
    }

    public override IReadOnlySet<string> LongVerbs => commands.Shell is null ? base.LongVerbs : Long;
    public override IReadOnlySet<string> FreeVerbs => Free;

    static string? Text(JsonNode? value) => value?.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;
    static bool Is(JsonNode? value) => value?.GetValueKind() == JsonValueKind.True;

    /// <summary>type(value) is int</summary>
    static int? Whole(JsonNode? value) => value?.GetValueKind() == JsonValueKind.Number && int.TryParse(PyJson.Write(value), out int n) ? n : null;

    Desk Window(nint h) {
        if (!open.TryGetValue(h, out var d)) {
            open[h] = d = Windows.Window(shared!, h);
            d.Aside = Aside;
        }
        return d;
    }

    /// <summary>See Desk.Aside. On the desktop thread; the answer comes in on the loop.</summary>
    void Aside(IReadOnlyList<Spot> points, bool stay, Action body) {
        if (!Windows.OursNear(points, mine)) {
            body();
            return;
        }
        var way = ui.Way(points);
        double end = Clock.Now + WayS;
        bool done = false;
        try {
            while (Task.WaitAny([way], 20) < 0 && Clock.Now < end) Halt.Check();
            Halt.Check();
            if (!way.IsCompletedSuccessfully || !way.Result) throw new ToolError(LiveText.InTheWay);
            body();
            done = true;
        } finally {
            ui.Back(way, stay && done);
        }
    }

    // ---------- the interface ----------

    /// <summary>What is asked about, as a question.</summary>
    static string Title(string what) => Lang.En && what != "" ? $"{char.ToUpperInvariant(what[0])}{what[1..]}?" : what + "？";

    protected override bool ReviewsMessages => ui.ReviewsMessages;

    protected internal override string? Ask(string what, JsonObject? message = null, (string Text, bool Gap)? command = null, Lasting? lasting = null, bool light = false, string why = "") {
        if (lasting is not null && Allowed.Steps.Contains(lasting.Key)) return null;
        Answer answer;
        if (message is not null) {
            var (detail, also) = MessageCard(what, message, why);
            answer = ui.Allow(new("action", Title(what), Name(D.Hwnd), detail, also, Setting: ReviewsMessages || Doubtful(message) ? null : "messages"));
        } else if (command is { } typed) {
            answer = ui.Allow("action", Title(what), Name(D.Hwnd), TypedCard(typed.Text, typed.Gap));
        } else if (Array.Exists(Noted, n => what.StartsWith(n.Start, StringComparison.Ordinal) && what.Contains(n.End, StringComparison.Ordinal))) {
            var card = MemoryCard(what);
            answer = ui.Allow(card.Kind, card.Title, card.About, card.Detail, card.Also);
        } else {
            var menu = unfolded is { } u && u.Menu == D.Hwnd ? u : null;
            if (menu is not null && agreed is { } yes) {
                agreed = null;
                if (yes.What == what && yes.Menu.Pid == menu.Pid && yes.Menu.From == menu.From && menu.By is not null && Same(yes.Menu.By, menu.By) && Clock.Now - yes.At < AgreedS) return null;
            }
            answer = ui.Allow(new(what.StartsWith("删除规则", StringComparison.Ordinal) || what.StartsWith("Delete rule", StringComparison.OrdinalIgnoreCase) ? "rule" : "action", Title(what), Name(D.Hwnd),
                lasting is null ? null : ForChat(lasting.What), lasting is null ? null : LiveText.ChatAlso, Setting: light ? "actions" : null));
            if (lasting is not null && answer == Answer.Also) Allowed.Steps.Add(lasting.Key);
            if (menu is not null && answer != Answer.No) agreed = new(what, Pays ? menu with { By = null } : menu, Clock.Now);   // a payment is asked about each time
        }
        return Answered(what, answer);
    }

    string? Answered(string what, Answer answer) {
        Asks.Add(new() { ["what"] = what, ["ok"] = AsOk(answer) });
        return answer != Answer.No ? null : Lang.Of($"已拦截：用户没有同意{what}", $"Blocked: the user did not allow: {what}");
    }

    [GeneratedRegex(@"[!-/:-@\[-`{-~]")] private static partial Regex Marked();
    [GeneratedRegex(@"^[ \t]+", RegexOptions.Multiline)] private static partial Regex Indent();

    /// <summary>Text that someone wrote, for where Markdown is shown: as it is, none of it taken for that.</summary>
    internal static string Plainly(string text) =>
        Indent().Replace(Marked().Replace(text, @"\$0"), m => new string('\u3000', (m.Length + 1) / 2));

    /// <summary>What the third button is about.</summary>
    static string ForChat(string what) => Lang.Of($"选“{LiveText.ChatAlso}”，这个对话里再{what}就不问了。",
        $"Choose “{LiveText.ChatAlso}” and you won't be asked again in this chat about {what}.");

    /// <summary>What is shown of a message before it goes out, see DeskEx.Put().</summary>
    /// <param name="why">See Ask().</param>
    internal static (string Detail, string? Also) MessageCard(string what, JsonObject m, string why = "") {
        if (m.Count == 0) return (Lang.Of("没看清会发给谁、发什么。先看一眼窗口，再决定。", "Could not make out what will be sent or to whom. Look at the window before you decide."), null);
        string said = m["text"]!.GetValue<string>();
        List<string> files = [.. m["files"]!.AsArray().Select(x => Plainly(x!.GetValue<string>()))], parts = [];
        if (Plainly(said) is { Length: > 0 } text) parts.Add(text);
        else if (files.Count == 0) parts.Add(Lang.Of("没看清内容，先看一眼窗口。", "Could not make out the text. Look at the window first."));
        if (files.Count > 0) parts.Add(Lang.Of("**附件**：" + string.Join("、", files), "**Attachments**: " + string.Join(", ", files)));
        if (Is(m["cut"]) || PyText.Len(said) > SendLong) parts.Add(Lang.Of("内容较长，这里可能不全，全文看窗口。", "The text is long and may not be complete here. See the window for all of it."));   // of what is scrolled out of the box the picture may show no sign
        if (why != "") parts.Add(Host.WhyAsked(Plainly(why)));
        return (string.Join("\n\n", [.. parts, "---", ForChat(Lang.En ? $"this: {Plainly(what)}" : Plainly(what))]), LiveText.ChatAlso);
    }

    /// <summary>What is shown of a command before a terminal runs it. Only what we typed is known, not the line it stands in.</summary>
    static string TypedCard(string command, bool gap) {
        if (command.Trim('\n') is not { Length: > 0 } text) return Lang.Of("没看到要运行什么。先看一眼终端，再决定。", "Could not see what will be run. Look at the terminal before you decide.");
        return (gap ? Lang.Of("助手后来输入的是下面这些，前面还有内容没列出。先看一眼终端，再决定：", "This is what the assistant typed last. There is more before it that is not listed. Look at the terminal before you decide:")
            : Lang.Of("助手输入的是下面这些，终端里可能还有别的，也可能已经改过：", "This is what the assistant typed. There may be more in the terminal, or it may have been changed:")) + $"\n\n{Host.Fenced(text)}";
    }

    /// <summary>How MemoryWrite() words it in either language: what stands before the path, and between that and the text.</summary>
    static readonly (string Start, string End)[] Noted = [("记住（", "）："), ("Remember (", "): ")];

    /// <param name="what">See MemoryWrite().</param>
    internal static Card MemoryCard(string what) {
        var (start, end) = what.StartsWith(Noted[1].Start, StringComparison.Ordinal) ? Noted[1] : Noted[0];
        int at = what.IndexOf(end, StringComparison.Ordinal);
        string path = what[..at];
        return new("memory", Lang.Of("记住这条？", "Remember this?"), path.StartsWith(start, StringComparison.Ordinal) ? path[start.Length..] : path, what[(at + end.Length)..]);
    }

    /// <summary>All of the text, where MemoryWrite() has only its beginning.</summary>
    static Card WholeMemory(string what, JsonObject a) => MemoryCard(what) with { Detail = Text(a[Text(a["do"]) == "write" ? "content" : "new"]) };

    protected internal override string? AskMemory(string what, JsonObject a) {
        var card = WholeMemory(what, a);
        if (Lost(a) is { Length: > 0 } lost)
            card = card with { Title = Lang.Of("改这条记忆？", "Change this memory?"), Detail = $"{card.Detail}\n\n{Lang.Of("**会去掉**：", "**Taken out**:")}\n\n{Host.Fenced(lost, "text")}" };
        return Answered(what, ui.Allow(card));
    }

    /// <summary>The lines that are there now and will not be any more.</summary>
    static string Lost(JsonObject a) {
        string was = "", now;
        if (Text(a["do"]) == "edit") {
            (was, now) = (Text(a["old"]) ?? "", Text(a["new"]) ?? "");
        } else {
            now = Text(a["content"]) ?? "";
            try {
                if (Text(a["path"]) is { } path && PyPath.IsFile(path)) was = FileText.Lines(PyPath.RealPath(path)).Text;
            } catch (Exception e) when (FileErrors.Any(e) || e is ToolError) { }   // then it is not written either
        }
        HashSet<string> stay = [.. now.Split('\n').Select(PyText.Strip)];
        return string.Join('\n', was.Split('\n').Select(x => x.TrimEnd('\r')).Where(x => PyText.Strip(x) != "" && !stay.Contains(PyText.Strip(x))));
    }

    public override bool HasPreview => true;

    public override Card? Preview(JsonObject a) {
        string? text = Text(a["do"]) switch { "write" => "content", "edit" => "new", _ => null };
        if (text is null || !a.ContainsKey("path") || !a.ContainsKey(text)) return null;
        if (Text(a["path"]) is { } path) (a = (JsonObject)a.DeepClone())["path"] = Filed(path);
        return MemoryWrite(a) is { } what ? WholeMemory(what, a) : null;
    }

    void IOverlay.Show(Rect? rect, bool boxed, string text, IReadOnlyList<Rect>? many) => ui.Mark(rect, text, many);

    void IOverlay.Send(string line) => ui.HoldMarks(line == "hold");   // else "rebase"; the shell itself tells when a mark is out of date

    bool Placeless(JsonObject m) {
        // What is no text is the name of nothing.
        var named = Text(m["target"]) is { Length: > 0 } target && Windows.Alive(D.Hwnd)
            ? Desktop.View.Find(Nodes, target, m["in"] is { } within ? Text(within) ?? "\0" : null).Node : null;
        return !(named is { Rect: var r } && r.Right > r.Left) && !Replies.Truthy(m["box"]) && !Replies.Truthy(m["boxes"]);
    }

    public override bool HasSpot => true;

    /// <summary>Where a mark still being written by the model will be drawn: its rectangles, none for one that will not be.
    /// null where that cannot be told yet: its window is not in front, and only the whole mark may bring it there.</summary>
    public override IReadOnlyList<Rect>? Spot(JsonObject m) {
        if (Placeless(m)) return [];
        return D.Ahead(Windows.At()) && PlaceNow(m).Rects is { Count: > 0 } rects ? rects : null;
    }

    /// <summary>Only what has a place on screen is drawn there; "text" tells that it was not, for the interface to show.</summary>
    protected internal override string? MarkNow(JsonObject m) {
        if (Placeless(m)) return "text";
        try {
            return base.MarkNow(m);
        } catch (ToolError) {   // the user is at it, or the window went away
            return "text";
        }
    }

    protected internal override async Task<Acted> See(JsonObject a, IReadOnlyList<string> words) {
        if (Text(a["do"]) == "look" && Replies.Truthy(a["screen"]) && ValidVision(a)) {
            string detail = Text(a["detail"]) is { Length: > 0 } level ? level : "high";
            try {
                var (ok, note) = await On(() => Screen(detail));
                return new(ok, note);
            } catch (Exception e) when (FileErrors.Any(e)) {
                return new(false, Lang.Of("截图失败：", "Screenshot failed: ") + TypeName(e));
            }
        }
        return await base.See(a, words);
    }

    /// <summary>The whole screen the window is on, taken before the user is asked: a menu closes once they click the answer.</summary>
    (bool, string) Screen(string detail) {
        var at = Windows.ScreenOf(D.Hwnd);
        var fields = Windows.PasswordFields(shared!, at, mine);
        Picture img;
        for (int left = 3; ; left--) {
            if (left == 0) return (false, Lang.Of("截图失败：画面里有密码框，而且一直在动，等它停下来再截", "Screenshot failed: there is a password box in the picture and it keeps moving. Take it again once it is still"));
            img = Shoot(at);
            var before = fields;
            fields = Windows.PasswordFields(shared!, at, mine);
            if (fields.SequenceEqual(before)) break;
        }
        WindowReader.Cover(img, fields, at);
        Fresh();
        int asked = Asks.Count;
        if (!Off.Contains(ScreenRule) && Ask(Lang.Of("截整个屏幕（会拍到别的窗口）", "Take a screenshot of the whole screen (other windows will be in it)"),
                lasting: new(ScreenRule, Lang.Of("截整个屏幕", "taking screenshots of the whole screen")), light: true) is { } refusal) return (false, refusal);
        var (n, (w, h)) = Keep(img, at, detail);
        bool older = Asks.Count > asked;   // the picture is older than the answer
        return (true, Lang.Of($"已截图：图 {n}（整个屏幕，{detail}，宽 {w} 高 {h}）{(older ? "，是问用户之前的样子，菜单现在可能已经关了" : "")}。" +
            "图上只能点当前窗口，别的窗口先用 use 切换过去再截图",
            $"Screenshot taken: picture {n} (the whole screen, {detail}, width {w} height {h}){(older ? ", as it was before the user was asked; a menu may have closed by now" : "")}. " +
            "Only the current window can be clicked in it. For another window, switch to it with use and take a new screenshot") + WhereDesktop());
    }

    /// <summary>Without our own windows. If they cannot be left out in time, a picture with them is better than none.</summary>
    Picture Shoot(Rect at) {
        var way = ui.Unseen();
        double end = Clock.Now + WayS;
        try {
            while (Task.WaitAny([way], 20) < 0 && Clock.Now < end) Halt.Check();
            Halt.Check();
            return Windows.Screenshot(at);
        } finally {
            ui.Seen(way);
        }
    }

    // ---------- windows ----------

    /// <summary>To go with a refusal: how to get at the taskbar. "" when there already.</summary>
    string WhereDesktop() => Windows.DesktopWindow() is var h && h != 0 && h != D.Hwnd ? Lang.Of("。", ". ") + LiveText.DesktopHint : "";

    bool IsDesktop(nint h) => h != 0 && h == Windows.DesktopWindow();

    /// <summary>A menu has none of its own, and that of the desktop says nothing.</summary>
    protected internal override string TitleOf(nint h) =>
        h != 0 && unfolded?.Menu == h ? Lang.Of($"{Windows.ExeOf(h)} 的菜单", $"Menu of {Windows.ExeOf(h)}") : IsDesktop(h) ? LiveText.Desktop : base.TitleOf(h);

    public override string Name(nint h) {
        string text = h != 0 ? PyText.Slice(TitleOf(h), 0, TitleChars) : "";
        return Personal.Any(text.Contains) ? LiveText.Private : text;
    }

    public override string App(nint h) => h != 0 ? Windows.ExeOf(h) : "";

    /// <summary>The same for as long as the window is open, whatever its title does (a page opened, a file edited).</summary>
    internal string Label(nint h) {
        if (!labels.TryGetValue(h, out var label)) {
            string app = Windows.ExeOf(h) is { Length: > 0 } exe ? exe : Lang.Of("窗口", "window");
            labels[h] = label = $"{app} {labels.Values.Count(x => x.StartsWith(app + " ", StringComparison.Ordinal)) + 1}";
        }
        return label;
    }

    /// <summary>See Windows.Elevated(). It stays so for as long as the window is open.</summary>
    bool Locked(nint h) => above.GetOrAdd(h, Windows.Elevated);

    public override string Where() => D.Hwnd != 0 ? Label(D.Hwnd) : "";

    string Named(nint h) => Lang.Of($"“{Name(h)}”（{Windows.ExeOf(h)}）", $"“{Name(h)}” ({Windows.ExeOf(h)})");

    protected internal override string ViewNow() {
        if (!Windows.Alive(D.Hwnd)) {   // closed: go on with what the user sees now
            nint h = Windows.FrontWindow(mine);
            (Nodes, Sparse) = ([], false);
            if (unfolded is { } u && u.Menu == D.Hwnd) {
                bool shown = h != 0 && Windows.PidOf(h) == u.Pid && Windows.PidOf(Windows.Foreground()) == u.Pid;   // what was chosen brought up a window of its program
                if (!shown && Windows.Alive(u.From.Hwnd)) h = u.From.Hwnd;
                if (h == 0) return LiveText.None;
                late = Lang.Of("菜单关了，", "The menu closed. ") + Switch(Window(h), front: false);
            } else {
                if (h == 0) return LiveText.None;
                late = Lang.Of("原来的窗口关了，", "The window from before closed. ") + Switch(Window(h));
            }
        }
        Follow();
        string text = base.ViewNow();
        return $"{Lang.Of("窗口：", "Window: ")}{Named(D.Hwnd)}\n{(Locked(D.Hwnd) ? LiveText.Locked + "\n" : "")}{text}";
    }

    /// <summary>Goes on with a window that our input brought to the front: one of another app (a screenshot tool's cover, a
    /// sign-in), or another of the same one. Left alone it would be pushed back by our next input, which goes to the
    /// window the task is in, and pictures would show what it covers.</summary>
    bool Follow() {
        if (Since is not { } since) return false;
        if (Clock.Now - since.At > FollowS) {
            Since = null;
            return false;
        }
        nint h = Windows.FrontWindow(mine);
        // A click in the taskbar brings up one that was open already.
        if (h == 0 || h == D.Hwnd || since.Windows.Contains(h) && !(IsDesktop(D.Hwnd) && Windows.At() == h)) return Unfolded(since);
        Since = null;
        string name = Named(h);
        if (Locked(h)) {
            late = Lang.Of($"前面弹出了新窗口{name}。", $"A new window came to the front: {name}. ") + LiveText.Locked;
            return true;
        }
        string shot = Vision ? Lang.Of($"附图 {Pics.Count + 1}（窗口，mid）。", $"Attached: picture {Pics.Count + 1} (window, mid). ") : "";
        late = Lang.Of($"前面弹出了新窗口{name}，现在操作的是它。", $"A new window came to the front: {name}. You are working in it now. ") + shot + Switch(Window(h));
        if (Vision) WantShot = "mid";   // taken once the screen settles, see Picture()
        return true;
    }

    /// <summary>The same for a menu of another program, as that of an icon in the notification area: no main window, and gone as soon
    /// as the user is asked anything. What comes up after it is still followed, for it may have been a splash screen.</summary>
    bool Unfolded(Input since) {
        nint h = Windows.NewMenu(since.All, mine);
        if (h == 0 || h == D.Hwnd || D.Ahead(h) || Locked(h)) return false;
        var menu = Windows.MenuWindow(shared!, h);
        menu.Aside = Aside;
        try {
            menu.Front();
        } catch (ToolError) {   // gone again
            return false;
        }
        var from = unfolded is { } u && u.Menu == D.Hwnd ? u.From : D;
        var by = latest is { } a && Text(a["do"]) == "click" && Text(a["target"]) is not null ? a : null;
        (unfolded, open[h]) = (new(h, Windows.PidOf(h), from, by, IsDesktop(from.Hwnd) ? earlier : null), menu);
        string shot = Vision ? Lang.Of($"附图 {Pics.Count + 1}（菜单，mid）。", $"Attached: picture {Pics.Count + 1} (menu, mid). ") : "";
        late = Lang.Of("弹出了菜单，现在操作的是它，直接点要选的那一项，不选就按 esc。菜单关掉后会自动回到原来的窗口。",
            "A menu opened and you are working in it now. Click the item you want, or press esc to choose none. Once the menu closes you are back in the window from before. ") + shot + Switch(menu, front: false);
        if (Vision) WantShot = "mid";
        return true;
    }

    // ---------- where the user is ----------

    /// <summary>Whether the user is in another window than the one the task is in.</summary>
    public override Task<bool> Away() => On(() => {
        nint h = Windows.At();
        if (h != 0 && mine.Contains(Windows.PidOf(h))) h = Windows.FrontWindow(mine);   // at the assistant itself: where they were before that
        return h != 0 && Windows.Alive(D.Hwnd) && !D.Ahead(h);
    });

    /// <summary>Whether a touch of the user's was in another window. While the window in front changes there is none for a moment:
    /// a move of the mouse then does not tell that they are back.</summary>
    public bool Elsewhere(string kind, Touch info) => Windows.At(info.At) is var h && h != 0 ? !D.Ahead(h) : kind == Hands.Moved;

    /// <summary>There is nothing to tell the model of what the user does in other windows.</summary>
    public override string? Touch(string kind, Touch info) {
        (Since, agreed) = (null, null);   // what comes up from here on is theirs
        return Elsewhere(kind, info) ? null : base.Touch(kind, info);
    }

    protected internal override string Hide(string text) => string.Join('\n', text.Split('\n').Select(x => Personal.Any(x.Contains) ? LiveText.Hidden : x));

    void Tell() {
        while (Notices.Count > 0) {
            string text = Notices[0];
            Notices.RemoveAt(0);
            ui.Notice(text);
        }
    }

    protected internal override string Switch(Desk d, bool front = true) {
        string note = base.Switch(d, front);
        Tell();
        return note;
    }

    List<nint> InOrder() => [.. Windows.MainWindows(mine).Order()];   // by handle: the same order each time

    string List() {
        string now = Lang.Of("（当前）", " (current)");
        var rows = InOrder().Select((h, i) => $"{i + 1}. {Named(h)}{(h == D.Hwnd ? now : "")}{(Locked(h) ? LiveText.LockedTag : "")}").ToList();
        if (Windows.DesktopWindow() is var desktop and not 0) rows.Add($"{rows.Count + 1}. {Named(desktop)}{(desktop == D.Hwnd ? now : "")}{Lang.Of("，任务栏和托盘图标也在里面", ", with the taskbar and the tray icons in it")}");
        return rows.Count > 0 ? Lang.Of("打开的窗口：\n", "Open windows:\n") + string.Join('\n', rows) : Lang.Of("没有打开的窗口", "No open windows");
    }

    (bool, string) Use(string name, int? nth) {
        string want = PyText.Lower(PyText.Strip(name));
        var now = InOrder();
        var hits = now.FindAll(h => PyText.Lower(Windows.Title(h)) == want);
        if (hits.Count == 0 && DesktopNames.Contains(want) && Windows.DesktopWindow() is var desktop and not 0) hits = [desktop];
        if (hits.Count == 0) hits = now.FindAll(h => PyText.Lower(Windows.Title(h)).Contains(want, StringComparison.Ordinal) || want == Windows.ExeOf(h));
        if (hits.Count == 0) return (false, Lang.Of($"没有标题或软件名含“{name}”的窗口。", $"No window has “{name}” in its title or app name. ") + List());
        if (hits.Count > 1 && !(nth >= 1 && nth <= hits.Count))
            return (false, Lang.Of($"有 {hits.Count} 个窗口符合，用 nth 指明：", $"{hits.Count} windows match, say which with nth: ") + string.Join(Lang.Of("；", "; "), hits.Select((x, i) => $"nth={i + 1} {Named(x)}")));
        nint h = hits[hits.Count > 1 ? nth!.Value - 1 : 0];
        if (Locked(h)) return (false, LiveText.Locked);   // once in front it would also keep the input from us that brings the next window up
        var d = Window(h);
        d.Front();   // first: when it cannot be, the task stays where it is
        return (true, Switch(d));
    }

    internal static readonly Regex Page = PyRegex.Make(@"\Ahttps?://\S+$", anyCase: true);
    internal static readonly Regex Settings = PyRegex.Make(@"\Ams-settings:[\w\-:?=]*$", anyCase: true);   // a page of Windows' own settings

    (bool, string) Open(string name, bool another) {
        string page = PyText.Strip(name), flat = PyRegex.Flat(page);
        if (Page.IsMatch(flat)) return Started(page, Browse, Windows.DefaultBrowser());
        if (Settings.IsMatch(flat)) return Started(page, Browse, "systemsettings");
        void Browse() {
            if (page.Contains('\0')) throw new ToolError("embedded null character");   // Windows would open what stands before it
            Windows.Browse(page);
        }
        var hits = apps.Find(name);
        if (hits.Count == 0) {
            var near = apps.Near(name);
            return (false, Lang.Of($"开始菜单里没有叫“{name}”的软件" + (near.Count > 0 ? $"，相近的有：{string.Join('、', near)}。是其中一个就用完整名称再打开" : ""),
                $"There is no app called “{name}” in the Start menu" + (near.Count > 0 ? $". Similar ones: {string.Join(", ", near)}. If it is one of these, open it again by its full name" : "")));
        }
        if (hits.Count > 1) return (false, Lang.Of($"有 {hits.Count} 个名称符合：" + string.Join('、', hits.Take(10).Select(x => x.Name)) + "。用完整名称再打开",
            $"{hits.Count} names match: {string.Join(", ", hits.Take(10).Select(x => x.Name))}. Open it again by its full name"));
        var (app, id) = hits[0];
        string known = PyText.Lower(app), exe = AppExe.GetValueOrDefault(known, known);
        var on = Windows.MainWindows(mine).FindAll(h => PyText.Lower(Windows.Title(h)) == known || Windows.ExeOf(h) == exe);
        if (on.Count > 0 && !another) {   // some apps start a second copy, which may ask to sign in again
            if (Locked(on[0])) return (false, LiveText.Locked);
            Called[known] = Windows.ExeOf(on[0]);
            var d = Window(on[0]);   // the one the user was at last
            d.Front();
            string more = string.Join(Lang.Of("、", ", "), on.Skip(1).Select(Named));
            return (true, Lang.Of($"“{app}”已经开着。", $"“{app}” is open already. ") + Switch(d)
                + (more != "" ? Lang.Of($"\n它另外还开着：{more}，要用就 use 过去", $"\nIt also has these open: {more}. Switch with use if you need one") : ""));
        }
        if (Gate(Lang.Of($"打开“{app}”", $"Open “{app}”"), [app, app.Contains("卸载", StringComparison.Ordinal) ? "安装" : ""], runs: true) is { } refusal) return (false, refusal);
        return Started(app, () => apps.Start(id));
    }

    /// <summary>Starts an app, or what shows a page, and goes on with its window.</summary>
    /// <param name="page">The process name of the browser or the settings.</param>
    (bool, string) Started(string app, Action start, string page = "") {
        Halt.Check();
        HashSet<nint> before = [.. Windows.MainWindows(mine)];
        nint was = Windows.FrontWindow(mine);
        start();
        nint h = Windows.Opened(before, was, mine, () => Halt.On, page);
        if (h == 0) {
            Halt.Check(Lang.Of($"已启动“{app}”，还没等到窗口时用户开始自己操作", $"Started “{app}”, but the user took over before its window appeared"));
            return (false, Lang.Of($"已启动“{app}”，但没等到它的窗口。用 windows 看看", $"Started “{app}”, but its window did not appear. Check with windows"));
        }
        if (page == "") Called[PyText.Lower(app)] = Windows.ExeOf(h);
        if (Locked(h)) return (false, Lang.Of($"已打开“{app}”。", $"Opened “{app}”. ") + LiveText.Locked);
        return (true, Lang.Of($"已打开“{app}”。", $"Opened “{app}”. ") + Switch(Window(h)));
    }

    public override string RulesTold() => Rules.Count > 0 ? RuleRows() : "";

    // ---------- commands and the background ----------

    public override Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words,
            Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) =>
        commands.Run(a, words, mayStart, stopped, leave);

    public override string News() => commands.News();

    /// <summary>null once the task is over: what a job has to say then is not for it.</summary>
    public override Crew? Crew { get => background.Crew; set => background.Crew = value; }

    public override bool HasAgents => true;
    public override double? MailSince => background.MailSince;
    public override bool MailUrgent => background.MailUrgent;
    public override string Mail() => background.Mail();
    public override Task<(bool Ok, string Note, string? Ident)> Agent(JsonNode? a, IReadOnlyList<string> words, IReadOnlyList<string> latest) =>
        background.Agent(a, words, latest);
    public override string? Awaited() => background.Awaited();
    public override bool AtWork(string ident) => background.AtWork(ident);

    public override string UnderWay() => string.Join('\n', new[] { commands.UnderWay(), background.Roster() }.Where(x => x != ""));

    // ---------- actions ----------

    public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
        string? verb = Text(a["do"]);
        bool ours = verb is null || !Free.Contains(verb) && verb is not ("use" or "open");
        Acted done;
        if (ours && await On(Follow)) {   // it came up since the model looked: this was meant for the one before
            done = new(false, Lang.Of("未执行，先看清新窗口", "Not done, look at the new window first"));
        } else {
            if (ours) {
                double now = Clock.Now;
                Since = await On(() => new Input(now, [.. Windows.MainWindows(mine)], [.. Windows.All()]));
            } else if (verb is "use" or "open") {
                Since = null;
            }
            bool harmless = verb is not null && Harmless.Contains(verb), chosen = unfolded?.Menu == D.Hwnd;   // in the menu itself Ask() is to see it first
            if (!harmless && !chosen && agreed is { Menu: var m } && !(m.By is not null && Same(a, m.By) || m.Lead is not null && Same(a, m.Lead))) agreed = null;
            var before = agreed;
            if (ours) (earlier, latest) = (latest, a);
            done = await Do(verb, a, words);
            if (!harmless && chosen && agreed == before) agreed = null;
            if (agreed is { } yes && yes != before) {   // asked about in this step
                if (done.Ok) agreed = null;
                else if (yes.Menu.By is not null) done = done with { Note = done.Note + Lang.Of("。用户已经同意这一步，菜单可能在问的时候关了：用刚才同样的点击重新打开它，再点同一项，不会再问",
                    ". The user has allowed this step, but the menu may have closed while they were asked: open it again with the same click as before and click the same item. They will not be asked again") };
                else done = done with { Note = done.Note + Lang.Of("。用户已经同意这一步，但菜单可能一问就会关。不要反复试，告诉用户自己点这一项",
                    ". The user has allowed this step, but the menu may close whenever they are asked. Do not keep trying; tell the user to click this item themselves") };
            }
            if (!done.Ok && done.Note.Contains(Desktop.Input.SystemRefused, StringComparison.Ordinal)) done = done with { Note = done.Note + WhereDesktop() };
            if (ours && Since is { } since) Since = since with { At = Clock.Now };   // judging and asking the user take a while: count from the input
        }
        Tell();
        if (late != "") (done, late) = (done with { Note = $"{done.Note}\n{late}" }, "");
        return done;
    }

    async Task<Acted> Do(string? verb, JsonObject a, IReadOnlyList<string> words) {
        if (verb == "unmark") {
            ui.Unmark();
            return new(true, Lang.Of("屏幕上的圈和字已经清掉", "The circles and words on the screen are cleared"));
        }
        if (verb == "settings") {
            string page = PyText.Strip(Text(a["page"]) ?? "");
            int en = Array.FindIndex(OwnPagesEn, x => x.Equals(page, StringComparison.OrdinalIgnoreCase));
            if (!OwnPages.TryGetValue(en < 0 ? page : OwnPages.GetAt(en).Key, out var at))
                return new(false, Lang.Of("没有这一页，page 只能写：", "There is no such page. page can only be one of: ") + PageNames);
            ui.OpenPage(at.Tab, at.Section);
            return new(true, Lang.Of($"已打开“{page}”页，用户看得到，你看不到也点不到", $"Opened the page “{page}”. The user can see it; you can neither see nor click it"));
        }
        if (verb == "end_run") {
            var (run, wrong) = commands.FindRun(a);
            if (run is null) return new(false, wrong);
            await commands.Shell!.Runs.End(run, "model");
            return new(true, commands.Result(run));
        }
        if (verb is "windows" or "use" or "open") {
            string? key = verb switch { "use" => "window", "open" => "app", _ => null };
            string? name = key is null ? null : Text(a[key]);
            if (key is not null && string.IsNullOrEmpty(PyText.Strip(name ?? ""))) return new(false, Lang.Of($"动作格式不对：{verb} 要写 {key}", $"Wrong action format: {verb} needs {key}"));
            if (verb == "windows") return new(true, await On(List));
            bool ok;
            string note;
            try {
                (ok, note) = await On(() => verb == "use" ? Use(name!, Whole(a["nth"])) : Open(name!, Is(a["new"])));
            } catch (ToolError e) {
                return new(false, e.Message);
            } catch (Exception e) when (FileErrors.Any(e)) {
                return new(false, Lang.Of("打开失败：", "Could not open it: ") + TypeName(e));
            } catch (Exception e) when (e is JsonException or DecoderFallbackException) {   // the list of the start menu makes no sense
                return new(false, Lang.Of("打开失败：", "Could not open it: ") + TypeName(e));
            }
            if (ok) {
                Eyed = null;
                try {
                    await On(() => {
                        WatchNow(false);   // it may still be drawing itself: settle by its pixels too
                        return true;
                    });
                } catch (ToolError) { }
            }
            return new(ok, note);
        }
        if (!(verb is not null && ToolVerbs.ContainsKey(verb)) && verb != "rule" && !await On(() => Windows.Alive(D.Hwnd))) return new(false, LiveText.NoWindow);
        if (!(verb is not null && Free.Contains(verb)) && Locked(D.Hwnd)) return new(false, LiveText.Locked);
        try {
            return await base.Act(a, words);
        } catch (ToolError e) {   // no picture to be had: the window is just closing
            return new(false, e.Message);
        }
    }

    // A window may close at any moment, and then there is no picture of it. The next view goes on with another.

    public override async Task Begin(IReadOnlyList<JsonObject> steps) {
        try {
            await base.Begin(steps);
        } catch (ToolError) {
            Watch = null;
        }
    }

    public override async Task<bool> Motion() {
        try {
            return await base.Motion();
        } catch (ToolError) {
            Watch = null;
            return false;
        }
    }

    /// <summary>What became of the window goes with the result of the action that did it.</summary>
    public override async Task<string> Changes() {
        string text = await base.Changes();
        if (late != "") (text, late) = ($"\n{late}{text}", "");
        return text;
    }

    public override async Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) {
        Since = null;   // the user may use the computer meanwhile: what comes up then is theirs
        if (a.ContainsKey("agent")) return await background.WaitAgent(a, stopped);
        if (a.ContainsKey("run")) return await commands.WaitRun(a, stopped);
        return await base.WaitUntil(a, stopped);
    }

    public override async Task<IReadOnlyList<string>?> Picture() {
        try {
            return await base.Picture();
        } catch (ToolError) {
            (var images, Images) = (Images, []);
            return images.Count > 0 ? images : null;
        }
    }

    public override async Task<string?> Intruder() {
        nint h = await On(Windows.Foreground);
        return h != 0 && mine.Contains(Windows.PidOf(h)) ? null : await base.Intruder();
    }
}
