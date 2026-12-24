"""What Python answers on the output of commands and on the user's Pythons, for the C# core to be checked against
(app/src/AgentTests). Made-up inputs only, no command and no Python is started; run it again whenever the functions change.
python golden_runs.py [seed] [folder]"""
import asyncio
import base64
import codecs
import hashlib
import json
import os
import random
import subprocess
import sys
import tempfile
from pathlib import Path
from unittest import mock

import pythons as P
import runs as R

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
BITS = [b"a", b"\r\n", b"\n", b"\r", b" ", b"\0", "字".encode(), "é".encode(), "😀".encode(), b"\xff", b"\xc0\x80", b"\xe0\x80\x80", b"\xe4\xbd", b"\xed\xa0\x80", b"\xf0\x9f\x98",
        b"\xf0\x80\x80", b"\xf4\x90\x80\x80", b"\xf5", b"\x80", b"\xef\xbb\xbf", b"\xc2", b"\x1c", "\u3000".encode(), "\x85".encode()]
SPACES = [" ", " ", "  ", "\t", "\n", "\r\n", "\x1c", "\u3000", "\xa0", "\x85", "\u200b"]


def save(name, pairs):
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p) + "\n")
    print(name, len(pairs))


def b64(raw):
    return base64.b64encode(raw).decode()


def digest(text):
    return [len(text), hashlib.sha256(text.encode()).hexdigest()]


def blank(ident="r7", reads=True, out=None, room=R.FULL_MOST):
    run = object.__new__(R.Run)
    run.id, run.reads, run.over, run.ended_by, run.took, run.at = ident, reads, asyncio.Event(), None, 0, 1_700_000_000_000
    run.head, run.tail, run.size = bytearray(), bytearray(), 0
    run.out, run.full, run.file, run.room = out, None, None, room
    run.decoder = codecs.getincrementaldecoder("utf-8")("replace")
    return run


class Said:
    """A process whose output comes in these pieces. seen() is called once each is dealt with."""
    def __init__(self, pieces, seen):
        self.pieces, self.seen, self.stdout, self.begun = iter(pieces), seen, self, False

    def read1(self, most):
        if self.begun:
            self.seen()
        self.begun = True
        return next(self.pieces, b"")


