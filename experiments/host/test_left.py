"""A task that was not done when the core broke down, or the app was closed, and going on with it: see left.py. The host,
session, trace and files are real, the model is scripted and the desktop is a stand-in."""
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import time
import unittest
from unittest import mock

import test_jobs as B
from test_host import DONE, click, slow
import jobs as J
import left as L

RESUME = dict(type="job.resume", conversation="k1", id="main")
END = slow(None, plan=())
BREAK = slow(click("崩"))   # the executor raises in the middle of it


class LeftTest(B.JobTest):
    for name in [n for n in dir(B.JobTest) if n.startswith("test_")]:
        locals()[name] = None   # those of the base are not run again
    del name

    def setUp(self):
        super().setUp()
        self.asked = []

    def trace(self, conversation="k1"):
        return self.home/"history"/conversation/"trace.jsonl"

    def first(self, m):
        """What the model is told at the start."""
        return m.asked[0][1]["content"]

    def resume(self, *replies, items=()):
        """The app is started again and the user presses the button."""
        m = B.Both(*replies)
        with mock.patch.object(B.T.HostTest, "SAY", lambda *_: (self.host.handle(dict(type="conversation", id="k1", items=list(items))), self.host.handle(RESUME))):
            self.go(m)
        return m

    def broken(self, *replies, **more):
        m = B.Both(*replies, BREAK)
        self.go(m, **more)
        self.assertEqual(self.jobs()[-1], [("main", "left")])
        return m

    def test_it_goes_on_with_what_was_done(self):
        self.broken(slow(click("A"), dict(text="先点 A")))
        self.assertEqual([m["jobs"][0]["title"] for m in self.sent if m["type"] == "jobs"][-1], "做事")
        m = self.resume(slow(click("B")), DONE)
        told = self.first(m)
        for x in ("「做事」", '"target": "A"}：已点击', "你告诉用户：先点 A", '"plan": ["第一步", "第二步"]', "预算.xlsx - Excel"):
            self.assertEqual(told.count(x), 1, x)
        self.assertRegex(told, r'中断时正在执行 \{"do": "click", "target": "崩"\}.*没有记下结果')
        self.assertEqual((self.desk.ex[-1].clicks, self.phases(), self.host.status["outcome"], self.host.status["task"]), (["B"], ["working", "done"], "ok", "做事"))
        self.assertEqual([x for x in self.items() if x[0] == "user"], [])   # nobody said anything
        self.assertEqual(self.jobs()[-1], [])

    def test_it_waits_for_an_answer_like_any_task_of_the_user(self):
        self.broken()
        with mock.patch.object(B.T.HostTest, "SAY", RESUME):
            self.go(B.Both(slow(None, dict(text="看不出发没发，请你看一下"))), (0.6, lambda: self.asked.append(self.host.status["phase"])), (0.7, dict(type="stop")))
        self.assertEqual(self.asked, ["asking"])

    def test_its_own_entries_are_not_told_as_over(self):
        self.broken()
        at = json.loads(self.trace().read_text("utf8").splitlines()[0])["at"]
        m = self.resume(END, items=[dict(kind="user", text="更早的话", at=at-5), dict(kind="user", text="做事", at=at), dict(kind="step", text="点过了", ok=True, at=at+9)])
        self.assertIn("更早的话", self.first(m))
        self.assertNotIn("点过了", self.first(m))

    def test_one_that_ended_is_not_told_of(self):
        for how, replies, timed in (("done", (slow(click("A")), DONE), ()), ("stopped", (slow(click("慢")),), ((0.2, dict(type="stop")),))):
            with self.subTest(how):
                self.go(B.Both(*replies), *timed)
                self.assertEqual(self.jobs(), [])
                with mock.patch.object(B.T.HostTest, "SAY", lambda *_: None):
                    self.go(B.Both())
                self.assertEqual(self.jobs(), [])

    def test_done_but_still_open_for_a_correction(self):
        entries = [dict(task="t1", kind=k, **more) for k, more in (("start", dict(text="做事", at=1)), ("call", {}), ("idle", dict(status="done")))]
        self.trace().parent.mkdir()
        for more, left in (((), False), ([dict(task="t1", kind="stop", closing=True), dict(task="t1", kind="end", status="stopped")], False),
                           ([dict(task="t1", kind="user", text="再改改")], True)):
            self.trace().write_text("".join(json.dumps(e)+"\n" for e in [*entries, *more]), "utf8")
            self.assertEqual(L.read(self.trace()) is not None, left, more)

    def test_closing_the_app_in_the_middle(self):
        self.go(B.Both(slow(click("慢"))), (0.2, dict(type="stop", quitting=True)))
        with mock.patch.object(B.T.HostTest, "SAY", lambda *_: None):
            self.go(B.Both())
        self.assertEqual(self.jobs(), [[("main", "left")]])

    def test_a_damaged_trace_does_not_keep_a_failed_task_going(self):
        self.trace().parent.mkdir()
        self.trace().write_text(json.dumps(dict(task="t1", kind="start"))+"\n", "utf8")   # valid, but without its words

        class Ex(B.JobEx):
            def __init__(self, *_):
                raise OSError("no window")
        with mock.patch("sys.stderr", io.StringIO()) as err:
            self.go(B.Both(), make=Ex)
        self.assertEqual((self.host.status["phase"], self.host.status["outcome"], self.jobs()), ("done", "failed", []))
        self.assertIn("KeyError", err.getvalue())

    def test_the_user_does_not_want_it(self):
        self.broken()
        for say in (lambda *_: self.host.handle(dict(RESUME, type="job.stop")), lambda *_: None):
            with mock.patch.object(B.T.HostTest, "SAY", say):
                self.go(B.Both())
            self.assertEqual((self.jobs() or [[]])[-1], [])

    def test_a_job_the_user_does_not_want(self):
        self.go(B.Both(B.hand(task="改端口"), job=[(self.edit()[0], 5)]), (0.6, self.leave))
        for say in (lambda *_: self.host.handle(dict(type="job.stop", conversation="k1", id="a1")), lambda *_: None):
            with mock.patch.object(B.T.HostTest, "SAY", say):
                self.go(B.Both())
            self.assertEqual((self.jobs() or [[]])[-1], [])
            self.assertEqual(self.items(), [])

    def test_new_words_take_its_place(self):
        self.broken()
        m = B.Both(slow(click("B")), DONE)
        with mock.patch.object(B.T.HostTest, "SAY", dict(type="say", text="接着弄")):
            self.go(m)
        self.assertRegex(self.first(m), r'这件事没做完.*"target": "崩"')
        self.assertEqual(self.jobs(), [[("main", "left")], []])

    def test_broken_off_twice(self):
        a, b = self.work/"a.txt", self.work/"b.txt"
        self.broken(slow(dict(do="write", path=str(a), content="一")))
        self.resume(slow(dict(do="write", path=str(b), content="二")), BREAK)
        self.assertEqual(self.jobs()[-1], [("main", "left")])
        m = self.resume(END)
        told = self.first(m)
        self.assertEqual([told.count(x) for x in ("「做事」", "a.txt", "b.txt", '"plan"', "没有记下结果")], [1, 1, 1, 1, 2])
        self.assertEqual([[Path(f["path"]).name for f in r["files"]] for r in self.results()], [["a.txt", "b.txt"]])   # to be taken back

    def test_words_nobody_took_up(self):
        self.go(B.Both(slow(click("慢")), (END, 5)), (0.2, dict(type="say", text="改点 B")), (0.9, dict(type="stop", quitting=True)))
        told = self.first(self.resume(END))
        self.assertLess(told.index("「做事」"), told.index("「改点 B」"))
        self.assertIn("最后说的话你还没有照着做", told)

    def test_it_is_told_of_in_a_new_conversation(self):
        self.broken()
        for name, days in (("k2", 1), ("k3", J.LEFT_DAYS+1)):
            self.trace(name).parent.mkdir()
            self.trace(name).write_bytes(self.trace().read_bytes())
            os.utime(self.trace(name), (time.time()-86400*days,)*2)
        with mock.patch.object(B.T.HostTest, "SAY", dict(type="conversation", id="k9", items=[])):
            self.go(B.Both(), (0.3, lambda: None))
        self.assertEqual({j["conversation"] for j in [m["jobs"] for m in self.sent if m["type"] == "jobs"][-1]}, {"k1", "k2"})

    def test_a_running_task_is_none(self):
        self.go(B.Both((slow(click("A")), 0.5), DONE))
        self.assertEqual(self.jobs(), [])

    def test_the_process_is_killed_in_the_middle_of_an_action(self):
        code = ("import os, test_left as T\n"
                "class Ex(T.B.JobEx):\n"
                "    async def act(self, a, words):\n"
                "        return await super().act(a, words) if a['target'] == 'A' else os._exit(9)\n"
                f"t = T.LeftTest('leave'); t.setUp(); t.home, t.work = T.Path({str(self.home)!r}), T.Path({str(self.work)!r})\n"
                "t.go(T.B.Both(T.slow(T.click('A')), T.slow(T.click('发送'))), make=Ex)\n")
        got = subprocess.run([sys.executable, "-c", code], cwd=Path(__file__).parent, capture_output=True, timeout=50)
        self.assertEqual(got.returncode, 9, got.stderr.decode("utf8", "replace"))
        told = self.first(self.resume(END))
        self.assertIn('"target": "A"}：已点击', told)
        self.assertRegex(told, r'中断时正在执行 \{"do": "click", "target": "发送"\}')


