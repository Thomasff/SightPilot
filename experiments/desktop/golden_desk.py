"""Records what desk.py, hands.py and the Apps of windows.py answer, for the C# port to be checked against. Nothing is sent and no window
is looked at. See docs/csharp-port.md.
Run: .lab/env/office/Scripts/python.exe experiments/desktop/golden_desk.py [seed] [folder]"""
import json
from pathlib import Path
import random
import sys
import types
from unittest import mock

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
sys.path.insert(0, str(HERE.parent/"host"))
import desk  # noqa: E402
import hands  # noqa: E402
import windows  # noqa: E402

R = random.Random()
KEYS = [*desk.VK, *desk.ALIASES, "a", "z", "7", "windows", "Ctrl", "SHIFT", "Alt", "Enter", "nokey", "", "f13", "=", "-", "`", " ", "\r", "\n", "\x1b", "\x85", "\xa0", "?", "_", "~", ":", '"', "!", "{", "<", "|", "&", "é", "²", "一", "？", "你", "\U0001000d", "\U0001006d", "\ud83d"]
SCREENS = [(0, 0, 1920, 1080), (-1920, 0, 1920, 1080), (-2560, -300, 3840, 2160), (0, 0, 2880, 1800)]
NAMES = ["QQ", "QQ音乐", "QQ 音乐", "微信", "微信开发者工具", "Google Chrome", "Microsoft Edge", "PowerPoint", "Excel", "Visual Studio Code", "文件资源管理器",
         "记事本", "计算器", "画图", "卸载 QQ", "ÉCLAIR", "Paint 3D", "a²", "Foo_Bar", "Foo Bar", "bar", "😀 表情", "C++ 工具", "(x86) x", "İstanbul", "命令提示符", ""]
IDS = ["Chrome", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "{1AC14E77}\\notepad.exe", "foo.bar", "MSEdge", "qq", "C:\\x\\QQ.exe"]


def event(i):
    if i.type:
        k = i.u.ki
        return [1, k.wVk, k.wScan, k.dwFlags, k.dwExtraInfo == desk.OURS]
    m = i.u.mi
    return [0, m.dx, m.dy, ((m.mouseData + 2**31) % 2**32) - 2**31, m.dwFlags, m.dwExtraInfo == desk.OURS]


def acted(do, screen, stop, on=None, raw=False):
    """What goes out, call by call, and the error. stop: the user is at it after so many calls. on: [calls, name], the button that
    has the focus after so many."""
    d, sent = desk.Desk(), []
    d.front, d.in_password = lambda: None, lambda: False
    d.pressed = lambda: (on[1], False) if on and len(sent) >= on[0] else None
    desk.HALT.clear()
    if stop == 0:
        desk.HALT.set()

    def send(inputs):
        sent.append([bytes(i).hex() if raw else event(i) for i in inputs])
        if len(sent) == stop:
            desk.HALT.set()
    l, t, w, h = screen
    metrics = {76: l, 77: t, 78: w, 79: h}
    with mock.patch.object(desk, "send", send), mock.patch.object(desk.user32, "GetSystemMetrics", metrics.get), \
            mock.patch.object(desk, "time", types.SimpleNamespace(sleep=lambda s: None)):
        try:
            getattr(d, do[0])(*do[1:])
            err = None
        except ValueError as e:
            err = [type(e) is desk.Halted, str(e)]
    desk.HALT.clear()
    return [sent, err]


def combo():
    if R.random() < .6:   # one key, as is allowed
        return "+".join([*R.sample(desk.MODIFIERS[:3], R.randint(0, 3)), R.choice(KEYS)])
    return "+".join(R.choice([*desk.MODIFIERS, R.choice(KEYS)]) for _ in range(R.randint(1, 4))) + R.choice(["", "", "", " ", "+"])


def text():
    return "".join(R.choice(["a", "好", "\n", "\n", "😀", "é", " ", "\t", "\r", "𠮷", "\ud83d", "0"]) for _ in range(R.randint(0, 9)))


def action():
    l, t, w, h = screen = R.choice(SCREENS)

    def point():
        return R.randint(l-5, l+w+5), R.randint(t-5, t+h+5)
    mods = [m for m in desk.MODIFIERS[:3] if R.random() < .2]
    do = R.choice([lambda: ["type", text()], lambda: ["type", text()], lambda: ["keys", combo()], lambda: ["keys", combo()],
                   lambda: ["click_at", *point(), R.random() < .5, R.random() < .5, mods], lambda: ["click_at", *point(), R.random() < .5, R.random() < .5, mods],
                   lambda: ["wheel", *point(), R.randint(-6, 6), R.random() < .5, mods], lambda: ["hover", *point()], lambda: ["drag", *point(), *point(), mods]])()
    return [do, screen, R.choice([None, None, 0, 1, 2, 3, 7, 12]), R.choice([None, [R.randint(0, 6), R.choice(["删除", "加粗", "删除\r\n全部\n", ""])]])]


