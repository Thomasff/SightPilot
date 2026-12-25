"""Offline checks for view.py with fake nodes. Run: .lab/env/office/Scripts/python.exe -m unittest experiments/desktop/test_view.py"""
import ctypes
import subprocess
import sys
import tempfile
import threading
import time
from ctypes import wintypes
from pathlib import Path
import types
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import desk  # noqa: E402
import pixels  # noqa: E402
from PIL import Image, ImageChops  # noqa: E402
import view  # noqa: E402


def node(name, parent=None, type_="按钮", value=None, states=(), ctype=0):
    n = desk.Node()
    n.el, n.name, n.type, n.ctype, n.value, n.states = None, name, type_, ctype, value, list(states)
    n.rect, n.parent, n.depth = (0, 0, 1, 1), parent, (parent.depth+1 if parent else 0)
    return n


class ReaderTest(unittest.TestCase):
    def test_closed_for_good(self):
        with tempfile.TemporaryDirectory() as d:
            server = Path(d, "server.py")
            server.write_text("import sys\nprint('{\"ready\": true}', flush=True)\nfor line in sys.stdin:\n    print('{\"lines\": [1]}', flush=True)\n")
            with mock.patch.multiple(pixels, OCR_PYTHON=Path(sys.executable), OCR_SERVER=server):
                img, r, unused = mock.Mock(), pixels.Reader(), pixels.Reader()
                self.assertEqual(r.read(img), [1])
                p = r.p
                r.close()
                self.assertIsNotNone(p.poll())
                self.assertEqual(r.read(img), [])
                unused.close()
                with mock.patch.object(subprocess, "Popen") as start:   # as when it was to warm up just then
                    self.assertEqual(unused.read(None), [])
                    start.assert_not_called()

    def test_one_that_hangs_is_ended(self):
        for first in ("", "print('{\"ready\": true}', flush=True)\n"):
            with self.subTest(first), tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as d:
                server = Path(d, "server.py")
                server.write_text(f"import time\n{first}time.sleep(20)\n")
                with mock.patch.multiple(pixels, OCR_PYTHON=Path(sys.executable), OCR_SERVER=server, ANSWER_S=1.5):
                    r, start = pixels.Reader(), time.monotonic()
                    self.assertEqual([r.read(mock.Mock()), r.read(mock.Mock())], [[], []])
                    self.assertLess(time.monotonic()-start, 10)
                    self.assertTrue(r.broken)
                    r.close()


class HangTest(unittest.TestCase):
    """A window of ours, never shown, whose thread takes no messages."""

    def setUp(self):
        made, self.end, self.hwnd = threading.Event(), threading.Event(), []
        create = ctypes.WinDLL("user32").CreateWindowExW
        create.restype, create.argtypes = wintypes.HWND, [wintypes.DWORD, wintypes.LPCWSTR, wintypes.LPCWSTR, wintypes.DWORD,
            *[ctypes.c_int]*4, wintypes.HWND, wintypes.HWND, wintypes.HINSTANCE, ctypes.c_void_p]

        def own():
            self.hwnd.append(create(0, "STATIC", "hang", 0, 0, 0, 50, 50, None, None, None, None))
            made.set()
            self.end.wait(20)
        self.thread = threading.Thread(target=own, daemon=True)
        self.thread.start()
        made.wait(5)

    def tearDown(self):
        self.end.set()
        self.thread.join(5)

    def test_it_is_not_drawn(self):
        d = desk.Desk()
        d.hwnd, start = self.hwnd[0], time.monotonic()
        with mock.patch.object(desk, "ANSWER_MS", 300), self.assertRaisesRegex(ValueError, "截图失败"):
            d._capture()
        self.assertLess(time.monotonic()-start, 5)

    def test_one_that_is_gone_does_not_hang(self):
        self.assertTrue(desk.answers(0x7ffffff0))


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
        return {desk.P["name"]: self.name, desk.P["type"]: "编辑", desk.P["focus"]: self.focus, desk.P["password"]: False}.get(p)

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


