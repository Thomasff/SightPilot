"""What whole sessions do, for the C# core to be checked against (app/src/AgentTests): given the same replies of the model,
the same stand-in desktop and the same user, what goes to the model, the log and the actions are to be the same. Made-up
input only; run it again whenever core.py changes.
python golden_session.py [seed] [folder] [count]

A scenario is plain data. Nothing in it is tied to the clock: what the user does happens at a point the session itself comes
to, such as while the 3rd action is done ("begin", "end"), after the 7th entry of the log ("on"), or whenever nothing goes on
any more until somebody does something ("later"). It is made up while a session runs, so that replies and events fit what is
going on, then played again with other pauses. One that does not come out the same each time is dropped."""
import asyncio
import base64
import collections
import copy
import hashlib
import heapq
import json
import random
import re
import selectors
import sys
import time
import types
from pathlib import Path
from unittest import mock

import core

OUT = Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
BYTES = 2_900_000   # at most, for the one kept in the repo
CAN = dict(batch=["batch_verbs"], lists=["begin", "finish"], intruder=["intruder"], waits=["wait_until", "drifted"], run=["run", "long_verbs"],
           free=["free_verbs"], agents=["agent"], awaited=["awaited"], at_work=["at_work"], mail=["mail", "mail_since", "mail_urgent"], news=["news"],
           going=["under_way"], pictures=["picture"], fold=["fold"], motion=["motion"], changes=["changes"], away=["away"], resume=["resume"],
           named=["named"], where=["where"], told=["recalled", "guided"], review=["review_doc", "remember"])
REVIEW = "【复盘】有什么值得记住的？"
STOP = [dict(do="stop")]


class Nothing(selectors.SelectSelector):
    """No sockets, so nothing to wait for."""

    def select(self, timeout=None):
        return []


class Clock(asyncio.SelectorEventLoop):
    """Its time jumps to the next timer whenever there is nothing to do, and every pause lasts one to four times as long
    as asked for: an answer that depends on how long things take does not come out the same twice."""

    def __init__(self, seed):
        super().__init__(Nothing())
        self.now, self.r = 100000.0, random.Random(seed)
        self._clock_resolution = 1e-9   # that of Windows has every pause below 16 ms over at once

    def _make_self_pipe(self):
        """No other thread wakes it. After some ten thousand of them Windows gets stuck on the sockets this takes."""

    def _close_self_pipe(self):
        pass

    def time(self):
        return self.now

    def call_at(self, when, callback, *args, context=None):
        return super().call_at(self.now+(when-self.now)*self.r.uniform(1, 4), callback, *args, context=context)

    def _run_once(self):
        self.now += 1e-6
        if not self._ready and self._scheduled:
            self.now = max(self.now, self._scheduled[0]._when)
        super()._run_once()


class Broken(Exception):
    """A model that raises, as only the calls in the background may."""


def dumps(o):
    return json.dumps(o, ensure_ascii=False)


def timeless(text):
    """Without what is time in it."""
    text = re.sub(r"现在是 \d{4}-\d\d-\d\d 周. \d\d:\d\d。", "现在是 T。", text)
    return re.sub(r"等了 \d+\.\d 秒", "等了 T 秒", text)


