using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>The record of a conversation only grows, until it is summed up.</summary>
[TestClass]
public sealed class PastNotesTest : HostPlay {
    static JsonObject Entry(double at, string text) => Obj(("kind", "user"), ("text", text), ("at", at));
    static List<JsonObject> Entries(int n, int from = 1) => [.. Enumerable.Range(from, n).Select(i => Entry(i, $"第{i}句"))];
    /// <summary>With something done, too: only that is worth a summary.</summary>
    static List<JsonObject> Talk(int n) => [Step(0.2), .. Entries(n)];
    static string Of(PastNotes notes, List<JsonObject> items) => string.Join('\n', notes.Lines(items, 20000));
    /// <summary>However short it is.</summary>
    static bool Begun(PastNotes notes, List<JsonObject> items) => notes.Begin(items, 20000, 1_000_000);
    const string Said = "用户更早说过的话，原文，按先后（做到哪里看后面的总结）：\n";
    static void Starts(string start, string text) => StringAssert.StartsWith(text, start);

    [TestMethod]
    public void What_was_told_stays_where_it_came_up() {
        var notes = new PastNotes(null) { At = 2 };
        Assert.AreEqual("表格的记忆", notes.Tell("app:excel", "表格的记忆"));
        string one = Of(notes, Entries(2));
        Assert.AreEqual("用户：第1句\n用户：第2句\n表格的记忆", one);
        notes.At = 4;   // the next task starts in the same app, then goes to another
        Assert.AreEqual("", notes.Tell("app:excel", "表格的记忆"));
        Assert.AreEqual("聊天的记忆", notes.Tell("app:weixin", "聊天的记忆"));
        string two = Of(notes, Entries(5));
        Starts(one + "\n", two);
        Assert.AreEqual(one + "\n用户：第3句\n用户：第4句\n聊天的记忆\n用户：第5句", two);
    }

    [TestMethod]
    public void Only_what_is_new_in_memory_is_told() {
        var notes = new PastNotes(null);
        const string was = "软件：excel。它的记忆：\nM\\apps\\excel\\：\n- 甲.md：甲\n- 经验.md：一\n  - 二";
        notes.Tell("app:excel", was, true);
        Assert.AreEqual("新增的记忆：\nM\\apps\\excel\\：\n- 经验.md：一\n  - 三", notes.Tell("app:excel", was + "\n  - 三", true));
        Assert.AreEqual("", notes.Tell("app:excel", was + "\n  - 三", true));
        string less = was.Replace("- 甲.md：甲\n", "");
        Assert.AreEqual("有改动，以这份为准：\n" + less, notes.Tell("app:excel", less, true));
    }

    [TestMethod]
    public void A_summary_takes_the_place_of_all_but_the_last() {
        var notes = new PastNotes(null) { At = 0 };
        notes.Tell("app:excel", "记忆\n- 一", true);
        notes.At = 5;
        notes.Tell("app:excel", "记忆\n- 一\n- 二", true);
        var items = Talk(30);
        Assert.IsTrue(Begun(notes, items) && !Begun(notes, items) && notes.Sum("做过十件事", items));
        string text = Of(notes, items);
        Starts("记忆\n- 一\n- 二\n" + Said + "用户：第1句\n用户：第2句\n", text);
        Lacks("做了", text);
        Has("用户：第10句\n更早的事已换成总结：\n做过十件事\n用户：第11句\n", text);
        Starts(text + "\n用户：第31句", Of(notes, Talk(31)));
        // The clock was set back: nothing said since is lost.
        Has("用户：钟拨回去了", Of(notes, [.. items, Entry(3, "钟拨回去了")]));
    }

    [TestMethod]
    public void It_is_there_again_after_a_restart() {
        string folder = Path.Combine(Path.GetTempPath(), "sightpilot-past-" + Guid.NewGuid().ToString("N")), file = Path.Combine(folder, "past.json");
        try {
            var notes = PastNotes.Load(file);
            notes.At = 1;
            notes.Tell("app:excel", "记忆");
            var items = Talk(25);
            Assert.IsTrue(Begun(notes, items) && notes.Sum("总结", items));
            notes.At = 25;
            notes.Tell("guide:聊天", "做法");
            string text = Of(notes, Talk(26));
            var again = PastNotes.Load(file);
            Assert.AreEqual(text, Of(again, Talk(26)));
            Assert.AreEqual("", again.Tell("app:excel", "记忆"));
            File.WriteAllText(file, "{\"notes\": [1");   // broken: as if nothing had been told
            Assert.AreEqual("记忆", PastNotes.Load(file).Tell("app:excel", "记忆"));
        } finally {
            Directory.Delete(folder, true);
        }
    }

