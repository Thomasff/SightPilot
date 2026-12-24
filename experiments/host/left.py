"""A task of the main agent that was not done when the core broke down or the app was closed. It is read back from the trace,
see host.Trace: that is written as things happen, and before each action, so there is nothing more to keep. What the model
gets to go on with is what it gets once a long context was summed up: the user's words, its last plan, what was done, and the
window as it is now. The views of before are out of date."""
import json
from pathlib import Path

from core import READING, parse_json

MAIN = "main"     # stands for the main task where jobs have an id
LINE = 1500       # characters of one action with its result
STORY = 12000     # of all of them, the latest; what the user said and the plan come on top


def read(file):
    """The latest task in a trace if it was not done, else None. Jobs write into the same file."""
    try:
        lines = Path(file).read_bytes().split(b"\n")
    except OSError:
        return None
    tasks, last = {}, None
    for line in reversed(lines):   # the review of a task may be noted after the next one began: only a start tells which is the latest
        try:
            e = json.loads(line)
            kind, task = e["kind"], e["task"]
        except (ValueError, KeyError, TypeError):   # cut in the middle
            continue
        tasks.setdefault(task, []).append(e)
        if kind in ("start", "again") and last is None:
            last = task
            if ended(tasks[task]):
                return None
        if kind == "start" and task == last:
            return Left(tasks[task][::-1])
    return None


def ended(entries):
    """Whether nothing was left to do. entries: the latest first."""
    for e in entries:
        kind = e["kind"]
        if kind == "leave" or kind == "stop" and not e.get("closing") or kind == "end" and e["status"] != "stopped":
            return True
        if kind == "idle":
            return e["status"] in ("done", "proposed")
        if kind in ("call", "user", "mail", "act"):
            return False
    return False


class Left:
    """entries: all of one task, the oldest first."""

    def __init__(self, entries):
        first = entries[0]
        self.task, self.at, self.title = first["task"], first["at"], first["text"]
        self.words = []      # of the user
        self.said = []       # the same as told to the model, see core.Session.said
        self.lines = []      # what happened, in its order: [text, whether it always stays]
        self.act = None      # begun, with no result noted
        self.window = ""     # where the last action was
        self.new = []        # words no reply took up yet
        self.asked = False   # and the user has not answered
        plan = summary = mark = None
        step = 0
        for e in entries:
            kind = e["kind"]
            if kind == "start" and e.get("opening"):   # the background began it
                for w in e["words"]:
                    self.say(w)
                self.add(e["opening"])
            elif kind in ("start", "user"):
                self.new.append(self.say(e["text"], e.get("voice")))
                self.asked = False
            elif kind == "ignored":   # they were not meant for us
                for line in self.new:
                    i = next(i for i, x in enumerate(self.said) if x is line)
                    del self.words[i], self.said[i]
                self.lines, self.new = [x for x in self.lines if not any(x is line for line in self.new)], []
            elif kind == "understood":
                self.new = []
            elif kind == "again":
                self.add(self.unknown())
                self.add("（程序中断过一次，之后接着做）")
                self.act = None
            elif kind == "reply":
                o = parse_json(e.get("raw"))
                if isinstance(o, dict) and e.get("layer") == "slow" and isinstance(o.get("plan"), list) and o.get("ignored") is not True:
                    self.lines = [x for x in self.lines if x is not plan]
                    plan, step = self.add("你的意图和计划：" + told({k: o[k] for k in ("intent", "done_when", "plan") if k in o}), True), 0
                elif isinstance(o, dict) and type(o.get("step")) is int:
                    step = o["step"]
            elif kind in ("act", "watching"):
                self.act, self.window = e["act"], e.get("window") or self.window
            elif kind in ("acted", "watched") and self.act:
                self.add(f"{'已执行' if e.get('ok', True) else '未执行'} {told(self.act)}：{e['note']}")
                self.act = None
            elif kind == "mark":
                self.add(f"你告诉用户：{e['text']}")
            elif kind == "agent":
                self.add(e["note"])
            elif kind == "mail":
                self.add(f"后台来的消息：{e['text']}")
            elif kind == "resume" and e["changed"]:
                self.add("用户自己操作了一段")
            elif kind == "idle":
                self.asked = e["status"] == "waiting"
            elif kind == "summarizing":
                mark = self.add("")   # what came before this is what will be summed up
            elif kind == "summarized":
                i = next(i for i, x in enumerate(self.lines) if x is mark)
                old = [x for x in self.lines[:i] if x[1] and x is not summary]
                summary = [f"（更早的内容已换成总结）\n{e['text']}", True]
                self.lines = [*old, summary, *self.lines[i+1:]]
        if plan and step:
            plan[0] += f"，做到第 {step} 步"

    def add(self, text, stays=False):
        self.lines.append([text if stays or len(text) <= LINE else text[:LINE]+"…（后面省略）", stays])
        return self.lines[-1]

    def say(self, text, voice=False):
        self.words.append(text)
        self.said.append(self.add(f"用户{'（语音）' if voice else ''}：「{text}」", True))
        return self.said[-1]

    def unknown(self):
        """An action of which nobody knows whether it was done. One that only looks or waits may as well be done again."""
        if not self.act or self.act.get("do") in READING | {"wait"}:
            return ""
        return f"中断时正在执行 {told(self.act)}，没有记下结果，可能做成了，也可能没有"

    def opening(self):
        """What a task that goes on with this one starts with, see core.Session."""
        out, room, gone = [], STORY, 0
        for text, stays in reversed(self.lines):
            room -= 0 if stays else len(text)
            if not stays and room < 0:
                gone += 1
            elif text:
                out.append(text)
        end = [f"最后在窗口“{self.window}”里"] if self.window else []
        if unknown := self.unknown():
            end.append(f"{unknown}。先看界面判断：做成了就不要再做；看不出来，而重做会有后果的，如发送、提交、付款、删除，先问用户")
        if self.new and len(self.words) > 1:
            end.append("用户最后说的话你还没有照着做")
        if self.asked:
            end.append("你问了用户，还没有回答")
        end.append("界面可能和那时不一样，以当前界面为准。已经做成的不要重做，从没做完的地方接着做")
        return "\n".join(["【接着做】这件事做到一半，程序中断了，现在用户要你接着做。以下是程序的记录，按先后：",
                          *([f"（更早的 {gone} 条省略）"] if gone else []), *reversed(out), "。\n".join(end)+"。"])

    def brief(self):
        """For another task, should the user mean this one."""
        return "（上面最后这件事没做完，程序就中断了" + (f"。{unknown}，要接着做就先看界面" if (unknown := self.unknown()) else "") + "）"


def told(o):
    return json.dumps(o, ensure_ascii=False)
