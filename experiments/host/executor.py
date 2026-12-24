"""The Office executor on whatever the user has open: starts in one window, may switch to the others and open apps, and
tells the interface instead of drawing by itself."""
import asyncio
from concurrent.futures import wait
from contextlib import contextmanager
import re
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/"desktop"))
import desk  # noqa: E402
import office as O  # noqa: E402
import view as V  # noqa: E402
import windows as W  # noqa: E402
from toolkit import RUN_DOC, Commands, R, Shell  # noqa: E402, F401

LIVE_DOC = """
你运行在 SightPilot 里，用户通过屏幕上的状态条打字或说话找你，不是通过打开的某个窗口。SightPilot 自己的窗口不会出现在界面、截图和窗口清单里，你看不到也点不到，不要去找。
窗口：界面第一行是现在操作的窗口，界面、截图和点击都对着它。
{"do":"windows"} 列出用户现在打开的窗口（标题和软件）
{"do":"use","window":"标题或软件名里的文字","nth":2} 切换到另一个打开的窗口。nth 可选，有几个都符合时填清单里的第几个
{"do":"open","app":"计算器"} 打开软件，窗口出来后自动切换过去；已经开着的会直接切换过去，所以要用哪个软件时直接 open，不用先看清单。确实要另开一个时加 "new":true。app 写完整网址（https:// 开头）就用默认浏览器打开这个网页，比先开浏览器再输网址快。写 ms-settings: 开头的地址，就直接打开 Windows 设置里的那一页，如 ms-settings:display；地址记不准就写 ms-settings: ，打开后再点
用户说的文件、内容或软件不在当前窗口的界面里时，多半在别的窗口：先用 windows 看一眼，不要在当前窗口里翻找。
动作之后前面弹出了新窗口（包括别的软件的，如截图选区、登录框），会自动切换过去并附图，结果里会写明；和任务无关就用 use 切回去。
这三个都要单独用，不放进动作列表：换了窗口，先看到它的界面再做下一步。
Windows 的权限确认弹窗（问是否允许应用对设备进行更改）你看不到也点不了，只能用户自己选。预计某一步会弹时（安装或卸载软件、增减系统功能、以管理员身份运行等），先用 mark 告诉用户马上会弹、是哪一步引起的，请用户核对后自己选，wait 3 秒让用户看到，再做那一步。弹窗期间任务会自动暂停。用户选了“否”就不要再试，用 mark 问怎么办。
{"do":"unmark"} 清掉你用 mark 画在屏幕上的圈和字，用户说批注、标注挡着或要清掉时用
用 mark 告诉用户时，text 里提到的文件或文件夹，只要知道完整路径，都写成 [文件名](E:/目录/文件名.docx)，用户点名字就能打开，不要把路径直接写出来；路径照实写全，用 / 分隔，不要猜"""
NONE = "（现在没有可以操作的窗口。用 windows 看有哪些，或用 open 打开软件）"
NO_WINDOW = "现在没有可以操作的窗口，未执行。先用 use 切换或用 open 打开"
LOCKED = "这个窗口以管理员身份运行，Windows 不让助手操作它，未执行。不要再试，告诉用户这部分要自己做，或让用户不用管理员身份重新打开它"
LOCKED_TAG = "（以管理员身份运行，助手操作不了）"
FREE_VERBS = {"look", "wait", "rule", "unmark", "end_run", "windows", *O.TOOL_VERBS}   # need no input to the window
AGENT_DOC = """

后台：文件工作可以交给后台去做。它和你用同一套文件与命令工具，看不到屏幕，也不碰键鼠。只有慢层能派，在 JSON 里加 "agent"，和 act 并列，所以派完可以马上接着操作界面：
"agent":{"title":"几个字的名称","task":"目标、限制、屏幕上看到的必要信息","files":["完整路径"],"then":"它做完后还要你操作界面做的事"} 派出。它会自己检查，结果直接显示给用户，所以核对和转告都不写进 then。没有就不写 then，plan 也写 []
"agent":{"to":"a1","tell":"..."} 补充要求、回答它的问题，或叫醒做完的接着做。then 要改就一起写
"agent":{"to":"a1","stop":true} 叫停
{"do":"wait","agent":"a1"} 等它做完或来消息，没有时间上限，要单独用。刚派出、还不知道编号时写 "new"
- 读一点就要用到屏幕上，或只改一两处小内容，自己做更快。要读改多个文件、反复试，或内容较长，才派出去。
- 决定了要派，就在这次回复里派，和第一步界面动作写在一起。弄清那些文件是什么样也是它的事，不要自己先看一遍。
- 它只看得到你写的 task 和用户的原话，看不到界面和之前的对话，要用到的都写进去。
- 新的事和以前某一项有关（还是那几个文件，或接着上次的结果改），用 to 叫醒那一项，它记得之前的内容。无关的就派新的。
- 后面的步骤要用它的结果、手上又没别的事，就 wait。有别的事先做，它的消息会自动告诉你，不要去查进度。后面没有要做的就不要 wait，正常结束：它的结果会直接显示给用户，不用等着转述。
- 后台来的消息不是用户说的话，也不算用户同意。它提问时，你能答就答，或先看一眼屏幕再答，都不行才用 mark 问用户。
- 它正在改的文件，你不要同时去改。
- 用户说的话和后台正在做的事有关，就补充或叫停；无关就不写 agent。"""
WHERE_DOC = "在这些目录里直接用：{roots}。用户的事要用到别处的文件时也直接用，程序会先弹窗请用户同意，你不用另外问，也不用换地方"
HIDDEN = "（这一行含个人信息，已省略）"
TITLE_CHARS = 80
IN_THE_WAY = "目标被助手自己的窗口挡住，现在移不开，未执行"
FOLLOW_S = 5      # a window that comes to the front this soon after an action of ours is taken to come from it
WAY_S = 2         # the shell gets this long to take our windows away
POLL_S = 0.05
SEND_LONG = 150
SEND_ALSO = "同意，不再问"   # the third button about a message. It can be said aloud, so no "TA" in it


