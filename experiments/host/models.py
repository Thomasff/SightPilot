"""Requests to an OpenAI-compatible model address, each noted for the usage figures (docs/usage-stats.md)."""
import json
import time
from urllib.parse import urlsplit

FAST_TOKENS = SLOW_TOKENS = 4000
WORK_TOKENS = 16000
MADE_UP = "\n用户"   # how a turn of the user begins that the model writes itself after its action; in JSON a line break is escaped


def counts(usage):
    """One provider's usage fields as ours; None for what it does not tell."""
    u = usage or {}
    cached = u.get("prompt_cache_hit_tokens")
    if cached is None:
        cached = (u.get("prompt_tokens_details") or {}).get("cached_tokens")
    return dict(input=u.get("prompt_tokens"), cached=cached, output=u.get("completion_tokens"),
                reasoning=(u.get("completion_tokens_details") or {}).get("reasoning_tokens"))


def pictures(messages):
    return sum(p.get("type") == "image_url" for m in messages if isinstance(m["content"], list) for p in m["content"])


def purpose_of(messages):
    """What the main loop asks a call for, from its last message (see core.Session.ask and review)."""
    last = messages[-1]["content"]
    last = last if isinstance(last, str) else ""
    return "slow" if last.startswith("【慢层】") else "fast" if last.startswith("【快层】") else \
        "compact" if last.startswith("【总结】") else "review"


def asked(host, think, max_tokens, effort=None):
    """What to add to a request. Every service has its own word for thinking, and may refuse one it does not know, or a
    limit or a temperature under this name: one we do not know gets none of them. As app/src/Core/ModelClient.cs."""
    more = {}
    if host.endswith("deepseek.com"):
        more = dict(thinking=dict(type="enabled" if think else "disabled"), **(dict(reasoning_effort=effort) if think else {}))
    elif host.endswith("aliyuncs.com"):
        more = dict(enable_thinking=think)
    if more:
        more.update(max_tokens=max_tokens, **({} if think else dict(temperature=0)))
    return more


def sent(body):
    """As json= of httpx would send it, but that fails on half an emoji, which windows and models do write."""
    return json.dumps(body, ensure_ascii=False, separators=(",", ":"), allow_nan=False).encode("utf8", "replace")


def after(headers):
    """Seconds the service asks to wait before the next request; None if it does not say, or tells a date instead."""
    s = headers.get("retry-after", "")
    return int(s) if s.isdecimal() else None


