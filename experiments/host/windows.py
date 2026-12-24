"""Any window of the user's desktop, not only the test files: which ones there are, one of them as a Desk, and opening
an app from the Start menu."""
import ctypes
from ctypes import wintypes
import difflib
import json
import os
import re
import subprocess
import sys
import threading
import time
import winreg
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/"desktop"))
import desk  # noqa: E402

_u32 = ctypes.WinDLL("user32")   # own instance: the types below must not leak into other users of windll
_u32.GetAncestor.restype, _u32.GetAncestor.argtypes = wintypes.HWND, [wintypes.HWND, wintypes.UINT]
_u32.GetWindow.restype, _u32.GetWindow.argtypes = wintypes.HWND, [wintypes.HWND, wintypes.UINT]
_u32.WindowFromPoint.restype, _u32.WindowFromPoint.argtypes = wintypes.HWND, [wintypes.POINT]
_u32.GetForegroundWindow.restype = wintypes.HWND
for _f in (_u32.IsWindow, _u32.IsWindowVisible, _u32.IsIconic):
    _f.argtypes = [wintypes.HWND]
_u32.MonitorFromWindow.restype, _u32.MonitorFromWindow.argtypes = wintypes.HANDLE, [wintypes.HWND, wintypes.DWORD]
GA_ROOT, GA_ROOTOWNER, GW_OWNER = 2, 3, 4
_k32, _adv = ctypes.WinDLL("kernel32", use_last_error=True), ctypes.WinDLL("advapi32", use_last_error=True)
_k32.OpenProcess.restype, _k32.OpenProcess.argtypes = wintypes.HANDLE, [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
_k32.CloseHandle.argtypes = [wintypes.HANDLE]
_adv.OpenProcessToken.argtypes = [wintypes.HANDLE, wintypes.DWORD, ctypes.POINTER(wintypes.HANDLE)]
_adv.GetTokenInformation.argtypes = [wintypes.HANDLE, ctypes.c_int, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(wintypes.DWORD)]
_adv.GetSidSubAuthorityCount.restype, _adv.GetSidSubAuthorityCount.argtypes = ctypes.POINTER(ctypes.c_ubyte), [ctypes.c_void_p]
_adv.GetSidSubAuthority.restype, _adv.GetSidSubAuthority.argtypes = ctypes.POINTER(wintypes.DWORD), [ctypes.c_void_p, wintypes.DWORD]
_k32.CreateToolhelp32Snapshot.restype, _k32.CreateToolhelp32Snapshot.argtypes = wintypes.HANDLE, [wintypes.DWORD, wintypes.DWORD]
for _f in (_k32.Process32FirstW, _k32.Process32NextW):
    _f.argtypes = [wintypes.HANDLE, ctypes.c_void_p]
_u32.OpenInputDesktop.restype, _u32.OpenInputDesktop.argtypes = wintypes.HANDLE, [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
_u32.CloseDesktop.argtypes = [wintypes.HANDLE]
ACCESS_DENIED = 5
SHELL = {"Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow"}
OPEN_S = 15        # an app gets this long to show a window
SAME_S = 3         # an app that only brings its open window to the front shows no new one
PAGE_S = 1         # a page opened in a browser that is in front already
# What people call an app: its name in the Start menu.
ALIASES = {"ppt": "powerpoint", "vscode": "visual studio code", "vs code": "visual studio code", "谷歌浏览器": "google chrome",
           "谷歌": "google chrome", "edge 浏览器": "microsoft edge", "edge浏览器": "microsoft edge", "火狐": "firefox",
           "火狐浏览器": "firefox", "资源管理器": "文件资源管理器", "文件管理器": "文件资源管理器", "cmd": "命令提示符",
           "notepad": "记事本", "mspaint": "画图", "calc": "计算器", "calculator": "计算器", "explorer": "文件资源管理器"}
BROWSERS = {"chrome": "google chrome", "msedge": "microsoft edge"}   # by process name
MARGIN = 4         # pixels around our own windows that count as theirs, as in the shell's StepAside


class LastInput(ctypes.Structure):
    _fields_ = [("cbSize", wintypes.UINT), ("dwTime", wintypes.DWORD)]


def last_input():
    """When the keyboard or mouse was last used, by the user or by us (monotonic)."""
    info = LastInput(ctypes.sizeof(LastInput))
    _u32.GetLastInputInfo(ctypes.byref(info))
    return time.monotonic()-((_k32.GetTickCount()-info.dwTime) & 0xFFFFFFFF)/1000


def title(h):
    buf = ctypes.create_unicode_buffer(512)
    desk.user32.GetWindowTextW(h, buf, 512)
    return desk.one_line(buf.value)


def _class(h):
    buf = ctypes.create_unicode_buffer(64)
    desk.user32.GetClassNameW(h, buf, 64)
    return buf.value


def cloaked(h):
    """Shown as far as Windows says, but not on screen: suspended store apps, windows on another virtual desktop."""
    v = wintypes.DWORD()
    ctypes.windll.dwmapi.DwmGetWindowAttribute(wintypes.HWND(h), 14, ctypes.byref(v), 4)   # DWMWA_CLOAKED
    return bool(v.value)


def alive(h):
    return bool(h and _u32.IsWindow(h) and _u32.IsWindowVisible(h) and not cloaked(h))


def is_main(h):
    """Whether h is a window a user would name: one with a place in the taskbar, not a popup of another."""
    style = _u32.GetWindowLongW(wintypes.HWND(h), -20)   # GWL_EXSTYLE
    if style & 0x80 or _u32.GetWindow(h, GW_OWNER) and not style & 0x40000:   # tool window; owned and not APPWINDOW
        return False
    return bool(title(h)) and _class(h) not in SHELL and alive(h)


def main_windows(mine=()):
    """Front to back, without those of the processes in mine."""
    return [h for h in desk.windows(None) if is_main(h) and desk.pid_of(h) not in mine]


def front_window(mine=()):
    """The window the user is at, else the one they were at last; None when none is open."""
    root = _u32.GetAncestor(_u32.GetForegroundWindow(), GA_ROOTOWNER)
    if root and is_main(root) and desk.pid_of(root) not in mine:
        return root
    now = [h for h in main_windows(mine) if not _u32.IsIconic(h)]
    # What stays on top of everything, such as the floating ball of a chat app, comes first wherever the user was.
    return next((h for h in now if not _u32.GetWindowLongW(wintypes.HWND(h), -20) & 0x8), now[0] if now else None)   # WS_EX_TOPMOST


def main_of(h):
    """The window h belongs to: h may be a menu or a dialog of it that has the focus. h itself when there is none."""
    root = _u32.GetAncestor(h, GA_ROOTOWNER)
    if root and is_main(root):
        return root
    if _class(h) in SHELL:
        return h
    return next((x for x in desk.windows(None) if desk.pid_of(x) == desk.pid_of(h) and is_main(x)), h)


def screen_of(h):
    """The bounds of the screen that window h is on most."""
    info = (wintypes.DWORD*10)(40)   # MONITORINFO: its size, the screen, the part without the taskbar, flags
    _u32.GetMonitorInfoW(wintypes.HANDLE(_u32.MonitorFromWindow(h, 2)), ctypes.byref(info))   # MONITOR_DEFAULTTONEAREST
    return tuple(ctypes.c_long(v).value for v in info[1:5])


def screenshot(rect):
    """What is on the screen there. Our own windows keep out of it by themselves, see the shell's Native.cs."""
    from PIL import ImageGrab
    return ImageGrab.grab(rect, all_screens=True).convert("RGB")


def at(point=None):
    """The window at the point, or the one in front: also a menu or a dialog, or part of Windows itself."""
    h = _u32.WindowFromPoint(wintypes.POINT(*point)) if point else _u32.GetForegroundWindow()
    return h and _u32.GetAncestor(h, GA_ROOT)


def is_mine(point, mine):
    """See hands.Hands: whether the window at the point, or with the focus, belongs to one of the processes in mine."""
    h = at(point)
    return bool(h) and desk.pid_of(h) in mine



def integrity(pid):
    """The integrity level of a process: 0x2000 for a usual one, 0x3000 as administrator. None if it cannot be told."""
    process, token = _k32.OpenProcess(0x1000, False, pid), wintypes.HANDLE()   # PROCESS_QUERY_LIMITED_INFORMATION
    try:
        if not process or not _adv.OpenProcessToken(process, 8, ctypes.byref(token)):   # TOKEN_QUERY
            return 0x3000 if ctypes.get_last_error() == ACCESS_DENIED else None   # kept from us: another account's, or above us
        buf, n = ctypes.create_string_buffer(256), wintypes.DWORD()
        if not _adv.GetTokenInformation(token, 25, buf, 256, ctypes.byref(n)):   # TokenIntegrityLevel
            return None
        sid = ctypes.cast(buf, ctypes.POINTER(ctypes.c_void_p))[0]
        return _adv.GetSidSubAuthority(sid, _adv.GetSidSubAuthorityCount(sid)[0]-1)[0]
    finally:
        for h in (token.value, process):
            if h:
                _k32.CloseHandle(h)


class ProcessEntry(ctypes.Structure):
    _fields_ = [("dwSize", wintypes.DWORD), ("cntUsage", wintypes.DWORD), ("pid", wintypes.DWORD), ("heap", ctypes.c_size_t),
                ("module", wintypes.DWORD), ("threads", wintypes.DWORD), ("parent", wintypes.DWORD), ("pri", wintypes.LONG),
                ("flags", wintypes.DWORD), ("exe", wintypes.WCHAR*260)]


def pids(exe):
    """The processes of that name, also those of other accounts."""
    out, entry = set(), ProcessEntry(ctypes.sizeof(ProcessEntry))
    snap = _k32.CreateToolhelp32Snapshot(2, 0)   # TH32CS_SNAPPROCESS
    more = _k32.Process32FirstW(snap, ctypes.byref(entry))
    while more:
        if entry.exe.lower() == exe:
            out.add(entry.pid)
        more = _k32.Process32NextW(snap, ctypes.byref(entry))
    _k32.CloseHandle(snap)
    return out


def shut_out():
    """Whether the user is at a desktop of Windows' own that is kept from us: a permission prompt or the lock screen."""
    h = _u32.OpenInputDesktop(0, False, 1)   # DESKTOP_READOBJECTS
    if h:
        _u32.CloseDesktop(h)
    return not h


def asking_permission():
    """Whether Windows' permission prompt (UAC) is up: on its own desktop, or in front on ours when set so. The lock screen
    is none."""
    if shut_out():
        return bool(pids("consent.exe"))
    h = _u32.GetForegroundWindow()
    return bool(h) and desk.process(h) in ("", "consent") and desk.pid_of(h) in pids("consent.exe")   # listing them takes longer


def elevated(h):
    """Whether Windows keeps our input from the window: its process runs at a higher level than ours."""
    level = integrity(desk.pid_of(h))
    return level is not None and level > (integrity(os.getpid()) or 0x2000)


def ours_near(points, mine):
    """Whether a window of the processes in mine may be at one of the points or between them. Rather yes than no: by the
    box around the points, and cloaked windows count, since the bar is cloaked while aside and may be about to return.
    Click-through ones (marks) do not."""
    xs, ys = [p[0] for p in points], [p[1] for p in points]
    for h in desk.windows(None):
        if desk.pid_of(h) not in mine or _u32.GetWindowLongW(wintypes.HWND(h), -20) & 0x20:   # WS_EX_TRANSPARENT
            continue
        r = wintypes.RECT()
        desk.user32.GetWindowRect(h, ctypes.byref(r))
        if (r.left-MARGIN <= max(xs) and min(xs) <= r.right+MARGIN and r.top-MARGIN <= max(ys) and min(ys) <= r.bottom+MARGIN):
            return True
    return False


class Window(desk.Desk):
    """One window that is already open, through the UI Automation connection of a started Desk."""

    def __init__(self, base, hwnd):
        super().__init__()
        self.uia, self.req, self.hwnd, self.me, self.secrets = base.uia, base.req, hwnd, base.me, base.secrets

    def tops(self):
        """The window and its own popups. Apps such as Excel or a browser show several documents in one process, and
        store apps share one: only popups that belong to this window, or to none in particular (menus), count."""
        pid = desk.pid_of(self.hwnd)
        return [self.hwnd] + [h for h in desk.windows(None) if h != self.hwnd and desk.pid_of(h) == pid
                              and not cloaked(h) and self._ours(h)]

    def _ours(self, h):
        owner = _u32.GetAncestor(h, GA_ROOTOWNER)
        return owner == self.hwnd or owner == h and not is_main(h)

    def ahead(self, h):
        return bool(h) and (h == self.hwnd or desk.pid_of(h) == desk.pid_of(self.hwnd) and self._ours(h))

    def front(self):
        """In front and restored, or an error: input would land in another window."""
        if not alive(self.hwnd):
            raise ValueError("这个窗口已经关了，未执行")
        if self.ahead(_u32.GetForegroundWindow()):
            return
        desk.check_halt()
        if _u32.IsIconic(self.hwnd):
            if not desk.answers(self.hwnd):
                raise ValueError("没能把这个窗口切到前面，未执行")
            desk.user32.ShowWindow(self.hwnd, 9)   # SW_RESTORE
        for _ in range(3):
            desk.nudge()   # any input of ours lets this process set the foreground
            desk.user32.SetForegroundWindow(self.hwnd)
            time.sleep(0.08)
            if self.ahead(_u32.GetForegroundWindow()):
                return
        raise ValueError("没能把这个窗口切到前面，未执行")


def hung(h):
    """Whether the program of the window does not answer: reading it would wait for that."""
    return bool(_u32.IsHungAppWindow(wintypes.HWND(h)))


def password_fields(base, rect, mine):
    """Where password fields are to be seen on that part of the screen, in any window. mine: see is_mine; our own windows are
    not in a screenshot, so what is under them is in sight there."""
    out = []
    for h in desk.windows(None):
        w = Window(base, h)
        l, t, r, b = w.frame_rect()
        if desk.pid_of(h) in mine or max(l, rect[0]) >= min(r, rect[2]) or max(t, rect[1]) >= min(b, rect[3]) or cloaked(h) or hung(h):
            continue
        w.tops = lambda h=h: [h]
        for l, t, r, b in (n.rect for n in [n for n in w.read() if n.secret] + w.unseen):
            spots = [(x, y) for x in (l+1, (l+r)//2, r-2) for y in (t+1, (t+b)//2, b-2)]
            if any((top := at(p)) == h or top and desk.pid_of(top) in mine for p in spots):
                out.append((l, t, r, b))
    return out


def default_browser():
    """The process name of the browser that opens links; "" if it cannot be told."""
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, r"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice") as k:
            ident = winreg.QueryValueEx(k, "ProgId")[0]
        with winreg.OpenKey(winreg.HKEY_CLASSES_ROOT, ident + r"\shell\open\command") as k:
            command = winreg.QueryValueEx(k, "")[0]
    except OSError:
        return ""
    found = re.match(r'"([^"]+)"|(\S+)', command)
    return Path(found[1] or found[2]).stem.lower() if found else ""


def browse(url):
    """Open a page in the default browser, or one of the Windows settings."""
    os.startfile(url)


class Apps:
    """What the Start menu can open: [(name, id)], read ahead (see warm) or when first asked for, and again when a name
    is not found."""

    def __init__(self):
        self.all = None

    def read(self):
        out = subprocess.run(["powershell.exe", "-NoProfile", "-NonInteractive", "-Command",
                              "[Console]::OutputEncoding=[Text.Encoding]::UTF8; ConvertTo-Json -Compress @(Get-StartApps | Select-Object Name,AppID)"],
                             capture_output=True, timeout=30, creationflags=subprocess.CREATE_NO_WINDOW, stdin=subprocess.DEVNULL)
        self.all = [(x["Name"], x["AppID"]) for x in json.loads(out.stdout.decode("utf8") or "[]")]

    def warm(self):
        """Read the list on a thread of its own: it takes over a second, which the first open need not wait for."""
        def read():
            try:
                self.read()
            except Exception:   # it is read again when asked for
                pass
        threading.Thread(target=read, daemon=True).start()

    @staticmethod
    def wanted(name):
        want = name.strip().lower().removesuffix(".exe")
        if want in ("浏览器", "默认浏览器", "browser"):
            want = default_browser() or want
            return BROWSERS.get(want, want)
        return ALIASES.get(want, want)

    def find(self, name):
        """The apps a name may mean: those called so, else those whose name, else whose id, has it as whole words or, in
        the name, at the end. "QQ" is not taken for "QQ音乐": see near()."""
        want = self.wanted(name)
        whole = re.compile(rf"(?<!\w){re.escape(want)}(?!\w)")
        for fresh in (self.all is None, True):
            if fresh:
                self.read()
            for fits in (lambda n, i: n.lower() == want, lambda n, i: whole.search(n.lower()) or n.lower().endswith(want),
                         lambda n, i: whole.search(i.lower())):
                if hits := [x for x in self.all if fits(*x)]:
                    return hits
        return []

    def near(self, name):
        """Names to offer when find() has none: those that contain it, then those spelled like it."""
        want, names = self.wanted(name), {n.lower(): n for n, _ in self.all or ()}
        close = [x for x in names if want in x] + difflib.get_close_matches(want, names, 5, 0.6)
        return [names[x] for x in dict.fromkeys(close)][:5]

    def start(self, app_id):
        os.startfile("shell:AppsFolder\\" + app_id)


def opened(before, was, mine=(), stop=lambda: False, page=""):
    """Wait for the window an app shows after it was started. before: the main windows then; was: the one in front.
    None if none came or stop() said so. page: a page was opened in the browser of this process name, which may show it
    in a window it has."""
    start = time.monotonic()
    while (took := time.monotonic()-start) < OPEN_S and not stop():
        new = [h for h in main_windows(mine) if h not in before]
        if new:
            time.sleep(0.5)   # a splash screen may give way to the real window
            return next((h for h in main_windows(mine) if h not in before), None) or new[0]
        now = front_window(mine)
        if now and (took >= SAME_S and now != was or page and took >= PAGE_S and desk.exe_of(now) == page):
            return now
        time.sleep(0.15)
    return None
