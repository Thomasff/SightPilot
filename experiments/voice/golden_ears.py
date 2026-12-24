"""What Python makes of made-up sound, for the C# core to be checked against (app/src/AgentTests). No microphone, no
llama-server: the sound comes from recipes, the detector and the recognizer give made-up answers, and a small server on this
computer stands in for llama-server. No threads either: whatever would run beside the rest runs when a step says so, also
in the middle of a recognition. Run it again whenever ears.py, or Others in others.py, changes.
.lab/env/voice/Scripts/python.exe golden_ears.py [seed] [folder]"""
import base64
import hashlib
import http.client
import json
import queue
import random
import socket
import struct
import sys
import tempfile
import threading
import types
import warnings
from pathlib import Path

import numpy as np

import ears as E
from bench import load
from others import Others
from test_ears import Loud

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
B, RATE = E.BLOCK, E.RATE
warnings.simplefilter("ignore")   # the mean of nothing


def save(name, pairs):
    OUT.mkdir(parents=True, exist_ok=True)
    n = 0
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p, separators=(",", ":")) + "\n")
            n += 1
    print(name, n, (OUT/f"{name}.jsonl").stat().st_size)


def sha(data):
    return hashlib.sha256(data).hexdigest()[:16]


def bits(x):
    """A float32 to the last bit."""
    assert isinstance(x, np.float32), type(x)
    return "nan" if np.isnan(x) else int(x.view(np.uint32))


# ---------- sound: whole numbers and exact steps in double precision only, so that it is the same everywhere ----------

def sound(recipe):
    out = [np.zeros(0, np.float32)]
    for kind, n, *more in recipe:
        i = np.arange(n, dtype=np.uint64)
        if kind == "flat":
            x = np.full(n, more[0])
        elif kind == "noise":
            h = (i*2654435761+more[1]) & 0xffffffff
            h = ((h ^ (h >> np.uint64(15)))*2246822519) & 0xffffffff
            h = ((h ^ (h >> np.uint64(13)))*3266489917) & 0xffffffff
            x = ((h ^ (h >> np.uint64(16))).astype(np.float64)/2147483648-1)*more[0]
        elif kind == "wave":   # nearly a sine
            p = ((i*more[1]) & 0xffff).astype(np.float64)/32768-1
            x = 4*p*(1-np.abs(p))*more[0]
        elif kind == "click":
            x = np.where(i % more[1] == 0, more[0], 0.0)
        out.append(x.astype(np.float32))
    return np.concatenate(out)


LEVELS = [0, 0.1, 0.1, 0.5, 1, 1.7, 0.012, 0.0099, 0.01, 0.011, 1e-3, 1e-4, 3e-5, 1e-6, 1e-20, 1e-30]


def piece(r, n, level=None):
    level = r.choice(LEVELS)*r.choice([1, 1, r.random()]) if level is None else level
    kind = r.choice(["flat", "noise", "noise", "wave", "click"])
    return [kind, n, level] + dict(flat=[], noise=[r.randrange(2**32)], wave=[r.randrange(1, 30000)], click=[r.randrange(1, 3000)])[kind]


def sounds(r):
    def ask(recipe):
        x = sound(recipe)
        parts = E.parts(x)
        mean = np.mean(x**2) if len(x) else np.float32("nan")
        db = 10*np.log10(mean+1e-9)
        level = round(float(np.clip((db-E.FAINT_DB)/(E.FULL_DB-E.FAINT_DB), 0, 1)), 2)
        got = {}
        q = E.Qwen(Path("."), Path("."), 4)
        q._send = lambda method, path, body: got.update(body) or dict(choices=[dict(message=dict(content=""))])
        q._ask("", x[:E.RATE])
        wav = base64.b64decode(got["messages"][1]["content"][0]["input_audio"]["data"])
        return [sha(x.tobytes()), bits(mean), bits(db), level, [len(p) for p in parts], bool(E.Microphone._cut(None, x)), sha(wav)]
    for n in [*range(0, 140), *(r.randrange(140, 5000) for _ in range(500)), *(512*r.randrange(1, 100) for _ in range(200)), *(1600*k+d for k in range(1, 12) for d in (-1, 0, 1))]:
        recipe = [piece(r, n)]
        if r.random() < 0.5:
            k = r.randint(0, n)
            recipe = [piece(r, k), piece(r, n-k)]
        yield recipe, ask(recipe)
    limit = E.JOIN_S*E.RATE
    for k in range(120):
        if k < 6:
            recipe = [piece(r, [limit-1, limit, limit+1][k % 3])]
        elif k < 20:   # equally quiet everywhere or in several places
            recipe = [["flat", r.randrange(limit, 3*limit), r.choice([0, 0.1, 0.3])]]
        else:
            recipe = [piece(r, r.randrange(100, 100000)) for _ in range(r.randint(5, 25))]
        yield recipe, ask(recipe)


