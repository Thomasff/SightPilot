"""What Python does with made-up jobs in the background, for the C# core to be checked against (app/src/AgentTests). The
model and the tools follow a script, and what the main agent and the user do is tied to its steps, not to time.
Run it again whenever crew.py or worker.py change.
python golden_crew.py [seed] [folder]
With FULL=1 in the environment texts are recorded whole instead of by their hashes, to see what differs."""
import asyncio
import base64
import contextlib
import copy
import hashlib
import io
import itertools
import json
import os
import random
import re
import shutil
import struct
import sys
import tempfile
import time
import types
import warnings
import zlib
from pathlib import Path
from unittest import mock

sys.path.append(str(Path(__file__).resolve().parents[1]/"desktop"))
import crew as C  # noqa: E402
import office  # noqa: E402
import worker as W  # noqa: E402

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
FULL = os.environ.get("FULL")
W.RETRY_S = (0, 0)
W.GRACE_S = 0.2
STUCK_S = 0.1   # nothing happened for so long: it waits while the user speaks
ERRORS = dict(RuntimeError=RuntimeError, FileNotFoundError=FileNotFoundError, ValueError=ValueError, PermissionError=PermissionError)
PNG = base64.b64decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==")


def brief(x):
    text = x if isinstance(x, str) else json.dumps(x)
    return text if FULL else hashlib.sha256(json.dumps(text).encode()).hexdigest()[:12]


def fine(messages):
    """What the services refuse: a call without its result right after it, or a result without its call."""
    want = []
    for m in messages:
        if m["role"] == "tool":
            if m["tool_call_id"] not in want:
                return False
            want.remove(m["tool_call_id"])
        elif want:
            return False
        else:
            want = [c["id"] for c in m.get("tool_calls") or ()]
    return not want


# ---------- a script played ----------

class Play:
    """script: dict(context, keep, chars, first: ops, replies, tools, later: lists of ops). All that can be seen goes to log."""
    name = "假模型"

    def __init__(self, script, folder):
        self.script, self.folder = script, Path(folder)
        self.replies, self.tools_, self.log, self.full, self.steps = list(script["replies"]), list(script["tools"]), [], False, 0
        W.KEEP_ROUNDS, W.KEEP_CHARS = script["keep"], script["chars"]
        self.crew = C.Crew(self.folder/"k", self)

    def plain(self, text):
        return re.sub(r'"at": \d+', '"at": 0', text.replace(str(self.folder), "<T>").replace(json.dumps(str(self.folder))[1:-1], "<T>"))

    def note(self, *what):
        self.steps += 1
        self.log.append(list(what))

    # what a crew needs of the host

    def model(self):
        return None if self.script.get("keyless") else self

    def context(self):
        return self.script["context"]

    def toolkit(self, worker):
        return self

    def changed(self, crew):
        self.note("changed", " ".join(f"{w.id}:{w.state}:{w.action or ''}" for w in crew.workers))

    def message(self, crew, m):
        self.note("message", m.worker.id, m.kind, m.then, brief(self.plain(m.text)))

    def spend(self, crew, usage):
        return self.full

    def about(self):
        return "今天是 2026-12-24 \n"

    def trail(self, worker, entry):
        self.note("trail", worker.id, brief(entry))

    # the model and the tools

    schemas = [dict(type="function", function=dict(name="read", parameters=dict(type="object")))]

    def compacted(self, paths):
        return "".join(f"正文 {p}" for p in paths)

    def under_way(self):
        return self.script["under_way"]

    async def chat(self, messages, tools, max_tokens=16000, purpose="work"):
        self.note("asked", purpose, len(messages), len(tools), fine(messages), brief(messages))
        step = self.replies.pop(0) if self.replies else dict(reply=dict(message=dict(role="assistant", content="完"), finish="stop", ms=1, usage=None))
        self.do(step.get("ops", ()))
        return copy.deepcopy(step["reply"])

    async def call(self, name, args, worker, may_start, stopped):
        t = self.tools_.pop(0) if self.tools_ else dict(ok=True, text="好了")
        self.do(t.get("ops", ()))
        may = await may_start(t["may"]) if "may" in t else None
        self.note("tool", worker.id, name, may, stopped(), brief(args))
        if "error" in t:
            raise ERRORS[t["error"]]("x")
        return t["ok"], t["text"], [p.replace("<T>", str(self.folder)) for p in t.get("pictures", ())]

    # the main agent and the user

    def do(self, ops):
        for op in ops:
            what, *a = op
            try:
                self.note(what, self.op(what, *a))
            except ValueError as err:
                self.note(what, "ValueError", str(err))

    def op(self, what, *a):
        c = self.crew
        if what == "dispatch":
            task, files, then, words, title = a
            return c.dispatch(task, files, then, words, title).id
        if what == "tell":
            ident, text, words, by, then = a
            return c.tell(ident, text, words, by, then).state
        if what == "stop":
            return [w.id for w in c.stop(*a)]
        if what == "take":
            return [[brief(self.plain(str(m))), m.then] for m in c.take()]
        if what == "told":
            return brief(self.plain(c.get(*a).told()))
        if what == "touch":
            return c.get(a[0]).touch(a[1])
        if what == "full":
            self.full = a[0]
            return None
        if what == "roster":
            return brief(self.plain(c.roster()))
        return dict(resume=c.resume, drop=c.drop_then, spoke=c.spoke, hold=c.hold)[what](*a)

    async def quiet(self):
        """Until nothing is under way, or it waits for the user to stop speaking."""
        seen, since = self.steps, time.monotonic()
        while any(w.job for w in self.crew.workers) or self.crew.line:
            await asyncio.sleep(0)
            if self.steps != seen:
                seen, since = self.steps, time.monotonic()
            elif self.crew.held and time.monotonic() > since+STUCK_S:
                return

    async def run(self):
        self.do(self.script["first"])
        for ops in self.script["later"]:
            await self.quiet()
            if ops == ["reload"]:
                await self.crew.close()
                self.note("closed")
                self.crew = C.Crew(self.folder/"k", self)
                continue
            self.do(ops)
        self.crew.hold(False)
        await self.quiet()
        self.do([["roster"], *(["told", w.id] for w in self.crew.workers), ["take"], ["roster"]])
        await self.crew.close()
        return [self.log, self.files()]

    def files(self):
        out = []
        for p in sorted((self.folder/"k").rglob("*.*"), key=lambda p: str(p.relative_to(self.folder))):
            data = p.read_bytes()
            out.append([p.parent.name+"/"+p.name, [brief(x) for x in self.plain(data.decode("latin-1")).split("\n")] if p.suffix == ".jsonl" else hashlib.sha256(data).hexdigest()[:12]])
        return out


