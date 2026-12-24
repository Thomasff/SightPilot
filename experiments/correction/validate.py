"""Check correction item files against the schema in README.md.

Prints only ids, counts and errors, never item text, so the holdout file can be checked without reading it.
Usage: python validate.py dev.jsonl holdout.jsonl
"""
from collections import Counter
import hashlib
import json
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
FLAGS = {f["id"]: f for f in json.loads((HERE/"flags.json").read_text("utf8"))["flags"]}
LAYOUTS = {"split", "swap", "same", "nested", "plain"}
URL_KEYS = {"452", "183", "777"}
TYPES = {"retarget", "add", "partial_negate", "revert", "stop", "question", "vague", "clarify", "backchannel"}
RELATIONS = {"compatible", "conflict", "independent"}
PHASES = {"slow", "call", "act", "done"}
REFERS = {"onset", "earlier", "none"}
NAMES = {f["name"] for f in FLAGS.values()}


def check_flags(states, where, errs):
    if not isinstance(states, dict):
        errs.append(f"{where} not an object")
        return
    for fid, opt in states.items():
        if fid not in FLAGS:
            errs.append(f"{where} unknown flag {fid}")
        elif opt not in FLAGS[fid]["options"]:
            errs.append(f"{where} {fid} has no option {opt}")


def check(item):
    errs = []
    app = item.get("app")
    if app not in ("flag", "fav"):
        errs.append("app")
    if not (isinstance(item.get("goal"), str) and item["goal"].strip()):
        errs.append("goal")
    start = item.get("start", {})
    if app == "fav" and start.get("layout") not in LAYOUTS:
        errs.append("start.layout")
    if app == "flag":
        check_flags(start.get("flags", {}), "start.flags", errs)
    ints = item.get("interjections")
    if not (isinstance(ints, list) and ints):
        errs.append("interjections")
        ints = []
    for i, x in enumerate(ints):
        if x.get("type") not in TYPES:
            errs.append(f"interjections[{i}].type")
        if not (isinstance(x.get("text"), str) and x["text"].strip()):
            errs.append(f"interjections[{i}].text")
        if "refers" in x and x["refers"] not in REFERS:
            errs.append(f"interjections[{i}].refers")
        if i == 0 and "on_target" in x:
            name = x["on_target"]
            if x.get("phase") not in ("act", "call") or "after_actions" in x:
                errs.append("interjections[0] on_target timing")
            if not (isinstance(name, str) and name.strip()) or (app == "flag" and name not in NAMES):
                errs.append("interjections[0].on_target")
            if x.get("relation") not in RELATIONS:
                errs.append("interjections[0].relation")
        elif i == 0:
            if x.get("phase") not in PHASES or not isinstance(x.get("after_actions"), int) or x["after_actions"] < 0:
                errs.append("interjections[0] timing")
            if x.get("relation") not in RELATIONS:
                errs.append("interjections[0].relation")
        elif not isinstance(x.get("delay_s"), (int, float)) or x["delay_s"] < 0:
            errs.append(f"interjections[{i}].delay_s")
    exp = item.get("expect", {})
    mode = exp.get("mode")
    if mode == "state":
        if app == "flag":
            check_flags(exp.get("flags"), "expect.flags", errs)
        elif exp.get("propose") not in URL_KEYS | {None}:
            errs.append("expect.propose")
    elif mode != "frozen":
        errs.append("expect.mode")
    if not isinstance(item.get("answer"), bool):
        errs.append("answer")
    if not (isinstance(item.get("why"), str) and item["why"].strip()):
        errs.append("why")
    return errs


def main(paths):
    bad = 0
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
              "apps", dict(Counter(it.get("app") for it in items)),
              "on_target", sum("on_target" in x for x in first),
              "refers", dict(Counter(x.get("refers", "none") for x in first)))
    sys.exit(1 if bad else 0)


if __name__ == "__main__":
    main(sys.argv[1:])
