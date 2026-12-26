"""Offline checks of the host and the any-window executor: scripted model, stand-in desktop, no input sent."""
import asyncio
import inspect
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
import types
import unittest
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import host as H  # noqa: E402
import core  # noqa: E402
import executor as X  # noqa: E402
import mic as M  # noqa: E402
import models  # noqa: E402
from tools import Tools  # noqa: E402

core.SETTLE_MS = core.FIRST_MS = 100
core.POLL_MS = 20
core.QUIET_S = 0.2
core.RETRY_S = (0.02, 0.02)
H.IDLE_S = 0.2


def slow(act=None, mark=None, plan=("第一步", "第二步")):
    return json.dumps(dict(intent="目标", done_when="完成", plan=list(plan), act=act, mark=mark), ensure_ascii=False)


def click(t):
    return {"do": "click", "target": t}


DONE = '{"do":"done"}'


class Ex:
    """Clicks change the view. "发送" asks the user first, on a worker thread as the real one does."""
    actions_doc = ""

    def __init__(self, ui):
        self.ui, self.clicks, self.marks, self.extra = ui, [], [], ""
        self.d = types.SimpleNamespace(hwnd=7)

    async def view(self):
        return f"界面 {self.clicks} {self.extra}"

    async def act(self, a, words):
        t = a.get("target")
        if t == "发送" and not await asyncio.to_thread(self.ui.allow, "action", "点击“发送”？", "邮件"):
            return False, "已拦截：用户没有同意点击“发送”", False
        if t == "崩":
            raise RuntimeError("x")
        if t == "慢":
            await asyncio.sleep(0.5)
        self.clicks.append(t)
        return True, "已点击", False

    async def mark(self, m):
        self.marks.append(dict(m, placed="box" if m.get("target") else "text"))

    def name(self, hwnd):
        return "预算.xlsx - Excel"

    def app(self, hwnd):
        return "excel"


class Desk:
    def __init__(self):
        self.ex, self.log, self.session = [], [], None

    def app(self, hwnd):
        return {1: "weixin", 2: "excel"}[hwnd]

    async def open(self, ui, target, setup, model):
        await asyncio.sleep(0.02)
        self.ex.append(Ex(ui))
        return self.ex[-1]

    def watch(self, session, ex, asking):
        self.session = session

    def unwatch(self):
        self.log.append("unwatch")

    def halt(self):
        self.log.append("halt")

    def free(self):
        self.log.append("free")

    def chime(self):
        self.log.append("chime")


class Script:
    url = name = "x"

    def __init__(self, *replies):
        self.replies, self.asked = list(replies), []

    async def ask(self, messages, think, sink=None, purpose=None):
        self.asked.append(messages)
        raw = self.replies.pop(0)
        raw, delay = raw if isinstance(raw, tuple) else (raw, 0.02)
        await asyncio.sleep(delay)
        usage = dict(at=1, input=100, cached=60, output=20, ms=300, firstMs=100)
        self.note(usage)
        return dict(raw="", finish=raw) if raw.startswith(("http-", "network")) else dict(raw=raw)


