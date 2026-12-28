using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>What must not be done, or only once the user agreed: the user's own rules, the default ones, and messages to others.</summary>
public partial class DeskEx {
    // Under the memory folder; the file tools may not write there.
    public const string RulePath = "rules/rules.json";
    /// <summary>{"off": [ids]}: the default rules the user switched off.</summary>
    public const string OffPath = "rules/defaults.json";
    /// <summary>Kept by the front-end; "installed" has the paths of the memories that came with it.</summary>
    public const string StatePath = "rules/state.json";

    /// <param name="Dialogs">Whether it also counts within a dialog or popup of the app.</param>
    sealed record DefaultRule(string Id, string Zh, string En, Regex? Names, string[] Keys, string? App = null, bool Dialogs = true) {
        public string What => Lang.Of(Zh, En);
    }

    /// <summary>re.compile(pattern, re.I) for patterns that need no \b: (?&lt;!\w) and (?!\w) stand for it.</summary>
    static Regex Any(string pattern) => PyRegex.Make(pattern, anyCase: true, RegexOptions.IgnoreCase);   // the option is for ü, ж and the like
    static bool Hits(Regex r, string text) => r.IsMatch(PyRegex.Flat(text));

    static readonly Regex Invisible = new("[\u00ad\u034f\u115f\u1160\u180b-\u180e\u200b-\u200f\u202a-\u202e\u2060-\u2064\u2066-\u2069\u3164\ufe00-\ufe0f\ufeff\uffa0]");
    static readonly Regex Blank = PyRegex.Make(@"[\s⏎]+");
    static readonly Regex Amid = new("(?<=[\u3400-\u9fff])(?<![\u3400-\u9fff]{2}) (?=[\u3400-\u9fff](?![\u3400-\u9fff]))");   // a space between two Chinese characters that stand alone

    /// <summary>A name as the rules compare it: some pages put a space into a button of two characters, "删 除", or invisible ones.</summary>
    static string Plain(string name) => Amid.Replace(Blank.Replace(Invisible.Replace(name, ""), " "), "");

