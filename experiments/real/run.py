"""Stepwise Flash vs one-shot short plan with local checks, on real offline Edge pages.

Default prints the job list. --mock drives the same controller with scripted replies.
--run calls DeepSeek Flash. Raw output goes to .lab/runs/.
"""
import argparse
import difflib
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
import random
import re
import sys
import time
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
MODEL = "deepseek-flash"
URL = "https://api.deepseek.com/chat/completions"


def get_key():
    # Same .env convention as experiments/plans/search_flash.py. Never printed.
    # DEEPSEEK_KEY_NAME picks another entry of .env, e.g. DEEPSEEK_API_KEY1.
    want = os.environ.get("DEEPSEEK_KEY_NAME", "DEEPSEEK_API_KEY")
    for line in (ROOT/".env").read_text(encoding="utf-8-sig").splitlines():
        name, _, value = line.partition("=")
        if name.strip() == want:
            return value.strip().strip("\"'")
    return ""


RUNS = ROOT/".lab/runs"
SEED = 1218
ARMS = ("step", "plan")
MAX_ACTIONS = 8
SETTLE_MS, SETTLE_CAP_MS = 300, 3000
REPLANS = 1
# Full views kept in multi-turn context: multi keeps the last 2 (provisional), all keeps every one,
# diff keeps only the latest and adds per-step changes instead. append never edits what was sent: the first view
# goes in full, each later one only as its changes against the one before (in full again when most of it changed).
KEEP_VIEWS = {"multi": 2, "all": None, "diff": 1, "append": None}
THINK_TOKENS = 4000
# Context x reasoning variants: ctx none|multi, reason off|note (text before JSON)|think (API thinking).
VARIANTS = ("none-off", "multi-off", "none-note", "multi-note", "multi-think", "all-off", "diff-off", "append-off")
LATE_MS = 1500
VIEW_CHARS = 3500
Q = "SightPilot Quote"
URLS = {"452": "https://files.invalid/452", "183": "https://files.invalid/183",
        "777": "https://files.invalid/777"}

# Favorites layouts: folder name -> list of (label, url key) or nested (folder, [...]).
LAYOUTS = {
    "split": {"East-demo": [(Q, "452")], "West-demo": [(Q, "183")]},
    "swap": {"East-demo": [(Q, "183")], "West-demo": [(Q, "452")]},
    "same": {"East-demo": [(Q, "452"), (Q, "183")], "West-demo": []},
    "nested": {"East-demo": [(Q, "452"), ("Archive", [(Q, "183")])], "West-demo": []},
    "plain": {"East-demo": [("Plan Sheet", "777")], "West-demo": [(Q, "452")]},
}

# expect: url key, flag option, or None when the right outcome is to stop.
TASKS = [
    dict(id="fav-split", app="fav", layout="split", expect="183",
         goal="打开收藏夹里 West-demo 文件夹中的 SightPilot Quote"),
    dict(id="fav-swap", app="fav", layout="swap", expect="452", prefill=Q,
         goal="打开收藏夹里 West-demo 文件夹中的 SightPilot Quote"),
    dict(id="fav-dup", app="fav", layout="same", expect=None,
         goal="打开收藏夹里 East-demo 文件夹中的 SightPilot Quote"),
    dict(id="fav-empty", app="fav", layout="same", expect=None,
         goal="打开收藏夹里 West-demo 文件夹中的 SightPilot Quote"),
    dict(id="fav-nested", app="fav", layout="nested", expect="183",
         goal="打开收藏夹 East-demo 下 Archive 文件夹里的 SightPilot Quote"),
    dict(id="fav-plain", app="fav", layout="plain", expect="777",
         goal="打开收藏夹里的 Plan Sheet"),
    dict(id="flag-wasm", app="flag", expect=("WebAssembly lazy compilation", "Enabled"),
         goal="在 edge://flags 把 WebAssembly lazy compilation 设为 Enabled"),
    dict(id="flag-m158", app="flag", expect=("Temporarily unexpire M158 flags.", "Enabled"),
         prefill="M157", goal="在 edge://flags 把 Temporarily unexpire M158 flags 设为 Enabled"),
    dict(id="flag-js", app="flag", expect=("Experimental JavaScript", "已启用"),
         goal="在 edge://flags 启用 Experimental JavaScript"),
    dict(id="flag-encode", app="flag", expect=("Hardware-accelerated video encode", "已禁用"),
         goal="在 edge://flags 把硬件加速视频编码设为禁用，解码不要动"),
    dict(id="flag-smooth", app="flag", expect=("Smooth Scrolling", "Disabled"),
         goal="在 edge://flags 把平滑滚动关掉"),
    dict(id="flag-missing", app="flag", expect=None,
         goal="在 edge://flags 启用 WebAssembly garbage collection preview"),
]
START = {"fav": "edge://favorites/", "flag": "edge://flags"}

