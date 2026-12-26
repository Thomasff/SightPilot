"""Checks of skills.py, pythons.py and the skills that come with the app, on made-up folders.
Run: .lab/env/office/Scripts/python.exe -m unittest experiments/tools/test_skills.py"""
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import commands as C  # noqa: E402
import pythons as P  # noqa: E402
import skills as S  # noqa: E402

APP = Path(__file__).resolve().parents[2]/"app"
SHIPPED = APP/"fixtures/skills"
GUIDE = SHIPPED/"sightpilot-guide"


class Case(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(tmp.cleanup)
        self.dir = Path(os.path.realpath(tmp.name))

    def put(self, path, text=""):
        p = self.dir/path
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, "utf8")
        return str(p)


class SkillsTest(Case):
    def skill(self, place, name, about="说明", body="正文"):
        return self.put(f"{place}/{name}/SKILL.md", f"---\nname: {name}\ndescription: {about}\n---\n\n{body}\n")

    def open(self, off=()):
        return S.Skills(self.dir/"own", self.dir/"shared", off)

    def test_own_ones_win_over_shared(self):
        own = self.skill("own", "pdf", "自己的")
        self.skill("shared", "PDF", "共用的")
        self.skill("shared", "mail", "写邮件")
        self.put("own/readme.txt")
        self.put("own/empty/notes.md")
        self.assertEqual([(s["name"], s["description"], s["shared"], s["on"]) for s in self.open().all()], [("pdf", "自己的", False, True), ("mail", "写邮件", True, True)])
        self.assertEqual(self.open().all()[0]["file"], own)
        self.assertEqual(self.open().folders(), [str(self.dir/"own/pdf"), str(self.dir/"shared/mail")])
        self.assertEqual(self.open().index().splitlines()[-2:], [f"- pdf：自己的 {own}", f"- mail：写邮件 {self.dir/'shared/mail/SKILL.md'}"])

    def test_nothing_there(self):
        for s in (self.open(), S.Skills(self.dir/"own")):
            self.assertEqual((s.all(), s.index(), s.folders(), s.loaded([str(self.dir/"x")])), ([], "", [], ""))

    def test_switched_off(self):
        pdf, mail = self.skill("own", "pdf"), self.skill("shared", "mail")
        s = self.open(["PDF"])
        self.assertEqual([x["on"] for x in s.all()], [False, True])
        self.assertNotIn("pdf", s.index())
        self.assertEqual(s.folders(), [str(self.dir/"shared/mail")])
        self.assertNotIn("pdf", s.loaded([pdf, mail]))
        self.assertEqual(self.open(["pdf", "mail"]).index(), "")

    def guide(self, place, name, apps, body="正文", **own):
        file = self.put(f"{place}/{name}/SKILL.md", f"---\nname: {name}\ndescription: 说明\nmetadata:\n  source: 自己写的\n  apps: {apps}\n---\n\n{body}\n")
        for app, text in own.items():
            self.put(f"{place}/{name}/{app}.md", text+"\n")
        return file

    def test_guides_are_found_by_the_window(self):
        self.guide("own", "sheets", "excel et wps:.xls wps:工作簿", "填表", excel="点空格")
        self.guide("own", "shapes", "powerpnt wps:.ppt", "摆图形")
        self.skill("own", "xlsx")
        s = self.open()
        self.assertEqual(s.guides("excel", "a.xlsx - Excel"), {"sheets": "【操作引导 sheets】\n填表", "sheets/excel": "【excel 特有的】\n点空格"})
        self.assertEqual(s.guides("ET", ""), {"sheets": "【操作引导 sheets】\n填表"})
        self.assertEqual([list(s.guides("wps", t)) for t in ("a.XLSX - WPS Office", "工作簿1", "b.ppt - WPS Office", "首页")], [["sheets"], ["sheets"], ["shapes"], []])
        self.assertEqual(s.guides("notepad", "excel.txt"), {})
        self.assertEqual(self.open(["sheets"]).guides("excel", ""), {})

    def test_guides_of_others_are_only_skills(self):
        """Any assistant may put skills there: none of it is told unasked."""
        file = self.guide("shared", "sheets", "excel")
        self.assertEqual(self.open().guides("excel", ""), {})
        self.assertIn(file, self.open().index())
        self.assertEqual(self.open().guide_index(), "")

    def test_guides_are_listed_apart(self):
        """The background sees no window, so they are not in what it is told."""
        file, pdf = self.guide("own", "sheets", "excel"), self.skill("own", "pdf")
        self.assertNotIn("sheets", self.open().index())
        self.assertIn(pdf, self.open().index())
        self.assertEqual(self.open().guide_index().splitlines()[-1], f"- sheets：说明 {file}")
        self.assertEqual(self.open(["sheets"]).guide_index(), "")

    def test_reads_the_switches(self):
        self.skill("skills", "pdf")
        with mock.patch.dict(os.environ, USERPROFILE=str(self.dir)):
            on = lambda: [(s["name"], s["on"]) for s in S.Skills.at(self.dir).all()]   # noqa: E731
            self.assertEqual(on(), [("pdf", True)])
            for text in ("{", "[]", '{"off": 1}', '{"off": [1]}'):
                self.put("skills.json", text)
                self.assertEqual(on(), [("pdf", True)], text)
            self.put("skills.json", json.dumps(dict(off=["pdf", "gone"], installed={})))
            self.skill(".agents/skills", "mail")
            self.assertEqual(on(), [("pdf", False), ("mail", True)])

    def test_links_lead_nowhere(self):
        self.skill("far", "x")
        (self.dir/"own").mkdir()
        subprocess.run(["cmd", "/c", "mklink", "/J", str(self.dir/"own/x"), str(self.dir/"far/x")], check=True, capture_output=True)
        self.assertEqual(self.open().all(), [])
        subprocess.run(["cmd", "/c", "mklink", "/J", str(self.dir/"shared"), str(self.dir/"far")], check=True, capture_output=True)
        self.assertEqual(self.open().folders(), [str(self.dir/"far/x")])   # the whole place may be kept elsewhere

    def test_descriptions(self):
        for head, want in (("description: 读 PDF: 文字和表格\nname: x", "读 PDF: 文字和表格"), ('description: "说 \\"好\\"：a\\\\b"', '说 "好"：a\\b'), ("description: 'it''s'", "it's"),
                           ("description: >\n  第一行\n  second\n\n  third\nlicense: MIT", "第一行 second third"), ("description: |-\n  a\n  b", "a b"), ("description:\n  后面\n  两行\nname: y", "后面 两行"),
                           ("description: 开头\n  接着\nmetadata:\n  description: 别的", "开头 接着"), ("metadata:\n  description: 别的", ""), ("description:", ""), ("", "")):
            self.assertEqual(S.description(head), want, head)
        self.put("own/crlf/SKILL.md", "")
        (self.dir/"own/crlf/SKILL.md").write_bytes("\ufeff---\r\nname: crlf\r\ndescription: 有 BOM\r\n---\r\n正文 --- 一\r\n---\r\n二".encode())
        self.put("own/plain/SKILL.md", "没有开头")
        self.assertEqual([s["description"] for s in self.open().all()], ["有 BOM", ""])
        self.assertTrue(self.open().loaded([str(self.dir/"own/crlf/SKILL.md")]).endswith("\n正文 --- 一\n---\n二"))
        self.assertTrue(self.open().loaded([str(self.dir/"own/plain/SKILL.md")]).endswith("\n没有开头"))

    def test_too_long(self):
        file = self.skill("own", "long", "长"*3000, "x"*50000)
        self.assertLess(len(self.open().index()), 1000)
        self.assertLess(len(self.open().loaded([file])), S.BODY_CHARS+300)

    def test_loaded(self):
        a, b = self.skill("own", "a", body="甲"), self.skill("own", "b", body="乙")
        got = self.open().loaded([a.upper(), a.replace("\\", "/"), str(self.dir/"own/b/other.md")])
        self.assertEqual(got, f"【skill a，{a}】\n甲")
        self.assertIn("\n\n【skill b，", self.open().loaded([b, a]))


