"""Offline checks of the rules and memory files the front-end also writes. Run from this folder:
../../.lab/env/office/Scripts/python.exe -m unittest test_rules"""
import json
from pathlib import Path
import sys
import tempfile
import types
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import office as O  # noqa: E402

SEND = dict(what="不许发送", names=["发送"], then="block", note="页面写的")
SAVE = dict(what="不许保存", names=["保存"], keys=["ctrl+s"], then="block")
PRINT = dict(what="不许打印", names=["打印"], then="block")
SHIPPED = "apps/excel/空单元格(Excel)必读.md"


class Base(unittest.TestCase):
    def setUp(self):
        self.patched = O.title, O.desk.exe_of
        self.window = ("预算.xlsx - Excel", "excel")
        O.title, O.desk.exe_of = lambda h: self.window[0], lambda h: self.window[1]
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.home = Path(tmp.name)
        self.answer, self.meanwhile = True, None

    def tearDown(self):
        O.title, O.desk.exe_of = self.patched

    def confirm(self, what):
        if self.meanwhile:
            self.meanwhile()
        return self.answer

    def write(self, name, content, enc="utf8"):
        p = self.home/name
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(content if isinstance(content, str) else json.dumps(content, ensure_ascii=False), enc)

    def rules(self, *rules):
        self.write(O.RULE_FILE, list(rules))

    def saved(self):
        return json.loads((self.home/O.RULE_FILE).read_text("utf8"))

    def make(self, home=True, tools=False, guides=None):
        tools = types.SimpleNamespace(shown_roots=[self.home], shown_protected=[]) if tools else None
        return O.DeskEx(None, types.SimpleNamespace(hwnd=1), None, tools, self.home if home else None, vision=False,
                        confirm=self.confirm, guides=guides)

    def add(self, e, what="不许打印", names=("打印",)):
        return e._rule(dict(do="rule", what=what, names=list(names)))


