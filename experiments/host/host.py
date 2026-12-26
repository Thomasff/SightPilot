"""The core behind the interface: takes what the user does as JSON lines on stdin and tells what happens as JSON lines on
stdout, in the messages of app/web/src/protocol.ts. A few more are only between this and the shell.

Everything runs on one asyncio loop, the desktop on one worker thread of its own.
"""
import asyncio
from collections import deque
from concurrent.futures import Future, ThreadPoolExecutor
import json
import math
import os
from pathlib import Path
import re
import sys
import threading
import time
import traceback

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE), str(HERE.parent/"desktop"), str(HERE.parent/"correction"), str(HERE.parent/"tools")]
from commands import Parser  # noqa: E402
from core import Session, parse_json  # noqa: E402
import drafts  # noqa: E402
from jobs import Jobs  # noqa: E402
from mic import Mic  # noqa: E402
from models import purpose_of  # noqa: E402
import runs as R  # noqa: E402
from skills import MAIN_HEAD  # noqa: E402

IDLE_S = 3        # after "done" a correction still reaches the same task
SPEEDS = 5        # requests the shown speed is taken over
ARM_S = 0.6      # a question must have been there this long before an answer counts, as ARM_MS in app/web/src/ui/armed.ts
PROMPT_S = 0.2    # between two looks whether Windows asks for permission
STAY_S = 5        # our windows stay away this long after a hover, unless the next click comes sooner
TRACES = 20       # conversations whose trace is kept
TEXT_CHARS = 30   # of typed text or a name, in the wording of a step
TOUR = "（用户正在看首次引导，怎么唤出、说话、插话和停下由程序在旁边讲。你照常做任务，不用讲用法。用户问用法时看操作指南。）"
REVIEW_S = dict(quick=3, model=5)   # which model reviews a command, in this order, and how long it may take
CHECKING = "检查命令"
RESULT_CHARS = 1500   # of a job's result, told again in later tasks

ERRORS = {"http-401": ("key", "模型不接受这个密钥，请在设置里检查"), "http-403": ("key", "这个密钥没有使用该模型的权限"),
          "http-402": ("quota", "模型账户余额不足"), "http-429": ("quota", "请求太频繁，或额度用完了"),
          "network:incomplete": ("network", "模型的回答传到一半断了，请检查网络"), "network:stream": ("other", "模型服务答到一半出错了"),
          "invalid": ("other", "模型连续几次的回答都看不懂")}


def error_of(why, after=None):
    kind, text = ERRORS.get(why) or (("network", "连不上模型，请检查网络") if why.startswith("network")
                                     else ("other", f"模型服务出错（{why.removeprefix('http-')}）"))
    return dict(kind=kind, text=f"{text}。{asked(after)}再试" if after else text, canRetry=True)


def asked(after):
    """How long the service asks to wait, see models.after()."""
    return f"模型服务要求等 {f'{math.ceil(after)} 秒' if after < 120 else f'{math.ceil(after/60)} 分钟'}"


def short(text):
    text = " ".join(str(text or "").split())
    return text if len(text) <= TEXT_CHARS else text[:TEXT_CHARS] + "…"


def wording(a, app=""):
    """An action as the user reads it. app: whose window is watched while waiting."""
    do, at = a.get("do"), short(a.get("target") or a.get("name") or "")
    held = f"按住 {a['with']} " if isinstance(a.get("with"), str) else ""
    at = f"“{at}”" if at else "图上的位置"
    file = short(Path(str(a.get("path") or "")).name)
    if do in ("click", "click_at"):
        return held + ("右键点击" if a.get("right") else "双击" if a.get("double") else "点击") + at
    if do == "wait" and "run" in a:
        return "等命令跑完"
    if do == "wait" and "agent" in a:
        return "等后台做完"
    if do == "wait" and a.get("until") == "password":
        return "等你输完密码"
    if do == "wait":
        return f"等 {a.get('s')} 秒" if "until" not in a else {
            "change": f"等 {short(app)} " + ("里选定的区域变化" if a.get("box") else "画面变化") if app else "等画面变化", "ask": f"等：{short(a.get('ask'))}"}.get(a["until"]) or (
            f"等“{short('、'.join(map(str, t)) if isinstance(t := a.get('text'), list) else t)}”" + ("消失" if a["until"] == "gone" else "出现"))
    if do == "look" and a.get("screen"):
        return "截整个屏幕"
    words = {"double": f"双击{at}", "scroll": f"滚动{at}", "hover": f"指向{at}", "drag": f"{held}拖动：{short(a.get('name'))}",
             "select": f"选中“{short(a.get('text'))}”", "type": f"输入“{short(a.get('text'))}”",
             "key": f"按 {a.get('keys')}" + (f" {a['times']} 次" if a.get("times") else ""), "look": "看截图",
             "windows": "看打开了哪些窗口", "unmark": "清掉屏幕上的标注", "end_run": "结束命令", "use": f"切换到“{short(a.get('window'))}”", "open": f"打开“{short(a.get('app'))}”",
             "rule": "删掉一条规则" if "drop" in a else f"记下规则“{short(a.get('what'))}”", "read": f"读取 {file}",
             "list": f"列出 {file}", "search": f"在 {file} 里找“{short(a.get('text'))}”", "restore": f"撤回 {file} 的修改", "write": f"写入 {file}", "edit": f"修改 {file}", "run": f"运行 {short(a.get('command'))}"}
    return words.get(do) or str(do)


def wanted(act, title):
    """What the assistant needs the user to leave to it, by a name they know: the window title mostly ends with the app's."""
    a = act[0] if isinstance(act, list) else act
    return short(a.get("window") or a.get("app") or re.split(r" [-–—] ", title)[-1])


STOP = re.compile(r"(?:你|先|快|请|马上|立刻|赶紧)*(?:停(?:止|下来|下|手)?(?:一下)?)+[吧啊呀]?")


def says_stop(text):
    """Whether words only say to stop, and nothing of what, when or whether: 别停 and 停止播放 are for the model."""
    return bool(STOP.fullmatch(re.sub(r"\W", "", text)))


def past_line(item):
    """One entry of the conversation for the model; None for what it need not know."""
    kind, text = item.get("kind"), str(item.get("text") or "")
    if kind == "user":
        return f"用户{'（语音）' if item.get('voice') else ''}：{text}"
    if kind in ("reply", "question"):
        return f"助手：{text}"
    if kind == "step":
        return f"助手做了：{text}" + ("" if item.get("ok", True) else "（没做成）")
    if kind == "confirm":
        return f"用户{'同意' if item.get('yes') else '不同意'}：{text}"
    if kind == "result":
        files = "；".join(f"{'新建' if f['op'] == 'new' else '删除' if f['op'] == 'deleted' else '修改'}了 {f['path']}" + ("（用户已撤回）" if f["state"] == "restored" else "")
                         for f in item.get("files") or ())
        return "\n".join(x for x in (f"后台“{item['job']}”的结果：{text[:RESULT_CHARS]}" + ("…（后面省略）" if len(text) > RESULT_CHARS else "") if item.get("job") else text, files) if x) or None
    return f"（{text}）" if kind == "notice" else None


