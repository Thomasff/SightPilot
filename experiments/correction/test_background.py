"""Work in the background as the session sees it: messages that go along with the next call, waits, and asking before the
mouse is taken from the user. The executor stands in for host/executor.py."""
import asyncio
import json
import time
import unittest
from unittest import mock

import core
from core import Session
from test_core import FakeEx, ListEx, Model, click, kinds, slow

DONE = '{"do":"done"}'


def reply(**fields):
    return json.dumps(dict(json.loads(slow(fields.pop("act", None), plan=fields.pop("plan", ("步骤",)))), **fields), ensure_ascii=False)


class BackEx(ListEx):
    """then: something is to follow once a1 is done. settles: a message ends the wait for a1."""
    free_verbs = {"read", "wait"}

    def __init__(self):
        super().__init__()
        self.box, self.mail_since, self.mail_urgent, self.then, self.sent, self.refuse = [], None, False, False, [], False
        self.left = None

    def post(self, s, text, urgent=True):
        self.box.append(text)
        self.mail_since, self.mail_urgent = self.mail_since or time.monotonic(), urgent
        s.nudge()

    def mail(self):
        text, self.box, self.mail_since = "\n".join(self.box), [], None
        return text

    async def agent(self, a, words, latest):
        self.sent.append((a, list(words), list(latest)))
        self.then = self.then or bool(a.get("then"))
        return (False, "没有送到：没有 a9", None) if self.refuse else (True, "已派出后台工作 a1", "a1")

    def awaited(self):
        return "a1" if self.then else None

    async def wait_until(self, a, stopped):
        if "agent" not in a:
            while not stopped():
                await asyncio.sleep(0.01)
            return True, "没等到", "stopped"
        while not self.box and not stopped():
            await asyncio.sleep(0.01)
        self.then = False
        return True, self.mail() or "还在做", "met"

    async def run(self, a, words, may_start, stopped, leave=lambda: False):
        while not stopped() and not leave():
            await asyncio.sleep(0.01)
        self.left = bool(leave())
        return True, "转到了后台", dict(left=True)