class Stand:
    """The model, the desktop and the user of one scenario. make: makes up what is not written in it yet."""

    def __init__(self, sc, make=None, seed=0):
        self.sc, self.make, self.r, self.s = sc, make, random.Random(seed), None
        self.span = self.r.choice(((1, 4), (1, 1), (4, 4)))
        self.taken = collections.Counter()
        self.log, self.did, self.main, self.sums, self.reviews, self.last = [], [], [], [], [], []
        self.v = self.ended = self.freed = self.stir = 0
        self.gate = asyncio.Event()
        # The desktop: the views to come (the last one stays), and what goes with the next result.
        self.views, self.window = list(sc["views"]), ""
        self.pictures, self.moved, self.changed, self.news, self.intruder = [], [], "", "", None
        self.gone, self.going, self.drift = False, sc.get("going", ""), False
        self.box, self.since, self.urgent, self.ident, self.busy = [], None, False, None, False

    def take(self, kind, *what):
        n = self.taken[kind]
        self.taken[kind] += 1
        if self.make:
            self.sc[kind].append(getattr(self.make, kind)(self, *what))
        return self.sc[kind][n] if n < len(self.sc[kind]) else {}

    async def turns(self):
        """Lets the others go on: something that takes a moment, but no time."""
        for _ in range(self.r.randint(*self.span)):
            await asyncio.sleep(0)

    # ---------- the user ----------

    def hook(self, kind, entry):
        self.stir += 1
        if kind == "call":
            self.v = entry["v"]
        entry = {k: v for k, v in entry.items() if k not in ("t", "ms")}
        if kind != "review" and entry.get("raw"):
            entry["raw"] = entry["raw"][-20:]   # it is in the scenario already
        self.log.append(json.loads(timeless(dumps(entry))))
        n = len(self.log)-1
        if self.make and (ops := self.make.on(self, kind)):
            self.sc["on"].append([n, ops])
        for at, ops in self.sc["on"]:
            if at == n:
                if self.r.random() < 0.4:
                    asyncio.get_running_loop().call_soon(self.do, ops)
                else:
                    asyncio.ensure_future(self.soon(ops))

    async def soon(self, ops):
        await self.turns()
        self.do(ops)

    def do(self, ops):
        for o in ops or ():
            if self.s.status is None:
                self.op(o)

    def op(self, o):
        s, do = self.s, o["do"]
        if do == "say":
            s.say(o["text"], voice=o.get("voice", False))
        elif do == "hear":
            s.hear()
        elif do == "misheard":
            s.misheard()
        elif do == "grab":
            s.grab(o.get("what"), elsewhere=o.get("elsewhere", False))
        elif do == "compose":
            s.compose(o["on"])
        elif do == "go_on":
            s.go_on()
        elif do == "cover":
            s.cover(o["on"])
        elif do == "accept":
            s.accept(o["yes"])
        elif do == "retry":
            s.retry()
        elif do == "stop":
            s.stop(o.get("status", "stopped"))
        elif do == "gone":
            self.gone = o["on"]
        elif do == "view":
            self.views = list(o["views"])
        elif do == "post":
            self.box.append(o["text"])
            self.since, self.urgent = self.since or asyncio.get_running_loop().time(), o.get("urgent", True)
            s.nudge()
        elif do == "free":
            self.freed += 1

    async def user(self):
        """Does the next thing whenever nothing goes on any more."""
        seen, still = -1, 0
        while True:
            await asyncio.sleep(0.03)
            if self.stir != seen:
                seen, still = self.stir, 0
                continue
            still += 1
            if still == 3:
                self.stir += 1
                self.do(self.take("later") or STOP)

    # ---------- the model ----------

    def request(self, messages, think):
        """How many messages it shares with the last one of the main loop, and the rest."""
        texts = [timeless(dumps(m)) for m in messages]
        for i in (0, -1):   # the long ones that never change
            if messages[i]["role"] == "system" or messages[i]["content"] == core.SUMMARY_TAIL:
                texts[i] = dumps(hashlib.sha256(messages[i]["content"].encode("utf8")).hexdigest()[:12])
        n = 0
        while n < min(len(texts), len(self.last)) and texts[n] == self.last[n]:
            n += 1
        return texts, [think, n, [json.loads(t) for t in texts[n:]]]

    async def model(self, messages, think, sink=None):
        self.stir += 1
        last = messages[-1]["content"]
        texts, asked = self.request(messages, think)
        if last in (core.SUMMARY_TAIL, REVIEW):
            return await self.aside("sums" if last == core.SUMMARY_TAIL else "reviews", asked)
        self.main.append(asked)
        self.last = texts
        got = self.take("calls", "slow" if last.startswith("【慢层】") else "fast")
        raw = got.get("raw", '{"do":"done"}')
        if sink is not None and raw:
            sink.append(raw[:3])
            sink.append(raw[3:got.get("shown", 3)])
        await self.turns()   # or the session is not listening yet
        self.do(got.get("begin"))
        await self.turns()
        freed = self.freed
        while got.get("hold") and self.freed == freed and not self.cut():
            await asyncio.sleep(0.001)
        await self.current()
        self.ended += 1
        self.gate.set()
        self.gate.clear()
        await self.turns()
        await self.current()
        self.do(got.get("end"))   # too late to abandon the call
        self.stir += 1
        return {k: got[k] for k in ("raw", "finish", "usage", "after") if k in got} if got else dict(raw=raw)

    def cut(self):
        """Whether the user spoke or stopped it meanwhile."""
        return self.s.version != self.v or self.s.wake.is_set()

    async def current(self):
        """Goes on only if the call is not going to be abandoned."""
        if self.cut():
            await asyncio.Event().wait()

    async def aside(self, kind, asked):
        getattr(self, kind).append(asked)
        end, got = self.ended, self.take(kind)
        while self.ended < end+got.get("wait", 0):
            await self.gate.wait()
        if got.get("raise"):
            raise Broken
        return {k: got[k] for k in ("raw", "finish", "usage") if k in got}

    # ---------- the desktop ----------

    def show(self, got):
        """What an action or a wait did to the screen."""
        if got.get("views"):
            self.views = list(got["views"])
        self.pictures += got.get("pictures", [])
        self.moved += got.get("moved", [])
        self.changed, self.intruder, self.drift = got.get("changed", ""), got.get("intruder"), got.get("drift", False)
        self.news += got.get("news", "")
        self.going = got.get("going", self.going)

    def post(self):
        text, self.box, self.since = "\n".join(self.box), [], None
        return text

    def answer(self):
        s = self.s
        return dict(status=s.status, log=self.log, main=self.main, sums=self.sums, reviews=self.reviews,
                    trunk=self.request(s.trunk, "")[1][1:], did=self.did,
                    end=[s.calls, s.actions, s.spent, s.fails, s.need_slow, s.words, s.latest, [x["text"] for x in s.said]])


class Ex:
    """What every executor has. The rest is in Able."""
    actions_doc = '{"do":"click","target":"名称"}'

    def __init__(self, p):
        self.p = p

    def note(self, *what):
        self.p.stir += 1
        self.p.did.append(json.loads(timeless(dumps(what))))

    async def view(self):
        p = self.p
        p.stir += 1
        w, text = p.views.pop(0) if len(p.views) > 1 else p.views[0]
        p.window = w
        await p.turns()
        return text

    async def act(self, a, words):
        p = self.p
        self.note("act", a, len(words))
        got = p.take("acts", a)
        p.do(got.get("begin"))
        await p.turns()
        p.show(got)
        p.do(got.get("end"))
        return got.get("ok", True), got.get("note", "已点击"), got.get("terminal", False)

    async def mark(self, m):
        p = self.p
        self.note("mark", m)
        got = p.take("marks", m)
        p.do(got.get("begin"))
        await p.turns()
        return got.get("missed")