class HostTest(unittest.TestCase):
    def play(self, script, *timed, key=True, setup=None):
        """Run a host with user messages at their times until all is quiet; returns it. A time may also be a phase:
        shortly after it is first shown."""
        async def main():
            self.sent, self.desk, self.model, self.early = [], Desk(), script, False
            waiting = {at: m for at, m in timed if isinstance(at, str)}

            def do(m):
                h.handle(m) if isinstance(m, dict) else m()

            def send(m):
                self.sent.append(m)
                if m["type"] == "status" and (more := waiting.pop(m["status"]["phase"], None)):
                    loop.call_later(0.05, do, more)

            def connect(s, note):
                script.note = note
                return script if key else None
            loop, start = asyncio.get_running_loop(), 0
            h = self.host = H.Host(send, self.desk, connect)
            h.handle(dict(type="setup", notify=dict(done=True, needed=True), **(setup or {})))
            for at, m in timed:
                if not isinstance(at, str):
                    loop.call_later(at, do, m)
                    start = max(start, at)
            await asyncio.sleep(start+0.1)
            for _ in range(200):
                if not h.busy() and not h.runs and not waiting and not self.early:
                    break
                await asyncio.sleep(0.05)
            else:
                self.fail(f"still busy: {h.status}")
        asyncio.run(main())
        return self.host

    def phases(self):
        out = []
        for m in self.sent:
            if m["type"] == "status" and (not out or out[-1] != m["status"]["phase"]):
                out.append(m["status"]["phase"])
        return out

    def items(self):
        return [(m["item"]["kind"], m["item"]["text"]) for m in self.sent if m["type"] == "item"]

    def yes(self, yes=True):
        def answer():
            asked = [m["confirms"] for m in self.sent if m["type"] == "confirms"][-1:]
            self.early = not (asked and asked[0])   # on a busy computer; unanswered it would hold the end of the test for good
            if self.early:
                return self.host.loop.call_later(0.05, answer)
            self.host.handle(dict(type="confirm", id=asked[0][0]["id"], yes=yes))
        return answer

    SAY = dict(type="say", text="做事")

    def test_a_task_from_start_to_end(self):
        h = self.play(Script(slow(click("A")), json.dumps(dict(click("B"), step=2, say="快好了")), DONE), (0, self.SAY))
        self.assertEqual(self.phases(), ["working", "done"])
        self.assertEqual(self.items(), [("user", "做事"), ("step", "点击“A”"), ("step", "点击“B”")])
        s = h.status
        self.assertEqual((s["outcome"], s["step"], "action" in s), ("ok", dict(index=2, total=2, title="第二步"), False))
        self.assertEqual((s["tokens"], s["tps"]), (dict(input=300, output=60, cached=180, cachedOf=300), 100))
        self.assertIn(dict(type="toast", title="做完了", text="做事"), self.sent)
        self.assertEqual(sum(m["type"] == "usage.record" for m in self.sent), 3)
        self.assertTrue(any(m["type"] == "status" and m["status"].get("target") == dict(title="预算.xlsx - Excel", app="excel") for m in self.sent))

    def test_a_permission_prompt_is_waited_for_and_told(self):
        # It comes up while the model is asked what to do after the click.
        h = self.play(Script(slow(click("A")), (json.dumps(click("B")), 1.5), slow(click("C")), DONE), (0, self.SAY),
                      (1.5, lambda: self.host.session.cover(True)), (3.5, lambda: self.host.session.cover(False)))
        self.assertEqual(self.desk.ex[0].clicks, ["A", "C"])
        self.assertIn("chime", self.desk.log)
        self.assertIn(("notice", "刚才 Windows 的权限确认，可能来自这一步：点击“A”"), self.items())
        self.assertIn("等你处理 Windows 的权限确认", [m["status"].get("action") for m in self.sent if m["type"] == "status"])
        self.assertIn("可能是这一步引起的", str(self.model.asked[2]))
        self.assertEqual(h.status["outcome"], "ok")

    def test_text_recognition_ends_with_the_task(self):
        closed = threading.Event()
        with mock.patch.object(Ex, "reader", types.SimpleNamespace(close=closed.set), create=True):
            self.play(Script(slow(click("A")), DONE), (0, self.SAY), ("working", lambda: self.assertFalse(closed.is_set())))
        self.assertTrue(closed.wait(5))
        closed.clear()
        with mock.patch.object(Ex, "reader", types.SimpleNamespace(close=closed.set), create=True):
            self.play(Script(slow(click("崩"))), (0, self.SAY))
        self.assertTrue(closed.wait(5))

    def test_no_key_no_task(self):
        h = self.play(Script(), (0, self.SAY), key=False)
        self.assertEqual((h.status["phase"], h.status["error"]["kind"], self.items()), ("error", "key", []))

    def test_words_while_it_starts_and_after_done(self):
        self.play(Script(slow(click("A")), DONE, slow(click("B")), DONE), (0, self.SAY), (0.01, dict(type="say", text="用 A")),
                  ("done", dict(type="say", text="再点 B")))
        self.assertIn("用 A", str(self.model.asked[0]))
        self.assertEqual(self.phases(), ["working", "done", "working", "done"])
        self.assertEqual(len(self.desk.ex), 1)   # still the same task
        self.assertEqual(self.desk.ex[0].clicks, ["A", "B"])

    def test_the_next_task_knows_what_was_said(self):
        m = Script(slow(click("A"), dict(text="改成红色了")), DONE, slow(click("B")), DONE)
        self.play(m, (0, self.SAY), (1.2, dict(type="say", text="还是蓝色吧")))
        self.assertEqual(len(self.desk.ex), 2)
        first = m.asked[2][1]["content"]
        for x in ("用户：做事", "助手：改成红色了", "助手做了：点击“A”", "用户：「还是蓝色吧」"):
            self.assertIn(x, first)
        self.assertEqual(first.count("还是蓝色吧"), 1)

    def test_another_conversation_right_after_done(self):
        m = Script(slow(click("A")), DONE, slow(click("B")), DONE)
        self.play(m, (0, self.SAY), ("done", lambda: (self.host.handle(dict(type="conversation", items=[dict(kind="user", text="别的事")], workspace="D:\\w")),
                                                         self.host.handle(dict(type="say", text="继续")))))
        first = m.asked[2][1]["content"]
        self.assertTrue("别的事" in first and "D:\\w" in first and "做事" not in first)
        self.assertNotIn(("notice", "已停止"), self.items())

    def test_a_task_of_the_first_steps_is_told_so_and_leaves_nothing_to_remember(self):
        for tour, asked in ((False, 3), (True, 2)):
            m = Script(slow(click("A")), DONE, '{"notes":[]}')
            with mock.patch.multiple(Ex, create=True, review_doc="有什么要记住", remember=lambda self, obj: []):
                self.play(m, (0, self.SAY), setup=dict(tour=tour))
            self.assertEqual((len(m.asked), H.TOUR in str(m.asked[0])), (asked, tour))

    def test_the_keys_as_the_user_has_set_them(self):
        for hotkey, hold, wanted in (
                (dict(kind="double", key="Ctrl"), dict(kind="key"), ("唤出键是双击 Ctrl，", "说话键是右 Ctrl，也可以双击 Ctrl、第二下按住，")),
                (dict(kind="combo", keys="Ctrl+Alt+Space"), dict(kind="combo", keys="Alt+T"), ("唤出键是 Ctrl+Alt+Space，", "说话键是 Alt+T，")),
                (dict(kind="double", key="Shift"), dict(kind="off"), ("唤出键是双击 Shift，", "说话键没有设，"))):
            told = H.keys(dict(hotkey=hotkey, hold=hold))
            for x in wanted:
                self.assertIn(x, told)
        self.assertEqual(H.keys(dict(hotkey=dict(kind="double", key="Ctrl"))), "")

    def test_nothing_of_the_old_task_shows_in_another_conversation(self):
        late = dict(input=1, output=1, cached=1, ms=5, firstMs=1)   # a request of the review that follows a task
        self.play(Script(slow(click("A")), DONE), (0, self.SAY), ("done", lambda: (
            self.host.handle(dict(type="conversation", items=[])), self.host.note(late, self.host.over))))
        self.assertEqual(self.phases(), ["working", "done"])
        self.assertEqual(self.sent[-1]["type"], "usage.record")

    def test_question_and_answer(self):
        h = self.play(Script(slow(None, dict(text="红还是蓝？")), slow(click("红")), DONE), (0, self.SAY), (0.8, dict(type="say", text="红")))
        self.assertEqual(self.phases(), ["working", "asking", "working", "done"])
        self.assertIn(("question", "红还是蓝？"), self.items())
        self.assertNotIn("question", h.status)

    def test_answer_beside_its_target_or_in_the_bar(self):
        h = self.play(Script(slow(None, dict(text="8", target="C4"), plan=())), (0, self.SAY))
        self.assertTrue(next(m["item"] for m in self.sent if m["type"] == "item" and m["item"]["kind"] == "reply")["marked"])
        self.assertNotIn("reply", h.status)
        h = self.play(Script(slow(None, dict(text="8"), plan=())), (0, self.SAY))
        self.assertEqual((h.status["reply"], h.status["phase"]), ("8", "done"))

    def test_confirm_yes_and_words_meanwhile(self):
        self.play(Script(slow(click("发送")), slow(click("B")), DONE), (0, self.SAY), (0.5, dict(type="say", text="然后点 B")),
                  (0.7, self.yes()))
        self.assertTrue(any(m["type"] == "status" and m["status"].get("held") == "然后点 B" and m["status"]["phase"] == "asking" for m in self.sent))
        self.assertEqual(self.desk.ex[0].clicks, ["发送", "B"])
        self.assertIn(("confirm", "点击“发送”？（邮件）"), self.items())
        self.assertIn("然后点 B", str(self.model.asked[1][-3:]))

    def test_a_confirmation_shows_while_it_is_written(self):
        act = json.dumps(dict(do="write", path="x", content="第一行\n第二行"), ensure_ascii=False)
        raw = '{"intent":"i","done_when":"d","plan":["一"],"act":'+act+'}'

        class Slow(Script):
            async def ask(self, messages, think, sink=None, purpose=None):
                if self.replies[0] is raw:
                    for i in range(0, len(raw), 8):
                        sink.append(raw[i:i+8])
                        await asyncio.sleep(0.06)
                return await super().ask(messages, think, sink, purpose)

        def preview(ex, a):
            return ("memory", "记住这条？", a["path"], a["content"]) if a.get("content") else None

        async def act_(ex, a, words):
            ok = await asyncio.to_thread(ex.ui.allow, "memory", "记住这条？", a["path"], a["content"])
            return ok, "好", False
        with mock.patch.object(Ex, "preview", preview, create=True), mock.patch.object(Ex, "act", act_):
            early = lambda: self.host.handle(dict(type="confirm", id=self.host.draft["id"], yes=True)) if self.host.draft else None
            self.play(Slow(raw, DONE), (0, self.SAY), (0.9, early), ("asking", self.yes()))
        shown = [m["confirms"] for m in self.sent if m["type"] == "confirms"]
        drafts = [c[0] for c in shown if c and c[0].get("draft")]
        self.assertGreater(len(drafts), 1)
        self.assertTrue(all("第一行\n第二行".startswith(c["detail"]) for c in drafts))
        last = next(c[0] for c in shown if c and not c[0].get("draft"))
        self.assertEqual((last["id"], last["detail"]), (drafts[0]["id"], "第一行\n第二行"))
        self.assertEqual({c["id"] for c in drafts}, {last["id"]})
        self.assertEqual(shown[-1], [])
        self.assertEqual([k for k, _ in self.items()].count("confirm"), 1)   # a draft takes no answer

    def test_a_draft_goes_when_the_user_speaks(self):
        raw = '{"do":"run","command":"dir'

        class Slow(Script):
            async def ask(self, messages, think, sink=None, purpose=None):
                if len(self.asked) == 0:
                    self.asked.append(messages)
                    sink.append(raw)
                    await asyncio.sleep(5)
                return await super().ask(messages, think, sink, purpose)
        with mock.patch.object(Ex, "preview", lambda ex, a: None, create=True):
            self.play(Slow(slow(None, plan=())), (0, self.SAY), (0.4, dict(type="say", text="算了")))
            self.assertEqual([m for m in self.sent if m["type"] == "confirms"], [])   # reviewed first: it may not be asked about
            self.play(Slow(slow(None, plan=())), (0, self.SAY), (0.4, dict(type="say", text="算了")), setup=dict(commands="ask"))
        shown = [m["confirms"] for m in self.sent if m["type"] == "confirms"]
        self.assertEqual([len(c) for c in shown], [1, 0])
        self.assertIn("dir", shown[0][0]["detail"])

    def answers(self, *replies, spot=lambda ex, m: [[1, 2, 3, 4]] if m.get("target") else [], during=()):
        """Play a task whose replies come in pieces; what was shown of marks, and the statuses."""
        class Slow(Script):
            async def ask(self, messages, think, sink=None, purpose=None):
                raw = self.replies.pop(0)
                for i in range(0, len(raw), 8):
                    sink.append(raw[i:i+8])
                    await asyncio.sleep(0.055)
                self.replies.insert(0, raw)
                return await super().ask(messages, think, sink, purpose)

        async def mark(ex, m):
            await Ex.shown(ex, m)
            if m.get("target"):
                await asyncio.to_thread(ex.ui.mark, (1, 2, 3, 4), m["text"])
        with mock.patch.object(Ex, "shown", Ex.mark, create=True), mock.patch.object(Ex, "mark", mark), mock.patch.object(Ex, "spot", spot, create=True):
            self.play(Slow(*replies), (0, self.SAY), *during)
        return [m for m in self.sent if m["type"].startswith("mark")], [m["status"] for m in self.sent if m["type"] == "status"]

    TEXT = "一共三张表，都已经核对过，没有问题。"

    def test_an_answer_shows_while_it_is_written(self):
        marks, states = self.answers(slow(None, dict(text=self.TEXT), plan=()))
        written = [s["reply"] for s in states if s.get("writing")]
        self.assertGreater(len(written), 2)
        self.assertTrue(all(self.TEXT.startswith(w) for w in written))
        self.assertEqual((states[-1]["reply"], "writing" in states[-1], marks), (self.TEXT, False, []))
        item = next(i for i, m in enumerate(self.sent) if m["type"] == "item" and m["item"]["kind"] == "reply")
        self.assertTrue(next(m for m in self.sent[item:] if m["type"] == "status")["status"]["reply"] == self.TEXT)
        self.assertEqual(self.items(), [("user", "做事"), ("reply", self.TEXT)])

    def test_a_mark_grows_in_its_place(self):
        marks, states = self.answers(slow(None, dict(target="A", text=self.TEXT), plan=()))
        self.assertEqual(marks[0], dict(type="mark.clear"))
        shown = [m["mark"] for m in marks[1:]]
        self.assertGreater(len(shown), 2)
        self.assertEqual({(m["id"], tuple(m["rect"])) for m in shown}, {(shown[0]["id"], (1, 2, 3, 4))})
        self.assertEqual(([m.get("draft") for m in shown[-2:]], shown[-1]["text"]), ([True, None], self.TEXT))
        self.assertFalse(any("reply" in s for s in states))

    def test_a_mark_whose_place_is_not_known_yet_waits(self):
        marks, states = self.answers(slow(None, dict(target="A", text=self.TEXT), plan=()), spot=lambda ex, m: None)
        self.assertEqual([m.get("mark", {}).get("text") for m in marks], [None, self.TEXT])

    def test_a_question_is_not_left_as_an_answer(self):
        _, states = self.answers(slow(None, dict(text="要改成 120 还是 1200？请告诉我")), DONE, during=[("asking", dict(type="stop"))])
        self.assertTrue(any(s.get("writing") for s in states))
        asking = next(s for s in states if s["phase"] == "asking")
        self.assertEqual((asking["question"]["text"], "reply" in asking, "writing" in asking), ("要改成 120 还是 1200？请告诉我", False, False))

    def test_files_are_links_only_where_they_can_be_clicked(self):
        text = "放在 [报告 (1).docx](E:/甲 乙/报告 (1).docx) 里，也看看 [说明](<D:\\a\\b.md>)。" + self.TEXT
        bare = "放在 报告 (1).docx 里，也看看 说明。" + self.TEXT
        marks, states = self.answers(slow(None, dict(target="A", text=text), plan=()))
        shown = [m["mark"]["text"] for m in marks[1:]]
        self.assertEqual(shown[-1], bare)
        self.assertFalse([t for t in shown if "](" in t])
        self.assertEqual(self.items()[-1], ("reply", text))
        self.assertEqual(states[-1]["reply"], text)   # there it can be
        _, states = self.answers(slow(None, dict(text=text), plan=()))
        self.assertEqual(states[-1]["reply"], text)
        _, states = self.answers(slow(None, dict(text=text)), DONE, during=[("asking", dict(type="stop"))])
        self.assertEqual(next(s for s in states if s["phase"] == "asking")["question"]["text"], text)
        self.assertEqual([m["text"] for m in self.sent if m["type"] == "toast"][0], bare)
        self.assertEqual(H.plain("[网页](https://a.example/b) [1] (E:/a)"), "[网页](https://a.example/b) [1] (E:/a)")

    def test_an_answer_cut_short_goes(self):
        for target in ({}, dict(target="A")):
            marks, states = self.answers(slow(None, dict(target, text=self.TEXT*10), plan=()), slow(None, plan=()), during=[(1.2, dict(type="say", text="算了"))])
            if target:
                self.assertEqual(marks[-1], dict(type="mark.clear", id=marks[1]["mark"]["id"]))
            else:
                self.assertTrue(any(s.get("writing") for s in states))
                said = next(i for i, m in enumerate(self.sent) if m["type"] == "item" and m["item"]["text"] == "算了")
                self.assertFalse(any("reply" in m["status"] for m in self.sent[said+2:] if m["type"] == "status"))
            self.assertFalse({"reply", "writing"} & set(states[-1]))

    def test_said_so_far(self):
        said = H.drafts.said
        for raw, whole in ((slow(None, dict(target="A", box=[1, 20, 3, 4], text="好😀\n“行”")), dict(target="A", box=[1, 20, 3, 4], text="好😀\n“行”")),
                           ('{"do":"mark","img":12,"text":"看"}', dict(img=12, text="看")), ('{"act":null,"mark":"只有话"}', dict(text="只有话"))):
            self.assertEqual(said(raw), whole)
            for i in range(len(raw)):
                if a := said(raw[:i]):
                    self.assertEqual(dict(a, text=""), dict(whole, text=""))
                    self.assertTrue(whole["text"].startswith(a["text"]))
        for raw in ('{"do":"click","target":"A"}', '{"mark":null,"act":null}', '{"say":"\\"mark\\":{\\"text\\":\\"x\\"}"}', '{"do":"mark","target":"A"}', '{"do":"mark"}'):
            self.assertIsNone(said(raw), raw)

    def test_written_so_far(self):
        w = H.drafts.written
        full = json.dumps(dict(do="edit", path="C:\\a", old='x"do":"run"', new="好😀\n"))
        self.assertEqual(w('{"act":'+full+"}"), dict(do="edit", path="C:\\a", old='x"do":"run"', new="好😀\n"))
        for i in range(len(full)):
            a = w(full[:i])
            if a:
                self.assertIn(a.get("path", "C:\\a"), "C:\\a")
                self.assertTrue("好😀\n".startswith(a.get("new", "")))
                json.dumps(a, ensure_ascii=False).encode("utf8")
        self.assertIsNone(w('{"do":"click","target":"A"}'))

    def test_confirm_no(self):
        self.play(Script(slow(click("发送")), slow(None, dict(text="好的，不发送"), plan=())), (0, self.SAY), (0.5, self.yes(False)))
        self.assertEqual(self.desk.ex[0].clicks, [])

    def test_confirms_in_a_row_are_counted(self):
        rows = [H.Future() for _ in range(4)]

        def ask(i):
            return lambda: self.host.wonder(None, H.card("action", f"{i}？", ""), rows[i], ("k2", f"a{i}"))
        self.play(Script(), (0, ask(0)), (0.05, ask(1)), (0.1, self.yes()), (0.15, ask(2)),
                  (0.2, lambda: self.host.withdraw(lambda job: job[1] == "a2")), (0.25, self.yes(False)), (0.3, ask(3)), (0.35, self.yes()))
        self.assertEqual([(m["done"], len(m["confirms"])) for m in self.sent if m["type"] == "confirms"],
                         [(0, 1), (0, 2), (1, 1), (1, 2), (1, 1), (0, 0), (0, 1), (0, 0)])
        self.assertEqual([r.result(0) for r in rows], [True, False, False, True])

    def test_stop_while_a_confirm_is_open_then_a_new_task(self):
        self.play(Script(slow(click("发送")), slow(click("B")), DONE), (0, self.SAY), (0.5, dict(type="stop")),
                  (0.55, dict(type="say", text="点 B")))
        self.assertEqual([e.clicks for e in self.desk.ex], [[], ["B"]])
        self.assertEqual([m for m in self.sent if m["type"] == "confirms"][-1]["confirms"], [])
        self.assertIn(("notice", "已停止"), self.items())
        self.assertNotIn("confirm", [k for k, _ in self.items()])

    def test_a_new_task_waits_for_the_last_action_of_the_stopped_one(self):
        self.play(Script(slow(click("慢")), slow(click("B")), DONE), (0, self.SAY), (0.25, dict(type="stop")),
                  (0.3, dict(type="say", text="点 B")))
        self.assertEqual([e.clicks for e in self.desk.ex], [["慢"], ["B"]])

    def test_stop_while_it_starts(self):
        h = self.play(Script(), (0, self.SAY), (0.01, dict(type="stop")))
        self.assertEqual((h.status["outcome"], self.model.asked), ("stopped", []))

    def test_words_that_only_say_to_stop(self):
        for words in ("停", "停！", "停止", "停吧", "先停", "先停止", "先停一下", "停下", "停下来", "快停", "停，停，停"):
            self.assertTrue(H.says_stop(words), words)
        for words in ("", "别停", "不要停", "不停", "停车", "停止播放", "暂停", "停了", "停不下来", "输入停止", "停在第三行", "先", "吧", "等一下", "同意"):
            self.assertFalse(H.says_stop(words), words)

    def test_stop_in_words_is_not_told_to_a_model(self):
        h = self.play(Script((slow(click("A")), 0.3), DONE), (0, self.SAY), (0.1, dict(type="input", focused=True, text=True)),
                      (0.2, dict(type="say", text="先停止")), (0.22, dict(type="input", focused=False, text=False)))
        self.assertEqual((h.status["outcome"], len(self.model.asked), self.desk.ex[0].clicks), ("stopped", 1, []))
        self.assertEqual(self.items(), [("user", "做事"), ("notice", "已停止")])
        h = self.play(Script(slow(click("发送")), DONE), (0, self.SAY), (0.5, dict(type="say", text="停")))   # with a question open
        self.assertEqual((h.status["outcome"], self.desk.ex[0].clicks, [m for m in self.sent if m["type"] == "confirms"][-1]["confirms"]), ("stopped", [], []))
        h = self.play(Script(slow(None, dict(text="红还是蓝？"))), (0, self.SAY), ("asking", dict(type="say", text="停吧。")))
        self.assertEqual((h.status["outcome"], len(self.model.asked)), ("stopped", 1))

    def test_stop_with_nothing_to_stop_is_a_wish_like_any_other(self):
        self.play(Script(slow(click("音乐")), DONE), (0, dict(type="say", text="停")))   # it may be the music
        self.assertEqual((self.desk.ex[0].clicks, self.items()[0]), (["音乐"], ("user", "停")))

    def test_an_error_without_a_task_can_be_put_away(self):
        h = self.play(Script(), (0, self.SAY), (0.1, dict(type="stop")), key=False)
        self.assertEqual((self.phases(), h.status), (["error", "idle"], dict(phase="idle")))

    def test_error_and_retry(self):
        self.play(Script(*["network:ConnectError"]*3, slow(click("A")), DONE), (0, self.SAY), (0.9, dict(type="retry")))
        self.assertEqual(self.phases(), ["working", "error", "working", "done"])
        error = next(m["status"]["error"] for m in self.sent if m["type"] == "status" and "error" in m["status"])
        self.assertEqual((error["kind"], error["canRetry"]), ("network", True))
        self.assertEqual(self.desk.ex[0].clicks, ["A"])

    def test_the_service_asks_to_wait(self):
        for after, told in ((0.3, "模型服务要求等 1 秒，到时自动重试"), (300, "请求太频繁，或额度用完了。模型服务要求等 5 分钟再试")):
            m = Script(slow(click("A")), DONE)
            first, ask = [dict(raw="", finish="http-429", after=after)], m.ask

            async def busy(*args, **more):
                return first.pop() if first else await ask(*args, **more)
            m.ask = busy
            self.play(m, (0, self.SAY), *([(0.5, dict(type="retry"))] if after > 1 else []))
            shown = [t for x in self.sent if x["type"] == "status" for t in (x["status"].get("notice"), (x["status"].get("error") or {}).get("text"))]
            self.assertIn(told, shown)
            self.assertEqual(self.desk.ex[0].clicks, ["A"])

    def test_a_crash_ends_the_task_not_the_host(self):
        stderr, sys.stderr = sys.stderr, open("nul", "w")
        try:
            self.play(Script(slow(click("崩")), slow(click("B")), DONE), (0, self.SAY), (0.8, dict(type="say", text="再来")))
        finally:
            sys.stderr.close()
            sys.stderr = stderr
        self.assertEqual(self.phases(), ["working", "done", "working", "done"])
        self.assertEqual(self.desk.ex[1].clicks, ["B"])

    def test_draft_pauses_and_sending_goes_on(self):
        self.play(Script((slow(click("A")), 0.5), slow(click("B")), DONE), (0, self.SAY), (0.25, dict(type="input", focused=True, text=False)),
                  (0.8, dict(type="input", focused=False, text=True)), (1.2, dict(type="say", text="改成 B")))
        paused = [m["status"]["pause"]["why"] for m in self.sent if m["type"] == "status" and m["status"].get("pause")]
        self.assertEqual(set(paused), {"typing"})
        self.assertEqual(self.desk.ex[0].clicks, ["B"])

    def test_cleared_draft_goes_on_by_itself(self):
        self.play(Script(slow(click("A")), DONE), (0, self.SAY), (0.05, dict(type="input", focused=True, text=False)),
                  (0.6, dict(type="input", focused=False, text=False)))
        self.assertEqual(self.desk.ex[0].clicks, ["A"])
        self.assertEqual(self.phases(), ["working", "paused", "working", "done"])

    def test_the_key_that_opens_the_box_is_no_takeover(self):
        self.play(Script((slow(click("A")), 0.6), slow(click("B")), DONE), (0, self.SAY), (0.1, lambda: self.desk.session.grab(None)),
                  (0.2, dict(type="input", focused=True, text=False)), (0.4, dict(type="say", text="改成 B")))
        paused = [m["status"]["pause"]["why"] for m in self.sent if m["type"] == "status" and m["status"].get("pause")]
        self.assertEqual(list(dict.fromkeys(paused)), ["touched", "typing"])

    def test_a_wait_that_is_over_is_not_shown_on(self):
        for end, text in (("met", "等到了，在想下一步"), ("timeout", "在想下一步")):
            async def wait_until(ex, a, stopped):
                return end == "met", "说明", end
            with mock.patch.object(Ex, "wait_until", wait_until, create=True):
                self.play(Script(slow(dict(do="wait", until="change")), (slow(click("A")), 0.2), DONE), (0, self.SAY))
            actions = [m["status"].get("action") for m in self.sent if m["type"] == "status"]
            wait = next(a for a in actions if a and a.endswith("画面变化"))
            self.assertEqual(list(dict.fromkeys(actions[actions.index(wait):]))[:3], [wait, text, "点击“A”"])
            self.assertIn(("step", wait), self.items())

    def test_a_change_seen_is_told_before_it_is_over(self):
        async def wait_until(ex, a, stopped):
            for on in (True, False, True):
                ex.noticed(on)
            return True, "说明", "met"
        with mock.patch.object(Ex, "wait_until", wait_until, create=True):
            self.play(Script(slow(dict(do="wait", until="change")), (slow(click("A")), 0.2), DONE), (0, self.SAY))
        actions = [m["status"].get("action") for m in self.sent if m["type"] == "status"]
        wait, seen = next(a for a in actions if a and a.endswith("画面变化")), "看到变化了，等它停下来"
        told = [a for i, a in enumerate(actions) if i == 0 or a != actions[i-1]]
        self.assertEqual(told[told.index(wait):][:5], [wait, seen, wait, seen, "等到了，在想下一步"])
        self.assertIn(("step", wait), self.items())

    def test_takeover_with_changes_waits_for_resume(self):
        def touch():
            self.desk.ex[0].extra = "用户改了"
            self.desk.session.grab("单击")
        self.play(Script(slow(click("A")), (json.dumps(click("C")), 0.6), slow(click("B")), DONE), (0, self.SAY), (0.4, touch),
                  (1.6, dict(type="resume")))
        paused = [m["status"]["pause"]["why"] for m in self.sent if m["type"] == "status" and m["status"].get("pause")]
        self.assertEqual(paused[0], "touched")
        self.assertEqual(paused[-1], "changed")
        self.assertEqual(self.desk.ex[0].clicks, ["A", "B"])

    def test_the_window_the_user_is_in_is_not_taken(self):
        def leave():
            async def away():
                return True
            self.desk.ex[0].away = away
            self.desk.session.grab(None)
        pauses = lambda: [m["status"]["pause"] for m in self.sent if m["type"] == "status" and m["status"].get("pause")]
        self.play(Script(slow(click("A")), (json.dumps(click("B")), 0.4), DONE), (0, self.SAY), (0.4, leave), (1.2, dict(type="resume")))
        self.assertEqual(pauses()[-1], dict(why="away", app="Excel"))
        self.assertEqual((self.desk.ex[0].clicks, self.phases()), (["A", "B"], ["working", "paused", "working", "paused", "working", "done"]))

    def test_a_noise_while_it_waits_for_the_window(self):
        def leave():
            async def away():
                return True
            self.desk.ex[0].away = away
            self.desk.session.grab(None)
        self.play(Script(slow(click("A")), (json.dumps(click("B")), 0.4), DONE), (0, self.SAY), (0.4, leave),
                  (1.0, lambda: self.host.mic.wait_again(0.1)), (1.4, lambda: self.after.append(self.host.status["pause"])), (1.5, dict(type="resume")))
        self.assertEqual(self.after, [dict(why="away", app="Excel")])

    after = []

    def test_what_is_wanted_is_named(self):
        for title, act, name in (("预算.xlsx - Excel", click("A"), "Excel"), ("新标签页 - 个人 - Microsoft Edge", [click("A")], "Microsoft Edge"),
                                 ("计算器", click("A"), "计算器"), ("a", dict(do="use", window="购物清单"), "购物清单"),
                                 ("a", dict(do="open", app="微信"), "微信")):
            self.assertEqual(H.wanted(act, title), name)

    def test_usage_goes_to_the_conversation_the_task_began_in(self):
        self.play(Script(slow(click("A")), DONE, slow(click("B")), DONE), (0, dict(type="conversation", id="k1", items=[])), (0.01, self.SAY),
                  ("done", lambda: (self.host.handle(dict(type="conversation", id="k2", items=[])), self.model.note(dict(input=None)),
                                    self.host.handle(dict(type="say", text="继续")))))
        self.assertEqual([m["record"]["conversation"] for m in self.sent if m["type"] == "usage.record"], ["k1"]*3+["k2"]*2)
        self.assertEqual(len({m["record"]["task"] for m in self.sent if m["type"] == "usage.record"}), 2)

    def test_wording(self):
        for a, text in (({"do": "click_at", "name": "红色", "img": 1, "x": 1, "y": 2}, "点击“红色”"),
                        ({"do": "type", "text": "字"*40}, "输入“" + "字"*30 + "…”"), ({"do": "read", "path": "D:\\a\\b.txt"}, "读取 b.txt"),
                        ({"do": "wait", "until": "text", "text": ["完成", "失败"]}, "等“完成、失败”出现"), ({"do": "wait", "until": "password"}, "等你输完密码"), ({"do": "look", "screen": True}, "截整个屏幕"), ({"do": "new"}, "new")):
            self.assertEqual(H.wording(a), text)
        change = dict(do="wait", until="change")
        for a, app, text in ((change, "", "等画面变化"), (change, "Excel", "等 Excel 画面变化"), (dict(change, img=1, box=[1, 2, 3, 4]), "Excel", "等 Excel 里选定的区域变化")):
            self.assertEqual(H.wording(a, app), text)


