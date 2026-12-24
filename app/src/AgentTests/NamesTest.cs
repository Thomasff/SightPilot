using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Voice;

namespace SightPilot.AgentTests;

[TestClass]
public class NamesTest {
    readonly Node window = ViewTest.Make("*销售.xlsx - Excel", type: "窗口", value: "", control: 50032);

    List<Node> Nodes(params IEnumerable<(string Name, string Type, int Control, string Value)> rows) =>
        [window, .. rows.Select(r => ViewTest.Make(r.Name, window, r.Type, r.Value, control: r.Control))];

    static IEnumerable<(string, string, int, string)> Buttons(int n, string name) => Enumerable.Range(0, n).Select(i => (name + i, "按钮", 50000, ""));

    static void Same(IEnumerable<string> wanted, IEnumerable<string> got) => CollectionAssert.AreEqual(wanted.ToList(), got.ToList(), string.Join('|', got));

    [TestMethod] public void ButtonsFirstThenWhatChanges() =>
        Same(["保存", "查找", "销售.xlsx", "Excel", "Sheet2", "王珞珈", "A1", "C1", "D1"], Names.Choose(Nodes(
            ("A1", "", 50029, "姓名"), ("B1", "", 50029, ""), ("C1", "", 50029, "x"), ("D1", "", 50029, "x"), ("E1", "", 50029, "x"),
            ("Ribbon", "窗格", 50033, ""), ("就绪", "文本", 50020, ""), ("王珞珈", "列表项", 50007, ""), ("Sheet2", "工作表标签", 0, ""),
            ("保存(S)", "按钮", 50000, ""), ("查找...", "按钮", 50000, ""), ("Sheet2", "按钮", 50000, ""), (new string('长', 21), "按钮", 50000, ""))));

    [TestMethod] public void ContentIsNotCrowdedOut() {
        var got = Names.Choose(Nodes([.. Buttons(50, "按钮"), ("报告", "列表项", 50007, ""), ("A1", "", 50029, "x")]));
        Assert.AreEqual(32, got.Count);
        Assert.AreEqual("按钮0", got[0]);
        Same(["销售.xlsx", "Excel", "报告", "A1"], got[^4..]);
        var people = Enumerable.Range(0, 20).Select(i => ("王珞珈" + (i == 0 ? "" : (char)(0x4e00 + i)), "列表项", 50007, ""));
        CollectionAssert.Contains(Names.Choose(Nodes([("Save", "按钮", 50000, ""), ("Save", "按钮", 50000, ""), .. Buttons(50, "Button "), .. people])), "王珞珈");
    }

    [TestMethod] public void TheUsersWordsComeFirstAndLeaveRoom() {
        var words = new JsonObject {
            ["*"] = new JsonArray("周会"), ["weixin"] = new JsonArray([.. Enumerable.Range(0, 30).Select(i => (JsonNode)$"联系人{i}")]), ["excel"] = new JsonArray("老报表"),
        };
        List<string> during = Names.Written(words, "weixin", true), idle = Names.Written(words, "excel", false);
        Assert.AreEqual(20, during.Count);
        Same(["周会", "联系人0"], during[..2]);
        Assert.AreEqual(32, idle.Count);
        Same(["周会", "老报表", "联系人0"], idle[..3]);
        var got = Names.Choose(Nodes([.. Buttons(50, "按钮"), ("周会", "列表项", 50007, "")]), during);
        Same(during, got[..20]);
        Assert.AreEqual(32, got.Count);
        Same(["销售.xlsx", "Excel"], got[^2..]);
    }

    [TestMethod] public void NothingOfTheStatusBar() {
        var bar = ViewTest.Make("", window, "状态栏", "", control: 50017);
        var button = ViewTest.Make("缩放 104%", bar, "按钮", "", control: 50000);
        Same(["销售.xlsx", "Excel"], Names.Choose([window, bar, button]));
    }

    [TestMethod] public void Fit() => Same(["a b", "x", "z"], Names.Fit(["a,b", "x", "x", "", new string('y', 300), "z"]));

    [TestMethod] public void AsInPython() => Golden.Check("names", q => {
        static JsonNode All(List<string> names) => new JsonArray([.. names.Select(n => (JsonNode)n)]);
        static List<string> Texts(JsonNode? list) => [.. list!.AsArray().Select(x => x!.GetValue<string>())];
        var own = Names.Written(q!["words"]!.AsObject(), q["app"]!.GetValue<string>(), q["task"]!.GetValue<bool>());
        var nodes = ViewTest.Nodes(q).Listed;
        return new JsonArray(All(own), All(Names.Choose(nodes, own)), All(Names.Choose(nodes, Texts(q["fit"]))), All(Names.Fit(Texts(q["fit"]))));
    });
}