class Able(Ex):
    batch_verbs, long_verbs, free_verbs = {"click", "type", "press", "nod"}, {"run"}, {"read", "run"}
    review_doc = REVIEW

    async def begin(self, steps):
        self.note("begin", steps)
        await self.p.turns()

    def finish(self):
        self.note("finish")

    async def intruder(self):
        await self.p.turns()
        why, self.p.intruder = self.p.intruder, None
        return why

    async def wait_until(self, a, stopped):
        p = self.p
        self.note("wait", a, self.handled())
        got = p.take("waits", a)
        p.do(got.get("begin"))
        for on in got.get("noticed", ()):
            self.noticed(on)
        await p.turns()
        freed = p.freed
        while got.get("long") and p.freed == freed and not stopped():
            await asyncio.sleep(0.001)
        p.stir += 1
        if stopped() and not ("agent" in a and p.since):
            return True, "没等到", "stopped"
        p.show(got)
        note = got.get("note", "变了")
        if "agent" in a:
            p.ident, p.busy = None, False
            note += "\n"+p.post() if p.box else ""
        return got.get("ok", True), note, got.get("end", "met")

    async def drifted(self):
        await self.p.turns()
        drift, self.p.drift = self.p.drift, False
        return drift

    async def run(self, a, words, may_start, stopped, leave=None):
        p = self.p
        self.note("run", a, len(words))
        got = p.take("runs", a)
        p.do(got.get("begin"))
        await p.turns()
        if not await may_start(got.get("words", True)):
            return False, "没有开始", dict(void=True)
        freed = p.freed
        while got.get("long") and p.freed == freed and not stopped() and not (leave and leave()):
            await asyncio.sleep(0.001)
        p.stir += 1
        p.show(got)
        left = bool(stopped() or leave and leave())
        return got.get("ok", True), got.get("note", "退出码 0"), dict(got.get("info", {}), **(dict(left=True) if left else {}))

    async def agent(self, a, words, latest):
        p = self.p
        self.note("agent", a, len(words), latest)
        got = p.take("agents", a)
        p.do(got.get("begin"))
        await p.turns()
        if not got.get("ok", True):
            return False, "没有送到：没有 a9", None
        p.ident, p.busy = "a1" if got.get("then") else p.ident, got.get("busy", False)
        return True, "已派出后台工作 a1", "a1"

    def awaited(self):
        return self.p.ident

    def at_work(self, ident):
        return ident == "a1" and self.p.busy

    @property
    def mail_since(self):
        return self.p.since

    @property
    def mail_urgent(self):
        return self.p.urgent

    def mail(self):
        return self.p.post()

    def news(self):
        text, self.p.news = self.p.news, ""
        return text

    def under_way(self):
        return self.p.going

    async def picture(self):
        await self.p.turns()
        got, self.p.pictures = self.p.pictures, []
        return got

    def fold(self, n):
        self.note("fold", n)

    async def motion(self):
        return bool(self.p.moved) and self.p.moved.pop(0)

    async def changes(self):
        text, self.p.changed = self.p.changed, ""
        return text

    async def away(self):
        return self.p.gone

    def resume(self):
        self.note("resume")

    async def named(self, touches):
        await self.p.turns()
        return [t+"·" for t in touches]

    def where(self):
        return self.p.window

    @property
    def recalled(self):
        return self.p.sc.get("recalled", {})

    @property
    def guided(self):
        return self.p.sc.get("guided", {})

    def remember(self, obj):
        self.note("remember", obj)
        return ["记住了", str(len(obj))]


def play(sc, make=None, seed=0):
    """What comes of a scenario: (answer, None), or (None, what went wrong)."""
    loop, opts = Clock(seed), sc["options"]
    clock = types.SimpleNamespace(monotonic=loop.time)

    async def go():
        p = Stand(sc, make, seed)
        ex = type("Ex", (Ex,), {n: Able.__dict__[n] for can in sc["can"] for n in CAN[can]})(p)
        p.s = s = core.Session(sc["goal"], ex, p.model, hook=p.hook, **{k: v for k, v in opts.items() if k != "touched"},
                               **(dict(touched=loop.time()) if opts.get("touched") else {}))
        s.room, s.reviews = sc.get("room"), sc.get("review", True)
        user = asyncio.ensure_future(p.user())
        try:
            await asyncio.wait_for(s.run(), 2000)
        finally:
            user.cancel()
        return p.answer()

    asyncio.set_event_loop(loop)
    try:
        with mock.patch.multiple(core, time=clock, **pace(sc["pace"])):
            return loop.run_until_complete(go()), None
    except asyncio.TimeoutError:
        return None, "never ends"
    except Exception as err:
        at = err.__traceback__
        while at.tb_next:
            at = at.tb_next
        return None, f"{type(err).__name__}: {err} ({Path(at.tb_frame.f_code.co_filename).name}:{at.tb_lineno})"
    finally:
        for t in asyncio.all_tasks(loop):
            t.cancel()
        loop.run_until_complete(asyncio.sleep(0))
        asyncio.set_event_loop(None)
        loop.close()


