"""Offline checks of the screenshot actions in experiments/desktop/office.py and the picture hand-off in core.py.
No desktop access: the Desk is a stand-in that returns a synthetic picture."""
import asyncio
import json
import re
from pathlib import Path
import shutil
import sys
import tempfile
import time
import unittest
from unittest import mock
import zlib

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/"desktop"))
import office as O  # noqa: E402
from core import Session  # noqa: E402
from PIL import Image  # noqa: E402

RECT = (100, 50, 2100, 1050)   # a 2000x1000 window on screen


class FakeDesk:
    def __init__(self, hwnd=1):
        self.clicks, self.typed, self.hwnd, self.path, self.button = [], [], hwnd, ["编辑器"], None

    def capture(self):
        img = Image.new("RGB", (RECT[2]-RECT[0], RECT[3]-RECT[1]), "white")
        img.paste((255, 0, 0), (1000, 500, 1100, 600))   # a red square at screen (1100..1200, 550..650)
        return img, RECT

    def frame_rect(self):
        return RECT

    def click_at(self, x, y, double=False, right=False, mods=(), last=None):
        if last:
            last()
        self.clicks.append((x, y, double) + (("right",) if right else ()) + tuple(mods))

    def wheel(self, x, y, notches, sideways=False, mods=()):
        self.clicks.append(("wheel", x, y, notches, sideways, *mods))

    def hover(self, x, y):
        self.clicks.append(("hover", x, y))

    def drag(self, x0, y0, x1, y1, mods=(), last=None):
        if last:
            last()
        self.clicks.append(("drag", x0, y0, x1, y1, *mods))

    def click(self, n, double=False, right=False, mods=()):
        self.clicks.append((n.name, double, right, *mods))
        return "mouse"

    def front(self):
        pass

    def focus_path(self):
        return self.path

    def pressed(self):
        return self.button

    def type(self, text):
        self.typed.append(text)

    def keys(self, combo):
        self.typed.append(combo)

    def read(self):
        return []


class FakeReader:
    """Local text recognition stand-in: the lines it was given, with boxes in the read image's pixels."""
    def __init__(self, lines=()):
        self.lines, self.sizes = list(lines), []

    def read(self, img):
        self.sizes.append(img.size)
        return [dict(ln) for ln in self.lines]

    def warm(self):
        pass


O.pixels.Reader = FakeReader   # never start the real OCR process here
O.AIM_WAIT = 0


class FakeOverlay:
    def __init__(self):
        self.shown = []

    def show(self, rect, boxed, text, many=None):
        self.shown.append((rect, boxed, text, many))

    def send(self, line):
        pass


class Node:
    def __init__(self, name, rect, type_="按钮"):
        self.name, self.rect, self.type, self.parent, self.states, self.value = name, rect, type_, None, [], None
        self.ctype = 0
        self.el = None


def ex():
    e = O.DeskEx(None, FakeDesk(), FakeOverlay(), vision=True)
    e.on = lambda fn, *args: asyncio.sleep(0, fn(*args))   # run inline instead of on the desktop thread
    return e