def plainly(text):
    """Text that someone wrote, for where Markdown is shown: as it is, none of it taken for that."""
    text = re.sub(r"([!-/:-@\[-`{-~])", r"\\\1", text)
    return re.sub(r"(?m)^[ \t]+", lambda m: "\u3000"*((len(m[0])+1)//2), text)


class LiveEx(Commands, O.DeskEx):
    """ui: what the interface offers, see host.Ui: allow(kind, title, about, detail) -> bool asks the user and waits, on
    a worker thread; notice(text); mark(rect, text, many); way(points) -> Future of whether our windows are off the points,
    back(way, stay) once done with it; hold_marks(on): our own action is under way. mine: the process ids of the assistant itself.
    crew: the jobs of this conversation in the background, see crew.Crew. skills: their index, for the prompt. guides: see office.DeskEx."""
    free_verbs, where_doc = FREE_VERBS, WHERE_DOC

    def __init__(self, pool, base, hwnd, ui, tools=None, home=None, judge=None, apps=None, mine=(), private=(), shell=None, crew=None, skills="", guides=None):
        self.shell, self.crew = shell, crew
        if shell:
            self.run_doc, self.long_verbs = RUN_DOC, {"run"}
        self.ui_, self.base, self.apps, self.mine = ui, base, apps or W.Apps(), mine
        self.windows, self.labels, self.above = {}, {}, {}   # by handle
        self.since = None   # (when, the main windows then) of the latest input of ours, see follow()
        self.late = ""   # what is to be told of a window that took the place of one that closed
        super().__init__(pool, self.window(hwnd), self, tools, home, judge=judge, guides=guides)
        self.private = private
        self.actions_doc += LIVE_DOC + (AGENT_DOC if crew else "") + ("\n\n" + skills if skills else "")
        self.tell()

    def window(self, hwnd):
        if hwnd not in self.windows:
            self.windows[hwnd] = W.Window(self.base, hwnd)
            self.windows[hwnd].aside = self.aside
        return self.windows[hwnd]

    @contextmanager
    def aside(self, points, stay=False):
        """See desk.Desk.aside. On the desktop thread; the answer comes in on the loop."""
        if not W.ours_near(points, self.mine):
            yield
            return
        way, end, done = self.ui_.way(points), time.monotonic()+WAY_S, False
        try:
            while not wait([way], 0.02).done and time.monotonic() < end:
                desk.check_halt()
            desk.check_halt()
            if not way.done() or not way.result():
                raise ValueError(IN_THE_WAY)
            yield
            done = True
        finally:
            self.ui_.back(way, stay and done)

    # ---------- the interface ----------

    def ask(self, what, m=None):
        if m is not None:
            ok = self.ui_.allow("action", what + "？", self.name(self.d.hwnd), *self.message_card(what, m))
        elif what.startswith("记住（") and "）：" in what:
            ok = self.ui_.allow(*self.memory_card(what))
        else:
            ok = self.ui_.allow("rule" if what.startswith("删除规则") else "action", what + "？", self.name(self.d.hwnd))
        self.asks.append(dict(what=what, ok=ok))
        return None if ok else f"已拦截：用户没有同意{what}"

    @staticmethod
    def message_card(what, m):
        """What is shown of a message before it goes out, see office.DeskEx.put()."""
        if not m:
            return "没看清会发给谁、发什么。先看一眼窗口，再决定。",
        text = plainly(m["text"]) or ("" if m["files"] else "没看清内容，先看一眼窗口。")
        more = ["**附件**：" + "、".join(plainly(x) for x in m["files"])] if m["files"] else []
        if m["cut"] or len(m["text"]) > SEND_LONG:   # of what is scrolled out of the box the picture may show no sign
            more.append("内容较长，这里可能不全，全文看窗口。")
        return "\n\n".join([*([text] if text else []), *more, "---", f"选“{SEND_ALSO}”，这次任务里再{plainly(what)}就不问了。"]), SEND_ALSO

    @staticmethod
    def memory_card(what):
        """what: see memory_write()."""
        path, text = what.split("）：", 1)
        return "memory", "记住这条？", path.removeprefix("记住（"), text

    def preview(self, a):
        """What the user will be asked about a write or edit still being written by the model; None for nothing."""
        ready = "path" in a and ("content" if a["do"] == "write" else "new") in a if a["do"] in ("write", "edit") else False
        what = self.memory_write(a) if ready else None
        return self.memory_card(what) if what else None

    def show(self, rect, boxed, text, many=None):
        """In place of office.Overlay."""
        self.ui_.mark(rect, text, many)

    def send(self, line):
        self.ui_.hold_marks(line == "hold")   # else "rebase"; the shell itself tells when a mark is out of date

    def placeless(self, m):
        named = m.get("target") and W.alive(self.d.hwnd) and V.find(self.nodes, m["target"], m.get("in"))[0]
        return not (named and named.rect and named.rect[2] > named.rect[0]) and not m.get("box") and not m.get("boxes")

    def spot(self, m):
        """Where a mark still being written by the model will be drawn: its rectangles, none for one that will not be.
        None where that cannot be told yet: its window is not in front, and only the whole mark may bring it there."""
        if self.placeless(m):
            return []
        return self._place(m)[0] or None if self.d.ahead(W.at()) else None

    def _mark(self, m):
        """Only what has a place on screen is drawn there; "text" tells that it was not, for the interface to show."""
        if self.placeless(m):
            return "text"
        try:
            return super()._mark(m)
        except ValueError:   # the user is at it, or the window went away
            return "text"

    async def see(self, a, words):
        if a["do"] == "look" and a.get("screen") and O.valid_vision(a):
            try:
                return (*await self.on(self._screen, a.get("detail") or "high"), False)
            except OSError as err:
                return False, "截图失败：" + type(err).__name__, False
        return await super().see(a, words)

    def _screen(self, detail):
        """The whole screen the window is on, taken before the user is asked: a menu closes once they click the answer."""
        rect = W.screen_of(self.d.hwnd)
        fields = W.password_fields(self.base, rect, self.mine)
        for _ in range(3):
            img, before = W.screenshot(rect), fields
            fields = W.password_fields(self.base, rect, self.mine)
            if fields == before:
                break
        else:
            return False, "截图失败：画面里有密码框，而且一直在动，等它停下来再截"
        desk.cover(img, fields, rect)
        if refusal := self.ask("截整个屏幕（会拍到别的窗口）"):
            return False, refusal
        n, (w, h) = self._keep(img, rect, detail)
        return True, (f"已截图：图 {n}（整个屏幕，{detail}，宽 {w} 高 {h}），是问用户之前的样子，菜单现在可能已经关了。"
                      "图上只能点当前窗口，别的窗口先用 use 切换过去再截图")

    # ---------- windows ----------

    def name(self, hwnd):
        text = W.title(hwnd)[:TITLE_CHARS] if hwnd else ""
        return "（标题含个人信息）" if any(p in text for p in self.private) else text

    def app(self, hwnd):
        return desk.exe_of(hwnd) if hwnd else ""

    def label(self, hwnd):
        """The same for as long as the window is open, whatever its title does (a page opened, a file edited)."""
        if hwnd not in self.labels:
            app = desk.exe_of(hwnd) or "窗口"
            n = sum(x.startswith(app + " ") for x in self.labels.values())+1
            self.labels[hwnd] = f"{app} {n}"
        return self.labels[hwnd]

    def locked(self, hwnd):
        """See windows.elevated(). It stays so for as long as the window is open."""
        if hwnd not in self.above:
            self.above[hwnd] = W.elevated(hwnd)
        return self.above[hwnd]

    def where(self):
        return self.label(self.d.hwnd) if self.d.hwnd else ""

    def _view(self):
        if not W.alive(self.d.hwnd):   # closed: go on with what the user sees now
            h = W.front_window(self.mine)
            self.nodes, self.sparse = [], False
            if not h:
                return NONE
            self.late = "原来的窗口关了，" + self._switch(self.window(h))
        self.follow()
        text = super()._view()
        return f"窗口：“{self.name(self.d.hwnd)}”（{desk.exe_of(self.d.hwnd)}）\n{LOCKED + chr(10) if self.locked(self.d.hwnd) else ''}{text}"

    def follow(self):
        """Go on with a window that our input brought to the front: one of another app (a screenshot tool's cover, a
        sign-in), or another of the same one. Left alone it would be pushed back by our next input, which goes to the
        window the task is in, and pictures would show what it covers."""
        if self.since is None:
            return False
        if time.monotonic()-self.since[0] > FOLLOW_S:
            self.since = None
            return False
        h = W.front_window(self.mine)
        if not h or h == self.d.hwnd or h in self.since[1]:
            return False
        self.since = None
        name = f"“{self.name(h)}”（{desk.exe_of(h)}）"
        if self.locked(h):
            self.late = f"前面弹出了新窗口{name}。{LOCKED}"
            return True
        shot = f"附图 {len(self.pics)+1}（窗口，mid）。" if self.vision else ""
        self.late = f"前面弹出了新窗口{name}，现在操作的是它。{shot}" + self._switch(self.window(h))
        if self.vision:
            self.want_shot = "mid"   # taken once the screen settles, see picture()
        return True

    # ---------- where the user is ----------

    async def away(self):
        return await self.on(self._away)

    def _away(self):
        """Whether the user is in another window than the one the task is in. See core.Session.hands_off."""
        h = W.at()
        if h and desk.pid_of(h) in self.mine:   # at the assistant itself: where they were before that
            h = W.front_window(self.mine)
        return bool(h) and W.alive(self.d.hwnd) and not self.d.ahead(h)

    def elsewhere(self, kind, info):
        """Whether a touch of the user's (see hands.Hands) was in another window."""
        h = W.at(info if isinstance(info, tuple) else None)
        return bool(h) and not self.d.ahead(h)

    def touch(self, kind, info):
        """There is nothing to tell the model of what the user does in other windows."""
        self.since = None   # what comes up from here on is theirs
        return None if self.elsewhere(kind, info) else super().touch(kind, info)

    def personal(self, text):
        return "\n".join(HIDDEN if any(p in x for p in self.private) else x for x in text.split("\n"))

    def tell(self):
        while self.notices:
            self.ui_.notice(self.notices.pop(0))

    def _switch(self, d):
        note = super()._switch(d)
        self.tell()
        return note

    def _list(self):
        now = sorted(W.main_windows(self.mine))   # by handle: the same order each time
        rows = [f"{i}. “{self.name(h)}”（{desk.exe_of(h)}）{'（当前）' if h == self.d.hwnd else ''}{LOCKED_TAG if self.locked(h) else ''}" for i, h in enumerate(now, 1)]
        return "打开的窗口：\n" + "\n".join(rows) if rows else "没有打开的窗口"

    def _use(self, name, nth=None):
        want = name.strip().lower()
        now = sorted(W.main_windows(self.mine))
        hits = ([h for h in now if W.title(h).lower() == want] or
                [h for h in now if want in W.title(h).lower() or want == desk.exe_of(h)])
        if not hits:
            return False, f"没有标题或软件名含“{name}”的窗口。{self._list()}"
        if len(hits) > 1 and not (type(nth) is int and 1 <= nth <= len(hits)):
            rows = "；".join(f"nth={i} “{self.name(h)}”（{desk.exe_of(h)}）" for i, h in enumerate(hits, 1))
            return False, f"有 {len(hits)} 个窗口符合，用 nth 指明：{rows}"
        h = hits[nth-1 if len(hits) > 1 else 0]
        if self.locked(h):   # once in front it would also keep the input from us that brings the next window up
            return False, LOCKED
        d = self.window(h)
        d.front()   # first: when it cannot be, the task stays where it is
        return True, self._switch(d)

    def _open(self, name, new=False):
        if re.match(r"https?://\S+$", name.strip(), re.I):
            return self._started(name.strip(), lambda: W.browse(name.strip()), W.default_browser())
        if re.match(r"ms-settings:[\w\-:?=]*$", name.strip(), re.I):   # a page of Windows' own settings
            return self._started(name.strip(), lambda: W.browse(name.strip()), "systemsettings")
        hits = self.apps.find(name)
        if not hits:
            near = self.apps.near(name)
            return False, f"开始菜单里没有叫“{name}”的软件" + (f"，相近的有：{'、'.join(near)}。是其中一个就用完整名称再打开" if near else "")
        if len(hits) > 1:
            return False, f"有 {len(hits)} 个名称符合：" + "、".join(n for n, _ in hits[:10]) + "。用完整名称再打开"
        app, ident = hits[0]
        exe = O.APP_EXE.get(app.lower(), app.lower())
        on = [h for h in W.main_windows(self.mine) if W.title(h).lower() == app.lower() or desk.exe_of(h) == exe]
        if on and not new:   # some apps start a second copy, which may ask to sign in again
            if self.locked(on[0]):
                return False, LOCKED
            d = self.window(on[0])   # the one the user was at last
            d.front()
            more = "、".join(f"“{self.name(h)}”（{desk.exe_of(h)}）" for h in on[1:])
            return True, f"“{app}”已经开着。" + self._switch(d) + (f"\n它另外还开着：{more}，要用就 use 过去" if more else "")
        if refusal := self.gate(f"打开“{app}”", [app, "安装" if re.search("卸载", app) else ""]):
            return False, refusal
        return self._started(app, lambda: self.apps.start(ident))

    def _started(self, app, start, page=""):
        """Start an app, or what shows a page (page: the process name of the browser or the settings), and go on with its window."""
        desk.check_halt()
        before, was = set(W.main_windows(self.mine)), W.front_window(self.mine)
        start()
        h = W.opened(before, was, self.mine, desk.HALT.is_set, page)
        if not h:
            desk.check_halt(f"已启动“{app}”，还没等到窗口时用户开始自己操作")
            return False, f"已启动“{app}”，但没等到它的窗口。用 windows 看看"
        if self.locked(h):
            return False, f"已打开“{app}”。{LOCKED}"
        return True, f"已打开“{app}”。" + self._switch(self.window(h))

    def rules_told(self):
        return self.rule_list() if self.rules else ""

    # ---------- the background ----------

    @property
    def mail_since(self):
        """Since when a message of a job waits to be told, or None. See core.Session.hear_back."""
        return self.crew.since if self.crew else None

    @property
    def mail_urgent(self):
        """Whether one of them needs something done, as opposed to only being known."""
        return bool(self.crew) and any(m.kind != "result" or m.then for m in self.crew.waiting)

    def mail(self):
        return "\n\n".join(str(m) for m in self.crew.take()) if self.crew else ""

    async def agent(self, a, words, latest):
        """The agent field of a slow reply: (ok, note, the id of the job it went to)."""
        texts = {k: a[k].strip() for k in ("title", "task", "to", "tell", "then") if isinstance(a, dict) and isinstance(a.get(k), str) and a[k].strip()}
        files = a.get("files") or [] if isinstance(a, dict) else None
        then = a["then"].strip() if isinstance(a, dict) and isinstance(a.get("then"), str) else None   # "": nothing any more
        if not self.crew or not isinstance(files, list) or not all(isinstance(f, str) for f in files):
            return False, "agent 格式不对，没有送到", None
        try:
            if "to" in texts and a.get("stop") is True:
                self.crew.stop(texts["to"])
                return True, f"已叫停子 Agent {texts['to']}，它的上下文留着，以后还能接着做", texts["to"]
            if "to" in texts and "tell" in texts:
                self.crew.tell(texts["to"], texts["tell"], latest, then=then)
                return True, f"已告诉子 Agent {texts['to']}", texts["to"]
            if "task" in texts and "to" not in texts:
                w = self.crew.dispatch(texts["task"], files, texts.get("then"), words, texts.get("title", ""))
                return True, f"已派出子 Agent {w.id}：{w.title}" + ("（前面还有一项在做，排在它后面）" if w.state == "queued" else ""), w.id
        except ValueError as err:
            return False, f"没有送到：{err}", None
        return False, "agent 格式不对，没有送到：派出写 task，补充写 to 和 tell，叫停写 to 和 stop", None

    def awaited(self):
        """The job under way after which there is something left to do, if any. Not one that waits for an answer itself."""
        return next((w.id for w in self.crew.live() if w.then and w.state != "asking"), None) if self.crew else None

    def at_work(self, ident):
        return bool(self.crew) and any(w.id == ident and w.state != "asking" for w in self.crew.live())

    def roster(self):
        return self.crew.roster() if self.crew else ""

    def under_way(self):
        return "\n".join(x for x in (super().under_way(), self.roster()) if x)

    async def wait_agent(self, a, stopped):
        """As office.DeskEx.wait_until, for a job. stopped() is also true once there is a message."""
        try:
            w = self.crew.get(a["agent"]) if self.crew else None
        except ValueError as err:
            return False, str(err), None
        if w is None:
            return False, "这里没有子 Agent", None
        news, was = asyncio.ensure_future(w.settled()), self.mail_since is not None or w.state == "asking" or w not in self.crew.live()
        while not news.done() and not stopped():
            await asyncio.wait({news}, timeout=POLL_S)
        news.cancel()
        if text := self.mail():
            return True, text, "already" if was else "met"
        if w.state == "asking" or w not in self.crew.live():   # it was told before
            return True, w.told(), "already" if was else "met"
        return True, f"{w.id} 还在做", "stopped"

    async def act(self, a, words):
        ours = isinstance(a, dict) and a.get("do") not in {*FREE_VERBS, "use", "open"}
        if ours and await self.on(self.follow):   # it came up since the model looked: this was meant for the one before
            ok, note, terminal = False, "未执行，先看清新窗口", False
        else:
            if ours:
                self.since = time.monotonic(), set(await self.on(W.main_windows, self.mine))
            elif isinstance(a, dict) and a.get("do") in ("use", "open"):
                self.since = None
            ok, note, terminal = await self.do(a, words)
            if ours and self.since:   # judging and asking the user take a while: count from the input
                self.since = time.monotonic(), self.since[1]
        self.tell()
        if self.late:
            note, self.late = f"{note}\n{self.late}", ""
        return ok, note, terminal

    async def do(self, a, words):
        verb = a.get("do") if isinstance(a, dict) else None
        if verb == "unmark":
            self.ui_.unmark()
            return True, "屏幕上的圈和字已经清掉", False
        if verb == "end_run":
            run, wrong = self.find_run(a)
            if wrong:
                return False, wrong, False
            await self.shell.runs.end(run, "model")
            return True, self.result(run), False
        if verb in ("windows", "use", "open"):
            key = {"use": "window", "open": "app"}.get(verb)
            if key and not (isinstance(a.get(key), str) and a[key].strip()):
                return False, f"动作格式不对：{verb} 要写 {key}", False
            if verb == "windows":
                return True, await self.on(self._list), False
            try:
                ok, note = await self.on(*((self._use, a["window"], a.get("nth")) if verb == "use" else (self._open, a["app"], a.get("new") is True)))
            except ValueError as err:
                return False, str(err), False
            except OSError as err:
                return False, "打开失败：" + type(err).__name__, False
            if ok:
                self.eyed = None
                try:
                    await self.on(self._watch, False)   # it may still be drawing itself: settle by its pixels too
                except ValueError:
                    pass
            return ok, note, False
        if verb not in O.TOOL_VERBS and verb != "rule" and not await self.on(W.alive, self.d.hwnd):
            return False, NO_WINDOW, False
        if verb not in FREE_VERBS and self.locked(self.d.hwnd):
            return False, LOCKED, False
        try:
            return await super().act(a, words)
        except ValueError as err:   # no picture to be had: the window is just closing
            return False, str(err), False

    # A window may close at any moment, and then there is no picture of it. The next view goes on with another.

    async def begin(self, steps):
        try:
            await super().begin(steps)
        except ValueError:
            self.watch = None

    async def motion(self):
        try:
            return await super().motion()
        except ValueError:
            self.watch = None
            return False

    async def changes(self):
        """What became of the window goes with the result of the action that did it."""
        text = await super().changes()
        if self.late:
            text, self.late = f"\n{self.late}{text}", ""
        return text

    async def wait_until(self, a, stopped):
        self.since = None   # the user may use the computer meanwhile: what comes up then is theirs
        if "agent" in a:
            return await self.wait_agent(a, stopped)
        if "run" in a:
            return await self.wait_run(a, stopped)
        return await super().wait_until(a, stopped)

    async def picture(self):
        try:
            return await super().picture()
        except ValueError:
            imgs, self.images = self.images, []
            return imgs or None

    async def intruder(self):
        h = await self.on(desk.foreground)
        return None if h and desk.pid_of(h) in self.mine else await super().intruder()
