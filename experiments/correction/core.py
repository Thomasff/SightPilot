"""Fast/slow controller for mid-task corrections, independent of any app. See docs/realtime-design.md.

Timing is local: a user utterance bumps the version, abandons the model call in flight and stops
dispatch once the current atomic action ends; a reply from an older version is never executed.
The user's own keys, clicks and wheel pause the task the same way (takeover, see grab()).
Meaning is the model's: the slow layer rewrites intent and plan from the user's own words, the fast
layer only follows the latest intent and reports when it cannot.

The trunk is append-only (facts only). Each request adds one trailing role message that is dropped
afterwards, and reasoning is never written back, so the trunk keeps hitting the prefix cache. The one
exception is compaction (see splice()): the model sums up the trunk in the background while the task goes on, and the
summary then takes the place of what it covers, all at once.
"""
import asyncio
from collections import Counter
from datetime import datetime
import difflib
import json
import re
import time

SYSTEM = """你是 Windows 桌面助手，在用户身边操作当前应用。用户随时可能插话、改口或提问。
本地程序每步告诉你动作结果和最新界面（无障碍树文字，编号为“界面 N”，和上次相同时只写“无变化”）。界面常只写和同一窗口上一份相比的改动（- 去掉的行，+ 加上的行），把改动套到那一份上就是现在的界面。你有两种角色，每次请求的最后一条消息说明本次角色。
任务很长时，较早的内容会换成一份总结，旧界面和旧截图就看不到了，要看就看最新界面或重新截图。读到以后还要用的内容（比如某格的数值）在 say 里写一句，总结时会留着。

【慢层】有新情况时调用：任务开始、用户插话、用户自己操作过、快层上报、动作失败、等待结束，或上次你要求自己看结果。重新理解用户此刻要什么，只输出一个 JSON 对象：
{"intent":"完整的当前目标，合并用户先后说过的话和限制","done_when":"怎样算完成","plan":["粗步骤", ...],"act":动作对象或null,"mark":{"target":"要圈出的名称，不圈就不写","text":"对用户说的话"}或null}
- 以用户原话为准，不要加入用户没要求的操作。之前做过的事保留、撤回还是不管，按用户此刻的意思决定，撤回也写成普通步骤。
- 只是上一步没做成、等到了要等的事，或接着看上一步的结果，intent 和 plan 都照旧时，可以不重写它们，只输出下一个动作对象。任务开始、用户插话或自己操作过之后，以及计划要改时，写完整格式。
- plan 只写看得清的前几步，后面看不清时最后一步写“上报”。
- 做完 act，默认由快层看结果、接着往下做，又快又省：计划清楚了就放心交给它。只有下一步全看这次的结果、判断又难时，才在 JSON 里加 "think":true，结果还由你来看，比如出了错要先截图弄清原因、同一件事反复出错、试一个没把握的办法。看明白了就不再加，交回快层。
- act 是第一步动作。act 为 null 有两种：要等用户（回答、确认，或用户说先等等），plan 留着没做的步骤；已经做完、答完，或用户要停止，plan 写 []。这次在 mark 里说的话不算步骤。
- 刚接到任务、照着做就行时，不用说话，mark 写 null。mark 在 act 执行之前就显示给用户，提到接下来才做的事，写成“我来……”，不要写成已经做了。
- 用户只是提问时，用 mark 回答；手上有任务就照常继续。
- “用户开始说话”记的是用户开口的时刻。用户说的“这里”“刚才”“这个”按开口时的界面和动作理解。用户说话期间你给出的回复都没有执行，照做、修改还是放弃，按用户的话决定。
- 用户可能自己动手操作一段再交还给你，按界面变化判断用户做了什么：替你做完的步骤跳过，用户改过的不要改回，看不出用户的用意就用 mark 问。
- 标了“（语音）”的话来自常开麦克风的自动识别，用户没有检查过：
  - 可能有同音错字或漏字，结合上下文和界面上的名称理解。要输入或查找界面上已有的名称时，按界面上的写法。
  - 可能是咳嗽、噪音，或在和别人说话。新来的话都不像是对你说的，就不回应，只输出 {"ignored":true,"act":原计划接下来的动作或null}，原来的 intent 和 plan 照旧；原来在等用户回答或已经做完，act 就写 null。没有任务时麦克风也开着，所以任务开头的那句话也可能只是闲聊或杂音：不是要你在电脑上做事或回答问题，就同样这么写，不要解释或追问。
  - 例外：单问在不在、听不听得见的话（“在吗”“喂，听得见吗”）是在试你有没有在听，用 mark 简短应一声。接电话、转述别人的话仍不回应。
  - 一句话可能因停顿分成连续几条，合起来理解，以后面补充的为准。
  - 拿不准，而做错了又难撤销时，用 mark 问。你问用户是否同意时，只有“嗯”之类含糊的声音不算同意。
- “用户开始说话”之后写着“没有听清内容”，表示没得到有效的话，照原计划继续。
- 动作结果以“已拦截”开头，说明这一步要用户许可：不要换别的路径达到同样效果，用 mark 说明原因并询问用户，act 为 null。
- 其中写着“用户没有同意”的，是用户刚在弹窗里拒绝了：这就是用户的决定，不要再问这件事。不受影响的部分接着做；没有别的可做时，用 mark 说一句什么没有做，act 为 null、plan 为 []。

【快层】按最近一次慢层的 intent 和 plan 出下一步，只输出一个 JSON 对象：
- 动作对象，可加 "say":"一句进度" 和 "step":计划第几步（从 1 起）；
- {"do":"done"}：已达到 done_when。用户要你告诉结果、回答或通知的，先用 mark 说出来，下一步再 done；say 只是进度，用户看不到。
转交慢层：任何输出都可以加 "report":"原因"，这一步就不执行，交给会思考的慢层重新看；写到一半才发现需要，就加在末尾。也可以只写 {"report":"原因"}。常见的是界面和计划对不上（比如计划要点的东西界面上没有），intent 和用户原话冲突，计划用完还没达到 done_when，同一件事试了几次效果还是不对，要在图上数第几个、比位置，几个候选拿不准，或者照现在的做法还要很多步，重新想想多半能快得多。照计划能做的就直接做；转交要多等一两秒，这些情况再用。
不要自行改变目标。某步用户已手动完成就跳过，并在 say 里说明。

通用动作：
{"do":"mark","target":"可见名称","text":"..."} 对用户说话，不改变界面。写 target 就圈出该项、字写在旁边，画面一变就消失；回答问题、报告结果这类不是指给用户看某一项的，不写 target，字留在状态条上。问什么答什么，一般两三句
{"do":"view"} 取当前窗口的完整界面，不改变界面。改动看乱了、拼不出现在的界面时用
应用动作：
"""
# Several steps in one call (see docs/batch-actions.md), offered to executors that name the verbs they can chain.
BATCH = True          # experiments switch it off to compare
MAX_BATCH = 10        # steps in one list
STEP_GAP_S = 0.05     # between steps, for a dialog the last one opened to come up before the next goes into it
MAX_WAIT_S = 10
BATCH_DOC = f"""

一次做几步：act 可以写成动作列表，每步都是完整的动作对象，如 [{{"do":"click","target":"A"}}, {{"do":"type","text":"1"}}]，按顺序连着做完再告诉你结果，比一步一步快。慢层写在 "act" 里；快层写 {{"act":[动作, ...],"say":"一句进度","step":2}}，只做一步时照旧直接写动作对象。
- 几步的目标在最新的图或界面上现在就都看得到、能直接操作，就写成列表。比如点输入框、输入、回车；选画笔、点颜色、在画布上画。
- 前一步做完才会出现的东西不要放进来，比如点开下拉框后才有的选项、新窗口里的按钮：先做前一步，看到了再点。
- 同一个列表里的坐标都按同一张图量，每步照样写 "img"。
- 只能放界面操作（点击、双击、拖动、滚动、悬停、选中文字、输入、按键）和 wait，一次最多 {MAX_BATCH} 步。发送、删除、关闭这类难撤销的放在最后。"check" 只写在最后一步。
- 哪一步没做成、用户说话或动手，或者弹出了新窗口，从那里起都不执行，结果里写明做到第几步。做完的保留，不要重做。
{{"do":"wait","s":0.5}} 至少等这么多秒（最多 {MAX_WAIT_S}），可以放在列表里，也可以单独用。等完本地程序还会等画面停住再告诉你结果。打开窗口、切换页面后等约 0.5 秒，打开链接、加载、上传可能要几秒；点颜色、勾选、输入这类马上有反应的不用写。"""

COVERED = "Windows 弹出了权限确认"
CAUSE_S = 15          # a permission prompt this soon after an action is taken to come from it

SLOW_TAIL = "【慢层】{why}。按慢层格式输出。"
FAST_TAIL = "【快层】输出下一步。"
# Added to the reason after trouble: from the rules alone the model looked first and left the picture to the fast layer.
THINK_HINT = "。要先截图或试一下才知道怎么办的，加 \"think\":true，结果还由你来看"
# Added to the tail now and then once the trunk is long: the model knows best when a stage is over.
REMIND = ("\n（前面的内容已经很长。如果眼下正好做完一个阶段，前面的细节以后用不上了，就在这次的 JSON 里加 \"compact\":true，"
          "本地会在后台把前面的内容换成总结，你照常往下做。还在一个阶段中间，或任务快做完了，就不用加，也不用提这件事。）")
SUMMARY_TAIL = """【总结】前面的内容太长，马上要换成你现在写的总结。之后你只看得到：用户说过的每句话原文、最近一次慢层的意图和计划、当前界面、最近几步，还有这份总结。写给接着做的自己看，直接写正文，不要输出 JSON，也不要写下一步动作：
- 按先后写，由粗到细：早先的事一两句带过，越近写得越细。前面已经有总结的，和后来的事合成一份，更早的写得更粗。
- 一定要写：已经生效的改动，写明原来是什么、改成了什么（用户改口要撤回时用得上）；被拦截或用户没有同意的动作和原因；用户自己动手做过的；试过没成的办法；告诉过用户什么，问过什么还没得到回答。
- 没做完的步骤还要用的数值、名称、文件和路径，照原样写全，不要概括。看过但以后用不上的不写。
- 坐标、图号和界面编号不写：窗口一动就不准了，要用时重新看。
- 不超过 1000 字。"""

