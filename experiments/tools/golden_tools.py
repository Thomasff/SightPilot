"""What tools.py and toolkit.py answer, for the C# core to be checked against (app/src/AgentTests, ToolsGoldenTest). Made-up
files in a temp folder only; run it again whenever the functions change.
python golden_tools.py [seed] [folder] [cases] [steps]: with that word the regular expressions are left out"""
import base64
import ctypes
import hashlib
import json
import os
import random
import re
import shutil
import stat
import sys
import tempfile
import unicodedata
import warnings
from pathlib import Path
from unittest import mock

import _winapi

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent/"host")]
import tools as T  # noqa: E402
import backup as B  # noqa: E402

warnings.simplefilter("ignore")
SEED = int(sys.argv[1]) if len(sys.argv) > 1 else 1
OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else HERE.parents[1]/"app/src/AgentTests/golden"
CASES = int(sys.argv[3]) if len(sys.argv) > 3 else 250
LENGTH = 90     # of the path of the temp folder: many limits count characters, those of paths too


def limit(most):
    """Ends this process rather than have it take more memory than that: a made-up pattern may want any amount."""
    k = ctypes.WinDLL("kernel32", use_last_error=True)
    k.CreateJobObjectW.restype = k.GetCurrentProcess.restype = ctypes.c_void_p
    job, info = k.CreateJobObjectW(None, None), (ctypes.c_uint64*18)()      # JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    info[2], info[14] = 0x100, most     # LimitFlags: JOB_OBJECT_LIMIT_PROCESS_MEMORY; ProcessMemoryLimit
    if not (k.SetInformationJobObject(ctypes.c_void_p(job), 9, info, ctypes.sizeof(info)) and k.AssignProcessToJobObject(ctypes.c_void_p(job), ctypes.c_void_p(k.GetCurrentProcess()))):
        raise ctypes.WinError(ctypes.get_last_error())


def save(name, pairs):
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            line = json.dumps(p)
            if os.environ["USERNAME"].lower() in line.lower():
                raise SystemExit(f"{name}: a real path got into the record")
            f.write(line + "\n")
    print(name, len(pairs))


# --- regular expressions ---

ATOMS = ["a", "b", "A", "k", "s", "i", "I", "\u0130", "\u0131", "\u212a", "\u017f", "\u03c2", "\u03a3", "\u00df", "\u1e9e", "1", " ", "-", "_", "字", "😀", "\U00010400", "\u0301", "²", ".", ".", "^", "$",
         r"\w", r"\W", r"\d", r"\D", r"\s", r"\S", r"\b", r"\B", r"\A", r"\Z", r"\.", r"\\", r"\-", r"\t", r"\a", r"\0", r"\07", r"\101", r"\x41", r"\u5b57", r"\U0001F600", r"\ud83d", r"\1", r"\2",
         "[ab]", "[^a]", "[a-z]", "[A-Z]", "[^A-Z]", r"[\w-]", r"[^\W\d]", r"[\s\S]", "[]a]", "[^]a]", "[a-]", "[-a]", "[字-学]", "[😀-😎]", "[^😀]", r"[\x00-\U0010ffff]", "[^\\x00-\uffff]", r"[\b]", "[[a]", "[a&&b]",
         "[\u00e0-\u00f6]", "[ķ-ĺ]", "[\U00010400-\U00010410]", "(?:ab|a)", "(a|b)", "(a)|b", "()", "(?:)", "(?=a)", "(?!a)", "(?<=a)", "(?<!a)", "(?<=^|a)", "(?<=\\w)", "(?<!😀)", "(?>a+)", "(?P<x>a)", "(?P=x)", "(?(1)a|b)",
         "(?(x)a)", "(?i:a)", "(?-i:a)", "(?s:.)", "(?a:\\w)", "(?m:^a$)", "(?#c)", "(?x: a b )"]
