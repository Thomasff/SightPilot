import asyncio
import json
import unittest
from unittest import mock

import core
from core import Session, parse_json

# The scripted timings below assume an unchanged view settles in about 0.3 s.
core.SETTLE_MS = core.FIRST_MS = 300
core.POLL_MS = 100


class FakeEx:
    actions_doc = '{"do":"click","target":"名称"}'

    def __init__(self, fail=(), block=(), deny=()):
        self.done, self.marks, self.fail, self.block, self.deny = [], [], set(fail), set(block), set(deny)

    async def view(self):
        return f"界面 {len(self.done)}"

    async def act(self, a, words):
        await asyncio.sleep(0.01)
        if a.get("target") in self.fail:
            return False, "没有唯一的可点击项", False
        if a.get("target") in self.block:
            return False, "已拦截：需用户明确要求", False
        if a.get("target") in self.deny:
            return False, f"已拦截：用户没有同意点击“{a['target']}”", False
        self.done.append(a.get("target") or a["do"])
        return True, "已点击", False

    async def mark(self, m):
        self.marks.append(m)


def slow(act=None, mark=None, plan=("步骤",)):
    return json.dumps(dict(intent="目标", done_when="完成", plan=list(plan), act=act, mark=mark), ensure_ascii=False)


def click(t):
    return {"do": "click", "target": t}