# ---------- without threads ----------

class Stop(BaseException):
    """Nothing is left to do."""


class Line:
    """In place of queue.SimpleQueue: getting from an empty one ends the loop that does it."""
    def __init__(self):
        self.all = []

    def put(self, x):
        self.all.append(x)

    def empty(self):
        return not self.all

    def get(self, timeout=None):
        while self.all:
            x = self.all.pop(0)
            if not (isinstance(x, str) and x == "silence"):
                return x
            if timeout is not None:
                raise queue.Empty
        raise Stop


class Later:
    """In place of threading.Thread: kept until a step runs it."""
    all = []

    def __init__(self, target, args=(), daemon=None):
        self.target, self.args = target, args

    def start(self):
        Later.all.append(self)

    def run(self):
        try:
            self.target(*self.args)
        except Stop:
            pass


class Free:
    """In place of threading.Condition."""
    def __enter__(self):
        pass

    def __exit__(self, *_):
        pass

    def notify_all(self):
        pass

    def wait_for(self, what):
        if not what():
            raise Stop


E.queue = types.SimpleNamespace(SimpleQueue=Line, Empty=queue.Empty)
E.threading = types.SimpleNamespace(Lock=threading.Lock, Thread=Later, Condition=Free)
E.time = types.SimpleNamespace(monotonic=__import__("time").monotonic, sleep=lambda s: None)


class Told:
    """A detector that says what was written down for it, whatever it hears."""
    def __init__(self, answers):
        self.answers = answers

    def step(self, block):
        return self.answers.pop(0) if self.answers else (False, [], [])


class Case:
    """One run: its steps are done in turn, everything that happens is written down."""
    def __init__(self, q):
        self.q, self.log, self.replies, self.open = q, [], list(q["replies"]), False
        answers = json.loads(json.dumps(q["answers"]))
        self.detector = (lambda: Told(answers)) if answers is not None else Loud

    def recognize(self, x, names):
        self.log.append(["heard", len(x), sha(x.tobytes()), list(names)])
        reply = self.replies.pop(0) if self.replies else ["say", "好"]
        if reply[0] == "during":
            self.steps(reply[1])
            reply = reply[2]
        if reply[0] == "fail":
            raise RuntimeError
        return reply[1]

    def emit(self, e):
        self.log.append(e)

    def steps(self, steps):
        for step in steps:
            try:
                getattr(self, step[0])(*step[1:])
            except (ValueError, TypeError, AttributeError):
                self.log.append("raised")

    def blocks(self, *recipe):
        x = sound([recipe])
        return [x[i:i+B] for i in range(0, len(x), B)]


class EarsCase(Case):
    def run(self):
        self.ears = E.Ears(self.detector, self.recognize, self.emit)
        self.steps(self.q["steps"])
        self.drain()
        Later.all.clear()
        return self.log

    def sound(self, *recipe):
        for b in self.blocks(*recipe):
            self.ears.feed(b)

    def same(self, n):
        b = np.zeros(B, np.float32)
        for _ in range(n):
            self.ears.feed(b)

    def mute(self, on):
        self.ears.mute(on)

    def names(self, names):
        self.ears.names = names

    def drain(self):
        try:
            self.ears._work()
        except Stop:
            pass


