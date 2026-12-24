"""What backup.py and skills.py answer, for the C# core to be checked against (app/src/AgentTests, BackupTest and
SkillsTest). Made-up inputs in a temp folder only; run it again whenever the functions change.
python golden_backup.py [seed] [folder]"""
import base64
import hashlib
import json
import os
import random
import sys
import tempfile
from pathlib import Path
from unittest import mock

import backup as B
import skills as S
from tools import _put

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"


def save(name, pairs):
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p) + "\n")
    print(name, len(pairs))


def b64(raw):
    return base64.b64encode(raw).decode()


# --- differences ---

LINES = ["a", "b", "c", "d", "e", "", " ", "\t", "字", "😀", "é", "\u0301", "\r", "a\rb", "x"*299, "x"*300, "x"*301, "😀"*300, "😀"*301, "字"*900]


def side(r, most):
    """(what the test makes a file from, its content)."""
    enc = r.choice(["utf-8", "utf-8", "utf-8-sig", "utf-16-le", "utf-16-be", "gbk"])
    end = r.choice(["\n", "\n", "\r\n", None])
    some, most = r.choice([(3, most), (8, most), (14, most), (14, 3), (len(LINES), 8)])
    text = "".join(s + (end or r.choice(["\n", "\r\n"])) for s in r.choices(LINES[:some], k=r.randint(0, most)))
    if r.random() < 0.3:
        text += r.choice(["last", "", "\n\n", "\r\n", "😀"])
    return text, enc, end, some


def raw_of(text, enc):
    boms = {"utf-8-sig": b"", "utf-16-le": b"\xff\xfe", "utf-16-be": b"\xfe\xff"}
    return boms.get(enc, b"") + text.encode(enc, "replace")


def altered(r, text, end, some):
    lines = text.split("\n")
    for _ in range(r.choice([0, 1, 1, 2, 5, 20])):
        i = r.randrange(len(lines)+1)
        what = r.random()
        if what < 0.35:
            lines[i:i+1] = [r.choice(LINES[:some]) + ("\r" if end == "\r\n" else "")]
        elif what < 0.65:
            lines[i:i] = r.choices(LINES[:some], k=r.randint(1, 4))
        elif what < 0.9:
            del lines[i:i+r.randint(1, 5)]
        else:
            lines[i:i] = lines[max(0, i-6):i]
    return "\n".join(lines)


def diffs(r, tmp):
    asked = []
    for _ in range(2000):
        text, enc, end, some = side(r, 60)
        a, b = raw_of(text, enc), raw_of(altered(r, text, end, some), enc if r.random() < 0.9 else r.choice(["utf-8", "utf-16-le"]))
        what = r.random()
        if what < 0.04:
            a = None
        elif what < 0.08:
            b = None
        elif what < 0.1:
            b = a + r.choice([b"\0", b"\xff", b"\x80", b"\r\n", b"\n"])
        elif what < 0.12:
            a = b"" if r.random() < 0.5 else a
            b = r.choice([b"", b"\n", b"\r\n", b"\xef\xbb\xbf", b"\xff\xfe"])
        asked.append([a if a is None else b64(a), b if b is None else b64(b), r.choice([1 << 20]*20 + [0, 5, 40])])
    for _ in range(60):     # thousands of lines, around the limits
        def many(total):
            parts = []
            while total > 0:
                n = min(total, r.choice([1, 3, 10, 100, 1000, 2500]))
                parts.append([r.choice(["a", "b", "字"]), n, r.choice([1, 7, 100, 100000, 100000]), r.choice(["\n", "\n", "\n", "\r\n"])])
                total -= n
            return parts
        common = many(r.choice([0, 5, 200, 3000]))
        n = r.choice([190, 200, 398, 400, 401, 1000, 2499, 2500, 2501, 4999, 5000, 5001])
        a, b = many(n), r.choice([[], many(r.choice([1, 199, 5000-n if n < 5000 else 1, 5001-n if n < 5000 else 2]))])
        whole = [["utf-8", *common, *a, *common], [r.choice(["utf-8", "utf-16-le"]), *common, *b, *common]]
        asked.append([*(whole if r.random() < 0.5 else whole[::-1]), 1 << 20])
    out = []
    for q in asked:
        files = []
        for name, s in zip("ab", q):
            f = tmp/name
            files.append(None if s is None else f)
            if isinstance(s, str):
                f.write_bytes(base64.b64decode(s))
            elif s:
                f.write_bytes(raw_of("".join(f"{start}{i % mod}{end}" for start, n, mod, end in s[1:] for i in range(n)), s[0]))
        try:
            got = [[x["op"], x["text"]] for x in B._compare(B._text(files[0], q[2]), B._text(files[1], q[2]))]
            if len(got) > 40:
                got = [len(got), hashlib.sha256(json.dumps(got).encode()).hexdigest(), *got[:10]]
        except ValueError as err:
            got = str(err)
        out.append([q, got])
    save("backup_diff", out)