class ShellEx(X.Commands, Ex):
    """Runs real, harmless commands the way the real one does."""
    long_verbs, private = {"run"}, ("秘密",)
    rules_told, ui_ = lambda self: "", property(lambda self: self.ui)

    def __init__(self, ui, root):
        super().__init__(ui)
        self.tools = Tools([root])
        self.shell = ui.shell(self.tools)

    async def act(self, a, words):
        if a["do"] == "end_run":
            return await X.LiveEx.do(self, a, words)
        return await super().act(a, words)

    async def wait_until(self, a, stopped):
        self.since = None
        return await X.LiveEx.wait_until(self, a, stopped)


class Reviews(Script):
    """verdict: what the reviewing models answer, by "quick" or "model", a text or an exception. said: what they were asked."""

    def __init__(self, *replies, **verdict):
        super().__init__(*replies)
        self.verdict, self.said, self.pace = verdict, [], 0.02

    async def ask(self, messages, think, sink=None, purpose=None):
        if purpose != "command":
            return await super().ask(messages, think, sink, purpose)
        self.said.append(messages[1]["content"])
        await asyncio.sleep(self.pace)
        got = self.verdict[["quick", "model"][(len(self.said)-1) % 2] if len(self.verdict) > 1 else "quick"]
        return dict(raw=got)


def run(command, **more):
    return dict(do="run", command=command, cwd=str(CommandTest.root), **more)


PASS, HOLD = '{"why":"只建一个文件","ok":true}', '{"why":"会改"没提到"的文件","ok":false}'


class CommandTest(HostTest):
    """Commands through the host: reviewed, run, left running and ended."""
    for name in [n for n in dir(HostTest) if n.startswith("test_")]:
        locals()[name] = None   # those of the base are not run again
    del name

    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        cls.root = Path(cls.tmp.name).resolve()

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def go(self, script, *timed, **setup):
        async def open_(desk, ui, target, s, model):
            desk.ex.append(ShellEx(ui, str(self.root)))
            return desk.ex[-1]
        with mock.patch.object(Desk, "open", open_):
            h = self.play(script, (0, dict(type="conversation", id="k1", items=[])), (0.01, self.SAY), *timed, setup=setup)
        self.addCleanup(h.parser.close)
        return h

    def cards(self):
        return [c for m in self.sent if m["type"] == "confirms" for c in m["confirms"]]

    def told(self, n):
        return str(self.model.asked[n][-3:])

    def backs(self):
        return [[r["command"] for r in m["runs"]] for m in self.sent if m["type"] == "runs"]

    def test_only_reading_runs_at_once(self):
        m = Reviews(slow(run("Write-Output 你好")), DONE)
        self.go(m)
        self.assertEqual((m.said, self.cards()), ([], []))
        self.assertIn("退出码 0\\n你好", self.told(1))
        self.assertIn(("step", "运行 Write-Output 你好"), self.items())

    def test_the_same_failure_twice_goes_to_the_slow_layer(self):
        bad = run("Get-Content 没有这个文件.txt -ErrorAction Stop")
        m = Reviews(slow(bad), json.dumps(bad), slow(None, dict(text="没有这个文件"), plan=()))
        self.go(m)
        self.assertNotIn("都失败", self.told(1))
        self.assertIn("同一条命令连着 2 次都失败", self.told(2))

    def test_reviewed_and_let_through(self):
        m = Reviews(slow(run("New-Item one.txt")), slow(run("New-Item two.txt")), DONE, quick=PASS)
        self.go(m)
        self.assertTrue((self.root/"one.txt").exists() and (self.root/"two.txt").exists())
        self.assertEqual((len(m.said), self.cards()), (2, []))
        self.assertIn("1. 做事", m.said[0])
        self.assertNotIn("第一步", m.said[0])   # nothing of what the assistant thinks
        self.assertIn(H.CHECKING, [x["status"].get("action") for x in self.sent if x["type"] == "status"])
        self.assertIn(("step", "运行 New-Item one.txt"), self.items())
        self.assertEqual({r["record"]["conversation"] for r in self.sent if r["type"] == "usage.record"}, {"k1"})

    def test_held_back_and_refused(self):
        m = Reviews(slow(run("New-Item three.txt")), slow(None, dict(text="好"), plan=()), quick=HOLD)
        self.go(m, ("asking", self.yes(False)))
        self.assertFalse((self.root/"three.txt").exists())
        self.assertIn("模型拿不准：会改\"没提到\"的文件", self.cards()[0]["detail"])
        self.assertIn("没有同意", self.told(1))

    def test_dangerous_is_asked_without_a_model(self):
        (self.root/"old.txt").write_text("x")
        m = Reviews(slow(run("Remove-Item old.txt")), DONE)
        self.go(m, ("asking", self.yes()))
        self.assertEqual(m.said, [])
        self.assertIn("会删除", self.cards()[0]["detail"])
        self.assertFalse((self.root/"old.txt").exists())

    def test_ask_about_each(self):
        m = Reviews(slow(run("Write-Output 1")), DONE)
        self.go(m, ("asking", self.yes()), commands="ask")
        self.assertEqual((m.said, len({c["id"] for c in self.cards()})), ([], 1))
        self.assertNotIn("为什么", self.cards()[-1]["detail"])

    def test_the_other_model_and_none(self):
        m = Reviews(slow(run("New-Item four.txt")), DONE, quick="说不清", model=PASS)
        self.go(m)
        self.assertEqual((len(m.said), self.cards(), (self.root/"four.txt").exists()), (2, [], True))
        m = Reviews(slow(run("New-Item five.txt")), slow(None, dict(text="好"), plan=()), quick="", model="")
        self.go(m, ("asking", self.yes(False)))
        self.assertIn("没有回应", self.cards()[0]["detail"])
        with mock.patch.dict(H.REVIEW_S, quick=0.05, model=0.05):
            m = Reviews(slow(run("New-Item five.txt")), slow(None, dict(text="好"), plan=()), quick=PASS)
            m.pace = 1
            self.go(m, ("asking", self.yes(False)))
        self.assertIn("没有回应", self.cards()[0]["detail"])
        self.assertFalse((self.root/"five.txt").exists())

    def test_words_during_the_review_undo_it(self):
        m = Reviews(slow(run("New-Item six.txt")), slow(None, dict(text="好"), plan=()), quick=PASS)
        m.pace = 1
        self.go(m, (1.2, dict(type="say", text="先别建")))
        self.assertFalse((self.root/"six.txt").exists())
        self.assertIn("未执行", self.told(1))
        self.assertIn("先别建", self.told(1))

    def test_a_noise_during_the_review_only_holds_it_up(self):
        m = Reviews(slow(run("New-Item seven.txt")), DONE, quick=PASS)
        m.pace = 0.5
        there = []
        self.go(m, (0.6, lambda: self.host.session.hear()), (1.9, lambda: there.append((self.root/"seven.txt").exists())),
                (2.0, lambda: self.host.session.misheard()))
        self.assertEqual((there, (self.root/"seven.txt").exists()), ([False], True))

    def test_a_script_changed_since_its_review(self):
        file = self.root/"a.py"
        file.write_text("print('first')")

        class Changing(Reviews):
            async def ask(self, messages, think, sink=None, purpose=None):
                got = await super().ask(messages, think, sink, purpose)
                if purpose == "command" and len(self.said) == 1:
                    file.write_text("print('and second')")
                return got
        m = Changing(slow(run(f"& '{sys.executable}' a.py")), DONE, quick=PASS)
        self.go(m)
        self.assertEqual(["and second" in x for x in m.said], [False, True])
        self.assertIn("and second", self.told(1))

    def test_words_while_it_runs_do_not_end_it(self):
        m = Reviews(slow(run("New-Item eight.txt; Write-Output 开始; Start-Sleep 3; Write-Output 完了")), slow(dict(do="wait", run="r1")), DONE, quick=PASS)
        self.go(m, (2.6, dict(type="say", text="顺便说一句")))
        said = self.told(1)
        for x in ("还在运行（r1", "开始", "顺便说一句", "后台命令 r1"):
            self.assertIn(x, said)
        self.assertIn("完了", self.told(2))
        self.assertEqual([len(b) for b in self.backs()], [1, 0])
        self.assertEqual(sum("后台命令跑完了" in t for _, t in self.items()), 1)

    def test_a_long_one_goes_to_the_background_and_is_ended(self):
        with mock.patch.object(X.R, "WAIT_S", 1.2):
            m = Reviews(slow(run("New-Item nine.txt; Start-Sleep 30")), slow(dict(do="end_run", run="r1")), DONE, quick=PASS)
            self.go(m)
        self.assertIn("转到了后台", self.told(1))
        self.assertIn("半成品", self.told(2))
        self.assertEqual(self.host.commands.live(), [])

    def test_news_of_one_that_ended(self):
        m = Reviews(slow(run("New-Item ten.txt; Write-Output 结果", bg=True)), (json.dumps(click("A")), 2.5), DONE, quick=PASS)
        self.go(m)
        self.assertIn("后台命令 r1", self.told(2))
        self.assertIn("结果", self.told(2))

    def test_stop_and_what_goes_on(self):
        end = lambda: self.host.handle(dict(type="run.end", id="r1"))
        m = Reviews(slow(run("New-Item eleven.txt; Start-Sleep 30")), quick=PASS)
        self.go(m, (2.6, dict(type="stop")), (2.9, lambda: self.host.handle(dict(type="conversation", id="k2", items=[]))), (3.0, end), (4.5, lambda: None))
        self.assertEqual(self.backs()[0], ["New-Item eleven.txt; Start-Sleep 30"])
        self.assertEqual(self.backs()[-1], [])
        note = [x for x in self.sent if x["type"] == "item"][-1]
        self.assertEqual((note.get("conversation"), "按你的要求结束" in note["item"]["text"]), ("k1", True))

    def test_stop_ends_what_only_reads(self):
        m = Reviews(slow(run("Start-Sleep 30")))
        self.go(m, (2.6, dict(type="stop")), (4, lambda: None))
        self.assertEqual((self.host.commands.live(), self.backs()), ([], []))

    def test_refused_before_anything(self):
        m = Reviews(slow(run("gc a |")), slow(run("dir", bg="yes")), DONE)
        self.go(m)
        for n, x in ((1, "语法错误"), (2, "格式不对")):
            self.assertIn(x, self.told(n))
        m = Reviews(slow(dict(do="run", command="dir")), slow(dict(do="wait", run="r9")), DONE)
        self.go(m)
        for n, x in ((1, "缺 cwd"), (2, "没有编号为 r9")):
            self.assertIn(x, self.told(n))
        m = Reviews(slow(dict(do="run", command="dir", cwd="C:\\Windows")), slow(None, dict(text="好"), plan=()))
        self.go(m)
        self.assertIn("不在允许的目录", self.told(1))
        self.assertEqual((m.said, self.cards()), ([], []))

    def test_leaving_ends_all(self):
        m = Reviews(slow(run("New-Item twelve.txt; Start-Sleep 30", bg=True)), DONE, quick=PASS)
        self.go(m, (3.2, lambda: self.host.later(self.host.commands.close())), (4.5, lambda: None))
        self.assertEqual(self.host.commands.live(), [])


