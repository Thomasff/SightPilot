"""What Python makes of made-up traces, for the C# core to be checked against (app/src/AgentTests, LeftTest). Run it again
whenever left.py changes.
python golden_left.py [seed] [folder]"""
import base64
import hashlib
import json
import random
import sys
import tempfile
import zlib
from pathlib import Path

sys.path[:0] = [str(Path(__file__).resolve().parents[1]/"correction")]
import left as L  # noqa: E402

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
TEXTS = ["做事", "用蓝色", "点 A，再点 B", "", " ", "it's", 'say "hi"', "😀👍🏽", "a\nb\r\n\tc", "\u200b\u2028\x7f\x00", "{\"plan\":[]}", "𐐀é\u0301", "「」", "\\n", "\ud83d"]
ODD = [None, True, False, 0, 1, -1, 2, 1.0, 0.0, -0.0, 2.5, 1e16, 1e-7, 1e400, -10**30, 10**25, float("nan"), "", "x", [], {}, [1, "a'b", None, [True]], {"a": "it's \"x\"\u200b\ud83d", "b": [1.0]}, ["做"], [""]]
SHORT = 40      # characters of a text recorded as it is
KINDS = ["start", "again", "user", "ignored", "understood", "reply", "act", "acted", "watching", "watched", "mark", "agent", "mail", "resume", "idle", "summarizing", "summarized",
         "no_summary", "call", "stop", "leave", "end", "review", "kept", "stale", "weighed"]
USUAL = [1, 1, 4, 2, 2, 8, 10, 10, 2, 2, 3, 2, 2, 2, 2, 2, 2, 1, 6, 0.2, 0.2, 0.2, 2, 1, 1, 1]


def save(name, pairs):
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p) + "\n")
    print(name, len(pairs))


def tried(ask):
    try:
        return ask()
    except Exception:
        return {"raises": True}


def short(x):
    """A long text as its length and hash."""
    s = x if isinstance(x, str) else str(x)
    return s if len(s) <= SHORT else [len(s), hashlib.md5(s.encode("utf-16-le", "surrogatepass")).hexdigest()]


def told(file):
    left = L.read(file)
    if left is None:
        return None
    return dict(task=str(left.task), at=left.at, title=short(left.title), words=[short(w) for w in left.words], said=[short(x[0]) for x in left.said],
                opening=tried(lambda: short(left.opening())), brief=tried(lambda: short(left.brief())))


