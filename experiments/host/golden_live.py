"""Made-up tasks in a made-up desktop: what executor.LiveEx says, asks and sends there, for the C# core to be checked against
(app/src/AgentTests, ExecutorReviewTest). Run it again whenever executor.py or office.py change. No real window is read or
touched. python golden_live.py [seed] [folder] [how many]"""
import asyncio
from concurrent.futures import Future, ThreadPoolExecutor
import json
from pathlib import Path
import random
import re
import sys
import tempfile
import threading

from PIL import Image

import executor as X
import until
from tools import Tools

O, W, desk = X.O, X.W, X.desk
OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
PACE = dict(AIM_WAIT=0, DRAWN_S=0, HOVER_S=0, LATE_S=0.02, MENU_S=0, PEEK_S=0)
UNTIL = dict(STILL_S=0.03, ASK_STILL_S=0.03, POLL_S=0.01, IDLE_S=0.01, STALL_S=0.15, TREE_S=1000, APPEAR_S=0, ASK_GAP_S=0.02, ASK_MOVING_S=0.1)
MINE = {900}


class Node:
    def __init__(self, n, parent):
        self.name, self.type, self.ctype, self.rect, self.texty, self.value, self.states = n[0], n[1], n[2], tuple(n[3]), n[4], n[5], n[6]
        self.parent, self.doc, self.el, self.secret, self.depth = parent, None, None, False, 0


class World:
    """The desktop of one task. Everything that goes out or is asked is noted, and may be followed by an event."""

    def __init__(self, s, home):
        self.s, self.home, self.log, self.snaps, self.asked, self.calls = s, home, [], 0, 0, {}
        self.wins = {w["h"]: dict(w) for w in s["windows"]}
        self.order = [w["h"] for w in s["windows"] if not w["hidden"]]
        self.lines, self.fields, self.told = s["lines"], s["fields"], []

    def there(self, h):
        return h in self.order

    def get(self, h, key, other):
        return self.wins[h][key] if self.there(h) else other

    def note(self, *what):
        self.log.append(json.loads(json.dumps(what)))
        self.happen("note", len(self.log))
        self.happen(what[0], sum(x[0] == what[0] for x in self.log))

    def happen(self, kind, n):
        for on, at, what in self.s["events"]:
            if (on, at) == (kind, n):
                self.event(*what)

    def event(self, what, *a):
        if what == "halt":
            desk.HALT.set()
        elif what == "close":
            self.order = [h for h in self.order if h != a[0]]
        elif what == "front":
            self.raise_(a[0])
        elif what == "set":
            self.wins[a[0]][a[1]] = a[2]
        elif what == "lines":
            self.lines = a[0]
        elif what == "fields":
            self.fields = a[0]
        elif what == "file":
            p = self.home/a[0]
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(a[1], "utf8", newline="\n")

    def raise_(self, h):
        self.order = [h, *(x for x in self.order if x != h)]

    # windows.py and desk.py
    def main(self, mine=()):
        return [h for h in self.order if not self.wins[h]["owner"] and self.wins[h]["pid"] not in mine]

    def at(self, point=None):
        if point is None:
            return self.order[0] if self.order else 0
        return next((h for h in self.order if inside(self.wins[h]["frame"], *point)), 0)

    def opened(self, before, was, mine=(), stop=lambda: False, page=""):
        if stop():
            return None
        now = self.main(mine)
        return next((h for h in now if h not in before), None) or (now[0] if now and page and self.wins[now[0]]["exe"] == page else None)

    def shows(self, key):
        h = self.s["starts"].get(key)
        if h:
            self.raise_(h)

    def browse(self, url):
        if "\0" in url:   # as os.startfile
            raise ValueError("embedded null character")
        self.note("browse", url)
        self.shows("page")

    def screenshot(self, rect):
        self.snap()
        return Image.new("RGB", (rect[2]-rect[0], rect[3]-rect[1]), (77, 77, 77))

    def snap(self):
        self.snaps += 1
        self.happen("snap", self.snaps)

    # the interface
    def allow(self, *card):
        self.note("allow", *trimmed(card))
        ok = self.s["answers"][self.asked % len(self.s["answers"])]
        self.asked += 1
        return ok

    def notice(self, text):
        self.note("notice", text)

    def mark(self, rect, text, many=None):
        self.note("mark", rect, text, many)

    def unmark(self):
        self.note("unmark")

    def hold_marks(self, on):
        self.note("hold", on)

    def way(self, points):
        self.note("way", points)
        f = Future()
        if self.s["way"] is not None:
            f.set_result(self.s["way"])
        return f

    def back(self, way, stay=False):
        self.note("back", stay)

    async def judge(self, messages, think):
        text = "".join(c["text"] for c in messages[0]["content"] if c["type"] == "text")
        n = self.calls[text] = self.calls.get(text, 0)+1
        self.told.append(text[-120:])
        raw = self.s["judge"][(len(text)+n) % len(self.s["judge"])]
        if raw is None:
            await asyncio.sleep(1)
        return dict(raw=raw or "")


