"""Offline checks of the workers in the background: scripted model, stand-in tools, files in a temporary folder."""
import asyncio
import contextlib
import copy
import io
import json
import os
import re
import shutil
import sys
import tempfile
import types
import unittest
from pathlib import Path
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import crew as C  # noqa: E402
import executor as X  # noqa: E402
import models  # noqa: E402
import worker as W  # noqa: E402

W.RETRY_S = (0.01, 0.01)
W.GRACE_S = 0.3
_ids = iter(range(10**6))


def call(name, **args):
    return name, args


def say(text="", *calls, finish=None, tokens=100, thought="想过"):
    """A reply as models.Model.chat gives it."""
    message = dict(role="assistant", content=text, reasoning_content=thought)
    if calls:
        message["tool_calls"] = [dict(id=f"c{next(_ids)}", type="function", function=dict(name=n, arguments=json.dumps(a, ensure_ascii=False)))
                                 for n, a in calls]
    return dict(message=message, finish=finish or ("tool_calls" if calls else "stop"), ms=1, usage=dict(prompt_tokens=tokens, completion_tokens=10))


def ask(text):
    return call("tell_main", text=text, wait=True)


READ, WRITE = call("read", path="C:\\a\\config.ini"), call("write", path="C:\\a\\config.ini", content="x")


class Model:
    """Replies one after the other; a function is called for one, and may be a coroutine. Out of replies, it takes long."""
    name = "假模型"

    def __init__(self, *replies):
        self.replies, self.asked, self.purposes, self.tools = list(replies), [], [], None

    async def chat(self, messages, tools, max_tokens=16000, purpose="work"):
        self.asked.append(copy.deepcopy(messages))
        self.purposes.append(purpose)
        self.tools = tools
        check(messages)
        await asyncio.sleep(0)
        if not self.replies:
            await asyncio.sleep(60)
        reply = self.replies.pop(0)
        reply = reply() if callable(reply) else reply
        reply = await reply if asyncio.iscoroutine(reply) else reply
        return dict(message=None, finish=reply, ms=1, usage=None) if isinstance(reply, str) else reply


def check(messages):
    """What the services refuse: a call without its result right after it, or a result without its call."""
    want = []
    for m in messages:
        if m["role"] == "tool":
            want.remove(m["tool_call_id"])
            continue
        assert not want, f"no result for {want}"
        want = [c["id"] for c in m.get("tool_calls") or ()]
    assert not want, f"no result for {want}"
    assert messages[-1]["role"] != "assistant"


class Kit:
    schemas = [dict(type="function", function=dict(name=n, parameters=dict(type="object"))) for n in ("read", "write", "run")]

    def __init__(self, hooks):
        self.hooks = hooks

    async def call(self, name, args, worker, may_start, stopped):
        self.hooks.done.append((name, args))
        act = self.hooks.acts.get(name)
        got = await act(args, may_start, stopped) if act else "好了"
        return got if isinstance(got, tuple) else (True, got, [])

    def compacted(self, paths):
        return "".join(f"正文 {p}" for p in paths)


class Hooks:
    def __init__(self, model):
        self.brain, self.acts, self.done, self.said, self.states, self.trails = model, {}, [], [], [], []
        self.full, self.most = (lambda: False), None

    def model(self):
        return self.brain

    def toolkit(self, worker):
        return Kit(self)

    def changed(self, crew):
        self.states.append([(w.id, w.state, w.action) for w in crew.workers])

    def message(self, crew, m):
        self.said.append((m.worker.id, m.kind, m.text, m.then))

    def spend(self, crew, usage):
        return self.full()

    def context(self):
        return self.most

    def about(self):
        return "今天是 2026-12-24"

    def trail(self, worker, entry):
        self.trails.append(entry)


async def until(true, what=""):
    for _ in range(4000):
        if true():
            return
        await asyncio.sleep(0.005)
    raise AssertionError(f"never came: {what}")