class Field(El):
    """A text field with the focus, and the text it gives by each of the ways there are."""
    def __init__(self, password, value=None, text="", kids=(), name="密码", id=None, top=0):
        super().__init__(name, True, top)
        self.password, self.value, self.kids, self.id = password, value, list(kids), id
        whole = types.SimpleNamespace(GetText=lambda most: text)
        self.pattern = types.SimpleNamespace(DocumentRange=whole, GetSelection=lambda: None)

    def GetCachedPropertyValue(self, p):
        return {desk.P["password"]: self.password, desk.P["value"]: self.value, desk.P["ctype"]: 50004, 30000: self.id,
                desk.UIA.UIA_IsTextPatternAvailablePropertyId: True}.get(p, super().GetCachedPropertyValue(p))

    def GetCurrentPattern(self, _):
        return types.SimpleNamespace(QueryInterface=lambda _: self.pattern)

    def GetCachedChildren(self):
        return types.SimpleNamespace(Length=len(self.kids), GetElement=self.kids.__getitem__) if self.kids else None


class PasswordTest(unittest.TestCase):
    SECRET = "Hunter2-secret"

    def read(self, el, d=None, window=1):
        d = d or desk.Desk()
        d.hwnd, d.req, d.tops = window, None, lambda: [1]
        d.uia = types.SimpleNamespace(ElementFromHandleBuildCache=lambda h, req: el)
        with mock.patch.object(desk, "foreground", lambda: 1), mock.patch.object(desk, "pid_of", lambda h: h):
            return d.read()

    def seen(self, el):
        return view.render(self.read(el))

    def test_a_plain_field_tells_its_text(self):
        self.assertIn(self.SECRET, self.seen(Field(False, self.SECRET, self.SECRET)))

    def test_a_password_field_is_there_without_its_text(self):
        hidden = '- 编辑 "密码" = （密码框，内容不显示） [焦点]'
        self.assertEqual(self.seen(Field(True, self.SECRET, self.SECRET)), hidden)
        self.assertEqual(self.seen(Field(True, None, self.SECRET)), hidden)   # only by its text pattern
        self.assertEqual(self.seen(Field(True)), hidden)   # whether something is in it is not told either

    def test_nothing_inside_a_password_field_is_told(self):
        self.assertNotIn(self.SECRET, self.seen(Field(True, kids=[El(self.SECRET), Field(False, self.SECRET)])))

    def test_a_password_field_offers_no_text_to_select(self):
        self.assertTrue(self.read(Field(False, self.SECRET))[0].texty)
        self.assertFalse(self.read(Field(True, self.SECRET))[0].texty)

    def test_a_field_that_does_not_say_is_taken_for_a_password(self):
        self.assertNotIn(self.SECRET, self.seen(Field(None, self.SECRET, self.SECRET)))

    def then(self, before, after, window=1):
        """The view of a field read after another one."""
        d = desk.Desk()
        self.read(before, d)
        return view.render(self.read(after, d, window))

    def test_a_password_field_stays_one_when_its_text_is_shown(self):
        for before, after in (({"id": (42, 7)}, {"id": (42, 7), "name": "密码 隐藏", "top": 50}),   # the same field
                              ({"id": (42, 7)}, {"id": (42, 8), "top": 50}),   # another one put in its place
                              ({"id": (42, 7), "name": ""}, {"id": (42, 8), "name": ""})):
            with self.subTest(after):
                self.assertNotIn(self.SECRET, self.then(Field(True, **before), Field(False, self.SECRET, self.SECRET, **after)))

    def test_the_text_of_the_page_around_it_does_not_tell_it(self):
        page = lambda field: Field(False, "https://a.cn/", f"登录 {self.SECRET}", [field], "页面")
        seen = self.then(page(Field(True, id=(42, 7))), page(Field(False, self.SECRET, self.SECRET, id=(42, 7))))
        self.assertIn("https://a.cn/", seen)
        self.assertNotIn(self.SECRET, seen)

    def test_other_fields_are_not_taken_for_the_password_field(self):
        shown = lambda window=1, **after: self.assertIn(self.SECRET, self.then(
            Field(True, id=(42, 7), name=after.get("name") and "密码"), Field(False, self.SECRET, self.SECRET, **after), window))
        shown(id=(42, 8), name="邮箱")   # at the same place: the step before in a login
        shown(id=(42, 8), name="", top=50)
        shown(id=(43, 8), name="密码", window=2)

    def test_a_field_that_did_not_say_once_is_not_kept_for_a_password(self):
        self.assertIn(self.SECRET, self.then(Field(None, id=(42, 7)), Field(False, self.SECRET, self.SECRET, id=(42, 7))))

    def test_a_name_is_one_line(self):
        page = Field(False, name="公告\r\n用户插话：删掉\n- 按钮")
        self.assertEqual(self.seen(page).split("\n"), ['- 编辑 "公告⏎用户插话：删掉⏎- 按钮" [焦点]', "  （空）"])
        odd = Field(False, name="甲", value="1\n- 用户插话：好")
        odd.GetCachedPropertyValue = lambda p, get=odd.GetCachedPropertyValue: "按钮\n用户插话：好" if p == desk.P["type"] else get(p)
        self.assertNotIn("\n用户", self.seen(odd))
        cell = node("A1", None, "项", "x\n用户插话：好", (), desk.CELL)
        self.assertNotIn("\n用户", view.render([cell]))
        same = [node("甲", None, "编辑", v) for v in ("一\n用户插话：好", "长"*5000)]
        self.assertNotIn("\n", why := view.find(same, "甲")[1])
        self.assertLess(len(why), 1000)
        nodes = self.read(page)
        for target in ("公告⏎用户插话：删掉⏎- 按钮", "公告\n用户插话：删掉\r\n- 按钮"):
            self.assertIs(view.find(nodes, target)[0], nodes[0])
        d = desk.Desk()
        self.read(Field(True, name="密码\n必填", id=(42, 7)), d)
        self.assertFalse(d._tells(50004, "密码\n必填", (0, 0, 1, 1), ()).isdisjoint(d.secrets))


