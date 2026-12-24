"""Turn UIA nodes from desk.Desk.read into the text view the model sees, and resolve targets back to nodes."""
import re

import desk

QUIET = {"图像"}           # localized types never worth a line on their own
MAX_VALUE = 80
DOC_LINES, LINE_CHARS = 80, 200
# List bullets that Office reports as part of the text but that are formatting: typing one would duplicate it.
BULLET = re.compile(r"^([▌【]?)[•▪◦‣●]")


def shown(n):
    if n.ctype == desk.CELL:          # grid cells: only those with content, or the selected one
        return bool(n.value) or "已选" in n.states or "焦点" in n.states
    return bool(n.name or n.value) and n.type not in QUIET


GRID = re.compile(r"^([A-Z]{1,3})(\d+)$")


def render(nodes):
    """One line per shown node; unnamed containers are flattened so indentation follows shown ancestors.
    Spreadsheet-style cells (A1, B1, ...) of one row share a line."""
    level, lines, row = {}, [], None
    for n in nodes:
        up = n.parent
        while up is not None and up not in level:
            up = up.parent
        if not shown(n):
            continue
        d = level[up]+1 if up is not None else 0
        level[n] = d
        m = GRID.match(n.name) if n.ctype == desk.CELL else None
        if m:
            cell = f'{n.name}="{desk.one_line(n.value or "")[:MAX_VALUE]}"' + (f'[{",".join(n.states)}]' if n.states else "")
            if row == (up, m.group(2)):
                lines[-1] += " | " + cell
            else:
                lines.append(f'{"  "*d}- 单元格行 {m.group(2)}: {cell}')
                row = (up, m.group(2))
            continue
        row = None
        s = f'{"  "*d}- {n.type} "{n.name}"'
        doc = getattr(n, "doc", None)
        if doc and doc[0] is not None:   # the focused text control: line by line, with caret and selection
            s += f' [{",".join(n.states)}]' if n.states else ""
            lines.append(s)
            lines.extend(f'{"  "*(d+1)}{x}' for x in doc_lines(doc))
            continue
        if n.value and n.value != n.name:
            v = desk.one_line(n.value)
            s += f" = {v[:MAX_VALUE]}" + ("…" if len(v) > MAX_VALUE else "")
        if n.states:
            s += f' [{",".join(n.states)}]'
        lines.append(s)
    return "\n".join(lines)


def doc_lines(doc):
    """Numbered lines of a text control; ▌ marks the caret and 【】 the selection."""
    text, a, b = doc
    if a is not None and a <= len(text):
        b = min(b, len(text))
        text = text[:a] + ("▌" if a == b else "【" + text[a:b] + "】") + text[b:]
    rows = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    if len(rows) > 1 and rows[-1] == "":
        rows.pop()
    if rows == [""]:
        return ["（空）"]
    out = []
    for i, r in enumerate(rows[:DOC_LINES], 1):
        r = BULLET.sub(r"\1", r)
        out.append(f"{i}| {r[:LINE_CHARS]}" + ("…" if len(r) > LINE_CHARS else ""))
    if len(rows) > DOC_LINES:
        out.append(f"…（共 {len(rows)} 行，只显示前 {DOC_LINES} 行）")
    return out


def ancestors(n):
    out, up = [], n.parent
    while up is not None:
        if up.name:
            out.append(up.name)
        up = up.parent
    return out


def _under(n, top):
    up = n.parent
    while up is not None:
        if up is top:
            return True
        up = up.parent
    return False


FIELDS = {"编辑", "组合框"}   # worth saying when empty
LABEL = 50020   # UIA Text control type


def find(nodes, target, within=None, nth=None):
    """Exact-name match among shown nodes; `within` must be the name of a named ancestor. `nth` (1-based) counts the
    same-named shown nodes from the top of the view, or of `within` when given: a model that writes both means "the
    nth inside `in`". Counted over the whole view, slide thumbnail 4 was the third slide, with no error. Returns (node, None) or (None, reason)."""
    target, within = desk.one_line(target), within and desk.one_line(within)
    every = [n for n in nodes if shown(n) and n.name == target]
    inside = [n for n in every if within is None or within in ancestors(n)]
    if nth is not None and inside:
        if 1 <= nth <= len(inside):
            return inside[nth-1], None
        return None, f"{f'“{within}”里' if within else '界面上'}只有 {len(inside)} 个同名项，nth 超出范围，未执行"
    hits = inside
    if len(hits) > 1:
        usable = [n for n in hits if "不可用" not in n.states]
        hits = usable or hits
    if len(hits) > 1:   # a dialog label usually carries the name of the field next to it: take the field
        fields = [n for n in hits if n.ctype != LABEL]
        hits = fields or hits
    if len(hits) > 1:   # a combo box and the edit inside it often share a name: take the inner one
        inner = [n for n in hits if not any(n is not m and _under(m, n) for m in hits)]
        hits = inner or hits
    if not hits and every:   # say so: "not on screen" here sent the model looking for a workaround
        each = "；".join(f"{n.type}" + (f"，在 {next(iter(ancestors(n)), '')} 里" if ancestors(n) else "")
                        for n in every[:6])
        return None, f"界面上有这个名称，但不在“{within}”里（{each}），未执行"
    if not hits:
        return None, "名称不在当前界面上，未执行"
    if len(hits) > 1:
        each = "；".join(f"nth={inside.index(n)+1} {n.type}" + (f" = {desk.one_line(n.value)[:MAX_VALUE]}" if n.value else "（空）" if n.type in FIELDS else "") for n in hits[:6])
        where = sorted({next(iter(ancestors(n)), "") for n in hits} - {""})
        hint = f"，或只用 in 指明所在区域，如：{'、'.join(where[:4])}" if len(where) > 1 else ""
        return None, f"有 {len(hits)} 个同名项（{each}），请用 nth 指明{f'（在“{within}”里数，in 照写）' if within else ''}{hint}"
    return hits[0], None