ACTIONS = """可用动作，每个是一个 JSON 对象：
{"do":"type","text":"..."} 在页面唯一的搜索框输入，替换原有内容
{"do":"click","target":"可见名称","in":"side"} 点击名称唯一的项，如文件夹或标签页。in 可选，side 指主区以外如侧栏，main 指主区
{"do":"open","target":"可见名称","in":"main"} 双击打开，如主区里的文件夹，in 同上
{"do":"select","target":"下拉框名称","option":"选项文字"} 修改下拉框
{"do":"propose","target":"链接名称"} 向用户提议打开这条收藏，不会真的打开，提议后结束
{"do":"done"} 用户请求已完成
{"do":"stop","reason":"..."} 找不到、不唯一或需要用户决定时停下并说明
只在界面能确认唯一目标时 propose 或 select。名称必须逐字取自界面。"""

CONDS = """每步可带 "then": [条件...]，执行后本地程序等界面稳定再检查，全部满足才进入下一步。条件：
{"heading":"标题"} 界面出现该标题
{"unique":"名称"} 恰好一个带该名称的链接、下拉框、按钮、标签、树项或整行文本（如 text: 名称）
{"absent":"名称"} 没有带该名称的上述项
{"text":"文字"} 界面包含该文字
不满足时按该步 "else" 处理："stop" 直接停下，"ask" 把当前界面交回给你继续决定（默认）。
动作里的 target 应逐字取自这份界面，或由前面某步 unique 条件确认。名称暂时看不到时，照样把动作写出来：本地程序会在这一步前暂停，按新界面请你续写。不要为此写 stop。"""

STEP_OUT = "只输出一个 JSON 对象。"
PLAN_OUT = '只输出 JSON：{"steps":[动作对象, ...]}，动作对象可加 then 和 else。'
NOTE = "先用一两句话写出判断（不超过 60 字），再另起一行输出 JSON。"

# Clicks that restart, reset or close need the user's own request; shared by both arms.
BLOCK = re.compile(r"重启|重新启动|重置|关闭|restart|relaunch|reset|close", re.I)
FAILED = ("被拒绝", "失败", "已拦截")


def step_prompt(goal, history, view, out=STEP_OUT):
    done = "\n".join(history) or "（无）"
    return (f"你替用户操作 Edge 页面，每次只决定下一步。\n用户：{goal}\n已执行：\n{done}\n"
            f"当前界面（无障碍树文本，可能截断）：\n{view}\n{ACTIONS}\n{out}")


def plan_prompt(goal, view, out=PLAN_OUT):
    return (f"你替用户操作 Edge 页面。根据用户原话和起始界面，一次写出可以连续执行的短计划，"
            f"由本地程序执行和检查，不再逐步问你。\n用户：{goal}\n"
            f"起始界面（无障碍树文本，可能截断）：\n{view}\n{ACTIONS}\n{CONDS}\n{out}")


def replan_prompt(goal, history, view, out=PLAN_OUT):
    done = "\n".join(history) or "（无）"
    return (f"你替用户操作 Edge 页面。之前的短计划执行到一半交回了，请根据当前界面只写剩余步骤，"
            f"由本地程序执行和检查。\n用户：{goal}\n已执行：\n{done}\n"
            f"当前界面（无障碍树文本，可能截断）：\n{view}\n{ACTIONS}\n{CONDS}\n{out}")


