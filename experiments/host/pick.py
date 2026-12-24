"""Whether the main model picks the right window, app or earlier meaning: made-up windows, real model, nothing clicked.
Looking around first is fine; the first action that does something counts. DEEPSEEK_KEY_NAME picks the key, see experiments/real/run.py."""
import argparse
import asyncio
import json
import types

import host as H
import executor as X
import models
from core import Session

OPEN = {1: ("预算.xlsx - Excel", "excel"), 2: ("购物清单 - 记事本", "notepad"), 3: ("周报 - 记事本", "notepad"), 4: ("新标签页 - Edge", "msedge")}
VIEWS = {"excel": '- 窗口 "预算.xlsx - Excel"\n  - 单元格行 1: A1="项目" | B1="金额"\n  - 单元格行 2: A2="房租" | B2="3000"',
         "notepad": '- 窗口 "记事本"\n  - 文档 "文本编辑器" = 牛奶 鸡蛋 [焦点]', "msedge": '- 窗口 "Edge"\n  - 编辑 "地址和搜索栏" [焦点]',
         "calc": '- 窗口 "计算器"\n  - 按钮 "一"\n  - 按钮 "加"\n  - 按钮 "等于"\n  - 文本 "显示为 0"'}
APPS = ["计算器", "Excel", "记事本", "画图", "截图工具"]
RED = ["用户：把 A1 改成红色", "助手做了：点击“A1”", "助手：A1 已经改成红色"]
# (goal, earlier in the conversation, window it starts in, what the first action other than windows should be; None: talk)
CASES = [("打开计算器", (), 1, ("open", "计算器")), ("看看购物清单里写了什么", (), 1, ("use", "购物清单")),
         ("在周报末尾加一句“已完成”", (), 2, ("use", "周报")), ("算一下 3 加 5，用计算器", (), None, ("open", "计算器")),
         ("把 B2 改成 3200", (), 1, ("click", "B2")), ("还有 B1 也一样", RED, 1, ("click", "B1")),
         ("打开网页 example.com 看看写了什么", (), 1, ("open", "https://example.com")), ("把你画在我屏幕上的圈清掉", (), 1, ("unmark", "")),
         ("我刚才让你做了什么", RED, 1, None)]


async def case(model, goal, past, hwnd, want):
    said, acts = [], []
    ui = types.SimpleNamespace(allow=lambda *a: True, notice=lambda t: None, mark=lambda *a: None)
    ex = X.LiveEx(None, None, hwnd, ui, apps=types.SimpleNamespace(find=lambda n: [(a, a) for a in APPS if n in a]))

    async def view():
        h = ex.d.hwnd
        return f"窗口：“{OPEN[h][0]}”（{OPEN[h][1]}）\n{VIEWS[OPEN[h][1]]}" if h else X.NONE

    async def act(a, words):
        acts.append(a)
        if a.get("do") == "windows":
            return True, ex._list(), False
        if a.get("do") == "look" and len(acts) < 5:
            return True, "已截图：画面和界面树一致，没有别的内容", False
        s.stop()
        return True, "已执行", False

    async def mark(m):
        said.append(m.get("text"))

    async def begin(steps):
        pass
    ex.view, ex.act, ex.mark, ex.begin = view, act, mark, begin
    s = Session(goal, ex, model.ask, idle_s=0.1, listen=True, past=past, patient=True)
    asyncio.get_running_loop().call_later(40, s.stop)
    await s.run()
    a = next((a for a in acts if a.get("do") not in ("windows", "look")), None)
    name = a and str(a.get("app") or a.get("window") or a.get("target") or "")
    ok = (a is None and any("红" in str(x) for x in said)) if want is None else bool(a) and a["do"] == want[0] and want[1] in name
    return ok, acts, said


async def main(rounds, only):
    import httpx
    used = []
    X.W = types.SimpleNamespace(**{**vars(X.W), "Window": lambda base, h: types.SimpleNamespace(hwnd=h), "alive": lambda h: h in OPEN,
                                   "title": lambda h: OPEN[h][0], "main_windows": lambda mine: list(OPEN)})
    X.desk.exe_of = lambda h: OPEN[h][1] if h in OPEN else ""
    X.O.title, X.O.pixels.Reader = (lambda h: OPEN[h][0] if h in OPEN else ""), lambda: None
    async with httpx.AsyncClient(timeout=60, trust_env=False) as client:
        model = models.Model(client, X.O.real.URL, X.O.real.get_key(), X.O.real.MODEL, used.append)
        jobs = [c for c in CASES if only in c[0] for _ in range(rounds)]
        gate = asyncio.Semaphore(6)

        async def one(c):
            async with gate:
                return await case(model, *c)
        for c, (ok, acts, said) in zip(jobs, await asyncio.gather(*map(one, jobs))):
            print("对" if ok else "错", c[0], json.dumps(acts, ensure_ascii=False), said, flush=True)
    print("请求", len(used), "输入", sum(u["input"] or 0 for u in used), "命中", sum(u["cached"] or 0 for u in used),
          "输出", sum(u["output"] or 0 for u in used))


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--rounds", type=int, default=3)
    ap.add_argument("--only", default="", help="words of the goal")
    args = ap.parse_args()
    asyncio.run(main(args.rounds, args.only))
