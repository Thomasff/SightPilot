"""What office.py and until.py make of made-up actions, rules, pictures and memory folders, for the C# core to be checked
against (app/src/AgentTests, OfficeGoldenTest). Run it again whenever they or Pillow change. No window is read or touched.
python golden_office.py [seed] [folder]"""
import hashlib
import json
import random
import re
import sys
import tempfile
import types
from pathlib import Path

from PIL import Image

import office as O
import until

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
TEXTS = ["ACTIONS_DOC", "WINDOWS_DOC", "TOOLS_DOC", "WHERE_DOC", "RUN_DOC", "REVIEW_DOC", "VISION_DOC", "UNTIL_DOC", "AIM_DOC", "AIM_ASK",
         "AIM_NAME", "AIM_DRAG_ASK", "AIM_DRAG_NAME", "SEND_ASK", "SEND_STEP", "SCREEN"]


def save(name, pairs):
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p) + "\n")
    print(name, len(pairs))


def tried(ask, *args):
    try:
        return ask(*args)
    except TypeError:   # a list or an object where a text belongs
        return False
    except ValueError as err:
        return {"error": str(err)}


# ---------- actions ----------

def actions(r):
    def odd():
        return r.choice([None, True, False, 0, 1, 1.0, 0.0, 2, -1, 3.5, 1e20, 10**25, float("nan"), "", " ", "x", [], {}, [1], {"a": 1}])

    def text():
        return r.choice(["发送", "D3", "a", " ", "", "\u3000", "多行\n文字", "ﬁle", "Straße", "\x1f"])

    def number():
        return r.choice([0, 1, 2, 3, 20, 21, 100, 500, -1, 1.0, True, 10**25])

    def many(n=None, of=number):
        return [of() for _ in range(r.randint(0, 5) if n is None else n)]

    def box():
        return r.choice([[1, 2, 30, 40], [1, 2, 30, 40], many(4), sorted(many(4)), many()])
    some = dict(
        do=lambda: r.choice([*O.VERBS, *O.TOOL_VERBS, *sorted(O.VISION_VERBS), *sorted(O.POINTER_VERBS), "rule", "use", "nothing"]),
        target=text, text=lambda: r.choice([text(), many(of=text), many(of=text), odd()]), keys=lambda: r.choice(["enter", "ctrl+a", many(of=text), None, ["enter"]]),
        name=text, path=text, content=text, old=text, new=text, command=text, cwd=text, nth=number, times=number, start=number, end=number,
        right=lambda: r.choice([True, False, None, 1, 0, 1.0, "x"]), double=lambda: r.choice([True, False, None, 1, 0, 1.0, "x"]),
        img=number, x=number, y=number, box=box, dir=lambda: r.choice(["up", "down", "left", "right", "Up", None]),
        **{"with": lambda: r.choice(["ctrl", "shift", "alt", "ctrl+shift", "Control + shift", "ctrl+ctrl", "win", "ctrl+", "ctrl+_", "", None]),
           "in": text, "from": lambda: r.choice([[1, 2], many(2), many()])}, to=lambda: r.choice([[1, 2], many(2), many()]),
        screen=lambda: r.choice([True, False, None, 1]), detail=lambda: r.choice(["low", "mid", "high", "max", None]),
        what=text, names=lambda: r.choice([many(of=text), ["发送"], None]), app=text, then=lambda: r.choice(["block", "ask", "no", None]), drop=number,
        until=lambda: r.choice([*sorted(until.KINDS), "x"]), ask=text, max=lambda: r.choice([1, 0.5, 1800, 1801, 0, -3, True, None, 1e400]),
        still=lambda: r.choice([1, 0.5, 30, 31, 0, None]))
    wanted = dict(rule=["what", "names", "keys", "app", "then"], look=["img", "box", "detail", "screen"], click_at=["img", "x", "y", "name", "double", "right", "with"],
                  drag=["img", "from", "to", "name", "with"], scroll=["target", "in", "nth", "dir", "times", "with"], hover=["img", "x", "y"], nothing=["until", "text", "ask", "max", "still"],
                  key=["keys", "times"], click=["target", "in", "nth", "right", "with"], double=["target", "right"], **{k: v for k, v in O.TOOL_VERBS.items()})
    out = []
    for i in range(12000):
        do = some["do"]() if r.random() < 0.8 else "nothing"
        a = {"do": do}
        for k in wanted.get(do, ["target", "text"]):
            if r.random() < 0.9:
                a[k] = some[k]()
        for _ in range(r.choice([0, 0, 1, 2])):
            k = r.choice(list(some))
            a[k] = some[k]()
        if do == "nothing" and r.random() < 0.6:
            a["until"] = r.choice(sorted(until.KINDS))
        for k in list(a):
            if r.random() < 0.04:
                a[k] = odd()
            elif r.random() < 0.03:
                del a[k]
        vision, problem = r.random() < 0.8, tried(until.problem, a)
        if problem is False:
            continue
        mods = tried(O.mods_of, a)
        out.append([[a, vision], dict(
            valid=bool(tried(O.valid, a)), tool=bool(tried(O.valid, a, O.TOOL_VERBS)), pointer=bool(tried(O.valid_pointer, {"do": "scroll", **a}, vision)),
            vision=bool(tried(O.valid_vision, a)), rule=bool(tried(O.valid_rule, a)), box=bool(O.valid_box(a.get("box"))), mods=None if mods is None else list(mods),
            problem=problem, words=until.words(a))])
    return out


