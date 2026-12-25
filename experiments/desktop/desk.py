"""Windows desktop layer for the Office experiments: native UI Automation view, real input, COM for setup and grading.

Everything here must run on one thread (see Desk.start). COM automation is used only to open/close test files
and to read their state for grading; the agent sees UIA and acts through UIA patterns or real input.
"""
import contextlib
import ctypes
from ctypes import wintypes
import getpass
import threading
import time

import comtypes
import comtypes.client
from comtypes import COMObject

UIA = comtypes.client.GetModule("UIAutomationCore.dll")
user32 = ctypes.windll.user32
gdi32 = ctypes.WinDLL("gdi32")   # own instance: the handle types below must not leak into other users of windll
for _f, _r, _a in ((gdi32.CreateCompatibleDC, ctypes.c_void_p, [ctypes.c_void_p]),
                   (gdi32.CreateCompatibleBitmap, ctypes.c_void_p, [ctypes.c_void_p, ctypes.c_int, ctypes.c_int]),
                   (gdi32.SelectObject, ctypes.c_void_p, [ctypes.c_void_p, ctypes.c_void_p]),
                   (gdi32.DeleteObject, wintypes.BOOL, [ctypes.c_void_p]),
                   (gdi32.DeleteDC, wintypes.BOOL, [ctypes.c_void_p]),
                   (gdi32.GetDIBits, ctypes.c_int, [ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint, ctypes.c_uint,
                                                    ctypes.c_void_p, ctypes.c_void_p, ctypes.c_uint])):
    _f.restype, _f.argtypes = _r, _a
_u32 = ctypes.WinDLL("user32", use_last_error=True)   # same reason: 64-bit DC handles must not be truncated to int
_u32.GetDC.restype, _u32.GetDC.argtypes = ctypes.c_void_p, [ctypes.c_void_p]
_u32.ReleaseDC.argtypes = [ctypes.c_void_p, ctypes.c_void_p]
_u32.MonitorFromWindow.restype, _u32.MonitorFromWindow.argtypes = ctypes.c_void_p, [wintypes.HWND, wintypes.DWORD]
_u32.PrintWindow.argtypes = [wintypes.HWND, ctypes.c_void_p, ctypes.c_uint]
_u32.SendMessageTimeoutW.restype, _u32.SendMessageTimeoutW.argtypes = ctypes.c_ssize_t, [
    wintypes.HWND, ctypes.c_uint, ctypes.c_size_t, ctypes.c_ssize_t, ctypes.c_uint, ctypes.c_uint, ctypes.c_void_p]
_u32.FindWindowExW.restype, _u32.FindWindowExW.argtypes = wintypes.HWND, [wintypes.HWND, wintypes.HWND, wintypes.LPCWSTR, wintypes.LPCWSTR]
_u32.FindWindowW.restype, _u32.FindWindowW.argtypes = wintypes.HWND, [wintypes.LPCWSTR, wintypes.LPCWSTR]
ANSWER_MS = 60000   # a program may be busy this long, a large sheet being worked out for example, before it counts as one that hangs
STORE_FRAME, STORE_WINDOW = "applicationframehost", "Windows.UI.Core.CoreWindow"

P = dict(name=UIA.UIA_NamePropertyId, type=UIA.UIA_LocalizedControlTypePropertyId,
         ctype=UIA.UIA_ControlTypePropertyId, enabled=UIA.UIA_IsEnabledPropertyId,
         offscreen=UIA.UIA_IsOffscreenPropertyId, focus=UIA.UIA_HasKeyboardFocusPropertyId,
         value=UIA.UIA_ValueValuePropertyId, toggle=UIA.UIA_ToggleToggleStatePropertyId,
         selected=UIA.UIA_SelectionItemIsSelectedPropertyId,
         expand=UIA.UIA_ExpandCollapseExpandCollapseStatePropertyId, password=UIA.UIA_IsPasswordPropertyId,
         id=UIA.UIA_RuntimeIdPropertyId)
SKIP_TYPES = {UIA.UIA_ThumbControlTypeId, UIA.UIA_ScrollBarControlTypeId, UIA.UIA_TitleBarControlTypeId}
CELL = UIA.UIA_DataItemControlTypeId
CLASS = {"excel": "XLMAIN", "ppt": "PPTFrameClass"}
PROGID = {"excel": "Excel.Application", "ppt": "PowerPoint.Application"}
ME = getpass.getuser().lower()
DOC_CHARS = 20000   # the focused text control is read whole up to this
HIDDEN = "（密码框，内容不显示）"   # stands for whatever is in a password field, also when it is empty
# Takeover (see hands.py): our input carries OURS in dwExtraInfo so the hooks can tell it from the user's. HALT is set
# the moment the user touches a key, a button or the wheel; input not yet sent is then dropped (Halted) until the
# session carries on and clears it.
OURS = 0x53505054
HALT = threading.Event()
DRAGGING = threading.Event()   # while set, the user merely moving the mouse takes over too: it would steer our drag


class Halted(ValueError):   # callers already turn a ValueError into a note for the model
    pass


def desktop_rect():
    """All screens together."""
    l, t, w, h = (user32.GetSystemMetrics(i) for i in (76, 77, 78, 79))   # SM_X/Y/CX/CYVIRTUALSCREEN
    return l, t, l+w, t+h


def drawn_scale(hwnd):
    """The size a window draws itself at, as a share of its size on screen: below 1 for apps that know nothing of the
    display scaling, or only of another screen's."""
    x = wintypes.UINT()
    screen = _u32.MonitorFromWindow(wintypes.HWND(hwnd), 2)   # MONITOR_DEFAULTTONEAREST
    if ctypes.windll.shcore.GetDpiForMonitor(ctypes.c_void_p(screen), 0, ctypes.byref(x), ctypes.byref(wintypes.UINT())):
        return 1   # MDT_EFFECTIVE_DPI unavailable
    return _u32.GetDpiForWindow(wintypes.HWND(hwnd))/x.value or 1


def click_through(hwnd):
    """Whether the mouse goes through the window: a shadow or an overlay, nothing to look at or click."""
    return bool(_u32.GetWindowLongW(wintypes.HWND(hwnd), -20) & 0x20)   # WS_EX_TRANSPARENT