class Vision(unittest.TestCase):
    def test_formats(self):
        self.assertTrue(O.valid_vision({"do": "look"}))
        self.assertTrue(O.valid_vision({"do": "look", "img": 1, "box": [0, 0, 500, 500]}))
        self.assertFalse(O.valid_vision({"do": "look", "box": [0, 0, 500, 500]}))   # which picture?
        self.assertFalse(O.valid_vision({"do": "look", "img": 1, "box": [500, 0, 100, 500]}))
        self.assertFalse(O.valid_vision({"do": "look", "img": 1, "box": [0, 0, -1, 5]}))
        self.assertTrue(O.valid_vision({"do": "click_at", "img": 1, "x": 0, "y": 1500, "name": "画布"}))
        self.assertFalse(O.valid_vision({"do": "click_at", "x": 0, "y": 15, "name": "画布"}))
        self.assertFalse(O.valid_vision({"do": "click_at", "img": 1, "x": 0, "y": 15}))   # what is clicked?
        self.assertFalse(O.valid_vision({"do": "click_at", "img": 1, "x": 0.5, "y": 3, "name": "画布"}))
        self.assertTrue(O.valid_vision({"do": "look", "detail": "mid"}))
        self.assertFalse(O.valid_vision({"do": "look", "detail": "ultra"}))

    def test_doc_by_default(self):
        self.assertIn("click_at", O.DeskEx(None, FakeDesk()).actions_doc)
        self.assertNotIn("click_at", O.DeskEx(None, FakeDesk(), vision=False).actions_doc)

    def test_look_numbers_scales_and_zooms(self):
        e = ex()
        self.assertEqual(e._look(), "已截图：图 1（窗口，mid，宽 1024 高 512）")
        self.assertEqual(e.shots[-1][1].size, (1024, 512))
        e._look(None, "high")
        self.assertEqual(e.pic(2), (RECT, (1600, 800)))
        self.assertTrue(e.images[-1].startswith("data:image/png;base64,"))
        # Zoom on the red square: screen 1100..1200 is 800..880 on picture 2 (1600x800), likewise vertically.
        self.assertIn("图 3（区域", e._look([720, 320, 960, 560], "high", 2))
        self.assertEqual(e.pic(3), ((1000, 450, 1300, 750), (600, 600)))   # 300x300 enlarged, at most twice
        img = e.shots[-1][1]
        self.assertEqual(img.getpixel((img.width//2, img.height//2)), (255, 0, 0))

    def test_tiny_zoom_is_widened(self):
        e = ex()
        e._look(None, "high")
        e._look([800, 400, 801, 401], None, 1)
        l, t, r, b = e.pics[2][0]
        self.assertEqual((r-l, b-t), (O.MIN_ZOOM, O.MIN_ZOOM))

    def test_unknown_and_folded_pictures(self):
        e = ex()
        with self.assertRaisesRegex(ValueError, "没有图 1"):
            e._look([0, 0, 10, 10], None, 1)
        e._look()
        e._look()
        e.fold(1)
        with self.assertRaisesRegex(ValueError, "图 1 已折叠"):
            e._click_at({"do": "click_at", "img": 1, "x": 1, "y": 1, "name": "画布"}, "")
        self.assertTrue(e._click_at({"do": "click_at", "img": 2, "x": 1, "y": 1, "name": "画布"}, "")[0])

    def test_click_uses_the_named_picture(self):
        e = ex()
        e._look(None, "high")   # picture 1: 1600x800 for the 2000x1000 window, 1.25 screen pixels a picture pixel
        ok, note = e._click_at({"do": "click_at", "img": 1, "x": 800, "y": 400, "name": "画布"}, "")
        self.assertTrue(ok)
        self.assertEqual(e.d.clicks[-1], (1100, 550, False))
        self.assertIn("未核对", note)
        e._look([720, 320, 960, 560], "high", 1)   # picture 2, a zoom
        e._look(None, "low")                        # picture 3, the window again
        e._click_at({"do": "click_at", "img": 2, "x": 300, "y": 300, "double": True, "name": "画布"}, "")
        self.assertEqual(e.d.clicks[-1], (1150, 600, True))   # still read on the zoom
        e._click_at({"do": "click_at", "img": 1, "x": 800, "y": 400, "name": "画布"}, "")
        self.assertEqual(e.d.clicks[-1], (1100, 550, False))

    def test_check_on_any_action(self):
        e = ex()

        async def named(a, words):   # stands in for a click by name
            return True, "已点击", False
        e.ui = named
        ok, note, _ = asyncio.run(e.act({"do": "click", "target": "加粗", "check": True, "say": "标题变粗"}, ["加粗"]))
        self.assertIn("附图 1（窗口，mid）", note)
        self.assertIn("“标题变粗”", note)
        asyncio.run(e.picture())
        self.assertEqual(e.pic(1), (RECT, (1024, 512)))
        ok, note, _ = asyncio.run(e.act({"do": "click", "target": "加粗", "check": "low"}, ["加粗"]))
        self.assertIn("附图 2（窗口，low）", note)
        asyncio.run(e.picture())
        self.assertEqual(e.pics[2][1], (512, 256))
        ok, note, _ = asyncio.run(e.act({"do": "click", "target": "加粗", "check": "ultra"}, ["加粗"]))
        self.assertFalse(ok)
        ok, note, _ = asyncio.run(e.act({"do": "click", "target": "加粗"}, ["加粗"]))
        self.assertIsNone(e.want_shot)

    def test_click_checks_the_control_under_it(self):
        e = ex()
        e._look(None, "high")
        e.nodes = [Node("画布", RECT), Node("关闭", (2000, 50, 2100, 100))]
        e.in_popup = lambda n: False
        ok, note = e._click_at({"do": "click_at", "img": 1, "x": 1560, "y": 8, "name": "画布"}, "画个圆")
        self.assertFalse(ok)
        self.assertTrue(note.startswith("已拦截"))
        ok, note = e._click_at({"do": "click_at", "img": 1, "x": 800, "y": 400, "name": "画布"}, "画个圆")
        self.assertTrue(ok)
        self.assertIn("画布", note)

    def test_greyed_control_is_not_clicked(self):
        e = ex()
        off = Node("撤消", (200, 60, 220, 80))
        off.states = ["不可用"]
        e.nodes = [off]
        self.assertEqual(e._act({"do": "click", "target": "撤消"}, ""), (False, "“撤消”现在不可用（灰色），未执行"))
        self.assertEqual(e.d.clicks, [])

    def test_outside_the_picture_is_explained(self):
        e = ex()
        e._look()
        ok, note, _ = asyncio.run(e.see({"do": "click_at", "img": 1, "x": 1372, "y": 100, "name": "画布"}, ["画"]))
        self.assertFalse(ok)
        self.assertIn("宽 1024 高 512", note)
        ok, note, _ = asyncio.run(e.see({"do": "click_at", "x": 10, "y": 10, "name": "画布"}, ["画"]))
        self.assertIn("img", note)
        self.assertEqual(e.d.clicks, [])

    def test_whole_screen_is_refused(self):
        ok, note, _ = asyncio.run(ex().see({"do": "look", "screen": True}, ["看看桌面"]))
        self.assertFalse(ok)
        self.assertTrue(note.startswith(O.SCREEN[:3]))

    def test_numbered_marks(self):
        e = ex()
        e._look(None, "high")
        e._look()   # picture 2 is newer; the marks name picture 1
        placed = e._mark({"img": 1, "boxes": [[0, 0, 160, 80], [800, 400, 960, 480]], "text": "是哪个？"})
        self.assertEqual(placed, "boxes:2")
        rect, boxed, text, many = e.overlay.shown[-1]
        self.assertEqual(rect, (100, 50, 1300, 650))
        self.assertEqual(many, [[100, 50, 300, 150], [1100, 550, 1300, 650]])
        self.assertEqual(e._mark({"img": 1, "box": [800, 400, 960, 480], "text": "这里"}), "boxes:1")
        self.assertIsNone(e.overlay.shown[-1][3])


class Windows(unittest.TestCase):
    def setUp(self):
        self.titles, O.title = O.title, {1: "test.xlsx - Excel", 2: "test.pptx - PowerPoint"}.get

    def tearDown(self):
        O.title = self.titles

    def test_doc_and_list_only_with_several(self):
        self.assertNotIn('"use"', ex().actions_doc)
        e = O.DeskEx(None, FakeDesk(1), others=[FakeDesk(2)])
        self.assertIn('"use"', e.actions_doc)
        self.assertTrue(e._view().startswith("窗口：test.xlsx - Excel（当前）；test.pptx - PowerPoint\n"))
        self.assertFalse(ex()._view().startswith("窗口"))

    def test_use_switches_and_ties_pictures_to_their_window(self):
        e = O.DeskEx(None, FakeDesk(1), FakeOverlay(), others=[FakeDesk(2)])
        e.on = lambda fn, *args: asyncio.sleep(0, fn(*args))
        e._look()   # picture 1 is of Excel
        ok, note, _ = asyncio.run(e.act({"do": "use", "window": "powerpoint"}, []))
        self.assertTrue(ok)
        self.assertEqual(e.d.hwnd, 2)
        self.assertEqual(e.notices, ["开始操作“test.pptx - PowerPoint”"])
        ok, note, _ = asyncio.run(e.see({"do": "click_at", "img": 1, "x": 10, "y": 10, "name": "画布"}, []))
        self.assertFalse(ok)
        self.assertIn("Excel", note)
        self.assertEqual(e.d.clicks, [])
        asyncio.run(e.act({"do": "use", "window": "Excel"}, []))
        self.assertTrue(asyncio.run(e.see({"do": "click_at", "img": 1, "x": 10, "y": 10, "name": "画布"}, []))[0])
        asyncio.run(e.act({"do": "use", "window": "PowerPoint"}, []))
        self.assertEqual(len(e.notices), 1)   # told once per window
        ok, note, _ = asyncio.run(e.act({"do": "use", "window": "test"}, []))
        self.assertFalse(ok)
        self.assertIn("有几个", note)
        self.assertFalse(asyncio.run(e.act({"do": "use", "window": "Word"}, []))[0])
        self.assertFalse(asyncio.run(e.act({"do": "use"}, []))[0])

    def test_coming_back_to_a_picture_window_after_work_elsewhere_brings_a_picture(self):
        e = O.DeskEx(None, FakeDesk(1), FakeOverlay(), others=[FakeDesk(2)])
        e.on = lambda fn, *args: asyncio.sleep(0, fn(*args))
        use = lambda w: asyncio.run(e.act({"do": "use", "window": w}, []))[1]
        self.assertNotIn("附图", use("PowerPoint"))   # first visit
        self.assertNotIn("附图", use("Excel"))        # nothing done in PowerPoint meanwhile
        e._look()
        e.d.clicks.clear()
        self.assertTrue(asyncio.run(e.see({"do": "click_at", "img": 1, "x": 10, "y": 10, "name": "画布"}, []))[0])
        asyncio.run(e.act({"do": "click_at", "img": 1, "x": 10, "y": 10, "name": "画布"}, []))   # work in Excel
        note = use("PowerPoint")   # FakeDesk reads an empty view: a window read through pictures
        self.assertIn("附图 2（窗口，mid）", note)
        self.assertIsNotNone(asyncio.run(e.picture()))
        asyncio.run(e.act({"do": "click_at", "img": 2, "x": 10, "y": 10, "name": "画布"}, []))
        render, O.V.render = O.V.render, lambda nodes: "行\n"*O.SPARSE_LINES   # a full view: no picture
        try:
            self.assertNotIn("附图", use("Excel"))
        finally:
            O.V.render = render


class Rules(unittest.TestCase):
    def setUp(self):
        self.titles, O.title = O.title, {1: "聊天", 2: "test.xlsx - Excel"}.get
        self.answers = []
        self.e = O.DeskEx(None, FakeDesk(1), FakeOverlay(), confirm=lambda what: self.answers.pop(0))
        self.e.in_popup = lambda n: False

    def tearDown(self):
        O.title = self.titles

    def test_defaults_ask_whatever_the_task_said(self):
        e = self.e
        self.answers[:] = [False]
        self.assertTrue(e.gate("点击“删除”", ["删除"]).startswith("已拦截"))   # the user says no
        self.answers[:] = [True]
        self.assertIsNone(e.gate("点击“删除”", ["删除"]))                       # yes allows this one action
        self.assertEqual([x["ok"] for x in e.asks], [False, True])
        self.assertIsNone(e.gate("点击“保存”", ["保存"]))   # saving is not asked about, “别保存” unlocks nothing
        self.answers[:] = [False]
        self.assertIn("关机", e.gate("点击“关机”", ["关机"]))
        self.answers[:] = [False]
        self.assertIsNotNone(e.gate("按 alt+f4", [], ["Alt+F4"]))
        self.assertIsNone(O.DeskEx(None, FakeDesk(1)).gate("点击“加粗”", ["加粗"]))

    def test_key_spellings_and_a_default_for_one_app(self):
        self.assertEqual(O.desk.canon("Shift + Ctrl + `"), "ctrl+shift+grave")
        self.assertEqual(O.desk.canon("del"), "delete")
        e = self.e
        e.d = FakeDesk(2)   # Excel: Ctrl+- deletes cells or rows
        self.answers[:] = [False]
        self.assertIsNotNone(e.gate("按 ctrl+-", [], ["Ctrl+-"]))
        self.assertIn("删除", e.asks[-1]["what"])
        e.d = FakeDesk(1)   # elsewhere it zooms out
        self.assertIsNone(e.gate("按 ctrl+minus", [], ["ctrl+minus"]))
        e._rule({"do": "rule", "what": "别切换", "keys": ["Control+Tab"]})
        self.assertIn("别切换", e.gate("按 ctrl+tab", [], ["ctrl+tab"]))   # a rule matches however it was spelled

    def test_a_character_with_shift_is_that_key_with_shift(self):
        self.assertEqual(O.desk.canon("ctrl+_"), "ctrl+shift+minus")   # Excel takes borders off; without shift it deletes cells
        self.assertEqual(O.desk.canon("shift+_"), "shift+minus")
        self.assertEqual(O.desk.canon("~"), "shift+grave")
        self.assertEqual(O.desk.canon("ctrl+a"), "ctrl+a")

    def test_enter_and_space_on_a_button_are_asked_like_a_click(self):
        e = self.e
        e.d.button = ("删除\n全部", False)
        for a in (dict(do="key", keys="enter"), dict(do="key", keys="space"), dict(do="key", keys="shift+enter"), dict(do="type", text="好\n")):
            self.answers[:] = [False]
            ok, note = e._act(dict(a), "")
            self.assertFalse(ok)
            self.assertIn("“删除⏎全部”", note)
        self.assertEqual(e.d.typed, [])
        self.answers[:] = [True]
        self.assertTrue(e._act(dict(do="key", keys="enter"), "")[0])
        self.assertTrue(e._act(dict(do="key", keys="tab"), "")[0])   # does not press it
        self.assertTrue(e._act(dict(do="type", text="好"), "")[0])
        e.d.button = ("加粗", False)
        self.assertTrue(e._act(dict(do="key", keys="enter"), "")[0])
        e.d.button = ("关闭", True)   # closing a dialog is routine
        self.assertTrue(e._act(dict(do="key", keys="enter"), "")[0])
        e.d.button = ("关闭", False)
        self.answers[:] = [False]
        self.assertFalse(e._act(dict(do="key", keys="enter"), "")[0])

    def test_a_button_in_a_terminal_is_told_as_well(self):
        e = self.e
        e.d.path, e.d.button = ["删除实例", "Google Cloud Console - Chrome"], ("删除实例", False)   # taken for a terminal by its title
        self.answers[:] = [False]
        self.assertIn("“删除实例”", e._act(dict(do="key", keys="enter"), "")[1])
        e._rule({"do": "rule", "what": "别删实例", "names": ["删除实例"]})
        self.assertIn("别删实例", e._act(dict(do="key", keys="enter"), "")[1])
        self.assertEqual(e.d.typed, [])

    def test_pressing_again_looks_where_the_focus_is(self):
        e = self.e
        e.d.button = ("下一步", False)
        def keys(combo):
            e.d.typed.append(combo)
            if len(e.d.typed) == 2:
                e.d.button = ("删除", False)
        e.d.keys = keys
        ok, note = e._act(dict(do="key", keys="enter", times=5), "")
        self.assertEqual((ok, e.d.typed), (False, ["enter"]*2))
        self.assertIn("按了 2 次后，焦点到了“删除”按钮上", note)
        ok, _ = e._act(dict(do="key", keys="tab", times=3), "")   # presses nothing
        self.assertTrue(ok)

    def test_lines_for_a_chat_are_not_typed_on_a_button(self):
        e = self.e
        with mock.patch.object(O.desk, "exe_of", lambda h: "slack"):
            e.d.button = ("表情", False)
            ok, note = e._act(dict(do="type", text="好\n"), "")
        self.assertEqual((ok, e.d.typed), (False, []))
        self.assertIn("先点输入框", note)

    def test_closing_a_dialog_is_not_asked(self):
        e = self.e
        e.in_popup = lambda n: True
        self.assertIsNone(e.blocked(Node("关闭", RECT), "点击“关闭”"))
        self.answers[:] = [False]
        self.assertIsNotNone(e.blocked(Node("删除", RECT), "点击“删除”"))   # only closing is routine there

    def test_user_rule_blocks_keys_and_typing(self):
        e = self.e
        ok, note, _ = asyncio.run(e.ui({"do": "rule", "what": "不许发消息", "names": ["发出"], "keys": ["Enter"],
                                        "app": "聊天"}, []))
        self.assertTrue(ok)
        self.assertEqual(note, "已记下规则 1：不许发消息")
        self.assertEqual(e._act({"do": "type", "text": "你好\n"}, ""), (False, "已拦截：用户定了规则“不许发消息”"))
        self.assertFalse(e._act({"do": "key", "keys": "enter"}, "")[0])
        self.assertTrue(e._act({"do": "type", "text": "你好"}, "")[0])
        self.assertIn("规则", e.blocked(None, "点击“发出”", "发出"))   # what the model says it clicks
        self.assertEqual(e.asks, [])   # block never asks
        e.d = FakeDesk(2)              # another app: the rule names 聊天
        self.assertTrue(e._act({"do": "key", "keys": "enter"}, "")[0])

    def test_ask_rule_and_dropping_needs_the_user(self):
        e = self.e
        e._rule({"do": "rule", "what": "改格式先问我", "names": ["加粗"], "then": "ask"})
        self.answers[:] = [True]
        self.assertIsNone(e.gate("点击“加粗”", ["加粗"]))
        self.answers[:] = [False]
        ok, note = e._rule({"do": "rule", "drop": 1})
        self.assertFalse(ok)
        self.assertTrue(note.startswith("已拦截"))
        self.assertEqual(len(e.rules), 1)
        self.assertFalse(e._rule({"do": "rule", "drop": 3})[0])
        self.answers[:] = [True]
        self.assertTrue(e._rule({"do": "rule", "drop": 1})[0])
        self.assertEqual(e.rules, [])
        self.assertIn("删除规则“改格式先问我”", e.asks[-1]["what"])

    def test_delete_on_a_list_item_asks(self):
        e = self.e
        e.d.focused = lambda: (50007, ["幻灯片 风险与应对"])
        self.answers[:] = [False]
        ok, note = e._act({"do": "key", "keys": "Delete"}, "")
        self.assertFalse(ok)
        self.assertIn("删除“幻灯片 风险与应对”", note)
        e.d.focused = lambda: (50007, ["幻灯片 本季亮点", "幻灯片 区域概览"])   # selected together with ctrl
        self.answers[:] = [False]
        self.assertIn("删除“幻灯片 本季亮点”、“幻灯片 区域概览”（共 2 项）", e._act({"do": "key", "keys": "delete"}, "")[1])
        self.answers[:] = [False]
        self.assertIn("（共 2 项），连按 5 次", e._act({"do": "key", "keys": "delete", "times": 5}, "")[1])
        self.answers[:] = [False]
        self.assertFalse(e._act({"do": "key", "keys": "shift+shift+delete"}, "")[0])
        del e.asks[2:]
        e.d.focused = lambda: (50029, ["B2"])   # a cell: Delete clears it, undo brings it back
        self.assertTrue(e._act({"do": "key", "keys": "delete"}, "")[0])
        self.assertEqual(len(e.asks), 2)

    def test_typing_into_a_terminal_asks(self):
        e = self.e
        e.d.path = ["终端 1", "终端", "Visual Studio Code"]
        self.answers[:] = [False]
        ok, note = e._act({"do": "type", "text": "python hello.py\n"}, "")
        self.assertFalse(ok)
        self.assertIn("在终端里运行", note)
        self.assertTrue(e._act({"do": "type", "text": "python hello.py"}, "")[0])   # nothing runs yet: not asked
        self.answers[:] = [True]
        self.assertTrue(e._act({"do": "key", "keys": "enter"}, "")[0])
        self.assertEqual(e.d.typed, ["python hello.py", "enter"])
        self.assertIsNone(e.gate("点击“Terminal”", ["Terminal"]))   # opening a terminal runs nothing
        e.d.path = ["hello.py", "编辑器"]
        self.assertTrue(e._act({"do": "type", "text": "x\n"}, "")[0])
        self.assertEqual(len(e.asks), 2)

    def test_other_ways_to_press_enter_ask_too(self):
        e = self.e
        e.d.path = ["终端 1"]
        for a in (*(dict(do="key", keys=k) for k in ("ctrl+m", "ctrl+j", "shift+enter", "Ctrl+Return")), *(dict(do="type", text=t) for t in ("dir\r", "dir\r\n"))):
            with self.subTest(a):
                self.answers[:] = [False]
                self.assertIn("在终端", e._act(a, "")[1])
        self.assertEqual((len(e.asks), e.d.typed), (6, []))
        e.d.path = ["编辑器"]
        self.assertTrue(e._act(dict(do="key", keys="ctrl+m"), "")[0])
        self.assertTrue(e._act(dict(do="type", text="a\r\nb\rc\x0bd\t"), "")[0])
        self.assertEqual(e.d.typed, ["ctrl+m", "a\nb\nc\nd\t"])
        for c in "\x03\x08\x1b\x7f\x85":
            self.assertEqual(e._act(dict(do="type", text="a"+c), ""), (False, "text 里有控制字符，没有输入；要按键用 key"))
        e.rules = [dict(what="终端里不许回车", names=[], keys=["enter"])]
        e.d.path = ["终端 1"]
        self.assertIn("用户定了规则", e._act(dict(do="key", keys="ctrl+j"), "")[1])

    def test_a_picture_file_that_cannot_be_opened_ends_nothing(self):
        from PIL import UnidentifiedImageError
        with tempfile.TemporaryDirectory() as d, mock.patch.object(Image, "MAX_IMAGE_PIXELS", 100):
            Image.new("L", (20, 20)).save(Path(d)/"a.png")
            with self.assertRaises(UnidentifiedImageError):
                self.e.keep_file(Path(d)/"a.png")
            Image.new("L", (5, 5)).save(Path(d)/"b.png", transparency=3)
            data = (Path(d)/"b.png").read_bytes()
            at = data.index(b"tRNS")
            (Path(d)/"b.png").write_bytes(data[:at-4]+b"\0\0\0\1tRNS\3"+zlib.crc32(b"tRNS\3").to_bytes(4, "big")+data[at+10:])
            with self.assertRaises(UnidentifiedImageError):
                self.e.keep_file(Path(d)/"b.png")

    def test_spaces_in_a_name_hide_nothing(self):
        e = self.e
        for name in ("删 除", "删\u200b除", "发\u3000 送", "de\u00adlete", "Shut\u00a0 down", "关\n闭", "删⏎除", "shut⏎down", "删\u3164除", "删\ufe0f除", "重 新 启 动", "打开 发 送", "删 除(3)"):
            self.answers[:] = [False]
            self.assertIsNotNone(e.gate("点击", [name]), name)
        for name in ("trun k", "相关 机构", "开发 布局", "转发 送达"):   # words stay apart here too
            self.assertIsNone(e.gate("点击", [name]), name)
        self.answers[:] = [False]
        self.assertIsNotNone(e.gate("点击", ["x run y"]))   # words stay apart
        e.rules = [dict(what="不许加粗", names=["加 粗"])]
        for name in ("加粗", "加  粗"):
            self.assertIn("不许加粗", e.gate("点击", [name]))

    def test_formats(self):
        self.assertTrue(O.valid_rule({"do": "rule", "what": "x", "keys": ["enter"]}))
        self.assertFalse(O.valid_rule({"do": "rule", "what": "x"}))
        self.assertFalse(O.valid_rule({"do": "rule", "what": "x", "names": "发送"}))   # a list, not a string
        self.assertFalse(O.valid_rule({"do": "rule", "what": "x", "names": ["发送"], "then": "maybe"}))
        self.assertTrue(O.valid_rule({"do": "rule", "drop": 1}))
        self.assertFalse(asyncio.run(self.e.ui({"do": "rule", "names": ["发送"]}, []))[0])

    def test_rules_are_kept_under_home(self):
        with tempfile.TemporaryDirectory() as home:
            e = O.DeskEx(None, FakeDesk(1), home=home)
            e._rule({"do": "rule", "what": "不许发消息", "names": ["发送"]})
            again = O.DeskEx(None, FakeDesk(1), home=home)
            self.assertEqual(again.rules, e.rules)
            self.assertIn("1. 不许发消息", again.actions_doc)

    def test_unnamed_click_goes_by_the_name_given(self):
        e = self.e
        e._look(None, "high")
        e.nodes = []
        self.answers[:] = [False]
        ok, note = e._click_at({"do": "click_at", "img": 1, "x": 800, "y": 400, "name": "发送按钮"}, "")
        self.assertFalse(ok)
        self.assertIn("发送", note)
        self.assertEqual(e.d.clicks, [])

    def test_an_empty_cell_is_reached_through_the_name_box(self):
        e, box, combo = self.e, Node("名称框", (0, 0, 10, 10)), Node("名称框", (0, 0, 10, 10))
        box.ctype, combo.ctype = 50004, 50003
        e.d.click = lambda n, double=False: e.d.clicks.append(n)
        e.nodes = [combo, box, Node("D3", RECT)]
        self.assertEqual(e._act({"do": "click", "target": "g1"}, ""), (True, "G1 不在界面上，已用名称框定位"))
        self.assertEqual((e.d.clicks, e.d.typed), ([box], ["ctrl+a", "G1\n"]))
        self.assertFalse(e._act({"do": "click", "target": "保存"}, "")[0])   # only a cell address goes this way
        e.nodes = [Node("D3", RECT)]   # no Name Box, e.g. PowerPoint
        self.assertFalse(e._act({"do": "click", "target": "G1"}, "")[0])


class Send(unittest.TestCase):
    """Whom a message goes to and what it says is read off the window before the user is asked."""
    def setUp(self):
        self.patched = O.title, O.desk.exe_of, O.DRAWN_S
        self.window = ("微信", "weixin")
        O.title, O.desk.exe_of, O.DRAWN_S = lambda h: self.window[0], lambda h: self.window[1], 0
        self.asked, self.said, self.answers, self.meanwhile = [], [], [], None

    def tearDown(self):
        O.title, O.desk.exe_of, O.DRAWN_S = self.patched

    @staticmethod
    def note(to="张三", text="我晚点到", sends=True, **more):
        return json.dumps(dict(sends=sends, to=[to] if to else [], text=text, files=[], cut=False, **more), ensure_ascii=False)

    def make(self, *reads, answers=(), home=None):
        """reads: what the model says of each picture in turn. answers: the user's to each popup, True without any."""
        reads, answers = list(reads), list(answers)

        async def judge(messages, think):
            self.asked.append(messages[0]["content"])
            return dict(raw=reads.pop(0), usage={})

        def confirm(what):
            self.said.append(what)
            if self.meanwhile:
                self.meanwhile()
            return answers.pop(0) if answers else True
        return O.DeskEx(None, FakeDesk(), None, home=home, confirm=confirm, judge=judge)

    def do(self, e, *steps):
        async def main():
            return [(await e.act(a, []))[:2] for a in steps]
        return asyncio.run(main())

    ENTER = dict(do="key", keys="enter")

    def test_enter_in_a_chat_asks_whom_and_what(self):
        e = self.make(self.note())
        self.assertEqual(self.do(e, self.ENTER), [(True, "已按键")])
        self.assertEqual((self.said, e.d.typed), (["发给“张三”"], ["enter"]))
        self.assertEqual((e.asks[0]["message"]["to"], e.asks[0]["message"]["text"]), (["张三"], "我晚点到"))
        self.assertIn("按 enter", self.asked[0][-1]["text"])
        self.assertTrue(self.asked[0][1]["image_url"]["url"].startswith("data:image/png"))

    def test_no_means_it_is_not_sent(self):
        e = self.make(self.note(), answers=[False])
        (ok, said), = self.do(e, self.ENTER)
        self.assertEqual((ok, e.d.typed), (False, []))
        self.assertTrue(said.startswith("已拦截：用户没有同意发给“张三”"), said)

    def test_enter_that_sends_nothing_is_not_asked_about(self):
        e = self.make(self.note(None, "", sends=False))
        self.do(e, dict(do="type", text="王芳"), self.ENTER)
        self.assertEqual((self.said, e.d.typed), ([], ["王芳", "enter"]))
        self.assertIn("前一步刚输入了“王芳”", self.asked[0][-1]["text"])

    def test_only_where_messages_are_written(self):
        for window, there in ((("预算.xlsx - Excel", "excel"), False), (("天气 - Microsoft Edge", "msedge"), False), (("WhatsApp - Google Chrome", "chrome"), True),
                              (("收件箱 - QQ邮箱", "msedge"), True), (("微信账单.xlsx - Excel", "excel"), False)):
            self.window, self.asked = window, []
            self.do(self.make(self.note()), self.ENTER)
            self.assertEqual(bool(self.asked), there, window)

    def test_other_keys_that_send(self):
        for keys, there in (("ctrl+enter", True), ("alt+s", True), ("shift+enter", False), ("ctrl+v", False)):
            self.asked = []
            self.do(self.make(self.note()), dict(do="key", keys=keys))
            self.assertEqual(bool(self.asked), there, keys)

    def test_not_again_for_the_same_one(self):
        e = self.make(self.note(), self.note(text="到了"), self.note("李四"), self.note(), answers=["also", False])
        got = self.do(e, self.ENTER, self.ENTER, self.ENTER, self.ENTER)
        self.assertEqual(self.said, ["发给“张三”", "发给“李四”"])
        self.assertEqual([ok for ok, _ in got], [True, True, False, True])
        self.window = ("QQ", "qq")   # someone of that name elsewhere is someone else
        self.asked = []
        e.judge = self.make(self.note()).judge
        self.do(e, self.ENTER)
        self.assertEqual(self.said[2:], ["发给“张三”"])

    def test_a_group_is_the_same_with_another_member(self):
        e = self.make(self.note("爬山 (23)"), self.note("爬山（24）"), answers=["also"])
        self.do(e, self.ENTER, self.ENTER)
        self.assertEqual(self.said, ["发给“爬山”"])

    def test_what_cannot_be_read_is_asked_about_all_the_same(self):
        for raw in ("不知道", "{}", self.note(None), json.dumps(dict(sends="yes", to=["张三"]))):
            self.said = []
            e = self.make(raw)
            self.do(e, self.ENTER)
            self.assertEqual((self.said, e.asks[0]["message"]), (["按 enter（发送）"], {}), raw)

    def test_the_button_asks_the_same(self):
        e = self.make(self.note(), self.note(None, "", sends=False))
        e._view()
        e.nodes = [Node("发送", (110, 60, 150, 80)), Node("提交", (110, 90, 150, 110))]
        self.do(e, dict(do="click", target="发送"), dict(do="click", target="提交"))
        self.assertEqual(self.said, ["发给“张三”", "点击“提交”（发送）"])   # a form goes to nobody one could name

    def test_by_picture_too(self):
        O_AIM, O.AIM = O.AIM, False
        try:
            e = self.make(self.note())
            self.do(e, dict(do="look"), dict(do="click_at", img=1, x=100, y=100, name="发送按钮"))
        finally:
            O.AIM = O_AIM
        self.assertEqual((self.said, len(e.d.clicks)), (["发给“张三”"], 1))

    def test_another_chat_came_up_while_the_user_was_asked(self):
        plain = FakeDesk.capture

        def switched():
            e.d.capture = lambda: (Image.new("RGB", (2000, 1000), "gray"), plain(e.d)[1])
        self.meanwhile = switched
        for now, ok in ((self.note("李四"), False), ("看不清", False), (self.note(text="改过的字"), True)):
            e = self.make(self.note(), now)
            (got, said), = self.do(e, self.ENTER)
            self.assertEqual((got, bool(e.d.typed)), (ok, ok), now)
            self.assertFalse(said.startswith("已拦截"), said)   # the user did not say no

    def test_a_line_end_in_what_is_typed(self):
        e = self.make(self.note())
        self.do(e, dict(do="type", text="我晚点到\n"))
        self.assertEqual((self.said, e.d.typed), (["发给“张三”"], ["我晚点到", "\n"]))
        e = self.make(self.note(), answers=[False])
        (ok, said), = self.do(e, dict(do="type", text="我晚点到\n"))
        self.assertEqual((ok, e.d.typed), (False, ["我晚点到"]))
        self.assertIn("已经在输入框里", said)

    def test_a_button_that_deletes_is_asked_about_though_nothing_is_sent(self):
        for name in ("删除", "永久关闭", "立即安装"):
            for keys in ("enter", "ctrl+enter"):
                e = self.make(self.note(None, "", sends=False), answers=[False])
                e.d.button = (name, False)
                self.said.clear()
                (ok, said), = self.do(e, dict(do="key", keys=keys, times=3))
                self.assertEqual((ok, e.d.typed, len(self.said)), (False, [], 1))
                self.assertIn(name, self.said[0])
                self.assertIn("连按 3 次", self.said[0])
        e = self.make(self.note(), answers=[False])   # nor does it matter that messages to someone are agreed to
        e.agreed.add((self.window[1], "张三"))
        e.d.button = ("删除", False)
        self.said.clear()
        self.assertEqual((self.do(e, dict(do="key", keys="enter"))[0][0], len(self.said)), (False, 1))
        e = self.make(self.note(None, "", sends=False))   # any other button is as it was
        e.d.button = ("表情", False)
        self.said.clear()
        self.assertEqual((self.do(e, dict(do="key", keys="enter"))[0][0], self.said), (True, []))

    def test_a_chat_that_looks_like_a_terminal_still_tells_the_message(self):
        e = self.make(self.note())
        e.d.path = ["输入框", "#console - Slack"]
        self.said.clear()
        self.do(e, dict(do="key", keys="enter"))
        self.assertEqual((self.said, e.d.typed), (["发给“张三”"], ["enter"]))
        e = self.make(self.note(None, "", sends=False), answers=[False])   # one that sends nothing may run something
        e.d.path = ["输入框", "#console - Slack"]
        self.said.clear()
        self.assertFalse(self.do(e, dict(do="key", keys="enter"))[0][0])
        self.assertIn("运行", self.said[0])

    def test_a_tab_before_the_line_end_may_lead_to_a_button(self):
        e = self.make(self.note(None, "", sends=False))
        def typed(text):
            e.d.typed.append(text)
            e.d.button = ("删除", False)
        e.d.type = typed
        (ok, said), = self.do(e, dict(do="type", text="主题\t\n"))
        self.assertEqual((ok, e.d.typed), (False, ["主题\t"]))
        self.assertIn("焦点到了“删除”按钮上，没有按回车", said)

    def test_half_a_message_is_not_sent(self):
        e = self.make(self.note())
        (ok, said), = self.do(e, dict(do="type", text="第一行\n第二行"))
        self.assertEqual((ok, self.said, e.d.typed), (False, [], ["第一行"]))
        self.assertIn("剪贴板", said)
        e = self.make(self.note(None, "", sends=False))   # the body of a mail
        self.assertEqual(self.do(e, dict(do="type", text="你好：\n第一行\n第二行")), [(True, "已输入")])
        self.assertEqual((self.said, e.d.typed, len(self.asked)), ([], ["你好：", "\n第一行\n第二行"], 2))

    def test_the_users_own_rules(self):
        with tempfile.TemporaryDirectory() as t:
            home = Path(t)
            (home/"rules").mkdir()
            write = lambda name, x: (home/name).write_text(json.dumps(x, ensure_ascii=False), "utf8")
            write(O.RULE_FILE, [dict(what="不许发消息", names=["发送"], keys=["enter"], then="block")])
            e = self.make(home=home)
            self.assertIn("不许发消息", self.do(e, self.ENTER)[0][1])
            self.assertIn("不许发消息", self.do(e, dict(do="type", text="好\n"))[0][1])
            self.assertEqual((self.asked, e.d.typed), ([], []))
            write(O.RULE_FILE, [dict(what="发消息先问", names=["发送"], keys=["enter"], then="ask")])
            self.do(self.make(self.note(), home=home), self.ENTER)
            self.assertEqual(self.said, ["发给“张三”"])
            write(O.RULE_FILE, [])
            write(O.OFF_FILE, dict(off=["send"]))
            self.asked, self.said = [], []
            e = self.make(home=home)
            self.do(e, self.ENTER, dict(do="type", text="好\n好"))
            self.assertEqual((self.asked, self.said, e.d.typed), ([], [], ["enter", "好\n好"]))


class Memory(unittest.TestCase):
    def setUp(self):
        self.patched = O.title, O.desk.exe_of
        O.title = {1: "test.xlsx - Excel", 2: "test.pptx - PowerPoint", 3: "other.xlsx - Excel"}.get
        O.desk.exe_of = {1: "excel", 2: "powerpnt", 3: "excel"}.get
        self.tmp = tempfile.TemporaryDirectory()
        self.home = Path(self.tmp.name)
        for name, text in {"偏好.md": "称呼我老王", "flows/签到.md": "# 每天早上签到\n...", "flows/查快递.md": "查快递流程",
                           "apps/excel/经验.md": "表头在第 2 行", "apps/powerpnt/联系人.md": "PPT 里的秘密",
                           "rules/rules.json": "[]"}.items():
            (self.home/name).parent.mkdir(parents=True, exist_ok=True)
            (self.home/name).write_text(text, "utf8")

    def tearDown(self):
        O.title, O.desk.exe_of = self.patched
        self.tmp.cleanup()

    def make(self):
        tools = type("T", (), dict(shown_roots=[self.home], shown_protected=[]))()
        e = O.DeskEx(None, FakeDesk(1), FakeOverlay(), tools, self.home, others=[FakeDesk(2), FakeDesk(3)])
        e.on = lambda fn, *args: asyncio.sleep(0, fn(*args))
        return e

    def test_a_memory_written_during_the_task_asks_the_user_first(self):
        e, answers = self.make(), [False, True]
        e.confirm = lambda what: answers.pop(0)
        e.tools.write = lambda path, content: "已写入"
        write = {"do": "write", "path": str(self.home/"偏好.md"), "content": "叫她静静"}
        ok, note, _ = asyncio.run(e.tool(write))
        self.assertFalse(ok)
        self.assertIn("不要再写", note)
        self.assertEqual(asyncio.run(e.tool(write)), (True, "已写入", False))
        self.assertIn("偏好.md）：叫她静静", e.asks[0]["what"])
        outside = dict(write, path=str(self.home.parent/"笔记.md"))   # files outside the memory folder ask nothing
        self.assertEqual(asyncio.run(e.tool(outside)), (True, "已写入", False))
        self.assertEqual(len(e.asks), 2)

    def test_index_writes_each_folder_once(self):
        doc = self.make().actions_doc
        self.assertIn("称呼我老王", doc)
        self.assertIn("M\\flows\\：\n- 查快递.md：查快递流程\n- 签到.md：# 每天早上签到", doc)
        self.assertNotIn("rules.json", doc)
        self.assertIn("软件：excel。它的记忆，首行和这次要做的事对得上的，动手前先 read：\nM\\apps\\excel\\：\n- 经验.md：表头在第 2 行", doc)
        self.assertTrue(doc.endswith("表头在第 2 行"))   # what differs by app stands last: the rest stays cached
        self.assertNotIn("PPT 里的秘密", doc)   # only once PowerPoint comes up

    def test_app_memory_comes_with_the_switch_once(self):
        e = self.make()
        ok, note, _ = asyncio.run(e.act({"do": "use", "window": "PowerPoint"}, []))
        self.assertTrue(ok)
        self.assertIn("软件：powerpnt。它的记忆，首行和这次要做的事对得上的，动手前先 read：\nM\\apps\\powerpnt\\：\n- 联系人.md：PPT 里的秘密", note)
        self.assertNotIn("它的记忆", asyncio.run(e.act({"do": "use", "window": "other"}, []))[1])  # Excel told
        self.assertEqual(list(e.recalled), ["excel", "powerpnt"])

    def test_an_app_without_memory_is_told_where_to_write(self):
        shutil.rmtree(self.home/"apps")
        self.assertIn("暂无，要记时写在 M\\apps\\excel\\ 下", self.make().actions_doc)

    def test_review_writes_experience_and_proposes_the_rest(self):
        e = self.make()
        notes = e.remember({"items": [
            {"kind": "经验", "path": "M\\apps\\excel\\经验.md", "text": "筛选在“数据”选项卡", "why": "找了两次"},
            {"kind": "偏好", "path": "偏好.md", "text": "合计一律写成“总计”", "why": "用户改口两次"},
            {"kind": "经验", "path": "偏好.md", "text": "经验只能放在 apps 下"},
            {"kind": "偏好", "path": "rules/rules.json", "text": "x"},
            {"kind": "偏好", "path": "../外面.md", "text": "x"},
            {"kind": "流程", "path": "flows/a.md"}]})
        self.assertEqual(notes[0], "经验写入 apps/excel/经验.md")
        self.assertTrue(notes[1].startswith("提案 "))
        self.assertTrue(all("未写入" in n for n in notes[2:]))
        mem = (self.home/"apps/excel/经验.md").read_text("utf8")
        self.assertTrue(mem.startswith("表头在第 2 行\n筛选在“数据”选项卡\n（模型自记，"))
        self.assertEqual((self.home/"偏好.md").read_text("utf8"), "称呼我老王")   # proposals wait for the user
        proposal = next((self.home/"提案").iterdir()).read_text("utf8")
        self.assertIn("位置：偏好.md\n来源：用户改口两次\n内容：\n合计一律写成“总计”", proposal)
        self.assertNotIn("总计", self.make().actions_doc)   # nor are they listed
        self.assertEqual(e.remember({"items": "x"}), ["复盘输出格式不对"])

    def test_session_reviews_once_the_task_ends(self):
        e = self.make()
        e.view = lambda: asyncio.sleep(0, "界面")
        replies = ['{"intent":"x","plan":[],"act":null,"mark":null}',
                   '{"items":[{"kind":"经验","path":"apps/excel/经验.md","text":"新经验"}]}']
        seen = []

        async def model(messages, think, sink=None):
            seen.append(messages[-1]["content"])
            return dict(raw=replies.pop(0))
        s = Session("看看", e, model, idle_s=0.01)
        asyncio.run(s.run())
        self.assertTrue(seen[-1].startswith("【复盘】"))
        self.assertIn("新经验", (self.home/"apps/excel/经验.md").read_text("utf8"))
        self.assertEqual(s.log[-1]["notes"], ["经验写入 apps/excel/经验.md"])

    def test_no_memory_without_tools(self):
        e = O.DeskEx(None, FakeDesk(1), home=self.home)
        self.assertNotIn("它的记忆", e.actions_doc)
        self.assertEqual(e.recalled, {})


class Handoff(unittest.TestCase):
    def test_picture_goes_with_the_result(self):
        e = ex()
        e.view = lambda: asyncio.sleep(0, "- 文档 \"画板测试\"")
        replies = iter([
            json.dumps(dict(intent="画圆", done_when="-", plan=["看一下"], act={"do": "look"}, mark=None)),
            '{"do":"done"}'])

        async def model(messages, think):
            return dict(raw=next(replies))
        s = Session("画个圆", e, model, idle_s=0.01)
        status = asyncio.run(s.run())
        self.assertEqual(status, "done")
        pictured = [m for m in s.trunk if isinstance(m["content"], list)]
        self.assertEqual(len(pictured), 1)
        text, image = pictured[0]["content"]
        self.assertIn("已截图", text["text"])
        self.assertTrue(text["text"].endswith("当前界面：无变化"))   # the same view as the task start
        self.assertTrue(image["image_url"]["url"].startswith("data:image/png"))
        self.assertEqual(e.images, [])   # sent once, not again


class Folding(unittest.TestCase):
    def uri(self, w, h):
        e = ex()
        e._keep(Image.new("RGB", (w, h)), RECT, "high" if max(w, h) > 1024 else "low")
        return e.images[-1]

    def test_picture_tokens(self):
        from core import picture_tokens
        self.assertEqual(picture_tokens(self.uri(1600, 955)), 1600*955//1650)
        self.assertEqual(picture_tokens(self.uri(512, 306)), 180)

    def test_pictures_past_the_budget_fold_at_the_next_slow_call(self):
        import core
        s = Session("画", ex(), None)
        s.plan = 200   # enough calls left for a fold to pay at the real price
        saved, core.SOFT_TOKENS = core.SOFT_TOKENS, 4*930
        self.addCleanup(setattr, core, "SOFT_TOKENS", saved)
        big = self.uri(1600, 955)   # ~926 tokens: four fit, a fifth does not
        for i in range(5):
            s.ex._keep(Image.new("RGB", (1600, 955)), RECT, "high")
            s.pictured(big)
            s.add("user", [dict(type="text", text=f"第{i}步"), dict(type="image_url", image_url=dict(url=big))])
        s.compact(False)   # past the soft limit only: a fast call leaves the trunk alone
        self.assertEqual(sum(isinstance(m["content"], list) for m in s.trunk), 5)
        s.compact(True)
        kept = [m["content"][0]["text"] for m in s.trunk if isinstance(m["content"], list)]
        self.assertEqual(kept, ["第2步", "第3步", "第4步"])   # the last three messages stay as they are
        self.assertEqual(s.trunk[1]["content"], "第0步\n（图 1 已折叠，要看就重新 look）")
        self.assertEqual(s.ex.folded, {1, 2})   # the executor no longer takes coordinates on those pictures


class Pixels(unittest.TestCase):
    """Pixels stand in for the view in windows read mostly through pictures."""

    def test_regions_are_grouped_and_ordered(self):
        a = Image.new("L", (400, 200), 255)
        b = a.copy()
        b.paste(0, (10, 10, 30, 30))      # small
        b.paste(0, (200, 100, 300, 180))  # large
        m = O.pixels.mask(a, b)
        found = O.pixels.regions(m)
        self.assertEqual(len(found), 2)
        self.assertEqual(found[0][0], [192, 96, 304, 192])   # grid cells of 16 around the large one
        self.assertEqual(found[0][1], 100*80)
        self.assertIsNone(O.pixels.mask(a, Image.new("L", (10, 10))))

    def test_noise_and_a_caret_are_still(self):
        a = Image.new("L", (400, 200), 200)
        b = a.copy()
        b.paste(200+O.pixels.NOISE-1, (0, 0, 400, 200))   # faint shading everywhere
        self.assertEqual(O.pixels.count(O.pixels.mask(a, b)), 0)
        b.paste(0, (50, 50, 52, 70))   # a caret
        self.assertLessEqual(O.pixels.count(O.pixels.mask(a, b)), O.pixels.STILL_PX)

    def changing(self):
        e = ex()
        e.sparse = True
        paint = []
        base = e.d.capture

        def capture(hwnd=None):
            img, rect = base()
            for color, box in paint:
                img.paste(color, box)
            return img, rect
        e.d.capture = capture
        return e, paint

    def test_change_is_placed_on_the_newest_picture_and_read(self):
        e, paint = self.changing()
        e._look()   # picture 1: 2000x1000 sent as 1024x512
        e.reader.lines = [dict(text="已保存", box=[2, 2, 60, 20], score=0.99)]
        asyncio.run(e.act({"do": "key", "keys": "ctrl+s"}, ["保存"]))
        paint.append(((0, 0, 0), (1600, 960, 1760, 992)))   # a status line appears
        self.assertTrue(asyncio.run(e.motion()))
        self.assertFalse(asyncio.run(e.motion()))   # nothing moved since
        note = asyncio.run(e.changes())
        self.assertIn("画面：变了约", note)
        self.assertIn("1 处：图 1 上 [819, 492, 901, 508]", note)
        self.assertIn("文字：已保存", note)
        self.assertEqual(asyncio.run(e.changes()), "")   # told once

    def test_no_change_and_still_moving(self):
        e, paint = self.changing()
        asyncio.run(e.act({"do": "key", "keys": "enter"}, []))
        asyncio.run(e.motion())
        self.assertEqual(asyncio.run(e.changes()), "\n画面：没有变化")
        asyncio.run(e.act({"do": "key", "keys": "space"}, []))
        paint.append(((0, 0, 255), (0, 0, 100, 100)))
        asyncio.run(e.motion())
        paint[-1] = ((0, 255, 0), (0, 0, 100, 100))   # a video keeps playing when settle gives up
        asyncio.run(e.motion())
        note = asyncio.run(e.changes())
        self.assertIn("仍在变化：窗口内 [0, 0, 112, 112]", note)   # no picture yet: the window's own pixels
        self.assertIn("可能是动画或视频", note)

    def test_large_change_is_not_read(self):
        e, paint = self.changing()
        asyncio.run(e.act({"do": "key", "keys": "pgdn"}, []))
        paint.append(((0, 0, 0), (0, 0, 2000, 900)))
        asyncio.run(e.motion())
        self.assertIn("范围大，文字没读", asyncio.run(e.changes()))
        self.assertEqual(e.reader.sizes, [])

    def test_windows_with_a_tree_are_not_told(self):
        e, paint = self.changing()
        e.sparse = False
        asyncio.run(e.act({"do": "key", "keys": "enter"}, []))
        self.assertIsNone(e.watch)
        asyncio.run(e.act({"do": "key", "keys": "enter", "check": "low"}, []))   # watched for the picture, not told
        paint.append(((0, 0, 0), (0, 0, 500, 500)))
        self.assertTrue(asyncio.run(e.motion()))
        self.assertEqual(asyncio.run(e.changes()), "")

    def test_click_reads_the_text_under_the_point(self):
        e = ex()
        e.sparse = True
        e._look()
        # The crop is 240x48 around screen (1100, 600); the label sits over the point.
        e.reader.lines = [dict(text="删除", box=[100, 14, 140, 34], score=0.98),
                          dict(text="复制", box=[200, 14, 236, 34], score=0.98)]
        ok, note = e._click_at({"do": "click_at", "img": 1, "x": 512, "y": 282, "name": "编辑按钮"}, "")
        self.assertFalse(ok)   # the model called it something else; the pixels say delete
        self.assertIn("删除", note)
        self.assertEqual(e.d.clicks, [])
        e.reader.lines = [dict(text="另存为", box=[140, 14, 200, 34], score=0.98)]   # beside an icon at the point
        ok, note = e._click_at({"do": "click_at", "img": 1, "x": 512, "y": 282, "name": "另存为"}, "")
        self.assertTrue(ok)
        self.assertIn("点位上的字：另存为", note)
        e.reader.lines = [dict(text=O.real.PRIVATE[0], box=[100, 14, 140, 34], score=0.98)]
        ok, note = e._click_at({"do": "click_at", "img": 1, "x": 512, "y": 282, "name": "头像"}, "")
        self.assertNotIn(O.real.PRIVATE[0], note)

    def test_what_the_user_clicked_is_read_where_the_view_names_nothing(self):
        e = ex()
        e._view()
        e.sparse = True
        e.eyed = dict(hwnd=1, frame=e.snap(), shown={})
        e.reader.lines = [dict(text="图层", box=[100, 14, 140, 34], score=0.98)]
        frames, snap = [], e.snap

        async def go():
            e.snap = lambda wide=False: frames.append(1) or snap(wide)
            first = e.touch("单击", (1100, 600))
            again = e.touch("单击", (1100, 600))
            self.assertEqual((e.touch("单击", (5, 5)), e.touch("滚轮", None), e.touch("key", "打字")), ("单击窗口外", "滚轮", "打字"))
            await asyncio.sleep(O.PEEK_S+0.1)
            self.assertEqual(len(frames), 1)   # one picture for what came in one go, for the next click to be read from
            self.assertEqual(e.peeked[0], 1)
            told = await e.named([first, "打字", again])
            e.reader.lines = []
            blank = await e.named([e.touch("右键", (1100, 600))])
            many = [e.touch("单击", (1100, 600)) for _ in range(O.TOUCHES_READ+3)]
            self.assertEqual(len(e.touch_shots), O.TOUCHES_READ)
            return told, blank, await e.named(many)
        told, blank, many = asyncio.run(go())
        self.assertEqual(told, ["单击“图层”", "打字", "单击“图层”"])
        self.assertEqual(blank, ["右键（没认出是什么）"])
        self.assertEqual(set(many), {"单击（没认出是什么）"})
        e.sparse = False
        self.assertNotIn("处）", e.touch("单击", (1100, 600)))

    def test_settle_waits_for_pixels(self):
        class Ex:
            def __init__(self):
                self.moves = [True, True, False, False, False, False]

            async def view(self):
                return "空"

            async def motion(self):
                return self.moves.pop(0) if self.moves else False
        s = Session.__new__(Session)
        s.ex, s.inbox, s.covered = Ex(), [], False
        asyncio.run(s.settle())
        self.assertLessEqual(len(s.ex.moves), 1)   # it kept polling until the pixels stopped for SETTLE_MS

    def test_settle_waits_longer_for_a_first_change(self):
        class Ex:
            def __init__(self, moves):
                self.moves = moves

            async def view(self):
                return "空"

            async def motion(self):
                return self.moves.pop(0) if self.moves else False
        took = {}
        for case, moves in (("still", []), ("changed", [True])):
            s = Session.__new__(Session)
            s.ex, s.inbox, s.covered = Ex(moves), [], False
            start = time.monotonic()
            asyncio.run(s.settle())
            took[case] = time.monotonic()-start
        self.assertGreaterEqual(took["still"], 0.38)   # nothing changed yet: an app may be about to redraw
        self.assertLess(took["changed"], took["still"])   # once it changed, a short quiet spell is enough


class Pointer(unittest.TestCase):
    """Right and modifier clicks, the wheel, hovering and dragging."""

    def setUp(self):
        O.HOVER_S = 0

    def tearDown(self):
        O.HOVER_S = 1.0

    def test_formats(self):
        ok = lambda a, vision=True: O.valid_pointer(a, vision)
        self.assertTrue(ok({"do": "scroll", "target": "幻灯片", "dir": "up", "times": 5, "with": "ctrl"}))
        self.assertTrue(ok({"do": "hover", "img": 1, "x": 3, "y": 4}))
        self.assertFalse(ok({"do": "hover", "img": 1, "x": 3, "y": 4}, vision=False))
        self.assertFalse(ok({"do": "scroll", "target": "幻灯片", "dir": "sideways"}))
        self.assertFalse(ok({"do": "scroll", "target": "幻灯片", "with": "win"}))
        self.assertFalse(ok({"do": "scroll", "target": "幻灯片", "times": 50}))
        self.assertFalse(ok({"do": "hover"}))
        self.assertTrue(ok({"do": "drag", "img": 1, "from": [1, 2], "to": [3, 4], "name": "圆"}))
        self.assertFalse(ok({"do": "drag", "img": 1, "from": [1, 2], "to": [3], "name": "圆"}))
        self.assertFalse(ok({"do": "drag", "img": 1, "from": [1, 2], "to": [3, 4]}))   # what is dragged?
        self.assertTrue(O.valid({"do": "click", "target": "A", "right": True}))
        self.assertTrue(O.valid({"do": "click", "target": "A", "with": "Control+Shift"}))
        self.assertFalse(O.valid({"do": "double", "target": "A", "right": True}))
        self.assertFalse(O.valid({"do": "click", "target": "A", "with": "ctrl+ctrl"}))
        self.assertFalse(O.valid_vision({"do": "click_at", "img": 1, "x": 1, "y": 1, "name": "画布", "with": "f1"}))

    def test_right_and_modifier_clicks_by_name(self):
        e = ex()
        e.in_popup = lambda n: False
        e.nodes = [Node("删除", (200, 60, 220, 80)), Node("幻灯片 2", (110, 300, 300, 400), "列表项")]
        self.assertEqual(e._act({"do": "click", "target": "删除", "right": True}, ""), (True, "已右键点击"))
        ok, note = e._act({"do": "click", "target": "删除", "with": "ctrl"}, "")
        self.assertTrue(note.startswith("已拦截"))   # still a click on 删除
        self.assertEqual(e._act({"do": "click", "target": "幻灯片 2", "with": "shift+ctrl"}, ""),
                         (True, "已按住 ctrl+shift 点击"))
        self.assertEqual(e.d.clicks, [("删除", False, True), ("幻灯片 2", False, False, "ctrl", "shift")])

    def test_right_click_by_picture(self):
        e = ex()
        e._look(None, "high")
        ok, note = e._click_at({"do": "click_at", "img": 1, "x": 800, "y": 400, "name": "发送按钮", "right": True}, "")
        self.assertTrue(ok)   # opens a menu, sends nothing
        self.assertEqual(e.d.clicks[-1], (1100, 550, False, "right"))
        self.assertIn("已右键点击", note)

    def test_scroll_and_hover(self):
        e = ex()
        e.nodes = [Node("幻灯片", (110, 300, 310, 700), "列表")]
        ok, note, _ = asyncio.run(e.act({"do": "scroll", "target": "幻灯片", "dir": "down", "times": 2}, []))
        self.assertEqual((ok, note), (True, "已滚轮向下 2 格"))
        self.assertEqual(e.d.clicks[-1], ("wheel", 210, 500, -2, False))
        e._look(None, "high")
        ok, note, _ = asyncio.run(e.act({"do": "scroll", "img": 1, "x": 800, "y": 400, "dir": "up", "with": "ctrl"}, []))
        self.assertEqual(note, "已按住 ctrl 滚轮向上 3 格")
        self.assertEqual(e.d.clicks[-1], ("wheel", 1100, 550, 3, False, "ctrl"))
        asyncio.run(e.act({"do": "scroll", "target": "幻灯片", "dir": "right"}, []))
        self.assertEqual(e.d.clicks[-1], ("wheel", 210, 500, 3, True))
        ok, note, _ = asyncio.run(e.act({"do": "hover", "img": 1, "x": 800, "y": 400}, []))
        self.assertTrue(ok)
        self.assertEqual(e.d.clicks[-1], ("hover", 1100, 550))
        ok, note, _ = asyncio.run(e.act({"do": "hover", "target": "没有这个"}, []))
        self.assertFalse(ok)
        ok, note, _ = asyncio.run(e.act({"do": "hover", "img": 1, "x": 1700, "y": 400}, []))
        self.assertIn("宽 1600 高 800", note)

    def test_drag_reads_both_ends_and_checks_the_drop(self):
        e = ex()
        e.sparse = True
        e.in_popup = lambda n: False
        e._look(None, "high")
        e.reader.lines = [dict(text="圆", box=[110, 14, 130, 34], score=0.9)]
        a = {"do": "drag", "img": 1, "from": [800, 400], "to": [400, 200], "name": "把圆拖到左上", "with": "shift"}
        ok, note, _ = asyncio.run(e.act(a, []))
        self.assertTrue(ok)
        self.assertEqual(e.d.clicks[-1], ("drag", 1100, 550, 600, 300, "shift"))
        self.assertIn("已按住 shift 拖动。起点：点位上的字：圆；终点：点位上的字：圆", note)
        self.assertIn("效果未核对", note)
        e.reader.lines = [dict(text="回收站", box=[100, 14, 150, 34], score=0.9)]
        ok, note, _ = asyncio.run(e.act(dict(a, name="把文件拖走"), []))
        self.assertFalse(ok)
        self.assertIn("拖进回收站是删除", e.asks[-1]["what"])
        self.assertEqual(len([c for c in e.d.clicks if c[0] == "drag"]), 1)
        ok, note, _ = asyncio.run(e.act({"do": "drag", "img": 1, "from": [800, 400], "to": [1700, 0], "name": "圆"}, []))
        self.assertFalse(ok)

    def test_drag_on_a_picture_that_is_not_there(self):
        e = ex()
        e.judge = lambda *a: self.fail("nothing to judge")
        ok, note, _ = asyncio.run(e.act({"do": "drag", "img": 9, "from": [1, 2], "to": [3, 4], "name": "圆"}, []))
        self.assertFalse(ok)
        self.assertIn("没有图 9", note)

    def test_drag_needs_pictures(self):
        e = O.DeskEx(None, FakeDesk(), vision=False)
        self.assertNotIn('"do":"drag"', e.actions_doc)
        self.assertIn('"do":"scroll"', e.actions_doc)


class Aim(unittest.TestCase):
    """Before a click on a picture, a model that has not seen the task says what the marked point is on."""

    def setUp(self):
        self.asked = []   # what the judge was sent

    def tearDown(self):
        O.AIM = True

    def window(self, says=(), on_judge=None):
        """An executor whose window can be repainted and moved, with a judge that gives these replies in turn."""
        e, paint, frame = ex(), [], [RECT]
        base = e.d.capture
        replies = iter(says)

        def capture(hwnd=None):
            img, rect = base()
            for color, box in paint:
                img.paste(color, box)
            return img, rect

        async def judge(messages, think):
            self.asked.append((messages, think))
            if on_judge:
                on_judge()
            return dict(raw=next(replies), usage={"prompt_tokens": 500})
        e.d.capture = capture
        e.d.frame_rect = lambda: frame[0]
        e.judge, e.frame = judge, frame
        e._look()   # 1024x512 for the 2000x1000 window: about 2 screen pixels each
        asyncio.run(e.picture())   # sent with that look's result
        e.nodes = []
        return e, paint

    A = {"do": "click_at", "img": 1, "x": 538, "y": 282, "name": "红方块"}   # screen (1150, 600)
    YES = '{"on":"红色方块","match":true}'
    NO = '{"on":"空白处","match":false}'

    def test_a_match_clicks_without_sending_pictures(self):
        e, _ = self.window([self.YES])
        ok, note, _ = asyncio.run(e.act(self.A, []))
        self.assertTrue(ok)
        self.assertIn("点前核对：十字落在红色方块", note)
        self.assertEqual(e.d.clicks, [("hover", 1150, 600), (1150, 600, False)])   # pointer there first
        self.assertIsNone(asyncio.run(e.picture()))   # the task's model gets no pictures
        messages, think = self.asked[0]
        self.assertEqual(think, "off")
        parts = messages[0]["content"]
        self.assertEqual([p["type"] for p in parts], ["text", "image_url", "image_url", "text"])
        self.assertEqual(parts[0]["text"], O.AIM_ASK)   # the same every time, first: cached
        self.assertIn("“红方块”", parts[3]["text"])
        self.assertNotIn("画个圆", json.dumps(messages, ensure_ascii=False))   # nothing of the task
        self.assertEqual(e.judged, [dict(name="红方块", kind="click_at", on="十字落在红色方块", match=True,
                                         usage={"prompt_tokens": 500}, ms=None)])

    D = {"do": "drag", "img": 1, "from": [538, 282], "to": [600, 300], "name": "在第二行第三格里画圆"}
    DRAG_YES = '{"from":"第二行第三格左上","to":"第二行第三格右下","match":true}'
    DRAG_NO = '{"from":"第二行第二格左上","to":"第二行第二格右下","match":false}'

    def test_a_drag_is_judged_with_both_ends_marked(self):
        e, _ = self.window([self.DRAG_YES])
        ends = []
        real = O.scaled
        O.scaled = lambda img, detail, *pts: ends.append((detail, len(pts))) or real(img, detail, *pts)
        self.addCleanup(setattr, O, "scaled", real)
        ok, note, _ = asyncio.run(e.act(self.D, []))
        self.assertTrue(ok, note)
        self.assertIn("拖前核对：起点落在第二行第三格左上，终点落在第二行第三格右下", note)
        self.assertEqual(ends, [("mid", 2), ("low", 2)])   # start and end on both; the whole window at mid
        parts = self.asked[0][0][0]["content"]
        self.assertEqual(parts[0]["text"], O.AIM_DRAG_ASK)
        self.assertIn("“在第二行第三格里画圆”", parts[3]["text"])
        self.assertEqual([c[0] for c in e.d.clicks], ["hover", "drag"])

    def test_a_drag_the_judge_rejects_is_not_done(self):
        e, _ = self.window([self.DRAG_NO])
        ok, note, _ = asyncio.run(e.act(self.D, []))
        self.assertFalse(ok)
        self.assertIn("没有拖动：拖前核对认为起点落在第二行第二格左上", note)
        self.assertNotIn("drag", [c[0] for c in e.d.clicks])
        self.assertEqual(len(asyncio.run(e.picture())), 2)

    def test_a_change_at_the_drag_end_while_judging_stops_it(self):
        paint = []
        e, paint = self.window([self.DRAG_YES], on_judge=lambda: paint.append(((0, 0, 255), (1162, 576, 1182, 596))))
        ok, note, _ = asyncio.run(e.act(self.D, []))
        self.assertFalse(ok)
        self.assertIn("画面变了", note)
        self.assertNotIn("drag", [c[0] for c in e.d.clicks])

    def test_the_judge_sees_the_whole_window_and_a_marked_close_up(self):
        e, _ = self.window([self.YES])
        shots = []
        real = O.scaled
        O.scaled = lambda img, detail, point=None, to=None: shots.append((img.size, point)) or real(img, detail, point, to)
        self.addCleanup(setattr, O, "scaled", real)
        asyncio.run(e.act(self.A, []))
        (whole, p1), (close, p2) = shots
        self.assertEqual(whole, (2000, 1000))
        self.assertEqual(p1, (1050, 550))   # the point in the window
        self.assertEqual(close, (234, 234))   # 60 picture pixels each way, about 117 screen pixels
        self.assertEqual(p2, (117, 117))

    def test_marks_stay_out_of_the_frame(self):
        from PIL import Image
        frame = Image.new("RGB", (O.DETAIL["low"], 300), "red")   # already at the level's size: not resized
        O.scaled(frame, "low", (100, 100), (200, 200))
        self.assertEqual(frame.getcolors(), [(frame.width*frame.height, (255, 0, 0))])

    def test_a_mismatch_does_not_click_and_shows_the_model(self):
        e, _ = self.window([self.NO])
        ok, note, _ = asyncio.run(e.act(self.A, []))
        self.assertFalse(ok)
        self.assertIn("十字落在空白处，不是“红方块”", note)
        self.assertEqual([c for c in e.d.clicks if c[0] != "hover"], [])
        self.assertEqual(len(asyncio.run(e.picture())), 2)
        self.assertIn("附图 2（整个窗口）和图 3", note)
        self.assertEqual(e.pics[2][0], RECT)

    def test_an_asked_click_is_judged_before_the_user_is_asked(self):
        e, _ = self.window([self.NO, self.YES])
        answers = [True]
        e.confirm = lambda what: answers.pop(0)
        a = {"do": "click_at", "img": 1, "x": 538, "y": 282, "name": "删除按钮"}
        ok, _, _ = asyncio.run(e.act(a, []))
        self.assertFalse(ok)
        self.assertEqual(e.asks, [])   # the user is not asked about a point that is not the one named
        ok, _, _ = asyncio.run(e.act(a, []))
        self.assertTrue(ok)
        self.assertEqual(len(e.asks), 1)
        self.assertEqual(len(self.asked), 2)

    def test_a_user_block_is_refused_without_judging(self):
        e, _ = self.window()
        e.rules = [dict(what="不许删", names=["删除"], then="block")]
        ok, _, _ = asyncio.run(e.act({"do": "click_at", "img": 1, "x": 538, "y": 282, "name": "删除按钮"}, []))
        self.assertFalse(ok)
        self.assertEqual(self.asked, [])
        self.assertEqual(e.d.clicks, [])

    def test_switched_off_nothing_is_judged(self):
        e, _ = self.window()
        O.AIM = False
        ok, _, _ = asyncio.run(e.act(self.A, []))
        self.assertTrue(ok)
        self.assertEqual(self.asked, [])

    def test_the_same_spot_is_not_judged_twice_while_it_looks_the_same(self):
        e, paint = self.window([self.YES, self.YES, self.YES])
        asyncio.run(e.act(self.A, []))
        ok, note, _ = asyncio.run(e.act({**self.A, "x": 540}, []))   # a few screen pixels off
        self.assertTrue(ok)
        self.assertIn("这一处刚核对过", note)
        self.assertEqual(len(self.asked), 1)
        asyncio.run(e.act({**self.A, "name": "第二个红方块"}, []))   # named otherwise
        self.assertEqual(len(self.asked), 2)
        asyncio.run(e.act({**self.A, "x": 600}, []))   # elsewhere
        self.assertEqual(len(self.asked), 3)
        self.assertEqual(sum(1 for j in e.judged if j.get("seen")), 1)

    def test_a_spot_that_changed_is_judged_again(self):
        e, paint = self.window([self.YES, self.YES])
        asyncio.run(e.act(self.A, []))
        paint.append(((0, 0, 255), (1040, 540, 1060, 560)))
        asyncio.run(e.act(self.A, []))
        self.assertEqual(len(self.asked), 2)

    def test_a_look_that_would_show_nothing_new(self):
        e, paint = self.window([])
        look = lambda **a: asyncio.run(e.act(dict(do="look", **a), []))[1]
        n = len(e.pics)
        zoom = dict(img=1, box=[500, 250, 620, 370], detail="high")
        self.assertIn("已截图", look(**zoom))
        self.assertIn(f"和图 {n+1} 一样", again := look(**zoom))
        self.assertIn("屏幕原来的清晰度", again)
        self.assertIn("一样", look(**dict(zoom, box=[505, 255, 615, 365])))   # moved a little
        self.assertIn("已截图", look(img=1, box=[100, 100, 220, 220]))   # elsewhere
        paint.append(((0, 0, 255), (1040, 540, 1060, 560)))
        self.assertIn("已截图", look(**zoom))
        self.assertEqual(len(e.pics), n+3)

    def test_a_rejected_click_comes_with_a_picture_the_size_points_are_read_off(self):
        e, _ = self.window([self.NO])
        n = len(e.pics)
        self.assertFalse(asyncio.run(e.act(self.A, []))[0])
        self.assertEqual(e.pics[n+1][1], (1024, 512))

    def test_a_mismatch_is_not_remembered(self):
        e, _ = self.window([self.NO, self.YES])
        asyncio.run(e.act(self.A, []))
        ok, _, _ = asyncio.run(e.act(self.A, []))
        self.assertTrue(ok)
        self.assertEqual(len(self.asked), 2)

    def test_a_fresh_close_up_needs_no_judge(self):
        e, _ = self.window([self.YES])
        e._look([500, 250, 620, 370], "high", 1)   # zoomed in: picture 2 is finer than the screen
        ok, note, _ = asyncio.run(e.act({**self.A, "img": 2, "x": 100, "y": 100}, []))
        self.assertTrue(ok)
        self.assertEqual(self.asked, [])
        asyncio.run(e.act({**self.A, "img": 2, "x": 100, "y": 100}, []))   # something was done since: judged
        self.assertEqual(len(self.asked), 1)

    def test_a_change_at_the_point_while_judging_stops_the_click(self):
        paint = []
        e, paint = self.window([self.YES], on_judge=lambda: paint.append(((0, 0, 255), (1040, 540, 1060, 560))))
        ok, note, _ = asyncio.run(e.act(self.A, []))
        self.assertFalse(ok)
        self.assertIn("画面变了", note)
        self.assertEqual([c for c in e.d.clicks if c[0] != "hover"], [])

    def test_a_point_that_keeps_changing_is_clicked_and_said(self):
        e, _ = self.window([self.YES])
        flips = iter([(0, 0, 255), (0, 255, 0), (255, 255, 0)])
        base = e.d.capture

        def capture(hwnd=None):   # a video under the point: different on every frame
            img, rect = base()
            img.paste(next(flips, (9, 9, 9)), (1040, 540, 1060, 560))
            return img, rect
        e.d.capture = capture
        ok, note, _ = asyncio.run(e.act(self.A, []))
        self.assertTrue(ok)
        self.assertIn("一直在变", note)

    def test_an_unreadable_judge_lets_the_click_go_and_says_so(self):
        e, _ = self.window(["看不清"])
        ok, note, _ = asyncio.run(e.act(self.A, []))
        self.assertTrue(ok)
        self.assertIn("核对没做成", note)

    def test_without_a_judge_the_click_goes(self):
        e, _ = self.window()
        e.judge = None
        ok, _, _ = asyncio.run(e.act(self.A, []))
        self.assertTrue(ok)

    def test_a_moved_window_voids_its_pictures(self):
        e, _ = self.window()
        e.frame[0] = (150, 50, 2150, 1050)
        ok, note, _ = asyncio.run(e.act(self.A, []))
        self.assertFalse(ok)
        self.assertIn("移动过", note)
        self.assertEqual(e.d.clicks, [])

    def preview(self, e, paint, size=20):
        """The app draws an eraser-size square under the pointer, wherever it is."""
        hover = e.d.hover

        def moved(x, y):
            paint[:] = [((255, 255, 255), (x-RECT[0]-size, y-RECT[1]-size, x-RECT[0]+size, y-RECT[1]+size))]
            return hover(x, y)
        e.d.hover = moved

    def sent(self, i):
        """The colour at the middle of the close-up the judge was sent in its i-th call."""
        import base64
        import io
        from PIL import Image
        url = self.asked[i][0][0]["content"][2]["image_url"]["url"]
        img = Image.open(io.BytesIO(base64.b64decode(url.split(",")[1]))).convert("RGB")
        return img.getpixel((img.width//2, img.height//2))

    def test_what_the_app_draws_under_the_pointer_does_not_hide_the_target(self):
        e, paint = self.window([self.YES])
        bare = e.d.capture()[0].convert("RGB").getpixel((1050, 550))
        self.preview(e, paint)
        ok, note, _ = asyncio.run(e.act(self.A, []))
        self.assertTrue(ok, note)
        self.assertEqual(len(self.asked), 1)
        self.assertNotEqual(bare, (255, 255, 255))
        self.assertEqual(self.sent(0), bare)   # not the white square

    def test_a_rejected_spot_the_pointer_changed_is_judged_as_it_is_now(self):
        e, paint = self.window([self.NO, self.YES])   # a button that shows only under the pointer
        self.preview(e, paint)
        ok, note, _ = asyncio.run(e.act(self.A, []))
        self.assertTrue(ok, note)
        self.assertEqual(len(self.asked), 2)
        self.assertEqual(self.sent(1), (255, 255, 255))
        self.assertIn("十字落在红色方块", note)

    def test_rejected_before_and_after_is_not_done(self):
        for act, no in ((self.A, self.NO), (self.D, self.DRAG_NO)):
            for again in (no, "看不清"):   # a second reply that makes no sense does not lift the rejection
                self.asked.clear()
                e, paint = self.window([no, again])
                self.preview(e, paint)
                ok, note, _ = asyncio.run(e.act(act, []))
                self.assertFalse(ok)
                self.assertEqual(len(self.asked), 2)
                self.assertEqual({c[0] for c in e.d.clicks}, {"hover"})
                self.assertEqual(len(asyncio.run(e.picture())), 2)

    # ---------- a list of steps ----------
    def test_a_list_judges_the_frame_before_the_pointer_moved(self):
        e, paint = self.window([self.NO, self.YES, self.YES])
        self.preview(e, paint, 60)   # wide enough to cover the second point as well
        bare = e.d.capture()[0].convert("RGB").getpixel((1050, 550))
        ok, note, _ = self.steps(e, dict(self.A), dict(self.A, x=self.A["x"]+5))[0]
        self.assertTrue(ok, note)
        self.assertEqual([self.sent(i) for i in range(3)], [bare, bare, (255, 255, 255)])

    def steps(self, e, *acts):
        """The steps judged ahead and done in turn, as core.Session.execute_list does."""
        async def go():
            await e.begin(list(acts))
            out = [await e.act(a, []) for a in acts]
            e.finish()
            return out
        return asyncio.run(go())

    def test_a_list_is_judged_at_once_and_done_in_order(self):
        e, _ = self.window([self.YES, self.YES])
        order = []

        async def judge(messages, think):
            k = len(order)
            order.append(("asked", k))
            await asyncio.sleep([0.01, 0.1][k])
            order.append(("judged", k))
            return dict(raw=self.YES)
        e.judge = judge
        click = e.d.click_at
        e.d.click_at = lambda *a, **k: (order.append(("clicked", None)), click(*a, **k))
        out = self.steps(e, dict(self.A), dict(self.A, x=self.A["x"]+100))
        self.assertTrue(all(ok for ok, _, _ in out), out)
        self.assertEqual([k for k, _ in order], ["asked", "asked", "judged", "clicked", "judged", "clicked"])

    def test_a_spot_an_earlier_step_changed_is_judged_once_more(self):
        e, paint = self.window([self.YES, self.YES, self.YES])
        click = e.d.click_at

        def lit(*a, **k):
            click(*a, **k)
            if not paint:   # the first click lights up where the second goes
                paint.append(((0, 0, 255), (0, 0, 3000, 3000)))
        e.d.click_at = lit
        out = self.steps(e, dict(self.A), dict(self.A, x=self.A["x"]+100))
        self.assertTrue(all(ok for ok, _, _ in out), out)
        self.assertEqual(len(self.asked), 3)

    def test_a_menu_that_sticks_out_of_the_window(self):
        e, _ = self.window([self.YES])
        main, frame = e.d.capture, e.d.frame_rect
        l, t, r, b = RECT
        menu = (r-40, b-60, r+80, b+100)
        e.d.tops = lambda: [1, 2]
        e.d.capture = lambda h=None: (Image.new("RGB", (120, 160), (0, 0, 255)), menu) if h else main()
        e.d.frame_rect = lambda h=None: menu if h else frame()
        saved = O.desk.desktop_rect
        self.addCleanup(setattr, O.desk, "desktop_rect", saved)
        O.desk.desktop_rect = lambda: (0, 0, 9000, 9000)
        self.assertEqual(e.snap()[1], RECT)   # what is compared keeps its size
        img, rect = e.snap(True)
        self.assertEqual((rect, img.size), ((l, t, r+80, b+100), (r+80-l, b+100-t)))
        self.assertEqual((img.getpixel((r+70-l, b+90-t)), img.getpixel((5, b+90-t))), ((0, 0, 255), (128, 128, 128)))
        e._look(None, "high")
        self.assertEqual(e.eyed["frame"][0].size, (r-l, b-t))
        n = len(e.pics)
        shot, size = e.pic(n)
        x, y = [round(v*size[0]/(shot[2]-shot[0])) for v in (r+20-l, b+50-t)]
        ok, note, _ = asyncio.run(e.act({"do": "click_at", "img": n, "x": x, "y": y, "name": "撤回"}, []))
        self.assertTrue(ok, note)
        self.assertTrue(abs(e.d.clicks[-1][0]-r-20) <= 2 and abs(e.d.clicks[-1][1]-b-50) <= 2, e.d.clicks)
        ok, note, _ = asyncio.run(e.act({"do": "click_at", "img": n, "x": 5, "y": size[1]-5, "name": "空处"}, []))
        self.assertIn("不在窗口里", note)
        O.desk.desktop_rect = lambda: (0, 0, r+10, b+10)   # no further than the screen
        self.assertEqual(e.snap(True)[1], (l, t, r+10, b+10))

    def test_a_change_while_our_windows_step_aside_stops_the_click(self):
        for act, name in ((self.A, "click_at"), (self.D, "drag")):
            e, paint = self.window([self.YES if name == "click_at" else self.DRAG_YES])
            do = getattr(e.d, name)

            def slow(*a, do=do, paint=paint, **k):
                paint.append(((0, 0, 255), (0, 0, 3000, 3000)))
                return do(*a, **k)
            setattr(e.d, name, slow)
            ok, note, _ = asyncio.run(e.act(dict(act), []))
            self.assertFalse(ok)
            self.assertIn("画面变了，未执行", note)
            self.assertEqual({c[0] for c in e.d.clicks}, {"hover"})

    def test_two_pictures_go_with_one_result_and_fold_together(self):
        import core
        e = ex()
        s = Session("画", e, None)
        saved, core.PICTURE_COUNT = core.PICTURE_COUNT, 3
        self.addCleanup(setattr, core, "PICTURE_COUNT", saved)
        for i in range(5):   # the first result carries two pictures, like an aim
            for _ in range(2 if i == 0 else 1):
                e._look(None, "low")
            urls = asyncio.run(e.picture())
            for u in urls:
                s.pictured(u)
            s.add("user", [dict(type="text", text=f"第{i}步"), *(dict(type="image_url", image_url=dict(url=u))
                                                                  for u in urls)])
        first = s.trunk[1]
        self.assertEqual(len(first["content"]), 3)
        self.assertGreater(s.tokens(first), 2*170)
        s.compact(False)   # six pictures past a limit of three: the hard fold
        self.assertEqual(first["content"], "第0步\n（图 1 已折叠，要看就重新 look）\n（图 2 已折叠，要看就重新 look）")
        self.assertEqual(e.folded, {1, 2, 3})

if __name__ == "__main__":
    unittest.main()
