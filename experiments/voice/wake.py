"""Whether words heard are meant for the assistant: asked while no task runs, and during one while the caret is in our
empty input box. Only the words are sent, never the screen.

  python wake.py --run [--busy] [--model NAME|main] [--rounds 3] [--conc 6]     try wake.tsv on the quick or the main model

--busy: wake-busy.tsv instead, what is heard during a task, which its last column names.

.env: QWEN_API_KEY and QWEN_API_URL (the part before /chat/completions). Without them the main model judges.
"""
import argparse
import asyncio
import json
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
QUICK = "qwen4-35b-a3b"
SYSTEM = """你是电脑助手的“听筒”。助手能替用户操作这台电脑，也能回答问题。麦克风一直开着，现在没有任务在进行。下面是刚听到、由程序自动识别的话，可能有同音错字、漏字，也可能因停顿分成几行。判断它是不是对助手说的，只输出一个字：是 或 否。

- 是：要在电脑上做一件事，或在问电脑、软件、屏幕上的内容，或接着上一个任务往下说。话没说全、有错字，但看得出是这类意思，也算。
- 否：和别人聊天、打电话，自言自语或感叹，视频、歌曲里的人声，语气词，以及叫别人做电脑以外的事。
- 提到电脑或软件，但只是在议论，没有要求也没有提问，是否。
- 拿不准时看有没有要助手做或回答的事：有就是，没有就否。"""
BUSY = SYSTEM.replace("现在没有任务在进行", "助手正在做一个任务").replace(
    "或接着上一个任务往下说", "或在改正、补充、叫停、催促、问起正在做的任务")


def messages(texts, last=None, task=None):
    """texts: what was heard, in order. last: the task that just ended, if any, as (what was asked, what was answered).
    task: what was asked, where it is still being done."""
    before = f"正在做的任务：用户说「{task}」\n" if task else f"上一个任务：用户说「{last[0]}」，助手最后说「{last[1] or '（没有说话）'}」\n" if last else ""
    return [dict(role="system", content=BUSY if task else SYSTEM), dict(role="user", content=before+"听到：\n"+"\n".join(texts))]


async def addressed(calls, texts, last=None, task=None):
    """True or False, or None if no model gave an answer. calls: call(messages) -> text, tried in order."""
    for call in calls:
        try:
            reply = (await call(messages(texts, last, task))).strip()
        except Exception:
            continue
        if reply[:1] in ("是", "否"):
            return reply[0] == "是"
    return None


def chat(client, url, key, model, **extra):
    async def call(msgs):
        r = await client.post(url+"/chat/completions", headers={"Authorization": "Bearer "+key},
                              json=dict(model=model, messages=msgs, temperature=0, max_tokens=300, **extra))
        r.raise_for_status()
        body = r.json()
        call.usage.append(body.get("usage") or {})
        return body["choices"][0]["message"]["content"] or ""
    call.usage = []
    return call


def from_env(client, model=QUICK):
    """The calls to try in order: the quick model if there is one, then the main one."""
    sys.path.insert(0, str(HERE.parent/"real"))
    import run as real
    env = {}
    for line in (real.ROOT/".env").read_text(encoding="utf-8-sig").splitlines():
        name, _, value = line.partition("=")
        env[name.strip()] = value.strip().strip("\"'")
    calls = [chat(client, real.URL.removesuffix("/chat/completions"), real.get_key(), real.MODEL,
                  thinking=dict(type="disabled"))]
    url, key = env.get("QWEN_API_URL"), env.get("QWEN_API_KEY")
    if url and key:
        # Left on, thinking writes far more than the one word asked for.
        calls.insert(0, chat(client, url.rstrip("/"), key, model, enable_thinking=False))
    return calls


async def trials(a):
    import httpx
    rows = [line.split("\t") for line in (HERE/("wake-busy.tsv" if a.busy else "wake.tsv")).read_text("utf8").splitlines() if line]
    gate, spent = asyncio.Semaphore(a.conc), []

    async with httpx.AsyncClient(timeout=20, follow_redirects=False, trust_env=False) as client:
        # One model only: a fallback would hide what it gets wrong.
        call = from_env(client)[-1] if a.model == "main" else from_env(client, a.model)[0]

        async def one(row):
            last = tuple(row[2].split("|")) if len(row) > 2 and not a.busy else None
            async with gate:
                t = time.perf_counter()
                got = await addressed([call], row[1].split("/"), last, row[2] if a.busy else None)
                spent.append(time.perf_counter()-t)
            return got
        got = await asyncio.gather(*(one(row) for _ in range(a.rounds) for row in rows))
    for want in "是否":
        mine = [(row, got[i::len(rows)]) for i, row in enumerate(rows) if row[0] == want]
        print(want, sum(g is (want == "是") for _, gs in mine for g in gs), "/", len(mine)*a.rounds)
        for row, gs in mine:
            if any(g is not (want == "是") for g in gs):
                print("   ", row[1:], gs)
    spent.sort()
    print("seconds: median", round(spent[len(spent)//2], 2), "max", round(spent[-1], 2))
    print("tokens:", json.dumps({k: sum(u.get(k) or 0 for u in call.usage) for k in (
        "prompt_tokens", "prompt_cache_hit_tokens", "completion_tokens")}))


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("--run", action="store_true", required=True)
    p.add_argument("--busy", action="store_true")
    p.add_argument("--model", default=QUICK)
    p.add_argument("--rounds", type=int, default=3)
    p.add_argument("--conc", type=int, default=6)
    sys.stdout.reconfigure(encoding="utf-8")
    asyncio.run(trials(p.parse_args()))
