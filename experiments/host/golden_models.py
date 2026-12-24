"""What Python makes of made-up answers of a model service, for the C# core to be checked against (app/src/AgentTests): the
requests it sends, how it puts a streamed reply together, and what it calls the failures. The service is a server of its own on
this computer. Run it again whenever models.py changes.
python golden_models.py [seed] [folder]"""
import asyncio
import base64
import gzip
import json
import queue
import random
import socket
import struct
import sys
import threading
import zlib
from pathlib import Path
from urllib.parse import urlsplit

import httpx

import models as M

sys.path.append(str(Path(__file__).resolve().parents[1]/"voice"))
import wake  # noqa: E402

OUT = Path(sys.argv[2]) if len(sys.argv) > 2 else Path(__file__).resolve().parents[2]/"app/src/AgentTests/golden"
SHORT, LONG = 0.5, 30   # seconds a client waits: where the server falls silent, and everywhere else
CASES = 1200
TEXTS = ["好", "a", "", " ", "😀", "\ud83d", "\ude00", "{\"do\":", "\"click\"}", "\n", "\t", "\r\n", "\\", "\"", "/", "\x00", "\x1f", "\x7f", "é", "²", "\ufeff", "\ufffd", "𠀀", "<b>&'+", "行一\n行二"]
BREAKS = ["\u2028", "\u2029", "\x85"]   # raw in JSON they are allowed, and end a line all the same
ODD = [0, 1, 1.5, True, False, None, "", "x", [], ["x"], {}, {"a": 1}]
SHOWN = ("accept", "accept-encoding", "authorization", "content-length", "content-type", "user-agent")


def plain(r):
    """Functions without a service."""
    def text():
        return "".join(r.choice(TEXTS+BREAKS) for _ in range(r.randint(0, 5)))

    def value(depth=0):
        k = r.random()
        if k < 0.45 or depth > 3:
            return text()
        if k < 0.7:
            return r.choice([0, -1, 7, 10**20, 0.0, -0.0, 1.0, 1.5, 1e16, 1e22, 1e-5, 0.1, 123456789.125, True, False, None, 1e300, 5e-324])
        if k < 0.71:
            return r.choice([float("nan"), float("inf"), float("-inf")])
        if k < 0.85:
            return [value(depth+1) for _ in range(r.randint(0, 3))]
        return {text(): value(depth+1) for _ in range(r.randint(0, 3))}

    def said():
        lead = r.choice(["【慢层】", "【快层】", "【总结】", "", "慢层", " 【快层】", "【慢层"])
        return r.choice([lead+text(), [dict(type="text", text=lead), dict(type="image_url", image_url=dict(url="data:x"))], None,
                         [dict(type=r.choice(["text", "image_url"])) for _ in range(r.randint(0, 4))]])

    def figures():
        few = lambda *names: {n: r.choice([0, 5, 123, None]) for n in names if r.random() < 0.6}   # noqa: E731
        u = few("prompt_tokens", "completion_tokens", "prompt_cache_hit_tokens", "total_tokens")
        for n, inside in (("prompt_tokens_details", "cached_tokens"), ("completion_tokens_details", "reasoning_tokens")):
            if r.random() < 0.6:
                u[n] = r.choice([None, few(inside), few(inside), {}])
        return r.choice([u, u, u, u, None, {}])
    hosts = ["api.deepseek.com", "deepseek.com", "notdeepseek.com", "deepseek.com.cn", "dashscope.aliyuncs.com", "x.aliyuncs.com", "api.example.com", "", "localhost"]
    urls = ["https://api.deepseek.com", "https://API.DeepSeek.com/v1", "http://127.0.0.1:8080/v1", "http://[::1]:8080/v1", "http://localhost", "api.example.com/v1", "api.example.com:8080/v1",
            "localhost:11434/v1", "", "https://例子.com/v1", "https://a.b/chat/completions?x=1", "http://a_b.example.com:1/", "ftp://x.com/v1"]
    waits = ["", "0", "20", "120", "007", "-1", "1.5", "+5", "x", "Wed, 21 Oct 2026 07:28:00 GMT", "1, 2"]
    asks = [["host", u] for u in urls]+[["after", w] for w in waits]
    asks += [["asked", h, t, n, e] for h in hosts for t in (True, False) for n, e in ((4000, "low"), (16000, None), (1, "high"))]
    for _ in range(1500):
        k = r.random()
        asks.append(["sent", value()] if k < 0.6 else ["counts", figures()] if k < 0.8 else [r.choice(["purpose", "pictures"]), [dict(role="user", content=said()) for _ in range(r.randint(1, 3))]])

    def answer(q):
        kind, *a = json.loads(json.dumps(q))   # two halves of an emoji side by side become one, as in whoever reads this
        if kind == "sent":
            try:
                return M.sent(a[0]).decode("utf8")
            except ValueError as e:
                return dict(fails=type(e).__name__)
        return dict(host=lambda u: urlsplit(u).hostname, after=lambda w: M.after(httpx.Headers({"Retry-After": w} if w else {})), asked=M.asked, counts=M.counts,
                    purpose=M.purpose_of, pictures=M.pictures)[kind](*a)
    return [[q, answer(q)] for q in asks]