# --- what may happen to a backup ---

class Crash(BaseException):
    pass


class Replay:
    """BackupTest.cs has the same class."""

    def __init__(self, tmp, most):
        self.root, self.folder, self.most = tmp/"r", tmp/"h"/"f", most
        self.root.mkdir()
        self.ids, self.binned, self.stuck = [], 0, False
        self.open()

    def open(self):
        def recycle(path):
            if self.stuck:
                raise OSError("stuck")
            os.remove(path)
            self.binned += 1
        self.b = B.Backup(self.folder, recycle=recycle, most=self.most)

    def path(self, name):
        return str(self.root/name)

    def id(self, n):
        return self.ids[n] if n < len(self.ids) else "f0"

    def number(self, ident):
        if ident not in self.ids:
            self.ids.append(ident)
        return f"#{self.ids.index(ident)}"

    def run(self, steps):
        out = []
        for op in steps:
            try:
                got = self.do(*op)
            except ValueError as err:
                got = "ValueError " + str(err).replace(str(self.root), "~")
            except OSError:
                got = "OSError"
            out.append([got, self.state()])
            end = B.time.time() + 0.002     # ids and the names of spoilt indexes come from the clock and may be given twice within one tick
            while B.time.time() < end:
                pass
        return out

    def do(self, what, *a):
        return getattr(self, "do_"+what)(*a)

    def do_put(self, name, text):
        p = Path(self.path(name))
        if text is None:
            p.unlink(missing_ok=True)
        else:
            p.write_bytes(text.encode())

    def do_mkdir(self, name):
        p = Path(self.path(name))
        if not p.is_dir():
            p.unlink(missing_ok=True)
        else:
            raise OSError   # as .NET has it
        p.mkdir()

    def do_rmdir(self, name):
        if os.path.isdir(self.path(name)):
            os.rmdir(self.path(name))

    def do_keep(self, turn, name, by):
        self.b.keep(turn, self.path(name), by)

    def do_done(self, turn, name, by):
        self.b.done(turn, self.path(name), by)

    def do_change(self, turn, name, by, text):
        p = self.path(name)
        self.b.keep(turn, p, by)
        try:
            if text is None:
                Path(p).unlink(missing_ok=True)
            else:
                _put(p, lambda f: f.write(text.encode()))
        finally:
            self.b.done(turn, p, by)

    def do_restore(self, n, force):
        return list(self.b.restore(self.id(n), force).values())

    def do_redo(self, n):
        return list(self.b.redo(self.id(n)).values())

    def do_diff(self, n, since):
        return [[x["op"], x["text"]] for x in self.b.diff(self.id(n), since)]

    def do_changes(self, turn, by):
        return [[self.number(c["id"]), os.path.basename(c["path"]), c["op"], c["state"], c["turn"], c["by"]] for c in self.b.changes(turn, by)]

    def do_prune(self):
        self.b.prune()

    def do_open(self):
        self.open()

    def do_age(self, n):
        if n < len(self.b.items):
            self.b.items[n]["at"] -= 31*86400*1000

    def do_spoil(self, text):
        if self.folder.is_dir():
            (self.folder/"index.json").write_bytes(text.encode())
        self.open()

    def do_break(self, start, text):
        for f in list(self.folder.iterdir()) if self.folder.is_dir() else []:
            if f.name.startswith(start):
                f.unlink() if text is None else f.write_bytes(text.encode())

    def do_stuck(self, on):
        self.stuck = on

    def do_hold(self, name, op):
        if not os.path.isfile(self.path(name)):
            return self.do(*op)
        with open(self.path(name), "rb"):
            return self.do(*op)

    def do_crash(self, at, op):
        left = [at]

        def wrap(real):
            def step(*a):
                left[0] -= 1
                if not left[0]:
                    raise Crash
                return real(*a)
            return step
        try:
            with mock.patch.multiple(self.b, **{s: wrap(getattr(self.b, s)) for s in ("_store", "_write", "_bring")}):
                return self.do(*op)
        except Crash:
            return "crash"
        finally:
            self.open()

    def state(self):
        files = [[f.name, "dir" if f.is_dir() else f.read_bytes().decode()] for f in sorted(self.root.iterdir(), key=lambda f: f.name)]
        short = lambda h: h and h[:8]   # noqa: E731
        items = [{**r, "id": self.number(r["id"]), "path": os.path.basename(r["path"]), "at": r["at"] > 1000*(B.time.time()-86400),
                  **{k: short(r[k]) for k in ("old", "new", "back") if k in r}} for r in self.b.items]
        kept = sorted("index.bad" if f.name.startswith("index.bad-") else f.name[:8] if len(f.name) == 64 else f.name for f in self.folder.iterdir()) if self.folder.is_dir() else None
        return [files, items, kept, self.binned]