FILE_LINK = re.compile(r"\[([^\[\]\n]+)\]\((?:<(?:file:///)?[A-Za-z]:[\\/][^<>\n]*>|(?:file:///)?[A-Za-z]:[\\/](?:[^()\n]|\([^()\n]*\))*)\)")
HALF_LINK = re.compile(r"\[([^\[\]\n]*)\]\((?:[^()\n]|\([^()\n]*\))*(?:\([^()\n]*)?\Z")


def plain(text, half=False):
    """With the names of files alone, for where a link cannot be clicked. half: its end may still be being written."""
    text = FILE_LINK.sub(r"\1", text)
    return HALF_LINK.sub(r"\1", text) if half else text


def card(kind, title, about, detail=None, also=None):
    """A confirmation as the interface shows it, still without its id. also: the text of a third button."""
    return dict(kind=kind, title=title, object=about, yes="同意", no="不同意", **(dict(detail=detail) if detail else {}), **(dict(also=also) if also else {}))


def command_card(command, cwd, why=""):
    fence = "```"
    while fence in command:   # nothing in the command may end the block it is shown in
        fence += "`"
    return "action", "运行这条命令？", cwd, f"{fence}powershell\n{command}\n{fence}" + (f"\n\n**为什么问你**：{why}" if why else "")


class Trace:
    """What the model said and what came of it, in history\\<conversation>\\trace.jsonl: for finding out later what went
    wrong, and for going on with a task that broke off, see left.py. It stays on this computer. Only where there is a
    history: a memory folder elsewhere has none beside it. It used to be in trace\\<conversation>.jsonl."""

    def __init__(self, setup, conversation, task):
        home = Path(setup["home"]).parent if setup.get("home") else None
        self.file, self.task = None, task
        if home and conversation and (home/"history").is_dir():
            try:
                folder = home/"history"/Path(str(conversation)).name
                folder.mkdir(exist_ok=True)
                for p in (home/"trace").glob("*.jsonl"):
                    if (home/"history"/f"{p.stem}.json").exists() and not (home/"history"/p.stem/"trace.jsonl").exists():
                        (home/"history"/p.stem).mkdir(exist_ok=True)
                        p.replace(home/"history"/p.stem/"trace.jsonl")
                self.file = folder/"trace.jsonl"
                with open(self.file, "ab+") as f:
                    if f.tell():
                        f.seek(-1, os.SEEK_END)
                        if f.read() != b"\n":   # cut in the middle of a line
                            f.write(b"\n")
                old = sorted((p for p in (home/"history").glob("*/trace.jsonl") if p != self.file), key=lambda p: p.stat().st_mtime)
                for p in old[:1-TRACES]:
                    p.unlink()
            except OSError:
                self.file = None

    def write(self, e):
        if self.file is None:
            return
        try:
            with open(self.file, "a", encoding="utf8", errors="replace", newline="\n") as f:   # it may hold half an emoji
                f.write(json.dumps({"time": round(1000*time.time()), "task": self.task, **e}, ensure_ascii=False, default=str)+"\n")
                if e["kind"] == "act":   # whatever happens to the computer while it is done, that it was begun is known
                    f.flush()
                    os.fsync(f.fileno())
        except Exception:   # the task matters more
            self.file = None


def where(rects):
    """For the interface: what a mark points at."""
    return dict(boxes=[list(r) for r in rects]) if len(rects) > 1 else dict(rect=list(rects[0]))


def keys(setup):
    """What calls the assistant, as the user has set it, for when they ask."""
    call, hold = setup.get("hotkey"), setup.get("hold")
    if not call or not hold:
        return ""
    twice = f"，也可以双击 {call['key']}、第二下按住" if call["kind"] == "double" else ""
    held = {"key": "是右 Ctrl"+twice, "off": "没有设，按住输入框或麦克风图标也能说"}.get(hold["kind"]) or f"是 {hold['keys']}"
    return f"现在的快捷键：唤出键是{'双击 '+call['key'] if call['kind'] == 'double' else ' '+call['keys']}，按住说话的说话键{held}，双击 Esc 停止。"


class Ui:
    """What one task's executor needs of the interface. Called on worker threads. Once the task is over nothing is asked
    or shown any more."""

    def __init__(self, host, over):
        self.host, self.over = host, over
        self.owner = host.conversation
        self.action = None   # what the checking of a command stands in for

    def allow(self, kind, title, about, detail=None, also=None):
        """Ask the user and wait for as long as they take. True, False, or "also" for the third button."""
        answer = Future()
        self.host.loop.call_soon_threadsafe(self.host.wonder, self.over, card(kind, title, about, detail, also), answer)
        return answer.result()

    def allow_command(self, command, cwd, why=""):
        return self.allow(*command_card(command, cwd, why))

    def checking(self, on):
        """A model is looking at a command. On the loop."""
        if on and self.host.live(self.over):
            self.action = self.host.status.get("action")
            self.host.patch(action=CHECKING)
        elif not on and self.action:
            action, self.action = self.action, None
            if self.host.live(self.over):
                self.host.patch(action=action)

    def shell(self, tools, home=None):
        """See toolkit.Shell. Its models' requests count for the task."""
        h = self.host
        shell = h.jobs.shell(self.owner, tools)
        shell.reviewer.asks = [(which, call) for which, s in REVIEW_S.items() if (call := h.asker(which, "command", s, lambda r: h.note(dict(r, **h.about), self.over)))]
        return shell

    def tools(self):
        return self.host.jobs.tools(self.owner, self)

    def crew(self):
        return self.host.jobs.crew(self.owner)

    def skills(self):
        found = self.host.jobs.skills()
        index = found.index(MAIN_HEAD) if found and self.owner else ""   # without a conversation there is no background
        return "\n\n".join(filter(None, [keys(self.host.setup), index, found.guide_index() if found else ""]))

    def guides(self, app, title):
        """What to tell of a window, see skills.Skills.guides. Asked anew each time: the user may have switched one off."""
        found = self.host.jobs.skills()
        return found.guides(app, title) if found else {}

    def notice(self, text):
        self._later(lambda: self.host.patch(notice=text))

    def mark(self, rect, text, many=None):
        self._later(lambda: self.host.draw(dict(text=plain(text), **where(many or [rect]))))

    def unmark(self):
        self._later(lambda: self.host.send(dict(type="mark.clear")))

    def hold_marks(self, on):
        """Our own action must not make a mark go away as out of date. Let go of even once the task is over."""
        self.host.loop.call_soon_threadsafe(lambda: self.host.send(dict(type="mark.hold", on=on)) if not on or self.host.live(self.over) else None)

    def way(self, points):
        """Have our windows taken off the points. A Future: whether they are."""
        answer = Future()
        self.host.loop.call_soon_threadsafe(self.host.clear_way, self.over, points, answer)
        return answer

    def back(self, way, stay=False):
        """Done with a way, whatever came of it. stay: the pointer rests there."""
        self.host.loop.call_soon_threadsafe(self.host.leave_way, way, stay)

    def _later(self, do):
        self.host.loop.call_soon_threadsafe(lambda: do() if self.host.live(self.over) else None)