def judged():
    """What is asked about words that were heard."""
    asks = [dict(texts=t, last=l, task=k) for t in ([], ["点 A"], ["帮我把", "第二行删掉"], ["😀\n", ""]) for l in (None, ["删掉", "好了"], ["删掉", ""], ["", ""]) for k in (None, "", "做事")]
    return [[q, wake.messages(**q)] for q in asks]


def stream(r):
    """An answer as services write it, more or less."""
    bad = r.choice([0, 0, 0, 0.02, 0.1])
    text = lambda: "".join(r.choice(TEXTS) for _ in range(r.randint(0, 3)))   # noqa: E731
    odd = lambda x: r.choice(ODD) if r.random() < bad else x   # noqa: E731
    lines, ids, whole = [], 0, r.random() < 0.5
    calls = [dict(id=f"c{i}" if r.random() < 0.9 else "", name=r.choice(["run", "read", "写"]), args=r.choice(['{"a": 1}', "{}", "", " ", "[1]", '{"a":', '"x"', '{"路径": "C:\\\\a"}', "null", ' {"a": 1} ', '{"a": NaN}']))
             for i in range(r.choice([0, 0, 1, 2, 3]))]
    indexed = r.random() < 0.75

    def chunk(delta, finish=None, **more):
        c = {}
        if delta is not ...:
            c["delta"] = delta
        if finish is not None or r.random() < 0.5:
            c["finish_reason"] = finish
        return dict(id="x", choices=odd([odd(c)]), **more)
    if r.random() < 0.5:
        lines.append(chunk(dict(role="assistant", content=r.choice(["", None]))))
    for _ in range(r.randint(0, 3)):
        lines.append(chunk(dict(reasoning_content=odd(text()), **r.choice([{}, dict(content=None)]))))
    for _ in range(r.randint(0, 4)):
        lines.append(chunk(odd(dict(content=odd(text())))))
    for i, c in enumerate(calls):
        head = dict(id=c["id"], type="function", function=dict(name=c["name"], arguments=c["args"] if whole else ""))
        if indexed:
            head["index"] = i if r.random() < 0.97 else r.choice([None, 7, 0])
        if r.random() < 0.1:
            head.pop(r.choice(["id", "function"]))
        lines.append(chunk(dict(tool_calls=odd([odd(head)]))))
        for part in () if whole else [c["args"][k:k+3] for k in range(0, len(c["args"]), 3)]:
            lines.append(chunk(dict(tool_calls=[dict(**(dict(index=i) if indexed else {}), function=odd(dict(arguments=part)))])))
    if r.random() < 0.9:
        lines.append(chunk(r.choice([{}, None, ...]), r.choice(["stop"]*6+["tool_calls", "length", "content_filter", "insufficient_system_resource", "network:x", "http-x", ""]) if r.random() > bad else r.choice(ODD)))
    if r.random() < 0.05:
        lines.insert(r.randint(0, len(lines)), dict(error=r.choice([dict(message="x"), "x", None, {}])))
    if r.random() < 0.7:
        u = dict(prompt_tokens=10, completion_tokens=3, prompt_tokens_details=dict(cached_tokens=4))
        lines.append(dict(choices=r.choice([[], None]), usage=odd(u)))
        if r.random() < 0.2:
            lines.insert(0, dict(choices=[], usage=r.choice([None, dict(prompt_tokens=1)])))
    raw, end = r.random() < 0.5, r.choice(["\n\n", "\n\n", "\n\n", "\r\n\r\n", "\n", "\r", "\r\r"])
    out = []
    for x in lines:
        s = json.dumps(x, ensure_ascii=not raw, separators=r.choice([None, (",", ":")]))
        if raw and r.random() < 0.02:
            s = s.replace("x", "x"+r.choice(BREAKS), 1)
        if r.random() < bad/3:
            s = s[:r.randint(0, len(s))]
        out.append(r.choice(["data: ", "data: ", "data: ", "data:", "data:  \t"])+s)
        if r.random() < 0.05:
            out.append(r.choice([": keep-alive", "event: x", "", "data", " data: {", "id: 5", "data: [DONE]", "data:  [DONE] "]))
    if r.random() < 0.8:
        out.append("data: [DONE]")
    return "".join(o+end for o in out[:-1])+(out[-1]+r.choice([end, end, ""]) if out else "")