def elsewhere(data, folder):
    data = data.replace(json.dumps(folder)[1:-1].encode(), b"C:\\\\w").replace(folder.encode(), b"C:\\w")
    return base64.b64encode(zlib.compress(re.sub(rb'"at": \d+', b'"at": 1766600000000', data))).decode()


def play(script):
    folder = tempfile.mkdtemp(prefix="sightpilot-")
    try:
        (Path(folder)/"p.png").write_bytes(PNG)
        p = Play(script, folder)
        with contextlib.redirect_stderr(io.StringIO()):
            answer = asyncio.run(p.run())
        kept = {f.name: elsewhere(f.read_bytes(), folder) for f in (Path(folder)/"k"/"agents").glob("*")}   # to be found again, and no names of this machine 
        return answer, kept
    finally:
        shutil.rmtree(folder, True)


# ---------- made-up scripts ----------

BITS = ["改", "端口", "好了", " ", "\n", "x", "8080", "😀", "“行”", "\\", '"', "\t", "\u3000", "é", "C:\\a", "\x1c", "\u2028", "、"]
PATHS = ["C:\\a\\b.txt", "C:\\a\\B.txt", "C:/a/b.txt", "C:\\s\\docx\\SKILL.md", "C:\\s\\skill.MD", "C:\\a\\", "\\\\", "", "C:/a/b//", "C:\\a\\..\\c.ini", "D:\\表\\😀.xlsx", 5, None]
TOOLS = ["read", "read", "read", "write", "write", "edit", "restore", "list", "search", "run", "run", "wait_run", "end_run", "别的"]
FAILED = ["http-503", "http-503", "http-429", "network:ReadTimeout", "network:incomplete", "http-400", "http-402", "http-413", "content_filter", "insufficient_system_resource"]