class Host:
    """send(message) goes to the interface. desktop: opens executors and watches the user's hands, see Desktop below.
    connect(settings, note) -> Model, or None without a key."""

    def __init__(self, send, desktop, connect, mic=Mic):
        self.send, self.desktop, self.connect = send, desktop, connect
        self.loop = asyncio.get_running_loop()
        self.setup = {}
        self.items, self.workspace, self.target = [], None, None
        self.conversation = None            # its id
        self.session = self.ex = None       # the running task
        self.early = None                   # while a task is being set up: what was said since, [(text, voice)]
        self.typing = False                 # the user is in the input box, or left a draft
        self.words = False                  # there is something in it
        self.over = asyncio.Event()         # the latest task has let go of the desktop; also stands for that task
        self.over.set()
        self.runs = set()
        self.about = {}                     # the task and conversation usage is noted for
        self.commands = R.Runs(self.show_runs, self.run_ended)
        self.parser = Parser()
        self.status = dict(phase="idle")
        self.plan, self.pending = [], None  # pending: words said that may turn out to be a question
        self.confirms = []                  # (message, Future)
        self.decided = 0                    # answered since the last time none was open
        self.asked = (None, 0.0)            # what buttons() last found, and since when
        self.words_at = None                # when the user began what is in the box, by voice or by hand
        self.draft = None                   # a confirmation shown while the model still writes it: cannot be answered
        self.telling = None                 # what the assistant is still writing to the user, see told()
        self.last_told = ""                 # what it told them last since they spoke
        self.ways = {}                      # id -> Future, until the executor is done with it
        self.kept = None                    # (id, timer) of the way a hover left open
        self.unsure = []                    # what was heard and may not have been meant for the assistant: not told yet
        self.heard_at = None                # the status before that
        self.held_voice = False             # whether all of status["held"] was heard
        self.wanted = ""                    # what the task waits for the user to leave to it
        self.uncovered_to = None            # the action shown before Windows asked for permission
        self.speeds = deque(maxlen=SPEEDS)
        self.last_id = 0
        self.unread = False                 # the user said something the assistant has not understood yet
        self.changed = None                 # under which the main agent's changes to files are kept: the task
        self.jobs = Jobs(self)
        self.mic = mic(self)

    # ---------- what the user does ----------

    def busy(self):
        return self.session is not None or self.early is not None

    def live(self, over):
        """Whether the task that over stands for is still running."""
        return self.over is over and self.busy()

    def handle(self, m):
        kind, s = m.get("type"), self.session
        if kind == "setup":
            gone = {*self.setup.get("trustedDirs", ())} - {*m["trustedDirs"]} if "trustedDirs" in m else ()
            self.setup.update({k: v for k, v in m.items() if k != "type"})
            self.jobs.distrust(gone)
            if m.get("mic"):
                self.mic.setup(m["mic"])
            self.jobs.sweep()
        elif kind in ("mic.anyway", "mic.near", "mic.talk", "mic.restart"):
            self.mic.handle(m)
        elif kind == "conversation":
            # The shell only opens another one when it takes us for idle: the task is done and only still open for a
            # correction, or waits for what goes on without it, or was just now begun by the background.
            other = m.get("id") != self.conversation
            if self.session and (self.status.get("outcome") or other):
                self.session.stop("left")
            elif self.early is not None and other:
                self.early = None
            if not self.busy():
                self.jobs.hold(False)
                self.items, self.workspace = list(m.get("items") or []), m.get("workspace")
                self.conversation = m.get("id")
                self.status = dict(phase="idle")   # nothing more is told of the task before
                self.jobs.opened()
                self.understood()
        elif kind.startswith(("job.", "file.")):
            self.jobs.handle(kind, m)
        elif kind == "target":
            self.target = m.get("hwnd")
            if not self.session:
                self.mic.spell()
        elif kind == "say":
            self.say(str(m.get("text") or "").strip())
        elif kind == "input":
            focused, text = bool(m.get("focused")), bool(m.get("text"))
            self.mic.box(focused, text)
            self.input(focused, text)
        elif kind == "confirm":
            self.decide(m.get("id"), bool(m.get("yes")) and ("also" if m.get("also") else True))
        elif kind == "run.end":
            if run := self.commands.get(m.get("id")):
                self.later(self.commands.end(run, "user"))
        elif kind == "way.clear":
            self.way_clear(m.get("id"), bool(m.get("ok")))
        elif kind == "stop":
            self.jobs.closed = bool(m.get("quitting"))
            self.stop()
            self.jobs.closed = False
        elif kind == "resume":
            self.typing = False
            self.mic.resume()
            if s:
                s.go_on()
        elif kind == "retry" and s:
            s.retry()

    def say(self, text, voice=False):
        if not text:
            return
        if not voice:
            self.typing = self.words = False   # the page empties its box
            answer, self.words_at = self.chosen(text, self.words_at), None
            if answer:
                self.quiet()
                self.proceed()
                return answer()
        if self.stops(text):
            return self.stop()
        self.mic.forget()
        self.jobs.spoke()
        self.unread = True
        self.quiet()
        if not self.busy():
            return self.start(text, voice)
        self.said(text, voice)
        if self.session is None:
            self.early.append((text, voice))
        elif self.asking():   # words are no answer to a confirmation; they are taken up after it
            held = self.status.get("held")
            self.patch(held=f"{held}\n{text}" if held else text)
            self.held_voice = voice and (self.held_voice or not held)
        else:
            self.session.say(text, voice)

    def stops(self, text):
        """Whether words are to do what the button for stopping does. Without anything it would stop they are a wish like any
        other: it may be the music."""
        crew = self.jobs.here()
        return says_stop(text) and (self.status["phase"] not in ("idle", "done") or bool(crew and crew.live()))

    def proceed(self):
        """The user answered from the box: the task need not wait for them to have left it."""
        if self.session:
            self.session.go_on()
            self.desktop.free()

    def asking(self):
        """Whether the main task waits for a confirmation."""
        return any(job is None for *_, job in self.confirms)

    def buttons(self):
        """What is asked of the user, and what they can say or write in place of pressing a button: just what stands on it."""
        if self.confirms:
            c = self.confirms[0][0]
            return c["id"], {c["no"]: False, c["yes"]: True, **({c["also"]: "also"} if "also" in c else {})}
        jobs = self.jobs.shown or ()
        j = next((j for j in jobs if j["state"] == "offer"), None)
        if j and j["conversation"] == self.conversation and (not self.busy() or self.status.get("waiting")) and not any("question" in j for j in jobs):
            return (j["conversation"], j["id"]), {"先不用": False, "继续": True}
        return None, {}

    def asks(self):
        """Something else may be asked now."""
        which = self.buttons()[0]
        if which != self.asked[0]:
            self.asked = which, self.loop.time()

    def chosen(self, text, since):
        """What to do about words that are just what stands on a button; None for all others. since: when the user began
        them. They must have had the question before their eyes by then, as for the mouse."""
        which, answers = self.buttons()
        words = re.sub(r"\W", "", text)
        if words not in answers or since is None or which != self.asked[0] or since < self.asked[1]+ARM_S:
            return None
        yes = answers[words]
        if self.confirms:
            return lambda: self.decide(which, yes)
        return lambda: self.jobs.handle("job.go", dict(conversation=which[0], id=which[1], yes=yes))

    def quiet(self):
        """Nothing is changed in the background while the user speaks or writes, nor before their words are understood.
        A caret in the empty box does not count: only the main task takes the keyboard away from there."""
        self.jobs.hold(self.words or bool(self.mic.held) or self.unread)

    def listening(self):
        """The user began to speak."""
        self.unread = True
        self.quiet()

    def understood(self):
        self.unread = False
        self.quiet()

    def input(self, focused, words):
        if words and not self.words:
            self.words_at, self.mic.spoken = self.mic.spoken or self.loop.time(), None
        self.typing, self.words = focused or words, words
        self.hold()

    def hold(self):
        """Nothing goes on while the user is in the box, left a draft or holds to talk."""
        s, busy = self.session, self.typing or bool(self.mic.held)
        self.quiet()
        if s is None:
            return
        if busy:
            self.desktop.halt()
        s.compose(busy)
        if not s.paused:   # nothing under way to hold
            self.desktop.free()
        elif self.status.get("phase") == "paused":
            if not busy:
                self.patch(pause=dict(why="touched"))
            elif (self.status.get("pause") or {}).get("why") == "touched":   # by the very key that opened the box
                self.patch(pause=dict(why="typing"))

    def stop(self):
        self.jobs.stop()
        if self.session:
            self.session.stop()   # told through on()
        elif self.early is not None:
            self.early = None
            self.understood()
            self.item(kind="notice", text="已停止")
            self.ended("stopped")
        elif self.status["phase"] == "error":   # no task came of it
            self.patch(phase="idle", task=None, error=None)

    def decide(self, ident, yes):
        if not self.confirms or self.confirms[0][0]["id"] != ident:
            return
        c, answer, job = self.confirms.pop(0)
        self.decided += 1
        self.put(job[0] if job else self.conversation, kind="confirm", text=f"{c['title']}（{c['object']}）" if c["object"] else c["title"], yes=bool(yes))
        self.show_confirms()
        answer.set_result(yes)
        if job or self.asking():
            return
        held = self.status.get("held")
        self.patch(phase="working", held=None)
        if held and self.session:
            self.session.say(held, self.held_voice)

    def show_confirms(self):
        self.asks()
        if not self.confirms:
            self.decided = 0
        self.send(dict(type="confirms", confirms=[c for c, *_ in self.confirms] or ([self.draft] if self.draft else []), done=self.decided))

    def drafted(self, over, ex, raw):
        """The reply being written so far. What it will ask the user about is shown at once."""
        if not self.live(over) or self.confirms or not hasattr(ex, "preview"):
            return
        a = drafts.written(raw)
        if a and a["do"] == "run" and self.reviewing():   # it may turn out not to be asked about
            return
        try:
            what = a and (command_card(a["command"], a.get("cwd", "")) if a["do"] == "run" and "command" in a else ex.preview(a))
        except (OSError, ValueError):   # no such path can be; the action itself will say so
            what = None
        if what:
            c = dict(card(*what), id=self.draft["id"] if self.draft else self.next_id("c"), draft=True)
            if c != self.draft:
                self.draft = c
                self.show_confirms()

    def told(self, over, ex, raw):
        """The reply being written so far. What it tells the user is shown at once, where the whole of it will be."""
        if not self.live(over) or not hasattr(ex, "spot"):
            return
        m = drafts.said(raw)
        if not m or self.last_told.startswith(m["text"].strip()):   # the fast layer may say the same again
            return
        if self.telling is None:
            try:
                rects = ex.spot(m)
            except (ValueError, TypeError, AttributeError):   # written in a way only the whole of it can be judged by
                rects = None
            self.telling = dict(rects=rects)
            if rects:
                self.telling["id"] = self.next_id("m")
                self.send(dict(type="mark.clear"))
        t = self.telling
        if m["text"] == t.get("text"):
            return
        t["text"] = m["text"]
        if t["rects"]:
            self.send(dict(type="mark", mark=dict(id=t["id"], text=plain(m["text"], half=True), draft=True, **where(t["rects"]))))
        elif t["rects"] is not None:
            self.patch(reply=m["text"], writing=True)

    def undraft(self):
        """Nothing came of it."""
        if self.draft:
            self.draft = None
            self.show_confirms()
        self.untell()

    def untell(self, then=None):
        t, self.telling = self.telling, then
        if t and t.get("id"):
            self.send(dict(type="mark.clear", id=t["id"]))
        if self.status.get("writing"):
            self.patch(reply=None, writing=None)

    def withdraw(self, which):
        """Take back the questions of jobs that ended. which((conversation, id)) -> bool."""
        gone = [x for x in self.confirms if x[2] and which(x[2])]
        if gone:
            self.confirms = [x for x in self.confirms if x not in gone]
            for _, answer, _ in gone:
                answer.set_result(False)
            self.show_confirms()

    def wonder(self, over, c, answer, job=None):
        """See Ui.allow(). job: (conversation, id) of the one in the background that asks, not bound to a task."""
        if job:
            c["id"] = self.next_id("c")
            self.confirms.append((c, answer, job))
            self.show_confirms()
            return self.toast("needed", "需要你确认", c["title"])
        if not self.live(over):
            return answer.set_result(False)
        draft, self.draft = self.draft, None
        c["id"] = draft["id"] if draft and draft["title"] == c["title"] else self.next_id("c")   # the same card goes on
        self.confirms.append((c, answer, None))
        self.show_confirms()
        self.patch(phase="asking")
        self.toast("needed", "需要你确认", c["title"])

    def draw(self, mark):
        t, self.telling = self.telling, None
        if not (t and t.get("id")):
            self.send(dict(type="mark.clear"))
        self.send(dict(type="mark", mark=dict(mark, id=t and t.get("id") or self.next_id("m"))))   # the same bubble goes on

    # ---------- our windows out of the way of the mouse ----------

    def clear_way(self, over, points, answer):
        """See Ui.way()."""
        if not self.live(over):
            return answer.set_result(False)
        ident = self.next_id("w")
        self.ways[ident] = answer
        self.send(dict(type="way", id=ident, path=[list(p) for p in points]))

    def way_clear(self, ident, ok):
        answer = self.ways.get(ident)
        if answer is None:   # too late: nobody waits for it any more
            if ok:
                self.send(dict(type="way.done", id=ident))
        elif not answer.done():
            answer.set_result(ok)

    def leave_way(self, answer, stay):
        """See Ui.back(). After a hover our windows stay away until the next click there: a window coming back under the
        pointer would end the hover, and the click aimed at what it showed would be refused as changed."""
        ident = next((i for i, a in self.ways.items() if a is answer), None)
        self.ways.pop(ident, None)
        if ident is None or not answer.done() or not answer.result():
            return
        self.end_stay()
        if stay and self.status["phase"] == "working":
            self.kept = ident, self.loop.call_later(STAY_S, self.end_stay)
        else:
            self.send(dict(type="way.done", id=ident))

    def end_stay(self):
        if self.kept:
            (ident, timer), self.kept = self.kept, None
            timer.cancel()
            self.send(dict(type="way.done", id=ident))

    # ---------- commands ----------

    def reviewing(self):
        """Whether commands are reviewed; else the user is asked about each."""
        return self.setup.get("commands") != "ask"

    def show_runs(self):
        """The commands in the background, sent whole like the confirmations."""
        self.send(dict(type="runs", runs=[dict(id=r.id, command=R.brief(r.command), startedAt=r.at, reads=r.reads) for r in self.commands.live() if r.away]))

    def run_ended(self, run):
        """One in the background came to its end. It is noted in the conversation it belongs to, open or not."""
        if getattr(run, "noted", None):
            self.later(self.jobs.noted(run))
        how = {"user": "已按你的要求结束", "model": "助手结束了它", "stop": "随任务停止"}.get(run.ended_by) or f"跑完了，退出码 {run.code}"
        if run.ended_by == "exit":
            return
        text = f"后台命令{how}：{R.brief(run.command)}（用时 {R.span(run.seconds())}）"
        item = dict(kind="notice", text=text, id=self.next_id("i"), at=self.now())
        if run.owner == self.conversation:
            self.items.append(item)
        self.send(dict(type="item", item=item, conversation=run.owner))
        if not run.ended_by and not self.busy():
            self.toast("done", "命令跑完了", R.brief(run.command))

    def later(self, todo):
        task = asyncio.ensure_future(todo)
        self.runs.add(task)
        task.add_done_callback(self.runs.discard)

    def asker(self, which, purpose, seconds, note):
        """An async call (messages) -> text of the "quick" or the main "model", None without one. For short questions."""
        model = self.connect(dict(self.setup, model=self.setup.get(which)), lambda r: note(dict(r, quick=which == "quick")))

        async def ask(messages):
            return (await asyncio.wait_for(model.ask(messages, "off", purpose=purpose), seconds))["raw"]
        return model and ask

    # ---------- a task ----------

    def start(self, text, voice=False, left=None, **job):
        """job: with an opening it is a job in the background that starts it, see core.Session. left: goes on with this one,
        see left.py. It stays the same task, so that what was changed before it broke off is listed at the end, too."""
        before, over = self.over, asyncio.Event()
        at, ident = (left.at, left.task) if left else (self.now(), self.next_id("t"))
        if left:
            job = dict(opening=left.opening(), words=left.words)
        about = dict(task=ident, conversation=self.conversation)
        self.about = about
        model = self.connect(self.setup, lambda r: self.note(dict(r, **about), over))
        if not model:
            self.understood()
            self.status = dict(phase="error", task=text, error=dict(kind="key", text="还没有填模型密钥", canRetry=False))
            return self.tell_status()
        past = [x for i in self.items if (not left or i.get("at", 0) < at) and (x := past_line(i))]
        if self.workspace:
            past.append(f"（这个对话的工作区：{self.workspace}）")
        if (gone := self.jobs.take_left()) and not left:
            past.append(gone.brief())
        if not job and self.setup.get("tour"):
            past.append(TOUR)
            job = dict(tour=True)
        self.over, self.early = over, []
        self.plan, self.pending = [], None
        self.speeds.clear()
        self.changed = ident
        if "opening" not in job:
            self.said(text, voice)
        self.status = dict(phase="working", task=text, startedAt=self.now(), tokens=dict(input=0, output=0, cached=0, cachedOf=0))
        self.tell_status()
        run = asyncio.create_task(self.run(text, voice, past, model, before, over, ident, at, left, **job))
        self.runs.add(run)
        run.add_done_callback(self.runs.discard)

    async def run(self, text, voice, past, model, before, over, task, at, left, opening="", words=(), accepted=None, tour=False):
        s = ex = None
        try:
            await before.wait()   # the task before this one may still be ending its last action
            if not self.live(over):
                return
            ex = await self.desktop.open(Ui(self, over), self.target, self.setup, model)
            if not self.live(over):   # stopped meanwhile
                return
            trace = Trace(self.setup, self.conversation, task)
            trace.write(dict(kind="again") if left else dict(kind="start", at=at, text=text, voice=voice, **(dict(opening=opening, words=list(words)) if opening else {})))
            def heard(kind, e):
                if kind == "act" and ex.d.hwnd:
                    e = dict(e, window=ex.name(ex.d.hwnd))
                elif kind == "stop" and self.jobs.closed:   # not the user's stop: it can be gone on with
                    e = dict(e, closing=True)
                trace.write(e)
                if kind == "end":   # the review that may follow needs no desktop
                    over.set()
                self.on(s, kind, e)
            async def ask(messages, think, sink=None):
                if purpose_of(messages) not in ("slow", "fast"):   # nobody is asked about the others
                    return await model.ask(messages, think, sink)
                def hear(raw):
                    self.drafted(over, ex, raw)
                    self.told(over, ex, raw)
                reply = await model.ask(messages, think, drafts.Sink(sink, hear))
                hear(reply.get("raw") or "")
                return reply
            s = Session(text, ex, ask, hook=heard, idle_s=IDLE_S, listen=True, voice=voice,
                        past=past, patient=True, opening=opening, words=words,
                        touched=self.desktop.touched() if opening and hasattr(self.desktop, "touched") else None)
            s.accepted, s.reviews = accepted, not tour
            s.room = (self.setup.get("model") or {}).get("context")
            if left:   # the user wants it, as if they had just asked for it
                s.shared, s.need_slow, s.said = False, "程序中断过，接着做", [dict(msg=None, text=text) for text, _ in left.said]
            if tools := getattr(ex, "tools", None):
                tools.turn = f"{task}.0"
            if self.jobs.here():
                self.jobs.hooks[self.conversation].rules = getattr(ex, "rules_told", lambda: "")
            early, self.early, self.session, self.ex = self.early, None, s, ex
            for more in early:
                s.say(*more)
            self.desktop.watch(s, ex, self.asking)
            if self.typing or self.mic.held:
                self.hold()
            await s.run()
        except Exception as err:
            print(traceback.format_exc(), file=sys.stderr, flush=True)
            if self.live(over):
                self.jobs.find_left(self.conversation)
                self.item(kind="notice", text=f"出错了，任务没能继续（{type(err).__name__}）")
                self.finish("failed")
        finally:
            over.set()
            if reader := getattr(ex, "reader", None):   # it waits for what is being read
                threading.Thread(target=reader.close, daemon=True).start()

    def on(self, s, kind, e):
        """Everything the session logs, turned into what the user sees."""
        if s is not self.session:
            return
        if kind not in ("held", "onset", "misheard", "covered", "uncovered"):
            self.flush(question=kind == "idle" and e["status"] == "waiting")
        if kind in ("call", "stale", "preempted", "kept", "held", "idle"):
            self.undraft()
        if kind in ("understood", "ignored"):
            self.understood()
        elif kind == "misheard":   # a noise, though there may be words before it that are not understood yet
            self.unread = bool(s.inbox or s.latest)
            self.quiet()
        if kind == "call":
            self.look()
        elif kind == "reply":
            self.read(e)
        elif kind == "ignored":
            self.take_back()
        elif kind == "act":
            self.look()
            self.patch(action=wording(e["act"]))
        elif kind == "watching":
            title = self.ex.name(self.ex.d.hwnd)
            app = "" if title.startswith("（") else wanted(e["act"], title)   # a private one, see executor.name()
            self.patch(action=wording(e["act"], app), waiting="agent" in e["act"] or None)
            self.waited = self.status.get("action")
        elif kind == "noticed":
            self.patch(action="看到变化了，等它停下来" if e["on"] else self.waited)
        elif kind == "mail":
            self.patch(outcome=None, endedAt=None, **(dict(phase="working") if self.status["phase"] == "done" else {}))
        elif kind == "onset":
            self.listening()
        elif kind in ("offer", "offered"):
            self.jobs.offer(kind == "offer")
            self.patch(waiting=kind == "offer" or None)
        elif kind == "covered":
            self.uncovered_to = self.status.get("action")
            self.patch(action="等你处理 Windows 的权限确认")
            if e["act"] and (self.setup.get("notify") or {}).get("needed"):   # the bar cannot be seen now, only heard
                self.desktop.chime()
        elif kind == "uncovered":
            self.patch(action=self.uncovered_to)
            if e["act"]:
                text = f"刚才 Windows 的权限确认，可能来自这一步：{wording(e['act'])}"
                self.patch(notice=text)
                self.tell(dict(kind="notice", text=text, id=self.next_id("i"), at=self.now()))
        elif kind == "away":
            self.wanted = wanted(e["act"], self.ex.name(self.ex.d.hwnd))
            self.patch(phase="paused", pause=self.why())
        elif kind == "taking":
            self.patch(phase="working", pause=None)
        elif kind == "acted":
            self.step(e["ok"])
        elif kind == "watched":
            ok = e["end"] in ("met", "already", "moving")
            self.step(ok, self.waited)
            self.patch(waiting=None, action="等到了，在想下一步" if ok else "在想下一步")   # it would look stuck otherwise
        elif kind == "mark":
            self.pending = (e.get("text") or "", len(self.ex.marks))
        elif kind == "grab":
            self.patch(phase="paused", pause=dict(why="typing" if s.typing else "touched"))
        elif kind == "awaiting":
            self.patch(phase="paused", pause=dict(why="changed"))
        elif kind == "resume":
            self.patch(phase="working", pause=None)
            if self.mic.doubt:
                self.mic.show_doubt()
        elif kind == "failed":
            self.patch(notice=f"{asked(e['after'])}，到时自动重试" if e.get("after") else "模型没有回应，正在重试")
        elif kind == "retry":
            self.patch(phase="working", error=None)
        elif kind == "user":
            self.last_told = ""
            self.untell(dict(rects=None))   # what still comes of a reply under way is out of date
            if tools := getattr(self.ex, "tools", None):
                tools.turn = f"{self.changed}.{s.version}"
            self.patch(phase="paused" if s.paused else "working", question=None, error=None, reply=None, writing=None, outcome=None, endedAt=None,
                       **({} if s.paused else dict(pause=None)))
        elif kind == "idle":
            self.idle(e["status"], e.get("why"), e.get("after"))
        elif kind == "stop":
            if not self.status.get("outcome"):
                self.item(kind="notice", text="已停止")
            self.jobs.stop()
            self.later(self.commands.stop(self.conversation))   # before the end: the shell may be waiting for that to quit
            self.finish("stopped")
        elif kind == "leave":
            self.finish(None)
        elif kind == "end":
            self.finish("ok" if s.status in ("done", "proposed") else "failed" if s.status != "ignored" else None)

    def idle(self, status, why, after=None):
        if status == "error":
            self.patch(phase="error", error=error_of(why, after) if why else self.status.get("error"), notice=None)
            self.toast("needed", "任务停下了", self.status["error"]["text"])
        elif status == "waiting":
            self.patch(phase="asking")
            self.toast("needed", "等你回答", plain((self.status.get("question") or {}).get("text") or ""))
        elif status in ("done", "proposed"):
            self.ended("ok")

    def finish(self, outcome):
        """The task is over for the user; the review of what to remember may still follow."""
        self.flush()
        self.settle()
        self.mic.forget()
        self.mic.on_screen((), None)
        self.session = self.early = None
        if hasattr(self.ex, "crew"):
            self.ex.crew = None   # it may still be waiting, and must not take a message with it
        self.end_stay()
        self.desktop.unwatch()
        self.undraft()
        mine = [x for x in self.confirms if x[2] is None]
        for _, answer, _ in mine:
            answer.set_result(False)
        if mine:
            self.confirms = [x for x in self.confirms if x[2]]
            self.show_confirms()
        self.understood()
        self.report()
        self.jobs.ended()
        if outcome is None and not self.status.get("outcome"):   # the words were not meant for the assistant: as if nothing had been
            self.status = dict(phase="idle")
            return self.tell_status()
        self.ended(outcome)

    def report(self):
        """The files the main agent changed since this was last done, for the user to look at and take back."""
        if self.changed and (files := self.jobs.files(self.conversation, self.changed)):
            self.item(kind="result", files=files)

    def ended(self, outcome):
        if self.status.get("outcome"):
            return
        self.report()
        self.patch(phase="done", outcome=outcome, endedAt=self.now(), **dict.fromkeys(
            ("action", "target", "say", "notice", "pause", "question", "error", "held", "waiting")))
        crew = self.jobs.here()
        if outcome != "stopped" and not (outcome == "ok" and crew and crew.live()):   # what was asked for is not done yet
            self.toast("done", "做完了" if outcome == "ok" else "没能做完", self.status.get("task") or "")

    # ---------- telling the interface ----------

    def at_work(self):
        """A task that would go on by itself, not one that waits for the user."""
        return self.session is not None and not self.session.resting and not self.asking() and self.status["phase"] in ("working", "paused")

    def why(self):
        """Why the task does not go on; None when it does."""
        s = self.session
        return dict(why="typing" if s.typing else "touched") if s.paused else dict(why="away", app=self.wanted) if s.barred else None

    def unpause(self):
        if self.status["phase"] == "paused":
            why = self.why()
            self.patch(phase="paused" if why else "working", pause=why)

    def said(self, text, voice):
        """Words of the user. Those from the open microphone are told once the assistant took them as meant for it."""
        item = dict(kind="user", text=text, **(dict(voice=True) if voice else {}), id=self.next_id("i"), at=self.now())
        if voice:
            if not self.unsure:
                self.heard_at = self.status
            return self.unsure.append(item)
        self.settle()
        self.tell(item)

    def settle(self):
        items, self.unsure = self.unsure, []
        for item in items:
            self.tell(item)

    def take_back(self):
        """They were meant for someone else: all is as before them."""
        self.unsure = []
        self.mic.tell(ignored=True)
        if self.busy() and self.heard_at["phase"] in ("asking", "error", "done"):
            self.patch(**{k: self.heard_at.get(k) for k in ("phase", "question", "error", "reply", "outcome", "endedAt")})

    def front(self):
        """The app the user is at, by the name of its process."""
        return self.desktop.app(self.target) if self.target else ""

    def look(self):
        d = self.ex.d.hwnd
        self.mic.on_screen(getattr(self.ex, "nodes", ()), self.ex.app(d) if d else "")
        self.patch(phase="paused" if self.session.paused else "working", notice=None,
                   target=dict(title=self.ex.name(d), app=self.ex.app(d)) if d else None)

    def read(self, e):
        obj = parse_json(e.get("raw"))
        if not isinstance(obj, dict):
            return
        if e.get("layer") == "slow" and e.get("v") == self.session.version and obj.get("ignored") is not True:
            self.settle()
        change = {}
        if isinstance(obj.get("plan"), list):
            self.plan = [str(x) for x in obj["plan"]]
        if self.plan:
            i = obj["step"] if type(obj.get("step")) is int else 1 if "plan" in obj else (self.status.get("step") or {}).get("index", 1)
            i = min(max(i, 1), len(self.plan))
            change["step"] = dict(index=i, total=len(self.plan), title=self.plan[i-1])
        if isinstance(obj.get("say"), str) and obj["say"].strip():
            change["say"] = obj["say"].strip()
        if change:
            self.patch(**change)

    def step(self, ok, text=None):
        d = self.ex.d.hwnd
        self.item(kind="step", text=text or self.status.get("action") or "", ok=ok, **(dict(app=self.ex.app(d)) if d else {}))

    def flush(self, question=False):
        """What the assistant said last: a question once the task turns out to wait for the answer, else a reply."""
        if not self.pending:
            return
        (text, n), self.pending = self.pending, None
        self.last_told = text.strip()
        marked = any(m.get("placed") not in (None, "text") for m in self.ex.marks[n:])
        if question:
            self.item(kind="question", text=text)
            self.patch(phase="asking", question=dict(text=text), **(dict(reply=None, writing=None) if self.status.get("writing") else {}))
        else:
            self.item(kind="reply", text=text, **(dict(marked=True) if marked else {}))
            if not marked or FILE_LINK.search(text):   # what is drawn on the screen cannot be clicked
                self.patch(reply=text, writing=None)
            elif self.status.get("writing"):
                self.patch(reply=None, writing=None)

    def note(self, r, over):
        """One model request. The figures of its task go up; the record is the shell's to keep."""
        self.send(dict(type="usage.record", record=r))
        if r["input"] is None or self.over is not over or "tokens" not in self.status:
            return
        t = self.status["tokens"]
        if not r.get("quick"):   # another model has its own speed
            self.speeds.append((r["output"] or 0, r["ms"]-(r["firstMs"] or 0)))
        took = sum(ms for _, ms in self.speeds)
        self.patch(tokens=dict(input=t["input"]+r["input"], output=t["output"]+(r["output"] or 0), cached=t["cached"]+(r["cached"] or 0),
                               cachedOf=t["cachedOf"]+(r["input"] if r["cached"] is not None else 0)),
                   **(dict(tps=round(1000*sum(n for n, _ in self.speeds)/took)) if took > 0 else {}))

    def item(self, **item):
        if item["kind"] == "notice":
            self.settle()
        self.tell(dict(item, id=self.next_id("i"), at=self.now()))

    def put(self, conversation, **item):
        """An entry for a conversation, open or not."""
        if conversation == self.conversation:
            return self.item(**item)
        self.send(dict(type="item", item=dict(item, id=self.next_id("i"), at=self.now()), conversation=conversation))

    def refiled(self, conversation, files):
        """Changes to files were taken back or put back."""
        if conversation == self.conversation:
            now = {f["id"]: f for f in files}
            self.items = [dict(i, files=[now.get(f["id"], f) for f in i["files"]]) if i.get("files") else i for i in self.items]
        self.send(dict(type="files", conversation=conversation, files=files))

    def tell(self, item):
        self.items.append(item)
        self.send(dict(type="item", item=item, conversation=self.conversation))

    def patch(self, **change):
        new = {k: v for k, v in {**self.status, **change}.items() if v is not None}
        if new != self.status:
            self.status = new
            if new["phase"] != "working":   # the user needs the bar now
                self.end_stay()
            self.tell_status()

    def tell_status(self):
        """With the conversation: one that only waits may be left, and what is still said of it is not for the next."""
        self.send(dict(type="status", status=self.status, conversation=self.conversation))

    def toast(self, what, title, text):
        if (self.setup.get("notify") or {}).get(what):
            self.send(dict(type="toast", title=title, text=text))

    def next_id(self, kind):
        self.last_id += 1
        return f"{kind}{self.now():x}-{self.last_id}"

    @staticmethod
    def now():
        return round(1000*time.time())

    async def close(self):
        self.jobs.closed = True
        self.stop()
        self.desktop.halt()
        await self.jobs.close()
        await asyncio.gather(self.mic.close(), self.commands.close())   # the shell asked the user before, if any run
        self.parser.close()
        await asyncio.wait_for(self.over.wait(), 5)