class Rules(Base):
    def test_a_rule_switched_off(self):
        self.rules(SEND, dict(SAVE, off=True))
        e = self.make()
        self.assertIn("1. 不许发送\n2. 不许保存（已关闭）", e.actions_doc)
        self.assertIsNone(e.gate("x", ["保存"], ["ctrl+s"]))
        self.assertIn("不许发送", e.gate("x", ["发送"]))

    def test_default_rules_switched_off(self):
        self.assertEqual([r["id"] for r in O.DEFAULT_RULES], ["send", "delete", "close", "run", "excel-delete"])
        self.answer = False
        e = self.make()
        self.assertTrue(e.gate("x", ["发送"]))
        self.write(O.OFF_FILE, {"off": ["send", "excel-delete", "没有这条"]})
        self.assertIsNone(e.gate("x", ["发送"]))
        self.assertIsNone(e.gate("x", keys=["ctrl+-"]))
        self.assertTrue(e.gate("x", ["删除"]))
        for bad in ("{", "[]", '{"off": "send"}', '{"off": [["send"]]}', "{}"):
            self.write(O.OFF_FILE, bad)
            self.assertTrue(e.gate("x", ["发送"]), bad)
            self.assertTrue(self.make().gate("x", ["发送"]), bad)

    def test_a_change_on_the_page_holds_at_once(self):
        e = self.make()
        self.assertIsNone(e.gate("x", ["保存"]))
        self.rules(SAVE)
        self.assertIn("不许保存", e.gate("x", ["保存"]))
        (self.home/O.RULE_FILE).unlink()
        self.assertIsNone(e.gate("x", ["保存"]))

    def test_an_unchanged_file_is_not_parsed_again(self):
        self.rules(SAVE)
        e, read = self.make(), []
        real, O.json.loads = O.json.loads, lambda s: read.append(s) or real(s)
        try:
            e.gate("x", ["保存"])
            self.assertEqual(read, [])
        finally:
            O.json.loads = real

    def test_adding_keeps_what_the_page_wrote(self):
        self.rules(SEND)
        e = self.make()
        self.assertEqual(self.add(e), (True, "已记下规则 2：不许打印"))
        self.assertEqual(self.saved(), [SEND, PRINT])
        self.rules(dict(SEND, off=True), SAVE, PRINT)
        ok, note = self.add(e, "不许剪切", ["剪切"])
        self.assertTrue(ok)
        self.assertIn("已记下规则 4：不许剪切。用户改过规则，现有规则：\n1. 不许发送（已关闭）\n2. 不许保存", note)
        self.assertEqual(self.saved()[:3], [dict(SEND, off=True), SAVE, PRINT])
        self.assertEqual([p.name for p in (self.home/"rules").iterdir()], ["rules.json"])

    def test_dropping_goes_by_what_the_model_was_told(self):
        self.rules(SEND, SAVE)
        e = self.make()
        self.rules(PRINT, SEND, dict(SAVE, off=True))   # number 2 is another rule by now
        ok, note = e._rule(dict(drop=2))
        self.assertEqual((ok, e.asks[-1]["what"]), (True, "删除规则“不许保存”"))
        self.assertIn("现有规则：\n1. 不许打印\n2. 不许发送", note)
        self.assertEqual(self.saved(), [PRINT, SEND])
        self.assertEqual(e._rule(dict(drop=2)), (True, "已删除规则“不许发送”"))   # by the new numbers

    def test_dropping_a_rule_that_is_gone_or_edited(self):
        self.rules(SEND, SAVE)
        e = self.make()
        self.rules(SEND)
        ok, note = e._rule(dict(drop=2))
        self.assertTrue(not ok and "没有删除" in note and not e.asks)
        self.rules(dict(SEND, names=["发送", "提交"]))
        self.assertFalse(e._rule(dict(drop=1))[0])
        self.assertEqual(len(self.saved()), 1)
        self.assertIn("没有第 5 条规则", e._rule(dict(drop=5))[1])

    def test_a_change_while_the_user_is_asked(self):
        self.rules(SEND, SAVE)
        e = self.make()
        self.meanwhile = lambda: self.rules(PRINT, SEND, SAVE)
        self.assertTrue(e._rule(dict(drop=1))[0])
        self.assertEqual(self.saved(), [PRINT, SAVE])
        self.meanwhile = lambda: self.rules(PRINT)
        self.assertFalse(e._rule(dict(drop=2))[0])
        self.assertEqual(self.saved(), [PRINT])
        self.meanwhile, self.answer = None, False
        self.assertFalse(e._rule(dict(drop=1))[0])
        self.assertEqual(self.saved(), [PRINT])

    def test_a_damaged_file(self):
        self.answer = False
        for bad in ("[{", "{}", "[1]", '[{"names":["发送"]}]', '[{"what":"a","names":"发送"}]', ""):
            self.write(O.RULE_FILE, bad)
            e = self.make()
            self.assertIn("用户定的规则没有生效", e.actions_doc)
            self.assertTrue(e.gate("x", ["发送"]))   # the default rules hold
            for a in (dict(what="a", names=["b"]), dict(drop=1)):
                ok, note = e._rule(a)
                self.assertTrue(not ok and "读不出来" in note)
            self.assertEqual((self.home/O.RULE_FILE).read_text("utf8"), bad)
        self.rules(SAVE)
        self.assertIn("不许保存", e.gate("x", ["保存"]))   # mended
        self.write(O.RULE_FILE, "[{")
        self.assertIn("不许保存", e.gate("x", ["保存"]))   # the last good rules hold
        self.assertIn("仍按之前", e._rule(dict(drop=1))[1])
        self.assertEqual(len(e.notices), 2)
        self.write(O.RULE_FILE, b"\xff\xfe[".decode("latin1"), "latin1")   # not UTF-8
        self.assertIn("不许保存", e.gate("x", ["保存"]))

    def test_a_file_that_cannot_be_written(self):
        self.rules(SEND)
        e = self.make()

        def fail(*a):
            raise PermissionError
        real, O.os.replace = O.os.replace, fail
        try:
            ok, note = self.add(e)
        finally:
            O.os.replace = real
        self.assertTrue(not ok and "写不进去" in note)
        self.assertEqual((e.rules, self.saved()), ([SEND], [SEND]))
        self.assertEqual([p.name for p in (self.home/"rules").iterdir()], ["rules.json"])

    def test_a_rule_for_an_app_goes_by_title_or_process(self):
        e = self.make(home=False)
        for app, title, exe, hit in (("Excel", "a - Excel", "x", True), ("excel", "无标题", "excel", True),
                                     ("微信", "张三", "weixin", True), ("PowerPoint", "a", "powerpnt", True),
                                     ("Visual Studio Code", "a", "code", True), ("cloudmusic", "歌名", "cloudmusic", True),
                                     ("微信", "张三", "qq", False), ("Word", "a - Excel", "excel", False)):
            self.window = title, exe
            e.rules = [dict(SAVE, app=app)]
            self.assertEqual(bool(e.gate("x", ["保存"])), hit, app)
        self.answer, e.rules, self.window = False, [], ("无标题", "excel")
        self.assertTrue(e.gate("x", keys=["ctrl+minus"]))
        self.window = ("无标题", "chrome")
        self.assertIsNone(e.gate("x", keys=["ctrl+minus"]))

    def test_without_a_folder(self):
        e = self.make(home=False)
        self.assertEqual(self.add(e), (True, "已记下规则 1：不许打印"))
        self.assertIn("不许打印", e.gate("x", ["打印"]))
        self.assertEqual(e._rule(dict(drop=1)), (True, "已删除规则“不许打印”"))
        self.assertEqual(e.rules, [])