class Maker:
    def __init__(self, r):
        self.r, self.n = r, 0

    def text(self, most=6):
        r = self.r
        if r.random() < 0.012:
            return r.choice(["长", "字😀", "a b\n"])*r.randint(400, 1600)
        return "".join(r.choice(BITS) for _ in range(r.randint(0, most)))

    def half(self):
        """Text that may hold half a character."""
        return self.text() + (self.r.choice(["\ud83d", "\ude00x", "\ud83d\ud83d"]) if self.r.random() < 0.1 else "")

    def ident(self):
        return self.r.choice(["a1", "a1", "a1", "a2", "a2", "a3", "a9"])

    def words(self):
        return [self.text(4) for _ in range(self.r.choice([0, 0, 1, 1, 2]))]

    def dispatch(self):
        r = self.r
        return ["dispatch", self.text(12) or "做", r.choice([[], [], ["C:\\a\\b.txt"], ["a", "b"]]), r.choice([None, None, "", "重启软件", "写进 F1"]), self.words(), r.choice(["", "", "改端口", self.text(20)*3])]

    def op(self):
        r, k = self.r, self.r.random()
        if k < 0.42:
            by = r.choice(["main", "main", "user"])
            return ["tell", self.ident(), self.text(), self.words(), by, r.choice([None, None, None, "", "看效果"]) if by == "main" else None]
        if k < 0.6:
            return ["stop", *r.choice([[self.ident(), "main"], [self.ident(), "main"], [self.ident(), "user"], [self.ident(), "user"], [None, "user"], [None, "main"]])]
        if k < 0.68:
            return ["resume", self.ident()]
        if k < 0.74:
            return ["spoke"]
        if k < 0.8:
            return ["take"]
        if k < 0.84:
            return ["drop", self.ident()]
        if k < 0.88:
            return ["told", self.ident()]
        if k < 0.91:
            return ["touch", self.ident(), r.choice([p for p in PATHS if isinstance(p, str) and p[1:2] == ":"])]
        if k < 0.94:
            return ["full", r.random() < 0.5]
        if k < 0.97:
            return ["hold", r.random() < 0.6]
        return self.dispatch()

    def ops(self, often):
        return [self.op() for _ in range(self.r.randint(1, 2))] if self.r.random() < often else []

    def args(self, name):
        r = self.r
        if name == "tell_main":
            a = dict(text=r.choice([self.text(), "哪个？", "哪个？", "", " \n", 5]), wait=r.choice([True, True, True, False, False, "true", None, 1]))
            return a if r.random() < 0.95 else {}
        a = {}
        if r.random() < 0.9:
            a["path"] = r.choice(PATHS)
            if a["path"] == "" and name in ("write", "edit", "restore"):   # would be the folder this runs in
                a["path"] = "C:\\"
        if name == "run":
            a.update(command=self.half(), changes=r.choice([[], ["C:\\没有\\x"], ["C:\\没有\\x", 5, ""], "x", None]))
        if r.random() < 0.3:
            a[r.choice(["a", "b", "字", "\u007f", "😀", "\uffff"])] = r.choice([1, 1.0, 1e20, True, None, [1, "é"], {"b": 1, "a": 2}])
        return a

    def reply(self, calls):
        r, k = self.r, self.r.random()
        if k < 0.1:
            return dict(message=None, finish=r.choice(FAILED), ms=1, usage=None)
        usage = r.choice([None, {}, dict(prompt_tokens=0, completion_tokens=3), dict(prompt_tokens=r.randint(1, 900)), *[dict(prompt_tokens=r.randint(1, 900), completion_tokens=r.randint(0, 90), more=dict(cached=1.5))]*4,
                          dict(prompt_tokens=r.randint(900, 4000), completion_tokens=None)])
        message = dict(role="assistant", content=r.choice([self.half(), self.half(), "", None]) if calls or r.random() < 0.3 else self.half() or "好了")
        if r.random() < 0.6:
            message["reasoning_content"] = self.half()
        broken = []
        if calls:
            message["tool_calls"] = []
            names = [r.choice(TOOLS if r.random() < 0.75 else ["tell_main"]) for _ in range(r.choice([1, 1, 1, 2, 3]))]
            for name in names:
                self.n += 1
                args = json.dumps(self.args(name), ensure_ascii=r.random() < 0.5)
                if r.random() < 0.05:
                    broken.append(f"c{self.n}")
                    args = "{}"
                message["tool_calls"].append(dict(id=f"c{self.n}", type="function", function=dict(name=name, arguments=args)))
        finish = "length" if r.random() < 0.08 else "tool_calls" if calls else "stop"
        return dict(message=message, finish=finish, ms=r.randint(1, 99), usage=usage, broken=broken)

    def tool(self, often):
        r = self.r
        t = dict(ok=r.random() < 0.8, text=self.half())
        if ops := self.ops(often):
            t["ops"] = ops
        if r.random() < 0.3:
            t["may"] = r.random() < 0.5
        if r.random() < 0.08:
            t["error"] = r.choice(list(ERRORS))
        if r.random() < 0.15:
            t["pictures"] = r.choice([["<T>\\p.png"], ["<T>\\p.png", "C:\\没有\\x.png"], ["C:\\没有\\x.png"], ["<T>\\p.png", "<T>\\p.png"]])
        return t

    def script(self):
        r = self.r
        often, calls = r.choice([0.05, 0.15, 0.4]), r.choice([0.5, 0.75, 0.9])
        same = r.random() < 0.15    # the same call again and again
        replies = [dict(reply=self.reply(r.random() < calls), **(dict(ops=o) if (o := self.ops(often)) else {})) for _ in range(r.randint(1, 16))]
        if same:
            f = dict(name=r.choice(["read", "write", "wait_run"]), arguments=json.dumps(dict(path="C:\\a", x=1)))
            for i, step in enumerate(replies[:r.randint(3, 8)]):
                step["reply"] = dict(message=dict(role="assistant", content="", tool_calls=[dict(id=f"s{i}", type="function", function=dict(f))]), finish="tool_calls", ms=1, usage=None)
        later = [["reload"] if r.random() < 0.3 else self.ops(1) + self.ops(0.5) for _ in range(r.randint(1, 6))]
        script = dict(context=r.choice([None, None, 0, 1500, 3000, 6000, 1_000_000]), keep=r.choice([1, 2, 3, 3]), chars=r.choice([300, 2000, 60_000]), under_way=r.choice(["", "", "后台命令 r1：还在跑"]),
                      first=[self.dispatch() for _ in range(r.choice([1, 1, 2, 3]))], replies=replies, tools=[self.tool(often) for _ in range(14)], later=later)
        if r.random() < 0.02:
            script["keyless"] = True
        return script