def hit(rect, line):
    el = types.SimpleNamespace(CurrentBoundingRectangle=types.SimpleNamespace(**dict(zip(("left", "top", "right", "bottom"), rect))))
    whole = types.SimpleNamespace(GetBoundingRectangles=lambda: tuple(line or ()))
    p = types.SimpleNamespace(DocumentRange=whole)
    el.GetCurrentPattern = lambda _: None if line is None else types.SimpleNamespace(QueryInterface=lambda _: p)
    return desk.Desk.hit_point(el)


def rect():
    l, t = R.randint(-3000, 3000), R.randint(-2000, 2000)
    line = R.choice([None, [], [1.0], [float(l+3), float(t+2), R.randint(-1, 900)/2, R.randint(-1, 90)/3, 1.0, 1.0, 5.0, 5.0]])
    return [[l, t, l+R.randint(-3, 900), t+R.randint(-3, 900)], line]


def touches(events, go, mine, dragging):
    """What the hooks make of a run of events, each [is a key, message, code or point, ours]."""
    told, loop = [], types.SimpleNamespace(call_soon_threadsafe=lambda f, *a: f(*a))
    h = hands.Hands(loop, lambda *a: told.append([*a, desk.HALT.is_set()]), lambda: told.append("stop"), (lambda: told.append("go")) if go else None,
                    lambda p: mine is not None and (p is None) == mine)
    out = []
    (desk.DRAGGING.set if dragging else desk.DRAGGING.clear)()
    with mock.patch.object(hands, "_u32", types.SimpleNamespace(CallNextHookEx=lambda *a: 0)):
        for key, message, at, ours in events:
            desk.HALT.clear()
            del told[:]
            if key:
                s = hands.KBDLLHOOKSTRUCT(at, 0, 0, 0, desk.OURS if ours else 0)
            else:
                s = hands.MSLLHOOKSTRUCT(hands.wintypes.POINT(*at), 0, 0, 0, desk.OURS if ours else 0)
            kept = (h._key if key else h._mouse)(0, message, hands.ctypes.addressof(s))
            out.append([bool(kept), list(told), desk.HALT.is_set()])
    desk.HALT.clear()
    desk.DRAGGING.clear()
    return out


def touch():
    if R.random() < .7:
        return [True, R.choice([0x100, 0x100, 0x100, 0x104, 0x101, 0x105]), R.choice([R.randrange(256), R.choice([*hands.MODS]), R.choice([*desk.VK.values()]), 0x78, 0x1B]), R.random() < .15]
    return [False, R.choice([0x200, 0x201, 0x202, 0x204, 0x207, 0x20A, 0x20B, 0x20E]), [R.randint(-2000, 2000), R.randint(-9, 999)], R.random() < .15]


def apps(names, want, browser):
    a = windows.Apps()
    reads = []

    def read():
        reads.append(1)
        a.all = [tuple(x) for x in names]
    a.read = read
    with mock.patch.object(windows, "default_browser", lambda: browser):
        return [a.find(want), a.near(want), len(reads)]


def app():
    names = [[R.choice(NAMES), R.choice(IDS)] for _ in range(R.randint(0, 12))]
    want = R.choice([R.choice(NAMES), R.choice([*windows.ALIASES]), "浏览器", "Browser", "chrome", "calc.exe", "qq.EXE", "", "bar", "Powerpiont", "x"])
    if R.random() < .3:
        want = want[:R.randint(0, len(want))]
    return [names, R.choice([want, want.upper(), f" {want}\t"]), R.choice(["", "msedge", "chrome", "firefox"])]


def main(seed, folder):
    R.seed(seed)
    asked = [["bytes", ["type", "a😀\n"], SCREENS[1], None], ["bytes", ["wheel", -7, 5, -1, False, ["ctrl"]], SCREENS[1], None], ["bytes", ["click_at", 7, 5, True, True, []], SCREENS[2], None]]
    asked += [["canon", combo()] for _ in range(500)] + [["act", *action()] for _ in range(1500)] + [["hit", *rect()] for _ in range(300)]
    asked += [["name", vk, m] for vk in range(256) for m in ([], ["shift"], ["ctrl"], ["alt", "shift"], ["win"])]
    asked += [["touch", [touch() for _ in range(R.randint(1, 9))], R.random() < .3, R.choice([None, None, True, False]), R.random() < .5] for _ in range(700)]
    asked += [["apps", *app()] for _ in range(1000)]
    answers = dict(bytes=lambda *a: acted(*a, raw=True), canon=lambda c: [desk.canon(c), desk.system_key(c)], act=acted, hit=hit,
                   name=lambda vk, m: hands.key_name(vk, set(m)), touch=touches, apps=apps)
    with open(Path(folder)/"desk.jsonl", "w", encoding="ascii", newline="\n") as f:
        for q in asked:
            f.write(json.dumps([q, answers[q[0]](*q[1:])])+"\n")
    print(len(asked))


if __name__ == "__main__":
    main(int(sys.argv[1]) if len(sys.argv) > 1 else 1, sys.argv[2] if len(sys.argv) > 2 else HERE.parents[1]/"app/src/AgentTests/golden")
