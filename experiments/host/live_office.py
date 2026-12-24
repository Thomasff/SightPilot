"""Excel and PowerPoint through the host, on the real desktop with the real model. As live.py, and as there the user has to agree
first. LIVE_CORE as there. Works on copies of the test files in .lab/office, in an Office it starts itself: it refuses to run
beside an open one. Run: python live_office.py [--only excel,ppt]"""
import argparse
import os
from pathlib import Path
import shutil
import sys
import time

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent/"desktop")]
import live  # noqa: E402

FILES = HERE.parents[1]/".lab/office"
# What is asked, and what has to have changed in Desk.state(), nothing else. A callable is given the state before.
TASKS = dict(
    excel=[("把李娜的销售额改成 100", {"销售!D3": "100"}),
           ("把表头那一行加粗", {f"销售!{c}1.b": True for c in "ABCD"}),
           ("在 F1 里写一个公式，算出 D2 到 D4 的合计", lambda was: {"销售!F1": str(sum(int(was[f"销售!D{i}"]) for i in (3, 4))+int(was["销售!D2"]))})],
    ppt=[("把第 2 页的标题改成“季度总结”", lambda was: {next(k for k in was if k.startswith("s2.Title")): "季度总结"}),
         ("把第 1 页的标题放到最前面加上“2026 ”四个数字和一个空格", lambda was: {(k := next(k for k in was if k.startswith("s1.Title"))): "2026 "+was[k]})])


class Trial(live.Trial):
    def __init__(self, folder, office):
        self.office = office
        super().__init__(folder)

    def ours(self):
        return f"{super().ours()},{self.W.desk.pid_of(self.office.hwnd)}"

    def go(self, text):
        self.items.clear()
        self.send(type="conversation", id=None, items=[])
        self.send(type="target", hwnd=self.office.hwnd)
        self.send(type="say", text=text)
        self.until(lambda: self.status.get("task") == text and self.status.get("phase") == "working", 5)


def run(kind, folder):
    import desk
    office = desk.Desk()
    office.start()
    file = folder/("test.xlsx" if kind == "excel" else "test.pptx")
    shutil.copy(FILES/file.name, file)
    office.open(kind, file)
    try:
        t = Trial(folder, office)
        try:
            for text, want in TASKS[kind]:
                was, t0 = office.state(), time.monotonic()
                t.go(text)
                end = t.over(90)
                now = office.state()
                changed = {k: now.get(k) for k in {*was, *now} if was.get(k) != now.get(k)}
                want = want(was) if callable(want) else want
                print(kind, end == ("done", "ok") and changed == want, text, end, changed if changed != want else "", f"{time.monotonic()-t0-3.5:.0f}s", flush=True)
        finally:
            t.close()
            u = t.usage
            print("请求", len(u), *(f"{k} {sum(r[k] or 0 for r in u)}" for k in ("input", "cached", "output")), folder)
    finally:
        office.quit()


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", default=",".join(TASKS))
    import office as O
    for kind in ap.parse_args().only.split(","):
        folder = O.real.RUNS/"host"/(time.strftime("%Y%m%d-%H%M%S")+"-"+kind)
        folder.mkdir(parents=True)
        run(kind, folder)