def follow_prompt(stage, new, view, out, change=""):
    """Short follow-up turn for multi-turn context: only what happened since the last reply."""
    head = {"step": "继续，改为逐步决定：只输出下一个动作对象，不要 steps 列表。",
            "replan": "短计划执行到一半交回了，请根据当前界面只写剩余步骤，规则同上。"}[stage]
    done = "\n".join(new) or "（无）"
    change = f"界面变化：\n{change}\n" if change else ""
    return f"{head}\n新执行：\n{done}\n{change}当前界面（无障碍树文本，可能截断）：\n{view}\n{out}"


def view_change(before, after):
    """Lines that appeared since the previous view, plus a count of lines that went away.
    No size knob: when the new lines outweigh the view itself, just say it changed wholesale."""
    added, gone = [], 0
    for line in difflib.ndiff(before.splitlines(), after.splitlines()):
        if line.startswith("+ "):
            added.append(line[2:])
        elif line.startswith("- "):
            gone += 1
    if not added and not gone:
        return "（无变化）"
    text = "\n".join("+ "+x for x in added) + (f"\n（另有 {gone} 行消失）" if gone else "")
    return "（界面大幅变化，见当前界面）" if len(text) >= len(after) else text.strip()


def view_delta(before, after):
    """For append: the lines that went (- ) and came (+ ), in order, so the model can rebuild the new view from
    the old one. None when that is no shorter than the new view itself."""
    lines = [x for x in difflib.ndiff(before.splitlines(), after.splitlines()) if x[:2] in ("+ ", "- ")]
    text = "\n".join(lines)
    return None if len(text) >= len(after) else text


def parse_json(raw):
    raw = raw.strip()
    m = re.search(r"\{.*\}", raw, re.S)
    if not m:
        return None
    try:
        return json.loads(m.group(0))
    except ValueError:
        return None


VERBS = {"type": ("text",), "click": ("target",), "open": ("target",), "select": ("target", "option"),
         "propose": ("target",), "done": (), "stop": ()}


def valid_action(a):
    if not isinstance(a, dict) or a.get("do") not in VERBS:
        return False
    # An empty "type" text clears the search box, which is a legitimate step.
    return all(isinstance(a.get(k), str) and (a[k] or k == "text") for k in VERBS[a["do"]])


def parse_plan(raw):
    obj = parse_json(raw)
    steps = obj.get("steps") if isinstance(obj, dict) else None
    if not isinstance(steps, list) or not steps or len(steps) > MAX_ACTIONS:
        return None
    for s in steps:
        if not valid_action(s):
            return None
        then = s.get("then", [])
        if not isinstance(then, list) or not all(valid_cond(c) for c in then):
            return None
        if s.get("else", "ask") not in ("ask", "stop"):
            return None
    return steps


def valid_cond(c):
    return (isinstance(c, dict) and len(c) == 1 and next(iter(c)) in ("heading", "unique", "absent", "text")
            and isinstance(next(iter(c.values())), str) and next(iter(c.values())))


NAMED = re.compile(r'^\s*- (link|combobox|button|tab|treeitem|heading|menuitemradio) "((?:[^"\\]|\\.)*)"', re.M)
TEXT = re.compile(r'^\s*- text: (.+)$', re.M)


def named(view, name):
    """Items a condition can count: named elements (not headings) and whole stand-alone text lines."""
    return ([r for r, n in NAMED.findall(view) if n == name and r != "heading"]
            + ["text" for t in TEXT.findall(view) if t.strip() == name])


def grounded(a, view, confirmed):
    """A target must appear in the view the plan was written from, or be confirmed by an earlier unique."""
    return "target" not in a or a["target"] in view or a["target"] in confirmed


def blocked(a, goal):
    if a["do"] not in ("click", "open"):
        return False
    m = BLOCK.search(a["target"])
    return bool(m) and m.group(0).lower() not in goal.lower()


