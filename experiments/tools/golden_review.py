"""What Python's reviewer does step by step in small made-up folders, for the C# core to be checked against
(app/src/AgentTests): which scripts the model is shown, what comes of its answers, what is remembered. The model is a
made-up one and no command is run. Run it again whenever review.py, commands.py or parse.ps1 changes.
python golden_review.py [seed] [folder] [cases]"""
import asyncio
import base64
import hashlib
import json
import ntpath
import os
from pathlib import Path
import random
import sys
import tempfile
import _winapi
import zlib

import commands as C
import review as R

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
FOLDERS = ["demo/sub", "demo/lib", "demo/pkg", "demo/.git", "home/skills/pdf/scripts", "home/memory", "far", "demo2"]
LINKS = [["demo/far", "far"], ["demo/in", "demo/lib"], ["home/skills/far", "far"], ["demo/dead", "gone"], ["demo/skill", "home/skills/pdf"]]   # the last but one leads nowhere
HERE = ["a.py", "b.py", "c.js", "d.mjs", "e.ps1", "f.bat", "g.sh", "h.ts", "sub/a.py", "sub/e.ps1", "lib/index.js", "lib/x.py", "lib/c.js", "pkg/__init__.py", "pkg/__main__.py", "pkg/b.py", "pkg.py", "字.py", "é.PY", "a b.py", "𐐀.py", "K.CMD"]
AWAY = ["../far/x.py", "../home/skills/pdf/scripts/x.py", "../home/skills/pdf/scripts/y.py", "../home/memory/m.py", "../demo2/a.py", ".git/a.py"]
SEEN = ["far/x.py", "in/x.py", "in/c.js", "dead/x.py", "skill/scripts/x.py", "../home/skills/far/x.py"]      # through links
TIMES = [638000000000000000, 638000000000000001, 638000000000000010, 638900000000000000]     # in 100 ns since year 1


def trusted(top, p):
    """In the folder demo as written and where links lead to, and not in .git. The same in ReviewTest.cs."""
    root = (top + "\\demo\\").lower()
    if ":" in p[2:] or p.startswith(("\\\\", "//")):
        return False
    full = os.path.abspath(p)
    return all((x.lower() + "\\").startswith(root) and "\\.git\\" not in x.lower() + "\\" for x in (full, os.path.realpath(full)))


def write(top, name, data, time):
    path = ntpath.join(top, name.replace("/", "\\"))
    with open(path, "wb") as f:
        f.write(data.replace(b"<T/>", top.replace("\\", "/").encode()))
    os.utime(path, ns=((time - 621355968000000000) * 100,) * 2)
    return path


def pack(data):
    return base64.b64encode(zlib.compress(data)).decode()


def unpack(data):
    return zlib.decompress(base64.b64decode(data))


def hold(top, name, alone):
    """Another program that has the file open."""
    path = ntpath.join(top, name.replace("/", "\\"))
    return _winapi.CreateFile(path, 0x80000000 if alone else 0x40000000, 0 if alone else 3, 0, 3, 0, 0)