class ReadTest(unittest.TestCase):
    def told(self, *entries):
        return L.Left([dict(task="t1", kind="start", text="整理表格", at=5), *(dict(e, task="t1") for e in entries)]).opening()

    @staticmethod
    def did(what, note="好"):
        return dict(kind="act", act=dict(do="click", target=what)), dict(kind="acted", ok=True, note=note)

    def test_a_summary_takes_the_place_of_what_it_sums_up(self):
        told = self.told(dict(kind="summarizing"), dict(kind="summarized", text="第一份"), *self.did("甲"), dict(kind="user", text="用蓝色"), dict(kind="summarizing"), *self.did("乙"),
                         dict(kind="summarized", text="第二份"), *self.did("丙"))
        self.assertEqual([x in told for x in ("第一份", "甲", "「用蓝色」", "第二份", "乙", "丙", "「整理表格」")], [False, False, True, True, True, True, True])
        self.assertIn("没有记下", self.told(dict(kind="summarizing"), dict(kind="no_summary", text=""), dict(kind="act", act=dict(do="click"))))

    def test_long_ones_lose_the_oldest_but_no_words(self):
        told = self.told(*self.did("最早"), dict(kind="user", text="用蓝色"), *(e for i in range(40) for e in self.did(f"第{i}个", "长"*1000)), *self.did("最后", "很"*9000))
        self.assertLess(len(told), L.STORY+2000)
        self.assertEqual([x in told for x in ("最早", "「整理表格」", "「用蓝色」", "最后", "省略")], [False, True, True, True, True])

    def test_words_that_were_not_meant_for_us(self):
        told = self.told(dict(kind="understood"), dict(kind="user", text="晚上吃什么", voice=True), dict(kind="ignored"), dict(kind="user", text="快点", voice=True))
        self.assertNotIn("晚上吃什么", told)
        self.assertIn("（语音）：「快点」", told)

    def test_what_the_user_was_asked(self):
        ask = dict(kind="mark", text="删哪一行？"), dict(kind="idle", status="waiting")
        self.assertIn("还没有回答", self.told(*ask))
        self.assertNotIn("还没有回答", self.told(*ask, dict(kind="user", text="第二行")))

    def test_looking_and_waiting_do_no_harm(self):
        for act in (dict(do="look"), dict(do="view"), dict(do="wait", s=3)):
            self.assertNotIn("没有记下", self.told(dict(kind="act", act=act)))

    def test_a_task_the_background_began(self):
        left = L.Left([dict(task="t1", kind="start", text="重启软件", at=5, opening="后台 a1 做完了", words=["改端口，再重启"])])
        self.assertEqual((left.words, left.title), (["改端口，再重启"], "重启软件"))
        self.assertTrue("后台 a1 做完了" in left.opening() and "「改端口，再重启」" in left.opening())


if __name__ == "__main__":
    unittest.main()