class CrewTest(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.folder = Path(tempfile.mkdtemp())/"对话1"
        self.addCleanup(shutil.rmtree, self.folder.parent, True)

    async def asyncSetUp(self):
        asyncio.get_running_loop().set_debug(False)   # it is several times slower that way

    def crew(self, *replies, keep=True, **more):
        self.model = Model(*replies)
        self.hooks = Hooks(self.model)
        c = C.Crew(self.folder if keep else None, self.hooks, **more)
        self.addAsyncCleanup(c.close)
        return c

    async def state(self, w, state):
        await until(lambda: w.state == state and (w.job is None or state == "working"), f"{state}, is {w.state}: {w.result}")

    def results(self, w):
        return [m["content"] for m in w.messages if m["role"] == "tool"]

    def lines(self, w):
        return [json.loads(x) for x in (self.folder/"agents"/f"{w.id}.jsonl").read_text("utf8").splitlines()]

    # ---------- the usual course ----------

    async def test_from_task_to_result(self):
        c = self.crew(say("", READ), say("", WRITE), say("改好了"))
        w = c.dispatch("把端口改成 8080", ["C:\\a\\config.ini"], "重启软件", ["端口改一下"], title="改端口")
        self.assertEqual((w.id, w.state, w.title), ("a1", "working", "改端口"))
        await w.settled()
        self.assertEqual((w.state, w.result, w.changed, w.tokens), ("done", "改好了", ["C:\\a\\config.ini"], 330))
        first = self.model.asked[0]
        self.assertIn("今天是 2026-12-24", first[0]["content"])
        for part in ("a1", "把端口改成 8080", "C:\\a\\config.ini", "「端口改一下」", "重启软件"):
            self.assertIn(part, first[1]["content"])
        self.assertEqual(self.model.tools[-1]["function"]["name"], "tell_main")
        self.assertIsNotNone(c.since)
        [m] = c.take()
        self.assertEqual((m.kind, m.text, m.then, c.since, c.waiting), ("result", "改好了", "重启软件", None, []))
        for part in ("a1", "改端口", "做完", "不是用户的话", "config.ini", "重启软件"):
            self.assertIn(part, str(m))
        self.assertIn("改好了", w.told())
        self.assertIn([("a1", "working", "正在写 config.ini")], self.hooks.states)
        self.assertEqual(self.hooks.states[-1], [("a1", "done", None)])

    async def test_title_from_the_task(self):
        w = self.crew().dispatch("把这个文件夹里所有的配置文件都看一遍，再挑出端口", [], None, [])
        self.assertEqual(w.title, "把这个文件夹里所有的配置文件都看一遍，再…")

    async def test_one_works_the_others_wait(self):
        go = asyncio.Event()

        async def slow():
            await go.wait()
            return say("一")
        c = self.crew(slow, say("二"), say("三"))
        a, b, d = (c.dispatch(t, [], None, []) for t in "甲乙丙")
        await asyncio.sleep(0.02)
        self.assertEqual([w.state for w in (a, b, d)], ["working", "queued", "queued"])
        c.stop("a3")
        self.assertEqual((d.state, len(self.model.asked)), ("stopped", 1))
        go.set()
        await b.settled()
        self.assertEqual((a.result, b.result, len(self.model.asked)), ("一", "二", 2))

    async def test_a_question_lets_the_next_one_work(self):
        c = self.crew(say("", ask("哪个")), say("乙好了"), say("甲好了"))
        a, b = c.dispatch("甲", [], None, []), c.dispatch("乙", [], None, [])
        await self.state(b, "done")
        self.assertEqual(a.state, "asking")
        c.tell("a1", "第一个")
        await self.state(a, "done")

    # ---------- what comes in between ----------

    async def test_told_while_it_was_about_to_write(self):
        c = self.crew(lambda: (c.tell("a1", "端口改成 8081", ["是 8081"]), say("", READ, WRITE))[1], say("", WRITE), say("好了"))
        w = c.dispatch("改端口", [], None, [])
        await self.state(w, "done")
        self.assertEqual([n for n, _ in self.hooks.done], ["read", "write"])
        self.assertEqual(self.results(w)[:2], ["好了", W.NEW_MESSAGE])
        after = self.model.asked[1]
        self.assertEqual([m["role"] for m in after[-3:]], ["tool", "tool", "user"])
        self.assertIn("「是 8081」", after[-1]["content"])
        self.assertIn("主 Agent 说：\n端口改成 8081", after[-1]["content"])
        self.assertEqual(w.words, ["是 8081"])

    async def test_told_while_it_wrote_its_result(self):
        c = self.crew(lambda: (c.tell("a1", "还有一处"), say("好了"))[1], say("两处都好了"))
        w = c.dispatch("改端口", [], None, [])
        await self.state(w, "done")
        self.assertEqual([x[2] for x in self.hooks.said], ["两处都好了"])

    async def test_told_while_a_command_waits_for_its_review(self):
        async def run(args, may_start, stopped):
            c.tell("a1", "先别")
            return "开始了" if await may_start() else "没开始"
        c = self.crew(say("", call("run", command="x")), say("好"))
        self.hooks.acts["run"] = run
        w = c.dispatch("跑", [], None, [])
        await self.state(w, "done")
        self.assertEqual(self.results(w), ["没开始"])

    async def test_told_while_a_command_runs(self):
        seen = []

        def act(name):
            async def do(args, may_start, stopped):
                c.tell("a1", "补充")
                seen.append((name, stopped()))
                return "完"
            return do
        c = self.crew(say("", call("run", command="x")), say("", call("wait_run", run="r1")), say("好"))
        self.hooks.acts.update(run=act("run"), wait_run=act("wait_run"))
        await self.state(c.dispatch("跑", [], None, []), "done")
        self.assertEqual(seen, [("run", False), ("wait_run", True)])   # it is not ended, but waiting for it is

    async def test_held_while_the_user_speaks(self):
        c = self.crew(say("", READ), say("", WRITE), say("好了"))
        c.hold(True)
        w = c.dispatch("改", [], None, [])
        await until(lambda: len(self.model.asked) == 2)
        await asyncio.sleep(0.03)
        self.assertEqual([n for n, _ in self.hooks.done], ["read"])
        c.hold(False)
        await self.state(w, "done")
        self.assertEqual([n for n, _ in self.hooks.done], ["read", "write"])

    async def test_held_then_told_or_stopped(self):
        c = self.crew(say("", WRITE), lambda: (c.hold(True), say("", WRITE))[1])
        c.hold(True)
        w = c.dispatch("改", [], None, [])
        await until(lambda: self.model.asked)
        await asyncio.sleep(0.02)
        c.tell("a1", "换个文件")
        c.hold(False)
        await until(lambda: c.held and w.messages[-1]["role"] == "assistant")
        c.stop("a1")
        await w.ended()
        self.assertEqual((self.hooks.done, self.results(w)), ([], [W.NEW_MESSAGE, W.STOPPED]))

    # ---------- questions ----------

    async def test_question_and_answer(self):
        c = self.crew(say("", READ, ask("哪个配置？"), READ), say("好了"))
        w = c.dispatch("改", [], "重启", [])
        await w.settled()
        self.assertEqual((w.state, w.question, w.action), ("asking", "哪个配置？", None))
        self.assertIn("哪个配置？", c.roster())
        [m] = c.take()
        self.assertEqual((m.kind, m.text, m.then), ("question", "哪个配置？", None))
        await asyncio.wait_for(w.settled(), 5)   # taken, and it still waits: nothing would come of waiting
        self.assertIn("哪个配置？", w.told())
        c.tell("a1", "用第二个")
        await self.state(w, "done")
        last = self.model.asked[1][-1]
        self.assertEqual((last["role"], last["content"]), ("tool", "主 Agent 说：\n用第二个"))
        self.assertEqual(last["tool_call_id"], w.messages[2]["tool_calls"][1]["id"])
        self.assertIsNone(w.question)
        self.assertEqual(len(self.hooks.done), 1)

    async def test_the_user_answers_directly(self):
        c = self.crew(say("", ask("哪个？")), say("好了"))
        w = c.dispatch("改", [], None, [])
        await w.settled()
        c.tell("a1", "旧的", ["旧的"], by="user")
        self.assertEqual(c.waiting, [])   # the main agent need not answer it any more
        await self.state(w, "done")
        self.assertEqual(self.model.asked[1][-1]["content"], "用户直接回复你：\n「旧的」")
        self.assertEqual(w.words, ["旧的"])

    async def test_told_before_the_question_was_seen(self):
        c = self.crew(say("", ask("哪个？")), say("好了"))
        w = c.dispatch("改", [], None, [])
        await w.settled()
        c.tell("a1", "端口 8081")
        await self.state(w, "done")
        self.assertIn("还没看到你的提问", self.model.asked[1][-1]["content"])

    async def test_no_question_past_what_just_came(self):
        c = self.crew(lambda: (c.tell("a1", "用第二个"), say("", ask("哪个？")))[1], say("好了"))
        w = c.dispatch("改", [], None, [])
        await self.state(w, "done")
        self.assertEqual([k for _, k, _, _ in self.hooks.said], ["result"])
        self.assertIn("没有发出", self.results(w)[0])

    async def test_a_note_does_not_stop_it(self):
        c = self.crew(say("", call("tell_main", text="单号是 7", wait=False), call("tell_main", text="", wait=True)), say("好了"))
        w = c.dispatch("查", [], None, [])
        await self.state(w, "done")
        self.assertEqual([(k, t) for _, k, t, _ in self.hooks.said], [("note", "单号是 7"), ("result", "好了")])
        self.assertIn("没有发出", self.results(w)[1])

    # ---------- waiting for it ----------

    async def test_settled(self):
        async def slow():
            await asyncio.sleep(0.03)
            return say("好了")
        c = self.crew(slow, slow)
        w = c.dispatch("改", [], None, [])
        waits = asyncio.ensure_future(w.settled())
        await asyncio.sleep(0.01)
        self.assertFalse(waits.done())
        await asyncio.wait_for(waits, 5)
        for _ in range(2):   # with its message there, and with it taken
            await asyncio.wait_for(w.settled(), 5)
            c.take()
        c.tell("a1", "再改")
        waits = asyncio.ensure_future(w.settled())
        await asyncio.sleep(0.01)
        self.assertFalse(waits.done())
        c.stop("a1")
        await asyncio.wait_for(waits, 5)

    # ---------- stopping and waking ----------

    async def test_stopped_by_the_user(self):
        c = self.crew(say("", ask("哪个？")), say("好了"))
        a, b = c.dispatch("甲", [], "重启", []), c.dispatch("乙", [], None, [])
        await a.settled()
        await self.state(b, "done")
        self.model.replies = [say("接着做好了")]
        c.waiting[-1].then = "看看"
        self.assertEqual(c.stop(by="user"), [a])
        self.assertEqual((a.state, b.state, [m.then for m in c.waiting]), ("halted", "done", [None, None]))
        with self.assertRaisesRegex(ValueError, "用户"):
            c.tell("a1", "接着做")
        self.assertIn("用户再开口", c.roster())
        c.spoke()
        c.tell("a1", "接着做")
        await self.state(a, "done")
        self.assertEqual(a.then, "重启")

    async def test_the_user_goes_on_with_a_button(self):
        c = self.crew(say("", ask("哪个？")), say("好了"))
        w = c.dispatch("改", [], None, [])
        await w.settled()
        c.stop("a1", by="user")
        c.resume("a1")
        self.assertEqual(w.question, "哪个？")   # still open
        await self.state(w, "done")
        self.assertIn("还没有得到回答", self.model.asked[1][-1]["content"])
        self.assertEqual(self.model.asked[1][-1]["role"], "tool")

    async def test_stopped_while_the_model_answers(self):
        c = self.crew()
        w = c.dispatch("改", [], "重启", [])
        await until(lambda: self.model.asked)
        c.stop("a1")
        self.assertEqual(w.state, "stopped")
        await asyncio.wait_for(w.ended(), 5)
        [m] = c.take()
        self.assertEqual((m.kind, m.then, m.state), ("result", None, "stopped"))
        self.assertIn("被叫停", str(m))
        self.model.replies = [say("好了")]
        c.tell("a1", "接着")
        await self.state(w, "done")

    async def test_stopped_in_the_middle_of_a_command(self):
        async def run(args, may_start, stopped):
            while not stopped():
                await asyncio.sleep(0.005)
            await asyncio.sleep(0.03)   # it takes a moment to end
            return "没跑完，用户停止任务时结束了它"
        c = self.crew(say("", call("run", command="x"), WRITE), say("乙好了"), say("好了"))
        self.hooks.acts["run"] = run
        a = c.dispatch("甲", [], None, [])
        await until(lambda: self.hooks.done)
        b = c.dispatch("乙", [], None, [])
        c.stop("a1")
        c.tell("a1", "从头来")   # at once: waits for its own tool, and for its turn
        self.assertEqual((a.state, b.state, len(self.model.asked)), ("queued", "queued", 1))
        await self.state(b, "done")
        await self.state(a, "done")
        self.assertEqual(self.results(a), ["没跑完，用户停止任务时结束了它", W.STOPPED])
        self.assertEqual([k for _, k, _, _ in self.hooks.said], ["result", "result"])   # that it stopped is no news any more

    async def test_a_tool_that_does_not_end(self):
        async def run(args, may_start, stopped):
            await asyncio.sleep(60)
        c = self.crew(say("", call("run", command="x")))
        self.hooks.acts["run"] = run
        w = c.dispatch("甲", [], None, [])
        await until(lambda: self.hooks.done)
        c.stop("a1")
        await asyncio.wait_for(w.ended(), 5)
        self.assertEqual(self.results(w), [W.UNKNOWN])

    async def test_woken_with_all_it_knew(self):
        c = self.crew(say("", READ), say("好了", thought="最后想的"), say("又好了"))
        w = c.dispatch("改", [], "重启", ["改一下"])
        await self.state(w, "done")
        before = copy.deepcopy(w.messages)
        c.take()
        c.tell("a1", "再改一处", ["再改一处吧"], then="看效果")
        await self.state(w, "done")
        self.assertEqual(self.model.asked[2][:-1], before)
        self.assertEqual(before[-1]["reasoning_content"], "最后想的")
        self.assertEqual((w.then, c.take()[0].then), ("看效果", "看效果"))
        c.drop_then("a1")
        self.assertIsNone(w.then)

    async def test_what_follows_is_told_once(self):
        c = self.crew(say("汇总好了"), say("支出也列了"), say("又改了"))
        w = c.dispatch("汇总", [], "把合计写进 F1", [])
        await self.state(w, "done")
        self.assertIn("把合计写进 F1", c.roster())   # not told yet
        self.assertEqual(c.take()[0].then, "把合计写进 F1")
        self.assertNotIn("把合计写进 F1", c.roster())
        self.assertIsNone(C.Crew(self.folder, self.hooks).get("a1").then)
        c.tell("a1", "把支出也按月列出来")
        await self.state(w, "done")
        c.tell("a1", "再改一处", then="看效果")   # while the result before is still to be told
        await self.state(w, "done")
        self.assertEqual([m.then for m in c.take()], [None, "看效果"])

    async def test_what_follows_stays_while_it_is_not_done(self):
        c = self.crew("http-400", say("好了"), say("改完了"))
        w = c.dispatch("汇总", [], "写 F1", [])
        await self.state(w, "failed")
        c.take()
        self.assertEqual(w.then, "写 F1")
        c.tell("a1", "再试一次")
        await self.state(w, "done")
        c.tell("a1", "少了一行")   # at work again when the first result is told: that is not the last one
        self.assertEqual((w.state, c.take()[0].then, w.then), ("working", "写 F1", "写 F1"))
        await self.state(w, "done")

    async def test_the_main_agent_can_drop_what_follows(self):
        c = self.crew(say("好了"))
        main = types.SimpleNamespace(crew=c)
        await X.LiveEx.agent(main, dict(task="汇总", then="写 F1"), [], [])
        w = c.get("a1")
        await X.LiveEx.agent(main, dict(to="a1", tell="金额不带单位"), [], [])
        self.assertEqual(w.then, "写 F1")
        await X.LiveEx.agent(main, dict(to="a1", tell="F1 用户自己填", then=""), [], [])
        self.assertIsNone(w.then)
        await self.state(w, "done")

    async def test_ten_rounds_without_the_user(self):
        c = self.crew()
        c.dispatch("改", [], None, [])
        for _ in range(C.ROUNDS):
            c.tell("a1", "补充")
        with self.assertRaisesRegex(ValueError, "问要不要接着做"):
            c.tell("a1", "补充")
        c.spoke()
        c.tell("a1", "补充")
        with self.assertRaisesRegex(ValueError, "a9.*a1"):
            c.tell("a9", "补充")

    async def test_the_limit_is_for_the_user_to_lift(self):
        c = self.crew(say("", WRITE), say("好了"))
        self.hooks.full = lambda: True
        w = c.dispatch("改", [], None, [])
        await self.state(w, "asking")
        self.assertEqual((w.question, self.hooks.done), (W.LIMIT, []))
        self.hooks.full = lambda: False
        with self.assertRaises(ValueError):
            c.tell("a1", "接着做")
        c.tell("a1", "继续", by="user")
        await self.state(w, "done")

    # ---------- trouble ----------

    async def test_failed_requests(self):
        c = self.crew("http-503", "network:ReadTimeout", say("", READ), "http-503", "http-503", "http-503")
        w = c.dispatch("改", [], "重启", [])
        await self.state(w, "failed")
        self.assertEqual((len(self.model.asked), len(w.messages)), (6, 4))
        self.assertIn("http-503", w.result)
        self.assertEqual(self.hooks.said[-1][3], "重启")
        self.model.replies = [say("好了")]
        c.tell("a1", "再试试")
        await self.state(w, "done")
        self.assertEqual(self.model.asked[6][:-1], self.model.asked[5])

    async def test_refused_at_once(self):
        c = self.crew("http-402")
        w = c.dispatch("改", [], None, [])
        await self.state(w, "failed")
        self.assertIn("余额不足", w.result)
        self.hooks.brain = None
        c.tell("a1", "再试")
        await self.state(w, "failed")
        self.assertIn("密钥", w.result)

    async def test_odd_replies(self):
        cut = say("", WRITE, finish="length")
        cut["broken"] = [cut["message"]["tool_calls"][0]["id"]]
        cut["message"]["tool_calls"][0]["function"]["arguments"] = "{}"
        c = self.crew(cut, say("", finish="length"), say("写到一半", finish="length"), say("好了"), *[say("") for _ in range(3)])
        w = c.dispatch("改", [], None, [])
        await self.state(w, "done")
        self.assertEqual(self.hooks.done, [])
        self.assertIn("分几次写", self.results(w)[0])
        c.tell("a1", "再来")
        await self.state(w, "failed")

    async def test_a_tool_that_breaks_and_the_same_call_again(self):
        async def read(args, may_start, stopped):
            raise RuntimeError("x")
        c = self.crew(*[say("", READ) for _ in range(5)], say("不行"))
        self.hooks.acts["read"] = read
        with contextlib.redirect_stderr(io.StringIO()):
            w = c.dispatch("看", [], None, [])
            await self.state(w, "done")
        self.assertEqual(["连续" in r for r in self.results(w)], [False, False, True, False, True])
        self.assertIn("RuntimeError", self.results(w)[0])

    async def test_a_bug_does_not_block_the_others(self):
        c = self.crew(say("好了"))
        real, self.hooks.toolkit = self.hooks.toolkit, lambda w: 1/0 if w.id == "a1" else real(w)
        with contextlib.redirect_stderr(io.StringIO()):
            a, b = c.dispatch("甲", [], None, []), c.dispatch("乙", [], None, [])
            await self.state(b, "done")
        self.assertEqual(a.state, "failed")

    # ---------- long ----------

    async def test_summed_up(self):
        long = "很长的内容"*200
        c = self.crew(say("", call("read", path="C:\\s\\docx\\SKILL.md"), WRITE), say("", ask("哪个端口？")),
                      say("", READ, tokens=200_000), say("总结在这里"), say("好了"))
        self.hooks.acts["read"] = lambda *a: asyncio.sleep(0, long)
        w = c.dispatch("改端口", ["C:\\a\\config.ini"], "重启", ["端口改一下"])
        await w.settled()
        c.stop("a1", by="user")
        with mock.patch.object(W, "KEEP_ROUNDS", 1):
            c.spoke()
            w.mail.append(dict(text="主 Agent 说：\n别动注释", note="", words=[], keep=True)) or w.write(dict(kind="told", **w.mail[-1]))
            w.heard = len(w.mail)
            c.resume("a1")
            await self.state(w, "done")
        self.assertEqual(self.model.purposes, ["work"]*3 + ["compact", "work"])
        self.assertTrue(self.model.asked[3][-1]["content"].startswith("【总结】"))
        self.assertEqual(self.model.asked[3][:-1][:len(self.model.asked[2])], self.model.asked[2])   # found in the cache
        head, *kept = self.model.asked[4][1:]
        for part in ("a1", "改端口", "config.ini", "「端口改一下」", "别动注释", "哪个端口？", "正文 C:\\s\\docx\\SKILL.md", "总结在这里", "重启"):
            self.assertIn(part, head["content"])
        self.assertNotIn("用户让你接着做", head["content"])
        self.assertEqual([m["role"] for m in kept], ["assistant", "tool"])
        self.assertEqual(w.question, None)
        again = C.Crew(self.folder, self.hooks).get("a1")
        self.assertEqual((again.messages, again.skills, again.size), (w.messages, w.skills, w.size))

    async def test_a_summary_keeps_the_commands_still_running(self):
        c = self.crew(say("", READ, tokens=200_000), say("总结"), say("好了"))
        with mock.patch.object(Kit, "under_way", lambda self: "后台命令 r1（转换）：还在跑", create=True):
            w = c.dispatch("改", [], None, [])
            await self.state(w, "done")
        self.assertIn("后台命令 r1（转换）", self.model.asked[2][1]["content"])

    async def test_a_summary_that_fails(self):
        c = self.crew(say("", READ, tokens=200_000), "http-503", say("", READ, tokens=201_000), say("好了"))
        w = c.dispatch("改", [], None, [])
        await self.state(w, "done")
        self.assertEqual(self.model.purposes, ["work", "compact", "work", "work"])
        self.assertEqual(len(w.messages), 7)

    async def test_long_results_and_files(self):
        c = self.crew(say("长"*2000), say("短"))
        w = c.dispatch("看", [], None, [])
        await self.state(w, "done")
        [m] = c.take()
        self.assertLessEqual(len(m.text), 1500+len(str(self.folder)))
        path = Path(re.search(r"全文在 (.+?)，", m.text)[1])
        self.assertEqual(path.read_text("utf8"), w.result)
        self.assertIn(str(path), w.told())
        self.assertEqual(len(list(path.parent.iterdir())), 1)

    async def test_files_that_a_command_changes(self):
        self.folder.mkdir(parents=True)
        one, two = (self.folder/n for n in ("一.txt", "二.txt"))
        for p in (one, two):
            p.write_text("旧", "utf8")

        async def run(args, may_start, stopped):
            one.write_text("新的内容", "utf8")
            return "好了"
        c = self.crew(say("", call("run", command="x", changes=[str(one), str(two)])), say("好了"))
        self.hooks.acts["run"] = run
        w = c.dispatch("改", [], None, [])
        await self.state(w, "done")
        self.assertEqual((w.changed, c.take()[0].files), ([str(one)], [str(one)]))

    async def test_pictures(self):
        from PIL import Image
        self.folder.mkdir(parents=True)
        big, bad = self.folder/"大.bmp", self.folder/"坏.png"
        Image.new("RGB", (3000, 30), "red").save(big)
        bad.write_bytes(b"x")

        async def read(args, may_start, stopped):
            return True, "图片", [str(big), str(bad)]
        c = self.crew(say("", READ, ask("看到了吗？")), say("好了"), say("又好了"))
        self.hooks.acts["read"] = read
        w = c.dispatch("看", [], None, [])
        await self.state(w, "done")
        sent = self.model.asked[1][-1]
        self.assertEqual((sent["role"], len(sent["content"])), ("user", 2))
        self.assertTrue(sent["content"][1]["image_url"]["url"].startswith("data:image/png;base64,"))
        self.assertIn("图片打不开", self.results(w)[0])
        self.assertIn("没有发出", self.results(w)[1])   # it could not go before the picture
        self.assertNotIn("base64", (self.folder/"agents"/"a1.jsonl").read_text("utf8"))
        await c.close()
        again = C.Crew(self.folder, self.hooks)
        again.tell("a1", "再看")
        await self.state(again.get("a1"), "done")
        self.assertEqual(self.model.asked[2][:len(self.model.asked[1])], self.model.asked[1])

    # ---------- on disk ----------

    async def test_back_from_disk(self):
        c = self.crew(say("", READ, WRITE), say("好了"), say("", ask("哪个？")), say("又好了"))
        w = c.dispatch("改", ["C:\\a"], "重启", ["改一下"], title="改端口")
        await self.state(w, "done")
        await c.close()
        again = C.Crew(self.folder, self.hooks)
        self.addAsyncCleanup(again.close)
        v = again.get("a1")
        for k in (*W.SAVED, "title", "task", "files", "words", "messages"):
            self.assertEqual(getattr(v, k), getattr(w, k), k)
        self.assertEqual((v.state, again.dispatch("新的", [], None, []).id), ("done", "a2"))
        again.stop("a2")
        await again.get("a2").ended()
        again.tell("a1", "接着")
        await until(lambda: v.state == "asking" and not v.job)
        self.assertEqual(self.model.asked[-1][:-1], w.messages)

    async def test_closed_while_it_worked(self):
        c = self.crew(say("", READ), keep=True)
        w = c.dispatch("改", [], None, [])
        await until(lambda: len(self.model.asked) == 2)
        b = c.dispatch("乙", [], None, [])
        await asyncio.wait_for(c.close(), 5)
        self.assertEqual((w.state, b.state, self.hooks.said), ("left", "left", []))
        size = len(self.model.asked)
        self.model.replies = [say("好了"), say("乙好了")]
        again = C.Crew(self.folder, self.hooks)
        self.addAsyncCleanup(again.close)
        await asyncio.sleep(0.03)
        self.assertEqual(([x.state for x in again.workers], len(self.model.asked), again.live()), (["left", "left"], size, []))
        self.assertIn("上次没做完", again.roster())
        again.resume("a1")
        again.resume("a2")   # it had not begun
        await self.state(again.get("a2"), "done")
        self.assertIn("用户让你接着做", self.model.asked[size][-1]["content"])
        self.assertIn("乙", self.model.asked[size+1][1]["content"])

    async def test_broken_off_in_the_middle(self):
        """As after a crash: no goodbye, the last line cut, a call without its result."""
        c = self.crew(say("", READ, WRITE))
        w = c.dispatch("改", [], None, [])
        await until(lambda: len(self.model.asked) == 2)
        file = self.folder/"agents"/"a1.jsonl"
        lines = file.read_bytes().splitlines(True)
        await c.close()
        last = next(i for i, x in enumerate(lines) if json.loads(x).get("message", {}).get("role") == "tool")
        file.write_bytes(b"".join(lines[:last+1]) + lines[last+1][:-9])   # the result of the write is torn
        self.model.replies = [say("好了")]
        again = C.Crew(self.folder, self.hooks)
        self.addAsyncCleanup(again.close)
        v = again.get("a1")
        self.assertEqual((v.state, len(self.results(v))), ("left", 1))
        again.tell("a1", "接着")
        await self.state(v, "done")
        self.assertEqual(self.results(v), ["好了", W.UNKNOWN])
        self.assertEqual(C.Crew(self.folder, self.hooks).get("a1").messages, v.messages)
        self.assertEqual(w.messages[:4], v.messages[:4])

    async def test_a_question_and_a_message_outlive_the_software(self):
        c = self.crew(say("", ask("哪个？")))
        w = c.dispatch("改", [], None, [])
        await w.settled()
        await c.close()
        again = C.Crew(self.folder, self.hooks)
        v = again.get("a1")
        self.assertEqual((v.state, v.question), ("left", "哪个？"))
        v.hear("第二个", [], "main", None, False)   # told, and then it crashed
        third = C.Crew(self.folder, self.hooks)
        self.addAsyncCleanup(third.close)
        self.model.replies = [say("好了")]
        third.resume("a1")
        await self.state(third.get("a1"), "done")
        self.assertEqual([m["role"] for m in self.model.asked[-1][-2:]], ["tool", "user"])
        self.assertIn("第二个", self.model.asked[-1][-2]["content"])

    async def test_deleted_with_the_conversation(self):
        c = self.crew(say("", WRITE))
        c.dispatch("改", [], None, [])
        await until(lambda: self.hooks.done)
        await c.close()
        shutil.rmtree(self.folder)
        await asyncio.sleep(0.02)
        self.assertFalse(self.folder.exists())

    async def test_what_cannot_be_read(self):
        (self.folder/"agents").mkdir(parents=True)
        (self.folder/"agents"/"a4.jsonl").write_bytes(b'{"kind":"head"')
        (self.folder/"agents"/"a3.jsonl").write_bytes(b'{"kind":"message"}\n')
        with contextlib.redirect_stderr(io.StringIO()):
            c = self.crew()
        self.assertEqual((list(c.workers), c.dispatch("改", [], None, []).id), ([], "a5"))
        self.assertEqual(self.crew(keep=False, last=7).dispatch("改", [], None, []).id, "a8")

    async def test_nothing_kept(self):
        c = self.crew(say("", READ), say("长"*2000), keep=False)
        w = c.dispatch("改", [], None, [])
        await self.state(w, "done")
        self.assertIn("省略", c.take()[0].text)
        self.assertFalse(self.folder.exists())

    async def test_roster(self):
        c = self.crew(*[say("好了") for _ in range(14)], say("", ask("哪个？")))
        self.assertEqual(c.roster(), "")
        for i in range(12):
            w = c.dispatch(f"第 {i} 件", [], None, [])
        await self.state(w, "done")
        text = c.roster()
        self.assertEqual((len(text.splitlines()), "a1 " in text, "a12 " in text), (12, False, True))
        self.assertIn("还有 2 个", text)


class RoomTest(unittest.TestCase):
    def test_a_model_that_takes_less_is_summed_up_for_earlier(self):
        for most, long in ((None, 130_000), (64_000, 38_400), (1_000_000, 130_000)):
            hooks = Hooks(None)
            hooks.most = most
            worker = W.Worker(type("Crew", (), dict(hooks=hooks))(), "a1", "做", [], "", [], "做")
            self.assertEqual(worker.long, long)


class ChatTest(unittest.TestCase):
    def ask(self, handler, url="https://api.deepseek.com/v1", messages=None):
        import httpx
        notes = []

        async def main():
            async with httpx.AsyncClient(transport=httpx.MockTransport(handler)) as client:
                m = models.Model(client, url, "k", "m1", notes.append)
                return await m.chat(messages or [dict(role="user", content="做")], [dict(type="function", function=dict(name="read"))])
        return asyncio.run(main()), notes[0]

    @staticmethod
    def stream(*deltas, finish="tool_calls", more=""):
        import httpx
        rows = [dict(choices=[dict(delta=d)]) for d in deltas] + ([dict(choices=[dict(delta={}, finish_reason=finish)])] if finish else [])
        rows.append(dict(choices=[], usage=dict(prompt_tokens=10, completion_tokens=3)))
        return httpx.Response(200, text="".join(f"data: {json.dumps(r)}\n\n" for r in rows) + more + "data: [DONE]\n\n")

    @staticmethod
    def part(**f):
        out = dict(function={k: v for k, v in f.items() if k in ("name", "arguments")})
        return dict(tool_calls=[dict(out, **{k: v for k, v in f.items() if k in ("id", "index")})])

    def test_thoughts_text_and_calls(self):
        bodies, p = [], self.part

        def handler(req):
            bodies.append(json.loads(req.content))
            return self.stream(dict(reasoning_content="想"), dict(reasoning_content="想"), dict(content="看看"),
                               p(index=0, id="x", name="read", arguments='{"path"'), p(index=0, arguments=':"a"}'), p(index=1, id="y", name="write", arguments='{"pa'),
                               p(index=2, id="z", name="list"))
        reply, note = self.ask(handler)
        m = reply["message"]
        self.assertEqual((m["role"], m["content"], m["reasoning_content"], reply["finish"], reply["broken"]), ("assistant", "看看", "想想", "tool_calls", ["y"]))
        self.assertEqual([(c["id"], c["type"], c["function"]["name"], c["function"]["arguments"]) for c in m["tool_calls"]],
                         [("x", "function", "read", '{"path":"a"}'), ("y", "function", "write", "{}"), ("z", "function", "list", "{}")])
        b = bodies[0]
        self.assertEqual((b["thinking"], b["max_tokens"], b["stream"], len(b["tools"])), (dict(type="enabled"), 16000, True, 1))
        self.assertEqual((note["purpose"], note["input"], note["output"], note["result"], reply["usage"]["prompt_tokens"]), ("work", 10, 3, "ok", 10))

    def test_calls_without_an_index(self):
        p = self.part
        reply, _ = self.ask(lambda r: self.stream(p(id="x", name="a", arguments="{"), p(arguments="}"), p(id="y", name="b", arguments="[]")))
        self.assertEqual([(c["id"], c["function"]["arguments"]) for c in reply["message"]["tool_calls"]], [("x", "{}"), ("y", "{}")])
        self.assertEqual(reply["broken"], ["y"])

    def test_other_services_get_no_thoughts(self):
        bodies = []
        old = [dict(role="user", content="做"), dict(role="assistant", content="好", reasoning_content="想"), dict(role="user", content="再")]
        for url in ("https://dashscope.aliyuncs.com/v1", "https://api.example.com"):
            self.ask(lambda r: (bodies.append(json.loads(r.content)), self.stream(dict(content="好"), finish="stop"))[1], url, old)
        self.assertEqual([("thinking" in b, b.get("enable_thinking"), "想" in json.dumps(b, ensure_ascii=False)) for b in bodies], [(False, True, False), (False, None, False)])
        self.assertEqual([(b.get("max_tokens"), "reasoning_effort" in b, "temperature" in b) for b in bodies], [(16000, False, False), (None, False, False)])
        self.assertIn("reasoning_content", old[1])

    def test_failures(self):
        import httpx

        def down(req):
            raise httpx.ConnectError("x")
        for handler, finish, error in ((lambda r: httpx.Response(503), "http-503", "503"), (down, "network:ConnectError", "ConnectError"),
                                       (lambda r: self.stream(dict(content="半"), finish=None), "network:incomplete", "incomplete"),
                                       (lambda r: self.stream(dict(content="半"), finish=None, more='data: {"error":{"message":"x"}}\n\n'), "network:stream", "stream"),
                                       (lambda r: self.stream(finish="content_filter"), "content_filter", "content_filter")):
            reply, note = self.ask(handler)
            self.assertEqual((reply["message"], reply["finish"], note["result"], note["error"]), (None, finish, "error", error))


if __name__ == "__main__":
    unittest.main()
