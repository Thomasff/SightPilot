"""The whole core in Python and the one in C# side by side: the same made-up model service on 127.0.0.1 and the same stand-in
desktop, and what each asks the model, tells the interface, does on the desktop and leaves on the disk is compared.

    python twin.py run [name ...] [--random MANY] [--seed N] [--jobs 3] [--exe SightPilot.AgentCheck.exe]
    python twin.py speed

The core itself is a process of its own: `twin.py --core FOLDER` here, `SightPilot.AgentCheck --twin FOLDER` there (Twin.cs).
Both are real but for the desktop (World below, the same in Twin.cs), the recycle bin, and the program that listens to the
microphone, for which `twin.py --ears FOLDER` stands in. No window, key, sound or service outside is touched."""
import asyncio
import base64
from collections import Counter
from concurrent.futures import Future
import contextlib
import copy
import hashlib
import io
import json
import os
from pathlib import Path
import random
import re
import shutil
import subprocess
import sys
import threading
import time
import traceback

HERE = Path(__file__).resolve().parent
ROOT = next(p for p in HERE.parents if (p/".git").exists())


# ---------- the desktop: the same rules as in app/src/AgentCheck/Twin.cs ----------

class Node:
    def __init__(self, n, parent):
        self.name, self.type, self.ctype, self.rect, self.value = n["name"], n["type"], n["control"], tuple(n["rect"]), n.get("value")
        self.states, self.texty, self.secret = list(n.get("states", [])), n.get("texty", False), n.get("secret", False)
        self.parent, self.doc, self.el, self.depth = parent, tuple(n["doc"]) if n.get("doc") else None, None, parent.depth+1 if parent else 0


class World:
    """world.json: windows (front to back, "hidden" ones come up later), apps, and "on": [{"at": [verb, name...], "nth": n, "do":
    [events]}], what follows an action. Every action is a line of desk.log. A line of desk.in is an event from outside."""

    def __init__(self, folder):
        self.folder, self.s = folder, json.loads((folder/"world.json").read_text("utf8"))
        self.lock = threading.RLock()
        self.wins = {w["h"]: w for w in self.s["windows"]}
        self.order = [w["h"] for w in self.s["windows"] if not w.get("hidden")]
        self.lines, self.fields, self.near, self.input = self.s.get("lines", []), self.s.get("fields", []), self.s.get("near", False), 0.0
        self.counts, self.done, self.log = Counter(), 0, open(folder/"desk.log", "a", encoding="utf8", newline="\n")
        self.loop = self.session = self.touched = None
        self.nap = 0

    def there(self, h):
        return h in self.order

    def get(self, h, key, other):
        return self.wins[h].get(key, other) if self.there(h) else other

    def note(self, *what):
        """Something was done: it shows, is written down, and has its consequences."""
        with self.lock:
            self.done += 1
            h = self.order[0] if self.order else 0
            for n in self.get(h, "nodes", []):
                if n["name"] == "状态":
                    n["value"] = f"{self.done} {what[0]}"
                elif n["name"] == "正文" and what[0] == "type":
                    n["value"] = (n.get("value") or "") + what[1]
            if what[0] in ("click_at", "drag") and h:
                l, t, _, _ = self.wins[h]["frame"]
                self.wins[h].setdefault("spots", []).append([what[1]-l-15, what[2]-t-10, what[1]-l+15, what[2]-t+10, 40*(self.done % 6)])
            self.log.write(json.dumps(what, ensure_ascii=False).encode("utf-16-le", "surrogatepass").decode("utf-16-le", "replace")+"\n")
            self.log.flush()
            for rule in self.s.get("on", []):
                if list(what[:len(rule["at"])]) == rule["at"]:
                    key = json.dumps(rule["at"], ensure_ascii=False)
                    self.counts[id(rule)] += 1
                    if rule.get("nth", self.counts[id(rule)]) == self.counts[id(rule)]:
                        for e in rule["do"]:
                            self.event(*e)
        time.sleep(self.nap)
        self.nap = 0

    def event(self, what, *a):
        import desk
        with self.lock:
            if what == "halt":
                desk.HALT.set()
            elif what == "sleep":
                self.nap = a[0]/1000
            elif what == "close":
                self.order = [h for h in self.order if h != a[0]]
            elif what in ("front", "show"):
                self.up(a[0])
            elif what == "set":
                self.wins[a[0]][a[1]] = a[2]
            elif what == "node":
                for n in self.wins[a[0]]["nodes"]:
                    if n["name"] == a[1]:
                        n[a[2]] = a[3]
            elif what == "world":
                setattr(self, a[0], a[1])
            elif what == "file":
                Path(a[0]).write_text(a[1], "utf8", newline="\n")
            elif what == "touch":
                desk.HALT.set()
                self.loop.call_soon_threadsafe(lambda: self.touched and self.touched(a[0], tuple(a[1]) if isinstance(a[1], list) else a[1]))
            elif what == "cover":
                self.loop.call_soon_threadsafe(lambda: self.session and self.session.cover(a[0]))
            elif what == "esc":
                self.loop.call_soon_threadsafe(lambda: self.session and self.session.stop())

    def listen(self):
        """What the test does to the desktop from outside."""
        done, file, answered = 0, self.folder/"desk.in", self.folder/"desk.ack"
        while True:
            time.sleep(0.01)
            try:
                data = file.read_bytes()
            except OSError:
                continue
            end = data.rfind(b"\n")+1
            for line in data[done:end].splitlines():
                self.event(*json.loads(line.decode("utf8")))
                with open(answered, "ab") as f:
                    f.write(b".")
            done = max(done, end)

    def up(self, h):
        self.order = [h, *(x for x in self.order if x != h)]

    # windows.py and desk.py
    def main(self, mine=()):
        with self.lock:
            return [h for h in self.order if not self.wins[h].get("owner") and self.wins[h]["pid"] not in mine]

    def at(self, point=None):
        with self.lock:
            if point is None:
                return self.order[0] if self.order else 0
            return next((h for h in self.order if inside(self.wins[h]["frame"], *point)), 0)

    def browse(self, url):
        self.note("browse", url)
        self.shows("page")

    def shows(self, key):
        if h := self.s.get("starts", {}).get(key):
            with self.lock:
                self.up(h)

    def screenshot(self, rect):
        from PIL import Image
        img = Image.new("RGB", (rect[2]-rect[0], rect[3]-rect[1]), (77, 77, 77))
        with self.lock:
            for h in reversed(self.order):
                img.paste(self.drawn(h), (self.wins[h]["frame"][0]-rect[0], self.wins[h]["frame"][1]-rect[1]))
        return img

    def drawn(self, h):
        from PIL import Image
        w = self.wins[h]
        l, t, r, b = w["frame"]
        img = Image.new("RGB", (r-l, b-t), (w["shade"],)*3)
        for x0, y0, x1, y1, c in w.get("spots", []):
            img.paste((c, c, c), (x0, y0, x1, y1))
        return img

    def recycle(self, path):
        self.note("recycle", str(path))
        os.unlink(path)


def inside(r, x, y):
    return r[0] <= x < r[2] and r[1] <= y < r[3]