    /// <summary>One kind of line end, since any of them is typed as Enter.</summary>
    static string Ends(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n');   // Office has \v for a line break

    // Actions that cannot be undone or reach past the window ask the user first, whatever the task said: a user names a
    // goal, not its steps, so the words of the task neither allow nor forbid a step. The user can switch each off by its id
    // (OffPath); app/src/Core/Memory/Rules.cs lists the same ones.
    // Names only for running: F5 means different things per app.
    static readonly DefaultRule Send = new("send", "发送", "send", Any("发送|提交|发布|(?<!ge)send|submit|publish"), []);
    // The end of a whole name: a letter to press as in "支付(P)", dots.
    const string End = @"(?: ?[(（]&?\w[)）])?(?:\.\.\.|…)? ?$";
    // Buttons in Japanese, Korean, German, French, Spanish, Portuguese and Russian. In the first two a name must end with the word
    // or go on in a known way: 送信済み and 삭제된 항목 are folders, 내보내기 is to export.
    const string SendAbroad = "(?:(?<!未)送信|投稿|(?<!非)公開(?=する))(?:する)?" + End + "|(?:(?<!내)보내기|(?<!미)전송(?:하기)?|게시(?:하기)?|제출(?:하기)?)" + End
        + @"|(?<!\w)(?:senden|absenden|abschicken|veröffentlichen|envoyer|publier|soumettre|enviar|publicar|postar|отправить|опубликовать)(?!\w)|^ ?posten" + End;
    const string DeleteAbroad = "削除(?!済|さ|日|履歴)|[ごゴ][みミ]箱を空に|삭제(?!된|됨|한|일)|휴지통 ?비우기"
        + @"|(?<!\w)(?:löschen|supprimer|eliminar|borrar|excluir|apagar|удалить|papierkorb leeren|vider la corbeille|vaciar (?:la )?papelera|esvaziar (?:a )?lixeira|очистить корзину)(?!\w)";
    // Amounts due and accounts payable pay nothing: Montant à payer, Total a pagar, Cuentas por pagar. Nor does "Payer name".
    const string PayAbroad = "支払う|(?:支払い?|決済|注文|購入|振込|振り込み?|送金)を?(?:確定|実行)|(?:注文|決済|送金)する|振り?込む"
        + "|(?:결제|주문|송금|이체)하기|(?:^|원|바로|지금) ?(?:결제|송금|이체)" + End
        + @"|(?<!\w)(?:bezahlen|jetzt (?:zahlen|kaufen|bestellen)|(?:zahlungs|kosten)pflichtig bestellen|bestellung aufgeben|überweisen|zahlung (?:bestätigen|abschließen)|kauf abschließen|geld senden)(?!\w)"
        + @"|^ ?payer" + End + @"|(?<!\w)(?:payer (?:\d|(?:maintenant|avec|par|en)(?!\w))|et payer(?!\w)|passer (?:(?:la|ma|votre) )?commande(?!\w)"
        + @"|(?:valider|confirmer|effectuer) (?:(?:le|la|mon|ma|votre|un) |l['’])?(?:paiement|commande|achat|virement)(?!\w))"
        + @"|(?<!\w)(?<!(?:por|a) )pagar(?!\w)|(?<!\w)(?:realizar|confirmar|finalizar|efectuar|efetuar|hacer|fazer) (?:(?:el|la|un|una|o|a|um|uma|tu|su|seu|sua) )?(?:pago|pagamento|compra|pedido|transfer[eê]ncia)(?!\w)"
        + @"|(?<!\w)enviar din(?:ero|heiro)(?!\w)"
        + @"|(?<!\w)(?:оплатить|(?:подтвердить|оформить) (?:оплату|плат[её]ж|заказ|перевод|покупку))(?!\w)|(?<!\w)перевести (?:деньги(?!\w)|\d)";
    // More words for sending, apart from Send: beside another rule, or one of the user's, they must not have a step count as a
    // message, which is let through where messages to someone are agreed to.
    static readonly DefaultRule SendToo = new("send", "发送", "send", Any("發送|傳送|送出|發布|發佈"
        + @"|(?<!\w)(?:立即|确认|確認)? ?(?:发表|發表)(?:评论|評論|回复|回覆|帖子|文章)?(?!\w)|^ ?post(?: (?:now|comment|reply))?" + End + "|" + SendAbroad), []);
    // Not the bare words within others: 支付宝, 支付方式 and PayPal pay nothing. What may follow: 并发送, 订单, an amount. 转账.xlsx is a file.
    const string Paid = @"(?!(?!并|並|订单|訂單|定金|订金|訂金|押金|尾款|全款|给|給|到(?!账|帳|賬)|\d)\w|\.\w)";
    const string Money = @"(?:[a-zA-Z]{1,3} ?)?[¥￥$€£]";
    static readonly DefaultRule Pay = new("pay", "付款", "pay", Any("^ ?[“\"「]?(?:支付|付款|pay)[”\"」]?(?: ?(?:按钮|按鈕|button)| ?[(（]\\d+[)）])?" + End
        + "|(?:立即|确认|確認|确定|確定|马上|馬上|去|继续|繼續|提交|并|並|一键|一鍵|免密|极速|極速) ?(?:支付|付款)" + Paid
        + @"|(?<!\w)(?:支付|付款)(?:并|並|订单|訂單|定金|订金|訂金|押金|尾款|全款| ?\d+(?:[.,]\d+)*(?![\d年月]|[-/.]\d))"
        + "|(?<![已待未需实實应應])(?:支付|付款) ?(?:" + Money + @"|\d+(?:[.,]\d+)* ?元)"   // 微信支付 ¥12; 待付款 ¥12 tells of an order
        + @"|[¥￥$€£] ?\d[\d.,]* ?(?:元 ?)?(?:支付|付款|pay)(?!\w)"
        + @"|(?<!\w)(?:(?:立即|确认|確認|确定|確定|继续|繼續) ?)?(?:转账|轉帳|轉賬|汇款|匯款)" + Paid
        + "|(?:[并並]|向.{1,20}) ?(?:转账|轉帳|轉賬|汇款|匯款)" + Paid
        + @"|(?<!\w)pay (?:(?:now|and|bills?|invoices?)(?!\w)|[&\d]|[a-zA-Z]{3} ?\d|" + Money + @")|(?<!\w)(?:and|&) pay(?!\w)"
        + @"|(?<!\w)(?:confirm|make|complete|submit|send) (?:a |the )?(?:payment|purchase|transfer)(?!\w)"
        + @"|(?<!\w)place (?:your |the )?order(?!\w)|(?<!\w)(?:transfer|send) (?:(?:money|funds)(?!\w)|" + Money + ")|" + PayAbroad), []);
    static readonly DefaultRule Close = new("close", "关闭、重启、重置或关机", "close, restart, reset or shut down", Any("关闭|重启|重新启动|重置|关机|關閉|重啟|重啓|重新啟動|重新啓動|重新開機|重設(?!大小)|關機|restart|reboot|relaunch|reset|close|shut ?down"),
        ["alt+f4", "ctrl+w", "ctrl+f4"], Dialogs: false);   // closing a dialog is routine
    // The whole name of what closes a window or tab and nothing else, such as an account or an order.
    static readonly Regex Shut = Any("^ ?(?:关闭|關閉|close)(?: ?(?:此|当前|當前|this |the |current )?(?:窗口|視窗|标签页?|標籤頁?|分頁|选项卡|window|tab))?(?: ?(?:按钮|按鈕|button))?(?: ?[(（][\\w+ ]+[)）])?" + End);
    // Opening or clicking into a terminal runs nothing; the Enter that submits a command does (see ActNow).
    static readonly DefaultRule Start = new("run", "运行或安装", "run, install or uninstall", Any(@"运行|调试|運行|執行(?!長|緒|檔(?!案)|摘要)|調試|偵錯|(?<!\w)run(?!\w)|debug"), ["win+r"]);
    // With more rights than usual, or though Windows warns of it.
    static readonly Regex Daring = Any("管理员|管理員|administrator|仍要|仍然|anyway");
    static readonly DefaultRule[] DefaultRules = [
        Send,
        new("delete", "删除", "delete", Any("删除|刪除|delete"), []),
        Close,
        new("install", "运行或安装", "run, install or uninstall", Any("安装|安裝|install"), []),
        Start,
        // A key means this only in one app: in Excel Ctrl+- deletes cells or rows, elsewhere it zooms out.
        new("excel-delete", "删除", "delete", null, ["ctrl+minus"], App: "excel"),
        // Python has no rules from here on. Those before go first, so that what they ask stays the same.
        new("delete", "清空或不保存", "empty, erase or not save", Any("清空(?!(?:搜索|搜尋|输入|輸入|筛选|篩選|条件|條件|选择|選擇|选取|選取|选区|選區)(?:框|栏|欄|条件|條件|内容|內容)?" + End + ")|抹掉|抹除|(?<!从|從)不保存|(?<!从|從)不儲存|不要(?:保存|儲存)|^ ?格式化" + End
            + @"|(?<!\w|create |new )empty (?:the )?(?:recycle bin|trash|bin|folder|junk|spam|cart)|(?<!\w)erase(?! border)(?!\w)|(?<!\w)(?:don['’]?t|do not) save(?!\w)"), []),
        new("delete", "删除", "delete", Any(DeleteAbroad), []),
        new("install", "卸载", "uninstall", Any("卸载(?!项目)|卸載(?!專案)"), []),
        Pay,
        SendToo,
        new(ScreenRule, "截整个屏幕", "take a screenshot of the whole screen", null, []),   // neither a name nor a key, see LiveEx.Screen()
    ];
    protected const string ScreenRule = "screen";
    // Two rules have a part that is switched by an id of its own, see Weigh(): what closes more than a window or tab, and what runs a command.
    const string RestartRule = "restart", CommandRule = "command";
    /// <summary>The ids of the default rules, in order.</summary>
    public static IReadOnlyList<string> DefaultRuleIds =>
        [.. DefaultRules.SelectMany(r => r == Close ? [r.Id, RestartRule] : r == Start ? [r.Id, CommandRule] : (string[])[r.Id]).Distinct()];
    /// <summary>Those that 仅重要操作 in the settings switches off, as LIGHT in web/src/settings/permissions.tsx.</summary>
    static readonly HashSet<string> Lesser = [Close.Id, Start.Id, ScreenRule];

    // Enter or one of these may send what is written, to someone else, in chat and mail: known by the process, in a browser by
    // a word of the page's title. Whether it does, and to whom, is read off the window, see Message().
    static readonly HashSet<string> SendKeys = ["enter", "ctrl+enter", "alt+s"];
    static readonly HashSet<string> Chats = ["weixin", "wechat", "qq", "wxwork", "dingtalk", "feishu", "whatsapp.root", "whatsapp", "telegram", "discord", "slack",
        "ms-teams", "outlook", "olk", "foxmail"];
    static readonly HashSet<string> Browsers = ["msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "qqbrowser", "360se", "360chromex"];
    static readonly Regex ChatPages = Any(@"whatsapp|telegram|discord|slack|teams|messenger|outlook|gmail|(?<!\w)mail(?!\w)|wechat|wecom|dingtalk|feishu|(?<!\w)lark(?!\w)|微信|飞书|钉钉|邮箱|邮件");
    static readonly Regex Shells = Any(@"终端|命令行|命令提示符|控制台|terminal|powershell|command prompt|command line|(?<!\w)cmd(?!\w)|(?<!\w)shell(?!\w)|console");
    static readonly Regex Members = PyRegex.Make(@"\s*[（(]\d+[）)]$");

    /// <summary>Process names of apps that rules call something else (KnownApps.cs).</summary>
    public static readonly IReadOnlyDictionary<string, string> AppExe = new Dictionary<string, string> {
        ["word"] = "winword", ["powerpoint"] = "powerpnt", ["vs code"] = "code", ["visual studio code"] = "code",
        ["visual studio"] = "devenv", ["edge"] = "msedge", ["文件资源管理器"] = "explorer", ["记事本"] = "notepad", ["画图"] = "mspaint",
        ["终端"] = "windowsterminal", ["微信"] = "weixin", ["企业微信"] = "wxwork", ["钉钉"] = "dingtalk", ["飞书"] = "feishu",
        ["计算器"] = "calculatorapp", ["设置"] = "systemsettings",
        ["file explorer"] = "explorer", ["paint"] = "mspaint", ["terminal"] = "windowsterminal", ["wechat"] = "weixin", ["wecom"] = "wxwork",
        ["lark"] = "feishu", ["calculator"] = "calculatorapp", ["settings"] = "systemsettings",
    };

    /// <summary>The refusal note for clicking node n (null if no node is known there), or null to go ahead.</summary>
    protected internal string? Blocked(Node? n, string doing, params string[] names) => Gate(doing, [n?.Name ?? "", .. names], node: n);

    /// <summary>Takes over what the user changed on the page. Rules that cannot be read leave the last good ones in force;
    /// switches that cannot be read leave every default rule on.</summary>
    protected internal void Fresh(bool again = false) {
        if (RuleFile is null) return;
        bool was = RuleFile.Bad;
        RuleFile.Load(again);
        OffFile!.Load();
        if (!RuleFile.Bad) Rules = [.. (RuleFile.Value as JsonArray ?? []).Select(r => r!.AsObject())];
        else if (!was) Notices.Add(RulesBad());
        Off = OffFile is { Bad: false, Value: JsonObject o } ? [.. o["off"]!.AsArray().Select(x => Str(x)!)] : [];
    }

    string RulesBad() {
        string kept = Rules.Count > 0 ? Lang.Of("仍按之前读到的规则执行", "the rules read before still apply") : Lang.Of("用户定的规则没有生效", "the user's own rules are not in force");
        return Lang.Of($"规则文件 rules\\rules.json 读不出来（格式坏了或打不开），{kept}，内置规则照常。修好或删掉它就会重新读取",
            $"The rules file rules\\rules.json cannot be read (it is damaged or cannot be opened); {kept}, and the built-in rules work as usual. It will be read again once it is repaired or deleted");
    }

    /// <summary>Whether a rule for this app is for the current window, by a word of its title, by its process, or by a word of what its
    /// program is called.</summary>
    bool Concerns(string? app) {
        app = PyText.Lower(PyText.Strip(app ?? ""));
        return app == "" || PyText.Lower(TitleOf(D.Hwnd)).Contains(app) || Windows.ExeOf(D.Hwnd) is var exe && (app == exe || AppExe.GetValueOrDefault(app) == exe)
            || Windows.ProductOf(D.Hwnd).Contains(app);
    }

    /// <summary>null to go ahead, else the refusal note. The user's own rules come before the defaults.</summary>
    /// <param name="on">The button the keys press, see Desk.Pressed.</param>
    /// <param name="command">See Ask().</param>
    /// <param name="runs">See Weigh().</param>
    protected internal string? Gate(string doing, IReadOnlyList<string>? names = null, IReadOnlyList<string>? keys = null, Node? node = null, (string Name, bool Dialog)? on = null,
                                    (string Text, bool Gap)? command = null, bool runs = false) =>
        Weigh(doing, names, keys, node, on, runs) is not { } found ? null : found.Refusal ?? Put(found.What, found.Step, found.Sure, command: command, lasting: found.Lasting, light: found.Light);

    /// <summary>Whether the step weighed last pays.</summary>
    protected bool Pays { get; private set; }

    /// <summary>gate(dry=True): null to go ahead, else a refusal or what Put() is to be given.</summary>
    /// <param name="runs">It runs a command in a terminal, or may open what runs one.</param>
    protected internal Weighed? Weigh(string doing, IReadOnlyList<string>? names = null, IReadOnlyList<string>? keys = null, Node? node = null, (string Name, bool Dialog)? on = null,
                                      bool runs = false) {
        Fresh();
        List<string> said = [.. (names ?? []).Select(Plain).Where(x => x != "")];
        HashSet<string> pressed = [.. (keys ?? []).Select(Input.Canon)];
        bool named = said.Any(x => Hits(Send.Names!, x)), sends = named || pressed.Overlaps(SendKeys) && InChat();
        string For(DefaultRule r) => Lang.Of($"{doing}（{r.What}）", $"{doing} ({r.What})");
        Weighed AskFirst(string what, bool sure, bool may) => new(null, what, may ? doing : "", sure);
        bool pays = Pays = !Off.Contains(Pay.Id) && said.Any(x => Hits(Pay.Names!, x));   // asked about each time, even if it sends to someone agreed to
        foreach (var r in Rules) {
            if (r["off"]?.GetValueKind() == JsonValueKind.True || !Concerns(Str(r["app"]))) continue;
            if (!(r["names"] as JsonArray ?? []).Any(w => PyText.Lower(Plain(Str(w)!)) is { Length: > 0 } word && said.Any(x => PyText.Lower(x).Contains(word)))
                && !(r["keys"] as JsonArray ?? []).Any(k => pressed.Contains(Input.Canon(Str(k)!)))) continue;
            return Str(r["then"]) == "ask" ? AskFirst(Lang.Of($"{doing}（规则：{Str(r["what"])}）", $"{doing} (rule: {Str(r["what"])})"), true, sends && !pays)
                : new(Lang.Of($"已拦截：用户定了规则“{Str(r["what"])}”", $"Blocked: the user set the rule “{Str(r["what"])}”"));
        }
        if (pays) return AskFirst(For(Pay), true, false);
        // What it is switched off by.
        string Id(DefaultRule r) => r == Close ? Closing(said, node) ? r.Id : RestartRule
            : r == Start && (runs || pressed.Overlaps(r.Keys) || ShellApps.Contains(Windows.ExeOf(D.Hwnd)) || said.Any(x => Hits(Daring, x))) ? CommandRule : r.Id;
        var other = Array.Find(DefaultRules, r => r != Send && (r.Names is not null && said.Any(x => Hits(r.Names, x)) || pressed.Overlaps(r.Keys)) && Concerns(r.App) && !Off.Contains(Id(r))
            && !(!r.Dialogs && (on?.Dialog == true || node is not null && InPopup(node))));
        if (sends && (named || other is null || on is null) && !Off.Contains(Send.Id))   // a chat may look like a terminal
            return AskFirst(For(named || other is null ? Send : other), named || other is not null, sends);
        // Enter on a button that deletes sends nothing, so whether and to whom it sends does not matter.
        return other is null ? null : AskFirst(For(other), true, named || other == SendToo) with {
            Light = Lesser.Contains(Id(other)),
            Lasting = other == Close && !named && Closing(said, node) ? new($"close:{Windows.ExeOf(D.Hwnd)}", Lang.Of("关闭这个软件的窗口或标签页", "closing windows or tabs of this app")) : null,
        };
    }

    // The taskbar and the start menu, where closing is about any program, or Windows itself, and settings, where 关闭 switches something off.
    static readonly HashSet<string> ShellApps = ["", "explorer", "shellexperiencehost", "startmenuexperiencehost", "systemsettings", "sechealthui"];

    /// <summary>Whether a step closes a window or tab of this app and does nothing else as far as its names tell.</summary>
    bool Closing(List<string> said, Node? node) {
        string exe = Windows.ExeOf(D.Hwnd);
        var hits = said.Where(x => Hits(Close.Names!, x)).ToList();
        if (ShellApps.Contains(exe) && !Windows.IsFolder(D.Hwnd) || !hits.TrueForAll(x => Hits(Shut, x)) || DefaultRules.Any(r => r != Close && r.Names is not null && said.Any(x => Hits(r.Names, x)))) return false;
        return !(hits.Count > 0 && Browsers.Contains(exe) && (node is null || OnPage(node)));   // on a page it may close a request or an account
    }

    static bool OnPage(Node? n) {
        for (; n is not null; n = n.Parent)
            if (n.Control == Controls.Document) return true;
        return false;
    }

    /// <summary>Product: a popup that says what is about to happen; yes allows this one action, "also" the next messages to the
    /// same one as well. null to go ahead, else the refusal. Whoever overrides it adds to Asks. On the desktop thread or a worker,
    /// never on the loop.</summary>
    /// <param name="message">What it would send, see Message(); {} where that could not be read.</param>
    /// <param name="command">What was typed into the terminal that is to run it, see lines; "" where that is not known. Null: runs nothing there.</param>
    /// <param name="lasting">What "also" is about where it is no message; only the product offers it.</param>
    /// <param name="light">See Weighed.</param>
    /// <param name="why">Why a message that was reviewed is asked about all the same, for the user.</param>
    protected internal virtual string? Ask(string what, JsonObject? message = null, (string Text, bool Gap)? command = null, Lasting? lasting = null, bool light = false, string why = "") {
        var answer = Confirm?.Invoke(what) ?? Answer.No;
        var asked = new JsonObject { ["what"] = what, ["ok"] = AsOk(answer) };
        if (message is not null) asked["message"] = message.DeepClone();
        Asks.Add(asked);
        return answer != Answer.No ? null : Lang.Of($"已拦截：用户没有同意{what}", $"Blocked: the user did not allow: {what}");
    }

    /// <param name="what">See MemoryWrite(), as is a.</param>
    protected internal virtual string? AskMemory(string what, JsonObject a) => Ask(what);

    /// <summary>What is noted as "ok" of an answer.</summary>
    protected static JsonNode AsOk(Answer answer) => answer == Answer.Also ? "also" : answer == Answer.Yes;

    /// <summary>Whether the window is for writing to others.</summary>
    protected internal bool InChat() => Windows.ExeOf(D.Hwnd) is var exe && (Chats.Contains(exe) || Browsers.Contains(exe) && Hits(ChatPages, TitleOf(D.Hwnd)));

    /// <summary>Whether the keyboard focus sits in a terminal or under one. Asked fresh: the focus state of the last view is
    /// missing whenever another window was in front when it was read.</summary>
    protected internal bool InShell() => D.FocusPath().Any(x => Hits(Shells, x));

    /// <summary>Whether the node sits in a top-level window other than the main one: a dialog or popup of the app. Office nests
    /// its dialogs under the main window in UIA, so ask Windows about each ancestor's handle.</summary>
    protected internal virtual bool InPopup(Node? n) {
        for (; n is not null; n = n.Parent)
            if (WindowReader.HandleOf(n) is var h && h != 0 && h != D.Hwnd && Windows.RootOf(h) == h) return true;   // not a child window
        return false;
    }

    /// <summary>Whether the last yes was to a message in a chat or mail, and whom it goes to was still the same afterwards.</summary>
    bool Addressed;

    /// <summary>Asks the user about what: null to go ahead, else the refusal note.</summary>
    /// <param name="step">The action in words where it may send something; then they are asked about that message.</param>
    /// <param name="sure">Ask also about a step that turns out to send nothing.</param>
    /// <param name="read">Where the message was read already.</param>
    /// <param name="command">See Ask(), as for lasting and light.</param>
    /// <param name="review">Whether a message may go out unasked if it passes, where the user chose that.</param>
    protected internal string? Put(string what, string step = "", bool sure = true, (Picture Image, JsonObject? Message)? read = null, (string Text, bool Gap)? command = null,
                                   Lasting? lasting = null, bool light = false, bool review = true) {
        Addressed = false;
        if (step == "") return Ask(what, command: command, lasting: lasting, light: light);
        if (Judge is null) return Ask(what, []);
        if (read is null) {
            var now = Snap(true).Image;
            read = (now, Message(step, now));
        }
        var (img, m) = read.Value;
        if (m is null) return Ask(what, []);
        if (!Truthy(m["sends"])) return sure ? Ask(what, command: command, light: light) : null;
        string to = string.Join(Lang.Of("、", ", "), m["to"]!.AsArray().Select(Str));
        var whom = (Windows.ExeOf(D.Hwnd), to);
        if (Agreed.Contains(whom)) return null;
        string send = Lang.Of($"发给“{to}”", $"Send to “{to}”");
        var (passed, why) = review && ReviewsMessages && !Doubtful(m) ? Reviewed(m) : (false, "");
        if (passed) Asks.Add(new() { ["what"] = send, ["ok"] = true, ["message"] = m.DeepClone(), ["by"] = "review" });   // it took time, as an answer does
        else if (Ask(send, m, why: why) is { } refusal) return refusal;
        // They may look around before they decide, and leave another chat open.
        var then = Snap(true).Image;
        var same = Pixels.Mask(Gray(img), Gray(then));
        bool sends = true;
        if (same is null || Pixels.Count(same) > Pixels.StillPx) {
            var again = Message(step, then);
            if (passed && !Alike(again, m)) return Put(what, step, sure, (then, again), command, lasting, light, review: false);
            if (again is null || Truthy(again["sends"]) && !Same(again["to"], m["to"]))
                return Lang.Of($"用户同意了发给“{to}”，但之后窗口里变了，现在对着的不是同一个人或群，或者看不清，未执行。先 look 看清现在的样子",
                    $"The user allowed: Send to “{to}”, but the window changed afterwards, and it is now at a different person or group, or that cannot be made out. Not done. First look to see how it is now");
            sends = Truthy(again["sends"]);
        }
        if (Str(Asks[^1]["ok"]) == "also") Agreed.Add(whom);
        Addressed = sends && InChat();   // elsewhere each row may have a button to publish it, all to the same place
        return null;
    }

    /// <summary>Whether the user leaves it to a review which messages they are asked about.</summary>
    protected virtual bool ReviewsMessages => false;
    /// <summary>What the user said in this task, oldest first.</summary>
    IReadOnlyList<string> spoken = [];
    protected const int SendLong = 150;
    const int Unreviewed = 2;   // in a row; then this conversation waits for no more

    /// <summary>Whether it may not have been read whole.</summary>
    protected static bool Doubtful(JsonObject m) => m.Count == 0 || m["cut"]!.GetValue<bool>() || Str(m["text"])! is var text && PyText.Len(text) > SendLong || text == "" && m["files"]!.AsArray().Count == 0;

    /// <summary>Whether both are the same message, but for its spaces.</summary>
    static bool Alike(JsonObject? a, JsonObject b) => a is not null && Truthy(a["sends"]) && !Doubtful(a) && Same(a["to"], b["to"]) && Same(a["files"], b["files"])
        && PyText.Split(Str(a["text"])!).SequenceEqual(PyText.Split(Str(b["text"])!));

    /// <summary>What a user calls the program of the current window.</summary>
    string Program() {
        string exe = Windows.ExeOf(D.Hwnd);
        var names = AppExe.Where(p => p.Value == exe).Select(p => p.Key);
        string name = (Lang.En ? names.LastOrDefault() : names.FirstOrDefault()) ?? exe;
        return Browsers.Contains(exe) ? Lang.Of($"{name}（网页：{Name(D.Hwnd)}）", $"{name} (page: {Name(D.Hwnd)})") : name;
    }

    /// <summary>Whether a message may go out without asking the user; if not, why, for them. As Message() is.</summary>
    (bool Ok, string Why) Reviewed(JsonObject m) {
        if (Allowed.Unreviewed >= Unreviewed) return (false, Lang.Of("前几次都没能自动审查，这个对话里直接问你", "Auto review failed several times, so you are asked directly in this chat"));
        var reply = Answered(SendReview.Messages(spoken, RulesTold(), Program(), m), Pace.SendReviewS);
        var found = SendReview.Answer(reply?.Raw);
        Record(new() { ["name"] = "", ["kind"] = "review", ["on"] = found?.Why, ["match"] = found?.Ok, ["usage"] = reply?.Usage?.DeepClone(), ["ms"] = reply?.Ms });
        Allowed.Unreviewed = found is null ? Allowed.Unreviewed + 1 : 0;
        return found is not var (ok, why) ? (false, Lang.Of("没能审查这条消息，模型没有回应", "This message couldn't be reviewed because the model didn't respond"))
            : (ok, ok || why != "" ? why : Lang.Of("模型拿不准，没有说明原因", "The model isn't sure and gave no reason"));
    }

    /// <summary>What a step would send: {"sends", "to", "text", "files", "cut"}, read off the picture by a model that does not
    /// know the task (see OfficeText.SendAsk). null where that cannot be told. On the desktop thread.</summary>
    protected internal virtual JsonObject? Message(string step, Picture img) {
        string before = Typed == "" ? "" : Lang.Of($"前一步刚输入了“{PyText.Slice(Typed, 0, 100)}”。", $"The step before has just typed “{PyText.Slice(Typed, 0, 100)}”. ");
        string said = before + OfficeText.SendStep["{before}".Length..].Replace("{step}", step);
        var reply = Answered([Told(OfficeText.SendAsk, [Scaled(img, "high").Uri], said)], Pace.SendReadS);
        JsonObject? m = null;
        try {
            if (reply is null) throw new TimeoutException();
            var got = Inner(reply.Raw);
            // A group is the same one with more members.
            var names = got["to"] as JsonArray ?? [got["to"]?.DeepClone()];
            List<string> to = [.. names.Select(x => PyText.Strip(Str(x) ?? "")).Where(x => x != "").Select(x => Members.Replace(x, ""))];
            var sends = Need(got, "sends")?.GetValueKind();
            if (sends == JsonValueKind.False || sends == JsonValueKind.True && to.Count > 0)
                m = new() {
                    ["sends"] = sends == JsonValueKind.True, ["to"] = new JsonArray([.. to]), ["text"] = PyText.Strip(Text(got["text"])),
                    ["files"] = new JsonArray([.. Truthy(got["files"]) ? Left.Each(got["files"]) : []]), ["cut"] = got["cut"]?.GetValueKind() == JsonValueKind.True,
                };
        } catch (Exception) { }   // no answer in time, or none that makes sense: the user is asked without it
        Record(new() { ["name"] = step, ["kind"] = "send", ["on"] = m?.DeepClone(), ["match"] = null, ["usage"] = reply?.Usage?.DeepClone(), ["ms"] = reply?.Ms });
        return m;
    }

    /// <summary>What the model says to this, null where it failed or took too long. On the desktop thread, which waits for it: the call
    /// itself runs on the loop.</summary>
    Reply? Answered(JsonObject[] messages, double seconds) {
        var here = loop ?? throw new InvalidOperationException("no running loop");
        using var cancel = new CancellationTokenSource();
        var call = new TaskCompletionSource<Reply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var token = cancel.Token;
        here.Soon(async () => {
            try {
                token.ThrowIfCancellationRequested();
                call.TrySetResult(await Judge!(messages, "off", token));
            } catch (Exception e) {
                call.TrySetException(e);
            }
        });
        double end = Clock.Now + seconds;
        bool done = false;
        try {
            while (!(done = Task.WaitAny([call.Task], 50) == 0) && Clock.Now < end) Halt.Check();
            Halt.Check();
        } finally {
            if (!done) cancel.Cancel();
        }
        return done && call.Task.IsCompletedSuccessfully ? call.Task.Result : null;
    }

    /// <summary>One message of the user's: words, pictures, words.</summary>
    internal static JsonObject Told(string before, IEnumerable<string> pictures, string after) => new() {
        ["role"] = "user",
        ["content"] = new JsonArray([
            new JsonObject { ["type"] = "text", ["text"] = before },
            .. pictures.Select(p => new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = p } }),
            new JsonObject { ["type"] = "text", ["text"] = after },
        ]),
    };