class Windows:
    """Stands for windows.py: handle -> (title, exe), front to back."""
    Window = X.W.Window

    def __init__(self, **open_):
        self.open, self.Apps = {int(k[1:]): v for k, v in open_.items()}, lambda: None
        self.locked = set()   # run as administrator

    def elevated(self, h):
        return h in self.locked

    def title(self, h):
        return self.open[h][0] if h in self.open else ""

    def alive(self, h):
        return h in self.open

    def main_windows(self, mine=()):
        return list(self.open)

    def front_window(self, mine=()):
        return next(iter(self.open), None)

    def opened(self, before, was, mine, stop, page=""):
        return next((h for h in self.open if h not in before), None)

    def password_fields(self, base, rect, mine):
        return self.fields

    fields = ()
    under = {}   # point -> window; None: the one in front

    def at(self, point=None):
        return self.under.get(point) if point else self.under.get(None, next(iter(self.open), None))


class PasswordFieldsTest(unittest.TestCase):
    base = types.SimpleNamespace(uia=None, req=None, me="", secrets=set())

    def test_password_fields_are_known_beyond_a_task(self):
        X.W.Window(self.base, 1).secrets.add("field")
        self.assertIn("field", X.W.Window(self.base, 1).secrets)

    def test_those_on_the_whole_screen_are_of_any_window_and_in_sight(self):
        W, node = X.W, lambda secret, *rect: types.SimpleNamespace(secret=secret, rect=rect)
        nodes = {1: [node(True, 0, 0, 10, 10), node(False, 0, 20, 10, 30)],
                 2: [node(True, 50, 0, 60, 10), node(True, 80, 0, 90, 10), node(True, 70, 0, 78, 10)],   # behind 1, but for the last two
                 3: [node(True, 900, 0, 910, 10)], 4: [node(True, 0, 0, 5, 5)], 5: [node(True, 0, 0, 6, 6)]}

        def at(p):
            return 9 if 80 <= p[0] < 90 else 2 if 74 <= p[0] < 78 else 1

        def read(w):
            read.of.append(w.hwnd)
            w.unseen = [node(True, 0, 40, 10, 50)] if w.hwnd == 1 else []   # within what is left out of the view
            return nodes[w.hwnd]
        read.of = []
        frames = {3: (900, 0, 999, 99)}
        with mock.patch.object(W.desk, "windows", lambda _: [1, 2, 3, 4, 5, 9]), mock.patch.object(W.desk, "pid_of", lambda h: h), \
                mock.patch.object(W, "cloaked", lambda h: h == 4), mock.patch.object(W, "hung", lambda h: h == 5, create=True), \
                mock.patch.object(W, "at", at), mock.patch.object(W.Window, "read", read), \
                mock.patch.object(W.Window, "frame_rect", lambda w: frames.get(w.hwnd, (0, 0, 99, 99))):
            self.assertEqual(W.password_fields(self.base, (0, 0, 100, 100), {9}), [(0, 0, 10, 10), (0, 40, 10, 50), (80, 0, 90, 10), (70, 0, 78, 10)])
        self.assertEqual(read.of, [1, 2])