class MicCase(Case):
    def run(self):
        self.broken, self.now = False, []
        case = self

        class Stream:
            def close(self):
                case.log.append("closed")

        def source(put):
            if self.broken:
                raise OSError("坏了")
            self.log.append("opened")
            return Stream()

        class Beside(Others):
            def __call__(self):   # run() is entered for every message here, and makes it from this each time
                return self
        recognize = types.SimpleNamespace(warm=lambda names: self.log.append(["warm", list(names)])) if self.q["warm"] else types.SimpleNamespace()

        class Recognize:
            __call__ = staticmethod(self.recognize)
            if self.q["warm"]:
                warm = staticmethod(recognize.warm)
        self.mic = E.Microphone(source, self.detector, Recognize(), self.emit, Beside(lambda: self.now, lambda p: f"P{p}") if self.q["others"] else None)
        self.steps(self.q["steps"])
        self.drain()
        self.write()
        Later.all.clear()
        return self.log

    def put(self, m):
        self.mic.inbox.put(m)
        try:
            self.mic.run()
        except Stop:
            pass

    def sound(self, *recipe):
        for b in self.blocks(*recipe):
            self.put(b)

    def order(self, m):
        self.put(m)

    def silence(self):
        self.put("silence")

    def breaks(self, on):
        self.broken = on

    def records(self, who):
        self.now = who

    def drain(self):
        if self.mic.ears:
            try:
                self.mic.ears._work()
            except Stop:
                pass

    def write(self):
        waiting = [t for t in Later.all if t.target.__name__ == "_write"]
        Later.all = [t for t in Later.all if t not in waiting]
        for t in waiting:
            t.run()


NAMES = ["Sheet2", "王珞珈", "保存", "A1", "a,b", " x ", "", "😀", "长"*30, "y"*180]
VOICE = [0.1, 0.1, 0.1, 0.5, 0.012, 0.02, 1.5]


def reply(r, nested):
    kind = r.random()
    if nested and kind < 0.3:
        return ["during", nested(), reply(r, None)]
    if kind < 0.4:
        return ["fail"]
    if kind < 0.55:
        return ["say", ""]
    if kind < 0.75:   # around what can be said in the time
        return ["say", r.choice(["字", "😀", "a"])*r.randint(5, 60)]
    return ["say", r.choice(["好", " ", "停一下。", "\n", "Sheet2,王珞珈", "一\0二", "\ud83d"])]


def voice(r, blocks=None):
    return ["sound", *piece(r, B*(blocks or r.choice([1, 3, 4, 5, 6, 10, 20, 30, 31, 32, 40, 60])), r.choice(VOICE))]


def quiet(r, blocks=None):
    return ["sound", "flat", B*(blocks or r.choice([1, 5, 8, 9, 10, 11, 12, 17, 18, 19, 20, 25, 45, 46, 47, 48, 70])), r.choice([0, 0, 0.001, 0.0099])]


def ears_cases(r):
    def steps(n, drains=True):
        out = []
        for _ in range(n):
            k = r.random()
            if k < 0.4:
                out.append(voice(r))
            elif k < 0.8:
                out.append(quiet(r))
                if drains and r.random() < 0.6:
                    out.append(["drain"])
            elif k < 0.92:
                if drains:
                    out.append(["drain"])
            elif k < 0.96:
                out.append(["mute", r.random() < 0.5])
            else:
                out.append(["names", r.sample(NAMES, r.randint(0, 4))])
        return out

    def nonsense():
        """Answers of a detector, most near where the sound is."""
        out = []
        for i in range(1, 160):
            def spans():
                got = []
                while r.random() < 0.12:
                    start = r.choice([max(0, i*B-r.randint(0, 40*B))]*9+[i*B, r.randint(0, 200*B), 0])
                    got.append([start, r.choice([r.randint(0, 30*B), i*B-start, i*B-start-r.randint(0, 9*B), i*B-start]*4+[0, 1, 25*E.RATE])])
                return got
            out.append([i % 40 < r.choice([20, 30, 30, 30]), spans(), spans()])
        return out
    for k in range(480):
        answers = nonsense() if k % 3 == 0 else None
        q = dict(answers=answers, steps=[quiet(r, r.choice([1, 9, 31, 70]))]+steps(r.randint(3, 14)),
                 replies=[reply(r, lambda: steps(r.randint(1, 4), False)) for _ in range(r.randint(0, 8))])
        yield q, EarsCase(q).run()
    for a, gap, b in [(300, 40, 300), (300, 40, 330), (640, 40, 20), (10, 45, 10), (10, 47, 10), (10, 48, 10)]:   # around JOIN_S and JOIN_GAP_S
        q = dict(answers=None, steps=[quiet(r, 31), voice(r, a), quiet(r, gap), voice(r, b), quiet(r, 25)], replies=[])
        yield q, EarsCase(q).run()
    for level, text in [(0.0168, ""), (0.0178, ""), (0.1, "字"*53), (0.1, "字"*54)]:   # around CLEAR_DB, and CHARS_PER_S for 4 s
        q = dict(answers=None, steps=[["names", ["A1"]], quiet(r, 31), ["sound", "flat", 125*B, level], quiet(r, 25)], replies=[["say", text]]*3)
        yield q, EarsCase(q).run()
    for n in (RATE-1, RATE, RATE+1):   # around PLAIN_S
        q = dict(answers=[[True, [], []]]*50+[[False, [[B, n]], []]], steps=[["names", ["A1"]], voice(r, 60)], replies=[])
        yield q, EarsCase(q).run()
    # An hour and more of silence, after which the count starts anew, seen by the place of a talk that begins too early.
    q = dict(answers=None, steps=[["same", 112510], voice(r, 10), quiet(r, 25), ["drain"]], replies=[])
    yield q, EarsCase(q).run()