def trimmed(card):
    """Without the arguments at the end that say nothing."""
    card = list(card or ())
    while card and card[-1] is None:
        card.pop()
    return card


def inside(r, x, y):
    return r[0] <= x < r[2] and r[1] <= y < r[3]


class Desk:
    def __init__(self, world, h):
        self.w, self.hwnd = world, h

    def tops(self):
        return [self.hwnd] + [h for h in self.w.order if self.w.wins[h]["owner"] == self.hwnd]

    def ahead(self, h):
        return bool(h) and (h == self.hwnd or self.w.there(h) and self.w.wins[h]["owner"] == self.hwnd)

    def front(self):
        if not self.w.there(self.hwnd):
            raise ValueError("这个窗口已经关了，未执行")
        if self.ahead(self.w.at()):
            return
        desk.check_halt()
        self.w.note("front", self.hwnd)
        if self.w.wins[self.hwnd]["stuck"]:
            raise ValueError("没能把这个窗口切到前面，未执行")
        self.w.raise_(self.hwnd)

    def frame_rect(self, h=None):
        return tuple(self.w.get(h or self.hwnd, "frame", (0, 0, 0, 0)))

    window_rect = frame_rect

    def title_height(self):
        return 10

    def capture(self, h=None):
        h = h or self.hwnd
        if not self.w.there(h):
            raise ValueError("截图失败")
        l, t, r, b = frame = self.frame_rect(h)
        shade = self.w.wins[h]["shade"]
        img = Image.new("RGB", (r-l, b-t), (shade, shade, shade))
        for x0, y0, x1, y1, c in self.w.wins[h]["spots"]:
            img.paste((c, c, c), (x0, y0, x1, y1))
        self.w.snap()
        return img, frame

    def read(self):
        out = []
        for n in self.w.get(self.hwnd, "nodes", []):
            out.append(Node(n, out[n[7]] if n[7] is not None else None))
        return out

    def goes(self, points, stay, last, *what):
        self.front()
        with self.aside(points, stay):
            self.front()
            if last:
                last()
            desk.check_halt()
            self.w.note(*what)

    def click(self, n, double=False, right=False, mods=()):
        self.goes([(n.rect[0], n.rect[1])], False, None, "click", n.name, double, right, mods or ())
        return "double" if double else "mouse"

    def click_at(self, x, y, double=False, right=False, mods=(), last=None):
        self.goes([(x, y)], False, last, "click_at", x, y, double, right, mods or ())

    def wheel(self, x, y, notches, sideways=False, mods=()):
        self.goes([(x, y)], False, None, "wheel", x, y, notches, sideways, mods or ())

    def hover(self, x, y):
        self.goes([(x, y)], True, None, "hover", x, y)

    def drag(self, x0, y0, x1, y1, mods=(), last=None):
        self.goes([(x0, y0), (x1, y1)], False, last, "drag", x0, y0, x1, y1, mods or ())

    def select(self, n, text, nth=None):
        self.front()
        self.w.note("select", n.name, text, nth)

    def type(self, text):
        self.front()
        desk.check_halt()
        if self.in_password() is True:
            raise ValueError("密码框")
        self.w.note("type", text)

    def keys(self, combo):
        self.front()
        desk.check_halt()
        self.w.note("keys", combo)

    def focus_path(self):
        self.front()
        return self.w.wins[self.hwnd]["focus"]

    def focused(self):
        self.front()
        kind, names = self.w.wins[self.hwnd]["items"]
        return kind, names

    def pressed(self):
        self.front()
        return self.w.wins[self.hwnd].get("button")

    def in_password(self):
        return self.w.get(self.hwnd, "password", None)