def flyout(hwnd):
    """Whether this is an open menu or list rather than a dialog: a tool window with neither title nor caption bar. Those of
    Office take the focus as a dialog does."""
    style, ex = (_u32.GetWindowLongW(wintypes.HWND(hwnd), i) for i in (-16, -20))
    return bool(ex & 0x80) and style & 0xC00000 != 0xC00000 and not user32.GetWindowTextLengthW(wintypes.HWND(hwnd))


def check_halt(note=None):
    if HALT.is_set():
        raise Halted(note or "用户开始自己操作，这一步没有执行")


class Node:
    __slots__ = ("el", "name", "type", "ctype", "value", "states", "rect", "parent", "depth", "doc", "texty", "secret")


class FocusSink(COMObject):
    _com_interfaces_ = [UIA.IUIAutomationFocusChangedEventHandler]

    def HandleFocusChangedEvent(self, sender):
        return 0


def answers(hwnd):
    """Whether the program of a window still takes messages. To draw or restore one that hangs would hold up the desktop
    thread, and with it every task from then on, until that program is ended."""
    ctypes.set_last_error(0)
    return bool(_u32.SendMessageTimeoutW(hwnd, 0, 0, 0, 0, ANSWER_MS, ctypes.byref(ctypes.c_size_t()))   # WM_NULL
                or ctypes.get_last_error() != 1460)   # ERROR_TIMEOUT