class ExecutorTest(unittest.TestCase):
    def setUp(self):
        self.saved = X.W, X.desk.exe_of, X.O.pixels.Reader, X.desk.pid_of, X.O.title
        self.w = X.W = Windows(h1=("预算.xlsx - Excel", "excel"), h2=("a - 记事本", "notepad"), h3=("b - 记事本", "notepad"))
        X.desk.exe_of = lambda h: self.w.open[h][1] if h in self.w.open else ""
        X.O.title, X.O.pixels.Reader = self.w.title, lambda: None
        self.asked, self.answer, self.told, self.marks = [], True, [], []
        self.w.Window = self.window

    def tearDown(self):
        X.W, X.desk.exe_of, X.O.pixels.Reader, X.desk.pid_of, X.O.title = self.saved

    def window(self, base, hwnd):
        return types.SimpleNamespace(hwnd=hwnd, front=lambda: None, read=lambda: [], frame_rect=lambda: (0, 0, 10, 10), ahead=lambda h: h == hwnd)

    def allow(self, kind, title, about, detail=None, also=None):
        self.asked.append((kind, title, about, detail) + ((also,) if also else ()))
        return self.answer

    def ex(self, hwnd=1, **kw):
        ui = types.SimpleNamespace(allow=self.allow, notice=self.told.append, mark=lambda *a: self.marks.append(a), hold_marks=lambda on: None)
        e = X.LiveEx(None, None, hwnd, ui, **kw)
        e.on = lambda fn, *args: asyncio.sleep(0, fn(*args))
        e._watch = lambda tell: None
        return e

    def act(self, e, **a):
        return asyncio.run(e.act(a, []))

    def test_view_names_the_window_and_hides_personal_lines(self):
        e = self.ex()
        self.assertTrue(e._view().startswith("窗口：“预算.xlsx - Excel”（excel）"))
        e.private = ("secret",)
        self.assertEqual(e.personal("a\nmy secret\nb"), "a\n" + X.HIDDEN + "\nb")
        self.w.open[1] = ("secret", "excel")
        self.assertNotIn("secret", e._view())

    def test_use(self):
        e = self.ex()
        self.assertEqual(self.act(e, do="use", window="a - ")[0], True)
        self.assertEqual((e.d.hwnd, self.told), (2, ["开始操作“a - 记事本”"]))
        ok, note, _ = self.act(e, do="use", window="记事本")
        self.assertTrue(not ok and "nth=2 “b - 记事本”" in note)
        self.assertTrue(self.act(e, do="use", window="notepad", nth=2)[0])
        self.assertEqual(e.d.hwnd, 3)
        self.assertIn("预算", self.act(e, do="use", window="没有")[1])
        self.assertFalse(self.act(e, do="use")[0])
        self.assertIn("（当前）", self.act(e, do="windows")[1])

    def test_open(self):
        def start(ident):
            self.w.open[9] = ("计算器", "calc")
        apps = types.SimpleNamespace(near=lambda n: ["计算器"] if n == "计" else [], find=lambda n: dict(计算器=[("计算器", "c")], 卸载=[("卸载 X", "u")], 多=[("多1", "1"), ("多2", "2")]).get(n, []),
                                     start=start)
        X.desk.HALT.clear()
        e = self.ex(apps=apps)
        ok, note, _ = self.act(e, do="open", app="计算器")
        self.assertTrue(ok and e.d.hwnd == 9 and "已打开" in note)
        self.answer = False
        self.assertIn("已拦截", self.act(e, do="open", app="卸载")[1])
        self.assertEqual(self.asked[0][:2], ("action", "打开“卸载 X”（运行或安装）？"))
        self.assertIn("多1、多2", self.act(e, do="open", app="多")[1])
        self.assertTrue(self.act(e, do="open", app="无")[1].endswith("没有叫“无”的软件"))
        self.assertIn("相近的有：计算器", self.act(e, do="open", app="计")[1])

    def test_open_a_page(self):
        e, pages = self.ex(), []
        X.desk.HALT.clear()
        self.w.default_browser = lambda: "chrome"
        def browse(url):
            pages.append(url)
            self.w.open[9] = ("新标签页", "chrome")
        self.w.browse = browse
        self.assertTrue(self.act(e, do="open", app="https://example.com/a?b=1")[0])
        self.assertEqual((pages, e.d.hwnd), (["https://example.com/a?b=1"], 9))

    def test_open_a_page_of_the_settings(self):
        e, pages, app = self.ex(), [], None
        X.desk.HALT.clear()
        def browse(url):
            pages.append(url)
            self.w.open[9] = ("设置", "systemsettings")
        def opened(before, was, mine=(), stop=None, page=""):
            nonlocal app
            app = page
            return 9
        self.w.browse, self.w.opened = browse, opened
        for url in ("ms-settings:display", "MS-Settings:network-wifi?activationSource=x"):
            ok, note, _ = self.act(e, do="open", app=url)
            self.assertTrue(ok and "已打开" in note, note)
        self.assertEqual((pages, e.d.hwnd, app), (["ms-settings:display", "MS-Settings:network-wifi?activationSource=x"], 9, "systemsettings"))

    def test_open_takes_no_other_address(self):
        e, pages = self.ex(apps=types.SimpleNamespace(find=lambda n: [], near=lambda n: [])), []
        self.w.browse = pages.append
        for url in ("ms-settings:display & calc", "ms-store:x", "file:///C:/a.exe", "mailto:a@b.c"):
            self.assertFalse(self.act(e, do="open", app=url)[0], url)
        self.assertEqual(pages, [])

    def test_open_what_is_open_already(self):
        started = []
        def start(ident):
            started.append(ident)
            self.w.open[9] = ("登录", "weixin")
        self.w.open[4] = ("微信", "weixin")
        e = self.ex(apps=types.SimpleNamespace(find=lambda n: [("微信", "w")], start=start))
        X.desk.HALT.clear()
        ok, note, _ = self.act(e, do="open", app="微信")
        self.assertTrue(ok and "已经开着" in note and not started)
        self.assertEqual(e.d.hwnd, 4)
        self.assertTrue(self.act(e, do="open", app="微信", new=True)[0])
        self.assertEqual((started, e.d.hwnd), (["w"], 9))

    def test_a_window_our_input_brings_up_is_followed(self):
        e = self.ex()
        self.w.front_window = lambda mine=(): self.front
        self.front = 1
        self.act(e, do="key", keys="alt+a")
        e._view()
        self.assertEqual(e.d.hwnd, 1)
        self.w.open[8], self.front = ("Weixin", "weixin"), 8
        self.assertIn("“Weixin”（weixin）", e._view().split("\n")[0])
        self.assertEqual((e.d.hwnd, e.want_shot), (8, "mid"))
        self.assertIn("弹出了新窗口“Weixin”（weixin），现在操作的是它。附图 1", asyncio.run(e.changes()))
        self.assertEqual(asyncio.run(e.changes()), "")

    def test_a_window_that_comes_late_stops_what_was_meant_for_the_one_before(self):
        e = self.ex()
        self.w.front_window = lambda mine=(): self.front
        self.front = 1
        self.act(e, do="key", keys="alt+a")
        self.w.open[8], self.front = ("Weixin", "weixin"), 8
        ok, note, _ = self.act(e, do="key", keys="enter")
        self.assertTrue(not ok and "弹出了新窗口" in note)
        self.assertEqual(e.d.hwnd, 8)

    def test_a_window_the_user_opens_is_not_followed(self):
        e = self.ex()
        self.w.front_window = lambda mine=(): self.front
        self.front = 1
        self.act(e, do="key", keys="a")
        e.since = e.since[0]-X.FOLLOW_S-1, e.since[1]
        self.w.open[8], self.front = ("聊天", "weixin"), 8
        e._view()
        self.assertEqual(e.d.hwnd, 1)

    def test_where_the_user_is(self):
        e = self.ex(mine={100})
        X.desk.pid_of = lambda h: h if h == 100 else 1
        for front, first, away in ((1, 1, False), (2, 2, True), (0, 2, False),   # none: in the middle of a switch
                                   (100, 1, False), (100, 2, True)):   # at the assistant itself: where they were before
            self.w.under, self.w.front_window = {None: front}, lambda mine=(): first
            self.assertEqual(asyncio.run(e.away()), away, (front, first))
        del self.w.open[1]   # closed: there is nothing to take back
        self.w.under = {None: 2}
        self.assertFalse(asyncio.run(e.away()))

    def test_what_the_user_does_elsewhere_is_not_told_as_done_here(self):
        """Another window may cover this one: a click there is on none of its controls."""
        e = self.ex()
        e.at = lambda x, y: types.SimpleNamespace(name="C4")
        self.w.under = {(5, 5): 1, (6, 6): 2, None: 2}
        self.assertEqual((e.touch("单击", (5, 5)), e.elsewhere("单击", (5, 5))), ("单击“C4”", False))
        self.assertEqual((e.touch("单击", (6, 6)), e.elsewhere("单击", (6, 6))), (None, True))
        self.assertEqual((e.touch("key", "打字"), e.elsewhere("key", "打字"), e.elsewhere("滚轮", None)), (None, True, True))
        self.w.under[None] = 1
        self.assertEqual(e.touch("key", "打字"), "打字")

    def test_a_window_the_user_opens_right_after_our_input_is_theirs(self):
        e = self.ex()
        self.w.front_window = lambda mine=(): self.front
        self.front = 1
        self.act(e, do="key", keys="a")
        e.touch("key", "按 win")
        self.w.open[8], self.front = ("聊天", "weixin"), 8
        e._view()
        self.assertEqual(e.d.hwnd, 1)

    def test_only_a_dialog_stops_a_list(self):
        e, d = self.ex(), X.desk
        saved = d.foreground, d.flyout
        try:
            d.pid_of = lambda h: 1 if h < 100 else 2
            for h, menu, stops in ((50, True, False), (50, False, True), (150, True, True), (7, False, False), (0, False, False)):
                e.known, d.foreground, d.flyout = {7}, lambda: h, lambda x: menu
                self.assertEqual(bool(asyncio.run(e.intruder())), stops, (h, menu))
        finally:
            d.foreground, d.flyout = saved

    def test_a_list_waits_for_the_items_of_a_menu(self):
        def node(name):
            return types.SimpleNamespace(name=name, value="", type="菜单项", ctype=0, parent=None, states=[], rect=(0, 0, 9, 9))
        e, reads, clicked = self.ex(), [[], [], [node("矩形")]], []
        e.d.read = lambda: reads.pop(0) if reads else []
        e.d.click = lambda n, **kw: clicked.append(n.name)
        e.nodes = [node("形状")]
        a = dict(do="click", target="矩形")
        self.assertEqual((e._act(a, "")[0], len(reads)), (False, 3))   # alone: the view the model saw is the latest
        e.batch = True
        self.assertTrue(e._act(a, "")[0])
        self.assertEqual((clicked, reads), (["矩形"], []))

    def test_unmark(self):
        e, cleared = self.ex(), []
        e.ui_.unmark = lambda: cleared.append(1)
        self.assertTrue(self.act(e, do="unmark")[0])
        self.assertEqual(cleared, [1])

    def test_the_whole_screen_is_asked_for(self):
        from PIL import Image
        e, order = self.ex(), []
        self.w.screen_of = lambda h: (0, 0, 1600, 800)
        self.w.screenshot = lambda rect: order.append(rect) or Image.new("RGB", (1600, 800), (9, 9, 9))
        ok, note, _ = self.act(e, do="look", screen=True)
        self.assertTrue(ok and "图 1（整个屏幕，high，宽 1600 高 800）" in note, note)
        self.assertEqual((self.asked[0][:2], order, len(e.images)), (("action", "截整个屏幕（会拍到别的窗口）？"), [(0, 0, 1600, 800)], 1))
        shown = [e.shots[-1][1].getpixel((210, 210))]
        self.w.fields = [(200, 200, 600, 400)]
        self.act(e, do="look", screen=True)
        self.assertEqual([*shown, e.shots.pop()[1].getpixel((210, 210))], [(9, 9, 9), (0, 0, 0)])
        found = iter([[(200, 200, 600, 400)], [(220, 200, 620, 400)], [(240, 200, 640, 400)], [(240, 200, 640, 400)]])   # being moved, then still
        self.w.password_fields = lambda *a: next(found)
        self.act(e, do="look", screen=True)
        self.assertEqual([e.shots[-1][1].getpixel((x, 210)) for x in (210, 250)], [(9, 9, 9), (0, 0, 0)])
        moving = iter(range(99))
        self.w.password_fields = lambda *a: [(next(moving), 200, 600, 400)]
        self.assertEqual(self.act(e, do="look", screen=True), (False, "截图失败：画面里有密码框，而且一直在动，等它停下来再截", False))
        self.w.password_fields = lambda *a: []
        del e.images[1:], e.pics[2], e.pics[3], order[1:]
        self.answer = False
        self.assertEqual(self.act(e, do="look", screen=True), (False, "已拦截：用户没有同意截整个屏幕（会拍到别的窗口）", False))
        self.assertEqual((len(e.images), len(e.pics)), (1, 1))

    def test_closed_window_and_no_window(self):
        e = self.ex()
        del self.w.open[1]
        self.assertIn("a - 记事本", e._view())
        self.assertIn("原来的窗口关了", self.act(e, do="windows")[1])
        self.w.open.clear()
        self.assertEqual(e._view(), X.NONE)
        for a in (click("A"), {"do": "look"}, {"do": "key", "keys": "enter"}):
            self.assertEqual(self.act(e, **a), (False, X.NO_WINDOW, False))
        e = self.ex(None)
        self.assertEqual((e._view(), e.where()), (X.NONE, ""))

    def test_a_window_that_closes_during_a_step_is_no_crash(self):
        def gone(*a):
            raise ValueError("截图失败")
        e = self.ex()
        del e._watch
        e.snap, e.sparse = gone, True
        self.assertEqual(self.act(e, **click("A")), (False, "截图失败", False))
        asyncio.run(e.begin([click("A"), click("B")]))
        e.watch, e.want_shot = dict(), "mid"
        self.assertFalse(asyncio.run(e.motion()))
        self.assertIsNone(asyncio.run(e.picture()))

    def test_a_window_run_as_administrator(self):
        e = self.ex()
        self.w.locked.add(2)
        self.assertIn("“a - 记事本”（notepad）" + X.LOCKED_TAG, self.act(e, do="windows")[1])
        self.assertEqual(self.act(e, do="use", window="a - "), (False, X.LOCKED, False))
        self.assertEqual(e.d.hwnd, 1)
        self.assertNotIn(X.LOCKED, e._view())
        e = self.ex(2)
        self.assertIn(X.LOCKED, e._view())
        for a in (click("A"), {"do": "key", "keys": "enter"}, {"do": "click_at", "img": 1, "x": 1, "y": 1, "name": "A"}, {"do": "scroll", "target": "A"}):
            self.assertEqual(self.act(e, **a), (False, X.LOCKED, False))
        self.assertTrue(self.act(e, do="use", window="b - ")[0])

    def test_marks_are_held_during_our_own_actions(self):
        e, held = self.ex(), []
        e.ui_.hold_marks = held.append
        self.act(e, **click("A"))
        self.assertEqual(held, [True, False])

    def test_a_name_circled_wrong_is_told_with_the_near_ones(self):
        def node(name, rect=(1, 2, 30, 40)):
            return types.SimpleNamespace(name=name, value="", type="列表项目", ctype=0, parent=None, states=[], rect=rect)
        e = self.ex()
        e.nodes = [node("标准 计算器"), node("标准运算符"), node("加"), node("加"), node("远处", (0, 0, 0, 0))]
        said = lambda **m: asyncio.run(e.mark(dict(m, text="点这里")))
        self.assertEqual(said(target="标准"), "“标准”没有圈出来：界面上没有这个名称，相近的有：“标准 计算器”、“标准运算符”")
        self.assertEqual(said(target="没有"), "“没有”没有圈出来：界面上没有这个名称")
        self.assertIn("同名的有 2 个，用 in", said(target="加"))
        self.assertEqual((said(target="标准 计算器"), said(), said(target="远处")), (None, None, None))
        self.assertEqual(len(self.marks), 1)

    def test_nothing_of_the_base_is_covered_by_another_of_its_name(self):
        """LiveEx once had its own spot() with other arguments: every click by picture failed in the product alone."""
        shape = lambda f: [(p.name, p.kind) for p in inspect.signature(f).parameters.values() if p.default is p.empty]
        for name, f in vars(X.LiveEx).items():
            base = getattr(X.O.DeskEx, name, None)
            if inspect.isfunction(f) and inspect.isfunction(base) and not name.startswith("__"):
                self.assertEqual(shape(f), shape(base), name)

    def test_a_click_by_picture(self):
        e, clicked = self.ex(), []
        e.d.click_at = lambda x, y, *a, **kw: clicked.append((x, y))
        c = dict(x=5, y=6, n=None, said=["一"], verdict=None, note="")
        self.assertEqual(e._click_now(dict(do="click_at", name="一"), c), (True, "已点击，点位上的字：一。效果未核对"))
        self.assertEqual(clicked, [(5, 6)])

    def test_marks_without_a_place_are_not_drawn(self):
        e = self.ex()
        asyncio.run(e.mark(dict(text="好", target="没有")))
        self.assertEqual((e.marks[0]["placed"], self.marks), ("text", []))

    def test_the_place_of_a_mark_being_written(self):
        e = self.ex()
        e.d.ahead = lambda h: h == 1
        node = types.SimpleNamespace(rect=(1, 2, 30, 40))
        with mock.patch.object(X.V, "find", lambda nodes, name, inside: (node if name == "A" else None, "")):
            self.assertEqual((e.spot(dict(text="好")), e.spot(dict(target="没有")), e.spot(dict(target="A"))), ([], [], [(1, 2, 30, 40)]))
            self.assertIsNone(e.spot(dict(box=[1, 2, 3, 4])))   # there is no picture
            self.w.under = {None: 2}
            self.assertIsNone(e.spot(dict(target="A")))
        self.assertEqual(self.marks, [])

    def test_preview_is_what_will_be_asked(self):
        with tempfile.TemporaryDirectory() as home:
            e = self.ex()
            e.home = home
            a = dict(do="write", path=str(Path(home, "偏好.md")))
            self.assertIsNone(e.preview(a))
            a["content"] = "用中文"
            self.assertEqual(e.preview(a), ("memory", "记住这条？", "写入 M\\偏好.md", "用中文"))
            e.ask(e.memory_write(a))
            self.assertEqual(self.asked, [e.preview(a)])
            self.assertIsNone(e.preview(dict(a, path="C:/别处/a.md")))   # asks nothing
            self.assertIsNone(e.preview(dict(do="run", command="dir")))

    def test_memory_confirm_shows_the_text(self):
        e = self.ex()
        self.assertIsNone(e.ask("记住（写入 M\\偏好.md）：用中文"))
        self.assertEqual(self.asked, [("memory", "记住这条？", "写入 M\\偏好.md", "用中文")])

    def test_a_message_is_shown_whole_with_whom_it_goes_to(self):
        e = self.ex()
        m = dict(sends=True, to=["张三"], text="1. 先看 *第一点*\n    <b>再说</b>", files=["合同.pdf", "a_b_.xlsx"], cut=False)
        self.answer = "also"
        self.assertIsNone(e.ask("发给“张三”", m))
        self.assertEqual(e.asks[-1]["ok"], "also")
        (kind, title, about, detail, also), = self.asked
        self.assertEqual((kind, title, about, also), ("action", "发给“张三”？", "预算.xlsx - Excel", X.SEND_ALSO))
        self.assertIn("1\\. 先看 \\*第一点\\*\n\u3000\u3000\\<b\\>再说\\<\\/b\\>", detail)   # what was typed is no Markdown
        self.assertIn("**附件**：合同\\.pdf、a\\_b\\_\\.xlsx", detail)
        self.assertIn(X.SEND_ALSO, detail)
        self.assertNotIn("可能不全", detail)
        e.ask("发给“张三”", dict(m, text="", files=[], cut=True))
        self.assertIn("没看清内容", self.asked[-1][3])
        self.assertIn("可能不全", self.asked[-1][3])
        e.ask("发给“张三”", dict(m, text="字"*200))
        self.assertIn("可能不全", self.asked[-1][3])

    def test_a_message_nobody_could_read(self):
        e = self.ex()
        self.answer = False
        self.assertEqual(e.ask("按 enter（发送）", {}), "已拦截：用户没有同意按 enter（发送）")
        (_, title, _, detail), = self.asked   # without a third button: nobody knows who it would hold for
        self.assertEqual(title, "按 enter（发送）？")
        self.assertIn("没看清会发给谁", detail)

    def test_label_outlives_the_title(self):
        e = self.ex(2)
        self.assertEqual(e.where(), "notepad 1")
        self.w.open[2] = ("*改了", "notepad")
        self.assertEqual((e.where(), e.label(3)), ("notepad 1", "notepad 2"))


class AppsTest(unittest.TestCase):
    def apps(self, *names):
        a = X.W.Apps()
        a.read = lambda: setattr(a, "all", [(n, f"id-{i}") for i, n in enumerate(names)])
        return a

    def names(self, a, name):
        return [n for n, _ in a.find(name)]

    def test_find(self):
        a = self.apps("QQ音乐", "Google Chrome", "PowerPoint", "Visual Studio Code", "文件资源管理器", "微信", "微信开发者工具", "Microsoft Edge")
        for name, want in (("chrome", "Google Chrome"), ("PPT", "PowerPoint"), ("VS Code", "Visual Studio Code"),
                           ("资源管理器", "文件资源管理器"), ("微信", "微信"), ("谷歌浏览器", "Google Chrome"), ("Edge", "Microsoft Edge")):
            self.assertEqual(self.names(a, name), [want], name)
        self.assertEqual((self.names(a, "QQ"), a.near("QQ")), ([], ["QQ音乐"]))
        self.assertEqual((self.names(a, "PowerPiont"), a.near("PowerPiont")), ([], ["PowerPoint"]))
        with mock.patch.object(X.W, "default_browser", lambda: "msedge"):
            self.assertEqual(self.names(a, "浏览器"), ["Microsoft Edge"])


