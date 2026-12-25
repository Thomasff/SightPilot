"""How the assistant runs commands, and the tools a job in the background works with (docs/file-work-design.md). The main
agent takes the commands from here too, see executor.LiveEx."""
import asyncio
from dataclasses import dataclass
import os
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent.parent/"tools"))
from review import Reviewer, Verdict  # noqa: E402
import runs as R  # noqa: E402

POLL_S = 0.05
WAIT_RUN_S = 600
RECHECKS = 2      # a script that changed since its review is reviewed again this often
TAIL_CHARS = 600  # of a command's output, where the user cut in
MAIN_CHARS, JOB_CHARS = 4000, R.OUT_CHARS   # of a command's output: the main agent has less room
RUN_DOC = """{"do":"run","command":"PowerShell 语句","cwd":"工作目录"} 执行命令。系统会自动检查，只有危险或拿不准的才弹窗问用户，所以命令比操作界面更直接可靠时就用它。command 本身就在 Windows PowerShell 5.1 里执行：不要再套一层 powershell -Command，也没有 && 和 ||。只写任务需要的事，不要顺手多做；用户没同意的，不要换个写法再试。名称像密钥或值里带密码的环境变量不会传给命令
命令会改已有的文件时，加 "changes":["完整路径", ...] 写明是哪些，好先存一份原文，用户才能撤回。能用 write、edit 改的就用它们
60 秒没跑完会转到后台接着跑，结果里写明编号和已有的输出。预计很久、不用等结果的（如启动服务），加 "bg":true 直接放到后台。后台的命令跑完会告诉你
{"do":"wait","run":"r1"} 等后台的命令跑完，最多 10 分钟，用户说话会提前返回；要单独用
{"do":"end_run","run":"r1"} 结束后台的命令。只在用户要求，或输出表明它卡住时用；用户补充信息不是结束它的理由"""


@dataclass
class Shell:
    """How a task runs commands. runs: those of the whole app; owner: the conversation. review() -> bool: whether they are
    reviewed, as opposed to each being asked about. out: the folder for output too long to be told, or None."""
    runs: R.Runs
    reviewer: Reviewer
    owner: str
    review: object
    out: Path = None


async def unless(todo, stopped):
    """What the coroutine returns, or None if stopped() before."""
    task = asyncio.ensure_future(todo)
    try:
        while not task.done():
            if stopped():
                return None
            await asyncio.wait({task}, timeout=POLL_S)
        return task.result()
    finally:
        task.cancel()