class Desk:
    # Product only: aside(points, stay) is a context manager that keeps the assistant's own windows off the points while
    # the input inside goes out, or raises a ValueError. stay: the pointer is to rest there, so they should stay away.
    aside = None

    def __init__(self):
        self.app = self.doc = self.kind = None
        self.hwnd = None
        self.nodes = []
        self.unseen = []   # password fields within what is left out of the view: only to be painted over
        self.focus = set()   # what had the focus when the window was last read in front, see _walk
        self.secrets = set()   # what tells the password fields seen so far, see _walk
        self.me = ME   # nodes that show the account name are left out; "" keeps them

    def start(self):
        try:
            comtypes.CoInitializeEx(comtypes.COINIT_MULTITHREADED)
        except OSError:   # this thread already has an apartment (e.g. the main thread after import)
            pass
        user32.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
        self.uia = comtypes.client.CreateObject(UIA.CUIAutomation, interface=UIA.IUIAutomation)
        # Office builds the document panes' UIA tree only after some client listens for events.
        self.sink = FocusSink()
        self.uia.AddFocusChangedEventHandler(None, self.sink)
        self.req = self.uia.CreateCacheRequest()
        for pid in P.values():
            self.req.AddProperty(pid)
        for pid in (UIA.UIA_BoundingRectanglePropertyId, UIA.UIA_IsTextPatternAvailablePropertyId,
                    UIA.UIA_IsTogglePatternAvailablePropertyId, UIA.UIA_NativeWindowHandlePropertyId):
            self.req.AddProperty(pid)
        self.req.TreeScope = UIA.TreeScope_Element | UIA.TreeScope_Subtree
        self.req.TreeFilter = self.uia.ControlViewCondition

    # ---------------- setup and grading (COM) ----------------

    def open(self, kind, path):
        if self.app is not None and self.kind != kind:
            self.quit()
        if self.app is None:
            if windows(CLASS[kind]):   # never risk acting on someone's own document
                raise RuntimeError(f"another {kind} window is open; close it before running")
            self.kind = kind
            self.app = comtypes.client.CreateObject(PROGID[kind], dynamic=True)
        if kind == "excel":
            self.app.Visible = True
            self.app.DisplayAlerts = False
            self.doc = self.app.Workbooks.Open(str(path))
            self.app.WindowState = -4137    # xlMaximized
        else:
            self.doc = self.app.Presentations.Open(str(path), False, False, True)
            self.app.WindowState = 3        # ppWindowMaximized
        for _ in range(50):
            found = windows(CLASS[kind])
            if found:
                break
            time.sleep(0.1)
        if len(found) != 1:
            raise RuntimeError(f"expected exactly one {kind} window, found {len(found)}")
        self.hwnd = found[0]
        self.front()
        time.sleep(1.0)

    def close(self):
        """Close without saving. Office refuses COM while a cell or text box is being edited: Esc out first."""
        for _ in range(6):
            if self.doc is None:
                break
            try:
                if self.kind == "excel":
                    self.doc.Close(False)
                else:
                    self.doc.Saved = True
                    self.doc.Close()
                self.doc = None
            except (comtypes.COMError, AttributeError):   # late binding reports a busy app as a missing name too
                self.keys("esc")
                time.sleep(0.3)
        if self.doc is not None:
            raise RuntimeError("could not close the test document")

    def quit(self):
        self.close()
        if self.app is not None:
            try:
                self.app.Quit()
            except Exception:
                pass
        self.app = None

    def state(self):
        """Grading snapshot; Office rejects COM calls while busy (menu open, cell in edit mode), so retry briefly."""
        for _ in range(20):
            try:
                return self._state()
            except comtypes.COMError as err:
                if err.hresult not in (-2147417846, -2147418111):   # RPC_E_SERVERCALL_RETRYLATER / CALL_REJECTED
                    raise
                time.sleep(0.25)
        return None

    def _state(self):
        """Flat dict for grading. Excel: 'sheet!A1' value, '.b' bold, '.fill' color. PPT: 'n' slides, 's2.Title 1' text."""
        out = {}
        if self.kind == "excel":
            for ws in self.doc.Worksheets:
                out[f"sheet:{ws.Name}"] = True
                for c in ws.UsedRange.Cells:
                    key = f"{ws.Name}!{c.Address(False, False)}"
                    v = cell_text(c.Value2)   # values, not formulas: =SUM(..) and typed totals grade alike
                    if v:
                        out[key] = v
                    if c.Font.Bold is True:
                        out[key+".b"] = True
                    if c.Interior.ColorIndex != -4142:
                        out[key+".fill"] = int(c.Interior.Color)
        else:
            out["n"] = self.doc.Slides.Count
            for i, s in enumerate(self.doc.Slides, 1):
                for sh in s.Shapes:
                    if sh.HasTextFrame:
                        out[f"s{i}.{sh.Name}"] = sh.TextFrame.TextRange.Text
        return out

    # ---------------- view (UIA) ----------------

    def tops(self):
        """The main window plus visible menus, galleries, dialogs and drop-down lists of the same process.
        Enumerated with EnumWindows: UIA's root children miss popups such as an open combo box list."""
        pid = pid_of(self.hwnd)
        return [self.hwnd] + [h for h in windows(None) if h != self.hwnd and pid_of(h) == pid]

    def read(self):
        """Walk the cached control view; returns all on-screen nodes in document order."""
        self.nodes, self.unseen, self.seen = [], [], set()
        self.there = self.ahead(foreground())
        if self.there:
            self.focus = set()
        for h in self.tops():
            if h in self.seen:   # already walked as part of an earlier window's tree
                continue
            try:
                root = self.uia.ElementFromHandleBuildCache(h, self.req)
            except comtypes.COMError:
                continue
            self._walk(root, None, 0)
        return self.nodes

    def _tells(self, ctype, name, rect, ident):
        """What a password field is known by later on, see _walk."""
        return {(self.hwnd, ctype, one_line((name or "").strip().strip("‪‬")) or rect), tuple(ident or ())} - {()}

    def in_password(self):
        """Whether the next key goes into a password field, asked fresh. None if another window has the focus, or it
        cannot be read: some apps never tell, and typing must go on there."""
        h = foreground()
        if not self.ahead(h):
            return None
        try:
            el = self.uia.GetFocusedElement()
            r = el.CurrentBoundingRectangle
            tells = self._tells(el.CurrentControlType, el.CurrentName, (r.left, r.top, r.right, r.bottom), el.GetRuntimeId())
            if el.CurrentIsPassword or not self.secrets.isdisjoint(tells):
                return True
            return False if h == self.hwnd else None   # another window of the app: they may have gone to copy the password
        except (comtypes.COMError, ValueError):   # ValueError: a null pointer, nothing has the focus
            return None

    def _node(self, el, parent, depth):
        """What it is and whether it is a password field; None if it is not on screen."""
        g = el.GetCachedPropertyValue
        r = el.CachedBoundingRectangle
        rect = (r.left, r.top, r.right, r.bottom)
        if depth and g(P["offscreen"]) and not inside(rect, parent):
            return None   # Office flags the items of an open drop-down list offscreen; trust them inside a focused list
        if g(P["ctype"]) in SKIP_TYPES:
            return None
        n = Node()
        n.el, n.parent, n.depth = el, parent, depth
        n.name = one_line((g(P["name"]) or "").strip().strip("‪‬"))
        n.type, n.ctype = one_line(g(P["type"]) or ""), g(P["ctype"])   # a web page can write its own type too
        # A password field whose text is shown says it is a plain one, and may be another control with the same name.
        said, tells = g(P["password"]), self._tells(n.ctype, n.name, rect, g(P["id"]))
        known = said is True or not self.secrets.isdisjoint(tells)
        if known:
            self.secrets |= tells
        n.secret = known or said is not False   # one that does not say is taken for a password field too
        n.rect, n.states, n.value, n.doc, n.texty = rect, [], None, None, False
        return n

    def _leave_out(self, n):
        """Nothing of it is told, but a password field in it is on the pictures all the same."""
        if n.secret:
            self.unseen.append(n)
            self._hide_around(n)
            return
        kids = n.el.GetCachedChildren()
        for i in range(kids.Length if kids else 0):
            if k := self._node(kids.GetElement(i), n, n.depth+1):
                self._leave_out(k)

    def _hide_around(self, n):
        """What is inside may be named after the text, and the text of a page around it has it too."""
        while n := n.parent:
            n.doc, n.texty = None, False

    def _walk(self, el, parent, depth):
        n = self._node(el, parent, depth)
        if n is None:
            return
        g, rect, secret = el.GetCachedPropertyValue, n.rect, n.secret
        v = HIDDEN if secret else g(P["value"])
        n.value = v.strip() if isinstance(v, str) and v.strip() else None
        if n.value and n.ctype == 50004:   # Edit: whether the last line is ended decides how to add another
            n.value += "\n"*(v[len(v.rstrip()):].replace("\r\n", "\n").replace("\r", "\n").count("\n"))
        n.texty = not secret and bool(g(UIA.UIA_IsTextPatternAvailablePropertyId))
        if n.value is None and n.texty:
            n.value = self._text(el)
        st = []
        if g(P["enabled"]) is False:
            st.append("不可用")
        n.doc = None
        # Behind another window nothing has the focus, but what had it gets it back with the window.
        at = n.name, n.ctype, rect
        if g(P["focus"]) or not self.there and at in self.focus:
            st.append("焦点")
            if self.there:
                self.focus.add(at)
            if n.texty:
                n.doc = self._doc(el)
        tog = g(P["toggle"])
        if isinstance(tog, int) and not isinstance(tog, bool) and tog in (0, 1) and self._has(el, "toggle"):
            st.append("开" if tog == 1 else "关")
        if g(P["selected"]) is True:
            st.append("已选")
        n.states = st
        h = g(UIA.UIA_NativeWindowHandlePropertyId)
        if h:
            self.seen.add(h)
        if self.me and self.me in n.name.lower():   # account name in the title bar: never part of a view
            self._leave_out(n)
            return
        if self.me and n.value and self.me in n.value.lower():   # e.g. a Chromium app's own install URL
            n.value = None
        if self.me and n.doc and n.doc[0] and self.me in n.doc[0].lower():
            n.doc = None
        self.nodes.append(n)
        if secret:
            self._hide_around(n)
            return
        kids = el.GetCachedChildren()
        if kids:   # comtypes returns a NULL pointer, not None, for no children
            for i in range(kids.Length):
                self._walk(kids.GetElement(i), n, depth+1)

    @staticmethod
    def _text(el):
        """Text boxes without a Value pattern (PowerPoint placeholders) expose their content as a text range."""
        try:
            p = el.GetCurrentPattern(UIA.UIA_TextPatternId)
            t = p.QueryInterface(UIA.IUIAutomationTextPattern).DocumentRange.GetText(400) if p else ""
        except comtypes.COMError:
            return None
        return t.strip() or None

    @staticmethod
    def _doc(el):
        """The focused text control's whole text (capped) and its selection as offsets; the caret is an empty one."""
        try:
            tp = el.GetCurrentPattern(UIA.UIA_TextPatternId).QueryInterface(UIA.IUIAutomationTextPattern)
            doc = tp.DocumentRange
            text = doc.GetText(DOC_CHARS)
            sel = tp.GetSelection()
            if not sel or sel.Length == 0:
                return text, None, None
            r = sel.GetElement(0)
            return text, offset(doc, r, UIA.TextPatternRangeEndpoint_Start), offset(doc, r, UIA.TextPatternRangeEndpoint_End)
        except (comtypes.COMError, AttributeError):
            return None

    @staticmethod
    def _has(el, what):
        # Toggle state reads 0 on elements without the pattern too; trust it only where the pattern exists.
        try:
            return bool(el.GetCachedPropertyValue(UIA.UIA_IsTogglePatternAvailablePropertyId))
        except Exception:
            return True

    # ---------------- input ----------------

    def window_rect(self):
        r = wintypes.RECT()
        user32.GetWindowRect(self.hwnd, ctypes.byref(r))
        return r.left, r.top, r.right, r.bottom

    def frame_rect(self, hwnd=None):
        """The visible window bounds; GetWindowRect also counts the invisible resize borders. hwnd: as for capture()."""
        r = wintypes.RECT()
        if ctypes.windll.dwmapi.DwmGetWindowAttribute(wintypes.HWND(hwnd or self.hwnd), 9, ctypes.byref(r), ctypes.sizeof(r)):
            if hwnd:   # DWMWA_EXTENDED_FRAME_BOUNDS unavailable
                user32.GetWindowRect(wintypes.HWND(hwnd), ctypes.byref(r))
            else:
                return self.window_rect()
        return r.left, r.top, r.right, r.bottom

    def title_height(self):
        """How much of the top of the window's picture is its title bar, 0 without one. Many apps draw their own: then it is
        as high as the buttons Windows puts there, or as a plain one."""
        if user32.GetWindowLongW(self.hwnd, -16) & 0xC00000 != 0xC00000:   # GWL_STYLE, WS_CAPTION
            return 0
        top, window = self.frame_rect()[1], self.window_rect()[1]
        dpi, metric = _u32.GetDpiForWindow(wintypes.HWND(self.hwnd)), ctypes.windll.user32.GetSystemMetricsForDpi
        plain = metric(4, dpi)+metric(33, dpi)+metric(92, dpi)   # SM_CYCAPTION, SM_CYSIZEFRAME, SM_CXPADDEDBORDER
        corner, r = wintypes.POINT(0, 0), wintypes.RECT()
        user32.ClientToScreen(self.hwnd, ctypes.byref(corner))
        if ctypes.windll.dwmapi.DwmGetWindowAttribute(wintypes.HWND(self.hwnd), 5, ctypes.byref(r), ctypes.sizeof(r)):
            r.bottom = 0   # DWMWA_CAPTION_BUTTON_BOUNDS unavailable
        return max(corner.y, window+plain, window+r.bottom)-top

    def capture(self, hwnd=None):
        """The window's own pixels through PrintWindow, so a window on top of it never leaks into the picture.
        Returns (PIL image, its screen rect). Popups of the app are separate windows and are not included; hwnd picks
        one of them (see tops) instead of the main window."""
        main, shown = self.hwnd, hwnd or self.hwnd
        for _ in range(3):
            frame, there = self.frame_rect(hwnd), self.password_fields()
            self.hwnd = shown
            try:
                img, rect = self._capture()
            finally:
                self.hwnd = main
            boxes = [box for top, box in there | self.password_fields() if top == shown]
            if not boxes or frame == rect == self.frame_rect(hwnd):
                break
        else:   # being moved: where the fields are said to be comes late, so nothing is shown
            boxes = [rect]
        cover(img, boxes, rect)
        return img, rect

    def secret_fields(self):
        return [n for n in self.nodes if n.secret] + self.unseen

    def password_fields(self):
        """{(window, rect)} of the password fields of the last read, as they are now. The windows are those of tops()."""
        def now(n):
            try:
                r, (l, t, right, b) = n.el.CurrentBoundingRectangle, n.rect
            except comtypes.COMError:
                return None
            return (r.left, r.top, r.right, r.bottom) if (r.right-r.left, r.bottom-r.top) == (right-l, b-t) else None
        found = [(n, now(n)) for n in self.secret_fields()]
        if not all(rect for _, rect in found):   # partly scrolled out, or another control took its place
            self.read()
            found = [(n, n.rect) for n in self.secret_fields()]
        tops = self.tops() if found else []
        return {(top if (top := root_of(n)) in tops else self.hwnd, rect) for n, rect in found}

    def _capture(self):
        from PIL import Image
        if not answers(self.hwnd):
            raise ValueError("截图失败")
        l, t, r, b = self.window_rect()
        w, h = r-l, b-t
        screen = _u32.GetDC(None)
        mem = gdi32.CreateCompatibleDC(screen)
        bmp = gdi32.CreateCompatibleBitmap(screen, w, h)
        old = gdi32.SelectObject(mem, bmp)
        try:
            if not _u32.PrintWindow(self.hwnd, mem, 2):   # PW_RENDERFULLCONTENT
                raise ValueError("截图失败")
            info = BITMAPINFOHEADER(ctypes.sizeof(BITMAPINFOHEADER), w, -h, 1, 32, 0, 0, 0, 0, 0, 0)
            buf = ctypes.create_string_buffer(w*h*4)
            gdi32.GetDIBits(mem, bmp, 0, h, buf, ctypes.byref(info), 0)
        finally:
            gdi32.SelectObject(mem, old)
            gdi32.DeleteObject(bmp)
            gdi32.DeleteDC(mem)
            _u32.ReleaseDC(None, screen)
        img = Image.frombuffer("RGB", (w, h), buf, "raw", "BGRX", 0, 1)
        if (k := drawn_scale(self.hwnd)) < 1:   # it draws itself smaller, and Windows enlarges that on screen
            img = img.crop((0, 0, round(w*k), round(h*k))).resize((w, h), Image.BILINEAR)
        fl, ft, fr, fb = self.frame_rect()
        return img.crop((fl-l, ft-t, fr-l, fb-t)), (fl, ft, fr, fb)

    @contextlib.contextmanager
    def clear(self, *points, stay=False):
        """Around mouse input at the points, or along the line between them. See aside."""
        if self.aside is None:
            yield
            return
        with self.aside(points, stay):
            self.front()   # another window may have come up during the wait
            yield

    def click_at(self, x, y, double=False, right=False, mods=(), last=None):
        """A real click at a screen point. last() is called right before it, when nothing more is waited for: it raises a
        ValueError if the click must not go out after all."""
        self.front()
        with self.clear((x, y)):
            if last:
                last()
            click_point(x, y, double, right=right, mods=mods)

    def wheel(self, x, y, notches, sideways=False, mods=()):
        self.front()
        with self.clear((x, y)):
            wheel_point(x, y, notches, sideways, mods)

    def hover(self, x, y):
        self.front()
        with self.clear((x, y), stay=True):
            hover_point(x, y)

    def drag(self, x0, y0, x1, y1, mods=(), last=None):
        """last: see click_at."""
        self.front()
        with self.clear((x0, y0), (x1, y1)):
            if last:
                last()
            drag_points(x0, y0, x1, y1, mods)

    def ahead(self, h):
        """Whether h, which is in front, is this window or a dialog or menu of it."""
        return h == self.hwnd or pid_of(h) == pid_of(self.hwnd)

    def front(self):
        if self.ahead(user32.GetForegroundWindow()):   # a dialog or menu of ours has the focus: keep it
            return
        # Any synthetic input lets this process take the foreground. Not Alt: Office would enter KeyTips mode.
        nudge()
        user32.SetForegroundWindow(self.hwnd)
        time.sleep(0.08)

    def click(self, n, double=False, right=False, mods=()):
        """A real click at the element's center, as a person would. UIA patterns are only a fallback for
        elements without a usable position: Toggle on Office ribbon buttons flips the look without running
        the command, and Invoke on an Excel cell starts editing it."""
        self.front()
        el = n.el
        pt = self.hit_point(el)
        if pt:
            with self.clear(pt):
                click_point(*pt, double, right=right, mods=mods)
            return "double" if double else "mouse"
        if right or mods:
            raise ValueError("目标没有可点击的位置，不能右键或按住修饰键点击")
        check_halt()
        for pid, iface, call in ((UIA.UIA_SelectionItemPatternId, UIA.IUIAutomationSelectionItemPattern, "Select"),
                                 (UIA.UIA_InvokePatternId, UIA.IUIAutomationInvokePattern, "Invoke")):
            try:
                p = el.GetCurrentPattern(pid)
            except comtypes.COMError:
                p = None
            if p:
                getattr(p.QueryInterface(iface), call)()
                return call.lower()
        raise ValueError("目标没有可点击的位置")

    @staticmethod
    def hit_point(el):
        """Where a person would click: on the element's first line of text if it has one, else its center.
        PowerPoint lets a click in a title placeholder's empty middle fall through to the slide (a double
        click there even adds a new text box), and UIA/MSAA hit-testing was unreliable here to detect that."""
        r = el.CurrentBoundingRectangle
        if r.right <= r.left or r.bottom <= r.top:
            return None
        try:
            p = el.GetCurrentPattern(UIA.UIA_TextPatternId)
            rects = p.QueryInterface(UIA.IUIAutomationTextPattern).DocumentRange.GetBoundingRectangles() if p else ()
        except comtypes.COMError:
            rects = ()
        if rects and len(rects) >= 4 and rects[2] > 0 and rects[3] > 0:   # left, top, width, height of line 1
            return int(rects[0]+rects[2]/2), int(rects[1]+rects[3]/2)
        return (r.left+r.right)//2, (r.top+r.bottom)//2

    def select(self, n, text, nth=None):
        """Select the nth occurrence of `text` inside a text control through UIA, so typing replaces it.
        Raises ValueError with a note for the model when the control or the text does not allow it."""
        try:
            p = n.el.GetCurrentPattern(UIA.UIA_TextPatternId)
        except comtypes.COMError:
            p = None
        if not p:
            raise ValueError("这个控件不支持按文字选中")
        tp = p.QueryInterface(UIA.IUIAutomationTextPattern)
        hits, rest = [], tp.DocumentRange
        while len(hits) < 50:
            hit = rest.FindText(text, False, False)
            if not hit:
                break
            hits.append(hit)
            rest = rest.Clone()
            rest.MoveEndpointByRange(UIA.TextPatternRangeEndpoint_Start, hit, UIA.TextPatternRangeEndpoint_End)
        if not hits:
            raise ValueError("控件里没有这段文字，要逐字取自界面")
        if nth is None and len(hits) > 1:
            raise ValueError(f"这段文字在控件里出现 {len(hits)} 次，请用 nth 指明第几处")
        if nth is not None and not 1 <= nth <= len(hits):
            raise ValueError(f"这段文字只出现 {len(hits)} 次，nth 超出范围")
        hit = hits[(nth or 1)-1]
        check_halt()
        self.front()
        for attempt in range(2):
            check_halt()
            try:
                n.el.SetFocus()
            except comtypes.COMError:
                pass
            hit.Select()
            time.sleep(0.15)
            sel = tp.GetSelection()
            if sel and sel.Length and sel.GetElement(0).GetText(-1) == hit.GetText(-1):
                return
            if attempt == 0 and self.hit_point(n.el):   # e.g. a text box that takes a selection only while edited
                self.click(n)
                time.sleep(0.3)
        raise ValueError("选中没有生效")

    def type(self, text):
        self.front()
        for i, ch in enumerate(text):
            check_halt(f"输入了前 {i} 个字时用户开始自己操作，余下的没有输入" if i else None)
            if (not i or text[i-1] in "\n\t") and self.in_password():
                raise ValueError(PASSWORD + (f"（前 {i} 个字已经输入在别处）" if i else ""))
            if ch == "\n":
                # The first was asked about before typing; what went before may have led to another button since
                if ("\n" in text[:i] or "\t" in text[:i]) and (on := self.pressed()):
                    raise ValueError(f"输入了前 {i} 个字后，焦点到了“{one_line(on[0])}”按钮上，没有按回车，余下的没有输入")
                key(0x0D)
            else:
                send(_char(ch))

    def focused(self):
        """(control type, names) of what the next key acts on: asked fresh, since the view's focus state is stale
        whenever another window (the overlay, the user's) was in front when it was read. A list holding the focus, or
        one of its items, acts on all its selected items: PowerPoint's thumbnail pane takes the focus itself, Delete
        there still removes the selected slides, and after a ctrl+click the focused item is only one of them."""
        self.front()
        u, el = self.uia, self.uia.GetFocusedElement()
        items = (UIA.UIA_ListItemControlTypeId, UIA.UIA_TreeItemControlTypeId)
        scope = u.ControlViewWalker.GetParentElement(el) if el.CurrentControlType in items else el
        cond = u.CreateAndCondition(
            u.CreatePropertyCondition(UIA.UIA_SelectionItemIsSelectedPropertyId, True),
            u.CreateOrCondition(*(u.CreatePropertyCondition(UIA.UIA_ControlTypePropertyId, t) for t in items)))
        hits = scope.FindAll(UIA.TreeScope_Descendants, cond) if scope else None
        if not hits or not hits.Length:
            return el.CurrentControlType, [el.CurrentName]
        return hits.GetElement(0).CurrentControlType, [hits.GetElement(i).CurrentName for i in range(hits.Length)]

    def focus_path(self):
        """Names of the element that will take the next key and of its ancestors, asked fresh (see focused)."""
        self.front()
        walker, el, names = self.uia.ControlViewWalker, self.uia.GetFocusedElement(), []
        while el and len(names) < 60:
            names.append(el.CurrentName)
            el = walker.GetParentElement(el)
        return names

    def pressed(self):
        """(name, whether in a dialog) of the button, link or menu item that Enter or Space would press now; None when
        something else has the focus, or it cannot be read: the key goes on then, see in_password(). Asked fresh, see
        focused()."""
        self.front()
        try:
            el = self.uia.GetFocusedElement()
            if el.CurrentControlType not in PRESSED:
                return None
            return el.CurrentName or "", user32.GetForegroundWindow() != self.hwnd
        except (comtypes.COMError, ValueError):   # ValueError: a null pointer, nothing has the focus
            return None

    def keys(self, combo):
        if system_key(combo):
            raise ValueError(SYSTEM_REFUSED)
        vks, parts = [], canon(combo).split("+")
        if sum(p not in MODIFIERS for p in parts) > 1:   # "a+enter" would get past every rule about Enter
            raise ValueError("一次只能按一个键，可以加 ctrl、shift、alt；要按几个键就分开写")
        self.front()
        if (len(parts[-1]) == 1 or parts[-1] in TYPES) and parts[:-1] in ([], ["shift"]) and self.in_password():
            raise ValueError(PASSWORD)
        for part in parts:
            if part in VK:
                vks.append(VK[part])
            elif len(part) == 1 and part <= "\uffff" and not control(part) and (at := user32.VkKeyScanW(ord(part)) & 0xffff) != 0xffff:   # on this keyboard
                vks.append(at & 0xff)
            else:
                raise ValueError(f"不认识的按键：{part}")
        check_halt()
        send([_kb(v, 0, ext(v)) for v in vks] + [_kb(v, 0, ext(v) | 2) for v in reversed(vks)])


