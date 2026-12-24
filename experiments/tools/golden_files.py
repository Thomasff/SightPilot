"""What Python answers on paths and text files, for the C# core to be checked against (app/src/AgentTests). Made-up
inputs only; run it again whenever the functions change.
python golden_files.py [seed] [folder]"""
import base64
import json
import ntpath
import os
import random
import re
import sys
from pathlib import Path

import tools as T

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 and sys.argv[1] != "links" else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
PARTS = ["a", "B", "文件", "x.txt", ".git", "..", ".", "", "a b", "Ä", "İ", "ß", "K", "Σς", "a.", "a ", "...", "*.py", "[1]", "c.tar.gz", ".x", "nul", "😀", "a:b", "?"]
HEADS = ["", "", "C:", "c:", "D:", "C:\\", "c:/", "\\", "/", "\\\\srv\\share", "//srv/share/", "\\\\?\\C:\\", "\\\\?\\UNC\\srv\\s", "\\\\?\\unc\\srv\\s\\", "\\\\.\\pipe", "\\\\srv", "E:\\Develop\\"]


def save(name, pairs):
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p) + "\n")
    print(name, len(pairs))


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)

    def path():
        return r.choice(HEADS) + "".join(r.choice(PARTS) + r.choice(["\\", "\\", "/", "\\\\", ""]) for _ in range(r.randint(0, 5)))

    def common(a, b):
        try:
            return ntpath.commonpath([a, b])
        except ValueError:
            return None
    out = []
    for _ in range(4000):
        a, b = path(), path()
        if r.random() < 0.4:
            b = ntpath.join(a, r.choice(PARTS)).swapcase() if r.random() < 0.5 else ntpath.dirname(a)
        if any(re.match(r"\\\\\?\\unc|.:\.[\\/]", x.replace("/", "\\"), re.I) for x in (a, b)):
            continue    # Python's normpath is wrong on "C:./x" and ends these network paths otherwise than its own description
        full = a if ntpath.isabs(a) and a[1:2] == ":" else "C:\\" + a.lstrip("\\/").replace(":", "")   # nothing on the network, nor of this folder
        out.append([[a, b, full], [ntpath.splitroot(a), ntpath.join(a, b), ntpath.split(a), ntpath.splitext(a), ntpath.normpath(a), ntpath.isabs(a), ntpath.normcase(a),
                                   common(a, b), T._fixed_part(a), ntpath.abspath(full)]])
    save("paths", out)
    save("lower", [["".join(map(chr, range(i, i + 256))), ntpath.normcase("".join(map(chr, range(i, i + 256))))] for i in range(0, 0x10000, 256) if not 0xd8 <= i >> 8 < 0xe0])

    save("small", [[s, s.lower()] for s in ["".join(r.choice(["Σ", "Σ", "İ", "Ä", "a", "B", " ", "字", "'", ".", "\u0301", "1", "😀", "𐐀", "\u02b0", "ß", "-"]) for _ in range(r.randint(1, 8))) for _ in range(3000)]]
         + [["".join(map(chr, range(i, i + 256))), "".join(map(chr, range(i, i + 256))).lower()] for i in range(0, 0x20000, 256) if not 0xd8 <= i >> 8 < 0xe0])

    # Every place of the old encoding once, then whole files.
    raws = [bytes([a]) for a in range(256)] + [bytes([a, b]) for a in range(0x80, 256) for b in range(256)]
    texts = ["", "你好", "a\r\nb\n", "a\rb", "中文\r\n\r\nx", "😀 é", "€", "a\0b", "﻿x"]
    for t in texts:
        for e in ("utf-8", "utf-8-sig", "utf-16-le", "utf-16-be", "gbk"):
            try:
                raw = t.encode(e)
            except UnicodeEncodeError:
                continue
            raws += [raw, T.BOMS.get(e, b"") + raw, raw[:-1], raw + b"\xff", raw + b"\x00"]
    for _ in range(2000):
        raws.append(bytes(r.choice([r.randrange(256), 0x41, 0x0d, 0x0a, 0xb0, 0xe4]) for _ in range(r.randint(1, 12))))

    def decode(raw):
        try:
            text, enc = T._decode(raw)
            return [text, enc, *T._split(text)]
        except ValueError as err:
            return str(err)
    save("decode", [[base64.b64encode(x).decode(), decode(x)] for x in raws])
    lines = ["".join(r.choice(["x", "字", "😀", " "]) for _ in range(r.choice([0, 5, 299, 300, 301, 302, 500, 900]))) for _ in range(300)]
    save("clip", [[[s, at], T._clip(s, at)] for s in lines for at in (0, 150, 400, 899)])


def links(folder):
    """What realpath says in a folder with links of every kind; the test makes the same ones."""
    return {n: os.path.realpath(os.path.join(folder, n)) for n in sys.stdin.read().split("\n") if n}


if __name__ == "__main__":
    if sys.argv[1:2] == ["links"]:
        print(json.dumps(links(sys.argv[2])))
    else:
        main()