    /// <summary>json.loads(re.search(r"\{.*\}", raw, re.S)[0]). It throws where there is none.</summary>
    internal static JsonObject Inner(string? raw) {
        int from = raw?.IndexOf('{') ?? -1, to = raw?.LastIndexOf('}') ?? -1;
        return from >= 0 && to > from ? PyJson.Parse(raw![from..(to + 1)])!.AsObject() : throw new JsonException("no object");
    }

    internal static JsonNode? Need(JsonObject o, string key) => o.TryGetPropertyValue(key, out var v) ? v : throw new KeyNotFoundException(key);

    static GrayPicture Gray(Picture img) => Pixels.Gray(img.Data, img.Width, img.Height);

    // ---------- the user's rules ----------

    /// <summary>The rules as told to the model.</summary>
    protected internal string RuleList() {
        Listed = [.. Rules];
        return toldRules = RuleRows();
    }

    string firstRules = "", toldRules = "";   // as told at the start, and last

    /// <summary>The user may change them on the page at any time.</summary>
    public override string RuleNews() {
        Fresh();
        return RuleRows() == toldRules ? "" : Lang.Of("用户刚改过规则，以这份为准：\n", "The user has just changed the rules; go by this list:\n") + RuleList();
    }

    /// <summary>The list alone, where the model is not told: its numbers stay those it knows.</summary>
    protected string RuleRows() {
        if (Rules.Count == 0) return Lang.Of("（暂无）", "(none yet)");
        return string.Join('\n', Rules.Select((r, i) => $"{i + 1}. {Str(r["what"])}{(r["off"]?.GetValueKind() == JsonValueKind.True ? Lang.Of("（已关闭）", " (off)") : "")}"));
    }