class Reader:
    broken = None

    def __init__(self, world):
        self.w = world

    def warm(self):
        pass

    def read(self, img):
        return json.loads(json.dumps(self.w.lines))


class Apps:
    def __init__(self, world):
        self.w = world

    def find(self, name):
        return [tuple(x) for x in self.w.s["apps"].get(name, [])]

    def near(self, name):
        return ["计算器"]

    def start(self, ident):
        self.w.note("start", ident)
        self.w.shows(ident)


def patch(world):
    """The made-up desktop in place of the real one."""
    desk.HALT.clear()
    for k, v in PACE.items():
        setattr(O, k, v)
    O.SEND_READ_S = 0.5
    for k, v in UNTIL.items():
        setattr(until, k, v)
    X.WAY_S = 0.05
    exe = lambda h: world.get(h, "exe", "")
    title = lambda h: world.get(h, "title", "")
    desk.exe_of, desk.pid_of, desk.windows = exe, lambda h: world.get(h, "pid", 0), lambda cls: list(world.order)
    desk.foreground, desk.flyout, desk.click_through = world.at, lambda h: world.get(h, "menu", False), lambda h: False
    desk.desktop_rect = lambda: (0, 0, 640, 400)
    desk.cover = lambda img, fields, rect: None
    O.title = lambda h: title(h)[:199]
    O.DeskEx.in_popup = lambda self, n: n.type == "弹窗按钮"
    O.pixels.Reader = lambda: Reader(world)
    W.Window = lambda base, h: Desk(world, h)
    W.title, W.alive, W.at, W.opened, W.browse, W.screenshot = title, world.there, world.at, world.opened, world.browse, world.screenshot
    W.elevated, W.ours_near = lambda h: world.get(h, "locked", False), lambda points, mine: world.s["near"]
    W.main_windows, W.front_window = lambda mine=(): world.main(mine), lambda mine=(): next(iter(world.main(mine)), None)
    W.screen_of, W.default_browser = lambda h: (0, 0, 640, 400), lambda: "chrome"
    W.password_fields = lambda base, rect, mine: [tuple(f) for f in world.fields]
    until.alive, until.minimised, until.holding, until.pointer = world.there, lambda h: False, lambda: False, lambda: (5, 5)
    until.takes_over = lambda h: True


def guides(app, title):
    return {"聊天": "聊天的做法"} if app == "weixin" else {}


async def step(e, world, kind, a):
    if kind == "act":
        return await e.act(a, ["做事"])
    if kind == "list":
        out = []
        await e.begin(a)
        for i, x in enumerate(a):
            why = await e.intruder() if i else None
            out.append(why or await e.act(x, ["做事"]))
            if why or not out[-1][0]:
                break
        e.finish()
        await e.drain()
        return out
    if kind == "tell":
        view, moved, pictures = await e.view(), await e.motion(), await e.picture()
        return view, moved, len(pictures or ()), await e.changes()
    if kind == "mark":
        return await e.mark(a)
    if kind == "spot":
        return e.spot(a)
    if kind == "touch":
        said = e.touch(a[0], tuple(a[1]) if isinstance(a[1], list) else a[1])
        if e.peeking:
            await asyncio.wait({e.peeking})
        return said, e.elsewhere(a[0], tuple(a[1]) if isinstance(a[1], list) else a[1])
    if kind == "named":
        return await e.named(a)
    if kind == "wait":
        return await e.wait_until(a, lambda: False)
    if kind == "where":
        return e.where(), await e.away(), await e.intruder(), await e.drifted()
    if kind == "preview":
        return trimmed(e.preview(a))
    if kind == "resume":
        return e.resume()
    if kind == "happen":
        return world.event(*a)
    if kind == "fold":
        return e.fold(a)


