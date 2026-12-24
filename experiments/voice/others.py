"""Which other program is recording. What the user says to it is not meant for us. See README.md.

  python others.py [seconds]     tells who records, by default for 20 s; opens no microphone itself
"""
import ctypes
from ctypes import POINTER, addressof, byref, wintypes
import os
from pathlib import Path
import sys
import time
from uuid import UUID

START_S = 0.3   # it counts once it has recorded this long: an input method may begin at every press of its key. A guess
END_S = 0.5     # it is done once it has not recorded for this long
AGAIN = 20      # looks after which the devices are listed anew: one may have been plugged in


class Others:
    """recording() -> the processes that record now. name(process) -> what the user knows it by."""

    def __init__(self, recording, name):
        self.recording, self.name = recording, name
        self.since, self.last = {}, {}   # process: when it began, and when it was last seen to record
        self.names = {}                  # of those that count
        self.allowed = set()             # those that make no difference to the user

    def look(self, at):
        """The name of the program to make way for, or None. at: the time in seconds."""
        now = self.recording()
        for p in now:
            self.since.setdefault(p, at)
            self.last[p] = at
            if p not in self.names and at-self.since[p] >= START_S:
                self.names[p] = self.name(p)
        for p in [p for p in self.since if p not in now and (p not in self.names or at-self.last[p] >= END_S)]:
            del self.since[p], self.last[p]
            self.names.pop(p, None)
            self.allowed.discard(p)
        return next((name for p, name in self.names.items() if p not in self.allowed), None)

    def allow(self):
        """The user wants to be heard all the same, for as long as these record."""
        self.allowed |= set(self.names)


# ---------- Windows ----------

ole, kernel, version = ctypes.WinDLL("ole32"), ctypes.WinDLL("kernel32"), ctypes.WinDLL("version")
kernel.OpenProcess.restype = wintypes.HANDLE
kernel.QueryFullProcessImageNameW.argtypes = [wintypes.HANDLE, wintypes.DWORD, wintypes.LPWSTR, POINTER(wintypes.DWORD)]
kernel.CloseHandle.argtypes = [wintypes.HANDLE]
version.VerQueryValueW.argtypes = [ctypes.c_void_p, wintypes.LPCWSTR, POINTER(ctypes.c_void_p), POINTER(wintypes.UINT)]


def guid(text):
    return ctypes.create_string_buffer(UUID(text).bytes_le, 16)


ENUMERATOR, I_ENUMERATOR = guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), guid("A95664D2-9614-4F35-A746-DE8DB63617E6")
I_MANAGER, I_CONTROL = guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D")
CAPTURE, ACTIVE, ALL = 1, 1, 23


class Com:
    """A COM object. Its methods are called by their place in its table; the first three are the same for all."""

    def __init__(self, at):
        self.at = at

    def call(self, n, *args):
        table = ctypes.cast(self.at, POINTER(POINTER(ctypes.c_void_p)))[0]
        return ctypes.WINFUNCTYPE(ctypes.c_long, ctypes.c_void_p, *([ctypes.c_void_p]*len(args)))(table[n])(self.at, *args)

    def number(self, n, *args, out=wintypes.DWORD):
        """What it writes to where its last argument points."""
        got = out()
        error = self.call(n, *args, addressof(got))
        if error < 0:
            raise OSError(f"COM {error & 0xffffffff:08x}")
        return got.value

    def get(self, n, *args):
        return Com(self.number(n, *args, out=ctypes.c_void_p))

    def __del__(self):
        if self.at:
            self.call(2)


class Recording:
    """The processes that record now, but for this one. Always called on the same thread. flow: 0 for those that play."""

    def __init__(self, flow=CAPTURE):
        self.flow, self.devices, self.looks = flow, None, 0
        ole.CoInitializeEx(None, 0)

    def __call__(self):
        self.looks += 1
        if self.devices is None or self.looks % AGAIN == 0:
            self.devices = self._devices()
        found = set()
        try:
            for device in self.devices:
                sessions = device.get(5)
                for i in range(sessions.number(3)):
                    s = sessions.get(4, i)
                    if s.number(3) == ACTIVE:
                        found.add(s.get(0, addressof(I_CONTROL)).number(14))
        except OSError:   # it was unplugged
            self.devices = None
        return found - {0, os.getpid()}

    def _devices(self):
        try:
            at = ctypes.c_void_p()
            ole.CoCreateInstance(ENUMERATOR, None, ALL, I_ENUMERATOR, byref(at))
            devices = Com(at.value).get(3, self.flow, 1)
            return [devices.get(4, i).get(3, addressof(I_MANAGER), ALL, None) for i in range(devices.number(3))]
        except (OSError, ValueError):   # no sound on this computer, or just now
            return None if self.devices is None else self.devices


def name(process):
    """What the program calls itself: 微信输入法, not wetype_update."""
    path, size = ctypes.create_unicode_buffer(1024), wintypes.DWORD(1024)
    h = kernel.OpenProcess(0x1000, False, process)   # PROCESS_QUERY_LIMITED_INFORMATION
    known = h and kernel.QueryFullProcessImageNameW(h, 0, path, byref(size))
    if h:
        kernel.CloseHandle(h)
    if not known:
        return "别的软件"
    n, at = version.GetFileVersionInfoSizeW(path, None), ctypes.c_void_p()
    data, size = ctypes.create_string_buffer(n or 1), wintypes.UINT()
    if n and version.GetFileVersionInfoW(path, 0, n, data) and version.VerQueryValueW(data, r"\VarFileInfo\Translation", byref(at), byref(size)) and size.value >= 4:
        language, page = ctypes.cast(at, POINTER(wintypes.WORD))[:2]
        if version.VerQueryValueW(data, rf"\StringFileInfo\{language:04x}{page:04x}\FileDescription", byref(at), byref(size)) and size.value > 1:
            if text := ctypes.wstring_at(at, size.value).split("\0")[0].strip():
                return text
    return Path(path.value).stem


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    others, start, was = Others(Recording(), name), time.monotonic(), None
    while (at := time.monotonic()-start) < float(sys.argv[1] if len(sys.argv) > 1 else 20):
        if (app := others.look(at)) != was:
            print(f"{at:.1f}", app, flush=True)
            was = app
        time.sleep(0.1)