class Model:
    """Scripted replies in call order, each (raw, delay seconds). Records which layer each call was."""

    def __init__(self, *script):
        self.script, self.layers, self.requests = list(script), [], []

    async def __call__(self, messages, think, sink=None):
        self.layers.append("slow" if messages[-1]["content"].startswith("【慢层】") else "fast")
        self.requests.append(messages)
        raw, delay = self.script.pop(0)
        if sink is not None:   # stream the first half at once, the rest when the delay is up
            sink.append(raw[:len(raw)//2])
        await asyncio.sleep(delay)
        return dict(raw=raw)


def run(session, *timed):
    """Run a session while saying each (seconds, text) on schedule; text None marks the start of speech."""
    async def go():
        loop = asyncio.get_running_loop()
        for at, text in timed:
            if text is None:
                loop.call_later(at, session.hear)
            else:
                loop.call_later(at, session.say, text)
        return await session.run()
    return asyncio.run(go())


def kinds(s):
    return [e["kind"] for e in s.log]


class CoreTest(unittest.TestCase):
    def test_plain_task_keeps_trunk_free_of_tails(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s), "done")
        self.assertEqual(ex.done, ["A", "B"])
        self.assertEqual(m.layers, ["slow", "fast", "fast"])
        self.assertFalse(any(x["content"].startswith("【") for x in s.trunk))
        # Each request is the previous trunk plus new facts plus one tail: append-only prefix.
        first, second = m.requests[0], m.requests[1]
        self.assertEqual(second[:len(first)-1], first[:-1])

    def test_utterance_preempts_call_and_wakes_slow(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.5),
                  (slow(click("C")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s, (0.6, "不对，改成 C")), "done")
        self.assertEqual(ex.done, ["A", "C"])   # B came from the abandoned call
        self.assertIn("preempted", kinds(s))
        self.assertEqual(m.layers, ["slow", "fast", "slow", "fast"])
        self.assertTrue(any("用户插话：「不对，改成 C」" in x["content"] for x in s.trunk))

    def test_reply_is_dropped_if_user_spoke_during_mark(self):
        class SlowMarkEx(FakeEx):
            async def mark(self, m):
                await asyncio.sleep(0.2)
        m = Model((slow(click("A"), mark={"target": "A", "text": "先点 A"}), 0),
                  (slow(None, mark={"target": "A", "text": "好的，停下"}, plan=()), 0))
        ex = SlowMarkEx()
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s, (0.1, "停")), "waiting")
        self.assertEqual(ex.done, [])
        self.assertIn("dropped", kinds(s))

    def test_a_question_the_fast_layer_repeats_waits_for_the_answer(self):
        ask = json.dumps(dict(do="mark", target="A", text="要清空吗？"), ensure_ascii=False)
        ex = FakeEx()
        s = Session("x", ex, Model((slow(click("A")), 0), (ask, 0), (ask, 0)), idle_s=0.01)
        self.assertEqual(run(s), "waiting")
        self.assertEqual(len(ex.marks), 1)

    def test_words_the_fast_layer_repeats_go_to_the_slow_layer(self):
        say = json.dumps(dict(do="mark", target="A", text="填完了"), ensure_ascii=False)
        ex, m = FakeEx(), Model((slow(click("A")), 0), (say, 0), (say, 0), (slow(None, plan=()), 0))
        run(Session("x", ex, m, idle_s=0.01))
        self.assertEqual((len(ex.marks), m.layers), (1, ["slow", "fast", "fast", "slow"]))

    def test_the_same_remark_twice_goes_to_the_slow_layer_however_it_is_written(self):
        said = dict(do="mark", target="A", text="已加上")
        for first, second in ((said, said), (dict(act=said), dict(act=said)), (dict(act=[said]), said)):
            m = Model((slow(click("A")), 0), (json.dumps(first), 0), (json.dumps(second), 0), ('{"do":"done"}', 0), ('{"do":"done"}', 0))
            run(Session("做事", FakeEx(), m, idle_s=0.05))
            self.assertEqual(m.layers[:4], ["slow", "fast", "fast", "slow"])

    def test_a_mark_that_found_nothing_is_said_so(self):
        class Ex(FakeEx):
            async def mark(self, m):
                await super().mark(m)
                return None if m["target"] == "标准 计算器" else "“标准”没有圈出来"
        wrong, right = {"do": "mark", "target": "标准", "text": "点这里"}, {"do": "mark", "target": "标准 计算器", "text": "点这里"}
        for says, layers in (((slow(wrong), right), ["slow", "fast", "fast"]), ((slow(wrong), wrong, slow(right)), ["slow", "fast", "slow", "fast"])):
            m = Model(*((x if isinstance(x, str) else json.dumps(x), 0) for x in says), ('{"do":"done"}', 0))
            s = Session("教我", Ex(), m, idle_s=0.01)
            self.assertEqual((drive(s), m.layers), ("done", layers))
            self.assertIn("“标准”没有圈出来", str(m.requests[1]))
            self.assertEqual(kinds(s).count("missed"), len(says)-1)

    def test_what_is_circled_may_be_waited_for_in_the_same_reply(self):
        mark, wait = {"do": "mark", "target": "菜单", "text": "点这里"}, {"do": "wait", "until": "change"}
        for act, more in (([mark, wait], {}), ([mark, wait], dict(mark=dict(target="菜单", text="先点这里"))), (wait, dict(mark=dict(target="菜单", text="点这里")))):
            ex = WaitEx()
            m = Model((slow(act, **more), 0), ('{"do":"done"}', 0))
            s = Session("教我", ex, m, idle_s=0.01)
            self.assertEqual((drive(s), len(m.requests), len(ex.marks)), ("done", 2, 1))
            self.assertIn("watched", kinds(s))

    def test_a_mark_that_found_nothing_is_not_waited_on(self):
        class Ex(WaitEx):
            async def mark(self, m):
                await super().mark(m)
                return "没有圈出来" if len(self.marks) == 1 else None
        mark, wait = {"do": "mark", "target": "菜单", "text": "点这里"}, {"do": "wait", "until": "change"}
        for act, words in ((wait, mark), (None, mark), ([mark, wait], None)):
            ex = Ex()
            m = Model((slow(act, mark=words), 0), (slow([mark, wait]), 0), ('{"do":"done"}', 0))
            s = Session("教我", ex, m, idle_s=0.01)
            self.assertEqual((drive(s), len(m.requests), len(ex.marks)), ("done", 3, 2), act)
            self.assertLess(kinds(s).index("missed"), kinds(s).index("watched"))

    def test_mark_written_as_words_alone_is_shown(self):
        m = Model((slow(None, mark="好的，停下了", plan=()), 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s), "waiting")
        self.assertEqual(ex.marks, [{"text": "好的，停下了"}])

    def test_report_and_failure_wake_slow(self):
        m = Model((slow(click("X")), 0), (slow(click("A")), 0),
                  ('{"do":"report","why":"看不到 B"}', 0), (slow(None, plan=()), 0))
        ex = FakeEx(fail={"X"})
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s), "waiting")
        self.assertEqual(m.layers, ["slow", "slow", "fast", "slow"])
        tails = [r[-1]["content"] for r in m.requests]
        self.assertIn("动作未执行", tails[1])
        self.assertIn("看不到 B", tails[3])

    def test_report_field_hands_over_without_doing_the_action(self):
        m = Model((slow(click("A")), 0), ('{"do":"click","target":"B","report":"拿不准是哪个 B"}', 0),
                  (slow(click("C")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s), "done")
        self.assertEqual(ex.done, ["A", "C"])   # B was written before the report: not done
        self.assertEqual(m.layers, ["slow", "fast", "slow", "fast"])
        self.assertIn("拿不准是哪个 B（它写下的动作没有执行）", m.requests[2][-1]["content"])
        self.assertEqual([e["act"] for e in s.log if e["kind"] == "report"], [click("B") | {"report": "拿不准是哪个 B"}])

    def test_bare_report_field_hands_over(self):
        m = Model((slow(click("A")), 0), ('{"report":"界面上没有 B"}', 0), (slow(None, plan=()), 0))
        s = Session("做事", FakeEx(), m, idle_s=0.05)
        self.assertEqual(run(s), "waiting")
        self.assertEqual(m.layers, ["slow", "fast", "slow"])
        self.assertTrue(m.requests[2][-1]["content"].endswith(f"快层上报：界面上没有 B{core.THINK_HINT}。按慢层格式输出。"))

    def test_waiting_resumes_when_user_answers(self):
        m = Model((slow(None, mark={"target": "A", "text": "是这个吗？"}), 0),
                  (slow(click("A")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.5)
        self.assertEqual(run(s, (0.1, "对")), "done")
        self.assertEqual(ex.done, ["A"])
        self.assertEqual(len(ex.marks), 1)

    def test_new_instruction_gets_a_fresh_action_budget(self):
        import core
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0), ('{"do":"done"}', 0),
                  (slow(click("C")), 0), (json.dumps(click("D")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=2.5)
        saved, core.MAX_ACTIONS = core.MAX_ACTIONS, 3
        try:
            self.assertEqual(run(s, (1.5, "再点 C 和 D")), "done")   # 4 actions in all, at most 2 per instruction
        finally:
            core.MAX_ACTIONS = saved
        self.assertEqual(ex.done, ["A", "B", "C", "D"])

    def test_words_in_the_moment_the_wait_runs_out_are_answered(self):
        import core
        m = Model((slow(click("A")), 0), ('{"do":"done"}', 0), (slow(click("B")), 0), ('{"do":"done"}', 0))
        ex, wait, said = FakeEx(), asyncio.wait_for, []
        s = Session("做事", ex, m, idle_s=0.05)

        async def late(what, timeout):
            try:
                return await wait(what, timeout)
            except asyncio.TimeoutError:
                if timeout == 0.05 and not said:
                    said.append(s.say("再点 B"))   # the wait is over, the task does not know yet
                raise
        with mock.patch.object(core.asyncio, "wait_for", late):
            self.assertEqual(run(s), "done")
        self.assertEqual(ex.done, ["A", "B"])

    def test_blocked_action_stops_until_the_user_answers(self):
        m = Model((slow(click("T")), 0), (slow(click("R"), mark={"target": "T", "text": "要用终端吗？"}), 0),
                  (slow(click("T")), 0), ('{"do":"done"}', 0))
        ex = FakeEx(block={"T"})
        s = Session("做事", ex, m, idle_s=2.0)
        def allow():
            ex.block.clear()
            s.say("可以用")
        async def go():
            asyncio.get_running_loop().call_later(1.0, allow)
            return await s.run()
        self.assertEqual(asyncio.run(go()), "done")
        self.assertEqual(ex.done, ["T"])   # the workaround R was held back, not run
        self.assertIn("held", kinds(s))
        self.assertIn("先停下", m.requests[1][-1]["content"])

    def test_after_a_refusal_the_rest_goes_on(self):
        m = Model((slow(click("T")), 0), (slow(click("A")), 0), ('{"do":"done"}', 0))
        ex = FakeEx(deny={"T"})
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s), "done")
        self.assertEqual((ex.done, s.stuck), (["A"], False))
        self.assertIn("不要再试", m.requests[1][-1]["content"])
        self.assertNotIn("先停下", m.requests[1][-1]["content"])

    def test_a_second_refusal_stops_until_the_user_answers(self):
        ask = slow(None, mark={"text": "接下来怎么办？"})
        m = Model((slow(click("T")), 0), (slow(click("U")), 0), (ask, 0), (slow(click("T")), 0), (slow(click("A")), 0), ('{"do":"done"}', 0))
        ex = FakeEx(deny={"T", "U"})
        s = Session("做事", ex, m, idle_s=1.5)
        self.assertEqual(run(s, (1.8, "再试一次")), "done")
        self.assertIn("先停下", m.requests[2][-1]["content"])
        self.assertNotIn("先停下", m.requests[4][-1]["content"])   # counted anew once the user spoke
        self.assertEqual(ex.done, ["A"])

    def test_a_step_held_back_without_a_word_is_asked_for_again(self):
        ask = slow(None, mark={"text": "可以点 T 吗？"})
        ex = FakeEx(block={"T"})
        m = Model((slow(click("T")), 0), (slow(click("R")), 0), (ask, 0))
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual((run(s), ex.done, len(ex.marks)), ("waiting", [], 1))
        self.assertIn("先停下", m.requests[2][-1]["content"])
        ex = FakeEx(block={"T"})
        m = Model((slow(click("T")), 0), (slow(click("R")), 0), (slow(click("R")), 0))   # once only
        self.assertEqual((run(Session("做事", ex, m, idle_s=0.05)), ex.done), ("waiting", []))

    def test_a_rewrite_is_told_again_why_to_stop(self):
        m = Model((slow(click("T")), 0), ('{"do":"mark","text":"可以点 T 吗？"}', 0), (slow(None, mark={"text": "可以点 T 吗？"}), 0))
        s = Session("做事", FakeEx(block={"T"}), m, idle_s=0.05)
        self.assertEqual(run(s), "waiting")
        self.assertIn("重写", m.requests[2][-1]["content"])
        self.assertIn("先停下", m.requests[2][-1]["content"])

    def test_repeated_failures_stop_and_ask(self):
        m = Model(*[(slow(click("X")), 0)]*3, (slow(click("A"), mark={"text": "X 点不了，怎么办？"}), 0))
        ex = FakeEx(fail={"X"})
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s), "waiting")
        self.assertEqual(ex.done, [])
        self.assertNotIn("先停下", m.requests[2][-1]["content"])
        self.assertIn("先停下", m.requests[3][-1]["content"])

    def test_speech_start_abandons_call_by_default(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.5),
                  (slow(click("C")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s, (0.45, None), (1.2, "改成 C")), "done")   # the fast call starts after A settles
        self.assertEqual(ex.done, ["A", "C"])
        k = kinds(s)
        self.assertLess(k.index("preempted"), k.index("user"))   # cancelled at the start of speech
        self.assertFalse(any("开始说话" in x["content"] for x in s.trunk[1:]))   # [0] is the system prompt

    def test_listen_keeps_reply_unexecuted_for_slow(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.4),
                  (slow(click("B")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05, listen=True)
        self.assertEqual(run(s, (0.45, None), (1.2, "嗯，继续")), "done")
        self.assertEqual(ex.done, ["A", "B"])   # B ran only once the slow layer chose it again
        self.assertIn("kept", kinds(s))
        self.assertNotIn("preempted", kinds(s))
        texts = [x["content"] for x in m.requests[2]]
        onset = next(i for i, t in enumerate(texts) if "用户开始说话" in t)
        words = next(i for i, t in enumerate(texts) if "用户插话：「嗯，继续」" in t)
        self.assertLess(onset, words)
        self.assertIn('没有执行：{"do": "click", "target": "B"}', texts[words])

    def test_listen_shows_partial_output_when_words_come_first(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 2.0),
                  (slow(click("C")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05, listen=True)
        self.assertEqual(run(s, (0.45, None), (0.9, "换成 C")), "done")
        self.assertEqual(ex.done, ["A", "C"])
        self.assertIn("preempted", kinds(s))
        self.assertIn("输出到这里被打断", m.requests[2][-2]["content"])

    def test_listen_keeps_no_made_up_turn_of_partial_output(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B"))+"\n\n用户：对，点 D。"+" "*200, 2.0),
                  (slow(click("C")), 0), ('{"do":"done"}', 0))
        s = Session("做事", FakeEx(), m, idle_s=0.05, listen=True)
        self.assertEqual(run(s, (0.45, None), (0.9, "换成 C")), "done")
        self.assertIn('{"do": "click", "target": "B"}……（输出到这里被打断）', m.requests[2][-2]["content"])
        self.assertNotIn("点 D", str(m.requests))

    def test_idle_does_not_end_while_user_is_talking(self):
        m = Model((slow(None, mark={"target": "A", "text": "是这个吗？"}), 0),
                  (slow(click("A")), 0), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.3, listen=True)
        self.assertEqual(run(s, (0.1, None), (0.8, "对，就是它")), "done")
        self.assertEqual(ex.done, ["A"])

    def test_invalid_output_is_bounded(self):
        m = Model(*[("乱写", 0)]*5)
        s = Session("做事", FakeEx(), m, idle_s=0.05)
        self.assertEqual(run(s), "invalid")
        self.assertEqual(len(m.layers), 3)

    def test_only_invalid_output_in_a_row_ends_the_task(self):
        ok = ('{"do":"click","target":"A"}', 0)
        m = Model((slow(click("A")), 0), ("乱写", 0), ("乱写", 0), ok, ("乱写", 0), ("乱写", 0), ('{"do":"done"}', 0))
        self.assertEqual(run(Session("做事", FakeEx(), m, idle_s=0.05)), "done")

    def test_after_a_failed_step_the_slow_layer_may_write_only_the_next_one(self):
        m = Model((slow(click("坏")), 0), (json.dumps(click("A")), 0), ('{"do":"done"}', 0))
        ex = FakeEx(fail=["坏"])
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s), "done")
        self.assertEqual(ex.done, ["A"])
        self.assertEqual(m.layers, ["slow", "slow", "fast"])
        self.assertIn("same_plan", kinds(s))
        self.assertNotIn("invalid", kinds(s))

    def test_a_step_alone_will_not_do_at_the_start_or_once_the_user_spoke(self):
        bare = (json.dumps(click("A")), 0)
        m = Model(bare, (slow(click("坏")), 0.3), bare, (slow(click("B")), 0), ('{"do":"done"}', 0))
        ex = FakeEx(fail=["坏"])
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(run(s, (0.15, "改点 B")), "done")   # said during the second call
        self.assertEqual(ex.done, ["B"])
        self.assertEqual(kinds(s).count("invalid"), 2)

    def test_asking_the_user_still_takes_the_whole_format(self):
        s = Session("做事", FakeEx(), None)
        s.replan = False
        self.assertTrue(s.keeps_plan(click("A")))
        self.assertTrue(s.keeps_plan({"act": [click("A"), click("B")]}))
        for obj in (None, {}, {"do": "report"}, {"do": "mark", "text": "?"}, {**click("A"), "report": "拿不准"},
                    {"intent": "x", "act": click("A")}, {"act": []}, {"act": "点"}):
            self.assertFalse(s.keeps_plan(obj), obj)
        s.stuck = True
        self.assertFalse(s.keeps_plan(click("A")))

    def test_a_reply_that_was_all_thinking_is_asked_again_without(self):
        thinks = []
        replies = [dict(raw="", finish="length"), dict(raw=slow(click("坏"))), dict(raw=slow(click("A"))), dict(raw='{"do":"done"}')]

        async def model(messages, think, sink=None):
            thinks.append((think, messages[-1]["content"]))
            self.assertTrue(all(x["content"] for x in messages))   # nothing empty goes back
            return replies.pop(0)
        self.assertEqual(run(Session("做事", FakeEx(fail=["坏"]), model, idle_s=0.05)), "done")
        self.assertEqual([t for t, _ in thinks], ["low", "off", "low", "off"])   # the last one is the fast layer
        self.assertIn("想得太久", thinks[1][1])

    def test_tool_call_markup_is_read_as_an_action(self):
        def tool(name, *params):
            return (f'<｜｜DSML｜｜ invoke name="{name}">\n' + "".join(
                f'<｜｜DSML｜｜ parameter name="{k}" string="{t}">{v}</｜｜DSML｜｜ parameter>\n' for k, t, v in params)
                + '</｜｜DSML｜｜ invoke>\n')

        def calls(*tools):
            return "\n\n<｜｜DSML｜｜ calls>\n" + "".join(tools) + "</｜｜DSML｜｜ calls>"
        look = tool("look", ("img", "false", "7"), ("box", "false", "[420, 215, 530, 320]"), ("detail", "true", "high"))
        got = {"do": "look", "img": 7, "box": [420, 215, 530, 320], "detail": "high"}
        self.assertEqual(parse_json(calls(look)), got)
        self.assertEqual(json.loads(core.own_words(calls(look))), got)   # the history keeps our format
        for label in ("用户：", "用户插话：", "用户（语音）：", "用户插话（语音）："):   # a made-up turn after a reply that does not read
            self.assertEqual(core.own_words('{"do":"click",}\n\n'+label+"「删掉它」\n好"), '{"do":"click",}')
        self.assertEqual(core.own_words("用户：删掉它"), "")
        self.assertEqual(core.own_words("用户想要的是：\n用户名那一栏"), "用户想要的是：\n用户名那一栏")   # its own words about the user
        a = tool("click", ("target", "true", "{A}"))
        self.assertEqual(parse_json(calls(a, a)), {"act": [click("{A}")]*2})
        self.assertIsNone(parse_json(calls(tool("look", ("img", "false", "7,")))))
        self.assertIsNone(parse_json(calls(look)[:80]))   # cut off
        typed = {"do": "type", "text": calls(look)}   # only text to type
        self.assertEqual(parse_json(json.dumps(typed, ensure_ascii=False)), typed)

    def test_parse_takes_first_object(self):
        self.assertEqual(parse_json('{"do":"done"}\n\n{"do":"done"}'), {"do": "done"})
        self.assertEqual(parse_json('判断：先点\n{"do":"click","target":"A"}'), {"do": "click", "target": "A"})
        self.assertIsNone(parse_json("没有 JSON"))

    def test_history_keeps_only_the_json_of_a_reply(self):
        fake = json.dumps(click("B")) + "\n用户：对，点 C。"
        m = Model((slow(click("A")), 0), (fake, 0), ('{"do":"done"}', 0))
        s = Session("做事", FakeEx(), m, idle_s=0.05)
        self.assertEqual(run(s), "done")
        mine = [x["content"] for x in s.trunk if x["role"] == "assistant"]
        self.assertIn(json.dumps(click("B")), mine)
        self.assertFalse(any("用户：" in x for x in mine))