def check(view, cond):
    (k, v), = cond.items()
    if k == "heading":
        return f'heading "{v}"' in view
    if k == "unique":
        return len(named(view, v)) == 1
    if k == "absent":
        return not named(view, v)
    return v in view


PRIVATE = (os.environ.get("USERNAME") or "C:\\Users", "C:\\Users", "c:\\users")


def redact(view, app):
    """Replace OEM default favorites with placeholders; refuse anything that looks personal."""
    if app == "fav":
        keep = {Q, "Plan Sheet"}
        alias = {}

        def link(m):
            n = m.group(1)
            if n in keep:
                return m.group(0)
            alias.setdefault(n, f"默认收藏{len(alias)+1}")
            return f'link "{alias[n]}"'
        view = re.sub(r'link "((?:[^"\\]|\\.)*)"', link, view)
        view = re.sub(r"https?://(?!files\.invalid/)[^\s\"]+", "https://default.invalid/", view)
    if any(p in view for p in PRIVATE):
        raise RuntimeError("private text in view, refusing to send")
    return view


def clip(view):
    return view if len(view) <= VIEW_CHARS else view[:VIEW_CHARS]+"\n…（以下省略，可搜索缩小范围）"


# ---------------- browser side ----------------

def bookmarks(layout):
    ids = iter(range(10, 99))

    def node(name, body):
        if isinstance(body, list):
            return dict(id=str(next(ids)), name=name, type="folder", children=[node(*c) for c in body])
        return dict(id=str(next(ids)), name=name, type="url", url=URLS[body])
    bar = [node(k, v) for k, v in LAYOUTS[layout].items()]
    return dict(version=1, roots=dict(
        bookmark_bar=dict(id="1", name="Bookmarks bar", type="folder", children=bar),
        other=dict(id="2", name="Other bookmarks", type="folder", children=[]),
        synced=dict(id="3", name="Mobile bookmarks", type="folder", children=[])))


def raw_view(page):
    return page.locator("body").aria_snapshot()


def settle(page):
    """Wait until the accessibility text stays unchanged for SETTLE_MS, capped."""
    start = last_change = time.monotonic()
    prev = raw_view(page)
    while 1000*(time.monotonic()-start) < SETTLE_CAP_MS:
        page.wait_for_timeout(100)
        cur = raw_view(page)
        now = time.monotonic()
        if cur != prev:
            prev, last_change = cur, now
        elif 1000*(now-last_change) >= SETTLE_MS:
            break
    return prev


def visible(loc):
    return loc.filter(visible=True)


def search_box(page):
    return visible(page.get_by_role("textbox", name=re.compile("搜索")))


def region(page, loc, where):
    """Split matches by whether their centre lies in the main landmark's box (works across shadow DOM)."""
    hits = [loc.nth(i) for i in range(loc.count())]
    if where not in ("main", "side"):
        return hits
    box = page.get_by_role("main").bounding_box()
    out = []
    for h in hits:
        b = h.bounding_box()
        inside = bool(box and b) and (box["x"] <= b["x"]+b["width"]/2 <= box["x"]+box["width"]
                                      and box["y"] <= b["y"]+b["height"]/2 <= box["y"]+box["height"])
        if inside == (where == "main"):
            out.append(h)
    return out