VK = {"ctrl": 0x11, "shift": 0x10, "alt": 0x12, "enter": 0x0D, "tab": 0x09, "esc": 0x1B, "delete": 0x2E,
      "backspace": 0x08, "up": 0x26, "down": 0x28, "left": 0x25, "right": 0x27, "home": 0x24, "end": 0x23,
      "pageup": 0x21, "pagedown": 0x22, "space": 0x20, "insert": 0x2D, "win": 0x5B,
      "minus": 0xBD, "equal": 0xBB, "grave": 0xC0, **{f"f{i}": 0x6F + i for i in range(1, 13)}}
# What Enter or Space acts on like a click
PRESSED = {UIA.UIA_ButtonControlTypeId, UIA.UIA_SplitButtonControlTypeId, UIA.UIA_HyperlinkControlTypeId, UIA.UIA_MenuItemControlTypeId}
TYPES = {"space", "minus", "equal", "grave"}   # keys with a name that put a character into a text
PASSWORD = ('焦点在密码框，密码由用户自己输，未输入。用 mark 请用户输，不要问密码是什么，也不要写出密码；同一次的 act 写 {"do":"wait","until":"password"}，'
            '用户输完、焦点离开密码框就叫你')
# Navigation keys must be sent as extended keys; otherwise, with NumLock on, Shift+arrow acts as the
# keypad key and Windows drops the Shift, so selections do not extend.
EXTENDED = {0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B}
# Other spellings a model uses for the same key. Sending and the rules both go through canon().
ALIASES = {"control": "ctrl", "escape": "esc", "del": "delete", "return": "enter", "windows": "win", "ins": "insert",
           "-": "minus", "=": "equal", "`": "grave", "backquote": "grave", "backtick": "grave"}
