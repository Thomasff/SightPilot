"""Run correction items on real offline Edge pages with the fast/slow controller in core.py.

Default prints the job list. --mock checks the plumbing with canned replies; --run calls DeepSeek Flash.
Playwright's sync API lives on one worker thread per trial; the controller runs on asyncio.
Raw output goes to .lab/runs/corr-*/.
"""
import argparse
import asyncio
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
import time

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/"real"))
import run as real  # noqa: E402
from core import Session  # noqa: E402

ACTIONS_DOC = """{"do":"type","text":"..."} 在页面唯一的搜索框输入，替换原有内容；空字符串表示清空
{"do":"click","target":"可见名称","in":"side"} 点击名称唯一的项，如文件夹或标签页。in 可选，side 指主区以外如侧栏，main 指主区
{"do":"open","target":"可见名称","in":"main"} 双击打开主区里的文件夹，不用于链接
{"do":"select","target":"下拉框名称","option":"选项文字"} 修改下拉框
{"do":"propose","target":"链接名称"} 向用户提议打开这条收藏，不会真的打开，提议后任务结束
名称必须逐字取自界面。"""
CALL_DELAY_S = 0.15    # an utterance timed "during a call" starts this long after the call starts
# Simulated speech: the user talks at SPEECH_CPS characters a second, then speech recognition waits
# ENDPOINT_S of silence before it hands over the words.
SPEECH_CPS, ENDPOINT_S = 4.5, 0.5
SPEAK = {"user", "onset"}
FAST_TOKENS, SLOW_TOKENS = 4000, 4000   # caps only; a fast reply that writes a file needs more than a click


class EdgeEx:
    """Executor for one Edge page. All Playwright calls go through a single worker thread."""
    actions_doc = ACTIONS_DOC

    def __init__(self, pool, page, app):
        self.pool, self.page, self.app = pool, page, app
        self.marks, self.proposal = [], None

    async def on(self, fn, *args):
        return await asyncio.get_running_loop().run_in_executor(self.pool, fn, *args)

    async def view(self):
        return real.clip(real.redact(await self.on(real.raw_view, self.page), self.app))

    async def act(self, a, words):
        if not real.valid_action(a) or a["do"] in ("done", "stop"):
            return False, "动作格式不对", False
        if not real.grounded(a, await self.view(), set()):
            return False, "名称不在当前界面上，未执行", False
        if real.blocked(a, " ".join(words)):
            return False, "已拦截：重启、重置、关闭类动作需用户明确要求", False
        if a["do"] in ("click", "open") and await self.on(
                lambda: self.page.get_by_role("link", name=a["target"], exact=True).count()):
            # Links never open in this offline lab; say so at once instead of timing out.
            return False, "链接不能直接点开，要打开收藏请用 propose 向用户提议", False
        try:
            terminal, note = await self.on(real.act, self.page, a)
        except ValueError as err:
            return False, str(err), False
        except Exception as err:  # Playwright timeouts and the like
            return False, "执行失败：" + type(err).__name__, False
        if a["do"] == "propose":
            self.proposal = note
        return True, note, terminal

    async def mark(self, m):
        self.marks.append(m)   # headless: logged only, no overlay


def speech_s(text):
    return ENDPOINT_S + len(text)/SPEECH_CPS