# ---------- files as they may be found ----------

def spoil(r, data):
    lines = data.split(b"\n")
    for _ in range(r.choice([0, 0, 1, 1, 2])):
        k, i = r.random(), r.randrange(len(lines))
        if k < 0.45:
            data = b"\n".join(lines)
            lines = data[:r.randint(0, len(data))].split(b"\n")
        elif k < 0.6:
            lines.insert(i, r.choice([b"", b"{", b"\0\0\0\0", b"\xff\xfe", b'{"kind": "later", "x": 1}', b"5", b"null", b"[1]", b'{"x": 1}', b"\xef\xbb\xbf{}"]))
        elif k < 0.75 and len(lines) > 1:
            del lines[i]
        elif k < 0.9:
            with contextlib.suppress(ValueError, TypeError):   # may be broken already
                e = json.loads(lines[i])
                del e[r.choice(list(e))]
                lines[i] = json.dumps(e, ensure_ascii=False).encode()
        else:
            lines[i] = lines[i].replace("好".encode(), b"\xe5\xa5", 1)
    return b"\n".join(lines)


def found(files):
    """What is made of files that were there, and how the first job goes on from them."""
    folder = tempfile.mkdtemp(prefix="sightpilot-")
    try:
        at = Path(folder)/"k"/"agents"
        at.mkdir(parents=True)
        for name, data in files.items():
            (at/name).write_bytes(zlib.decompress(base64.b64decode(data)))
        with contextlib.redirect_stderr(io.StringIO()):
            p = Play(dict(context=None, keep=3, chars=60_000, replies=[], tools=[], under_way="", first=[], later=[]), folder)
            read = [[w.id, w.title, brief(w.task), w.files, w.given, w.words, brief(json.dumps(w.messages)), w.heard, [[t["text"], t["note"], t["words"], t["keep"]] for t in w.mail], w.long,
                     *(getattr(w, k) if k != "result" else brief(w.result or "") for k in W.SAVED)] for w in p.crew.workers]
            size = sum(f.stat().st_size for f in at.iterdir())
            p.script["first"] = [["resume", w.id] for w in p.crew.workers[:1]]
            return [p.crew.last, size, read, asyncio.run(p.run())]
    finally:
        shutil.rmtree(folder, True)