MODIFIERS = ("ctrl", "shift", "alt", "win")


# Keys that act outside the window: the Start menu and every Win shortcut (a baseline opened the Magnifier with
# Win+=), and switching windows. Refused for every agent, ours and the baselines alike.
SWITCH_KEYS = (("alt", "tab"), ("alt", "esc"), ("ctrl", "esc"), ("ctrl", "alt", "delete"))   # with others held as well
SYSTEM_REFUSED = "已拦截：系统快捷键（Win 键、切换窗口）会离开这个窗口，只能操作当前窗口"


def system_key(combo):
    parts = canon(combo).split("+")
    return "win" in parts or any(all(k in parts for k in keys) for keys in SWITCH_KEYS)


def control(ch):
    return ch < " " or "\x7f" <= ch < "\xa0"


def one_line(text):
    """Of a name: a page could write lines of its own into what the model is told."""
    return text.replace("\r\n", "⏎").replace("\r", "⏎").replace("\n", "⏎")


def unshifted(p):
    """The parts a character that needs shift stands for."""
    if len(p) != 1 or p > "\uffff" or p.isalnum():
        return [p]
    at = user32.VkKeyScanW(ord(p)) & 0xffff
    plain = user32.MapVirtualKeyW(at & 0xff, 2) & 0xffff if at >> 8 == 1 else 0   # MAPVK_VK_TO_CHAR
    return ["shift", chr(plain).lower()] if plain and not control(chr(plain)) else [p]