TAILS = ["", "", "", "", "*", "+", "?", "*?", "+?", "??", "*+", "++", "?+", "{2}", "{1,2}", "{,2}", "{2,}", "{,}", "{0}", "{1,2}?", "{2,}+", "{", "{a}", "{}", "**", "{2,1}", "{4294967295}"]    # {4294967294} is allowed, but takes all memory there is
STARTS = ["", "", "", "", "", "", "(?i)", "(?s)", "(?m)", "(?x)", "(?a)", "(?u)", "(?ms)", "(?-i)", "(?L)", "(?au)", "(?a)(?u)", "(?t)", "(?-i:", "(?z)", "(?", "(?P", "(?P<", "(?P<1>", "(?P<é>", "(?P<x", "(?P>", "(?<", "(?<a>", "(?<=a*)", "(?<=(a)\\1)"]
BROKEN = ["(", ")", "[", "]", "\\", "\\x4", "\\u12", "\\U00110000", "\\N", "\\N{", "\\N{}", "\\N{no such}", "\\q", "\\8", "\\400", "\\777", "[z-a]", "[\\w-a]", "[a-\\d]", "[\\q]", "[\\8]", "[\\400]", "*", "+a", "{1}", "|", "||", "(|a)",
          "(?(0)a)", "(?(9)a)", "(?(1)a|b|c)", "(?(y)a)", "(?(-1)a)", "(?P=y)", "(?P<x>a)(?P<x>b)", "(\\1)", "(?i-i:a)", "(?i-", "(?i-)", "(?ia", "(?#", "(?:a", "(?=a", "(?>a", "(?-a:b)", "(?i-s:A.)", "(?'", "\n#\n"]
TEXTS = ["", "a", "ab", "ba", "aab", "AB", "aAb", "kK\u212a", "sS\u017f", "iI\u0130\u0131", "\u03c3\u03a3\u03c2", "\u00df\u1e9e", "字", "字1 a", "😀", "a😀", "😀a😀", "\U00010400\U00010428", "a b", "1_a", "e\u0301", "²a", "\ta", "\x1ca", "a\r", "a-b.", "\\", "aa aa",
         "abab", "\u0301", "\x07a", "\xe9\xc9", "ĶķĸĹ", "{", "a{2,1}", "[a]", "-", "&"]


def pattern(r):
    out = r.choice(STARTS) if r.random() < 0.2 else ""
    for _ in range(r.choice([1, 1, 2, 2, 3, 4, 6])):
        what = r.random()
        part = r.choice(BROKEN) if what < 0.05 else r.choice(ATOMS)
        if what > 0.8:
            part = r.choice(["(%s)", "(?:%s)", "(?:%s|a)", "(b|%s)", "(?=%s)", "(?<=%s)", "(?<!%s)", "(?>%s)", "[%s]", "[^%s]", "(?i:%s)", "(?-i:%s)", "(?a:%s)"]) % (part + (r.choice(ATOMS) if r.random() < 0.4 else ""))
        out += part + r.choice(TAILS if r.random() < 0.5 else [""])
        if r.random() < 0.1:
            out += "|"
    if r.random() < 0.05 and out:   # cut or changed somewhere
        i = r.randrange(len(out))
        out = out[:i] + r.choice(["", ")", "(", "\\", "[", "?", "-"]) + out[i+1:]
    return out


def patterns(r):
    out, seen = [], set()
    some = [*ATOMS, *BROKEN, *STARTS, *(a+t for a in ATOMS for t in TAILS[4:])]
    while len(out) < 9000:
        p = some.pop() if some else pattern(r)
        # Python looks for where (?a:\W) may begin with the \W of all languages, so it misses "é" there: a mistake of its own.
        if p in seen or "(?a:" in p and re.search(r"\\[WDS]|\[\^", p):
            continue
        seen.add(p)
        texts = [*r.sample(TEXTS, 8), "".join(r.choices("aAbk1 字😀é_", k=r.randint(0, 9)))]
        try:
            want = re.compile(p, re.I)
        except (re.error, OverflowError, RecursionError) as err:
            got = str(err)
        except ValueError:
            got = None      # ends the process, which is told as being too slow
        else:
            try:
                got = [m.start() if (m := want.search(t)) else -1 for t in texts]
            except MemoryError:     # see limit()
                continue
        out.append([[p, texts], got])
    save("tools_patterns", out)


def ranges(some):
    out = []
    for c in some:
        if out and out[-1][1] == c-1:
            out[-1][1] = c
        else:
            out.append([c, c])
    return out


