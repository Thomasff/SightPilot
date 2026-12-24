"""Which names Python takes from made-up windows for the recognizer, for the C# core to be checked against
(app/src/AgentTests). Run it again whenever names.py changes.
python golden_names.py [seed] [folder]"""
import json
import random
import sys
from pathlib import Path
from types import SimpleNamespace

import names as N

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
PLAIN = ["保存", "查找", "王珞珈", "报告", "周会", "😀", "字体", "插入", "é", "e\u0301", "１", "Ä", "\ud83d", "\u200b"]
LATIN = ["Save", "Sheet2", "a.xlsx", "Excel", "C三", "x", "save", "\u212a"]
ENDS = ["", "", "", "...", "…", "....", "……", "(S)", "(&S)", "(字)", "(&)", "(&&)", "(²)", "(\u0301)", "(😀)", "(𝐀)", "(𠀀)", "(_)", "(-)", "(SS)", "()", "(S)...", "...(S)", " (S)", "(S) ", "...\x1c", "\u3000", ",", "，", "。", "；", ";", "(S\n)", "&𝟙)", "(&𝟙)", "(Ⅷ)", "(ª)", "(&&S)", "(S)(字)", "\x0b", "\x85", "\u2028", "(S).", "( S)", "*", "●", "(\ud83d)", "(ा)"]
CELLS = ["A1", "B1", "AB12", "ABCD1", "a1", "A１", "A𝟙", "A²", "A1\n", " A1 ", "A1,", "A,1", "A", "A٣", "C3", "A0", "A1\u2028", "A1 B"]
DASHES = [" - ", " – ", " — ", "\u3000-\u3000", "\x1c-\x1f", "-", " -", " - - ", "\u200b-\u200b", "\x85-\xa0", "\n–\u2028", "\x0b—\x0c", " ― "]
TYPES = ["按钮", "工作表标签", "幻灯片", "", "列表项"]


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)

    def name():
        k = r.random()
        if k < 0.08:
            return r.choice(["长", "x", "x", "x", "😀"])*r.choice([19, 20, 21, 39, 40, 41])+r.choice(["", "", " ", "..."])
        if k < 0.2:
            return r.choice(CELLS)
        return "".join(r.choice(r.choice([PLAIN, LATIN])) for _ in range(r.randint(0, 2)))+r.choice(["", "", str(r.randrange(60))])+r.choice(ENDS)

    def title():
        return r.choice(["", "*", "● ", "*●"])+r.choice(DASHES).join([name() for _ in range(r.randint(1, 3))])

    out = []
    for _ in range(420):
        rows, nodes = [], []
        busy = r.random()
        for i in range(r.choice([1, 5, 5, 15, 15, 50])):
            up = None if not i or r.random() < 0.03 else r.choice([0, 0, i-1, r.randrange(i)])
            c = r.choice([50000, 50000, 50011, 50031] if r.random() < busy else [N.WINDOW, N.STATUS_BAR, N.CELL, N.CELL, 50033, 50020, 0, 0, *N.COMMON, *N.CONTENT])
            if c == N.STATUS_BAR and r.random() < 0.6:
                c = 50007
            row = dict(up=up, name=title() if up is None or c == N.WINDOW else name(), type=r.choice(TYPES), control=c, value=r.choice([None, "", "x"]))
            rows.append({k: v for k, v in row.items() if v is not None and (k, v) != ("control", 0)})
            nodes.append(SimpleNamespace(name=row["name"], type=row["type"], ctype=c, value=row["value"], parent=None if up is None else nodes[up]))
        order = list(range(len(rows)))
        if r.random() < 0.2:
            r.shuffle(order)
        listed = [nodes[i] for i in order]
        apps = r.sample(["*", "excel", "Excel", "weixin", "", "😀"], r.randint(0, 6))
        words = {a: [name() for _ in range(r.choice([0, 1, 3, 3, 12, 25]))] for a in apps}
        q = dict(nodes=rows, order=order, words=words, app=r.choice(["excel", "Excel", "weixin", "", "*", "other"]), task=r.random() < 0.5, fit=[name() for _ in range(r.choice([0, 3, 3, 45]))])
        own = N.written(words, q["app"], q["task"])
        out.append([q, [own, N.choose(listed, own), N.choose(listed, q["fit"]), N.fit(q["fit"])]])
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/"names.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in out:
            f.write(json.dumps(p, separators=(",", ":"))+"\n")
    print("names", len(out))


if __name__ == "__main__":
    main()
