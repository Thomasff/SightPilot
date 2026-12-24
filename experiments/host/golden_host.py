"""What the host words out of made-up actions, conversations and texts, for the C# core to be checked against
(app/src/AgentTests, HostTextGoldenTest). Run it again whenever those functions of host.py change.
python golden_host.py [seed] [folder]"""
import json
import random
import sys
from pathlib import Path

import host as H

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
TEXTS = ["做事", "确定", "点 A，再点 B", "", " ", "it's", 'say "hi"', "😀👍🏽", "a\nb\r\n\tc", "\u200b\u2028\x7f\x00", "𐐀é\u0301", "「」", "\\n", "\ud83d", "\x1c\x85\u3000x", "长"*29, "😀"*30, "字 "*20, "0"]
ODD = [None, True, False, 0, 1, -1, 2, 1.0, 0.0, 2.5, 1e16, 1e-7, 10**25, "", "x", [], {}, [1, "a'b", None, [True]], {"a": "it's \"x\"\u200b", "b": [1.0]}, ["做"], [""]]
PATHS = ["C:\\甲\\报告 (1).docx", "E:/a b/c.txt", "a.txt", "..", ".", "C:", "C:\\", "C:/a/", "\\\\srv\\share\\x.md", "//srv/share", "a/./b/.", "C:x", "\\x\\y", "", "D:\\a\\\\b", "a:b:c", "😀:\\x", "C:\\a\\..", "x "*20+".md"]
VERBS = ["click", "click_at", "double", "scroll", "hover", "drag", "select", "type", "key", "wait", "wait", "wait", "look", "windows", "unmark", "end_run", "use", "open", "rule", "read", "list", "search",
         "restore", "write", "edit", "run", "done", "mark", "Look", "", None, 3, "你好"]