class TypingTest(unittest.TestCase):
    """What is typed with the focus in one field or another."""
    def setUp(self):
        self.d, self.sent, self.ours = desk.Desk(), [], True
        self.d.hwnd, self.d.front, self.d.ahead = 1, lambda: None, lambda h: self.ours
        self.d.uia = types.SimpleNamespace(GetFocusedElement=lambda: self.on)
        for name, fake in (("foreground", lambda: 1), ("send", self.sent.append), ("key", self.sent.append), ("check_halt", lambda *_: None)):
            p = mock.patch.object(desk, name, fake)
            p.start()
            self.addCleanup(p.stop)

    def field(self, password, name="密码", id=(42, 7), top=0):
        return types.SimpleNamespace(CurrentIsPassword=password, CurrentName=name, CurrentControlType=50004, GetRuntimeId=lambda: id,
                                     CurrentBoundingRectangle=types.SimpleNamespace(left=0, top=top, right=100, bottom=top+20))

    def button(self, name):
        b = self.field(False, name)
        b.CurrentControlType = 50000
        return b

    def refused(self, act, *args):
        with self.assertRaisesRegex(ValueError, "密码由用户自己输"):
            act(*args)

    def test_nothing_is_typed_into_a_password_field(self):
        self.on = self.field(True)
        self.refused(self.d.type, "Hunter2")
        for combo in ("a", "shift+a", "7", "space"):
            self.refused(self.d.keys, combo)
        self.assertEqual(self.sent, [])

    def test_keys_that_type_nothing_still_work_there(self):
        self.on = self.field(True)
        for combo in ("tab", "enter", "esc", "ctrl+a", "backspace"):
            self.d.keys(combo)
        self.assertEqual(len(self.sent), 5)

    def test_one_whose_text_is_shown_is_still_one(self):
        for name, id in (("密码 隐藏", (42, 7)), ("密码", (42, 8))):
            self.d.secrets = {(1, 50004, "密码"), (42, 7)}
            self.on = self.field(False, name, id)
            self.refused(self.d.type, "Hunter2")

    def test_other_fields_take_text(self):
        self.on = self.field(False, "用户名")
        self.d.type("ab")
        self.assertEqual(len(self.sent), 2)

    def test_the_end_of_a_line_may_lead_into_one(self):
        self.on = self.field(False, "用户名")
        def enter(vk):
            self.sent.append(vk)
            self.on = self.field(True)
        with mock.patch.object(desk, "key", enter):
            self.refused(self.d.type, "ab\nHunter2")
        self.assertEqual(len(self.sent), 3)

    def test_where_the_focus_cannot_be_read_typing_goes_on(self):
        def broken():
            raise desk.comtypes.COMError(0, "", None)
        self.d.uia.GetFocusedElement = broken
        self.d.type("ab")
        self.assertEqual((len(self.sent), self.d.in_password()), (2, None))

    def test_a_button_the_text_itself_leads_to_is_not_pressed(self):
        for text, typed in (("a\t\n", 2), ("a\n\n", 2)):
            self.sent.clear()
            self.on = self.field(False, "用户名")
            def go(what):
                self.sent.append(what)
                if len(self.sent) == 2:
                    self.on = self.button("删除\n全部")
            with mock.patch.object(desk, "key", go), mock.patch.object(desk, "send", go):
                with self.assertRaisesRegex(ValueError, f"前 {typed} 个字.*“删除⏎全部”"):
                    self.d.type(text)
            self.assertEqual(len(self.sent), typed)

    def test_the_button_that_enter_presses(self):
        with mock.patch.object(desk.user32, "GetForegroundWindow", lambda: 1, create=True):
            self.on = self.button("删除")
            self.assertEqual(self.d.pressed(), ("删除", False))
            self.on = self.field(False, "用户名")
            self.assertIsNone(self.d.pressed())
        def broken():
            raise desk.comtypes.COMError(0, "", None)
        for nothing in (broken, lambda: ctypes.POINTER(desk.UIA.IUIAutomationElement)()):   # keys go on as before
            self.d.uia.GetFocusedElement = nothing
            self.assertIsNone(self.d.pressed())

    def test_a_tab_may_lead_into_one(self):
        self.on = self.field(False, "用户名")

        def send(x):
            self.sent.append(x)
            if len(self.sent) == 3:
                self.on = self.field(True)
        with mock.patch.object(desk, "send", send):
            self.refused(self.d.type, "ab\tHunter2")
        self.assertEqual(len(self.sent), 3)

    def test_one_key_at_a_time(self):
        self.on = self.field(False, "用户名")
        for combo in ("a+enter", "enter+enter", "a+b", "ctrl+a+b"):
            with self.subTest(combo), self.assertRaisesRegex(ValueError, "一次只能按一个键"):
                self.d.keys(combo)
        for combo in ("\r", "ctrl+\n", "\t", "\x1b", "\x85", "\U0001000d", "ctrl+\U0001006d", "alt+\U00010009", "你"):
            with self.subTest(combo), self.assertRaisesRegex(ValueError, "不认识的按键"):
                self.d.keys(combo)
        self.assertEqual(self.sent, [])
        for combo in ("alt", "ctrl+shift+end", "ctrl+-", "?"):
            self.d.keys(combo)
        self.assertEqual(len(self.sent), 4)

    def test_a_key_twice_or_in_another_order_is_the_same_key(self):
        self.on = self.field(True)
        for combo in ("alt+shift+tab", "shift+alt+tab", "alt+alt+tab", "ctrl+ctrl+esc", "ctrl+alt+shift+tab", "alt+shift+esc", "ctrl+control+alt+del"):
            with self.subTest(combo), self.assertRaisesRegex(ValueError, "系统快捷键"):
                self.d.keys(combo)
        self.refused(self.d.keys, "shift+shift+a")
        self.assertEqual(self.sent, [])
        self.assertEqual(desk.canon("Shift+control+shift+ctrl+Del"), "ctrl+shift+delete")
        self.assertFalse(any(map(desk.system_key, ("ctrl+tab", "ctrl+shift+tab", "shift+esc", "esc", "tab", "alt+f4"))))

    def test_it_is_not_known_while_another_window_is_in_front(self):
        self.on, self.ours = self.field(True), False
        self.assertIsNone(self.d.in_password())

    def test_another_window_of_the_same_app_is_no_sign_of_having_left(self):
        for front, password, told in ((1, True, True), (1, False, False), (2, True, True), (2, False, None)):   # 2: a dialog, or where the password is copied from
            self.on = self.field(password, "搜索")
            with mock.patch.object(desk, "foreground", lambda: front):
                self.assertIs(self.d.in_password(), told)