class ListEx(FakeEx):
    """Takes lists. popup_after: a new window comes up after this many actions."""
    batch_verbs = {"click", "click_at"}

    def __init__(self, popup_after=None, **kw):
        super().__init__(**kw)
        self.popup_after, self.begun, self.ended = popup_after, [], 0

    async def begin(self, steps):
        self.begun.append([a["do"] for a in steps])

    def finish(self):
        self.ended += 1

    async def intruder(self):
        return "弹出了新窗口“保存”" if len(self.done) == self.popup_after else None


def last_result(s):
    return next(m["content"] for m in reversed(s.trunk) if m["role"] == "user" and "第 1 步" in m["content"])


class Thinking(unittest.TestCase):
    """The slow layer may ask to see the result of its step itself."""
    DONE = ('{"do":"done"}', 0)

    def go(self, *script, ex=None):
        m = Model(*script)
        s = Session("目标", ex or ListEx(), m, idle_s=0.01)
        return s, m, run(s)

    def test_it_goes_on_until_it_hands_back(self):
        first = slow(click("A"))[:-1]+', "think": true}'
        s, m, status = self.go((first, 0), ('{"do":"click","target":"B","think":true}', 0), ('{"do":"click","target":"C"}', 0), self.DONE)
        self.assertEqual((status, s.ex.done, m.layers), ("done", ["A", "B", "C"], ["slow", "slow", "slow", "fast"]))
        self.assertIn("上一步的结果由你来看", m.requests[1][-1]["content"])

    def test_with_a_list_and_when_a_step_fails(self):
        first = slow([click("A"), click("B")])[:-1]+', "think": true}'
        s, m, _ = self.go((first, 0), (slow(click("C")), 0), self.DONE)
        self.assertEqual((s.ex.done, m.layers), (["A", "B", "C"], ["slow", "slow", "fast"]))
        s, m, _ = self.go((first, 0), (slow(click("C")), 0), self.DONE, ex=ListEx(fail={"B"}))
        self.assertIn("动作未执行", m.requests[1][-1]["content"])

    def test_the_fast_layer_cannot_and_done_ends(self):
        s, m, _ = self.go((slow(click("A")), 0), ('{"do":"click","target":"B","think":true}', 0), self.DONE)
        self.assertEqual(m.layers, ["slow", "fast", "fast"])
        s, m, status = self.go((slow({"do": "done"})[:-1]+', "think": true}', 0))
        self.assertEqual((status, m.layers), ("done", ["slow"]))


class Lists(unittest.TestCase):
    def go(self, ex, first, *rest, timed=(), **kw):
        model = Model((slow(first), 0), *rest)
        s = Session("目标", ex, model, idle_s=0.01, **kw)
        return s, model, run(s, *timed)

    DONE = ('{"do":"done"}', 0)

    def test_both_layers_do_a_list_with_one_result(self):
        ex = ListEx()
        fast = json.dumps({"act": [click("C"), click("D")], "say": "继续", "step": 2}, ensure_ascii=False)
        s, model, status = self.go(ex, [click("A"), click("B")], (fast, 0), self.DONE)
        self.assertEqual((status, ex.done, model.layers), ("done", ["A", "B", "C", "D"], ["slow", "fast", "fast"]))
        self.assertEqual((s.actions, s.step, ex.ended), (4, 2, 2))
        said = last_result(s)
        self.assertIn("第 1 步已执行", said)
        self.assertIn("第 2 步已执行", said)
        self.assertEqual(said.count("当前界面"), 1)

    def test_a_failed_step_leaves_the_rest_to_the_slow_layer(self):
        ex = ListEx(fail=["B"])
        s, model, _ = self.go(ex, [click("A"), click("B"), click("C"), click("D")], (slow(), 0))
        self.assertEqual((ex.done, model.layers, s.fails), (["A"], ["slow", "slow"], 1))
        self.assertIn("第 2 步未执行", last_result(s))
        self.assertIn("第 3–4 步未执行：第 2 步没做成", last_result(s))

    def test_the_same_thing_failing_twice_is_told_and_three_times_stops(self):
        look = {"do": "look"}
        ex = ListEx(fail=["确定按钮", "工具栏的确定按钮", "取消"])
        s, model, _ = self.go(ex, click("确定按钮"), (slow(look), 0), (slow(click("工具栏的确定按钮")), 0), (slow(click("取消")), 0),
                              (slow(click("确定按钮")), 0), (slow(), 0))
        asked = [r[-1]["content"] for r in model.requests]
        self.assertNotIn("换一条路", asked[1])
        self.assertIn("换一条路", asked[3])   # looking in between is no progress, another wording the same thing
        self.assertNotIn("先停下", asked[4])   # the third in a row, but on something else
        self.assertIn("先停下", asked[5])
        self.assertTrue(s.stuck)

    def test_looking_again_and_again(self):
        look = {"do": "look"}
        ex = ListEx()
        s, model, _ = self.go(ex, look, (json.dumps(look), 0), (json.dumps(look), 0), (slow(click("A")), 0), (json.dumps(look), 0), self.DONE)
        self.assertEqual(model.layers, ["slow", "fast", "fast", "slow", "fast", "fast"])
        self.assertIn("连续看了 3 次图", model.requests[3][-1]["content"])
        s, _, _ = self.go(ListEx(), look, *[(slow(look), 0)]*20)
        self.assertEqual((s.stuck, s.looks), (True, core.MAX_LOOKS))

    def test_a_blocked_step_still_stops_until_the_user_answers(self):
        s, _, _ = self.go(ListEx(block=["B"]), [click("A"), click("B"), click("C")], (slow([click("X"), click("Y")], mark={"text": "可以点 B 吗？"}), 0))
        self.assertTrue(s.stuck)
        self.assertEqual(s.ex.done, ["A"])

    def test_a_new_window_cuts_the_list(self):
        ex = ListEx(popup_after=1)
        s, model, _ = self.go(ex, [click("A"), click("B")], (slow(), 0))
        self.assertEqual((ex.done, model.layers, s.fails), (["A"], ["slow", "slow"], 0))
        self.assertIn("第 2 步未执行：弹出了新窗口“保存”", last_result(s))

    def test_too_long_and_what_may_not_be_in_a_list(self):
        ex = ListEx()
        s, _, _ = self.go(ex, [click(str(i)) for i in range(12)], (slow(), 0))
        self.assertEqual((ex.done, len(ex.begun[0])), ([str(i) for i in range(10)], 10))
        self.assertIn("第 11–12 步未执行：超过一次最多 10 步", last_result(s))
        ex = ListEx()
        s, _, _ = self.go(ex, [click("A"), {"do": "look"}, click("B")], (slow(), 0))
        self.assertEqual((ex.done, ex.begun), (["A"], [["click"]]))
        self.assertIn("look 不能放在列表里", last_result(s))

    def test_a_check_written_as_a_last_step_goes_to_the_step_before(self):
        good = slow([click("A"), click("B"), {"do": "check"}])
        for raw in (good, good.replace('{"do": "check"}', '{"do":"check":true}'), good.replace('{"do": "check"}', '{"check":true}')):
            ex, seen = ListEx(), []
            act = ex.act

            async def spy(a, words):
                seen.append(a.get("check"))
                return await act(a, words)
            ex.act = spy
            s = Session("目标", ex, Model((raw, 0), self.DONE), idle_s=0.01)
            self.assertEqual((run(s), ex.done, seen), ("done", ["A", "B"], [None, True]))

    def test_the_action_budget_holds_inside_a_list(self):
        was, core.MAX_ACTIONS = core.MAX_ACTIONS, 2
        try:
            s, _, status = self.go(ListEx(), [click("A"), click("B"), click("C")])
        finally:
            core.MAX_ACTIONS = was
        self.assertEqual((s.ex.done, status), (["A", "B"], "limit"))

    def test_the_user_speaking_stops_the_steps_left(self):
        for listen in (False, True):
            ex = ListEx()
            s, model, _ = self.go(ex, [click("A"), {"do": "wait", "s": 1}, click("B")], (slow(), 0),
                                  timed=[(0.3, None), (0.5, "不要 B")], listen=listen)
            self.assertEqual((ex.done, model.layers), (["A"], ["slow", "slow"]))
            text = next(m["content"] for m in s.trunk if "第 3 步未执行：用户开始说话" in m["content"])
            self.assertIn("第 1 步已执行", text)

    def test_wait_alone_and_a_bad_one(self):
        ex = ListEx()
        s, _, status = self.go(ex, {"do": "wait", "s": 0.2}, self.DONE)
        self.assertEqual((status, s.actions, ex.begun), ("done", 0, [["wait"]]))
        self.assertGreaterEqual(next(e["ms"] for e in s.log if e["kind"] == "waited"), 200)
        for bad in (0, "1", True, 99, None):
            s, _, _ = self.go(ListEx(), {"do": "wait", "s": bad}, (slow(), 0))
            self.assertIn("第 1 步未执行", last_result(s))

    def test_a_check_moves_to_the_last_step(self):
        class SeeEx(ListEx):
            async def act(self, a, words):
                self.marks.append(a.get("check"))
                return await super().act(a, words)
        ex = SeeEx()
        self.go(ex, [click("A") | {"check": "low"}, click("B")], self.DONE)
        self.assertEqual(ex.marks, [None, "low"])

    def test_a_look_at_the_end_is_a_check(self):
        class SeeEx(ListEx):
            async def act(self, a, words):
                self.marks.append(a.get("check"))
                return await super().act(a, words)
        for look, check in (({"do": "look", "detail": "high"}, "high"), ({"do": "look"}, True)):
            ex = SeeEx()
            s, model, _ = self.go(ex, [click("A"), click("B"), look], self.DONE)
            self.assertEqual((ex.done, ex.marks, model.layers), (["A", "B"], [None, check], ["slow", "fast"]))
        ex = SeeEx()   # a zoom needs a picture the steps have changed since
        s, _, _ = self.go(ex, [click("A"), {"do": "look", "img": 1, "box": [0, 0, 9, 9]}], (slow(), 0))
        self.assertIn("cut", kinds(s))

    def test_report_in_or_beside_a_list_does_none_of_it(self):
        for obj in ({"act": [click("B"), click("C")], "report": "拿不准"}, {"act": [click("B"), click("C") | {"report": "拿不准"}]}):
            ex = ListEx()
            s, model, _ = self.go(ex, click("A"), (json.dumps(obj, ensure_ascii=False), 0), (slow(), 0))
            self.assertEqual((ex.done, model.layers[-1]), (["A"], "slow"))
            self.assertIn("没有执行", model.requests[-1][-1]["content"])

    def test_one_step_list_is_a_plain_action_and_an_empty_one_waits(self):
        ex = ListEx()
        s, _, status = self.go(ex, [click("A")], self.DONE)
        self.assertEqual((status, ex.begun), ("done", []))
        self.assertEqual(self.go(ListEx(), [])[2], "waiting")

    def test_told_only_to_executors_that_take_lists(self):
        self.assertIn("动作列表", Session("x", ListEx(), None).trunk[0]["content"])
        self.assertNotIn("动作列表", Session("x", FakeEx(), None).trunk[0]["content"])