def characters():
    every = [c for c in range(0x110000) if not 0xd800 <= c < 0xe000]
    unknown = ranges(c for c in every if unicodedata.category(chr(c)) == "Cn")
    known = "".join(chr(c) for c in every if unicodedata.category(chr(c)) != "Cn")
    out = [[[p, unknown], ranges(ord(c) for c in re.findall(p, known, re.I))] for p in (r"\w", r"\d", r"\s", r"[^\W\d]", r"(?a)\w", r"(?a)[^\S\d]")]
    cased = "".join(c for c in known if c.lower() != c or c.upper() != c)
    for i in range(0, len(cased), 500):
        some = cased[i:i+500]
        out.append([["case", cased, some], ["".join(re.findall(c, cased, re.I)) for c in some]])
    save("tools_characters", out)
    fits = [(c, chr(c).encode("cp936")) for c in range(0x10000) if T._fits(chr(c), "cp936")]
    save("tools_gbk", [["cp936", [ranges(c for c, _ in fits), hashlib.sha256(b"".join(b for _, b in fits)).hexdigest()]]])


# --- the tools ---

NAMES = ["a.txt", "B.md", "字.txt", "😀 x.txt", "[1].txt", ".hidden.txt", "~$d.docx", "d.docx", "e.PDF", "p.PNG", "no ext", "x.y.z", "Ünï.TXT", "long " + "n"*40 + ".txt"]
DIRS = ["sub", "Sub Two", ".git", "node_modules", ".dot", "[b]", "字"]
WORDS = ["a", "b", "aa", "port = 80", "中文", "😀", "é", "", "  x", "line", "Line", "The quick brown fox", "the quick brawn fox", "\t", "`", "```", "x"*320, "字"*301, "a\rb", "\r"]
ENCODINGS = ["utf-8"]*6 + ["utf-8-sig", "utf-16-le", "utf-16-be", "cp936", "cp936"]


def b64(raw):
    return base64.b64encode(raw).decode()


def text(r, most=12):
    end = r.choice(["\n", "\n", "\r\n", "\r\n", None])
    some = r.choice([WORDS[:4], WORDS[:8], WORDS])
    lines = [r.choice(some) + (end or r.choice(["\n", "\r\n"])) for _ in range(r.choice([0, 1, 2, 3, 5, most]))]
    return "".join(lines) + r.choice(["", "", "last", "a"])


def raw(r):
    what = r.random()
    if what < 0.05:
        return r.choice([b"\0\1", b"\xff\x81", b"\xff\xfea", b"abc\xff", b"\x80\n", b"\xef\xbb\xbf", b"PK\0\1"])
    if what < 0.09:
        return (text(r, 5) or "z\n").encode()*r.choice([60, 300])   # too big for the backup, or more lines than are told
    enc = r.choice(ENCODINGS)
    return (T.BOMS[enc] if enc in T.BOMS and enc != "utf-8-sig" else b"") + text(r).encode(enc, "ignore")