def scenario(r):
    """How the server answers one request."""
    text = stream(r)
    body = text.encode("utf8", "replace")
    s = dict(status=200, headers={"Content-Type": "text/event-stream"}, framing=r.choice(["length", "chunked", "close"]), end="ok", limit=LONG)
    k = r.random()
    if k < 0.06:
        s.update(status=r.choice([400, 401, 402, 403, 404, 422, 429, 429, 500, 502, 503, 201, 302, 307]))
        if r.random() < 0.6:
            s["headers"]["Retry-After"] = r.choice(["20", "0", "Wed, 21 Oct 2026 07:28:00 GMT", "x"])
        if s["status"] in (302, 307):
            s["headers"]["Location"] = "/elsewhere"
        body = r.choice([b"", b'{"error":{"message":"no"}}', b"x"*20000])
    elif k < 0.09:
        body = r.choice([b"", b"<html>sign in</html>", b'{"choices":[{"message":{"content":"x"}}]}', b"\xff\xfe", b"data: \xff\xe5\n\n", "\ufeff".encode("utf8")+body])
    elif k < 0.13:
        name, data = r.choice([("gzip", gzip.compress(body)), ("deflate", zlib.compress(body)), ("gzip", body or b"x")])
        s["headers"]["Content-Encoding"], body = name, data
    elif k < 0.17:
        s["headers"]["Content-Type"] = r.choice(["text/event-stream; charset=utf-8", 'text/event-stream; charset="UTF-8"', "text/event-stream;charset=gbk", "text/plain; charset=latin-1",
                                                 "text/plain; charset=iso-8859-1", "text/plain; charset=us-ascii", "text/plain; charset=nonsense", "x"])
        if "gbk" in s["headers"]["Content-Type"]:
            body = text.encode("gbk", "replace")
    elif k < 0.27:
        s["end"] = r.choice(["cut", "cut", "reset", "silent"])
        if s["framing"] == "close" and s["end"] == "cut":
            s["framing"] = "chunked"
        body = body[:r.randint(0, len(body))]
        if s["end"] == "silent":
            s["limit"] = SHORT
    elif k < 0.29:
        s["end"] = r.choice(["mute", "gone", "reset at once", "garbage"])   # not even a first line
        if s["end"] == "mute":
            s["limit"] = SHORT
    cuts = sorted(r.randint(0, len(body)) for _ in range(r.randint(0, 6))) if len(body) < 9000 else []
    s["pieces"] = [base64.b64encode(body[a:b]).decode() for a, b in zip([0, *cuts], [*cuts, len(body)]) if a < b]
    return s


async def play(reader, writer, scenarios, got):
    """One connection. The path of a request says which scenario it is."""
    def reset():
        writer.get_extra_info("socket").setsockopt(socket.SOL_SOCKET, socket.SO_LINGER, struct.pack("hh", 1, 0))
        writer.transport.abort()
    try:
        while True:
            head = (await reader.readuntil(b"\r\n\r\n")).decode("latin-1").split("\r\n")
            headers = {k.lower(): v.strip() for k, _, v in (h.partition(":") for h in head[1:] if h)}
            body = await reader.readexactly(int(headers.get("content-length", 0)))
            n = int(head[0].split(" ")[1].split("/")[1])
            s = scenarios[n]
            got.setdefault(n, []).append(dict(line=head[0].replace(f"/{n}/", "/"), headers={k: headers.get(k) for k in SHOWN}, body=body.decode("utf8")))
            if s["end"] == "mute":
                await reader.read()
                return writer.close()
            if s["end"] == "gone":
                return writer.close()
            if s["end"] == "reset at once":
                return reset()
            if s["end"] == "garbage":
                writer.write(b"garbage\r\n\r\n")
                return writer.close()
            pieces = [base64.b64decode(p) for p in s["pieces"]]
            size = sum(map(len, pieces))+(0 if s["end"] == "ok" else 5)
            more = {"length": f"Content-Length: {size}\r\n", "chunked": "Transfer-Encoding: chunked\r\n", "close": "Connection: close\r\n"}[s["framing"]]
            writer.write((f"HTTP/1.1 {s['status']} X\r\n"+"".join(f"{k}: {v}\r\n" for k, v in s["headers"].items())+more+"\r\n").encode("latin-1"))
            for p in pieces:
                writer.write(b"%x\r\n%s\r\n" % (len(p), p) if s["framing"] == "chunked" else p)
                await writer.drain()
                await asyncio.sleep(0)
            if s["end"] == "silent":
                await reader.read()
                return writer.close()
            if s["end"] == "reset":
                await asyncio.sleep(0.1)   # what came before it is not to be lost
                return reset()
            if s["end"] == "cut" or s["framing"] == "close":
                return writer.close()
            if s["framing"] == "chunked":
                writer.write(b"0\r\n\r\n")
    except (asyncio.IncompleteReadError, OSError):   # the client is gone
        writer.close()