def fill(o, home):
    """Paths under the memory folder stand as {home}."""
    if isinstance(o, str):
        return o.replace("{home}", str(home))
    if isinstance(o, list):
        return [fill(x, home) for x in o]
    return {k: fill(v, home) for k, v in o.items()} if isinstance(o, dict) else o


def play(s):
    with tempfile.TemporaryDirectory() as top:
        home = Path(top).resolve()/"a"/"b"
        for name, text in s["files"].items():
            (home/name).parent.mkdir(parents=True, exist_ok=True)
            (home/name).write_text(text, "utf8", newline="\n")
        world = World(s, home)
        patch(world)
        out = []

        async def go():
            pool = ThreadPoolExecutor(1)
            tools = Tools([home], protected=[home/"rules"])
            e = X.LiveEx(pool, None, s["start"], world, tools, home, world.judge, Apps(world), MINE, ("机密",), guides=guides)
            out.append(e.actions_doc[-1500:])
            for kind, a in s["steps"]:
                a = fill(a, home)
                try:
                    out.append(await step(e, world, kind, a))
                except Exception as err:
                    out.append("raised")
                    out.append(type(err).__name__)
                    break
            await e.drain()
            out.append(dict(log=world.log, told=sorted(world.told), asks=e.asks, notices=e.notices, hwnd=e.d.hwnd or 0, worked=e.worked, typed=e.typed,
                            sparse=e.sparse, want=e.want_shot, pics=[[list(r), list(z), h if isinstance(h, int) else -1] for r, z, h in e.pics.values()],
                            shots=len(e.shots), images=len(e.images), marks=[m["placed"] for m in e.marks], agreed=sorted(map(list, e.agreed)),
                            judged=sorted(json.dumps({k: j.get(k) for k in ("name", "kind", "on", "match", "seen")}) for j in e.judged),
                            rules=e.rules, watch=e.watch is not None, eyed=e.eyed is not None, late=e.late, since=e.since is not None,
                            recalled=list(e.recalled), guided=list(e.guided), halt=desk.HALT.is_set()))
            pool.shutdown()
        asyncio.run(go())
        out.append({p.relative_to(home).as_posix(): p.read_bytes().decode("utf8") for p in sorted(home.rglob("*")) if p.is_file()})
        text = json.dumps(out, sort_keys=True)
        text = re.sub(r"(\\u7528\\u65f6|\\u7b49\\u6ee1\\u4e86|\\u7b49\\u4e86) \d+ (?=\\u79d2)", r"\1 ", text)   # how many seconds a wait took
        return json.loads(text.replace(json.dumps(str(home))[1:-1].replace("\\", "\\\\"), "{home}").replace(json.dumps(str(home))[1:-1], "{home}"))


# ---------- made-up tasks ----------