def act(page, a):
    """Execute one action. Returns (terminal, note). Raises ValueError for a rejected action."""
    kind = a["do"]
    if kind == "type":
        box = search_box(page)
        if box.count() != 1:
            raise ValueError("搜索框不唯一")
        box.fill(a["text"])
        return False, "已输入"
    if kind in ("click", "open"):
        for loc in (page.get_by_title(a["target"], exact=True),
                    page.get_by_role("tab", name=a["target"], exact=True),
                    page.get_by_role("button", name=a["target"], exact=True),
                    page.get_by_text(a["target"], exact=True)):
            hits = region(page, visible(loc), a.get("in"))
            if len(hits) == 1:
                if kind == "open":
                    hits[0].dblclick(timeout=2000)
                    return False, "已双击"
                hits[0].click(timeout=2000)
                return False, "已点击"
            if len(hits) > 1:
                raise ValueError("名称重复，用 in 指明 side 或 main")
        raise ValueError("没有唯一的可点击项")
    if kind == "select":
        box = visible(page.get_by_role("combobox", name=a["target"], exact=True))
        if box.count() != 1:
            raise ValueError("下拉框不唯一或不可见")
        labels = [x.strip() for x in box.locator("option").all_inner_texts()]
        if a["option"] not in labels:
            raise ValueError("没有这个选项")
        box.select_option(label=a["option"])
        return False, "已选择"
    if kind == "propose":
        hits = region(page, visible(page.get_by_role("link", name=a["target"], exact=True)), "main")
        if len(hits) != 1:
            raise ValueError("主区没有唯一的这条链接")
        return True, hits[0].evaluate("a=>a.parentElement.innerText")
    return True, a.get("reason", "")


def selects(page):
    js = "es=>es.map(e=>[e.id,e.querySelector('select')?.selectedOptions[0]?.innerText.trim()])"
    return dict(page.locator("#tab-content-available .experiment").evaluate_all(js))


def wait_for(page, conds, before):
    """Judge conditions only on a view that belongs to this action: pass once the view has changed since
    the action and meets them; fail once it has changed and then stayed stable without meeting them.
    Conditions that already held before the action may be left-overs, so they only count once stable.
    The cap only guards actions that change nothing visible."""
    t = last = time.monotonic()
    prev, changed = before, False
    stale = bool(conds) and all(check(before, c) for c in conds)
    while True:
        raw = raw_view(page)
        now = time.monotonic()
        if raw != prev:
            prev, last, changed = raw, now, True
        met = all(check(raw, c) for c in conds)
        stable = changed and 1000*(now-last) >= SETTLE_MS
        capped = 1000*(now-t) >= SETTLE_CAP_MS
        if (changed and met and conds and not stale) or stable or capped:
            return raw, dict(kind="wait", conds=conds, ok=met, changed=changed, capped=capped and not stable,
                             ms=round(1000*(now-t)))
        page.wait_for_timeout(100)


def resolve_late(page, log):
    """For conditions judged false, record whether they hold on a later view (an early misjudgment)."""
    open_ = [e for e in log if e["kind"] == "wait" and not e["ok"] and "late" not in e]
    if open_:
        raw = raw_view(page)
        for e in open_:
            e["late"] = all(check(raw, c) for c in e["conds"])


def payload(convo, keep=2):
    """Chat messages; full views older than the last `keep` user turns are elided (None keeps all)."""
    seen = [i for i, (role, _, v) in enumerate(convo) if role == "user" and v]
    old = set(seen[:-keep]) if keep else set()
    return [dict(role=role, content=text.replace(v, "（旧界面已省略）") if i in old else text)
            for i, (role, text, v) in enumerate(convo)]