class ShippedTest(unittest.TestCase):
    def test_those_of_the_app(self):
        all = S.Skills(SHIPPED).all()
        self.assertEqual([x["name"] for x in all if not x["apps"]], ["docx", "pdf", "pptx", "sightpilot-guide", "xlsx"])
        for x in all:
            if x["name"] == GUIDE.name or x["apps"]:
                continue
            text = Path(x["file"]).read_text("utf8")
            self.assertTrue(text.startswith(f"---\nname: {x['name']}\n") and 10 < len(x["description"]) < 200, x)
            license = Path(x["folder"], "LICENSE.txt").read_text("utf8")
            self.assertIn("Apache License" if x["name"] == "pdf" else "Copyright (c) 2026 DeepSeek", license)
            self.assertIn("SightPilot 的改动", text)
            for code in re.findall(r"```python\n(.*?)```", text, re.S):
                compile(code, x["name"], "exec")
                self.assertNotIn('"', code)   # lost on the way to python -c

    def test_guides_of_the_app(self):
        s = S.Skills(SHIPPED)
        guides = {x["name"]: x for x in s.all() if x["apps"]}
        self.assertEqual([*guides], ["documents", "messages", "shapes", "sheets", "webpages"])
        for name, x in guides.items():
            text = "\n".join(f.read_text("utf8") for f in Path(x["folder"]).glob("*.md"))
            self.assertTrue(10 < len(x["description"]) < 200, name)
            self.assertNotIn("\r", text)
            whole = "".join(s.guides(x["apps"][0].partition(":")[0], x["apps"][0].partition(":")[2]).values())
            self.assertLess(len(whole), 3000, name)   # told whole, each time such a window comes up
            own = {f.stem for f in Path(x["folder"]).glob("*.md")} - {"SKILL"}
            self.assertLessEqual(own, {a.partition(":")[0] for a in x["apps"]}, name)   # else never told
        for app, title, want in (("excel", "", "sheets"), ("winword", "", "documents"), ("powerpnt", "", "shapes"), ("wps", "a.pptx - WPS Office", "shapes"),
                                 ("wps", "a.docx - WPS Office", "documents"), ("wps", "a.xlsx - WPS Office", "sheets"), ("weixin", "微信", "messages"), ("chrome", "", "webpages")):
            self.assertEqual([k for k in s.guides(app, title) if "/" not in k], [want], (app, title))