def sequences(r, tmp):
    names, texts = ["a.txt", "a.txt", "A.TXT", "b", "字 😀.md"], [None, "", "1", "2\n", "2\r\n", "one\ntwo\n", "\0", "字\n😀", "long "*8]

    def step(deep=0):
        n, k = r.choice(names), r.randrange(6)
        return r.choice([
            lambda: ["put", n, r.choice(texts)], lambda: ["put", n, r.choice(texts)],
            *[lambda: ["change", r.choice(["t1", "t1", "t2"]), n, r.choice(["", "", "a1"]), r.choice(texts)]]*6,
            *[lambda: ["restore", k, r.random() < 0.4]]*5, *[lambda: ["redo", k]]*4,
            lambda: ["keep", r.choice(["t1", "t2"]), n, r.choice(["", "a1"])], lambda: ["done", r.choice(["t1", "t2"]), n, r.choice([None, "", "a1"])],
            lambda: ["diff", k, r.random() < 0.5], lambda: ["changes", r.choice([None, "t1"]), r.choice([None, "", "a1"])],
            lambda: ["prune"], lambda: ["open"], lambda: ["age", r.randrange(4)],
            *([] if deep else [lambda: r.choice([["mkdir", "b"], ["rmdir", "b"], ["rmdir", "b"]]), lambda: ["stuck", r.random() < 0.3],
                               lambda: r.choice([["spoil", r.choice(["{", "[]", "{}", '"x"', '{"items": []}', "\ufeff{}"])], ["break", r.choice("0123456789abcdef"), r.choice([None, "x"])]]),
                               *[lambda: ["hold", n, step(1)]]*2, *[lambda: ["crash", r.randint(1, 7), step(1)]]*3]),
        ])()
    out = []
    for i in range(160):
        steps, most = [step() for _ in range(25)], r.choice([B.BIG, B.BIG, 20])
        (tmp/str(i)).mkdir()
        out.append([[most, steps], Replay(tmp/str(i), most).run(steps)])
    save("backup_steps", out)


# --- skills ---

BITS = ["---", "---", "---\n", "--- \t\n", "----", "\n", "\n", " ", "\t", "\r", "\r\n", "name: x\n", "description:", "description: ", "\ndescription: ", "description:\n", " description: b", "Description: c",
        ">", "|", ">-\n", "|+2 # note\n", "|\u0663\n", ">x", "# c", "  第一行\n", "  second\n", "\t三\n", "\n\n", "'", '"', "''", '\\"', "\\\\", "\\n", "it's", "说 \"好\"", ": ", "😀", "a", "\u00a0", "\u3000", "\x1c", "\x85", "\u2028", "\ufeff", "license: MIT\n", "metadata:\n"]