    static JsonObject Step(double at) => Obj(("kind", "reply"), ("text", $"做了{at}"), ("at", at));

    [TestMethod]
    public void The_users_last_words_stay_however_many_steps_followed() {
        List<JsonObject> items = [.. Talk(5), .. Enumerable.Range(6, 60).Select(i => Step(i))];
        var notes = new PastNotes(null);
        Assert.IsTrue(Begun(notes, items) && notes.Sum("总结", items));
        string text = Of(notes, items);
        Has("用户：第3句\n更早的事已换成总结：\n总结\n用户：第4句\n用户：第5句\n助手：做了6", text);
    }

    [TestMethod]
    public void It_is_not_summed_up_again_for_what_a_summary_cannot_shorten() {
        var notes = new PastNotes(null) { At = 0 };
        notes.Tell("app:excel", new string('记', 1000));
        List<JsonObject> items = [.. Enumerable.Range(1, 98).Select(i => Step(i)), .. Entries(2, 99)];
        Assert.IsFalse(notes.Begin(items, 5000));
        Assert.IsTrue(notes.Begin(items, 900));
        Assert.IsTrue(notes.Sum("总结", items));
        notes.Tell("app:excel", new string('记', 1000));   // used again
        List<JsonObject> more = [.. items, .. Enumerable.Range(101, 10).Select(i => Step(i))];
        Assert.IsFalse(notes.Begin(more, 600));   // long enough, but only with what has to stay
    }

    [TestMethod]
    public void An_app_not_used_since_the_last_summary_goes_and_is_told_whole_again() {
        var notes = new PastNotes(null) { At = 0 };
        notes.Tell("app:excel", "表格的记忆");
        notes.Tell("app:weixin", "聊天的记忆");
        var items = Talk(30);
        Assert.IsTrue(Begun(notes, items) && notes.Sum("一", items));
        Assert.AreEqual("", notes.Tell("app:excel", "表格的记忆"));
        items = [.. items, Step(30.5), .. Entries(30, 31)];
        Assert.IsTrue(Begun(notes, items) && notes.Sum("二", items));
        Lacks("聊天的记忆", Of(notes, items));
        Starts("表格的记忆\n", Of(notes, items));
        Assert.AreEqual("聊天的记忆", notes.Tell("app:weixin", "聊天的记忆"));
    }

    [TestMethod]
    public void Entries_that_could_not_be_summed_up_go_many_at_once_and_not_for_each_task() {
        var notes = new PastNotes(null) { At = 0 };
        notes.Tell("app:excel", "表格的记忆");
        List<JsonObject> all = [Entry(0.5, "以后都用红色"), .. Enumerable.Range(1, 1000).Select(i => Step(i))], items = [];
        string before = "";
        int anew = 0;
        foreach (var item in all) {
            items.Add(item);
            string now = string.Join('\n', notes.Lines(items, 1000));
            if (!now.StartsWith(before, StringComparison.Ordinal)) anew++;
            Assert.IsTrue(now.Length < 3000 + 100);
            Has("表格的记忆", now);
            Has("用户：以后都用红色", now);
            before = now;
        }
        Assert.IsTrue(anew is > 1 and < 10, $"{anew}");
    }

    [TestMethod]
    public void What_the_user_said_outlasts_several_summaries() {
        var notes = new PastNotes(null);
        List<JsonObject> items = [Entry(0.5, "以后都用红色")];
        for (int round = 0; round < 3; round++) {
            items.AddRange(Enumerable.Range(1, 40).Select(i => Step(items.Count + i)));
            items.Add(Entry(items.Count + 1, $"第{round}轮" + new string('长', 600)));
            items.Add(Entry(items.Count + 1, "好"));
            Assert.IsTrue(Begun(notes, items) && notes.Sum($"总结{round}", items));
        }
        string text = Of(notes, items);
        Starts(Said + "用户：以后都用红色\n用户：第0轮长", text);
        Has("长…（中间省略）…长", text);
        Has("长\n用户：好\n用户：第1轮", text);
        Has("总结2", text);
        Lacks("总结1", text);
        string later = Of(notes, [.. items, Entry(500, "再来"), .. Enumerable.Range(501, 50).Select(i => Step(i))]);
        Starts(text + "\n", later);   // cached
    }