def made(r):
    exes = ["excel", "weixin", "chrome", "notepad", "mspaint", "windowsterminal"]
    names = ["确定", "发送", "删除", "关闭", "列表", "正文", "D3", "回收站", "运行", "名称框", "机密文件", "普通", "提交订单", "加", "加"]

    def rect():
        l, t = r.randrange(0, 200, 10), r.randrange(0, 120, 10)
        return [l, t, l+r.randrange(0, 90, 10), t+r.randrange(0, 60, 10)]

    def nodes():
        out = []
        for i in range(r.choice([0, 2, 5, 18])):
            out.append([r.choice(names), r.choice(["按钮", "编辑", "列表项目", "弹窗按钮", "工具提示"]), r.choice([50000, 50004, 50007, 50020, 50029]), rect(),
                        r.random() < 0.4, r.choice(["", "内容", "机密的内容"]), r.choice([[], [], [], ["不可用"], ["焦点"], ["已选"]]), r.choice([None, r.randrange(i)]) if i else None])
        return out

    def button():
        return [r.choice(["删除", "删除\n全部", "发送", "关闭", "加粗", "下一步", "确定"]), r.random() < 0.3]

    def spots():
        return [[*rect(), r.randrange(0, 255, 50)] for _ in range(r.randrange(4))]
    handles, windows = [11, 12, 13, 14], []
    for h in handles:
        exe = r.choice(exes)
        windows.append(dict(h=h, title=r.choice(["预算", "张三", "Gmail - 收件箱", "机密计划", "新标签页", "预算 副本", ""]) if h != 11 else r.choice(["预算", "Slack | 频道"]), exe=exe, pid=h*10,
                            owner=0, hidden=h == 14 or r.random() < 0.3 and h != 11, frame=r.choice([[0, 0, 300, 200], [0, 0, 300, 200], [40, 30, 240, 190]]), shade=r.randrange(0, 250, 40), spots=spots(),
                            nodes=nodes(), focus=r.choice([[], ["正文"], ["命令提示符", "终端"]]), items=r.choice([[50004, ["正文"]], [50007, ["一"]], [50024, ["一", "二", "三"]], [50007, list("一二三四五六七")]]),
                            password=r.choice([None, False, False, False, True]), locked=r.random() < 0.08, menu=False, stuck=r.random() < 0.05,
                            button=button() if r.random() < 0.35 else None))
    if r.random() < 0.3:   # a dialog or menu of the first
        windows.insert(0, dict(windows[0], h=15, title="", owner=11, hidden=r.random() < 0.5, frame=[100, 100, 340, 260], menu=r.random() < 0.5, locked=False, stuck=False, nodes=[]))
    r.random() < 0.2 and windows.append(dict(windows[-1], h=99, title="SightPilot", exe="sightpilot", pid=900, owner=0, hidden=False))
    if r.random() < 0.3:
        r.shuffle(windows)

    seen = [n[0] for w in windows if w["h"] == 11 for n in w["nodes"]]

    def lines():
        return [dict(text=r.choice([*names, "发送给张三"]), box=[x := r.randrange(0, 150), y := r.randrange(0, 40), x+40, y+12]) for _ in range(r.randrange(4))]

    def rule():
        return dict(what=r.choice(["不许发", "先问", "别删"]), names=[r.choice(["确定", "发送", "普通", "加"])], keys=[r.choice(["enter", "ctrl+s"])], app=r.choice([None, "微信", "excel", "预算"]),
                    then=r.choice(["block", "ask"]), **(dict(off=True) if r.random() < 0.2 else {}))

    def rules():
        return r.choice([json.dumps([rule() for _ in range(r.randrange(3))], ensure_ascii=False), json.dumps([rule()], ensure_ascii=False, indent=1), "[坏", "{}"])

    def event():
        h = r.choice([*handles, 15] if any(w["h"] == 15 for w in windows) else handles)
        return r.choice([["halt"], ["halt"], ["close", h], ["front", h], ["set", h, "shade", r.randrange(250)], ["set", h, "spots", spots()], ["set", h, "title", "改了标题"],
                         ["set", h, "frame", [40, 30, 250, 200]], ["lines", lines()], ["file", "rules/rules.json", rules()], ["set", h, "locked", True], ["set", h, "nodes", nodes()],
                         ["set", h, "password", r.choice([True, False, None])], ["fields", [rect()]], ["set", h, "button", r.choice([button(), None])]])

    def point():
        return [r.randrange(0, 400), r.randrange(0, 260)] if r.random() < 0.85 else [r.randrange(0, 1024), r.randrange(0, 700)]

    def box():
        x, y = point()
        return [x//2, y//2, x//2+r.randrange(1, 400), y//2+r.randrange(1, 300)]

    def odd():
        return r.choice([None, True, False, 0, 1, 1.0, -1, 3, 10**25, "", " ", "x", "\ud83d", "a\0b", [], {}, [1], [1, 2, 3, 4], {"a": 1}, "发送"])

    def text():
        return r.choice(["你好", "你好\n", "一\n二", "\n", "", "三" * 40, "😀", "dir\n", "主题\t\n", "主题\t\n正文", "\ud83d"])

    def action(batch=False):
        verbs = ["click", "click", "double", "select", "type", "type", "type", "key", "key", "key", "key", "click_at", "click_at", "click_at", "scroll", "hover", "drag", "drag"]
        if not batch:
            verbs += ["look", "look", "rule", "rule", "read", "list", "write", "edit", "restore", "search", "windows", "use", "use", "open", "open", "unmark", "end_run"]
        do = r.choice(verbs)
        a = dict(do=do)
        if do in ("click", "double", "select", "scroll", "hover"):
            a["target"] = r.choice([*names, "没有", "ZZ99", *seen, *seen])
        if do in ("scroll", "hover") and r.random() < 0.5 or do == "click_at":
            a.pop("target", None)
            a["img"], (a["x"], a["y"]) = r.choice([1, 1, 1, 1, 1, 2, 3]), point()
        if do == "click_at":
            a["name"] = r.choice(names)
        if do == "drag":
            a.update(img=r.choice([1, 1, 1, 1, 1, 1, 2]), **{"from": point(), "to": point()}, name=r.choice(names))
        if do in ("select", "type", "search"):
            a["text"] = text()
        if do == "key":
            a["keys"] = r.choice(["enter", "enter", "enter", "space", "space", "Shift+Enter", "Ctrl+Enter", "ctrl+m", "delete", "backspace", "ctrl+s", "alt+f4", "win+r", "ctrl+-", "ctrl+_", "?", "é", "a", "alt+s"])
            r.random() < 0.3 and a.update(times=r.randrange(2, 5))
        if do == "scroll":
            a["dir"] = r.choice(["up", "down", "left", "right"])
        if do == "look":
            r.random() < 0.3 and a.update(box=box(), img=r.choice([1, 2]))
            r.random() < 0.2 and a.update(screen=True)
            r.random() < 0.3 and a.update(detail=r.choice(["low", "mid", "high"]))
        if do == "rule":
            a.update(r.choice([rule(), rule(), dict(drop=r.randrange(4)), dict(drop=1)]))
            r.random() < 0.15 and a.update(what="别\ud83d")
        if do in ("read", "list", "write", "edit", "restore", "search"):
            a["path"] = "{home}" + r.choice(["\\偏好.md", "\\偏好.md", "\\apps\\excel\\a.md", "\\新.md", "\\rules\\rules.json", "\\没有\\b.md", "", "\\a\0b.md", "\\\ud83d.md"])
            do == "write" and a.update(content=text())
            do == "edit" and a.update(old=r.choice(["中文", "没有"]), new=text())
        if do == "use":
            a["window"] = r.choice(["预算", "张三", "excel", "weixin", "没有", "预", "机密"])
        if do == "open":
            a["app"] = r.choice(["计算器", "微信", "卸载", "多", "没有", "https://example.com/a", "https://example.com/a\0b", "ms-settings:display"])
            r.random() < 0.3 and a.update(new=True)
        if do == "end_run":
            a["run"] = "r1"
        for k, v in dict(nth=r.randrange(4), times=r.randrange(1, 4), right=True, double=True, check=r.choice([True, "low", "high"]), say="好了", start=1, end=2, **{"with": "ctrl", "in": r.choice(names)}).items():
            if r.random() < 0.07:
                a[k] = v
        if r.random() < 0.06:
            a[r.choice(list(a)[1:] or ["x"])] = odd()
        return a

    def wait():
        until_ = r.choice(["change", "text", "gone", "ask", "password"])
        a = dict(do="wait", until=until_, max=2)
        if until_ in ("text", "gone"):
            a["text"] = r.choice(["确定", ["发送", "没有"], "没有", "普 通"])
        if until_ == "ask":
            a["ask"] = "好了吗"
        r.random() < 0.3 and a.update(box=box(), img=1)
        r.random() < 0.05 and a.update({r.choice(["box", "text", "ask", "max", "still", "img"]): odd()})
        return a

    def mark():
        a = dict(text=r.choice(["看这里", "", None]))
        r.random() < 0.6 and a.update(target=r.choice([*names, "没有", "普"]))
        r.random() < 0.3 and a.update(box=box())
        r.random() < 0.2 and a.update(boxes=[box() for _ in range(r.randrange(4))])
        r.random() < 0.3 and a.update(img=r.choice([1, 2]))
        r.random() < 0.1 and a.update({"in": r.choice(names)})
        return a
    steps = []
    if r.random() < 0.8:
        steps += [["tell", None], ["act", dict(do="look")], ["tell", None]]
    presses = [[r.choice(["keys", "type"]), r.randrange(1, 3), ["set", r.choice([11, 11, 11, 12]), "button", r.choice([button(), button(), None])]] for _ in range(r.randrange(5))]
    if r.random() < 0.15:   # a chat, where a tab in the first line leads to a button
        next(w for w in windows if w["h"] == 11).update(exe="weixin", focus=["正文"], password=False, button=None)
        presses = [["type", 1, ["set", 11, "button", button()]]]
        steps.append(["act", dict(do="type", text=r.choice(["主题\t\n", "主题\t\n正文"]))])
    elif r.random() < 0.6:
        steps.append(["act", r.choice([dict(do="type", text=r.choice(["你好\n", "\n", "一\n二"])), dict(do="key", keys=r.choice(["enter", "space", "ctrl+enter"]), times=r.randrange(1, 5))])])
    for _ in range(r.randrange(2, 7)):
        kind = r.choice(["act"]*9+["list"]*3+["wait", "mark", "spot", "touch", "where", "preview", "happen", "fold"])
        a = dict(act=action, wait=wait, mark=mark, spot=mark, list=lambda: [action(True) for _ in range(r.randrange(1, 4))], happen=event, fold=lambda: r.randrange(1, 3),
                 touch=lambda: r.choice([["单击", [r.randrange(300), r.randrange(200)]], ["单击", [r.randrange(300), r.randrange(200)]], ["key", "按 enter"], ["key", None], ["滚轮", None]]),
                 preview=lambda: r.choice([dict(do="write", path="{home}\\偏好.md"), dict(do="write", path="{home}\\偏好.md", content="用中文"), dict(do="edit", path="{home}\\新.md", old="a", new="b"), dict(do="key")])).get(kind, lambda: None)()
        steps.append([kind, a])
        if kind == "touch":
            steps.append(["named", ["单击（第 1 处）", "按 enter", "单击（第 2 处）"]])
        if kind in ("act", "list", "wait") and r.random() < 0.8:
            steps.append(["tell", None])
        if r.random() < 0.6:
            steps.append(["resume", None])
    answer = lambda sends, to: json.dumps(dict(sends=sends, to=to, text="你好\n*再见*", files=r.choice([None, ["a.pdf"]]), cut=r.random() < 0.3, on="“发送”按钮", match=r.random() < 0.7,
                                               now="样子", answer=r.choice(["是", "否", "看不清"]), **{"from": "左边"}), ensure_ascii=False)
    return dict(
        windows=windows, start=r.choice([11, 11, 11, 11, 12, 0]), lines=lines(), fields=r.choice([[], [], [rect()]]), near=r.random() < 0.15, way=r.choice([True, True, False, None]),
        answers=[r.choice([True, True, False, "also"]) for _ in range(3)], judge=[r.choice([answer(True, ["张三"]), answer(True, ["张三（3）"]), answer(True, "李四"), answer(False, []), answer(False, []), answer(False, []), answer(True, []), "乱说", None if r.random() < 0.3 else ""]) for _ in range(4)],
        apps={"计算器": [["计算器", "calc"]], "微信": [["微信", "wx"]], "卸载": [["卸载 X", "calc"]], "多": [["多1", "1"], ["多2", "2"]]},
        starts=dict(calc=r.choice([14, 14, None]), wx=14, page=r.choice([14, 12])),
        events=[[r.choice(["note", "note", "snap"]), r.randrange(1, 25), event()] for _ in range(r.randrange(4))]
        + presses,   # typing or a key leads to another button
        files={k: v for k, v in {"偏好.md": "用中文\n", "apps/excel/a.md": "# 表格\n第二行\n", "rules/rules.json": rules(), "rules/defaults.json": r.choice(['{"off": ["send"]}', '{"off": ["close", "delete"]}', "坏"])}.items() if r.random() < 0.5},
        steps=steps)


def main():
    seed, many = int(sys.argv[1]) if len(sys.argv) > 1 else 1, int(sys.argv[3]) if len(sys.argv) > 3 else 300
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/"live.jsonl", "w", encoding="utf8", newline="\n") as f:
        for i in range(many):
            s = made(random.Random(f"{seed}-{i}"))
            f.write(json.dumps([s, play(s)]) + "\n")
    print("live", many, threading.active_count())


if __name__ == "__main__":
    main()
