"""What files were before the assistant changed them, so that a change can be taken back and put there again
(docs/file-work-design.md). One Backup per conversation, used by everyone who works for it.

The folder holds every content once, named by its hash, and index.json, the changes in order. A content is on the disk
before the index names it, and the index before a file is touched, so a crash at any point loses nothing.
"""
import ctypes
from ctypes import wintypes
import difflib
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile
import threading
import time

from tools import BIG, TooBig, _clip, _decode, _put, _split

CONTEXT = 3         # lines around a difference
DIFF_ROWS = 400     # of a difference shown
DIFF_LINES = 5000   # with more lines than this between the first and the last difference they are not matched up
UNKNOWN = "?"       # as a hash: the program ended before it could note what the file became


def recycle_bin(path):
    """OSError if it could not be moved there."""
    _shell_delete(path, 0x40)   # FOF_ALLOWUNDO


def _shell_delete(path, how):
    class Op(ctypes.Structure):
        _fields_ = [("hwnd", wintypes.HWND), ("func", wintypes.UINT), ("source", wintypes.LPCWSTR), ("target", wintypes.LPCWSTR),
                    ("flags", ctypes.c_ushort), ("aborted", wintypes.BOOL), ("names", ctypes.c_void_p), ("title", wintypes.LPCWSTR)]
    op = Op(func=3, source=os.path.abspath(path) + "\0", flags=how | 0x414)     # FO_DELETE; no window, question or message
    code = ctypes.windll.shell32.SHFileOperationW(ctypes.byref(op))
    if code or op.aborted or os.path.exists(path):
        raise OSError(f"没能放进回收站（{code:#x}）")