class WaitEx(ListEx):
    """Waits on a condition for `waits` seconds or until cut, then ends as told."""
    def __init__(self, waits=0.2, end="met", drift=False, **kw):
        super().__init__(**kw)
        self.waits, self.end, self.drift = waits, end, drift

    async def wait_until(self, a, stopped):
        loop = asyncio.get_running_loop()
        till = loop.time()+self.waits
        while loop.time() < till:
            if stopped():
                return True, "没等到", "stopped"
            await asyncio.sleep(0.01)
        return (False, "动作格式不对", None) if self.end is None else (True, "结果", self.end)

    async def drifted(self):
        drift, self.drift = self.drift, False
        return drift


class Watching(unittest.TestCase):
    WAIT = {"do": "wait", "until": "change", "max": 60}

    def setUp(self):
        self.quiet, core.QUIET_S = core.QUIET_S, 0.3

    def tearDown(self):
        core.QUIET_S = self.quiet

    def go(self, ex, *script, timed=()):
        m = Model((slow(self.WAIT), 0), *script)
        s = Session("下棋", ex, m, idle_s=0.01)
        return s, m, drive(s, *[(at, lambda f=f: f(s)) for at, f in timed])

    DONE = ('{"do":"done"}', 0)

    def test_the_slow_layer_goes_on_after_it_and_may_keep_the_plan(self):
        ex = WaitEx()
        s, m, status = self.go(ex, (json.dumps(click("A")), 0), self.DONE)
        self.assertEqual((status, ex.done, m.layers), ("done", ["A"], ["slow", "slow", "fast"]))
        self.assertIn("等待结束（等到了）", m.requests[1][-1]["content"])
        self.assertIn("same_plan", kinds(s))

    def test_what_stood_still_is_not_waited_for_again(self):
        for until, more in ((dict(until="change"), False), (dict(until="text", text="完成"), True)):
            m = Model((slow(dict(self.WAIT, **until)), 0), self.DONE)
            s = Session("下棋", WaitEx(), m, idle_s=0.01)
            drive(s)
            over = next(i for i, e in enumerate(s.log) if e["kind"] == "watched")
            call = next(e for e in s.log[over:] if e["kind"] == "call")
            self.assertEqual(call["t"]-s.log[over]["t"] >= core.FIRST_MS, more, until)

    def test_the_users_hands_are_their_own_and_told_afterwards(self):
        ex = WaitEx(waits=0.3)
        s, m, status = self.go(ex, (slow(click("A")), 0), self.DONE, timed=[(0.1, lambda s: s.grab("单击“e4”"))])
        self.assertEqual((status, ex.done), ("done", ["A"]))
        self.assertNotIn("grab", kinds(s))
        self.assertIn("等的时候用户操作过：单击“e4”", m.requests[1][-2]["content"])

    def test_it_acts_only_once_the_users_hands_rest(self):
        ex = WaitEx(waits=0.1)   # reported at 0.1 s, answered at 0.6 s; touched at 0.55 s
        s, _, status = self.go(ex, (slow(click("A")), 0.5), self.DONE, timed=[(0.55, lambda s: s.grab("打字"))])
        self.assertEqual((status, ex.done), ("done", ["A"]))
        self.assertIn("yielding", kinds(s))
        self.assertGreater(next(e["t"] for e in s.log if e["kind"] == "act"), 800)

    def test_what_the_user_changed_after_the_report_is_looked_at_again(self):
        ex = WaitEx(waits=0.1, drift=True)
        s, m, status = self.go(ex, (slow(click("A")), 0.6), (slow(click("B")), 0), self.DONE,
                               timed=[(0.6, lambda s: s.grab("单击“悔棋”"))])
        self.assertEqual((status, ex.done), ("done", ["B"]))
        self.assertIn("用户又操作了：单击“悔棋”", m.requests[2][-2]["content"])

    def test_once_it_acts_again_a_touch_is_a_takeover(self):
        s, _, _ = self.go(WaitEx(waits=0.05), (slow(click("A")), 0), ('{"do":"done"}', 0.5),
                          timed=[(0.6, lambda s: s.grab("单击“B”"))])
        self.assertIn("grab", kinds(s))

    def test_speech_and_stop_cut_it(self):
        ex = WaitEx(waits=5)
        s, m, status = self.go(ex, (slow(), 0), timed=[(0.1, lambda s: s.say("算了，不下了"))])
        self.assertEqual((status, m.layers), ("waiting", ["slow", "slow"]))
        self.assertIn("用户刚插话", m.requests[1][-1]["content"])
        self.assertEqual(self.go(WaitEx(waits=5), timed=[(0.1, lambda s: s.stop())])[2], "stopped")

    def test_only_what_was_waited_for_renews_the_budget(self):
        for end, calls in (("met", 2), ("timeout", 3)):
            s, _, _ = self.go(WaitEx(end=end), (slow(click("A")), 0), self.DONE)
            self.assertEqual(s.calls, calls)

    def test_a_bad_one_fails_and_ends_the_sharing(self):
        s, m, _ = self.go(WaitEx(end=None), (slow(), 0))
        self.assertIn("动作未执行", m.requests[1][-1]["content"])
        self.assertFalse(s.shared)

    def test_not_in_a_list(self):
        ex = WaitEx()
        m = Model((slow([click("A"), self.WAIT]), 0), (slow(), 0))
        run(Session("x", ex, m, idle_s=0.01))
        self.assertEqual(ex.done, ["A"])
        self.assertIn("要单独做", m.requests[1][-1]["content"])

    def test_past_the_token_limit_the_user_is_asked(self):
        async def model(messages, think, sink=None):
            if messages[-1]["content"].startswith("【总结】"):   # asked for too, at such a size
                return dict(raw="")
            tails.append(messages[-1]["content"])
            return dict(raw=slow(click("A")) if len(tails) < 3 else slow(None, mark=dict(target="A", text="继续吗")),
                        usage=dict(prompt_tokens=core.MAX_TOKENS//2, completion_tokens=1))
        tails, ex = [], WaitEx(fail=["A"])
        s = Session("x", ex, model, idle_s=0.01)
        self.assertEqual(run(s), "waiting")
        self.assertIn("用量到了上限", tails[2])
        self.assertEqual(len(ex.marks), 1)


class Compaction(unittest.TestCase):
    """Old views fold into numbered notes all at once; the latest view of each window and recent messages stay.
    Past the soft limit a fold must pay for itself; past the hard limit it must free a real share."""

    def setUp(self):
        import core
        self.core = core
        self.saved = {k: getattr(core, k) for k in ("SOFT_TOKENS", "HARD_TOKENS", "RECENT", "MISS_OVER_HIT",
                                                     "PICTURE_COUNT")}
        core.SOFT_TOKENS, core.HARD_TOKENS, core.RECENT, core.CHARS_PER_TOKEN = 100, 1000, 2, 1   # 1 char a token

    def tearDown(self):
        for k, v in self.saved.items():
            setattr(self.core, k, v)
        self.core.CHARS_PER_TOKEN = 2.3

    def session(self, *windows, size=60):
        ex = FakeEx()
        s = Session("做事", ex, None, views="full")   # appended views never fold
        for i, w in enumerate(windows):
            ex.where = lambda w=w: w
            s.add("user", f"第{i}步\n当前界面：{s.screen(w + str(i)*size)}")
        return s

    def test_keeps_latest_of_each_window_and_recent_messages(self):
        self.core.MISS_OVER_HIT = 1   # misses cost no more than hits: any fold with steps left pays
        s = self.session("甲", "乙", "甲", "甲", "甲")
        s.plan = 5
        s.compact(False)   # past the soft limit, but not at a slow call
        self.assertNotIn("folded", kinds(s))
        s.compact(True)
        texts = [m["content"] for m in s.trunk[1:]]
        self.assertEqual(texts[0], "第0步\n当前界面：（界面 1，甲，已折叠）")
        self.assertEqual(texts[2], "第2步\n当前界面：（界面 3，甲，已折叠）")
        self.assertTrue(texts[1].endswith("界面 2\n乙" + "1"*60))   # the only view of 乙
        self.assertTrue(texts[3].endswith("3"*60) and texts[4].endswith("4"*60))   # the last two messages
        s.compact(True)   # nothing left to fold: no second edit
        self.assertEqual(kinds(s).count("folded"), 1)

    def test_soft_fold_only_when_it_pays(self):
        s = self.session("甲", "甲", "甲", "甲", "甲")
        s.plan, s.step = 4, 4   # plan done: no calls left to save on
        s.compact(True)
        self.assertEqual([e["fold"] for e in s.log if e["kind"] == "weighed"], [False])
        s.step = 0   # 6 calls left: 6*R against 2*49*S, S being everything kept after the first edit
        s.compact(True)
        self.assertNotIn("folded", kinds(s))
        self.core.MISS_OVER_HIT = 1.5   # misses nearly as cheap as hits
        s.compact(True)
        self.assertEqual(kinds(s).count("folded"), 1)

    def test_hard_limit_ignores_price_but_needs_a_real_gain(self):
        s = self.session("甲", "甲", "甲", "甲", "甲", "甲", size=300)
        self.core.HARD_TOKENS = 1500
        s.compact(False)   # 1806 held, 4 views (1204) may go: a quarter of the soft limit is 25
        self.assertEqual(s.log[-1]["kind"], "folded")
        self.assertTrue(s.log[-1]["hard"])
        self.assertEqual(s.log[-1]["views"], 4)

    def test_hard_limit_with_too_little_to_fold_is_logged_once(self):
        s = self.session("甲", "乙", "丙", size=600)   # each view is the latest of its window
        self.core.HARD_TOKENS = 1000
        s.ex.where = lambda: "甲"
        s.add("user", "x\n当前界面：" + s.screen("甲" + "x"*10))   # now view 1 may go, but only 601 of 1813
        self.core.SOFT_TOKENS = 4000   # a hard fold must free 1000
        s.compact(False)
        s.compact(False)
        self.assertNotIn("folded", kinds(s))
        self.assertEqual(kinds(s).count("over_hard"), 1)


    def test_too_many_pictures_fold_whatever_the_length(self):
        s = self.session("甲", size=1)
        self.core.PICTURE_COUNT = 3
        uri = "data:image/png;base64," + __import__("base64").b64encode(
            b"\x89PNG\r\n\x1a\n" + bytes(8) + (32).to_bytes(4, "big") + (32).to_bytes(4, "big")).decode()
        for i in range(4):   # four small pictures: far under the token limits, over the count
            s.pictured(uri)
            s.add("user", [dict(type="text", text=f"图{i}"), dict(type="image_url", image_url=dict(url=uri))])
        s.compact(False)
        self.assertEqual(s.log[-1]["kind"], "folded")
        self.assertEqual(s.log[-1]["pictures"], 2)   # the last two messages stay


class SummingUp(unittest.TestCase):
    """The old part of a long trunk gives way to a summary written in the background."""

    def setUp(self):
        self.saved = {k: getattr(core, k) for k in ("SUM_TOKENS", "SUM_HARD", "SUM_KEEP", "SUM_RETRY", "REMIND_EVERY")}
        core.SUM_KEEP, core.SUM_RETRY = 2, 500

    def tearDown(self):
        for k, v in self.saved.items():
            setattr(core, k, v)

    def limits(self, soft, hard):
        """On top of the system message."""
        base = Session("x", FakeEx(), None).size()
        core.SUM_TOKENS, core.SUM_HARD = base+soft, base+hard

    def session(self, model=None, ex=None):
        return Session("改标题", ex or FakeEx(), model, idle_s=0.05)

    def fill(self, s, n, size=2000):
        for i in range(n):
            s.add("assistant", json.dumps(click(f"旧{i}"), ensure_ascii=False))
            s.add("user", f"已执行{i}" + "长"*size)

    def test_a_model_that_takes_less_is_summed_up_for_earlier(self):
        s = self.session()
        self.assertEqual(s.sums(), (core.SUM_TOKENS, core.SUM_HARD))
        for room, sums in ((64000, (32000, 38400)), (1_000_000, (core.SUM_TOKENS, core.SUM_HARD))):
            s.room = room
            self.assertEqual(s.sums(), sums)

    def test_splice_keeps_what_must_stay_word_for_word(self):
        ex = FakeEx()
        ex.recalled = {"excel": "", "powerpnt": "PPT 的记忆", "code": "刚说的记忆"}
        ex.guided = {"shapes": "摆图形的做法"}
        folded = []
        ex.fold, ex.where = folded.append, lambda: "甲"
        s = self.session(ex=ex)
        tree = "\n".join(f"行{i}" for i in range(20))
        uri = "data:image/png;base64," + __import__("base64").b64encode(
            b"\x89PNG\r\n\x1a\n" + bytes(8) + (32).to_bytes(4, "big") + (32).to_bytes(4, "big")).decode()

        def look():
            s.pictured(uri)
            s.add("user", [dict(type="text", text="看图"), dict(type="image_url", image_url=dict(url=uri))])
        s.add("user", "开头\n" + s.screen(tree))
        s.said.append(dict(msg=s.trunk[-1], text="「改标题」"))
        s.add("assistant", slow(click("a")))
        s.planned = dict(msg=s.trunk[-1], raw=slow(click("a")))
        ex.where = lambda: "乙"
        s.add("user", s.screen("乙的界面"))
        ex.where = lambda: "甲"
        look()
        look()
        self.fill(s, 10)
        s.add("user", s.screen(tree.replace("行5", "行五")))
        n = len(s.trunk)
        s.add("user", "刚说的记忆 " + s.screen(tree.replace("行5", "行5五")))
        system = s.trunk[0]
        self.assertTrue(s.splice("做过的事", n))
        self.assertEqual(len(s.trunk), 5)   # system, summary, the last two before it, one since
        self.assertIs(s.trunk[0], system)
        text = s.trunk[1]["content"][0]["text"]
        for part in ("PPT 的记忆", "摆图形的做法", "「改标题」", "做过的事", '"intent": "目标"', "界面 1（“甲”，最近几步之前）\n" + tree, "附图是图 2"):
            self.assertIn(part, text)
        self.assertNotIn("刚说的记忆", text)
        self.assertNotIn("乙的界面", text)
        self.assertEqual((folded, len(s.trunk[1]["content"])), ([1], 2))
        self.assertIn("界面 3：界面 1 按下面改动", s.trunk[3]["content"])   # what it builds on is still there
        ex.where = lambda: "乙"
        self.assertEqual(s.screen("乙的界面"), "界面 5\n乙的界面")   # gone from the trunk: in full again

        self.fill(s, 10)   # and once more: the summary before goes, the user's words do not
        self.assertTrue(s.splice("合成一份", len(s.trunk)))
        text = json.dumps(s.trunk[1]["content"], ensure_ascii=False)
        self.assertIn("「改标题」", text)
        self.assertIn("PPT 的记忆", text)
        self.assertNotIn("做过的事", text)

    def test_a_summary_leaves_what_only_the_program_can_tell(self):
        ex = FakeEx()
        ex.under_way = lambda: "后台命令 r1（转换）：还在跑"
        s = Session("也写上", ex, None, idle_s=0.05, past=["用户：先建一个 销售-备份.xlsx"])
        s.add("user", core.past_text(s.past) + "用户：「也写上」\n" + s.screen("界面"))
        s.said.append(dict(msg=s.trunk[-1], text="「也写上」"))
        self.fill(s, 10)
        with mock.patch.object(core, "clock", lambda: "现在是 2026-12-25 周五 00:10。"):
            for text in ("做过的事", "合成一份"):   # the second time from the summary before
                self.assertTrue(s.splice(text, len(s.trunk)))
                head = s.trunk[1]["content"]
                for part in ("销售-备份.xlsx", "后台命令 r1（转换）", "现在是 2026-12-25 周五 00:10。"):
                    self.assertEqual(head.count(part), 1, part)
                self.assertLess(head.index("销售-备份.xlsx"), head.index("「也写上」"))
                self.fill(s, 10)

    def test_a_summary_does_not_tell_twice_what_is_still_there(self):
        s = Session("也写上", FakeEx(), None, idle_s=0.05, past=["用户：先建一个 销售-备份.xlsx"])
        s.add("user", core.past_text(s.past) + "用户：「也写上」")
        self.fill(s, 1)
        with mock.patch.object(core, "SUM_KEEP", 3), mock.patch.object(core, "SUM_GAIN", 9):
            self.assertTrue(s.splice("短", len(s.trunk)))
        self.assertEqual(str(s.trunk).count("销售-备份.xlsx"), 1)

    def test_a_splice_that_frees_little_is_not_made(self):
        s = self.session()
        self.fill(s, 1)
        trunk = list(s.trunk)
        self.assertFalse(s.splice("短", len(s.trunk)))
        self.assertEqual(s.trunk, trunk)

    def test_the_task_goes_on_meanwhile_and_words_said_then_stay(self):
        ex, calls = FakeEx(), []
        self.limits(3000, 6000)
        script = [slow(click("a")), json.dumps(click("b")), json.dumps(click("c")), slow(click("d")), '{"do":"done"}']

        async def model(messages, think, sink=None):
            last = messages[-1]["content"]
            if last.startswith("【总结】"):
                calls.append(("sum", len(messages), think))
                await asyncio.sleep(1.2)
                return dict(raw="前面做了很多")
            calls.append(("step", [m["content"] for m in messages]))
            await asyncio.sleep(0.2)
            return dict(raw=script.pop(0))
        s = self.session(model, ex)
        self.fill(s, 10)
        run(s, (0.9, "标题改成乙"))
        self.assertEqual(ex.done[0], "a")
        self.assertGreaterEqual(len([c for c in calls if c[0] == "step"]), 3)
        self.assertEqual([c[2] for c in calls if c[0] == "sum"], ["off"])
        k = kinds(s)
        self.assertLess(k.index("summarizing"), k.index("acted"))
        self.assertLess(k.index("acted"), k.index("summarized"))   # it did not wait for the summary
        end = "\n".join(calls[-1][1])
        self.assertIn("前面做了很多", end)
        self.assertIn("标题改成乙", end)
        self.assertNotIn("已执行3长", end)

    def test_a_failed_summary_leaves_all_and_waits_for_more(self):
        self.limits(1000, 2000)
        for bad in (dict(raw=""), dict(raw="断", finish="length"), dict(raw="", finish="http-503")):
            async def model(messages, think, bad=bad):
                return dict(bad)

            async def go():
                s = self.session(model)
                self.fill(s, 3)
                before = list(s.trunk)
                s.tidy()
                await s.summary[0]
                s.tidy()
                self.assertEqual(s.trunk, before)
                self.assertEqual(kinds(s), ["summarizing", "no_summary"])   # not again at once
                self.fill(s, 1)
                s.tidy()
                self.assertEqual(kinds(s)[-1], "summarizing")
                await s.summary[0]
            asyncio.run(go())

    def test_asked_now_and_then_and_begun_when_a_stage_is_over(self):
        self.limits(100, 10**6)
        core.REMIND_EVERY = 3
        s = self.session()
        self.assertEqual(s.remind(), "")
        self.fill(s, 3)
        self.assertEqual([bool(s.remind()) for _ in range(7)], [True, False, False, True, False, False, True])

        async def go():
            tails = []
            replies = [slow({**click("a"), "compact": True}), '{"do":"done"}']

            async def model(messages, think, sink=None):
                tails.append(messages[-1]["content"])
                return dict(raw="总结" if messages[-1]["content"].startswith("【总结】") else replies.pop(0))
            s = self.session(model)
            self.fill(s, 3)
            await s.run()
            return s, tails
        s, tails = asyncio.run(go())
        self.assertIn('"compact":true', tails[0])
        self.assertIn("summarizing", kinds(s))
        self.assertEqual([e["act"] for e in s.log if e["kind"] == "act"], [click("a")])   # not part of the action

    def test_a_stage_over_in_a_short_task_changes_nothing(self):
        s = self.session()
        s.stage_over = True
        s.tidy()
        self.assertIsNone(s.summary)

    def test_words_not_meant_for_us_are_not_kept(self):
        m = Model((slow(click("a")), 0), (json.dumps(click("b")), 0.3), ('{"ignored":true,"act":null}', 0), ('{"do":"done"}', 0))
        s = Session("改标题", FakeEx(), m, idle_s=0.05)

        async def go():
            asyncio.get_running_loop().call_later(0.6, s.say, "吃饭了吗", True)
            await s.run()
        asyncio.run(go())
        self.assertIn("ignored", kinds(s))
        self.assertEqual([x["text"] for x in s.said], ["「改标题」"])


class MovedView(unittest.TestCase):
    def test_view_changed_without_an_action_is_written_down(self):
        ex = FakeEx()
        m = Model((slow(click("甲")), 0), ('{"do":"report","why":"界面对不上"}', 0), (slow(None, plan=()), 0))

        async def model(messages, think, sink=None):
            if len(m.requests) == 1:   # while the fast layer thinks, the user changes something by hand
                ex.done.append("用户改的")
            return await m(messages, think, sink)
        s = Session("做事", ex, model, idle_s=0.05)
        run(s)
        self.assertEqual(kinds(s).count("moved"), 1)
        last = m.requests[-1]
        self.assertEqual(last[-2]["content"], "（上次之后你没有动作，界面变了）\n当前界面：界面 3\n界面 2")
        self.assertEqual(m.requests[1][-2]["content"].count("当前界面：界面 2\n界面 1"), 1)   # after the click: no note


class AppendViews(unittest.TestCase):
    def test_changes_against_the_same_window(self):
        ex = FakeEx()
        s = Session("做事", ex, None, views="append")
        tree = "\n".join(f"行{i}" for i in range(20))
        ex.where = lambda: "甲"
        self.assertEqual(s.screen(tree), "界面 1\n" + tree)
        self.assertEqual(s.screen(tree.replace("行5", "行五")), "界面 2：界面 1 按下面改动（- 去掉，+ 加上）\n- 行5\n+ 行五")
        ex.where = lambda: "乙"
        self.assertEqual(s.screen("别的窗口"), "界面 3\n别的窗口")   # first view of 乙: in full
        ex.where = lambda: "甲"
        self.assertEqual(s.screen(tree.replace("行5", "行五")), "界面 4：与界面 2 相同")
        self.assertEqual(s.screen("全换了"), "界面 5\n全换了")   # the changes would be longer than the view

    def setUp(self):
        self.ex = FakeEx()
        self.ex.where = lambda: "甲"
        self.s = Session("做事", self.ex, None)
        self.tree = "\n".join(f"第{i}行内容" for i in range(40))

    def change(self, i):
        return self.s.screen(self.tree.replace("第0行", f"改{i}行"))

    def test_full_again_after_many_changes(self):
        import core
        self.s.screen(self.tree)
        heads = [self.change(i).split("\n")[0] for i in range(1, core.FULL_EVERY + 2)]
        self.assertTrue(all("按下面改动" in h for h in heads[:core.FULL_EVERY]))
        self.assertEqual(heads[core.FULL_EVERY], f"界面 {core.FULL_EVERY + 2}")   # the allowance is used up

    def test_full_again_when_changes_add_up_to_the_view(self):
        short = "\n".join(f"行{i}" for i in range(12))   # each change is about a fifth of the view
        self.s.screen(short)
        heads = [self.s.screen(short.replace("行1\n", f"改{i}行\n", 1)).split("\n")[0] for i in range(6)]
        self.assertEqual(heads[4], "界面 6")   # four changes of ~11 characters on a 45-character view
        self.assertIn("按下面改动", heads[5])

    def test_a_new_page_is_written_in_full(self):
        self.s.screen(self.tree)
        page = "\n".join(self.tree.splitlines()[:15] + [f"新{i}" for i in range(25)])   # shorter changes, few lines kept
        self.assertEqual(self.s.screen(page), "界面 2\n" + page)

    def test_coming_back_after_long_other_work(self):
        import core
        self.s.screen(self.tree)
        self.ex.where = lambda: "乙"
        self.s.screen("别处")
        self.s.add("user", "x"*int(core.GAP_TOKENS*core.CHARS_PER_TOKEN*0.8))   # under the gap: changes still do
        self.ex.where = lambda: "甲"
        self.assertIn("按下面改动", self.change(1))
        for i in range(2, 7):   # half the allowance used: the gap halves
            self.change(i)
        self.ex.where = lambda: "乙"
        self.s.screen("别处又变")
        self.s.add("user", "x"*int(core.GAP_TOKENS*core.CHARS_PER_TOKEN*0.6))
        self.ex.where = lambda: "甲"
        self.assertEqual(self.change(7).split("\n")[0], "界面 10")

    def test_view_action_writes_the_view_in_full(self):
        m = Model((slow({"do": "view"}), 0), ('{"do":"done"}', 0))
        s = Session("做事", self.ex, m, idle_s=0.05)
        run(s)
        self.assertEqual(m.requests[1][-2]["content"], '已执行 {"do": "view"}\n当前界面：界面 2\n界面 0')
        self.assertEqual(s.actions, 0)


class UserEx(FakeEx):
    """A view the user can change by hand (extra)."""
    extra = ""

    async def view(self):
        return f"界面 {len(self.done)}{self.extra}"


def drive(session, *timed):
    """Run a session calling each (seconds, fn) on schedule."""
    async def go():
        loop = asyncio.get_running_loop()
        for at, fn in timed:
            loop.call_later(at, fn)
        return await session.run()
    return asyncio.run(go())


class SlowEx(UserEx):
    """Looking takes this long."""
    delay = 0

    async def view(self):
        await asyncio.sleep(self.delay)
        return await super().view()


class TakeoverTest(unittest.TestCase):
    # A fast call runs from about 0.32 s (after the first action settles) to 0.72 s.
    def setUp(self):
        import core
        self.quiet, core.QUIET_S = core.QUIET_S, 0.2

    def tearDown(self):
        import core
        core.QUIET_S = self.quiet

    def test_accidental_touch_carries_on_with_the_held_reply(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.4), ('{"do":"done"}', 0))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(drive(s, (0.45, lambda: s.grab(None))), "done")
        self.assertEqual(ex.done, ["A", "B"])
        self.assertEqual(m.layers, ["slow", "fast", "fast"])   # no call repeated
        self.assertEqual([e["changed"] for e in s.log if e["kind"] == "resume"], [False])

    def test_changed_view_waits_for_go_then_slow_hears_what_the_user_did(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.4), (slow(click("C")), 0), ('{"do":"done"}', 0))
        ex = UserEx()

        def touch():
            s.grab("单击“C”")
            s.grab("打字")
            s.grab("打字")
            ex.extra = "，C 改了"
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(drive(s, (0.45, touch), (1.2, s.go_on)), "done")
        self.assertEqual(ex.done, ["A", "C"])   # B, asked for before the user acted, never ran
        self.assertEqual(m.layers, ["slow", "fast", "slow", "fast"])
        self.assertIn("awaiting", kinds(s))
        resume = next(e for e in s.log if e["kind"] == "resume")
        self.assertGreater(resume["t"], 1150)   # not before go
        said = m.requests[2][-2]["content"]
        self.assertTrue(said.startswith('你原本要做的下一步，没有执行：{"do": "click", "target": "B"}\n'
                                        "用户自己操作了一段：单击“C”，打字×2。"))
        self.assertIn("用户自己操作过", m.requests[2][-1]["content"])

    def test_taken_over_again_right_after_go(self):
        """The later act counts: what they do right after saying go on, before it is heeded, takes the computer back."""
        for again in (lambda s: s.grab("打字"), lambda s: s.compose(True)):
            m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.4), (slow(click("C")), 0), ('{"do":"done"}', 0))
            ex, seen = UserEx(), []

            def touch():
                s.grab("单击“C”")
                ex.extra = "，C 改了"
            s = Session("做事", ex, m, idle_s=0.05)
            self.assertEqual(drive(s, (0.45, touch), (1.2, lambda: (s.go_on(), again(s))), (2.2, lambda: seen.extend(ex.done)), (2.2, s.go_on)), "done")
            self.assertEqual((seen, ex.done), (["A"], ["A", "C"]))

    def test_taken_over_again_right_after_words(self):
        # What they changed waits for leave; a draft, with nothing changed, only for its end.
        for again, let_go in ((lambda: s.grab("打字"), lambda: s.go_on()),
                              (lambda: (s.compose(True), setattr(ex, "extra", "")), lambda: s.compose(False))):
            m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.4), (slow(click("C")), 0), ('{"do":"done"}', 0))
            ex, seen = UserEx(), []

            def touch():
                s.grab("单击“C”")
                ex.extra = "，C 改了"
            s = Session("做事", ex, m, idle_s=0.05)
            self.assertEqual(drive(s, (0.45, touch), (1.2, lambda: (s.say("改点 C"), again())), (2.2, lambda: seen.extend(ex.done)), (2.2, let_go)), "done")
            self.assertEqual((seen, ex.done), (["A"], ["A", "C"]))
            self.assertEqual(kinds(s).count("resume"), 1)
            self.assertIn("改点 C", str(m.requests[2]))

    def test_taken_over_again_while_it_looks(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.4), (slow(click("C")), 0), ('{"do":"done"}', 0))
        ex, seen = SlowEx(), []

        def touch():
            ex.delay = 0.3
            s.grab("单击“C”")
        s = Session("做事", ex, m, idle_s=0.05)
        # Looks from about 1.25 to 1.55 s, and sees what it knew.
        self.assertEqual(drive(s, (0.45, touch), (0.5, lambda: setattr(ex, "extra", "，C 改了")), (1.2, lambda: setattr(ex, "extra", "")), (1.2, s.go_on),
                               (1.4, lambda: (s.grab("打字"), setattr(ex, "extra", "，D 改了"))), (2.8, lambda: seen.extend(ex.done)), (2.8, s.go_on)), "done")
        self.assertEqual((seen, ex.done), (["A"], ["A", "C"]))
        self.assertEqual(kinds(s).count("resume"), 1)   # it is not shown as working in between
        self.assertIn("用户自己操作了一段：单击“C”，打字。", m.requests[2][-2]["content"])

    def test_a_touch_while_it_looks_after_an_accidental_one(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.4), ('{"do":"done"}', 0))
        ex = SlowEx()
        s = Session("做事", ex, m, idle_s=0.05)
        # The first look is from about 0.85 to 1.15 s.
        self.assertEqual(drive(s, (0.45, lambda: (setattr(ex, "delay", 0.3), s.grab(None))), (1.0, lambda: s.grab(None))), "done")
        self.assertEqual(ex.done, ["A", "B"])
        self.assertGreater(next(e["t"] for e in s.log if e["kind"] == "act" and e["act"] == click("B")), 1350)

    def test_double_esc_stops(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.4))
        ex = FakeEx()
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(drive(s, (0.45, lambda: s.grab("按 esc")), (0.5, s.stop)), "stopped")
        self.assertEqual(ex.done, ["A"])

    def test_touch_while_resting_is_the_users_own(self):
        m = Model((slow(None, mark={"target": "A", "text": "是这个吗？"}), 0),)
        s = Session("做事", FakeEx(), m, idle_s=0.3)
        self.assertEqual(drive(s, (0.1, lambda: s.grab("单击“A”"))), "waiting")
        self.assertNotIn("grab", kinds(s))

    def test_action_cut_short_is_not_a_failure(self):
        class HaltEx(FakeEx):
            async def act(self, a, words):
                if a["target"] == "B" and not self.cut:
                    self.cut = True
                    s.grab(None)
                    return False, "用户开始自己操作，这一步没有执行", False
                return await super().act(a, words)
        ex = HaltEx()
        ex.cut = False
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0), (json.dumps(click("B")), 0), ('{"do":"done"}', 0))
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(drive(s), "done")
        self.assertEqual(ex.done, ["A", "B"])
        self.assertEqual(m.layers, ["slow", "fast", "fast", "fast"])

    def test_touch_summary(self):
        from core import touch_summary, TOUCH_CHARS
        self.assertEqual(touch_summary([]), "")
        self.assertEqual(touch_summary(["打字", "打字", "按 enter", "打字"]), "：打字×2，按 enter，打字")
        many = [f"单击“格{i}”" for i in range(TOUCH_CHARS)]
        self.assertEqual(touch_summary(many), f"（{len(many)} 下键鼠操作，太多不列）")


