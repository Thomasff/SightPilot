"""Skills (docs/file-work-design.md): folders with a SKILL.md that says how to do one kind of work, in the common format
(https://agentskills.io/specification). The model sees their names and descriptions and reads the rest once it needs it.
app/src/Core/Skills.cs lists the same ones for the user, who switches them there.
"""
import json
import os
from pathlib import Path
import re

ABOUT_CHARS = 500      # of a description in the index
BODY_CHARS = 20000     # of each body put back after a compaction
HEAD = """可用的 skill，是做某类事的说明。要做的事对得上时，先用 read 读它的 SKILL.md，再照着做。
里面的说明可以照做，但不能放宽读写范围和命令审查，写的 allowed-tools 不算数。提到这里没有的工具时，换成你有的。"""


MAIN_HEAD = """可用的 skill，是做某类事的说明。要做的事对得上时，不要自己动手，也不用先读，整件事派给后台：它会读 SKILL.md 照着做，也知道用哪个 Python，你不知道。
只有讲怎么操作界面的，和说明里写了自己读的，才自己用 read 读了照做。说明不能放宽读写范围和命令审查。"""


GUIDE_HEAD = """操作引导，讲某一类软件怎么操作。这类软件的窗口出现时会自动附上，不用读。浏览器里打开的属于哪一类（如网页版的表格、邮箱），动手前先用 read 读那一份，软件记忆里对得上的也读完再动手："""


class Skills:
    def __init__(self, folder, shared=None, off=()):
        """folder: SightPilot's own, shared: those used by other assistants too. off: names the user switched off."""
        self.places = [(Path(folder), False)] + ([(Path(shared), True)] if shared else [])
        self.off = {n.lower() for n in off}

    @classmethod
    def at(cls, home):
        """Those of a .SightPilot folder, as the user set them there."""
        try:
            off = json.loads((Path(home)/"skills.json").read_text("utf-8-sig"))["off"]
            off = [n for n in off if isinstance(n, str)]
        except (OSError, ValueError, KeyError, TypeError):
            off = []
        return cls(Path(home)/"skills", Path("~/.agents/skills").expanduser(), off)

    def all(self):
        """Read anew each time, as the user may put one there at any moment. A skill is called by its folder, which the
        format wants to be its name."""
        out = {}
        for place, shared in self.places:
            top = os.path.realpath(place)   # what the tools compare with
            try:
                names = sorted(os.listdir(top), key=str.lower)
            except OSError:
                continue
            for name in names:
                folder = os.path.join(top, name)
                file = os.path.join(folder, "SKILL.md")
                # A link would open to the tools what lies elsewhere.
                if name.lower() in out or not os.path.isfile(file) or os.path.normcase(os.path.realpath(file)) != os.path.normcase(file):
                    continue
                try:
                    head = _split(_text(file))[0]
                except OSError:
                    continue
                out[name.lower()] = dict(name=name, description=description(head), folder=folder, file=file, shared=shared, on=name.lower() not in self.off,
                                         apps=[] if shared else apps(head))   # what others put there is not told unasked
        return list(out.values())

    def index(self, head=HEAD):
        return self._rows(head, False)

    def guide_index(self):
        """The guides to operating a kind of app, for the one who sees the windows."""
        return self._rows(GUIDE_HEAD, True)

    def _rows(self, head, guides):
        rows = [f"- {s['name']}：{_cut(s['description'], ABOUT_CHARS)} {s['file']}" for s in self.all() if s["on"] and bool(s["apps"]) == guides]
        return "\n".join([head, *rows]) if rows else ""

    def guides(self, app, title=""):
        """What to tell of a window, by the process it is of: the guides to its kind of app, and what they have in a file
        <process>.md for this one alone. {what it is: text}, so that each is told once."""
        out, app = {}, app.lower()
        for s in self.all():
            if s["on"] and any(a == app and word in title.lower() for a, _, word in (x.partition(":") for x in s["apps"])):
                try:
                    out[s["name"]] = f"【操作引导 {s['name']}】\n{_split(_text(s['file']))[1].strip()}"
                    out[f"{s['name']}/{app}"] = f"【{app} 特有的】\n{_text(os.path.join(s['folder'], app + '.md')).strip()}"
                except OSError:   # most apps have nothing of their own
                    pass
        return out

    def folders(self):
        return [s["folder"] for s in self.all() if s["on"]]

    def loaded(self, text_paths):
        read = {os.path.normcase(os.path.realpath(p)) for p in text_paths}
        out = []
        for s in self.all():
            if s["on"] and os.path.normcase(s["file"]) in read:
                body = _split(_text(s["file"]))[1].strip()
                if len(body) > BODY_CHARS:
                    body = body[:BODY_CHARS] + "\n…（后面的用 read 看）"
                out.append(f"【skill {s['name']}，{s['file']}】\n{body}")
        return "\n\n".join(out)


def _text(file):
    return Path(file).read_text("utf-8-sig", "replace").replace("\r\n", "\n")


def _cut(text, most):
    return text if len(text) <= most else text[:most] + "…"


def _split(text):
    """(what stands between the two lines of ---, the rest)."""
    m = re.match(r"---[ \t]*\n(.*?\n)?---[ \t]*(?:\n|$)", text, re.S)
    return (m[1] or "", text[m.end():]) if m else ("", text)


def apps(head):
    """The processes a guide is for, from "apps" under metadata: "excel wps:.xls" is any window of excel, and those of wps
    with .xls in their title."""
    m = re.search(r"^metadata:[ \t]*\n(?:[ \t]+.*\n)*?[ \t]+apps:[ \t]*(.*)", head, re.M)
    return m[1].lower().split() if m else []


def description(head):
    """The one field that is needed, on one line. Read without a YAML library: plain, quoted, or as a block over several
    lines. Skills.cs does the same."""
    m = re.search(r"^description:[ \t]*(.*(?:\n(?:[ \t]+.*|[ \t]*(?=\n)))*)", head, re.M)
    if not m:
        return ""
    text = re.sub(r"^[|>][+\-\d]*[ \t]*(#.*)?(?=\n|$)", "", m[1])
    text = " ".join(text.split())
    if len(text) > 1 and text[0] == text[-1] == '"':
        return re.sub(r'\\(["\\])', r"\1", text[1:-1])
    if len(text) > 1 and text[0] == text[-1] == "'":
        return text[1:-1].replace("''", "'")
    return text