class Backup:
    def __init__(self, folder, days=30, recycle=recycle_bin, most=BIG):
        """folder: made when first needed. recycle(path) takes away a file the assistant had made. most: bytes of a file.
        Only one object may use a folder at a time."""
        self.folder, self.days, self.recycle, self.most = Path(folder), days, recycle, most
        self.lock = threading.RLock()   # held by the tools too, from the check of a file to its saving
        self.index = self.folder/"index.json"
        self.items = []     # dict(id, path, turn, by, at, state, old, new, back): hashes, None where there was no file
        try:
            self.items = json.loads(self.index.read_text("utf8"))["items"]
        except FileNotFoundError:
            pass
        except (ValueError, KeyError, TypeError):   # put aside, as the originals may still be wanted
            os.replace(self.index, self.folder/f"index.bad-{time.time_ns()}.json")
        self._settle()

    def _settle(self):
        """What was under way when the program ended: either nothing happened yet, or something did that was not noted."""
        for r in list(self.items):
            if "new" not in r:
                try:
                    now = _sum(r["path"])
                except OSError:
                    now = UNKNOWN
                if now == r["old"]:
                    self.items.remove(r)
                else:
                    r["new"] = now and UNKNOWN

    # --- around a change ---

    def keep(self, turn, path, by=""):
        """Before a change. Only the first in a turn is kept, unless someone else changed the file in between: taking back
        must not take theirs along. TooBig if it is too big for that; the file must not be changed if this fails."""
        with self.lock:
            size = os.path.getsize(path) if os.path.isfile(path) else 0
            if size > self.most:
                raise TooBig(path, size)
            last = self._last(path)
            if last and (last["turn"], last["by"], last["state"]) == (turn, by, "changed") and ("new" not in last or last["new"] == _sum(path)):
                return
            old = self._store(path)
            now = round(1000*time.time())
            # Never used again, even after all of them were dropped: old entries of the conversation still name theirs.
            number = max([now, *(int(r["id"][1:], 16)+1 for r in self.items)])
            self.items.append(dict(id=f"f{number:x}", path=path, turn=turn, by=by, at=now, state="changed", old=old))
            try:
                self._write()
            except BaseException:
                self.items.pop()
                raise

    def done(self, turn, path, by=None):
        """After every change, and also if it did not come to one."""
        with self.lock:
            r = self._last(path, lambda r: r["turn"] == turn and by in (None, r["by"]) and r["state"] == "changed")
            if r is None:
                return
            try:
                r["new"] = _sum(path)
                if r["new"] and os.path.getsize(path) <= self.most:
                    r["new"] = self._store(path)    # to tell later what the user changed since
            except OSError:
                r["new"] = UNKNOWN
            r["at"] = round(1000*time.time())
            self._write()

    # --- what was changed ---

    def changes(self, turn=None, by=None):
        """Oldest first, without those that came to nothing."""
        with self.lock:
            return [dict(id=r["id"], path=r["path"], op="new" if r["old"] is None else "deleted" if r["new"] is None else "changed",
                         state=r["state"], turn=r["turn"], by=r["by"], at=r["at"])
                    for r in self.items if "new" in r and r["new"] != r["old"] and turn in (None, r["turn"]) and by in (None, r["by"])]

    def diff(self, ident, since=False):
        """What the assistant changed, or since: what was changed after that. Lines of dict(op, text) with some around them."""
        with self.lock:
            r = self._get(ident)
            new = None if r["new"] is None else self._blob(r["new"])
            known = new is None or new.exists()
            note = [] if known else [_row("same", "（没有存下助手改完时的样子，下面是改之前和现在的区别）")]
            if not known:
                new = Path(r["path"])
            old = None if r["old"] is None else self._blob(r["old"])
            a, b = (new, Path(r["path"])) if since and known else (old, new)
            try:
                a, b = _text(a, self.most), _text(b, self.most)
            except ValueError as err:
                return [_row("same", f"（{err}）")]
            except OSError as err:
                return [_row("same", f"（打不开文件：{err.strerror}）")]
        return note + _compare(a, b)

    # --- taking back ---

    def restore(self, ident, force=False):
        """The file as it was before. touched: it is not what the assistant left, so without force nothing was done."""
        with self.lock:
            r = self._get(ident)
            if r["state"] == "restored":
                return dict(state="restored", touched=False)
            path, now = self._place(r), _sum(r["path"])
            if now == r["old"]:     # someone else did it, or the program ended before it was noted
                if "back" not in r:
                    r["back"] = r["new"] if r["new"] is None or self._blob(r["new"]).exists() else r["old"]
            else:
                if now != r["new"] and not force:
                    return dict(state="changed", touched=True)
                back = self._store(path)
                if back != now and not force:
                    return dict(state="changed", touched=True)
                r["back"] = back
                self._write()
                try:
                    self._bring(path, r["old"])
                except BaseException:
                    del r["back"]
                    raise
            r["state"] = "restored"
            self._write()
            return dict(state="restored", touched=False)

    def redo(self, ident):
        """Puts back what restore() took away. touched: the file was changed since, so nothing was done."""
        with self.lock:
            r = self._get(ident)
            if r["state"] == "changed":
                return dict(state="changed", touched=False)
            path, now = self._place(r), _sum(r["path"])
            if now != r["back"]:
                if now != r["old"]:
                    return dict(state="restored", touched=True)
                self._bring(path, r["back"])
            # "new" stays what the assistant had made: if the user's own changes came back too, restoring asks again.
            r["state"] = "changed"
            del r["back"]
            self._write()
            return dict(state="changed", touched=False)

    def prune(self):
        """Drops what is older than days, and the folder once it is empty."""
        with self.lock:
            if not self.folder.is_dir():
                return
            since = time.time() - 86400*self.days
            self.items = [r for r in self.items if r["at"] >= 1000*since and ("new" not in r or r["new"] != r["old"])]
            if self.items:
                self._write()
            else:
                self.index.unlink(missing_ok=True)
            used = {r.get(k) for r in self.items for k in ("old", "new", "back")}
            files = [f for f in self.folder.iterdir() if f != self.index and f.name not in used]
            spoilt = any(f.name.startswith("index.bad-") for f in files)    # it is not known what is still wanted
            for f in files:
                if not spoilt or f.stat().st_mtime < since:
                    f.unlink()
            if not any(self.folder.iterdir()):
                self.folder.rmdir()

    # --- inside ---

    def _get(self, ident):
        r = next((r for r in self.items if r["id"] == ident and "new" in r), None)
        if r is None:
            raise ValueError("没有这条改动的备份，可能已经过期")
        return r

    def _last(self, path, fits=lambda r: True):
        key = os.path.normcase(path)
        return next((r for r in reversed(self.items) if os.path.normcase(r["path"]) == key and fits(r)), None)

    def _blob(self, name):
        return self.folder/("unknown" if name == UNKNOWN else name)

    @staticmethod
    def _place(r):
        """The file, unless its path leads somewhere else by now."""
        path = r["path"]
        if os.path.normcase(os.path.realpath(path)) != os.path.normcase(path):
            raise ValueError(f"{path} 现在指向别的位置，没有动它")
        if os.path.isdir(path):
            raise ValueError(f"{path} 现在是文件夹，没有动它")
        return path

    def _store(self, path):
        """Copies a file here and returns its hash, None without a file."""
        if not os.path.isfile(path):
            return None
        self.folder.mkdir(parents=True, exist_ok=True)
        fd, tmp = tempfile.mkstemp(".tmp", "~", self.folder)
        try:
            with open(fd, "wb") as f, open(path, "rb") as src:
                h = hashlib.sha256()
                while piece := src.read(1 << 20):
                    h.update(piece)
                    f.write(piece)
                f.flush()
                os.fsync(f.fileno())
            _move(tmp, self._blob(h.hexdigest()))
        except BaseException:
            os.remove(tmp)
            raise
        return h.hexdigest()

    def _bring(self, path, name):
        """Has the file hold a content kept here, or be gone."""
        if name is None:
            self.recycle(path)
            return
        blob = self._blob(name)
        if _sum(blob) != name:
            raise ValueError("存的备份丢了或坏了，没有动文件")
        os.makedirs(os.path.dirname(path), exist_ok=True)
        with open(blob, "rb") as src:
            _put(path, lambda f: shutil.copyfileobj(src, f, 1 << 20))

    def _write(self):
        self.folder.mkdir(parents=True, exist_ok=True)
        tmp = self.folder/"index.tmp"
        with open(tmp, "w", encoding="utf8") as f:
            json.dump(dict(version=1, items=self.items), f, ensure_ascii=False, indent=1)
            f.flush()
            os.fsync(f.fileno())
        _move(tmp, self.index)


