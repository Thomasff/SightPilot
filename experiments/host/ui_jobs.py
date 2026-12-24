"""Work in the background with the whole program on the real desktop, driven as a user would (see ui.py). Needs an idle desktop
and the user's consent. The program is built into a folder of its own with its own settings, and its core is held to the test
window: it is never told of the user's other windows, not even their titles.
python ui_jobs.py --prepare      builds it into .lab\\deskui and gives it the key of DEEPSEEK_KEY_NAME
python ui_jobs.py [scene ...]    runs scenes, then ends the program and takes the test window away"""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import time

import live
import ui

ROOT = Path(__file__).resolve().parents[2]
BASE = ROOT/".lab"/"deskui"          # stands in for the project's folder: the program finds its core and pages from here
HOME, WORK, OTHER = BASE/"home", BASE/"work", BASE/"other"
EXE = BASE/"artifacts/bin/Shell/debug/SightPilot.exe"
IDLE_S = 45                          # the user must have left the keyboard and mouse alone this long
CORE = '''"""The real core, held to the test window. Written by ui_jobs.py."""
import os, sys
from pathlib import Path
sys.path[:0] = [r"%(real)s", r"%(real)s\\\\..\\\\desktop"]
import host as H
import executor as X
import windows as W
PID = Path(__file__).with_name("window.pid")
def ours(h):
    try:
        return bool(h) and W.desk.pid_of(h) == int(PID.read_text())
    except (OSError, ValueError):
        return False
mains, front, title, window, intruder = W.main_windows, W.front_window, W.title, X.LiveEx.window, X.LiveEx.intruder
W.main_windows = lambda mine=(): [h for h in mains(mine) if ours(h)]
def held_front(mine=()):
    h = front(mine)
    return h if ours(h) else next(iter(W.main_windows(mine)), None)
def held_window(self, h):
    if h and not ours(h):
        raise ValueError("这次测试不能操作这个窗口")
    return window(self, h)
async def held_intruder(self):
    h = await intruder(self)
    return h if ours(h) else None
def no(*a, **k):
    raise OSError("not in this test")
W.front_window, W.title = held_front, lambda h: title(h) if ours(h) else "别的窗口"
X.LiveEx.window, X.LiveEx.intruder = held_window, held_intruder
W.Apps.start = W.browse = W.screenshot = no
H.asyncio.run(H.main())
os._exit(0)
'''
SETUP = '''const [port, env, keyName, work] = process.argv.slice(2);
const { readFileSync } = await import("node:fs");
const v = Object.fromEntries(readFileSync(env, "utf8").split(/\\r?\\n/).filter((l) => l.includes("=") && !l.startsWith("#")).map((l) => [l.slice(0, l.indexOf("=")).trim(), l.slice(l.indexOf("=") + 1).trim().replace(/^["']|["']$/g, "")]));
const s = new WebSocket(`ws://localhost:${port}/ws`, { headers: { Origin: "http://localhost" } });
await new Promise((ok, no) => ((s.onopen = ok), (s.onerror = no)));
let req = 0;
const ask = (m) => new Promise((ok) => {
  const id = ++req;
  s.addEventListener("message", (e) => { const r = JSON.parse(e.data); if (r.type === "reply" && r.req === id) ok(r); });
  s.send(JSON.stringify({ ...m, req: id }));
});
for (const m of [{ type: "settings.key", key: v[keyName] }, { type: "settings.quick", name: "qwen4-35b-a3b", url: v.QWEN_API_URL, key: v.QWEN_API_KEY },
  { type: "settings.set", patch: { welcomed: true, trustedDirs: [work] } }]) {
  const r = await ask(m);
  console.log(m.type, r.error ?? "ok");
}
s.close();
process.exit(0);
'''