class Memory(Base):
    def review(self, e, path=SHIPPED, text="新经验"):
        return e.remember(dict(items=[dict(kind="经验", path=path, text=text)]))

    def test_byte_order_marks(self):
        self.write(O.RULE_FILE, [SAVE], "utf-8-sig")
        self.write(O.OFF_FILE, {"off": ["send"]}, "utf-8-sig")
        self.write("偏好.md", "叫我老王", "utf-8-sig")
        self.write("apps/excel/a.md", "表头在第 2 行", "utf-8-sig")
        e = self.make(tools=True)
        self.assertNotIn("\ufeff", e.actions_doc)
        self.assertIn("- a.md：表头在第 2 行", e.actions_doc)
        self.assertIn("不许保存", e.gate("x", ["保存"]))
        self.assertIsNone(e.gate("x", ["发送"]))

    def test_notes_on_a_shipped_file_go_beside_it(self):
        self.write(SHIPPED, "点空单元格\n")
        self.write("apps/excel/空单元格.md", "别的\n")
        self.write(O.STATE_FILE, dict(installed={SHIPPED: "ab"}, edited={}, seen=[]))
        e = self.make(tools=True)
        own = "apps/excel/空单元格(Excel)必读-自记.md"
        self.assertEqual(self.review(e), ["经验写入 " + own])
        self.review(e, "M\\" + SHIPPED.replace("/", "\\").replace("excel", "Excel"), "又一条")
        self.review(e, own, "第三条")
        self.assertEqual((self.home/SHIPPED).read_text("utf8"), "点空单元格\n")
        text = (self.home/own).read_text("utf8")
        self.assertTrue(text.startswith("新经验\n（模型自记，") and text.count("（模型自记，") == 3)
        self.assertEqual(self.review(e, "apps/excel/空单元格.md"), ["经验写入 apps/excel/空单元格.md"])
        self.assertIn("- 空单元格(Excel)必读.md：点空单元格\n- 空单元格(Excel)必读-自记.md（补充上一个文件）：新经验",
                      O.app_memory(self.home, "excel"))

    def test_half_a_character_does_not_empty_the_file(self):
        self.write("apps/excel/a.md", "表头在第 2 行\n")
        with self.assertRaises(UnicodeEncodeError):
            self.review(self.make(tools=True), "apps/excel/a.md", "新经验\ud83d")
        self.assertEqual((self.home/"apps/excel/a.md").read_text("utf8"), "表头在第 2 行\n")

    def test_guides_come_with_the_window_and_only_once(self):
        def guides(app, title):   # one process may have windows of several kinds, and one kind several apps
            kind = {"excel": "sheets", "et": "sheets", "wps": "shapes" if ".ppt" in title else "sheets"}.get(app)
            return {kind: f"{kind} 的做法", f"{kind}/{app}": f"{app} 的特点"} if kind else {}
        e = self.make(tools=True, guides=guides)
        self.assertTrue(e.actions_doc.split("软件：excel。它的记忆：")[1].endswith("\n\nsheets 的做法\n\nexcel 的特点"))
        def switch(title, app):
            self.window = title, app
            return e.recall(e.d)
        self.assertEqual(switch("a.xlsx - Excel", "excel"), "")
        self.assertTrue(switch("a.xls - WPS Office", "wps").endswith("\n\nwps 的特点"))
        self.assertEqual(switch("b.ppt - WPS Office", "wps"), "shapes 的做法\n\nwps 的特点")
        self.assertEqual(switch("b.ppt - WPS Office", "wps"), "")
        self.assertNotIn("做法", switch("c.txt", "notepad"))
        self.assertNotIn("shapes 的做法", e.review_doc)   # what is reviewed are the notes on the apps

    def test_no_guides_without_the_tools_they_need(self):
        self.assertNotIn("做法", self.make(guides=lambda app, title: {"sheets": "做法"}).actions_doc)

    def test_notes_are_filed_by_process_name_and_listed_one_by_one(self):
        e = self.make(tools=True)
        self.assertEqual(self.review(e, "apps/PowerPoint/经验.md", "# 移动形状：填坐标\n- 细节\n（模型自记，2026-12-30 画图时）"),
                         ["经验写入 apps/powerpnt/经验.md"])
        self.review(e, "apps/powerpnt/经验.md", "换图片：用右键菜单\n- 细节")
        self.assertFalse((self.home/"apps/PowerPoint").exists() and (self.home/"apps/PowerPoint").resolve().name == "PowerPoint")
        self.assertEqual((self.home/"apps/powerpnt/经验.md").read_text("utf8").count("（模型自记"), 2)
        self.assertIn("- 经验.md：移动形状：填坐标\n  - 换图片：用右键菜单", O.app_memory(self.home, "powerpnt"))
        self.assertNotIn("动手前", e.review_doc)   # nothing is done any more
        self.assertNotIn("换图片", e.review_doc)   # PowerPoint has not come up in this task
        e.recalled["powerpnt"] = ""
        self.assertIn("换图片", e.review_doc)   # as it is now, not as told earlier

    def test_without_a_readable_state_notes_are_appended(self):
        for state in (None, "{", "[]", '{"installed": 1}'):
            self.write(SHIPPED, "点空单元格\n")
            if state:
                self.write(O.STATE_FILE, state)
            self.assertEqual(self.review(self.make(tools=True)), ["经验写入 " + SHIPPED])