def pace(p):
    """The constants of core.py as a scenario has them. Settled is what is the same twice in a row, and hands rest at once."""
    return dict(SETTLE_MS=0, FIRST_MS=0, POLL_MS=1, QUIET_S=0, STEP_GAP_S=0.001, RETRY_S=(0.001, 0.001), **p)


# ---------- making them up ----------

NAMES = ["确定", "取消", "保存按钮", "工具栏的保存按钮", "文件名输入框", "😀 表情", "A", "B", "第 3 行", "标题"]
JUNK = [None, 0, 1, "x", "", " ", [], {}, [1], {"a": 1}, True, False, 1.5, "是", [{"do": "click", "target": "A"}], {"do": "click", "target": "B"}]
WORDS = ["改成 B", "不对，停一下", "继续", "可以", "标题写“季度”", "嗯嗯", "晚饭吃什么", "😀好", "再点一次\n快点"]
LINES = ["按钮 “确定”", "按钮 “取消”", "输入框 “名称” 值=", "表格 3×4", "行 1：苹果 12", "行 2：梨 7", "😀😀 标签", "菜单 “文件”", "", "  缩进", "状态：就绪", "链接 “更多”"]


class Maker:
    """Makes up entries as they are asked for. Every scenario has its own mixture."""

    def __init__(self, seed):
        r = self.r = random.Random(seed)
        self.busy = r.choice((0, 0, 0.05, 0.15, 0.3))     # how often the user does something
        self.odd = r.choice((0, 0, 0.05, 0.2))            # how often a reply is no good
        self.fail = r.choice((0.05, 0.15, 0.5))
        self.length = r.choice((3, 6, 10, 16))            # calls of the model, about
        self.waiting = r.choice((0.05, 0.3))
        self.habit = r.choice((None, None, None, "look", "command", "refused", "mark", "long list", "watch", "nonsense"))   # what the model does over and over
        self.patience = r.randint(1, 6)                   # things done once nothing goes on
        self.lines, self.window, self.n = self.page(), "甲", 0

    def maybe(self, p):
        return self.r.random() < p

    def scenario(self):
        r = self.r
        listen, patient = self.maybe(0.6), self.maybe(0.6)
        can = [c for c in CAN if self.maybe(0.6)] if self.maybe(0.8) else list(CAN) if self.maybe(0.7) else []
        if "agents" in can and "mail" not in can:
            can.append("mail")
        if self.habit in ("command", "watch") and (need := dict(command="run", watch="waits")[self.habit]) not in can:
            can.append(need)
        views = r.choice(("append", "append", "full"))
        opts = dict(listen=listen, patient=patient, voice=self.maybe(0.25), views=views, slow_think=r.choice(("low", "high")),
                    idle_s=r.choice((0.001, 0.001, 1000)))
        if self.maybe(0.25):
            opts["past"] = [r.choice(("用户：", "助手："))+r.choice(WORDS) for _ in range(r.randint(1, 4))] if self.maybe(0.9) else ["长"*2500, "😀"*3000, "短", "字"*2000]
        if self.maybe(0.12):
            opts.update(opening="后台工作 a1 做完了（不是用户的话）", words=r.choice(([], ["改配置", "再重启"])))
        if self.maybe(0.3):
            opts["touched"] = True
        p = dict(MAIL_S=r.choice((0, 1000)), ACTIVE_S=r.choice((0, 5000)))
        if self.maybe(0.3):
            p.update(MAX_ACTIONS=r.randint(1, 5), PATIENT_ACTIONS=r.randint(1, 5))
        if self.maybe(0.2):
            p.update(MAX_CALLS=r.randint(2, 8), PATIENT_CALLS=r.randint(2, 8))
        if self.maybe(0.2):
            p["MAX_TOKENS"] = r.choice((5000, 20000))
        if self.maybe(0.1):
            p["BATCH"] = False
        if self.maybe(0.5):   # the system message alone is about 4000
            soft = r.choice((100, 4000, 4300))
            p.update(SUM_TOKENS=soft, SUM_HARD=soft+r.choice((0, 200, 100000)), REMIND_EVERY=r.randint(1, 3), SUM_KEEP=r.randint(1, 6),
                     SUM_RETRY=r.choice((0, 100, 8000)), SUM_GAIN=r.choice((0.6, 0.9, 2, 2)))
        if views == "full" or self.maybe(0.3):
            p.update(SOFT_TOKENS=r.choice((20, 60, 200)), HARD_TOKENS=r.choice((60, 200, 400, 60000)), PICTURE_COUNT=r.choice((0, 1, 2, 20)), FOLD_VIEWS=self.maybe(0.8))
        sc = dict(goal=r.choice(("做事", "把标题改成红色 😀", "3 加 5 是几")), options=opts, pace=p, can=can, views=[[self.window, self.text()]],
                  calls=[], sums=[], reviews=[], acts=[], marks=[], waits=[], runs=[], agents=[], later=[], on=[])
        if self.maybe(0.1):
            sc["room"] = r.choice((1000, 9000, 1000000))
        if self.maybe(0.1):
            sc["review"] = False
        if "going" in can and self.maybe(0.5):
            sc["going"] = "后台命令 r1（转换）：还在跑"
        if "told" in can:
            sc["recalled"] = {"excel": r.choice(("", "Excel 的记忆")), "code": "刚说的记忆"}
            sc["guided"] = {"shapes": "摆图形的做法 😀"}
        return sc

    # ---------- the screen ----------

    def page(self):
        return [self.r.choice(LINES)+self.r.choice(("", "", str(self.r.randint(0, 30)))) for _ in range(self.r.choice((1, 4, 8, 12)))]

    def text(self):
        return self.r.choice(("\n",)*12+("\r\n", "\x1c", "\u2028")).join(self.lines)

    def view(self):
        """The next one: mostly the same with a few lines changed."""
        r = self.r
        k = r.random()
        if k < 0.1:
            self.lines = self.page()
        elif k < 0.2:
            self.window, self.lines = r.choice("甲乙丙"), self.page()
        elif k < 0.8:
            for _ in range(r.choice((1, 1, 2, 4))):
                at = r.randint(0, len(self.lines))
                self.lines[at:at+r.choice((0, 1, 1, 2))] = [r.choice(LINES)+str(r.randint(0, 99)) for _ in range(r.choice((0, 1, 1, 2)))]
        return [self.window, self.text()]

    def after(self, p, plain=0.6):
        """What the screen does after something."""
        r, got = self.r, {}
        if self.maybe(0.8):
            got["views"] = [self.view() for _ in range(r.choice((1, 1, 1, 2, 3)))]
        if self.maybe(plain):
            return got
        can = p.sc["can"]
        if "pictures" in can and self.maybe(0.6):
            got["pictures"] = [self.picture() for _ in range(r.choice((1, 1, 2)))]
        if "motion" in can and self.maybe(0.4):
            got["moved"] = [self.maybe(0.6) for _ in range(r.randint(1, 3))]
        if "changes" in can and self.maybe(0.4):
            got["changed"] = "\n画面有变化的地方：图 1 右下"
        if "news" in can and self.maybe(0.3):
            got["news"] = "后台命令 r1 跑完了，退出码 0"
        if "going" in can and self.maybe(0.3):
            got["going"] = r.choice(("", "后台命令 r2（下载）：还在跑"))
        if "intruder" in can and self.maybe(0.3):
            got["intruder"] = "弹出了新窗口“保存”"
        return got

    def picture(self):
        self.n += 1
        w, h = self.r.choice(((32, 32), (1200, 800), (4000, 3000)))
        return "data:image/png;base64," + base64.b64encode(b"\x89PNG\r\n\x1a\n" + bytes(8) + w.to_bytes(4, "big") + h.to_bytes(4, "big") + self.n.to_bytes(2, "big")).decode()

    # ---------- the user ----------

    def ops(self, p, how=1.0):
        """What the user happens to do now, mostly nothing."""
        return self.some(p) if self.maybe(self.busy*how) else None

    def some(self, p):
        r, s, out = self.r, p.s, []
        for _ in range(r.choice((1, 1, 1, 2, 3))):
            k = r.choices(("say", "voice", "hear", "misheard", "grab", "elsewhere", "leave", "compose", "cover", "post", "view", "go_on", "accept", "retry", "stop", "back"),
                          (4, 4, 4, 2, 5, 1, 2, 2, 2, 3, 3, 1, 1, 0.5, 0.7, 1))[0]
            if k in ("say", "voice"):
                out.append(dict(do="say", text=r.choice(WORDS), **(dict(voice=True) if k == "voice" else {})))
            elif k in ("hear", "misheard", "go_on", "retry"):
                out.append(dict(do=k))
            elif k in ("grab", "elsewhere"):
                out += [dict(do="grab", what=r.choice((None, "点击“B”", "打字", "滚动")), **(dict(elsewhere=True) if k == "elsewhere" else {}))]*r.choice((1, 1, 3))
                if self.maybe(0.5):
                    out.append(dict(do="view", views=[self.view()]))
            elif k in ("leave", "back"):
                out.append(dict(do="gone", on=k == "leave"))
                if k == "leave":
                    out.append(dict(do="grab"))
            elif k == "compose":
                out.append(dict(do="compose", on=not s.typing))
            elif k == "cover":
                out.append(dict(do="cover", on=not s.covered))
            elif k == "post":
                if "mail" in p.sc["can"]:
                    out.append(dict(do="post", text=r.choice(("a1 做完了", "a1 说：端口 8080？")), **({} if self.maybe(0.7) else dict(urgent=False))))
            elif k == "view":
                out.append(dict(do="view", views=[self.view() for _ in range(r.randint(1, 2))]))
            elif k == "accept":
                out.append(dict(do="accept", yes=self.maybe(0.7)))
            elif k == "stop":
                out.append(dict(do="stop") if self.maybe(0.7) else dict(do="stop", status="left"))
        return out

    def on(self, p, kind):
        return None if kind == "end" or p.s.status is not None else self.ops(p, 0.25)

    def later(self, p):
        """Nothing goes on: do what it waits for, or something else."""
        r, s = self.r, p.s
        if len(p.sc["later"]) >= self.patience:
            return STOP
        free = dict(do="free")
        if self.maybe(0.15):
            return [*self.some(p), free]
        if s.speaking:
            return [r.choice((dict(do="misheard"), dict(do="say", text=r.choice(WORDS), voice=True)))]
        if s.covered:
            return [dict(do="cover", on=False)]
        if s.typing:
            return [r.choice((dict(do="compose", on=False), dict(do="say", text=r.choice(WORDS)), dict(do="go_on")))]
        if s.paused or s.barred:
            return [r.choice((dict(do="go_on"), dict(do="say", text=r.choice(WORDS)), dict(do="gone", on=False), dict(do="view", views=[self.view()])))]
        if s.resting:
            return [r.choice((dict(do="say", text=r.choice(WORDS)), dict(do="say", text=r.choice(WORDS), voice=True), dict(do="retry"), dict(do="hear"), *self.some(p)[:1]))]
        if p.log and p.log[-1]["kind"] == "offer":
            return [dict(do="accept", yes=self.maybe(0.6))]
        return [free] if self.maybe(0.6) else [*self.some(p)]

    # ---------- the desktop ----------

    def acts(self, p, a):
        r = self.r
        got = self.after(p)
        if self.habit == "refused" and self.maybe(0.5):
            got.update(ok=False, note=r.choice(("已拦截：用户没有同意点击", "没有唯一的可点击项")))
        elif self.maybe(self.fail):
            got.update(ok=False, note=r.choices(("没有唯一的可点击项", "已拦截：需用户明确要求", "已拦截：用户没有同意点击"), (5, 1, 1))[0])
        elif self.maybe(0.04):
            got["terminal"] = True
        elif self.maybe(0.1):
            got["note"] = "已输入。刚说的记忆"
        for at in ("begin", "end"):
            if ops := self.ops(p):
                got[at] = ops
        return got

    def marks(self, p, m):
        got = dict(missed="“标准”没有圈出来") if self.maybe(0.2) else {}
        return got | (dict(begin=ops) if (ops := self.ops(p)) else {})

    def waits(self, p, a):
        got = self.after(p, 0.8)
        got["end"] = self.r.choice(("met", "met", "met", "already", "moving", "stalled", "closed", "timeout"))
        if self.maybe(0.1):
            got.update(ok=False, note="动作格式不对", end=None)
        if self.maybe(0.5):
            got["long"] = True
        if self.maybe(0.2):
            got["noticed"] = [True, False][:self.r.randint(1, 2)]
        if self.maybe(0.3):
            got["drift"] = True
        if ops := self.ops(p, 2):
            got["begin"] = ops
        return got

    def runs(self, p, a):
        got = self.after(p, 0.8)
        if self.maybe(0.5):
            code = self.r.choice((0, 1, 1, 2))
            got.update(note=f"退出码 {code}", info=dict(by=self.r.choice(("rule", "model")), code=code))
        if self.maybe(0.1):
            got.update(ok=False, note="已拦截：需用户明确要求")
        if self.maybe(0.4):
            got["long"] = True
        if self.maybe(0.3):
            got["words"] = False
        if ops := self.ops(p, 2):
            got["begin"] = ops
        return got

    def agents(self, p, a):
        got = dict(ok=False) if self.maybe(0.2) else dict(then=self.maybe(0.4), busy=self.maybe(0.5))
        return got | (dict(begin=ops) if (ops := self.ops(p)) else {})

    # ---------- the model ----------

    def sums(self, p):
        r = self.r
        k = r.random()
        if k < 0.1:
            return {"raise": True}
        got = dict(raw=r.choice(("做过的事：标题从 A 改成了 B。", "前面做了很多 😀\n还没存盘", "短")), finish="stop", usage=self.usage(p)) if k < 0.8 else \
            r.choice((dict(raw=""), dict(raw="断在这", finish="length"), dict(finish="http-503")))
        return got | (dict(wait=w) if (w := r.choice((0, 0, 1, 2, 50))) else {})

    def reviews(self, p):
        return {"raise": True} if self.maybe(0.1) else self.r.choice((dict(raw='{"remember":["喜欢红色"]}', finish="stop"), dict(raw="没有"), dict(finish="http-503")))

    def usage(self, p):
        return self.r.choice((None, {}, dict(prompt_tokens=self.r.randint(100, 9000), completion_tokens=self.r.randint(1, 400)),
                              dict(prompt_tokens=round(p.s.size()), completion_tokens=60, prompt_cache_hit_tokens=5)))

    def action(self, p):
        r, can = self.r, p.sc["can"]
        if self.habit and self.maybe(0.6 if self.habit == "mark" else 0.9):
            if self.habit == "look":
                return dict(do="look")
            if self.habit == "command":
                return dict(do="run", command="a", cwd="C:/")
            if self.habit == "refused":
                return dict(do="click", target=r.choice(NAMES[:4]))
            if self.habit == "mark":
                return self.words()
            if self.habit == "watch":
                return dict(do="wait", until="change")
        k = r.random()
        if k < self.waiting:
            some = [dict(do="wait", s=r.choice((0.001, 0.002, 0.004))), dict(do="wait", s=r.choice((0, "1", True, 99, None, -1)))]
            if "waits" in can:
                some += [dict(do="wait", until="change"), dict(do="wait", until="text", text="完成", max=60), dict(do="wait", run="r1")]
            if "agents" in can:
                some += [dict(do="wait", agent=r.choice(("a1", "new")))]
            if "run" in can:
                some += [dict(do="run", command=r.choice(("a", "a", "b")), cwd="C:/"), dict(do="run", command="a", cwd="C:/", why="试试")]
            return r.choice(some)
        k = r.random()
        if k < 0.6:
            a = dict(do="click", target=r.choice(NAMES))
        elif k < 0.7:
            a = dict(do="type", text=r.choice(("你好", "😀", "a\"b")))
        elif k < 0.75:
            a = dict(do="press", keys="ctrl+s")
        else:
            a = r.choice((dict(do="look"), dict(do="look"), dict(do="look", detail="high"), dict(do="look", img=1, box=[0, 0, 9, 9]), dict(do="view"),
                          dict(do="read", path="x.txt"), self.words(), dict(do="done"), dict(do="nod"), dict(do="report", why="看不到"), dict(do="stop", reason="停"),
                          dict(do="check"), dict(do="open")))
        if self.maybe(0.08):
            a["check"] = r.choice((True, "low", None))
        if self.maybe(0.03):
            a["report"] = r.choice(("拿不准", True))
        if self.maybe(0.03):
            a[r.choice(("think", "compact"))] = r.choice((True, 1))
        return a

    def words(self):
        """A mark."""
        r = self.r
        m = dict(do="mark", target=r.choice(NAMES), text=r.choice(("点这里", "要清空吗？", "填完了", "好了")))
        if self.maybe(0.3):
            del m["target"]
        return m

    def act(self, p):
        r = self.r
        k = r.random()
        if self.habit == "long list" and self.maybe(0.4):
            return [dict(do="click", target=str(i)) for i in range(r.choice((3, 5, 12)))]
        if k < 0.6:
            return self.action(p)
        if k < 0.9:
            steps = [self.action(p) if self.maybe(0.3) else dict(do="click", target=r.choice(NAMES)) for _ in range(r.choice((1, 2, 2, 3, 4)))]
            if self.maybe(0.1):
                steps.append(r.choice((dict(check="low"), dict(do="check"), dict(do="look"), dict(do="look", detail="high"))))
            return steps
        return r.choice(([], None, None, [self.words(), dict(do="wait", until="change")], dict(do="wait", agent="a1")))

    def calls(self, p, layer):
        r, s, n = self.r, p.s, len(p.sc["calls"])
        got = {}
        if self.maybe(0.05):
            got = dict(finish=r.choice(("http-503", "http-429", "http-402", "network:ReadTimeout")))
            if self.maybe(0.4):
                got["after"] = r.choice((0, 31))
        else:
            o = self.slow(p) if layer == "slow" else self.fast(p)
            if n > self.length:
                o = dict(intent="收尾", done_when="", plan=[], act=None, mark=r.choice((None, dict(text="好了")))) if layer == "slow" else dict(do="done")
            if self.maybe(0.6 if self.habit == "nonsense" else self.odd):
                o[r.choice([*o, "report", "agent", "mark", "act", "do", "step", "ignored"])] = copy.deepcopy(r.choice(JUNK))
            got = dict(raw=self.written(o), finish="stop")
            if self.maybe(self.odd/2):
                got = r.choice((dict(raw="", finish="length"), dict(raw=got["raw"], finish="length"), dict(raw="不是 JSON"), dict(raw=""), dict(raw=got["raw"][:-3])))
            if usage := self.usage(p):
                got["usage"] = usage
            if self.maybe(0.2):
                got["shown"] = r.randint(4, 30)
        for at in ("begin", "end"):
            if ops := self.ops(p):
                got[at] = ops
        if "begin" in got and self.maybe(0.6) or self.maybe(0.03):
            got["hold"] = True
        return got

    def written(self, o):
        """As the model may put it."""
        r, k = self.r, self.r.random()
        text = json.dumps(o, ensure_ascii=False, separators=(",", ":")) if self.maybe(0.5) else dumps(o)
        if k < 0.85 or not o:
            return text
        if k < 0.88:
            return "判断：先看看\n" + text
        if k < 0.92:
            return text + "\n用户：对，点 C。"
        if k < 0.94:
            return text + text
        if k < 0.95:
            return text.replace('"do":"check"', '"do":"check":true').replace("确定", "\\ud83d")
        steps = core.steps_of(o.get("act") or o)
        if not steps:
            return text
        mark = "｜｜DSML｜｜"
        return f"\n\n<{mark} calls>\n" + "".join(
            f'<{mark} invoke name="{a.get("do")}">\n' + "".join(
                f'<{mark} parameter name="{k}" string="{"true" if isinstance(v, str) else "false"}">{v if isinstance(v, str) else dumps(v)}</{mark} parameter>\n'
                for k, v in a.items() if k != "do") + f"</{mark} invoke>\n" for a in steps) + f"</{mark} calls>"

    def slow(self, p):
        r, s = self.r, p.s
        if s.before and self.maybe(0.6) or s.need_slow == "任务开始" and self.maybe(0.3 if s.voice else 0.02):
            return dict(ignored=True, act=r.choice((None, self.act(p))), **(dict(agent=dict(to="a1", tell="x")) if self.maybe(0.1) else {}))
        if not s.replan and not s.stuck and self.maybe(0.4):
            act = self.act(p)
            o = act if isinstance(act, dict) else dict(act=act)
            return o | (dict(think=True) if self.maybe(0.2) else {}) | (dict(agent=self.agent()) if self.maybe(0.1) else {})
        plan = r.choice((["一", "二"], ["点 A", "点 B", "上报"], [], [], ["1"]*r.choice((5, 150))))
        o = dict(intent=r.choice(("目标", "把标题改成红色")), done_when="完成", plan=plan, act=self.act(p) if self.maybe(0.8) else None, mark=None)
        if s.stuck and self.maybe(0.7):
            o["act"] = None
        if self.maybe(0.6 if s.stuck else 0.2):
            o["mark"] = r.choice(({"text": "怎么办？"}, {"text": "先这样"}, {"target": r.choice(NAMES), "text": "点这里"}, "只有话", " "))
        first = (core.steps_of(o["act"]) or [{}])[0] if o["act"] else {}
        if first.get("do") == "mark" and self.maybe(0.5):
            o["mark"] = {k: v for k, v in first.items() if k in ("text", "target")}
        if "agents" in p.sc["can"] and self.maybe(0.25) or self.maybe(0.02):
            o["agent"] = self.agent()
            if self.maybe(0.3):
                o["act"] = dict(do="wait", agent="new")
        for k in ("think", "compact"):
            if self.maybe(0.12):
                o[k] = True
        return o

    def agent(self):
        return self.r.choice((dict(task="改配置"), dict(task="改配置", then="重启"), dict(to="a1", tell="端口 8081"), "a1", {}))

    def fast(self, p):
        r = self.r
        if self.maybe(0.1):
            return dict(do="done")
        if self.maybe(0.06):
            return r.choice((dict(report="界面上没有 B"), dict(do="report", why="看不到 B"), dict(do="click", target="B", report="拿不准是哪个 B")))
        if self.maybe(0.03):
            return dict(agent=self.agent())
        last = core.parse_json(p.s.trunk[-2]["content"]) if len(p.s.trunk) > 1 and p.s.trunk[-2]["role"] == "assistant" else None
        if isinstance(last, dict) and last.get("do") == "mark" and self.maybe(0.5):
            return last
        act = self.act(p)
        o = act if isinstance(act, dict) else dict(act=act)
        if self.maybe(0.3):
            o["say"] = "继续"
        if self.maybe(0.3):
            o["step"] = r.choice((1, 2, 3))
        if self.maybe(0.05):
            o["compact"] = True
        return o


