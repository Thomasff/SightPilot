"""Offline checks for backup.py and how tools.py uses it, in a temp folder; nothing goes to the real recycle bin.
Run: .lab/env/office/Scripts/python.exe -m unittest experiments/tools/test_backup.py"""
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
import backup as B  # noqa: E402
from backup import Backup  # noqa: E402
from tools import TooBig, Tools  # noqa: E402

BUSY = OSError(13, "正被使用")


class Crash(BaseException):
    """The program ends here."""


class BackupTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        base = Path(os.path.realpath(self.tmp.name))
        self.root, self.folder, self.bin = base/"trusted", base/"history"/"files", []
        self.root.mkdir()
        self.b = self.open()
        self.answers, self.asked = [], []
        self.t = self.tools()

    def tearDown(self):
        self.tmp.cleanup()

    def open(self, **more):
        def recycle(path):
            self.bin.append(Path(path).read_bytes())
            os.remove(path)
        return Backup(self.folder, recycle=recycle, **more)

    def tools(self, by="", **more):
        def ask(kind, title, about, detail=None, also=None):
            free = []   # another thread can get the lock while the user is asked
            th = threading.Thread(target=lambda: free.append(self.t.lock.acquire(timeout=1) and (self.t.lock.release() or True)))
            th.start()
            th.join()
            self.assertEqual(free, [True])
            self.asked.append((kind, about, detail))
            return self.answers.pop(0)
        t = Tools([self.root], ask=ask, backup=self.b, **more)
        t.turn, t.by = "t1", by
        return t

    def f(self, name, data=b""):
        p = self.root/name
        p.write_bytes(data)
        return str(p)

    def said(self, b=None, **which):
        return [(Path(c["path"]).name, c["op"], c["state"]) for c in (b or self.b).changes(**which)]

    def last(self):
        return self.b.changes()[-1]["id"]

    # --- through the tools ---

    def test_back_and_forth(self):
        data = b"\xff\xfe" + "一\r\n二\n".encode("utf-16-le")
        p = self.f("a.txt", data)
        self.t.read(p)
        self.t.edit(p, "一", "1")
        self.t.edit(p, "二", "2")
        made = Path(p).read_bytes()
        self.assertEqual(self.said(), [("a.txt", "changed", "changed")])     # one for the whole turn
        self.assertIn("已恢复", self.t.restore(p))
        self.assertEqual(Path(p).read_bytes(), data)
        self.assertEqual(self.said(), [("a.txt", "changed", "restored")])
        with self.assertRaisesRegex(ValueError, "先用 read"):
            self.t.edit(p, "一", "1")
        with self.assertRaisesRegex(ValueError, "没有能撤回"):
            self.t.restore(p)
        self.assertEqual(self.b.redo(self.last()), dict(state="changed", touched=False))
        self.assertEqual(Path(p).read_bytes(), made)
        self.assertEqual(self.b.restore(self.last()), dict(state="restored", touched=False))
        self.assertEqual(Path(p).read_bytes(), data)

    def test_a_new_file_goes_to_the_recycle_bin(self):
        p = str(self.root/"deep"/"new.txt")
        self.t.write(p, "x")
        self.assertEqual(self.said(), [("new.txt", "new", "changed")])
        self.assertIn("回收站", self.t.restore(p))
        self.assertEqual((self.bin, os.path.exists(p)), ([b"x"], False))
        self.b.redo(self.last())
        self.assertEqual(Path(p).read_bytes(), b"x")

    def test_the_user_speaks_during_a_write(self):
        import tools as T
        p, save = str(self.root/"a.txt"), T._save

        def late(*a):
            save(*a)
            self.t.turn = "t2"   # the words begin another turn
        with mock.patch.object(T, "_save", late):
            self.t.write(p, "1")
            self.assertEqual(self.said(turn="t1"), [("a.txt", "new", "changed")])
            self.t.turn = "t3"
            self.t.edit(p, "1", "2")
        self.assertEqual(self.said(turn="t3"), [("a.txt", "changed", "changed")])

    def test_what_the_user_changed_since_is_asked_about(self):
        p = self.f("a.txt", b"one\ntwo\n")
        self.t.read(p)
        self.t.edit(p, "one", "1")
        Path(p).write_bytes(b"1\ntwo\n```\nmine\n")
        self.assertEqual(self.b.restore(self.last()), dict(state="changed", touched=True))
        self.answers = [False, True]
        with self.assertRaisesRegex(ValueError, "没有同意"):
            self.t.restore(p)
        self.assertEqual(Path(p).read_bytes(), b"1\ntwo\n```\nmine\n")
        self.assertIn("+ mine", self.asked[0][2])
        self.assertNotIn("one", self.asked[0][2])
        self.assertIn("\n````", self.asked[0][2])
        self.t.restore(p)
        self.assertEqual(Path(p).read_bytes(), b"one\ntwo\n")
        self.b.redo(self.last())
        self.assertEqual(Path(p).read_bytes(), b"1\ntwo\n```\nmine\n")      # theirs is there again
        self.assertTrue(self.b.restore(self.last())["touched"])     # and not lost without a question the next time
        self.b.restore(self.last(), force=True)
        Path(p).write_bytes(b"later")
        self.assertEqual(self.b.redo(self.last()), dict(state="restored", touched=True))
        self.assertEqual(Path(p).read_bytes(), b"later")
        self.t.ask = None
        self.t.read(p)
        self.t.write(p, "x")
        Path(p).write_bytes(b"later still")
        with self.assertRaisesRegex(ValueError, "没有撤回"):
            self.t.restore(p)

    def test_changes_of_the_user_within_a_turn(self):
        p = self.f("a.txt", b"0")
        self.t.read(p)
        self.t.edit(p, "0", "1")
        Path(p).write_bytes(b"1 mine")
        self.t.edit(p, "1", "2")
        self.assertEqual(self.said(), [("a.txt", "changed", "changed")]*2)
        self.t.restore(p)
        self.assertEqual(Path(p).read_bytes(), b"1 mine")

    def test_turns_and_agents(self):
        p, q = self.f("a.txt", b"0"), self.f("b.txt", b"0")
        sub = self.tools("a1", lock=self.t.lock)
        self.t.read(p)
        self.t.write(p, "1")
        sub.read(p)
        sub.write(p, "2")
        sub.read(q)
        sub.write(q, "2")
        with self.assertRaisesRegex(ValueError, "被改动过"):
            self.t.write(p, "3")
        self.t.read(p)
        self.t.turn = "t2"
        self.t.write(p, "3")
        self.assertEqual([(c["turn"], c["by"]) for c in self.b.changes()], [("t1", ""), ("t1", "a1"), ("t1", "a1"), ("t2", "")])
        self.assertEqual(self.said(by="a1"), [("a.txt", "changed", "changed"), ("b.txt", "changed", "changed")])
        self.assertEqual(len(self.b.changes("t1")), 3)
        first = self.b.changes()[0]["id"]
        self.assertTrue(self.b.restore(first)["touched"])     # changed again since
        for want in (b"2", b"1", b"0"):
            self.t.restore(p)
            self.assertEqual(Path(p).read_bytes(), want)
        self.assertEqual(len({c["id"] for c in self.b.changes()}), 4)

    def test_commands(self):
        p, q, gone = self.f("a.txt", b"0"), self.f("same.txt", b"0"), self.f("gone.txt", b"0")
        new = str(self.root/"new.txt")
        real = self.t.before([p, q, gone, new], turn="t0")
        names = [f"{self.root}/x/../a.txt", q.upper(), gone, new, "", str(self.root/"a:b")]     # as the model wrote them
        self.assertEqual(real, [p, q, gone, new])
        self.assertEqual(self.said(), [])
        Path(p).write_bytes(b"1")
        os.remove(gone)
        Path(new).write_bytes(b"1")
        self.t.turn = "t2"      # the command went on in the background
        th = threading.Thread(target=self.t.after, args=(names, "t0"))
        th.start()
        th.join()
        self.assertEqual(self.said(turn="t0"), [("a.txt", "changed", "changed"), ("gone.txt", "deleted", "changed"), ("new.txt", "new", "changed")])
        self.t.restore(gone)
        self.assertEqual(Path(gone).read_bytes(), b"0")
        self.b.redo(self.b.changes()[1]["id"])
        self.assertFalse(os.path.exists(gone))
        for bad in (str(self.root), str(self.root/"*.txt")):
            with self.assertRaisesRegex(ValueError, "不是文件"):
                self.t.before([bad])
        self.answers = [False]
        with self.assertRaisesRegex(ValueError, "已拦截"):
            self.t.before([p, str(self.root.parent/"x.txt")])

    def test_too_big(self):
        self.b = self.open(most=10)
        self.t = self.tools()
        p = self.f("a.txt", b"0123456789 more")
        self.t.read(p)
        self.assertRaises(TooBig, self.b.keep, "t", p)
        self.answers = [False, True]
        with self.assertRaisesRegex(ValueError, "没有同意"):
            self.t.edit(p, "more", "x")
        self.assertEqual(Path(p).read_bytes(), b"0123456789 more")
        self.t.edit(p, "more", "less and less")
        self.t.edit(p, "less and", "even less and")     # not asked again
        self.assertEqual((len(self.asked), self.said()), (2, []))
        self.t.ask = None
        q = self.f("b.txt", b"0123456789 more")
        with self.assertRaisesRegex(ValueError, "已拦截"):
            self.t.before([q])

    def test_places_without_backup(self):
        (self.root/"memory").mkdir()
        t = self.tools(unsaved=[self.root/"Memory"])
        t.write(str(self.root/"memory"/"a.md"), "x")
        self.assertEqual((self.said(), self.folder.exists()), ([], False))
        with self.assertRaisesRegex(ValueError, "没有能撤回"):
            t.restore(str(self.root/"memory"/"a.md"))

    def test_nothing_is_changed_without_a_backup(self):
        p = self.f("a.txt", b"0")
        self.t.read(p)
        for name in ("_store", "_write"):
            with mock.patch.object(self.b, name, side_effect=BUSY), self.assertRaisesRegex(ValueError, "没有改"):
                self.t.edit(p, "0", "1")
            self.assertEqual((Path(p).read_bytes(), self.said()), (b"0", []))
        with open(p, "rb"), self.assertRaises(OSError):     # and a change that failed is none
            self.t.edit(p, "0", "1")
        self.assertEqual(self.said(), [])
        with mock.patch.object(self.b, "_store", side_effect=BUSY):    # the original is there already, what it became could not be kept
            self.t.edit(p, "0", "1")
        self.assertTrue(self.b.restore(self.last())["touched"])

    def test_two_at_once(self):
        """Each reads and writes in turns; no change of the other's may get lost."""
        p = self.f("a.txt", b"0\n")
        sub = self.tools("a1", lock=self.t.lock)

        def work(t, name):
            for i in range(15):
                while True:
                    try:
                        text = "\n".join(r.split("| ", 1)[1] for r in t.read(p).split("\n"))
                        t.write(p, f"{text}\n{name}{i}\n")
                        break
                    except (ValueError, OSError):
                        pass
        each = [threading.Thread(target=work, args=x) for x in ((self.t, "m"), (sub, "s"))]
        for th in each:
            th.start()
        for th in each:
            th.join()
        self.assertEqual(sorted(Path(p).read_text().split()), sorted(["0"] + [f"{n}{i}" for n in "ms" for i in range(15)]))

    # --- the folder ---

    def test_after_a_restart(self):
        p = self.f("a.txt", b"0")
        self.t.read(p)
        self.t.edit(p, "0", "1")
        b = self.open()
        self.assertEqual(b.changes(), self.b.changes())
        b.restore(b.changes()[0]["id"])
        b = self.open()
        self.assertEqual(self.said(b), [("a.txt", "changed", "restored")])
        b.redo(b.changes()[0]["id"])
        self.assertEqual(Path(p).read_bytes(), b"1")

    def test_a_crash_at_any_step(self):
        """The program ends before each step in turn that changes the disk; what was there can always be had back."""
        steps = ["_store", "_write", "_bring"]

        def run(do, at):
            """Ends at step number at. Whether it got that far."""
            n = [0]

            def wrap(real):
                def step(*a, **k):
                    n[0] += 1
                    if n[0] == at:
                        raise Crash
                    return real(*a, **k)
                return step
            with mock.patch.multiple(self.b, **{s: wrap(getattr(self.b, s)) for s in steps}):
                try:
                    do()
                except Crash:
                    return True
            return False

        for k in range(1, 20):      # while changing
            p = self.f(f"a{k}.txt", b"old")
            self.t = self.tools()
            self.t.read(p)
            crashed = run(lambda: self.t.edit(p, "old", "new"), k)
            self.b = self.open()
            if Path(p).read_bytes() == b"new":
                self.b.restore(self.last(), force=True)
            else:
                self.assertNotIn(Path(p).name, [n for n, _, _ in self.said()])
            self.assertEqual(Path(p).read_bytes(), b"old")
            if not crashed:
                break
        self.assertGreater(k, 4)
        for force in (False, True):     # while taking back, also with changes of the user's in it, and while putting there again
            for k in range(1, 20):
                p = self.f(f"b{force}{k}.txt", b"old")
                self.t = self.tools()
                self.t.read(p)
                self.t.edit(p, "old", "new")
                want = b"new"
                if force:
                    want = b"new mine"
                    Path(p).write_bytes(want)
                ident = self.last()
                crashed = run(lambda: self.b.restore(ident, force=force), k)
                self.assertIn(Path(p).read_bytes(), (b"old", want))
                self.b = self.open()
                self.b.restore(ident, force=force)
                self.assertEqual(Path(p).read_bytes(), b"old")
                run(lambda: self.b.redo(ident), k)
                self.b = self.open()
                self.b.redo(ident)
                self.assertEqual(Path(p).read_bytes(), want)
                if not crashed:
                    break
            self.assertGreater(k, 3)

    def test_ended_while_a_command_ran(self):
        p, q = self.f("a.txt", b"0"), self.f("b.txt", b"0")
        self.t.before([p, q])
        Path(p).write_bytes(b"1")
        b = self.open()
        self.assertEqual(self.said(b), [("a.txt", "changed", "changed")])
        self.assertTrue(b.restore(b.changes()[0]["id"])["touched"])     # nobody knows who changed it last
        self.assertIn(dict(op="add", text="1"), b.diff(b.changes()[0]["id"]))
        b.restore(b.changes()[0]["id"], force=True)
        self.assertEqual(Path(p).read_bytes(), b"0")

    def test_a_restore_that_fails(self):
        p = self.f("a.txt", b"0")
        self.t.read(p)
        self.t.edit(p, "0", "1")
        with open(p, "rb"), self.assertRaises(OSError):
            self.b.restore(self.last())
        self.assertEqual((Path(p).read_bytes(), self.said()), (b"1", [("a.txt", "changed", "changed")]))
        for f in self.folder.iterdir():
            if f.name != "index.json":
                f.write_bytes(b"broken")
        with self.assertRaisesRegex(ValueError, "坏了"):
            self.b.restore(self.last())
        self.assertEqual(Path(p).read_bytes(), b"1")
        self.assertRaises(ValueError, self.b.restore, "f0")

    def test_a_folder_that_became_a_link(self):
        (self.root/"d").mkdir()
        p = self.f("d/a.txt", b"0")
        self.t.read(p)
        self.t.edit(p, "0", "1")
        os.rename(self.root/"d", self.root/"e")
        (self.root.parent/"out").mkdir()
        (self.root.parent/"out"/"a.txt").write_bytes(b"1")
        if subprocess.run(["cmd", "/c", "mklink", "/J", str(self.root/"d"), str(self.root.parent/"out")], capture_output=True).returncode:
            self.skipTest("cannot make a junction here")
        with self.assertRaisesRegex(ValueError, "指向别的位置"):
            self.b.restore(self.last(), force=True)
        self.assertEqual((self.root.parent/"out"/"a.txt").read_bytes(), b"1")

    def test_prune(self):
        p, q = self.f("a.txt", b"0"), self.f("b.txt", b"0")
        for x in (p, q):
            self.t.read(x)
            self.t.write(x, x)
        old = self.b.changes()[0]["id"]
        self.b.items[0]["at"] -= 31*86400*1000
        self.b.prune()
        self.assertEqual(self.said(), [("b.txt", "changed", "changed")])
        self.assertEqual(len(list(self.folder.iterdir())), 3)     # index, before, after
        self.b.restore(self.last())
        self.assertEqual(Path(q).read_bytes(), b"0")
        self.b.items[0]["at"] -= 31*86400*1000
        self.b.prune()
        self.assertFalse(self.folder.exists())
        self.b = self.open()
        self.b.prune()
        self.t = self.tools()
        self.t.read(p)
        self.t.write(p, "x")
        self.assertNotEqual(self.last(), old)

    def test_a_spoilt_index(self):
        p = self.f("a.txt", b"0")
        self.t.read(p)
        self.t.write(p, "1")
        (self.folder/"index.json").write_text("{")
        b = self.open()
        self.assertEqual(b.changes(), [])
        b.prune()
        self.assertIn(b"0", [f.read_bytes() for f in self.folder.iterdir()])    # may still be found by hand

    # --- differences ---

    def test_diff(self):
        rows = [f"line {i}" for i in range(1, 41)]
        p = self.f("a.txt", "\n".join(rows).encode())
        self.t.read(p)
        self.t.edit(p, "line 5\n", "five\nmore\n")
        self.t.edit(p, "line 30\n", "")
        got = "\n".join({"add": "+", "del": "-", "same": " "}[r["op"]] + r["text"] for r in self.b.diff(self.last()))
        self.assertEqual(got, " …\n line 2\n line 3\n line 4\n-line 5\n+five\n+more\n line 6\n line 7\n line 8\n …\n line 27\n line 28\n line 29\n-line 30\n line 31\n line 32\n line 33\n …")
        self.assertEqual(self.b.diff(self.last(), since=True), [])
        Path(p).write_text("mine\n" + Path(p).read_text())
        self.assertEqual(self.b.diff(self.last(), since=True)[0], dict(op="add", text="mine"))
        self.assertNotIn("+mine", [r["op"] for r in self.b.diff(self.last())])
        self.t.write(str(self.root/"new.txt"), "a\nb\n")
        self.assertEqual(self.b.diff(self.last()), [dict(op="add", text="a"), dict(op="add", text="b")])
        q = self.f("b.bin", b"\0")
        self.t.before([q])
        Path(q).write_bytes(b"\0\1")
        self.t.after([q])
        self.assertEqual([len(self.b.diff(self.last())), "不是文本" in self.b.diff(self.last())[0]["text"]], [1, True])

    def test_diff_of_much(self):
        p = self.f("a.txt", b"".join(b"a%d\n" % (i % 7) for i in range(20000)))
        self.t.before([p])
        Path(p).write_bytes(b"".join(b"a%d\r\n" % (i % 5) for i in range(20000)))
        self.t.after([p])
        t = time.monotonic()
        self.assertEqual(len(self.b.diff(self.last())), B.DIFF_ROWS+1)
        self.assertLess(time.monotonic()-t, 3)
        q = self.f("c.txt", b"a\n")
        self.t.before([q])
        Path(q).write_bytes(b"a\r\n")
        self.t.after([q])
        self.assertIn("换行符", self.b.diff(self.last())[0]["text"])


if __name__ == "__main__":
    unittest.main()