class Desktop:
    """The real one. Hooks and the desktop thread start with the first task."""

    def __init__(self):
        import desk
        import hands
        import executor
        import office
        import windows
        self.desk, self.hands, self.executor, self.office, self.windows = desk, hands, executor, office, windows
        self.pool = self.base = self.watching = self.guard = None
        self.apps, self.primed, self.let_go = windows.Apps(), None, 0.0
        self.apps.warm()

    async def open(self, ui, target, setup, model):
        loop = asyncio.get_running_loop()
        if self.pool is None:
            self.pool, self.base = ThreadPoolExecutor(1), self.desk.Desk()
            await loop.run_in_executor(self.pool, self.base.start)
        private = self.office.real.PRIVATE if setup.get("guard", True) else ()
        self.base.me = self.desk.ME if private else ""
        mine = {os.getpid(), *setup.get("pids", ())}
        self.windows_of = mine
        if not self.windows.alive(target) or self.desk.pid_of(target) in mine:
            target = self.windows.front_window(mine)
        else:
            target = self.windows.main_of(target)   # an open menu may have been in front
        tools = home = None
        if setup.get("home"):
            home = Path(setup["home"])
            home.mkdir(parents=True, exist_ok=True)
            tools = ui.tools()

        async def judge(messages, think):
            return await model.ask(messages, think, purpose="aim")
        ex = self.executor.LiveEx(self.pool, self.base, target, ui, tools, home, judge, self.apps, mine, private,
                                  ui.shell(tools) if tools else None, ui.crew() if tools else None, ui.skills(), ui.guides)
        if self.primed != (model.url, model.name):
            self.primed = (model.url, model.name)
            asyncio.ensure_future(self.office.prime(judge))
        self.desk.HALT.clear()
        return ex

    def app(self, hwnd):
        return self.desk.exe_of(hwnd) if self.windows.alive(hwnd) else ""

    def watch(self, session, ex, asking):
        """asking(): whether a confirmation is open. The user may look around before they decide."""
        def touched(kind, info):
            if asking():
                return self.free()
            session.grab(ex.touch(kind, info), ex.elsewhere(kind, info))
            if not session.paused:   # resting: the user's hands are their own, ours are free again
                self.free()
        self.watching = self.hands.Hands(asyncio.get_running_loop(), touched, session.stop, None,
                                         lambda point: self.windows.is_mine(point, self.windows_of)).start()
        self.guard = asyncio.ensure_future(self.prompts(session))

    async def prompts(self, session):
        """Have the session know of Windows' permission prompts."""
        while True:
            session.cover(self.windows.asking_permission())
            await asyncio.sleep(PROMPT_S)

    @staticmethod
    def chime():
        import winsound
        try:
            winsound.PlaySound("SystemExclamation", winsound.SND_ALIAS | winsound.SND_ASYNC)
        except RuntimeError:   # no sound device
            pass

    def touched(self):
        """When the user last used the computer (monotonic), None if the last input was that of the task before."""
        at = self.windows.last_input()
        return at if at > self.let_go+0.5 else None

    def unwatch(self):
        if self.watching:
            self.watching.close()
            self.watching = None
        if self.guard:
            self.guard.cancel()
            self.guard = None
        self.halt()   # nothing of the ended task may still be typed; the next one lifts this
        self.let_go = time.monotonic()

    def halt(self):
        self.desk.HALT.set()

    def free(self):
        self.desk.HALT.clear()