def mic_cases(r):
    def order():
        m = {}
        for _ in range(r.choice([1, 1, 1, 2, 3])):
            k = r.choice(["listen", "listen", "mute", "talk", "talk", "talk", "near", "near", "names", "anyway", "warm", "cancel", "else"])
            m[k] = r.sample(NAMES, r.randint(0, 4)) if k == "names" else r.choice([True, True, False, False, False, None, 1, 0, "x", "", [], 0.0])\
                if r.random() < 0.15 else r.random() < 0.6
        return ["order", m]

    def steps(n):
        out = []
        for _ in range(n):
            k = r.random()
            if k < 0.36:
                out.append(order())
            elif k < 0.58:
                out.append(voice(r))
            elif k < 0.76:
                out.append(quiet(r))
                if r.random() < 0.5:
                    out.append(["drain"])
            elif k < 0.82:
                out.append(["records", r.sample([4, 8, 12, 1000], r.randint(0, 3))])
            elif k < 0.89:
                out.append(["drain"])
            elif k < 0.95:
                out.append(["write"])
            elif k < 0.97:
                out.append(["silence"])
            else:
                out.append(["breaks", r.random() < 0.4])
        return out

    def talk():
        """As the user does it."""
        held = [["order", dict(talk=True)], *([quiet(r)] if r.random() < 0.5 else []), voice(r), quiet(r), ["order", dict(talk=False)], quiet(r, 9)]
        out = [["order", dict(near=True)], voice(r, r.randint(1, 8)), *held] if r.random() < 0.5 else held
        return [["order", dict(listen=True)], quiet(r), *out, ["write"], voice(r), quiet(r), ["drain"]] if r.random() < 0.5 else out
    inner = lambda: [s for s in steps(r.randint(1, 4)) if s[0] not in ("drain", "write")]   # noqa: E731
    for k in range(550):
        q = dict(answers=None, warm=r.random() < 0.4, others=r.random() < 0.5, steps=(talk() if k % 2 else [["order", dict(listen=True)]])+steps(r.randint(3, 16)),
                 replies=[reply(r, inner) for _ in range(r.randint(0, 6))])
        if k % 25 == 0:   # long enough to be cut
            q["steps"][1:1] = [["order", dict(talk=True)], *(voice(r, r.randint(100, 500)) for _ in range(3)), ["order", dict(talk=False)], quiet(r, 9), ["write"]]
        yield q, MicCase(q).run()


def others_cases(r):
    for _ in range(450):
        steps, now, at, step = [], [], r.choice([0, 0, 3.7, 1e4]), r.choice([0.1, 0.096, 0.032, 0.3, 0.25])
        for _ in range(r.randint(5, 60)):
            if r.random() < 0.15:
                now = r.sample([4, 8, 12, 16, 5000], r.randint(0, 3))
            if r.random() < 0.05:
                steps.append("allow")
            at += step
            steps.append([at, now])
        got = []
        others = Others(lambda: s[1], lambda p: f"P{p}")
        for s in steps:
            got.append(others.allow() if s == "allow" else others.look(s[0]))
        yield steps, got


