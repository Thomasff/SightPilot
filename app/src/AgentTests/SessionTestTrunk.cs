using System.Text.Json.Nodes;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>A small picture as the executor hands it over.</summary>
static class SmallPicture {
    public static string Uri { get; } = "data:image/png;base64," + Convert.ToBase64String([0x89, .. "PNG\r\n"u8, 0x1a, (byte)'\n', .. new byte[8], 0, 0, 0, 32, 0, 0, 0, 32]);

    public static JsonArray With(string text) => new(new JsonObject { ["type"] = "text", ["text"] = text },
        new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = Uri } });
}

/// <summary>Old views fold into numbered notes all at once; the latest view of each window and recent messages stay. Past the soft limit
/// a fold must pay for itself; past the hard limit it must free a real share.</summary>
[TestClass]
public sealed class SessionTestFolding : SessionTests {
    public SessionTestFolding() => (Pace.SoftTokens, Pace.HardTokens, Pace.Recent, Pace.CharsPerToken) = (100, 1000, 2, 1);   // 1 char a token

    (Session, FakeEx) Filled(int size, params string[] windows) {
        var ex = new FakeEx(Time);
        var s = Still(ex, views: "full");   // appended views never fold
        for (int i = 0; i < windows.Length; i++) {
            string w = windows[i];
            ex.Window = () => w;
            s.Add("user", $"第{i}步\n当前界面：{s.Screen(w + string.Concat(Enumerable.Repeat(i.ToString(), size)))}");
        }
        return (s, ex);
    }

    static string Many(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    [TestMethod]
    public void Keeps_latest_of_each_window_and_recent_messages() {
        Pace.MissOverHit = 1;   // misses cost no more than hits: any fold with steps left pays
        var (s, _) = Filled(60, "甲", "乙", "甲", "甲", "甲");
        s.Plan = 5;
        s.Compact(false);   // past the soft limit, but not at a slow call
        NotLogged("folded", s);
        s.Compact(true);
        var texts = s.Trunk.Skip(1).Select(Content).ToList();
        Assert.AreEqual("第0步\n当前界面：（界面 1，甲，已折叠）", texts[0]);
        Assert.AreEqual("第2步\n当前界面：（界面 3，甲，已折叠）", texts[2]);
        StringAssert.EndsWith(texts[1], "界面 2\n乙" + Many("1", 60));   // the only view of 乙
        StringAssert.EndsWith(texts[3], Many("3", 60));   // the last two messages
        StringAssert.EndsWith(texts[4], Many("4", 60));
        s.Compact(true);   // nothing left to fold: no second edit
        Assert.AreEqual(1, Times("folded", s));
    }

    [TestMethod]
    public void Soft_fold_only_when_it_pays() {
        var (s, _) = Filled(60, "甲", "甲", "甲", "甲", "甲");
        (s.Plan, s.Step) = (4, 4);   // plan done: no calls left to save on
        s.Compact(true);
        Same("false", Of(s, "weighed").Select(e => Json(e["fold"])));
        s.Step = 0;   // 6 calls left: 6*R against 2*49*S, S being everything kept after the first edit
        s.Compact(true);
        NotLogged("folded", s);
        Pace.MissOverHit = 1.5;   // misses nearly as cheap as hits
        s.Compact(true);
        Assert.AreEqual(1, Times("folded", s));
    }

    [TestMethod]
    public void Hard_limit_ignores_price_but_needs_a_real_gain() {
        var (s, _) = Filled(300, "甲", "甲", "甲", "甲", "甲", "甲");
        Pace.HardTokens = 1500;
        s.Compact(false);   // 1806 held, 4 views (1204) may go: a quarter of the soft limit is 25
        var last = s.Log[^1];
        Assert.AreEqual("folded", (string)last["kind"]!);
        Assert.IsTrue((bool)last["hard"]!);
        Assert.AreEqual("4", Json(last["views"]));
    }

    [TestMethod]
    public void Hard_limit_with_too_little_to_fold_is_logged_once() {
        var (s, ex) = Filled(600, "甲", "乙", "丙");   // each view is the latest of its window
        Pace.HardTokens = 1000;
        ex.Window = () => "甲";
        s.Add("user", "x\n当前界面：" + s.Screen("甲" + Many("x", 10)));   // now view 1 may go, but only 601 of 1813
        Pace.SoftTokens = 4000;   // a hard fold must free 1000
        s.Compact(false);
        s.Compact(false);
        NotLogged("folded", s);
        Assert.AreEqual(1, Times("over_hard", s));
    }

    [TestMethod]
    public void Too_many_pictures_fold_whatever_the_length() {
        var (s, _) = Filled(1, "甲");
        Pace.PictureCount = 3;
        for (int i = 0; i < 4; i++) {   // four small pictures: far under the token limits, over the count
            s.Pictured(SmallPicture.Uri);
            s.Add("user", SmallPicture.With($"图{i}"));
        }
        s.Compact(false);
        Assert.AreEqual("folded", (string)s.Log[^1]["kind"]!);
        Assert.AreEqual("2", Json(s.Log[^1]["pictures"]));   // the last two messages stay
    }
}

/// <summary>The old part of a long trunk gives way to a summary written in the background.</summary>
[TestClass]
public sealed class SessionTestSummingUp : SessionTests {
    public SessionTestSummingUp() => (Pace.SumKeep, Pace.SumRetry) = (2, 500);