class Commands:
    """For what has shell, tools, ui_ (allow_command, checking), private and rules_told(). who: "" for the main agent, else the
    id of the job: each hears only of the commands it started."""
    who, most = "", MAIN_CHARS

    async def run(self, a, words, may_start, stopped, leave=lambda: False):
        """The run action: (ok, note, info for the log). may_start(words): see core.Session.may_start. stopped(): the user cut
        in. leave(): something else needs looking at, so once it runs it goes on in the background."""
        s, command, names = self.shell, a.get("command"), a.get("changes") or []
        if not a.get("cwd"):   # models leave it out, and do so again unless told
            return False, "没有执行：缺 cwd，写明在哪个文件夹里运行，要在能写的位置里", {}
        if not (isinstance(command, str) and command and isinstance(a["cwd"], str) and a.get("bg") in (None, True, False)
                and isinstance(names, list) and all(isinstance(n, str) for n in names)):
            return False, "动作格式不对", {}
        try:   # off the loop: the user may have to be asked to trust the folder
            place = await asyncio.to_thread(self.tools.place, command, a["cwd"])
        except ValueError as err:
            return False, str(err), {}
        if len(s.runs.live()) >= R.MOST:
            return False, f"已经有 {R.MOST} 条命令在跑，等一条跑完或结束一条再试", {}
        cwd = os.path.abspath(a["cwd"])
        v = await self.permit(command, cwd, words, may_start, stopped)
        info = dict(by=v.by, why=v.why, review_ms=v.ms) if v else dict(void=True)
        if not v:
            return False, "用户刚说了话或停止了任务", info
        if v.error:
            return False, f"命令有语法错误（Windows PowerShell 5.1），没有执行：{v.error}", info
        if not v.ok:
            return False, "已拦截：用户没有同意执行这条命令", info
        turn, noted = self.tools.turn, None
        try:
            if names:
                await asyncio.to_thread(self.tools.before, names, turn)
                if stopped():   # that may take a while
                    await asyncio.to_thread(self.tools.after, names, turn)
                    return False, "没有执行：用户刚说了话或停止了任务", info
            run = await s.runs.start(command, place, v.reads, s.owner, s.out)
        except (ValueError, OSError) as err:
            if names:   # nothing was changed after all
                await asyncio.to_thread(self.tools.after, names, turn)
            return False, f"没有执行：{err}" if isinstance(err, ValueError) else f"没能启动：{err.strerror or type(err).__name__}", info
        run.by, run.turn = self.who, turn
        if names:
            async def note():   # also when it ends long after this returned
                await run.over.wait()
                await asyncio.to_thread(self.tools.after, names, turn)
            noted = run.noted = asyncio.ensure_future(note())
        await self.follow_run(run, lambda: stopped() or leave(), 0 if a.get("bg") else R.WAIT_S)
        if not run.over.is_set():
            if await may_start(False):
                s.runs.leave(run)
            else:   # the host did the same, but maybe before this one had started
                await self.let_go()
            info["left"] = not a.get("bg")
        else:
            if noted:
                await noted
            if not run.ended_by:
                info["code"] = run.code
        return True, self.result(run), info

    async def permit(self, command, cwd, words, may_start, stopped):
        """A Verdict with ok set if the command may run, by itself or since the user agreed; None if the user cut in."""
        s = self.shell
        if s.review():
            for _ in range(1+RECHECKS):
                try:
                    v = await unless(s.reviewer.judge(command, cwd, words, self.rules_told(), lambda: self.ui_.checking(True)), stopped)
                finally:
                    self.ui_.checking(False)
                if v is None or v.error:
                    return v
                if not v.ok:
                    break
                if not await may_start():
                    return None
                if not s.reviewer.changed(v.files):
                    return v
            else:
                v = Verdict(why="要运行的脚本一直在变", reads=v.reads)
        else:
            v = Verdict(reads=(await s.reviewer.look(command, cwd)).reads)
        v = Verdict(why=v.why if v.by == "local" else "模型拿不准：" + v.why, by="user", reads=v.reads, ms=v.ms)
        v.ok = await asyncio.to_thread(self.ui_.allow_command, command, cwd, v.why)
        # What was said meanwhile is taken up afterwards; the user agreed all the same.
        return v if await may_start(False) else None

    @staticmethod
    async def follow_run(run, stopped, seconds):
        """Wait for a command, at most this long."""
        end, over = time.monotonic()+seconds, asyncio.ensure_future(run.over.wait())
        while not run.over.is_set() and time.monotonic() < end and not stopped():
            await asyncio.wait({over}, timeout=POLL_S)
        over.cancel()

    def own_runs(self):
        return [r for r in (self.shell.runs.all if self.shell else ()) if r.owner == self.shell.owner and getattr(r, "by", "") == self.who]

    async def let_go(self):
        """Stopped: what only reads ends, the rest goes on in the background."""
        for r in self.own_runs():
            if r.over.is_set():
                continue
            if r.reads:
                await self.shell.runs.end(r, "stop")
            else:
                self.shell.runs.leave(r)

    def result(self, run, most=None):
        """How a command stands, for the model."""
        run.told = run.told or run.over.is_set()
        text = run.tell(most or self.most)
        # The same rule as for the view: nothing personal goes to the model.
        return text.split("\n")[0] + "\n输出含个人信息，未返回" if any(p in text for p in self.private) else text

    def under_way(self):
        """What to tell of the commands still running when the user speaks."""
        return "\n".join(f"后台命令 {r.id}（{R.brief(r.command)}）：{self.result(r, TAIL_CHARS)}" for r in self.own_runs() if not r.over.is_set())

    def news(self):
        """What to tell of commands that ended in the background, once."""
        ended = [r for r in self.own_runs() if r.away and r.over.is_set() and not r.told]
        return "\n".join(f"后台命令 {r.id}（{R.brief(r.command)}）结束了，用时 {R.span(r.seconds())}：{self.result(r)}" for r in ended)

    def find_run(self, a):
        """(the command an action names, what is wrong with it)."""
        run = next((r for r in self.own_runs() if r.id == a.get("run")), None)
        return run, "" if run else f"没有编号为 {a.get('run')} 的命令"

    async def wait_run(self, a, stopped):
        """As office.DeskEx.wait_until."""
        run, wrong = self.find_run(a)
        if wrong:
            return False, wrong, None
        was = run.over.is_set()
        await self.follow_run(run, stopped, WAIT_RUN_S)
        return True, self.result(run), "already" if was else "met" if run.over.is_set() else "stopped" if stopped() else "timeout"


# ---------- for a job in the background ----------

def tool(name, about, needs=(), **fields):
    kinds = dict(s="string", i="integer", b="boolean", l="array")
    props = {k: dict(type=kinds[t], description=d, **(dict(items=dict(type="string")) if t == "l" else {})) for k, (t, d) in fields.items()}
    return dict(type="function", function=dict(name=name, description=about,
                                               parameters=dict(type="object", properties=props, required=list(needs))))