class Here(httpx.AsyncBaseTransport):
    """Every host is on this computer."""

    def __init__(self, port):
        self.port, self.real = port, httpx.AsyncHTTPTransport(trust_env=False, limits=httpx.Limits(max_connections=100, max_keepalive_connections=20, keepalive_expiry=55))

    async def handle_async_request(self, request):
        request.url = request.url.copy_with(scheme="http", host="127.0.0.1", port=self.port)
        return await self.real.handle_async_request(request)


class Texts(list):
    """Takes only texts, as whoever shows them."""

    def append(self, piece):
        if not isinstance(piece, str):
            raise TypeError
        super().append(piece)


def requests(r):
    """What is asked in one case: the method and what it is given."""
    text = lambda: "".join(r.choice(TEXTS) for _ in range(r.randint(0, 3)))   # noqa: E731
    host = r.choice(["https://api.deepseek.com", "https://dashscope.aliyuncs.com", "https://api.example.com", "http://localhost"])
    said = [dict(role="system", content=text()), dict(role="user", content=r.choice(["【慢层】", "【快层】", "【总结】", ""])+text())]
    if r.random() < 0.3:
        said.insert(1, dict(role="user", content=[dict(type="text", text=text()), dict(type="image_url", image_url=dict(url="data:image/png;base64,"+"QUJD"*r.randint(1, 9)))]))
    q = dict(host=host, messages=said)
    if r.random() < 0.5:
        q.update(call="ask", think=r.choice(["off", "low", "high"]), purpose=r.choice([None, None, "wake"]), sink=r.random() < 0.7)
    else:
        if r.random() < 0.5:
            said += [dict(role="assistant", content=text(), reasoning_content=text(), tool_calls=[dict(id="c1", type="function", function=dict(name="run", arguments="{}"))]), dict(role="tool", tool_call_id="c1", content=text())]
        q.update(call="chat", think=r.choice(["low", "high"]), max_tokens=r.choice([16000, 100]), tools=r.choice([None, [], [dict(type="function", function=dict(name="run", description=text(), parameters=dict(type="object")))]]))
    return q


def serve(scenarios, got):
    """Starts the server and returns its port. In a thread of its own, for the usual loop of Windows cannot reset a connection."""
    loop, port = asyncio.SelectorEventLoop(), queue.Queue()

    async def start():
        server = await asyncio.start_server(lambda a, b: play(a, b, scenarios, got), "127.0.0.1", 0, limit=1 << 24)
        port.put(server.sockets[0].getsockname()[1])
        await server.serve_forever()
    threading.Thread(target=lambda: loop.run_until_complete(start()), daemon=True).start()
    return port.get()


async def served(r):
    asks = [json.loads(json.dumps(dict(requests(r), n=n, answer=scenario(r)))) for n in range(CASES)]
    got = {}
    port, gate = serve([q["answer"] for q in asks], got), asyncio.Semaphore(12)
    clients = {s: httpx.AsyncClient(transport=Here(port), timeout=s, follow_redirects=False, trust_env=False) for s in (SHORT, LONG)}

    async def one(q):
        notes, pieces = [], Texts()
        m = M.Model(clients[q["answer"]["limit"]], f"{q['host']}/{q['n']}/", "k", "m1", notes.append)
        async with gate:
            try:
                if q["call"] == "ask":
                    reply = await m.ask(q["messages"], q["think"], pieces if q["sink"] else None, q["purpose"])
                    kept = ("raw", "finish", "usage", "after")
                else:
                    reply = await m.chat(q["messages"], q["tools"], q["max_tokens"], think=q["think"])
                    kept = ("message", "finish", "usage", "broken")
                reply = {k: reply.get(k) for k in kept}
            except Exception:
                reply = "raises"
        note = notes and {k: v if k != "firstMs" else v is not None for k, v in notes[0].items() if k not in ("at", "ms")}
        return [q, dict(reply=reply, notes=len(notes), note=note or None, pieces=pieces, sent=got.get(q["n"]))]
    pairs = await asyncio.gather(*map(one, asks))
    for c in clients.values():
        await c.aclose()
    return pairs


def main():
    r = random.Random(int(sys.argv[1]) if len(sys.argv) > 1 else 1)
    OUT.mkdir(parents=True, exist_ok=True)
    for name, pairs in (("models", plain(r)), ("wake", judged()), ("models_served", asyncio.run(served(r)))):
        with open(OUT/f"{name}.jsonl", "w", encoding="utf8", newline="\n") as f:
            for p in pairs:
                f.write(json.dumps(p, separators=(",", ":"))+"\n")
        print(name, len(pairs))
    ends = {}
    for _, a in pairs:
        end = a["reply"] if a["reply"] == "raises" else a["reply"]["finish"]
        ends[end] = ends.get(end, 0)+1
    print(ends)


if __name__ == "__main__":
    main()