    /// <summary>On top of the system message.</summary>
    void Limits(int soft, int hard) {
        double size = Still(new FakeEx(Time)).Size();
        (Pace.SumTokens, Pace.SumHard) = ((int)Math.Ceiling(size) + soft, (int)Math.Ceiling(size) + hard);
    }

    Session Made(AskModel model, FakeEx? ex = null) => New("改标题", ex ?? new FakeEx(Time), model, new() { IdleS = 0.05 });
    Session Made(FakeEx? ex = null) => Still(ex ?? new FakeEx(Time), "改标题");

    static void Fill(Session s, int n, int size = 2000) {
        for (int i = 0; i < n; i++) {
            s.Add("assistant", Json(Click($"旧{i}")));
            s.Add("user", $"已执行{i}" + new string('长', size));
        }
    }

    static bool Sums(IReadOnlyList<JsonObject> messages) => Content(messages[^1]).StartsWith("【总结】");

    [TestMethod]
    public void A_model_that_takes_less_is_summed_up_for_earlier() {
        var s = Made();
        Assert.AreEqual((60000, 70000), s.Sums());
        s.Room = 64000;
        Assert.AreEqual((32000, 38400), s.Sums());
        s.Room = 1_000_000;
        Assert.AreEqual((60000, 70000), s.Sums());
    }

    sealed class ToldEx(FakeTime time) : FakeEx(time) {
        public override OrderedDictionary<string, string> Recalled { get; } = new() { ["excel"] = "", ["powerpnt"] = "PPT 的记忆", ["code"] = "刚说的记忆" };
        public override OrderedDictionary<string, string> Guided { get; } = new() { ["shapes"] = "摆图形的做法" };
        public int Times;
        public override string Lost() => "先重新读流程";
        public override void Compacted() => Times++;
    }

