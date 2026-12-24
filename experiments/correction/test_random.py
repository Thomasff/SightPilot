"""What the user does, in random order and at random moments, against what the session promises. The clock is simulated, so
a schedule takes milliseconds, and a seed always gives the same one. More of them, from another seed on:
python test_random.py <first seed> <seconds>"""
import asyncio
import collections
import json
import random
import sys
import time
import types
import unittest
from unittest import mock

import core

SCHEDULES = 400


class Clock(asyncio.SelectorEventLoop):
    """Its time jumps to the next timer whenever there is nothing to do."""
    now = 1000.0

    def time(self):
        return self.now

    def _run_once(self):
        self.now += 1e-6   # or a wait for the tiniest rest of a second would never end
        if not self._ready and self._scheduled:
            self.now = max(self.now, self._scheduled[0]._when)
        super()._run_once()


class Ex:
    """Notes every action that starts when none may. gave: when the user last said something or to go on."""
    actions_doc, batch_verbs, marks = "", {"click"}, []

    def __init__(self, r):
        self.r, self.n, self.done, self.bad, self.gave = r, 0, 0, set(), 0.0

    async def view(self):
        await asyncio.sleep(self.r.choice((0, 0.01, 0.2)))
        return f"界面内容 {self.n}"

    async def act(self, a, words):
        s = self.s
        for wrong, what in ((s.paused, "while the user has the computer"), (s.speaking, "while the user speaks"),
                            (s.typing, "while the user writes"), (s.status is not None, "after the end"),
                            (a["v"] != s.version, "on a reply from before the user's words"),
                            (s.touched > self.gave and core.time.monotonic()-s.touched < core.QUIET_S, "right after the user's touch")):
            if wrong:
                self.bad.add("acts "+what)
        await asyncio.sleep(self.r.choice((0, 0.05, 0.5)))
        self.done += 1
        self.n += self.r.random() < 0.7
        return self.r.random() < 0.85, "已点击", False

    async def mark(self, m):
        pass


def model(r, version):
    """Replies of every kind, some that fail or make no sense. Each action carries the version it was thought of for."""
    async def call(messages, think, sink=None):
        v = version()
        slow = messages[-1]["content"].startswith("【慢层】")
        await asyncio.sleep(r.choice((0.05, 0.5, 1.5, 4)))
        k = r.random()
        if k < 0.06:
            return dict(raw="", finish=r.choice(("http-503", "network:incomplete")), after=r.choice((None, 3, 90)))
        if k < 0.1:
            return dict(raw="不是 JSON", finish="stop")

        def click():
            return dict(do="click", target=f"T{r.randrange(9)}", v=v)
        if slow:
            o = dict(intent="i", done_when="d", plan=["a", "b"], act=r.choice((click(), [click(), click(), click()], None)),
                     mark=r.choice((None, None, dict(text="问一句？"))))
        else:
            o = r.choice((click(), click(), dict(act=[click(), click()]), dict(do="done"), dict(report="看不懂"), dict(do="wait", s=0.5)))
        return dict(raw=json.dumps(o, ensure_ascii=False), finish="stop")
    return call


def play(seed):
    """One schedule: (what went wrong, actions done)."""
    r, loop, told, bad = random.Random(seed), Clock(), [], set()
    ex = Ex(r)
    s = None

    def say(voice):
        told.append(f"话{len(told)}号")
        ex.gave = loop.time()
        s.say(told[-1], voice=voice)

    def go_on():
        ex.gave = loop.time()
        s.go_on()

    async def one():
        do = r.choice(("say", "say", "hear", "noise", "grab", "grab", "go", "go and grab", "draft", "retry"))
        if do == "say":
            say(False)
        elif do in ("hear", "noise"):
            s.hear()
            await asyncio.sleep(r.choice((0.01, 0.8)))
            say(True) if do == "hear" else s.misheard()
        elif do == "grab":
            s.grab(r.choice((None, "点击")))
        elif do == "draft":
            s.compose(True)
            await asyncio.sleep(r.choice((0.01, 2)))
            s.compose(False)
        elif do == "retry":
            s.retry()
        else:
            go_on()
            if do == "go and grab":
                await asyncio.sleep(r.choice((0.01, 0.06, 0.15)))
                s.grab("点击")

    async def go():
        nonlocal s
        s = ex.s = core.Session("开始", ex, model(r, lambda: s.version), listen=True, patient=True)
        run = asyncio.ensure_future(s.run())
        for _ in range(r.randrange(3, 16)):
            await asyncio.sleep(r.choice((0, 0.01, 0.3, 1, 2.5)))
            if run.done():
                break
            await one()
        await asyncio.sleep(0.02)
        ended = run.done()
        for _ in range(400):   # let go on, it has to come to rest: ended, or waiting for the user
            if run.done() or s.resting and not s.inbox:
                break
            await asyncio.sleep(1)
            go_on()
        else:
            bad.add("never comes to rest")
        if not ended and s.resting:
            text = json.dumps([m["content"] for m in s.trunk], ensure_ascii=False)
            bad.update("words lost or told twice" for t in told if text.count(f"「{t}」") != 1)
        s.stop()
        done = ex.done
        await asyncio.wait_for(run, 30)
        await asyncio.sleep(5)
        if ex.done > done+1:   # the one under way may end
            bad.add("goes on after a stop")

    asyncio.set_event_loop(loop)
    try:
        with mock.patch.multiple(core, time=types.SimpleNamespace(monotonic=loop.time), SETTLE_MS=300, FIRST_MS=300, POLL_MS=50):
            loop.run_until_complete(asyncio.wait_for(go(), 5000))
    except Exception as err:
        bad.add(f"{type(err).__name__}: {err}")
    finally:
        for t in asyncio.all_tasks(loop):
            t.cancel()
        loop.run_until_complete(asyncio.sleep(0))
        asyncio.set_event_loop(None)
        loop.close()
    return bad | ex.bad, ex.done


def many(seeds):
    """{what went wrong: seeds}, schedules, actions."""
    found, n, acts = collections.defaultdict(list), 0, 0
    for seed in seeds:
        bad, done = play(seed)
        n, acts = n+1, acts+done
        for b in bad:
            found[b].append(seed)
    return dict(found), n, acts


class RandomTest(unittest.TestCase):
    def test_promises_hold_whatever_the_user_does(self):
        found, _, acts = many(range(SCHEDULES))
        self.assertEqual(found, {})
        self.assertGreater(acts, 2*SCHEDULES)   # or it would have tried nothing


if __name__ == "__main__":
    if len(sys.argv) != 3:
        unittest.main()

    def seeds(first, end):
        while time.time() < end:
            yield first
            first += 1
    found, n, acts = many(seeds(int(sys.argv[1]), time.time()+float(sys.argv[2])))
    print(f"{n} schedules, {acts} actions:", {k: (len(v), v[:4]) for k, v in found.items()} or "all as promised")