class World:
    """ToolsGoldenTest.cs has the same."""

    def __init__(self, top, q):
        self.top, self.asked, self.answers, self.held, self.clock, self.may = top, [], list(q["answers"]), {}, 0, True
        for d in q["dirs"] + q["gone"]:
            os.makedirs(self.at(d), exist_ok=True)
        for link, to in q["links"]:
            _winapi.CreateJunction(self.at(to), self.at(link))
        for name, data in q["files"]:
            self.put(name, base64.b64decode(data))
        for d in q["gone"]:
            shutil.rmtree(self.at(d), ignore_errors=True)
        self.trusted, self.taken = [], 0
        self.backup = B.Backup(Path(top)/"backup", recycle=os.remove, most=q["most"]) if q["most"] else None
        self.t = T.Tools([self.at(d) for d in q["roots"]], protected=[self.at("t/rules")], readable=[self.at("o/.sp/skills")], closed=[self.at("o/.sp")],
                         ask=self.ask if q["asks"] else None, granted=T.Granted(self.trusted.append), backup=self.backup, unsaved=[self.at("t/sub")] if q["unsaved"] else [],
                         read_chars=q["chars"])
        self.t.may = lambda: self.may

        def restored(ident):
            self.taken += 1
        self.t.restored = restored

    def at(self, path):
        return path.replace("<T>", self.top) if path.startswith(("<T>", "/", "\\")) or ":" in path or not path else os.path.join(self.top, path.replace("/", "\\"))

    def ask(self, kind, title, about, detail=None, also=None):
        self.asked.append([kind, title, about, detail, also])
        if not os.path.normcase(about).startswith(os.path.normcase(self.top)):   # nothing real is ever opened to a made-up step
            return False
        return dict(no=False, yes=True, also="also")[self.answers.pop(0) if self.answers else "no"]

    def put(self, name, data):
        self.clock += 1
        p = self.at(name)
        with open(p, "wb") as f:
            f.write(data)
        os.utime(p, (1_600_000_000+self.clock,)*2)

    def do(self, op, *a):
        t = self.t
        if op in ("read", "list", "search", "write", "edit", "restore", "ok", "place"):
            a = [x.replace("<T>", self.top) if isinstance(x, str) else x for x in a]
            got = getattr(t, op)(*a)
            return [str(got), got.path] if isinstance(got, T.Picture) else got
        if op in ("before", "after"):
            return getattr(t, op)([x.replace("<T>", self.top) for x in a[0]], a[1])
        if op == "change":
            return self.put(a[0], base64.b64decode(a[1]))
        if op == "delete":
            return os.remove(self.at(a[0]))
        if op == "readonly":
            return os.chmod(self.at(a[0]), stat.S_IREAD if a[1] else stat.S_IWRITE)
        if op == "hold":
            self.held[a[0]] = open(self.at(a[0]), "rb")
            return None
        if op == "let":
            if a[0] in self.held:
                self.held.pop(a[0]).close()
            return None
        if op == "turn":
            t.turn, t.by = a
        if op == "may":
            self.may = a[0]
        if op == "ask":
            t.ask = self.ask if a[0] else None
        return None

    def run(self, ops):
        got = []
        for op in ops:
            self.asked = []
            try:
                x = ["ok", self.do(*op)]
            except ValueError as err:
                x = ["error", str(err)]
            except OSError as err:
                x = ["os", type(err).__name__]
            got.append([x, self.asked])
        for f in self.held.values():
            f.close()
        files = []
        for d, dirs, names in os.walk(self.top):
            dirs[:] = sorted(n for n in dirs if d != self.top or n != "backup")
            for n in list(dirs):
                p = os.path.join(d, n)
                files.append([p, "link" if os.path.isjunction(p) else "folder"])
                if os.path.isjunction(p):
                    dirs.remove(n)
            for n in sorted(names):
                p = os.path.join(d, n)
                with open(p, "rb") as f:
                    files.append([p, b64(f.read()), os.stat(p).st_file_attributes & 7])
                os.chmod(p, stat.S_IWRITE)
        seen = sorted([k, size, "all" if n == T.math.inf else n] for k, (_, size, n) in self.t.seen.items())
        kept = [[c["path"], c["op"], c["state"], c["turn"], c["by"]] for c in self.backup.changes()] if self.backup else None
        return self.hide([got, sorted(files), seen, sorted(self.t.granted.files), sorted(self.t.granted.folders), self.trusted, self.taken, kept])

    def hide(self, x):
        if isinstance(x, (list, tuple)):
            return [self.hide(y) for y in x]
        return re.sub(re.escape(self.top), "<T>", x, flags=re.I) if isinstance(x, str) else x


