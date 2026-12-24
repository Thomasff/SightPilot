"""Which names on screen help the recognizer with spelling, and in what order. See README.md."""
import re

NAMES, NAME_CHARS = 32, 200   # what the recognizer is given at most
WORDS = 20                    # of them the user's own during a task. A guess. Words.cs counts the same way
LONG, LONG_TITLE = 20, 40     # longer texts on screen are no names; a file name in a title may be longer
BUTTONS = 5                   # with English or digits in them, ahead of Chinese content such as people's names
CELLS = 3                     # they would take all the room, and "C三" is understood anyway

# UI Automation control types. What is in neither list is left out: panes, groups and tool bars, whose names nobody says,
# and texts, which are often a state.
WINDOW, STATUS_BAR, CELL = 50032, 50017, 50029
COMMON = {50000, 50002, 50003, 50004, 50011, 50013, 50019, 50031}   # button, check box, combo box, edit, menu item, radio button, tab, split button
CONTENT = {50005, 50007, 50024, 50029, 50035}   # link, list item, tree item, data item, header item
OWN = {"工作表标签", "幻灯片"}   # content of Office under names of its own
GRID = re.compile(r"[A-Z]{1,3}\d+")
LATIN = re.compile(r"[A-Za-z0-9]")


def fit(names, most=NAMES):
    """The names the recognizer can take, first come first."""
    out, room = [], NAME_CHARS
    for name in dict.fromkeys(map(_clean, names)):
        if name and len(name) <= room and len(out) < most:
            out.append(name)
            room -= len(name)
    return out


def written(words, app, task):
    """The words the user wrote down (Words.cs) that count while they are at an app: those for every app, then the app's.
    With no task under way there is nothing from the screen, and those of other apps have the rest of the room."""
    own = words.get("*", [])+words.get(app, [])
    return fit(own, WORDS) if task else fit(own+[w for a, more in words.items() if a not in ("*", app) for w in more])


def choose(nodes, first=()):
    """`first`, then names out of the nodes of desk.Desk. Of these what is easily misheard is taken first, but comes last: the recognizer keeps
    what it computed for a list up to the first difference, and buttons change less than content."""
    common, titles, content, cells = [], [], [], []
    for n in nodes:
        name = _clean(n.name or "")
        if n.ctype == WINDOW or n.parent is None:
            titles += [t for t in (t.strip(" *●") for t in re.split(r"\s[-–—]\s", name)) if len(t) <= LONG_TITLE]
        elif len(name) > LONG or _in_status_bar(n):
            continue
        elif n.ctype == CELL and GRID.fullmatch(name):
            if n.value and len(cells) < CELLS:
                cells.append(name)
        elif n.ctype in CONTENT or n.type in OWN:
            content.append(name)
        elif n.ctype in COMMON and not re.search("[,，。；]", n.name):
            common.append(re.sub(r"\(&?\w\)$|(\.\.\.|…)$", "", name).strip())   # 保存(S), 查找...
    content.sort(key=_plain)
    late = titles+content+cells
    hard = [n for n in common if not _plain(n)][:BUTTONS]
    taken = set(fit([*first]+titles+cells+[n for n in content if not _plain(n)]+hard+content+common))
    return [n for n in dict.fromkeys([*first]+[n for n in common if n not in late]+late) if n in taken]


def _clean(name):
    return name.replace(",", " ").strip()   # the list is written with commas


def _plain(name):
    return not LATIN.search(name)   # English and digits are misheard more


def _in_status_bar(n):
    while n is not None:
        if n.ctype == STATUS_BAR:
            return True
        n = n.parent
    return False