PATH = ("s", "完整路径")
SCHEMAS = [
    tool("read", "读文本文件，返回带行号的内容（“3| ”是行号，不是内容）。也能看图片文件，图会附在后面", ["path"], path=PATH,
         start=("i", "从第几行"), end=("i", "到第几行")),
    tool("list", "列出目录，或按 * 和 ** 通配符找文件", ["path"], path=("s", "目录或通配符")),
    tool("search", "在文件内容里找，返回文件、行号和那一行", ["path", "text"], path=("s", "目录、文件或通配符"), text=("s", "要找的文字"),
         regex=("b", "text 是正则")),
    tool("write", "新建文件（缺的上级目录会自动建好）或整体覆写。覆写前要完整 read 过", ["path", "content"], path=PATH, content=("s", "全部内容")),
    tool("edit", "把文件里唯一的一段原文换成新文", ["path", "old", "new"], path=PATH, old=("s", "原文，逐字取自 read 的结果，不含行号"),
         new=("s", "新文"), all=("b", "原文出现多次时全部换掉")),
    tool("restore", "把文件恢复到最近一次修改之前。要撤回时用它，不要凭记忆改回去", ["path"], path=PATH),
    tool("run", "执行命令。系统会自动检查，只有危险或拿不准的才弹窗问用户。60 秒没跑完会转到后台接着跑，结果里写明编号。只写任务需要的事；"
         "用户没同意的，不要换个写法再试。名称像密钥或值里带密码的环境变量不会传给命令", ["command", "cwd"],
         command=("s", "PowerShell 语句，本身就在 Windows PowerShell 5.1 里执行：不要再套一层 powershell -Command，也没有 && 和 ||"),
         cwd=("s", "在哪个文件夹里运行"), changes=("l", "会改动的已有文件的完整路径，好先存一份原文。能用 write、edit 改的就用它们"),
         bg=("b", "不用等结果，直接放到后台")),
    tool("wait_run", "等后台的命令跑完，最多 10 分钟", ["run"], run=("s", "命令编号，如 r1")),
    tool("end_run", "结束后台的命令。只在它卡住或不再需要时用", ["run"], run=("s", "命令编号")),
]
NEEDS = {t["function"]["name"]: t["function"]["parameters"] for t in SCHEMAS}
CHECKS = dict(string=lambda v: isinstance(v, str), integer=lambda v: type(v) is int, boolean=lambda v: isinstance(v, bool),
              array=lambda v: isinstance(v, list) and all(isinstance(x, str) for x in v))


class Toolkit(Commands):
    """What one job works with, see crew.Crew. rules: the user's rules as told to the reviewer of commands."""
    schemas, most = SCHEMAS, JOB_CHARS

    def __init__(self, who, tools, shell, ui, private=(), rules=lambda: "", skills=None):
        self.skills = skills
        self.who, self.tools, self.shell, self.ui_, self.private, self.rules_told = who, tools, shell, ui, private, rules

    def compacted(self, files):
        """The context is about to be summed up: what it read must be read again before it is written. The skills among
        the files are returned, to stay in it."""
        self.tools.seen.clear()
        return self.skills.loaded(files) if self.skills else ""

    async def call(self, name, args, worker, may_start, stopped):
        """(ok, text, pictures: paths)."""
        want = NEEDS.get(name)
        if want is None:
            return False, f"没有 {name} 这个工具", []
        args = {k: v for k, v in args.items() if v is not None} if isinstance(args, dict) else {}
        wrong = [k for k in want["required"] if k not in args]+[k for k, v in args.items() if k not in want["properties"] or not CHECKS[want["properties"][k]["type"]](v)]
        if wrong:
            return False, "参数不对：" + "、".join(wrong), []
        ok, text, pictures = await self._call(name, args, worker, may_start, stopped)
        if news := self.news():
            text += "\n\n" + news
        return ok, text, pictures

    async def _call(self, name, args, worker, may_start, stopped):
        if name == "run":
            ok, note, _ = await self.run(args, worker.words, may_start, stopped)
            return ok, note, []
        if name == "wait_run":
            ok, note, _ = await self.wait_run(args, stopped)
            return ok, note, []
        if name == "end_run":
            run, wrong = self.find_run(args)
            if wrong:
                return False, wrong, []
            await self.shell.runs.end(run, "model")
            return True, self.result(run), []
        try:
            out = await asyncio.to_thread(getattr(self.tools, name), **args)
        except ValueError as err:
            return False, str(err), []
        except OSError as err:
            return False, "执行失败：" + type(err).__name__, []
        if any(p in out for p in self.private):
            return False, "输出含个人信息，未返回", []
        return True, str(out), [out.path] if getattr(out, "path", None) else []