def runs(r):
    def raw(most):
        kind = r.random()
        if kind < 0.3:
            return bytes(r.randrange(256) for _ in range(r.randint(0, most)))
        return b"".join(r.choice(BITS) for _ in range(r.randint(0, most)))
    times = [0, 0.5, 1.5, 2.5, 59.4, 59.5, 59.99, 60, 60.9, 119.999, 3600, 86399.7] + [r.uniform(0, 100) for _ in range(300)] + [r.uniform(0, 1e5) for _ in range(300)]
    save("runs_span", [[s, R.span(s)] for s in times])

    def words():
        return "".join(r.choice(["x", "字", "😀", "git status", "'a b'"] + SPACES)*r.choice([1, 1, 1, 9]) for _ in range(r.randint(0, 90)))
    save("runs_brief", [[s, R.brief(s)] for s in [words() for _ in range(600)] + ["x"*n for n in (199, 200, 201)] + ["😀"*n for n in (199, 200, 201)]])

    out = []
    for _ in range(2500):
        head, tail = raw(40), raw(40) if r.random() < 0.6 else b""
        size = len(head) + len(tail) + r.choice([0, 0, 1, 5000])
        most, full = r.choice([0, 1, 2, 3, 7, 10, 21, 40, 60, 30000]), r.choice([None, "C:\\x\\全文.txt"])
        by, over, code, reads, took = r.choice([None, None, "user", "model", "stop", "exit"]), r.random() < 0.7, r.choice([0, 1, 3, 0xC000013A, 0xFFFFFFFF]), r.random() < 0.5, r.uniform(0, 200)
        run = blank(reads=reads)
        run.head, run.tail, run.size, run.full, run.ended_by, run.took, run.proc = head, tail, size, full, by, took, mock.Mock(returncode=code)
        if over:
            run.over.set()
        out.append([[b64(head), b64(tail), size, most, full, by, over, code, reads, took], [run.output(most), run.tell(most)]])
    save("runs_output", out)

    out = []
    with tempfile.TemporaryDirectory() as tmp:
        for i in range(500):
            pieces = [[raw(12), 1] for _ in range(r.randint(0, 12))]
            if r.random() < 0.8:    # past what is kept without a file
                pieces.insert(r.randint(0, len(pieces)), [r.choice([b"x", "字".encode(), "😀".encode(), b"\xff", b"\0"]), r.choice([3990, 4000, 4001, 5000])])
            if r.random() < 0.15:   # past what is kept at all
                for _ in range(r.randint(3, 6)):
                    pieces.insert(r.randint(0, len(pieces)), [r.choice([b"abc\n", "字".encode(), "😀\r\n".encode()]), r.randint(5000, 9000)])
            pieces = [p for p in pieces if p[0]]    # an empty one would be the end
            room, most = r.choice([R.FULL_MOST, 4000, 4005, 4100, 9000]), r.choice([100, 4000, R.OUT_CHARS])
            run, sizes = blank(out=os.path.join(tmp, str(i)), room=room), []
            run.proc = Said([p*n for p, n in pieces], lambda: sizes.append(os.path.getsize(run.full) if run.full else -1))
            run.read()
            text = Path(run.full).read_bytes() if run.full else b""
            said = run.output(most)
            out.append([[[[b64(p), n] for p, n in pieces], room, most], [sizes, len(text), b64(text[-60:]), run.room, run.size, len(run.head), b64(run.tail[:30]), digest(said.replace(run.full, "FILE") if run.full else said)]])
    save("runs_take", out)

    # Every character of a mixed text cut at every place, and bytes at random.
    out = []
    for _ in range(3000):
        whole = raw(14)
        cuts = sorted(r.randint(0, len(whole)) for _ in range(r.randint(0, 6)))
        pieces, d = [whole[a:b] for a, b in zip([0]+cuts, cuts+[len(whole)])], codecs.getincrementaldecoder("utf-8")("replace")
        out.append([[b64(p) for p in pieces], [[d.decode(p) for p in pieces], whole.decode("utf-8", "replace"), whole.decode("utf-8", "ignore")]])
    save("runs_decode", out)
    args = ["a", "", " ", "\\", "\\\\", '"', "\t", "\n", "a b", "C:\\x y\\", "字", "😀", "'", "$x", "\\\""]
    save("runs_line", [[a, subprocess.list2cmdline(a)] for a in [["p.exe"] + ["".join(r.choice(args) for _ in range(r.randint(0, 6))) for _ in range(r.randint(0, 4))] for _ in range(1000)]])


VERSIONS = ["3.9.13", "3.12.4", "3.12.10", "3.15.0a2", "3.14.0", "3.14.0rc1", "3.8.10", "2.7", "3.13", "", ".", "3.12.4+", "3.12.4 | packaged", "3.1٣", "3.²", "x", "99999999999999999999.1"]
FOLDERS = ["a", "B", "it's", "中 文", "a[1]", "env", "conda", "conda/envs/work", "miniconda3", "Microsoft/WindowsApps", "x!y"]
HOMES = ["home = {}\n", "home={}\r\nversion = 3\r\n", "home\t=\t{}  \n", "version = 1\nhome = {}", "\ufeffhome = {}\n", "home =\n{}\n", "xhome = {}\n", "home = \n", " home = {}", "home = {}\rx = 1", "home = {}\x1c\n", "Home = {}\n"]