def place(r, q, file=True):
    """A path as a model might write it."""
    known = [f for f, _ in q["files"]]
    what = r.random()
    if file and what < 0.62 and known:
        p = r.choice(known[:4] if r.random() < 0.6 else known)
    elif what < 0.75:
        p = r.choice(q["dirs"])
    elif what < 0.85 and q["links"]:
        p = r.choice(q["links"])[0]
        # Nothing makes a file where t/broken leads: Python then fails with NotADirectoryError for all of the folder.
        p += r.choice(["/a.txt" if p == "t/broken" else "", "/a.txt", "/new.txt", "/" + r.choice(NAMES), "/sub/a.txt"])
    else:
        p = r.choice(q["dirs"]) + "/" + r.choice([*NAMES, "new.txt", "New/Deep/f.txt", "a.txt/x.txt", "a.txt/x/y.txt"])
    p = "<T>/" + p
    what = r.random()
    if what < 0.06:
        p = p.swapcase().replace("<t>", "<T>")
    elif what < 0.09:
        head, tail = os.path.split(p)
        p = f"{head}/../{os.path.basename(head)}/{tail}" if head != "<T>" else p
    elif what < 0.11:
        p += r.choice([".", " ", "/", "\\", ". .", "/."])
    elif what < 0.13:
        p = r.choice(["\\\\?\\" + p, "//server/x", p + ":s", p + "\0", p + "\0/x", p + "?", p + "<", p + "|x", p + "/" + "n"*r.choice([130, 160, 175, 240, 300]), p + "/" + "/".join(["m"*50]*r.choice([2, 3, 4])) + "/f.txt", "", "/", p + "/.."*p.count("/"), p + "/NUL", p + "/.GIT /config",
                      p + "/rules/x"])
    return p if r.random() < 0.3 else p.replace("/", "\\")


def wild(r, q):
    p = "<T>/" + r.choice(["t", "t", "t", "o", "o/.sp", "t/*", "*", "w", r.choice(q["dirs"])])
    p += "/" + r.choice(["*", "**", "*.txt", "**/*.txt", "**/*", "**/a*", "?.*", "*/*", "**/**/*.TXT", ".*", "**/.*", "[*", "[1]*", "a?txt", "*/a.txt", "**/sub/*", "???????*", "**.txt", "*a*t*"])
    return p if r.random() < 0.3 else p.replace("/", "\\")


def step(r, q):
    what = r.random()
    known = [f for f, _ in q["files"]]
    if what < 0.24:
        return ["read", place(r, q), *([None, None] if r.random() < 0.7 else [r.choice([None, 0, 1, 2, 3, 9, -1]), r.choice([None, 0, 1, 2, 5, 400, -2])])]
    if what < 0.32:
        return ["list", wild(r, q) if r.random() < 0.6 else place(r, q, False)]
    if what < 0.42:
        rx = r.random() < 0.2
        return ["search", r.choice([wild, place])(r, q), r.choice([r"^\w+", r"a|b", r"(", r"^.{2}$", r"[^a\s]$", r"(?i)LINE\b"] if rx else ["a", "A", "PORT", "字", "中", "😀", "x", "É", ".", "", "a\nb", "zz", "\r", "\ude00"]), rx]
    if what < 0.56:
        return ["write", place(r, q), r.choice([text(r), text(r), text(r), "", "a\ud800b", "€\u0080\n", "中\r\n文\n"])]
    if what < 0.78:
        old = r.choice([*WORDS[:12], "a\n", "\na", "a\nb", "a\r\nb", "The quick brown\nfox", "line\nline", "\n", "\ude00"])
        return ["edit", place(r, q), old, r.choice([*WORDS[:12], "a\nb", "1\n2\n3", "", "\n", "\r\n", old, "a\ud800", "€"]), r.random() < 0.4]
    if what < 0.83:
        return ["restore", place(r, q)]
    if what < 0.86:
        return ["before", [place(r, q) for _ in range(r.choice([1, 1, 2]))], r.choice([None, "x"])]
    if what < 0.88:
        return ["after", [place(r, q) for _ in range(r.choice([1, 1, 2]))], r.choice([None, "x"])]
    if what < 0.9:
        return ["place", r.choice(["dir", "dir", "", " \n", "dir \\\\s\\x", "curl http://a/b", "a // b"]), place(r, q, False)]
    if what < 0.92:
        return ["ok", place(r, q)]
    if what < 0.95 and known:
        return ["change", r.choice(known), b64(raw(r))]
    if what < 0.96 and known:
        return [r.choice(["delete", "hold", "let"]), r.choice(known)]
    if what < 0.97 and known:
        return ["readonly", r.choice(known), r.random() < 0.7]
    if what < 0.985:
        return ["turn", r.choice(["1.0", "1.1", "2.0"]), r.choice(["", "", "a1"])]
    return r.choice([["may", False], ["may", True], ["ask", False], ["ask", True]])


