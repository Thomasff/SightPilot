"""What the text helpers of the Python core answer, written down for the C# ones to be checked against (app/src/AgentCheck).
Made-up inputs only. Run it again whenever the functions change; the same seed gives the same cases.
python golden.py [seed] [times as many cases] [folder]"""
import difflib
import json
import random
import re
import sys
from pathlib import Path

import core

OUT = Path(__file__).resolve().parents[2]/"app/src/AgentCheck/golden"
WORDS = ["保存", "另存为", "文件", "开始", "插入", "确定", "取消", "Sheet1", "Sheet2", "B2:C5", "张伟", "预算.xlsx", "幻灯片 3", "搜索",
         "button", "Save As", "列表项", "已选中", "1,234.50", "😀", "👨‍👩‍👧", "é", "e\u0301", "（第 2 处）", "", " ", "\t", "\u3000", "a", "b"]
SPACES = [" ", "\t", "\n", "\r", "\r\n", "\v", "\f", "\x1c", "\x1d", "\x1e", "\x1f", "\x85", "\xa0", "\u2028", "\u2029", "\u200b", "\u3000", "\ufeff"]


class Cases:
    def __init__(self, seed, times):
        self.r, self.times = random.Random(seed), times

    def many(self, n):
        return range(n*self.times)

    def text(self, most=6):
        return self.r.choice(("", " ", "，")).join(self.r.choice(WORDS) for _ in range(self.r.randint(0, most)))

    def near(self, s):
        """s with a few characters gone, doubled, swapped or new."""
        s = list(s)
        for _ in range(self.r.randint(0, 3)):
            i = self.r.randint(0, len(s))
            s[i:i+self.r.randint(0, 2)] = self.r.choice((["x"], ["确"], [], s[i:i+1]*2, [" "], ["😀"]))
        return "".join(s)

    def lines(self, most=30):
        return [self.text() for _ in range(self.r.randint(0, most))]

    def near_lines(self, a):
        b = [self.near(x) if self.r.random() < 0.25 else x for x in a]
        for _ in range(self.r.randint(0, 3)):
            i = self.r.randint(0, len(b))
            b[i:i+self.r.randint(0, 3)] = self.r.choice(([], [self.text()], b[i:i+2]*2))
        return b

    def number(self):
        r = self.r
        return r.choice((0, -1, 7, 2**53+1, -2**63, 10**30, 0.1, 1.0, -0.0, 1e16, 1e15, 123456789012345680.0, 1e-4, 1e-5, 5e-324, 1.7976931348623157e308,
                         r.randint(-9999, 9999), r.random(), r.uniform(-1e6, 1e6), r.random()*10**r.randint(-30, 30), float("nan"), float("inf")))

    def value(self, deep=3):
        k = self.r.random()
        if deep and k < 0.3:
            return {self.key(): self.value(deep-1) for _ in range(self.r.randint(0, 5))}
        if deep and k < 0.5:
            return [self.value(deep-1) for _ in range(self.r.randint(0, 4))]
        return self.r.choice((None, True, False)) if k < 0.6 else self.number() if k < 0.75 else self.odd()

    def key(self):
        return self.r.choice(("do", "act", "target", "say", "check", "report", self.text(2)))

    def odd(self):
        return self.text(3) + self.r.choice(("", "", '"', "\\", "\n", "\x01", "\x7f", "/", "\ud83d", "\udc00", "\u2028", "<b>&'+", "\U0001f600"))

    def action(self):
        r = self.r
        a = {"do": r.choice(("click", "type", "look", "check", "wait", "done", "mark"))}
        for k in r.sample(("target", "text", "name", "keys", "s", "check", "detail", "report"), r.randint(0, 3)):
            a[k] = r.choice((self.text(3), self.text(3), True, False, None, "", 0, 2, 0.5))
        if r.random() < 0.1:
            del a["do"]
        return a

    def reply(self):
        r = self.r
        o = self.action() if r.random() < 0.3 else {
            "intent": r.choice((self.text(4), "", " ", 3, None)), "done_when": self.text(2), "plan": r.choice(([self.text()], [], "x", None)),
            "act": r.choice((None, self.action(), [self.action() for _ in range(r.randint(0, 4))], [1], "x")),
            "mark": r.choice((None, {"text": self.text()}, "x"))}
        s = json.dumps(o, ensure_ascii=r.random() < 0.3, indent=r.choice((None, None, 2)), separators=r.choice((None, (",", ":"))))
        s = r.choice(("", "", "", "好的：", "```json\n", "\ufeff ")) + s + r.choice(("", "", "\n```", s, "\n用户：继续", "}"))
        if r.random() < 0.1:
            s = s.replace('"do": "click"', '"do" : "check" : true')
        if r.random() < 0.35:   # broken somewhere
            i = r.randint(0, len(s))
            s = s[:i] + r.choice(("", "\"", "\\", "{", "}", ",", "\n", "\\u12", "\\ud83d", "01", "-", "1.", "1e5", "NaN", "\x00")) + s[i+r.randint(0, 3):]
        return s

    def markup(self):
        r, bar = self.r, "｜DSML｜"
        calls = ""
        for _ in range(r.randint(1, 3)):
            calls += f'<{bar}invoke name="{r.choice(("click", "type"))}">\n'
            for k in r.sample(("target", "text", "s", "act"), r.randint(0, 3)):
                text = r.random() < 0.6
                v = self.text(3) if text else r.choice(("1", "0.50", "true", '{"a": [1, 2]}', "bad", " 3 "))
                calls += f'<{bar}parameter name="{k}" string="{"true" if text else "false"}">{v}</{bar}parameter>\n'
            calls += f"</{bar}invoke>\n"
        return f"<{bar}tool_calls>\n{calls}</{bar}tool_calls>"