def prepare():
    if HOME.exists():   # of an earlier run of this script; with these two folders there no samples are put in
        shutil.rmtree(HOME)
    for d in (BASE/"experiments/host", BASE/".lab", WORK, OTHER, HOME/"history", HOME/"memory"):
        d.mkdir(parents=True, exist_ok=True)
    for link, to in ((BASE/"app", ROOT/"app"), (BASE/".lab/env", ROOT/".lab/env")):
        if not link.exists():
            subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(to)], check=True, stdout=subprocess.DEVNULL)
    (BASE/"experiments/host/host.py").write_text(CORE % dict(real=ROOT/"experiments/host"), "utf8")
    env = dict(os.environ, NUGET_PACKAGES=str(ROOT/".lab/cache/nuget"))
    for part in ("Serve", "Shell"):
        r = subprocess.run(["dotnet", "build", str(ROOT/"app/src"/part), "-v", "q", "-nologo", f"-p:ArtifactsPath={BASE/'artifacts'}"], env=env, capture_output=True, text=True, encoding="utf8", errors="replace")
        print(part, "built" if r.returncode == 0 else r.stdout[-1500:])
    r = subprocess.run(["npx.cmd", "vite", "build", "--outDir", str(BASE/".lab/frontend/web"), "--emptyOutDir", "--logLevel", "error"], cwd=ROOT/"app/web", capture_output=True, text=True, encoding="utf8", errors="replace")
    print("pages", "built" if r.returncode == 0 else r.stderr[-1500:])
    serve = subprocess.Popen([str(BASE/"artifacts/bin/Serve/debug/SightPilot.Serve.exe"), "--home", str(HOME), "--port", "5291"], stdout=subprocess.PIPE)
    try:
        serve.stdout.readline()
        script = BASE/"setup.mjs"
        script.write_text(SETUP, "utf8")
        subprocess.run(["node", str(script), "5291", str(ROOT/".env"), os.environ.get("DEEPSEEK_KEY_NAME", "DEEPSEEK_API_KEY"), str(WORK)], check=True)
    finally:
        serve.kill()


def fresh():
    """The files as they are at the start of a scene."""
    for d in (WORK, OTHER):
        for f in d.glob("**/*"):
            if f.is_file():
                f.unlink()
    (WORK/"notes").mkdir(exist_ok=True)
    (WORK/"app.ini").write_text("[net]\nport=8080\nhost=a\n", "utf8")
    for i in range(1, 7):
        (WORK/f"notes/day{i}.md").write_text(f"# 第 {i} 天\n\n" + "".join(f"- 记录 {n}：今天处理了第 {n} 件事，耗时 {n*i} 分钟。\n" for n in range(1, 25)) + f"- 花费：{i*13} 元\n", "utf8")