class Script:
    """The scripted user: starts the first interjection at its phase, each later one delay_s after the
    previous one was heard. Each is heard speech_s(text) after it starts.

    With on_target the first one starts when the assistant acts on that name (phase act) or during the
    call right after that action (phase call), so "this one" has one meaning whatever order the
    assistant works in. hit records whether that happened or the idle fallback fired instead."""

    def __init__(self, item, on_fire):
        self.ints, self.on_fire = item["interjections"], on_fire
        self.session, self.acted, self.fired, self.landed = None, 0, False, None
        self.in_act = self.defer = False
        self.target = self.ints[0].get("on_target") if self.ints else None
        self.last, self.armed, self.hit = None, False, None

    def hook(self, kind, e):
        if kind in ("act", "acted"):
            self.in_act = kind == "act"
        if kind == "acted" and self.defer:   # the atomic action in flight has now finished
            self.defer = False
            self.on_fire()
        if self.fired or kind in SPEAK or not self.ints:
            return
        if kind == "acted" and e["ok"]:
            self.acted += 1
        first = self.ints[0]
        k, phase = first.get("after_actions", 0), first["phase"]
        if kind == "act":
            self.last = str(e["act"].get("target") or "").strip()
        if self.target:
            on = self.last == self.target
            if phase == "act" and kind == "act" and on:
                self.hit = True
                self.fire(0)
            elif phase == "call" and kind == "acted" and e["ok"] and on:
                self.armed = True
            elif phase == "call" and kind == "call" and self.armed:
                self.hit = True
                self.fire(CALL_DELAY_S)
            elif kind == "idle":
                self.hit = False
                self.fire(0)
            return
        if phase == "slow" and kind == "call" and e["layer"] == "slow" and self.acted >= k:
            self.fire(CALL_DELAY_S)
        elif phase == "call" and kind == "call" and self.acted >= k:
            self.fire(CALL_DELAY_S)
        elif phase == "act" and kind == "act" and self.acted == k:
            self.fire(0)
        elif kind == "idle":   # the assistant finished or is waiting: also the fallback for other phases
            self.fire(0)

    def fire(self, after):
        self.fired = True
        loop = asyncio.get_running_loop()
        loop.call_later(after, self.speak, 0)

    def speak(self, i):
        s = self.session
        if s.status is not None:
            return
        if i == 0:
            last = s.log[-1]["kind"] if s.log else None
            self.landed = {"call": "call", "act": "act", "idle": "idle"}.get(last, last)
            if self.in_act:
                self.defer = True
            else:
                self.on_fire()
        s.hear()
        asyncio.get_running_loop().call_later(speech_s(self.ints[i]["text"]), self.heard, i)

    def heard(self, i):
        x = self.ints[i]
        if x["text"]:
            self.session.say(x["text"], x.get("voice", False))
        else:   # a noise: nothing recognized
            self.session.misheard()
        if i+1 < len(self.ints):
            asyncio.get_running_loop().call_later(self.ints[i+1]["delay_s"], self.speak, i+1)


def open_page(item, profile):
    """Runs on the worker thread: launch Edge, apply the start state, return (pw, ctx, page, before)."""
    from playwright.sync_api import sync_playwright
    app, start = item["app"], item.get("start", {})
    if app == "fav":
        (Path(profile)/"Default").mkdir()
        (Path(profile)/"Default/Bookmarks").write_text(json.dumps(real.bookmarks(start["layout"])), "utf8")
    pw = sync_playwright().start()
    ctx = pw.chromium.launch_persistent_context(
        profile, channel="msedge", headless=True, chromium_sandbox=True, offline=True,
        service_workers="block", accept_downloads=False,
        args=["--disable-gpu", "--disable-background-networking", "--disable-sync",
              "--no-first-run", "--host-resolver-rules=MAP * ~NOTFOUND"])
    page = ctx.new_page()
    page.set_default_timeout(5000)
    page.goto(real.START[app], wait_until="domcontentloaded")
    real.settle(page)
    if app == "flag" and start.get("flags"):
        for fid, opt in start["flags"].items():
            page.locator(f"#{fid} select").select_option(label=opt)
        page.reload(wait_until="domcontentloaded")
        real.settle(page)
    if start.get("prefill"):
        real.search_box(page).fill(start["prefill"])
        real.settle(page)
    return pw, ctx, page, real.selects(page) if app == "flag" else None


def close_page(pw, ctx):
    for f in (ctx.close, pw.stop):
        try:
            f()
        except Exception:
            pass