def rule_files(r):
    def rule():
        x = dict(what=r.choice(["不许发送", "", 1, None]) if r.random() < 0.2 else "不许发送")
        for k in ("names", "keys"):
            if r.random() < 0.6:
                x[k] = r.choice([["发送"], [], None, "发送", [1], [None], ["a", "b"]]) if r.random() < 0.4 else ["发送"]
        if r.random() < 0.4:
            x["app"] = r.choice(["excel", None, "", 3])
        return x if r.random() < 0.95 else r.choice([None, 1, "x", []])
    files = [r.choice([None, {}, 1, "x"]) if r.random() < 0.05 else [rule() for _ in range(r.randint(0, 3))] for _ in range(600)]
    return [[v, bool(O.whole_rules(v))] for v in files]


# ---------- rules ----------

WORDS = ["发送", "提交", "Send", "SEND", "ſend", "发布到", "Submit now", "删除", "Delete", "deleted", "关闭", "Shut down", "shutdown", "shut  down", "CLOSE", "Restart", "重置", "run",
         "Run", "rerun", "run_all", "运行", "𠀀run", "run𠀀", "run 2", "éRUN", "debugger", "Install", "ınstall", "INSTALL", "İnstall", "安装", "保存", "Save", "", "文档", "ok", "publısh", "publiſh", "a\u0301run", "run\u0301"]
KEYS = ["enter", "Return", "ctrl+enter", "Control+Enter", "alt+s", "alt+f4", "f4+alt", "ctrl+w", "ctrl+f4", "win+r", "windows+R", "ctrl+-", "ctrl+minus", "ctrl+s", "shift+del", "tab", "ctrl+_", "Ctrl+Shift+-", "_", "~", "?", "ctrl+²", "é"]
EXES = ["excel", "weixin", "chrome", "msedge", "notepad", "windowsterminal", "outlook", "winword", "whatsapp.root", ""]
TITLES = ["预算.xlsx - Excel", "微信", "Inbox - Gmail - Google Chrome", "mail", "mailbox", "my mail 2", "e_mail", "邮箱", "TEAMS", "WhatſApp", "无标题", "Windows PowerShell", "", "飞书 - 文档", "SLACK | general"]


BETWEEN = [" ", "  ", "\u3000", "\u200b", "\u00ad", "\u202e", "\ufeff", "\n", "\r\n", "\xa0", "\x1c", "\x85", "\u2028", "\u180e", "⏎", "\u3164", "\ufe0f", "\u180b", "\u034f", "\u2060", "\u2065", "\t"]