def load_cases(r):
    with tempfile.TemporaryDirectory(prefix="sightpilot-") as folder:
        path = Path(folder)/"a.wav"
        for _ in range(500):
            channels, rate, width = r.choice([1, 1, 2, 3]), r.choice([16000, 16000, 8000, 11025, 22050, 44100, 48000, 15999]), r.choice([2]*12+[1, 3])
            data = r.randbytes(channels*width*r.choice([0, 1, 2, 3, r.randint(4, 300)]))
            fmt = struct.pack("<HHIIHH", r.choice([1]*12+[3]), channels, rate, rate*channels*width, channels*width, 8*width)
            chunks = [(b"fmt ", fmt), (b"data", data)]
            if r.random() < 0.3:
                chunks.insert(r.randint(0, 2), (b"LIST", r.randbytes(r.randint(0, 9))))
            if r.random() < 0.05:
                chunks.reverse()
            body = b"WAVE"+b"".join(k+struct.pack("<I", len(c))+c+b"\0"*(len(c) % 2) for k, c in chunks)
            raw = r.choice([b"RIFF"]*20+[b"RIFX"])+struct.pack("<I", len(body))+body
            path.write_bytes(raw)
            try:
                x = load(path)
                assert x.dtype == np.float32
                got = [len(x), sha(x.tobytes())]
            except Exception:
                got = "raised"
            yield base64.b64encode(raw).decode(), got


# ---------- the recognizer ----------

def answer(status, body, how="length"):
    body = body if isinstance(body, bytes) else body.encode()
    head = f"HTTP/1.1 {status}\r\nContent-Type: application/json\r\n".encode()
    if how == "chunked":
        half = len(body)//2
        return head+b"Transfer-Encoding: chunked\r\n\r\n"+b"".join(b"%x\r\n%s\r\n" % (len(p), p) for p in (body[:half], body[half:]) if p)+b"0\r\n\r\n"
    if how == "short":
        return head+b"Content-Length: %d\r\n\r\n" % (len(body)+5)+body
    return head+(b"\r\n" if how == "close" else b"Content-Length: %d\r\n\r\n" % len(body))+body


def talk(content, **more):
    return json.dumps(dict(choices=[dict(message=dict(content=content))], **more), ensure_ascii=False)


class QwenCase:
    """The server answers what was written down for it, byte by byte, and closes the connection."""
    def __init__(self, q):
        self.q, self.log, self.posts, self.healths, self.starts = q, [], list(q["posts"]), list(q["healths"]), list(q["starts"])
        self.server = None

    def popen(self, args, **_):
        how = self.starts.pop(0) if self.starts else "ok"
        self.log.append(["start", *args[:-1]] if not any(x[0] == "start" for x in self.log) else ["start"])
        if how == "missing":
            raise FileNotFoundError
        case, s = self, socket.create_server(("127.0.0.1", int(args[-1])))

        class Process:
            code = 1 if how == "dead" else None

            def poll(self):
                return self.code

            def kill(self):
                case.log.append("kill")
                s.close()

            def wait(self):
                pass
        threading_thread(target=self.serve, args=(s,), daemon=True).start()
        self.server = Process()
        return self.server

    def serve(self, s):
        while True:
            try:
                c, _ = s.accept()
            except OSError:
                return
            with c, c.makefile("rb") as f:
                method, path, _ = f.readline().decode().split()
                size = 0
                while (line := f.readline().strip()):
                    if line.lower().startswith(b"content-length:"):
                        size = int(line.split(b":")[1])
                body = f.read(size)
                if method == "GET":
                    self.log.append([method, path, len(body)])
                    raw = self.healths.pop(0) if self.healths else GOOD_HEALTH
                else:
                    m = json.loads(body)
                    self.log.append([method, path, m["id_slot"], m["messages"][0]["content"], m["max_tokens"], sha(body)])
                    raw = self.posts.pop(0) if self.posts else GOOD
                raw = raw.encode("latin1")
                c.sendall(raw)
                head, _, body = raw.partition(b"\r\n\r\n")
                if raw.endswith(b"\r\n0\r\n\r\n") or head.endswith(b"Content-Length: %d" % len(body)):
                    # Complete, so the other end closes first and the connection leaves nothing behind. Windows keeps the
                    # port of one closed from here for minutes, and thousands of them use up the ports of the computer.
                    f.read(1)
                    c.setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("hh", 1, 0))

    def run(self):
        E.subprocess = types.SimpleNamespace(Popen=self.popen, DEVNULL=None, CREATE_NO_WINDOW=0)
        q = E.Qwen(Path(self.q["models"]), Path(self.q["llama"]), self.q["threads"])
        dead = False
        for kind, *more in self.q["steps"]:
            if kind == "ask":
                try:
                    self.log.append(["said", q(sound(more[0]), more[1])])
                except (OSError, http.client.HTTPException):
                    self.log.append(["raised", "os"])
                except Exception:
                    self.log.append(["raised", "other"])
                self.log.append(["timings", q.timings])
            elif kind == "warm":
                q.warm(more[0])
                worker = Later.all[-1] if Later.all else None
                if worker and not dead:
                    try:
                        worker.run()
                    except Exception:
                        dead = True
                        self.log.append("warm ended")
            elif kind == "ends" and self.server:
                self.server.code = 1
        Later.all.clear()
        if q.server:
            q._stop()
        return self.log


