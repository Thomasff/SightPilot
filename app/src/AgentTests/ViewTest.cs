using System.Text.Json.Nodes;
using SightPilot.Agent.Desktop;

namespace SightPilot.AgentTests;

[TestClass]
public class ViewTest {
    internal static Node Make(string name, Node? parent = null, string type = "按钮", string? value = null, string[]? states = null, int control = 0,
        (string, int?, int?)? doc = null) {
        var n = new Node {
            Element = null!, Name = name, Type = type, Control = control, Value = value, Parent = parent, Depth = parent is null ? 0 : parent.Depth + 1,
            Rect = default, HasText = false, Doc = doc,
        };
        n.States.AddRange(states ?? []);
        return n;
    }

    [TestMethod] public void GridRowsShareALineAndEmptyCellsHide() {
        var grid = Make("网格", type: "数据网格");
        Node Cell(string name, string? value, params string[] states) => Make(name, grid, "项", value, states, View.Cell);
        string text = View.Render([grid, Cell("A1", "姓名", "已选"), Cell("B1", "部门"), Cell("C1", null), Cell("A2", "张伟")]);
        StringAssert.Contains(text, "单元格行 1: A1=\"姓名\"[已选] | B1=\"部门\"");
        Assert.IsFalse(text.Contains("C1"));
        StringAssert.Contains(text, "单元格行 2: A2=\"张伟\"");
    }

    [TestMethod] public void UnnamedContainersFlatten() {
        var top = Make("开始", type: "组");
        var pane = Make("", top, "窗格");
        var b = Make("加粗", pane, states: ["关"]);
        Assert.AreEqual("- 组 \"开始\"\n  - 按钮 \"加粗\" [关]", View.Render([top, pane, b]));
    }

    [TestMethod] public void InnerOfSameNamedPairWins() {
        var box = Make("名称框", type: "组合框");
        var edit = Make("名称框", box, "编辑");
        Assert.AreSame(edit, View.Find([box, edit], "名称框").Node);
    }

    [TestMethod] public void WindowsLineBreakIsOne() =>
        StringAssert.Contains(View.Render([Make("内容", type: "编辑", value: "牛奶\r\n鸡蛋\r\n\r\n面包")]), "= 牛奶⏎鸡蛋⏎⏎面包");

    [TestMethod] public void NthCountsInsideInOrTheWholeView() {
        var dlg = Make("排序", type: "对话框");
        var head = Make("排序依据", dlg, "标头项");
        var row = Make("排序字段", dlg, "列表项");
        Node a = Make("排序依据", row, "组合框"), b = Make("排序依据", row, "组合框", "单元格值");
        Node[] nodes = [dlg, head, row, a, b];
        var (n, why) = View.Find(nodes, "排序依据", "排序字段");
        Assert.IsNull(n);
        StringAssert.Contains(why, "nth=2 组合框 = 单元格值");
        foreach (var (within, nth) in ((string?, int)[])[(null, 3), ("排序字段", 2), ("排序", 3)])
            Assert.AreSame(b, View.Find(nodes, "排序依据", within, nth).Node);
        Assert.IsNull(View.Find(nodes, "排序依据", nth: 4).Node);
    }

    [TestMethod] public void NthBesideIn() {
        Node undo = Make("撤消", type: "SplitButton"), fill = Make("填充颜色", type: "SplitButton");
        Node a = Make("更多选项", undo, "菜单项", states: ["不可用"]), b = Make("更多选项", fill, "菜单项");
        Node[] nodes = [undo, a, fill, b];
        Assert.AreSame(b, View.Find(nodes, "更多选项", "填充颜色", 1).Node);
        var (hit, why) = View.Find(nodes, "更多选项", "填充颜色", 2);
        Assert.IsNull(hit);
        StringAssert.Contains(why, "“填充颜色”里只有 1 个");
        Assert.AreSame(a, View.Find(nodes, "更多选项", nth: 1).Node);
    }

