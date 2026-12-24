"""Offline checks for view.py with fake nodes. Run: .lab/env/office/Scripts/python.exe -m unittest experiments/desktop/test_view.py"""
import sys
from pathlib import Path
import types
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import desk  # noqa: E402
import view  # noqa: E402


def node(name, parent=None, type_="按钮", value=None, states=(), ctype=0):
    n = desk.Node()
    n.el, n.name, n.type, n.ctype, n.value, n.states = None, name, type_, ctype, value, list(states)
    n.rect, n.parent, n.depth = (0, 0, 1, 1), parent, (parent.depth+1 if parent else 0)
    return n


class ViewTest(unittest.TestCase):
    def test_grid_rows_share_a_line_and_empty_cells_hide(self):
        grid = node("网格", type_="数据网格")
        cells = [node("A1", grid, "项", "姓名", ["已选"], desk.CELL), node("B1", grid, "项", "部门", (), desk.CELL),
                 node("C1", grid, "项", None, (), desk.CELL), node("A2", grid, "项", "张伟", (), desk.CELL)]
        text = view.render([grid, *cells])
        self.assertIn('单元格行 1: A1="姓名"[已选] | B1="部门"', text)
        self.assertNotIn("C1", text)
        self.assertIn('单元格行 2: A2="张伟"', text)

    def test_unnamed_containers_flatten(self):
        top = node("开始", type_="组")
        pane = node("", top, "窗格")
        b = node("加粗", pane, states=["关"])
        self.assertEqual(view.render([top, pane, b]), '- 组 "开始"\n  - 按钮 "加粗" [关]')

    def test_inner_of_same_named_pair_wins(self):
        box = node("名称框", type_="组合框")
        edit = node("名称框", box, "编辑")
        self.assertIs(view.find([box, edit], "名称框")[0], edit)

    def test_windows_line_break_is_one(self):
        self.assertIn("= 牛奶⏎鸡蛋⏎⏎面包", view.render([node("内容", type_="编辑", value="牛奶\r\n鸡蛋\r\n\r\n面包")]))

    def test_nth_counts_inside_in_or_the_whole_view(self):
        dlg = node("排序", type_="对话框")
        head = node("排序依据", dlg, "标头项")
        row = node("排序字段", dlg, "列表项")
        a, b = node("排序依据", row, "组合框"), node("排序依据", row, "组合框", "单元格值")
        nodes = [dlg, head, row, a, b]
        n, why = view.find(nodes, "排序依据", "排序字段")
        self.assertIsNone(n)
        self.assertIn("nth=2 组合框 = 单元格值", why)
        for within, nth in ((None, 3), ("排序字段", 2), ("排序", 3)):
            self.assertIs(view.find(nodes, "排序依据", within, nth=nth)[0], b)
        self.assertIsNone(view.find(nodes, "排序依据", nth=4)[0])

    def test_nth_beside_in(self):
        undo, fill = node("撤消", type_="SplitButton"), node("填充颜色", type_="SplitButton")
        a, b = node("更多选项", undo, "菜单项", states=["不可用"]), node("更多选项", fill, "菜单项")
        nodes = [undo, a, fill, b]
        self.assertIs(view.find(nodes, "更多选项", "填充颜色", nth=1)[0], b)
        hit, why = view.find(nodes, "更多选项", "填充颜色", nth=2)
        self.assertIsNone(hit)
        self.assertIn("“填充颜色”里只有 1 个", why)
        self.assertIs(view.find(nodes, "更多选项", nth=1)[0], a)

    def test_field_wins_over_its_label(self):
        dlg = node("替换", type_="对话框")
        label = node("查找内容", dlg, "文本", ctype=view.LABEL)
        box = node("查找内容", dlg, "组合框")
        self.assertIs(view.find([dlg, label, box], "查找内容")[0], box)

    def test_ambiguous_names_ask_for_in(self):
        a, b = node("字体", type_="组"), node("段落", type_="组")
        x, y = node("打开", a), node("打开", b)
        nodes = [a, x, b, y]
        hit, why = view.find(nodes, "打开")
        self.assertIsNone(hit)
        self.assertIn("in", why)
        self.assertIs(view.find(nodes, "打开", "段落")[0], y)

    def test_wrong_in_says_where_the_name_is(self):
        group = node("编辑器组", type_="组")
        tab = node("a.json", group, "选项卡项目")
        hit, why = view.find([group, tab], "a.json", "编辑区")
        self.assertIsNone(hit)
        self.assertIn("选项卡项目，在 编辑器组 里", why)
        self.assertNotIn("不在当前界面上", why)

    def test_missing_and_disabled(self):
        on, off = node("粘贴"), node("粘贴", states=["不可用"])
        self.assertIs(view.find([on, off], "粘贴")[0], on)
        self.assertIsNone(view.find([on], "剪切")[0])

    def test_focused_text_shows_lines_caret_and_selection(self):
        ed = node("config.json", type_="editor", states=["焦点"])
        ed.doc = ('{\n  "port": 8080,\n}\n', 12, 16)
        self.assertEqual(view.render([ed]), '- editor "config.json" [焦点]\n  1| {\n  2|   "port": 【8080】,\n  3| }')
        box = node("文本框", type_="文本框", value="•已回款：86%\r•待回款：14%")
        box.doc = ("•已回款：86%\r•待回款：14%\r", 0, 0)
        self.assertEqual(view.doc_lines(box.doc), ["1| ▌已回款：86%", "2| 待回款：14%"])
        self.assertEqual(view.doc_lines(("", None, None)), ["（空）"])
        many = "\n".join(str(i) for i in range(100))
        self.assertIn("共 100 行", view.doc_lines((many, None, None))[-1])


class El:
    """A control as UI Automation tells it."""
    def __init__(self, name, focus=False, top=0):
        self.name, self.focus = name, focus
        self.CachedBoundingRectangle = types.SimpleNamespace(left=0, top=top, right=9, bottom=top+9)

    def GetCachedPropertyValue(self, p):
        return {desk.P["name"]: self.name, desk.P["type"]: "编辑", desk.P["focus"]: self.focus}.get(p)

    def GetCachedChildren(self):
        return None


class BehindTest(unittest.TestCase):
    def test_a_window_behind_another_keeps_the_focus_it_had(self):
        """Windows tells of no focus there, but gives it back with the window: nothing has changed for the task."""
        d, els, saved = desk.Desk(), {}, (desk.foreground, desk.pid_of)
        d.hwnd, d.req = 1, None
        d.tops = lambda: list(els)
        d.uia = types.SimpleNamespace(ElementFromHandleBuildCache=lambda h, req: els[h])

        def states(front, a, b):
            desk.foreground = lambda: front
            els.update({1: El("甲", a), 2: El("乙", b, top=20)})
            return ["焦点" in n.states for n in d.read()]
        try:
            desk.pid_of = lambda h: h
            self.assertEqual(states(5, False, False), [False, False])
            self.assertEqual(states(1, False, True), [False, True])
            self.assertEqual(states(5, False, False), [False, True])
            self.assertEqual(states(1, True, False), [True, False])
            self.assertEqual(states(5, False, False), [True, False])
            self.assertEqual(states(1, False, False), [False, False])
        finally:
            desk.foreground, desk.pid_of = saved


if __name__ == "__main__":
    unittest.main()