    [TestMethod]
    public void Splice_keeps_what_must_stay_word_for_word() {
        var ex = new ToldEx(Time) { Window = () => "甲" };
        var s = Made(ex);
        string tree = string.Join('\n', Enumerable.Range(0, 20).Select(i => $"行{i}"));
        void Look() {
            s.Pictured(SmallPicture.Uri);
            s.Add("user", SmallPicture.With("看图"));
        }
        s.Add("user", "开头\n" + s.Screen(tree));
        s.Said.Add(new(s.Trunk[^1], "「改标题」"));
        s.Add("assistant", Slow(Click("a")));
        s.Planned = new(s.Trunk[^1], Slow(Click("a")));
        ex.Window = () => "乙";
        s.Add("user", s.Screen("乙的界面"));
        ex.Window = () => "甲";
        Look();
        Look();
        Fill(s, 10);
        s.Add("user", s.Screen(tree.Replace("行5", "行五")));
        int n = s.Trunk.Count;
        s.Add("user", "刚说的记忆 " + s.Screen(tree.Replace("行5", "行5五")));
        var system = s.Trunk[0];
        Assert.IsTrue(s.Splice("做过的事", n));
        Assert.AreEqual(5, s.Trunk.Count);   // system, summary, the last two before it, one since
        Assert.AreSame(system, s.Trunk[0]);
        Assert.AreEqual(1, ex.Times);
        string text = Content(s.Trunk[1]);
        Has("先重新读流程", text);
        foreach (string part in (string[])["PPT 的记忆", "摆图形的做法", "「改标题」", "做过的事", "\"intent\": \"目标\"", "界面 1（“甲”，最近几步之前）\n" + tree, "附图是图 2"]) Has(part, text);
        HasNot("刚说的记忆", text);
        HasNot("乙的界面", text);
        CollectionAssert.AreEqual(new[] { 1 }, ex.Folded);
        Assert.AreEqual(2, s.Trunk[1]["content"]!.AsArray().Count);
        Has("界面 3：界面 1 按下面改动", Content(s.Trunk[3]));   // what it builds on is still there
        ex.Window = () => "乙";
        Assert.AreEqual("界面 5\n乙的界面", s.Screen("乙的界面"));   // gone from the trunk: in full again

        Fill(s, 10);   // and once more: the summary before goes, the user's words do not
        Assert.IsTrue(s.Splice("合成一份", s.Trunk.Count));
        text = Json(s.Trunk[1]["content"]);
        Has("「改标题」", text);
        Has("PPT 的记忆", text);
        HasNot("做过的事", text);
    }

    [TestMethod]
    public void A_summary_leaves_what_only_the_program_can_tell() {
        Pace.Clock = () => "现在是 2026-12-25 周五 00:10。";
        string[] past = ["用户：先建一个 销售-备份.xlsx"];
        var s = Still(new FakeEx(Time) { Going = "后台命令 r1（转换）：还在跑" }, "也写上", past: past);
        s.Add("user", Replies.PastText(past) + "用户：「也写上」\n" + s.Screen("界面"));
        s.Said.Add(new(s.Trunk[^1], "「也写上」"));
        Fill(s, 10);
        foreach (string text in (string[])["做过的事", "合成一份"]) {   // the second time from the summary before
            Assert.IsTrue(s.Splice(text, s.Trunk.Count));
            string head = Content(s.Trunk[1]);
            foreach (string part in (string[])["销售-备份.xlsx", "后台命令 r1（转换）", "现在是 2026-12-25 周五 00:10。"])
                Assert.AreEqual(2, head.Split(part).Length, part);
            Assert.IsTrue(head.IndexOf("销售-备份.xlsx", StringComparison.Ordinal) < head.IndexOf("「也写上」", StringComparison.Ordinal));
            Fill(s, 10);
        }
    }

    [TestMethod]
    public void A_summary_does_not_tell_twice_what_is_still_there() {
        string[] past = ["用户：先建一个 销售-备份.xlsx"];
        var s = Still(new FakeEx(Time), "也写上", past: past);
        s.Add("user", Replies.PastText(past) + "用户：「也写上」");
        Fill(s, 1);
        (Pace.SumKeep, Pace.SumGain) = (3, 9);
        Assert.IsTrue(s.Splice("短", s.Trunk.Count));
        Assert.AreEqual(2, All(s.Trunk).Split("销售-备份.xlsx").Length);
    }

    [TestMethod]
    public void A_splice_that_frees_little_is_not_made() {
        var s = Made();
        Fill(s, 1);
        var trunk = s.Trunk.Select(x => Json(x)).ToList();
        Assert.IsFalse(s.Splice("短", s.Trunk.Count));
        CollectionAssert.AreEqual(trunk, s.Trunk.Select(x => Json(x)).ToList());
    }