class Maker:
    def __init__(self, r):
        self.r = r

    def text(self):
        r = self.r
        if r.random() < 0.08:
            n = r.choice([L.LINE-40, L.LINE-1, L.LINE, L.LINE+1, 3000, 9000]) if r.random() < 0.8 else r.randint(1300, 1600)
            return r.choice(["长", "😀", "a😀", "很b"])*(n//r.choice([1, 1, 2]))
        return "".join(r.choice(TEXTS) for _ in range(r.randint(1, 2)))

    def action(self):
        r = self.r
        a = {"do": r.choice(["click", "click", "type", "look", "view", "wait", "read", "write", "search", "list", "windows", "Look"])}
        for k in r.sample(["target", "text", "s", "path", "x", "check"], r.randint(0, 3)):
            a[k] = r.choice([self.text(), 3, -2.50, True, None, 1e22, ["a"], {"z": 1, "a": 2}])
        return a

    def raw(self):
        r = self.r
        o = {}
        for k in r.sample(["intent", "plan", "done_when", "act", "step", "ignored", "say", "mark"], r.randint(1, 6)):
            o[k] = dict(intent=self.text(), done_when=self.text(), say=self.text(), mark=None, act=self.action(), plan=r.choice([["一", "二"], [], ["一"], "一", None, [1, {"b": 1.0}]]),
                        step=r.choice([1, 2, 3, 0, -1, True, False, 2.0, "2", None, 10**30, [1]]), ignored=r.choice([True, True, False, 1, "true"]))[k]
        text = json.dumps(o, ensure_ascii=r.random() < 0.3)
        how = r.random()
        if how < 0.05:
            text = text[:r.randrange(len(text))]
        elif how < 0.12:
            text = r.choice(["好的：", "```json\n", "[1] "]) + text + r.choice(["\n```", '{"step": 9}', "完"])
        elif how < 0.16:
            step = r.choice(["2", "x", "true", "2.0"])
            text = f'<|DSML|invoke name="click"><|DSML|parameter name="step" string="{r.choice(["true", "false"])}">{step}</|DSML|parameter></|DSML|invoke>'
        elif how < 0.19:
            text = r.choice(["", "没有", "{", "{\"step\": -0}", "{\"step\": 1e2}", "{\"step\": 1, \"step\": 4}", "{\"step\": NaN}"])
        return text

    def entry(self, kind, bad):
        r = self.r
        e = dict(kind=kind)
        if kind in ("start", "user"):
            e |= dict(text=self.text())
            if kind == "start":
                e["at"] = r.choice([1, 1766500000000, 5])
                if r.random() < 0.2:
                    e |= dict(opening=self.text(), words=[self.text() for _ in range(r.randint(0, 3))])
            if r.random() < 0.4:
                e["voice"] = r.random() < 0.6
        elif kind in ("reply", "kept"):
            e |= dict(layer=r.choice(["slow", "slow", "fast", "act"]), raw=self.raw() if r.random() < 0.95 else None, v=1, ms=20)
        elif kind in ("act", "watching"):
            e["act"] = self.action()
            if r.random() < 0.6:
                e["window"] = r.choice(["预算.xlsx - Excel", "记事本", "", "a”b"])
        elif kind in ("acted", "watched"):
            e["note"] = self.text()
            if r.random() < 0.8:
                e["ok"] = r.random() < 0.7
        elif kind in ("mark", "mail", "summarized", "no_summary"):
            e["text"] = self.text() if r.random() < 0.95 else r.choice(ODD)
        elif kind == "agent":
            e |= dict(act={}, ok=True, note=self.text())
        elif kind == "resume":
            e["changed"] = r.random() < 0.6
        elif kind == "idle":
            e["status"] = r.choice(["waiting", "waiting", "done", "proposed", "failed"])
        elif kind == "end":
            e["status"] = r.choice(["stopped", "stopped", "done"])
        elif kind == "stop" and r.random() < 0.6:
            e["closing"] = True
        if r.random() < bad:
            keys = [k for k in e if k != "kind"] or ["kind"]
            k = r.choice(keys + ["kind"]*(r.random() < 0.1))
            if r.random() < 0.3:
                del e[k]
            else:
                e[k] = r.choice(ODD)
        return e

    def task(self, bad):
        """The entries of one task. Without bad ones they come in an order that can be."""
        r, out = self.r, [self.entry("start", bad)]
        summed = False
        for _ in range(r.choice([0, 1, 3, 8, 16, 40])):
            kind = r.choices(KINDS, USUAL)[0]
            if kind == "start" and r.random() < 0.8 or kind == "summarized" and not summed and r.random() < 0.97:
                continue
            out.append(self.entry(kind, bad))
            if kind in ("act", "watching") and r.random() < 0.6:
                out.append(self.entry("acted" if kind == "act" else "watched", bad))
            summed = kind == "summarizing" or summed and kind != "summarized"
        if r.random() < 0.03:
            del out[0]
        return out

    def trace(self):
        r = self.r
        bad = r.choice([0, 0, 0, 0.01, 0.1])
        names = r.sample(["t1", "t2", "t3", "a1", "a2"], r.randint(1, 3)) if r.random() < 0.9 else [r.choice([1, 1.0, True, 0, False, None, 2.5, float("nan"), "1", 10**20, 1e20, []]) for _ in range(2)]
        rows = [[dict(time=1, task=n, **e) for e in self.task(bad)] or [dict(task=n)] for n in names]
        flat = []
        while rows:   # jobs in between; now and then one after the other
            row = r.choice(rows) if r.random() < 0.7 else rows[0]
            n = r.randint(1, len(row)) if r.random() < 0.5 else 1
            flat += row[:n]
            del row[:n]
            rows = [x for x in rows if x]
        if r.random() < 0.03:
            del flat[r.randrange(len(flat))]["task"]
        lines = [json.dumps(e, ensure_ascii=False).encode("utf8", "surrogatepass") if r.random() < 0.9 else json.dumps(e).encode() for e in flat]
        for _ in range(r.choice([0, 0, 0, 1, 3])):
            i = r.randrange(len(lines))
            how, line = r.randrange(8), lines[i]
            cut = r.randrange(len(line)+1)
            lines[i] = [line[:cut], line[cut:], line[:cut]+b"\xff"+line[cut:], line+b"\r", b"\xef\xbb\xbf"+line, line.decode("utf8", "replace").encode(r.choice(["gbk", "utf-16-le"]), "replace"),
                        r.choice([b"", b"null", b"[]", b"1", b'"kind"', b"\0"*9, b"{}", b"\0\0", b"1\0"]), line+line][how]
        text = b"\n".join(lines)
        return text + b"\n" if r.random() < 0.85 else text


def edges():
    """Traces whose lines, or all of them together, are just as long as may be, or one off."""
    row = lambda kind, **e: json.dumps(dict(task="t1", kind=kind, **e), ensure_ascii=False).encode("utf8")
    act = dict(do="type", text="")
    unknown = len(f"中断时正在执行 {L.told(act)}，没有记下结果，可能做成了，也可能没有")
    for n in range(L.LINE-1, L.LINE+2):
        for x in ("长", "😀", "a😀"):
            text = lambda less: (x*n)[:n-less]
            for rest in ([row("mark", text=text(6))], [row("mail", text=text(7))], [row("agent", note=text(0))], [row("act", act=act), row("acted", note=text(len(f"已执行 {L.told(act)}：")))],
                         [row("act", act=dict(act, text=text(unknown))), row("again")], [row("user", text=text(0)), row("act", act=dict(act, text=text(0)))]):
                yield b"\n".join([row("start", at=5, text="做事"), *rest])
            yield row("start", at=5, text="做事", opening=text(0), words=["一", text(0)])
    for off in range(-2, 3):
        for x in ("长", "a😀"):
            for more in ([], [row("summarizing")], [row("agent", note="")], [row("user", text="用蓝色")]):
                sizes = [L.STORY+off-11*1000, *[1000]*11]
                yield b"\n".join([row("start", at=5, text="做事"), row("agent", note="最早"), row("agent", note=""), *(row("agent", note=(x*n)[:n]) for n in sizes), *more])
    for note in ([], {}, [1], {"a": 1}, [0]*L.LINE, [0]*(L.LINE+1)):   # no text, but it has a length
        yield b"\n".join([row("start", at=5, text="做事"), row("agent", note=note)])
        yield b"\n".join([row("start", at=5, text="做事"), row("agent", note=note), *[row("agent", note="长"*1000)]*12])
    same = [row("user", text="用蓝色"), row("understood"), row("user", text="用蓝色", voice=True), row("user", text="用蓝色", voice=True), row("ignored")]
    yield b"\n".join([row("start", at=5, text="用蓝色"), *same, row("user", text="点 A"), *same])


def main():
    make = Maker(random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 2))
    out = []
    with tempfile.TemporaryDirectory(prefix="sightpilot-") as folder:
        file = Path(folder)/"trace.jsonl"
        for raw in [*edges(), *(make.trace() for _ in range(1700))]:
            file.write_bytes(raw)
            out.append([base64.b64encode(zlib.compress(raw, 9)).decode(), tried(lambda: told(file))])
    kept = [a for _, a in out]
    print("none", kept.count(None), "raised", kept.count({"raises": True}), "opening raised", sum(isinstance(a, dict) and a.get("opening") == {"raises": True} for a in kept))
    save("left", out)


if __name__ == "__main__":
    main()