def pythons(r):
    save("pythons_order", [[[a, b], (P._order(a) > P._order(b)) - (P._order(a) < P._order(b))] for a, b in
                           [(r.choice(VERSIONS), r.choice(VERSIONS)) if r.random() < 0.5 else ["".join(r.choice(["3", "1", "0", ".", ".", "a", "rc", "9"]) for _ in range(r.randint(0, 8))) for _ in "ab"] for _ in range(1500)]])
    save("pythons_quoted", [[s, P._quoted(s)] for s in ["".join(r.choice(["'", "a", " ", "’", "\\", '"']) for _ in range(r.randint(0, 9))) for _ in range(200)]])
    env = dict(A="C:\\a", LONG_NAME="值", X1="%A%", USERPROFILE="C:\\u")
    bits = ["%", "$", "{", "}", "'", "A", "a", "LONG_NAME", "X1", "NONE", "\\", " ", "字", "-", "%A%", "${A}", "$A", "é", "."]
    texts = ["".join(r.choice(bits) for _ in range(r.randint(0, 9))) for _ in range(2000)]
    with mock.patch.dict(os.environ, env, clear=True):
        save("pythons_expand", [[[s, env], os.path.expandvars(s)] for s in texts])

    out = []
    for _ in range(250):
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as tmp:
            tmp = os.path.realpath(tmp)
            files = {}
            for folder in r.sample(FOLDERS, r.randint(1, 6)):
                version = r.choice(VERSIONS)
                for name, text in [("python.exe", ""), ("python3.dll", ""), ("Lib/venv/__init__.py", ""), ("Lib/ensurepip/__init__.py", ""),
                                   (r.choice(["python39.dll", "python312.dll", "PYTHON313.DLL", "python38.dll", "python314t.dll", "python3x.dll"]), ""),
                                   ("include/patchlevel.h", r.choice(['#define PY_VERSION "{}"\n', '/* */\r\n#define\tPY_VERSION \t  "{}"\r\n#define PY_VERSION_HEX 1', '#define PY_VERSION\x1c"{}"', '#define PY_VERSIONS "{}"', "\ufeff#define PY_VERSION\n\"{}\"", ""]).format(version))]:
                    if r.random() < 0.95:
                        files[f"{folder}/{name}"] = text
            homes = ["<dir>\\" + f.replace("/", "\\") for f in FOLDERS]
            files["env/pyvenv.cfg"] = r.choice(HOMES).format(r.choice(homes))
            files["env/Scripts/python.exe"] = ""
            if r.random() < 0.8:
                for lib in r.sample(["pip-25.0", "setuptools-80.1", "python_docx-1.2.0", "Pillow-12.0", "a_b-c-1", "nodash", ".hidden-1", "字_X-2", "-3", "pip_x-1", "😀-1", "\uff21-1"], r.randint(0, 8)) + ["pip-25.0"]*(r.random() < 0.7):
                    files[f"env/Lib/site-packages/{lib}.dist-info/METADATA"] = ""
                files["env/Lib/site-packages/docx/__init__.py"] = ""
            files[".conda/environments.txt"] = r.choice(["\n", "\r\n", "\u2028", "\r"]).join([r.choice(homes) + r.choice(["", " ", "\\"]), "", r.choice(homes), " "])
            env = dict(USERPROFILE="<dir>") if r.random() < 0.8 else dict(HOMEDRIVE="<dir>"[:0], HOMEPATH="<dir>")
            env["PATH"] = ";".join(r.choice(["{}", '"{}"', " {} ", "{}\\", "{}\\Scripts", "{}\\Scripts\\", "%D%\\a", "$D/B", "{}\\..\\a", ".", "", "x", "\\\\srv\\share"]).format(r.choice(homes)) for _ in range(r.randint(0, 6)))
            env.update({k: v for k, v in dict(D="<dir>", CONDA_EXE="<dir>\\conda\\Scripts\\conda.exe", LOCALAPPDATA="<dir>\\local", PROGRAMDATA="<dir>").items() if r.random() < 0.6})
            registry = [r.choice(homes) + r.choice(["\\", "", "/"]) + "python.exe" for _ in range(r.randint(0, 3))]
            registry = [x.upper().replace("<DIR>", "<dir>") if r.random() < 0.2 else x for x in registry]

            def real(o):
                return json.loads(json.dumps(o, ensure_ascii=False).replace("<dir>", tmp.replace("\\", "\\\\")))

            def made(o):
                return json.loads(json.dumps(o, ensure_ascii=False).replace(tmp.replace("\\", "\\\\"), "<dir>"))
            for name, text in files.items():
                p = Path(tmp)/name
                p.parent.mkdir(parents=True, exist_ok=True)
                p.write_bytes(real(text).encode())
            with mock.patch.dict(os.environ, real(env), clear=True), mock.patch.object(P, "_registry", lambda: real(registry)):
                found = P.find()
                answer = [list(P._path()), list(P._conda()), [[p["path"], p["version"], p["source"]] for p in found], P._base(os.path.join(tmp, "env")),
                          sorted(map(list, P._libs(os.path.join(tmp, "env")).items())), [P.describe(os.path.join(tmp, x)) for x in ("env", "none")]]
            out.append([[files, env, registry], made(answer)])
    save("pythons_find", out)


def here():
    """What is found on this computer; the test compares it at once and it is not kept."""
    print(json.dumps([[p["path"], p["version"], p["source"]] for p in P.find()]))
    print(json.dumps(list(P._registry())))
    print(json.dumps(list(P._path())))
    print(json.dumps(list(P._conda())))


if __name__ == "__main__":
    if sys.argv[1:2] == ["here"]:
        here()
    else:
        seed = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)
        runs(seed)
        pythons(seed)