    [TestMethod]
    public void The_task_goes_on_meanwhile_and_words_said_then_stay() {
        Limits(3000, 6000);
        var ex = new FakeEx(Time);
        var script = new Queue<string>([Slow(Click("a")), Json(Click("b")), Json(Click("c")), Slow(Click("d")), Over]);
        var sums = new List<string>();
        var steps = new List<string>();
        AskModel model = async (messages, think, _, cancel) => {
            if (Sums(messages)) {
                sums.Add(think);
                await Time.Sleep(1.2);
                return new("前面做了很多");
            }
            steps.Add(All(messages));
            await Time.Sleep(0.2);
            cancel.ThrowIfCancellationRequested();   // or an abandoned call would take the next reply
            return new(script.Dequeue());
        };
        var s = Made(model, ex);
        Fill(s, 10);
        Run(s, (0.9, "标题改成乙"));
        Assert.AreEqual("a", ex.Done[0]);
        Assert.IsTrue(steps.Count >= 3);
        Same("off", sums);
        var k = Kinds(s);
        Assert.IsTrue(k.Contains("summarizing") && k.IndexOf("summarizing") < k.IndexOf("acted"));
        Assert.IsTrue(k.IndexOf("acted") < k.IndexOf("summarized"));   // it did not wait for the summary
        Has("前面做了很多", steps[^1]);
        Has("标题改成乙", steps[^1]);
        HasNot("已执行3长", steps[^1]);
    }

    [TestMethod]
    public void The_slow_layer_goes_on_from_a_summary() {
        Limits(3000, 6000);
        var ex = new FakeEx(Time);
        var script = new Queue<string>([Slow(Click("a")), Slow(Click("b")), Json(Click("c")), Json(Click("d")), Over]);
        var layers = new List<string>();
        var s = Made(async (messages, _, _, _) => {
            await Time.Sleep(0.2);
            if (Sums(messages)) return new("前面做了很多");
            layers.Add(Content(messages[^1])[..4] + (All(messages).Contains("前面做了很多") ? "+" : ""));
            return new(script.Count > 0 ? script.Dequeue() : Over);
        }, ex);
        Fill(s, 10);
        Run(s);
        int at = layers.FindIndex(x => x.EndsWith('+'));
        Assert.AreEqual("【慢层】+", layers[at]);
        Assert.AreEqual(1, at);   // the step after a slow one, which the fast layer would do
        Assert.AreEqual("【快层】+", layers[at + 1]);   // once only
        CollectionAssert.AreEqual(new[] { "a", "b", "c", "d" }, ex.Done.Take(4).ToList());
        Assert.AreEqual(Kinds(s).Count(k => k == "reply"), s.Calls);
    }

    [TestMethod]
    public void The_record_is_summed_up_along_with_the_task() {
        Limits(3000, 6000);
        string[] before = ["用户：很早的事"];
        var s = New("做事", new FakeEx(Time), (messages, _, _, _) => Task.FromResult(new Reply(Sums(messages) ? "前面做了很多" : Over)),
            new() { Past = before, SumPast = _ => Task.FromResult<IReadOnlyList<string>>(["更短的记录"]) });
        s.Add("user", Replies.PastText(before, true) + "用户：「做事」");
        Fill(s, 10);
        Time.Run(async () => {
            s.Tidy();
            await s.Summary!.Value.Task;
            Assert.IsTrue(s.Tidy());
            return true;
        });
        Has("更短的记录", Content(s.Trunk[1]));
        HasNot("很早的事", Content(s.Trunk[1]));
    }

    [TestMethod]
    public void A_failed_summary_leaves_all_and_waits_for_more() {
        Limits(1000, 2000);
        foreach (var bad in (Reply[])[new(""), new("断", "length"), new("", "http-503")])
            Time.Run(async () => {
                var s = Made((_, _, _, _) => Task.FromResult(bad));
                Fill(s, 3);
                var before = s.Trunk.Select(x => Json(x)).ToList();
                s.Tidy();
                await s.Summary!.Value.Task;
                s.Tidy();
                CollectionAssert.AreEqual(before, s.Trunk.Select(x => Json(x)).ToList());
                Same("summarizing no_summary", Kinds(s));   // not again at once
                Fill(s, 1);
                s.Tidy();
                Assert.AreEqual("summarizing", Kinds(s)[^1]);
                await s.Summary!.Value.Task;
                return true;
            });
    }