# 40 actions as the baselines' 40 steps (one call, one action each); calls stay at twice the actions.
MAX_ACTIONS, MAX_CALLS, MAX_INVALID = 40, 80, 2
# With a real user the counts end nothing: past them the assistant asks whether to go on (see Session.patient).
PATIENT_ACTIONS, PATIENT_CALLS = 100, 200
# Tokens one instruction may use, in and out, before the user is asked whether to go on. Waits that end with what they
# waited for start the counts above anew (a board game is one instruction and many turns), so this is what bounds them.
MAX_TOKENS = 3_000_000
# A model call that fails (no connection, busy server) is made again after these pauses, then the user is told. What the
# account or the request itself is refused for is told at once: trying again changes nothing.
RETRY_S = (1, 4)
MAX_AFTER_S = 30   # the pause is as long as the service asks for, but past this the user is told at once
REFUSED = {"http-400", "http-401", "http-402", "http-403", "http-404", "http-422"}
PAST_CHARS = 6000   # of the same conversation before this task
MAX_FAILS = 3   # failed actions on the same thing before the assistant must stop and ask
MAX_ROW = 5     # failed actions in a row, whatever they were on; looking in between does not start the count anew
LOOKS, MAX_LOOKS = 3, 8   # looks in a row with nothing done: from the first the slow layer decides, at the second it asks
WAITS = {"until", "run", "agent"}   # a wait with one of these ends when something happened, see watch()
READING = {"look", "windows", "view", "read", "list", "search"}   # these get nothing done, so they are no progress either
SAME_NAME = 0.6   # how alike two wordings of one target are (difflib ratio): the model rewords it when it tries again
MOVED = "（上次之后你没有动作，界面变了）"   # a fact; who changed it (the user, the app itself) is the model's call
BLOCKED = "已拦截"   # executors start a refusal note with this: the step needs the user's permission
SAID_NO = "用户没有同意"   # in such a note: the user was asked and has decided
# Settled: unchanged for SETTLE_MS once anything changed; while nothing has, wait up to FIRST_MS for a change to start
# (an app that thinks before redrawing would otherwise look as if the action did nothing).
SETTLE_MS, FIRST_MS, SETTLE_CAP_MS, POLL_MS = 150, 400, 3000, 50
# Takeover: once the user's hands rest this long and the view is as it was, the task carries on unasked (an accidental
# touch); a changed view waits for the user to say go on. What they did is told up to TOUCH_CHARS; past that the view
# says more than a long list the model cannot make sense of.
QUIET_S = 1.5
TOUCH_CHARS = 200
# The background (an executor with mail(), see host/executor.py) never cuts into what is under way: its messages go along
# with the next call. If none comes for MAIL_S, the steps still to come are left and one is made for them.
MAIL_S = 10
ACTIVE_S = 30   # who used the computer this recently is asked before a task that waited takes it from them
# Compaction folds old observations (full views, pictures) into notes; actions, results, the user's words and the model's
# replies stay in order. Kept: the latest view and picture of each window and the observations of the last RECENT
# messages. Past a soft limit, at the next slow call (a natural boundary), it folds only if that pays for itself (see
# worth()); past a hard limit it folds before the next call whatever the price, since length then risks the model's
# quality. Views and pictures share one limit in tokens; past PICTURE_COUNT pictures it is hard too. Limits are
# placeholders until long tasks measure them.
# Hard: long Office tasks stayed right with 134k characters of trunk (57k tokens) and no fold (2026-12-20).
SOFT_TOKENS, HARD_TOKENS = 20000, 60000
# Up to 20 older pictures of the same window did not mislead the model while the newest sat by the question (C2g).
PICTURE_COUNT = 20    # only folded at all where a summary is not to be had, see ask()
FOLD_VIEWS = True   # False: only pictures fold (appended views never do)
RECENT = 3
MIN_GAIN = 0.25   # a hard fold must free this share of the soft limit, so it cannot recur on every call (count aside)
# Price of an uncached input token over a cached one: deepseek-flash 1 vs 0.02 yuan a million off-peak, 2 vs 0.04 at peak
# (api-docs.deepseek.com pricing, 2026-12-20), so the same in both periods.
MISS_OVER_HIT = 50
CHAINS = 2            # prefix caches a fold breaks: the fast layer's (no thinking) and the slow layer's
CHARS_PER_TOKEN = 2.3   # views and results, measured on the long Office tasks
CALLS_PER_STEP = 1.5    # model calls per plan step, roughly


# A summary replaces the old part of the trunk (see summarize()). Simulated on a real day of use: 60,000 to 80,000
# tokens cost the least, all within a few percent. From SUM_TOKENS on the model is asked every REMIND_EVERY calls whether
# a stage is over, and a wait for the user or the screen is taken as one; at SUM_HARD it happens regardless.
SUM_TOKENS, SUM_HARD = 60000, 70000
REMIND_EVERY = 5
SUM_KEEP = 6          # messages before the summary that stay as they are: about three steps
SUM_RETRY = 8000      # after one that failed, this many more tokens before the next
SUM_GAIN = 0.6        # what is left must be at most this share, or the price is not worth paying


