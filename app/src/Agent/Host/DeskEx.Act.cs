using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;
using S = SightPilot.Agent.Host.Shots;
using V = SightPilot.Agent.Desktop.View;

namespace SightPilot.Agent.Host;

/// <summary>Actions in the window, and the file and command tools.</summary>
public partial class DeskEx {
    const int ScrollTimes = 3;
    /// <summary>Dropping onto these deletes what is dropped.</summary>
    static readonly Regex Trash = Any("回收站|废纸篓|recycle bin|trash");
    static readonly HashSet<string> DeleteKeys = ["delete", "backspace", "shift+delete"];   // spelled as Input.Canon gives them
    static readonly HashSet<string> NameBoxes = ["名称框", "Name Box"];

    [GeneratedRegex(@"^[A-Za-z]{1,3}[1-9]\d{0,6}$")]
    private static partial Regex CellAddress();

    public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
        spoken = [.. words];   // the user may say more meanwhile
        string? doing = Str(a["do"]);
        if (Tools is not null && doing is not null && ToolVerbs.ContainsKey(doing)) return await Tool(a);
        var check = Vision && doing != "look" ? CheckOf(a) : null;
        if (!ValidCheck(check)) return new(false, WrongCheck + Lang.Of("，未执行", ", not done"));
        // Pixels stand in for the view where it says little, and wherever a picture follows: a canvas redraws without
        // touching the view that settling watches. Looking and rules change nothing on screen.
        bool still = doing is "look" or "rule";
        if (Vision && !Batch && !still && (Sparse || Truthy(check) || doing == "use")) await Do(() => WatchNow(Sparse && doing != "use"));
        if (!still && Watch is null) Eyed = null;
        if (!still) Passing.Forget();
        var (ok, note, terminal) = await Ui(a, words);
        if (ok && doing is not ("use" or "look")) {
            Worked++;
            Typed = doing == "type" ? Ends(Str(a["text"])!) : "";
            // A click just into a terminal changes nothing there; one with the right button pastes, and a file dropped writes its path.
            if (doing is not ("type" or "key") && (doing == "drag" || Truthy(a["right"]) || lines.GetValueOrDefault(D.Hwnd).Text is { Length: > 0 }))
                lines[D.Hwnd] = ("", true);
        }
        return ok && Truthy(check) ? new(ok, WantCheck(a, note), terminal) : new(ok, note, terminal);
    }

    /// <summary>The check of an action. The model sometimes puts true in quotes.</summary>
    static JsonNode? CheckOf(JsonObject a) => Str(a["check"]) switch { "true" => true, "false" => false, _ => a["check"] };

    static bool ValidCheck(JsonNode? check) => check is JsonObject o ? ValidLook(o) : Flag(check) || Str(check) is { } level && S.Detail.ContainsKey(level);

    static string WrongCheck => Lang.Of("check 只能是 true、\"low\"、\"mid\"、\"high\"，或 {\"img\":2,\"box\":[x1,y1,x2,y2],\"detail\":\"low\"}", "check can only be true, \"low\", \"mid\", \"high\", or {\"img\":2,\"box\":[x1,y1,x2,y2],\"detail\":\"low\"}");

    public override async Task<Acted> Checked(JsonObject a, Acted done) {
        var check = CheckOf(a);
        if (!Vision || !done.Ok || !Truthy(check)) return done;
        if (!ValidCheck(check)) return done with { Note = done.Note + Lang.Of("。", ". ") + WrongCheck + Lang.Of("，没有附图", ", no picture attached") };
        if (Watch is null)
            try {
                await Do(() => WatchNow(false));
            } catch (ToolError) { }   // the window is just closing
        return done with { Note = WantCheck(a, done.Note) };
    }

    /// <summary>Has a picture taken once the screen settles, see Picture(). The note with that added.</summary>
    string WantCheck(JsonObject a, string note) {
        var check = CheckOf(a);
        WantShot = Str(check is JsonObject o ? o["detail"] : check) ?? "mid";
        wanted = (check as JsonObject)?["img"] is null ? null : (JsonObject)check;
        string shows = wanted is not null && (wanted["box"] is not null || !Whole(Int(wanted["img"]))) ? Lang.Of("区域", "area") : Lang.Of("窗口", "window");
        string said = Str(a["say"]) is { } say && PyText.Strip(say) != "" ? $"“{say}”" : Lang.Of("这一步想要的效果", "the effect this step was meant to have");
        return Lang.Of($"{note}。附图 {Pics.Count + 1}（{shows}，{WantShot}）。核对：图上是否已经是{said}？不是就先改正",
            $"{note}. Attached: picture {Pics.Count + 1} ({shows}, {WantShot}). Check: does the picture already show {said}? If not, correct that first");
    }

    protected internal virtual async Task<Acted> Ui(JsonObject a, IReadOnlyList<string> words) {
        string? doing = Str(a["do"]);
        if (Vision && doing is not null && VisionVerbs.Contains(doing)) return await See(a, words);
        if (doing is not null && PointerVerbs.Contains(doing)) return await Pointer(a);
        if (Desks.Count > 1 && doing == "use") {
            if (Str(a["window"]) is not { } window || PyText.Strip(window) == "") return new(false, Lang.Of("动作格式不对：use 要写 window", "Wrong action format: use needs window"));
            return Done(await On(() => Use(window)));
        }
        if (doing == "rule") {
            if (!ValidRule(a)) return new(false, Lang.Of("动作格式不对：rule 要写 what，以及 names 或 keys（都是文字列表）；删除写 drop", "Wrong action format: rule needs what, and names or keys (both lists of texts); to delete one, write drop"));
            return Done(await On(() => Rule(a)));
        }
        bool along = doing == "type" && Writing is { } w && w.Step == a;
        if (!along && !Valid(a)) return new(false, Lang.Of("动作格式不对", "Wrong action format"));
        try {
            if (along) return await TypeAlong(a, Writing!);
            return await Held(() => ActNow(a, string.Join(' ', words)));
        } catch (Exception e) when (e is not OperationCanceledException) {   // COM / UIA failures
            return new(false, Lang.Of("执行失败：", "Failed: ") + (Uia.Failed(e) ? "COMError" : TypeName(e)));
        }
    }

    static Acted Done((bool Ok, string Note) made) => new(made.Ok, made.Note);

    /// <summary>Excel lists only cells with content, so an empty cell named by its address is not in the view: the text field of
    /// the Name Box, if the window has one, reaches any cell.</summary>
    Node? NameBox(string target) =>
        CellAddress().IsMatch(target) ? Nodes.Find(n => NameBoxes.Contains(n.Name) && n.Control == Controls.Edit) : null;   // not its combo box

    (bool Ok, string Note) GoToCell(Node box, string cell, bool twice) {
        D.Click(box);
        D.Keys("ctrl+a");
        D.Type(cell + "\n");
        if (twice) D.Keys("f2");   // what a double-click on a cell does: edit it
        return (true, Lang.Of($"{cell} 不在界面上，已用名称框定位" + (twice ? "并进入编辑" : ""), $"{cell} is not in the view, went to it through the Name Box" + (twice ? " and began to edit it" : "")));
    }

    protected internal virtual (bool Ok, string Note) ActNow(JsonObject a, string words = "") {
        string verb = Str(a["do"])!;
        if (verb is "click" or "double") return ClickNamed(a, verb == "double");
        if (verb == "select") {   // selecting changes nothing by itself; the typing that follows is checked below
            if (Str(a["text"]) is not { Length: > 0 } part) return (false, Lang.Of("text 不能为空", "text must not be empty"));
            // Only text controls count: an editor shares its name with its tab, a text box with its slide thumbnail.
            var (n, why) = V.Find(Nodes.Where(x => x.HasText), Str(a["target"])!, Str(a["in"]));
            if (n is null) return (false, why!.Replace("界面上", "文本控件中").Replace("in the view", "among the text controls"));
            D.Select(n, part, Nth(a));
            return (true, Lang.Of("已选中", "Selected"));
        }
        if (verb == "type") return TypeNow(a);
        string combo = Input.Canon(Str(a["keys"])!);
        // In a shell Enter works with other keys held as well, and has two more names.
        bool enters = combo.Split('+')[^1] == "enter" || combo is "ctrl+m" or "ctrl+j", shell = enters && InShell(), presses = enters || combo.Split('+')[^1] == "space";
        var (on, pressing) = presses ? OnButton() : default;
        var where = Touched(shell, on);
        long all = a["times"] is { } times ? Int(times) : 1;
        string often = all > 1 ? Lang.Of($"，连按 {all} 次", $", {all} times") : "",
            doing = Lang.Of((shell ? "在终端里" : "") + $"按 {combo}", $"Press {combo}" + (shell ? " in the terminal" : "")) + pressing + (on is null ? "" : often);
        var (control, names) = DeleteKeys.Contains(combo) ? D.Focused() : (0, []);
        if (control is Controls.ListItem or Controls.TreeItem) {
            // On a list or tree item the key removes the items themselves: slides, files, messages. Cells and text are not
            // items: there it clears content, which undo brings back.
            string said = string.Join(Lang.Of("、", ", "), names.Take(5).Select(x => $"“{x}”")) + (names.Count > 5 ? Lang.Of($"等 {names.Count} 项", $" and others ({names.Count} items in all)") : "");
            where.AddRange(["删除", "Delete"]);
            doing = Lang.Of($"按 {combo} 删除{said}", $"Press {combo} to delete {said}") + (names.Count is > 1 and <= 5 ? Lang.Of($"（共 {names.Count} 项）", $" ({names.Count} items)") : "") + often;
        }
        int asked = Asks.Count;
        string title = TitleOf(D.Hwnd);
        if (Gate(doing, where, shell ? [combo, "enter"] : [combo], on: on, command: !shell || on is not null ? null : lines.GetValueOrDefault(D.Hwnd, ("", false)), runs: shell) is { } refusal) return (false, refusal);
        if (DeleteKeys.Contains(combo) && Asks.Count > asked) {   // they may look around before they decide, and select something else
            var (then, those) = D.Focused();
            if (then != control || !those.SequenceEqual(names) || TitleOf(D.Hwnd) != title) return (false, Lang.Of($"用户同意了{doing}，但之后选中的变了，未执行。先看清现在选中了什么", $"The user allowed: {doing}. But the selection changed after that, not done. First see what is selected now"));
        }
        if (presses && Asks.Count > asked && D.Pressed() != on) return (false, Lang.Of($"用户同意了{doing}，但之后焦点变了，未执行。先看清现在的焦点在哪", $"The user allowed: {doing}. But the focus changed after that, not done. First see where the focus is now"));
        lines[D.Hwnd] = ("", true);   // it may be cut off halfway
        for (long i = 0; i < all; i++) {
            if (i > 0 && presses && D.Pressed() is { } now && now != on)   // asked about for the first alone
                return (false, Lang.Of($"按了 {i} 次后，焦点到了“{V.OneLine(now.Name)}”按钮上，余下的没有按", $"After {Lang.Count(i, "press", "presses")} the focus moved to the button “{V.OneLine(now.Name)}”, the rest were not pressed"));
            D.Keys(combo);
        }
        if (shell && on is null && combo is "enter" or "ctrl+m") lines.Remove(D.Hwnd);   // with others held it may only begin another line
        return (true, Lang.Of("已按键", "Pressed"));
    }

    /// <summary>Types a text, or what is left of it.</summary>
    /// <param name="done">How much of it was typed as it was written, see TypeAlong().</param>
    /// <param name="gap">Seconds from one character to the next.</param>
    (bool Ok, string Note) TypeNow(JsonObject a, int done = 0, double gap = 0) {
        string text = Ends(Str(a["text"])!);
        string so = done > 0 ? Lang.Of($"。前面的已经输入{Desk.UpTo(text[..done])}，余下的没有输入", $". What comes before is typed{Desk.UpTo(text[..done])}, the rest is not") : Lang.Of("，没有输入", ", nothing was typed");
        if (done > 0 && done == text.Length) return (true, Lang.Of("已输入", "Typed"));
        if (Unfit(text)) return (false, Lang.Of($"text 里有控制字符{so}；要按键用 key", $"There are control characters in text{so}; to press keys use key"));
        if (LineOf(a) is not { } line) return (false, Lang.Of($"newline 只能是 enter，或按住 ctrl、shift、alt 的 enter{so}", $"newline can only be enter, or enter with ctrl, shift or alt held{so}"));
        bool submits = text.IndexOf('\n', done) >= 0, runs = submits && InShell();   // Enter in a shell runs the command, also with other keys held
        var (into, press) = submits ? OnButton() : default;
        if (submits && !runs && InChat()) {
            if (into is { } b) return (false, Lang.Of($"焦点在“{V.OneLine(b.Name)}”按钮上，不在输入框{so}。先点输入框", $"The focus is on the button “{V.OneLine(b.Name)}”, not in the input box{so}. Click the input box first"));   // the app may pass the text on to its input, which shows nothing yet to ask about
            if (Judge is not null) return TypeLines(text, line, done, gap);
        }
        var (before, gone) = lines.GetValueOrDefault(D.Hwnd);
        string stands = before + text[done..];
        int had = Asks.Count;
        string start = PyText.Slice(text, 0, 30);
        if (Gate((runs ? Lang.Of($"在终端里运行“{start}”", $"Run “{start}” in the terminal") : Lang.Of($"输入“{start}”", $"Type “{start}”")) + press, Touched(runs, into),
                !submits ? [] : runs ? [line, "enter"] : [line], on: into, command: runs ? (stands, gone) : null, runs: runs) is { } refused)
            return (false, refused + (done > 0 ? so : ""));
        if (submits && Asks.Count > had && D.Pressed() != into) return (false, Lang.Of($"用户同意了，但之后焦点变了{so}。先看清现在的焦点在哪", $"The user allowed it, but then the focus changed{so}. First see where the focus is now"));
        lines[D.Hwnd] = ("", true);   // it may be cut off halfway
        D.Type(text, line, done, gap);
        lines[D.Hwnd] = (stands[(stands.LastIndexOf('\n') + 1)..], !runs && (gone || submits));
        return (true, Lang.Of("已输入", "Typed"));
    }

    /// <summary>Whether it holds what no text should.</summary>
    static bool Unfit(string text) => text.Any(c => Input.Control(c) && c is not ('\t' or '\n'));

    /// <summary>Types a text while the model writes it, as fast as it comes. Where the end of a line may send a message or run a command,
    /// the lines wait until all of it is there and the rules were asked.</summary>
    async Task<Acted> TypeAlong(JsonObject a, Writing w) {
        const double GapS = 0.015, MostS = 2;   // for what had to wait: it shows as if it was being written
        const int AtOnce = 20;   // characters, before looking whether to go on: the model may be far ahead
        int done = 0;
        bool named = a.ContainsKey("newline"), waits = false;
        string all = "";
        Overlay?.Send("hold");
        Halt.Typing = true;
        try {
            if (LineOf(a) is { } line) {
                var (may, wary) = await On(() => MayBegin(line, named));
                while (may && !waits && w.Why is null) {
                    all = Ends(w.Text);
                    if (all.Length == done) {
                        if (await w.More()) continue;
                        break;
                    }
                    int end = wary ? all.IndexOf('\n', done) : -1;
                    waits = end >= 0;
                    if (waits) all = all[..end];
                    if (all.Length - done > AtOnce) {
                        all = all[..(done + AtOnce - (char.IsHighSurrogate(all[done + AtOnce - 1]) ? 1 : 0))];
                        waits = false;
                    }
                    if (Unfit(all[done..])) break;   // told once the rest is there
                    if (all.Length == done) break;
                    await On(() => {
                        var (before, gone) = lines.GetValueOrDefault(D.Hwnd);
                        D.Type(all, line, done);
                        string stands = before + all[done..];
                        lines[D.Hwnd] = (stands[(stands.LastIndexOf('\n') + 1)..], gone || all.IndexOf('\n', done) >= 0);
                        return true;
                    });
                    done = all.Length;
                }
            }
            if (!await w.Rest() && !(w.Ended && !waits && done == Ends(w.Text).Length))
                return done == 0 ? new(false, Lang.Of($"还没有输入：{w.Why}", $"Nothing was typed yet: {w.Why}"))
                    : new(true, Lang.Of($"只输入到这里{Desk.UpTo(all[..done])}，后面的没有输入：{w.Why}。已经输入的还在，不要从头打", $"Typed only up to here{Desk.UpTo(all[..done])}, and nothing after it: {w.Why}. What was typed is still there, do not type it again"));
            int left = Ends(Str(a["text"])!).Length - done;
            var (ok, note) = await On(() => TypeNow(a, done, waits ? Math.Min(GapS, MostS / left) : 0));
            if (!named && a.ContainsKey("newline") && Ends(Str(a["text"])!).Contains('\n'))
                note += Lang.Of("。newline 写在了 text 后面，" + (waits ? "所以换行等整段写完才输入" : "换行在看到它之前就按了 enter") + "。下次写在 text 前面",
                    ". newline came after text, so " + (waits ? "the lines waited until all of it was written" : "the lines were ended with enter before it was seen") + ". Next time put it before text");
            return new(ok, note);
        } catch (ToolError e) {
            return new(false, e.Message);
        } catch (Exception e) when (done > 0 && e is not OperationCanceledException) {   // COM / UIA failures
            return new(false, Lang.Of("执行失败：", "Failed: ") + (Uia.Failed(e) ? "COMError" : TypeName(e)) + Lang.Of($"。前面的已经输入{Desk.UpTo(all[..done])}，不要从头打", $". What comes before is typed{Desk.UpTo(all[..done])}, do not type it again"));
        } finally {
            Halt.Typing = false;
            Overlay?.Send("rebase");
        }
    }

    /// <summary>Whether a text may be typed before all of it is there: not if the user is to be asked first. Wary: but for its lines.</summary>
    (bool May, bool Wary) MayBegin(string line, bool named) {
        string doing = Lang.Of("输入", "Type");
        if (D.Pressed() is not null || D.InPassword() is true || Weigh(doing) is not null) return (false, false);
        return (true, InShell() || !named && InChat() || Weigh(doing, keys: [line]) is not null);
    }

    /// <summary>What Enter or Space would press, as on a button they are a click on it, and the words for it.</summary>
    ((string Name, bool Dialog)? On, string? Said) OnButton() => D.Pressed() is { } on ? (on, Lang.Of($"，按下“{V.OneLine(on.Name)}”", $", which presses “{V.OneLine(on.Name)}”")) : (null, null);

    /// <summary>The names the rules go by: Enter in a shell runs the command, and what it presses. In both languages, as a rule of the user's may have
    /// either.</summary>
    static List<string> Touched(bool shell, (string Name, bool Dialog)? on) => [.. shell ? ["运行", "Run"] : (string[])[], .. on is { } b ? [b.Name] : (string[])[]];

    (bool Ok, string Note) ClickNamed(JsonObject a, bool twice) {
        string target = Str(a["target"])!;
        bool right = Truthy(a["right"]);
        string[] mods = ModsOf(a)!;
        var (n, why) = V.Find(Nodes, target, Str(a["in"]), Nth(a));
        if (n is null && Batch && !CellAddress().IsMatch(target)) (n, why) = FoundLate(a);
        if (n is null && NameBox(target) is { } box) {
            // the Name Box only goes to a cell; it cannot right-click it or add it to a selection
            if (right || mods.Length > 0) return (false, Lang.Of($"{target} 不在界面上，右键或按住修饰键点击要先滚动到它出现", $"{target} is not in the view; to right-click it or click it with a key held, scroll until it appears first"));
            return GoToCell(box, target.ToUpperInvariant(), twice);
        }
        if (n is null) return (false, why!);
        if (n.States.Contains("不可用")) return (false, Lang.Of($"“{target}”现在不可用（灰色），未执行", $"“{target}” is disabled now (greyed out), not done"));   // a greyed control does nothing; "clicked" sent the model hunting by coordinates
        // A right click only opens a menu; the item then clicked in it goes through the rules.
        if (!right && Blocked(n, Lang.Of($"点击“{target}”", $"Click “{target}”")) is { } refusal) return (false, refusal);
        string how = D.Click(n, twice, right, mods);
        if (right || mods.Length > 0) return (true, Clicked(a));
        return (true, how switch {
            "invoke" => Lang.Of("已触发", "Triggered"), "select" => Lang.Of("已选中", "Selected"), "toggle" => Lang.Of("已切换", "Toggled"),
            "expand" => Lang.Of("已展开/收起", "Expanded or collapsed"), _ => Lang.Of("已点击", "Clicked"),
        });
    }

    /// <summary>Types into a chat or a mail, where the first line end may send what stands there by then.</summary>
    /// <param name="line">See Desk.Type(), as for done and gap.</param>
    (bool Ok, string Note) TypeLines(string text, string line, int done, double gap) {
        string start = PyText.Slice(text, 0, 30), enter = Lang.Of($"按 {line}", $"Press {line}");
        var about = Weigh(Lang.Of($"输入“{start}”", $"Type “{start}”"), keys: [line]);
        if (about?.Refusal is { } no) return (false, no);
        if (about is null) {
            D.Type(text, line, done, gap);
            return (true, Lang.Of("已输入", "Typed"));
        }
        int end = text.IndexOf('\n', done);
        string first = text[..end], rest = text[(end + 1)..];
        if (end > done || done == 0) D.Type(first, line, done);
        Typed = first;
        Sleep(Pace.DrawnS);
        var img = Snap(true).Image;
        var m = Message(enter, img);
        if (rest != "" && (m is null || Truthy(m["sends"]))) return (false, Lang.Of($"没有输完：第一行已经在输入框里，在这里按 {line} 可能会把它发出去，所以没有按。先清掉它，再重新 type，在 text 前面用 newline 写这里换行的键；不知道是哪个，就放进剪贴板粘贴",
            $"Not all of it was typed: the first line is in the input box, and pressing {line} here may send it, so it was not pressed. Clear it first, then type again with the key that starts a new line here in newline, before text; if you do not know which key that is, put the text on the clipboard and paste it"));
        if (Put(enter + Lang.Of("（发送）", " (send)"), enter, about.Sure, (img, m)) is { } refusal) return (false, refusal + Lang.Of("。文字已经在输入框里", ". The text is already in the input box"));
        if (D.Pressed() is { } on) return (false, Lang.Of($"第一行已经输入，但焦点到了“{V.OneLine(on.Name)}”按钮上，没有按{Named(line)}，余下的没有输入", $"The first line was typed, but the focus moved to the button “{V.OneLine(on.Name)}”; {Named(line)} was not pressed and the rest was not typed"));   // a tab in the first line may have led there
        D.Type(text, line, end, gap);
        return (true, Lang.Of("已输入", "Typed"));
    }

    static string Named(string line) => line == "enter" ? Lang.Of("回车", "Enter") : Lang.Of(" " + line, line);

    static void Sleep(double seconds) => Thread.Sleep(TimeSpan.FromSeconds(seconds));

    /// <summary>In a list the view is the one from before its first step: read it again for what a step has brought up since, such
    /// as the items of a menu, which may take a moment.</summary>
    (Node? Node, string? Why) FoundLate(JsonObject a) {
        double end = Clock.Now + Pace.LateS;
        while (true) {
            Halt.Check();
            Nodes = D.Read();
            var (n, why) = V.Find(Nodes, Str(a["target"])!, Str(a["in"]), Nth(a));
            if (n is not null || Clock.Now > end) {
                if (n is not null && Windows.Flyout(Windows.Foreground())) Sleep(Pace.MenuS);
                return (n, why);
            }
            Sleep(0.05);
        }
    }

    static string Clicked(JsonObject a) {
        var (chinese, english) = Truthy(a["right"]) ? ("右键点击", "right-clicked") : Truthy(a["double"]) || Str(a["do"]) == "double" ? ("双击", "double-clicked") : ("点击", "clicked");
        return Did(ModsOf(a)!, chinese, english);
    }

    /// <summary>已双击, 已按住 ctrl 点击; Double-clicked, Held ctrl and clicked.</summary>
    static string Did(string[] mods, string chinese, string english) {
        string held = string.Join('+', mods);
        return held == "" ? Lang.Of("已" + chinese, char.ToUpperInvariant(english[0]) + english[1..]) : Lang.Of($"已按住 {held} {chinese}", $"Held {held} and {english}");
    }

    // ---------- the pointer ----------

    /// <summary>What lies under a point, for the result: the named control (not in windows read through pictures, where it is only
    /// "文档" or the like), and the text read there.</summary>
    string Landed(Node? n, IReadOnlyList<string> said) =>
        (n is not null && n.Name != "" && !Sparse ? Lang.Of($"，落在{n.Type}“{n.Name}”上", $", on the {V.TypeOf(n)} “{n.Name}”") : "")
        + (said.Count > 0 ? Lang.Of($"，点位上的字：{string.Join('、', said)}", $", text at the point: {string.Join(", ", said)}") : "");

    /// <summary>The screen points a pointer action names: one, or from and to for a drag. ToolError if any is off the window.</summary>
    List<Spot> Spots(JsonObject a) {
        List<Spot> pts;
        if (a.ContainsKey("img")) {
            var (at, size) = Pic(Int(a["img"]));
            List<Spot> raw = Str(a["do"]) == "drag" ? [PointOf(a["from"]), PointOf(a["to"])] : [PointOf(a)];
            if (!raw.All(p => Inside(size, p))) throw new ToolError(OffPicture(a, size));
            pts = [.. raw.Select(p => S.ToScreen(at, size, p))];
        } else {
            string target = Str(a["target"])!;
            var (n, why) = V.Find(Nodes, target, Str(a["in"]), Nth(a));
            if (n is null) throw new ToolError(why!);
            var (l, t, r, b) = n.Rect;
            if (r <= l || b <= t) throw new ToolError(Lang.Of($"“{target}”没有位置", $"“{target}” has no position"));
            pts = [new(l + r >> 1, t + b >> 1)];
        }
        return pts.All(OnWindow) ? pts : throw new ToolError(Lang.Of("这个位置不在窗口里，未执行", "This position is not in the window, not done"));
    }

    /// <param name="c">What the judge saw before a drag, to check the ends have not changed since and to add to the result.</param>
    protected internal (bool Ok, string Note) PointerNow(JsonObject a, Aimed? c = null) {
        var pts = Spots(a);
        string[] mods = ModsOf(a)!;
        string verb = Str(a["do"])!;
        if (verb == "hover") {
            D.Hover(pts[0].X, pts[0].Y);
            Sleep(Pace.HoverS);   // tooltips show after about half a second
            return (true, Lang.Of("鼠标已停在那里 1 秒", "The pointer has rested there for 1 second"));
        }
        if (verb == "scroll") {
            string way = Str(a["dir"]) ?? "down";
            int times = a["times"] is { } given ? Small(given) : ScrollTimes;
            D.Wheel(pts[0].X, pts[0].Y, way is "up" or "right" ? times : -times, way is "left" or "right", mods);
            return (true, Did(mods, $"滚轮{Dirs[way]} {times} 格", $"scrolled {way} {Lang.Count(times, "notch", "notches")}"));
        }
        var (from, to) = (pts[0], pts[1]);
        // The rules go by what lies where it is dropped: a "删除" area, or the recycle bin.
        Node? n0 = At(from.X, from.Y), n1 = At(to.X, to.Y);
        List<string> said0 = Sparse || n0 is null ? WordsAt(from) : [], said1 = Sparse || n1 is null ? WordsAt(to) : [];
        string name = Str(a["name"])!, doing = Lang.Of($"拖动“{name}”", $"Drag: {name}");
        Fresh();
        if (!Off.Contains("delete") && said1.Prepend(n1?.Name ?? "").Any(x => Hits(Trash, x))) {
            if (Ask(Lang.Of($"{doing}（拖进回收站是删除）", $"{doing} (dropping it in the recycle bin deletes it)")) is { } refusal) return (false, refusal);
        } else if (Blocked(n1, doing, [name, .. said1]) is { } refusal) {
            return (false, refusal);
        }
        D.Drag(from.X, from.Y, to.X, to.Y, mods, c is null ? null : () => CheckStill(c, Lang.Of("核对之后起点或终点处的画面变了，未执行。先 look 看清现在的样子", "What is at the start or the end changed after the check, not done. First look to see how it is now")));
        string Seen(Node? n, List<string> said) => Landed(n, said) is { Length: > 0 } where ? where[(Lang.En ? 2 : 1)..] : Lang.Of("没认出东西", "nothing recognized");   // without the comma
        string start = Seen(n0, said0), end = Seen(n1, said1), done = Did(mods, "拖动", "dragged") + Lang.Of($"。起点：{start}；终点：{end}", $". Start: {start}; end: {end}") + c?.Note;
        return (true, Truthy(CheckOf(a)) ? done : done + Lang.Of("。效果未核对", ". Effect not checked"));
    }

    protected internal async Task<Acted> Pointer(JsonObject a) {
        string verb = Str(a["do"])!;
        if (!ValidPointer(a, Vision)) {
            string what = verb == "drag" ? Lang.Of("drag 要写 img、from、to 和 name，from、to 是 [x,y] 像素整数", "drag needs img, from, to and name; from and to are [x,y] in whole pixels")
                : Lang.Of($"{verb} 要写 target，或 img、x、y", $"{verb} needs target, or img, x and y");
            return new(false, Lang.Of($"动作格式不对：{what}；dir 只能是 up、down、left、right，with 只能是 ctrl、shift、alt",
                $"Wrong action format: {what}; dir can only be up, down, left or right, with can only be ctrl, shift or alt"));
        }
        return verb == "drag" && Pace.Aim && Judge is not null ? await DragJudged(a) : await Held(() => PointerNow(a));
    }

    // ---------- file and command tools ----------

    /// <summary>A file or command tool; its output goes back to the model as the action's note.</summary>
    protected internal async Task<Acted> Tool(JsonObject a) {
        if (!Valid(a, ToolVerbs)) return new(false, Lang.Of("动作格式不对", "Wrong action format"));
        if (Str(a["path"]) is { } path) (a = (JsonObject)a.DeepClone())["path"] = Filed(path);
        // The prompt alone did not keep unasked memories out of the task. The user may take their time.
        if (MemoryWrite(a) is { Length: > 0 } what) {
            if (await Task.Run(() => AskMemory(what, a)) is { } refusal)
                return new(false, refusal + Lang.Of("，这条不要再写，接着做任务", ". Do not write this one again, go on with the task"));
            a = await Task.Run(() => AsTheirs(a));
        }
        string Of(string key) => Str(a[key])!;
        bool On(string key) => a[key]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
        int? Line(string key) => a[key] is { } n ? Small(n) : null;
        var tools = Tools!;
        Func<Told> run = Of("do") switch {
            "read" => () => tools.Read(Of("path"), Line("start"), Line("end")),
            "list" => () => tools.List(Of("path")),
            "search" => () => tools.Search(Of("path"), Of("text"), On("regex")),
            "restore" => () => tools.Restore(Of("path")),
            "write" => () => tools.Write(Of("path"), Of("content")),
            "edit" => () => tools.Edit(Of("path"), Of("old"), Of("new"), On("all")),
            _ => () => {   // only LiveEx has something that runs commands
                tools.Place(Of("command"), Of("cwd"));
                throw new ToolError(Lang.Of("已拦截：用户没有同意执行这条命令", "Blocked: the user did not allow this command to be run"));
            },
        };
        Told told;
        try {   // off the desktop thread: a command may run for a while
            told = await Task.Run(run);
        } catch (ToolError e) {
            return new(false, e.Message);
        } catch (Exception e) when (FileErrors.Any(e)) {
            return new(false, Lang.Of("执行失败：", "Failed: ") + TypeName(e));
        }
        if (Personal.Any(told.Text.Contains)) return new(false, Lang.Of("输出含个人信息，未返回", "The output has personal information in it, not returned"));   // same rule as the view: nothing personal goes to the model
        if (Of("do") == "read" && Instructs(PyPath.RealPath(Of("path"))) is { } known && !Instructions.Contains(known)) Instructions.Add(known);
        if (!Vision || told.Path is not { Length: > 0 } file) return new(true, told.Text);
        try {
            int n = await Task.Run(() => KeepFile(file));
            return new(true, Lang.Of($"{told.Text}。附图 {n}", $"{told.Text}. Attached: picture {n}"));
        } catch (Exception e) when (FileErrors.Any(e)) {   // damaged, or no picture at all
            return new(false, Lang.Of("打不开这张图片：", "Cannot open this picture: ") + TypeName(e));
        }
    }
}