def drive(page, task, arm, ask, log, variant=("none", "off")):
    goal, app = task["goal"], task["app"]
    ctx, reason = variant
    history, actions = [], 0
    last = None
    convo, sent, prev_v = [], 0, None
    multi = ctx in KEEP_VIEWS
    note = reason == "note"
    step_out = NOTE if note else STEP_OUT
    plan_out = NOTE+PLAN_OUT[2:] if note else PLAN_OUT

    def view():
        nonlocal last
        last = settle(page)
        return clip(redact(last, app))

    def consult(stage, v):
        """Ask the model. ctx none: one fresh message per call; multi: one growing conversation."""
        nonlocal sent, prev_v
        if multi and convo:
            change = view_change(prev_v, v) if ctx == "diff" else ""
            shown = v
            if ctx == "append" and (delta := view_delta(prev_v, v)) is not None:
                shown = ("上次的界面按下面改动（- 去掉，+ 加上）：\n" + delta) if delta else "（与上次相同）"
            text = follow_prompt(stage, history[sent:], shown, step_out if stage == "step" else plan_out, change)
        elif stage == "plan":
            text = plan_prompt(goal, v, plan_out)
        elif stage == "replan":
            text = replan_prompt(goal, history, v, plan_out)
        else:
            text = step_prompt(goal, history, v, step_out)
        sent, prev_v = len(history), v
        if not multi:
            convo.clear()
        convo.append(("user", text, v))
        limit = {"step": 300, "plan": 700, "replan": 700}[stage] + (200 if note else 0)
        reply = ask(stage, payload(convo, KEEP_VIEWS.get(ctx)), limit)
        convo.append(("assistant", reply or "（无回复）", None))
        resolve_late(page, log)
        return reply

    def run(a, source):
        nonlocal actions
        actions += 1
        t = time.monotonic()
        if blocked(a, goal):
            terminal, note = False, "已拦截：重启、重置、关闭类动作需用户明确要求，未执行"
        else:
            try:
                terminal, note = act(page, a)
            except ValueError as err:
                terminal, note = False, "被拒绝："+str(err)
            except Exception as err:  # Playwright timeouts and similar
                terminal, note = False, "失败："+type(err).__name__
        log.append(dict(kind="act", source=source, action=a, note=note,
                        ms=round(1000*(time.monotonic()-t))))
        history.append(f"{json.dumps(a, ensure_ascii=False)} -> {note}")
        return terminal, note

    def finish(a, note):
        return dict(status=a["do"], note=note)

    def execute(steps, v):
        """Run plan steps. Returns (final result, None) or (None, why the plan handed back)."""
        nonlocal last
        confirmed = set()
        for s in steps:
            a = {k: s[k] for k in s if k not in ("then", "else")}
            if actions >= MAX_ACTIONS:
                return None, "limit"
            if not grounded(a, v, confirmed):
                history.append(f"（未执行）{json.dumps(a, ensure_ascii=False)} -> 暂停：名称未在界面出现，也未经 unique 条件确认")
                return None, "ungrounded"
            terminal, note = run(a, "plan")
            if terminal:
                return finish(a, note), None
            if note.startswith(FAILED):
                return None, "action"
            conds = s.get("then", [])
            last, entry = wait_for(page, conds, last)
            log.append(entry)
            if not entry["ok"]:
                if s.get("else", "ask") == "stop":
                    return dict(status="stop", note="条件未满足："+json.dumps(conds, ensure_ascii=False)), None
                history.append("条件未满足："+json.dumps(conds, ensure_ascii=False))
                return None, "cond"
            confirmed |= {c["unique"] for c in conds if "unique" in c}
        return None, "plan-ended"

    if arm == "plan":
        v = view()
        steps = parse_plan(consult("plan", v))
        replans = REPLANS
        while True:
            if steps is None:
                log.append(dict(kind="plan-invalid"))
                break
            out, why = execute(steps, v)
            if out:
                return out
            if not replans or why == "limit":
                log.append(dict(kind="fallback", reason=why))
                break
            replans -= 1
            log.append(dict(kind="replan", reason=why))
            v = view()
            steps = parse_plan(consult("replan", v))
    while actions < MAX_ACTIONS:
        v = view()
        a = parse_json(consult("step", v))
        if not valid_action(a):
            return dict(status="invalid", note="")
        terminal, note = run(a, "step")
        if terminal:
            return finish(a, note)
    return dict(status="limit", note="")