class Background(unittest.TestCase):
    def setUp(self):
        for name, value in dict(SETTLE_MS=20, FIRST_MS=20, POLL_MS=10, MAIL_S=0.4, QUIET_S=0.05, STEP_GAP_S=0.01).items():
            p = mock.patch.object(core, name, value)
            p.start()
            self.addCleanup(p.stop)

    def go(self, ex, *replies, timed=(), **more):
        self.m = Model(*((r if isinstance(r, tuple) else (r, 0)) for r in replies))
        s = self.s = Session("做事", ex, self.m, idle_s=0.05, listen=True, patient=True, **more)

        async def main():
            for at, do in timed:
                asyncio.get_running_loop().call_later(at, do, s)
            return await asyncio.wait_for(s.run(), 8)
        return asyncio.run(main())

    def told(self, n):
        return str(self.m.requests[n][-4:])

    def test_work_is_handed_over_beside_an_action(self):
        ex = BackEx()
        self.assertEqual(self.go(ex, reply(act=click("A"), agent=dict(task="改配置")), DONE), "done")
        self.assertEqual((ex.sent, ex.done), ([(dict(task="改配置"), ["做事"], ["做事"])], ["A"]))
        self.assertIn("已派出后台工作 a1", self.told(1))
        self.assertLess(kinds(self.s).index("agent"), kinds(self.s).index("understood"))

    def test_nothing_else_to_do_ends_the_task_or_waits(self):
        ex = BackEx()   # nothing is to follow: the task is over
        self.assertEqual(self.go(ex, reply(agent=dict(task="改配置"))), "done")
        ex = BackEx()   # something is: not taken for a question to the user
        self.go(ex, reply(agent=dict(task="改配置", then="重启")), slow(click("重启")), DONE, timed=[(0.3, lambda s: ex.post(s, "a1 做完了"))])
        self.assertEqual((ex.done, self.m.layers), (["重启"], ["slow", "slow", "fast"]))
        self.assertNotIn("waiting", [e.get("status") for e in self.s.log])

    def test_a_command_that_fails_again_just_as_it_was(self):
        def runs(*codes):
            codes = list(codes)

            async def run(a, words, may_start, stopped, leave=lambda: False):
                code = codes.pop(0)
                return True, f"退出码 {code}", dict(code=code)
            ex = BackEx()
            ex.run, ex.long_verbs = run, {"run"}
            return ex
        cmd, other = json.dumps(dict(do="run", command="a", cwd="C:/")), json.dumps(dict(do="run", command="b", cwd="C:/"))
        first = slow(json.loads(cmd))
        self.assertEqual(self.go(runs(1, 1), first, cmd, slow(click("A")), DONE), "done")
        self.assertEqual(self.m.layers, ["slow", "fast", "slow", "fast"])
        self.assertIn("同一条命令连着 2 次都失败", self.told(2))
        # a third time, and the user is asked
        self.go(runs(1, 1, 1), first, cmd, first, reply(mark=dict(text="这条命令跑不通，怎么办？")), timed=[(1, lambda s: s.stop())])
        self.assertIn("先停下", self.told(3))
        # not the same: another command, one that worked, or something done in between
        self.go(runs(1, 1), first, other, DONE)
        self.assertEqual(self.m.layers, ["slow", "fast", "fast"])
        self.go(runs(0, 0), first, cmd, DONE)
        self.assertEqual(self.m.layers, ["slow", "fast", "fast"])
        self.go(runs(1, 1), first, json.dumps(click("A")), cmd, DONE)
        self.assertEqual(self.m.layers, ["slow", "fast", "fast", "fast"])

    def test_only_words_for_the_background_keep_the_plan(self):
        ex = BackEx()
        self.go(ex, slow(click("A")), '{"report":"要告诉它"}', '{"agent":{"to":"a1","tell":"端口 8081"}}')
        self.assertEqual((ex.sent[0][0], ex.sent[0][2]), (dict(to="a1", tell="端口 8081"), []))

    def test_the_fast_layer_hands_it_to_the_slow_one(self):
        ex = BackEx()
        self.go(ex, slow(click("A")), json.dumps(dict(click("B"), agent=dict(task="x"))), slow(click("C")), DONE)
        self.assertEqual((ex.sent, ex.done, self.m.layers), ([], ["A", "C"], ["slow", "fast", "slow", "fast"]))

    def test_words_that_did_not_get_there(self):
        ex = BackEx()
        ex.refuse = True
        self.go(ex, reply(agent=dict(to="a9", tell="x")), slow(click("A")), DONE)
        self.assertIn("没有 a9", self.told(1))
        self.assertEqual(self.m.layers[:2], ["slow", "slow"])

    def test_wait_for_the_one_just_sent(self):
        ex = BackEx()
        self.go(ex, reply(act=dict(do="wait", agent="new"), agent=dict(task="x")), slow(click("A")), DONE,
                timed=[(0.2, lambda s: ex.post(s, "a1 做完了"))])
        self.assertEqual(next(e["act"] for e in self.s.log if e["kind"] == "watching"), dict(do="wait", agent="a1"))
        self.assertIn("a1 做完了", self.told(1))

    def test_the_wait_written_alone_is_no_work_to_hand_over(self):
        """Its agent names whom to wait for. Told that way it is the shortest reply, so both layers write it."""
        wait = json.dumps(dict(do="wait", agent="a1"))
        ex = BackEx()
        self.go(ex, slow(click("A")), wait, slow(click("B")), DONE, timed=[(0.3, lambda s: ex.post(s, "a1 做完了"))])
        self.assertEqual(self.m.layers, ["slow", "fast", "slow", "fast"])   # the third because of the message
        self.assertIn("a1 做完了", self.told(2))
        ex = BackEx()
        ex.fail = {"A"}
        self.go(ex, slow(click("A")), wait, slow(click("B")), DONE, timed=[(0.3, lambda s: ex.post(s, "a1 做完了"))])
        self.assertEqual((self.m.layers[:3], ex.sent, ex.done), (["slow"]*3, [], ["B"]))
        self.assertNotIn("未执行", str(self.m.requests[2][-3:]))
        self.assertIn("a1 做完了", self.told(2))

    def test_a_message_goes_along_with_the_next_call(self):
        """A reply being written is not cut off, its action is done, and only then the slow layer sees the message."""
        ex = BackEx()
        self.go(ex, slow(click("A")), (json.dumps(click("B")), 0.3), slow(click("C")), DONE, timed=[(0.2, lambda s: ex.post(s, "a1 说：x"))])
        self.assertEqual((ex.done, self.m.layers), (["A", "B", "C"], ["slow", "fast", "slow", "fast"]))
        self.assertIn("a1 说：x", self.told(2))
        self.assertNotIn("preempted", kinds(self.s))

    def test_a_long_list_is_left_after_a_while(self):
        ex = BackEx()
        steps = [dict(do="wait", s=0.3) for _ in range(5)]
        self.go(ex, slow(steps), slow(click("C")), DONE, timed=[(0.1, lambda s: ex.post(s, "a1 说：x"))])
        self.assertIn("未执行：后台来了消息", self.told(1))
        self.assertIn(next(e["at"] for e in self.s.log if e["kind"] == "cut"), (3, 4))

    def test_a_command_goes_on_without_it(self):
        ex = BackEx()
        ex.long_verbs = {"run"}
        self.go(ex, slow(dict(do="run", command="x", cwd="y")), slow(click("C")), DONE, timed=[(0.1, lambda s: ex.post(s, "a1 说：x"))])
        self.assertTrue(ex.left)
        self.assertGreater(next(e["t"] for e in self.s.log if e["kind"] == "acted"), 450)

    def test_a_wait_ends_at_once(self):
        ex = BackEx()
        self.go(ex, slow(dict(do="wait", until="change")), slow(click("C")), DONE, timed=[(0.1, lambda s: ex.post(s, "a1 说：x"))])
        self.assertLess(next(e["t"] for e in self.s.log if e["kind"] == "watched"), 300)
        self.assertIn("a1 说：x", self.told(1))

    def test_a_question_to_the_user_stays_open(self):
        ex = BackEx()
        self.go(ex, slow(None, dict(text="红还是蓝？")), reply(plan=(), agent=dict(to="a1", tell="8080")), slow(click("红")), DONE,
                timed=[(0.2, lambda s: ex.post(s, "a1 问端口")), (0.6, lambda s: s.say("红"))])
        self.assertEqual([e["status"] for e in self.s.log if e["kind"] == "idle"], ["waiting", "waiting", "done"])
        self.assertEqual(ex.done, ["红"])

    def test_words_on_a_result_ask_nothing(self):
        """The plan is still written down, yet the task is over, unless it does ask."""
        for text, end in (("改好了", "done"), ("改好了，要重启吗？", "waiting")):
            ex = BackEx()
            self.go(ex, reply(act=dict(do="wait", agent="a1"), agent=dict(task="x")), slow(None, dict(text=text)),
                    timed=[(0.2, lambda s: ex.post(s, "a1 做完了")), (0.6, lambda s: s.stop())])
            self.assertEqual(next(e["status"] for e in self.s.log if e["kind"] == "idle"), end)

    def test_after_the_end_only_what_needs_something_done(self):
        ex = BackEx()
        self.assertEqual(self.go(ex, slow(click("A")), (DONE, 0.2), timed=[(0.15, lambda s: ex.post(s, "a1 做完了", urgent=False))]), "done")
        self.assertEqual(len(self.m.requests), 2)

    def test_the_user_is_asked_before_the_mouse_is_taken(self):
        for yes, did in ((True, ["重启"]), (False, [])):
            ex = BackEx()

            def used(s):
                s.grab("点击")
                ex.post(s, "a1 做完了")
            self.go(ex, reply(agent=dict(task="x", then="重启")), slow(click("重启")), DONE,
                    timed=[(0.15, used), (0.7, lambda s: s.accept(yes))])
            self.assertEqual(ex.done, did)
            self.assertIn("offer", kinds(self.s))
            if yes:
                self.assertGreater(next(e["t"] for e in self.s.log if e["kind"] == "act"), 650)

    def test_not_asked_when_they_were_away_or_for_what_needs_no_mouse(self):
        ex = BackEx()
        self.go(ex, reply(agent=dict(task="x", then="重启")), slow(click("重启")), DONE, timed=[(0.1, lambda s: ex.post(s, "a1 做完了"))])
        self.assertNotIn("offer", kinds(self.s))
        ex = BackEx()

        def used(s):
            s.grab("点击")
            ex.post(s, "a1 做完了")
        self.go(ex, reply(agent=dict(task="x", then="看一眼")), slow(dict(do="read", path="x")), DONE, timed=[(0.1, used)])
        self.assertEqual((ex.done, "offer" in kinds(self.s)), (["read"], False))

    def test_a_message_is_taken_while_it_waits_for_the_window(self):
        class Ex(BackEx):
            async def away(self):
                return True
        ex = Ex()
        self.go(ex, slow(click("A")), slow(None, mark=dict(text="等你用完")), timed=[(0.01, lambda s: s.grab(None)), (0.3, lambda s: ex.post(s, "a1 做完了")),
                                                                                    (1.2, lambda s: s.stop())])
        self.assertEqual((ex.done, kinds(self.s).count("mail")), ([], 1))
        self.assertIn("用户在用别的窗口", self.m.requests[1][-3]["content"])

    def test_words_instead_of_an_answer(self):
        ex = BackEx()

        def used(s):
            s.grab("点击")
            ex.post(s, "a1 做完了")
        self.go(ex, reply(agent=dict(task="x", then="重启")), slow(click("重启")), slow(click("别的")), DONE,
                timed=[(0.1, used), (0.5, lambda s: s.say("先做别的"))])
        self.assertEqual(ex.done, ["别的"])

    def test_a_task_begun_by_the_background(self):
        ex = BackEx()
        self.go(ex, slow(click("重启")), DONE, opening="后台工作 a1 做完了（不是用户的话）", words=["改配置"], touched=0.0)
        first = self.s.trunk[1]["content"]
        self.assertTrue(first.split("\n", 1)[1].startswith("后台工作 a1 做完了") and "用户：" not in first)   # after the time
        self.assertEqual((self.s.words, ex.done, self.s.said), (["改配置"], ["重启"], []))

    def test_leaving_while_it_only_waits(self):
        ex = BackEx()
        self.assertEqual(self.go(ex, reply(agent=dict(task="x", then="重启")), timed=[(0.2, lambda s: s.stop("left"))]), "left")
        self.assertIn("leave", kinds(self.s))
        self.assertNotIn("stop", kinds(self.s))

    def test_words_not_meant_for_us_reach_nobody(self):
        ex = BackEx()
        self.go(ex, reply(agent=dict(task="x", then="重启")), '{"ignored":true,"act":null,"agent":{"to":"a1","tell":"x"}}', slow(click("B")), DONE,
                timed=[(0.2, lambda s: s.say("吃了吗", voice=True)), (0.6, lambda s: ex.post(s, "a1 做完了"))])
        self.assertEqual(len(ex.sent), 1)
        self.assertIn("ignored", kinds(self.s))


if __name__ == "__main__":
    unittest.main()
