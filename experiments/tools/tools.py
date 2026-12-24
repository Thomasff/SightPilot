"""File and command tools for the model, limited to folders the user trusts (see docs/memory-handoff.md and
docs/file-work-design.md).

Reads and writes inside the roots need no confirmation, and what is written can be taken back (backup.py). Tools.run asks
before every command and waits for its end; the app reviews them instead and lets them go on by themselves (review.py,
runs.py). Messages raised as ValueError are written for the model. This is not a sandbox: a command runs with the user's
full rights.
"""
import bisect
import contextlib
import ctypes
import difflib
import faulthandler
import fnmatch
import json
import math
import os
import re
import stat
import subprocess
import sys
import tempfile
import threading
import time

READ_CHARS = 50000          # one read, list or search returns at most about this much text
LIST_MAX = 200
SEARCH_MAX = 100            # lines found
SEARCH_S = 20               # a list or search with subfolders gives what it has by then
LINE_CHARS = 300            # of a line that is only quoted
REGEX_CHARS = 10000         # of a line a regular expression is tried on
BIG = 50 << 20              # bytes; larger files are not read as text
OUT_CHARS = 30000           # command output kept, half from the head and half from the tail
WILD = set("*?[")
SKIP = {".git", "node_modules"}     # not searched
PICTURES = (".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp")
DOCUMENTS = (".docx", ".doc", ".xlsx", ".xls", ".pptx", ".ppt", ".pdf")
BOMS = {"utf-8-sig": b"\xef\xbb\xbf", "utf-16-le": b"\xff\xfe", "utf-16-be": b"\xfe\xff"}
ONLINE = 0x1000 | 0x400000  # file attributes of what is only in the cloud: reading it would download it


class Picture(str):
    """What read returns for a picture: the text is for the model, path is where it is."""

    def __new__(cls, path, note):
        self = super().__new__(cls, note)
        self.path = path
        return self


class TooBig(ValueError):
    """The file is too big for a backup, so a change could not be taken back."""

    def __init__(self, path, size):
        super().__init__(f"{path} 有 {size/(1 << 20):.0f} MB，太大，存不了备份")
        self.path, self.size = path, size


class Granted:
    """What the user allowed when asked, shared by all who work for a conversation. trust(folder) has the settings
    remember a folder."""

    def __init__(self, trust=lambda folder: None):
        self.trust = trust
        self.files, self.folders = [], []   # real paths in lower case