class Reading(unittest.TestCase):
    """A window is walked with elements of our own in place of its real ones."""
    def element(self, name, rect, kids=(), offscreen=False, focus=False):
        P = O.desk.P
        have = {P["name"]: name, P["ctype"]: 50007, P["offscreen"]: offscreen, P["focus"]: focus, P["password"]: False}
        return types.SimpleNamespace(
            GetCachedPropertyValue=have.get, CachedBoundingRectangle=types.SimpleNamespace(**dict(zip(("left", "top", "right", "bottom"), rect))),
            GetCachedChildren=lambda: types.SimpleNamespace(Length=len(kids), GetElement=lambda i: kids[i]))

    def test_what_is_offscreen_shows_only_in_an_open_list(self):
        d = O.desk.Desk.__new__(O.desk.Desk)
        d.nodes, d.seen, d.there, d.focus, d.me, d.hwnd, d.secrets = [], set(), False, set(), "", 1, set()
        item, away = self.element("宋体", (10, 20, 90, 40), offscreen=True), self.element("楷体", (10, 220, 90, 240), offscreen=True)
        opened = self.element("字体", (0, 0, 100, 200), (item, away), focus=True)
        shut = self.element("字号", (100, 0, 200, 200), (self.element("五号", (110, 20, 190, 40), offscreen=True),))
        d._walk(self.element("窗口", (0, 0, 300, 300), (opened, shut)), None, 0)
        self.assertEqual([n.name for n in d.nodes], ["窗口", "字体", "宋体", "字号"])


class StoreApps(unittest.TestCase):
    """Every store app shows in a window of the same process, which is not the app's own."""
    def setUp(self):
        self.running = {1: "applicationframehost", 2: "applicationframehost", 3: "systemsettings", 4: "calculatorapp", 5: "excel"}
        self.within, self.apart = {1: 3, 2: 4}, {}
        for name, fake in (("process", self.running.get), ("framed", self.within.get), ("detached", self.apart.get)):
            p = mock.patch.object(O.desk, name, fake)
            p.start()
            self.addCleanup(p.stop)

    def test_each_goes_by_its_own_name(self):
        self.assertEqual([O.desk.exe_of(h) for h in (1, 2, 5)], ["systemsettings", "calculatorapp", "excel"])

    def test_minimized_or_just_started_its_window_is_not_inside_yet(self):
        self.within.clear()
        self.apart[2] = 4
        self.assertEqual(O.desk.exe_of(2), "calculatorapp")

    def test_the_shared_name_is_never_given(self):
        self.within.clear()
        self.assertEqual(O.desk.exe_of(1), "")

    def test_names_people_use(self):
        self.assertEqual((O.APP_EXE["计算器"], O.APP_EXE["设置"]), ("calculatorapp", "systemsettings"))


if __name__ == "__main__":
    unittest.main()
