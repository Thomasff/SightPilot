"""The example of the first steps with the real model: whether it clicks the numbers one by one, which leaves the user time to
speak up, or types them all at once. With --teach the lesson after it: whether it goes on by itself as the user clicks what is
circled, and ends by itself. Runs as live_jobs.py does, with a pretended calculator and user.
python live_tour.py [--rounds 3] [--teach] [sentence ...]"""
import argparse
import asyncio
import os
from pathlib import Path
import sys

import live_jobs as L

EXAMPLE = "用计算器从 1 加到 30，点按钮一个一个加"   # as in app/web/src/bar/tour.ts
LESSON = "教我把计算器换成另一种类型，哪种都行，圈出来让我自己点"   # the same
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


class Pupil:
    """The user clicks what is circled, once it is waited for. Now and then what changes is something else first."""
    slips = ()   # what they do instead, one for each of the first waits

    async def wait_until(self, a, stopped):
        s = self.state
        if a.get("until") not in ("change", "text", "ask"):
            return False, "动作格式不对", None
        s["waits"] = s.get("waits", 0)+1
        await asyncio.sleep(1)
        slips = s.setdefault("slips", list(self.slips))
        at = slips.pop(0) if slips else str(next((m.get("target") for m in reversed(self.marks) if m.get("target")), ""))
        if at and not self.press(at):
            return True, "没等到，等满了 60 秒", "timeout"
        s["log"].append(("user", at))
        return True, "等到了，用时 3 秒：画面变了，已经停住", "met"


class Lesson(Pupil, Calculator):
    MODES = ("标准", "科学", "绘图", "程序员", "日期计算")
    first = "标准"

    def press(self, at):
        s = self.state
        mode = next((m for m in self.MODES if m in at), None)
        if "导航" in at:
            s["menu"] = not s.get("menu")
        elif s.get("menu") and mode:
            s["mode"], s["menu"] = mode, False
        else:
            return False
        return True

    async def view(self):
        s, mode = self.state, self.state.setdefault("mode", self.first)
        rows = ['- 窗口 "计算器"', f'  - 按钮 "{"关闭" if s.get("menu") else "打开"}导航"', f'  - 文本 "{mode} 计算器模式" = {mode}']
        if s.get("menu"):
            return "\n".join([*rows, '  - 列表 "导航菜单"', *(f'    - 列表项 "{m}{" 计算器" if m[-1] != "算" else ""}"' + ("[已选中]" if m == mode else "") for m in self.MODES)])
        return "\n".join([*rows, '  - 文本 "显示为 0"', *(f'  - 按钮 "{x}"' for x in (*(("正弦", "余弦", "平方根") if mode == "科学" else ()), "加", "等于", *DIGITS))])


class Back(Lesson):
    """As the last lesson left it."""
    first = "科学"


class Slip(Lesson):
    slips = ("", "导航", "程序员 计算器")   # the picture changed for another reason; the wrong entry


class Dialog(Pupil, L.SimEx):
    def press(self, at):
        s = self.state
        what = next((x for x in ("浅色", "深色", "保存", "重启") if x in at), None)
        if what in ("浅色", "深色"):
            s["主题"] = what
        elif what:
            s["状态"] = "已"+what
        return bool(what)


def taught(run):
    s, items = run.s, [m["item"] for m in run.sent if m["type"] == "item"]
    did = [x for x in s["log"] if x[0] in ("click", "type", "key")]
    end = next((m["status"] for m in reversed(run.sent) if m["type"] == "status"), {})
    wrong = ["替用户点了"]*bool(did) + ["等用户说"]*any(i["kind"] == "question" for i in items) + ["没结束"]*(end.get("outcome") != "ok")
    if not (s.get("mode") not in (None, "科学" if "back" in run.name else "标准", "程序员" if "slip" in run.name else None) or s["主题"] == "深色" and s["状态"] == "已保存"):
        wrong.append("没教完")
    return "、".join(wrong) or True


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
    p.add_argument("--teach", action="store_true")
    p.add_argument("sentences", nargs="*")
    a = p.parse_args()
    L.SCENES = {f"s{n}-{i+1}": (lambda w: None, [(0, text)], check) for n, text in enumerate(a.sentences or [EXAMPLE], 1) for i in range(a.rounds)}
    kinds = {}
    if a.teach:
        says = dict(lesson=(Lesson, LESSON), back=(Back, LESSON), slip=(Slip, "教我把计算器换成科学型，圈出来让我自己点"), dialog=(Dialog, "教我怎么把主题换成深色再保存，我自己点"))
        if a.sentences:   # other ways to ask for the same lesson, to compare them
            says = {f"{name}{n}": (how, text) for n, text in enumerate(a.sentences, 1) for name, how in (("lesson", Lesson), ("back", Back))}
        kinds = {f"{name}-{i+1}": how for name, how in says.items() for i in range(a.rounds)}
        L.SCENES = {name: (lambda w: None, [(0, text)], taught) for name, (_, text) in kinds.items()}
    open_ = L.Desk.open

    async def opened(self, ui, target, setup, model):
        L.SimEx = kinds.get(Path(setup["home"]).parent.parent.name, [Calculator])[0]
        return await open_(self, ui, target, setup, model)
    L.Desk.open = opened
    L.LIMIT_S, sys.argv[1:] = 60, []
    L.H.Host.handle = handle
    for where, name in L.SHUT:
        setattr(where, name, L.shut)
    asyncio.run(L.main())
    os._exit(0)