def piece(r, data):
    """Something that is in a file."""
    try:
        lines = T._split(T._decode(base64.b64decode(data))[0])[0].split("\n")
    except ValueError:
        return ""
    a = r.randrange(len(lines))
    some = "\n".join(lines[a:a+r.choice([1, 1, 2, 3])])[:2000]
    return some[:r.randint(1, len(some))] if some and r.random() < 0.3 else some


def case(r):
    dirs = ["t", "t/rules", "t/sub", "o", "o/sub", "o/.sp", "o/.sp/memory", "o/.sp/skills", "o/.sp/skills/x", "w", "w/in"]
    dirs += [r.choice(["t", "t/sub", "o", "w"]) + "/" + r.choice(DIRS) for _ in range(r.randint(0, 4))]
    dirs = list(dict.fromkeys(dirs))
    links = [x for x in (["t/jin", "t/sub"], ["t/jout", "o"], ["t/loop", "t"], ["o/back", "t"], ["t/broken", "g"], ["w/j", "o/.sp"], ["t/deep", "o/back"]) if r.random() < 0.25]
    if ["t/deep", "o/back"] in links and ["o/back", "t"] not in links:
        links.remove(["t/deep", "o/back"])
    links.sort(key=lambda x: x[0] == "t/deep")
    files = {}
    for _ in range(r.randint(3, 11)):
        files[r.choice(["t", "t", "t", *dirs]) + "/" + r.choice(NAMES)] = b64(raw(r))
    if r.random() < 0.05:
        files.update({f"t/sub/{i:03} {'m'*30}.txt": b64(b"many\n") for i in range(r.choice([199, 200, 201, 230]))})
    q = dict(dirs=dirs, links=links, files=list(files.items()), gone=["g"], roots=r.choice([["t"], ["t"], ["t", "o/.sp/memory"], ["t", "o"], ["t", "w/in"]]), most=r.choice([0, 1500, 1500, 1500]), asks=r.random() < 0.8,
             unsaved=r.random() < 0.2, chars=r.choice([50000, 50000, 50000, 60, 400]), answers=[r.choice(["no", "yes", "yes", "also"]) for _ in range(8)])
    q["ops"] = [step(r, q) for _ in range(r.choice([4, 10, 18]))]
    if r.random() < 0.7:    # what goes well most of the time: one file read, then changed again and again
        good = [f for f in files if f.startswith(("t/", "w/in/")) and not f.startswith("t/rules") and "/.git/" not in f and not f.endswith("PNG")]
        name = r.choice(good if good and r.random() < 0.85 else list(files))
        for _ in range(3):
            q["ops"].append(["read", "<T>/" + name, None, None])
            for op in (step(r, q) for _ in range(12)):
                if op[0] in ("edit", "write", "restore"):
                    op[1] = "<T>/" + name
                    if op[0] == "edit" and r.random() < 0.75:
                        op[2] = piece(r, files[name]) or op[2]
                elif op[0] == "change":
                    op[1] = name
                elif op[0] != "turn":
                    continue
                q["ops"].append(op)
    return q


def steps(r):
    out = []
    for _ in range(CASES):
        q = case(r)
        top = os.path.realpath(tempfile.mkdtemp())
        deep = os.path.join(top, "d", "x"*(LENGTH-len(top)-3))
        os.makedirs(deep)
        try:
            wide = os.path.normcase(os.path.join(deep, "w"))
            with mock.patch.object(T, "_wide", lambda folder: os.path.normcase(folder) == wide):
                out.append([q, World(deep, q).run(q["ops"])])
        finally:
            shutil.rmtree(top, ignore_errors=True)
    save("tools_steps", out)


if __name__ == "__main__":
    limit(1 << 30)
    import toolkit
    if "steps" not in sys.argv:     # the last word: only these
        patterns(random.Random(SEED))
        characters()
    save("toolkit", [["schemas", toolkit.SCHEMAS], ["run_doc", toolkit.RUN_DOC]])
    steps(random.Random(SEED))