def canon(combo):
    """One spelling per key combination: lower case, aliases resolved, modifiers first in a fixed order,
    each once. A character that takes shift on this keyboard is its key with shift: ctrl+_ is not ctrl+minus."""
    parts = [q for p in combo.lower().replace(" ", "").split("+") for q in unshifted(p)]
    parts = [ALIASES.get(p, p) for p in parts]
    return "+".join([m for m in MODIFIERS if m in parts] + [p for p in parts if p not in MODIFIERS])


def offset(doc, r, which):
    """Characters from the start of `doc` to the given endpoint of `r`."""
    x = doc.Clone()
    x.MoveEndpointByRange(UIA.TextPatternRangeEndpoint_End, r, which)
    return len(x.GetText(-1))


def ext(vk):
    return 1 if vk in EXTENDED else 0


class KEYBDINPUT(ctypes.Structure):
    _fields_ = [("wVk", wintypes.WORD), ("wScan", wintypes.WORD), ("dwFlags", wintypes.DWORD),
                ("time", wintypes.DWORD), ("dwExtraInfo", ctypes.c_size_t)]


class MOUSEINPUT(ctypes.Structure):
    _fields_ = [("dx", wintypes.LONG), ("dy", wintypes.LONG), ("mouseData", wintypes.DWORD),
                ("dwFlags", wintypes.DWORD), ("time", wintypes.DWORD), ("dwExtraInfo", ctypes.c_size_t)]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [("biSize", wintypes.DWORD), ("biWidth", wintypes.LONG), ("biHeight", wintypes.LONG),
                ("biPlanes", wintypes.WORD), ("biBitCount", wintypes.WORD), ("biCompression", wintypes.DWORD),
                ("biSizeImage", wintypes.DWORD), ("biXPelsPerMeter", wintypes.LONG),
                ("biYPelsPerMeter", wintypes.LONG), ("biClrUsed", wintypes.DWORD), ("biClrImportant", wintypes.DWORD)]


