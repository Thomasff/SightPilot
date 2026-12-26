using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>What the host words: the tests of test_host.py that need no host. Those of drafts.py are in DraftsTest.</summary>
[TestClass] public class HostTextTest : HostPlay {
    [TestMethod] public void TheKeysAsTheUserHasSetThem() {
        foreach (var (hotkey, hold, wanted) in ((JsonObject, JsonObject, string[])[])[
            (Obj(("kind", "double"), ("key", "Ctrl")), Obj(("kind", "key")), ["唤出键是双击 Ctrl，", "说话键是右 Ctrl，也可以双击 Ctrl、第二下按住，"]),
            (Obj(("kind", "combo"), ("keys", "Ctrl+Alt+Space")), Obj(("kind", "key")), ["说话键是右 Ctrl，双击 Esc"]),
            (Obj(("kind", "combo"), ("keys", "Ctrl+Alt+Space")), Obj(("kind", "combo"), ("keys", "Alt+T")), ["唤出键是 Ctrl+Alt+Space，", "说话键是 Alt+T，"]),
            (Obj(("kind", "double"), ("key", "Shift")), Obj(("kind", "off")), ["唤出键是双击 Shift，", "说话键没有设，"])]) {
            string told = HostText.Keys(Obj(("hotkey", hotkey), ("hold", hold)));
            foreach (string x in wanted) Has(x, told);
        }
        Assert.AreEqual("", HostText.Keys(Obj(("hotkey", Obj(("kind", "double"), ("key", "Ctrl"))))));
    }

    [TestMethod] public void TheModelsInUse() {
        JsonObject main = Obj(("name", "deepseek-flash"), ("url", "https://a.example"), ("key", "sk-1")), quick = Obj(("name", "qwen4"), ("key", "sk-2"));
        Assert.AreEqual("SightPilot 现在用的模型：主模型是 deepseek-flash，没有设快速模型。", HostText.Models(Obj(("model", main.DeepClone()), ("quick", null))));
        Assert.AreEqual("SightPilot 现在用的模型：主模型是 deepseek-flash，快速模型是 qwen4。", HostText.Models(Obj(("model", main), ("quick", quick))));
        Assert.AreEqual("", HostText.Models(Obj(("model", null))));
    }

    [TestMethod] public void WhatIsInUseIsToldWithTheSkills() {
        string told = "";
        desk.Make = ui => {
            told = ui.Skills();
            return new Ex(ui);
        };
        Play(new(DONE), [At(0, SAY)], setup: Obj(("model", Obj(("name", "deepseek-flash"), ("key", "sk-1")))));
        Has("主模型是 deepseek-flash", told);
        Lacks("sk-1", told);
    }

    [TestMethod] public void WordsThatOnlySayToStop() {
        foreach (string words in (string[])["停", "停！", "停止", "停吧", "先停", "先停止", "先停一下", "停下", "停下来", "快停", "停，停，停"])
            Assert.IsTrue(HostText.SaysStop(words), words);
        foreach (string words in (string[])["", "别停", "不要停", "不停", "停车", "停止播放", "暂停", "停了", "停不下来", "输入停止", "停在第三行", "先", "吧", "等一下", "同意"])
            Assert.IsFalse(HostText.SaysStop(words), words);
    }

    [TestMethod] public void WhatIsWantedIsNamed() {
        foreach (var (title, act, name) in ((string, JsonNode, string)[])[
            ("预算.xlsx - Excel", Click("A"), "Excel"), ("新标签页 - 个人 - Microsoft Edge", new JsonArray(Click("A")), "Microsoft Edge"),
            ("计算器", Click("A"), "计算器"), ("a", Do("use", ("window", "购物清单")), "购物清单"), ("a", Do("open", ("app", "微信")), "微信")])
            Assert.AreEqual(name, HostText.Wanted(act, title));
    }

    [TestMethod] public void Wording() {
        foreach (var (a, text) in ((JsonObject, string)[])[
            (Do("click_at", ("name", "红色"), ("img", 1), ("x", 1), ("y", 2)), "点击“红色”"),
            (Do("type", ("text", new string('字', 40))), "输入“" + new string('字', 30) + "…”"), (Do("read", ("path", @"D:\a\b.txt")), "读取 b.txt"),
            (Do("wait", ("until", "text"), ("text", new JsonArray("完成", "失败"))), "等“完成、失败”出现"), (Do("wait", ("until", "password")), "等你输完密码"),
            (Do("look", ("screen", true)), "截整个屏幕"), (Do("settings", ("page", "模型 API")), "打开“模型 API”页"), (Do("new"), "new")])
            Assert.AreEqual(text, HostText.Wording(a));
        foreach (var (a, app, text) in ((JsonObject, string, string)[])[
            (Do("wait", ("until", "change")), "", "等画面变化"), (Do("wait", ("until", "change")), "Excel", "等 Excel 画面变化"),
            (Do("wait", ("until", "change"), ("img", 1), ("box", new JsonArray(1, 2, 3, 4))), "Excel", "等 Excel 里选定的区域变化")])
            Assert.AreEqual(text, HostText.Wording(a, app));
    }

    [TestMethod] public void GuidesAreToldWithTheWindows() {   // that they reach the executor: RealDesktopTest
        using var home = new TempFolder();
        foreach (var (name, about) in ((string, string)[])[("sheets", "metadata:\n  apps: excel\n"), ("xlsx", "")])
            home.Put($"skills/{name}/SKILL.md", $"---\nname: {name}\ndescription: 说明\n{about}---\n做法\n");
        Loop.Run(() => {
            var h = new Host(_ => { }, new Desk(), (_, _) => null, x => new StillMic(x));
            h.Handle(Msg("setup", ("home", home.At("memory"))));
            var ui = new Ui(h, new());
            Has("- sheets：说明", ui.Skills());   // which the window of a website may need too
            Lacks("xlsx", ui.Skills());   // that is for the background, and there is none
            Same([KeyValuePair.Create("sheets", "【操作引导 sheets】\n做法")], ui.Guides("excel", ""));
            h.Parser.Close();
            return Task.CompletedTask;
        });
    }

    [TestMethod] public void LinksToFilesAlone() =>   // the last line of test_files_are_links_only_where_they_can_be_clicked
        Assert.AreEqual("[网页](https://a.example/b) [1] (E:/a)", HostText.Plain("[网页](https://a.example/b) [1] (E:/a)"));
}