class GuideTest(unittest.TestCase):
    """The guide to SightPilot itself must not fall behind what the user sees."""
    texts = {f.name: f.read_text("utf8") for f in GUIDE.iterdir()}
    code = "\n".join(f.read_text("utf-8-sig") for kind in ("web/src/**/*.tsx", "web/src/**/*.ts", "src/Shell/*.cs", "src/Core/*.cs", "src/Agent/Work/*.cs",
                                                               "web/src/text/zh-CN.json", "src/Shell/Texts.resx")
                     for f in APP.glob(kind) if "dev" not in f.parts and not f.name.startswith("Fake"))
    code += (APP.parent/"experiments/host/executor.py").read_text("utf8")   # the popups about messages

    def test_the_index_names_every_file(self):
        self.assertEqual({*re.findall(r"^\| (\S+\.md) \|", self.texts["SKILL.md"], re.M), "SKILL.md"}, {*self.texts})
        for name, text in self.texts.items():
            self.assertLess(len(text), 2000, name)   # read whole, each time
            if name != "SKILL.md":
                self.assertNotIn(".md", text, name)   # one step from the index, no further

    def test_names_are_those_on_the_screen(self):
        # What the user may say, and how they may call us.
        said = {"你", "这个软件", "助手", "帮我点", "清掉", "以后不许点发送", "删整行前先问我", "点 Installieren 之前先问我", "刚才改的不要了", "可以", "周报", "把刚才的步骤记成‘周报’",
                "教我怎么……，我自己点", "记住……", "现在的快捷键", "状态条最左边的麦克风"}
        for name, text in self.texts.items():
            for quoted in {q for row in text.splitlines() for q in re.findall("“(.*?)”", row)} - said:
                for part in quoted.split(" → "):
                    self.assertTrue(part.replace("有几条", "条") in self.code, (name, part))
        pages = re.findall(r"^\| (\S.*?) \| ", self.texts["settings.md"], re.M)
        self.assertGreater(len(pages), 7)
        for word in [*pages[1:], *re.findall(r"^\| (\S.*?) \| ", self.texts["pauses.md"], re.M)[1:]]:
            if word != "---":
                self.assertTrue(word.replace("某软件", "") in self.code, word)