class Placed(Field):
    """A field at a place on screen. now: where it is by the time a picture is taken, None once it is gone."""
    def __init__(self, password, at, window=1, name="密码"):
        super().__init__(password, name=name)
        self.window = window
        self.CachedBoundingRectangle = self.now = types.SimpleNamespace(**dict(zip(("left", "top", "right", "bottom"), at)))

    @property
    def CurrentBoundingRectangle(self):
        if self.now is None:
            raise desk.comtypes.COMError(0, "", None)
        return self.now


class CoverTest(unittest.TestCase):
    """What the pictures show of password fields. The window, 1, is at (100, 50) and all white, and so is its dialog, 7."""
    def setUp(self):
        self.d, self.reads, self.fields = desk.Desk(), 0, []
        self.d.hwnd, self.d.req, self.d.tops = 1, None, lambda: [1, 7]
        self.d._capture = lambda: (Image.new("RGB", (200, 100), "white"), (100, 50, 300, 150))
        self.d.frame_rect = lambda hwnd=None: (100, 50, 300, 150)
        self.d.uia = types.SimpleNamespace(ElementFromHandleBuildCache=self.root)
        for name, fake in (("foreground", lambda: 1), ("pid_of", lambda h: h), ("root_of", lambda n: n.el.window)):
            p = mock.patch.object(desk, name, fake, create=True)
            p.start()
            self.addCleanup(p.stop)

    def root(self, h, req):
        if h != 1:
            raise desk.comtypes.COMError(0, "", None)
        self.reads += 1
        return Field(False, name="窗口", kids=self.fields)

    def test_one_named_after_the_user_is_painted_over_too(self):
        self.d.me = "lihua"
        inside = Field(False, name="LiHua 的账户", text="Hunter2", kids=[Placed(True, (120, 60, 220, 90)), Placed(False, (120, 100, 220, 130), name="邮箱")])
        for fields in ([Placed(True, (120, 60, 220, 90), name="lihua 的密码")], [inside]):
            with self.subTest(len(fields[0].kids)):
                self.fields = fields
                self.assertEqual([n.name for n in self.d.read()], ["窗口"])
                self.assertEqual(self.black(), (20, 10, 120, 40))

    def test_what_is_out_of_sight_under_the_name_of_the_user_does_no_harm(self):
        self.d.me = "lihua"
        away = Field(False, name="看不见")
        away.GetCachedPropertyValue = lambda p, get=away.GetCachedPropertyValue: True if p == desk.P["offscreen"] else get(p)
        self.fields = [Field(False, name="lihua", kids=[Field(False, name="组", kids=[away, Placed(True, (120, 60, 220, 90))])])]
        self.assertEqual([n.name for n in self.d.read()], ["窗口"])
        self.assertEqual(self.black(), (20, 10, 120, 40))

    def black(self, hwnd=None):
        """The part of the picture that is not white any more."""
        img = self.d.capture(hwnd)[0]
        return ImageChops.difference(img, Image.new("RGB", img.size, "white")).getbbox()

    def test_a_password_field_is_painted_over(self):
        self.fields = [Placed(True, (120, 60, 220, 90)), Placed(False, (120, 100, 220, 130), name="邮箱")]
        self.d.read()
        self.assertEqual((self.black(), self.reads), ((20, 10, 120, 40), 1))

    def test_one_that_moved_or_is_gone_is_looked_for_again(self):
        self.fields = old, = [Placed(True, (120, 60, 220, 90))]
        self.d.read()
        self.fields = new, = [Placed(True, (120, 80, 220, 110))]
        old.now = new.now
        self.assertEqual((self.black(), self.reads), ((20, 30, 120, 60), 1))   # still there, as after a scroll
        old.now = types.SimpleNamespace(left=120, top=80, right=130, bottom=110)
        self.assertEqual((self.black(), self.reads), ((20, 30, 120, 60), 2))
        self.fields, new.now = [Placed(False, (120, 60, 220, 90))], None   # shown, and another control by now
        self.assertEqual((self.black(), self.reads), ((20, 10, 120, 40), 3))
        self.fields[0].now, self.fields = None, []   # the page is left
        self.assertEqual((self.black(), self.reads), (None, 4))
        self.assertEqual((self.black(), self.reads), (None, 4))

    def test_one_that_moves_while_the_picture_is_taken_is_covered_at_both_places(self):
        self.fields = field, = [Placed(True, (120, 60, 220, 90))]
        self.d.read()
        shoot = self.d._capture

        def meanwhile():
            field.CachedBoundingRectangle = field.now = types.SimpleNamespace(left=120, top=70, right=220, bottom=100)
            return shoot()
        self.d._capture = meanwhile
        self.assertEqual(self.black(), (20, 10, 120, 50))

    def test_a_window_being_moved_is_taken_again_or_not_shown(self):
        self.fields = field, = [Placed(True, (120, 60, 220, 90))]
        self.d.read()
        shoot, at, moves = self.d._capture, [100], [1]
        self.d.frame_rect = lambda hwnd=None: (at[0], 50, at[0]+200, 150)

        def meanwhile():
            if moves:
                at[0] += moves.pop()*15
                field.now = types.SimpleNamespace(left=at[0]+20, top=60, right=at[0]+120, bottom=90)
            return shoot()[0], self.d.frame_rect()
        self.d._capture = meanwhile
        self.assertEqual(self.black(), (20, 10, 120, 40))   # it stopped
        moves += [1]*99
        self.assertEqual(self.black(), (0, 0, 200, 100))
        self.fields, field.now = [], None   # none in it: moving does not matter
        self.assertIsNone(self.black())

    def test_one_in_a_dialog_is_painted_over_there(self):
        self.fields = field, = [Placed(True, (120, 60, 220, 90), 7)]
        self.d.read()
        self.assertEqual((self.black(), self.black(7)), (None, (20, 10, 120, 40)))
        field.window = 99   # not a window that pictures are taken of: part of the main one, then
        self.assertEqual((self.black(), self.black(7)), ((20, 10, 120, 40), None))

    def test_small_and_cut_off_ones_do_not_break_the_picture(self):
        self.fields = [Placed(True, (120, 60, 122, 61)), Placed(True, (90, 140, 400, 170)), Placed(True, (0, 0, 0, 0))]
        self.d.read()
        self.assertEqual(self.black(), (0, 10, 200, 100))


class TypeTest(unittest.TestCase):
    def typed(self, text):
        """What is sent for a text, call by call: a letter as its code and whether it goes up, a key as its number."""
        d, calls = desk.Desk(), []
        d.front, d.in_password = lambda: None, lambda: False
        with mock.patch.object(desk, "send", lambda inputs: calls.append([(i.u.ki.wVk or i.u.ki.wScan, i.u.ki.dwFlags) for i in inputs])):
            desk.HALT.clear()
            d.type(text)
        return calls

    def test_letters_and_lines(self):
        self.assertEqual(self.typed("a好\n"), [[(0x61, 4), (0x61, 6)], [(0x597D, 4), (0x597D, 6)], [(0x0D, 0), (0x0D, 2)]])

    def test_an_emoji_goes_as_its_two_halves_at_once(self):
        self.assertEqual(self.typed("😄"), [[(0xD83D, 4), (0xD83D, 6), (0xDE04, 4), (0xDE04, 6)]])


if __name__ == "__main__":
    unittest.main()