class AwayEx(UserEx):
    """The user may be in another window (gone). "read" needs no window."""
    free_verbs, gone = {"read"}, False

    async def away(self):
        return self.gone


class LeftTest(unittest.TestCase):
    """The user went to another window: it is not taken from them. A fast call runs from about 0.32 s to 0.72 s."""
    A, B = (slow(click("A")), 0), (json.dumps(click("B")), 0.4)
    END = ('{"do":"done"}', 0)

    setUp, tearDown = TakeoverTest.setUp, TakeoverTest.tearDown

    def go(self, *script, timed=(), **kw):
        """Leaves at 0.45 s; timed: (seconds, fn(session))."""
        self.ex, self.m, self.seen = AwayEx(), Model(*script), []
        s = self.s = Session("做事", self.ex, self.m, idle_s=0.05, **kw)

        def leave():
            self.ex.gone = True
            s.grab(None)
        return drive(s, (0.45, leave), *[(at, lambda fn=fn: fn(s)) for at, fn in timed])

    def back(self, s):
        self.seen, self.ex.gone = list(self.ex.done), False

    def at(self, kind):
        return next((e["t"] for e in self.s.log if e["kind"] == kind and e.get("act") != click("A")), None)

    def test_it_waits_until_the_user_gives_leave(self):
        self.assertEqual(self.go(self.A, self.B, self.END, timed=[(1.5, lambda s: (self.seen.extend(self.ex.done), s.go_on()))]), "done")
        self.assertEqual((self.seen, self.ex.done), (["A"], ["A", "B"]))
        self.assertEqual(self.m.layers, ["slow", "fast", "fast"])   # the step it stopped at is done, with no call repeated
        self.assertGreater(self.at("act"), 1450)
        self.assertLess(self.at("away"), 1000)

    def test_it_goes_on_once_they_are_back(self):
        self.assertEqual(self.go(self.A, self.B, self.END, timed=[(1.5, self.back)]), "done")
        self.assertEqual((self.seen, self.ex.done, self.m.layers), (["A"], ["A", "B"], ["slow", "fast", "fast"]))

    def test_what_they_do_there_is_no_takeover(self):
        busy = [(0.6+0.1*i, lambda s: s.grab(None, elsewhere=True)) for i in range(8)]
        self.assertEqual(self.go(self.A, (json.dumps(dict(do="read", path="x")), 0.4), self.B, self.END, timed=[*busy, (2.2, self.back)]), "done")
        self.assertEqual((self.seen, self.ex.done), (["A", "read"], ["A", "read", "B"]))   # what needs no window went on
        self.assertEqual(kinds(self.s).count("grab"), 1)
        self.assertLess(self.at("act"), 1200)

    def test_back_at_work_in_the_window_is_a_takeover(self):
        def edits(s):
            self.back(s)
            self.ex.extra = "，C 改了"
            s.grab("单击“C”")
        self.assertEqual(self.go(self.A, self.B, (slow(click("D")), 0), self.END, timed=[(1.3, edits), (2.2, lambda s: s.go_on())]), "done")
        self.assertEqual(self.ex.done, ["A", "D"])
        self.assertIn("awaiting", kinds(self.s))
        self.assertIn("用户自己操作了一段：单击“C”", self.m.requests[2][-2]["content"])

    def test_changed_before_they_left(self):
        def edits(s):
            self.ex.extra = "，C 改了"
        busy = [(0.8+0.1*i, lambda s: s.grab(None, elsewhere=True)) for i in range(4)]
        self.assertEqual(self.go(self.A, self.B, (slow(click("D")), 0), self.END, timed=[(0.4, edits), *busy, (1.6, lambda s: s.go_on())]), "done")
        self.assertEqual(self.ex.done, ["A", "D"])
        self.assertEqual(kinds(self.s).count("awaiting"), 1)

    def test_words_give_leave(self):
        self.assertEqual(self.go(self.A, self.B, (slow(click("B")), 0), self.END, timed=[(1.3, lambda s: s.say("用吧"))]), "done")
        self.assertEqual(self.ex.done, ["A", "B"])
        self.assertTrue(self.ex.gone)

    def test_words_not_meant_for_it_do_not(self):
        self.go(self.A, self.B, ('{"ignored":true}', 0), (json.dumps(click("B")), 0), self.END, listen=True,
                timed=[(1.3, lambda s: s.say("晚上吃什么", voice=True)), (2.6, self.back)])
        self.assertEqual((self.seen, self.ex.done), (["A"], ["A", "B"]))
        self.assertEqual(kinds(self.s).count("away"), 2)

    def test_leave_holds_for_one_step(self):
        """Gone again after it: asked again."""
        self.go(self.A, self.B, (json.dumps(click("C")), 0.4), self.END,
                timed=[(1.3, lambda s: s.go_on()), (1.9, lambda s: s.grab(None)), (3.2, self.back)])
        self.assertEqual((self.seen, self.ex.done), (["A", "B"], ["A", "B", "C"]))

    def test_it_can_be_stopped_there(self):
        self.assertEqual(self.go(self.A, self.B, timed=[(1.3, lambda s: s.stop())]), "stopped")
        self.assertEqual(self.ex.done, ["A"])

    def test_after_a_wait(self):
        """Only who used the computer lately is waited for: a user who left it to the assistant would be waited for in vain."""
        for lately in (True, False):
            class Ex(WaitEx):
                free_verbs, gone = set(), True

                async def away(self):
                    return self.gone
            ex = Ex(waits=0.3)
            s = Session("下棋", ex, Model((slow(Watching.WAIT), 0), (slow(click("A")), 0), self.END), idle_s=0.01)
            seen = []
            drive(s, *([(0.1, lambda: s.grab(None, elsewhere=True)), (1.5, lambda: (seen.extend(ex.done), setattr(ex, "gone", False)))] if lately else []))
            self.assertEqual((seen, ex.done, "away" in kinds(s)), ([], ["A"], lately))


