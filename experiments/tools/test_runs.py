"""Checks of runs.py with real but harmless commands of its own.
Run: .lab/env/office/Scripts/python.exe -m unittest experiments/tools/test_runs.py"""
import asyncio
from pathlib import Path
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))
import runs as R  # noqa: E402

CHILD = """import sys, time
{first}
print('ready', flush=True)
try:
    time.sleep(30)
except KeyboardInterrupt:
    open('clean.txt', 'w').write('yes')
"""


def alive(pid):
    return str(pid).encode() in subprocess.run(["tasklist", "/fi", f"PID eq {pid}", "/nh"], capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW).stdout


class RunsTest(unittest.IsolatedAsyncioTestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.dir = Path(self.tmp.name)
        self.seen = []
        self.runs = R.Runs(lambda: self.seen.append([r.id for r in self.runs.live() if r.away]), lambda r: self.seen.append("ended " + r.id))

    def tearDown(self):
        self.tmp.cleanup()

    def script(self, first=""):
        (self.dir/"a.py").write_text(CHILD.format(first=first), "utf8")
        return f"& '{sys.executable}' a.py; 'next'"

    async def ready(self, run):
        for _ in range(100):
            if "ready" in run.output():
                return
            await asyncio.sleep(0.05)
        self.fail("never ready: " + run.output())

    async def test_one_that_was_just_starting_is_ended_too(self):
        real, begun, go = R.Run, threading.Event(), threading.Event()

        def slow(*a):
            begun.set()
            go.wait(10)
            made.append(real(*a))
            return made[-1]
        for cancelled in (False, True):
            made, self.runs = [], R.Runs()
            begun.clear(), go.clear()
            with self.subTest(cancelled), mock.patch.object(R, "Run", slow):
                start = asyncio.ensure_future(self.runs.start("Start-Sleep 30", str(self.dir), True, "a"))
                await asyncio.to_thread(begun.wait, 10)
                if cancelled:
                    start.cancel()
                close = asyncio.ensure_future(self.runs.close())
                await asyncio.sleep(0.1)
                go.set()
                await asyncio.gather(start, close, return_exceptions=True)
                self.assertEqual((made[0].ended_by, alive(made[0].proc.pid)), ("exit", False))
                with self.assertRaises(ValueError):
                    await self.runs.start("1", str(self.dir), True, "a")

    async def test_short(self):
        r = await self.runs.start("Write-Output 你好; exit 3", str(self.dir), False, "a")
        await asyncio.wait_for(r.over.wait(), 10)
        self.assertEqual(r.tell(), "退出码 3\n你好")
        self.assertEqual(self.seen, [])   # it never went to the background

    async def test_keys_of_the_user_are_not_handed_on(self):
        with mock.patch.dict("os.environ", {"SOME_API_KEY1": "k-1", "MY_TOKEN": "k-2", "API_TOKENS": "k-12", "DB_PASSWORD": "k-3", "KEYBOARD": "k-4", "TOKENIZERS_PARALLELISM": "no", "MY_CREDENTIALS": r"C:\a\b.json", "GITHUB_PAT": "k-5",
                                           "SSH_PASSPHRASE": "k-6", "NPM_AUTH": "k-7", "PAT": "k-9", "GIT_URL": "https://k-10@github.com", "DB": "Server=x;Password=k-11", "DATABASE_URL": "postgres://me:k-8@host/db", "SITE_URL": "http://host:80/a@b"}):
            run = await self.runs.start("$env:SOME_API_KEY1; $env:MY_TOKEN; $env:API_TOKENS; $env:DB_PASSWORD; $env:KEYBOARD; $env:GITHUB_PAT; $env:SSH_PASSPHRASE; $env:NPM_AUTH; $env:PAT; $env:GIT_URL; $env:DB; $env:DATABASE_URL; $env:SITE_URL; $env:TOKENIZERS_PARALLELISM; $env:MY_CREDENTIALS; [bool]$env:PATH", str(self.dir), True, "a")
            await asyncio.wait_for(run.over.wait(), 10)
        self.assertEqual(run.head.decode().split(), ["k-4", "http://host:80/a@b", "no", r"C:\a\b.json", "True"])

    async def test_variables_keep_their_names(self):
        with mock.patch.dict("os.environ", {"MIXED_NAME": "1"}), mock.patch.dict(R.CASED, {"MIXED_NAME": "Mixed_Name"}):
            run = await self.runs.start("(Get-ChildItem env:mixed_name).Name", str(self.dir), True, "a")
            await asyncio.wait_for(run.over.wait(), 10)
        self.assertEqual(run.head.decode().split(), ["Mixed_Name"])

    async def test_a_lot_of_output(self):
        r = await self.runs.start("'first'; 'x'*400000; 'last'", str(self.dir), True, "a")
        await asyncio.wait_for(r.over.wait(), 10)
        text = r.output()
        self.assertTrue(text.startswith("first") and text.endswith("last") and "省略" in text and len(text) < R.OUT_CHARS+50)

    async def test_long_output_is_kept_in_a_file(self):
        out = self.dir/"outputs"
        short = await self.runs.start("'x'*3900", str(self.dir), True, "a", out)
        r = await self.runs.start("'开始'; 'x'*300000; [char]0; '中间'; 'y'*300000; 'last'", str(self.dir), True, "a", out)
        slow = await self.runs.start("'z'*5000; 'ready'; Start-Sleep 20", str(self.dir), True, "a", str(out))
        for x in (short, r):
            await asyncio.wait_for(x.over.wait(), 10)
        self.assertEqual((short.full, short.output(4000)), (None, "x"*3900))
        text = Path(r.full).read_text("utf8")
        self.assertEqual((text.count("x"), text.count("y"), "中间" in text, text.startswith("开始"), text.rstrip().endswith("last"), "\0" in text), (300000, 300000, True, True, True, False))
        self.assertRegex(Path(r.full).name, r"^\d{8}-\d{6}-r2\.txt$")
        self.assertIn(f"全文在 {r.full}，用 read 看", r.tell(4000))
        self.assertLess(len(r.output(4000)), 4300)
        await self.ready(slow)
        self.assertIn("ready", Path(slow.full).read_text("utf8"))     # while it goes on
        self.assertEqual(len(list(out.iterdir())), 2)
        await self.runs.end(slow, "model")

    async def test_output_that_cannot_be_written_or_never_ends(self):
        (self.dir/"file").write_text("")
        r = await self.runs.start("'x'*300000; 'last'", str(self.dir), True, "a", self.dir/"file")
        await asyncio.wait_for(r.over.wait(), 10)
        self.assertTrue(r.full is None and r.output().endswith("last"))
        with mock.patch.object(R, "FULL_MOST", 10000):
            r = await self.runs.start("'x'*300000; 'last'", str(self.dir), True, "a", self.dir/"outputs")
        await asyncio.wait_for(r.over.wait(), 10)
        self.assertLess(len(Path(r.full).read_text("utf8")), 10100)
        self.assertTrue(r.output().endswith("last"))

    async def test_what_a_program_leaves_open_is_not_waited_for(self):
        t = time.monotonic()
        r = await self.runs.start("Start-Process ping -ArgumentList '-n 8 127.0.0.1' -NoNewWindow; 'done'", str(self.dir), False, "a")
        await asyncio.wait_for(r.over.wait(), 6)
        self.assertLess(time.monotonic()-t, 6)
        self.assertIn("done", r.output())

    async def test_ended_gently(self):
        r = await self.runs.start(self.script(), str(self.dir), False, "a")
        await self.ready(r)
        self.runs.leave(r)
        self.assertIn("还在运行（r1，已", r.tell())
        await self.runs.end(r, "user")
        self.assertTrue((self.dir/"clean.txt").exists())
        self.assertNotIn("next", r.output())
        self.assertIn("半成品", r.tell())
        await asyncio.sleep(0)
        self.assertEqual(self.seen, [["r1"], [], "ended r1"])

    async def test_one_that_ignores_it_is_ended_by_force(self):
        r = await self.runs.start(self.script("import os, signal; signal.signal(signal.SIGINT, signal.SIG_IGN); print('pid', os.getpid(), flush=True)"), str(self.dir), False, "a")
        await self.ready(r)
        pid = int(r.output().split()[1])
        t = time.monotonic()
        await self.runs.end(r, "model")
        self.assertTrue(r.over.is_set())
        await asyncio.sleep(0.3)
        self.assertFalse(alive(pid))

    async def test_ended_while_the_process_reads_its_input(self):
        """The core always waits for the shell's next message. A helper that is given the same input hangs until one comes."""
        code = f"""import asyncio, sys, threading, time
sys.path.insert(0, {str(Path(R.__file__).parent)!r})
import runs as R
threading.Thread(target=sys.stdin.buffer.readline, daemon=True).start()
async def main():
    r = await R.Runs().start({self.script()!r}, {str(self.dir)!r}, False, "a")
    while "ready" not in r.output():
        await asyncio.sleep(0.05)
    t = time.monotonic()
    await R.Runs().end(r, "user")
    print(r.over.is_set(), time.monotonic()-t < 2, flush=True)
asyncio.run(main())"""
        p = subprocess.Popen([sys.executable, "-c", code], stdin=subprocess.PIPE, stdout=subprocess.PIPE, creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            said = await asyncio.wait_for(asyncio.to_thread(p.stdout.readline), 15)
        except asyncio.TimeoutError:
            said = b"it hung"
        finally:
            p.stdin.close()   # lets go of what hangs
            await asyncio.to_thread(p.wait)
            p.stdout.close()
        self.assertEqual(said.split(), [b"True", b"True"])
        self.assertTrue((self.dir/"clean.txt").exists())

    async def test_stop_ends_only_what_reads(self):
        a = await self.runs.start("Start-Sleep 20", str(self.dir), True, "a")
        b = await self.runs.start("Start-Sleep 20", str(self.dir), False, "a")
        c = await self.runs.start("Start-Sleep 20", str(self.dir), True, "other")
        await self.runs.stop("a")
        self.assertEqual([x.over.is_set() for x in (a, b, c)], [True, False, False])
        self.assertNotIn("半成品", a.tell())
        self.assertEqual(self.seen, [["r2"]])
        await self.runs.close()
        self.assertEqual(self.runs.live(), [])


if __name__ == "__main__":
    unittest.main()