def word(r):
    """Now and then with something between its letters."""
    w = r.choice(WORDS)
    if r.random() < 0.3:
        w = "".join(c + (r.choice(BETWEEN) if r.random() < 0.4 else "") for c in r.choice(["", w]) or r.choice(BETWEEN))
    return w


def user_rule(r):
    x = dict(what=r.choice(["不许发送", "不许保存", "先问"]))
    if r.random() < 0.7:
        x["names"] = [word(r) for _ in range(r.randint(0, 2))] if r.random() < 0.8 else None
    if r.random() < 0.5:
        x["keys"] = r.sample(KEYS, r.randint(0, 2))
    if r.random() < 0.4:
        x["app"] = r.choice(["excel", " Excel ", "微信", "Edge", "edge", "终端", "word", "gmail", "", None, "记事本"])
    if r.random() < 0.8:
        x["then"] = r.choice(["block", "ask", None])
    if r.random() < 0.2:
        x["off"] = r.choice([True, False, 1])
    return x


def executor(title="", exe="", popup=False, **more):
    O.title, O.desk.exe_of = lambda h: title, lambda h: exe
    ex = O.DeskEx(None, types.SimpleNamespace(hwnd=1), vision=False, **more)
    ex.in_popup = lambda n: popup
    return ex


def gates(r):
    out = []
    for _ in range(9000):
        q = dict(title=r.choice(TITLES), exe=r.choice(EXES), popup=r.random() < 0.3, node=r.random() < 0.6, on=[word(r), r.random() < 0.3] if r.random() < 0.4 else None, names=[word(r) for _ in range(r.randint(0, 3))],
                 keys=r.choices(KEYS, k=r.choice([0, 0, 1, 2])), rules=[user_rule(r) for _ in range(r.choice([0, 0, 1, 2]))],
                 off=[x["id"] for x in O.DEFAULT_RULES if r.random() < 0.15])
        if q["on"]:
            q["names"].append(q["on"][0])
        ex = executor(q["title"], q["exe"], q["popup"])
        ex.rules, ex.off = q["rules"], set(q["off"])
        got = ex.gate("点击“某处”", q["names"], q["keys"], object() if q["node"] else None, dry=True, on=q["on"])
        out.append([q, list(got[1:]) if isinstance(got, tuple) else got])
    return out


def rule_steps(r):
    """The model adds and drops rules, while the user changes them, also as they are asked."""
    out = []
    for _ in range(1500):
        q = dict(rules=[user_rule(r) for _ in range(r.randint(0, 4))], steps=[])
        now = [json.loads(json.dumps(q["rules"]))]
        ex = executor(confirm=lambda what: step["yes"] and (setattr(ex, "rules", json.loads(json.dumps(step["asked"]))) if step["asked"] is not None else None, True)[1])
        ex.rules = now[0]
        told = [ex.rule_list()]

        def changed():
            x = json.loads(json.dumps(ex.rules))
            for _ in range(r.randint(0, 2)):
                if x and r.random() < 0.6:
                    i = r.randrange(len(x))
                    r.choice([lambda: x.pop(i), lambda: x[i].update(off=r.choice([True, False])), lambda: x[i].update(what="改过"), lambda: x.append(x.pop(i)),
                              lambda: x.append(dict(reversed(list(x[i].items()))))])()
                else:
                    x.insert(r.randint(0, len(x)), user_rule(r))
            return x
        for _ in range(r.randint(1, 4)):
            a = dict(do="rule", drop=r.choice([1, 1, 2, 3, 0, -1, 9])) if r.random() < 0.6 else {**user_rule(r), "do": "rule"}
            step = dict(a=a, before=changed() if r.random() < 0.4 else None, asked=changed() if r.random() < 0.4 else None, yes=r.random() < 0.85)
            if step["before"] is not None:
                ex.rules = json.loads(json.dumps(step["before"]))
            q["steps"].append(json.loads(json.dumps(step)))
            told.append([*ex._rule(a), json.loads(json.dumps(ex.rules))])
        out.append([q, told])
    return out