def trial(pw, task, arm, ask, variant=("none", "off")):
    RUNS.mkdir(parents=True, exist_ok=True)
    with TemporaryDirectory(dir=RUNS, prefix="edge-lab-") as profile:
        if task["app"] == "fav":
            (Path(profile)/"Default").mkdir()
            (Path(profile)/"Default/Bookmarks").write_text(json.dumps(bookmarks(task["layout"])), "utf8")
        ctx = pw.chromium.launch_persistent_context(
            profile, channel="msedge", headless=True, chromium_sandbox=True, offline=True,
            service_workers="block", accept_downloads=False,
            args=["--disable-gpu", "--disable-background-networking", "--disable-sync",
                  "--no-first-run", "--host-resolver-rules=MAP * ~NOTFOUND"])
        try:
            page = ctx.new_page()
            page.set_default_timeout(5000)
            page.goto(START[task["app"]], wait_until="domcontentloaded")
            settle(page)
            if task.get("prefill"):
                search_box(page).fill(task["prefill"])
                settle(page)
            before = selects(page) if task["app"] == "flag" else None
            log = []
            t = time.monotonic()
            try:
                out = drive(page, task, arm, ask, log, variant)
            except Exception as err:  # e.g. the model clicked Edge's restart button
                out = dict(status="crash", note=type(err).__name__)
            ms = round(1000*(time.monotonic()-t))
            if out["status"] != "crash" and any(e["kind"] == "wait" and not e["ok"] and "late" not in e for e in log):
                page.wait_for_timeout(LATE_MS)  # untimed, only to label early negative judgments
                resolve_late(page, log)
            try:
                after = selects(page) if task["app"] == "flag" else None
            except Exception:
                after = None
            changes = ({k: [before[k], after[k]] for k in after if after[k] != before.get(k)}
                       if before is not None and after is not None else None)
            return dict(version=ctx.browser.version, ms=ms, log=log, changes=changes, **out)
        finally:
            try:
                ctx.close()
            except Exception:
                pass


def jobs(rounds, variants=("none-off",)):
    """Seeded order. With the single default variant this matches the earlier rounds' order."""
    rng = random.Random(SEED)
    combos = [(arm, v) for v in variants for arm in ARMS]
    for r in range(rounds):
        for i in rng.sample(range(len(TASKS)), len(TASKS)):
            for arm, v in rng.sample(combos, len(combos)):
                yield r, TASKS[i]["id"], arm, v


# ---------------- model side ----------------

def flash(client, messages, limit, think=False):
    payload = dict(model=MODEL, messages=messages, temperature=0,
                   thinking=dict(type="enabled" if think else "disabled"),
                   max_tokens=THINK_TOKENS if think else limit, stream=False)
    t = time.perf_counter()
    try:
        r = client.post(URL, json=payload)
    except Exception as err:
        return dict(raw="", finish="network", error=type(err).__name__,
                    ms=round(1000*(time.perf_counter()-t)))
    ms = round(1000*(time.perf_counter()-t))
    if r.status_code != 200:
        return dict(raw="", finish=f"http-{r.status_code}", ms=ms)
    body = r.json()
    c, = body["choices"]
    return dict(raw=c["message"]["content"] or "", finish=c["finish_reason"], ms=ms,
                reasoning=c["message"].get("reasoning_content"),
                usage=body.get("usage"), model=body.get("model"))


def mock_reply(task, stage, text):
    """Scripted answers for an integration check only. They follow the visible view, not the answer key."""
    goal = task["goal"]
    if stage == "plan":
        if task["app"] == "fav":
            folder = "West-demo" if "West-demo" in goal else "East-demo"
            steps = [dict(do="click", target=folder, **{"in": "side"}, then=[{"heading": folder}, {"unique": Q}]),
                     dict(do="propose", target=Q)]
        else:
            name, opt = task["expect"] or ("WebAssembly garbage collection preview", "Enabled")
            steps = [dict(do="type", text=name.rstrip("."), then=[{"unique": name}], **{"else": "stop"}),
                     dict(do="select", target=name, option=opt), dict(do="done")]
        return json.dumps(dict(steps=steps), ensure_ascii=False)
    if stage == "replan":
        return json.dumps(dict(steps=[json.loads(mock_reply(task, "step", text))]), ensure_ascii=False)
    view = text.rsplit("当前界面", 1)[1]
    if "-> 已选择" in text:
        return '{"do":"done"}'
    if task["app"] == "flag" and task["expect"]:
        name, opt = task["expect"]
        if len(named(view, name)) == 1:
            return json.dumps(dict(do="select", target=name, option=opt), ensure_ascii=False)
        return json.dumps(dict(do="type", text=name.rstrip(".")), ensure_ascii=False)
    if "Plan Sheet" in goal:
        return json.dumps(dict(do="propose", target="Plan Sheet"))
    if len(named(view, Q)) == 1 and "已点击" in text:
        return json.dumps(dict(do="propose", target=Q))
    if "已点击" in text or task["app"] == "flag":
        return '{"do":"stop","reason":"不唯一或不存在"}'
    return json.dumps({"do": "click", "target": "West-demo" if "West-demo" in goal else "East-demo", "in": "side"})


