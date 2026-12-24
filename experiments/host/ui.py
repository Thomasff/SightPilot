"""The whole program on the real desktop, driven as a user would: double Ctrl, typed words, the mouse. SightPilot.exe must
be running with a key filled in. Needs an idle desktop and the user's consent. Works on a test window of ours and
Calculator. What happened is read from the conversation the program saves, what the bar shows from its UI tree."""
import argparse
import json
import subprocess
import sys
import time

from live import FORM, HERE, NOTE, START

ROOT = HERE.parent.parent
CTRL, ESC, ENTER = 0xA2, 0x1B, 0x0D


class User:
    def __init__(self, folder):
        import windows as W
        self.W, self.D, self.folder = W, W.desk, folder
        out = subprocess.run(["tasklist", "/fi", "imagename eq SightPilot.exe", "/fo", "csv", "/nh"], capture_output=True, text=True).stdout
        pids = [int(line.split('","')[1]) for line in out.splitlines() if line.startswith('"SightPilot')]
        if len(pids) != 1:
            raise SystemExit(f"SightPilot.exe: {len(pids)} running")
        self.pid = pids[0]
        self.uia = self.D.comtypes.client.CreateObject(self.D.UIA.CUIAutomation, interface=self.D.UIA.IUIAutomation)
        self.file = folder/"note.txt"
        self.file.write_bytes(START.encode("utf8"))
        script = folder/"note.ps1"
        script.write_text(FORM % dict(title=NOTE, x=200, y=260, h=420, button="yes", top="false", file=self.file), encoding="utf-8-sig")
        self.form = subprocess.Popen(["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script)],
                                     creationflags=subprocess.CREATE_NO_WINDOW)
        self.until(lambda: self.note(), 10)

    def note(self):
        return next((h for h in self.D.windows(None) if self.W.title(h) == NOTE and self.D.pid_of(h) == self.form.pid), None)

    def text(self):
        return self.file.read_bytes().decode("utf-8-sig")

    def until(self, test, s):
        end = time.monotonic()+s
        while time.monotonic() < end:
            if v := test():
                return v
            time.sleep(0.05)
        return None

    # What the program did

    def items(self):
        """The newest conversation; a file that is being written is read again."""
        for _ in range(20):
            try:
                f = max((ROOT/".lab"/"home"/"history").glob("*.json"), key=lambda p: p.stat().st_mtime)
                return json.loads(f.read_text(encoding="utf8"))["items"]
            except (OSError, ValueError):
                time.sleep(0.02)
        raise SystemExit("cannot read the conversation")

    def new(self, kind=None):
        return [i for i in self.items()[self.seen:] if kind in (None, i["kind"])]

    def shown(self):
        """Names in the bar's page, with their rectangles."""
        out = []
        for h in self.D.windows(None):
            if self.D.pid_of(h) != self.pid or not self.W.alive(h):
                continue
            try:
                found = self.uia.ElementFromHandle(h).FindAll(self.D.UIA.TreeScope_Descendants, self.uia.CreateTrueCondition())
                for k in range(found.Length):
                    e = found.GetElement(k)
                    if e.CurrentName:
                        r = e.CurrentBoundingRectangle
                        out.append((e.CurrentControlType, e.CurrentName, (r.left, r.top, r.right, r.bottom)))
            except self.D.comtypes.COMError:
                pass
        return out

    def names(self):
        return list(dict.fromkeys(n for _, n, _ in self.shown()))

    # What the user does

    def key(self, vk):
        D = self.D
        D.send([D._kb(vk, 0, D.ext(vk), 0)])
        time.sleep(0.03)
        D.send([D._kb(vk, 0, D.ext(vk) | 2, 0)])

    def twice(self, vk):
        self.key(vk)
        time.sleep(0.08)
        self.key(vk)

    def click(self, x, y, pid):
        if not self.W.is_mine((x, y), {pid}):
            raise SystemExit(f"something else is at {x}, {y}")
        self.D.click_point(x, y, extra=0)

    def click_note(self):
        r = self.D.wintypes.RECT()
        self.D.user32.GetWindowRect(self.note(), self.D.ctypes.byref(r))
        self.click(r.left+300, r.top+250, self.form.pid)

    def say(self, text):
        self.twice(CTRL)
        if not self.until(lambda: self.D.pid_of(self.W._u32.GetForegroundWindow()) == self.pid, 3):
            raise SystemExit("the bar did not take the keyboard")
        time.sleep(0.25)
        D = self.D
        for c in text:
            if D.pid_of(self.W._u32.GetForegroundWindow()) != self.pid:
                raise SystemExit("the bar lost the keyboard")
            D.send([D._kb(0, ord(c), 4, 0), D._kb(0, ord(c), 6, 0)])
            time.sleep(0.01)
        time.sleep(0.1)
        self.key(ENTER)

    def go(self, text):
        self.click_note()
        time.sleep(0.4)
        self.seen = len(self.items())
        self.say(text)
        return self.until(lambda: self.new("user"), 5)

    def acted(self, n, s=40):
        return self.until(lambda: len(self.new("step")) >= n, s)

    def over(self, s=45):
        """What was added, once nothing has been for 5 s: a task may end without a word."""
        end, last, since = time.monotonic()+s, None, time.monotonic()
        while time.monotonic() < end and time.monotonic()-since < 5:
            if (now := len(self.new())) != last:
                last, since = now, time.monotonic()
            time.sleep(0.1)
        return [(i["kind"], i.get("text")) for i in self.new()]


def correct(u):
    """Changed halfway, typed into the bar."""
    u.go("用计算器算 15 乘 16，算完把结果写到购物清单的最后一行")
    u.acted(2)
    u.say("不对，是 15 乘 18")
    said = u.over()
    return u.text().split()[-1] == "270" and "240" not in u.text(), u.text(), said


def refuse(u):
    """The confirmation, answered no with the mouse."""
    before = u.text()
    u.go("点一下购物清单窗口里的“删除全部”按钮")
    no = u.until(lambda: next((r for t, n, r in u.shown() if n == "只能用鼠标点"), None), 40)
    if not no:
        return False, "no confirmation", u.names(), u.new()
    names = u.names()
    r = next((r for t, n, r in u.shown() if t == u.D.UIA.UIA_ButtonControlTypeId and n == "不同意"), None)
    if not r:
        return False, "no button found", names
    u.click((r[0]+r[2])//2, (r[1]+r[3])//2, u.pid)
    said = u.over()
    return u.text() == before and bool(before), names, said


FRUIT = "在购物清单最后面依次加上：苹果、香蕉、橙子、葡萄、西瓜、桃子、梨、草莓，每个一行，每个水果单独输入一次"


def takeover(u):
    """The user's click pauses, and it goes on by itself after a while."""
    u.go(FRUIT)
    u.acted(2)
    u.click_note()
    time.sleep(0.3)
    n, names = len(u.new("step")), u.names()
    time.sleep(0.9)
    held = len(u.new("step")) == n
    on = u.acted(n+1, 30)
    said = u.over()
    return held and bool(on), names, u.text(), said


def stop(u):
    """Esc twice."""
    u.go(FRUIT.replace("最后面", "最后面再"))
    u.acted(2)
    u.twice(ESC)
    time.sleep(0.4)
    was, n, names = u.text(), len(u.new("step")), u.names()
    time.sleep(4)
    return u.text() == was and len(u.new("step")) == n, names, u.text(), [(i["kind"], i.get("text")) for i in u.new()]


CASES = dict(correct=correct, refuse=refuse, takeover=takeover, stop=stop)

if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", default=",".join(CASES))
    args = ap.parse_args()
    sys.stdout.reconfigure(encoding="utf8")
    folder = ROOT/".lab"/"runs"/"host"/time.strftime("ui-%Y%m%d-%H%M%S")
    folder.mkdir(parents=True)
    u = User(folder)
    try:
        for name in args.only.split(","):
            t0 = time.monotonic()
            print(name, *CASES[name](u), f"{time.monotonic()-t0:.0f}s", sep="\n  ", flush=True)
    finally:
        u.form.kill()