WORDS = ["你", "先", "快", "请", "马上", "立刻", "赶紧", "停", "停", "停", "停", "止", "下来", "下", "手", "一下", "吧", "啊", "呀", "别", "车", "，", "！", " ", "\n", "不", "。", "😀", "_", "²", "\u0301", "\ud83d"]
LINKS = ["[", "]", "(", ")", "](", "[a](C:\\x", "[报告 (1).docx](E:/甲 乙/报告 (1).docx)", "[说明](<D:\\a\\b.md>)", "[说明](<file:///D:/a/(b.md>)", "[x](file:///c:/a_(1)_(2).txt)", "[网页](https://a.example/b)",
         "[1]", "C:/", "<", ">", "\n", "字", "😀", "a", " ", "file:///", "E:\\", "(1)", "[](C:/a)", "[a](C:a)", "[b](1:/a)", "\ud83d"]


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)

    def text():
        return "".join(r.choice(TEXTS) for _ in range(r.randint(1, 3)))

    def value():
        return r.choice(ODD) if r.random() < 0.15 else text()

    def path():
        return r.choice(ODD) if r.random() < 0.1 else r.choice(PATHS)

    def action():
        a = {"do": r.choice(VERBS)}
        usual = dict(target=value, name=value, path=path, right=lambda: r.choice(ODD), double=lambda: r.choice(ODD), s=lambda: r.choice([1, 2.0, 0.5, "3", None, 10]), text=value, ask=value,
                     box=lambda: r.choice([[1, 2, 3, 4], None, []]), screen=lambda: r.choice([True, False, 1, None]), keys=value, times=lambda: r.choice([2, 0, 3.0, None, "4", True]), window=value,
                     app=value, drop=lambda: r.choice(["r1", None]), what=value, command=value, run=lambda: "r1", agent=lambda: "a1", until=lambda: r.choice(["text", "gone", "change", "change", "ask", "password", "x", None, 3]))
        usual["with"] = lambda: r.choice(["ctrl", "ctrl+shift", "", None, 1])
        rare = {"run", "agent", "drop", "with"}
        for k, make in usual.items():
            if r.random() < (0.12 if k in rare else 0.7 if k == "until" and a["do"] == "wait" else 0.4):
                a[k] = make()
        return a

    def item():
        kind = r.choice(["user", "reply", "question", "step", "confirm", "result", "result", "result", "notice", "other", None])
        i = dict(kind=kind)
        for k, make in dict(text=value, voice=lambda: r.choice(ODD), ok=lambda: r.choice(ODD), yes=lambda: r.choice(ODD), job=value).items():
            if r.random() < 0.6:
                i[k] = make()
        if kind == "result":
            if r.random() < 0.2:
                i["text"] = r.choice(["长", "😀", "a\n"])*r.choice([749, 750, 751, 1499, 1500, 1501, 1600])
            if r.random() < 0.6:
                i["files"] = [dict(id="1", path=str(r.choice(PATHS)), op=r.choice(["new", "deleted", "changed"]), state=r.choice(["changed", "restored"])) for _ in range(r.randint(0, 3))]
        return i

    def setup():
        s = {}
        if r.random() < 0.9:
            s["hotkey"] = r.choice([dict(kind="double", key=text()), dict(kind="combo", keys=text()), {}, None])
        if r.random() < 0.9:
            s["hold"] = r.choice([dict(kind="key"), dict(kind="off"), dict(kind="combo", keys=text()), {}, None])
        return s
    why = [*H.ERRORS, "http-500", "http-", "http-401x", "network:ReadTimeout", "network", "networks", "", "abc", "xhttp-1", "http-http-2"]
    after = [None, 0, 1, 2.1, 59, 119, 119.5, 120, 121, 180, 3600, 0.2, 7201.5]
    makers = dict(
        wording=lambda: (lambda a: ([a, app], H.wording(a, app)))(action()) if (app := r.choice(["", "", "微信", text()])) is not None else None,
        wanted=lambda: (lambda a, t: ([a, t], H.wanted(a, t)))(r.choice([action(), [action(), action()]]), r.choice([text(), " - ".join(text() for _ in range(3)), "预算.xlsx - Excel", "a — b – c", "a - - b", "x -"])),
        past_line=lambda: (lambda i: ([i], H.past_line(i)))(item()),
        plain=lambda: (lambda t, h: ([t, h], H.plain(t, h)))("".join(r.choice(LINKS) for _ in range(r.randint(1, 9))), r.random() < 0.6),
        says_stop=lambda: (lambda t: ([t], H.says_stop(t)))("".join(r.choice(WORDS) for _ in range(r.randint(0, 5)))),
        error_of=lambda: (lambda w, a: ([w, a], H.error_of(w, a)))(r.choice(why), r.choice(after)),
        asked=lambda: (lambda a: ([a], H.asked(a)))(r.choice([r.randint(1, 400), round(r.uniform(0, 400), 2), *after[2:]])),
        short=lambda: (lambda t: ([t], H.short(t)))(value()),
        keys=lambda: (lambda s: ([s], H.keys(s)))(setup()),
        command_card=lambda: (lambda c, d, w: ([c, d, w], H.card(*H.command_card(c, d, w))))(text()+r.choice(["", "```", "````", "a``b"])+text(), r.choice([str(p) for p in PATHS]), r.choice(["", text()])),
        card=lambda: (lambda c: ([c], H.card(*c)))([r.choice(["action", "memory", "rule", "trust"]), text(), text(), r.choice([None, "", text()]), r.choice([None, "", text()])]),
    )
    much = dict(wording=2500, wanted=400, past_line=800, plain=1500, says_stop=1200)
    pairs = []
    for name, make in makers.items():
        for _ in range(much.get(name, 200)):
            asked, answer = make()
            pairs.append([[name, *asked], answer])
    OUT.mkdir(parents=True, exist_ok=True)
    with open(OUT/"host.jsonl", "w", encoding="utf8", newline="\n") as f:
        for p in pairs:
            f.write(json.dumps(p)+"\n")
    print("host", len(pairs), {n: len({json.dumps(a) for (k, *_), a in pairs if k == n}) for n in makers})


if __name__ == "__main__":
    main()
