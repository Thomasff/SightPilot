"""Offline checks for tools.py in a temp folder. Run: .lab/env/office/Scripts/python.exe -m unittest experiments/tools/test_tools.py"""
import os
import subprocess
import sys
import tempfile
import threading
import time
from pathlib import Path
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import tools  # noqa: E402
from tools import Tools  # noqa: E402


class ToolsTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        base = Path(self.tmp.name)
        self.root, self.out = base / "trusted", base / "outside"
        self.root.mkdir()
        self.out.mkdir()
        (self.root / "rules").mkdir()
        self.asked = []
        self.t = Tools([self.root], protected=[self.root / "rules"],
                       confirm=lambda c, d: self.asked.append(c) or True, timeout_s=3)

    def tearDown(self):
        self.tmp.cleanup()

    def f(self, name, data=b""):
        p = self.root / name
        p.write_bytes(data)
        return str(p)

    def test_read_numbers_lines_and_pages(self):
        p = self.f("a.txt", b"one\r\ntwo\r\nthree\r\n")
        self.assertEqual(self.t.read(p), "1| one\n2| two\n3| three")
        self.assertEqual(self.t.read(p, 2, 2), "2| two\n…（共 3 行，显示到第 2 行，用 start 继续读）")

    def test_edit_needs_a_read_and_a_unique_match(self):
        p = self.f("c.json", b'{\r\n  "port": 8080,\r\n  "alt": 8080\r\n}\r\n')
        with self.assertRaisesRegex(ValueError, "先用 read"):
            self.t.edit(p, '"port": 8080', '"port": 9000')
        self.t.read(p)
        with self.assertRaisesRegex(ValueError, "出现 2 次"):
            self.t.edit(p, "8080", "9000")
        with self.assertRaisesRegex(ValueError, "没有这段原文"):
            self.t.edit(p, '"port": 7000', "x")
        self.t.edit(p, '"port": 8080', '"port": 9000')
        self.assertEqual(Path(p).read_bytes(), b'{\r\n  "port": 9000,\r\n  "alt": 8080\r\n}\r\n')
        self.t.edit(p, '"alt": 8080', '"alt": 1')    # the tool's own write keeps the file usable

    def test_encoding_and_bom_are_kept(self):
        p = self.f("b.txt", "\ufeff中文\n".encode("utf-8"))
        self.t.read(p)
        self.t.edit(p, "中文", "汉字")
        self.assertEqual(Path(p).read_bytes(), "\ufeff汉字\n".encode("utf-8"))

    def test_names_keep_their_case(self):
        self.t.write(str(self.root / "NewDir" / "Sub" / "README.md"), "a")
        self.assertEqual([p.name for p in self.root.rglob("*") if p.name != "rules"], ["NewDir", "Sub", "README.md"])
        other = str(self.root / "newdir" / "SUB" / "readme.MD")   # the same file, written otherwise
        self.t.edit(other, "a", "b")
        self.t.write(other, "c")
        self.t.write(str(self.root / "newdir" / "Two.txt"), "x")
        self.assertEqual(sorted(p.name for p in self.root.rglob("*") if p.is_file()), ["README.md", "Two.txt"])
        self.assertTrue(self.t.run("(Get-Location).Path", str(self.root / "newdir")).endswith("\\NewDir"))
        for bad in (".GIT/config", "Rules/New.json"):
            with self.assertRaisesRegex(ValueError, "已拦截"):
                self.t.write(str(self.root / bad), "x")

    def test_a_save_that_fails_leaves_the_file_alone(self):
        data = "中文\r\n".encode("gbk")
        p = self.f("Name.TXT", data)
        with mock.patch.object(tools, "_ansi", lambda: "cp936"):    # also where Windows is not Chinese
            self.t.read(p)
            for do in (lambda: self.t.edit(p, "中文", "好😀"), lambda: self.t.write(p, "😀☃😀")):
                with self.assertRaisesRegex(ValueError, "GBK 编码，写不了“😀"):
                    do()
                self.assertEqual(Path(p).read_bytes(), data)
            self.t.edit(p, "中文", "汉字")   # and it may be tried again at once
        self.assertEqual(Path(p).read_bytes(), "汉字\r\n".encode("gbk"))
        with self.assertRaisesRegex(ValueError, "无效字符"):
            self.t.write(str(self.root / "new.txt"), "a\ud800")
        self.assertEqual(sorted(os.listdir(self.root)), ["Name.TXT", "rules"])   # nothing left over, and the name as it was

    def test_a_file_that_cannot_be_replaced_stays(self):
        p = self.f("busy.txt", b"a\n")
        self.t.read(p)
        with open(p, "rb"):   # as an editor that lets nobody else change it
            with self.assertRaises(OSError):
                self.t.edit(p, "a", "b")
        os.chmod(p, 0o444)
        self.t.read(p)
        with self.assertRaises(OSError):
            self.t.edit(p, "a", "b")
        os.chmod(p, 0o666)
        self.assertEqual(Path(p).read_bytes(), b"a\n")
        self.assertEqual(sorted(os.listdir(self.root)), ["busy.txt", "rules"])

    def test_saving_keeps_the_attributes(self):
        p = self.f("h.txt", b"a\n")
        subprocess.run(["attrib", "+h", p], check=True)
        self.t.read(p)
        self.t.edit(p, "a", "b")
        self.assertEqual((Path(p).read_bytes(), os.stat(p).st_file_attributes & 2), (b"b\n", 2))

    def test_change_after_read_is_refused(self):
        p = self.f("d.txt", b"a\n")
        self.t.read(p)
        time.sleep(0.02)
        Path(p).write_bytes(b"a\nb\n")
        with self.assertRaisesRegex(ValueError, "被改动过"):
            self.t.edit(p, "a", "x", all=True)
        # What is to be replaced is still there word for word and only once.
        self.assertIn("还有别的改动", self.t.edit(p, "a", "x"))
        self.assertEqual(Path(p).read_bytes(), b"x\nb\n")
        with self.assertRaisesRegex(ValueError, "完整读"):   # but the rest was never seen
            self.t.write(p, "new")
        self.t.read(p)
        self.t.write(p, "a\nb\n")
        time.sleep(0.02)
        Path(p).write_bytes(b"a\nc\n")
        with self.assertRaisesRegex(ValueError, "被改动过"):
            self.t.write(p, "new")
        self.assertEqual(Path(p).read_bytes(), b"a\nc\n")

    def test_overwrite_needs_a_whole_read(self):
        p = self.f("e.txt", b"1\n2\n3\n")
        self.t.read(p, 1, 1)
        with self.assertRaisesRegex(ValueError, "完整读"):
            self.t.write(p, "new\n")
        self.t.read(p)
        self.t.write(p, "new\n")
        self.assertEqual(Path(p).read_bytes(), b"new\n")
        self.t.write(str(self.root / "fresh.txt"), "x")     # new files need no read
        self.t.write(str(self.root / "new" / "deep" / "f.txt"), "x")
        self.assertTrue((self.root / "new" / "deep" / "f.txt").exists())

    def test_paths_outside_the_roots_are_refused(self):
        (self.out / "s.txt").write_text("secret")
        for bad in [str(self.out / "s.txt"), str(self.root / ".." / "outside" / "s.txt"),
                    r"\\server\share\a.txt", str(self.root / "a.txt:stream")]:
            with self.assertRaises(ValueError, msg=bad):
                self.t.read(bad)

    def test_junction_out_of_the_root_is_refused(self):
        link = self.root / "link"
        r = subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(self.out)], capture_output=True)
        if r.returncode:
            self.skipTest("cannot make a junction here")
        (self.out / "s.txt").write_text("secret")
        with self.assertRaisesRegex(ValueError, "不在允许的目录"):
            self.t.read(str(link / "s.txt"))
        self.assertNotIn("s.txt", self.t.list(str(self.root / "**" / "*.txt")))

    def test_protected_files_are_read_only(self):
        p = self.f(os.path.join("rules", "r.json"), b"{}")
        self.t.read(p)
        with self.assertRaisesRegex(ValueError, "受保护"):
            self.t.write(p, "[]")

    def test_list(self):
        self.f("a.txt")
        (self.root / "sub").mkdir()
        self.f(os.path.join("sub", "b.txt"))
        rows = self.t.list(str(self.root)).split("\n")
        self.assertIn(str(self.root / "sub") + "\\", rows)
        self.assertEqual(len(self.t.list(str(self.root / "**" / "*.txt")).split("\n")), 2)

    def test_run_asks_and_stays_in_roots(self):
        self.assertEqual(self.t.run("Write-Output 你好", str(self.root)), "退出码 0\n你好")
        self.assertEqual(self.asked, ["Write-Output 你好"])
        with self.assertRaisesRegex(ValueError, "不在允许的目录"):
            self.t.run("dir", str(self.out))
        with self.assertRaisesRegex(ValueError, "网络路径"):
            self.t.run(r"dir \\server\share", str(self.root))
        no = Tools([self.root], confirm=lambda c, d: False)
        with self.assertRaisesRegex(ValueError, "没有同意"):
            no.run("dir", str(self.root))

    def test_run_timeout_ends_the_tree(self):
        t0 = time.monotonic()
        out = self.t.run("Start-Sleep 30", str(self.root))
        self.assertTrue(out.startswith("超过 3 秒"))
        self.assertLess(time.monotonic() - t0, 15)

    # --- what a file is written in ---

    def test_line_ends_that_were_not_touched_stay(self):
        p = self.f("mix.txt", b"a\r\nb\nc\r\nd\ne\n")
        self.t.read(p)
        self.t.edit(p, "c", "C")
        self.assertEqual(Path(p).read_bytes(), b"a\r\nb\nC\r\nd\ne\n")
        self.t.edit(p, "b\nC\nd", "b\nnew\nC\nD")
        self.assertEqual(Path(p).read_bytes(), b"a\r\nb\nnew\nC\r\nD\ne\n")
        self.t.write(p, "0\na\nb\nC\ne\nf\n")
        self.assertEqual(Path(p).read_bytes(), b"0\na\r\nb\nC\r\ne\nf\n")   # a new line is like most of them
        q = self.f("many.txt", b"x 1\r\nx 2\nx 3\r\n")
        self.t.read(q)
        self.assertIn("3 处", self.t.edit(q, "x", "y", all=True))
        self.assertEqual(Path(q).read_bytes(), b"y 1\r\ny 2\ny 3\r\n")
        self.t.edit(q, "\ny", "", all=True)
        self.assertEqual(Path(q).read_bytes(), b"y 1 2 3\r\n")

    def test_line_ends_of_a_large_mixed_file(self):
        rows = [b"line %d" % i + (b"\r\n" if i % 3 else b"\n") for i in range(6000)]
        p = self.f("big.txt", b"".join(rows))
        self.t.read_chars = 10**7
        text = "\n".join(r.split("| ", 1)[1] for r in self.t.read(p).split("\n")) + "\n"
        t = time.monotonic()
        self.t.write(p, text.replace("line 3000\n", "other\n").replace("line 10\n", ""))
        self.assertLess(time.monotonic()-t, 5)
        rows[3000] = b"other\r\n"     # like the line before
        del rows[10]
        self.assertEqual(Path(p).read_bytes(), b"".join(rows))

    def test_utf16_both_ways_round(self):
        for enc, bom in (("utf-16-be", b"\xfe\xff"), ("utf-16-le", b"\xff\xfe")):
            p = self.f(enc, bom + "中文\r\n二\n".encode(enc))
            self.assertEqual(self.t.read(p), "1| 中文\n2| 二")
            self.t.edit(p, "中文", "汉字")
            self.assertEqual(Path(p).read_bytes(), bom + "汉字\r\n二\n".encode(enc))

    @unittest.skipUnless(tools.ctypes.windll.kernel32.GetACP() == 936, "Windows is not Chinese")
    def test_gbk_whatever_python_was_told(self):
        code = """import sys; sys.path.insert(0, sys.argv[1])
from tools import Tools
t = Tools([sys.argv[2]]); p = sys.argv[2] + "/g.txt"
assert t.read(p) == "1| 中文"; t.edit(p, "中文", "汉字"); assert "汉字" in t.search(sys.argv[2], "汉"); print(sys.flags.utf8_mode)"""
        for on in "01":
            p = self.f("g.txt", "中文\r\n".encode("gbk"))
            r = subprocess.run([sys.executable, "-c", code, str(Path(tools.__file__).parent), str(self.root)], capture_output=True, env={**os.environ, "PYTHONUTF8": on})
            self.assertEqual((r.stdout.strip(), r.stderr), (on.encode(), b""))
            self.assertEqual(Path(p).read_bytes(), "汉字\r\n".encode("gbk"))

    def test_what_is_not_text(self):
        for name, data, said in (("a.docx", b"PK\0\1", "SKILL.md"), ("b.pdf", b"%PDF\0", "SKILL.md"), ("c.bin", b"\0\1", "不是文本"), ("d.txt", b"\xff\x00\x81", "不是文本"),
                                 ("e.txt", b"abc\xff\xff\xff", "不是文本"), ("f.txt", b"\xff\xfea", "不是文本")):
            with self.assertRaisesRegex(ValueError, said):
                self.t.read(self.f(name, data))
        got = self.t.read(self.f("Pic.PNG", b"\x89PNG"))
        self.assertIsInstance(got, tools.Picture)
        self.assertEqual(got.path, os.path.realpath(self.root/"Pic.PNG"))
        self.assertIn("图片", str(got))

    # --- limits ---

    def test_a_very_long_line(self):
        p = self.f("min.js", b"first\n" + b"x"*400000 + b"needle" + b"y"*1000 + b"\nlast\n")
        self.t.read_chars = 1000
        self.assertIn("显示到第 1 行", self.t.read(p))
        got = self.t.read(p, 2)
        self.assertLess(len(got), 1200)
        self.assertIn("共 401006 字", got)
        self.assertEqual(self.t.read(p, 3), "3| last")
        with self.assertRaisesRegex(ValueError, "完整读"):
            self.t.write(p, "x")
        got = self.t.search(p, "NEEDLE")
        self.assertIn("needle", got)
        self.assertLess(len(got), 600)
        self.assertLess(len(self.t.edit(p, "needle", "thread")), 1500)

    def test_reading_page_by_page_counts_as_whole(self):
        p = self.f("a.txt", b"".join(b"line %d\n" % i for i in range(1, 101)))
        self.t.read_chars = 500
        self.t.read(p, 60)
        self.t.read(p)
        with self.assertRaisesRegex(ValueError, "完整读"):
            self.t.write(p, "x")
        n = 1
        while m := tools.re.search(r"显示到第 (\d+) 行", self.t.read(p, n)):
            n = int(m[1])+1
        self.t.write(p, "x")
        with self.assertRaisesRegex(ValueError, "没有第 9 行"):
            self.t.read(p, 9)

    def test_an_edit_does_not_count_as_reading_the_rest(self):
        p = self.f("a.txt", b"1\n2\n3\n")
        self.t.read(p, 1, 1)
        self.t.edit(p, "1", "one")
        with self.assertRaisesRegex(ValueError, "完整读"):
            self.t.write(p, "x")

    def test_list_is_limited(self):
        for i in range(250):
            self.f(f"{i:03} {'n'*40}.txt")
        self.assertIn("共 251 项，只显示前 200 项", self.t.list(str(self.root)))
        self.t.read_chars = 2000
        for path in (self.root, self.root/"**"/"*.txt"):
            self.assertLess(len(self.t.list(str(path))), 2100)

    def test_brackets_in_names(self):
        (self.root/"[2024] 报告").mkdir()
        self.f("[2024] 报告/a[1].txt", b"x")
        self.assertIn("a[1].txt", self.t.list(str(self.root/"[2024] 报告")))
        self.assertIn("a[1].txt", self.t.list(str(self.root/"[2024] 报告"/"a[1]*")))
        self.assertIn("a[1].txt", self.t.list(str(self.root/"[*"/"*.txt")))

    # --- edit ---

    def test_edit_shows_what_it_did(self):
        p = self.f("a.txt", b"".join(b"line %d\n" % i for i in range(1, 21)))
        self.t.read(p)
        self.assertEqual(self.t.edit(p, "line 10", "ten\nmore"), "已修改，现在是：\n7| line 7\n8| line 8\n9| line 9\n10| ten\n11| more\n12| line 11\n13| line 12\n14| line 13")
        with self.assertRaises(ValueError) as c:
            self.t.edit(p, "line 14\nline  15\nline 16", "x")
        self.assertIn("15| line 14\n16| line 15\n17| line 16", str(c.exception))
        with self.assertRaisesRegex(ValueError, "一样"):
            self.t.edit(p, "ten", "ten")

    # --- search ---

    def test_search(self):
        for d in ("sub", ".git", "node_modules", ".hidden"):
            (self.root/d).mkdir()
            self.f(d+"/a.txt", b"one\nTwo Port=1\n")
        self.f("b.md", b"port\n")
        self.f("c.bin", b"port\0")
        self.f("d.txt", "端口 port".encode("utf-16"))
        got = self.t.search(str(self.root), "port")
        real = os.path.realpath(self.root)
        self.assertEqual(got.split("\n"), [real+"\\b.md", "1| port", real+"\\d.txt", "1| 端口 port", real+"\\.hidden\\a.txt", "2| Two Port=1", real+"\\sub\\a.txt", "2| Two Port=1"])
        self.assertEqual(self.t.search(str(self.root/"**"/"*.txt"), r"port=\d$", True).split("\n"), [real+"\\sub\\a.txt", "2| Two Port=1"])
        self.assertEqual(self.t.search(str(self.root/"b.md"), "p.rt"), "（没有找到）")
        for bad in (("", False), ("a\nb", False), ("(", True)):
            with self.assertRaises(ValueError):
                self.t.search(str(self.root), *bad)
        self.f("many.txt", b"zz\n"*500)
        self.assertIn("只显示前 100 处", self.t.search(str(self.root), "zz"))
        self.t.read_chars = 300
        self.assertLess(len(self.t.search(str(self.root), "zz")), 500)
        with mock.patch.object(tools, "SEARCH_S", -1):
            self.assertIn("没找完", self.t.search(str(self.root), "zz"))

    def test_search_tells_of_documents_it_cannot_read(self):
        """Else “not found” reads as if they had been looked into."""
        for name in ("合同.docx", "报价.XLSX", "~$合同.docx", "图.bin"):
            self.f(name, b"PK\0\1")
        self.f("旧表.xls", "违约金 5%\n".encode())   # text in truth, as some programs export it: that is searched
        said = "（有 2 个 Word、Excel、PPT 或 PDF 文件没有找，search 看不到里面的内容）"
        self.assertEqual(self.t.search(str(self.root), "没有的字"), "（没有找到）\n" + said)
        for regex in (False, True):
            got = self.t.search(str(self.root), "违约金", regex).split("\n")
            self.assertEqual((got[1:], len(got)), (["1| 违约金 5%", said], 3))
        self.assertNotIn("PDF", self.t.search(str(self.root/"旧表.xls"), "违约金"))

    def test_a_regex_that_takes_forever(self):
        self.f("a.txt", b"a"*40 + b"!\n")
        self.f("b.txt", "中文 abc\n".encode("gbk"))
        ticks, over, started = [], threading.Event(), []

        def tick():     # everything else goes on meanwhile
            while not over.wait(0.02):
                ticks.append(time.monotonic())
        real = subprocess.Popen

        def popen(*a, **k):
            started.append(real(*a, **k))
            return started[-1]
        th = threading.Thread(target=tick)
        th.start()
        t = time.monotonic()
        try:
            with mock.patch.object(tools, "SEARCH_S", 1.5), mock.patch.object(subprocess, "Popen", popen), self.assertRaisesRegex(ValueError, "正则太慢"):
                self.t.search(str(self.root), "(a+)+$", True)
        finally:
            over.set()
            th.join()
        self.assertLess(time.monotonic()-t, 3)
        self.assertLess(max(b-a for a, b in zip(ticks, ticks[1:])), 0.5)
        self.assertEqual(len(started), 1)
        self.assertIsNotNone(started[0].poll())
        with mock.patch.object(tools, "_ansi", lambda: "cp936"):
            self.assertNotIn("没有找到", self.t.search(str(self.root), r"^a+!$", True))      # the next one is fine
        if tools._ansi() == "cp936":
            self.assertIn("1| 中文 abc", self.t.search(str(self.root), r"文\s\w{3}$", True))

    def test_a_regex_left_alone_ends_by_itself(self):
        p = self.f("a.txt", b"a"*40 + b"!\n")
        proc = subprocess.Popen([sys.executable, "-I", "-X", "utf8", tools.__file__], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
        proc.stdin.write(tools.json.dumps([[p], "(a+)+$", 1000, 0.2]).encode())
        proc.stdin.close()
        self.assertEqual((proc.wait(10), proc.stdout.read()), (1, b""))
        proc.stdout.close()

    # --- places ---

    def test_search_and_list_stay_inside(self):
        (self.out/"s.txt").write_text("secret")
        link = self.root/"link"
        if subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(self.out)], capture_output=True).returncode:
            self.skipTest("cannot make a junction here")
        for do in (lambda p: self.t.search(p, "secret"), self.t.list):
            for p in (link, link/"*.txt", self.root/".."/"outside", self.out, self.root/".."/"*"/"*.txt"):
                with self.assertRaisesRegex(ValueError, "不在允许的目录"):
                    do(str(p))
        self.assertEqual(self.t.search(str(self.root), "secret"), "（没有找到）")
        self.assertEqual(self.t.list(str(self.root/"*"/"s.txt")), "（没有匹配项）")
        self.assertNotIn("link", self.t.list(str(self.root)))

    def test_spellings_of_a_place(self):
        t = Tools([self.root], ask=lambda *a: self.fail("asked"))
        for bad in ("\\\\server\\share\\a", "//server/share/a", "\\/server/share/a", "/\\server\\share\\a", "\\\\?\\C:\\a", "\\??\\C:\\a", str(self.root/"NUL"), str(self.root/"a.txt:s"), "", None):
            for do in (t.read, t.list, lambda p: t.write(p, "x"), lambda p: t.search(p, "x"), lambda p: t.before([p]), t.restore):
                with self.assertRaises(ValueError, msg=bad):
                    do(bad)
        (self.root/".git").mkdir()
        for bad in (".git/config", ".GIT./config", ".git /config", "a/../.git/config"):
            with self.assertRaisesRegex(ValueError, "已拦截"):
                t.write(f"{self.root}/{bad}", "x")
        self.assertEqual(os.listdir(self.root/".git"), [])
        old = os.getcwd()
        try:    # C:name is taken from the current folder of that drive
            os.chdir(self.out)
            (self.out/"s.txt").write_text("secret")
            drive = os.path.splitdrive(self.out)[0]
            for do in (self.t.read, self.t.list):
                with self.assertRaisesRegex(ValueError, "不在允许的目录"):
                    do(drive + "s.txt")
            with self.assertRaisesRegex(ValueError, "不在允许的目录"):
                self.t.list(drive + "*.txt")
            os.chdir(self.root)
            for pattern in (drive + "\\*.txt", "\\*.txt", drive + "\\**\\*.txt"):     # not the current folder but the whole drive
                with self.assertRaisesRegex(ValueError, "不在允许的目录"):
                    self.t.list(pattern)
        finally:
            os.chdir(old)

    def test_short_names(self):
        deep = self.root/"a long folder name"
        deep.mkdir()
        (deep/"file.txt").write_text("x")
        buf = tools.ctypes.create_unicode_buffer(300)
        tools.ctypes.windll.kernel32.GetShortPathNameW(str(deep), buf, 300)
        if "~" not in Path(buf.value).name:
            self.skipTest("no short names on this drive")
        t = Tools([self.root], protected=[deep], closed=[])
        with self.assertRaisesRegex(ValueError, "已拦截"):
            t.write(str(self.root/Path(buf.value).name/"file.txt"), "y")
        t = Tools([self.root], closed=[deep])
        with self.assertRaisesRegex(ValueError, "已拦截"):
            t.read(str(self.root/Path(buf.value).name/"file.txt"))

    def asking(self, *answers, **more):
        """Tools that ask, and what they asked."""
        asked, answers, trusted = [], list(answers), []

        def ask(kind, title, about, detail=None, also=None):
            asked.append((kind, title, about, detail, also))
            return answers.pop(0)
        return Tools([self.root], ask=ask, granted=tools.Granted(trusted.append), **more), asked, trusted

    def test_a_file_the_user_allows(self):
        a, b = self.out/"a.txt", self.out/"b.txt"
        a.write_text("a")
        b.write_text("b")
        t, asked, trusted = self.asking(False, True, False)
        with self.assertRaisesRegex(ValueError, "^已拦截.*用户没有同意"):
            t.read(str(a))
        self.assertEqual(t.read(str(a)), "1| a")
        t.edit(str(a), "a", "c")    # to change it too
        self.assertTrue(t.ok(str(a)))
        self.assertFalse(t.ok(str(b)))
        with self.assertRaisesRegex(ValueError, "用户没有同意"):
            t.read(str(b))
        self.assertEqual([x[0] for x in asked], ["trust"]*3)
        self.assertEqual((asked[0][2], asked[0][4]), (os.path.realpath(a), "信任整个文件夹"))
        self.assertEqual(trusted, [])
        other = Tools([self.root], granted=t.granted)    # a sub-agent
        self.assertEqual(other.read(str(a)), "1| c")
        with self.assertRaisesRegex(ValueError, "不在允许的目录"):
            other.list(str(self.out))

    def test_a_folder_the_user_allows(self):
        (self.out/"sub").mkdir()
        (self.out/"sub"/"a.txt").write_text("a")
        (self.out/"b.txt").write_text("b")
        t, asked, trusted = self.asking("also")
        t.read(str(self.out/"sub"/"a.txt"))
        self.assertEqual(trusted, [os.path.realpath(self.out/"sub")])
        t.write(str(self.out/"sub"/"new.txt"), "x")
        self.assertEqual(len(asked), 1)
        t, asked, trusted = self.asking(True)
        self.assertIn("a.txt", t.search(str(self.out/"**"/"*.txt"), "a"))
        self.assertIn("b.txt", t.list(str(self.out)))
        self.assertEqual(t.place("dir", str(self.out)), os.path.realpath(self.out))
        self.assertEqual((len(asked), trusted), (1, []))

    def test_what_a_link_shows_when_asking(self):
        (self.out/"s.txt").write_text("secret")
        if subprocess.run(["cmd", "/c", "mklink", "/J", str(self.root/"link"), str(self.out)], capture_output=True).returncode:
            self.skipTest("cannot make a junction here")
        t, asked, _ = self.asking(True)
        t.read(str(self.root/"link"/"s.txt"))
        self.assertEqual(asked[0][2], os.path.realpath(self.out/"s.txt"))
        self.assertIn("实际指向", asked[0][3])
        # It leads elsewhere once the user has answered.
        (self.root.parent/"third").mkdir()
        (self.root.parent/"third"/"s.txt").write_text("other")

        def ask(*a, **k):
            os.rmdir(self.root/"link")
            subprocess.run(["cmd", "/c", "mklink", "/J", str(self.root/"link"), str(self.root.parent/"third")], capture_output=True)
            return True
        with self.assertRaisesRegex(ValueError, "不在允许的目录"):
            Tools([self.root], ask=ask).read(str(self.root/"link"/"s.txt"))

    def test_places_that_cannot_be_allowed(self):
        home = self.out/".SightPilot"
        for d in ("memory", "skills/x", "history", "skills2"):
            (home/d).mkdir(parents=True)
            (home/d/"a.txt").write_text("text")
        (self.out/".git").mkdir()
        (self.out/".git"/"config").write_text("text")
        t = Tools([self.root, home/"memory"], closed=[home], readable=[home/"skills"], protected=[self.out/"rules"], ask=lambda *a: self.fail("asked"))
        for bad in (home, home/"history"/"a.txt", home/"skills2"/"a.txt", home/"MEMORY"/".."/"history"/"a.txt", self.out/".git"/"config", self.out/"rules"/"r.json"):
            with self.assertRaisesRegex(ValueError, "已拦截"):
                t.read(str(bad))
        t.write(str(home/"memory"/"b.txt"), "x")
        self.assertEqual(t.read(str(home/"skills"/"x"/"a.txt")), "1| text")
        self.assertIn("a.txt", t.search(str(home/"skills"), "text"))
        self.assertFalse(t.ok(str(home/"skills"/"x"/"a.txt")))      # commands look here for what may be changed
        for do in (lambda p: t.write(p, "x"), lambda p: t.edit(p, "text", "x"), lambda p: t.before([p]), t.restore):
            with self.assertRaisesRegex(ValueError, "只能读"):
                do(str(home/"skills"/"x"/"a.txt"))
        with self.assertRaisesRegex(ValueError, "只能读"):
            t.place("dir", str(home/"skills"))
        # Trusting the folder around it opens the rest only.
        t, asked, trusted = self.asking(True, closed=[home], readable=[home/"skills"])
        (self.out/"c.txt").write_text("text")
        got = t.search(str(self.out), "text")
        self.assertIn("c.txt", got)
        self.assertNotIn("history", got)
        with self.assertRaisesRegex(ValueError, "已拦截"):
            t.read(str(home/"history"/"a.txt"))
        t = Tools([self.out], closed=[home])
        self.assertNotIn(".SightPilot", t.list(str(self.out)))

    def test_wide_folders_are_not_trusted_as_a_whole(self):
        home = os.path.expanduser("~")
        for d in ("C:\\", home, os.path.dirname(home), os.environ["SystemRoot"], os.environ["SystemRoot"]+"\\System32", os.environ["ProgramFiles"], home+"\\AppData\\Roaming"):
            self.assertTrue(tools._wide(d), d)
        for d in (home+"\\Documents", str(self.out)):
            self.assertFalse(tools._wide(d), d)
        for do in (lambda t: t.read(home), lambda t: t.write(home, "x"), lambda t: t.before([home])):
            with self.assertRaisesRegex(ValueError, "范围太大"):
                do(Tools([self.root], ask=lambda *a: self.fail("asked")))
        t, asked, trusted = self.asking("also")
        self.assertRaises(ValueError, t.read, os.path.join(home, "no such file 1f.txt"))
        self.assertEqual((asked[0][4], trusted, t.granted.folders), (None, [], []))

    def test_wide_folders_are_allowed_for_one_use(self):
        (self.out/"sub"/".SightPilot").mkdir(parents=True)
        a = self.out/"sub"/"a.txt"
        a.write_text("text")
        (self.out/"sub"/".SightPilot"/"b.txt").write_text("text")
        out = os.path.normcase(os.path.realpath(self.out))
        with mock.patch.object(tools, "_wide", lambda folder: os.path.normcase(folder) == out):
            t, asked, trusted = self.asking("also", True, True, True, True, False, closed=[self.out/"sub"/".SightPilot"])
            self.assertIn("sub\\", t.list(str(self.out)))
            self.assertIn("a.txt", t.list(str(self.out/"**"/"*.txt")))
            for regex in (False, True):
                got = t.search(str(self.out), "text", regex)
                self.assertIn("a.txt", got)
                self.assertNotIn("b.txt", got)
            self.assertEqual(t.place("dir", str(self.out)), os.path.realpath(self.out))
            with self.assertRaisesRegex(ValueError, "用户没有同意"):
                t.list(str(self.out))
            self.assertEqual([x[1] for x in asked], ["让助手列出这里面有什么？"]*2 + ["让助手搜索这里面的文件？"]*2 + ["让助手在这里运行一条命令？", "让助手列出这里面有什么？"])
            self.assertTrue(all("只管这一次" in x[3] and x[4] is None for x in asked))
            self.assertEqual((trusted, t.granted.folders, t.granted.files), ([], [], []))
            t.ask = None
            self.assertFalse(t.ok(str(self.out)) or t.ok(str(a)))
            for do in (lambda: t.read(str(a)), lambda: t.write(str(a), "x"), lambda: t.before([str(a)]), lambda: t.place("dir", str(self.out))):
                with self.assertRaisesRegex(ValueError, "不在允许的目录"):
                    do()
            # A file in it, and a folder that is not wide, as ever.
            t, asked, trusted = self.asking(True, True)
            (self.out/"c.txt").write_text("c")
            t.read(str(self.out/"c.txt"))
            t.edit(str(self.out/"c.txt"), "c", "d")
            t.list(str(a.parent))
            t.write(str(a.parent/"new.txt"), "x")
            self.assertEqual(len(asked), 2)

    def test_the_time_the_user_takes_does_not_count(self):
        (self.out/"a.txt").write_text("text")

        def ask(*a, **k):
            time.sleep(0.6)
            return True
        with mock.patch.object(tools, "SEARCH_S", 0.5):
            for do in (lambda t: t.search(str(self.out), "text"), lambda t: t.list(str(self.out/"*.txt"))):
                got = do(Tools([self.root], ask=ask))
                self.assertIn("a.txt", got)
                self.assertNotIn("没找完", got)


if __name__ == "__main__":
    unittest.main()