    [TestMethod]
    public void The_oldest_words_go_only_when_a_summary_is_written() {
        var notes = new PastNotes(null);
        List<JsonObject> items = [.. Entries(400), .. Enumerable.Range(401, 40).Select(i => Step(i))];
        Assert.IsTrue(notes.Begin(items, 1000) && notes.Sum("总结", items));
        string text = string.Join('\n', notes.Lines(items, 1000));
        Starts(Said + "（更早的省略）\n用户：第", text);
        Lacks("用户：第300句", text);
        Has("用户：第398句\n更早的事已换成总结：", text);
        Starts(text + "\n", string.Join('\n', notes.Lines([.. items, .. Entries(30, 500)], 1000)));
    }

    [TestMethod]
    public void A_long_paste_pushes_nothing_out() {
        var notes = new PastNotes(null);
        List<JsonObject> items = [Entry(0.5, "以后都用红色"), .. Enumerable.Range(1, 200).Select(i => Step(i)), Entry(201, "看看这个" + new string('长', 70_000) + "改成表格"), Step(202)];
        string text = string.Join('\n', notes.Lines(items, 20000));
        Has("做了1\n", text);
        Has("看看这个长", text);
        Has("长改成表格\n助手：做了202", text);
        Assert.IsTrue(text.Length < 12_000);
    }

    [TestMethod]
    public void What_was_cut_for_length_is_summed_up_whatever_is_left() {
        var notes = new PastNotes(null);
        List<JsonObject> items = [.. Entries(2), .. Enumerable.Range(3, 500).Select(i => Step(i))];
        int n = Enumerable.Range(100, 400).First(n => string.Join('\n', notes.Lines([.. items.Take(n)], 1000)).Contains("（中间的省略）"));   // just cut
        List<JsonObject> some = [.. items.Take(n), .. Entries(2, 600)];
        Has("（中间的省略）", string.Join('\n', notes.Lines(some, 1000)));
        Lacks("总结", string.Join('\n', notes.Lines(some, 1000)));   // there is none
        Assert.IsTrue(notes.Begin(some, 1000));
        Has("做了3\n", string.Join('\n', notes.Lines(some, 1000, true)));
    }

    [TestMethod]
    public void One_thing_said_and_much_done_is_summed_up_too() {
        var notes = new PastNotes(null);
        List<JsonObject> items = [Entry(0.5, "以后都用红色"), .. Enumerable.Range(1, 300).Select(i => Step(i))];
        Assert.IsTrue(notes.Begin(items, 1000) && notes.Sum("总结", items));
        string text = string.Join('\n', notes.Lines(items, 1000));
        Starts(Said + "用户：以后都用红色\n更早的事已换成总结：\n总结\n助手：做了281\n", text);
    }

    [TestMethod]
    public void Words_that_stay_are_no_reason_to_sum_up_again() {
        var items = Entries(60);   // long enough for a part of it, but a summary would shorten nothing
        Assert.IsFalse(new PastNotes(null).Begin(items, 1000, 8));
        Assert.IsTrue(new PastNotes(null).Begin([.. Enumerable.Range(1, 60).Select(i => Step(i / 100.0)), .. items], 1000, 8));
    }