GOOD, GOOD_HEALTH = answer("200 OK", talk(" 好 ")).decode("latin1"), answer("200 OK", '{"status":"ok"}').decode("latin1")
threading_thread = threading.Thread


def qwen_cases(r):
    E.end_together = lambda: None
    E.print = lambda *_, **__: None   # what it tells of a failed warm-up
    words = ["保存", "撤消", "A1", "B7", "王珞珈", "😀😀", "Sheet2", "x"]
    lists = [[], [], ["保存", "撤消", "A1"], ["保存", "撤消", "B7"], ["😀😀😀", "甲"], ["😀😀😀", "乙", "丙"], ["😀", "\ud83d"], ["x"]]

    def post():
        k = r.random()
        if k < 0.5:
            return answer("200 OK", talk(r.choice(["好", "\u3000停\x1c", "", " ", "一\n二", "😀"]), timings=r.choice([None, 1.0, {"a": 1.50}])), r.choice(["length", "close", "chunked"]))
        if k < 0.62:
            return answer("200 OK", r.choice([talk(None), talk(0), talk(1), talk([]), talk([1]), talk({}), talk(False), talk(0.0), talk(True), "{}", "[]", "null", "1", '{"choices":[]}', '{"choices":{}}',
                                              '{"choices":[{}]}', '{"choices":[{"message":{}}]}', '{"choices":[{"message":null}],"timings":7}', '{"choices":"ab"}', '{"choices":null}']))
        if k < 0.7:
            return answer("200 OK", r.choice(["", "nonsense", "{", talk("好")+"x", b"\xff\xfe\xfd", b"\xef\xbb\xbf"+talk("好").encode(), b'{"choices":[{"message":{"content":"\xe5\xa5"}}]}', '{"choices":NaN}']))
        if k < 0.8:
            return answer(r.choice(["500 Internal Server Error", "503 Loading", "404 Not Found", "201 Created", "302 Found"]), "{}")
        if k < 0.86:
            return answer("200 OK", talk("好"), "short")
        if k < 0.92:
            return r.choice([b"", b"nonsense\r\n\r\n", b"HTTP/1.1 200\r\n\r\n", b"\0\0\0"])
        return answer("200 OK", talk("好"))

    for k in range(250):
        steps = []
        for _ in range(r.randint(1, 9)):
            names = r.choice(lists) if r.random() < 0.6 else r.sample(words, r.randint(1, 4))
            steps.append(r.choices([["ask", [piece(r, r.randint(0, 900))], names], ["warm", names], ["ends"]], [6, 3, 1])[0])
        healths = [answer("503 Loading", "{}")]*r.randint(0, 2) if r.random() < 0.15 else []
        if r.random() < 0.04:
            healths.append(answer("200 OK", "ok"))
        q = dict(models=r.choice(["E:/a b/models", "m\\n"]), llama=r.choice(["C:/", "x/y"]), threads=r.choice([4, 2]), steps=steps,
                 posts=[p.decode("latin1") for p in ([answer("200 OK", talk("")) if r.random() < 0.8 else post()]+[post() for _ in range(r.randint(0, 6))])],
                 healths=[h.decode("latin1") for h in healths], starts=[r.choice(["ok", "ok", "ok", "missing"]) for _ in range(r.randint(0, 3))] if k % 4 == 0 else [])
        if r.random() < 0.05:   # ended while it loads
            q["starts"], q["healths"] = ["dead"], [answer("503 Loading", "{}").decode("latin1")]
        yield q, QwenCase(q).run()


if __name__ == "__main__":
    seed = int(sys.argv[1]) if len(sys.argv) > 1 else 1
    for name, cases in dict(ears_sound=sounds, ears_steps=ears_cases, ears_mic=mic_cases, ears_others=others_cases, ears_load=load_cases, ears_qwen=qwen_cases).items():
        save(name, cases(random.Random(f"{name} {seed}")))