class TraceTest(unittest.TestCase):
    def test_written_beside_the_history_only(self):
        with tempfile.TemporaryDirectory() as home:
            setup = dict(home=str(Path(home, "memory")))
            H.Trace(setup, "c1", "t1").write(dict(kind="act"))
            self.assertEqual(list(Path(home).iterdir()), [])
            Path(home, "history").mkdir()
            Path(home, "trace").mkdir()   # where they were before
            Path(home, "trace", "c0.jsonl").write_text("{}")
            Path(home, "history", "c0.json").write_text("{}")
            H.Trace(setup, "c1", "t1").write(dict(kind="acted", note="没做成"))
            line = json.loads(Path(home, "history", "c1", "trace.jsonl").read_text("utf8"))
            self.assertEqual((line["task"], line["note"]), ("t1", "没做成"))
            self.assertEqual(Path(home, "history", "c0", "trace.jsonl").read_text(), "{}")

    def test_a_line_cut_in_the_middle_does_not_spoil_the_next(self):
        with tempfile.TemporaryDirectory() as home:
            Path(home, "history", "c1").mkdir(parents=True)
            file = Path(home, "history", "c1", "trace.jsonl")
            file.write_bytes(b'{"kind": "act"}\n{"kind": "ac')
            H.Trace(dict(home=str(Path(home, "memory"))), "c1", "t1").write(dict(kind="acted"))
            self.assertEqual(json.loads(file.read_text("utf8").splitlines()[-1])["kind"], "acted")

    def test_an_action_is_on_the_disk_before_it_begins(self):
        with tempfile.TemporaryDirectory() as home:
            Path(home, "history").mkdir()
            trace = H.Trace(dict(home=str(Path(home, "memory"))), "c1", "t1")
            with mock.patch.object(H.os, "fsync") as sync:
                trace.write(dict(kind="call"))
                self.assertEqual(sync.call_count, 0)
                trace.write(dict(kind="act"))
                self.assertEqual(sync.call_count, 1)

    def test_a_list_cut_short_does_not_end_the_task(self):
        class Ex:
            actions_doc, batch_verbs = "", {"click"}

            async def view(self):
                return "界面"

            async def act(self, a, words):
                return a["target"] != "B", "", False
        replies = [dict(intent="目标", done_when="", plan=["做"], act=[dict(do="click", target=t) for t in "ABC"]), dict(do="done")]

        async def model(messages, think, sink=None):
            return dict(raw=json.dumps(replies.pop(0)))
        with tempfile.TemporaryDirectory() as home:
            Path(home, "history").mkdir()
            trace = H.Trace(dict(home=str(Path(home, "memory"))), "c1", "t1")
            s = H.Session("目标", Ex(), model, hook=lambda kind, e: trace.write(e), idle_s=0.01)
            self.assertEqual(asyncio.run(s.run()), "done")
            lines = [json.loads(x) for x in Path(home, "history", "c1", "trace.jsonl").read_text("utf8").splitlines()]
        self.assertEqual([x["at"] for x in lines if x["kind"] == "cut"], [3])


    def test_half_an_emoji_does_not_end_it(self):
        with tempfile.TemporaryDirectory() as home:
            Path(home, "history").mkdir()
            trace = H.Trace(dict(home=str(Path(home, "memory"))), "c1", "t1")
            trace.write(dict(kind="act", act=dict(do="type", text="好\ud83d")))
            trace.write(dict(kind="acted"))
            lines = [json.loads(x) for x in Path(home, "history", "c1", "trace.jsonl").read_text("utf8").splitlines()]
        self.assertEqual([x["kind"] for x in lines], ["act", "acted"])
        self.assertEqual(lines[0]["act"]["text"], "好?")


class AsideTest(unittest.TestCase):
    """From Desk to the messages and back, with the input itself replaced by a list."""

    def setUp(self):
        d = X.desk
        self.saved = {(o, k): getattr(o, k) for o, k in ((d, "send"), (X.W, "ours_near"), (X.O.pixels, "Reader"), (X, "WAY_S"),
                                                          (H, "STAY_S"), (X.W.Window, "front"))}
        self.sent, self.log, self.near, self.answers = [], [], True, [True]*9
        d.send = lambda inputs: self.log.append("input")
        X.W.ours_near = lambda points, mine: self.near
        X.O.pixels.Reader = lambda: None
        X.W.Window.front = lambda w: self.log.append("front")
        X.WAY_S = 0.2
        d.HALT.clear()

    def tearDown(self):
        for (o, k), v in self.saved.items():
            setattr(o, k, v)
        X.desk.HALT.clear()

    def play(self, *does, then=None, rest=0.05):
        """Run each of does(window) on a worker thread; answers: True, False or None (no answer) per way. Returns what came
        of each: None or the error."""
        async def main():
            loop = asyncio.get_running_loop()

            def send(m):
                self.sent.append(m)
                if m["type"].startswith("way"):
                    self.log.append(m["type"])
                if m["type"] == "way" and (ok := self.answers.pop(0)) is not None:
                    loop.call_later(0.02, self.host.handle, dict(type="way.clear", id=m["id"], ok=ok))
            h = self.host = H.Host(send, Desk(), None)
            h.early, h.over, h.status = [], asyncio.Event(), dict(phase="working")   # as if a task ran
            w = X.LiveEx(None, types.SimpleNamespace(uia=None, req=None, me="", secrets=set()), 1, H.Ui(h, h.over)).d
            out = []
            for do in does:
                try:
                    out.append(await asyncio.to_thread(do, w))
                except ValueError as err:
                    out.append(err)
            await asyncio.sleep(rest)
            if then:
                then()
            return out
        return asyncio.run(main())

    def ids(self, kind):
        return [m["id"] for m in self.sent if m["type"] == kind]

    def test_every_mouse_action_asks_first_and_tells_when_done(self):
        el = types.SimpleNamespace(el=None)

        def click(w):
            w.hit_point = lambda e: (3, 4)
            return w.click(el)
        for do, path in ((lambda w: w.click_at(1, 2), [[1, 2]]), (lambda w: w.wheel(1, 2, -3), [[1, 2]]), (click, [[3, 4]]),
                         (lambda w: w.drag(1, 2, 30, 40), [[1, 2], [30, 40]])):
            self.sent, self.log = [], []
            self.assertNotIsInstance(self.play(do)[0], Exception)
            self.assertEqual((self.log[:4], self.log[-1]), (["front", "way", "front", "input"], "way.done"))
            self.assertEqual(self.sent[0]["path"], path)
            self.assertEqual(self.ids("way"), self.ids("way.done"))
            self.assertEqual(self.host.ways, {})

    def test_the_last_look_comes_once_our_windows_are_away(self):
        def look():
            self.log.append("look")

        def changed():
            raise ValueError("变了")
        for do in (lambda w: w.click_at(1, 2, last=look), lambda w: w.drag(1, 2, 30, 40, last=look)):
            self.log = []
            self.play(do)
            self.assertEqual(self.log[:5], ["front", "way", "front", "look", "input"])
        for do in (lambda w: w.click_at(1, 2, last=changed), lambda w: w.drag(1, 2, 30, 40, last=changed)):
            self.log = []
            self.assertEqual(str(self.play(do)[0]), "变了")
            self.assertEqual(self.log, ["front", "way", "front", "way.done"])

    def test_marks_are_let_go_of_even_after_the_task(self):
        def do(w):
            ui = H.Ui(self.host, self.host.over)
            ui.hold_marks(True)
            time.sleep(0.05)
            self.host.early = None   # stopped meanwhile
            ui.hold_marks(True)
            ui.hold_marks(False)
        self.play(do)
        self.assertEqual([m["on"] for m in self.sent if m["type"] == "mark.hold"], [True, False])

    def test_guides_are_told_with_the_windows(self):
        async def main(home):
            h = H.Host(self.sent.append, Desk(), mock.MagicMock())
            h.handle(dict(type="setup", home=str(Path(home, "memory"))))
            ui, any = H.Ui(h, asyncio.Event()), mock.MagicMock
            self.assertIn("- sheets：说明", ui.skills())   # which the window of a website may need too
            self.assertNotIn("xlsx", ui.skills())   # that is for the background, and there is none
            self.assertEqual(ui.guides("excel", ""), {"sheets": "【操作引导 sheets】\n做法"})
            d = H.Desktop.__new__(H.Desktop)
            d.desk, d.executor, d.office, d.windows, d.pool, d.base, d.apps, d.primed = any(), any(), any(), any(), any(), any(), None, ("", "")
            await d.open(ui, 1, dict(home=str(Path(home, "memory"))), types.SimpleNamespace(url="", name=""))
            self.assertEqual(d.executor.LiveEx.call_args.args[-1], ui.guides)
        with tempfile.TemporaryDirectory() as home:
            for name, about in (("sheets", "metadata:\n  apps: excel\n"), ("xlsx", "")):
                Path(home, "skills", name).mkdir(parents=True)
                Path(home, "skills", name, "SKILL.md").write_text(f"---\nname: {name}\ndescription: 说明\n{about}---\n做法\n", "utf8")
            asyncio.run(main(home))

    def test_refused(self):
        self.answers = [False]
        err, = self.play(lambda w: w.click_at(1, 2))
        self.assertEqual((str(err), self.log), (X.IN_THE_WAY, ["front", "way"]))

    def test_no_answer_and_then_a_late_one(self):
        self.answers = [None]
        t = time.monotonic()
        err, = self.play(lambda w: w.click_at(1, 2), then=lambda: self.host.handle(dict(type="way.clear", id=self.ids("way")[0], ok=True)))
        self.assertLess(time.monotonic()-t, 1)
        self.assertEqual((str(err), self.log), (X.IN_THE_WAY, ["front", "way", "way.done"]))
        self.assertEqual(self.ids("way"), self.ids("way.done"))

    def test_halt_ends_the_wait(self):
        X.WAY_S, self.answers = 5, [None]
        t = time.monotonic()

        def do(w):
            threading.Timer(0.1, X.desk.HALT.set).start()
            w.click_at(1, 2)
        err, = self.play(do)
        self.assertIsInstance(err, X.desk.Halted)
        self.assertLess(time.monotonic()-t, 1)
        self.assertNotIn("input", self.log)

    def test_done_is_told_after_a_failed_action_too(self):
        def broken(inputs):
            raise ValueError("x")
        X.desk.send = broken
        errs = self.play(lambda w: w.click_at(1, 2), lambda w: w.hover(1, 2))
        self.assertEqual([str(e) for e in errs], ["x", "x"])
        self.assertEqual((len(self.ids("way")), self.ids("way")), (2, self.ids("way.done")))

    def test_nothing_is_asked_when_none_of_ours_is_near_or_without_a_hook(self):
        self.near = False
        self.play(lambda w: w.click_at(1, 2))
        self.assertEqual(self.sent, [])
        self.log = []
        w = X.W.Window(types.SimpleNamespace(uia=None, req=None, me="", secrets=set()), 1)
        w.click_at(1, 2)
        w.hover(1, 2)
        self.assertEqual(self.log, ["front", "input"]*2)

    def test_after_a_hover_they_stay_away_until_the_click(self):
        self.play(lambda w: w.hover(1, 2), lambda w: time.sleep(0.1), lambda w: w.click_at(1, 2))
        self.assertEqual(self.log, ["front", "way", "front", "input"]*2 + ["way.done"]*2)
        self.assertEqual(self.ids("way"), self.ids("way.done"))

    def test_after_a_hover_they_return_in_time_or_when_the_user_needs_them(self):
        self.play(lambda w: w.hover(1, 2), then=lambda: (self.assertEqual(self.ids("way.done"), []), self.host.patch(phase="paused")))
        self.assertEqual(self.ids("way"), self.ids("way.done"))
        self.assertIsNone(self.host.kept)
        self.sent, H.STAY_S = [], 0.05
        self.play(lambda w: w.hover(1, 2), rest=0.2)
        self.assertEqual((len(self.sent), self.ids("way")), (2, self.ids("way.done")))

    def test_a_refusal_reaches_the_model_as_a_note(self):
        def front(w):
            raise ValueError(X.IN_THE_WAY)
        ex = types.SimpleNamespace(overlay=None)

        async def on(fn, *args):
            return fn(*args)
        ex.on = on
        self.assertEqual(asyncio.run(X.O.DeskEx.held(ex, front, None)), (False, X.IN_THE_WAY, False))


class RealWindows(unittest.TestCase):
    """Only looks at what is open; no title is printed."""

    def test_listing(self):
        W = X.W
        now = W.main_windows()
        for h in now:
            self.assertTrue(W.alive(h) and W.title(h))
            self.assertIn(h, W.Window(types.SimpleNamespace(uia=None, req=None, me="", secrets=set()), h).tops())
        front = W.front_window()
        self.assertTrue(front is None or front in now)
        self.assertFalse(W.alive(None) or W.alive(1))
        for h in X.desk.windows(None):
            self.assertTrue(W.main_of(h) == h or W.main_of(h) in now)
        self.assertTrue(all(W.main_of(h) in now for h in now))
        self.assertIsNone(W.front_window({X.desk.pid_of(h) for h in now}))

    def test_behind_ours_is_not_what_always_stays_on_top(self):
        W = X.W
        saved = W._u32, W.is_main, W.main_windows, W.desk.pid_of
        ours, ball, shut, work = 1, 2, 3, 4
        now, front = [ball, shut, work], ours
        W._u32 = types.SimpleNamespace(GetForegroundWindow=lambda: front, GetAncestor=lambda h, how: h, IsIconic=lambda h: h == shut,
                                       GetWindowLongW=lambda h, which: 0x8 if h.value == ball else 0)
        W.is_main, W.main_windows, W.desk.pid_of = lambda h: True, lambda mine=(): now, lambda h: h
        try:
            self.assertEqual(W.front_window({ours}), work)
            front = ball   # they are in it
            self.assertEqual(W.front_window({ours}), ball)
            now, front = [ball, shut], ours
            self.assertEqual(W.front_window({ours}), ball)
            now = [shut]
            self.assertIsNone(W.front_window({ours}))
        finally:
            W._u32, W.is_main, W.main_windows, W.desk.pid_of = saved

    def test_ours_near(self):
        W, d = X.W, X.desk
        h = next((h for h in W.main_windows() if not W._u32.IsIconic(h)), None)
        if h is None:
            self.skipTest("no window open")
        r = W.wintypes.RECT()
        d.user32.GetWindowRect(h, W.ctypes.byref(r))
        mid = (r.left+r.right)//2, (r.top+r.bottom)//2
        self.assertTrue(W.ours_near([mid], {d.pid_of(h)}))
        self.assertTrue(W.ours_near([(r.left-900, mid[1]), (r.right+900, mid[1])], {d.pid_of(h)}))   # only the line crosses it
        self.assertFalse(W.ours_near([mid], set()))
        self.assertFalse(W.ours_near([(90000, 90000)], {d.pid_of(h)}))

    def test_apps(self):
        a = X.W.Apps()
        self.assertEqual([n for n, _ in a.find("计算器")], ["计算器"])
        self.assertTrue(a.find("记事本") and not a.find("没有这个软件啊"))


