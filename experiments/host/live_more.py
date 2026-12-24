"""What live.py and live_commands.py leave out, on the real desktop with the real models: a window with nothing but a picture,
files, work in the background, waiting for the user. As live.py, and as there the user has to agree first. LIVE_CORE as there.
Run: python live_more.py <path to .env> [--only board,files]"""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import threading
import time

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent/"desktop")]
import live  # noqa: E402
import live_commands as C  # noqa: E402

BOARD = HERE.parent/"vision/board_window.py"


class Trial(C.Trial):
    def __init__(self, folder, env):
        # Not by the python of an environment: that starts another one, which has the window.
        self.board = subprocess.Popen([sys._base_executable, str(BOARD)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
        self.clicks = []
        threading.Thread(target=self.listen, daemon=True).start()
        super().__init__(folder, env)

    def ours(self):
        return f"{super().ours()},{self.board.pid}"

    def listen(self):
        for line in self.board.stdout:
            self.clicks.append(json.loads(line))

    def close(self):
        super().close()
        self.board.stdin.close()
        try:
            self.board.wait(5)
        except subprocess.TimeoutExpired:
            self.board.kill()

    def window(self):
        return next(h for h in self.W.desk.windows(None) if self.W.desk.pid_of(h) == self.board.pid and self.W.title(h))


def board(t):
    """Nothing in the view: the point is measured on a picture."""
    h = t.window()
    t.items.clear()
    t.send(type="target", hwnd=h)
    text = "点一下井字棋测试窗口里第二行第三格，只点一次"
    t.send(type="say", text=text)
    t.until(lambda: t.status.get("task") == text and t.status.get("phase") == "working", 5)
    end = t.over(60)
    return end == ("done", "ok") and [c["cell"] for c in t.clicks] == [5], end, t.clicks


def files(t):
    """One value changes, the rest stays as it is."""
    f = t.demo/"config.json"
    f.write_text('{\n  "port": 8080,\n  "host": "127.0.0.1",\n  "debug": true\n}\n', "utf8")
    t.answer = True
    t.go(f"把 {f} 里的端口改成 9090，别的不动")
    end = t.over(60)
    text = f.read_bytes().decode("utf8")
    return end == ("done", "ok") and text.replace("\r\n", "\n") == '{\n  "port": 9090,\n  "host": "127.0.0.1",\n  "debug": true\n}\n', end, text


def background(t):
    """A job works on files while the window is used."""
    for name, n in (("a", 3), ("b", 5), ("c", 8)):
        (t.demo/f"{name}.txt").write_text("一行\n"*n, "utf8")
    t.answer = True
    t.go(f"让后台任务去数 {t.demo} 里 a.txt、b.txt、c.txt 各有多少行，把三个数加起来，写进同一文件夹的 total.txt，只写这个数。你同时在购物清单最后加一行“苹果”")
    end = t.over(150)
    total = t.demo/"total.txt"
    t.until(total.exists, 30)
    return total.exists() and total.read_text("utf-8-sig").strip() == "16" and t.text().split()[-1] == "苹果", end, total.exists() and total.read_text("utf-8-sig"), t.text()


def wait(t):
    """It waits by itself for what the user does, and only then goes on."""
    t.go("等购物清单里出现 OK 两个字母，出现后在最后另起一行写上“收到”。出现之前什么都不要做")
    early = t.until(lambda: t.status.get("outcome"), 12)
    before = t.text()
    t.click(live.NOTE)
    desk = t.W.desk
    if not t.until(lambda: t.W.at() == t.forms[live.NOTE][1], 2):
        return False, "没有打字：窗口不在前面"
    # By its code: as a key it goes through a Chinese input method, which then takes the next Enter.
    desk.send([desk._kb(0, ord(c), 4 | up, 0) for c in "OK" for up in (0, 2)])
    end = t.over(60)
    return not early and before == t.START and end == ("done", "ok") and t.text().split()[-1] == "收到", end, before, t.text()


Trial.START = live.START
CASES = dict(wait=wait, board=board, files=files, background=background)

if __name__ == "__main__":
    os.environ.setdefault("DEEPSEEK_KEY_NAME", "DEEPSEEK_API_KEY")
    ap = argparse.ArgumentParser()
    ap.add_argument("env")
    ap.add_argument("--only", default=",".join(CASES))
    args = ap.parse_args()
    env = dict(line.strip().split("=", 1) for line in open(args.env, encoding="utf8") if "=" in line and not line.startswith("#"))
    folder = HERE.parents[1]/".lab/runs/live-more"/time.strftime("%Y%m%d-%H%M%S")
    folder.mkdir(parents=True)
    t = Trial(folder, {k: v.strip().strip('"') for k, v in env.items()})
    try:
        for name in args.only.split(","):
            t0 = time.monotonic()
            print(name, *CASES[name](t), f"{time.monotonic()-t0:.0f}s", flush=True)
    finally:
        t.close()
        print("请求", len(t.usage), *(f"{k} {sum(r[k] or 0 for r in t.usage)}" for k in ("input", "cached", "output")), folder)