def made(seed):
    """A scenario and what comes of it, or (None, why not)."""
    make = Maker(seed)
    sc = make.scenario()
    first, bad = play(sc, make, f"{seed}/0")
    if bad:
        return None, bad
    sc = json.loads(json.dumps(sc))
    return (sc, first) if steady(sc, first, 5) else (None, "not the same twice")


def steady(sc, first, times):
    """Whether it comes out the same with other pauses."""
    return all(play(copy.deepcopy(sc), None, f"{times}/{i}")[0] == first for i in range(times))


def lines_of(sc):
    """The lines of core.py a scenario comes through, to choose those that show something new."""
    seen, watch = set(), sys.monitoring

    def line(code, n):
        if code.co_filename == core.__file__:
            seen.add(n)
        return watch.DISABLE
    watch.use_tool_id(watch.COVERAGE_ID, "golden_session")
    watch.register_callback(watch.COVERAGE_ID, watch.events.LINE, line)
    watch.set_events(watch.COVERAGE_ID, watch.events.LINE)
    watch.restart_events()
    try:
        play(copy.deepcopy(sc))
    finally:
        watch.set_events(watch.COVERAGE_ID, 0)
        watch.free_tool_id(watch.COVERAGE_ID)
    return seen


def features(sc, answer):
    kinds = [e["kind"] for e in answer["log"]]
    return lines_of(sc) | {answer["status"], *zip(kinds, kinds[1:])}