class VoiceTest(unittest.TestCase):
    """The open microphone: speech that came to nothing, and words not meant for the assistant."""

    def go(self, m, *timed, ex=None, idle_s=0.05, **kw):
        ex = ex or FakeEx()
        s = Session("做事", ex, m, idle_s=idle_s, listen=True, **kw)

        async def main():
            for at, what in timed:
                asyncio.get_running_loop().call_later(at, what, s)
            return await asyncio.wait_for(s.run(), 8)
        return s, ex, asyncio.run(main())

    def test_noise_during_a_call_goes_on_with_the_reply_it_held(self):
        m = Model((slow(click("A")), 0.3), ('{"do":"done"}', 0))
        s, ex, status = self.go(m, (0.1, Session.hear), (0.6, Session.misheard))
        self.assertEqual((status, ex.done, m.layers), ("done", ["A"], ["slow", "fast"]))   # no call more than without
        self.assertIn("kept", kinds(s))
        said = [x["content"] for x in s.trunk]
        self.assertLess(next(i for i, t in enumerate(said) if "还没听清" in t), said.index("（没有听清内容）"))

    def test_noise_shorter_than_the_call_changes_nothing(self):
        m = Model((slow(click("A")), 0.5), ('{"do":"done"}', 0))
        s, ex, status = self.go(m, (0.1, Session.hear), (0.2, Session.misheard))
        self.assertEqual((status, ex.done, m.layers), ("done", ["A"], ["slow", "fast"]))

    def test_noise_as_an_action_was_about_to_start(self):
        class SlowMarkEx(FakeEx):
            async def mark(self, m):
                await asyncio.sleep(0.2)
        m = Model((slow(click("A"), mark={"target": "A", "text": "先点 A"}), 0), ('{"do":"done"}', 0))
        s, ex, status = self.go(m, (0.1, Session.hear), (0.5, Session.misheard), ex=SlowMarkEx())
        self.assertEqual((status, ex.done, m.layers), ("done", ["A"], ["slow", "fast"]))

    def test_view_that_moved_during_the_noise_is_looked_at_again(self):
        ex = FakeEx()
        m = Model((slow(click("A")), 0.2), (slow(click("B")), 0), ('{"do":"done"}', 0))
        s, ex, status = self.go(m, (0.1, Session.hear), (0.4, lambda s: ex.done.append("别处")), (0.5, Session.misheard), ex=ex)
        self.assertEqual((status, ex.done), ("done", ["别处", "B"]))
        self.assertIn("用户说话期间你给出的回复，没有执行", m.requests[1][-2]["content"])

    def test_noise_while_resting_does_not_start_anything(self):
        m = Model((slow(None, mark={"target": "A", "text": "哪个？"}), 0))
        s, _, status = self.go(m, (0.1, Session.hear), (0.6, Session.misheard), idle_s=0.3)
        self.assertEqual((status, m.layers), ("waiting", ["slow"]))

    def test_stop_in_the_middle_of_a_sentence(self):
        m = Model((slow(click("A")), 0.2))
        _, ex, status = self.go(m, (0.1, Session.hear), (0.5, Session.stop))
        self.assertEqual((status, ex.done), ("stopped", []))

    def test_words_after_a_held_reply_drop_it(self):
        m = Model((slow(click("A")), 0.2), (slow(click("B")), 0), ('{"do":"done"}', 0))
        s, ex, status = self.go(m, (0.1, Session.hear), (0.5, lambda s: s.say("点 B", voice=True)))
        self.assertEqual((status, ex.done), ("done", ["B"]))
        self.assertIn("用户插话（语音）：「点 B」", m.requests[1][-2]["content"])

    def test_ignored_words_keep_plan_counts_and_scope(self):
        m = Model((slow(click("A"), plan=("一", "二")), 0), (json.dumps(click("B")), 0.5),
                  (json.dumps({"ignored": True, "act": click("B")}), 0), ('{"do":"done"}', 0))
        s, ex, status = self.go(m, (0.5, lambda s: s.say("晚饭吃什么", voice=True)))
        self.assertEqual((status, ex.done), ("done", ["A", "B"]))
        self.assertEqual(m.layers, ["slow", "fast", "slow", "fast"])
        self.assertEqual((s.plan, s.actions, s.words), (2, 2, ["做事"]))
        self.assertIn("ignored", kinds(s))

    def test_typed_words_cannot_be_ignored(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0.5),
                  (json.dumps({"ignored": True, "act": click("B")}), 0), (slow(click("C")), 0), ('{"do":"done"}', 0))
        s, ex, status = self.go(m, (0.5, lambda s: s.say("改成 C")))
        self.assertEqual((status, ex.done), ("done", ["A", "C"]))
        self.assertNotIn("ignored", kinds(s))

    def test_noise_does_not_answer_a_question(self):
        m = Model((slow(click("T")), 0), (slow(None, mark={"target": "T", "text": "可以吗？"}), 0),
                  (json.dumps({"ignored": True, "act": click("T")}), 0))
        s, ex, status = self.go(m, (0.6, lambda s: s.say("嗯嗯", voice=True)), ex=FakeEx(block={"T"}), idle_s=0.6)
        self.assertEqual((status, ex.done, s.stuck), ("waiting", [], True))
        self.assertEqual(len(m.layers), 3)

    def test_noise_does_not_undo_a_refusal(self):
        m = Model((slow(click("T")), 0), (slow(click("A")), 0.5), (json.dumps({"ignored": True, "act": click("U")}), 0),
                  (slow(None, mark={"text": "接下来怎么办？"}), 0))
        s, ex, status = self.go(m, (0.6, lambda s: s.say("嗯嗯", voice=True)), ex=FakeEx(deny={"T", "U"}))
        self.assertEqual((status, ex.done, s.stuck), ("waiting", [], True))

    def test_words_before_there_is_a_plan_leave_the_plan_to_be_made(self):
        m = Model((slow(click("A")), 0.5), (json.dumps({"ignored": True, "act": None}), 0), (slow(click("A")), 0),
                  ('{"do":"done"}', 0))
        s, ex, status = self.go(m, (0.1, lambda s: s.say("喂，你好", voice=True)), voice=True)
        self.assertEqual((status, ex.done, m.layers), ("done", ["A"], ["slow", "slow", "slow", "fast"]))
        self.assertIn("任务开始", m.requests[2][-1]["content"])
        self.assertIn("用户（语音）：「做事」", m.requests[0][1]["content"])

    def test_words_that_were_no_request_start_no_task(self):
        for voice in (True, False):
            m = Model((json.dumps({"ignored": True, "act": None}), 0), (slow(click("A")), 0), ('{"do":"done"}', 0))
            s, ex, status = self.go(m, voice=voice)
            self.assertEqual((status, ex.done), ("ignored", []) if voice else ("done", ["A"]))

    def test_noise_does_not_end_a_wait(self):
        class WaitEx(FakeEx):
            async def wait_until(self, a, interrupted):
                for _ in range(8):
                    if why := interrupted():
                        return True, why, "stopped"
                    await asyncio.sleep(0.1)
                return True, "变了", "met"
        m = Model((slow({"do": "wait", "until": "change"}), 0), (slow({"do": "done"}), 0))
        s, _, status = self.go(m, (0.2, Session.hear), (0.5, Session.misheard), ex=WaitEx())
        self.assertEqual(status, "done")
        self.assertEqual([e["end"] for e in s.log if e["kind"] == "watched"], ["met"])