def tried(do):
    try:
        return do()
    except ValueError:
        return None


def loads(s):
    """As dumps() writes it, since NaN and the kind of a number would be lost on the way."""
    return tried(lambda: json.dumps(json.loads(s)))


def record(seed, times):
    c = Cases(seed, times)
    r = c.r
    out = {}

    def case(name, *given, gives):
        out.setdefault(name, []).append(dict(given=list(given), gives=gives))

    for _ in c.many(300):   # difflib
        a = c.text(12)
        b = c.near(a) if r.random() < 0.6 else c.text(12)
        if r.random() < 0.1:
            a, b = a*20, c.near(b*20)   # past 200 characters the automatic junk rule applies
        junk = r.random() < 0.5
        m = difflib.SequenceMatcher(None, a, b, junk)
        case("matcher", a, b, junk, gives=[repr(m.ratio()), repr(m.quick_ratio()), [list(x) for x in m.get_opcodes()]])
    for _ in c.many(150):
        pool = [c.text(3) for _ in range(r.randint(0, 12))]
        word = c.near(r.choice(pool)) if pool and r.random() < 0.8 else c.text(3)
        pool += [c.near(word) for _ in range(r.randint(0, 3))]
        n, cutoff = r.choice((1, 3, 5)), r.choice((0.6, 0.3, 0.8))
        case("close", word, pool, n, cutoff, gives=difflib.get_close_matches(word, pool, n, cutoff))
    for _ in c.many(120):
        a = c.lines()
        b = c.near_lines(a)
        case("ndiff", a, b, gives=list(difflib.ndiff(a, b)))
    for _ in c.many(200):   # json
        v = c.value()
        s = json.dumps(v, ensure_ascii=r.random() < 0.5)
        got = json.loads(s)
        case("dumps", s, gives=[json.dumps(got), json.dumps(got, ensure_ascii=False), json.dumps(got, sort_keys=True), json.dumps(got, ensure_ascii=False, indent=1)])
    for _ in c.many(300):
        s = c.reply()
        case("loads", s, gives=loads(s))
    for s in ("", " ", "null", " [1 , 2] ", "[1,]", "{\"a\":1,}", "01", "-0", "-0.0", "1E400", "-", "+1", ".5", "1.", "\"\t\"", "\"\\u00e9\\ud83d\\ude00\"", "\"\\ud83d\"",
              "\"\\x\"", "\"\\u12G4\"", "{\"a\":1,\"b\":2,\"a\":3}", "nul", "Infinity", "-Infinity", "\xa01", "\ufeff1", "1 2", "[]", "{}", "[ ]", "{ }", "{1:2}", "\"a", "[1 2]", "１"):
        case("loads", s, gives=loads(s))
    for _ in c.many(150):   # text
        s = "".join(r.choice(SPACES + WORDS) for _ in range(r.randint(0, 12)))
        i, j = r.randint(0, 8), r.randint(0, 12)
        case("text", s, i, j, gives=[s.splitlines(), len(s), s.strip(), s.lstrip(), s.rstrip(), s[i:j], s[-i-1:], re.sub(r"\W", "", s), re.sub(r"\s+", "", s), s.split()])
    for _ in c.many(200):
        v = r.choice((r.randint(-40, 40)/8, r.randint(-400, 400)/20, c.number()))
        n = r.randint(0, 3)
        if v == v and abs(v) < 1e15:
            v = float(v)
            case("number", repr(v), n, gives=[repr(v), f"{v:.{n}f}", repr(round(v, 6)), str(round(v))])

    for _ in c.many(120):   # core.py
        a = c.lines(40)
        b = c.near_lines(a) if r.random() < 0.85 else c.lines(40)
        a, b = "\n".join(a), "\n".join(b)
        case("view_delta", a, b, gives=core.view_delta(a, b))
    for _ in c.many(600):
        s = c.markup() if r.random() < 0.15 else c.reply()
        if r.random() < 0.05:
            s = s[:r.randint(0, len(s))]
        got = core.parse_json(s)
        case("reply", s, gives=[None if got is None else json.dumps(got), core.own_words(s), bool(core.valid_slow(got))])
    for _ in c.many(200):
        o = {"act": r.choice(([c.action() for _ in range(r.randint(0, 4))], c.action(), None, [1, c.action()]))}
        s, steps = json.dumps(o), core.steps_of(o["act"])
        gives = [json.dumps(steps), [core.subject(a) for a in steps or ()]]   # before fold_check() changes the same list
        core.fold_check(o)
        case("steps", s, gives=[*gives, json.dumps(o)])
    for _ in c.many(200):
        a = c.text(3)
        b = c.near(a) if r.random() < 0.6 else c.text(3)
        case("alike", a, b, gives=bool(core.alike(a, b)))
    for _ in c.many(40):
        a = [c.text(r.choice((3, 300))) for _ in range(r.randint(0, 30))]
        case("past", a, gives=core.past_text(a))
        a = [r.choice(("打字", "点击“确定”", "滚动", c.text(2))) for _ in range(r.randint(0, 40))]
        case("touches", a, gives=core.touch_summary(a))
    return out


def main():
    seed, times = (int(x) for x in (sys.argv[1:3] + ["1", "1"][len(sys.argv[1:3]):]))
    folder = Path(sys.argv[3]) if len(sys.argv) > 3 else OUT
    folder.mkdir(parents=True, exist_ok=True)
    for name, cases in record(seed, times).items():
        # ASCII, so that halves of a surrogate pair survive
        (folder/f"{name}.jsonl").write_text("".join(json.dumps(c)+"\n" for c in cases), "ascii", newline="\n")
        print(name, len(cases))


if __name__ == "__main__":
    main()
