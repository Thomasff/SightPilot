"""Commands under way (docs/command-review.md): started once they may run, read as they go, and left running while the
assistant or the user does something else. None is ended for taking long.
"""
import asyncio
import codecs
import contextlib
import ctypes
import nt
import os
import re
import subprocess
import sys
import threading
import time

from tools import OUT_CHARS

MOST = 3           # at the same time
WAIT_S = 60        # a command gets this long before it goes on in the background
LAST_S = 1         # once it ended, a program it started may keep its output open
GRACE_S = 3        # after Ctrl+C, before it is ended by force
KEEP = 4*OUT_CHARS     # bytes from each end of the output
FULL_CHARS = 4000  # output longer than this is written to a file as a whole
FULL_MOST = 15_000_000     # characters of it, in case a command never stops talking
LINE_CHARS = 200   # of a command, where it is only mentioned
SHOWN = 20         # the latest that ended are remembered
# Ctrl+C reaches every program on one console, so a process of its own goes there to press it. Not Ctrl+Break: PowerShell
# takes that for a wish to debug and then goes on with the next command.
PRESS = ("import ctypes,sys;k=ctypes.windll.kernel32;k.FreeConsole();a=k.AttachConsole(int(sys.argv[1]));"
         "k.SetConsoleCtrlHandler(None,True);sys.exit(0 if a and k.GenerateConsoleCtrlEvent(0,0) else 1)")
# A command sees the user's variables but for what looks like a key: its output goes to the model.
SECRET = re.compile(r"keys?(?![a-z])|tokens?(?![a-z])|secret|passw|passphrase|credential|auth$|authorization|(^|[_.-])pat$|.pwd$", re.I)
LOGIN = re.compile(r"://[^/@\s]*:[^/@\s]+@|https?://[^/@\s]+@|\b(password|pwd)\s*=", re.I)   # a password within a value
PATH = re.compile(r"[a-z]:[\\/]", re.I)   # where a key is kept is no key
CASED = {k.upper(): k for k in nt.environ}   # os.environ has the names in capitals, which some programs do not take
BY = dict(user="用户结束了它", model="你结束了它", stop="用户停止任务时结束了它", exit="退出软件时结束了它")