class Model:
    """One address with its key and model name. note(record) hears of every request."""

    def __init__(self, client, url, key, name, note=lambda r: None):
        url = url.rstrip("/")
        self.url = url if url.endswith("/chat/completions") else url + "/chat/completions"
        self.client, self.name, self.note = client, name, note
        self.headers = {"Authorization": "Bearer "+key, "Content-Type": "application/json"}

    async def ask(self, messages, think, sink=None, purpose=None):
        """As core.Session wants it: dict(raw, finish, ms, usage). A failure is a reply too: finish "http-503" or
        "network:ReadTimeout", without raw, and after, see after()."""
        off, purpose = think == "off", purpose or purpose_of(messages)
        body = dict(model=self.name, messages=messages, stream=True, stream_options=dict(include_usage=True),
                    **asked(urlsplit(self.url).hostname or "", not off, FAST_TOKENS if off else SLOW_TOKENS, think))
        if off and purpose in ("slow", "fast") and "max_tokens" in body:   # not with thoughts, which may well speak of the user
            body["stop"] = [MADE_UP]
        at, start, first = round(1000*time.time()), time.perf_counter(), None
        text, finish, usage, result, error, wait = [], None, None, "cut", None, None
        try:
            async with self.client.stream("POST", self.url, content=sent(body), headers=self.headers) as r:
                if r.status_code != 200:
                    finish, result, error, wait = f"http-{r.status_code}", "error", str(r.status_code), after(r.headers)
                else:
                    async for line in r.aiter_lines():
                        if not line.startswith("data:") or line[5:].strip() == "[DONE]":
                            continue
                        b = json.loads(line[5:])
                        if b.get("error"):
                            finish = "network:stream"
                            break
                        usage = b.get("usage") or usage
                        for c in b.get("choices") or ():
                            d = c.get("delta") or {}
                            if first is None and (d.get("content") or d.get("reasoning_content")):
                                first = time.perf_counter()
                            text.append(d.get("content") or "")
                            if sink is not None:
                                sink.append(text[-1])
                            finish = c.get("finish_reason") or finish
                    if finish in (None, "insufficient_system_resource"):   # cut off, by the line or by the service
                        finish = "network:incomplete"
                    result = "ok"
                    if finish.startswith("network:"):
                        text, result, error = [], "error", finish.removeprefix("network:")
        except Exception as err:   # not a cancelled call: that goes on up, noted as cut
            text, finish, result, error = [], "network:"+type(err).__name__, "error", type(err).__name__
        finally:
            ms = round(1000*(time.perf_counter()-start))
            self.note(dict(at=at, purpose=purpose, host=urlsplit(self.url).hostname, model=self.name,
                           **counts(usage), images=pictures(messages),
                           firstMs=round(1000*(first-start)) if first else None, ms=ms, result=result, error=error))
        return dict(raw="".join(text), finish=finish, ms=ms, usage=usage, after=wait)

    async def chat(self, messages, tools, max_tokens=WORK_TOKENS, purpose="work", think="high"):
        """One turn of a worker, thinking and with tools: dict(message, finish, ms, usage, broken). message goes back as it
        is, thoughts included, or the service refuses what follows; broken has the ids of calls whose arguments were no
        JSON object, {} now. A failure has no message and a finish as from ask(), or "content_filter"."""
        host = urlsplit(self.url).hostname or ""
        body = dict(model=self.name, stream=True, stream_options=dict(include_usage=True), **asked(host, True, max_tokens, think))
        if tools:
            body.update(tools=tools)
        own = host.endswith("deepseek.com")   # the only one that takes its thoughts back
        body.update(messages=messages if own else [{k: v for k, v in m.items() if k != "reasoning_content"} for m in messages])
        at, start, first = round(1000*time.time()), time.perf_counter(), None
        text, thoughts, calls, finish, usage, result, error = [], [], {}, None, None, "cut", None
        try:
            async with self.client.stream("POST", self.url, content=sent(body), headers=self.headers) as r:
                if r.status_code != 200:
                    finish = f"http-{r.status_code}"
                else:
                    async for line in r.aiter_lines():
                        if not line.startswith("data:") or line[5:].strip() == "[DONE]":
                            continue
                        b = json.loads(line[5:])
                        if b.get("error"):
                            finish = "network:stream"
                            break
                        usage = b.get("usage") or usage
                        for c in b.get("choices") or ():
                            d = c.get("delta") or {}
                            if first is None and (d.get("content") or d.get("reasoning_content") or d.get("tool_calls")):
                                first = time.perf_counter()
                            text.append(d.get("content") or "")
                            thoughts.append(d.get("reasoning_content") or "")
                            for part in d.get("tool_calls") or ():
                                # Some leave the index out; then an id tells that another one begins.
                                i = part.get("index")
                                i = i if i is not None else len(calls) if part.get("id") or not calls else len(calls)-1
                                call, f = calls.setdefault(i, dict(id="", name="", arguments="")), part.get("function") or {}
                                call["id"] = call["id"] or part.get("id") or ""
                                call["name"] = call["name"] or f.get("name") or ""
                                call["arguments"] += f.get("arguments") or ""
                            finish = c.get("finish_reason") or finish
                    if finish is None:   # the line was cut, or this is no model
                        finish = "network:incomplete"
            failed = finish.startswith(("http-", "network:")) or finish in ("content_filter", "insufficient_system_resource")
            result, error = ("error", finish.removeprefix("http-").removeprefix("network:")) if failed else ("ok", None)
        except Exception as err:   # as in ask()
            failed, finish, result, error = True, "network:"+type(err).__name__, "error", type(err).__name__
        finally:
            ms = round(1000*(time.perf_counter()-start))
            self.note(dict(at=at, purpose=purpose, host=host, model=self.name, **counts(usage), images=pictures(messages),
                           firstMs=round(1000*(first-start)) if first else None, ms=ms, result=result, error=error))
        if failed:
            return dict(message=None, finish=finish, ms=ms, usage=usage)
        message, broken = dict(role="assistant", content="".join(text)), []
        if any(thoughts):
            message["reasoning_content"] = "".join(thoughts)
        for i, c in sorted(calls.items()):
            c["id"] = c["id"] or f"call_{i}"
            try:
                fine = isinstance(json.loads(c["arguments"].strip() or "{}"), dict)
            except ValueError:
                fine = False
            if not fine:
                broken.append(c["id"])
            message.setdefault("tool_calls", []).append(dict(id=c["id"], type="function", function=dict(
                name=c["name"], arguments=c["arguments"] if fine and c["arguments"].strip() else "{}")))
        return dict(message=message, finish=finish, ms=ms, usage=usage, broken=broken)