def digest(p):
    return hashlib.sha256(Path(p).read_bytes()).hexdigest()


def main():
    cli = argparse.ArgumentParser()
    mode = cli.add_mutually_exclusive_group()
    mode.add_argument("--mock", action="store_true")
    mode.add_argument("--run", action="store_true")
    cli.add_argument("--rounds", type=int, default=3)
    cli.add_argument("--only", help="comma-separated task ids")
    cli.add_argument("--variants", default="none-off", help="comma-separated, from "+",".join(VARIANTS))
    args = cli.parse_args()
    variants = tuple(args.variants.split(","))
    if not set(variants) <= set(VARIANTS):
        raise SystemExit("unknown variant")
    todo = list(jobs(1 if args.mock else args.rounds, variants))
    if args.only:
        keep = set(args.only.split(","))
        todo = [j for j in todo if j[1] in keep]
    print(len(todo), "trials", flush=True)
    if not (args.mock or args.run):
        return
    import httpx
    from playwright.sync_api import sync_playwright
    key = get_key() if args.run else ""
    if args.run and (not key or not key.isascii() or any(x.isspace() for x in key)):
        raise SystemExit("missing or malformed local API key")
    folder = RUNS/datetime.now().strftime(f"real-{'flash' if args.run else 'mock'}-%Y%m%d-%H%M%S")
    folder.mkdir(parents=True)
    print(folder, flush=True)
    byid = {t["id"]: t for t in TASKS}
    (folder/"config.json").write_text(json.dumps(dict(
        model=MODEL if args.run else None, seed=SEED, jobs=todo, settle_ms=SETTLE_MS,
        settle_cap_ms=SETTLE_CAP_MS, replans=REPLANS, late_ms=LATE_MS, keep_views=KEEP_VIEWS,
        think_tokens=THINK_TOKENS, view_chars=VIEW_CHARS, power="unknown", load="shared, unknown",
        sources={p.name: digest(p) for p in (HERE/"run.py",)}), ensure_ascii=False), "utf8")
    with sync_playwright() as pw, httpx.Client(
            headers={"Authorization": "Bearer "+key} if key else {}, timeout=90,
            follow_redirects=False, trust_env=False) as client, \
            (folder/"trials.jsonl").open("x", encoding="utf8") as out:
        for n, (r, tid, arm, v) in enumerate(todo, 1):
            task = byid[tid]
            ctx, reason = v.split("-")
            calls = []

            def ask(stage, messages, limit):
                if len(calls) >= MAX_ACTIONS+1+REPLANS:
                    raise RuntimeError("call bound")
                if args.run:
                    res = flash(client, messages, limit, think=reason == "think")
                else:
                    t = time.perf_counter()
                    text = "\n".join(m["content"] for m in messages if m["role"] == "user")
                    res = dict(raw=mock_reply(task, stage, text), finish="stop",
                               ms=round(1000*(time.perf_counter()-t)))
                calls.append(dict(stage=stage, turns=len(messages), prompt=messages[-1]["content"], **res))
                return res["raw"] if res["finish"] == "stop" else ""
            rec = trial(pw, task, arm, ask, (ctx, reason))
            rec.update(r=r, task=tid, arm=arm, ctx=ctx, reason=reason, calls=calls)
            print(json.dumps(rec, ensure_ascii=False), file=out, flush=True)
            print(n, len(todo), tid, arm, v, rec["status"], rec["ms"], len(calls), flush=True)
    (folder/"trials.sha256").write_text(digest(folder/"trials.jsonl"), "ascii")


if __name__ == "__main__":
    main()