class Run:
    """One command. reads: it changes nothing, so it may be ended at any moment. away: it went on in the background.
    told: the model knows how it ended. full: the file with all of its output, None as long as that is short."""

    def __init__(self, ident, command, cwd, reads, owner, out=None):
        self.id, self.command, self.cwd, self.reads, self.owner = ident, command, cwd, reads, owner
        self.away = self.told = False
        self.ended_by = None            # a key of BY, if it did not end by itself
        self.at, self.start, self.took = round(1000*time.time()), time.monotonic(), None
        self.over = asyncio.Event()
        self.head, self.tail, self.size = bytearray(), bytearray(), 0
        self.out, self.full, self.file, self.room = out, None, None, FULL_MOST
        self.decoder = codecs.getincrementaldecoder("utf-8")("replace")
        # The console goes with the process: with a group of its own Ctrl+C would not reach it.
        self.proc = subprocess.Popen(
            ["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", "[Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + command], cwd=cwd,
            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, creationflags=subprocess.CREATE_NO_WINDOW,
            env={CASED.get(k, k): v for k, v in os.environ.items() if not (SECRET.search(k) and not PATH.match(v) or LOGIN.search(v))})

    def read(self):
        try:
            self._read()
        finally:
            if self.file:
                with contextlib.suppress(OSError):
                    self.file.close()

    def _read(self):
        while piece := self.proc.stdout.read1(65536):
            room = KEEP - len(self.head)
            self.head += piece[:room]
            self.tail = (self.tail + piece[room:])[-KEEP:] if room < len(piece) else self.tail
            self.size += len(piece)
            if self.out:
                try:
                    self._save(piece)
                except OSError:     # no room on the disk; the command goes on all the same
                    self.out = self.full = None

    def _save(self, piece):
        """All of it goes to a file as it comes, since only the ends are kept here."""
        if not self.file:
            if len(self.head.decode("utf-8", "replace")) <= FULL_CHARS:
                return
            piece = bytes(self.head + self.tail)   # nothing was left out so far
            os.makedirs(self.out, exist_ok=True)
            full = os.path.join(self.out, f"{time.strftime('%Y%m%d-%H%M%S', time.localtime(self.at/1000))}-{self.id}.txt")
            self.file = open(full, "w", encoding="utf8", newline="")
            self.full = full
        if self.room > 0:
            text = self.decoder.decode(piece).replace("\0", "")     # with those it would not count as text
            self.file.write(text[:self.room])
            self.room -= len(text)
            if self.room <= 0:
                self.file.write("\n…（太长，后面的没有存）")
            self.file.flush()   # it may be read before the command ends

    @property
    def code(self):
        return self.proc.returncode

    def seconds(self):
        return self.took if self.took is not None else time.monotonic()-self.start

    def output(self, most=OUT_CHARS):
        """What it wrote so far, without the middle where that is too long."""
        head, tail = bytes(self.head), bytes(self.tail)
        if self.size <= len(head)+len(tail):
            text = (head+tail).decode("utf-8", "replace").replace("\r\n", "\n").strip()
            if len(text) <= most:
                return text
        else:
            text = head.decode("utf-8", "ignore").replace("\r\n", "\n") + "\n" + tail.decode("utf-8", "ignore").replace("\r\n", "\n")
        half = most//2
        full = f"，全文在 {self.full}，用 read 看" if self.full else ""
        return f"{text[:half]}\n…（中间省略{full}）…\n{text[-half:]}".strip()

    def tell(self, most=OUT_CHARS):
        """How it stands, for the model."""
        if not self.over.is_set():
            head = f"还在运行（{self.id}，已 {span(self.seconds())}）"
        elif self.ended_by:
            head = f"没跑完，{BY[self.ended_by]}" + ("" if self.reads else "，可能留下半成品。先检查，再跟用户说明，不要自己清理")
        else:
            head = f"退出码 {self.code}"
        return f"{head}\n{self.output(most)}".rstrip()


class Runs:
    """All of them, whichever task or conversation (owner) they belong to. Lives on the event loop.
    changed(): what runs in the background is no longer the same. ended(run): one in the background ended."""

    def __init__(self, changed=lambda: None, ended=lambda run: None):
        self.changed, self.ended = changed, ended
        self.all, self.last = [], 0
        self.starting, self.closed = set(), False
        # Whoever is started inherits whether Ctrl+C is ignored, and some shells start their programs that way.
        ctypes.windll.kernel32.SetConsoleCtrlHandler(None, False)

    def live(self, owner=...):
        return [r for r in self.all if not r.over.is_set() and (owner is ... or r.owner == owner)]

    def get(self, ident, owner=...):
        return next((r for r in self.all if r.id == ident and (owner is ... or r.owner == owner)), None)

    async def start(self, command, cwd, reads, owner, out=None):
        """OSError if it cannot be started, ValueError once closed. out: the folder for output that is long."""
        if self.closed:
            raise ValueError("软件正在退出")
        start = asyncio.ensure_future(self._start(command, cwd, reads, owner, out))
        self.starting.add(start)
        start.add_done_callback(self.starting.discard)
        return await asyncio.shield(start)   # the process may be there already, so it is kept track of in any case

    async def _start(self, command, cwd, reads, owner, out):
        self.last += 1
        run = await asyncio.to_thread(Run, f"r{self.last}", command, cwd, reads, owner, out)   # takes some 0.3 s
        over = [r for r in self.all if r.over.is_set()]
        self.all = [r for r in self.all if r not in over[:-SHOWN]] + [run]
        loop = asyncio.get_running_loop()
        reader = threading.Thread(target=run.read, daemon=True)

        def wait():
            run.proc.wait()
            reader.join(LAST_S)
            loop.call_soon_threadsafe(self._over, run)
        reader.start()
        threading.Thread(target=wait, daemon=True).start()
        return run

    def _over(self, run):
        run.took = time.monotonic()-run.start
        run.over.set()
        if run.away:
            self.changed()
            self.ended(run)

    def leave(self, run):
        """It goes on in the background from now on."""
        if not run.away and not run.over.is_set():
            run.away = True
            self.changed()

    async def end(self, run, by):
        """Have it stop by itself if it may be in the middle of changing something, else at once."""
        if run.over.is_set():
            return
        run.ended_by = run.ended_by or by
        if not run.reads:
            await asyncio.to_thread(press, run.proc.pid)
            try:
                await asyncio.wait_for(run.over.wait(), GRACE_S)
                return
            except asyncio.TimeoutError:
                pass
        await asyncio.to_thread(kill, run.proc.pid)
        try:
            await asyncio.wait_for(run.over.wait(), GRACE_S)
        except asyncio.TimeoutError:
            pass

    def stop(self, owner):
        """The user stopped the task: what only reads ends, the rest goes on in the background. The latter is told at
        once; the former is what may be awaited."""
        for r in self.live(owner):
            if not r.reads:
                self.leave(r)
        return asyncio.gather(*(self.end(r, "stop") for r in self.live(owner) if r.reads))

    async def close(self):
        self.closed = True
        await asyncio.gather(*self.starting, return_exceptions=True)
        await asyncio.gather(*(self.end(r, "exit") for r in self.live()))


# Neither may be given our own input: the core is always reading it, and a program that looks at it meanwhile hangs.

def press(pid):
    subprocess.run([sys.executable, "-c", PRESS, str(pid)], stdin=subprocess.DEVNULL, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)


def kill(pid):
    """The whole tree, so a child the command started cannot keep running."""
    subprocess.run(["taskkill", "/T", "/F", "/PID", str(pid)], stdin=subprocess.DEVNULL, capture_output=True, creationflags=subprocess.CREATE_NO_WINDOW)


def span(s):
    return f"{s:.0f} 秒" if s < 60 else f"{int(s)//60} 分 {int(s)%60} 秒"


def brief(command):
    text = " ".join(command.split())
    return text if len(text) <= LINE_CHARS else text[:LINE_CHARS] + "…"