class User(ui.User):
    def __init__(self, folder):
        self.folder, self.at = folder, time.monotonic()
        self.start()
        super().__init__(folder)
        self.ready()
        (BASE/"experiments/host/window.pid").write_text(str(self.form.pid))
        self.since = 0

    def start(self):
        """Not by way of the shell's own window list: only the program we started counts."""
        env = dict(os.environ, TEMP=str(BASE/"temp"), TMP=str(BASE/"temp"))
        (BASE/"temp").mkdir(exist_ok=True)
        self.exe = subprocess.Popen([str(EXE), "--home", str(HOME)], env=env)
        self.pid = self.exe.pid
        time.sleep(2)

    def ready(self):
        """The page takes a while, most of all the first time."""
        self.twice(ui.CTRL)
        if not self.until(lambda: any("对 SightPilot 说" in n for _, n, _ in self.shown()), 25):
            raise SystemExit("the bar did not come up")
        time.sleep(1)
        self.twice(ui.ESC)
        time.sleep(0.5)

    def items(self):
        """Of the conversation the scene is about: the newest one, by name."""
        for _ in range(20):
            try:
                files = sorted((HOME/"history").glob("*.json"))
                return json.loads(files[-1].read_text("utf8"))["items"] if files else []
            except (OSError, ValueError):
                time.sleep(0.02)
        raise SystemExit("cannot read the conversation")

    def new(self, kind=None):
        return [i for i in self.items() if i["at"] >= self.since and kind in (None, i["kind"])]

    def note(self):
        return next((h for h in self.D.windows(None) if self.W.title(h) == ui.NOTE and self.D.pid_of(h) == self.form.pid), None)

    def say_(self, what):
        print(f"   {time.monotonic()-self.at:6.1f}  {what}", flush=True)

    def button(self, *names):
        """The first button whose name begins like one of these."""
        kind = self.D.UIA.UIA_ButtonControlTypeId
        for t, n, r in self.shown():
            if t == kind and n.startswith(names) and r[2] > r[0] and self.W.is_mine(((r[0]+r[2])//2, (r[1]+r[3])//2), {self.pid}):
                return n, r
        return None

    def press(self, *names, s=30, unfold=True):
        end, opened = time.monotonic()+s, 0
        while time.monotonic() < end:
            if hit := self.button(*names):
                time.sleep(0.8)   # some work only a moment after they are seen, and the bar may still be moving
                n, r = self.button(*names) or hit
                self.click((r[0]+r[2])//2, (r[1]+r[3])//2, self.pid)
                self.say_(f"按了“{n}”")
                return True
            if unfold and time.monotonic() > opened+3 and (more := self.button("展开对话")):
                r = more[1]
                self.click((r[0]+r[2])//2, (r[1]+r[3])//2, self.pid)
                opened = time.monotonic()
            time.sleep(0.2)
        self.say_(f"没有出现 {names}，现在有 {[n for t, n, r in self.shown() if n][:40]}")
        return False

    def sees(self, *texts, s=30):
        return self.until(lambda: next((n for _, n, _ in self.shown() if any(x in n for x in texts)), None), s)

    def ask(self, text):
        """Said to the assistant, from the test window."""
        fresh()
        self.click_note()
        time.sleep(0.4)
        self.since = 1000*time.time()
        self.say_(f"说：{text}")
        self.say(text)
        if not self.until(lambda: self.new("user"), 5):
            raise SystemExit(f"nothing was sent; the bar shows {[n for _, n, _ in self.shown()][:30]}")

    def new_talk(self):
        self.twice(ui.ESC)   # whatever is still under way
        time.sleep(1.5)
        self.twice(ui.CTRL)
        time.sleep(0.6)
        self.press("新对话", s=6)
        self.twice(ui.ESC)
        time.sleep(0.5)

    def tell(self):
        for i in self.new():
            print("      ", i["kind"], str(i.get("text") or i.get("title") or "")[:200].replace("\n", " "), [f["op"]+" "+f["state"] for f in i.get("files") or []] or "")


def ini():
    return (WORK/"app.ini").read_text("utf8")


def together(u):
    """Files in the background while the window is worked on."""
    u.ask(f"让后台把 {WORK}\\notes 里六天的记录写成一份汇总 {WORK}\\summary.md，每天的花费都写上，最后写合计。同时在购物清单最后加一行：酸奶")
    shown = u.sees("后台有", s=25)
    u.say_(f"状态条：{shown}")
    ok = u.until(lambda: (WORK/"summary.md").exists() and u.new("result"), 75)
    time.sleep(1)
    return bool(ok) and "273" in (WORK/"summary.md").read_text("utf8") and "酸奶" in u.text() and bool(shown)


def straight(u):
    """The user leaves the computer alone: it goes on by itself."""
    u.ask(f"让后台把 {WORK}\\app.ini 的端口改成 7070，改完以后在购物清单最后加一行：端口已换")
    done = u.until(lambda: "端口已换" in u.text(), 60)
    return bool(done) and "7070" in ini()


def follow(u):
    """The user uses the computer meanwhile: asked before the window is touched. Then the change is taken back and made again."""
    u.ask(f"让后台把 {WORK}\\app.ini 的端口改成 9090，改完以后在购物清单最后加一行：端口好了")
    u.until(lambda: "9090" in ini(), 40)
    u.click_note()
    asked = u.sees("要接着", s=30)
    before = u.text()
    u.say_(f"问：{asked}")
    went = asked and u.press("继续")
    done = u.until(lambda: "端口好了" in u.text(), 40)
    ok = "9090" in ini() and "端口好了" not in before
    time.sleep(4)
    back = u.press("撤回对 app.ini") and u.until(lambda: "8080" in ini(), 5)
    again = back and u.press("恢复对 app.ini") and u.until(lambda: "9090" in ini(), 5)
    u.say_(f"撤回 {bool(back)}，恢复 {bool(again)}")
    return all((went, done, ok, back, again))


def question(u):
    """Asked by the background, answered by the user in the bar."""
    u.ask(f"让后台给 {WORK}\\app.ini 加上一行版本号 version=。版本号只有我知道，让它直接来问我")
    asked = u.sees("版本号", s=50) and u.until(lambda: u.button("回答"), 50) or u.new("question")
    u.say_(f"问了：{bool(asked)} {[n for _, n, _ in u.shown() if '版本' in n][:3]}")
    if u.button("回答"):
        u.press("回答")
        time.sleep(0.5)
        u.write("5.6.7")
        u.key(ui.ENTER)
    else:
        u.say("5.6.7")
    return bool(asked) and bool(u.until(lambda: "5.6.7" in ini(), 45))


LONG = f"让后台把 {WORK}\\notes 里的六个文件一个一个地处理：每个都先读完，再把标题下面加一段三句话的小结，然后检查，再做下一个"


def notes():
    """A file that is just being replaced is read again."""
    for _ in range(20):
        try:
            return [f.read_text("utf8") for f in sorted(WORK.glob("notes/*.md"))]
        except OSError:
            time.sleep(0.02)
    raise SystemExit("cannot read the notes")


def summed():
    """Which of them have something below the heading."""
    return [len(t.split("- 记录")[0]) > 25 for t in notes()]


def halt(u):
    """Esc twice while only the background is at work."""
    u.ask(LONG)
    busy = u.until(lambda: any(summed()), 60)
    u.click_note()
    time.sleep(0.5)
    u.twice(ui.ESC)
    time.sleep(1.5)
    was = notes()
    time.sleep(8)
    now = notes()
    u.say_(f"停之前改过 {bool(busy)}，停后又变了 {was != now}")
    return bool(busy) and was == now and not u.sees("停止 ", s=1)


def typing(u):
    """Nothing is written while the user is in the box."""
    u.ask(LONG)
    u.until(lambda: any(summed()), 60)
    u.twice(ui.CTRL)
    time.sleep(0.4)
    u.write("等")
    time.sleep(1.5)
    was = notes()
    time.sleep(7)
    held = was == notes()
    u.key(0x08)
    u.click_note()   # out of the box: as long as the caret is in it, more may be coming
    ok = u.until(lambda: was != notes(), 40)
    u.say_(f"有草稿时没动文件 {held}，清空后接着做 {bool(ok)}")
    return held and bool(ok)


def reopen(u):
    """The program ends in the middle; opened again, it goes on when told to."""
    u.ask(LONG)
    u.until(lambda: any(summed()), 60)
    u.exe.kill()
    u.exe.wait()
    time.sleep(3)
    was = notes()
    u.start()
    u.ready()
    still = was == notes()
    u.twice(ui.CTRL)
    time.sleep(0.5)
    left = u.press("接着做", s=15)   # in the panel of the new conversation the program opens with
    done = left and u.until(lambda: any(i["kind"] == "result" for i in u.new()), 100)
    u.say_(f"没自己接着做 {still}，接着做完 {bool(done)}")
    return still and left and bool(done) and all(summed())


def trust(u):
    """A place that is not trusted: asked by the background, allowed once."""
    u.ask(f"让后台在 {OTHER} 里新建一个 hi.txt，写上：你好")
    asked = u.sees("hi.txt", s=40) and u.until(lambda: u.button("同意", "允许", "只允许", "这一次"), 40)
    u.say_(f"弹窗的按钮：{[n for t, n, _ in u.shown() if t == u.D.UIA.UIA_ButtonControlTypeId]}")
    if not asked:
        return False
    before = (OTHER/"hi.txt").exists()
    u.press(asked[0], unfold=False)
    ok = u.until(lambda: (OTHER/"hi.txt").exists(), 20)
    return bool(ok) and not before and "你好" in (OTHER/"hi.txt").read_text("utf8")


def write(self, text):
    D = self.D
    for c in text:
        if D.pid_of(self.W._u32.GetForegroundWindow()) != self.pid:
            raise SystemExit("the bar lost the keyboard")
        D.send([D._kb(0, ord(c), 4, 0), D._kb(0, ord(c), 6, 0)])
        time.sleep(0.01)


User.write = write
SCENES = dict(together=together, straight=straight, follow=follow, question=question, halt=halt, typing=typing, reopen=reopen, trust=trust)


def used(since):
    out = {}
    for f in (HOME/"usage").glob("*.jsonl"):
        for line in f.read_text("utf8").splitlines():
            r = json.loads(line)
            if r.get("at", 0) >= since and r.get("input") is not None:
                u = out.setdefault(r.get("purpose") or "?", [0, 0, 0, 0])
                for k, v in enumerate((1, r["input"], r.get("cached") or 0, r.get("output") or 0)):
                    u[k] += v
    return out


def main():
    sys.stdout.reconfigure(encoding="utf8")
    if "--prepare" in sys.argv:
        return prepare()
    import windows as W
    end = time.monotonic()+2*IDLE_S
    while (idle := time.monotonic()-W.last_input()) < IDLE_S:
        if time.monotonic() > end:
            raise SystemExit(f"the computer was used {idle:.0f} s ago: not started")
        time.sleep(1)
    folder = ROOT/".lab/runs/host"/time.strftime("jobs-ui-%Y%m%d-%H%M%S")
    folder.mkdir(parents=True)
    u = User(folder)
    try:
        for name in [a for a in sys.argv[1:] if a in SCENES] or list(SCENES):
            t, since = time.monotonic(), 1000*time.time()
            print(f"\n== {name}", flush=True)
            try:
                ok = SCENES[name](u)
            except (SystemExit, OSError) as err:
                ok = f"停在：{err}"
            print(f"== {name}：{'通过' if ok is True else '没通过 ' + str(ok)}，{time.monotonic()-t:.0f} 秒，次数/输入/缓存/输出 {used(since)}", flush=True)
            u.tell()
            u.new_talk()
    finally:
        u.form.kill()
        u.exe.kill()
        shutil.copytree(HOME/"history", folder/"history", dirs_exist_ok=True)
        print("\n记录在", folder)


if __name__ == "__main__":
    main()
