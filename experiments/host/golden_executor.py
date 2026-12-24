"""What Python says of made-up messages, names and addresses, and its prompts, for the C# core to be checked against
(app/src/AgentTests). Run it again whenever executor.py changes.
python golden_executor.py [seed] [folder]"""
import json
import random
import re
import sys
from pathlib import Path
from types import SimpleNamespace

import executor as X

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
BITS = ["字", "x", " ", "  ", "\t", " \t ", "\n", "\n", "\n  ", "\r\n", "\r", "\u3000", "\xa0", "\x1c", "\x0b", "\u2028", "😀", "\ud83d", "é", "e\u0301", "1. ", "- ", "# ", "> ", "**粗**", "_a_", "`c`",
        "<b>", "[名](E:/a b.docx)", "![x](y)", "~~", "|", "\\", "\\n", "&amp;", "$0", "$1", "\\0", "{", "}", "^", "@", "'", '"', "，", "。", "（", "）：", "）", "：", "a1", "²"]
ADDRESSES = ["https://", "http://", "HTTPS://", "httpſ://", "ms-settings:", "MS-Settings:", "mſ-ſettingſ:", "ms-settıngs:", "ms-store:", "file:///", "mailto:"]
MORE = ["example.com", "/a?b=1", "display", "network-wifi", "?activationSource=x", " ", " & calc", "\n", "\x1c", "\u3000", "字", "𠀀", "²", "é", "\u0301", "٣", "-", ":", "=", "_", ".", "/", "%20", "😀", "\x85", "①"]


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)

    def text(most=9):
        return "".join(r.choice(BITS) for _ in range(r.randint(0, most)))

    pairs = [[["text", k], v] for k, v in vars(X).items() if re.fullmatch("[A-Z_]+", k) and isinstance(v, str)]
    for _ in range(1200):
        pairs.append([["plainly", t := text()], X.plainly(t)])
    for _ in range(1200):
        what = r.choice([f"发给“{text(3)}”", "按 enter（发送）", text(4)])
        m = r.choice([{}, *[dict(sends=True, to=["张三"], text=r.choice([text(), "", "字"*r.randint(148, 152), "😀"*r.randint(74, 152)]), files=[text(3) for _ in range(r.choice([0, 0, 1, 3]))], cut=r.random() < 0.3)]*9])
        pairs.append([["message", what, m], X.LiveEx.message_card(what, m)])
    for _ in range(500):
        what = r.choice(["记住（写入 M\\", "记住（", ""]) + text(4) + "）：" + text(6)
        pairs.append([["memory", what], X.LiveEx.memory_card(what)])
    for _ in range(500):
        private = [r.choice(["x", "字", "a1", "C:\\Users", "\n"]) for _ in range(r.randint(0, 2))]
        pairs.append([["personal", t := text(14), private], X.LiveEx.personal(SimpleNamespace(private=private), t)])
    # Which way an address goes: the patterns are only in _open().
    d = SimpleNamespace(hwnd=1)
    X.W = SimpleNamespace(default_browser=lambda: "browser")
    for _ in range(2000):
        name = r.choice(["", "", " ", "\n"]) + r.choice(ADDRESSES) + "".join(r.choice(MORE) for _ in range(r.randint(0, 5)))
        ex = SimpleNamespace(d=d, apps=SimpleNamespace(find=lambda n: [], near=lambda n: []), _started=lambda app, start, page="": (app, page))
        way = X.LiveEx._open(ex, name)
        pairs.append([["address", name], None if way[0] is False else way])
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/"executor.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p, separators=(",", ":"))+"\n")
    print("executor", len(pairs))


if __name__ == "__main__":
    main()