def picture_tokens(uri):
    """Rough Flash token cost of a PNG data URI, from its size: ~1650 pixels a token, at least 180, at most 1000."""
    import base64
    head = base64.b64decode(uri.split(",", 1)[1][:44])
    w, h = int.from_bytes(head[16:20], "big"), int.from_bytes(head[20:24], "big")
    return min(1000, max(180, w*h//1650))


# Append views: a window's view is written in full again when its changes since the last full one get hard to follow:
# FULL_EVERY changes, or changes as long as the view itself. A window left and come back to gets its view in full once
# GAP_TOKENS of other content went by, less the more changes it had piled up before (see Session.screen()). Guesses.
FULL_EVERY = 10
GAP_TOKENS = 20000
JUMP_KEEP = 0.5   # a view that keeps less than this share of its lines from the last one is a new page: written in full


def view_delta(before, after):
    """The lines that went (- ) and came (+ ), in order, to rebuild `after` from `before`; None when that is no
    shorter than `after` itself, or when `after` keeps less than JUMP_KEEP of its lines (a new page reads better whole)."""
    old, new = before.splitlines(), after.splitlines()
    # ndiff is slow on pages with little in common (0.3 s for 60 lines), and the lines they share bound what it can keep.
    if (Counter(old) & Counter(new)).total() < JUMP_KEEP*len(new):
        return None
    diff = list(difflib.ndiff(old, new))
    kept = sum(x[:2] == "  " for x in diff)
    text = "\n".join(x for x in diff if x[:2] in ("+ ", "- "))
    if len(text) >= len(after) or kept < JUMP_KEEP*len(new):
        return None
    return text


def past_text(lines):
    """What was said and done earlier in the same conversation, the latest that fits in PAST_CHARS; "" for nothing."""
    kept, size = [], 0
    for line in reversed(lines or ()):
        size += len(line)+1
        if size > PAST_CHARS:
            kept.append("（更早的省略）")
            break
        kept.append(line)
    if not kept:
        return ""
    return ("这个对话里之前的记录，用来理解用户说的“刚才”“那个”。里面的事已经结束，不要重做；界面可能变了，以当前界面为准：\n"
            + "\n".join(reversed(kept)) + "\n（记录结束）\n")


def clock():
    """For the model, which has no clock."""
    t = datetime.now()
    return f"现在是 {t:%Y-%m-%d} 周{'一二三四五六日'[t.weekday()]} {t:%H:%M}。"


def touch_summary(touches):
    """What the user did during a takeover, repeats merged ("打字×12"); "" for nothing."""
    runs = []
    for t in touches:
        if runs and runs[-1][0] == t:
            runs[-1][1] += 1
        else:
            runs.append([t, 1])
    text = "，".join(t if n == 1 else f"{t}×{n}" for t, n in runs)
    if len(text) > TOUCH_CHARS:
        return f"（{len(touches)} 下键鼠操作，太多不列）"
    return f"：{text}" if text else ""


def _tool_call(raw):
    """The action in a reply written in DeepSeek's own tool-call markup instead of JSON, as it now and then is: the
    tool's name is the verb. Several calls make a list. None when there is none or it does not read."""
    acts = []
    for name, body in re.findall(r'<[^<>]*DSML[^<>]*invoke name="([^"]+)"[^<>]*>(.*?)</[^<>]*DSML[^<>]*invoke>', raw, re.S):
        a = {"do": name}
        for key, text, value in re.findall(
                r'<[^<>]*DSML[^<>]*parameter name="([^"]+)" string="(true|false)">(.*?)</[^<>]*DSML[^<>]*parameter>', body, re.S):
            try:
                a[key] = value if text == "true" else json.loads(value)
            except ValueError:
                return None
        acts.append(a)
    return acts[0] if len(acts) == 1 else {"act": acts} if acts else None


def _first_json(raw):
    raw = re.sub(r'"do"\s*:\s*"check"\s*:', '"check":', raw or "")   # a slip seen at the end of long lists, see fold_check()
    i = raw.find("{")
    if "DSML" in (raw if i < 0 else raw[:i]):
        obj = _tool_call(raw)
        return (obj, json.dumps(obj, ensure_ascii=False)) if obj else (None, "")
    if i < 0:
        return None, ""
    try:
        obj, end = json.JSONDecoder().raw_decode(raw[i:])
    except ValueError:
        return None, ""
    return (obj, raw[i:i+end]) if isinstance(obj, dict) else (None, "")


def parse_json(raw):
    """The first JSON object in the reply; anything after it (even a repeat) is ignored."""
    return _first_json(raw)[0]


def own_words(raw):
    """What goes back into the history for a reply: only its JSON object. Text after it once held a made-up
    user turn that the next call took as real; a reply without valid JSON is kept up to such a turn, so a rewrite can see it."""
    return _first_json(raw)[1] or re.sub(r"(?:^|\n)\s*用户(?:插话)?(?:（语音）)?[：:].*", "", raw or "", flags=re.S)


def subject(a):
    """What an action is on, to tell a second try at the same thing: its target as the model words it."""
    for key in ("target", "name", "window", "app", "path", "command", "keys", "text"):
        if isinstance(a.get(key), str) and a[key].strip():
            return a[key].strip()
    return str(a.get("do"))


def alike(one, two):
    return one == two or min(len(one), len(two)) > 1 and (one in two or two in one) or difflib.SequenceMatcher(None, one, two, autojunk=False).ratio() >= SAME_NAME


def steps_of(act):
    """The steps of an "act" that is one action or a list of them; None when it is neither."""
    acts = act if isinstance(act, list) else [act]
    return acts if all(isinstance(a, dict) for a in acts) else None


def awaits(obj):
    """Whether the agent field says whom a wait is for, instead of handing work over."""
    return obj.get("do") == "wait" and isinstance(obj.get("agent"), str)


def fold_check(obj):
    """A check written as a last step of its own belongs to the step before it."""
    acts = obj.get("act")
    if not isinstance(acts, list) or len(acts) < 2 or not all(isinstance(a, dict) for a in acts):
        return
    last = acts[-1]
    if last.get("do") == "check" or "do" not in last and "check" in last:
        acts.pop()
        acts[-1].setdefault("check", last.get("check") or last.get("detail") or True)


def valid_slow(obj):
    return (isinstance(obj, dict) and isinstance(obj.get("intent"), str) and obj["intent"].strip()
            and isinstance(obj.get("plan"), list)
            and (obj.get("act") is None or isinstance(obj["act"], dict) or steps_of(obj["act"]) is not None)
            and (obj.get("mark") is None or isinstance(obj["mark"], dict)))


class Session:
    """One task. model(messages, think) -> dict(raw, ...); executor has view(), act(a, words), mark(m).
    An executor with a review_doc also gets one review call once the task has ended; see review().

    think is "off" for the fast layer and slow_think for the slow layer. hook(kind, info) sees every
    log entry, which is how a scripted user times interjections.
    """

    def __init__(self, goal, executor, model, slow_think="low", hook=None, idle_s=3.0, listen=False, views="append",
                 voice=False, past=(), patient=False, opening="", words=(), touched=None):
        # opening: the task starts with a message from the background instead of the user's words, which are then those
        # that background job had (words). touched: when the user last used the computer (monotonic).
        self.goal, self.ex, self.model, self.slow_think = goal, executor, model, slow_think
        self.opening = opening
        self.past = past       # lines from earlier in the conversation, see past_text()
        # A real user is there: questions and errors wait for them however long it takes, and running into a limit is a
        # question too. Otherwise the task ends once idle_s went by.
        self.patient = patient
        self.max_actions, self.max_calls = (PATIENT_ACTIONS, PATIENT_CALLS) if patient else (MAX_ACTIONS, MAX_CALLS)
        self.broken, self.busy_for, self.troubles, self.again = None, None, 0, False   # a model call that failed, see trouble()
        self.typing = False    # the user is in the assistant's own input box, see compose()
        self.room = None       # tokens the model takes, if the user told; see sums()
        self.reviews = True    # what to remember of the task is asked once it is over
        self.voice = voice     # the goal came from the open microphone; see say()
        self.listen = listen   # keep the call running while the user talks; see hear()
        self.speaking, self.heard, self.kept, self.doing = False, asyncio.Event(), None, None
        self.heard.set()
        self.hook, self.idle_s = hook, idle_s
        self.trunk = [dict(role="system", content=SYSTEM + executor.actions_doc
                           + (BATCH_DOC if BATCH and getattr(executor, "batch_verbs", None) else ""))]
        self.last_view = None        # the view last written into the trunk
        # "full" writes each changed view whole; "append" writes it as its changes against the same window's last view,
        # never editing what was sent. Under append views are never folded: later changes build on them.
        # seen: window -> dict(n, view) last written, plus since its last full view the changes written (k) and their
        # length (chars), the full view's length (full), and the trunk tokens written up to it (at).
        self.view_mode, self.seen = views, {}
        self.written = 0   # tokens written into the trunk so far
        # Observations in the trunk, oldest first: dict(kind "view" or "pic", n, window, size, msg, block, folded).
        # Views are numbered here; pictures by the executor, which numbers them in the order picture() hands them over.
        self.obs, self.new_obs, self.views, self.pics = [], [], 0, 0
        # Whether the view was read just now, after an action or with the user's words. Otherwise a model call went by
        # with no action, and a view that changed since then was changed by someone else (see ask()).
        self.fresh = False
        self.plan = self.step = 0   # steps in the latest slow plan, and the step the fast layer last said it was on
        self.over = False           # past the hard limit with nothing worth folding, already logged
        self.sized = None      # (input tokens of the last call, self.written then), see size()
        self.said = []         # the user's words in the trunk: dict(msg, text)
        self.planned = None    # the last full slow reply: dict(msg, raw)
        # Summing up: the task under way with the trunk's length when it began; whether the model called a stage over;
        # calls since it was last asked; the size to reach before trying again after a failure, and whether one failed.
        self.summary, self.stage_over, self.unasked, self.sum_after, self.sum_failed = None, False, REMIND_EVERY, 0, False
        self.words = list(words) if opening else [goal]   # everything the user said, for the executor's scope checks
        self.latest = [] if opening else [goal]   # of these, what no slow reply has taken up yet
        self.silent = False   # the last slow reply neither did nor said anything, though its plan went on, see pause()
        self.missed = 0       # marks in a row that named something that could not be circled
        self.inbox = []
        self.wake = asyncio.Event()
        self.version = 0
        self.need_slow = "后台来了消息" if opening else "任务开始"
        self.replan = True      # the goal may have changed: the next slow reply must write intent and plan anew
        self.overthought = False   # the last slow reply was all thinking, cut at the cap: the next one goes without
        self.log = []
        self.calls = self.actions = self.invalid = 0
        self.fails, self.stuck = 0, False
        self.flop = None   # (command and folder, times) of the last command where it failed and nothing was done since
        self.halted = ""   # what the slow layer was told when it had to stop, see halt()
        self.need_words = False   # already told that it stopped without telling the user why
        self.refused = 0   # steps the user said no to since they last spoke
        self.tries = []   # [what an action was on, times it failed] since the user last spoke, see failed()
        self.looks = 0    # looks in a row with nothing done in between
        self.spent = 0   # tokens since the user last spoke
        self.status = None
        # Takeover: paused from the user's first touch until they let go (see hold()); touches: what they did; held: the
        # reply of the call that was in flight, used only if nothing changed meanwhile. go, spoke: they said to carry on, or
        # said something, and did not touch anything since; the later act counts.
        self.spoke = False
        self.paused, self.go, self.touches, self.touched, self.held = False, False, [], 0.0, None
        self.resting = False
        # From a wait on a condition or for a command until the next action starts the computer is the user's too: touching
        # it is no takeover (see watch(), command()). Set to what shows whether they changed something meanwhile, "pixels"
        # or "view", or "agent" after a wait for the background: that may have been long, so the user is asked first if
        # they are at the computer (see offer(); accepted: their answer). told: when the wait's result was written.
        self.shared, self.told, self.accepted = "agent" if opening else False, time.monotonic(), None
        if touched is not None:
            self.touched = touched
        # The user took over and went to another window: that one is theirs until they come back, speak or give leave. What
        # they do there is no takeover, and what needs no window goes on. barred: a step that does need it waits.
        self.left = self.barred = False
        self.mail = asyncio.Event()   # the background has something to tell
        self.freed = 0.0              # when the user last stopped speaking or using the computer: MAIL_S counts from there
        self.asked = False            # a question to the user is still open though the background woke the task
        # Speech that came to nothing (see misheard()): what the user's onset kept from starting, to start after all.
        self.unheard, self.undone = False, None
        # How things stood before words from the open microphone, to go back to if they were not meant for us (see
        # ignore()); idle: what the task was resting on when they came.
        self.before, self.idle = None, None
        # Windows asks the user for permission, where we neither see nor reach anything, see cover(). uncovered: it did
        # since the model was last told. lately: the latest action and when it was, which may be what Windows asks about.
        self.covered = self.uncovered = False
        self.lately, self.blame = (None, 0.0), None
        self.t0 = time.monotonic()

    # ---------- user side ----------

    def hear(self):
        """The user started talking; the words are not known yet. Dispatch stops once the atomic action
        in flight ends. By default the model call is abandoned now. With listen=True it runs on, the
        moment is written into the trunk where it happened, and whatever the call produced while the
        user talked goes to the slow layer, unexecuted, together with the words."""
        if self.speaking:
            return
        self.speaking, self.unheard = True, False
        self.heard.clear()
        self.emit("onset")
        if self.listen:
            now = f"，此时正在执行 {json.dumps(self.doing, ensure_ascii=False)}" if self.doing else ""
            self.add("user", f"（用户开始说话，还没听清{now}）")
        else:
            self.version += 1
            self.wake.set()

    def misheard(self):
        """Nothing was said after all: a noise, or speech that could not be made out. The task goes on where it stopped,
        with no model call if the view is as it was (see carry_on())."""
        if not self.speaking:
            return
        self.speaking, self.unheard, self.freed = False, True, time.monotonic()
        if self.listen:
            self.add("user", "（没有听清内容）")
        if not self.inbox:
            self.wake.clear()
        self.emit("misheard")
        self.heard.set()

    def say(self, text, voice=False):
        """A user utterance, heard in full. Safe to call at any time from the event loop. voice: recognized from the
        open microphone, unseen by the user, so the model is told it may be wrong or meant for someone else."""
        self.speaking = self.typing = False
        self.spoke = True
        self.heard.set()
        self.version += 1
        self.words.append(text)
        self.inbox.append((text, voice))
        self.emit("user", text=text, v=self.version, **(dict(voice=True) if voice else {}))
        self.wake.set()

    def grab(self, what=None, elsewhere=False):
        """The user's own key, click or wheel; what tells the model what it was (None: nothing worth telling, such as a
        bare Shift). Nothing new is dispatched until they let go; a model call in flight runs on and its reply is held.
        The executor drops its own input not yet sent by itself. Ignored once the task is resting (ended, or waiting for
        an answer): the user's hands are their own then. So they are during a wait on a condition, and in another window
        they went to (elsewhere: this was not in the window the task is in)."""
        if self.resting or self.status is not None or self.paused and self.left and elsewhere:
            return
        self.touched = time.monotonic()
        self.go = self.spoke = False
        if what:
            self.touches.append(what)
        self.left = self.left and elsewhere
        if self.shared or self.left:
            return
        if not self.paused:
            self.paused = True
            self.emit("grab", what=what)

    async def named(self, touches):
        """The user's touches as they are told: an executor may still have to read what some were on."""
        return await self.ex.named(touches) if touches and hasattr(self.ex, "named") else touches

    def compose(self, on):
        """The user is in the assistant's own input box or left a draft there: nothing goes on until they send it or
        clear the box. After that the usual quiet spell follows, as after a touch."""
        if on == self.typing:
            return
        self.typing = on
        if on:
            self.go = self.spoke = False
        if self.resting or self.status is not None:
            return
        self.touched = time.monotonic()
        if on and not self.shared and not self.paused:
            self.paused = True
            self.emit("grab", what=None)

    def go_on(self):
        """The user says to carry on after a takeover (the product's continue button). It gives up a draft too, and leaves
        the window to the assistant."""
        self.typing = self.left = False
        self.go = self.paused

    def cover(self, on):
        """Windows' permission prompt came up or went. Nothing is done and no model asked while it is there; only what is
        being waited for goes on."""
        if on == self.covered:
            return
        self.covered = on
        if self.status is not None:
            return
        if on and not self.resting:
            act, at = self.lately
            doing = self.doing if self.doing and self.doing.get("do") not in READING else None
            ours = doing or (act if time.monotonic()-at < CAUSE_S and self.touched < at else None)
            self.uncovered, self.blame = True, ours
            self.emit("covered", act=ours)
        elif not on and self.uncovered:
            self.emit("uncovered", act=self.blame)

    async def clear(self):
        """Wait until the prompt is gone. Whether there was one."""
        was = self.covered
        while self.covered and self.status is None:
            await asyncio.sleep(POLL_MS/1000)
        return was and not self.covered

    async def uncover(self, reply=None):
        """Tell the model of the prompt once it is gone. reply: what it answered meanwhile, not done."""
        await self.clear()
        if self.status is not None or not self.uncovered:
            return
        self.uncovered, by = False, self.blame
        meant = f"你刚才的回复没有执行：{own_words(reply.get('raw'))}\n" if reply else ""
        cause = f"可能是这一步引起的：{json.dumps(by, ensure_ascii=False)}" if by else "不确定是什么引起的，也可能是用户自己的操作"
        self.add("user", f"{meant}Windows 刚才弹出了权限确认，{cause}。用户已经处理完，但不知道选了“是”还是“否”，按现在的界面判断。")
        self.fresh = False   # the view may have changed: see ask()
        self.need_slow = self.need_slow or "Windows 刚弹过权限确认"

    def retry(self):
        """The user says to try again after an error."""
        if self.resting and self.idle == "error":
            self.again = True
            self.wake.set()

    def stop(self, status="stopped"):
        """Esc twice: the task ends now; a call in flight is abandoned. status "left": it only waited for the background
        and the user went to another conversation."""
        if self.status is None:
            self.status = status
            self.version += 1
            self.emit("stop" if status == "stopped" else "leave")
            self.wake.set()
            self.heard.set()   # also in the middle of a sentence

    # ---------- bookkeeping ----------

    def ms(self):
        return round(1000*(time.monotonic()-self.t0))

    def emit(self, kind, **info):
        entry = dict(t=self.ms(), kind=kind, **info)
        self.log.append(entry)
        if self.hook:
            self.hook(kind, entry)

    def add(self, role, content):
        msg = dict(role=role, content=content)
        self.trunk.append(msg)
        self.written += self.tokens(msg)
        for o in self.new_obs:   # observations made for this message
            o["msg"] = msg
            self.obs.append(o)
        self.new_obs = []

    def window(self):
        return self.ex.where() if hasattr(self.ex, "where") else ""

    def screen(self, view, full=False):
        """The view for the trunk: numbered, in full or (append) as changes against the same window's last view, or a
        note when it is the same as the last one written there. full: in full whatever the rules say."""
        if view == self.last_view and not full:
            return "无变化"
        self.last_view = view
        self.views += 1
        window = self.window()
        prev = self.seen.get(window)
        delta = None
        if self.view_mode == "append" and prev and not full:
            # Share of the changes allowance used: past it, or after a gap that shrinks as it fills, start over in full.
            used = max(prev["k"]/FULL_EVERY, prev["chars"]/prev["full"])
            gap = self.written - prev["at"]
            if used < 1 and gap <= GAP_TOKENS*(1-used):
                delta = view_delta(prev["view"], view)
        if delta is None:
            block = f"界面 {self.views}\n{view}"
            self.seen[window] = dict(n=self.views, view=view, k=0, chars=0, full=max(1, len(view)))
        else:
            block = (f"界面 {self.views}：界面 {prev['n']} 按下面改动（- 去掉，+ 加上）\n{delta}" if delta
                     else f"界面 {self.views}：与界面 {prev['n']} 相同")
            self.seen[window] = dict(prev, n=self.views, view=view, k=prev["k"]+bool(delta), chars=prev["chars"]+len(delta))
        self.seen[window]["at"] = self.written + len(block)/CHARS_PER_TOKEN   # its message is written right after
        self.new_obs.append(dict(kind="view", n=self.views, window=window, size=len(block), block=block, folded=False,
                                 view=view, delta=delta is not None))
        return block

    def pictured(self, uri):
        """Record a picture that goes into the next message."""
        self.pics += 1
        self.new_obs.append(dict(kind="pic", n=self.pics, window=self.window(), size=picture_tokens(uri),
                                 block=None, folded=False, url=uri))

    def cost(self, obs):
        """Tokens of these observations (view sizes are characters) and how many of them are pictures."""
        return (sum(o["size"]/CHARS_PER_TOKEN if o["kind"] == "view" else o["size"] for o in obs),
                sum(o["kind"] == "pic" for o in obs))

    def tokens(self, m):
        c = m["content"]
        if isinstance(c, str):
            return len(c)/CHARS_PER_TOKEN
        return len(c[0]["text"])/CHARS_PER_TOKEN + sum(picture_tokens(p["image_url"]["url"]) for p in c[1:])

    def worth(self, fold, saved):
        """Whether folding pays for itself: kept, the R tokens it frees are sent again on each of the N calls still to
        come, at the cached price 1; folded, the S tokens kept after the earliest edit are sent once uncached on each
        of the CHAINS caches, at MISS_OVER_HIT. Fold if N*R > CHAINS*(MISS_OVER_HIT-1)*S. N counts only the steps of the
        current plan, as later instructions cannot be foreseen; the hard limit covers what that misses."""
        first = min(self.trunk.index(o["msg"]) for o in fold)
        kept = sum(self.tokens(m) for m in self.trunk[first:]) - saved
        left = max(0, self.plan - self.step)
        calls = CALLS_PER_STEP*left
        ok = calls*saved > CHAINS*(MISS_OVER_HIT-1)*kept
        self.emit("weighed", saved=round(saved), kept=round(kept), calls=calls, fold=ok)
        return ok

    def compact(self, slow):
        """Before a call: past the hard limit fold old observations; past the soft one, at a slow call, fold if that
        pays (worth()). All in one edit, the only one ever made to earlier trunk messages."""
        tokens, pictures = self.cost([o for o in self.obs if not o["folded"]])
        crowded = pictures > PICTURE_COUNT
        hard = tokens > HARD_TOKENS or crowded
        if not (hard or slow and tokens > SOFT_TOKENS):
            return
        recent = {id(m) for m in list({id(o["msg"]): o["msg"] for o in self.obs}.values())[-RECENT:]}
        latest = {id(o) for o in {(o["kind"], o["window"]): o for o in self.obs}.values()}
        fold = [o for o in self.obs if not o["folded"] and id(o["msg"]) not in recent and id(o) not in latest
                and not (o["kind"] == "view" and (self.view_mode == "append" or not FOLD_VIEWS))]
        gain = self.cost(fold)
        if not fold:
            return
        if hard:
            # A fold for the count frees pictures, all foldable ones at once, so it does not recur on the next call.
            if gain[0] < MIN_GAIN*SOFT_TOKENS and not (crowded and gain[1]):
                if not self.over:   # what must stay is itself too long: a summary's job, not a fold's
                    self.over = True
                    self.emit("over_hard", tokens=round(tokens), pictures=pictures)
                return
        elif not self.worth(fold, gain[0]):
            return
        self.over = False
        for o in fold:
            m, o["folded"] = o["msg"], True
            if o["kind"] == "pic":   # a message may carry several pictures: drop this one
                c = m["content"]
                parts = [p for p in c[1:] if p["image_url"]["url"] != o["url"]] if isinstance(c, list) else []
                text = (c[0]["text"] if isinstance(c, list) else c) + f"\n（图 {o['n']} 已折叠，要看就重新 look）"
                m["content"] = [dict(type="text", text=text), *parts] if parts else text
                if hasattr(self.ex, "fold"):
                    self.ex.fold(o["n"])
                continue
            where = f"，{o['window']}" if o["window"] else ""
            note = f"（界面 {o['n']}{where}，已折叠）"
            if isinstance(m["content"], list):
                m["content"][0]["text"] = m["content"][0]["text"].replace(o["block"], note, 1)
            else:
                m["content"] = m["content"].replace(o["block"], note, 1)
        self.emit("folded", hard=hard, views=sum(o["kind"] == "view" for o in fold), pictures=gain[1],
                  tokens=round(gain[0]))

    # ---------- summing up ----------

    def size(self):
        """Tokens of the trunk: as counted by the service at the last call, plus what was written since (estimated)."""
        if self.sized:
            return self.sized[0] + self.written - self.sized[1]
        return sum(self.tokens(m) for m in self.trunk)

    def sums(self):
        """SUM_TOKENS and SUM_HARD, or less with a model that takes less."""
        return (min(SUM_TOKENS, self.room//2), min(SUM_HARD, self.room*6//10)) if self.room else (SUM_TOKENS, SUM_HARD)

    def summarize(self, least=0):
        """Have the model sum up the trunk as it is now, in the background, if it has reached this size. The task goes
        on with the trunk as it was; tidy() puts the summary in place between two calls."""
        size = self.size()
        if self.summary or size < max(least, self.sum_after):
            return
        self.stage_over = False
        start = self.ms()

        async def write():
            try:   # no thinking: that shares the cache of the fast layer, the longest one
                reply = await self.model(self.trunk[:n] + [dict(role="user", content=SUMMARY_TAIL)], "off")
            except Exception as err:
                reply = dict(finish=type(err).__name__)
            return dict(reply, took=self.ms()-start)
        n = len(self.trunk)
        self.summary = asyncio.ensure_future(write()), n
        self.emit("summarizing", tokens=round(size))

    def tidy(self):
        """Between two calls: put a finished summary in place, or start one."""
        if self.summary and self.summary[0].done():
            (task, n), self.summary = self.summary, None
            reply = task.result()
            usage = reply.get("usage") or {}
            self.spent += usage.get("prompt_tokens", 0) + usage.get("completion_tokens", 0)
            text, before = (reply.get("raw") or "").strip(), self.size()
            done = bool(text) and reply.get("finish") != "length" and self.splice(text, n)
            self.emit("summarized" if done else "no_summary", before=round(before), after=round(self.size()), text=text,
                      ms=reply["took"], usage=reply.get("usage"), finish=reply.get("finish"))
            self.sum_failed = not done
            self.sum_after = 0 if done else before + SUM_RETRY
        self.summarize(self.sums()[not self.stage_over])
        self.stage_over = False

    def remind(self):
        """What to add to a call's tail: now and then, the question whether a stage is over."""
        if self.summary or self.size() < max(self.sums()[0], self.sum_after):
            self.unasked = REMIND_EVERY   # so the first call past the limit asks
            return ""
        self.unasked += 1
        if self.unasked < REMIND_EVERY:
            return ""
        self.unasked = 0
        return REMIND

    def splice(self, text, n):
        """Put the summary of the first n messages in their place, but for the system message and the last SUM_KEEP of
        them. With it go what must stay word for word: what the user said, the latest intent and plan, memory told on
        the way, and the view that later changes build on. False, with nothing changed, if that would not free enough."""
        kept = self.trunk[max(1, n-SUM_KEEP):]
        ids = {id(m) for m in kept}
        old = [o for o in self.obs if id(o["msg"]) not in ids]
        new = [o for o in self.obs if id(o["msg"]) in ids]
        here, stay, gone = self.window(), [], []
        for w in self.seen:
            later = next((o for o in new if o["kind"] == "view" and o["window"] == w), None)
            base = next((o for o in reversed(old) if o["kind"] == "view" and o["window"] == w), None)
            if base and (later["delta"] if later else w == here):
                stay.append(base)
            elif not later:
                gone.append(w)   # written in full when it comes up again
        if not any(o["kind"] == "pic" and o["window"] == here for o in new):
            stay += [o for o in old if o["kind"] == "pic" and o["window"] == here and not o["folded"]][-1:]
        texts = [m["content"] if isinstance(m["content"], str) else m["content"][0]["text"] for m in (self.trunk[0], *kept)]
        parts = ["（更早的内容已换成总结）", clock()]
        if id(self.trunk[1]) not in ids and (past := past_text(self.past)):
            parts.append(past.rstrip())
        parts += [x for told in ("recalled", "guided") for x in (getattr(self.ex, told, None) or {}).values() if x and not any(x in t for t in texts)]
        words = [s for s in self.said if id(s["msg"]) not in ids]
        if words:
            parts.append("用户说过的话，原文，按先后：\n" + "\n".join(s["text"] for s in words))
        if going := self.under_way():   # else neither the commands nor the jobs could be named again, even those that are over
            parts.append(going.rstrip())
        parts.append("到最近几步为止的总结：\n" + text)
        planned = self.planned if self.planned and id(self.planned["msg"]) not in ids else None
        if planned:
            parts.append(f"最近一次慢层的意图和计划{f'，做到第 {self.step} 步' if self.step else ''}：\n{planned['raw']}")
        blocks = {}
        for o in stay:
            where = f"“{o['window']}”" if o["window"] else "当前窗口"
            blocks[id(o)] = (f"界面 {o['n']}（{where}，最近几步之前）\n{o['view']}" if o["kind"] == "view"
                             else f"附图是图 {o['n']}（{where}）")
        parts += blocks.values()
        said = "\n\n".join(parts)
        urls = [dict(type="image_url", image_url=dict(url=o["url"])) for o in stay if o["kind"] == "pic"]
        head = dict(role="user", content=[dict(type="text", text=said), *urls] if urls else said)
        trunk = [self.trunk[0], head, *kept]
        left = sum(self.tokens(m) for m in trunk)
        if left > SUM_GAIN*self.size():
            return False
        self.trunk = trunk
        for w in gone:
            del self.seen[w]
        if here not in self.seen:
            self.last_view = None
        for o in stay:
            o["msg"] = head
            if o["kind"] == "view":
                o.update(block=blocks[id(o)], size=len(blocks[id(o)]))
        for o in old:
            if o["kind"] == "pic" and not o["folded"] and o not in stay and hasattr(self.ex, "fold"):
                self.ex.fold(o["n"])
        self.obs = stay + new
        for s in words + ([planned] if planned else []):
            s["msg"] = head
        self.sized = left, self.written
        return True

    # ---------- main loop ----------

    async def run(self):
        view = await self.ex.view()
        said = self.opening or f"用户{'（语音）' if self.voice else ''}：「{self.goal}」"
        self.add("user", f"{clock()}\n{past_text(self.past)}{said}\n{self.under_way()}当前界面：{self.screen(view)}")
        if not self.opening:
            self.said.append(dict(msg=self.trunk[-1], text=f"{'（语音）' if self.voice else ''}「{self.goal}」"))
        self.fresh = True
        while self.status is None:
            await self.heard.wait()   # nothing new starts while the user is talking
            if self.status is not None:   # stopped in the middle of a sentence
                break
            if self.again:
                self.again, self.idle = False, None
                if not self.inbox:
                    self.wake.clear()
                self.emit("retry")
            if self.paused or self.typing:
                if not self.paused:   # a draft begun while the task was resting
                    self.paused = True
                    self.emit("grab", what=None)
                await self.hold()
                continue
            if self.inbox:
                await self.absorb()
            elif self.unheard:
                await self.carry_on()
                continue
            if self.broken:
                await self.trouble()
                continue
            self.hear_back()
            if self.calls >= self.max_calls or self.actions >= self.max_actions:
                if not self.patient:
                    self.status = "limit"
                    break
                if not self.stuck:
                    self.emit("limit", calls=self.calls, actions=self.actions)
                    self.halt("已经做了很多步还没做完", "告诉用户做到哪里、问要不要继续")
            if self.spent >= MAX_TOKENS and not self.stuck:
                self.emit("spent", tokens=self.spent)
                self.halt("这个任务的用量到了上限", "告诉用户做到哪里、问要不要继续")
            if self.covered or self.uncovered:
                await self.uncover()
                continue
            layer = "slow" if self.need_slow else "fast"
            got = await self.ask(layer)
            if got is None:
                continue
            if self.paused:   # the user took over during the call
                self.held = (layer, *got)
                continue
            reply, v = got
            if self.covered or self.uncovered:
                await self.uncover(reply)
                continue
            await self.handle(layer, reply, v)
        if self.summary:
            self.summary[0].cancel()
            self.summary = None
        self.emit("end", status=self.status)
        if self.reviews and getattr(self.ex, "review_doc", None) and self.status != "ignored":
            await self.review()
        return self.status

    async def review(self):
        """After the task, off the user's time: one more call on the same trunk, so its prefix is cached, asking
        what is worth remembering. The executor decides what to do with the answer (remember(obj) -> notes)."""
        start = self.ms()
        try:
            reply = await self.model(self.trunk + [dict(role="user", content=self.ex.review_doc)], self.slow_think)
        except Exception as err:   # the task itself is over; a failed review only loses the notes
            self.emit("review", error=type(err).__name__)
            return
        obj = parse_json(reply.get("raw"))
        notes = self.ex.remember(obj) if isinstance(obj, dict) else ["复盘输出格式不对"]
        self.emit("review", ms=self.ms()-start, notes=notes,
                  **{k: reply.get(k) for k in ("raw", "usage", "finish")})

    async def hold(self):
        """The user took over. Each time their hands rest for QUIET_S, look: a view as it was means a touch by accident,
        and the task carries on as if nothing happened, with the held reply if still current. A changed view waits for
        the user to say go on (or to speak); then the slow layer hears what they did, sees the view and, as in listen
        mode, the held reply marked as not done, so it can tell whether the user did that very step or went another way.
        In another window their hands need not rest: nothing is done there."""
        looked = 0.0
        view = None
        while self.status is None and not self.go and not self.spoke:
            await asyncio.sleep(POLL_MS/1000)
            if self.typing or self.touched == looked:
                continue
            self.left = await self.away()
            if not self.left and time.monotonic()-self.touched < QUIET_S:
                continue
            looked = self.touched
            view = await self.ex.view()
            if self.touched != looked:   # they went on meanwhile
                continue
            if view == self.last_view:
                break
            self.emit("awaiting")
        if self.go:
            self.left = False
        self.paused, self.go, self.freed = False, False, time.monotonic()
        held, self.held = self.held, None
        touches, self.touches = self.touches, []
        if hasattr(self.ex, "resume"):
            self.ex.resume()
        if self.status is not None:
            return
        if view is None or self.inbox or view != self.last_view:   # the user said go on or spoke: look again
            view = await self.ex.view()
        if self.paused:   # they took over again meanwhile
            self.held, self.touches = held, touches+self.touches
            return
        if view == self.last_view:
            self.emit("resume", changed=False)
            if held and held[2] == self.version:
                await self.handle(*held)
            return
        self.emit("resume", changed=True, touches=len(touches))
        meant = own_words(held[1].get("raw")) if held else self.kept
        meant = f"你原本要做的下一步，没有执行：{meant}\n" if meant else ""
        self.kept = self.undone = None
        touches = await self.named(touches)
        self.add("user", f"{meant}用户自己操作了一段{touch_summary(touches)}。现在交还给你。\n当前界面：{self.screen(view)}")
        self.fresh = True
        self.need_slow = "用户自己操作过"
        self.replan = True
        if self.before:   # words still to be answered may be ignored, what the user did may not
            self.before.update(need_slow=self.need_slow, replan=True)

    async def away(self):
        return hasattr(self.ex, "away") and await self.ex.away()

    async def bar(self, act, v):
        """The next step needs the window, and the user is in another one: wait until they are back or give leave. False
        when something came up that must not wait that long."""
        self.left = self.barred = True
        self.emit("away", act=act)
        while self.left and not self.interrupted(v, onset=False) and not self.overdue() and await self.away():
            await asyncio.sleep(POLL_MS/1000)
        self.barred = False
        if self.interrupted(v, onset=False):
            return True
        self.emit("taking")
        if self.left and self.overdue():
            self.add("user", f"未执行 {json.dumps(act, ensure_ascii=False)}：用户在用别的窗口，还没轮到这一步")
            return False
        return True

    def under_way(self):
        """What the executor has going in the background, as told along with the user's words."""
        text = self.ex.under_way() if hasattr(self.ex, "under_way") else ""
        return text + "\n" if text else ""

    # ---------- the background ----------

    def nudge(self):
        """The background has something to tell. What is under way goes on, see MAIL_S."""
        self.mail.set()

    def mailed(self):
        """Since when it waits to be told, or None."""
        return getattr(self.ex, "mail_since", None)

    def overdue(self):
        since = self.mailed()
        return since is not None and time.monotonic()-max(since, self.freed) >= MAIL_S and "后台来了消息，先看它" or None

    def hear_back(self):
        """Before a call: tell what came from the background. Only the slow layer can answer it."""
        self.mail.clear()
        if self.mailed() is None or not (text := self.ex.mail()):
            return
        self.emit("mail", text=text)
        self.add("user", text)
        self.need_slow = self.need_slow or "后台来了消息"

    async def hire(self, a):
        """The agent field of a slow reply: hand work to the background, or have a word with it. The id of the one it
        went to, None if it went to nobody."""
        ok, note, ident = await self.ex.agent(a, self.words, self.latest)
        self.emit("agent", act=a, ok=ok, note=note)
        self.add("user", note)
        if ok:
            return ident
        self.fails += 1
        self.need_slow = "给后台的话没有送到"
        if self.fails >= MAX_FAILS:
            self.halt(self.need_slow, "向用户说明卡在哪里并询问")
        return None

    async def offer(self, act, v):
        """The user is at the computer and the task waited long enough for them to be busy with something else: have them
        say whether to go on. False when they did not say yes."""
        self.emit("offer", act=act)
        while self.accepted is None and self.status is None and self.version == v:
            await asyncio.sleep(POLL_MS/1000)
        self.emit("offered", yes=self.accepted)
        if self.accepted is False and self.status is None and self.version == v:
            self.accepted = None
            self.add("user", f"未执行 {json.dumps(act, ensure_ascii=False)}：用户正在用电脑，选了“先不用”。后面的步骤不做了，等用户再说")
            await self.rest("done")
            return False
        return bool(self.accepted)

    def accept(self, yes):
        """The answer to offer(); may also come before it is asked."""
        self.accepted = yes

    async def carry_on(self):
        """After misheard(): start what the onset held back if the view is as it was, else let the model look again."""
        self.unheard = False
        held, undone, kept = self.held, self.undone, self.kept
        self.held = self.undone = self.kept = None
        if self.idle:
            return await self.rest(self.idle)
        if not held and not undone:
            return
        view = await self.ex.view()
        if view == self.last_view:
            return await (self.handle(*held) if held else self.dispatch(*undone))
        self.add("user", f"用户说话期间你给出的回复，没有执行：{kept}\n{MOVED}\n当前界面：{self.screen(view)}")
        self.fresh = True

    async def absorb(self):
        """Move pending utterances into the trunk with a fresh view; the slow layer answers next."""
        texts, self.inbox = self.inbox, []
        self.wake.clear()
        if not all(voice for _, voice in texts):
            self.before = None
        elif self.before is None:   # else the words before these are still unanswered: go back to before them all
            self.before = {k: getattr(self, k) for k in ("calls", "actions", "invalid", "fails", "tries", "flop", "looks", "stuck", "halted", "refused", "spent", "shared", "left",
                                                         "need_slow", "replan", "idle", "asked", "accepted")}
            self.before["words"], self.before["said"] = self.words[:-len(texts)], list(self.said)
        self.unheard, self.held, self.undone, self.idle = False, None, None, None
        self.calls = self.actions = self.invalid = 0   # budgets count per instruction: a new request gets a fresh one
        self.fails, self.stuck, self.refused, self.spent, self.shared, self.left = 0, False, 0, 0, False, False
        self.flop = None
        self.latest, self.asked, self.accepted, self.freed = self.latest+[t for t, _ in texts], False, None, time.monotonic()
        self.tries, self.looks = [], 0
        self.broken, self.troubles = None, 0   # a call follows anyway
        view = await self.ex.view()
        said = "\n".join(f"用户插话{'（语音）' if voice else ''}：「{t}」" for t, voice in texts)
        kept = f"用户说话期间你给出的回复，没有执行：{self.kept}\n" if self.kept else ""
        self.kept = None
        moved = MOVED + "\n" if not self.fresh and view != self.last_view else ""
        self.add("user", f"{kept}{said}\n{self.under_way()}{moved}当前界面：{self.screen(view)}")
        self.said += [dict(msg=self.trunk[-1], text=f"{'（语音）' if voice else ''}「{t}」") for t, voice in texts]
        self.fresh = True
        self.need_slow = "用户刚插话"
        self.replan = True

    async def ignore(self, obj, v):
        """The slow layer took the words from the open microphone as not meant for it: all is as before them, with the
        plan there was. What still waited for the slow layer then, it is asked again."""
        before, self.before = self.before, None
        before["spent"] += self.spent
        for k, value in before.items():
            setattr(self, k, value)
        self.latest = []
        self.emit("ignored")
        if self.idle:
            return await self.rest(self.idle)
        steps = steps_of(obj["act"]) if obj.get("act") else None
        if not (self.replan or self.stuck or steps) and hasattr(self.ex, "awaited") and (ident := self.ex.awaited()):
            steps = [dict(do="wait", agent=ident)]   # that is what the words cut short
        if self.replan or self.stuck or not steps:
            return
        self.need_slow = None
        await self.dispatch(steps, v, "slow")

    async def ask(self, layer):
        """One model call that a user utterance can pre-empt. Returns (reply, version) or None."""
        if not self.fresh:   # the last call led to no action: has the view moved meanwhile?
            view = await self.ex.view()
            if view != self.last_view:
                self.emit("moved")
                self.add("user", f"{MOVED}\n当前界面：{self.screen(view)}")
        self.fresh = False
        if hasattr(self.ex, "news") and (news := self.ex.news()):   # something in the background came to its end
            self.add("user", news)
        v = self.version
        tail = SLOW_TAIL.format(why=self.need_slow) if layer == "slow" else FAST_TAIL
        overthought, self.overthought = self.overthought, False
        think = self.slow_think if layer == "slow" and not overthought else "off"
        self.calls += 1
        self.tidy()
        if self.view_mode == "full" or self.sum_failed:   # what needs no model, where a summary is not to be had
            self.compact(layer == "slow")
        self.emit("call", layer=layer, v=v)
        written = self.written
        messages = self.trunk + [dict(role="user", content=tail + self.remind())]
        sink = []   # listen mode: the streamed text so far, in case the words arrive before the reply
        call = asyncio.create_task(self.model(messages, think, sink) if self.listen else self.model(messages, think))
        woke = asyncio.create_task(self.wake.wait())
        await asyncio.wait({call, woke}, return_when=asyncio.FIRST_COMPLETED)
        woke.cancel()
        if call.done() and self.version == v:
            reply = call.result()
            if not reply.get("raw") and str(reply.get("finish") or "").startswith(("http-", "network")):
                self.calls -= 1
                self.broken, self.busy_for, self.overthought = reply["finish"], reply.get("after"), overthought
                return None
            self.troubles = 0
            usage = reply.get("usage") or {}
            self.spent += usage.get("prompt_tokens", 0) + usage.get("completion_tokens", 0)
            if usage.get("prompt_tokens"):
                self.sized = usage["prompt_tokens"], written
            if self.speaking:   # listen mode: done before the words
                self.kept, self.held = own_words(reply.get("raw")), (layer, reply, v)
                self.emit("kept", layer=layer, v=v, **{k: reply.get(k) for k in ("raw", "ms", "usage", "finish")})
                return None
            self.emit("reply", layer=layer, v=v, **{k: reply.get(k) for k in ("raw", "ms", "usage", "finish")})
            return reply, v
        if call.done():
            raw = call.result().get("raw")
            if self.listen:
                self.kept = own_words(raw)
            self.emit("stale", layer=layer, v=v, raw=raw)
        else:
            call.cancel()
            if self.listen and sink:
                self.kept = own_words("".join(sink)) + "……（输出到这里被打断）"
            self.emit("preempted", layer=layer, v=v, raw="".join(sink) if self.listen else None)
        return None

    async def trouble(self):
        """The last model call failed, with nothing lost: the loop makes it again after a pause, or once the user says
        to retry. They may also say something new, or stop."""
        why, after, self.broken, self.busy_for = self.broken, self.busy_for, None, None
        self.emit("failed", why=why, after=after)
        if self.troubles < len(RETRY_S) and why not in REFUSED and (after or 0) <= MAX_AFTER_S:
            self.troubles += 1
            try:
                await asyncio.wait_for(self.wake.wait(), max(RETRY_S[self.troubles-1], after or 0))
            except asyncio.TimeoutError:
                pass
            return
        self.troubles = 0
        await self.rest("error", why=why, after=after)

    async def handle(self, layer, reply, v):
        raw = reply.get("raw") or ""
        if said := own_words(raw):
            self.add("assistant", said)   # reasoning is never written back
        obj = parse_json(raw)
        think, by = False, layer
        if isinstance(obj, dict):   # said beside whatever else there is to do
            fold_check(obj)
            for o in (obj, *((steps_of(obj["act"]) or ()) if obj.get("act") else ())):
                self.stage_over = o.pop("compact", None) is True or self.stage_over
                think = o.pop("think", None) is True and layer == "slow" or think
        if layer == "slow" and self.before and isinstance(obj, dict) and obj.get("ignored") is True:
            self.invalid = 0
            return await self.ignore(obj, v)
        if self.voice and self.need_slow == "任务开始" and isinstance(obj, dict) and obj.get("ignored") is True:
            self.emit("ignored")
            self.status = "ignored"   # nobody asked for anything: there is no task
            return
        if layer == "slow" and isinstance(obj, dict) and isinstance(obj.get("mark"), str):
            obj["mark"] = dict(text=obj["mark"]) if obj["mark"].strip() else None   # words alone: nothing to point at
        if layer == "slow" and not valid_slow(obj):
            if not self.keeps_plan(obj):
                self.overthought = reply.get("finish") == "length" and not raw
                why = "上次想得太久，没写出答案，这次直接写" if self.overthought else "慢层输出格式不对，重写"
                return self.bad(f"{why}。{self.halted}" if self.stuck else why)
            self.need_slow = None
            self.emit("same_plan")
            layer = "fast"   # from here on it is the next step of the plan there is
        hired = None
        if by == "slow":
            hers = obj.pop("agent", None) if hasattr(self.ex, "agent") and not awaits(obj) else None
            if layer == "slow":
                self.need_slow = None
            hired = await self.hire(hers) if hers else None
            if hired or not hers:
                self.latest = []
                self.emit("understood")   # what was said to the background is there: it may go on writing
            if hers and not hired and not obj.get("act") and "do" not in obj:
                self.invalid, self.replan, self.before = 0, False, None
                return
            waits = obj.get("act")
            if hired and isinstance(waits, dict) and waits.get("do") == "wait" and waits.get("agent") == "new":
                waits["agent"] = hired   # it had no name yet when this was written
        if layer == "slow":
            self.invalid = 0
            self.replan, self.before = False, None
            self.plan, self.step = len(obj["plan"]), 0
            self.planned = dict(msg=self.trunk[-1], raw=own_words(raw))
            if obj.get("mark"):
                await self.mark(obj["mark"])
                steps = steps_of(obj.get("act")) or []
                if steps and steps[0].get("do") == "mark" and any(steps[0].get(k) and steps[0].get(k) == obj["mark"].get(k) for k in ("text", "target")):
                    # written twice, said once
                    obj["act"] = steps = steps[1:]
                    if not steps:
                        return
                if self.missed == 1 and obj["plan"] and not hired and all(a.get("do") == "wait" for a in steps):
                    self.need_slow = "刚才没圈出来"   # the user would be waited for and not see where to click
                    return
            if not obj.get("act"):
                return await self.pause(obj, hired, v)
            steps = steps_of(obj["act"])
            if self.stuck and any(a.get("do") != "mark" for a in steps):   # only talking to the user, until they answer
                self.emit("held", act=obj["act"])
                if not obj.get("mark") and not self.need_words:   # the user would be waited for and not know why
                    self.need_words = True
                    self.need_slow = "刚才的动作没有执行。" + self.halted
                    return
                return await self.rest("waiting")
        else:
            # A report may come with an action, written before the fast layer saw it needed thinking: it is not done.
            steps = steps_of(obj["act"]) if isinstance(obj, dict) and "do" not in obj and obj.get("act") else None
            # Written into one of several steps, it holds for all of them.
            report = isinstance(obj, dict) and (obj.get("report") or next((a["report"] for a in steps or () if a.get("report")), None)
                                                or obj.get("agent") and not awaits(obj) and "要给后台派活或传话")
            if report:
                why = report if isinstance(report, str) else ""
                drafted = bool(steps) or "do" in obj and obj["do"] not in ("report", "stop")
                self.invalid = 0
                self.emit("report", why=why, act=obj if drafted else None)
                self.need_slow = "快层上报：" + why + ("（它写下的动作没有执行）" if drafted else "") + THINK_HINT
                return
            if hired and not steps and "do" not in obj:
                return await self.pause(obj, hired, v)
            if not steps and (not isinstance(obj, dict) or "do" not in obj):
                return self.bad(None)
            self.invalid = 0
            if isinstance(obj.get("step"), int):
                self.step = obj["step"]
            steps = steps or [obj]
            a = steps[0]
            if len(steps) == 1 and a.get("do") in ("report", "stop"):   # the older form
                self.need_slow = "快层上报：" + str(a.get("why") or a.get("reason") or "") + THINK_HINT
                return
        await self.dispatch(steps, v, layer)
        # The slow layer asked to judge the result itself. What went wrong meanwhile is a reason of its own.
        if think and not self.need_slow and steps[0].get("do") not in ("done", "mark"):
            self.emit("think")
            self.need_slow = "上一步的结果由你来看。看明白了就把后面交给快层"

    async def pause(self, obj, hired, v):
        """A slow reply with nothing to do. hired: whom it gave work or a word in the background."""
        asks = self.asked or re.search("[?？]", str((obj.get("mark") or {}).get("text") or ""))
        plan = obj.get("plan", self.plan)
        if not asks and plan and hasattr(self.ex, "awaited") and (ident := self.ex.awaited()):
            return await self.watch(dict(do="wait", agent=ident), v)   # something is to follow once that is done
        if not asks and plan and hired and hasattr(self.ex, "at_work") and self.ex.at_work(hired):
            self.emit("loose_end")   # ended here, what the plan still says would never be done
            self.need_slow = f"{hired} 没写 then，plan 里却还有步骤。它做完后还要你操作界面，就现在单独用 wait 等它；没有就 plan 写 []、act 为 null"
            return
        if self.patient and plan and not (asks or hired or obj.get("mark") or self.silent or self.shared == "agent"):
            self.silent = True   # the user would be waited for and not know why; once is enough, it may insist
            self.emit("loose_end")
            self.need_slow = "上次没写动作，也没对用户说话，plan 里却还有步骤。" + (
                "act 仍为 null，在 mark 里告诉用户卡在哪里并询问" if self.stuck else
                "能接着做，就现在写出 act；真要等用户，包括用户让你先等等，就在 mark 里说一声在等什么")
            return
        # No plan and nothing asked: a question was answered, or the user wanted it to stop. Nor is anything asked of them
        # by words on what came from the background, whatever the plan still says.
        return await self.rest("waiting" if asks or plan and not hired and self.shared != "agent" or not self.patient else "done")

    async def dispatch(self, steps, v, layer):
        """Start what a reply says to do."""
        a, self.silent = steps[0], False
        if len(steps) == 1 and a.get("do") == "wait" and WAITS & set(a):
            return await self.watch(a, v)
        if len(steps) == 1 and a.get("do") in getattr(self.ex, "long_verbs", ()):
            return await self.command(a, v)
        if len(steps) == 2 and a.get("do") == "mark" and steps[1].get("do") == "wait" and WAITS & set(steps[1]):
            await self.mark(a)   # another call in between, and the user's click would come before anything waits for it
            return None if self.missed else await self.watch(steps[1], v)
        if len(steps) > 1 or a.get("do") == "wait":
            return await self.execute_list(steps, v)
        if a.get("do") == "done":
            self.emit("done", layer=layer)
            return await self.rest("done")
        if a.get("do") == "mark":
            # Nothing comes back from a mark, so the fast layer may say the same again and again. It has no way to wait
            # for an answer either: a question said twice is taken as that.
            last = self.trunk[-2] if len(self.trunk) > 1 else {}
            before = parse_json(last["content"]) if last.get("role") == "assistant" else None
            if isinstance(before, dict) and "do" not in before:   # written as an act
                before = (steps_of(before.get("act")) or [None])[0]
            if layer == "fast" and isinstance(before, dict) and before.get("do") == "mark" and before.get("text") == a.get("text"):
                self.emit("said_twice", text=a.get("text"))
                if re.search("[?？]", str(a.get("text") or "")):
                    return await self.rest("waiting")
                self.need_slow = "同一句话快层说了两遍，用户已经看到了，不要再说"
                return
            return await self.mark(a)
        if a.get("do") == "view":
            return await self.reread(a)
        await self.execute(a, v)

    def keeps_plan(self, obj):
        """Whether a slow reply without intent and plan will do: a step after one that failed, with the plan as it was.
        Not once the user spoke or acted, nor when the user has to be asked."""
        if self.replan or self.stuck or not isinstance(obj, dict) or obj.get("report") or "intent" in obj:
            return False
        if isinstance(obj.get("agent"), dict) and hasattr(self.ex, "agent") and "do" not in obj and not obj.get("act"):
            return True
        steps = steps_of(obj["act"]) if "do" not in obj and obj.get("act") else [obj]
        return bool(steps) and all(a.get("do") and a["do"] not in ("report", "stop", "mark") for a in steps)

    def bad(self, why):
        """A reply that cannot be used. Only so many in a row: one that can be used starts the count anew."""
        self.invalid += 1
        self.emit("invalid")
        if self.invalid > MAX_INVALID:
            if self.patient:
                self.invalid, self.broken, self.troubles = 0, "invalid", len(RETRY_S)   # tell the user at once
            else:
                self.status = "invalid"
        elif why:
            self.need_slow = why
        else:
            self.add("user", "上条输出无效：只输出一个 JSON 对象。")

    async def mark(self, m):
        self.emit("mark", target=m.get("target"), text=m.get("text"))
        missed = await self.ex.mark(m)
        if missed:   # the user reads the words but cannot see where, and the model would take it as done
            self.emit("missed", why=missed)
            self.add("user", f"{missed}。用户只看到了字。要指给用户看，就照界面上的完整名称再 mark 一次；不用指就接着做，话不要重说")
            if self.missed:
                self.need_slow = "连着两次没圈出来"
        self.missed = self.missed+1 if missed else 0

    async def reread(self, a):
        """The view action: the current window's view in full, changing nothing on screen."""
        view = await self.ex.view()
        self.emit("act", act=a)
        self.add("user", f"已执行 {json.dumps(a, ensure_ascii=False)}\n当前界面：{self.screen(view, full=True)}")
        self.fresh = True

    async def rest(self, status, **info):
        """Nothing to do until the user speaks again; end if they stay quiet. With a patient session only a finished
        task ends that way: a question or an error stays until the user says something, retries or stops."""
        self.emit("idle", status=status, **info)
        self.idle = status
        mail = status == "waiting" or status == "done" and getattr(self.ex, "mail_urgent", False)
        if status == "done" and not mail:
            self.mail.clear()   # nothing has to be done about what came
        if status == "waiting":
            self.summarize(self.sums()[0])
        if not self.inbox:
            self.resting = True
            try:
                await asyncio.wait_for(self.stirred(status != "error"), None if self.patient and status in ("waiting", "error") else self.idle_s)
                self.asked = status == "waiting" and not self.wake.is_set()
            except asyncio.TimeoutError:
                if not self.speaking and not self.inbox and self.status is None:   # someone mid-sentence is not a quiet user
                    self.status = status
            finally:
                self.resting = False

    async def stirred(self, mail):
        """Until the user does something, or the background has something to tell."""
        woke = [asyncio.ensure_future(e.wait()) for e in (self.wake, self.mail)[:1+mail]]
        try:
            await asyncio.wait(woke, return_when=asyncio.FIRST_COMPLETED)
        finally:
            for w in woke:
                w.cancel()

    def outdated(self, act, v):
        """Whether a reply's action must not start: the user spoke, is speaking or took over since."""
        if self.version != v:   # an utterance arrived after this reply: never act on it
            self.emit("dropped", act=act, v=v)
        elif self.speaking:   # listen mode: the user began talking after this reply; the slow layer decides
            self.kept = json.dumps(act, ensure_ascii=False)
            self.undone = (act if isinstance(act, list) else [act], v, "fast")
            self.emit("kept", act=act, v=v)
        elif self.paused:   # the user took over after this reply was handled (during a mark)
            self.emit("dropped", act=act, v=v)
            self.add("user", f"未执行 {json.dumps(act, ensure_ascii=False)}：用户开始自己操作")
        elif self.covered or self.uncovered:
            self.emit("dropped", act=act, v=v)
            self.add("user", f"未执行 {json.dumps(act, ensure_ascii=False)}：{COVERED}")
        else:
            return False
        return True

    async def do(self, a, v):
        """One action through the executor: (ok, note, terminal)."""
        self.emit("act", act=a, v=v)
        self.doing = a
        ok, note, terminal = await self.ex.act(a, self.words)
        self.doing = None
        if a.get("do") not in READING:
            self.lately = a, time.monotonic()
        self.actions += ok
        self.looks = self.looks+1 if ok and a.get("do") == "look" else self.looks if a.get("do") in READING else 0
        self.emit("acted", ok=ok, note=note)
        return ok, note, terminal

    async def hands_off(self, act, v):
        """After a wait the user may still be using the computer, and the window they are in is theirs: act only once they
        left it to the assistant and their hands rest. False when what was waited on changed again meanwhile; then the
        action, thought of before that, is not done."""
        if not self.shared and not self.left:
            return True
        if self.shared == "agent" or self.left:
            if all(a.get("do") in getattr(self.ex, "free_verbs", ()) for a in (act if isinstance(act, list) else [act])):
                return True   # the computer stays the user's
        lately = time.monotonic()-self.touched < ACTIVE_S
        if self.shared == "agent" and (self.accepted or lately):
            if not self.accepted and not await self.offer(act, v):
                return False
        elif (self.left or lately) and await self.away() and not await self.bar(act, v):
            return False
        self.accepted = None
        if time.monotonic()-self.touched < QUIET_S:
            self.emit("yielding")
        while time.monotonic()-self.touched < QUIET_S and not self.interrupted(v):
            await asyncio.sleep(POLL_MS/1000)
        if self.interrupted(v):   # the step is dropped, see outdated(); whose the computer is stays as it was
            return True
        shared, self.shared, self.left = self.shared, False, False
        touches, self.touches = self.touches, []
        if self.touched <= self.told:
            return True
        if not (await self.ex.drifted() if shared == "pixels" else await self.ex.view() != self.last_view):
            return True
        self.emit("drifted")
        touches = await self.named(touches)
        await self.tell(f"未执行 {json.dumps(act, ensure_ascii=False)}：你看完之后{f'用户又操作了{touch_summary(touches)}，' if touches else ''}画面变了")
        self.need_slow = "等到之后画面又变了"
        return False

    async def execute(self, a, v):
        if not await self.hands_off(a, v) or self.outdated(a, v):
            return
        ok, note, terminal = await self.do(a, v)
        await self.tell(f"{'已执行' if ok else '未执行'} {json.dumps(a, ensure_ascii=False)}：{note}")
        await self.after(ok, note, terminal, a)

    async def execute_list(self, steps, v):
        """Several steps from one reply, in order, with one result at the end. Before each its conditions are checked;
        when one does not hold, or a step fails, the rest is left undone and the slow layer looks again."""
        if not await self.hands_off(steps, v) or self.outdated(steps, v):
            return
        verbs = {"wait", *(getattr(self.ex, "batch_verbs", None) or ())}
        steps = [dict(a) for a in steps]
        if len(steps) > 1 and steps[-1].get("do") == "look" and not {"box", "screen"} & set(steps[-1]):
            steps[-2].setdefault("check", steps.pop().get("detail") or True)   # to look once done is what check is for
        checks = [c for a in steps if (c := a.pop("check", None))]   # one result, so one picture, once all is done
        if checks:
            steps[-1]["check"] = checks[-1]
        lines, cut, ok, note, terminal = [], None, True, "", False
        if hasattr(self.ex, "begin"):
            # Only what may run: judging a step that will be cut anyway costs a call.
            fit = next((i for i, a in enumerate(steps) if a.get("do") not in verbs), len(steps))
            await self.ex.begin(steps[:min(fit, MAX_BATCH)])
        i = 0
        for i, a in enumerate(steps):
            if i:
                await asyncio.sleep(STEP_GAP_S)
                cut = self.interrupted(v) or self.overdue() or (await self.ex.intruder() if hasattr(self.ex, "intruder") else None)
            if not cut:
                if i >= MAX_BATCH:
                    cut = f"超过一次最多 {MAX_BATCH} 步"
                elif a.get("do") not in verbs:
                    cut = f"{a.get('do')} 不能放在列表里，要单独做"
                elif WAITS & set(a):
                    cut = "带 until、run 或 agent 的 wait 不能放在列表里，要单独做"
                elif a["do"] != "wait" and self.actions >= self.max_actions:
                    cut = "动作数到了上限"
            if cut:
                break
            ok, note, terminal = await (self.wait(a, v) if a["do"] == "wait" else self.do(a, v))
            lines.append(f"第 {i+1} 步{'已执行' if ok else '未执行'} {json.dumps(a, ensure_ascii=False)}：{note}")
            if not ok or terminal:
                i += 1
                break
        else:
            i += 1
        if hasattr(self.ex, "finish"):
            self.ex.finish()
        if i < len(steps):
            rest = f"第 {i+1} 步" if i+1 == len(steps) else f"第 {i+1}–{len(steps)} 步"
            why = cut or (f"第 {i} 步没做成" if not ok else "任务已提交")
            lines.append(f"{rest}未执行：{why}")
            self.emit("cut", at=i+1, steps=len(steps), why=why)
        await self.tell("\n".join(lines))
        if cut and not self.interrupted(v):
            self.need_slow = f"动作列表从第 {i+1} 步起没有执行：{cut}"
            return
        await self.after(ok, note, terminal, a)

    def interrupted(self, v, onset=True):
        """What the user did since the reply that stops the steps still to come; None for nothing."""
        if self.status is not None:
            return "用户停止了任务"
        if self.paused:
            return "用户开始自己操作"
        if onset and (self.covered or self.uncovered):
            return COVERED
        return "用户开始说话" if onset and self.speaking or self.version != v else None

    async def wait(self, a, v):
        """The wait step: at least this long, cut short by the user. (ok, note, terminal) as for an action."""
        s = a.get("s")
        if isinstance(s, bool) or not isinstance(s, (int, float)) or not 0 < s <= MAX_WAIT_S:
            return False, f"s 要写大于 0、不超过 {MAX_WAIT_S} 的秒数", False
        start = time.monotonic()
        while (left := s - (time.monotonic()-start)) > 0 and not self.interrupted(v):
            await asyncio.sleep(min(left, POLL_MS/1000))
        took = time.monotonic()-start
        self.emit("waited", s=s, ms=round(1000*took))
        return True, f"等了 {took:.1f} 秒", False

    async def watch(self, a, v):
        """The wait step with a condition: the executor watches for it, with no model call, while the user may use the
        computer. The user's words, a stop and a message from the background cut it short. Whatever ended it is news, so
        the slow layer goes on from there."""
        if self.outdated(a, v):
            return
        said = json.dumps(a, ensure_ascii=False)
        if not hasattr(self.ex, "wait_until"):
            ok, note, end = False, "这里只能等固定秒数", None
        else:
            self.emit("watching", act=a)
            self.ex.noticed = lambda on: self.emit("noticed", on=on)
            self.ex.handled = lambda: self.touched > self.told
            self.summarize(self.sums()[0])
            self.shared = "agent" if "agent" in a or self.shared == "agent" else "view" if "run" in a else "pixels"
            self.touches = []
            start = time.monotonic()
            # An onset alone changes nothing on screen and may be a noise: only the words end the wait.
            ok, note, end = await self.ex.wait_until(a, lambda: self.interrupted(v, onset=False) or self.mailed() is not None)
            self.emit("watched", end=end, note=note, ms=round(1000*(time.monotonic()-start)))
        touches, self.touches = await self.named(self.touches), []
        if end in ("met", "already", "moving"):
            if end == "met":
                self.calls = self.actions = 0
            what = "等到了"
        else:
            what = "没等到"
        await self.tell(f"{'已执行' if ok else '未执行'} {said}：{note}"
                        + (f"\n等的时候用户操作过{touch_summary(touches)}" if touches else ""),
                        still=end == "met" and a.get("until") == "change")
        self.told = time.monotonic()
        if ok and end != "stopped":
            self.fails, self.looks = 0, 0
            self.need_slow = f"等待结束（{what}）"
        elif not ok:
            self.shared = False
            await self.after(ok, note, False, a)

    async def command(self, a, v):
        """An action of the executor's that takes a while and needs neither screen nor hands, such as a command: the user
        may use the computer meanwhile. Their words or a stop end the waiting for it, not the thing itself."""
        if not await self.hands_off(a, v) or self.outdated(a, v):
            return
        self.emit("act", act=a, v=v)
        self.doing, self.shared, self.touches = a, "agent" if self.shared == "agent" else "view", []
        more = dict(leave=self.overdue) if hasattr(self.ex, "mail_since") else {}
        ok, note, info = await self.ex.run(a, self.words, lambda words=True: self.may_start(v, words),
                                           lambda: self.interrupted(v, onset=False), **more)
        self.doing, self.looks, self.lately = None, 0, (a, time.monotonic())
        self.actions += ok
        self.emit("acted", ok=ok, note=note, **info)
        touches, self.touches = await self.named(self.touches), []
        await self.tell(f"{'已执行' if ok else '未执行'} {json.dumps(a, ensure_ascii=False)}：{note}"
                        + (f"\n这期间用户操作过{touch_summary(touches)}" if touches else ""))
        self.told = time.monotonic()
        if info.get("void"):   # the user cut in before it began: no failure
            return
        if ok and info.get("left"):
            self.need_slow = "命令还没跑完，转到了后台。看情况等它，或者先做别的"
        flop = self.flop
        await self.after(ok, note, False, a)
        if ok and info.get("code"):   # it ran, so that is no failed action; the fast layer once ran one like that six times
            which = a.get("command"), a.get("cwd")
            n = flop[1]+1 if flop and flop[0] == which else 1
            self.flop = which, n
            again = f"同一条命令连着 {n} 次都失败，再跑也一样"
            if n >= MAX_FAILS:
                self.halt(again, "向用户说明卡在哪里并询问")
            elif n > 1:
                self.need_slow = f"{again}。看清报错的原因，改命令，或换别的办法" + THINK_HINT

    async def may_start(self, v, words=True):
        """Whether what was decided for version v may begin now. words: what the user said since counts against it, so
        whoever is speaking or typing is heard out first."""
        while words and (self.speaking or self.typing) and self.status is None and self.version == v:
            await asyncio.sleep(POLL_MS/1000)
        return self.status is None and (self.version == v or not words)

    async def tell(self, said, still=False):
        """Write the result of what was just done, with the settled view and any pictures, into the trunk. still: the
        screen is known to have come to rest."""
        view = await self.settle(still)
        text = f"{said}\n当前界面：{self.screen(view)}"
        # An executor that sees pixels may attach screenshots (data URIs, one or a list) to the result; they stay in the
        # trunk.
        pictures = await self.ex.picture() if hasattr(self.ex, "picture") else None
        pictures = [pictures] if isinstance(pictures, str) else list(pictures or [])
        # ... and say where the picture changed, for windows whose view tells little (after picture(): it may refer to it).
        if hasattr(self.ex, "changes"):
            text += await self.ex.changes()
        for p in pictures:
            self.pictured(p)
        self.add("user", [dict(type="text", text=text), *(dict(type="image_url", image_url=dict(url=p)) for p in pictures)]
                 if pictures else text)
        self.fresh = True

    def halt(self, why, say):
        """Nothing more is done until the user answers. say: what they are to be told."""
        self.stuck, self.need_words = True, False
        self.need_slow = self.halted = f"{why}。先停下：照完整格式写，在 mark 里{say}，act 为 null"

    def failed(self, a):
        """Counts a failed action. How often the same thing failed since the user last spoke."""
        self.fails += 1
        what = subject(a)
        tried = next((t for t in self.tries if alike(t[0], what)), None)
        if tried is None:
            self.tries.append(tried := [what, 0])
        tried[0], tried[1] = what, tried[1]+1
        return tried[1]

    async def after(self, ok, note, terminal, a):
        """What the outcome of the last action a means for the next call."""
        if not ok and (self.paused or self.covered or self.uncovered):   # cut short by the user's takeover (see hold()) or by Windows: not the model's failure
            return
        if not ok:
            times = self.failed(a)
            self.need_slow = "动作未执行：" + str(note)
            blocked = str(note).startswith(BLOCKED)
            said_no = blocked and SAID_NO in str(note)
            self.refused += said_no
            if said_no and self.refused > 1:   # so that it does not try one way after another
                self.halt(self.need_slow, "说明哪些做了、哪些没有做，问用户接下来怎么办")
            elif said_no:
                self.need_slow += ("。用户刚拒绝了这一步：不要再试，不要换别的办法做成它，也不要再问。不受影响的部分接着做，要靠这一步的不做；"
                                   "没有别的可做，就在 mark 里说一句什么没有做，act 为 null、plan 写 []")
            elif blocked or times >= MAX_FAILS or self.fails >= MAX_ROW:
                self.halt(self.need_slow, "向用户说明卡在哪里并询问")
            elif times == 2:
                self.need_slow += "。同一个目标已经两次没做成，不要再用同样的办法试：换一条路，比如菜单、右键菜单、快捷键、输入框" + THINK_HINT
            return
        if a.get("do") not in READING:
            self.flop = None
            self.fails, what = 0, subject(a)
            self.tries = [t for t in self.tries if not alike(t[0], what)]
        elif self.looks >= MAX_LOOKS:
            self.halt(f"连续看了 {self.looks} 次图，什么都没做", "向用户说明卡在哪里并询问")
        elif self.looks >= LOOKS:
            self.need_slow = (f"连续看了 {self.looks} 次图，还没有动手。看不准的地方再看也一样：照现有的图做下一步，做完看结果再改，"
                              "或换一个不用在图上量位置的办法。只有还有没看过的内容要读时才接着看")
        if terminal:
            self.emit("done", layer="act")
            await self.rest("proposed")

    async def settle(self, still=False):
        """Wait until the view stays unchanged for SETTLE_MS, or FIRST_MS while nothing changed (capped); an utterance
        cuts the wait short. An executor that sees pixels also tells whether they moved since its last look (motion()),
        for windows the view says little of."""
        await self.clear()
        start = last = time.monotonic()
        changed = False
        prev = await self.ex.view()
        if still:
            return prev
        while 1000*(time.monotonic()-start) < SETTLE_CAP_MS and not self.inbox:
            await asyncio.sleep(POLL_MS/1000)
            if await self.clear():
                start = last = time.monotonic()
            cur = await self.ex.view()
            moved = await self.ex.motion() if hasattr(self.ex, "motion") else False
            now = time.monotonic()
            if cur != prev or moved:
                prev, last, changed = cur, now, True
            elif 1000*(now-last) >= (SETTLE_MS if changed else FIRST_MS):
                break
        return prev