def _move(tmp, to):
    for left in range(5, -1, -1):
        try:
            return os.replace(tmp, to)
        except PermissionError:     # a virus scanner or the indexer looks at it
            if not left:
                raise
            time.sleep(0.05)


def _sum(path):
    """The hash of a file, None without one."""
    try:
        with open(path, "rb") as f:
            return hashlib.file_digest(f, "sha256").hexdigest()
    except FileNotFoundError:
        return None


def _row(op, text):
    return dict(op=op, text=text)


def _text(path, most):
    """(lines, everything that is not in them: the encoding and line ends), nothing where there is no file."""
    if path is None or not path.exists():
        return [], None
    if path.stat().st_size > most:
        raise ValueError("文件太大，看不了区别")
    try:
        text, enc = _decode(path.read_bytes())
    except ValueError:
        raise ValueError("不是文本文件，看不了区别") from None
    text, ends = _split(text)
    lines = text.split("\n")
    return lines[:-1] if lines[-1] == "" else lines, (enc, ends, lines[-1] == "")


def _compare(a, b):
    (a, form_a), (b, form_b) = a, b
    if a == b:
        return [] if form_a == form_b else [_row("same", "（文字没有变，只有编码、换行符，或文件是空的还是没有，不一样）")]
    head = 0
    while head < min(len(a), len(b)) and a[head] == b[head]:
        head += 1
    tail = 0
    while tail < min(len(a), len(b)) - head and a[-1-tail] == b[-1-tail]:
        tail += 1
    i2, j2 = len(a)-tail, len(b)-tail
    if i2 - head + j2 - head > DIFF_LINES:
        blocks = [("replace", head, i2, head, j2)]
    else:
        blocks = [(op, i+head, i_+head, j+head, j_+head) for op, i, i_, j, j_ in difflib.SequenceMatcher(None, a[head:i2], b[head:j2], False).get_opcodes()]
    rows, shown = [], 0     # shown: lines of a dealt with
    for op, i, i_, j, j_ in blocks:
        if op == "equal":
            continue
        start = max(shown, i - CONTEXT)
        if rows:    # what follows the one before, as far as the two do not meet
            stop = min(start, shown + CONTEXT)
            rows += [_row("same", _clip(s)) for s in a[shown:stop]]
            shown = stop
        if start > shown:
            rows.append(_row("same", "…"))
        rows += [_row("same", _clip(s)) for s in a[start:i]] + [_row("del", _clip(s)) for s in a[i:i_]] + [_row("add", _clip(s)) for s in b[j:j_]]
        shown = i_
        if len(rows) > DIFF_ROWS:
            return rows[:DIFF_ROWS] + [_row("same", "…（太多，后面的没有显示）")]
    rows += [_row("same", _clip(s)) for s in a[shown:shown+CONTEXT]]
    return rows + ([_row("same", "…")] if shown + CONTEXT < len(a) else [])