class Desk:
    aside = None

    def __init__(self, world, h):
        self.w, self.hwnd = world, h

    def tops(self):
        with self.w.lock:
            return [self.hwnd] + [h for h in self.w.order if self.w.wins[h].get("owner") == self.hwnd]

    def ahead(self, h):
        return bool(h) and (h == self.hwnd or self.w.there(h) and self.w.wins[h].get("owner") == self.hwnd)

    def front(self):
        import desk
        if not self.w.there(self.hwnd):
            raise ValueError("这个窗口已经关了，未执行")
        if self.ahead(self.w.at()):
            return
        desk.check_halt()
        self.w.note("front", self.hwnd)
        if self.w.wins[self.hwnd].get("stuck"):
            raise ValueError("没能把这个窗口切到前面，未执行")
        self.w.up(self.hwnd)

    def frame_rect(self, h=None):
        return tuple(self.w.get(h or self.hwnd, "frame", (0, 0, 0, 0)))

    window_rect = frame_rect

    def title_height(self):
        return 10

    def capture(self, h=None):
        h = h or self.hwnd
        with self.w.lock:
            if not self.w.there(h):
                raise ValueError("截图失败")
            return self.w.drawn(h), self.frame_rect(h)

    def read(self):
        with self.w.lock:
            out = []
            for n in self.w.get(self.hwnd, "nodes", []):
                out.append(Node(n, out[n["parent"]] if n.get("parent") is not None else None))
            return out

    def goes(self, points, stay, last, *what):
        import desk
        self.front()
        with self.aside(points, stay) if self.aside else contextlib.nullcontext():
            self.front()
            if last:
                last()
            desk.check_halt()
            self.w.note(*what)

    def click(self, n, double=False, right=False, mods=()):
        self.goes([((n.rect[0]+n.rect[2])//2, (n.rect[1]+n.rect[3])//2)], False, None, "click", n.name, double, right, list(mods or ()))
        return "double" if double else "mouse"

    def click_at(self, x, y, double=False, right=False, mods=(), last=None):
        self.goes([(x, y)], False, last, "click_at", x, y, double, right, list(mods or ()))

    def wheel(self, x, y, notches, sideways=False, mods=()):
        self.goes([(x, y)], False, None, "wheel", x, y, notches, sideways, list(mods or ()))

    def hover(self, x, y):
        self.goes([(x, y)], True, None, "hover", x, y)

    def drag(self, x0, y0, x1, y1, mods=(), last=None):
        self.goes([(x0, y0), (x1, y1)], False, last, "drag", x0, y0, x1, y1, list(mods or ()))

    def select(self, n, text, nth=None):
        self.front()
        self.w.note("select", n.name, text, nth)

    def type(self, text):
        import desk
        self.front()
        desk.check_halt()
        if self.in_password() is True:
            raise ValueError("密码框")
        self.w.note("type", text)

    def keys(self, combo):
        import desk
        self.front()
        desk.check_halt()
        self.w.note("keys", combo)

    def focus_path(self):
        self.front()
        return self.w.wins[self.hwnd].get("focus", [])

    def focused(self):
        self.front()
        return self.w.wins[self.hwnd].get("control", 50004), self.w.wins[self.hwnd].get("focus", [])[:1]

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
        with self.w.lock:
            return json.loads(json.dumps(self.w.lines))

    def close(self):
        pass


def core(folder):
    """The Python core over the made-up desktop."""
    sys.path.insert(0, str(HERE))
    import host as H
    import desk
    import executor as X
    import jobs as J
    import mic as M
    import until
    world = World(folder)
    O, W = X.O, X.W
    exe = lambda h: world.get(h, "exe", "")
    title = lambda h: world.get(h, "title", "")

    class Base:
        me = ""

        def start(self):
            pass

    class Apps(W.Apps):
        def read(self):
            self.all = [tuple(x) for x in world.s.get("apps", [])]

        def start(self, ident):
            world.note("start", ident)
            world.shows(ident)

    class Desktop(H.Desktop):
        def watch(self, session, ex, asking):
            def touched(kind, info):
                if asking():
                    return self.free()
                session.grab(ex.touch(kind, info), ex.elsewhere(kind, info))
                if not session.paused:
                    self.free()
            world.session, world.touched = session, touched

        def unwatch(self):
            world.session = world.touched = None
            super().unwatch()

        def chime(self):
            world.note("chime")

    desk.exe_of, desk.pid_of, desk.windows = exe, lambda h: world.get(h, "pid", 0), lambda cls: list(world.order)
    desk.foreground, desk.flyout, desk.click_through = world.at, lambda h: world.get(h, "menu", False), lambda h: False
    desk.desktop_rect, desk.Desk = lambda: (0, 0, 1280, 800), Base
    O.title = lambda h: title(h)[:199]
    O.pixels.Reader = lambda: Reader(world)
    W.Apps = Apps
    W.Window = lambda base, h: Desk(world, h)
    W.title, W.alive, W.at, W.browse, W.screenshot = title, world.there, world.at, world.browse, world.screenshot
    W.elevated, W.ours_near = lambda h: world.get(h, "locked", False), lambda points, mine: world.near
    W.main_windows, W.front_window = lambda mine=(): world.main(mine), lambda mine=(): next(iter(world.main(mine)), None)
    W.main_of = lambda h: world.wins[h].get("owner") or h
    W.screen_of, W.default_browser = lambda h: (0, 0, 1280, 800), lambda: "chrome"
    W.password_fields = lambda base, rect, mine: [tuple(f) for f in world.fields]
    W.last_input = lambda: time.monotonic()-world.input if world.input else 0.0
    until.alive, until.minimised, until.holding, until.pointer = world.there, lambda h: False, lambda: False, lambda: (5, 5)
    until.takes_over = lambda h: True
    H.Desktop = Desktop
    backup = J.Backup
    J.Backup = lambda *a: backup(*a, recycle=world.recycle)
    M.Mic.__init__.__defaults__ = json.loads(os.environ["SIGHTPILOT_EARS"]),

    # The two services that get more in a request, by their name: here, too, they are the one on this computer. No other is let through.
    import socket
    real = socket.getaddrinfo

    def nearby(host, *a, **k):
        name = host.decode() if isinstance(host, bytes) else host
        if name in (None, "127.0.0.1", "localhost") or name.endswith((".deepseek.com", ".aliyuncs.com")):
            return real("127.0.0.1", *a, **k)
        raise OSError(f"{name} is not on this computer")
    socket.getaddrinfo = nearby

    async def main():
        world.loop = asyncio.get_running_loop()
        threading.Thread(target=world.listen, daemon=True).start()
        await H.main()
    asyncio.run(main())
    os._exit(0)


def ears(folder):
    """Stands in for voice/ears.py: what it is told is written down, what it says is told by the test."""
    def orders():
        with open(folder/"ears.log", "ab") as f:
            for line in sys.stdin.buffer:
                f.write(line.rstrip(b"\r\n")+b"\n")
                f.flush()
        os._exit(0)
    done, file = file_size(folder/"ears.in"), folder/"ears.in"
    threading.Thread(target=orders, daemon=True).start()
    while True:
        time.sleep(0.01)
        try:
            data = file.read_bytes()
        except OSError:
            continue
        end = data.rfind(b"\n")+1
        if end > done:
            sys.stdout.buffer.write(data[done:end])
            sys.stdout.buffer.flush()
            done = end


def file_size(p):
    return p.stat().st_size if p.exists() else 0


# ---------- the model service ----------

class R:
    """One answer: for which purpose ("next": whatever layer of the main agent asks next), if has is in the request, and what comes: raw (or calls: [(tool, arguments)]) in pieces of
    `piece` characters, after `hold` was released if that is named. status and headers for a refusal, cut: the line breaks after
    the text, half: what has to be released once half of it was sent, error: the stream reports one, do: what the test does once the request is there and before it is answered."""

    def __init__(self, purpose, raw="", has=None, calls=None, thoughts="", piece=16, hold=None, status=200, headers=(), cut=False, error=False,
                 finish=None, usage=True, do=None, tokens=None, body=None, half=None):
        self.__dict__.update({k: v for k, v in locals().items() if k != "self"})
        self.used, self.wait = False, 0.02 if purpose in ("aim", "until") else 0.4 if purpose == "compact" else 0.15   # those are asked side by side with others


def slow(act=None, mark=None, plan=("第一步", "第二步"), intent="目标", **more):
    if isinstance(mark, str):
        mark = dict(text=mark)
    return json.dumps(dict(intent=intent, done_when="完成", plan=list(plan), act=act, mark=mark, **more), ensure_ascii=False)


def act(do, target=None, **more):
    return dict(do=do, **(dict(target=target) if target else {}), **more)


def fast(do, target=None, **more):
    return json.dumps(act(do, target, **more), ensure_ascii=False)


DONE = '{"do":"done"}'
DEFAULTS = dict(slow=slow(plan=[]), fast=DONE, review='{"items":[]}', compact="做到一半的总结。", command='{"why":"看一眼","ok":true}', wake="是",
                aim='{"on":"按钮","match":true}', until='{"why":"到了","yes":true,"answer":"是"}', send='{"sends":false}', work="都做好了。")


def purpose(body):
    ms = body["messages"]
    last, first = ms[-1]["content"], ms[0]["content"]
    text = last if isinstance(last, str) else "".join(p.get("text", "") for p in last or ())
    head = first if isinstance(first, str) else "".join(p.get("text", "") for p in first or ())
    for start, kind in (("【慢层】", "slow"), ("【快层】", "fast"), ("【总结】", "compact")):
        if text.startswith(start):
            return kind
    if "tools" in body or head.startswith("你是在后台干活"):
        return "work"
    for start, kind in (("你是命令审查员", "command"), ("你是电脑助手的“听筒”", "wake"), ("下面图 1 是一个软件窗口", "aim"), ("下面两张图是同一个", "until"),
                        ("下面是一个软件窗口的截图", "send")):
        if head.startswith(start) or text.startswith(start):
            return kind
    return "review"


class Service:
    """Speaks as an OpenAI-compatible one. What is asked is kept as it came."""

    def __init__(self):
        self.t = None

    async def start(self):
        self.server = await asyncio.start_server(self.serve, "127.0.0.1", 0)
        self.port = self.server.sockets[0].getsockname()[1]
        return self

    async def serve(self, reader, writer):
        try:
            while True:
                head = (await reader.readuntil(b"\r\n\r\n")).decode("latin1")
                headers = {k.lower(): v.strip() for k, _, v in (x.partition(":") for x in head.split("\r\n")[1:]) if k}
                data = await reader.readexactly(int(headers.get("content-length", 0)))
                await self.answer(head.split("\r\n")[0], headers, data, reader, writer)
        except (asyncio.IncompleteReadError, ConnectionError):
            pass
        finally:
            writer.close()

    async def answer(self, line, headers, data, reader, writer):
        t, text = self.t, data.decode("utf8", "surrogatepass")
        body = json.loads(text)
        kind = purpose(body)
        seen = dict(kind=kind, began=time.perf_counter(), line=line, headers={k: headers.get(k) for k in ("host", "authorization", "content-type", "accept", "user-agent")}, body=text, end="cut off")
        t.asked.append(seen)
        t.stir.set()
        r = next((r for r in t.rules if not r.used and (r.purpose == kind or r.purpose == "next" and kind in ("slow", "fast")) and (r.has is None or r.has in text)), None)
        if r is None:
            r = R(kind, DEFAULTS[kind])
        if r.purpose == "next" and kind == "slow" and r.raw.startswith('{"do"'):
            with contextlib.suppress(ValueError):   # those that are broken go as they are
                r.raw = slow(json.loads(r.raw), plan=A)
        r.used, seen["said"] = True, r.raw
        t.open += 1
        gone = asyncio.ensure_future(reader.read(1))   # the other side hangs up when it is not interested any more
        try:
            await self.first(gone, self.say(t, r, seen, body, writer))
            seen.update(end="whole", ended=time.perf_counter())
        except ConnectionError:
            pass
        finally:
            t.open -= 1
            t.last = time.monotonic()
            t.stir.set()
            if gone.done():
                gone.exception()
            if gone.done() or r.cut:
                writer.close()
                raise ConnectionResetError
            gone.cancel()
            try:
                await gone
            except asyncio.CancelledError:
                pass

    async def first(self, gone, todo):
        todo = asyncio.ensure_future(todo)
        await asyncio.wait({gone, todo}, return_when=asyncio.FIRST_COMPLETED)
        if not todo.done():
            todo.cancel()
            raise ConnectionResetError
        await todo

    async def say(self, t, r, seen, body, writer):
        if not t.primed and seen["kind"] == "slow":   # three go out beside the first one, to be there when they are needed
            t.primed, end = True, time.monotonic()+1
            while sum(a["kind"] in ("aim", "until") and a["end"] == "whole" for a in t.asked) < 3 and time.monotonic() < end:
                await asyncio.sleep(0.02)
        await asyncio.sleep(r.wait)
        if r.do:
            await r.do(t)
        if r.hold:
            await t.holds.setdefault(r.hold, asyncio.Event()).wait()
        if r.status != 200:
            what = b'{"error":{"message":"no"}}'
            writer.write((f"HTTP/1.1 {r.status} No\r\nContent-Type: application/json\r\nContent-Length: {len(what)}\r\n"
                          + "".join(f"{k}: {v}\r\n" for k, v in dict(r.headers).items())+"\r\n").encode()+what)
            return await writer.drain()
        writer.write(b"HTTP/1.1 200 OK\r\nContent-Type: text/event-stream; charset=utf-8\r\nTransfer-Encoding: chunked\r\n\r\n")

        def out(s):
            s = s.encode("utf8", "surrogatepass") if isinstance(s, str) else s
            writer.write(f"{len(s):x}\r\n".encode()+s+b"\r\n")
        if r.body is not None:
            out(r.body)
            writer.write(b"0\r\n\r\n")
            return await writer.drain()

        def event(delta, finish=None):
            out("data: "+json.dumps(dict(id="x", object="chat.completion.chunk", model=body["model"], choices=[dict(index=0, delta=delta, finish_reason=finish)]), ensure_ascii=True)+"\n\n")
        out(": keep-alive\n\n")
        event(dict(role="assistant", content=""))
        for key, said in (("reasoning_content", r.thoughts), ("content", r.raw)):
            for i in range(0, len(said), r.piece):
                event({key: said[i:i+r.piece]})
                if r.half:   # slowly: what is written so far is shown only now and then
                    await writer.drain()
                    await asyncio.sleep(0.3)
                if r.half and i <= len(said)//2 < i+r.piece:
                    await t.holds.setdefault(r.half, asyncio.Event()).wait()
        for i, (name, args) in enumerate(r.calls or ()):
            args = args if isinstance(args, str) else json.dumps(args, ensure_ascii=False)
            event(dict(tool_calls=[dict(index=i, id=f"call_{len(t.asked)}_{i}", type="function", function=dict(name=name, arguments=""))]))
            for k in range(0, len(args), 40):
                event(dict(tool_calls=[dict(index=i, function=dict(arguments=args[k:k+40]))]))
        await writer.drain()
        if r.cut:
            await asyncio.sleep(0.05)
            return writer.close()
        if r.error:
            out('data: {"error":{"message":"overloaded"}}\n\n')
        else:
            event({}, r.finish or ("tool_calls" if r.calls else "stop"))
            if r.usage:
                n = r.tokens or 1000
                out("data: "+json.dumps(dict(id="x", choices=[], usage=dict(prompt_tokens=n, completion_tokens=50, total_tokens=n+50, prompt_tokens_details=dict(cached_tokens=600),
                                                                            completion_tokens_details=dict(reasoning_tokens=20))))+"\n\n")
            out("data: [DONE]\n\n")
        writer.write(b"0\r\n\r\n")
        await writer.drain()


# ---------- one run of one core ----------

class Lost(Exception):
    pass


BUTTON, EDIT, TEXT, ITEM = 50000, 50004, 50020, 50007


def node(name, type="按钮", control=BUTTON, rect=(20, 40, 100, 60), **more):
    return dict(name=name, type=type, control=control, rect=list(rect), **more)


def window(h, title, exe, nodes=(), frame=(100, 80, 700, 480), **more):
    return dict(h=h, title=title, exe=exe, pid=h*10, frame=list(frame), shade=200, nodes=list(nodes), **more)


def usual():
    """A spreadsheet in front of an editor; a chat, a dialog and a browser come up later."""
    names = ["A", "B", "C", "保存", "发送", "删除"]
    sheet = [node("预算.xlsx - Excel", "窗口", 50032, (100, 80, 700, 480)), node("工具栏", "工具栏", 50021, (100, 100, 700, 140), parent=0),
             *(node(n, rect=(120+60*i, 105, 170+60*i, 130), parent=1) for i, n in enumerate(names)),
             node("正文", "编辑", EDIT, (120, 160, 600, 400), texty=True, value="", states=["焦点"], parent=0), node("状态", "文本", TEXT, (120, 440, 400, 460), value="就绪", parent=0)]
    note = [node("无标题 - 记事本", "窗口", 50032, (300, 200, 900, 700)), node("正文", "文档", 50030, (300, 240, 900, 680), texty=True, value="第一行\n第二行", parent=0),
            node("状态", "文本", TEXT, (300, 680, 500, 700), value="", parent=0)]
    chat = [node("张三", "窗口", 50032, (200, 100, 800, 600)), node("正文", "编辑", EDIT, (220, 500, 700, 560), texty=True, value="", states=["焦点"], parent=0),
            node("发送", rect=(710, 520, 770, 550), parent=0), node("状态", "文本", TEXT, (220, 570, 400, 590), value="", parent=0)]
    ask = [node("保存更改？", "窗口", 50032, (300, 200, 600, 320)), node("是", rect=(320, 280, 380, 300), parent=0), node("否", rect=(400, 280, 460, 300), parent=0)]
    return dict(windows=[window(100, "预算.xlsx - Excel", "excel", sheet, focus=["正文"]), window(200, "无标题 - 记事本", "notepad", note, (300, 200, 900, 700), focus=["正文"]),
                         window(300, "张三", "weixin", chat, (200, 100, 800, 600), hidden=True, focus=["正文"]), window(101, "保存更改？", "excel", ask, (300, 200, 600, 320), hidden=True, owner=100),
                         window(400, "新标签页 - Chrome", "chrome", [node("新标签页", "窗口", 50032, (0, 0, 1000, 700))], (0, 0, 1000, 700), hidden=True)],
                apps=[["微信", "weixin.lnk"], ["记事本", "notepad.lnk"], ["计算器", "calc.lnk"]], starts={"weixin.lnk": 300, "notepad.lnk": 200, "page": 400}, on=[])


class Run:
    """What the scenario talks to. side: py or cs."""

    def __init__(self, side, case, room, service, exe, seed=0):
        self.side, self.case, self.room, self.service, self.exe = side, case, room, service, exe
        self.home, self.work, self.seed = room/".SightPilot", room/"work", seed
        self.rules, self.asked, self.sent, self.raw, self.holds, self.stir, self.trouble = [], [], [], [], {}, asyncio.Event(), []
        self.world, self.mark_, self.events, self.errors, self.auto, self.codes, self.last = usual(), 0, 0, "", True, [], 0.0
        self.open, self.primed = 0, False
        self.setup = dict(home=str(self.home/"memory"), guard=False, trustedDirs=[str(self.work)], notify=dict(done=True, needed=True), commands="review", pids=[],
                          model=self.at("main-model"), quick=self.at("quick-model"))
        self.memory, self.files, self.child = {}, {}, None

    def at(self, name, host="127.0.0.1"):
        return dict(url=f"http://{host}:{self.service.port}/v1", name=name, key="sk-"+name)

    def plan(self, *rules):
        """WORK and HOME in an answer are the folders of this run."""
        for r in rules:
            for word, folder in (("WORK", self.work), ("HOME", self.home/"memory")):
                r.raw = r.raw.replace(word, json.dumps(str(folder), ensure_ascii=False)[1:-1])
                r.calls = [(n, {k: v.replace(word, str(folder)) if isinstance(v, str) else v for k, v in a.items()} if isinstance(a, dict) else a) for n, a in r.calls or ()]
        self.rules += rules

    # ----- the process -----
    def prepare(self):
        shutil.rmtree(self.room, ignore_errors=True)
        for d in (self.home/"memory", self.home/"history", self.work, self.room/"temp"):
            d.mkdir(parents=True)

    def put(self, name, text, where=None):
        p = (where or self.work)/name
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(text if isinstance(text, bytes) else text.encode("utf8"))
        os.utime(p, (1796000000, 1796000000))
        return str(p)

    async def start(self, conversation="k1", items=()):
        self.room.joinpath("world.json").write_text(json.dumps(self.world), "utf8")
        env = {**os.environ, "TEMP": str(self.room/"temp"), "TMP": str(self.room/"temp"), "PYTHONUTF8": "1",
               "SIGHTPILOT_EARS": json.dumps([sys.executable, str(Path(__file__).resolve()), "--ears", str(self.room)])}
        for name in [n for n in env if n.endswith(("_API_KEY", "_API_URL"))]:   # none of these is any business of a test
            del env[name]
        cmd = [sys.executable, str(Path(__file__).resolve()), "--core", str(self.room)] if self.side == "py" else [str(self.exe), "--twin", str(self.room)]
        self.launched, self.primed = time.perf_counter(), False
        self.child = await asyncio.create_subprocess_exec(*cmd, stdin=-1, stdout=-1, stderr=-1, cwd=str(self.room), env=env, limit=1 << 26, creationflags=subprocess.CREATE_NO_WINDOW)
        self.readers = [asyncio.ensure_future(self.listen(self.child)), asyncio.ensure_future(self.listen_errors(self.child))]
        await self.until(lambda: self.count("ready"), "ready")
        self.ready = time.perf_counter()-self.launched
        self.tell("setup", **self.setup)
        if conversation:
            self.tell("conversation", id=conversation, items=list(items), workspace=None)

    async def listen(self, child):
        while line := await child.stdout.readline():
            line = line.decode("utf8", "surrogatepass").rstrip("\r\n")
            self.raw.append(line)
            m = json.loads(line)
            self.sent.append(m)
            self.last = time.monotonic()
            if m["type"] == "way" and self.auto:
                self.tell("way.clear", id=m["id"], ok=True)
            self.stir.set()

    async def listen_errors(self, child):
        while data := await child.stderr.read(4096):
            self.errors += data.decode("utf8", "replace")

    def tell(self, kind, **more):
        m = dict(type=kind, **more)
        line = (json.dumps(m, ensure_ascii=any("\ud800" <= c <= "\udfff" for c in str(more.get("text", ""))))+"\n").encode("utf8")
        with contextlib.suppress(ConnectionError):
            self.child.stdin.write(line)
        self.mark_, self.last = len(self.sent), time.monotonic()

    def say(self, text):
        self.tell("say", text=text)

    def desk(self, *event):
        """Something happens on the desktop from outside."""
        with open(self.room/"desk.in", "ab") as f:
            f.write((json.dumps(event)+"\n").encode("utf8"))
        self.events += 1

    def hear(self, **event):
        with open(self.room/"ears.in", "ab") as f:
            f.write((json.dumps(event)+"\n").encode("utf8"))

    def release(self, name):
        self.holds.setdefault(name, asyncio.Event()).set()

    # ----- waiting -----
    async def until(self, holds, what, seconds=25):
        end = time.monotonic()+seconds
        while not holds():
            self.stir.clear()
            try:
                await asyncio.wait_for(self.stir.wait(), min(0.05, max(0.0, end-time.monotonic())))
            except asyncio.TimeoutError:
                pass
            if time.monotonic() > end or self.child.returncode is not None and not holds():
                raise Lost(f"waited for {what}")

    def count(self, kind, **fields):
        return sum(m["type"] == kind and all(m.get(k) == v for k, v in fields.items()) for m in self.sent)

    @property
    def status(self):
        return next((m["status"] for m in reversed(self.sent) if m["type"] == "status"), {})

    @property
    def confirms(self):
        return [c for c in next((m["confirms"] for m in reversed(self.sent) if m["type"] == "confirms"), []) if not c.get("draft")]

    @property
    def jobs(self):
        return next((m["jobs"] for m in reversed(self.sent) if m["type"] == "jobs"), [])

    async def new(self, holds, what="something new"):
        """Until a message since the last one that was told holds."""
        since = self.mark_
        await self.until(lambda: any(holds(m) for m in self.sent[since:]), what)

    async def phase(self, *phases):
        await self.new(lambda m: m["type"] == "status" and m["status"].get("phase") in phases, "phase "+"/".join(phases))

    async def done(self):
        await self.new(lambda m: m["type"] == "status" and bool(m["status"].get("outcome") or m["status"].get("phase") == "error"), "the end")

    async def requests(self, n, kind=None):
        await self.until(lambda: sum(kind in (None, a["kind"]) for a in self.asked) >= n, f"request {n} {kind or ''}")
        await asyncio.sleep(0.25)   # those that go side by side with it are over by then

    async def acts(self, n):
        await self.until(lambda: self.log().count("\n") >= n, f"action {n}")

    def orders(self):
        p = self.room/"ears.log"
        return p.read_text("utf8") if p.exists() else ""

    def log(self):
        p = self.room/"desk.log"
        return p.read_text("utf8") if p.exists() else ""

    async def confirm(self, yes, pause=0.15, **more):
        await self.until(lambda: self.confirms, "a question")
        c = self.confirms[0]
        await asyncio.sleep(pause)
        self.tell("confirm", id=c["id"], yes=yes, **more)
        await self.until(lambda: not any(x["id"] == c["id"] for x in self.confirms), "the question to go")

    async def quiet(self, seconds=1.0, held=0):
        await self.until(lambda: time.monotonic()-self.last > seconds and self.open <= held, "quiet", 60)


    async def end(self):
        """The end of the program as the shell makes it: no more input."""
        self.child.stdin.close()
        told, asked = len(self.raw), len(self.asked)
        try:
            self.codes.append(await asyncio.wait_for(self.child.wait(), 20))
        except asyncio.TimeoutError:
            self.child.kill()
            self.codes.append("did not end")
        await asyncio.gather(*self.readers)
        # Python also tells of the requests that were cut by the end itself; C# drops what is left then (see Loop.Run).
        self.raw[told:] = [x for x in self.raw[told:] if '"result": "cut"' not in x]
        self.asked[asked:] = [a for a in self.asked[asked:] if a["end"] == "whole"]

    async def kill(self):
        self.child.kill()
        await self.child.wait()
        await asyncio.gather(*self.readers)

    async def play(self):
        self.prepare()
        self.service.t = self
        try:
            await asyncio.wait_for(self.case(self), 150)
            if self.child.returncode is None:
                await self.quiet(3.7)
        except (Lost, asyncio.TimeoutError) as err:
            gone = f", the core had ended by itself: {self.child.returncode}" if self.child and self.child.returncode is not None else ""
            self.trouble.append(f"{type(err).__name__} {err}{gone}")
        except Exception:
            self.trouble.append(traceback.format_exc())
        for h in self.holds.values():
            h.set()
        if self.child and self.child.returncode is None:
            await self.end()
        return self.result()

    def result(self):
        files = {}
        for p in sorted(self.room.rglob("*")):
            rel = p.relative_to(self.room).as_posix()
            if p.is_file() and rel not in ("world.json", "desk.in", "desk.ack", "ears.in", "desk.log"):
                files[rel] = p.read_bytes().decode("utf8", "backslashreplace")
        return dict(sent=self.raw, asked=self.asked, desk=self.log().splitlines(), files=files, errors=self.errors, codes=self.codes, trouble=self.trouble,
                    unused=[f"{r.purpose} {r.raw[:60]}" for r in self.rules if not r.used and r.purpose != "aim"])


# ---------- comparing ----------

def picture(m):
    from PIL import Image
    data = base64.b64decode(m[2])
    img = Image.open(io.BytesIO(data))
    return f"<{m[1]} {img.width}x{img.height} {hashlib.md5(img.convert('RGB').tobytes()).hexdigest()[:8] if m[1] == 'png' else ''}>"


PLAIN = [(re.compile(r"data:image/(\w+);base64,([A-Za-z0-9+/=]+)"), picture),
         (re.compile(r"\b([a-z])[0-9a-f]{11}-(\d+)\b"), r"\1#\2"),                          # ids: {letter}{ms}-{counter}
         (re.compile(r"\bf[0-9a-f]{10,}\b"), "f#"),                                          # of what was changed in a file
         (re.compile(r"\b20\d\d-?\d\d-?\d\d(?:[-T ]\d\d:?\d\d(?::?\d\d)?)?"), "DATE"), (re.compile(r"DATE 周."), "DATE"), (re.compile(r"\b\d\d:\d\d\b"), "HH:MM"),
         (re.compile(r', "tps": \d+'), ""),                                                   # only if the pieces came apart
         (re.compile(r'"(ms|firstMs|t|time|review_ms|at|startedAt|endedAt|took|seconds|since|rate|tps|speed|pid)": ?[\d.]+'), r'"\1": 0'),
         (re.compile(r"\b1[78]\d{11}(\d{6})?\b"), "0"), (re.compile(r"(等了|用时|跑了|过了|已等) ?\d+(\.\d+)? ?(秒|分钟?)"), r"\1 N \3")]


def plain(s):
    for pattern, to in PLAIN:
        s = pattern.sub(to, s)
    return s


def differ(name, a, b, out):
    """Two lists of lines: whether the same; if not the first difference, and whether it is but the order."""
    if a == b:
        return True
    same = Counter(a) == Counter(b)
    i = next((i for i, (x, y) in enumerate(zip(a, b)) if x != y), min(len(a), len(b)))
    x, y = a[i] if i < len(a) else "(nothing)", b[i] if i < len(b) else "(nothing)"
    k = next((k for k, (c, d) in enumerate(zip(x, y)) if c != d), min(len(x), len(y)))
    k = max(0, k-90)
    out.append(f"{name}{' (order only)' if same else ''} #{i} of {len(a)}/{len(b)}:\n      py …{x[k:k+330]}\n      cs …{y[k:k+330]}")
    return False


def compare(py, cs):
    out = []
    asked = lambda r: [f"{a['kind']} {a['line']} {a['headers']} {a['end']} {plain(a['body'])}" for a in r["asked"]]
    a, b = asked(py), asked(cs)
    if [x for x in a if x[:3] not in ("aim", "unt", "com")] != [x for x in b if x[:3] not in ("aim", "unt", "com")] or sorted(a) != sorted(b):   # those go side by side with others
        for kind in dict.fromkeys(x.split(" ")[0] for x in a+b):
            differ("asked "+kind, [x for x in a if x.startswith(kind+" ")], [x for x in b if x.startswith(kind+" ")], out)
        out or out.append("asked: the order of the kinds only\n      py "+" ".join(x.split(" ")[0] for x in a)+"\n      cs "+" ".join(x.split(" ")[0] for x in b))
    a, b = [plain(x) for x in py["sent"]], [plain(x) for x in cs["sent"]]
    if a != b:
        n = len(out)
        kind = lambda x: json.loads(x)["type"]
        for k in dict.fromkeys(map(kind, a+b)):
            differ("told "+k, [x for x in a if kind(x) == k], [x for x in b if kind(x) == k], out)
        len(out) > n or differ("told: between kinds", a, b, out)
    differ("desktop", [plain(x) for x in py["desk"]], [plain(x) for x in cs["desk"]], out)
    names = lambda r: {plain(k): v for k, v in r["files"].items()}
    f, g = names(py), names(cs)
    differ("files", sorted(f), sorted(g), out)
    for k in sorted(set(f) & set(g)):
        differ("file "+k, plain(f[k]).split("\n"), plain(g[k]).split("\n"), out)
    for k in ("errors", "codes", "trouble"):
        if py[k] != cs[k]:
            out.append(f"{k}:\n      py {str(py[k])[-600:]}\n      cs {str(cs[k])[-600:]}")
    return out


# ---------- the scenarios ----------

CASES = {}


def case(f):
    CASES[f.__name__] = f
    return f


A = ["点 A", "点 B", "完"]


def step(do, target=None, plan=A, **more):
    return R("slow", slow(act(do, target, **more), plan=plan))


# ----- talking and acting

@case
async def chat(t):
    t.plan(R("slow", slow(None, "你好！要做什么就说。", [])))
    await t.start()
    t.say("你好")
    await t.done()


@case
async def click_and_done(t):
    t.plan(step("click", "A"), R("next", fast("click", "B")))
    await t.start()
    t.say("把两个都点了")
    await t.done()


@case
async def without_key(t):
    t.setup.update(model=None, quick=None)
    await t.start()
    t.say("做事")
    await t.done()
    t.tell("stop")
    await asyncio.sleep(0.3)
    t.tell("setup", model=t.at("main-model"))
    t.say("再来")
    await t.done()


@case
async def typing_and_keys(t):
    t.plan(step("type", text="第一行\n第二行\t制表 😀"), R("next", fast("key", keys="ctrl+a")), R("next", fast("key", keys="down", times=3)),
           R("next", fast("select", "正文", text="第二行")), R("next", fast("double", "正文")), R("next", fast("scroll", "正文", dir="down", times=2)), R("next", fast("hover", "A")),
           R("next", fast("click", "B", right=True)), R("next", fast("click", "C", **{"with": "ctrl"})))
    await t.start()
    t.say("写两行")
    await t.done()


@case
async def several_at_once(t):
    t.plan(R("slow", slow([act("click", "A"), dict(do="wait", s=0.3), act("click", "B"), act("type", text="好"), act("click", "C", check=True)], plan=A)),
           R("fast", json.dumps([act("click", "A"), act("open", app="微信"), act("click", "B")], ensure_ascii=False)),
           R("slow", slow([act("click", x) for x in "ABCABCABC"], plan=A)))
    await t.start()
    t.say("一次做完")
    await t.done()


@case
async def fails_twice(t):
    t.plan(step("click", "没有这个"), R("slow", fast("click", "没有这个")), R("slow", fast("click", "A")), R("next", fast("click", "也没有")),
           R("slow", slow(None, "找不到，是哪一个？")), R("slow", slow(None, "好的", [])))
    await t.start()
    t.say("点那个")
    await t.phase("asking")
    t.say("算了")
    await t.done()


@case
async def fails_until_stuck(t):
    t.plan(step("click", "没有"), R("slow", fast("click", "没有")), R("slow", fast("click", "没有")), R("slow", fast("click", "没有")), R("slow", slow(None, "点不到", A)))
    await t.start()
    t.say("点")
    await t.phase("asking")
    t.tell("stop")
    await t.done()


@case
async def fast_reports(t):
    t.plan(step("click", "A"), R("fast", '{"report":"界面和计划对不上"}'), step("click", "B"), R("fast", '{"do":"click","target":"C","say":"点 C","step":3,"report":"拿不准"}'),
           R("slow", slow(act("click", "C"), plan=A, think=True)), R("slow", slow(act("view"), plan=A)), R("next", fast("mark", text="都点了 **三个**")), R("next", fast("mark", text="都点了 **三个**")))
    await t.start()
    t.say("点三个")
    await t.done()


@case
async def marks(t):
    t.plan(R("slow", slow(act("click", "A"), dict(target="保存", text="点这里保存"), A)), R("next", fast("mark", "没有的", text="在这")), R("next", fast("mark", "B", text="这个是 B？")),
           R("next", fast("mark", "B", text="这个是 B？")), R("slow", slow(act("unmark"), "清掉了 [预算](E:/a/b.xlsx)", [])))
    await t.start()
    t.say("指给我看")
    await t.phase("asking")
    t.say("是")
    await t.done()


# ----- words during a task

@case
async def words_during(t):
    t.plan(R("slow", slow(act("click", "A"), plan=A)), R("next", fast("click", "B"), hold="b"), R("slow", slow(act("click", "C"), "改点 C", ["点 C"], intent="点 C")))
    await t.start()
    t.say("点 A 和 B")
    await t.requests(1, "fast")
    t.say("不对，点 C")
    await t.requests(2, "slow")
    t.release("b")
    await t.done()


@case
async def words_while_thinking(t):
    t.plan(R("slow", slow(act("click", "A"), plan=A), hold="a"), step("click", "B"))
    await t.start()
    t.say("点 A")
    await t.requests(1, "slow")
    t.say("还是 B 吧")
    await t.requests(2, "slow")
    t.release("a")
    await t.done()
    t.say("再点一次")
    await t.done()


@case
async def words_early(t):
    await t.start()
    t.say("做第一件")
    t.say("还有第二件")
    t.say("还有第三件")
    await t.done()


@case
async def writing(t):
    t.world["on"] = [dict(at=["click", "A"], do=[["sleep", 700]])]
    t.plan(step("click", "A"), R("next", fast("click", "B")), R("slow", slow(act("click", "C"), plan=A)))
    await t.start()
    t.say("点")
    await t.acts(1)
    t.tell("input", focused=True, text=False)
    await t.phase("paused")
    t.tell("input", focused=True, text=True)
    await asyncio.sleep(1)
    t.say("点 C")
    await t.done()


@case
async def writing_left(t):
    t.world["on"] = [dict(at=["click", "A"], do=[["sleep", 700]])]
    t.plan(step("click", "A"), R("next", fast("click", "B")))
    await t.start()
    t.say("点")
    await t.acts(1)
    t.tell("input", focused=True, text=True)
    await t.phase("paused")
    t.tell("input", focused=False, text=False)
    await asyncio.sleep(0.5)
    t.tell("resume")
    await t.done()


async def answered(t):
    """Says yes to everything until the end."""
    while not t.status.get("outcome"):
        await t.until(lambda: t.confirms or t.status.get("outcome"), "a question or the end")
        if t.confirms:
            await t.confirm(True)


async def running(t):
    """Until the command is under way."""
    await t.new(lambda m: m["type"] == "status" and str(m["status"].get("action")).startswith("运行"))
    await asyncio.sleep(2.5)


async def half_said(t):
    await t.new(lambda m: m["type"] == "status" and bool(m["status"].get("writing")))
    await asyncio.sleep(0.8)


def stops(name, *rules, when, twice=False, again=True):
    async def f(t):
        t.world["on"] = [dict(at=["click", "A"], do=[["sleep", 500]])]
        t.plan(*map(copy.copy, rules))
        await t.start()
        t.say("做事")
        await when(t)
        if name.endswith("word"):
            t.say("停")
        else:
            t.tell("stop")
        await t.until(lambda: t.status.get("outcome") or t.status.get("phase") in ("idle",), "the stop")
        await asyncio.sleep(1.2)   # what is noted of the old one and of the new one would mix
        t.release("x")
        if again:
            t.say("接着做")
            await t.done()
    CASES[name] = f


stops("stop_at_once", when=lambda t: asyncio.sleep(0))
stops("stop_thinking", R("slow", slow(), hold="x"), when=lambda t: t.requests(1, "slow"))
stops("stop_half_said", R("slow", slow(act("click", "B"), "我来点一下这个按钮，请看着。"*12, A), half="x", piece=50), when=lambda t: half_said(t))
stops("stop_acting", step("click", "A"), when=lambda t: t.acts(1))
stops("stop_acting_word", step("click", "A"), when=lambda t: t.acts(1))
stops("stop_after_act", step("click", "A"), R("next", fast("click", "B"), hold="x"), when=lambda t: t.requests(1, "fast"))
stops("stop_asking", step("click", "发送"), when=lambda t: t.until(lambda: t.confirms, "question"))
stops("stop_waiting_word", R("slow", slow(None, "哪一个？")), when=lambda t: t.phase("asking"))
stops("stop_after_done", when=lambda t: t.done())
stops("stop_command", R("slow", slow(act("run", command="Start-Sleep 20; 'x'", cwd="WORK"), plan=A)), when=lambda t: running(t))



@case
async def stop_without_task(t):
    await t.start()
    t.tell("stop")
    t.say("停")
    await t.done()


# ----- questions

def asked(name, yes, *more, after=None, **say):
    async def f(t):
        t.plan(step("click", "发送"), *map(copy.copy, more))
        await t.start()
        t.say("发出去")
        await t.confirm(yes, **say)
        if after:
            await after(t)
        await t.done()
    CASES[name] = f


asked("confirm_yes", True, R("next", fast("click", "删除")), after=lambda t: t.confirm(True))
asked("confirm_no", False, R("slow", slow(None, "没有发送", [])))
asked("confirm_no_twice", False, R("slow", fast("click", "删除")), R("slow", slow(None, "两样都没有做，怎么办？")), after=lambda t: no_twice(t))


async def no_twice(t):
    await t.confirm(False)
    await t.phase("asking")
    t.say("那就这样")


@case
async def confirm_words(t):
    t.plan(step("click", "发送"), R("slow", slow(act("click", "A"), "先点 A", A)))
    await t.start()
    t.say("发出去")
    await t.until(lambda: t.confirms, "question")
    t.say("等等，先点 A")
    await asyncio.sleep(0.3)
    t.say("再说")
    await asyncio.sleep(0.3)
    await t.confirm(True)
    await t.done()


@case
async def confirm_written(t):
    t.plan(step("click", "发送"), R("next", fast("click", "删除")), R("slow", slow(None, "没有删除", [])))
    await t.start()
    t.say("发出去")
    for words in (lambda c: c["yes"], lambda c: c["no"]+"。"):
        await t.until(lambda: t.confirms, "question")
        await asyncio.sleep(1)
        t.tell("input", focused=True, text=True)
        await asyncio.sleep(0.2)
        t.say(words(t.confirms[0]))
        await t.until(lambda: not t.confirms, "the answer")
    await t.done()


@case
async def confirm_never(t):
    """The task is left open at the end: the program goes while it asks."""
    t.plan(step("click", "发送"))
    await t.start()
    t.say("发出去")
    await t.until(lambda: t.confirms, "question")


@case
async def message_in_chat(t):
    t.plan(R("slow", slow(act("open", app="微信"), plan=A)), R("next", fast("type", text="明天见")), R("next", fast("key", keys="enter")),
           R("send", '{"sends":true,"to":["张三"],"text":"明天见","files":[],"cut":false}'), R("next", fast("type", text="改天")), R("next", fast("key", keys="enter")),
           R("send", '{"sends":true,"to":["张三"],"text":"改天","files":["a.png"],"cut":true}'), R("next", fast("key", keys="enter")), R("send", '{"sends":true,"to":["李四"],"text":null}'),
           R("slow", slow(None, "没发", [])))
    await t.start()
    t.say("跟张三说明天见")
    await t.confirm(True, also=True)
    await t.until(lambda: t.confirms, "another question", 12)
    await t.confirm(False)
    await t.done()


@case
async def enter_on_button(t):
    """Enter and Space on a button are a click on it, Tab is not; closing a dialog is routine."""
    t.world["windows"][0]["button"] = ["删除\n全部", False]
    t.world["on"] = [dict(at=["keys", "tab"], do=[["set", 100, "button", ["关闭", True]]])]
    t.plan(step("key", keys="enter"), R("next", fast("key", keys="space")), R("next", fast("key", keys="tab")), R("next", fast("key", keys="enter")))
    await t.start()
    t.say("按几下")
    await t.confirm(False)
    await t.confirm(True)
    await t.done()


@case
async def type_on_button(t):
    """No lines are typed into a chat while a button has the focus: the app may pass them on to its input."""
    t.world["windows"][2]["button"] = ["发送", False]
    t.plan(R("slow", slow(act("open", app="微信"), plan=A)), R("next", fast("type", text="明天见")), R("next", fast("type", text="改天\n再说")))
    await t.start()
    t.say("跟张三说一声")
    await t.done()


@case
async def keys_and_missing_picture(t):
    """In Excel ctrl+- deletes and ctrl+_ does not. A drag on a picture that is not there ends nothing."""
    t.plan(step("key", keys="ctrl+_"), R("next", fast("key", keys="ctrl+-")), R("next", fast("drag", name="拖到右边", img=9, **{"from": [50, 80], "to": [250, 150]})), R("next", fast("click", "A")))
    await t.start()
    t.say("去掉边框")
    await t.confirm(True)
    await t.done()


@case
async def choice(t):
    t.plan(R("slow", slow(None, dict(text="哪一个？\n1. 第一个\n2. 第二个"), A)), R("slow", slow(act("click", "B"), plan=A)))
    await t.start()
    t.say("点一个")
    await t.phase("asking")
    await asyncio.sleep(0.5)
    t.say("第二个")
    await t.done()


# ----- files and commands

def files(name, first, *rest, put=None, trusted=True, during=None, **setup):
    async def f(t):
        for k, v in (put or {}).items():
            t.put(k, v)
        t.setup.update(setup)
        if not trusted:
            t.setup["trustedDirs"] = []
        t.plan(R("slow", slow(first, plan=A)), *(R("next", json.dumps(a, ensure_ascii=False)) if isinstance(a, dict) else copy.copy(a) for a in rest))
        await t.start()
        t.say("改文件")
        if during:
            await during(t)
        await t.done()
    CASES[name] = f


INI = "port=80\nhost=本机\nname=一\n"
files("read_write_edit", act("read", path=r"WORK\a.ini"), act("edit", path=r"WORK\a.ini", old="port=80", new="port=8080"), act("write", path=r"WORK\新\b.md", content="# 标题\n\n- 一\n- 😀\n"),
      act("read", path=r"WORK\新\b.md", start=2, end=3), act("list", path="WORK"), act("list", path=r"WORK\**\*.md"), act("search", path="WORK", text="port"), act("search", path="WORK", text="p.rt=(\\d+)", regex=True),
      act("restore", path=r"WORK\a.ini"), act("restore", path=r"WORK\a.ini"), act("read", path=r"WORK\没有.txt"), put={"a.ini": INI})
files("write_unread", act("write", path=r"WORK\a.ini", content="x"), R("slow", fast("read", path=r"WORK\a.ini")), act("write", path=r"WORK\a.ini", content="x"), put={"a.ini": INI})
files("write_untrusted", act("write", path=r"WORK\a.txt", content="x"), act("edit", path=r"WORK\a.txt", old="x", new="y"), trusted=False, during=lambda t: t.confirm(True))
files("write_untrusted_no", act("write", path=r"WORK\a.txt", content="x"), trusted=False, during=lambda t: t.confirm(False))
files("odd_files", act("read", path=r"WORK\gbk.txt"), act("read", path=r"WORK\bom.txt"), act("read", path=r"WORK\crlf.txt"), act("edit", path=r"WORK\crlf.txt", old="一\n二", new="一\n二\n三"), act("read", path=r"WORK\bin.dat"),
      act("edit", path=r"WORK\gbk.txt", old="中文", new="中文 😀"), act("read", path=r"WORK\long.txt"),
      put={"gbk.txt": "中文内容\n".encode("gbk"), "bom.txt": "\ufeff有 BOM\n", "crlf.txt": "一\r\n二\r\n", "bin.dat": bytes(range(256)), "long.txt": "".join(f"第 {i} 行，内容 {'长'*20}\n" for i in range(3000))})
files("commands_reviewed", act("run", command="'你好'; Write-Output 1; exit 3", cwd="WORK"), act("run", command="Get-Content a.ini", cwd="WORK"), act("run", command="Set-Content b.txt '新的' -Encoding utf8; Get-ChildItem -Name", cwd="WORK"),
      act("run", command="Set-Content a.ini 'x'", cwd="WORK", changes=[r"WORK\a.ini"]), act("run", command="if (", cwd="WORK"), act("run", command="dir"), R("command", '{"why":"写一个文件","ok":true}', has="b.txt"),
      put={"a.ini": INI})
files("command_doubted", act("run", command="Remove-Item a.ini", cwd="WORK"), R("command", '{"why":"会删掉"没点名"的文件","ok":false}'), R("command", '{"why":"会删掉文件","ok":false}'), put={"a.ini": INI}, during=lambda t: t.confirm(True))
files("command_refused", act("run", command="Remove-Item a.ini", cwd="WORK"), R("command", '不知道'), R("slow", slow(None, "没有删", [])), put={"a.ini": INI}, during=lambda t: t.confirm(False))
files("commands_all_asked", act("run", command="Get-Date | Out-Null; 'ok'", cwd="WORK"), act("run", command="python a.py", cwd="WORK"), R("slow", slow(None, "没有运行", [])), put={"a.py": "print(1)\n"}, commands="ask", during=lambda t: both(t))
files("command_fails_again", act("run", command="'坏了'; exit 1", cwd="WORK"), *(R("next", fast("run", command="'坏了'; exit 1", cwd="WORK")) for _ in range(3)), R("slow", slow(None, "跑不起来", [])))


async def both(t):
    await t.confirm(True)
    await t.confirm(False)


@case
async def commands_behind(t):
    """In the background: waited for, ended by the model, by the user, and one that goes on after the task."""
    w = str(t.work)
    run_ = lambda c, **m: act("run", command=c, cwd=w, **m)
    t.plan(R("slow", slow(run_("'起'; Start-Sleep 2; '完'", bg=True), plan=A)), R("slow", slow(act("wait", run="r1"), plan=A)), R("slow", slow(run_("Start-Sleep 60", bg=True), plan=A)),
           R("next", fast("end_run", run="r2")), R("next", json.dumps(run_("Start-Sleep 50", bg=True))), R("next", fast("wait", run="r9")), R("slow", slow(None, "放着跑", [])))
    await t.start()
    t.say("跑命令")
    await t.done()
    await t.quiet(4)
    runs = next(m for m in reversed(t.sent) if m["type"] == "runs")["runs"]
    for r in runs:
        t.tell("run.end", id=r["id"])
    await t.until(lambda: not next(m for m in reversed(t.sent) if m["type"] == "runs")["runs"], "the last one to end")


@case
async def words_during_command(t):
    t.plan(R("slow", slow(act("run", command="'起'; Start-Sleep 30", cwd=str(t.work)), plan=A)), R("slow", slow(act("end_run", run="r1"), "停了它", [])))
    await t.start()
    t.say("跑命令")
    await running(t)
    t.say("别跑了")
    await t.done()


@case
async def closed_during_command(t):
    """The app goes without a word."""
    t.plan(R("slow", slow(act("run", command="'起'; Start-Sleep 30", cwd=str(t.work)), plan=A)))
    await t.start()
    t.say("跑命令")
    await running(t)
    await t.end()


@case
async def files_put_back(t):
    a, w = t.put("a.ini", INI), str(t.work)
    t.plan(R("slow", slow(act("read", path=a), plan=A)), R("next", fast("edit", path=a, old="port=80", new="port=81")), R("next", fast("edit", path=a, old="port=81", new="port=82")), R("next", fast("write", path=w+"\\n.txt", content="新\n")))
    await t.start()
    t.say("改端口")
    await t.done()
    await t.quiet()
    n = 0

    async def ask(kind, i, **more):
        nonlocal n
        n += 1
        t.tell(kind, req=n, conversation="k1", id=i, **more)
        await t.until(lambda: t.count("answer", req=n), kind)
        return next(m for m in t.sent if m["type"] == "answer" and m["req"] == n)
    shown = [i for m in t.sent if m["type"] in ("files", "item") for i in re.findall(r'"id": "(f[0-9a-f]+)"', json.dumps(m))]
    for i in dict.fromkeys(shown):
        await ask("file.diff", i)
        await ask("file.diff", i, since=True)
        await ask("file.restore", i)
        await ask("file.diff", i)
        await ask("file.redo", i)
        t.put("a.ini", "别人改过\n")
        await ask("file.restore", i)
        await ask("file.restore", i, force=True)
    await ask("file.diff", "f0")
    await ask("job.close", None)


# ----- the conversation

@case
async def conversation_changes(t):
    t.plan(R("slow", slow(None, "第一个回答", [])), R("slow", slow(None, "第二个回答", [])))
    await t.start()
    t.say("第一个")
    await t.done()
    t.tell("conversation", id="k2", items=[dict(id="i1", kind="user", text="以前的话"), dict(id="i2", kind="reply", text="以前的回答"), dict(id="i3", kind="step", text="点击“A”", ok=True), dict(id="i4", kind="notice", text="已停止"),
                                           dict(id="i5", kind="confirm", text="删除？", yes=False), dict(id="i6", kind="result", title="查资料", text="查好了", state="done", files=[])], workspace=None)
    await asyncio.sleep(1)   # what is looked back on is answered first
    t.say("接着以前的")
    await t.done()
    t.tell("conversation", id="k1", items=[], workspace=str(t.work))
    await asyncio.sleep(1)   # what is looked back on is answered first
    t.say("空的")
    await t.done()
    t.tell("conversation", id=None, items=[])


@case
async def conversation_changes_in_task(t):
    t.plan(R("slow", slow(None, "哪一个？")), R("slow", slow(act("click", "A"), plan=A)))
    await t.start()
    t.say("点一个")
    await t.phase("asking")
    t.tell("conversation", id="k2", items=[])
    await asyncio.sleep(0.5)
    t.say("点 A")
    await t.done()


@case
async def goes_on_after_done(t):
    t.plan(step("click", "A"), R("next", fast("mark", text="点好了")), R("fast", DONE), R("slow", slow(act("click", "B"), plan=A)))
    await t.start()
    t.say("点 A")
    await t.done()
    await asyncio.sleep(0.5)
    t.say("再点 B")
    await t.done()
    await t.quiet(4)
    t.say("新的任务")
    await t.done()


@case
async def compacted(t):
    t.setup["model"]["context"] = 6000
    t.plan(step("click", "A"), *(R("next", fast("click", "ABC"[i % 3], say=f"第 {i} 步，记下 {i*7}"), tokens=2000+300*i) for i in range(14)), R("compact", "做了一些点击。"))
    await t.start()
    t.say("一直点")
    await t.done()


@case
async def compact_fails(t):
    t.setup["model"]["context"] = 4000
    t.plan(step("click", "A"), *(R("next", fast("click", "ABC"[i % 3]), tokens=1500+3000*i) for i in range(12)), R("compact", status=500), R("compact", ""), R("compact", "总结", finish="length"))
    await t.start()
    t.say("一直点")
    await t.done()


# ----- the model fails

def fails(name, *rules, after=None):
    async def f(t):
        t.plan(*map(copy.copy, rules))
        await t.start()
        t.say("做事")
        if after:
            await after(t)
        await t.done()
    CASES[name] = f


async def failed(t):
    await t.phase("error")
    t.tell("retry")


fails("busy_429", R("slow", status=429, headers={"Retry-After": "2"}), step("click", "A"), R("fast", status=503), R("next", fast("click", "B")))
fails("busy_long", *(R("slow", status=429, headers={"Retry-After": "120"}) for _ in range(3)), after=failed)
fails("busy_date", R("slow", status=429, headers={"Retry-After": "Wed, 21 Oct 2027 07:28:00 GMT"}), step("click", "A"))
fails("error_500", *(R("slow", status=500) for _ in range(3)), after=failed)
for code in (400, 401, 402, 403, 404, 413, 422):
    fails(f"error_{code}", *(R("slow", status=code) for _ in range(3)), after=failed)
fails("cut_half", R("slow", slow(act("click", "A"), "点一下", A), cut=True), step("click", "A"), R("next", fast("click", "B"), cut=True), R("next", fast("click", "B")))
fails("cut_always", *(R("slow", slow(act("click", "A"), "点一下", A), cut=True) for _ in range(3)), after=failed)
fails("stream_error", R("slow", "一半", error=True), R("slow", "", finish="insufficient_system_resource"), step("click", "A"))
fails("no_model", R("slow", body="<html>nothing</html>"), R("slow", body="data: {bad json\n\n"), R("slow", body="data: [1]\n\n"), after=failed)
fails("odd_stream", R("slow", body='data:{"choices":[{"delta":{"content":"{\\"intent\\":\\"x\\",\\"done_when\\":\\"y\\",\\"plan\\":[],\\"act\\":null,\\"mark\\":{\\"text\\":\\"半个 \\ud83d 表情\\"}}"},"finish_reason":"stop"}]}\r\n\r\nevent: x\r\ndata: {"choices":null,"usage":null}\r\n\r\ndata: {"choices":[],"usage":{"prompt_tokens":5}}\r\n\r\n'))
fails("length", R("slow", '{"intent":"很长', finish="length"), step("click", "A"), R("fast", "", finish="content_filter"), R("next", fast("click", "B")))


# ----- answers that are not what they should be

def odd(name, *raws, kind="slow"):
    fails(name, *([step("click", "A")] if kind == "fast" else []), *(R("next", r) for r in raws), after=lambda t: asyncio.sleep(0))


odd("not_json", "好的，我来点", "```json\n"+slow(act("click", "A"), plan=A)+"\n```")
odd("half_json", slow(act("click", "A"), plan=A)[:-9], "{", slow(act("click", "A"), plan=A)+"\n然后点 B", )
odd("wrong_types", slow("click", plan=A), slow(act("click", 5), plan=A), slow(dict(target="A"), plan=A), slow([[]], plan=A), slow(act("click", "A"), plan=A))
odd("wrong_plan", json.dumps(dict(intent=5, done_when=None, plan="点", act=act("click", "A"), mark=[1])), json.dumps(dict(intent="x", done_when="y", plan=[1, None, {"a": 1}], act=act("click", "A"), mark=dict(text=""))), "[]", "null", "5", '"x"')
odd("wrong_marks", slow(act("click", "A"), dict(text=None), A), slow(act("click", "A"), dict(target=5, text=["x"]), A), slow(None, dict(text=""), A))
# Not here: a list or an object as "do", for which a task ends with an error in both, and a number as the text of a mark, for which it does in Python only.
odd("nonsense", fast(5), fast("click", ["A"]), fast("click", "B", nth="x"), fast("key", keys=7), fast("type", text=None), fast("scroll", "A", times="many"))
odd("invalid_always", *["不是 JSON"]*9)
odd("odd_numbers", '{"intent":"x","done_when":"y","plan":[],"act":{"do":"scroll","target":"A","times":1e2},"mark":null}', '{"intent":"x","done_when":"y","plan":["a"],"act":{"do":"wait","s":1.0},"mark":null}',
    '{"intent":"x","done_when":"y","plan":["a"],"act":{"do":"key","keys":"down","times":2.0,"nth":NaN},"mark":null}', '{"intent":"x","done_when":"y","plan":["a"],"act":{"do":"click","target":"A","nth":1.50,"n":12345678901234567890},"mark":null}')
odd("fast_odd", "点 B", '{"do":"fly"}', '{"do":"click"}', '{"do":"click","target":"B"', '[{"do":"click","target":"B"},{"do":"click","target":"C"}]', '[]', '{"do":"wait","s":-1}', '{"say":"好"}', '{"do":null}', kind="fast")
odd("doubled_keys", '{"intent":"一","intent":"二","done_when":"y","plan":["a"],"act":{"do":"click","target":"B","target":"A"},"mark":null,"extra":{"a":[1,2.50,"\\u4e2d"]}}')
odd("ignored", '{"ignored":true,"act":null}')


@case
async def odd_text(t):
    s = "中文 😀 half \ud83d \u0000 \u0007 \u2028 \x7f \u200b \"引号\" \\ / </script> é e\u0301 \t end"
    t.world["windows"][0]["nodes"][7]["value"] = s
    t.world["windows"][0]["nodes"].append(node("带\n换行 😀\u0001", rect=(500, 105, 560, 130), parent=1))
    t.plan(R("slow", slow(act("type", text=s), s, A)), R("next", fast("click", "带 换行 😀")))
    await t.start()
    t.say(s)
    await t.done()


# ----- the user's hands, the windows

@case
async def touched(t):
    t.world["on"] = [dict(at=["click", "A"], nth=1, do=[["sleep", 400]])]
    t.plan(R("slow", slow([act("click", "A"), act("click", "B")], plan=A)), R("slow", slow(act("click", "C"), plan=A)))
    await t.start()
    t.say("点")
    await t.acts(1)
    t.desk("touch", "key", "a")
    await t.phase("paused")
    t.desk("touch", "click", [150, 120])
    t.desk("node", 100, "正文", "value", "用户写的")
    await asyncio.sleep(0.4)
    t.tell("resume")
    await t.done()


@case
async def touched_then_words(t):
    t.world["on"] = [dict(at=["click", "A"], nth=1, do=[["sleep", 400]])]
    t.plan(step("click", "A"), R("slow", slow(act("click", "C"), plan=A)))
    await t.start()
    t.say("点")
    await t.acts(1)
    t.desk("touch", "wheel", [150, 300])
    await t.phase("paused")
    t.say("我滚了一下，继续")
    await t.done()


@case
async def covered(t):
    t.plan(step("click", "A"), R("next", fast("click", "B"), hold="b"), R("slow", slow(act("click", "C"), plan=A)))
    await t.start()
    t.say("点")
    await t.requests(1, "fast")
    t.desk("cover", True)
    await t.new(lambda m: m["type"] == "status" and "权限确认" in str(m["status"].get("action")))
    t.release("b")
    await asyncio.sleep(0.5)
    t.desk("cover", False)
    await t.done()


@case
async def windows_and_apps(t):
    t.world["on"] = [dict(at=["click", "保存"], do=[["show", 101]]), dict(at=["click", "否"], do=[["close", 101]])]
    t.plan(R("slow", slow(act("windows"), plan=A)), R("next", fast("open", app="记事本")), R("next", fast("use", window="预算")), R("next", fast("click", "保存")), R("next", fast("click", "否")),
           R("next", fast("open", app="不存在的软件")), R("slow", slow(act("open", app="https://example.com/a?b=1"), plan=A)), R("next", fast("use", window="没有")), R("slow", slow(act("use", window="记事本"), plan=A)))
    await t.start()
    t.say("看看窗口")
    await t.done()


@case
async def window_closes(t):
    t.world["on"] = [dict(at=["click", "A"], do=[["close", 100]]), dict(at=["click", "B"], do=[["set", 200, "locked", True]])]
    t.plan(step("click", "A"), R("next", fast("click", "B")), R("slow", slow(act("click", "正文"), plan=A)), R("slow", slow(None, "关了", [])))
    await t.start()
    t.say("点")
    await t.done()


@case
async def no_windows(t):
    for w in t.world["windows"]:
        w["hidden"] = True
    t.plan(step("click", "A"), R("slow", slow(act("open", app="计算器"), plan=A)), R("slow", slow(act("open", app="记事本"), plan=A)))
    await t.start()
    t.say("点")
    await t.done()


@case
async def target_told(t):
    await t.start()
    t.tell("target", hwnd=200)
    t.say("看这个")
    await t.done()
    t.tell("target", hwnd=999)
    t.say("看那个")
    await t.done()


@case
async def password(t):
    t.world["windows"][0]["password"] = True
    t.plan(R("slow", slow(act("type", text="abc"), plan=A)), R("slow", slow(act("wait", until="password"), "请输入密码", A)), R("slow", slow(None, "好了", [])))
    await t.start()
    t.say("登录")
    await t.new(lambda m: m["type"] == "status" and "请输入密码" in json.dumps(m, ensure_ascii=False))
    await asyncio.sleep(1)
    t.desk("set", 100, "password", False)
    await t.done()


# ----- pictures

@case
async def pictures(t):
    t.world["windows"][0].update(spots=[[20, 60, 90, 120, 30], [200, 100, 300, 200, 120]], nodes=t.world["windows"][0]["nodes"][:1])
    t.world["lines"] = [dict(text="价格", box=[20, 60, 60, 80])]
    t.plan(R("slow", slow(act("look"), plan=A)), R("next", fast("look", img=1, box=[0, 40, 200, 200], detail="high")), R("next", fast("click_at", name="黑块", img=1, x=50, y=80)),
           R("aim", '{"on":"黑块","match":true}', has="黑块"), R("next", fast("drag", name="拖到右边", img=1, **{"from": [50, 80], "to": [250, 150]})), R("aim", '{"from":"黑块","to":"空白","match":false}', has="拖到右边"),
           R("slow", slow(act("scroll", img=1, x=100, y=100, dir="up"), plan=A)), R("next", fast("look", screen=True)), R("next", fast("click_at", name="x", img=9, x=1, y=1)))
    await t.start()
    t.say("看图")
    await t.confirm(True)
    await t.done()


@case
async def waits_for_a_change(t):
    t.world["windows"][0].update(nodes=t.world["windows"][0]["nodes"][:1])
    t.plan(R("slow", slow(act("wait", until="change", max=20), "等你走", A)), R("slow", slow(act("wait", until="text", text=["完成", "失败"], max=20), plan=A)), R("slow", slow(act("wait", until="ask", ask="完了吗", max=20), plan=A)),
           R("slow", slow(act("wait", until="change", max=1), plan=A)))
    await t.start()
    t.say("等等")
    await t.new(lambda m: m["type"] == "status" and "等你走" in json.dumps(m, ensure_ascii=False))
    await asyncio.sleep(1.5)
    t.desk("set", 100, "spots", [[50, 50, 200, 200, 10]])
    await t.requests(2, "slow")
    await asyncio.sleep(1.5)
    t.desk("world", "lines", [dict(text="安装完成", box=[50, 50, 120, 70])])
    t.desk("set", 100, "spots", [[50, 50, 220, 220, 90]])
    await t.requests(3, "slow")
    await asyncio.sleep(1.5)
    t.desk("set", 100, "spots", [[50, 50, 240, 240, 130]])
    await t.done()


# ----- jobs in the background

def give(title="整理", task="把文件整理好", act=None, plan=(), **more):
    return slow(act, None, plan, agent=dict(title=title, task=task, **more))


@case
async def job(t):
    a, w = t.put("a.ini", INI), str(t.work)
    t.plan(R("slow", give(files=[a])), R("work", "先看看。", calls=[("read", dict(path=a)), ("list", dict(path=w))], thoughts="想一想"), R("work", calls=[("edit", dict(path=a, old="port=80", new="port=90"))]),
           R("work", calls=[("run", dict(command="Get-Content a.ini -Encoding utf8", cwd=w))]), R("work", f"改好了，见 [a.ini]({a.replace(chr(92), '/')})。"))
    await t.start()
    t.say("整理一下")
    await t.until(lambda: t.count("jobs") and not t.jobs and any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result")


@case
async def job_then(t):
    t.plan(R("slow", give(then="点 A", plan=["等它", "点 A"])), R("work", "好了。", hold="w"), R("slow", slow(act("click", "A"), plan=A)))
    await t.start()
    t.say("整理完点 A")
    await t.requests(1, "work")
    await asyncio.sleep(1)
    t.release("w")
    await t.quiet(4)
    if j := next((j for j in t.jobs if j["state"] == "offer"), None):
        t.tell("job.go", conversation="k1", id=j["id"], yes=True)
    await t.acts(1)


@case
async def job_asks(t):
    t.plan(R("slow", give()), R("work", calls=[("tell_main", dict(text="用哪个端口？", wait=True))]), R("slow", slow(None, "用哪个端口？", ["回答"])), R("slow", slow(None, "告诉它了", [], agent=dict(to="a1", tell="用 90"))), R("work", "用 90 改好了。"))
    await t.start()
    t.say("整理一下")
    await t.requests(1, "work")
    await t.quiet(2)
    t.say("90")
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result")


@case
async def job_answered(t):
    t.plan(R("slow", give()), R("work", calls=[("tell_main", dict(text="用哪个端口？", wait=True))]), R("slow", slow(None, None, [])), R("work", "用 90 改好了。"))
    await t.start()
    t.say("整理一下")
    await t.until(lambda: any("question" in j for j in t.jobs), "its question")
    await asyncio.sleep(1)
    t.tell("job.answer", conversation="k1", id="a1", text="90")
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result")


@case
async def job_stopped(t):
    t.plan(R("slow", give()), R("work", "好了", hold="w"))
    await t.start()
    t.say("整理一下")
    await t.requests(1, "work")
    await t.quiet(1.5, 1)
    t.tell("job.stop", conversation="k1", id="a1")
    await t.quiet(1)


@case
async def job_words(t):
    """Words to it while it works; a tool it calls waits for them."""
    a = t.put("a.ini", INI)
    t.plan(R("slow", give()), R("work", calls=[("read", dict(path=a)), ("edit", dict(path=a, old="80", new="81"))], hold="w"), R("slow", slow(None, "改成 82", [], agent=dict(to="a1", tell="改成 82"))),
           R("work", calls=[("edit", dict(path=a, old="80", new="82"))]), R("work", "改成 82 了。"))
    await t.start()
    t.say("改端口")
    await t.requests(1, "work")
    await t.quiet(1, 1)
    t.tell("input", focused=True, text=True)
    await asyncio.sleep(0.3)
    t.release("w")
    await asyncio.sleep(1)
    t.say("改成 82")
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result")


@case
async def job_errs(t):
    """Every kind of trouble a worker meets."""
    a, w = t.put("a.ini", INI), str(t.work)
    t.plan(R("slow", give()), R("work", status=500), R("work", "一半", cut=True), R("work", calls=[("read", "{坏的"), ("fly", {}), ("read", dict(path=5, more=1)), ("read", dict(path=w+"\\没有.txt"))]),
           R("work", ""), R("work", "半句", finish="length"), *(R("work", calls=[("read", dict(path=a))]) for _ in range(5)), R("work", "只做了一半。"))
    await t.start()
    t.say("整理一下")
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result", 40)


@case
async def job_fails(t):
    t.plan(R("slow", give()), R("work", status=401), R("slow", slow(None, "后台没做成", [])))
    await t.start()
    t.say("整理一下")
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result", 40)


@case
async def job_asks_to_run(t):
    a = t.put("a.ini", INI)
    t.plan(R("slow", give()), R("work", calls=[("run", dict(command="Remove-Item a.ini", cwd=str(t.work), changes=[a]))]), R("command", '{"why":"删文件","ok":false}'), R("command", '{"why":"删文件","ok":false}'), R("work", "没有删。"))
    await t.start()
    t.say("整理一下")
    await t.confirm(False)
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result", 40)


@case
async def crew(t):
    """Four at once, one after the other in the queue, each told by its title."""
    for n in "甲乙丙丁":
        t.put(n+".txt", n+"\n")
    w = str(t.work)
    t.plan(*(R("slow", give(n, f"读 {n}.txt", act("click", "A"), A)) for n in "甲乙丙丁"), R("slow", slow(None, "都派了", [])))
    for i, n in enumerate("甲乙丙丁"):
        t.plan(R("work", calls=[("read", dict(path=f"{w}\\{n}.txt"))], has=f"读 {n}.txt", hold=n), R("work", f"{n} 读好了。", has=f"读 {n}.txt"))
    t.rules = [r for r in t.rules if r.purpose != "fast"]
    t.plan(*(R("fast", '{"report":"再派一个"}') for _ in range(4)))
    await t.start()
    t.say("分头去做")
    for n in "甲乙丙丁":
        await t.until(lambda: any(f"读 {n}.txt" in a["body"] and a["kind"] == "work" for a in t.asked), n)
        await t.quiet(0.8, 4)
        t.release(n)
        await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" and n in json.dumps(m, ensure_ascii=False) for m in t.sent), "result of "+n)


@case
async def job_left_and_resumed(t):
    a = t.put("a.ini", INI)
    t.plan(R("slow", give()), R("work", calls=[("read", dict(path=a))]), R("work", "没到这里", hold="never"), R("work", "接着做完了。", has="上次"))
    await t.start()
    t.say("整理一下")
    await t.requests(2, "work")
    await t.quiet(1, 1)
    await t.kill()
    t.rules = [r for r in t.rules if r.hold != "never"]
    await t.start(items=[dict(id="i1", kind="user", text="整理一下")])
    await t.until(lambda: t.jobs, "what was left")
    await asyncio.sleep(0.3)
    t.plan(R("work", "接着做完了。"))
    t.tell("job.resume", conversation="k1", id="a1")
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result", 40)


@case
async def task_left_and_resumed(t):
    t.world["on"] = [dict(at=["click", "B"], do=[["sleep", 3000]])]
    t.plan(R("slow", slow(act("click", "A"), "开始了", A)), R("next", fast("click", "B")))
    await t.start()
    t.say("点 A 再点 B")
    await t.acts(2)
    await t.kill()
    t.world["on"] = []
    await t.start(items=[dict(id="i1", kind="user", text="点 A 再点 B")])
    await t.until(lambda: t.jobs, "what was left")
    t.plan(R("slow", slow(act("click", "C"), "接着做", A)))
    t.tell("job.resume", conversation="k1", id="main")
    await t.done()


@case
async def task_left_and_dropped(t):
    t.plan(R("slow", slow(act("click", "A"), "开始了", A)), R("fast", hold="never"))
    await t.start()
    t.say("点 A")
    await t.requests(1, "fast")
    await t.kill()
    await t.start()
    await t.until(lambda: t.jobs, "what was left")
    t.tell("job.stop", conversation="k1", id="main")
    await t.until(lambda: not t.jobs, "it to go")


@case
async def quits_during_task(t):
    t.plan(step("click", "A"), R("fast", hold="never"))
    await t.start()
    t.say("点 A")
    await t.requests(1, "fast")
    t.tell("stop", quitting=True)
    await t.done()
    await t.end()
    t.rules = [r for r in t.rules if r.hold != "never"]
    await t.start()
    await t.until(lambda: t.jobs, "what was left")


# ----- memory, skills, rules

@case
async def memory(t):
    m = t.home/"memory"
    t.put("偏好.md", "叫我小明\n- 用深色\n", m)
    t.put("apps/excel/必读.md", "先看公式栏\n正文", m)
    t.put("apps/excel/经验.md", "筛选后粘贴\n- 注意\n", m)
    t.put("flows/日报.md", "写日报\n1. 打开\n", m)
    f = str(m/"偏好.md")
    t.plan(R("slow", slow(act("read", path=f), plan=A)), R("next", fast("edit", path=f, old="深色", new="浅色")), R("next", fast("write", path=str(m/"flows/周报.md"), content="写周报\n1. x")),
           R("review", json.dumps(dict(items=[dict(kind="经验", path="apps\\excel\\经验.md", text="保存在工具栏\n- 点它", why="试了两次"), dict(kind="偏好", path="偏好.md", text="不要弹窗", why="说过"),
                                              dict(kind="软件", path="..\\x.md", text="坏的", why=""), dict(kind="什么", path="a.md", text="x")]), ensure_ascii=False)))
    await t.start()
    t.say("以后用浅色，记住")
    await t.confirm(True)
    await t.confirm(True)
    await t.done()
    await t.quiet(4)
    t.say("看看记住了没")
    await t.done()


@case
async def review_odd(t):
    (t.home/"memory").mkdir(parents=True, exist_ok=True)
    t.plan(step("click", "没有"), R("slow", fast("click", "A")), R("review", '```json\n{"items":[{"kind":"经验","path":"apps/excel/a.md","text":"一\\n二","why":1},5,{"kind":"偏好"}]}\n```'))
    await t.start()
    t.say("点 A")
    await t.done()


@case
async def rules(t):
    t.put("rules/rules.json", json.dumps([dict(what="不许删除", names=["删除"], keys=["delete"], then="block"), dict(what="保存先问", names=["保存"], keys=["ctrl+s"], app="预算", then="ask")], ensure_ascii=False), t.home/"memory")
    t.plan(step("click", "保存"), R("next", fast("rule", what="不许点 C", names=["C"], keys=[])), R("next", fast("click", "C")), R("slow", slow(None, "规则不让点 C")), R("slow", slow(act("rule", drop=1), plan=A)),
           R("next", fast("rule", drop=9)), step("click", "删除"))
    await t.start()
    t.say("保存再点 C")
    await t.confirm(True)
    await t.phase("asking")
    t.say("去掉第一条规则，再删除")
    await answered(t)


@case
async def skills(t):
    t.put("skills/excel/SKILL.md", "---\nname: excel\ndescription: 处理表格\n---\n# 怎么做\n用 openpyxl。\n", t.home)
    t.put("skills/坏的/SKILL.md", "没有头\n", t.home)
    t.put("skills/web/SKILL.md", "---\nname: web\ndescription: >\n  浏览器\n  怎么用\napps: chrome\n---\n正文\n", t.home)
    p = str(t.home/"skills/excel/SKILL.md")
    t.plan(R("slow", give()), R("work", calls=[("read", dict(path=p))]), R("work", "照着做了。"))
    await t.start()
    t.say("做个表")
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result", 40)


@case
async def guard(t):
    t.setup.update(guard=True)
    t.world["windows"][1]["title"] = "机密 - 微信"
    t.world["fields"] = [[120, 160, 300, 172]]   # too low for the word 密码框, which each side draws its own way
    t.plan(R("slow", slow(act("look"), plan=A)), R("next", fast("click", "A")), R("next", fast("use", window="机密")), R("next", fast("look", screen=True)))
    await t.start()
    t.say("看看")
    await answered(t)


# ----- settings, the way

@case
async def settings_change(t):
    t.plan(step("click", "A"), R("next", fast("click", "B"), hold="b"), R("next", fast("write", path=str(t.work/"x.txt"), content="1")))
    await t.start()
    t.say("点")
    await t.requests(1, "fast")
    t.tell("setup", model=t.at("other-model"), quick=None, trustedDirs=[], commands="ask")
    t.release("b")
    await t.confirm(True)
    await t.done()
    t.say("再来")
    await t.done()


@case
async def tour(t):
    """The task of the first tour: nothing is looked back on, and the next one is an ordinary one."""
    t.setup["tour"] = True
    t.plan(step("click", "A"))
    await t.start()
    t.say("试一下")
    await t.done()
    await t.quiet(4)
    t.say("再来")
    await t.done()


@case
async def notify_off(t):
    t.setup.update(notify=dict(done=False, needed=False))
    t.plan(R("slow", slow(None, "哪个？")), R("slow", slow(None, "好", [])))
    await t.start()
    t.say("问我")
    await t.phase("asking")
    t.say("这个")
    await t.done()


@case
async def way_blocked(t):
    t.auto, t.world["near"] = False, True
    t.plan(step("click", "A"), R("slow", slow(None, "挡住了", [])))
    await t.start()
    t.say("点")
    await t.until(lambda: t.count("way"), "way")
    t.tell("way.clear", id=next(m for m in t.sent if m["type"] == "way")["id"], ok=False)
    await t.done()


@case
async def way_unanswered(t):
    t.auto = False
    t.plan(step("click", "A"))
    await t.start()
    t.say("点")
    await t.done()


@case
async def deepseek(t):
    """The service that gets thinking, limits and its own thoughts back."""
    t.setup.update(model=t.at("deepseek-flash", "api.deepseek.com"), quick=t.at("qwen", "x.aliyuncs.com"))
    a = t.put("a.ini", INI)
    t.plan(R("slow", give(act=act("click", "A"), plan=A), thoughts="先想想"), R("work", "看。", calls=[("read", dict(path=a))], thoughts="想 😀"), R("work", calls=[("run", dict(command="Set-Content c.txt 1", cwd=str(t.work)))], thoughts="再想"), R("work", "好了。"))
    await t.start()
    t.say("整理")
    await t.until(lambda: any(m["type"] == "item" and m["item"]["kind"] == "result" for m in t.sent), "the result", 40)


# ----- the microphone

EARS = dict(enabled=True, trying=False, soon=False)


async def listening(t):
    await t.until(lambda: "listen" in t.orders(), "the program that listens")
    t.hear(type="ready")
    await t.until(lambda: t.count("mic"), "the microphone")


@case
async def voice(t):
    t.setup["mic"] = EARS
    t.plan(step("click", "A"), R("next", fast("click", "B"), hold="b"), R("slow", slow(act("click", "C"), plan=A)), R("wake", "否", has="今天天气"))
    await t.start()
    await listening(t)
    for e in (dict(type="onset"), dict(type="words", text="今天天气不错")):
        t.hear(**e)
        await asyncio.sleep(0.4)
    await asyncio.sleep(1)
    t.hear(type="onset")
    await asyncio.sleep(0.3)
    t.hear(type="words", text="帮我点一下 A")
    await t.requests(1, "fast")
    t.hear(type="onset")
    await asyncio.sleep(0.4)
    t.hear(type="words", text="点 C")
    t.release("b")
    await t.done()


@case
async def voice_noises(t):
    t.setup["mic"] = EARS
    t.plan(step("click", "A"), R("next", fast("click", "B"), hold="b"))
    await t.start()
    await listening(t)
    t.say("点")
    await t.requests(1, "fast")
    for e in (dict(type="onset"), dict(type="nothing"), dict(type="onset"), dict(type="unclear")):
        t.hear(**e)
        await asyncio.sleep(0.4)
    t.release("b")
    t.hear(type="onset")
    await asyncio.sleep(0.4)
    t.hear(type="words", text="继续")
    await t.done()
    t.hear(type="others", app="腾讯会议")
    await asyncio.sleep(0.3)
    t.hear(type="others", app=None)
    await asyncio.sleep(0.3)
    t.hear(type="error", text="打不开麦克风")


@case
async def voice_held(t):
    t.setup["mic"] = EARS
    t.put("rules/words.json", '{"*": ["小明"], "excel": ["透视表"]}', t.home/"memory")
    await t.start()
    await listening(t)
    for on, text in ((True, "帮我点"), (True, ""), (True, "停")):
        t.tell("mic.talk", on=True)
        await asyncio.sleep(0.2)
        t.hear(type="level", level=0.5)
        await asyncio.sleep(0.2)
        t.tell("mic.talk", on=False)
        await asyncio.sleep(0.1)
        t.hear(type="text", text=text)
        await asyncio.sleep(0.6)
    t.tell("mic.talk", on=True)
    await asyncio.sleep(0.2)
    t.tell("mic.talk", on=False, cancel=True)
    t.tell("setup", mic=dict(EARS, enabled=False))


@case
async def voice_confirms(t):
    t.setup["mic"] = EARS
    t.plan(step("click", "发送"), R("next", fast("click", "删除")), R("slow", slow(None, "没删", [])))
    await t.start()
    await listening(t)
    t.say("发")
    for words in (lambda c: c["yes"], lambda c: c["no"]):
        await t.until(lambda: t.confirms, "question")
        await asyncio.sleep(1)
        t.hear(type="onset")
        await asyncio.sleep(0.4)
        t.hear(type="words", text=words(t.confirms[0]))
        await t.until(lambda: not t.confirms, "the answer")
    await t.done()


# ---------- running them ----------

async def pair(name, room, service, exe, keep, tries):
    """Both cores through one scenario, again if they differ: a difference that does not come back is of the time."""
    outs = []
    for k in range(tries):
        got = []
        for side in ("py", "cs"):
            t = Run(side, CASES[name], room, service, exe)
            got.append(await t.play())
            (keep/f"{name}.{side}.json").write_text(json.dumps(got[-1], ensure_ascii=False, indent=1), "utf8", "surrogatepass")
        outs.append(compare(*got))
        if not outs[-1] and got[0]["trouble"]:
            outs[-1] = ["both: "+str(got[0]["trouble"])]
        if not outs[-1]:
            break
    return outs, len(got[0]["unused"])


async def run(args):
    room = ROOT/".lab/tmp/twin"/str(os.getpid())
    keep = Path(args.keep) if args.keep else room/"kept"
    keep.mkdir(parents=True, exist_ok=True)
    random_cases(args.seed, args.random)
    names = [n for n in CASES if not args.names or n in args.names]
    todo, bad = list(names), []

    async def slot(i):
        service = await Service().start()
        while todo:
            name = todo.pop(0)
            start = time.time()
            outs, unused = await pair(name, room/str(i), service, args.exe, keep, args.tries)
            verdict = "same" if len(outs) == 1 and not outs[0] else f"same at try {len(outs)}" if not outs[-1] else "DIFFERENT"
            print(f"{name}: {verdict} ({time.time()-start:.0f} s)" + (f" {unused} answers were not asked for" if unused and "random" not in name else ""))
            if verdict != "same":
                bad.append(name)
                for line in outs[-1] or outs[0]:
                    print("   ", line)
            sys.stdout.flush()
    await asyncio.gather(*(slot(i) for i in range(args.jobs)))
    for i in range(args.jobs):
        shutil.rmtree(room/str(i), ignore_errors=True)
    shutil.rmtree(room, ignore_errors=True)
    print(f"{len(names)} scenarios, {len(names)-len(bad)} the same at once; not: {' '.join(bad) or 'none'}")


def random_cases(seed, many):
    for k in range(many):
        CASES[f"random_{seed}_{k}"] = by_chance(random.Random(f"{seed} {k}"), jobs=k % 3 == 2)


SAID = ["好", "停", "不对，点 B", "继续", "算了", "把端口改成 81", "是", "1", "第二个", "😀", "a\ud83db", " ", "看看 **这个** <b>", "嗯\n还有一行", "长"*400, "stop", "取消"]
NAMES = ["A", "B", "C", "保存", "发送", "删除", "正文", "没有", "a", "预算.xlsx - Excel"]


def by_chance(r, jobs=False):
    """A scenario of random answers; what the user does comes just before an answer, so that it falls into the same moment on both
    sides. Questions are answered by the order they come in. jobs: the main agent gives the work to the background at once.
    Where the steps of that work fall among those of the main agent is of the time only: a search with a pattern takes 0.2 s in Python,
    which starts a process for it, and 0.05 s in C#, and a command as long as PowerShell needs."""
    def path():
        return "WORK\\"+r.choice(["a.ini", "b.txt", "新\\c.md", "没有.txt"])

    def one():
        return r.choice([lambda: act("click", r.choice(NAMES), **r.choice([{}, {}, {"nth": 2}, {"in": "工具栏"}, {"right": True}, {"with": "ctrl"}, {"check": True}])), *[lambda: act("click", r.choice("ABC"))]*5, lambda: act("type", text=r.choice(SAID)),
                         lambda: act("key", keys=r.choice(["enter", "ctrl+s", "down", "alt+f4", "delete", "坏键"]), **r.choice([{}, {"times": 3}])), lambda: act("double", r.choice(NAMES)), lambda: act("wait", s=r.choice([0.1, 0.3, 0, "1"])),
                         lambda: act("mark", r.choice([None, *NAMES]), text=r.choice([*SAID, "是哪一个？"])), lambda: act("select", "正文", text=r.choice(["第一行", "x"])), lambda: act("scroll", r.choice(NAMES), dir=r.choice(["up", "down", "x"]), times=2),
                         lambda: act("view"), lambda: act("windows"), lambda: act("use", window=r.choice(["记事本", "预算", "没有"])), lambda: act("open", app=r.choice(["微信", "记事本", "没有的"])), lambda: act("look", **r.choice([{}, {"detail": "low"}, {"img": 1, "box": [10, 10, 200, 100]}])),
                         lambda: act("click_at", name="点", img=r.choice([1, 2]), x=r.randrange(500), y=r.randrange(400)), lambda: act("read", path=path()), lambda: act("write", path=path(), content=r.choice(SAID)),
                         lambda: act("edit", path=path(), old="80", new="81"), lambda: act("restore", path=path()), lambda: act("list", path="WORK"), lambda: act("search", path="WORK", text="端口"), lambda: act("unmark"),
                         lambda: act("run", command=r.choice(["'x'", "Get-Content a.ini", "Set-Content b.txt 1", "exit 2", "Remove-Item b.txt"]), cwd="WORK"), lambda: act("rule", what="不许点 C", names=["C"], then=r.choice(["block", "ask"])),
                         lambda: act(r.choice(["fly", None, 5]))])()

    def broken(text):
        return text if r.random() < 0.97 else r.choice([text[:r.randrange(len(text))], text+"}", "```json\n"+text+"\n```", text.replace(":", "：", 1), "", "null"])

    def said(kind):
        if kind == "fast":
            return broken(r.choice([DONE, '{"report":"说不准"}', *[json.dumps({**one(), **r.choice([{}, {}, {"say": "进度"}, {"step": 2}, {"report": "x"}])}, ensure_ascii=False) for _ in range(7)]]))
        a = r.choice([None, [one() for _ in range(r.randrange(1, 5))], one(), one(), one(), one()])
        return broken(r.choice([slow(a, r.choice([None, None, dict(text=r.choice(SAID)), dict(text="哪一个？"), dict(target="B", text="这里")]), r.choice([A, A, []]), **r.choice([{}, {}, {"think": True}]))]*6+['{"ignored":true,"act":null}', json.dumps(a, ensure_ascii=False)]))

    def user(world=("touch", "cover", "node", "show", "close")):
        what = r.choice(["say"]*5+["stop", "box", "box", "resume", "setup", "target", "conversation", "retry", *world])
        words, on, n = r.choice(SAID), r.random() < 0.5, r.randrange(100)

        async def f(t):
            if what == "say":
                t.say(words)
            elif what == "box":
                t.tell("input", focused=True, text=on)
                await asyncio.sleep(0.25)
                t.tell("input", focused=False, text=False)
                if n < 60:
                    t.tell("resume")
            elif what == "setup":
                t.tell("setup", trustedDirs=[str(t.work)] if on else [], commands="ask" if n < 30 else "review", quick=t.at("quick-model") if n < 70 else None)
            elif what == "target":
                t.tell("target", hwnd=200 if on else 100)
            elif what == "conversation":
                t.tell("conversation", id="k1" if on else "k2", items=[], workspace=None)
            elif what == "touch":
                t.desk("touch", "key" if on else "click", "a" if on else [150, 120])
            elif what == "cover":
                t.desk("cover", True)
                await asyncio.sleep(0.3)
                t.desk("cover", False)
            elif what == "node":
                t.desk("node", 100, "正文", "value", words)
            elif what.startswith("job."):
                t.tell(what, conversation="k1", id="a1", text=words)
            elif what in ("show", "close"):
                t.desk(what, 101 if on else 300)
            else:
                t.tell(what)
            await asyncio.sleep(0.25)
        return f

    def answer(kind):
        x = r.random()
        more = dict(do=user()) if r.random() < 0.22 else {}
        if x < 0.03:
            return R(kind, status=r.choice([429, 500, 503]), headers=r.choice([{}, {"Retry-After": "1"}]), **more)
        return R(kind, said(kind), cut=x > 0.98, piece=r.choice([3, 16, 200]), **more)
    rules = [answer(kind) for kind, n in (("slow", 14), ("fast", 25)) for _ in range(n)]
    rules += [R("command", r.choice(['{"why":"可以","ok":true}', '{"why":"不好说","ok":false}'])) for _ in range(6)]
    if jobs:
        def call():
            return r.choice([lambda: ("read", dict(path=path())), lambda: ("read", dict(path=path(), start=r.choice([1, 2, "1"]))), lambda: ("list", dict(path="WORK")), lambda: ("search", dict(path="WORK", text="端口", regex=r.choice([True, None]))),
                             lambda: ("write", dict(path=path(), content=r.choice(SAID))), lambda: ("edit", dict(path=path(), old="80", new="81")), lambda: ("restore", dict(path=path())), lambda: ("fly", {}), lambda: ("read", "{坏"),
                             lambda: ("run", dict(command=r.choice(["'x'", "Get-Content a.ini", "Set-Content b.txt 1", "exit 2", "Remove-Item b.txt"]), cwd="WORK")),
                             lambda: ("tell_main", dict(text=r.choice(["用哪个端口？", "先告诉你一声"]), wait=r.random() < 0.5)), lambda: ("wait_run", dict(run="r1"))])()

        def work():
            x = r.random()
            more = dict(do=user(("job.stop", "job.answer", "job.resume"))) if r.random() < 0.3 else {}
            if x < 0.05:
                return R("work", status=r.choice([429, 500, 401]), **more)
            return R("work", r.choice(["", "看看。", "做好了 😀"]), calls=[call() for _ in range(r.randrange(1, 4))] if x < 0.85 else None, thoughts=r.choice(["", "想"]), cut=x > 0.97, **more)
        rules = [R("slow", give(then=r.choice(["", "点 A"]))), *rules, *(work() for _ in range(14))]
    yes = [r.choice([True, True, False]) for _ in range(12)]
    on = [dict(at=["click", x], nth=r.randrange(1, 3), do=[r.choice([["sleep", 200], ["show", 101], ["node", 100, "B", "states", ["不可用"]], ["set", 100, "title", "改名.xlsx - Excel"], ["close", 101]])]) for x in "ABC" if r.random() < 0.5]
    first, nudges = r.choice(["点一下", "改端口", "做事 😀"]), [r.choice(["接着做", "再做一件", "都行"]) for _ in range(5)]

    async def f(t):
        t.put("a.ini", INI)
        t.put("b.txt", "旧的 80 端口\n")
        t.world["on"] = on
        t.plan(*map(copy.copy, rules))
        await t.start()
        t.say(first)
        answers, nudge = list(yes), list(nudges)
        for _ in range(40):
            await t.until(lambda: t.confirms or time.monotonic()-t.last > 2.5 and not t.open, "quiet", 90)
            if t.confirms:
                await t.confirm(answers.pop(0) if answers else False)
                continue
            phase = t.status.get("phase")
            if phase in ("done", "idle") or not nudge:
                break
            nudge.pop(0) if phase != "paused" else None
            t.tell("resume") if phase == "paused" else t.tell("retry") if phase == "error" and len(nudge) % 2 else t.say(nudges[len(nudge)])
        t.tell("stop")
    return f


# ---------- speed ----------

def memory_of(pid):
    """Of the program itself, in MB: the one the launcher of a Python environment started, if there is one."""
    said = subprocess.run(["powershell", "-NoProfile", "-Command", f"$p = Get-CimInstance Win32_Process -Filter 'ProcessId={pid} or ParentProcessId={pid}' | ? Name -match 'python|SightPilot'; "
                           "($p | % { (Get-Process -Id $_.ProcessId).PrivateMemorySize64 } | measure -Maximum).Maximum"], capture_output=True, text=True, creationflags=subprocess.CREATE_NO_WINDOW)
    return int(said.stdout)/2**20


async def speed(args):
    """Time to ready; from the end of an answer to the next request, for a step that only reads the window and for one that clicks
    (most of that is waiting for the window to come to rest); memory at the end."""
    async def long(t):
        t.plan(R("slow", slow(act("view"), plan=A)), *(R("next", fast("view") if i % 4 else fast("click", "ABC"[i % 3])) for i in range(1, 161)))
        for r in t.rules:
            r.wait = 0.02
        await t.start()
        t.say("做很多步")
        await t.until(lambda: t.status.get("outcome") or t.status.get("phase") == "asking", "the end", 140)
        t.memory = memory_of(t.child.pid)
    service, room = await Service().start(), ROOT/".lab/tmp/twin"/str(os.getpid())
    print("       ready   view ms (median, 90 %)   click ms   memory MB   requests")
    for _ in range(3):
        for side in ("py", "cs"):
            t = Run(side, long, room, service, args.exe)
            await t.play()
            steps = {"view": [], "click": []}
            for a, b in zip(t.asked, t.asked[1:]):
                if a["kind"] == b["kind"] == "fast" and '"do": "' in a["said"]:
                    steps[json.loads(a["said"])["do"]].append(1000*(b["began"]-a["ended"]))
            v, c = sorted(steps["view"]), sorted(steps["click"])
            print(f"{side}  {t.ready:6.2f} s   {v[len(v)//2]:6.1f} {v[len(v)*9//10]:6.1f}            {c[len(c)//2]:6.1f}     {t.memory:6.0f}      {len(t.asked)} {t.trouble or ''}", flush=True)
    shutil.rmtree(room, ignore_errors=True)


def main():
    if len(sys.argv) == 3 and sys.argv[1] in ("--core", "--ears"):
        return (core if sys.argv[1] == "--core" else ears)(Path(sys.argv[2]))
    import argparse
    p = argparse.ArgumentParser()
    p.add_argument("what", choices=["run", "speed"])
    p.add_argument("names", nargs="*")
    p.add_argument("--random", type=int, default=0)
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--jobs", type=int, default=3)
    p.add_argument("--tries", type=int, default=3)
    p.add_argument("--keep")
    p.add_argument("--exe", type=Path, default=ROOT/".lab/frontend/artifacts/bin/AgentCheck/debug/SightPilot.AgentCheck.exe")
    args = p.parse_args()
    asyncio.run(run(args) if args.what == "run" else speed(args))


if __name__ == "__main__":
    main()
