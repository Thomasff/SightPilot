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
        string? doing = Str(a["do"]);
        if (Tools is not null && doing is not null && ToolVerbs.ContainsKey(doing)) return await Tool(a);
        var check = Vision && doing != "look" ? a["check"] : null;
        if (!Flag(check) && !(Str(check) is { } given && S.Detail.ContainsKey(given))) return new(false, "check 只能是 true 或 \"low\"、\"mid\"、\"high\"，未执行");
        // Pixels stand in for the view where it says little, and wherever a picture follows: a canvas redraws without
        // touching the view that settling watches. Looking and rules change nothing on screen.
        bool still = doing is "look" or "rule";
        if (Vision && !Batch && !still && (Sparse || Truthy(check) || doing == "use")) await Do(() => WatchNow(Sparse && doing != "use"));
        if (!still && Watch is null) Eyed = null;
        var (ok, note, terminal) = await Ui(a, words);
        if (ok && doing is not ("use" or "look")) {
            Worked++;
            Typed = doing == "type" ? Ends(Str(a["text"])!) : "";
            // A click just into a terminal changes nothing there; one with the right button pastes, and a file dropped writes its path.
            if (doing is not ("type" or "key") && (doing == "drag" || Truthy(a["right"]) || lines.GetValueOrDefault(D.Hwnd).Text is { Length: > 0 }))
                lines[D.Hwnd] = ("", true);
        }
        if (ok && Truthy(check)) {   // the picture is taken once the screen settles, see Picture()
            WantShot = Str(check) ?? "mid";
            string said = Str(a["say"]) is { } say && PyText.Strip(say) != "" ? $"“{say}”" : "这一步想要的效果";
            note = $"{note}。附图 {Pics.Count + 1}（窗口，{WantShot}）。核对：图上是否已经是{said}？不是就先改正";
        }
        return new(ok, note, terminal);
    }

    protected internal virtual async Task<Acted> Ui(JsonObject a, IReadOnlyList<string> words) {
        string? doing = Str(a["do"]);
        if (Vision && doing is not null && VisionVerbs.Contains(doing)) return await See(a, words);
        if (doing is not null && PointerVerbs.Contains(doing)) return await Pointer(a);
        if (Desks.Count > 1 && doing == "use") {
            if (Str(a["window"]) is not { } window || PyText.Strip(window) == "") return new(false, "动作格式不对：use 要写 window");
            return Done(await On(() => Use(window)));
        }
        if (doing == "rule") {
            if (!ValidRule(a)) return new(false, "动作格式不对：rule 要写 what，以及 names 或 keys（都是文字列表）；删除写 drop");
            return Done(await On(() => Rule(a)));
        }
        if (!Valid(a)) return new(false, "动作格式不对");
        try {
            return await Held(() => ActNow(a, string.Join(' ', words)));
        } catch (Exception e) when (e is not OperationCanceledException) {   // COM / UIA failures
            return new(false, "执行失败：" + (Uia.Failed(e) ? "COMError" : TypeName(e)));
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
        return (true, $"{cell} 不在界面上，已用名称框定位" + (twice ? "并进入编辑" : ""));
    }

    protected internal virtual (bool Ok, string Note) ActNow(JsonObject a, string words = "") {
        string verb = Str(a["do"])!;
        if (verb is "click" or "double") return ClickNamed(a, verb == "double");
        if (verb == "select") {   // selecting changes nothing by itself; the typing that follows is checked below
            if (Str(a["text"]) is not { Length: > 0 } part) return (false, "text 不能为空");
            // Only text controls count: an editor shares its name with its tab, a text box with its slide thumbnail.
            var (n, why) = V.Find(Nodes.Where(x => x.HasText), Str(a["target"])!, Str(a["in"]));
            if (n is null) return (false, why!.Replace("界面上", "文本控件中"));
            D.Select(n, part, Nth(a));
            return (true, "已选中");
        }
        if (verb == "type") {
            string text = Ends(Str(a["text"])!);
            if (text.Any(c => Input.Control(c) && c is not ('\t' or '\n'))) return (false, "text 里有控制字符，没有输入；要按键用 key");
            bool submits = text.Contains('\n'), runs = submits && InShell();   // Enter in a shell runs the command
            var (into, press) = submits ? OnButton() : default;
            if (submits && !runs && InChat()) {
                if (into is { } b) return (false, $"焦点在“{V.OneLine(b.Name)}”按钮上，不在输入框，没有输入。先点输入框");   // the app may pass the text on to its input, which shows nothing yet to ask about
                if (Judge is not null) return TypeLines(text);
            }
            var (before, gap) = lines.GetValueOrDefault(D.Hwnd);
            string stands = before + text;
            int had = Asks.Count;
            if (Gate((runs ? "在终端里运行" : "输入") + $"“{PyText.Slice(text, 0, 30)}”" + press, Touched(runs, into), submits ? ["enter"] : [], on: into, command: runs ? (stands, gap) : null) is { } refused)
                return (false, refused);
            if (submits && Asks.Count > had && D.Pressed() != into) return (false, "用户同意了，但之后焦点变了，没有输入。先看清现在的焦点在哪");
            lines[D.Hwnd] = ("", true);   // it may be cut off halfway
            D.Type(text);
            lines[D.Hwnd] = (stands[(stands.LastIndexOf('\n') + 1)..], !runs && (gap || submits));
            return (true, "已输入");
        }
        string combo = Input.Canon(Str(a["keys"])!);
        // In a shell Enter works with other keys held as well, and has two more names.
        bool enters = combo.Split('+')[^1] == "enter" || combo is "ctrl+m" or "ctrl+j", shell = enters && InShell(), presses = enters || combo.Split('+')[^1] == "space";
        var (on, pressing) = presses ? OnButton() : default;
        var where = Touched(shell, on);
        long all = a["times"] is { } times ? Int(times) : 1;
        string often = all > 1 ? $"，连按 {all} 次" : "", doing = (shell ? "在终端里" : "") + $"按 {combo}" + pressing + (on is null ? "" : often);
        var (control, names) = DeleteKeys.Contains(combo) ? D.Focused() : (0, []);
        if (control is Controls.ListItem or Controls.TreeItem) {
            // On a list or tree item the key removes the items themselves: slides, files, messages. Cells and text are not
            // items: there it clears content, which undo brings back.
            string said = string.Join('、', names.Take(5).Select(x => $"“{x}”")) + (names.Count > 5 ? $"等 {names.Count} 项" : "");
            where.Add("删除");
            doing = $"按 {combo} 删除{said}" + (names.Count is > 1 and <= 5 ? $"（共 {names.Count} 项）" : "") + often;
        }
        int asked = Asks.Count;
        string title = TitleOf(D.Hwnd);
        if (Gate(doing, where, shell ? [combo, "enter"] : [combo], on: on, command: !shell || on is not null ? null : lines.GetValueOrDefault(D.Hwnd, ("", false))) is { } refusal) return (false, refusal);
        if (DeleteKeys.Contains(combo) && Asks.Count > asked) {   // they may look around before they decide, and select something else
            var (then, those) = D.Focused();
            if (then != control || !those.SequenceEqual(names) || TitleOf(D.Hwnd) != title) return (false, $"用户同意了{doing}，但之后选中的变了，未执行。先看清现在选中了什么");
        }
        if (presses && Asks.Count > asked && D.Pressed() != on) return (false, $"用户同意了{doing}，但之后焦点变了，未执行。先看清现在的焦点在哪");
        lines[D.Hwnd] = ("", true);   // it may be cut off halfway
        for (long i = 0; i < all; i++) {
            if (i > 0 && presses && D.Pressed() is { } now && now != on)   // asked about for the first alone
                return (false, $"按了 {i} 次后，焦点到了“{V.OneLine(now.Name)}”按钮上，余下的没有按");
            D.Keys(combo);
        }
        if (shell && on is null && combo is "enter" or "ctrl+m") lines.Remove(D.Hwnd);   // with others held it may only begin another line
        return (true, "已按键");
    }

    /// <summary>What Enter or Space would press, as on a button they are a click on it, and the words for it.</summary>
    ((string Name, bool Dialog)? On, string? Said) OnButton() => D.Pressed() is { } on ? (on, $"，按下“{V.OneLine(on.Name)}”") : (null, null);

    /// <summary>The names the rules go by: Enter in a shell runs the command, and what it presses.</summary>
    static List<string> Touched(bool shell, (string Name, bool Dialog)? on) => [.. shell ? ["运行"] : (string[])[], .. on is { } b ? [b.Name] : (string[])[]];

    (bool Ok, string Note) ClickNamed(JsonObject a, bool twice) {
        string target = Str(a["target"])!;
        bool right = Truthy(a["right"]);
        string[] mods = ModsOf(a)!;
        var (n, why) = V.Find(Nodes, target, Str(a["in"]), Nth(a));
        if (n is null && Batch && !CellAddress().IsMatch(target)) (n, why) = FoundLate(a);
        if (n is null && NameBox(target) is { } box) {
            // the Name Box only goes to a cell; it cannot right-click it or add it to a selection
            if (right || mods.Length > 0) return (false, $"{target} 不在界面上，右键或按住修饰键点击要先滚动到它出现");
            return GoToCell(box, target.ToUpperInvariant(), twice);
        }
        if (n is null) return (false, why!);
        if (n.States.Contains("不可用")) return (false, $"“{target}”现在不可用（灰色），未执行");   // a greyed control does nothing; "clicked" sent the model hunting by coordinates
        // A right click only opens a menu; the item then clicked in it goes through the rules.
        if (!right && Blocked(n, $"点击“{target}”") is { } refusal) return (false, refusal);
        string how = D.Click(n, twice, right, mods);
        if (right || mods.Length > 0) return (true, Clicked(a));
        return (true, how switch { "invoke" => "已触发", "select" => "已选中", "toggle" => "已切换", "expand" => "已展开/收起", _ => "已点击" });
    }

    /// <summary>Types into a chat or a mail, where the first line end may send what stands there by then.</summary>
    (bool Ok, string Note) TypeLines(string text) {
        var about = Weigh($"输入“{PyText.Slice(text, 0, 30)}”", keys: ["enter"]);
        if (about?.Refusal is { } no) return (false, no);
        if (about is null) {
            D.Type(text);
            return (true, "已输入");
        }
        int end = text.IndexOf('\n');
        string first = text[..end], rest = text[(end + 1)..];
        D.Type(first);
        Typed = first;
        Sleep(Pace.DrawnS);
        var img = Snap(true).Image;
        var m = Message("按 enter", img);
        if (rest != "" && (m is null || Truthy(m["sends"]))) return (false, "没有输完：第一行已经在输入框里，这里再按回车就会发出去。先清掉它，多行的内容放进剪贴板粘贴");
        if (Put("按 enter（发送）", "按 enter", about.Sure, (img, m)) is { } refusal) return (false, refusal + "。文字已经在输入框里");
        if (D.Pressed() is { } on) return (false, $"第一行已经输入，但焦点到了“{V.OneLine(on.Name)}”按钮上，没有按回车，余下的没有输入");   // a tab in the first line may have led there
        D.Type("\n" + rest);
        return (true, "已输入");
    }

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

    static string Clicked(JsonObject a) =>
        "已" + Holding(ModsOf(a)!) + (Truthy(a["right"]) ? "右键点击" : Truthy(a["double"]) || Str(a["do"]) == "double" ? "双击" : "点击");

    static string Holding(string[] mods) => mods.Length > 0 ? $"按住 {string.Join('+', mods)} " : "";

    // ---------- the pointer ----------

    /// <summary>What lies under a point, for the result: the named control (not in windows read through pictures, where it is only
    /// "文档" or the like), and the text read there.</summary>
    string Landed(Node? n, IReadOnlyList<string> said) =>
        (n is not null && n.Name != "" && !Sparse ? $"，落在{n.Type}“{n.Name}”上" : "") + (said.Count > 0 ? $"，点位上的字：{string.Join('、', said)}" : "");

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
            if (r <= l || b <= t) throw new ToolError($"“{target}”没有位置");
            pts = [new(l + r >> 1, t + b >> 1)];
        }
        return pts.All(OnWindow) ? pts : throw new ToolError("这个位置不在窗口里，未执行");
    }

    /// <param name="c">What the judge saw before a drag, to check the ends have not changed since and to add to the result.</param>
    protected internal (bool Ok, string Note) PointerNow(JsonObject a, Aimed? c = null) {
        var pts = Spots(a);
        string[] mods = ModsOf(a)!;
        string held = Holding(mods), verb = Str(a["do"])!;
        if (verb == "hover") {
            D.Hover(pts[0].X, pts[0].Y);
            Sleep(Pace.HoverS);   // tooltips show after about half a second
            return (true, "鼠标已停在那里 1 秒");
        }
        if (verb == "scroll") {
            string way = Str(a["dir"]) ?? "down";
            int times = a["times"] is { } given ? Small(given) : ScrollTimes;
            D.Wheel(pts[0].X, pts[0].Y, way is "up" or "right" ? times : -times, way is "left" or "right", mods);
            return (true, $"已{held}滚轮{Dirs[way]} {times} 格");
        }
        var (from, to) = (pts[0], pts[1]);
        // The rules go by what lies where it is dropped: a "删除" area, or the recycle bin.
        Node? n0 = At(from.X, from.Y), n1 = At(to.X, to.Y);
        List<string> said0 = Sparse || n0 is null ? WordsAt(from) : [], said1 = Sparse || n1 is null ? WordsAt(to) : [];
        string name = Str(a["name"])!, doing = $"拖动“{name}”";
        if (said1.Prepend(n1?.Name ?? "").Any(x => Hits(Trash, x))) {
            if (Ask($"{doing}（拖进回收站是删除）") is { } refusal) return (false, refusal);
        } else if (Blocked(n1, doing, [name, .. said1]) is { } refusal) {
            return (false, refusal);
        }
        D.Drag(from.X, from.Y, to.X, to.Y, mods, c is null ? null : () => CheckStill(c, "核对之后起点或终点处的画面变了，未执行。先 look 看清现在的样子"));
        string Seen(Node? n, List<string> said) => Landed(n, said) is { Length: > 0 } where ? where[1..] : "没认出东西";
        string done = $"已{held}拖动。起点：{Seen(n0, said0)}；终点：{Seen(n1, said1)}{c?.Note}";
        return (true, Truthy(a["check"]) ? done : done + "。效果未核对");
    }

    protected internal async Task<Acted> Pointer(JsonObject a) {
        string verb = Str(a["do"])!;
        if (!ValidPointer(a, Vision)) {
            string what = verb == "drag" ? "drag 要写 img、from、to 和 name，from、to 是 [x,y] 像素整数" : $"{verb} 要写 target，或 img、x、y";
            return new(false, $"动作格式不对：{what}；dir 只能是 up、down、left、right，with 只能是 ctrl、shift、alt");
        }
        return verb == "drag" && Pace.Aim && Judge is not null ? await DragJudged(a) : await Held(() => PointerNow(a));
    }

    // ---------- file and command tools ----------

    /// <summary>A file or command tool; its output goes back to the model as the action's note.</summary>
    protected internal async Task<Acted> Tool(JsonObject a) {
        if (!Valid(a, ToolVerbs)) return new(false, "动作格式不对");
        if (Str(a["path"]) is { } path) (a = (JsonObject)a.DeepClone())["path"] = Filed(path);
        // The prompt alone did not keep unasked memories out of the task. The user may take their time.
        if (MemoryWrite(a) is { Length: > 0 } what && await Task.Run(() => Ask(what)) is { } refusal)
            return new(false, refusal + "，这条不要再写，接着做任务");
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
                throw new ToolError("已拦截：用户没有同意执行这条命令");
            },
        };
        Told told;
        try {   // off the desktop thread: a command may run for a while
            told = await Task.Run(run);
        } catch (ToolError e) {
            return new(false, e.Message);
        } catch (Exception e) when (FileErrors.Any(e)) {
            return new(false, "执行失败：" + TypeName(e));
        }
        if (Personal.Any(told.Text.Contains)) return new(false, "输出含个人信息，未返回");   // same rule as the view: nothing personal goes to the model
        if (Of("do") == "read" && Instructs(PyPath.RealPath(Of("path"))) is { } known && !Instructions.Contains(known)) Instructions.Add(known);
        if (!Vision || told.Path is not { Length: > 0 } file) return new(true, told.Text);
        try {
            return new(true, $"{told.Text}。附图 {await Task.Run(() => KeepFile(file))}");
        } catch (Exception e) when (FileErrors.Any(e)) {   // damaged, or no picture at all
            return new(false, "打不开这张图片：" + TypeName(e));
        }
    }
}
