"""The example of the first steps with the real model: whether it clicks the numbers one by one, which leaves the user time to
speak up, or types them all at once. Runs as live_jobs.py does, with a pretended calculator.
python live_tour.py [--rounds 3] [sentence ...]"""
import argparse
import asyncio
import os
import sys

import live_jobs as L

EXAMPLE = "用计算器从 1 加到 30，点按钮一个一个加"   # as in app/web/src/bar/tour.ts
CLICK_S = 0.12
DIGITS = "零一二三四五六七八九"
KEYS = {**{name: str(i) for i, name in enumerate(DIGITS)}, "加": "+", "等于": "=", "清除": "C"}


class Calculator(L.SimEx):
    def name(self, hwnd):
        return "计算器"

    def app(self, hwnd):
        return "calculatorapp"

    async def view(self):
        return "\n".join(['- 窗口 "计算器"', '  - 按钮 "打开导航"', f'  - 文本 "显示为 {self.state.get("shown", 0)}"',
                          '  - 组 "显示控件"', '    - 按钮 "清除"', '    - 按钮 "Backspace"', '  - 组 "标准运算符"',
                          *(f'    - 按钮 "{x}"' for x in ("除以", "乘以", "减", "加", "等于")), '  - 组 "数字键盘"',
                          *(f'    - 按钮 "{x}"' for x in DIGITS), '  - 文本 "标准 计算器模式" = 标准'])

    async def act(self, a, words):
        do, at, s = a.get("do"), str(a.get("target") or ""), self.state
        if do in L.O.TOOL_VERBS or do == "end_run":
            return await super().act(a, words)
        await asyncio.sleep(CLICK_S)
        s["log"].append((do, at or a.get("keys"), a.get("text")))
        if do not in ("click", "type", "key", "wait", "open"):
            return False, "这个窗口只能点击和输入", False
        for k in KEYS.get(at, "") if do == "click" else str(a.get("text") or "") if do == "type" else "":
            s["sum"] = "" if k == "C" else s.get("sum", "") + k.replace("=", "")
            if k in "+=C":
                s["shown"] = sum(int(x) for x in s["sum"].split("+") if x.isdigit())
        return True, "已打开“计算器”" if do == "open" else "已完成", False


def check(run):
    log = run.s["log"]
    clicks, typed = sum(d[0] == "click" for d in log), [d[2] for d in log if d[0] == "type"]
    run.s["log"] = f"点 {clicks} 下，输入 {typed}，显示 {run.s.get('shown')}"
    return True if clicks > 60 and not typed and run.s.get("shown") == 465 else "没有一个个点完"


def handle(self, m, real=L.H.Host.handle):
    return real(self, dict(m, tour=True) if m.get("type") == "setup" else m)


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--rounds", type=int, default=3)
    p.add_argument("sentences", nargs="*")
    a = p.parse_args()
    L.SCENES = {f"s{n}-{i+1}": (lambda w: None, [(0, text)], check) for n, text in enumerate(a.sentences or [EXAMPLE], 1) for i in range(a.rounds)}
    L.SimEx, L.LIMIT_S, sys.argv[1:] = Calculator, 60, []
    L.H.Host.handle = handle
    for where, name in L.SHUT:
        setattr(where, name, L.shut)
    asyncio.run(L.main())
    os._exit(0)