class _U(ctypes.Union):
    _fields_ = [("ki", KEYBDINPUT), ("mi", MOUSEINPUT), ("pad", ctypes.c_byte*32)]


class INPUT(ctypes.Structure):
    _fields_ = [("type", wintypes.DWORD), ("u", _U)]


def _kb(vk, scan, flags, extra=OURS):
    i = INPUT(type=1)
    i.u.ki = KEYBDINPUT(vk, scan, flags, 0, extra)
    return i


def _char(ch):
    """Types a character by its code. An emoji takes two of them, which must not come apart."""
    raw = ch.encode("utf-16-le", "surrogatepass")
    return [_kb(0, int.from_bytes(raw[i:i+2], "little"), 4 | up) for i in range(0, len(raw), 2) for up in (0, 2)]


def _mouse(flags, dx=0, dy=0, extra=OURS, data=0):
    i = INPUT(type=0)
    i.u.mi = MOUSEINPUT(dx, dy, data & 0xFFFFFFFF, flags, 0, extra)
    return i


def _move(x, y, extra=OURS):
    vx, vy, vw, vh = (user32.GetSystemMetrics(i) for i in (76, 77, 78, 79))   # the virtual screen, all monitors
    # MOVE|ABSOLUTE|VIRTUALDESK, in 0..65535 across the virtual screen
    return _mouse(0x8001 | 0x4000, round((x-vx)*65535/(vw-1)), round((y-vy)*65535/(vh-1)), extra)


def _held(mods, extra=OURS):
    """Key downs and ups that wrap other input in modifier keys, e.g. ("ctrl",) around a click."""
    vks = [VK[m] for m in mods]
    return [_kb(v, 0, ext(v), extra) for v in vks], [_kb(v, 0, ext(v) | 2, extra) for v in reversed(vks)]


def click_point(x, y, double=False, extra=OURS, right=False, mods=()):
    """Move and click in one SendInput, which Windows never interleaves with other input: a user's mouse moving in
    between cannot shift the click. The pointer stays where it clicked. extra: see hands.py; tests pass 0 to act as the
    user. mods: modifier keys held around the click, in the same SendInput."""
    if extra == OURS:
        check_halt()
    down, up = (8, 0x10) if right else (2, 4)
    on, off = _held(mods, extra)
    send(on + [_move(x, y, extra)] + [_mouse(down, extra=extra), _mouse(up, extra=extra)]*(2 if double else 1) + off)


def wheel_point(x, y, notches, sideways=False, mods=()):
    """Move to a point and turn the wheel there: Windows scrolls what is under the pointer, focused or not.
    notches > 0 scrolls up (or right, sideways)."""
    check_halt()
    on, off = _held(mods)
    turns = [_mouse(0x1000 if sideways else 0x0800, data=120*(1 if notches > 0 else -1)) for _ in range(abs(notches))]
    send(on + [_move(x, y)] + turns + off)


def hover_point(x, y):
    check_halt()
    send([_move(x, y)])


# About 0.3 s in all (was 0.85: 12 steps, 0.03, 0.2). On PowerPoint, once the end is reached twice (below), 8 steps
# at 0.02 with a 0.1 hold and 12 steps with no hold both landed within a pixel; a short hold is kept for apps that
# start a drag only after the pointer rests a moment on press, or take the drop only after it rests on the target.
DRAG_STEPS = 8       # moves between press and release: some apps take a single jump for no drag at all
DRAG_PAUSE = 0.02    # seconds after each move, for the app to follow
DRAG_HOLD = 0.05     # seconds still after the press and before the release