def connector():
    """Models from the settings the shell sends: model = {url, name, key}."""
    import httpx
    from models import Model
    # The user pauses for longer than the 5 s a connection is kept by default; DeepSeek closes it after 60.
    limits = httpx.Limits(max_connections=100, max_keepalive_connections=20, keepalive_expiry=55)
    client = httpx.AsyncClient(timeout=120, follow_redirects=False, trust_env=False, limits=limits)

    def connect(setup, note):
        m = setup.get("model") or {}
        return Model(client, m["url"], m["key"], m["name"], note) if m.get("key") else None
    return connect


async def main():
    out, sys.stdout = sys.stdout.buffer, sys.stderr   # nothing else may write between the messages
    lock, gone = threading.Lock(), threading.Event()

    def send(m):
        with lock:
            try:
                out.write((json.dumps(m, ensure_ascii=False)+"\n").encode("utf8", "replace"))
                out.flush()
            except OSError:
                if not gone.is_set():
                    raise   # else the shell crashed: nobody reads, but commands still have to be ended
    loop, lines = asyncio.get_running_loop(), asyncio.Queue()

    def read():
        for line in sys.stdin.buffer:
            loop.call_soon_threadsafe(lines.put_nowait, line)
        gone.set()
        loop.call_soon_threadsafe(lines.put_nowait, None)
    threading.Thread(target=read, daemon=True).start()
    host = Host(send, Desktop(), connector())
    host.parser.warm()
    send(dict(type="ready"))
    while (line := await lines.get()) is not None:   # the shell is gone once stdin ends
        try:
            host.handle(json.loads(line.decode("utf-8-sig")))
        except Exception:   # one bad message must not end the task
            print(traceback.format_exc(), file=sys.stderr, flush=True)
    await host.close()


if __name__ == "__main__":
    asyncio.run(main())
    os._exit(0)   # a worker thread may still be in a system call