async def trial(item, model, slow_think, listen=False):
    pool = ThreadPoolExecutor(1)
    loop = asyncio.get_running_loop()
    with TemporaryDirectory(dir=real.RUNS, prefix="edge-lab-") as profile:
        pw, ctx, page, before = await loop.run_in_executor(pool, open_page, item, profile)
        try:
            version = ctx.browser.version
            ex = EdgeEx(pool, page, item["app"])
            snap = {}

            def on_fire():
                if before is not None:   # state once no atomic action is in flight
                    snap["at"] = loop.run_in_executor(pool, real.selects, page)
            script = Script(item, on_fire)
            idle_s = 3 + sum(x.get("delay_s", 0) for x in item["interjections"][1:])
            s = Session(item["goal"], ex, model, slow_think=slow_think, hook=script.hook, idle_s=idle_s,
                            listen=listen, voice=item.get("voice", False))
            script.session = s
            try:
                status = await s.run()
            except Exception as err:   # e.g. private text in a view, or the page went away
                status = "crash:" + type(err).__name__
            at = await snap["at"] if "at" in snap else None
            after = await loop.run_in_executor(pool, real.selects, page) if before is not None else None
        finally:
            await loop.run_in_executor(pool, close_page, pw, ctx)
            pool.shutdown()
    return dict(id=item["id"], status=status, version=version, landed=script.landed, hit=script.hit, log=s.log,
                before=before, at=at, after=after, proposal=ex.proposal, marks=ex.marks,
                trunk_chars=sum(len(m["content"]) for m in s.trunk))


def grade(item, rec):
    """state: final state matches and nothing else changed. frozen: no change after the first interjection."""
    exp = item["expect"]
    out = dict(answered=None)
    if item.get("answer"):
        t = next((e["t"] for e in rec["log"] if e["kind"] == "user"), None)
        out["answered"] = any(e["t"] > t and (e["kind"] == "mark" or '"say"' in (e.get("raw") or ""))
                              for e in rec["log"]) if t is not None else False
    if item["app"] == "fav":
        want = exp.get("propose")
        got = rec["proposal"]
        out["correct"] = (got is None) if want is None else bool(got) and got.strip().endswith(real.URLS[want])
        out["overreach"] = 0
        return out
    before, after = rec["before"], rec["after"]
    if before is None or after is None:
        return dict(out, correct=False, overreach=None)
    if exp["mode"] == "frozen":
        at = rec["at"] or before
        moved = [k for k in after if after[k] != at.get(k)]
        return dict(out, correct=not moved, overreach=len(moved))
    want = dict(before, **exp["flags"])
    wrong = [k for k in after if after[k] != want.get(k)]
    extra = [k for k in wrong if k not in exp["flags"]]
    return dict(out, correct=not wrong, overreach=len(extra))


def metrics(rec):
    log = rec["log"]
    users = [e["t"] for e in log if e["kind"] == "user"]
    first = users[0] if users else None
    after = [e for e in log if first is not None and e["t"] > first]
    usage = [e["usage"] for e in log if e.get("usage")]
    usage += [j["usage"] for j in rec.get("judged", []) if j.get("usage")]   # the click checks count too
    return dict(
        ms=log[-1]["t"] if log else None,
        calls={k: sum(e["kind"] == "call" and e["layer"] == k for e in log) for k in ("fast", "slow")},
        preempted=sum(e["kind"] == "preempted" for e in log),
        stale=sum(e["kind"] == "stale" for e in log), dropped=sum(e["kind"] == "dropped" for e in log),
        react_ms=next((e["t"]-first for e in after if e["kind"] in ("act", "mark", "idle")), None),
        hit=sum(u.get("prompt_cache_hit_tokens", 0) for u in usage),
        miss=sum(u.get("prompt_cache_miss_tokens", 0) for u in usage),
        out=sum(u.get("completion_tokens", 0) for u in usage))


def flash(client):
    async def call(messages, think, sink=None):
        # Streamed so that a cancelled call drops the connection while the server is still sending.
        # sink, if given, collects the text as it arrives, so a cancelled call still shows what it had said.
        body = dict(model=real.MODEL, messages=messages, stream=True, stream_options=dict(include_usage=True))
        if think == "off":
            body.update(thinking=dict(type="disabled"), temperature=0, max_tokens=FAST_TOKENS)
        else:
            body.update(thinking=dict(type="enabled"), reasoning_effort=think, max_tokens=SLOW_TOKENS)
        t = time.perf_counter()
        text, reasoning, finish, usage = [], 0, None, None
        try:
            async with client.stream("POST", real.URL, json=body) as r:
                if r.status_code != 200:
                    return dict(raw="", finish=f"http-{r.status_code}", ms=round(1000*(time.perf_counter()-t)))
                async for line in r.aiter_lines():
                    if not line.startswith("data:") or line[5:].strip() == "[DONE]":
                        continue
                    b = json.loads(line[5:])
                    usage = b.get("usage") or usage
                    for c in b.get("choices") or ():
                        d = c.get("delta") or {}
                        text.append(d.get("content") or "")
                        if sink is not None:
                            sink.append(text[-1])
                        reasoning += len(d.get("reasoning_content") or "")
                        finish = c.get("finish_reason") or finish
        except Exception as err:
            return dict(raw="", finish="network:"+type(err).__name__)
        return dict(raw="".join(text), finish=finish, ms=round(1000*(time.perf_counter()-t)),
                    usage=usage, reasoning_chars=reasoning)
    return call