class ModelTest(unittest.TestCase):
    def ask(self, handler, think="off", purpose=None):
        import httpx
        notes = []

        async def main():
            async with httpx.AsyncClient(transport=httpx.MockTransport(handler)) as client:
                m = models.Model(client, "https://api.example.com/v1/", "k", "m1", notes.append)
                return await m.ask([dict(role="user", content="【快层】")], think, purpose=purpose)
        return asyncio.run(main()), notes

    def test_reply_and_figures(self):
        import httpx
        body = ('data: {"choices":[{"delta":{"content":"{\\"do\\""}}]}\n\ndata: {"choices":[{"delta":{"content":":1}"},"finish_reason":"stop"}]}\n\n'
                'data: {"choices":[],"usage":{"prompt_tokens":10,"completion_tokens":3,"prompt_tokens_details":{"cached_tokens":4}}}\n\ndata: [DONE]\n\n')

        def handler(req):
            self.assertEqual((str(req.url), req.headers["authorization"]), ("https://api.example.com/v1/chat/completions", "Bearer k"))
            return httpx.Response(200, text=body)
        reply, notes = self.ask(handler)
        self.assertEqual((reply["raw"], reply["finish"]), ('{"do":1}', "stop"))
        n = notes[0]
        self.assertEqual((n["purpose"], n["host"], n["input"], n["cached"], n["output"], n["reasoning"], n["result"]),
                         ("fast", "api.example.com", 10, 4, 3, None, "ok"))
        self.assertNotIn("k", [str(v) for v in n.values()])

    def test_half_an_emoji_is_no_failure(self):
        import httpx
        got = []

        def handler(req):
            got.append((req.headers["content-type"], json.loads(req.content)["messages"][0]["content"]))
            return httpx.Response(200, text='data: {"choices":[{"delta":{"content":"1"},"finish_reason":"stop"}]}\n\n')

        async def main():
            async with httpx.AsyncClient(transport=httpx.MockTransport(handler)) as client:
                m, messages = models.Model(client, "https://api.example.com/v1", "k", "m1"), [dict(role="user", content="好\ud83d😀")]
                return (await m.ask(messages, "off"))["finish"], (await m.chat(messages, None))["finish"]
        self.assertEqual(asyncio.run(main()), ("stop", "stop"))
        self.assertEqual(got, [("application/json", "好?😀")]*2)

    def test_every_service_is_asked_in_its_own_words(self):
        import httpx
        got = {}

        async def main():
            def handler(req):
                got.setdefault(req.url.host, []).append({k: v for k, v in json.loads(req.content).items() if k not in ("model", "messages", "stream", "stream_options")})
                return httpx.Response(200, text='data: {"choices":[{"delta":{"content":"1"},"finish_reason":"stop"}]}\n\n')
            async with httpx.AsyncClient(transport=httpx.MockTransport(handler)) as client:
                for host in ("api.deepseek.com", "dashscope.aliyuncs.com", "api.example.com"):
                    for think in ("off", "low"):
                        await models.Model(client, f"https://{host}/v1", "k", "m1").ask([dict(role="user", content="【快层】")], think)
                await models.Model(client, "https://api.deepseek.com/v1", "k", "m1").ask([dict(role="user", content="【总结】")], "off")   # may tell of the user
        asyncio.run(main())
        self.assertEqual(got, {
            "api.deepseek.com": [dict(thinking=dict(type="disabled"), max_tokens=4000, temperature=0, stop=["\n用户"]), dict(thinking=dict(type="enabled"), reasoning_effort="low", max_tokens=4000),
                                 dict(thinking=dict(type="disabled"), max_tokens=4000, temperature=0)],
            "dashscope.aliyuncs.com": [dict(enable_thinking=False, max_tokens=4000, temperature=0, stop=["\n用户"]), dict(enable_thinking=True, max_tokens=4000)],
            "api.example.com": [{}, {}]})

    def test_failures(self):
        import httpx
        reply, notes = self.ask(lambda r: httpx.Response(402, text="no money"), purpose="aim")
        self.assertEqual((reply["raw"], reply["finish"], notes[0]["result"], notes[0]["error"], notes[0]["purpose"], notes[0]["input"]),
                         ("", "http-402", "error", "402", "aim", None))

        def broken(r):
            raise httpx.ConnectError("x")
        reply, notes = self.ask(broken)
        self.assertEqual((reply["finish"], notes[0]["error"]), ("network:ConnectError", "ConnectError"))


    def test_a_reply_cut_off_is_a_failure(self):
        import httpx
        half = 'data: {"choices":[{"delta":{"content":"{\\"do\\""}}]}\n\n'
        for more, why in (("", "incomplete"), ('data: {"error":{"message":"x"}}\n\n', "stream"),
                          ('data: {"choices":[{"delta":{},"finish_reason":"insufficient_system_resource"}]}\n\n', "incomplete")):
            reply, notes = self.ask(lambda r: httpx.Response(200, text=half+more))
            self.assertEqual((reply["raw"], reply["finish"], notes[0]["result"], notes[0]["error"]), ("", "network:"+why, "error", why))

    def test_how_long_the_service_asks_to_wait(self):
        import httpx
        for headers, after in ((dict(), None), ({"Retry-After": "20"}, 20), ({"Retry-After": "Wed, 21 Oct 2026 07:28:00 GMT"}, None)):
            self.assertEqual(self.ask(lambda r: httpx.Response(429, headers=headers))[0].get("after"), after)


    def test_a_pause_does_not_cost_a_new_connection(self):
        from unittest import mock
        body = b'data: {"choices":[{"delta":{"content":"1"},"finish_reason":"stop"}]}\n\n'
        opened, real = [], time.monotonic

        async def serve(reader, writer):
            opened.append(1)
            try:
                while True:
                    head = (await reader.readuntil(b"\r\n\r\n")).lower()
                    await reader.readexactly(int(head.split(b"content-length: ")[1].split(b"\r\n")[0]))
                    writer.write(b"HTTP/1.1 200 OK\r\nContent-Length: %d\r\n\r\n" % len(body)+body)
            except asyncio.IncompleteReadError:
                writer.close()

        async def main():
            server = await asyncio.start_server(serve, "127.0.0.1", 0)
            url = f"http://127.0.0.1:{server.sockets[0].getsockname()[1]}"
            m = H.connector()(dict(model=dict(url=url, key="k", name="m")), lambda r: None)
            ask = lambda: m.ask([dict(role="user", content="【快层】")], "off")
            replies = [await ask()]
            with mock.patch("time.monotonic", lambda: real()+50):   # the user reads for a while
                replies.append(await ask())
                await m.client.aclose()
            server.close()
            return [r["raw"] for r in replies]
        self.assertEqual((asyncio.run(main()), len(opened)), (["1", "1"], 1))