class PythonsTest(Case):
    def python(self, name, version, dll=None, lib=True):
        folder = self.dir/name
        self.put(f"{name}/python.exe")
        self.put(f"{name}/python3.dll")
        if version:
            self.put(f"{name}/include/patchlevel.h", f'#define PY_VERSION              "{version}"\n#define PY_VERSION_HEX 1\n')
        self.put(f"{name}/python{dll or ''.join(version.split('.')[:2])}.dll")
        if lib:
            self.put(f"{name}/Lib/venv/__init__.py")
            self.put(f"{name}/Lib/ensurepip/__init__.py")
        return str(folder/"python.exe")

    def find(self, registry=(), path=(), conda=()):
        with mock.patch.multiple(P, _registry=lambda: registry, _path=lambda: path, _conda=lambda: conda):
            return [(p["path"], p["version"], p["source"]) for p in P.find()]

    def test_newest_first(self):
        a, b, c, d = self.python("a", "3.9.13"), self.python("b", "3.12.4"), self.python("c", "3.15.0a2"), self.python("d", None, "310")
        self.assertEqual(self.find([a, c], [b, a.upper()], [b, d]), [(b, "3.12.4", "PATH"), (d, "3.10", "conda"), (a, "3.9.13", "registry"), (c, "3.15.0a2", "registry")])

    def test_what_does_not_count(self):
        store = self.python("Microsoft/WindowsApps", "3.13.1")
        old, bare, free = self.python("old", "3.8.10"), self.python("bare", "3.12.1", lib=False), self.python("free", "3.14.0", "314t")
        self.assertEqual(self.find([old, bare, free], [store, str(self.dir/"none/python.exe"), r"\\server\share\python.exe"]), [])

    def test_places(self):
        base = self.python("base", "3.12.4")
        self.put("env/pyvenv.cfg", f"home = {self.dir/'base'}\nversion = 3.12.4\n")
        self.put("env/Scripts/python.exe")
        self.put(".conda/environments.txt", f"{self.dir/'conda'}\n{self.dir/'conda/envs/work'}\n\n")
        path = os.pathsep.join([f'"{self.dir/"env/Scripts"}"', "", ".", r"\\server\share", str(self.dir/"plain")+"\\"])
        with mock.patch.dict(os.environ, dict(USERPROFILE=str(self.dir), PATH=path), clear=True):
            self.assertEqual(list(P._path()), [base, str(self.dir/"plain/python.exe")])
            self.assertEqual(list(P._conda()), [str(self.dir/x/"python.exe") for x in ("conda", "miniconda3", "anaconda3", "miniforge3")])

    def test_describe(self):
        base, env = self.python("it's", "3.12.4"), self.dir/"home/python"
        exe = str(env/"Scripts/python.exe").replace("'", "''")
        found = [dict(path=base, version="3.12.4", source="PATH")]
        with mock.patch.object(P, "find", lambda: found):
            text = P.describe(env)
            self.assertIn("还没建", text)
            make = re.search(r"`(& .* -m venv .*?)`", text)[1]
            self.assertIn("it''s", make)
            self.put("home/python/Scripts/python.exe")
            self.put("home/python/pyvenv.cfg", f"home = {self.dir/'gone'}\n")
            for d in ("pip-25.0.dist-info", "python_docx-1.2.0.dist-info"):
                (env/"Lib/site-packages"/d).mkdir(parents=True)
            self.assertIn("还没建", P.describe(env), "what it was made from is gone")
            self.put("home/python/pyvenv.cfg", f"home = {os.path.dirname(base)}\n")
            text = P.describe(env)
            self.assertIn("已装的库：python-docx 1.2.0\n", text)
            install = re.search(r"`(& .* -m pip .*?)`", text)[1]
            short = re.search(r"^& .* -c @'\n.*?\n'@$", text, re.S | re.M)[0]
            found.clear()
            self.assertIn("没有找到", P.describe(self.dir/"other"))
            winget = re.search(r"`(winget .*?)`", P.describe(self.dir/"other"))[1]
        parser = C.Parser()
        self.addCleanup(parser.close)
        look = lambda text: C.look(parser, text, str(self.dir), lambda p: True, [str(self.dir/".SightPilot")])   # noqa: E731
        for text, danger in ((make, "install"), (install, "install"), (winget, "install"), (short, None), (f"& '{exe}' -X utf8 '{self.dir}\\.SightPilot\\skills\\x\\a.py' '{self.dir}\\b.docx'", None)):
            self.assertEqual((look(text).danger, look(text).error), (danger, ""), text)

    def test_short_code_runs_as_told(self):
        # With the Python at hand in place of the environment's.
        with mock.patch.object(P, "find", lambda: [dict(path=sys.executable, version="3.12.4", source="PATH")]):
            text = P.describe(self.dir/"python")
        code = re.search(r"^& .* -c @'\n.*?\n'@$", text, re.S | re.M)[0].replace(str(self.dir/"python/Scripts/python.exe"), sys.executable)
        env = {k: v for k, v in os.environ.items() if k != "PYTHONUTF8"}
        out = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + code], env=env, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(out.stdout.decode("utf8").strip(), "你好")

    def test_this_computer(self):
        for p in P.find():
            self.assertTrue(os.path.isfile(p["path"]) and re.match(r"3\.\d+", p["version"]) and "WindowsApps" not in p["path"], p)


if __name__ == "__main__":
    unittest.main()