class Tools:
    turn = ""       # the instruction changes are made under, and who makes them (a sub-agent's id); the owner sets both
    by = ""
    may = staticmethod(lambda: True)            # whether to write after all, once the user was asked about the place
    restored = staticmethod(lambda ident: None)  # told of a change taken back by restore()

    def __init__(self, roots, protected=(), confirm=None, timeout_s=60, *, readable=(), closed=(), ask=None, granted=None,
                 backup=None, unsaved=(), lock=None, read_chars=READ_CHARS):
        """roots: folders the tools may touch. protected: files or folders inside them that stay read-only
        (rules and permission settings). confirm(command, cwd) -> bool asks the user before each command.
        readable: more folders, only to be read. closed: folders asking cannot open; only a root or readable inside one does.
        ask(kind, title, about, detail=None, also=None) -> False, True or "also" (the third button) waits for the user, so
        it is never called with the lock held; without it what would need it is refused.
        backup: a backup.Backup, and unsaved: folders it is not used for. lock: shared by all who may write the same files."""
        self.roots = [_real(r) for r in roots]
        self.shown_roots = [os.path.abspath(r) for r in roots]   # as given, for telling the model
        self.protected = [_real(p) for p in protected]
        self.shown_protected = [os.path.abspath(p) for p in protected]
        self.confirm, self.timeout_s = confirm, timeout_s
        self.readable, self.closed, self.unsaved = readable, [_real(c) for c in closed], [_real(u) for u in unsaved]
        self.ask, self.granted = ask, granted or Granted()
        self.backup, self.lock, self.read_chars = backup, lock or threading.RLock(), read_chars
        self.seen = {}      # real path in lower case -> (mtime_ns, size, lines read from the start on without a gap, inf for all)
        self.large = set()  # those the user agreed to have changed without a backup

    @property
    def readable(self):
        return self._readable

    @readable.setter
    def readable(self, folders):
        self._readable = [_real(r) for r in folders]
        self._readable_names = self._readable + [os.path.normcase(os.path.abspath(r)) for r in folders]

    # --- paths ---

    def _path(self, path, write=False, look=False, folder=False, use=None, once=(), asked=False):
        """Where a path really leads, with upper and lower case as on the disk, or as given for what is not there yet.
        look: it is only read, so the readable folders count too. folder: what is meant if it is not there.
        Asks the user about a place that is not allowed, unless they were just asked. A folder that holds too much is
        allowed for this one use only: use says what for, and once, a list, gets the folder."""
        name, real = _resolve(path)
        why, open_ = self._barred(path, name, real, write, look, once)
        if not why:
            return real
        if asked or not open_ or self.ask is None:
            raise ValueError(why)
        key, there = os.path.normcase(real), os.path.exists(real)
        folder = os.path.isdir(real) if there else folder
        place = real if folder else os.path.dirname(real)
        wide = _wide(place)
        if folder and wide and use is None:
            raise ValueError(f"{why}。它是文件夹，范围太大，写明具体的文件")
        also = None if wide else "信任整个文件夹"
        what = "文件夹" if folder else "文件"
        title = f"让助手{use}？" if folder and wide else f"让助手读写这个{what}？"
        if folder and wide:
            detail = ["它不在信任的文件夹里，而且范围很大。同意只管这一次，下次会再问，也不会放开修改里面的文件。" + ("" if look else "命令本身照常检查。")]
        else:
            detail = [f"它不在信任的文件夹里。同意后，助手可以读和改这个{what}" + ("里的所有内容，包括子文件夹。" if folder else "。")]
        if name != key:
            detail.append(f"助手写的是 {path}，实际指向上面的位置。")
        if not there:
            detail.append(f"这个{what}现在还不存在。")
        if also:
            detail.append(f"“{also}”会一直信任 {place}，包括里面的所有文件和子文件夹。")
        got = self.ask("trust", title, real, "\n\n".join(detail), also)
        if not got:
            raise ValueError(f"已拦截：用户没有同意使用 {path}")
        if folder and wide:
            once.append(key)
        elif got == "also" and also:
            self.granted.folders.append(os.path.normcase(place))
            self.granted.trust(place)
        else:
            (self.granted.folders if folder else self.granted.files).append(key)
        # Checked anew: only the place that was shown is allowed, whatever the path leads to by now.
        return self._path(path, write, look, folder, use, once, asked=True)

    def _barred(self, path, name, real, write=False, look=False, once=()):
        """(why a path may not be used or "", whether the user could allow it). name: as written, in lower case.
        once: folders the user allowed for this one use, never to write."""
        key = os.path.normcase(real)
        if name.startswith("\\\\") or key.startswith("\\\\"):
            return "已拦截：不允许网络路径或设备路径", False
        # git runs what its settings name, even to tell the status, and that counts as only reading (commands.py).
        git = any(part.rstrip(" .") == ".git" for part in (*name.split(os.sep), *key.split(os.sep)))
        if write and self._inside(key, self.protected):
            return f"已拦截：{path} 受保护，不能用文件工具修改", False
        if write and git:
            return f"已拦截：{path} 在 .git 目录里，不能用文件工具修改", False
        if key in self.granted.files or self._opened(key, self.granted.folders) or not write and self._opened(key, once):
            return "", False
        # Both the path as written and where links resolve to must stay inside.
        if self._opened(key, self.roots):
            if self._inside(name, self.roots):
                return "", False
            return f"已拦截：{path} 要写成完整的实际路径 {real}", False
        if self._opened(key, self._readable):
            if look and self._inside(name, self._readable_names):
                return "", False
            return f"已拦截：{path} 只能读，也不能在里面运行命令", False
        if self._inside(key, self.closed):
            return f"已拦截：{path} 在 SightPilot 自己的文件夹里，不能放开", False
        return f"已拦截：{path} 不在允许的目录里，需要用户先信任该目录", not (git or self._inside(key, self.protected))

    def _opened(self, p, folders):
        """Whether p is in one of the folders, and that one opens it: a closed folder in between keeps it shut."""
        shut = [c for c in self.closed if self._inside(p, [c])]
        return any(self._inside(p, [f]) and all(self._inside(f, [c]) for c in shut) for f in tuple(folders))

    @staticmethod
    def _inside(p, roots):
        for r in roots:
            try:
                if os.path.commonpath([p, r]) == r:
                    return True
            except ValueError:      # different drives
                pass
        return False

    # --- files ---

    def read(self, path, start=None, end=None):
        """Lines numbered "n| " like the screen view; numbers are not file content. A Picture for a picture."""
        p = self._path(path, look=True)
        if not os.path.isfile(p):
            raise ValueError(f"{path} 不存在或不是文件")
        size, kind = os.path.getsize(p), os.path.splitext(p)[1].lower()
        if kind in PICTURES:
            return Picture(p, f"图片 {p}（{max(1, size >> 10)} KB）")
        if size > BIG:
            raise ValueError(f"{path} 有 {size >> 20} MB，太大，不能整个读。用命令只取需要的部分")
        st = os.stat(p)     # before it is read, so that a change meanwhile counts as one
        try:
            text, _, _ = _load(p)
        except ValueError as err:
            if kind in DOCUMENTS:
                raise ValueError(f"{path} 是 {kind[1:]} 文档，不能直接读。看看有没有对应的 skill，有就先 read 它的 SKILL.md 再照着做") from err
            raise
        lines = text.split("\n")
        if lines and lines[-1] == "":
            lines.pop()
        a = max(1, int(start or 1))
        b = min(len(lines), int(end or len(lines)))
        if a > len(lines) > 0:
            raise ValueError(f"{path} 共 {len(lines)} 行，没有第 {a} 行")
        out, size, part = [], 0, False
        for i in range(a, b + 1):
            row = f"{i}| {lines[i-1]}"
            if size + len(row) > self.read_chars:
                if out:
                    b = i - 1
                    break
                part = True
                row = f"{row[:self.read_chars]}…（这一行共 {len(lines[i-1])} 字，后面的没有显示）"
            out.append(row)
            size += len(row) + 1
        key = os.path.normcase(p)
        old = self.seen.get(key)
        upto = old[2] if old and old[:2] == (st.st_mtime_ns, st.st_size) else 0
        if a <= upto + 1 and not part:
            upto = max(upto, b)
        self.seen[key] = (st.st_mtime_ns, st.st_size, math.inf if upto >= len(lines) else upto)
        if not lines:
            return "（空文件）"
        if b < len(lines):
            out.append(f"…（共 {len(lines)} 行，显示到第 {b} 行，用 start 继续读）")
        return "\n".join(out)

    def list(self, path):
        """A folder's entries, or files matching a wildcard pattern (** for subfolders)."""
        _plain(path)
        folder, pats = _pattern(path)
        p = self._path(folder, look=True, folder=True, use="列出这里面有什么", once=(once := []))
        end = time.monotonic() + SEARCH_S   # not before: the user may have been asked
        if pats:
            hits = list(dict.fromkeys(self._find(p, pats, end, once=once)))
        elif os.path.isdir(p):
            hits = [e.path for e in self._entries(p, once)]
        else:
            raise ValueError(f"{path} 不存在或不是目录")
        rows, size = [], 0
        for h in hits[:LIST_MAX]:
            size += len(h) + 2
            if size > self.read_chars:
                break
            rows.append(h + ("\\" if os.path.isdir(h) else ""))
        if len(hits) > len(rows):
            rows.append(f"…（共 {len(hits)} 项，只显示前 {len(rows)} 项）")
        if pats and time.monotonic() > end:
            rows.append(f"…（找了 {SEARCH_S} 秒还没找完，把范围写具体些）")
        return "\n".join(rows) or "（没有匹配项）"

    def search(self, path, text, regex=False):
        """Lines with a text, upper and lower case alike, in a file, a folder with its subfolders, or files matching a
        wildcard pattern. Numbered as read does, under the path of their file."""
        if not text or not isinstance(text, str) or "\n" in text:
            raise ValueError("text 要写要找的文字，只能是一行里的")
        _plain(path)
        folder, pats = _pattern(path)
        p = self._path(folder, look=True, folder=True, use="搜索这里面的文件", once=(once := []))
        if not os.path.exists(p):
            raise ValueError(f"{path} 不存在")
        end = time.monotonic() + SEARCH_S   # not before: the user may have been asked
        until = end - SEARCH_S/2 if regex else end
        files = [p] if os.path.isfile(p) else dict.fromkeys(self._find(p, pats or ["**"], until, SKIP, hidden=not pats, once=once))
        if regex:
            files = list(files)
            late = time.monotonic() > until
            out, found, left, shut, more, short = _apart(files, text, self.read_chars, end)
            late = late or short
        else:
            out, found, left, shut, more, late = _hits(files, re.compile(re.escape(text), re.I), False, self.read_chars, end)
        if more:
            out.append(f"…（还有，只显示前 {found} 处，把范围或文字写具体些）")
        elif late:
            out.append(f"…（找了 {SEARCH_S} 秒还没找完，把范围写具体些）")
        if not found:
            out.insert(0, "（没有找到）")
        if left:
            out.append(f"（{left} 个文件太大或只在云端，没有找）")
        if shut:
            out.append(f"（有 {shut} 个 Word、Excel、PPT 或 PDF 文件没有找，search 看不到里面的内容）")
        return "\n".join(out)

    def _entries(self, d, once=()):
        """What a folder holds and the model may see. d: a real path that was checked."""
        try:
            with os.scandir(d) as it:
                every = sorted(it, key=lambda e: e.name)
        except OSError:
            return []
        # Only a link leads anywhere else than its name says.
        return [e for e in every if (self._sees(e.path, once=once) if _link(e)
                                      else not self._barred(e.path, *[os.path.normcase(e.path)]*2, look=True, once=once)[0])]

    def _find(self, d, pats, end, skip=(), hidden=False, once=()):
        """Paths under d matching the parts of a pattern. Like the shell, * leaves out names with a dot in front."""
        if time.monotonic() > end:
            return
        head, rest = pats[0], pats[1:]
        if head == "**":
            yield from self._find(d, rest or ["*"], end, skip, hidden, once)
        for e in self._entries(d, once):
            if e.name.lower() in skip or not hidden and e.name.startswith(".") and not head.startswith("."):
                continue
            if head == "**":
                if e.is_dir() and not _link(e):     # links may go round in circles
                    yield from self._find(e.path, pats, end, skip, hidden, once)
            elif fnmatch.fnmatch(e.name, head.replace("[", "[[]")):
                if not rest:
                    yield e.path
                elif e.is_dir():
                    yield from self._find(os.path.realpath(e.path), rest, end, skip, hidden, once)

    def ok(self, p):
        """Whether commands may use it as a trusted place. Never asks."""
        return self._sees(p, look=False)

    def _sees(self, p, look=True, once=()):
        try:
            return not self._barred(p, *_resolve(p), look=look, once=once)[0]
        except ValueError:
            return False

    def write(self, path, content):
        """Create a file (and missing folders), or replace one that was read whole and has not changed since."""
        def make(p):
            new = content.replace("\r\n", "\n")
            if not os.path.exists(p):
                return new, "utf-8", ["\r\n" in content] * new.count("\n"), math.inf
            if not os.path.isfile(p):
                raise ValueError(f"{path} 是目录")
            self._fresh(p, path)
            text, enc, ends = _lines(p)
            usual = sum(ends) * 2 > len(ends) if ends else "\r\n" in content
            return new, enc, _carry(text, new, ends, usual), math.inf
        self._change(path, make)
        return "已写入"

    def edit(self, path, old, new, all=False):
        """Replace the one place where old appears, or every one; old must be copied from the read result."""
        if not old:
            raise ValueError("old 不能为空")
        old, new = old.replace("\r\n", "\n"), new.replace("\r\n", "\n")
        if old == new:
            raise ValueError("old 和 new 一样，没有要改的")
        said = []

        def make(p):
            if not os.path.isfile(p):
                raise ValueError(f"{path} 不存在或不是文件")
            got = self.seen.get(os.path.normcase(p))
            if got is None:
                raise ValueError(f"请先用 read 读 {path}")
            st = os.stat(p)
            other = got[:2] != (st.st_mtime_ns, st.st_size)
            if other and all:   # it may have come to stand in places the model never saw
                raise ValueError(f"{path} 在读取后被改动过，请重新 read")
            text, enc, ends = _lines(p)
            k = text.count(old)
            if k == 0:
                raise ValueError("文件里没有这段原文，要逐字取自 read 的结果（不含行号）" + ("。文件在读取后被改动过" if other else "") + _closest(text, old))
            if k > 1 and not all:
                raise ValueError(f"这段原文出现 {k} 次，请多带几行上下文使它唯一" + ("" if other else "，或用 all 全部替换"))
            first = text.index(old)
            text, ends = _replace(text, ends, old, new)
            said[:] = ["已修改" + (f" {k} 处，第一处" if k > 1 else "") + "，现在是：", _around(text, first, len(new))]
            if other:
                said.append("注意：这个文件在你读过之后还有别的改动，要看就重新 read")
            return text, enc, ends, math.inf if got[2] == math.inf and not other else 0
        self._change(path, make)
        return "\n".join(said)

    def _change(self, path, make):
        """make(real path) -> (text, encoding, line ends, lines the model knows). Checking, backup and saving are one step
        for everyone who shares the lock."""
        while True:
            p = self._path(path, write=True)
            if not self.may():   # asking the user takes a while
                raise ValueError("没有执行，刚收到新消息。看完再决定还要不要做")
            try:
                with self._alone():
                    text, enc, ends, upto = make(p)
                    turn = self.turn   # another one begins when the user speaks meanwhile
                    self._keep(p, turn)
                    try:
                        os.makedirs(os.path.dirname(p), exist_ok=True)   # p is checked, so its parents are allowed too
                        _save(p, _join(text, ends), enc)
                    finally:
                        self._done(p, turn)
                    st = os.stat(p)
                    self.seen[os.path.normcase(p)] = (st.st_mtime_ns, st.st_size, upto)
                return
            except TooBig as err:
                self._without_backup(err)

    def _alone(self):
        """The page takes changes back through the backup itself, so that has to wait too."""
        both = contextlib.ExitStack()
        both.enter_context(self.lock)
        if self.backup:
            both.enter_context(self.backup.lock)
        return both

    def _fresh(self, p, path):
        got = self.seen.get(os.path.normcase(p))
        if got is None or got[2] != math.inf:
            raise ValueError(f"请先用 read 完整读一遍 {path}")
        st = os.stat(p)
        if got[:2] != (st.st_mtime_ns, st.st_size):
            del self.seen[os.path.normcase(p)]
            raise ValueError(f"{path} 在读取后被改动过，请重新 read")

    # --- taking back ---

    def _keep(self, p, turn):
        if self.backup and not self._inside(os.path.normcase(p), self.unsaved) and os.path.normcase(p) not in self.large:
            try:
                self.backup.keep(turn, p, self.by)
            except OSError as err:
                raise ValueError(f"没有改：备份不了 {p}（{err.strerror or type(err).__name__}）") from err

    def _done(self, p, turn):
        if self.backup:
            try:
                self.backup.done(turn, p, self.by)
            except OSError:     # the original is safe, and the change itself went well
                pass

    def _without_backup(self, err):
        if self.ask is None or not self.ask("action", "改了不能撤回，仍要改吗？", err.path, f"这个文件有 {err.size >> 20} MB，太大，不存备份。"):
            raise ValueError(f"已拦截：{err}，用户没有同意在不能撤回的情况下修改") from err
        self.large.add(os.path.normcase(err.path))

    def before(self, paths, turn=None):
        """Checks and backs up the files a command says it will change. Returns their real paths, for after(), which is to
        be called even if the command does not run in the end. turn: self.turn if None."""
        turn, real = self.turn if turn is None else turn, []
        for path in paths:
            p = self._path(path, write=True)
            if set("*?") & set(path) or os.path.isdir(p):
                raise ValueError(f"{path} 不是文件，要写明会改哪几个文件")
            real.append(p)
        for p in real:
            while True:
                try:
                    with self._alone():
                        self._keep(p, turn)
                    break
                except TooBig as err:
                    self._without_backup(err)
        return real

    def after(self, paths, turn=None):
        """The command ended. turn: the one given to before(), as another may have begun since."""
        for path in paths:
            try:
                p = _resolve(path)[1]
            except ValueError:      # before() did not take it either
                continue
            with self._alone():
                self._done(p, self.turn if turn is None else turn)

    def restore(self, path):
        """Take back the latest change of a file that was not taken back yet."""
        p = self._path(path, write=True)
        mine = [c for c in self.backup.changes() if os.path.normcase(c["path"]) == os.path.normcase(p) and c["state"] == "changed"] if self.backup else []
        if not mine:
            raise ValueError(f"{path} 没有能撤回的改动")
        last = mine[-1]
        with self._alone():
            got = self.backup.restore(last["id"])
        if got["touched"]:
            lines = "\n".join({"add": "+ ", "del": "- "}.get(x["op"], "  ") + x["text"] for x in self.backup.diff(last["id"], since=True))
            fence = "`" * max(3, 1 + max(map(len, re.findall("`+", lines)), default=0))
            if self.ask is None or not self.ask("action", "这个文件后来又改过，仍要撤回吗？", p,
                                                f"撤回会连后来的改动一起去掉，之后还能恢复。后来的改动：\n\n{fence}diff\n{lines}\n{fence}"):
                raise ValueError(f"没有撤回：{path} 在助手改过之后又有别的改动，用户没有同意去掉它们")
            self._path(path, write=True)
            with self._alone():
                self.backup.restore(last["id"], force=True)
        self.seen.pop(os.path.normcase(p), None)
        self.restored(last["id"])
        return "已撤回，这个新建的文件放进了回收站" if last["op"] == "new" else "已恢复到这次改动之前，要再改先重新 read"

    # --- commands ---

    def place(self, command, cwd):
        """The folder a command is to run in, checked like the command itself."""
        if not command or not command.strip():
            raise ValueError("command 不能为空")
        if "\\\\" in command or "//" in command.replace("://", ""):
            raise ValueError("命令里不允许网络路径")
        d = self._path(cwd, folder=True, use="在这里运行一条命令", once=[])
        if not os.path.isdir(d):
            raise ValueError(f"{cwd} 不存在或不是目录")
        return d

    def run(self, command, cwd):
        """Run one PowerShell command in a trusted folder after the user confirms it."""
        d = self.place(command, cwd)
        if self.confirm is None or not self.confirm(command, d):
            raise ValueError("已拦截：用户没有同意执行这条命令")
        script = "[Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + command
        proc = subprocess.Popen(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command", script], cwd=d,
                                stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                                creationflags=subprocess.CREATE_NO_WINDOW)
        try:
            out, _ = proc.communicate(timeout=self.timeout_s)
            head = f"退出码 {proc.returncode}"
        except subprocess.TimeoutExpired:
            # The whole tree, so a child the command started cannot keep running.
            subprocess.run(["taskkill", "/T", "/F", "/PID", str(proc.pid)], capture_output=True)
            out, _ = proc.communicate()
            head = f"超过 {self.timeout_s} 秒，已结束"
        text = out.decode("utf-8", "replace").replace("\r\n", "\n")
        if len(text) > OUT_CHARS:
            half = OUT_CHARS // 2
            text = f"{text[:half]}\n…（省略 {len(text) - OUT_CHARS} 字）…\n{text[-half:]}"
        return f"{head}\n{text}".rstrip()