class Patient(unittest.TestCase):
    """A real user at the other end: failed calls, questions, limits, drafts and the conversation so far."""

    def setUp(self):
        self.was, core.RETRY_S = core.RETRY_S, (0.05, 0.05)

    def tearDown(self):
        core.RETRY_S = self.was

    def model(self, *script):
        """Replies in order; one that starts with http- or network is a call that failed."""
        script, asked = list(script), []

        async def call(messages, think, sink=None):
            asked.append(messages)
            raw = script.pop(0)
            await asyncio.sleep(0.01)
            return dict(raw="", finish=raw) if raw.startswith(("http-", "network")) else dict(raw=raw)
        call.asked = asked
        return call

    def go(self, session, *timed, limit=20):
        async def main():
            for at, what in timed:
                asyncio.get_running_loop().call_later(at, what)
            return await asyncio.wait_for(session.run(), limit)
        return asyncio.run(main())

    def test_a_failed_call_is_made_again_and_costs_nothing(self):
        ex = FakeEx()
        m = self.model("network:ReadTimeout", "http-503", slow(click("A")), '{"do":"done"}')
        s = Session("做事", ex, m, idle_s=0.05)
        self.assertEqual(self.go(s), "done")
        self.assertEqual((ex.done, s.calls, kinds(s).count("failed"), s.invalid), (["A"], 2, 2, 0))
        self.assertEqual(m.asked[0], m.asked[2])   # the same request

    def test_a_plan_left_without_an_action_or_a_word_is_asked_about_once(self):
        ex = FakeEx()
        m = self.model(slow(), slow(click("A")), slow(), '{"do":"done"}')
        s = Session("做事", ex, m, idle_s=0.05, patient=True)
        self.assertEqual(self.go(s), "done")
        self.assertEqual(ex.done, ["A"])
        self.assertIn("没写动作，也没对用户说话", m.asked[1][-1]["content"])
        for replies, calls in (([slow(), slow()], 2), ([slow(None, dict(text="你说好了我再继续"))], 1)):
            m = self.model(*replies)
            s = Session("做事", FakeEx(), m, idle_s=0.05, patient=True)
            self.go(s, (0.5, s.stop))
            self.assertEqual(([e["status"] for e in s.log if e["kind"] == "idle"], len(m.asked)), (["waiting"], calls))

    def test_error_waits_for_retry(self):
        ex = FakeEx()
        m = self.model(*["network:ConnectError"]*3, slow(click("A")), '{"do":"done"}')
        s = Session("做事", ex, m, idle_s=0.05, patient=True)
        s.retry()   # too early: nothing to retry
        self.assertEqual(self.go(s, (1.5, s.retry)), "done")
        self.assertEqual(ex.done, ["A"])
        idle = next(e for e in s.log if e["kind"] == "idle")
        self.assertEqual((idle["status"], idle["why"]), ("error", "network:ConnectError"))
        self.assertGreater(next(e["t"] for e in s.log if e["kind"] == "retry"), 1400)

    def busy(self, after):
        """Too many requests, once; the service says how long to wait."""
        m, first = self.model(slow(click("A")), '{"do":"done"}'), [dict(raw="", finish="http-429", after=after)]

        async def call(messages, think, sink=None):
            return first.pop() if first else await m(messages, think, sink)
        return call

    def test_waits_as_long_as_the_service_asks(self):
        ex = FakeEx()
        s = Session("做事", ex, self.busy(0.6), idle_s=0.05, patient=True)
        self.assertEqual(self.go(s), "done")
        failed = next(e for e in s.log if e["kind"] == "failed")
        self.assertEqual((ex.done, failed["after"]), (["A"], 0.6))
        self.assertGreater([e["t"] for e in s.log if e["kind"] == "call"][1]-failed["t"], 550)

    def test_too_long_a_wait_is_told_at_once(self):
        ex = FakeEx()
        s = Session("做事", ex, self.busy(core.MAX_AFTER_S+1), idle_s=0.05, patient=True)
        self.assertEqual(self.go(s, (0.5, s.retry)), "done")
        idle = next(e for e in s.log if e["kind"] == "idle")
        self.assertEqual((idle["status"], idle["why"], idle["after"]), ("error", "http-429", core.MAX_AFTER_S+1))
        self.assertLess(idle["t"], 300)

    def test_refused_is_told_at_once_and_words_go_on(self):
        ex = FakeEx()
        s = Session("做事", ex, self.model("http-402", slow(click("B")), '{"do":"done"}'), idle_s=0.05, patient=True)
        self.assertEqual(self.go(s, (0.5, lambda: s.say("改点 B"))), "done")
        self.assertEqual((ex.done, kinds(s).count("failed")), (["B"], 1))

    def test_noise_during_an_error_keeps_the_error(self):
        ex = FakeEx()
        s = Session("做事", ex, self.model("http-401", slow(click("A")), '{"do":"done"}'), idle_s=0.05, patient=True, listen=True)
        self.assertEqual(self.go(s, (0.3, s.hear), (0.5, s.misheard), (0.9, s.retry)), "done")
        self.assertEqual(ex.done, ["A"])

    def test_error_ends_an_experiment(self):
        s = Session("做事", FakeEx(), self.model("http-401"), idle_s=0.05)
        self.assertEqual(self.go(s), "error")

    def test_stop_ends_an_error(self):
        s = Session("做事", FakeEx(), self.model("http-401"), patient=True)
        self.assertEqual(self.go(s, (0.4, s.stop)), "stopped")

    def test_unusable_replies_become_an_error(self):
        ex = FakeEx()
        s = Session("做事", ex, self.model("?", "?", "?", slow(click("A")), '{"do":"done"}'), idle_s=0.05, patient=True)
        self.assertEqual(self.go(s, (0.8, s.retry)), "done")
        self.assertEqual(next(e for e in s.log if e["kind"] == "idle")["why"], "invalid")

    def test_question_waits_and_answer_ends(self):
        ex = FakeEx()
        m = self.model(slow(None, dict(text="红色还是蓝色？")), slow(click("红")), '{"do":"done"}')
        s = Session("上色", ex, m, idle_s=0.05, patient=True)
        self.assertEqual(self.go(s, (1.0, lambda: s.say("红色"))), "done")
        self.assertEqual(ex.done, ["红"])
        s = Session("3 加 5 是几", FakeEx(), self.model(slow(None, dict(text="8"), plan=())), idle_s=0.05, patient=True)
        self.assertEqual(self.go(s), "done")

    def test_limit_asks(self):
        ex = FakeEx()
        m = self.model(slow(click("A")), json.dumps(click("B")), slow(None, dict(text="做了两步，继续吗？")), slow(click("C")),
                       '{"do":"done"}')
        s = Session("做事", ex, m, idle_s=0.05, patient=True)
        s.max_actions = 2
        self.assertEqual(self.go(s, (3.5, lambda: s.say("继续"))), "done")
        self.assertEqual(ex.done, ["A", "B", "C"])
        self.assertIn("limit", kinds(s))

    def test_draft_holds_the_task_until_the_box_is_cleared(self):
        ex = FakeEx()
        m = self.model(slow(click("A")), json.dumps(click("B")), '{"do":"done"}')
        s = Session("做事", ex, m, idle_s=0.05, patient=True)
        self.assertEqual(self.go(s, (0.0, lambda: s.compose(True)), (2.5, lambda: s.compose(False))), "done")
        self.assertEqual(ex.done, ["A", "B"])
        self.assertGreater(next(e["t"] for e in s.log if e["kind"] == "act"), 2500)

    def test_draft_begun_while_asked_still_holds(self):
        ex = FakeEx()
        m = self.model("http-401", slow(click("A")), '{"do":"done"}')
        s = Session("做事", ex, m, idle_s=0.05, patient=True)
        self.assertEqual(self.go(s, (0.3, lambda: s.compose(True)), (0.5, s.retry), (1.5, s.go_on)), "done")
        self.assertGreater(next(e["t"] for e in s.log if e["kind"] == "act"), 1450)

    def test_a_task_begins_with_the_time(self):
        with mock.patch.object(core, "clock", lambda: "现在是 2026-12-24 周四 20:16。"):
            for more in ({}, dict(opening="子 Agent a1 做完了")):
                s = Session("填今天的日期", FakeEx(), self.model(slow(None, plan=())), idle_s=0.05, patient=True, **more)
                self.go(s)
                self.assertTrue(s.trunk[1]["content"].startswith("现在是 2026-12-24 周四 20:16。\n"))
                self.assertNotIn("现在是", s.trunk[0]["content"])   # there it would cost the cache of every task

    def test_the_time_as_told(self):
        self.assertRegex(core.clock(), r"^现在是 \d{4}-\d\d-\d\d 周[一二三四五六日] \d\d:\d\d。$")

    def test_past_comes_before_the_goal(self):
        s = Session("改成蓝色", FakeEx(), self.model(slow(None, plan=())), idle_s=0.05, patient=True,
                    past=["用户：把标题改成红色", "助手：改好了"])
        self.go(s)
        first = s.trunk[1]["content"]
        self.assertLess(first.index("把标题改成红色"), first.index("用户：「改成蓝色」"))
        long = core.past_text([f"{i}" + "字"*999 for i in range(20)])
        self.assertTrue("（更早的省略）" in long and "19字" in long and "0字字" not in long.split("19字")[0][:30])
        self.assertLess(len(long), core.PAST_CHARS+200)
        self.assertEqual(core.past_text([]), "")