def drag_points(x0, y0, x1, y1, mods=()):
    """Press at one point, move in steps, release at the other. Unlike a click this takes several SendInputs; when the
    user takes over halfway, Esc cancels the drag (in apps that take it) and the button is released back at the start."""
    check_halt()
    on, off = _held(mods)
    send(on + [_move(x0, y0), _mouse(2)])
    done = False
    DRAGGING.set()
    try:
        time.sleep(DRAG_HOLD)
        back = -1 if x1 > x0 else 1
        # PowerPoint drops at the second-to-last distinct position it was moved to, and a move to where the pointer
        # already is does not count: the end is reached twice, from one pixel back, so it is off by a pixel at most.
        for i in range(1, DRAG_STEPS+3):
            check_halt("拖动途中用户开始操作，已取消拖动，在起点松开")
            k = min(i, DRAG_STEPS)
            send([_move(x0 + (x1-x0)*k//DRAG_STEPS + (back if i == DRAG_STEPS+1 else 0), y0 + (y1-y0)*k//DRAG_STEPS)])
            time.sleep(DRAG_PAUSE)
        time.sleep(DRAG_HOLD)
        done = True
    finally:
        DRAGGING.clear()
        if not done:
            send([_kb(VK["esc"], 0, 0), _kb(VK["esc"], 0, 2), _move(x0, y0)])
            time.sleep(DRAG_HOLD)
        send([_mouse(4)] + off)


def send(inputs):
    arr = (INPUT*len(inputs))(*inputs)
    user32.SendInput(len(inputs), arr, ctypes.sizeof(INPUT))


def cell_text(v):
    if v is None:
        return ""
    if isinstance(v, float):
        return str(int(v)) if v.is_integer() else repr(round(v, 6))
    return str(v)


def make(kind, path, data, sheet=None):
    """Write a fresh test file through COM. excel data: rows of cells; ppt data: slides of [title, body]."""
    if windows(CLASS[kind]):
        raise RuntimeError(f"another {kind} window is open; close it first")
    app = comtypes.client.CreateObject(PROGID[kind], dynamic=True)
    try:
        if kind == "excel":
            app.DisplayAlerts = False
            wb = app.Workbooks.Add()
            ws = wb.Worksheets(1)
            ws.Name = sheet
            for r, row in enumerate(data, 1):
                for c, v in enumerate(row, 1):
                    ws.Cells(r, c).Value2 = v
            wb.SaveAs(str(path), 51)   # xlOpenXMLWorkbook
            wb.Close(False)
        else:
            pres = app.Presentations.Add(False)
            for i, (title, body) in enumerate(data, 1):
                slide = pres.Slides.Add(i, 1 if i == 1 else 2)   # ppLayoutTitle, ppLayoutText
                slide.Shapes(1).TextFrame.TextRange.Text = title
                slide.Shapes(2).TextFrame.TextRange.Text = body
            pres.SaveAs(str(path), 24)   # ppSaveAsOpenXMLPresentation
            pres.Close()
    finally:
        app.Quit()


def windows(cls):
    """Visible top-level windows of a class (any class if None), front to back."""
    out = []

    @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def each(h, _):
        buf = ctypes.create_unicode_buffer(64)
        user32.GetClassNameW(h, buf, 64)
        if (cls is None or buf.value == cls) and user32.IsWindowVisible(h):
            out.append(h)
        return True
    user32.EnumWindows(each, 0)
    return out


def foreground():
    """The window that takes the keys now (0 for a moment while it changes)."""
    return user32.GetForegroundWindow()


def nudge():
    send([_mouse(1)])   # MOUSEEVENTF_MOVE by zero


def inside(rect, parent):
    """A non-empty rect within the rect of a parent that has the keyboard focus (an open drop-down list)."""
    if parent is None or not parent.rect or "焦点" not in parent.states:
        return False
    l, t, r, b = rect
    pl, pt, pr, pb = parent.rect
    return l < r and t < b and pl <= l and pt <= t and r <= pr and b <= pb


def root_of(n):
    """The top-level window a node is in, or 0. Dialogs may be nested under the window that owns them."""
    while n is not None:
        if h := hwnd_of(n):
            return user32.GetAncestor(h, 2)   # GA_ROOT
        n = n.parent
    return 0


def cover(img, boxes, rect):
    """Paint over the password fields in a picture that shows screen rect. boxes: where they are on screen."""
    from PIL import ImageDraw, ImageFont
    g = ImageDraw.Draw(img)
    for l, t, r, b in boxes:
        if l < r and t < b:
            l, t, r, b = l-rect[0], t-rect[1], r-rect[0], b-rect[1]
            g.rectangle((l, t, r-1, b-1), fill="black")
            if (size := min((b-t)*3//5, (r-l)//4)) >= 8:   # else a model takes it for a black bar
                g.text(((l+r)/2, (t+b)/2), "密码框", "white", ImageFont.truetype("msyh.ttc", size), "mm")


def hwnd_of(n):
    """The native window handle UIA cached for a node, or 0."""
    try:
        return n.el.GetCachedPropertyValue(UIA.UIA_NativeWindowHandlePropertyId) if n.el else 0
    except comtypes.COMError:
        return 0


def pid_of(hwnd):
    pid = wintypes.DWORD()
    user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    return pid.value


def exe_of(hwnd):
    """Lower-case executable name of the window's process without .exe, e.g. "excel"; "" if it cannot be read.
    Store apps all show in windows of one process: theirs is the one of the window inside."""
    name = process(hwnd)
    if name != STORE_FRAME:
        return name
    own = framed(hwnd) or detached(hwnd)
    return process(own) if own else ""


def framed(frame):
    return _u32.FindWindowExW(frame, None, STORE_WINDOW, None)


def detached(frame):
    """A store app's own window while it is not in its frame: minimized, suspended or just started."""
    buf = ctypes.create_unicode_buffer(512)
    user32.GetWindowTextW(frame, buf, 512)
    return _u32.FindWindowW(STORE_WINDOW, buf.value) if buf.value else None


def process(hwnd):
    k32 = ctypes.WinDLL("kernel32")
    k32.OpenProcess.restype = ctypes.c_void_p
    h = k32.OpenProcess(0x1000, False, pid_of(hwnd))   # PROCESS_QUERY_LIMITED_INFORMATION
    if not h:
        return ""
    try:
        buf, size = ctypes.create_unicode_buffer(520), wintypes.DWORD(520)
        ok = k32.QueryFullProcessImageNameW(ctypes.c_void_p(h), 0, buf, ctypes.byref(size))
        return buf.value.rsplit("\\", 1)[-1].lower().removesuffix(".exe") if ok else ""
    finally:
        k32.CloseHandle(ctypes.c_void_p(h))


def key(vk):
    send([_kb(vk, 0, ext(vk)), _kb(vk, 0, ext(vk) | 2)])