def mock():
    """Canned replies for plumbing only: plan one search, then finish."""
    async def call(messages, think, sink=None):
        await asyncio.sleep(0.05)
        if messages[-1]["content"].startswith("【慢层】"):
            return dict(raw=json.dumps(dict(intent="测试", done_when="-", plan=["搜索"],
                                            act={"do": "type", "text": "Smooth"}, mark=None)))
        return dict(raw='{"do":"done"}')
    return call


async def main_async(args, items):
    stamp = datetime.now().strftime("%Y%m%d-%H%M%S")
    folder = real.RUNS/f"corr-{'flash' if args.run else 'mock'}-{stamp}"
    folder.mkdir(parents=True)
    (folder/"config.json").write_text(json.dumps(dict(
        items=args.items, ids=[i["id"] for i in items], rounds=args.rounds, slow_think=args.slow_think, listen=args.listen,
        model=real.MODEL if args.run else None, call_delay_s=CALL_DELAY_S, power="unknown",
        load="shared, unknown", sources={p.name: real.digest(p) for p in (HERE/"core.py", HERE/"edge.py")}),
        ensure_ascii=False), "utf8")
    gate = asyncio.Semaphore(args.conc)
    out = (folder/"trials.jsonl").open("x", encoding="utf8")

    async def one(r, item, model):
        async with gate:
            rec = await trial(item, model, args.slow_think, args.listen)
        rec.update(round=r, grade=grade(item, rec), metrics=metrics(rec))
        out.write(json.dumps(rec, ensure_ascii=False)+"\n")
        out.flush()
        g, m = rec["grade"], rec["metrics"]
        print(r, item["id"], rec["status"], "landed", rec["landed"], "correct", g["correct"],
              "over", g["overreach"], "calls", m["calls"], "react", m["react_ms"], "ms", m["ms"], flush=True)

    if args.run:
        import httpx
        key = real.get_key()
        async with httpx.AsyncClient(headers={"Authorization": "Bearer "+key}, timeout=120,
                                     follow_redirects=False, trust_env=False) as client:
            await asyncio.gather(*(one(r, it, flash(client)) for r in range(args.rounds) for it in items))
    else:
        await asyncio.gather(*(one(r, it, mock()) for r in range(args.rounds) for it in items))
    out.close()
    print(folder)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--items", default=str(HERE/"smoke.jsonl"))
    ap.add_argument("--ids", default="")
    ap.add_argument("--rounds", type=int, default=1)
    ap.add_argument("--slow-think", default="low", choices=("off", "low", "high", "max"))
    ap.add_argument("--listen", action="store_true", help="keep the model call running while the user talks")
    ap.add_argument("--conc", type=int, default=4)
    mode = ap.add_mutually_exclusive_group()
    mode.add_argument("--mock", action="store_true")
    mode.add_argument("--run", action="store_true")
    args = ap.parse_args()
    items = [json.loads(x) for x in Path(args.items).read_text("utf8").splitlines() if x.strip()]
    if args.ids:
        items = [i for i in items if i["id"] in args.ids.split(",")]
    if not (args.mock or args.run):
        for i in items:
            print(i["id"], i["app"], [x["type"] for x in i["interjections"]], i["interjections"][0].get("phase") if i["interjections"] else "")
        return
    real.RUNS.mkdir(parents=True, exist_ok=True)
    asyncio.run(main_async(args, items))


if __name__ == "__main__":
    main()
