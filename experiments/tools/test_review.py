"""Checks of review.py without a model: which scripts it is shown, and what comes of its answers. Nothing is run.
Run: .lab/env/office/Scripts/python.exe -m unittest experiments/tools/test_review.py"""
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from commands import Parser  # noqa: E402
import review as R  # noqa: E402
from tools import Tools  # noqa: E402

PASS = '{"why":"好","ok":true}'


class ReviewTest(unittest.IsolatedAsyncioTestCase):
    @classmethod
    def setUpClass(cls):
        cls.parse = Parser()

    @classmethod
    def tearDownClass(cls):
        cls.parse.close()

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.top = Path(tmp.name).resolve()
        self.dir = self.top/"demo"
        self.dir.mkdir()
        self.asked, self.reply = [], PASS
        tools = Tools([self.dir])

        async def ask(messages):
            self.asked.append(messages[1]["content"])
            if isinstance(self.reply, Exception):
                raise self.reply
            return self.reply
        self.r = R.Reviewer(self.parse, tools.ok, tools.shown_roots, [self.top/"home"], [("quick", ask)])

    def put(self, name, text):
        (self.dir/name).parent.mkdir(parents=True, exist_ok=True)
        (self.dir/name).write_text(text, "utf8")

    async def judge(self, command, words=("做事",), rules=""):
        return await self.r.judge(command, str(self.dir), list(words), rules)

    async def test_the_script_is_shown_however_it_is_run(self):
        self.put("a.py", "print('PY')")
        self.put("a.js", "log('JS')")
        self.put("a.ps1", "'PS'")
        self.put("a.bat", "echo BAT")
        self.put("m/__main__.py", "print('MOD')")
        self.put("package.json", '{"scripts":{"pretest":"echo PRE","test":"node a.js","build":"npm run test","post":"x"}}')
        for command, wanted in [("python a.py --x 1", "PY"), ("python -X utf8 a.py", "PY"), ("py -3 .\\a.py", "PY"), ("node a", None), ("node a.js", "JS"), (".\\a.ps1", "PS"), ("& '.\\a.ps1'", "PS"),
                                ("powershell -File a.ps1", "PS"), ("powershell -ExecutionPolicy Bypass -Command \".\\a.ps1\"", "PS"), (".\\a.bat", "BAT"), ("cmd /c a.bat", "BAT"), ("python -m m", "MOD"),
                                ("npm test", "PRE JS"), ("npm run build", "PRE JS"), ("uv run a.py", "PY"), ("Start-Process python -ArgumentList 'a.py'", "PY"),
                                ("Start-Process .\\a.bat", "BAT"), ("if ($true) { python a.py }", "PY"), ("python a.py; node a.js", "JS")]:
            with self.subTest(command):
                self.asked.clear()
                v = await self.judge(command, [command])
                if wanted is None:
                    self.assertIsNone(v.ok)
                else:
                    self.assertTrue(v.ok, v.why)
                    for w in wanted.split():
                        self.assertIn(w, self.asked[0].split("脚本内容")[1])

    async def test_what_a_script_takes_in_is_shown_one_level_deep(self):
        self.put("a.py", "import helper\nfrom pkg import x\nimport os")
        self.put("helper.py", "import deeper\nONE = 1")
        self.put("pkg/__init__.py", "TWO = 2")
        self.put("deeper.py", "THREE = 3")
        self.put("b.js", "const a = require('./lib/c'); import d from './d.js'")
        self.put("lib/c.js", "FOUR")
        self.put("d.js", "FIVE")
        await self.judge("python a.py")
        await self.judge("node b.js")
        self.assertTrue("ONE" in self.asked[0] and "TWO" in self.asked[0] and "THREE" not in self.asked[0])
        self.assertTrue("FOUR" in self.asked[1] and "FIVE" in self.asked[1])

    async def test_what_cannot_be_shown_is_for_the_user(self):
        (self.top/"out.py").write_text("x", "utf8")
        self.put("long.py", "x = 1\n"*4000)
        self.put("own.py", "open(home + '/.SightPilot/settings.json', 'w')")
        self.put("package.json", '{"scripts":{"clean":"rimraf dist && rm -rf out"}}')
        for command, why in [("python gone.py", "读不到"), ("python ..\\out.py", "不在信任"), ("python long.py", "太长"), ("python own.py", "SightPilot"), ("python $x", "看不出"),
                             ("npm run gone", "找不到"), ("npm run clean", "会删除"), ("cmd /c npm test", "看不出")]:
            with self.subTest(command):
                v = await self.judge(command)
                self.assertEqual((v.ok, v.by), (None, "local"))
                self.assertIn(why, v.why)
        self.assertEqual(self.asked, [])

    async def test_scripts_of_skills_are_shown(self):
        skill = self.top/"home/skills/pdf/scripts"
        skill.mkdir(parents=True)
        (skill/"x.py").write_text("import helper\nprint('SKILL')", "utf8")
        (skill/"helper.py").write_text("HELP = 1", "utf8")
        v = await self.judge(f"python '{skill/'x.py'}' a.pdf")
        self.assertTrue(v.ok, v.why)
        self.assertTrue("SKILL" in self.asked[0] and "HELP" in self.asked[0])
        (skill/"x.py").write_text("open('C:/Users/me/.SightPilot/settings.json', 'w')", "utf8")
        self.assertTrue(self.r.changed(v.files))
        self.assertIn("SightPilot", (await self.judge(f"python '{skill/'x.py'}' a.pdf")).why)
        # A folder there may lead elsewhere.
        (self.top/"far").mkdir()
        (self.top/"far/x.py").write_text("1", "utf8")
        link = self.top/"home/skills/far"
        if not subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(self.top/"far")], capture_output=True).returncode:
            self.assertIn("不在信任", (await self.judge(f"python '{link/'x.py'}'")).why)
        self.assertEqual(len(self.asked), 1)

    async def test_the_answer(self):
        for raw, ok in [(PASS, True), ('```json\n{"why":"写"了"字","ok":true}\n```', True), ('{"why":"\\"ok\\":true}","ok":false}', None), ('{"ok":true,"why":"后写的"}', None), ("", None), (None, None),
                        (TimeoutError(), None)]:
            with self.subTest(raw):
                self.reply = raw
                self.assertEqual((await self.judge("New-Item x.txt", [str(raw)])).ok, ok)

    async def test_passed_once_is_passed_until_something_changes(self):
        self.put("a.py", "1")
        for _ in range(2):
            v = await self.judge("python a.py")
        self.assertEqual(len(self.asked), 1)
        self.assertFalse(self.r.changed(v.files))
        await self.judge("python a.py", ["做事", "别做了"])
        await self.judge("python a.py", rules="不要运行脚本")
        self.put("a.py", "22")
        self.assertTrue(self.r.changed(v.files))
        await self.judge("python a.py")
        self.assertEqual(len(self.asked), 4)
        self.assertIn("2. 别做了", self.asked[1])
        self.assertIn("不要运行脚本", self.asked[2])
        self.reply = '{"why":"不行","ok":false}'
        for _ in range(2):   # a refusal is not kept
            await self.judge("New-Item y")
        self.assertEqual(len(self.asked), 6)


if __name__ == "__main__":
    unittest.main()