    [TestMethod] public void FieldWinsOverItsLabel() {
        var dlg = Make("替换", type: "对话框");
        var label = Make("查找内容", dlg, "文本", control: View.Label);
        var box = Make("查找内容", dlg, "组合框");
        Assert.AreSame(box, View.Find([dlg, label, box], "查找内容").Node);
    }

    [TestMethod] public void AmbiguousNamesAskForIn() {
        Node a = Make("字体", type: "组"), b = Make("段落", type: "组");
        Node x = Make("打开", a), y = Make("打开", b);
        Node[] nodes = [a, x, b, y];
        var (hit, why) = View.Find(nodes, "打开");
        Assert.IsNull(hit);
        StringAssert.Contains(why, "in");
        Assert.AreSame(y, View.Find(nodes, "打开", "段落").Node);
    }

    [TestMethod] public void WrongInSaysWhereTheNameIs() {
        var group = Make("编辑器组", type: "组");
        var tab = Make("a.json", group, "选项卡项目");
        var (hit, why) = View.Find([group, tab], "a.json", "编辑区");
        Assert.IsNull(hit);
        StringAssert.Contains(why, "选项卡项目，在 编辑器组 里");
        Assert.IsFalse(why!.Contains("不在当前界面上"));
    }

    [TestMethod] public void MissingAndDisabled() {
        Node on = Make("粘贴"), off = Make("粘贴", states: ["不可用"]);
        Assert.AreSame(on, View.Find([on, off], "粘贴").Node);
        Assert.IsNull(View.Find([on], "剪切").Node);
    }

    [TestMethod] public void FocusedTextShowsLinesCaretAndSelection() {
        var ed = Make("config.json", type: "editor", states: ["焦点"], doc: ("{\n  \"port\": 8080,\n}\n", 12, 16));
        Assert.AreEqual("- editor \"config.json\" [焦点]\n  1| {\n  2|   \"port\": 【8080】,\n  3| }", View.Render([ed]));
        CollectionAssert.AreEqual((string[])["1| ▌已回款：86%", "2| 待回款：14%"], View.DocLines(("•已回款：86%\r•待回款：14%\r", 0, 0)));
        CollectionAssert.AreEqual((string[])["（空）"], View.DocLines(("", null, null)));
        StringAssert.Contains(View.DocLines((string.Join('\n', Enumerable.Range(0, 100)), null, null))[^1], "共 100 行");
    }

    /// <summary>The nodes of a question, and those a window shows in their order: the others are only the parent of some.</summary>
    internal static (List<Node> All, List<Node> Listed) Nodes(JsonNode question) {
        List<Node> all = [];
        foreach (var r in question["nodes"]!.AsArray()) {
            static string S(JsonNode? o) => o!.GetValue<string>();
            (string, int?, int?)? doc = r!["doc"] is JsonArray d ? (S(d[0]), d[1]?.GetValue<int>(), d[2]?.GetValue<int>()) : null;
            var n = Make(S(r["name"]), r["up"] is { } up ? all[up.GetValue<int>()] : null, S(r["type"]), r["value"]?.GetValue<string>(),
                [.. (r["states"] as JsonArray ?? []).Select(S)], r["control"]?.GetValue<int>() ?? 0, doc);
            all.Add(n);
        }
        return (all, question["order"] is JsonArray order ? [.. order.Select(i => all[i!.GetValue<int>()])] : all);
    }

    [TestMethod] public void AsInPython() => Golden.Check("view", q => {
        var (all, nodes) = Nodes(q!);
        var found = q!["find"]!.AsArray().Select(f => {
            var (n, why) = View.Find(nodes, f![0]!.GetValue<string>(), f[1]?.GetValue<string>(), f[2]?.GetValue<int>());
            return (JsonNode)new JsonArray(n is null ? null : all.IndexOf(n), why);
        });
        return new JsonArray(View.Render(nodes), new JsonArray([.. found]));
    });
}