def main():
    seed = sys.argv[1] if len(sys.argv) > 1 else "1"
    folder = Path(sys.argv[2]) if len(sys.argv) > 2 else OUT
    count = int(sys.argv[3]) if len(sys.argv) > 3 else 400
    start, lost, all_ = time.time(), collections.Counter(), []
    for i in range(3*count):
        sc, got = made(f"{seed}/{i}")
        if sc:
            all_.append((sc, got, features(sc, got)))
        else:
            lost[got] += 1
    # Those that show the most that is new for their length, then whatever comes.
    seen, kept, size = set(), [], 0
    lines = [json.dumps([sc, got], ensure_ascii=False) for sc, got, _ in all_]
    lines = [t if t.isascii() or not re.search("[\ud800-\udfff]", t) else json.dumps(json.loads(t)) for t in lines]

    def worth(i):   # of the features a line of core.py counts most: some are rarely reached
        return -sum(10 if isinstance(f, int) else 1 for f in all_[i][2]-seen)/(len(lines[i])+3000), i
    left = [worth(i) for i in range(len(all_))]
    heapq.heapify(left)
    while left and len(kept) < count:
        best = heapq.heappop(left)[1]
        if left and worth(best) > left[0]:   # worth less by now
            heapq.heappush(left, worth(best))
            continue
        n = len(lines[best].encode())+1
        if size+n > BYTES*max(1, count/400):
            continue
        kept.append(best)
        seen |= all_[best][2]
        size += n
    kept = [i for i in kept if steady(*all_[i][:2], 30)]   # some are the same nearly every time
    folder.mkdir(parents=True, exist_ok=True)
    (folder/"session.jsonl").write_text("".join(lines[i]+"\n" for i in sorted(kept)), "utf8", newline="\n")
    print(f"session {len(kept)} of {len(all_)}, {sum(len(lines[i].encode())+1 for i in kept)} bytes, {time.time()-start:.0f} s; left out:", dict(lost.most_common()))


if __name__ == "__main__":
    main()
