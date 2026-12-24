"""The user's own keyboard and mouse, told apart from ours, for taking over a running task.

Low-level hooks see all input before any window does. Ours carries desk.OURS; anything else is the user's (or another
program acting for them, such as remote desktop). A key, a mouse button or the wheel pauses the task at once: desk.HALT
drops our input not yet sent, then the session hears of it (core.Session.grab). Moving the mouse does not: our clicks
are one SendInput, so a moving pointer cannot shift them. A drag takes many, so during one (desk.DRAGGING) it does. Esc twice within STOP_S stops the task. GO_KEY stands for
the product's continue button: it carries on after a takeover and never reaches the app.
"""
import ctypes
from ctypes import wintypes
import threading
import time

import desk

STOP_S = 0.6
GO_KEY = 0x78   # F9
WH_KEYBOARD_LL, WH_MOUSE_LL = 13, 14
KEY_DOWN = {0x100, 0x104}   # WM_KEYDOWN, WM_SYSKEYDOWN
KEY_UP = {0x101, 0x105}
BUTTONS = {0x201: "单击", 0x204: "右击", 0x207: "中键单击", 0x20B: "侧键单击"}
WHEELS = {0x20A, 0x20E}
MOVE = 0x200
ESC = 0x1B
MODS = {0x10: "shift", 0xA0: "shift", 0xA1: "shift", 0x11: "ctrl", 0xA2: "ctrl", 0xA3: "ctrl",
        0x12: "alt", 0xA4: "alt", 0xA5: "alt", 0x5B: "win", 0x5C: "win"}
# Keys told by name. Keys that write a character (space, minus, ...) count as typing unless ctrl, alt or win is held.
NAMES = {v: k for k, v in desk.VK.items() if k not in (*desk.MODIFIERS, "space", "minus", "equal", "grave")}

LRESULT = ctypes.c_ssize_t
HOOKPROC = ctypes.WINFUNCTYPE(LRESULT, ctypes.c_int, wintypes.WPARAM, wintypes.LPARAM)
_u32 = ctypes.WinDLL("user32", use_last_error=True)   # own instance: argtypes below must not leak
_u32.SetWindowsHookExW.restype, _u32.SetWindowsHookExW.argtypes = ctypes.c_void_p, [
    ctypes.c_int, HOOKPROC, ctypes.c_void_p, wintypes.DWORD]
_u32.CallNextHookEx.restype, _u32.CallNextHookEx.argtypes = LRESULT, [
    ctypes.c_void_p, ctypes.c_int, wintypes.WPARAM, wintypes.LPARAM]
_u32.UnhookWindowsHookEx.argtypes = [ctypes.c_void_p]
_k32 = ctypes.WinDLL("kernel32")
_k32.GetModuleHandleW.restype, _k32.GetModuleHandleW.argtypes = ctypes.c_void_p, [ctypes.c_wchar_p]


def ignore(*args):
    pass


class KBDLLHOOKSTRUCT(ctypes.Structure):
    _fields_ = [("vkCode", wintypes.DWORD), ("scanCode", wintypes.DWORD), ("flags", wintypes.DWORD),
                ("time", wintypes.DWORD), ("dwExtraInfo", ctypes.c_size_t)]


class MSLLHOOKSTRUCT(ctypes.Structure):
    _fields_ = [("pt", wintypes.POINT), ("mouseData", wintypes.DWORD), ("flags", wintypes.DWORD),
                ("time", wintypes.DWORD), ("dwExtraInfo", ctypes.c_size_t)]


def key_name(vk, mods):
    """How a key the user pressed is told to the model: "按 ctrl+z", "按 enter", "打字", or None for a bare
    modifier. Plain characters are only counted: the view shows what they wrote, and a password field must not leak."""
    if vk in MODS:
        return None
    held = [m for m in desk.MODIFIERS if m in mods]
    name = NAMES.get(vk) or next((k for k, v in desk.VK.items() if v == vk), None) or (
        chr(vk).lower() if 0x30 <= vk <= 0x5A else None)
    if name and (vk in NAMES or set(held) - {"shift"}):
        return "按 " + "+".join(held + [name])
    return "打字"


