"""The workers of one conversation: who works, who waits, and what goes between them and the main agent (docs/file-work-design.md).
All on the event loop. The conversation owns them, not a task: a task may end while one goes on."""
import asyncio
import re
import time
from pathlib import Path

from worker import LIVE, STATES, Worker, clip

ROUNDS = 10    # messages from the main agent without a new word of the user's
LISTED = 10    # in the roster, besides those that are live
FILES = 20     # changed files named in one message or row
TITLE = 20     # characters, taken from the task where none was given
HINTS = dict(stopped="上下文留着，可以叫醒它接着做", halted="是用户停掉的，用户再开口之前不能叫醒它",
             left="上下文留着，用户要接着做时可以叫醒它")


class Message:
    """From a worker to the main agent. then: what the main agent still has to do, with a result it can act on."""

    def __init__(self, worker, kind, text, then=None):
        self.worker, self.kind, self.text, self.then = worker, kind, text, then
        self.state, self.files, self.at = worker.state, list(worker.fresh) if kind == "result" else [], time.monotonic()

    def __str__(self):
        who = f"子 Agent {self.worker.id}（{self.worker.title}）"
        head = dict(note=f"{who}说", question=f"{who}提问，停下来等回答").get(self.kind) or f"{who}{STATES[self.state]}了，它说"
        rows = [f"{head}（不是用户的话）：\n{self.text}"]
        if self.kind == "result":
            rows.append(f"它这次改过的文件（程序记录）：{named(self.files)}" if self.files else "它这次没有改过文件（没声明的命令改动记录不到）")
        if self.state in HINTS:
            rows.append(HINTS[self.state])
        if self.then:
            rows.append(f"派它时定好你接着要做的：{self.then}")
        elif self.kind == "result":
            rows.append("用户已经看到这个结果，不用转述。你没有别的要做就结束")
        return "\n".join(rows)


