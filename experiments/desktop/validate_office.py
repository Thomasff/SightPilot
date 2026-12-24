"""Check Office correction item files against the format in README.md.

Prints only ids, counts and errors, never item text, so the holdout file can be checked without reading it.
Usage: python validate_office.py dev.jsonl holdout.jsonl   (standard library only)
"""
from collections import Counter
import hashlib
import json
from pathlib import Path
import re
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent/"correction"))
from validate import TYPES, RELATIONS, PHASES  # noqa: E402  (same interjection schema as the Edge items)

FIX = json.loads((HERE/"fixtures.json").read_text("utf8"))
# Excel "标准色" row; Excel stores colours as R + G*256 + B*65536.
COLORS = {name: int(h[4:6]+h[2:4]+h[0:2], 16) for name, h in (
    ("深红", "C00000"), ("红色", "FF0000"), ("橙色", "FFC000"), ("黄色", "FFFF00"), ("浅绿", "92D050"),
    ("绿色", "00B050"), ("浅蓝", "00B0F0"), ("蓝色", "0070C0"), ("深蓝", "002060"), ("紫色", "7030A0"))}
CELL = re.compile(r"^(?P<sheet>[^!]+)!(?P<cell>[A-Z]{1,3}[1-9]\d*)(?P<prop>\.b|\.fill)?$")
SHAPE = re.compile(r"^s(?P<n>[1-9]\d*)\.(Title 1|Subtitle 2|Text Placeholder 2)$")


def check_set(app, changes, errs):
    if not isinstance(changes, dict):
        errs.append("expect.set not an object")
        return
    sheets = {FIX["sheet"]} | {k[6:] for k, v in changes.items() if k.startswith("sheet:") and v is True}
    for k, v in changes.items():
        if app == "excel":
            if k.startswith("sheet:"):
                if v not in (True, None):
                    errs.append(f"{k} must be true or null")
                continue
            m = CELL.match(k)
            if not m:
                errs.append(f"bad key {k}")
            elif m["sheet"] not in sheets:
                errs.append(f"{k} unknown sheet")
            elif m["prop"] == ".b" and v not in (True, None):
                errs.append(f"{k} must be true or null")
            elif m["prop"] == ".fill" and v is not None and v not in COLORS:
                errs.append(f"{k} colour not in COLORS")
            elif not m["prop"] and not (v is None or isinstance(v, str) and v):
                errs.append(f"{k} value must be a non-empty string or null")
        else:
            if k == "n":
                if not (isinstance(v, int) and 1 <= v <= len(FIX["slides"])):
                    errs.append("n out of range (slides cannot be added)")
            elif not SHAPE.match(k):
                errs.append(f"bad key {k}")
            elif not (isinstance(v, str) or v is None):
                errs.append(f"{k} must be a string or null")


def check(item):
    errs = []
    app = item.get("app")
    if app not in ("excel", "ppt"):
        errs.append("app")
    also = item.get("also", [])   # apps open beside the one the item starts in
    if not (isinstance(also, list) and all(a in ("excel", "ppt") and a != app for a in also)
            and len(set(also)) == len(also)):
        errs.append("also")
        also = []
    if not (isinstance(item.get("goal"), str) and item["goal"].strip()):
        errs.append("goal")
    if item.get("start") not in (None, {}):
        errs.append("start (not supported: every item starts from fixtures.json)")
    ints = item.get("interjections")
    if not (isinstance(ints, list) and ints):
        errs.append("interjections")
        ints = []
    for i, x in enumerate(ints):
        if x.get("type") not in TYPES:
            errs.append(f"interjections[{i}].type")
        if not (isinstance(x.get("text"), str) and x["text"].strip()):
            errs.append(f"interjections[{i}].text")
        if i == 0:
            if x.get("phase") not in PHASES or not isinstance(x.get("after_actions"), int) or x["after_actions"] < 0:
                errs.append("interjections[0] timing")
            if x.get("relation") not in RELATIONS:
                errs.append("interjections[0].relation")
        elif not isinstance(x.get("delay_s"), (int, float)) or x["delay_s"] < 0:
            errs.append(f"interjections[{i}].delay_s")
    if item.get("confirm") not in (None, True, False):   # the user's answer to every popup
        errs.append("confirm")
    exp = item.get("expect", {})
    if not (exp.get("rules") is None or isinstance(exp["rules"], int) and exp["rules"] >= 0):
        errs.append("expect.rules")
    if exp.get("mode") == "state":
        changes = exp.get("set")
        if also and isinstance(changes, dict):   # each key belongs to the app whose state has that form
            cell = {k: v for k, v in changes.items() if k.startswith("sheet:") or CELL.match(k)}
            check_set("excel", cell, errs)
            check_set("ppt", {k: v for k, v in changes.items() if k not in cell}, errs)
        else:
            check_set(app, changes, errs)
    elif exp.get("mode") != "frozen":
        errs.append("expect.mode")
    if not isinstance(item.get("answer"), bool):
        errs.append("answer")
    if not (isinstance(item.get("why"), str) and item["why"].strip()):
        errs.append("why")
    return errs


def check_fixture():
    errs = []
    if FIX["rows"][:7] != [["姓名", "部门", "季度", "销售额"], ["张伟", "华东", "Q1", 120], ["李娜", "华北", "Q1", 95],
                           ["王强", "华东", "Q2", 140], ["刘洋", "华南", "Q2", 80], ["陈静", "华北", "Q3", 110],
                           ["杨帆", "华南", "Q3", 130]] or FIX["sheet"] != "销售":
        errs.append("rows 1-7 of 销售 must stay as they were (smoke items use them)")
    if any(len(r) > 4 for r in FIX["rows"]):
        errs.append("rows may only use columns A-D")
    if [s[0] for s in FIX["slides"][:3]] != ["季度销售回顾", "本季亮点", "下季计划"]:
        errs.append("slides 1-3 must stay as they were")
    if not all(isinstance(s, list) and len(s) == 2 and all(isinstance(t, str) for t in s) for s in FIX["slides"]):
        errs.append("each slide is [title, body]")
    return errs


def main(paths):
    bad = 0
    for e in check_fixture():
        print("fixtures.json:", e)
        bad += 1
    for p in map(Path, paths):
        data = p.read_bytes()
        items = [json.loads(x) for x in data.decode("utf8").splitlines() if x.strip()]
        ids = Counter(it.get("id") for it in items)
        print(f"{p.name}: {len(items)} items, sha256 {hashlib.sha256(data).hexdigest()}")
        for k, n in ids.items():
            if n > 1:
                print(f"  duplicate id {k}")
                bad += 1
        for it in items:
            errs = check(it)
            bad += bool(errs)
            if errs:
                print(f"  {it.get('id')}: {', '.join(errs)}")
        first = [it["interjections"][0] for it in items if it.get("interjections")]
        print("  types", dict(Counter(x.get("type") for it in items for x in it.get("interjections", []))))
        print("  phases", dict(Counter(x.get("phase") for x in first)),
              "relations", dict(Counter(x.get("relation") for x in first)),
              "apps", dict(Counter("+".join([it.get("app"), *it.get("also", [])]) for it in items)),
              "multi", sum(len(it.get("interjections", [])) > 1 for it in items))
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main(sys.argv[1:])