class Hands:
    """Hooks on their own thread with a message loop. on_touch(kind, info) and on_stop() run on the asyncio loop:
    kind "key" with info the key's description (None for a bare modifier), or a button name from BUTTONS with the
    screen point, or "滚轮"."""

    def __init__(self, loop, on_touch, on_stop, on_go=ignore, mine=None):
        """mine(point), for a key mine(None): whether the assistant's own window is under it or has the focus. Using
        that is no takeover, and must be told quickly."""
        self.mine = mine or (lambda point: False)
        self.loop, self.on_touch, self.on_stop, self.on_go = loop, on_touch, on_stop, on_go
        self.mods, self.last_esc, self.tid, self.hooked = set(), 0.0, None, False
        self.ours = []   # when our own keys and clicks went down, to check none went after the user's touch
        self.procs = (HOOKPROC(self._key), HOOKPROC(self._mouse))   # kept alive while hooked
        self.ready = threading.Event()

    def start(self):
        threading.Thread(target=self._run, daemon=True).start()
        if not self.ready.wait(2) or not self.hooked:
            raise OSError("could not hook the keyboard and mouse")
        return self

    def close(self):
        if self.tid:
            ctypes.windll.user32.PostThreadMessageW(self.tid, 0x12, 0, 0)   # WM_QUIT

    def _run(self):
        self.tid = _k32.GetCurrentThreadId()
        mod = _k32.GetModuleHandleW(None)
        hooks = [_u32.SetWindowsHookExW(WH_KEYBOARD_LL, self.procs[0], mod, 0),
                 _u32.SetWindowsHookExW(WH_MOUSE_LL, self.procs[1], mod, 0)]
        self.hooked = all(hooks)
        self.ready.set()
        msg = wintypes.MSG()
        while self.hooked and ctypes.windll.user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            pass
        for h in hooks:
            if h:
                _u32.UnhookWindowsHookEx(h)

    def _touch(self, kind, info):
        desk.HALT.set()   # before anything else: stop our input between two keys
        self.loop.call_soon_threadsafe(self.on_touch, kind, info)

    # Hook procedures must return quickly; anything slow happens on the loop.
    def _key(self, code, wp, lp):
        k = KBDLLHOOKSTRUCT.from_address(lp)
        if code == 0 and k.dwExtraInfo == desk.OURS and wp in KEY_DOWN:
            self.ours.append(time.monotonic())
        elif code == 0 and k.vkCode == GO_KEY and self.on_go is not None:
            if wp in KEY_DOWN:
                self.loop.call_soon_threadsafe(self.on_go)
            return 1   # swallowed
        elif code == 0 and k.dwExtraInfo != desk.OURS:
            if wp in KEY_UP:
                self.mods.discard(MODS.get(k.vkCode))
            elif wp in KEY_DOWN:
                if k.vkCode in MODS:
                    self.mods.add(MODS[k.vkCode])
                if self.mine(None):
                    return _u32.CallNextHookEx(None, code, wp, lp)
                self._touch("key", key_name(k.vkCode, self.mods))
                if k.vkCode == ESC:
                    now = time.monotonic()
                    if now - self.last_esc < STOP_S:
                        self.loop.call_soon_threadsafe(self.on_stop)
                    self.last_esc = now
        return _u32.CallNextHookEx(None, code, wp, lp)

    def _mouse(self, code, wp, lp):
        m = MSLLHOOKSTRUCT.from_address(lp)
        if code == 0 and m.dwExtraInfo == desk.OURS and wp in BUTTONS:
            self.ours.append(time.monotonic())
        elif code == 0 and m.dwExtraInfo != desk.OURS:
            if (wp in BUTTONS or wp in WHEELS) and self.mine((m.pt.x, m.pt.y)):
                pass
            elif wp in BUTTONS:
                self._touch(BUTTONS[wp], (m.pt.x, m.pt.y))
            elif wp in WHEELS:
                self._touch("滚轮", None)
            elif wp == MOVE and desk.DRAGGING.is_set() and not desk.HALT.is_set():
                self._touch("拖动时移动鼠标", None)
        return _u32.CallNextHookEx(None, code, wp, lp)