    [TestMethod]
    public void After_a_summary_too_what_is_cut_leaves_the_users_words() {
        string folder = Path.Combine(Path.GetTempPath(), "sightpilot-past-" + Guid.NewGuid().ToString("N")), file = Path.Combine(folder, "past.json");
        try {
            var notes = PastNotes.Load(file);
            var items = Talk(30);
            Assert.IsTrue(Begun(notes, items) && notes.Sum("总结", items));
            items = [.. items, .. Enumerable.Range(31, 400).Select(i => Step(i))];
            string text = string.Join('\n', notes.Lines(items, 1000));
            Starts("用户更早说过的话，原文，按先后（其中较晚的，后面的总结里可能没有）：\n用户：第1句\n", text);
            Has("用户：第30句\n更早的事已换成总结：\n总结\n（中间的省略）\n助手：做了", text);
            Assert.AreEqual(text, string.Join('\n', PastNotes.Load(file).Lines(items, 1000)));
            Assert.AreEqual(Said + "用户：第1句\n更早的事已换成总结：\n总结", string.Join('\n', notes.Lines([.. items.Take(2)], 1000)));   // the clock was set back: fewer than it covers
        } finally {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public void What_the_user_deleted_is_in_no_summary() {
        var notes = new PastNotes(null);
        var items = Talk(30);
        Assert.IsTrue(Begun(notes, items) && notes.Sum("总结", items));
        notes.Check(Talk(31));
        Has("总结", Of(notes, items));
        items.RemoveAt(3);
        notes.Check(items);
        Lacks("总结", Of(notes, items));
        Has("第1句", Of(notes, items));
        Assert.IsTrue(Begun(notes, items) && notes.Sum("总结", items));
        notes.Check([.. items[..^1], Entry(99, "后来说的")]);   // one that stayed word for word, but the summary may tell of it too
        Lacks("总结", Of(notes, items));
        Assert.IsTrue(Begun(notes, items));
        notes.Check(items[1..]);   // while it is written
        Assert.IsFalse(notes.Sum("总结", items));
    }

    [TestMethod]
    public void Nothing_is_written_of_a_deleted_conversation() {
        string folder = Path.Combine(Path.GetTempPath(), "sightpilot-past-" + Guid.NewGuid().ToString("N"));
        var notes = PastNotes.Load(Path.Combine(folder, "past.json"));
        var items = Talk(30);
        Assert.IsTrue(Begun(notes, items));
        notes.Forget();
        Assert.IsFalse(notes.Sum("总结", items));
        notes.Tell("app:excel", "记忆");
        Assert.IsFalse(Directory.Exists(folder));
    }

    [TestMethod]
    public void A_guide_switched_off_is_taken_back_once() {
        bool on = true;
        var notes = new PastNotes(null) { GuideOn = _ => on };
        notes.Tell("guide:聊天", "做法");
        Assert.AreEqual(0, notes.Dropped().Count);
        on = false;
        Same(["操作引导 聊天 已经关掉或删掉，不再照它做"], notes.Dropped());
        Assert.AreEqual(0, notes.Dropped().Count);
        on = true;
        Assert.AreEqual("做法", notes.Tell("guide:聊天", "做法"));
    }

    sealed class Knows : Ex {
        public Knows(IUi ui) : base(ui) => ui.Notes!.Tell("app:excel", "表格的记忆");
        public override string Here => "记忆在前面";
    }

    static string First(List<JsonObject> request) => (string)request[1]["content"]!;

    [TestMethod]
    public void The_next_task_starts_with_what_the_last_one_was_sent() {
        desk.Make = ui => new Knows(ui);
        Play(new Script(Slow(plan: NoPlan), Slow(plan: NoPlan)), [At(0, Say("第一件")), Once(() => model.Asked.Count > 0 && !host.Busy(), Say("第二件"), 0.1)]);
        string one = First(model.Asked[0]), two = First(model.Asked[^1]);
        string record = one.Split("\n（记录结束）")[0];
        Has("表格的记忆", record);
        Starts(record + "\n用户：第一件", two);
        Assert.AreEqual(2, two.Split("表格的记忆").Length);
        Assert.IsTrue(one.IndexOf("记忆在前面", StringComparison.Ordinal) > one.IndexOf("（记录结束）", StringComparison.Ordinal));
    }

    [TestMethod]
    public void A_long_record_is_summed_up_after_the_task() {
        pace.SumPast = 300;
        var items = new JsonArray([.. Entries(100).Select(x => (JsonNode)x)]);
        Play(new Script(Slow(plan: NoPlan), "以前的事", Slow(plan: NoPlan)), [
            At(0, Msg("conversation", ("id", "c1"), ("items", items))), At(0.01, Say("接着来")),
            Once(() => model.Asked.Count == 2, Say("再来"), 0.1)]);
        var sum = model.Asked[1];
        Starts("【总结】", (string)sum[^1]["content"]!);
        Starts(First(model.Asked[0]).Split("\n（记录结束）")[0], First(sum));   // cached
        string next = First(model.Asked[2]);
        Has("更早的事已换成总结：\n以前的事\n", next);
        Has("用户：第1句\n", First(sum));   // nothing is left out of what is summed up
        Has("用户：第100句", next);
        Lacks("用户：第5句", next);
    }

    [TestMethod]
    public void A_conversation_deleted_while_it_is_summed_up_leaves_nothing() {
        pace.SumPast = 300;
        using var folder = new TempFolder();
        string home = Path.Combine(folder.Path, "memory");
        Directory.CreateDirectory(home);
        var items = new JsonArray([.. Entries(100).Select(x => (JsonNode)x)]);
        Play(new Script(Slow(plan: NoPlan), ("以前的事", 0.5)), [
            At(0, Msg("conversation", ("id", "c1"), ("items", items))), At(0.01, Say("接着来")),
            Once(() => model.Asked.Count == 2, Msg("conversation", ("id", "c2"), ("items", new JsonArray())), 0.05),
            Once(() => model.Asked.Count == 2, Msg("job.close", ("request", "1"), ("conversation", "c1")), 0.15)], setup: Obj(("home", home)));
        Assert.AreEqual(2, model.Asked.Count);
        Assert.IsFalse(File.Exists(Path.Combine(folder.Path, "history", "c1", "past.json")));
    }

    [TestMethod]
    public void The_same_line_in_another_file_is_new() {
        var notes = new PastNotes(null);
        const string was = "软件：excel。它的记忆：\nM\\apps\\excel\\：\n- 甲.md：一\n  - 同一句\n- 乙.md：二";
        notes.Tell("app:excel", was, true);
        Assert.AreEqual("新增的记忆：\nM\\apps\\excel\\：\n- 乙.md：二\n  - 同一句", notes.Tell("app:excel", was + "\n  - 同一句", true));
    }

    [TestMethod]
    public void A_summary_brings_the_memory_as_it_is_then() {
        bool on = true;
        var notes = new PastNotes(null) { At = 0, GuideOn = _ => on, MemoryOf = app => $"{app} 现在的记忆" };
        notes.Tell("app:excel", "删掉了的记忆", true);
        notes.Tell("guide:表格", "关掉了的做法");
        on = false;
        var items = Talk(30);
        Assert.IsTrue(Begun(notes, items) && notes.Sum("总结", items));
        string text = Of(notes, items);
        Starts("excel 现在的记忆\n", text);
        Lacks("掉了的", text);
        Assert.AreEqual("", notes.Tell("app:excel", "excel 现在的记忆", true));
    }

    static JsonObject Changed(double at, string id, string state) => Obj(("kind", "result"), ("text", ""), ("at", at),
        ("files", new JsonArray(Obj(("id", id), ("path", $"{id}.txt"), ("op", "changed"), ("state", state)))));

    [TestMethod]
    public void What_the_user_takes_back_after_a_summary_is_told() {
        string folder = Path.Combine(Path.GetTempPath(), "sightpilot-past-" + Guid.NewGuid().ToString("N")), file = Path.Combine(folder, "past.json");
        try {
            var notes = PastNotes.Load(file);
            List<JsonObject> items = [Changed(0.5, "甲", "done"), .. Entries(30), Changed(31, "乙", "done")];
            var back = new Dictionary<string, JsonNode> { ["甲"] = Obj(("path", "甲.txt"), ("state", "restored")), ["乙"] = Obj(("path", "乙.txt"), ("state", "restored")) };
            Assert.IsTrue(Begun(notes, items));
            notes.Refiled(items, back);   // while it is written
            Assert.IsTrue(notes.Sum("改过甲", items));
            string text = Of(PastNotes.Load(file), items);
            Has("改过甲", text);
            Has("（用户撤回了对 甲.txt 的改动）", text);
            Lacks("撤回了对 乙", text);   // its entry says so
        } finally {
            Directory.Delete(folder, true);
        }
    }

    [TestMethod]
    public void It_is_summed_up_after_the_user_stopped_a_task_but_not_when_the_program_ends() {
        pace.SumPast = 300;
        foreach (bool ends in (bool[])[false, true]) {
            var items = new JsonArray([.. Entries(100).Select(x => (JsonNode)x)]);
            Play(new Script((Slow(plan: NoPlan), 5), "以前的事"), [
                At(0, Msg("conversation", ("id", "c1"), ("items", items))), At(0.01, Say("接着来")),
                Once(() => model.Asked.Count == 1, Msg("stop", ("quitting", ends)), 0.05)]);
            Assert.AreEqual(ends ? 1 : 2, model.Asked.Count);
        }
    }
}
