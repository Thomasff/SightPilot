"""The microphone as the interface sees it: starts experiments/voice/ears.py, passes on what the user does with it, and
turns what it hears into words for the running task, a new task, or text for the input box. See the table in app/README.md.
"""
import asyncio
import json
from pathlib import Path
import re
import sys

HERE = Path(__file__).resolve().parent
sys.path.append(str(HERE.parent/"voice"))
from link import Link  # noqa: E402
from names import choose, written  # noqa: E402
from wake import addressed  # noqa: E402

ROOT = HERE.parent.parent
EARS = [str(ROOT/".lab/env/voice/Scripts/python.exe"), str(HERE.parent/"voice/ears.py"), "--models", "E:/Develop/models",
        "--llama", str(ROOT/".lab/env/llama-b13368-vulkan"), "--serve"]
UNCLEAR_S = 4        # for the user to say it again
AFTER_TALK_S = 0.5   # for the page to say that there is text in the box now
ONSET_S = 0.25       # by when someone has been talking as ears.py tells of it
JUDGE_S = 8          # for one model to say whether words were meant for the assistant
ON = "继续"


class Mic(Link):
    """host: see Host. ears: the command that starts the microphone."""

    def __init__(self, host, ears=EARS):
        super().__init__(self.begin, self.shown, self.judge)
        self.host, self.ears = host, ears
        self.enabled = False
        self.trying = False     # the first steps have the user try it: what is heard is shown, and not done
        self.tried = False      # they did when what is being said, or was said last, began
        self.boxed = self.writing = False   # the caret is in our input box; and there is something in it
        self.other = None       # the name of another program that records, and is what the user talks to
        self.open = self.failed = self.hearing = False   # listening; broke down; someone is talking
        self.held = None        # "talking", then "recognizing", while the user holds to talk
        self.doubt = None       # the timer, or True while someone talks again, after a task could not make out what was said
        self.recording = False  # the first sound of what is held has come
        self.near_at = self.since = self.spoken = None   # when the key went down; the same for the last talk; and for words on their way into the box
        self.onset_at = None    # when what is being said, or was said last, began
        self.names, self.serving, self.told = [], None, None
        self.words, self.words_at = {}, None   # what the user wrote down, and the state of its file
        self.seen = ((), None)  # what the task sees: nodes and app; without a task no nodes and None
        self.waiting = []       # orders for the process once it is there

    # ---------- what the user does ----------

    def setup(self, m):
        enabled, self.trying = bool(m.get("enabled")), bool(m.get("trying"))
        if self.serving is None:
            self.serve()
        if m.get("soon"):
            self.send(warm=True)
        if enabled != self.enabled or self.told is None:
            self.enabled, self.failed = enabled, False
            self.listen()

    def handle(self, m):
        kind = m["type"]
        if kind == "mic.restart":
            self.failed = False
            self.serve()
            self.listen()
        elif kind == "mic.anyway":
            self.send(anyway=True)
        elif kind == "mic.near":
            self.near_at = self.host.loop.time() if m.get("on") else None
            if not self.held:
                self.send(near=bool(m.get("on")))
        elif kind == "mic.talk":
            self.talk() if m.get("on") else self.let_go(bool(m.get("cancel")))

    def box(self, focused, text):
        """Whoever writes to us does not talk to us: what is said meanwhile is left out. So is what was said just before and
        is not judged yet, for it would close the box they write in. A caret in the empty box makes no difference."""
        self.boxed, writing = focused, focused and text
        if writing != self.writing:
            self.writing = writing
            self.send(mute=writing)
            if writing and self.heard:
                self._drop()
                self.heard = []
                self.shown(dict(type="ignored"))
            self.tell()

    def taken(self):
        """What was heard was meant for us. The empty box the caret is in closes, as after Enter: the task would wait for it."""
        if self.boxed:
            self.boxed = self.host.typing = False
            self.host.send(dict(type="mic.taken"))

    def listen(self):
        self.open = self.hearing = False
        self.other = None
        self.send(listen=self.enabled and not self.failed)
        self.tell()

    def talk(self):
        if self.held:
            return
        if self.serving is None or self.serving.done():   # it broke down before
            self.serve()
            self.listen()
        self.held, self.recording = "talking", False
        self.since, self.near_at, self.spoken = self.near_at or self.host.loop.time(), None, None
        self.spell()
        self.send(talk=True)
        self.tell()
        self.host.hold()

    def let_go(self, cancel):
        if self.held != "talking":
            return
        self.send(talk=False, cancel=cancel)
        if cancel:
            self.talked()
        else:
            self.held = "recognizing"
            self.tell()

    def talked(self, unclear=False):
        self.held = None
        self.tell(**(dict(unclear=unclear) if unclear else {}))
        self.host.loop.call_later(AFTER_TALK_S, self.free)

    def free(self):
        self.host.quiet()
        if self.host.session and self.host.session.typing:
            self.host.hold()

    # ---------- the interface ----------

    def tell(self, **more):
        held = self.held if self.held != "talking" or self.recording else None   # the microphone may still have to be opened
        state = (held or ("off" if not self.enabled else "failed" if self.failed else "automuted" if self.writing or self.other else
                               "hearing" if self.hearing else "listening" if self.open else None))
        now = dict(state=state, **(dict(by=self.other) if self.other and state == "automuted" else {}), **more)
        if state and (more or now != self.told):   # None: not open yet, which takes a moment
            self.told = now
            self.host.send(dict(type="mic", mic=now))

    def shown(self, e):
        """See Link: every event comes here first."""
        kind = e["type"]
        if kind == "onset":
            self.spell()   # the words may have been changed
            if not self.hearing:
                self.onset_at, self.tried = self.host.loop.time()-ONSET_S, self.trying
        self.hearing = kind in ("onset", "draft")
        if not self.host.busy():   # no task hears of it, but the work in the background waits for the words, too
            if kind == "onset":
                self.host.listening()
            elif kind in ("ignored", "unjudged", "nothing", "unclear", "error") and not self.heard:
                self.host.understood()
        if kind == "onset" and self.doubt:
            self.wait_again(None)
        elif kind in ("ignored", "unjudged", "nothing", "unclear", "error") and not self.running():
            self.misheard()   # the task may have heard how it began, before the caret went into the box
        if kind == "unclear":
            if self.host.at_work() and not self.boxed:
                self.wait_again(UNCLEAR_S)
                self.tell()
            else:
                if self.host.session:
                    self.host.session.misheard()
                self.tell(unclear=True)
        elif kind in ("words", "draft"):
            self.tell(**{"heard" if kind == "words" else "draft": e["text"]})
        elif kind in ("ignored", "unjudged"):
            self.tell(**{kind: e.get("text") or True})
        else:
            self.tell()

    # ---------- not made out in the middle of a task ----------

    def wait_again(self, s):
        """The task stays stopped for the user to say it again; None: they are saying it."""
        self.forget()
        self.doubt = self.host.loop.call_later(s, self.resume) if s else True
        self.until = dict(until=self.host.now()+1000*s) if s else {}
        self.show_doubt()

    def show_doubt(self):
        self.host.patch(phase="paused", pause=dict(why="unclear", **self.until))

    def forget(self):
        if self.doubt not in (None, True):
            self.doubt.cancel()
        self.doubt = None

    def resume(self):
        """Go on as if nothing had been said."""
        if self.doubt:
            self.forget()
            if self.host.session:
                self.host.session.misheard()
                self.host.unpause()

    # ---------- what is heard ----------

    def running(self):
        """The task that hears of it, see Link.on(). With the caret in our empty box the words are judged first, as without a
        task: the user may be about to write there, and someone else talking must not close it."""
        return self if self.host.busy() and not self.boxed else None

    def begin(self, text):
        """Words that were judged to be meant for us."""
        self.taken()
        self.host.say(text, voice=True)

    def hear(self):
        if self.host.session:
            self.host.session.hear()

    def misheard(self):
        if self.doubt:
            self.resume()
        elif self.host.session:
            self.host.session.misheard()

    def say(self, text, voice):
        self.host.say(text, voice)

    def event(self, e):
        kind = e["type"]
        if kind == "level":
            if self.held == "talking":
                if not self.recording:
                    self.recording = True
                    self.tell()
                self.host.send(dict(type="mic.level", level=e["level"]))
        elif kind == "ready":
            self.open = self.enabled
            self.tell()
        elif kind == "others":
            self.other = e["app"]
            self.tell()
        elif kind == "text":
            if self.held == "recognizing":
                missing = self.missing(e, self.since)
                if not self.host.words and self.host.stops(e["text"]):   # not one to wait for Enter
                    self.talked()
                    self.taken()
                    return self.host.stop()
                if e["text"] and not missing:
                    self.spoken = self.since
                    self.host.send(dict(type="mic.text", text=e["text"]))
                self.talked(unclear="cut" if missing else not e["text"])
        elif kind == "words" and self.doubt and re.sub(r"\W", "", e["text"]) == ON:
            self.shown(e)
            self.taken()
            self.resume()
        elif kind == "words" and (answer := self.host.chosen(e["text"], self.onset_at)):
            self.shown(e)
            self.misheard() if self.host.busy() else self.host.understood()   # nothing else was said
            if self.missing(e, self.onset_at):
                self.tell(unclear="cut")
            else:
                if self.boxed:
                    self.taken()
                    self.host.proceed()
                answer()
            if not self.running():
                self._ask()   # what was heard before it
        elif kind == "words" and self.host.stops(e["text"]):
            self.shown(e)
            self._drop()
            self.heard = []   # what was heard before it is not wanted any more, either
            self.taken()
            self.host.stop()
            self.host.understood()
        elif kind == "words" and (self.trying or self.tried) and not self.host.busy():
            self.shown(e)
            self.host.understood()
        else:
            if kind == "error":
                self.broke(e["text"])
            self.on(e)

    def missing(self, e, since):
        """Whether it would be a yes, but its start was not recorded: 不同意 without its first sound is 同意."""
        return bool(e.get("cut") and self.host.chosen(e["text"], since) and self.host.buttons()[1][re.sub(r"\W", "", e["text"])])

    def broke(self, why):
        print("mic:", why, file=sys.stderr, flush=True)
        self.open, self.failed = False, self.enabled
        self.send(listen=False)
        if self.held:
            self.talked(unclear=True)
            self.host.toast("needed", "没能录音", why)

    async def judge(self, texts):
        """See wake.py. The quick model is asked first, if there is one."""
        task = self.host.status.get("task") if self.host.busy() else None
        def call(which):
            return self.host.asker(which, "wake", JUDGE_S, lambda r: self.host.send(dict(type="usage.record", record=r)))
        said = [i for i in self.host.items if i.get("kind") in ("user", "reply", "question")]
        n = next((n for n in reversed(range(len(said))) if said[n]["kind"] == "user"), None)
        last = None if n is None else (said[n]["text"], said[-1]["text"] if n < len(said)-1 else "")
        return await addressed([c for c in map(call, ("quick", "model")) if c], texts, last, task)

    def on_screen(self, nodes, app):
        """What the task sees now, to help with spelling. Without a task: no nodes, None."""
        self.seen = (nodes, app)
        self.spell()

    def spell(self):
        """Tells the recognizer what may be said now. It stays on this computer."""
        nodes, app = self.seen
        self.read_words()
        task = app is not None
        names = choose(nodes, written(self.words, app if task else self.host.front(), task))
        if names != self.names:
            self.names = names
            self.send(names=names)

    def read_words(self):
        """rules\\words.json: { process name: [words] }, "*" for every app. While it is broken the former ones stay."""
        file = Path(self.host.setup.get("home") or "")/"rules"/"words.json"
        try:
            s = file.stat()
            at = (s.st_mtime_ns, s.st_size)
            if at != self.words_at:
                got = json.loads(file.read_text("utf-8-sig"))
                if isinstance(got, dict) and all(isinstance(v, list) and all(isinstance(w, str) for w in v) for v in got.values()):
                    self.words = got
                self.words_at = at
        except FileNotFoundError:
            self.words, self.words_at = {}, None
        except (OSError, ValueError):
            pass

    # ---------- the process ----------

    def serve(self):
        """Start it, or start it anew."""
        if self.serving:
            self.serving.cancel()
        self.proc, self.waiting = None, [dict(mute=self.writing), dict(names=self.names)]
        self.serving = asyncio.ensure_future(self._serve())

    def send(self, **order):
        if self.proc is None:
            self.waiting.append(order)
        else:
            super().send(**order)

    async def _serve(self):
        proc, why = None, "麦克风程序退出了"
        try:
            # The recognizer writes pages of advice to stderr; what matters comes as an "error".
            proc = await asyncio.create_subprocess_exec(*self.ears, stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
                                                        stderr=asyncio.subprocess.DEVNULL, creationflags=0x08000000 if sys.platform == "win32" else 0)   # no window
            self.proc = proc
            for order in self.waiting:
                self.send(**order)
            async for line in proc.stdout:
                self.event(json.loads(line))
        except OSError as err:
            why = f"麦克风程序没能启动：{err}"
        finally:
            if proc and proc.returncode is None:
                proc.kill()
        self.proc, self.waiting = None, []
        if self.enabled or self.held:
            self.event(dict(type="error", text=why))

    async def close(self):
        self.forget()
        self._drop()
        if self.serving:
            self.serving.cancel()
            await asyncio.wait([self.serving], timeout=2)