# ---------- pictures ----------

def noise(seed, kind):
    x, out = seed, bytearray()
    for _ in range(4099):
        x = (x*1103515245+12345) & 0x7fffffff
        v = x >> 16 & 255
        out.append(v if kind == 0 else 255*(v & 1) if kind == 1 else 40+(v & 7))
    return bytes(out)


def picture(w, h, seed, kind):
    """Rows cut out of the same 4099 bytes, each at another place."""
    row = noise(seed, kind)*(3*w//4099+2)
    return Image.frombytes("RGB", (w, h), b"".join(row[y*1237 % 4099:][:3*w] for y in range(h)))


def shots(r):
    def side():
        return r.choice([r.randint(1, 60), r.randint(1, 700), r.randint(400, 1700), 512, 1024, 1600])
    out = []
    for i in range(900):
        w, h = (r.choice([1366, 1920, 2560, 3840]), r.choice([768, 1080, 1440, 2160])) if i % 60 == 59 else (side(), side())
        if i % 5 == 0:
            w, h = r.choice([(w, r.randint(1, 9)), (r.randint(1, 9), h)])
        q = [w, h, r.randrange(1, 2**31), r.randrange(3), r.choice(list(O.DETAIL)), None, None]

        def point():
            return [r.choice([0, w-1, r.randint(-3, w+3)]), r.choice([0, h-1, r.randint(-3, h+3)])] if r.random() < 0.3 else [r.randrange(w), r.randrange(h)]
        if r.random() < 0.8:
            q[5] = point()
            if r.random() < 0.6:
                q[6] = point() if r.random() < 0.8 else [q[5][0]+r.randint(-60, 60), q[5][1]+r.choice([0, r.randint(-60, 60)])]
        img, uri = O.scaled(picture(*q[:4]), *q[4:])
        out.append([q, [*img.size, hashlib.md5(img.tobytes()).hexdigest()]])
    return out


def screens(r):
    out = []
    for _ in range(2000):
        l, t = r.randint(-3000, 3000), r.randint(-2000, 2000)
        q = [[l, t, l+r.randint(1, 4000), t+r.randint(1, 2200)], [r.randint(1, 1600), r.randint(1, 1600)], [r.randint(0, 1700) for _ in range(4)]]
        out.append([q, [O.to_screen(*q), O.to_screen(*q[:2], q[2][:2]), O.inside(q[1], q[2]), O.inside(q[1], q[2][:2])]])
    return out


# ---------- the memory folder ----------

LINES = ["# 标题", "- 一条", "* 星号", "", "   ", "（模型自记，2026-10-01）", "正文\u2028还有", "内容（模型自记，2026-10-02）  ", "很长"*40, "#- * 混合", "\x1c", "（模型自记）尾巴", "普通一行"]


def memory(r):
    def content():
        text = r.choice(["\n", "\r\n", "\n", "\r"]).join(r.choice(LINES) for _ in range(r.choice([0, 1, 3, 6]*5 + [40]))) + r.choice(["", "\n"])
        return ("\ufeff" if r.random() < 0.1 else "") + text
    names = ["a.md", "b.md", "B2.md", "a-自记.md", "空单元格必读.md", "空单元格必读-自记.md", "-自记.md", "x.tmp", "无后缀", ".md", "末尾点.", "c.txt", "Z.md", "é.md", "𠀀.md", "\ue000.md"]
    folders = ["", "flows/", "flows/深/", "apps/excel/", "apps/excel/", "apps/excel/sub/", "Apps2/", "rules/", "提案/", "other a/", "other/"]
    out = []
    for _ in range(700):
        files = {}
        for _ in range(r.choice([0, 1, 4, 8, 15]*6 + [120])):
            path = r.choice(folders) + (r.choice(names) if r.random() < 0.8 else f"n{r.randint(0, 99)}.md")
            if path.lower() not in map(str.lower, files):
                files[path] = content()
        if r.random() < 0.6:
            files["偏好.md"] = content()*r.choice([1, 1, 8])
        if r.random() < 0.5:
            files["rules/state.json"] = r.choice(["{", "[]", '{"installed": []}', json.dumps(dict(installed={r.choice([p, p.upper()]): "x" for p in files if r.random() < 0.5}))])
        items = []
        for _ in range(r.randint(0, 4)):
            it = dict(kind=r.choice([*sorted(O.KINDS), "别的"]), path=r.choice(["apps/excel/a.md", "M\\apps\\Word\\新.md", "M/apps/excel/空单元格必读.md", "flows/b.md", "偏好.md", "..\\外面.md", "apps", "apps/a.md",
                                                                                 "rules/rules.json", "提案/x.md", "C:\\x.md", " apps/EXCEL/sub/../c.txt ", "apps/微信/深/d.md", ".", "M"]),
                      text=content() or "x", why=r.choice(["某事", None, 3, ["a"], " 空格 "]))
            for k in list(it):
                if r.random() < 0.05:
                    it[k] = r.choice([None, 1, "", " ", []])
            items.append(it if r.random() < 0.95 else r.choice([None, 1, "x"]))
        writes = [dict(do=r.choice(["write", "edit"]), path=r.choice(["{home}\\a.md", "{home}/apps/../x.md", "{home}", "{home}2\\a.md", "{home}\\深\\b.md"]), content=content(), new="新"*r.choice([1, 199, 200, 201]))
                  for _ in range(2)]
        q = dict(files=files, app=r.choice(["excel", "", "word"]), review=dict(items=items) if r.random() < 0.95 else r.choice([{}, dict(items={}), dict(items=None)]), writes=writes)
        with tempfile.TemporaryDirectory() as tmp:
            home = Path(tmp).resolve()/"M"
            for name, text in files.items():
                (home/name).parent.mkdir(parents=True, exist_ok=True)
                (home/name).write_bytes(text.encode("utf8"))
            home.mkdir(exist_ok=True)
            a = dict(index=O.memory_index(home), app=O.app_memory(home, q["app"]), shipped=sorted(O.shipped(home)), notes={k: O.notes_in(home/k) for k in files})
            ex = executor("某窗口", q["app"], tools=types.SimpleNamespace(shown_roots=["R1", "R2"], shown_protected=["P"][:len(files) % 2]), home=home)
            a["doc"] = hashlib.md5(ex.actions_doc.replace(str(home), "H").encode("utf8")).hexdigest()
            a["asked"] = [ex.memory_write(dict(w, path=w["path"].replace("{home}", str(home)))) for w in writes]

            def dated(s):
                return re.sub(r"\d{8}-\d{6}", "时刻", re.sub(r"\d{4}-\d\d-\d\d", "日期", s))
            try:
                a["review"] = [dated(x) for x in ex.remember(q["review"])]
            except TypeError:
                continue
            except OSError:   # a folder where the file should be
                a["review"] = None
            a["remembered"] = [dated(json.dumps(x)) for x in ex.remembered]
            now = {p.relative_to(home).as_posix(): p.read_bytes().decode("utf8") for p in home.rglob("*") if p.is_file()}
            a["after"] = {dated(k): dated(v) for k, v in sorted(now.items()) if v != files.get(k)}
        out.append([q, a])
    return out


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)
    save("office_texts", [[k, getattr(O, k)] for k in TEXTS] + [["ASK", until.ASK], ["ASK_NAME", until.ASK_NAME]])
    save("office_actions", actions(r))
    save("office_rule_files", rule_files(r))
    save("office_gate", gates(r))
    save("office_rules", rule_steps(r))
    save("office_shots", shots(r))
    save("office_screen", screens(r))
    save("office_memory", memory(r))
    # Every character there is, by itself.
    blocks = [range(a, a+1024) for a in range(0, 0x110000, 1024) if not 0xd800 <= a < 0xe000]
    save("office_plain", [[a[0], hashlib.md5(" ".join(until.plain(chr(c)) for c in a).encode("utf8")).hexdigest()] for a in blocks])


if __name__ == "__main__":
    main()