class Crew:
    def __init__(self, folder, hooks, last=0):
        """folder: history\\<conversation>, or None to keep nothing. last: numbers up to this one are taken, such as by
        the old records of a copied conversation."""
        self.folder, self.hooks = Path(folder) if folder else None, hooks
        self.workers, self.line = [], []   # workers, and those of them that wait for a turn
        self.waiting = []        # messages not told yet, oldest first
        self.shots = {}          # pictures by name, as they are sent
        self.held = self.closed = False
        self.rounds = 0
        self.moved = asyncio.Event()   # set, and replaced, whenever something is not what it was
        for path in self.folder.glob("agents/a*.jsonl") if self.folder else ():
            if m := re.fullmatch(r"a(\d+)", path.stem):
                last = max(last, int(m[1]))
                if w := Worker.load(self, path):
                    self.workers.append(w)
        self.workers.sort(key=lambda w: int(w.id[1:]))
        self.last = last

    # ---------- for the main agent ----------

    def dispatch(self, task, files, then, words, title=""):
        self.last += 1
        w = Worker(self, f"a{self.last}", task, list(files or ()), then or None, list(words or ()), clip(title or "", 2*TITLE) or clip(task, TITLE))
        w.found()
        self.workers.append(w)
        self._queue(w)
        return w

    def tell(self, ident, text, words=(), by="main", then=None):
        w = self.get(ident)
        if by == "main":
            if w.locked:
                raise ValueError(f"{w.id} 要等用户开口才能接着做，你不能自己叫它。需要的话先问用户")
            if self.rounds >= ROUNDS:
                raise ValueError(f"用户没有说新的话，你们已经来回 {ROUNDS} 次，这条没有发。先告诉用户现在的情况，问要不要接着做")
            self.rounds += 1
        else:
            w.locked, self.rounds = False, 0
        # Sent before its question was seen, so it need not be an answer.
        early = by == "main" and any(m.worker is w and m.kind == "question" for m in self.waiting)
        self._forget(w)
        if then is not None:
            w.then = then or None
        w.hear(text, list(words), by, then, early)
        self._wake(w)
        return w

    def stop(self, ident=None, by="main"):
        """Those it stopped. Their tools may take a moment to end, see Worker.ended()."""
        if ident is None and by == "user":
            for m in self.waiting:   # nothing is to go on by itself now
                m.then = None
        if ident and by == "user" and (w := self.get(ident)).state == "left":   # nothing goes on: there is nobody to tell
            w.state, w.locked = "halted", True
            w.save()
            self.stir()
            return []
        stopped = [w for w in ([self.get(ident)] if ident else self.workers) if w.state in LIVE]
        self.line = [w for w in self.line if w not in stopped]
        for w in stopped:
            self._forget(w)
            w.stop("halted" if by == "user" else "stopped")
        return stopped

    def resume(self, ident):
        w = self.get(ident)
        if w.state not in LIVE:
            w.locked, self.rounds = False, 0
            w.again()
            self._wake(w)

    def drop_then(self, ident):
        w = self.get(ident)
        w.then = None
        for m in self.waiting:
            if m.worker is w:
                m.then = None
        w.save()
        self.stir()

    def get(self, ident):
        w = next((w for w in self.workers if w.id == ident), None)
        if w is None:
            there = "、".join(w.id for w in self.workers)
            raise ValueError(f"没有编号为 {ident} 的子 Agent。" + (f"现有的：{there}" if there else "还没有派出过"))
        return w

    def spoke(self):
        self.rounds = 0
        for w in self.workers:
            if w.locked:
                w.locked = False
                w.save()

    def hold(self, on):
        self.held = on
        self.pulse()

    def take(self):
        out, self.waiting = self.waiting, []
        for m in out:   # told once: what followed is done by the time that worker is called for something else
            if m.then and m.state == m.worker.state == "done":
                m.worker.then = None
                m.worker.save()
        return out

    @property
    def since(self):
        return self.waiting[0].at if self.waiting else None

    def live(self):
        return [w for w in self.workers if w.state in LIVE]

    def roster(self):
        if not self.workers:
            return ""
        recent = sorted(self.workers, key=lambda w: w.at)[-LISTED:]
        rows = [w for w in self.workers if w.state in LIVE or w in recent]
        out = ["子 Agent 名单（程序记录，不是用户的话）："]
        for w in rows:
            row = f"{w.id} {w.title}：{STATES[w.state]}"
            row += f"，{w.action}" if w.action else ""
            row += "，用户再开口后才能叫醒" if w.locked else ""
            row += f"；改过 {named(w.changed)}" if w.changed else ""
            row += f"；还没得到回答的问题：{w.question}" if w.question else ""
            row += f"；它做完后你要接着做：{w.then}" if w.then else ""
            out.append(row)
        if len(rows) < len(self.workers):
            out.append(f"更早的还有 {len(self.workers)-len(rows)} 个没列出，编号仍然有效")
        return "\n".join(out)

    async def close(self):
        """Nothing is written any more once this returns, so the folder may be deleted."""
        self.closed, self.line = True, []
        jobs = [w.job for w in self.workers if w.job]
        for w in self.live():
            w.stop("left")
        if jobs:
            await asyncio.wait(jobs)
        self.folder = None

    # ---------- for the workers ----------

    def push(self, worker, kind, text, then=None):
        if not self.closed:
            m = Message(worker, kind, text, then)
            self.waiting.append(m)
            self.pulse()
            self.hooks.message(self, m)

    def stir(self):
        """Something to be seen is not what it was."""
        self.pulse()
        self.hooks.changed(self)

    def pulse(self):
        self.moved.set()
        self.moved = asyncio.Event()

    def next(self):
        """One at a time, and only once the tools of the one before have ended."""
        if self.line and not self.closed and not any(w.job for w in self.workers):
            self.line.pop(0).begin()

    def _wake(self, w):
        if w.state in ("working", "queued"):
            self.stir()
            return
        if w.state not in ("asking", "left"):   # else it is still the same piece of work
            w.fresh, w.at, w.result = [], round(1000*time.time()), None
        self._queue(w)

    def _queue(self, w):
        w.state = "queued"
        w.save()
        self.line.append(w)
        self.next()
        self.stir()

    def _forget(self, w):
        """Its question is answered or void."""
        self.waiting = [m for m in self.waiting if not (m.worker is w and m.kind == "question")]


def named(paths):
    return "、".join(paths[:FILES]) + (f" 等 {len(paths)} 个" if len(paths) > FILES else "")