    [TestMethod]
    public void Asked_now_and_then_and_begun_when_a_stage_is_over() {
        Limits(100, 1_000_000);
        Pace.RemindEvery = 3;
        var s = Made();
        Assert.AreEqual("", s.Remind());
        Fill(s, 3);
        Same("True False False True False False True", Enumerable.Range(0, 7).Select(_ => (s.Remind() != "").ToString()));

        var tails = new List<string>();
        var replies = new Queue<string>([Slow(Obj("""{"do":"click","target":"a","compact":true}""")), Over]);
        s = Made((messages, _, _, _) => {
            tails.Add(Content(messages[^1]));
            return Task.FromResult(new Reply(Sums(messages) ? "总结" : replies.Dequeue()));
        });
        Fill(s, 3);
        Run(s);
        Has("\"compact\":true", tails[0]);
        Logged("summarizing", s);
        Same(Json(Click("a")), Of(s, "act").Select(e => Json(e["act"])));   // not part of the action
    }

    [TestMethod]
    public void A_stage_over_in_a_short_task_changes_nothing() {
        var s = Made();
        s.StageOver = true;
        s.Tidy();
        Assert.IsNull(s.Summary);
    }

    [TestMethod]
    public void Words_not_meant_for_us_are_not_kept() {
        var m = Model((Slow(Click("a")), 0), (Json(Click("b")), 0.3), ("""{"ignored":true,"act":null}""", 0), (Over, 0));
        var s = New("改标题", new FakeEx(Time), m, new() { IdleS = 0.05 });
        Drive(s, (0.6, () => s.Say("吃饭了吗", true)));
        Logged("ignored", s);
        Same("「改标题」", s.Said.Select(x => x.Text));
    }
}

/// <summary>How views are written down.</summary>
[TestClass]
public sealed class SessionTestViews : SessionTests {
    readonly FakeEx ex;
    readonly Session s;
    readonly string tree = string.Join('\n', Enumerable.Range(0, 40).Select(i => $"第{i}行内容"));

    public SessionTestViews() {
        ex = new(Time) { Window = () => "甲" };
        s = Still(ex);
    }

    string Change(int i) => s.Screen(tree.Replace("第0行", $"改{i}行"));

    static string Head(string block) => block.Split('\n')[0];

    [TestMethod]
    public void View_changed_without_an_action_is_written_down() {
        var ex = new FakeEx(Time);
        var m = Model((Slow(Click("甲")), 0), ("""{"do":"report","why":"界面对不上"}""", 0), (Slow(null, plan: []), 0));
        var s = New(ex, (messages, think, sink, cancel) => {
            if (m.Requests.Count == 1) ex.Done.Add("用户改的");   // while the fast layer thinks, the user changes something by hand
            return m.Ask(messages, think, sink, cancel);
        });
        Run(s);
        Assert.AreEqual(1, Times("moved", s));
        Assert.AreEqual("（上次之后你没有动作，界面变了）\n当前界面：界面 3\n界面 2", Content(m.Requests[^1][^2]));
        Assert.AreEqual(2, Content(m.Requests[1][^2]).Split("当前界面：界面 2\n界面 1").Length);   // after the click: no note
    }

    [TestMethod]
    public void Changes_against_the_same_window() {
        string tree = string.Join('\n', Enumerable.Range(0, 20).Select(i => $"行{i}")), other = tree.Replace("行5", "行五");
        Assert.AreEqual("界面 1\n" + tree, s.Screen(tree));
        Assert.AreEqual("界面 2：界面 1 按下面改动（- 去掉，+ 加上）\n- 行5\n+ 行五", s.Screen(other));
        ex.Window = () => "乙";
        Assert.AreEqual("界面 3\n别的窗口", s.Screen("别的窗口"));   // first view of 乙: in full
        ex.Window = () => "甲";
        Assert.AreEqual("界面 4：与界面 2 相同", s.Screen(other));
        Assert.AreEqual("界面 5\n全换了", s.Screen("全换了"));   // the changes would be longer than the view
    }