# ---------- pictures ----------

def pictures(r):
    from PIL import Image, ImageOps

    def smooth(w, h, mode="RGB"):
        a = Image.linear_gradient("L").resize((w, h))
        b = Image.radial_gradient("L").resize((w, h))
        img = Image.merge("RGB", (a, b, ImageOps.invert(a)))
        if mode in ("RGBA", "LA"):
            img = img.convert("RGBA")
            img.putalpha(b.point(lambda v: max(0, min(255, v*2-100))))
        if mode == "I;16":
            return a.convert("I").point(lambda v: v*200).convert("I;16")
        return img.convert(mode)

    def file(img, kind, **more):
        out = io.BytesIO()
        img.save(out, kind, **more)
        return out.getvalue()

    def chunk(name, data):
        return struct.pack(">I", len(data))+name+data+struct.pack(">I", zlib.crc32(name+data))

    def rows(w, h, depth, color):
        wide = (w*depth*{0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[color]+7)//8
        return b"".join(bytes([r.randrange(5)])+bytes((x//7+y*3) & 255 if x % 11 else r.randrange(256) for x in range(wide)) for y in range(h))

    def interlaced(w, h, depth, color):
        passes = ((0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2))
        return png(w, h, depth, color, raw=b"".join(rows((w-x+a-1)//a, (h-y+b-1)//b, depth, color) for x, y, a, b in passes), lace=1)

    def png(w, h, depth, color, more=(), raw=None, lace=0):
        raw = raw if raw is not None else rows(w, h, depth, color)
        return b"\x89PNG\r\n\x1a\n"+chunk(b"IHDR", struct.pack(">II5B", w, h, depth, color, 0, 0, lace))+b"".join(chunk(*m) for m in more)+chunk(b"IDAT", zlib.compress(raw))+chunk(b"IEND", b"")

    big = [(2001, 9), (9, 2001), (2100, 30), (3000, 2), (4100, 40), (8001, 7), (7, 8003), (1, 5000), (9000, 45), (2500, 3)]
    out = []
    for i, size in enumerate(big):
        for mode in ("RGB", "RGBA", "L", "LA", "P", "1", "I;16"):
            if i < 4 or mode in ("RGB", "RGBA"):
                out.append((f"png {mode} {size}", file(smooth(*size, mode), "PNG"), "exact"))
    for i in range(24):   # in black and white it shows in which order the rounding was done
        size, mode = (r.randint(2001, 2100) if i % 2 else r.randint(2001, 9000), r.randint(2, 24)), r.choice(["L", "L", "LA"])
        noise = Image.frombytes(mode, size, bytes(r.choice((0, 255)) for _ in range(size[0]*size[1]*len(mode))))
        out.append((f"noise {i} {mode} {size}", file(noise if i % 4 < 2 else noise.transpose(Image.Transpose.TRANSPOSE), "PNG"), "exact"))
    colors = bytes(r.randrange(256) for _ in range(90))
    for depth, color in ((1, 0), (2, 0), (4, 0), (8, 0), (16, 0), (8, 2), (16, 2), (1, 3), (2, 3), (4, 3), (8, 3), (8, 4), (16, 4), (8, 6), (16, 6), (3, 0), (16, 3)):
        plte = [(b"PLTE", colors)] if color == 3 else []
        clear = [(b"tRNS", dict([(0, b"\0\3"), (2, b"\0\3\0\4\0\5"), (3, b"\xff\0\x80\x10")]).get(color, b"\0\0"))]
        out += [(f"png raw {depth} {color}", png(2005, 5, depth, color, plte), "exact"), (f"png clear {depth} {color}", png(2005, 5, depth, color, plte+clear), "exact")]
    small = file(smooth(40, 30), "PNG")
    profile = b"profile "*40
    out += [("small png", small, "exact"), ("png with a profile", file(smooth(2050, 5), "PNG", icc_profile=profile), "exact"), *[(f"png interlaced {depth} {color}", interlaced(2005, 9, depth, color), "exact") for depth, color in ((1, 0), (8, 2), (16, 6))],
            ("png no end", small[:-20], "exact"), ("png cut in its head", small[:30], "exact"), ("png bad sum", small[:20]+b"\1"+small[21:], "exact"), ("png cut", file(smooth(2100, 30), "PNG")[:-300], "exact"),
            ("png no pixels", png(20, 20, 8, 2, raw=b""), "exact"), ("png big, no pixels", png(2020, 20, 8, 2, raw=b""), "exact"), ("png short tRNS", png(20, 2, 8, 2, [(b"tRNS", b"\0")]), "exact"),
            ("png gamma", png(2005, 5, 8, 2, [(b"gAMA", struct.pack(">I", 100000))]), "exact"), ("png short gamma", png(20, 5, 8, 2, [(b"gAMA", b"\0")]), "exact"),
            ("png unknown", png(20, 5, 8, 2, [(b"abCd", b"xyz")]), "exact"), ("png no width", png(0, 5, 8, 2), "exact"), ("png bomb", png(20000, 20000, 8, 2, raw=b""), "exact"),
            ("png heavy", png(1300, 1200, 8, 2, raw=b"".join(b"\0"+bytes(3900) for _ in range(1200)))+bytes(1 << 22), "exact")]
    for size in ((40, 30), (2100, 33)):
        for mode in ("RGB", "L", "CMYK"):
            out.append((f"jpeg {mode} {size}", file(smooth(*size, mode), "JPEG", quality=90), "near"))
        out += [(f"jpeg progressive {size}", file(smooth(*size), "JPEG", progressive=True), "near"), (f"jpeg turned {size}", file(smooth(*size), "JPEG", exif=turned(Image)), "near"),
                (f"mpo {size}", file(smooth(*size), "MPO", save_all=True, append_images=[smooth(*size)]), "near"), (f"mpo of one {size}", file(smooth(*size), "MPO"), "near"),
                (f"jpeg profile {size}", file(smooth(*size), "JPEG", icc_profile=profile), "near"), (f"jpeg cut {size}", file(smooth(*size), "JPEG")[:-150], "near"),
                (f"jpeg cut in its head {size}", file(smooth(*size), "JPEG")[:100], "near"), (f"jpeg no end {size}", file(smooth(*size), "JPEG")[:-2], "near")]
        for mode in ("P", "L", "RGB", "RGBA"):
            out.append((f"gif {mode} {size}", file(smooth(*size, mode), "GIF"), "exact"))
        g = file(smooth(*size, "P"), "GIF")
        out += [(f"gif larger frame {size}", g[:6]+b"\5\0\5\0"+g[10:], "exact"), (f"gif larger screen {size}", g[:6]+struct.pack("<HH", size[0]+30, size[1]+3)+g[10:], "exact"), (f"gif cut {size}", g[:-200], "exact"), (f"gif cut in its head {size}", g[:20], "exact"),
                (f"gif without an image {size}", g[:13]+b";", "exact"),
                (f"webp {size}", file(smooth(*size), "WEBP"), "near"), (f"webp exact {size}", file(smooth(*size, "RGBA"), "WEBP", lossless=True), "near"), (f"webp cut {size}", file(smooth(*size), "WEBP")[:-10], "near"),
                (f"webp profile {size}", file(smooth(*size), "WEBP", icc_profile=profile), "near")]
        for mode in ("RGB", "L", "P", "1", "RGBA"):
            out.append((f"bmp {mode} {size}", file(smooth(size[0], 5, mode), "BMP"), "exact"))
        out += [(f"tiff {size}", file(smooth(*size), "TIFF", compression="tiff_lzw"), "exact"), (f"bmp cut {size}", file(smooth(size[0], 5), "BMP")[:-99], "exact")]
    return [*out, ("nothing", b"", "exact"), ("text", b"x", "exact"), ("zeros", bytes(50), "exact"), ("bm", b"BM", "exact")]


def cuts(r):
    """Small pictures, and what becomes of them when their file ends after 0, 1, 2, ... bytes."""
    from PIL import Image

    def look(data):
        try:
            with Image.open(io.BytesIO(data)) as img:
                return img.convert("RGB").tobytes()
        except Exception as err:
            return type(err).__name__

    def file(kind, w, h, mode="RGB", colors=(0, 60, 200, 255), **more):
        out = io.BytesIO()
        img = Image.frombytes("RGB", (w, h), bytes(r.choice(colors) for _ in range(w*h*3))).convert(mode)
        img.save(out, kind, **more)
        return out.getvalue()

    png = file("PNG", 9, 7)
    text = struct.pack(">I", 22)+b"tEXta\0"+b"b"*20
    small = [("png", png), ("png P", file("PNG", 12, 9, "P")), ("png with text", png[:-12]+text+struct.pack(">I", zlib.crc32(text[4:]))+png[-12:]),
             ("jpeg", file("JPEG", 20, 15)), ("jpeg progressive", file("JPEG", 20, 15, progressive=True)), ("jpeg gray", file("JPEG", 9, 8, "L")),
             ("gif", file("GIF", 40, 30, "P")), ("gif of two colors", file("GIF", 90, 30, "1")), ("gif of one color", file("GIF", 200, 100, "L", (9,))), ("gif with clear parts", file("GIF", 20, 15, "RGBA")),
             ("webp", file("WEBP", 20, 15)), ("webp exact", file("WEBP", 9, 7, "RGBA", lossless=True)), ("bmp", file("BMP", 8, 7)),   # of a width that needs no filling up: Windows wants that too
             ("png that moves", file("PNG", 9, 7, save_all=True, append_images=[Image.new("RGB", (9, 7), "red")])), ("png with junk", png[:-12]+b"\xff"*30)]
    out = []
    for name, data in small:
        whole = look(data)
        seen = [got if isinstance(got := look(data[:n]), str) else "whole" if got == whole else "in part" for n in range(len(data)+1)]
        out.append([name, base64.b64encode(zlib.compress(data)).decode(), [[len(list(g)), k] for k, g in itertools.groupby(seen)]])
    return out


def turned(Image):
    exif = Image.Exif()
    exif[0x112] = 6
    return exif


def prepared(data, how, folder):
    from PIL import Image
    path = Path(folder)/"x"
    path.write_bytes(data)
    try:
        got, kind = W.picture(str(path))
    except (OSError, ValueError, SyntaxError):
        return None
    except Exception as err:
        return type(err).__name__
    if got == data:
        return [kind, "as it is"]
    img = Image.open(io.BytesIO(got))
    return [kind, *img.size, len(img.mode), hashlib.sha256(img.info.get("icc_profile") or b"").hexdigest()[:12], hashlib.sha256(img.tobytes()).hexdigest()[:12] if how == "exact" else base64.b64encode(zlib.compress(img.tobytes())).decode()]


def shown(data, how, folder):
    """The picture as the main agent is shown it, or the name of the error."""
    path, got = Path(folder)/"y", []
    path.write_bytes(data)
    with mock.patch.object(office, "scaled", lambda img, _: got.append(img) or (img, "")):
        try:
            office.DeskEx.keep_file(types.SimpleNamespace(images=[], pics={}), str(path))
        except Exception as err:
            return type(err).__name__
    raw = got[0].tobytes()
    return [*got[0].size, hashlib.sha256(raw).hexdigest()[:12] if how == "exact" else base64.b64encode(zlib.compress(raw)).decode()]


def main():
    warnings.simplefilter("ignore")
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)
    many = int(os.environ.get("MANY", 1))
    jobs, files = [], []
    for _ in range(250*many):
        script = Maker(r).script()
        answer, kept = play(script)
        jobs.append([script, answer])
        if sum(map(len, kept.values())) < 4000 and len(files) < 150*many:
            kept = {n: base64.b64encode(zlib.compress(spoil(r, zlib.decompress(base64.b64decode(d))))).decode() for n, d in kept.items()}
            files.append([kept, found(kept)])
    with tempfile.TemporaryDirectory(prefix="sightpilot-") as folder:
        images = [[[name, how, base64.b64encode(zlib.compress(data)).decode()], prepared(data, how, folder), shown(data, how, folder)] for name, data, how in pictures(r)]
    OUT.mkdir(parents=True, exist_ok=True)
    for name, pairs in (("crew_jobs", jobs), ("crew_files", files), ("crew_pictures", images), ("crew_cuts", cuts(r))):
        with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
            for p in pairs:
                f.write(json.dumps(p, separators=(",", ":"))+"\n")
        print(name, len(pairs), (OUT/f"{name}.jsonl").stat().st_size)
    kinds = [x[0] for _, (log, _) in jobs for x in log]
    print({k: kinds.count(k) for k in sorted(set(kinds))}, sum(x[1] == "compact" for _, (log, _) in jobs for x in log if x[0] == "asked"), "not fine:", sum(not x[4] for _, (log, _) in jobs for x in log if x[0] == "asked"))


if __name__ == "__main__":
    main()