class MicTest(HostTest):
    """What is heard comes in as the events of ears.py; no process, no sound."""

    def play(self, script, *timed, **more):
        def on(m):
            if not (isinstance(m, dict) and m["type"] in ("ready", "onset", "draft", "words", "nothing", "unclear", "error", "text", "level", "others")):
                return m
            return lambda: self.host.mic.event(m)
        serve, H.Mic.serve = H.Mic.serve, lambda mic: setattr(mic, "waiting", []) or setattr(mic, "serving", asyncio.Future())
        M.UNCLEAR_S, M.AFTER_TALK_S = 0.4, 0.1
        try:
            return super().play(script, *((at, on(m)) for at, m in timed), setup=dict(mic=dict(enabled=True)), **more)
        finally:
            H.Mic.serve = serve

    def mics(self):
        return [m["mic"] for m in self.sent if m["type"] == "mic"]

    def orders(self):
        return self.host.mic.waiting

    ONSET, READY = dict(type="onset"), dict(type="ready")

    @staticmethod
    def words(text):
        return dict(type="words", text=text)

    def test_heard_without_a_task(self):
        m = Script("是", slow(click("A")), DONE)
        self.play(m, (0, self.READY), (0.05, self.ONSET), (0.1, dict(type="draft", text="点")), (0.15, self.words("点 A")))
        self.assertEqual(self.mics()[:4], [dict(state="listening"), dict(state="hearing"), dict(state="hearing", draft="点"),
                                           dict(state="listening", heard="点 A")])
        self.assertIn("听到：\n点 A", m.asked[0][1]["content"])
        self.assertIn("用户（语音）：「点 A」", m.asked[1][1]["content"])
        self.assertEqual(self.items(), [("user", "点 A"), ("step", "点击“A”")])
        self.assertTrue(next(x["item"] for x in self.sent if x["type"] == "item")["voice"])
        self.assertEqual([x["record"]["quick"] for x in self.sent if x["type"] == "usage.record" and "quick" in x["record"]], [False])

    def test_not_meant_for_it(self):
        self.play(Script("否"), (0, self.READY), (0.05, self.words("吃饭了")))
        self.assertEqual((self.mics()[-1], self.items(), self.phases()), (dict(state="listening", ignored=True), [], []))
        h = self.play(Script("是", '{"ignored":true,"act":null}'), (0, self.READY), (0.05, self.words("吃饭了")))
        self.assertEqual((self.mics()[-1]["ignored"], self.items(), self.phases(), h.status), (True, [], ["working", "idle"], dict(phase="idle")))

    def test_only_shown_while_the_user_tries_it(self):
        m = Script()
        first = dict(type="setup", mic=dict(enabled=True, trying=True, soon=True))
        self.play(m, (0, first), (0, self.READY), (0.05, self.ONSET), (0.1, self.words("点 A")), (0.3, self.ONSET), (0.35, dict(type="unclear")))
        self.assertEqual((m.asked, self.items(), self.phases()), ([], [], []))
        self.assertEqual(self.mics()[-3:], [dict(state="listening", heard="点 A"), dict(state="hearing"), dict(state="listening", unclear=True)])
        self.assertIn(dict(warm=True), self.orders())   # loaded before it is needed
        late = [(0, first), (0, self.READY), (0.05, self.ONSET), (0.1, dict(type="setup", mic=dict(enabled=True))), (0.2, self.words("点 A"))]
        self.play(m, *late)   # begun before it was over
        self.assertEqual((m.asked, self.items()), ([], []))
        m = Script("是", slow(click("A")), DONE)   # and done again afterwards
        self.play(m, (0, first), (0, self.READY), (0.05, dict(type="setup", mic=dict(enabled=True))), (0.1, self.words("点 A")))
        self.assertEqual(self.items(), [("user", "点 A"), ("step", "点击“A”")])

    def test_nobody_to_ask(self):
        self.play(Script(), (0, self.READY), (0.05, self.words("点 A")), key=False)
        self.assertEqual((self.mics()[-1], self.phases()), (dict(state="listening", unjudged="点 A"), []))

    def test_changed_by_voice(self):
        self.play(Script((slow(click("A")), 0.3), slow(click("B")), DONE), (0, self.SAY), (0, self.READY), (0.1, self.ONSET), (0.5, self.words("点 B")))
        self.assertEqual((self.desk.ex[0].clicks, self.items()), (["B"], [("user", "做事"), ("user", "点 B"), ("step", "点击“B”")]))

    def test_talk_beside_a_question_leaves_it_open(self):
        m = Script(slow(None, dict(text="红还是蓝？")), '{"ignored":true,"act":null}', slow(click("红")), DONE)
        self.play(m, (0, self.SAY), (0.5, self.ONSET), (0.55, self.words("你先吃")), (1.0, lambda: self.seen.append(dict(self.host.status))),
                  (1.05, dict(type="say", text="红")))
        self.assertEqual((self.seen[-1]["phase"], self.seen[-1]["question"]), ("asking", dict(text="红还是蓝？")))
        self.assertNotIn(("user", "你先吃"), self.items())
        self.assertEqual(sum(k == "question" for k, _ in self.items()), 1)

    seen = []

    def unclear(self, *then):
        self.play(Script((slow(click("A")), 0.3), DONE), (0, self.SAY), (0, self.READY), (0.1, self.ONSET), (0.45, dict(type="unclear")), *then)
        self.assertEqual(self.desk.ex[0].clicks, ["A"])
        self.assertEqual(self.items(), [("user", "做事"), ("step", "点击“A”")])
        return [m["status"].get("pause") for m in self.sent if m["type"] == "status" and m["status"]["phase"] == "paused"]

    def test_not_made_out_goes_on_by_itself(self):
        p = self.unclear()
        self.assertEqual((len(p), p[0]["why"], "until" in p[0]), (1, "unclear", True))
        self.assertFalse(any(m.get("unclear") for m in self.mics()))

    def test_not_made_out_then_go_on(self):
        self.unclear((0.5, dict(type="resume")))
        p = self.unclear((0.5, self.ONSET), (1.2, self.words("继续。")))   # longer than the wait: they are talking
        self.assertEqual(["until" in x for x in p], [True, False])

    def test_not_made_out_without_a_task(self):
        self.play(Script(), (0, self.READY), (0.05, self.ONSET), (0.1, dict(type="unclear")))
        self.assertEqual((self.mics()[-1], self.phases()), (dict(state="listening", unclear=True), []))

    def test_words_wait_for_a_confirmation(self):
        self.play(Script(slow(click("发送")), slow(click("B")), DONE), (0, self.SAY), (0.4, self.ONSET), (0.5, self.words("然后点 B")), (0.7, self.yes()))
        self.assertEqual(self.desk.ex[0].clicks, ["发送", "B"])
        self.assertIn("（语音）：「然后点 B」", str(self.model.asked[1][-3:]))
        self.assertIn(("user", "然后点 B"), self.items())

    def answer(self, *timed, yes=False):
        """A task that asks before its click on 发送, some 0.1 s after its start; what the user then said or did."""
        self.play(Script(slow(click("发送")), *[DONE] if yes else 2*[slow(None, dict(text="好"), plan=())]), (0, self.SAY), (0, self.READY), *timed)
        return [(m["item"]["text"], m["item"]["yes"]) for m in self.sent if m["type"] == "item" and m["item"]["kind"] == "confirm"], self.desk.ex[0].clicks

    def test_answered_by_voice(self):
        ASKED = "点击“发送”？（邮件）"
        said = lambda *w: [x for n, t in enumerate(w) for x in ((1.2+n/2, self.ONSET), (1.3+n/2, self.words(t)))]   # noqa: E731
        self.assertEqual(self.answer(*said("同意。"), yes=True), ([(ASKED, True)], ["发送"]))
        self.assertEqual(([t for k, t in self.items() if k == "user"], len(self.model.asked)), (["做事"], 2))   # no model hears of it
        self.assertEqual(self.answer(*said("不同意")), ([(ASKED, False)], []))
        for words in ("我不同意", "同意吧", "可以"):   # only just what the button says
            self.assertEqual(self.answer(*said(words), (2, self.yes(False))), ([(ASKED, False)], []))
            self.assertTrue(any(m["type"] == "status" and m["status"].get("held") == words for m in self.sent))

    def test_no_answer_by_voice(self):
        no = ([("点击“发送”？（邮件）", False)], [])
        self.assertEqual(self.answer((0.45, self.ONSET), (1.2, self.words("同意")), (1.5, self.yes(False))), no)   # begun before they could read it
        cut = dict(type="words", text="同意", cut=True)   # it may have been 不同意
        self.assertEqual(self.answer((1.2, self.ONSET), (1.3, cut), (1.5, self.yes(False))), no)
        self.assertTrue(any(m.get("unclear") for m in self.mics()))
        self.assertFalse(any(m["type"] == "status" and m["status"].get("held") for m in self.sent))

    def test_answered_from_the_box(self):
        talk = lambda on, **m: dict(type="mic.talk", on=on, **m)  # noqa: E731
        box = lambda focused, text: dict(type="input", focused=focused, text=text)  # noqa: E731
        enter = lambda at, t="同意": [(at, dict(type="say", text=t)), (at+0.02, box(False, False))]  # noqa: E731
        said = ([("点击“发送”？（邮件）", True)], ["发送"])
        no = ([("点击“发送”？（邮件）", False)], [])
        held = [(1.2, dict(type="mic.near", on=True)), (1.6, talk(True)), (1.7, dict(type="level", level=0.5)), (1.9, talk(False))]
        # held to talk, then Enter
        self.assertEqual(self.answer(*held, (2, dict(type="text", text="同意")), (2.05, box(True, True)), *enter(2.3), yes=True), said)
        self.assertEqual([x for x in self.desk.log if x != "unwatch"][-1], "free")   # the click must not find itself held up
        self.assertEqual([o for o in self.orders() if "near" in o], [dict(near=True)])
        # its start is missing: it does not even get into the box
        self.assertEqual(self.answer(*held, (2, dict(type="text", text="同意", cut=True)), (2.3, self.yes(False))), no)
        self.assertFalse(any(m["type"] == "mic.text" for m in self.sent))
        self.assertIn("cut", [m.get("unclear") for m in self.mics()])   # and the user is told why
        # a no is a no without its start as well, and the recognizer likes to add a full stop
        self.assertEqual(self.answer(*held, (2, dict(type="text", text="不同意。", cut=True)), (2.05, box(True, True)), *enter(2.3, "不同意。")), no)
        self.assertEqual(self.answer(*held, (2, dict(type="text", text="同意。")), (2.05, box(True, True)), *enter(2.3, "同意。"), yes=True), said)
        # written by hand
        self.assertEqual(self.answer((1.1, box(True, False)), (1.2, box(True, True)), *enter(1.4), yes=True), said)
        # begun as it had only just come up
        self.assertEqual(self.answer((0.5, box(True, False)), (0.55, box(True, True)), *enter(1.4), (1.8, self.yes(False))), no)

    def test_talking_is_shown_once_there_is_sound(self):
        talk = lambda on, **m: dict(type="mic.talk", on=on, **m)  # noqa: E731
        self.play(Script(), (0, self.READY), (0.05, talk(True)), (0.1, lambda: self.seen.append(self.mics()[-1]["state"])),
                  (0.15, dict(type="level", level=0.5)), (0.2, talk(False)), (0.25, dict(type="text", text="好")))
        self.assertEqual((self.seen[-1], [m["state"] for m in self.mics()]), ("listening", ["listening", "talking", "recognizing", "listening"]))

    def test_going_on_by_voice(self):
        got = []

        def offered():
            self.host.jobs.shown = [dict(id="a1", conversation=None, state="offer", then="重启")]
            self.host.jobs.handle = lambda kind, m: got.append((kind, m["id"], m["yes"]))
            self.host.asks()
        for n, words in enumerate(("继续", "先不用。")):
            self.play(Script(), (0, self.READY), (0.05, offered), (1.2, self.ONSET), (1.3, self.words(words)))
            self.assertEqual(got[n:], [("job.go", "a1", n == 0)])

    def test_hold_to_talk(self):
        talk = lambda on, **m: dict(type="mic.talk", on=on, **m)  # noqa: E731
        self.play(Script((slow(click("A")), 0.2), DONE), (0, self.SAY), (0, self.READY), (0.1, talk(True)), (0.2, dict(type="level", level=0.5)), (0.4, talk(False)),
                  (0.6, lambda: self.seen.append(list(self.desk.ex[0].clicks))), (0.65, dict(type="text", text="点 B")))
        self.assertEqual(self.seen[-1], [])   # the task waits meanwhile
        self.assertEqual(self.desk.ex[0].clicks, ["A"])
        self.assertEqual([m["state"] for m in self.mics()], ["listening", "talking", "recognizing", "listening"])
        got = [m["type"] for m in self.sent if m["type"].startswith("mic.")]
        self.assertEqual(got, ["mic.level", "mic.text"])
        self.assertEqual([o for o in self.orders() if "talk" in o], [dict(talk=True), dict(talk=False, cancel=False)])

    def test_hold_and_nothing_comes_of_it(self):
        self.play(Script(), (0, dict(type="mic.talk", on=True)), (0.05, dict(type="mic.talk", on=False, cancel=True)),
                  (0.1, dict(type="mic.talk", on=True)), (0.15, dict(type="mic.talk", on=False)), (0.2, dict(type="text", text="")),
                  (0.25, dict(type="mic.talk", on=True)), (0.3, dict(type="error", text="打不开")))
        self.assertEqual(self.mics()[-1]["state"], "failed")
        self.assertEqual(sum(m.get("unclear", False) for m in self.mics()), 1)
        self.assertIn(dict(type="toast", title="没能录音", text="打不开"), self.sent)

    BOX = staticmethod(lambda focused, text=False: dict(type="input", focused=focused, text=text))

    def test_failed_and_again(self):
        self.play(Script(), (0, self.READY), (0.1, self.BOX(True)), (0.15, self.BOX(True, True)), (0.2, self.BOX(False, True)), (0.25, self.BOX(False)),
                  (0.28, lambda: self.seen.append([o["mute"] for o in self.orders() if "mute" in o])),
                  (0.3, dict(type="error", text="拔掉了")), (0.4, dict(type="mic.restart")), (0.45, self.READY),
                  (0.5, dict(type="setup", mic=dict(enabled=False))))
        self.assertEqual([m["state"] for m in self.mics()], ["listening", "automuted", "listening", "failed", "listening", "off"])
        self.assertEqual(self.seen[-1], [True, False])

    def test_another_program_records(self):
        app = lambda name: dict(type="others", app=name)  # noqa: E731
        self.play(Script(), (0, self.READY), (0.05, self.ONSET), (0.1, app("微信输入法")), (0.1, dict(type="nothing")), (0.15, self.BOX(True, True)),
                  (0.2, dict(type="mic.anyway")), (0.25, app(None)), (0.3, self.BOX(True)))
        self.assertEqual(self.mics(), [dict(state="listening"), dict(state="hearing"), dict(state="automuted", by="微信输入法"), dict(state="automuted"),
                                       dict(state="listening")])
        self.assertIn(dict(anyway=True), self.orders())

    def taken(self):
        return [m["type"] for m in self.sent].count("mic.taken")

    def test_said_from_the_empty_box(self):
        self.play(Script("是", slow(click("A")), DONE), (0, self.READY), (0.05, self.BOX(True)), (0.1, self.ONSET), (0.2, self.words("点 A")))
        kinds = [m["type"] for m in self.sent]
        self.assertLess(kinds.index("mic.taken"), kinds.index("status"))
        self.assertEqual((self.desk.ex[0].clicks, "paused" in self.phases()), (["A"], False))
        self.play(Script("否"), (0, self.READY), (0.05, self.BOX(True)), (0.1, self.ONSET), (0.2, self.words("吃饭了")))
        self.assertEqual((self.taken(), self.mics()[-1], self.phases()), (0, dict(state="listening", ignored=True), []))

    def test_talk_beside_the_empty_box_in_a_task(self):
        m = Script((slow(click("A")), 0.4), "否", "是", slow(click("B")), DONE)
        self.play(m, (0, self.SAY), (0, self.READY), (0.1, self.ONSET), (0.2, self.BOX(True)), (0.25, self.words("你先吃")),
                  (0.8, lambda: self.seen.append((self.taken(), self.host.status["phase"], self.host.session.speaking))),
                  (0.9, self.ONSET), (1.0, self.words("不对，点 B")), (1.1, self.BOX(False)))
        self.assertEqual(self.seen[-1], (0, "paused", False))
        self.assertIn("正在做的任务：用户说「做事」", m.asked[1][1]["content"])
        self.assertEqual((self.taken(), self.desk.ex[0].clicks), (1, ["B"]))
        self.assertNotIn(("user", "你先吃"), self.items())

    def test_written_before_it_was_judged(self):
        self.play(Script(("是", 0.3)), (0, self.READY), (0.05, self.BOX(True)), (0.1, self.ONSET), (0.15, self.words("点 A")), (0.25, self.BOX(True, True)))
        self.assertEqual((self.taken(), self.phases(), self.mics()[-1]), (0, [], dict(state="automuted")))

    def test_answered_by_voice_from_the_empty_box(self):
        got = self.answer((1.1, self.BOX(True)), (1.2, self.ONSET), (1.3, self.words("同意")), (1.35, self.BOX(False)), yes=True)
        self.assertEqual((got, self.taken()), (([("点击“发送”？（邮件）", True)], ["发送"]), 1))

    def stopped(self, *timed, asked=1):
        """What was heard ended the task before its first click, and no model was asked about it."""
        m = Script((slow(click("A")), 0.6), DONE)
        h = self.play(m, (0, self.SAY), (0, self.READY), *timed)
        self.assertEqual((h.status.get("outcome"), len(m.asked), self.desk.ex[0].clicks), ("stopped", asked, []))
        self.assertEqual(self.items(), [("user", "做事"), ("notice", "已停止")])

    def test_stopped_by_voice(self):
        self.stopped((0.1, self.ONSET), (0.3, self.words("停。")))
        self.assertIn(dict(state="listening", heard="停。"), self.mics())
        self.stopped((0.1, self.ONSET), (0.2, dict(type="unclear")), (0.3, self.ONSET), (0.4, self.words("停止")))   # not made out at first
        self.stopped((0.05, self.BOX(True)), (0.1, self.ONSET), (0.3, self.words("停吧")), (0.35, self.BOX(False)))
        self.assertEqual(self.taken(), 1)

    def test_stopped_by_holding_to_talk(self):
        talk = lambda on: dict(type="mic.talk", on=on)  # noqa: E731
        held = [(0.05, talk(True)), (0.06, self.BOX(True)), (0.1, dict(type="level", level=0.5)), (0.2, talk(False))]
        self.stopped(*held, (0.3, dict(type="text", text="停。")), (0.32, self.BOX(False)))   # at once, without Enter
        self.assertEqual((self.taken(), [m for m in self.sent if m["type"] == "mic.text"], self.mics()[-1]["state"]), (1, [], "listening"))
        # into words already there it goes like any other
        got = []
        self.play(Script((slow(click("A")), 0.6), DONE), (0, self.SAY), (0, self.READY), (0.03, self.BOX(True, True)), *held[:1], *held[2:],
                  (0.3, dict(type="text", text="停")), (0.4, lambda: got.append(self.host.busy())), (0.5, self.BOX(False)))
        self.assertEqual((got, [m["text"] for m in self.sent if m["type"] == "mic.text"]), ([True], ["停"]))

    def test_stop_heard_with_nothing_to_stop(self):
        self.play(Script("否"), (0, self.READY), (0.05, self.ONSET), (0.1, self.words("停")))
        self.assertEqual((self.mics()[-1], self.items()), (dict(state="listening", ignored=True), []))
        self.play(Script(), (0, self.READY), (0.05, dict(type="mic.talk", on=True)), (0.1, dict(type="mic.talk", on=False)), (0.15, dict(type="text", text="停")))
        self.assertEqual([m["text"] for m in self.sent if m["type"] == "mic.text"], ["停"])

    def test_the_names_on_screen_help_only_during_the_task(self):
        self.play(Script((slow(click("A")), 0.3), DONE), (0, self.SAY),
                  (0.2, lambda: setattr(self.desk.ex[0], "nodes", [types.SimpleNamespace(name=n, type="列表项", ctype=50007, value="", parent=types.SimpleNamespace(ctype=50033, parent=None)) for n in ("Sheet2", "", "长"*40, "Sheet2")])))
        self.assertEqual([o["names"] for o in self.orders() if "names" in o], [["Sheet2"], []])


    def test_the_words_the_user_wrote_down(self):
        with tempfile.TemporaryDirectory() as home:
            file = Path(home)/"rules"/"words.json"
            file.parent.mkdir()
            put = lambda text: lambda: file.write_text(text, "utf8")   # noqa: E731
            put('{"*": ["周会"], "weixin": ["王珞珈"], "excel": ["老报表"]}')()
            target = lambda h: dict(type="target", hwnd=h)   # noqa: E731
            self.play(Script((slow(click("A")), 0.2), DONE), (0, dict(type="setup", home=home)), (0.02, target(1)), (0.04, target(2)), (0.06, self.SAY),
                      (0.5, put("{坏了")), (0.52, self.ONSET), (0.54, put('{"weixin": ["李慕白"]}')), (0.56, self.ONSET), (0.6, dict(type="nothing")))
        got = [o["names"] for o in self.orders() if "names" in o]
        self.assertEqual(got[:3], [["周会", "王珞珈", "老报表"], ["周会", "老报表", "王珞珈"], ["周会", "老报表"]])   # during a task only this app's
        self.assertIn(["李慕白"], got)   # broken in between: nothing changed


# The base class runs its own tests already.
for name in [n for n in vars(HostTest) if n.startswith("test_")]:
    setattr(MicTest, name, None)


class ProcessTest(unittest.TestCase):
    def test_lines_in_and_out(self):
        p = subprocess.Popen([sys.executable, str(HERE/"host.py")], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        timer = threading.Timer(20, p.kill)
        timer.start()
        try:
            out, err = p.communicate('不是 JSON\n{"type":"say","text":"做事"}\n'.encode("utf8"))
        finally:
            timer.cancel()
        lines = [json.loads(x) for x in out.decode("utf8").splitlines()]
        self.assertEqual([x["type"] for x in lines], ["ready", "status", "status"])   # the last one puts the error away
        self.assertEqual(lines[1]["status"]["error"]["kind"], "key")
        self.assertIn(b"JSONDecodeError", err)
        self.assertEqual(p.returncode, 0)


if __name__ == "__main__":
    unittest.main()