def skills(r, tmp):
    def text():
        got = "".join(r.choices(BITS, k=r.randint(0, 12)))
        if r.random() < 0.6:
            got = "---\n" + r.choice(["name: x\n", ""]) + "description:" + got + r.choice(["\n---\n", "\n---", "---\n", "\n--- \n正文", "\n---\n\n正文 --- 一\n---\n二 \n"])
        return got

    def told(s):
        return [[x["name"], x["description"], os.path.relpath(x["folder"], tmp), os.path.relpath(x["file"], tmp), x["shared"], x["on"]] for x in s.all()]
    out = []
    for _ in range(4000):
        s = text()
        out.append([["text", s], [*S._split(s), S.description(s), S.description(S._split(s)[0])]])
    for _ in range(300):
        s, n = "".join(r.choices(["a", "字", "😀", "\u0301"], k=r.randint(0, 12))), r.randint(0, 12)
        out.append([["cut", s, n], S._cut(s, n)])
    file = tmp/"own/x/SKILL.md"
    file.parent.mkdir(parents=True)
    raws = [b"", b"\xef", b"\xef\xbb", b"\xef\xbb\xbf", b"\xef\xbb\xbf\xef\xbb\xbf---\n---\nx", b"\xff\xfe-\0", b"\xed\xa0\x80", b"\xf0\x9f\x98", b"\xf0\x9f\x98\x41", b"\xf4\x90\x80\x80", b"\xc0\xaf", b"\xe4\xb8"]
    for i in range(700):
        raw = raws[i] if i < len(raws) else text().replace("\n", r.choice(["\n", "\r\n", "\r"])).encode()
        if i >= len(raws):
            for _ in range(r.choice([0, 0, 1, 3])):
                k = r.randint(0, len(raw))
                raw = raw[:k] + r.choice([*raws, bytes([r.randrange(256)])]) + raw[k+r.randint(0, 2):]
            if i % 100 == 0:
                raw += "字😀 ".encode() * r.choice([6666, 6667, 7000])
            elif i % 50 == 1:
                raw = b"---\ndescription: " + "字😀".encode() * r.choice([249, 250, 251, 600]) + b"\n---\n" + raw
        file.write_bytes(raw)
        s = S.Skills(tmp/"own")
        out.append([["file", b64(raw)], [s.index().replace(str(tmp), "~"), s.loaded([str(file).upper()]).replace(str(tmp), "~")]])
    file.unlink()
    file.parent.rmdir()
    names = ["_a", "a_b", "ab", "A b", "Ab", "Zz", "z", "Ä", "ä2", "İx", "字", "😀", "\uff5e", "ΑΣ", "ας", "1", ".x", "a.b", "pdf", "PDF", "ß", "K"]
    for i in range(150):
        home = tmp/f"home{i}"
        own, shared = r.sample(names, r.randint(0, 9)), r.sample(names, r.randint(0, 9))
        off = r.choice([[*r.sample(names, 3), 1, None, [], "PDF"], [], "abz1字😀", dict(pdf=1, ab=2), 1, None, True, 1.5])
        state = r.choice([json.dumps(dict(off=off)), json.dumps(dict(off=off), ensure_ascii=False), "\ufeff"+json.dumps(dict(off=off, installed={})), json.dumps(dict(on=off)), json.dumps(off), "\ufeff\ufeff{}", "{", "", None])
        for place, some in (("skills", own), (".agents/skills", shared)):
            for n in some:
                (home/place/n).mkdir(parents=True, exist_ok=True)
                (home/place/n/"SKILL.md").write_text(f"---\ndescription: {place}\n---\n", "utf8")
        home.mkdir(exist_ok=True)
        if state is not None:
            (home/"skills.json").write_text(state, "utf8")
        on = S.Skills.at(home)      # its shared ones are the user's: only what is switched off is asked of it
        out.append([["home", own, shared, state], [sorted(on.off), told(S.Skills(home/"skills", home/".agents/skills", on.off))]])
        out[-1][1][1] = [[x[0], x[1], x[2].split(os.sep, 1)[1], x[3].split(os.sep, 1)[1], *x[4:]] for x in out[-1][1][1]]
    out.append([["heads"], [S.HEAD, S.MAIN_HEAD]])
    save("skills", out)


def main():
    seed = int(sys.argv[1]) if len(sys.argv) > 1 else 1
    with tempfile.TemporaryDirectory() as tmp:
        tmp = Path(os.path.realpath(tmp))
        for name, make in (("d", diffs), ("s", sequences), ("k", skills)):
            (tmp/name).mkdir()
            make(random.Random(seed), tmp/name)


if __name__ == "__main__":
    main()