    [TestMethod]
    public void Numbers_that_only_moved_are_no_changes() {
        static string Page(params string[] lines) => "- 文档 \"甲\" [焦点]\n" + string.Join('\n', lines.Select((x, i) => $"  {i + 1}| {x}"));
        string[] text = [.. Enumerable.Range(0, 30).Select(i => $"第 {i} 句")];
        s.Screen(Page(text));
        Assert.AreEqual("界面 2：界面 1 按下面改动（- 去掉，+ 加上）\n+   1| 新的\n（其余带行号的行只是行号变了，文字没变）", s.Screen(Page(["新的", .. text])));
        Assert.AreEqual("界面 3：界面 2 按下面改动（- 去掉，+ 加上）\n-   1| 新的\n-   4| 第 2 句\n+   3| 改了\n（其余带行号的行只是行号变了，文字没变）",
            s.Screen(Page([.. text.Take(2), "改了", .. text.Skip(3)])));
        Assert.AreEqual("界面 4：界面 3 按下面改动（- 去掉，+ 加上）\n-   3| 改了\n+   3| 第 2 句", s.Screen(Page(text)));   // no number moved
    }

    [TestMethod]
    public void Full_again_after_many_changes() {
        s.Screen(tree);
        var heads = Enumerable.Range(1, 11).Select(i => Head(Change(i))).ToList();
        Assert.IsTrue(heads.Take(10).All(h => h.Contains("按下面改动")));
        Assert.AreEqual("界面 12", heads[10]);   // the allowance is used up
    }

    [TestMethod]
    public void Full_again_when_changes_add_up_to_the_view() {
        string brief = string.Join('\n', Enumerable.Range(0, 12).Select(i => $"行{i}"));   // each change is about a fifth of the view
        s.Screen(brief);
        var heads = Enumerable.Range(0, 6).Select(i => Head(s.Screen(brief.Replace("行1\n", $"改{i}行\n")))).ToList();
        Assert.AreEqual("界面 6", heads[4]);   // four changes of ~11 characters on a 45-character view
        Has("按下面改动", heads[5]);
    }

    [TestMethod]
    public void A_new_page_is_written_in_full() {
        s.Screen(tree);
        string page = string.Join('\n', tree.Split('\n').Take(15).Concat(Enumerable.Range(0, 25).Select(i => $"新{i}")));   // shorter changes, few lines kept
        Assert.AreEqual("界面 2\n" + page, s.Screen(page));
    }

    [TestMethod]
    public void Coming_back_after_long_other_work() {
        const double gap = 20000 * 2.3;
        s.Screen(tree);
        ex.Window = () => "乙";
        s.Screen("别处");
        s.Add("user", new string('x', (int)(gap * 0.8)));   // under the gap: changes still do
        ex.Window = () => "甲";
        Has("按下面改动", Change(1));
        for (int i = 2; i < 7; i++) Change(i);   // half the allowance used: the gap halves
        ex.Window = () => "乙";
        s.Screen("别处又变");
        s.Add("user", new string('x', (int)(gap * 0.6)));
        ex.Window = () => "甲";
        Assert.AreEqual("界面 10", Head(Change(7)));
    }

    [TestMethod]
    public void View_action_writes_the_view_in_full() {
        var m = Model((Slow(Obj("""{"do":"view"}""")), 0), (Over, 0));
        var s = New(ex, m);
        Run(s);
        Assert.AreEqual("已执行 {\"do\": \"view\"}\n当前界面：界面 2\n界面 0", Content(m.Requests[1][^2]));
        Assert.AreEqual(0, s.Actions);
    }
}
