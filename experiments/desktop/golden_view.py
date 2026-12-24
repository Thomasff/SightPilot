"""What Python shows and finds in made-up windows, for the C# core to be checked against (app/src/AgentTests). Run it
again whenever view.py changes.
python golden_view.py [seed] [folder]"""
import json
import random
import sys
from pathlib import Path

import desk
import view as V

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
NAMES = ["", "", "保存", "保存", "保存", "打开", "打开", "字体", "段落", "😀", "😀", "\uffee", "a\nb", "图像", " ", "Save", "save", "é", "e\u0301", "\ud83d", "𠀀", "a\r\nb"]
CELLS = ["A1", "B1", "C1", "A2", "AB12", "ABC3", "ABCD4", "a1", "A", "1A", "A1\n", "A1\n\n", "A１", "A𝟙", "A²", "A1 ", "Ä1", "A01", "B2:C3", "A٣", "B1\r", "B𝟙", "\n"]
AREAS = ["字体", "段落", "😀", "\uffee", "a", "B", "é", "a b"]
TYPES = ["按钮", "编辑", "组合框", "图像", "组", "文本", "", "项"]
STATES = ["不可用", "焦点", "开", "关", "已选", "", "不可用 "]
BITS = ["字", "x", " ", "😀", "\r\n", "\r", "\n", "•", "▪", "●", "▌", "【", "】", "\"", "\u2028", "\ud83d", "\ude00", "\t", "\\1", "$1",
        "◦", "‣", "\x0b", "\x0c", "\x1c", "\x1f", "\x85", "\u2029", "\u0301", "👨\u200d👧", "⏎", "\x00"]


def whole(s):
    """Halves that stand side by side are one character, as in every text that comes from Windows."""
    out = []
    for c in s:
        if out and "\ud800" <= out[-1] < "\udc00" <= c < "\ue000":
            out[-1] = chr(0x10000+((ord(out[-1])-0xd800) << 10)+ord(c)-0xdc00)
        else:
            out.append(c)
    return "".join(out)


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)

    def text(most):
        return whole("".join(r.choice(BITS) for _ in range(r.randint(0, most))))

    def long():
        """Around one of the limits."""
        n = r.choice([79, 80, 81, 199, 200, 201])
        some = r.choice([["x"], ["x"], ["字", "x", "😀"], ["x", "x", "x", "\r\n", "\n"]])
        return whole("".join(r.choice(some) for _ in range(n+r.choice([-1, 0, 0, 1]))))

    def doc():
        lines = r.choice([lambda: text(12), long, lambda: r.choice("•▪")+text(4), lambda: r.choice(["\n", "\r\n"]).join([r.choice(["", "", "x", text(2)]) for _ in range(r.randint(78, 83))])])()
        n = len(lines)
        if r.random() < 0.2:
            return [lines, None, None]
        a = r.choice([0, r.randint(0, n), n, n+1, n+9, -1, r.randint(0, n), r.randint(0, n)])
        return [lines, a, r.choice([a, a, a+1, a+r.randint(0, 9), n+5, a-1, 0])]

    out = []
    for _ in range(820):
        rows, nodes = [], []
        grid, twins = r.random() < 0.3, r.random() < 0.3
        few, deep = r.sample(NAMES, r.randint(1, 3)), r.random() < 0.15   # many of one name; one inside the other
        areas = r.sample(AREAS, r.randint(2, 7)) if r.random() < 0.05 else []   # the same name in each of them
        for i in range(2*len(areas) or (r.choice([30, 60]) if r.random() < 0.02 else r.randint(1, 14))):
            cell = grid and r.random() < 0.7
            up = None if not i or r.random() < 0.1 else i-1 if deep else r.choice([0, i-1, r.randrange(i)]) if not grid or r.random() < 0.3 else 0
            row = dict(up=up, name=r.choice(CELLS[:4] if twins else CELLS) if cell or r.random() < 0.05 else r.choice(few if twins else NAMES), type=r.choice(TYPES),
                       control=desk.CELL if cell else r.choice([0, 0, 50000, V.LABEL, desk.CELL]),
                       value=r.choice([None, None, "", "值", "值", text(5), text(5), text(5), long() if r.random() < 0.5 else None]), states=r.sample(STATES, r.choice([0, 0, 0, 0, 1, 1, 2, 5])),
                       doc=doc() if r.random() < 0.07 else None)
            if areas:
                row.update(up=i-1 if i % 2 else None, control=0, name="保存" if i % 2 else areas[i//2], type=r.choice(TYPES[:3]), states=[])
                up = row["up"]
            if row["value"] and r.random() < 0.1:
                row["value"] = row["name"]
            n = desk.Node()
            n.el, n.name, n.type, n.ctype, n.value, n.states = None, row["name"], row["type"], row["control"], row["value"], row["states"]
            n.parent, n.doc = nodes[up] if up is not None else None, row["doc"] and tuple(row["doc"])
            rows.append({k: v for k, v in row.items() if v not in (None, []) and (k, v) != ("control", 0)})
            nodes.append(n)
        order = [i for i in range(len(rows)) if r.random() > 0.07]   # the others are only the parent of some
        if r.random() < 0.2:   # parents after what is in them
            r.shuffle(order)
        if order and r.random() < 0.05:
            order.append(r.choice(order))
        listed = [nodes[i] for i in order]
        asked, found = [], []
        for _ in range(6):
            n = r.choice(nodes)
            q = [r.choice([n.name, n.name, r.choice(NAMES)]), r.choice([None, None, None, r.choice(V.ancestors(n) or [None]), r.choice(V.ancestors(n) or [None]), "", r.choice(NAMES)]),
                 r.choice([None, None, None, None, 1, 2, 3, r.choice([0, -1, len(rows), 2**31-1, -2**31])])]
            if areas and not asked:
                q = ["保存", None, None]
            n, why = V.find(listed, *q)
            asked.append(q)
            found.append([next((i for i, x in enumerate(nodes) if x is n), None), why])
        out.append([dict(nodes=rows, order=order, find=asked), [V.render(listed), found]])
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/"view.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in out:
            f.write(json.dumps(p, separators=(",", ":"))+"\n")
    print("view", len(out))


if __name__ == "__main__":
    main()
