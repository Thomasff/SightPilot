"""Connects ears.py to the controller: what the open microphone hears goes to the running task, or starts one."""
import asyncio
import json
from pathlib import Path

HERE = Path(__file__).resolve().parent


class Link:
    """session: the running core.Session, or None. start(text): begin a task from what was heard while none runs.
    show(event): every event, for the interface; "unclear" keeps the task stopped until the user speaks or resume().
    judge(texts): awaited while no task runs, before anything is started, see wake.addressed(). The interface then also
    gets {"type":"ignored"} when the words were not for the assistant, or {"type":"unjudged","text":...} when no model
    could be asked; neither starts anything. Without judge every word heard starts a task."""

    def __init__(self, start, show=lambda e: None, judge=None):
        self.start, self.show, self.judge, self.session, self.proc = start, show, judge, None, None
        self.heard, self.judging = [], None   # words not judged yet, and the task that is judging them

    def running(self):
        return self.session if self.session is not None and self.session.status is None else None

    def on(self, e):
        s = self.running()
        kind = e["type"]
        self.show(e)
        if not s and self.judge:
            if kind == "onset":
                self._drop()   # there is more to come
            elif kind != "draft":
                self.heard += [e["text"]] if kind == "words" else []
                self._ask()
        elif kind == "words":
            s.say(e["text"], voice=True) if s else self.start(e["text"])
        elif s and kind == "onset":
            s.hear()
        elif s and kind in ("nothing", "error"):
            s.misheard()

    def _drop(self):
        if self.judging:
            self.judging.cancel()
            self.judging = None

    def _ask(self):
        self._drop()
        if self.heard:
            self.judging = asyncio.ensure_future(self._ruling())

    async def _ruling(self):
        meant = await self.judge(list(self.heard))
        text, self.heard, self.judging = "".join(self.heard), [], None
        if not meant:
            self.show(dict(type="ignored") if meant is False else dict(type="unjudged", text=text))
        elif s := self.running():   # typed in the meantime
            s.say(text, voice=True)
        else:
            self.start(text)

    def resume(self):
        """The user says to go on after "unclear"."""
        if self.session is not None:
            self.session.misheard()

    async def run(self, python, *args):
        """Listen until the process ends. Events reach on() in order, on this event loop."""
        self.proc = await asyncio.create_subprocess_exec(
            str(python), str(HERE/"ears.py"), *map(str, args), stdin=asyncio.subprocess.PIPE,
            stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.DEVNULL)
        try:
            async for line in self.proc.stdout:
                self.on(json.loads(line))
        finally:
            if self.proc.returncode is None:
                self.proc.kill()
            # However it ended, nobody will tell the task now that the user is done talking.
            if self.session is not None:
                self.session.misheard()
            if not self.judging:
                self._ask()

    def send(self, **order):
        """names=[...] or mute=True/False"""
        if self.proc is not None and self.proc.returncode is None:
            self.proc.stdin.write((json.dumps(order, ensure_ascii=False)+"\n").encode("utf8", "replace"))