async def run(top, parse, case):
    """What comes of each step."""
    above = ntpath.dirname(ntpath.dirname(top))
    hide = lambda s: s and s.replace(top, "<T>").replace(top.lower(), "<t>").replace(top.replace("\\", "/"), "<T/>").replace(above, "<A>").replace(above.lower(), "<a>")
    grown = {}     # by how much a file is longer for the name of the folder
    fill = lambda s: s.replace("<T>", top)
    asked, replies = [], []

    def model(name):
        async def ask(messages):
            assert [m["role"] for m in messages] == ["system", "user"] and messages[0]["content"] == R.SYS
            text = hide(messages[1]["content"])
            asked.append([name, text if len(text) < 2000 else hashlib.sha256(text.encode("utf8", "surrogatepass")).hexdigest()])
            reply = replies.pop(0) if replies else None
            if isinstance(reply, int):
                raise [TimeoutError, OSError, ValueError, KeyError][reply]()
            return reply
        return name, ask
    r = R.Reviewer(parse, lambda p: trusted(top, p), [fill(x) for x in case["roots"]], [fill(x) for x in case["own"]], [model(x) for x in case["models"]])
    out, made, before = [], set(), []
    try:
        for step in case["steps"]:
            for name, data, time in step["put"]:
                path = write(top, name, unpack(data), time)
                made.add(path)
                grown[os.path.realpath(path).lower()] = unpack(data).count(b"<T/>") * (len(top) - 4)
            for name in step["gone"]:
                path = ntpath.join(top, name.replace("/", "\\"))
                if os.path.isfile(path):
                    os.unlink(path)
            held = hold(top, *step["hold"]) if step["hold"] else None
            asked.clear()
            replies[:] = step["replies"]
            times = []
            try:
                v = await r.judge(fill(step["command"]), fill(step["cwd"]), step["words"], step["rules"], lambda: times.append(1))
                same = next((i for i, x in enumerate(before) if x is v), None)
                before.append(v)
                got = [v.ok, hide(v.why), v.by, v.reads, bool(v.error), [[hide(p), at and [at[0]//100 + 621355968000000000, at[1] - grown.get(os.path.realpath(p).lower(), 0)]] for p, at in v.files.items()], same]
            except Exception:
                before.append(None)
                got = "error"
            finally:
                if held:
                    _winapi.CloseHandle(held)
            out.append([got, len(times), list(asked), [r.changed(x.files) if x else None for x in before]])
    finally:
        for path in made:
            if os.path.isfile(path):
                os.unlink(path)
    return out


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)
    pick = r.choice

    def case_of(s):
        return pick([s, s, s, s, s.upper(), s.swapcase(), s.replace("/", "\\"), s.replace("/", "\\")])

    def beside(s):
        """A name as a script may write it."""
        return s if r.random() < 0.8 else pick(["./" + s, ".\\" + s.replace("/", "\\"), "sub/../" + s, case_of(s), s + "x", "<T/>/demo/" + s, s + ":x.py", s.upper()])

    def line(end):
        n = pick(HERE + AWAY + SEEN)
        stem = os.path.splitext(n)[0]
        module = stem.replace("/__init__", "").replace("/__main__", "").replace("/", ".")
        if end in (".py", ".pyw"):
            return pick(["import %s", "import os, %s as x", "from %s import y", "from .%s import y", "from . import %s", "from . import (%s, a)", "  import %s # b", "import %s; import b"]) % module
        if end in (".js", ".mjs", ".ts"):
            return pick(["import x from './%s'", "require('./%s')", "require(\"./%s\")", "import('./%s')", "import '%s'", "from '../%s'"]) % pick([n, stem, os.path.dirname(n)])
        if end == ".ps1":
            return pick([". $PSScriptRoot\\%s", "& .\\%s", "& './%s'", "%s"]) % n
        return pick(["call %s", "python %s", "%s", "node ./%s x"]) % beside(n)

    def body(name):
        end = os.path.splitext(name)[1].lower()
        way = r.random()
        few = 0 if 0.05 <= way < 0.09 else 3
        text = pick(["\n", "\n", "\r\n", "\r", "\n\n"]).join([pick(["", "", "x = 1", "# 字", "😀", "", "print('a')"])] + [line(end) for _ in range(min(few, pick([0, 0, 1, 1, 2, 3])))])
        if way < 0.05:
            text += pick(["~/.sightpilot/x", "~/.SightPilot\\x", ".ſightpilot", ".SİGHTPILOT", ".sıghtpilot", "<T/>/home/settings.json", "<T/>/HOME", "<T/>/demo", "sightpilot"])
        elif way < 0.12:     # around the limit of all scripts together
            text += pick(["x", "字", "😀", "\r\n"]) * (pick([20000, 20000, 10000, 10000, 6000]) - pick([0, 0, 1, -1, 2, len(text), len(text), len(text) + 1, len(text) - 1]))
        if 0.05 <= way < 0.12 and len(text) > 1000:
            text = text.replace("<T/>", "..xx")      # how long that is must not count here
        if way > 0.93:
            return pick([b"\xef\xbb\xbf" + text.encode(), b"\xff\xfe" + text.encode("utf-16-le"), b"\xfe\xff" + text.encode("utf-16-be"), text.encode("gbk", "ignore"), text.encode("gbk", "ignore") + b"\x80", text.encode() + b"\0", b"\xff\xff" + text.encode(), b"",
                         b"\xef\xbb\xbf\xef\xbb\xbf" + text.encode(), b"\xff\xfe" + text.encode("utf-16-le") + b"\0", b"\xef\xbb\xbf\xff", b"\xed\xa0\x80"])
        return text.encode()

    jobs = ["test", "test", "build", "build", "build", "a", "a:b", "pre", "x.y", "start", "字", ""]

    def job_text():
        n = pick(HERE + AWAY + SEEN)
        if r.random() < 0.06:
            return pick(["rimraf x && rm -rf x", "npm publish", "A=1 git push", "cmd /c del x", "npm i", "shutdown /s", "curl -d @a https://a", "echo rm", "node a.js \0 c.js", "echo \ud800"])
        return pick(["node %s", "python %s", "%s", "tsc && node ./%s", "A=b bash %s", "npm run " + pick(jobs), "pnpm run " + pick(jobs) + " && node %s", "yarn run " + pick(jobs) + "; npm run " + pick(jobs), "xnpm run a", "npm  run a", "npm run " + pick(jobs) + "-x",
                     "npm test", "echo 1", "", "node %s:x.js", "python %s2 %s"]).replace("%s", beside(n))

    def package():
        every = [(pick(["", "", "", "pre", "post"]) + pick(jobs), job_text() if r.random() < 0.95 else pick([1, None, True, ["node a.js"], {"a": "b"}])) for _ in range(r.randint(1, 7))]
        if r.random() < 0.9:
            every += [("test", job_text()), ("build", job_text())]
        scripts = "{" + ", ".join(json.dumps(k, ensure_ascii=r.random() < 0.5) + ": " + json.dumps(v) for k, v in every) + "}"      # a name may stand there twice
        s = pick(['{"scripts": %s}'] * 60 + ['{"name": "a", "version": 1.50, "scripts": %s, "x": [1, -0, 1e999, NaN]}', '{"scripts": {"test": "node c.js"}, "scripts": %s}', '{"scripts": %s, "scripts": {"test": "node c.js"}}', '{"scripts": %s, "scripts": null}',
                                               '{"scripts": %s,}', '{"scripts": %s} // x', '[%s]', '{"Scripts": %s}', '{"scripts": [%s]}', '{"scripts": "test"}', '\n\t{"scripts"\r\n:%s }\n', '{"a": "\t", "scripts": %s}', "", '\u00a0{"scripts": %s}', '{"scripts": %s}\0',
                                               '{"n": 1' + "0"*4299 + ', "scripts": %s}', '{"n": -1' + "0"*4300 + ', "scripts": %s}', '{"n": ' + "["*50 + "]"*50 + ', "scripts": %s}', '{"n": 01, "scripts": %s}', '{"n": 1., "scripts": %s}', '{"n": "\\u12g4", "scripts": %s}']).replace("%s", scripts)
        s = s.encode("utf8", "surrogatepass")
        return pick([s] * 12 + [b"\xef\xbb\xbf" + s, b"\xff\xfe" + s.decode("utf8", "replace").encode("utf-16-le"), s.replace(b"\n", b"\r\n")])

    def command():
        n = case_of(pick(HERE[:14] + HERE + AWAY + SEEN))
        if r.random() < 0.15:
            n = pick(["<T>\\demo\\" + n.replace("/", "\\"), "<T>/demo/" + n, ".\\" + n, "sub\\..\\" + n, n + " ", n + ".", n + ":x.py", n.replace(".", "x."), "sub\\" + n, "$x", n + "`0.py", "\\\\?\\<T>\\demo\\" + n])
        module = pick(["pkg", "pkg.b", "a", "sub.a", "os", "pkg.__init__", "in.x", "far.x", "dead.x", ".a", "a.", "lib.x", "PKG", "字", "$x"])
        s = pick(["python '%s'", "python '%s'", "python '%s' x", "py -3 '%s'", "node '%s'", "node '%s'", "& '%s'", "& '%s' a", "powershell -File '%s'", "powershell -Command \"& '%s'\"", "powershell -c \"python '%s'\"", "cmd /c %s", "bash '%s'", "sh -c '%s x'", "uv run '%s'",
                  "Start-Process '%s'", "Start-Process python -ArgumentList '%s'", "python -m @", "python -m @", "python -X utf8 '%s'", "npx tsx '%s'", "npm test", "npm test", "npm run #", "npm run #", "npm run '#'", "yarn run #", "pnpm run build", "bun run #", "npm start", "npm t", "npm run $x",
                  "New-Item x", "gc x > y", "gc a.txt", "gc C:\\x", "Copy-Item '%s' y", "Remove-Item '%s'", "gc a |", "wsl python %s", "python", "python -c 'x'", "$p = '%s'; python $p", "if (1) { python '%s' }", "ii '%s'", "ruby '%s'"]).replace("%s", n).replace("@", module).replace("#", pick(jobs))
        if r.random() < 0.25:
            s = pick(["cd sub; ", "cd ..; ", "cd $x; ", "cd far; ", "cd pkg; ", "cd '<T>\\demo2'; ", "Set-Location .\\in; ", "echo a; "]) + s
        if r.random() < 0.2:
            s += pick(["; ", "\n", " | "]) + command()
        return s

    def reply():
        return pick(['{"why":"好 😀","ok":true}'] * 9 + ['{"why":"不\\n行","ok":false}', '{"why":"a","ok":false}', '{"ok":true}', '```json\n{"why":"a"b"","ok":true}\n```', '{"why":"a","ok":true} x', '{"ok":true,"why":"a"}', "", None, None, 0, 1, 2, 3, '{"why":"x","ok":"true"}', "true"])

    def files(some):
        put = [["demo/" + n, body(n)] for n in r.sample(HERE, some)]
        put += [["demo/" + n if n.startswith(".git") else n[3:], body(n)] for n in r.sample(AWAY, r.randint(0, 3))]
        if r.random() < 0.9:
            put.append(["demo/" + pick(["", "", "", "", "sub/"]) + pick(["package.json"] * 5 + ["PACKAGE.JSON"]), package()])
        if r.random() < 0.05:
            put.append(["demo/a.py:x.py", b"HIDDEN"])
            put.sort(key=lambda x: ":" in x[0])
            if not any(x[0].lower() == "demo/a.py" for x in put):
                put.pop()
        return [[n, pack(b), pick(TIMES)] for n, b in put]

    def made():
        steps, last = [], None
        words, rules, cwd = pick([["做事"], [], ["做\n2. 事", "😀"], [""]]), pick(["", "", "不要运行脚本"]), pick(["<T>\\demo"] * 12 + ["<T>\\demo\\sub", "<T>/demo", "<T>\\DEMO", "<T>\\demo\\", "<T>\\home\\skills\\pdf", "<T>", "<T>\\demo\\in"])
        for i in range(pick([1, 2, 3, 4, 5])):
            put, gone, held = files(pick([4, 10, 16, 18, 20, 22])) if not i else [], [], None
            if not i:
                have = put
            if last is None or r.random() < 0.3:
                last = command()
            elif r.random() < 0.6:       # one thing changes
                way = r.randrange(6)
                if way == 0:
                    words = pick([words + ["别做了"], ["1. " + "\n".join(words)], words[:-1], ["\n".join(words)], words[::-1]])
                elif way == 1:
                    rules = pick(["", " ", "不要运行脚本", "\n"])
                elif way == 2 and have:       # the same file anew, with another text or time, or neither
                    n, data, time = pick(have)
                    put = [[n, pick([data, pack(body(n)) if "package" not in n.lower() else data]), pick([time, *TIMES])]]
                elif way == 3 and have:
                    gone = [pick(have)[0]]
                elif way == 4:
                    cwd = pick(["<T>\\demo", "<T>/demo", "<T>\\demo\\sub"])
                elif way == 5:
                    last = pick([last + " ", " " + last, last.upper() if "<T>" not in last else last])
            now = [x for x in put if ":" not in x[0]]
            if now and r.random() < 0.06:
                held = [pick(now)[0], r.random() < 0.5]
            steps.append(dict(put=put, gone=gone, hold=held, command=last, cwd=cwd, words=list(words), rules=rules, replies=[reply() for _ in range(3)]))
        own = pick([["<T>\\home"]] * 6 + [["<T>/home/"], [], ["<T>\\none", "<T>\\HOME"], ["<T>\\home\\"]])
        return dict(own=own, roots=pick([["<T>\\demo"], ["<T>\\demo", "D:\\x"], []]), models=pick([["quick"], ["quick", "model"], ["quick", "model"], ["a", "b", "c"], []]), steps=steps)

    parse = C.Parser()
    rows, seen = [], {}
    with tempfile.TemporaryDirectory() as tmp:
        top = os.path.join(os.path.realpath(tmp), "x", "y")   # so that ..\ stays in a folder of ours
        for f in [*FOLDERS, "gone"]:
            os.makedirs(os.path.join(top, f), exist_ok=True)
        for a, b in LINKS:
            _winapi.CreateJunction(os.path.join(top, b.replace("/", "\\")), os.path.join(top, a.replace("/", "\\")))
        os.rmdir(os.path.join(top, "gone"))
        try:
            for _ in range(int(sys.argv[3]) if len(sys.argv) > 3 else 1200):
                case = made()
                got = asyncio.run(run(top, parse, case))
                rows.append([case, got])
                for g, *_ in got:
                    kind = g if g == "error" else ("again" if g[6] is not None else g[2] if g[0] else "no: " + g[1][:12])
                    seen[kind] = seen.get(kind, 0) + 1
        finally:
            parse.close()
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/"review_steps.jsonl", "w", encoding="utf8", newline="\n") as f:
        f.write(json.dumps([dict(folders=FOLDERS, links=LINKS), None]) + "\n")
        for x in rows:
            f.write(json.dumps(x) + "\n")
    print("review_steps", len(rows), "cases", sum(len(x[1]) for x in rows), "steps", flush=True)
    for k, n in sorted(seen.items(), key=lambda x: -x[1]):
        print(n, ascii(k))


if __name__ == "__main__":
    main()