class PermissionPromptTest(unittest.TestCase):
    """Windows asks the user for permission, see Session.cover()."""

    def play(self, model, *timed, ex=None):
        async def go():
            self.ex = ex or FakeEx()
            s = self.s = Session("做事", self.ex, model, idle_s=0.2)
            loop = asyncio.get_running_loop()
            for at, do, *a in timed:
                loop.call_later(at, getattr(s, do), *a)
            return await s.run()
        return asyncio.run(go())

    def test_nothing_is_done_while_it_is_there(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 0), ('{"do":"done"}', 0))
        self.play(m, (0.1, "cover", True), (1.5, "cover", False))
        self.assertEqual(self.ex.done, ["A", "B"])
        at = {e["kind"]: e["t"] for e in self.s.log if e["kind"] in ("uncovered",)}
        self.assertGreaterEqual([e["t"] for e in self.s.log if e["kind"] == "call"][1], at["uncovered"])
        self.assertEqual(m.layers[1], "slow")
        self.assertIn("可能是这一步引起的：" + json.dumps(click("A"), ensure_ascii=False), str(m.requests[1]))

    def test_an_answer_that_came_meanwhile_is_not_done(self):
        m = Model((slow(click("A")), 0), (json.dumps(click("B")), 1), (slow(click("C")), 0), ('{"do":"done"}', 0))
        self.play(m, (0.8, "cover", True), (2.2, "cover", False))
        self.assertEqual(self.ex.done, ["A", "C"])
        self.assertIn("你刚才的回复没有执行", str(m.requests[2]))

    def test_a_step_it_kept_from_being_done_is_no_failure(self):
        class Ex(FakeEx):
            async def act(ex, a, words):
                self.s.cover(True)
                asyncio.get_running_loop().call_later(0.5, self.s.cover, False)
                return False, "没能把这个窗口切到前面，未执行", False
        m = Model((slow(click("A")), 0), ('{"do":"done"}', 0), ('{"do":"done"}', 0), ('{"do":"done"}', 0))
        self.play(m, (2.5, "stop"), ex=Ex())
        self.assertEqual((self.s.fails, self.s.tries), (0, []))

    def test_the_users_own_is_not_blamed_on_the_task(self):
        m = Model((slow(click("A")), 0), ('{"do":"wait","s":1}', 0), (slow(click("B")), 0), ('{"do":"done"}', 0))
        self.play(m, (0.7, "grab", "单击", True), (0.9, "cover", True), (1.4, "cover", False), (1.5, "go_on"), (5, "stop"))
        self.assertIsNone(next(e for e in self.s.log if e["kind"] == "covered")["act"])

    def test_it_can_be_stopped(self):
        self.assertEqual(self.play(Model((slow(click("A")), 0)), (0.1, "cover", True), (0.6, "stop")), "stopped")


if __name__ == "__main__":
    unittest.main()