def _real(p):
    return os.path.normcase(os.path.realpath(os.path.abspath(p)))


def _plain(path):
    if not path or not isinstance(path, str):
        raise ValueError("path 不能为空")
    if path.replace("/", "\\").startswith("\\\\"):
        raise ValueError("不允许网络路径或设备路径")
    if ":" in path[2:]:
        raise ValueError("路径里不能有冒号（只允许盘符后的冒号）")


def _resolve(path):
    """(the full path as written, in lower case; where it really leads)."""
    _plain(path)
    full = os.path.abspath(path)
    return os.path.normcase(full), os.path.realpath(full)


def _link(entry):
    return entry.is_symlink() or entry.is_junction()


def _wide(folder):
    """Whether a folder holds too much to be trusted by one click."""
    p, env = os.path.normcase(folder), os.environ.get
    home = _real(os.path.expanduser("~"))
    system = [_real(env(n)) for n in ("SystemRoot", "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "ProgramData") if env(n)]
    data = [_real(os.path.join(home, "AppData", n)) for n in ("", "Local", "LocalLow", "Roaming")]
    return os.path.dirname(p) == p or Tools._inside(home, [p]) or Tools._inside(p, system) or p in data


def _pattern(path):
    """(folder, parts of the pattern below it), without parts if there is no wildcard. [ is common in names, so not one."""
    drive, root, tail = os.path.splitroot(os.path.abspath(path))
    parts = tail.split(os.sep)
    n = next((i for i, s in enumerate(parts) if "*" in s or "?" in s), None)
    return (path, []) if n is None else (drive + root + os.sep.join(parts[:n]), parts[n:])


def _fixed_part(pattern):
    """The folder part of a pattern before its first wildcard, used to check the pattern stays in a root."""
    drive, root, tail = os.path.splitroot(os.path.normpath(pattern))
    fixed = []
    for s in tail.split(os.sep):
        if WILD & set(s):
            break
        fixed.append(s)
    return drive + root + os.sep.join(fixed) or "."


def _ansi():
    """The encoding of this Windows for old text files. Python's own answer is utf-8 when PYTHONUTF8 is set."""
    return f"cp{ctypes.windll.kernel32.GetACP()}"


def _decode(raw):
    """(text, encoding)."""
    enc = next((e for e, bom in BOMS.items() if raw.startswith(bom)), None)
    if enc is None and b"\0" in raw:
        raise ValueError("不是文本文件")
    try:
        if enc:
            text = raw[len(BOMS[enc]):].decode("utf-8" if enc == "utf-8-sig" else enc)
        else:
            try:
                text, enc = raw.decode("utf-8"), "utf-8"
            except UnicodeDecodeError:
                enc = _ansi()
                text = raw.decode(enc)
                if text.encode(enc) != raw:     # saving would change what was not edited
                    raise ValueError("不是文本文件，或编码认不出来")
    except UnicodeError as err:
        raise ValueError("不是文本文件，或编码认不出来") from err
    if "\0" in text:
        raise ValueError("不是文本文件")
    return text, enc


def _split(text):
    """(text with \\n line ends, for each of them whether it was \\r\\n)."""
    parts = text.split("\n")
    return text.replace("\r\n", "\n"), [s.endswith("\r") for s in parts[:-1]]


def _join(text, ends):
    if not any(ends):
        return text
    parts = text.split("\n")
    return "".join(s + ("\r\n" if crlf else "\n") for s, crlf in zip(parts, ends)) + parts[-1]


def _lines(p):
    """(text with \\n line ends, encoding, the line ends as in _split)."""
    with open(p, "rb") as f:
        text, enc = _decode(f.read())
    text, ends = _split(text)
    return text, enc, ends


def _load(p):
    """(text with \\n line ends, encoding, whether the file used CRLF)."""
    text, enc, ends = _lines(p)
    return text, enc, any(ends)


def _carry(old, new, ends, usual):
    """Line ends for new, which takes the place of old: a line that stays keeps its own, others are like those around."""
    n = new.count("\n")
    if not ends or all(ends) or not any(ends):
        return [ends[0] if ends else usual] * n
    a, b, out = old.split("\n"), new.split("\n"), [None] * n
    head = 0
    while head < min(len(a), len(b)) and a[head] == b[head]:
        head += 1
    tail = 0
    while tail < min(len(a), len(b)) - head and a[-1-tail] == b[-1-tail]:
        tail += 1
    a_mid, b_mid = a[head:len(a)-tail], b[head:len(b)-tail]
    pairs = [(i, i) for i in range(head)] + [(len(a)-i, len(b)-i) for i in range(1, tail+1)]
    if len(a_mid) * len(b_mid) < 4_000_000:     # comparing takes time with the square of the length
        for _, i, i2, j, j2 in difflib.SequenceMatcher(None, a_mid, b_mid, False).get_opcodes():
            pairs += [(head+i+k, head+j+k) for k in range(min(i2-i, j2-j))]
    else:
        where, at = {}, 0
        for i, s in enumerate(a_mid):
            where.setdefault(s, []).append(i)
        for j, s in enumerate(b_mid):       # the next one that is the same, unless that is far off
            same = where.get(s, ())
            k = bisect.bisect_left(same, at)
            if k < len(same) and same[k] - at < 1000:
                pairs.append((head+same[k], head+j))
                at = same[k] + 1
    for i, j in pairs:
        if i < len(ends) and j < n:
            out[j] = ends[i]
    for j in range(n):
        if out[j] is None:
            out[j] = out[j-1] if j else usual
    return out


def _replace(text, ends, old, new):
    """Every old by new, with the line ends of all the rest as they were: (text, line ends)."""
    out, parts, at, line, k = [], [], 0, 0, old.count("\n")
    while (i := text.find(old, at)) >= 0:
        before = text[at:i]
        parts += [before, new]
        n = before.count("\n")
        out += ends[line:line+n]
        line += n
        near = ends[line-1] if line else ends[0] if ends else False
        out += _carry(old, new, ends[line:line+k], near)
        line, at = line + k, i + len(old)
    return "".join(parts) + text[at:], out + ends[line:]


def _hits(files, want, regex, room, end):
    """(rows for the model, lines found, files left out, documents that are no text, whether there is more, whether time
    ran out)."""
    out, size, found, left, shut = [], 0, 0, 0, 0
    for f in files:
        if time.monotonic() > end:
            break
        try:
            st = os.stat(f)
            if not stat.S_ISREG(st.st_mode):
                continue
            if st.st_size > BIG or st.st_file_attributes & ONLINE:
                left += 1
                continue
            body = _load(f)[0]
        except (OSError, ValueError):   # in use, or not text
            name = os.path.basename(f).lower()
            shut += name.endswith(DOCUMENTS) and not name.startswith("~$")   # that is Office's note of who has it open
            continue
        if not regex and not want.search(body):
            continue
        named = False
        for i, line in enumerate(body.split("\n"), 1):
            hit = want.search(line[:REGEX_CHARS] if regex else line)
            if not hit:
                continue
            rows = ([] if named else [f]) + [f"{i}| {_clip(line, hit.start())}"]
            size += sum(len(r) + 1 for r in rows)
            if found == SEARCH_MAX or size > room and out:
                return out, found, left, shut, True, False
            out += rows
            found, named = found + 1, True
    return out, found, left, shut, False, time.monotonic() > end


def _apart(files, text, room, end):
    """_hits for a regular expression, in a process of its own: some take forever, and Python can neither interrupt one
    nor do anything else meanwhile, not even stop the task. files: only those that were checked."""
    left = max(0.1, end - time.monotonic())
    slow = "这个正则太慢，没有找完。换个写法（不要在重复里面再套重复），或把范围写小"
    try:
        got = subprocess.run([sys.executable, "-I", "-X", "utf8", os.path.abspath(__file__)], input=json.dumps([files, text, room, left]).encode(),
                             stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, timeout=left, creationflags=subprocess.CREATE_NO_WINDOW)
    except subprocess.TimeoutExpired:
        raise ValueError(slow) from None
    except OSError as err:
        raise ValueError(f"没能搜索：{err.strerror or type(err).__name__}") from err
    if got.returncode:
        raise ValueError(slow)
    got = json.loads(got.stdout)
    if isinstance(got, str):
        raise ValueError(f"正则表达式写错了：{got}")
    return got


def _match():
    """What that process does."""
    files, text, room, left = json.load(sys.stdin.buffer)
    end = time.monotonic() + left
    faulthandler.dump_traceback_later(left + 1, exit=True)     # ends it even while matching, should nobody be left to do so
    try:
        want = re.compile(text, re.I)
    except (re.error, OverflowError, RecursionError) as err:
        got = str(err)
    else:
        got = _hits(files, want, True, room, end - min(1, left/4))     # between two files there is time to tell what was found
    sys.stdout.buffer.write(json.dumps(got).encode())


def _clip(line, at=0):
    """A line that is only quoted, around a place in it."""
    if len(line) <= LINE_CHARS:
        return line
    a = max(0, min(at - LINE_CHARS // 3, len(line) - LINE_CHARS))
    return ("…" if a else "") + line[a:a+LINE_CHARS] + ("…" if a + LINE_CHARS < len(line) else "")


def _around(text, at, length):
    """The lines of a change with three before and after, numbered; of a long one the ends."""
    lines = text.split("\n")
    if lines[-1] == "":
        lines.pop()
    first = text.count("\n", 0, at)
    last = first + text.count("\n", at, at + length)
    col = at - (text.rfind("\n", 0, at) + 1)
    rows = [f"{i+1}| {_clip(lines[i], col if i == first else 0)}" for i in range(max(0, first-3), min(len(lines), last+4))]
    return "\n".join(rows if len(rows) <= 20 else [*rows[:10], "…", *rows[-10:]])


def _closest(text, old):
    """The passage most like the one that was not found, for the model to copy."""
    want, lines = old.split("\n"), text.split("\n")
    k = max(range(len(want)), key=lambda i: len(want[i].strip()))   # the line that says most
    if not want[k].strip() or len(want[k]) > 1000 or len(text) > 2_000_000:
        return ""
    near = difflib.get_close_matches(want[k].strip(), {s.strip() for s in lines if s.strip() and len(s) <= 1000}, 1, 0.6)
    if not near:
        return ""
    i = next(i for i, s in enumerate(lines) if s.strip() == near[0])
    a = max(0, i - k)
    rows = [f"{j+1}| {_clip(lines[j])}" for j in range(a, min(len(lines), a + min(len(want), 20)))]
    return "。最像的是：\n" + "\n".join(rows)


def _encode(text, enc):
    return text.encode(enc) if enc == "utf-8-sig" else BOMS.get(enc, b"") + text.encode(enc)


def _save(p, text, enc):
    """Either all of it is written or the file stays as it was. text: with the line ends it is to have."""
    try:
        raw = _encode(text, enc)
    except UnicodeEncodeError as err:
        bad = "".join(dict.fromkeys(c for c in text if not _fits(c, enc)))[:10]
        if enc.startswith("utf"):
            raise ValueError(f"没有写入，文件没有变：内容里有无效字符 {ascii(bad)}") from err
        name = "GBK" if enc.lower() in ("cp936", "gbk") else enc
        raise ValueError(f"没有写入，文件没有变：它是 {name} 编码，写不了“{bad}”。换掉这些字，或问用户要不要把文件转成 UTF-8") from err
    _put(p, lambda f: f.write(raw))


def _put(p, fill):
    """Replace or create a file in one step. fill(f) writes what it is to hold."""
    old = os.path.exists(p)
    fd, tmp = tempfile.mkstemp(".tmp", "~", os.path.dirname(p))
    try:
        with open(fd, "wb") as f:
            fill(f)
        # Unlike a rename this keeps who may open the file and its attributes.
        if not old or not ctypes.windll.kernel32.ReplaceFileW(p, tmp, None, 0, None, None):
            os.replace(tmp, p)
    except BaseException:
        if os.path.exists(p) or not old:   # else it is all that is left of the file
            os.remove(tmp)
        raise


def _fits(c, enc):
    try:
        c.encode(enc)
        return True
    except UnicodeEncodeError:
        return False


if __name__ == "__main__":
    _match()
