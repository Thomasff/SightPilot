"""What Python reads from made-up replies that are still being written, for the C# core to be checked against
(app/src/AgentTests). Run it again whenever drafts.py changes.
python golden_drafts.py [seed] [folder]"""
import hashlib
import json
import random
import sys
from pathlib import Path

import drafts as D

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
BLANKS = ["", "", "", " ", "\n  ", "\t", "\x1c", "\xa0", "\u3000", "\r\n", "\x85", "\u200b", "\x0b", "\x0c", "\u2028", "\ufeff"]
KEYS = ["path", "cwd", "content", "command", "old", "new", "text", "target", "in", "box", "img", "do", "a_1", "字", "é", "²", "𠀀", "\u0301", "a-b", "a b", "", "a\\u0062", "text2", "e\u0301", "٣", "Text", "a\nb"]
BITS = ["字", "x", " ", "😀", "\\n", "\\\\", "\\\"", "\\/", "\\ud83d\\ude00", "\\ud83d", "\\ude00", "\\uD83D\\n", "\\ud83d\\ud83d\\ude00", "\\u0041", "\\u00", "\\x", "\\u12G4", "\n", "\t", "\x00", "\x1f",
        "\u2028", "\\b\\f\\r\\t", "\\u0000", "\\ufeff", "\ufeff", "\ufffd", "\\\n", "\\😀", "\\ud83dx", '\\"do\\":\\"run\\"', '\\"mark\\":{', "\\u3000", "\ud83d", "\\u0085"]
CLEAN = ["字", "x", " ", "😀", "\\n", "\\\\", "\\\"", "\\ud83d\\ude00", "C:\\\\a", "\\u0041", "。"]
NUMBERS = ["0", "12", "-1", "-", "-0", "-0.0", "01", "1.", "1.5", "1e", "1e5", "1E+3", "1e400", "-1e400", "1e-400", "0.1", "1.0", "100000000000000000000", "123456789012345678901234567890.5", "1e16", "1e22", "0.00001",
           "NaN", "Infinity", "-Infinity", "Na", "null", "true", "false", "tru", "nullx", "+1", ".5", "9007199254740993", "9"*4300, "9"*4301]


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)

    def gap():
        return r.choice(BLANKS) if r.random() < 0.25 else ""

    def string(bad):
        return '"'+"".join(r.choice(BITS if r.random() < bad else CLEAN) for _ in range(r.randint(0, 7)))+'"'

    def key(bad):
        return f'"{r.choice(KEYS if r.random() < max(bad, 0.05) else KEYS[:12])}"'

    def value(bad, depth=0):
        k = r.random()
        if k < 0.6 or depth > 4:
            return string(bad)
        if k < 0.8:
            return r.choice(NUMBERS[:-2]) if r.random() < 0.98 else r.choice(NUMBERS[-2:])
        if k < 0.9:
            if r.random() < 0.02:
                return "["*60+string(bad)+"]"*r.choice([60, 60, 59])
            return "["+gap()+",".join(gap()+value(bad, depth+1)+gap() for _ in range(r.randint(0, 3)))+"]"
        return thing(bad, depth+1)

    def fields(bad, depth, texts=0.0):
        return [f"{gap()}{key(bad)}{gap()}:{gap()}{string(bad) if r.random() < texts else value(bad, depth)}{gap()}" for _ in range(r.randint(0, 4))]

    def thing(bad, depth=0, first=()):
        return "{"+",".join([*first, *fields(bad, depth, 0.8 if first else 0)])+"}"

    def reply():
        bad = r.choice([0, 0, 0.1, 0.5])
        verb = r.choice(["write", "edit", "run", "mark", "mark", "click", "runs"])
        act = thing(bad, 0, [f'{gap()}"do"{gap()}:{gap()}"{verb}"'])
        text = f'"text"{gap()}:{gap()}{string(bad) if r.random() < 0.9 else value(bad)}'
        k = r.random()
        if k < 0.25:
            body = act[:-1]+","+text+"}"
        else:
            mark = r.choice([string(bad), "null", thing(bad)[:-1]+","+text+"}", "{"+text+"}", "{"+",".join([*fields(bad, 0), text, *fields(bad, 0)])+"}"])
            body = ",".join(r.sample([f'"say":{string(bad)}', f'"act"{gap()}:{gap()}{act}', f'"mark"{gap()}:{gap()}{mark}'], r.randint(1, 3)))
            body = "{"+body+"}"
        if r.random() < 0.15:   # a slip somewhere
            i = r.randrange(len(body))
            body = body[:i]+r.choice(["", "", r.choice('",:{}[]\\'), " "])+body[i+1:]
        return r.choice(["", "", "好的：", "```json\n"])+body

    def answer(raw):
        return [D.written(raw), D.said(raw)]

    def cuts(raw):
        return hashlib.sha256("".join(json.dumps(answer(raw[:i]))+"\n" for i in range(len(raw)+1)).encode("ascii")).hexdigest()

    def soup():
        """Pieces in no order at all."""
        return "".join(r.choice(['"do"', '"mark"', '"text"', '"path"', '"a"', ":", ":", ":", ",", ",", "{", "}", "[", "]", '"', '"run"', '"write"', '"mark":{', '"do":"edit",', '"do":"mark",', '"text":"',
                                 string(0.3), gap(), r.choice(NUMBERS[:-2])]) for _ in range(r.randint(1, 16)))

    whole = []
    for _ in range(3800):
        raw = reply() if r.random() < 0.85 else soup()
        raw = raw if r.random() < 0.4 else raw[:r.randint(0, len(raw))]
        whole.append([raw, answer(raw)])
    parts = [[raw, cuts(raw)] for raw in (reply() for _ in range(1500)) if len(raw) < 1000]
    OUT.mkdir(parents=True, exist_ok=True)
    for name, pairs in (("drafts", whole), ("drafts_cuts", parts)):
        with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
            for p in pairs:
                f.write(json.dumps(p, separators=(",", ":"))+"\n")
        print(name, len(pairs), sum(a is not None and a != [None, None] for _, a in pairs))


if __name__ == "__main__":
    main()