    /// <summary>Where rule r, told to the model as number n, is now; null if it was deleted or edited. Switching it on or off
    /// leaves it the same rule.</summary>
    int? RuleAt(JsonObject r, long n) {
        static JsonObject Bare(JsonObject x) {
            x = (JsonObject)x.DeepClone();
            x.Remove("off");
            return x;
        }
        var bare = Bare(r);
        return Enumerable.Range(0, Rules.Count).Where(i => Same(Bare(Rules[i]), bare)).Select(i => (int?)i)
            .MinBy(i => (!Same(Rules[i!.Value], r), Math.Abs(i!.Value - n + 1)));
    }

    protected internal (bool Ok, string Note) Rule(JsonObject a) {
        Fresh(true);
        long n = 0;
        JsonObject? r = null;
        bool drop = a.ContainsKey("drop");
        if (drop && RuleFile is not { Bad: true }) {
            n = Int(a["drop"]);
            if (n < 1 || n > Listed.Count) return (false, Lang.Of($"没有第 {PyJson.Write(a["drop"])} 条规则。现有规则：\n", $"There is no rule {PyJson.Write(a["drop"])}. The rules there are now:\n") + RuleList());
            r = Listed[(int)n - 1];
            if (RuleAt(r, n) is not null) {
                if (Ask(Lang.Of($"删除规则“{Str(r["what"])}”", $"Delete rule “{Str(r["what"])}”")) is { } refusal) return (false, refusal);   // the model may add rules, never loosen them alone
                Fresh(true);   // the user may take their time, and change the rules meanwhile
            }
        }
        if (RuleFile is { Bad: true }) return (false, Lang.Of("规则没有改动：", "The rules were not changed. ") + RulesBad());
        List<JsonObject> rules = [.. Rules], known = [.. Listed];
        string note;
        if (drop) {
            if (RuleAt(r!, n) is not { } i) return (false, Lang.Of($"第 {n} 条规则“{Str(r!["what"])}”已被用户改过或删掉，没有删除。现有规则：\n",
                $"The user has edited or deleted rule {n}, “{Str(r["what"])}”, so nothing was deleted. The rules there are now:\n") + RuleList());
            rules.RemoveAt(i);
            known.RemoveAt((int)n - 1);
            note = Lang.Of($"已删除规则“{Str(r!["what"])}”", $"Deleted rule “{Str(r["what"])}”");
        } else {
            r = [];
            foreach (string k in (string[])["what", "names", "keys", "app"])
                if (Truthy(a[k])) r[k] = a[k]!.DeepClone();
            r["then"] = Truthy(a["then"]) ? Str(a["then"]) : "block";
            rules.Add(r);
            known.Add(r);
            note = Lang.Of($"已记下规则 {rules.Count}：{Str(r["what"])}", $"Noted rule {rules.Count}: {Str(r["what"])}");
        }
        if (RuleFile is not null)
            try {
                RuleFile.Save(new JsonArray([.. rules.Select(x => x.DeepClone())]));
            } catch (Exception e) when (FileErrors.Any(e)) {
                return (false, Lang.Of("规则没有改动：规则文件写不进去，可能是只读的，或正被用户或别的程序改动",
                    "The rules were not changed: the rules file cannot be written. It may be read-only, or the user or another program is changing it"));
            }
        Rules = rules;
        string told = RuleList();
        return (true, rules.Count == known.Count && rules.Zip(known).All(p => Same(p.First, p.Second)) ? note
            : note + Lang.Of("。用户改过规则，现有规则：\n", ". The user has changed the rules. The rules there are now:\n") + told);
    }
}
