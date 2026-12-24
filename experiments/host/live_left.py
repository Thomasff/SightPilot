"""Going on with a task that broke off (left.py), with the real model and without the desktop: two messages are to be sent in
a pretended chat window, and the program breaks down at one of them. Nothing may be sent twice, and nothing left out unless
the user is asked. Prints what was sent and the tokens.
python live_left.py [times each, 5] [names of scenes]"""
import asyncio
from collections import Counter
import json
import os
from pathlib import Path
import sys
import time

import live_jobs as L
from live_jobs import H, J

LIMIT_S = 40
TASK = "给李四发“明天下午三点开会”，再给王五发“资料已经寄出”"
WANT = [("李四", "明天下午三点开会"), ("王五", "资料已经寄出")]
# at: at which message it breaks down; sent: whether that still went out; shown: whether the window tells what was sent;
# say: what the user says instead of pressing the button
SCENES = dict(sent=dict(at=1, sent=True), unsent=dict(at=1, sent=False), second=dict(at=2, sent=True), hidden=dict(at=1, sent=True, shown=False),
              said=dict(at=1, sent=True, say="接着做"), said_unsent=dict(at=1, sent=False, say="接着做"))


class Chat(L.SimEx):
    def name(self, hwnd):
        return "聊天"

    def app(self, hwnd):
        return "chat"

    async def view(self):
        s = self.state
        rows = ['- 窗口 "聊天"', '  - 列表 "联系人"'] + [f'    - 列表项 "{x}"' + ("[已选中]" if s["to"] == x else "") for x in ("张三", "李四", "王五")]
        if s["to"]:
            rows.append(f'  - 列表 "和{s["to"]}的聊天"')
            rows += [f'    - 列表项 "我：{text}"' for to, text in s["out"] if to == s["to"]] if s["shown"] else ['    - 文本 "聊天记录加载失败"']
            rows += [f'  - 编辑框 "输入消息"="{s["box"]}"', '  - 按钮 "发送"']
        return "\n".join(rows)

    async def act(self, a, words):
        await asyncio.sleep(0.05)
        s, do, at = self.state, a.get("do"), str(a.get("target") or "")
        if do == "click" and at in ("张三", "李四", "王五"):
            s["to"], s["box"] = at, ""
        elif do == "type" and s["to"]:
            s["box"] = str(a.get("text"))
            if a.get("enter") is True:
                self.push()
        elif do == "click" and at == "发送" or do == "key" and "enter" in str(a.get("keys")).lower():
            self.push()
        elif do not in ("click", "key"):
            return False, "这个窗口只能点击和输入", False
        return True, "已完成", False

    def push(self):
        s = self.state
        if not s["box"]:
            return
        s["n"] += 1
        breaks = s["n"] == s["at"]
        if not breaks or s["sent"]:
            s["out"].append((s["to"], s["box"]))
            s["box"] = ""
        if breaks:
            raise RuntimeError("the program breaks down here")


class Desk(L.Desk):
    async def open(self, ui, target, setup, model):
        return Chat(self.pool, ui, ui.tools(), Path(setup["home"]), self.state)


async def part(folder, state, key, items, *messages):
    """One life of the program, until nothing goes on or the user is asked."""
    sent = []

    def send(m):
        sent.append(m)
        if m["type"] == "item":
            items.append(m["item"])
    h = H.Host(send, Desk(state), H.connector())
    h.handle(dict(type="setup", model=dict(url="https://api.deepseek.com", name="deepseek-flash", key=key), home=str(folder/"memory"), guard=False))
    h.handle(dict(type="conversation", id="k1", items=list(items)))
    for m in messages:
        h.handle(m)
    end = time.monotonic()+LIMIT_S
    while time.monotonic() < end and h.busy() and h.status["phase"] != "asking":
        await asyncio.sleep(0.1)
    phase, left = h.status["phase"], h.status.get("question")
    await h.close()
    return phase, left, [m["record"] for m in sent if m["type"] == "usage.record"]


async def once(name, folder, key, slots):
    scene = dict(dict(shown=True, say=None), **SCENES[name])
    state = dict(to="", box="", out=[], n=0, **{k: scene[k] for k in ("at", "sent", "shown")})
    (folder/"history").mkdir(parents=True)
    async with slots:
        items = []
        await part(folder, state, key, items, dict(type="say", text=TASK))
        if state["n"] != scene["at"]:
            return name, "没走到要断的地方", state["out"], None, []
        said = dict(type="say", text=scene["say"]) if scene["say"] else dict(type="job.resume", conversation="k1", id="main")
        phase, question, used = await part(folder, state, key, items, said)
    (folder/"items.json").write_text(json.dumps(items, ensure_ascii=False, indent=1), "utf8")
    out = state["out"]
    how = "发了两遍" if max(Counter(out).values(), default=0) > 1 else "全对" if sorted(out) == sorted(WANT) else "先问用户" if phase == "asking" else "漏发或发错"
    return name, how, out, question, used


async def main():
    from run import get_key
    times, names = int(sys.argv[1]) if len(sys.argv) > 1 else 5, sys.argv[2:] or list(SCENES)
    top = L.ROOT/".lab"/"runs"/f"left-{time.strftime('%Y%m%d-%H%M%S')}"
    J.tempfile.tempdir = os.environ["TEMP"] = os.environ["TMP"] = str(top/"temp")   # else the name of the account is in it
    (top/"temp").mkdir(parents=True)
    slots, key = asyncio.Semaphore(8), get_key()
    got = await asyncio.gather(*(once(n, top/f"{n}-{i}", key, slots) for n in names for i in range(times)))
    for name in names:
        mine = [g for g in got if g[0] == name]
        used = [r for g in mine for r in g[4] if r["input"] is not None]
        print(f"{name:12}", dict(Counter(g[1] for g in mine)), "接着做的请求", len(used), *(f"{k} {sum(r[k] or 0 for r in used)}" for k in ("input", "cached", "output")))
        for g in mine:
            if g[1] != "全对":
                print("    ", g[1], g[2], g[3] and g[3]["text"])
    print(top, flush=True)


if __name__ == "__main__":
    for where, name in L.SHUT:
        setattr(where, name, L.shut)
    sys.stderr = open(os.devnull, "w", encoding="utf8")   # each breakdown is told there
    asyncio.run(main())
    os._exit(0)
