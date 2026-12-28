using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Host;

namespace SightPilot.AgentTests;

/// <summary>A service on this computer. Answers get the head and the body of a request and the connection, and tell whether it stays.</summary>
sealed class Service : IDisposable {
    readonly Socket listener = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    readonly Func<string, byte[], NetworkStream, Task<bool>> answer;
    int opened, asked, closed;

    public int Port => ((IPEndPoint)listener.LocalEndPoint!).Port;
    public string Url => $"http://127.0.0.1:{Port}";
    /// <summary>Connections and requests so far.</summary>
    public int Opened => opened;
    public int Asked => asked;
    /// <summary>Connections that are over.</summary>
    public int Closed => closed;

    public Service(Func<string, byte[], NetworkStream, Task<bool>> answer) {
        this.answer = answer;
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(200);
        _ = Accept();
    }

    /// <summary>The same for everyone.</summary>
    public Service(string answer) : this(async (_, _, to) => {
        await to.WriteAsync(Encoding.UTF8.GetBytes(answer));
        return true;
    }) { }

    async Task Accept() {
        try {
            while (true) {
                var c = await listener.AcceptAsync().ConfigureAwait(false);
                Interlocked.Increment(ref opened);
                _ = Task.Run(async () => {
                    await Serve(c);
                    Interlocked.Increment(ref closed);
                });
            }
        } catch (Exception e) when (e is SocketException or ObjectDisposedException) { }   // it was closed
    }

    async Task Serve(Socket c) {
        c.NoDelay = true;
        using var stream = new NetworkStream(c, true);
        var got = new List<byte>();
        var more = new byte[65536];
        try {
            while (true) {
                int end;
                while ((end = got.ToArray().AsSpan().IndexOf("\r\n\r\n"u8)) < 0) {
                    int n = await stream.ReadAsync(more);
                    if (n == 0) return;
                    got.AddRange(more.AsSpan(0, n));
                }
                string head = Encoding.Latin1.GetString([.. got[..end]]);
                got.RemoveRange(0, end + 4);
                int size = int.Parse(Header(head, "content-length") ?? "0");
                while (got.Count < size) {
                    int n = await stream.ReadAsync(more);
                    if (n == 0) return;
                    got.AddRange(more.AsSpan(0, n));
                }
                byte[] body = [.. got[..size]];
                got.RemoveRange(0, size);
                Interlocked.Increment(ref asked);
                if (!await answer(head, body, stream)) return;
            }
        } catch (Exception e) when (e is IOException or ObjectDisposedException) { }   // the client is gone
    }

    public static string? Header(string head, string name) =>
        head.Split("\r\n").Skip(1).Select(h => h.Split(':', 2)).Where(h => h[0].Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => h[1].Trim()).FirstOrDefault();

    /// <summary>Until the client goes.</summary>
    public static async Task Silent(NetworkStream c) => _ = await c.ReadAsync(new byte[1]);

    public static bool Reset(NetworkStream c) {
        c.Socket.LingerState = new(true, 0);
        c.Socket.Close();
        return false;
    }

    public void Dispose() => listener.Dispose();
}

[TestClass]
public class ModelsTest {
    const string Stop = """data: {"choices":[{"delta":{"content":"1"},"finish_reason":"stop"}]}""" + "\n\n";

    static JsonObject User(string text) => new() { ["role"] = "user", ["content"] = text };
    static string Http(string body, string status = "200 OK", string headers = "") => $"HTTP/1.1 {status}\r\n{headers}Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
    static string? S(JsonNode? o) => o?.GetValue<string>();

    /// <summary>Whatever host is asked, the service here answers.</summary>
    sealed class Here(HttpMessageHandler real, int port) : DelegatingHandler(real) {
        public readonly List<Uri> Asked = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) {
            lock (Asked) Asked.Add(request.RequestUri!);
            request.Headers.Host = request.RequestUri!.Host;
            request.RequestUri = new UriBuilder(request.RequestUri) { Scheme = "http", Host = "127.0.0.1", Port = port }.Uri;
            return base.SendAsync(request, cancel);
        }
    }

    static (Reply, List<JsonObject>) Ask(Service service, string? purpose = null, string url = "https://api.example.com/v1/", double limit = 30) {
        var notes = new List<JsonObject>();
        Reply? reply = null;
        using var client = Model.Client(limit, 55, real => new Here(real, service.Port));
        Loop.Run(async () => reply = await new Model(client, url, "k", "m1", notes.Add).Ask([User("【快层】")], "off", purpose: purpose));
        return (reply!, notes);
    }

    [TestMethod] public void ReplyAndFigures() {
        string body = """data: {"choices":[{"delta":{"content":"{\"do\""}}]}""" + "\n\n" + """data: {"choices":[{"delta":{"content":":1}"},"finish_reason":"stop"}]}""" + "\n\n"
            + """data: {"choices":[],"usage":{"prompt_tokens":10,"completion_tokens":3,"prompt_tokens_details":{"cached_tokens":4}}}""" + "\n\ndata: [DONE]\n\n";
        string? line = null, key = null;
        using var service = new Service(async (head, _, to) => {
            (line, key) = (head.Split("\r\n")[0] + " " + Service.Header(head, "host"), Service.Header(head, "authorization"));
            await to.WriteAsync(Encoding.UTF8.GetBytes(Http(body)));
            return true;
        });
        var (reply, notes) = Ask(service);
        Assert.AreEqual(("POST /v1/chat/completions HTTP/1.1 api.example.com", "Bearer k"), (line, key));
        Assert.AreEqual(("""{"do":1}""", "stop"), (reply.Raw, reply.Finish));
        var n = notes.Single();
        Assert.AreEqual("""["fast", "api.example.com", 10, 4, 3, null, "ok"]""",
            PyJson.Write(new JsonArray([.. ((string[])["purpose", "host", "input", "cached", "output", "reasoning", "result"]).Select(k => n[k]?.DeepClone())])));
        Assert.IsFalse(n.Any(p => p.Value?.ToString() == "k"));
        Assert.AreEqual("at purpose host model input cached output reasoning images firstMs ms result error", string.Join(' ', n.Select(p => p.Key)));
        Assert.IsTrue(Math.Abs(n["at"]!.GetValue<long>() - Clock.Ms) < 60_000 && n["firstMs"]!.GetValue<long>() <= n["ms"]!.GetValue<long>());
    }

    [TestMethod] public void HalfAnEmojiIsNoFailure() {
        var got = new List<string>();
        using var service = new Service(async (head, body, to) => {
            got.Add(Service.Header(head, "content-type") + " " + S(PyJson.Parse(Encoding.UTF8.GetString(body))!["messages"]![0]!["content"]));
            await to.WriteAsync(Encoding.UTF8.GetBytes(Http(Stop)));
            return true;
        });
        using var client = Model.Client(30, 55);
        Loop.Run(async () => {
            var m = new Model(client, service.Url, "k", "m1");
            List<JsonObject> messages = [User("好\ud83d😀")];
            Assert.AreEqual(("stop", "stop"), ((await m.Ask(messages, "off")).Finish, (await m.Chat(messages, null)).Finish));
        });
        CollectionAssert.AreEqual((string[])["application/json 好?😀", "application/json 好?😀"], got);
    }

    [TestMethod] public void EveryServiceIsAskedInItsOwnWords() {
        var got = new List<string>();
        using var service = new Service(async (head, body, to) => {
            var asked = PyJson.Parse(Encoding.UTF8.GetString(body))!.AsObject();
            foreach (string k in (string[])["model", "messages", "stream", "stream_options"]) asked.Remove(k);
            got.Add(Service.Header(head, "host") + " " + PyJson.Write(asked));
            await to.WriteAsync(Encoding.UTF8.GetBytes(Http(Stop)));
            return true;
        });
        using var client = Model.Client(30, 55, real => new Here(real, service.Port));
        Loop.Run(async () => {
            foreach (string host in (string[])["api.deepseek.com", "dashscope.aliyuncs.com", "api.example.com"])
                foreach (string think in (string[])["off", "low"])
                    await new Model(client, $"https://{host}/v1", "k", "m1").Ask([User("【快层】")], think);
            await new Model(client, "https://api.deepseek.com/v1", "k", "m1").Ask([User("【总结】")], "off");   // may tell of the user
        });
        Assert.AreEqual("""
            api.deepseek.com {"thinking": {"type": "disabled"}, "max_tokens": 4000, "temperature": 0, "stop": ["\n用户"]}
            api.deepseek.com {"thinking": {"type": "enabled"}, "reasoning_effort": "low", "max_tokens": 12000}
            dashscope.aliyuncs.com {"enable_thinking": false, "max_tokens": 4000, "temperature": 0, "stop": ["\n用户"]}
            dashscope.aliyuncs.com {"enable_thinking": true, "max_tokens": 4000}
            api.example.com {}
            api.example.com {}
            api.deepseek.com {"thinking": {"type": "disabled"}, "max_tokens": 4000, "temperature": 0}
            """.ReplaceLineEndings("\n"), string.Join('\n', got));
    }

    [TestMethod] public void Failures() {
        using var service = new Service(Http("no money", "402 Payment Required"));
        var (reply, notes) = Ask(service, "aim");
        Assert.AreEqual(("", "http-402", "error", "402", "aim", null), (reply.Raw, reply.Finish, S(notes[0]["result"]), S(notes[0]["error"]), S(notes[0]["purpose"]), notes[0]["input"]));
        int port = service.Port;
        service.Dispose();   // nobody there
        notes.Clear();
        using var client = Model.Client(30, 55);
        Loop.Run(async () => reply = await new Model(client, $"http://127.0.0.1:{port}", "k", "m1", notes.Add).Ask([User("【快层】")], "off"));
        Assert.AreEqual(("network:ConnectError", "ConnectError"), (reply.Finish, S(notes[0]["error"])));
    }

    static string Pieces(params string[] pieces) => string.Concat(pieces.Select(p => $"data: {new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = p } }) }.ToJsonString()}\n\n"))
        + """data: {"choices":[{"delta":{},"finish_reason":"stop"}]}""" + "\n\n";

    /// <summary>Some services write the thoughts before the answer, drafts of actions among them.</summary>
    [TestMethod] public void ThoughtsBeforeTheAnswerAreNoPartOfIt() {
        foreach (var (pieces, said) in ((string[], string)[])[
            (["<think>\nDelete? {\"do\":1} no\n</think>\n\n{\"do\":2}"], "{\"do\":2}"),
            (["\n<th", "ink>{\"do\":1}</thi", "nk>", "\n", "{\"do\"", ":2}"], "{\"do\":2}"),
            (["{\"do\":1} no\n", "</think>\n\n{\"do\":2}"], "{\"do\":2}"),   // begun by the service before the first word
            (["<think>never done"], ""),
            (["<", "b> is a tag"], "<b> is a tag"),
            (["{\"text\":\"a <think> b </think> c\"}"], "{\"text\":\"a <think> b </think> c\"}"),
            (["<thin"], "<thin"),
        ]) {
            using var service = new Service(Http(Pieces(pieces)));
            using var client = Model.Client(30, 55);
            Loop.Run(async () => {
                var m = new Model(client, service.Url, "k", "m1");
                var heard = new List<string>();
                var reply = await m.Ask([User("【快层】")], "off", heard.Add);
                Assert.AreEqual((said, "stop"), (reply.Raw, reply.Finish));
                if (!pieces[0].StartsWith("{\"do")) Assert.AreEqual(said, string.Concat(heard));
                Assert.AreEqual(said, S((await m.Chat([User("做")], null)).Message!["content"]));
            });
        }
    }

    /// <summary>Why, in the words of the service; and that nothing is left in the account, whatever the status.</summary>
    [TestMethod] public void WhatTheServiceSaysOfARefusal() {
        string spent = "http-quota", many = new('x', 500);
        foreach (var (status, body, finish, said) in ((string, string, string, string?)[])[
            ("400 X", """{"error":{"message":"max_tokens\n is  too large","type":"invalid_request_error"}}""", "http-400", "max_tokens is too large"),
            ("404 X", """{"error":"model 'm1' not found"}""", "http-404", "model 'm1' not found"),
            ("400 X", """{"code":20012,"message":"Model does not exist."}""", "http-400", "Model does not exist."),
            ("400 X", """[{"error":{"code":400,"message":"API key not valid","status":"INVALID_ARGUMENT"}}]""", "http-400", "API key not valid"),
            ("400 X", """{"error":{"message":"for secret-key only"}}""", "http-400", "for *** only"),
            ("400 X", "data: " + """{"error":{"message":"As a line of a stream"}}""" + "\n\n", "http-400", "As a line of a stream"),
            ("401 X", """{"error":{"message":"Incorrect API key provided: secr****-key"}}""", "http-401", null),
            ("503 X", "<html>busy</html>", "http-503", null), ("503 X", "", "http-503", null), ("500 X", """{"error":{"message":7}}""", "http-500", null),
            ("400 X", $$$"""{"error":{"message":"{{{many}}}"}}""", "http-400", many[..200] + "…"),
            ("402 X", """{"error":{"message":"Insufficient Balance"}}""", "http-402", "Insufficient Balance"),
            ("400 X", """{"error":{"message":"Access denied","code":"Arrearage"}}""", spent, "Access denied"),
            ("403 X", """{"error":{"message":"Exhausted","code":"AllocationQuota.FreeTierOnly"}}""", spent, "Exhausted"),
            ("429 X", """{"error":{"message":"Recharge","type":"exceeded_current_quota_error"}}""", spent, "Recharge"),
            ("429 X", """{"error":{"message":"Billing","type":"insufficient_quota","code":"insufficient_quota"}}""", spent, "Billing"),
            ("400 X", """{"type":"error","error":{"type":"invalid_request_error","message":"You have reached your specified API usage limits."}}""", spent, "You have reached your specified API usage limits."),
            ("400 X", """{"error":{"type":"invalid_request_error","message":"Your credit balance is too low."}}""", spent, "Your credit balance is too low."),
            ("429 X", """{"error":{"type":"rate_limit_error","message":"Slow down"}}""", "http-429", "Slow down"),
            ("429 X", Limited("Your account org-121e / proj-bad8 <ak-feqs> request reached organization (kimi-k3) RPM rate limit, limit: 3, see https://x.cn/limits"), "http-few", "Your account request reached organization (kimi-k3) RPM rate limit, limit: 3, see https://x.cn/limits"),
            ("429 X", Limited("Your account org-121e <ak-feqs> request reached organization (kimi-k3) Concurrency rate limit, limit: 1, see"), "http-few", "Your account request reached organization (kimi-k3) Concurrency rate limit, limit: 1, see"),
            ("429 X", Limited("Rate limit reached for m on requests per min (RPM): Limit 3, Used 3, Requested 1."), "http-few", "Rate limit reached for m on requests per min (RPM): Limit 3, Used 3, Requested 1."),
            ("429 X", Limited("request reached organization (kimi-k3) RPM rate limit, limit: 100"), "http-429", "request reached organization (kimi-k3) RPM rate limit, limit: 100"),   // enough, this was only a burst
            ("429 X", Limited("request reached organization (kimi-k3) Concurrency rate limit, limit: 15"), "http-429", "request reached organization (kimi-k3) Concurrency rate limit, limit: 15"),
            ("429 X", Limited("request reached organization (kimi-k3) TPM rate limit, limit: 3"), "http-429", "request reached organization (kimi-k3) TPM rate limit, limit: 3"),
        ]) {
            using var service = new Service(Http(body, status));
            using var client = Model.Client(30, 55);
            var notes = new List<JsonObject>();
            Loop.Run(async () => {
                var m = new Model(client, service.Url, "secret-key", "m1", notes.Add);
                var reply = await m.Ask([User("【快层】")], "off");
                Assert.AreEqual((finish, said), (reply.Finish, reply.Said), body);
                var chat = await m.Chat([User("做")], null);
                Assert.AreEqual((finish, said), (chat.Finish, chat.Said), body);
            });
            Assert.IsTrue(notes.TrueForAll(n => S(n["error"]) == status[..3]));
        }
        using var aliyun = new Service(Http("""{"error":{"message":"Per minute","code":"insufficient_quota"}}""", "429 X"));   // only too fast there
        Assert.AreEqual("http-429", Ask(aliyun, url: "https://dashscope.aliyuncs.com/v1").Item1.Finish);
        using var halfway = new Service(Http("""data: {"error":{"message":"Insufficient balance"}}""" + "\n\n"));
        Assert.AreEqual((spent, "Insufficient balance"), (Ask(halfway).Item1.Finish, Ask(halfway).Item1.Said));
        using var broken = new Service(Http("""data: {"error":{"message":"Oops"}}""" + "\n\n"));
        Assert.AreEqual(("network:stream", "Oops"), (Ask(broken).Item1.Finish, Ask(broken).Item1.Said));
        using var few = new Service(Http(Limited("RPM rate limit, limit: 3"), "429 X", "Retry-After: 5\r\n"));
        Assert.AreEqual(("http-few", null), (Ask(few).Item1.Finish, Ask(few).Item1.After));   // waiting does not help

        static string Limited(string said) => PyJson.Write(new JsonObject { ["error"] = new JsonObject { ["message"] = said, ["type"] = "rate_limit_reached_error" } });
    }

    /// <summary>One that refuses and then never ends its answer does not hold up the task.</summary>
    [TestMethod] public void ARefusalIsNotWaitedForLong() {
        using var service = new Service(async (_, _, to) => {
            await to.WriteAsync("HTTP/1.1 400 X\r\nContent-Length: 900\r\n\r\n{"u8.ToArray());
            await Service.Silent(to);
            return false;
        });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Assert.AreEqual(("http-400", null), (Ask(service).Item1.Finish, Ask(service).Item1.Said));
        Assert.IsTrue(clock.Elapsed.TotalSeconds < 12);
    }

    [TestMethod] public void AReplyCutOffIsAFailure() {
        string half = """data: {"choices":[{"delta":{"content":"{\"do\""}}]}""" + "\n\n";
        foreach (var (more, why) in ((string, string)[])[("", "incomplete"), ("""data: {"error":{"message":"x"}}""" + "\n\n", "stream"),
                     ("""data: {"choices":[{"delta":{},"finish_reason":"insufficient_system_resource"}]}""" + "\n\n", "incomplete")]) {
            using var service = new Service(Http(half + more));
            var (reply, notes) = Ask(service);
            Assert.AreEqual(("", "network:" + why, "error", why), (reply.Raw, reply.Finish, S(notes[0]["result"]), S(notes[0]["error"])));
        }
    }

    [TestMethod] public void HowLongTheServiceAsksToWait() {
        foreach (var (header, after) in ((string, int?)[])[("", null), ("Retry-After: 20\r\n", 20), ("Retry-After: Wed, 21 Oct 2026 07:28:00 GMT\r\n", null)]) {
            using var service = new Service(Http("", "429 Too Many Requests", header));
            Assert.AreEqual(after, Ask(service).Item1.After);
        }
    }

    // ---------- with tools: ChatTest of test_crew.py ----------

    static (ChatReply, JsonObject) Chat(Service service, string url = "https://api.deepseek.com/v1", List<JsonObject>? messages = null) {
        var notes = new List<JsonObject>();
        ChatReply? reply = null;
        using var client = Model.Client(30, 55, real => new Here(real, service.Port));
        JsonArray tools = [new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = "read" } }];
        Loop.Run(async () => reply = await new Model(client, url, "k", "m1", notes.Add).Chat(messages ?? [User("做")], tools));
        return (reply!, notes[0]);
    }

    /// <summary>Says this and keeps what it was asked.</summary>
    static Service Says(string answer, List<JsonObject>? bodies = null) => new(async (_, body, to) => {
        bodies?.Add(PyJson.Parse(Encoding.UTF8.GetString(body))!.AsObject());
        await to.WriteAsync(Encoding.UTF8.GetBytes(answer));
        return true;
    });

    static string Stream(JsonObject[] deltas, string? finish = "tool_calls", string more = "") {
        List<JsonObject> rows = [.. deltas.Select(d => new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = d }) })];
        if (finish is not null) rows.Add(new() { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject(), ["finish_reason"] = finish }) });
        rows.Add(new() { ["choices"] = new JsonArray(), ["usage"] = new JsonObject { ["prompt_tokens"] = 10, ["completion_tokens"] = 3 } });
        return Http(string.Concat(rows.Select(r => $"data: {PyJson.Write(r)}\n\n")) + more + "data: [DONE]\n\n");
    }

    static JsonObject Delta(string key, string text) => new() { [key] = text };

    /// <summary>A piece of a call, with only what is given.</summary>
    static JsonObject Part(int? index = null, string? id = null, string? name = null, string? arguments = null) {
        var function = new JsonObject();
        if (name is not null) function["name"] = name;
        if (arguments is not null) function["arguments"] = arguments;
        var call = new JsonObject { ["function"] = function };
        if (id is not null) call["id"] = id;
        if (index is not null) call["index"] = index;
        return new() { ["tool_calls"] = new JsonArray(call) };
    }

    static string Calls(ChatReply reply) =>
        string.Join('\n', reply.Message!["tool_calls"]!.AsArray().Select(c => $"{S(c!["id"])} {S(c["type"])} {S(c["function"]!["name"])} {S(c["function"]!["arguments"])}"));

    [TestMethod] public void ThoughtsTextAndCalls() {
        var bodies = new List<JsonObject>();
        using var service = Says(Stream([Delta("reasoning_content", "想"), Delta("reasoning_content", "想"), Delta("content", "看看"),
            Part(0, "x", "read", "{\"path\""), Part(0, arguments: ":\"a\"}"), Part(1, "y", "write", "{\"pa"), Part(2, "z", "list")]), bodies);
        var (reply, note) = Chat(service);
        var m = reply.Message!;
        Assert.AreEqual(("assistant", "看看", "想想", "tool_calls", "y"), (S(m["role"]), S(m["content"]), S(m["reasoning_content"]), reply.Finish, string.Join(' ', reply.Broken!)));
        Assert.AreEqual("x function read {\"path\":\"a\"}\ny function write {}\nz function list {}", Calls(reply));
        var b = bodies.Single();
        Assert.AreEqual(("""{"type": "enabled"}""", 16000, true, 1), (PyJson.Write(b["thinking"]), b["max_tokens"]!.GetValue<int>(), b["stream"]!.GetValue<bool>(), b["tools"]!.AsArray().Count));
        Assert.AreEqual(("work", "10", "3", "ok", "10"), (S(note["purpose"]), $"{note["input"]}", $"{note["output"]}", S(note["result"]), $"{reply.Usage!["prompt_tokens"]}"));
    }

    [TestMethod] public void CallsWithoutAnIndex() {
        using var service = Says(Stream([Part(id: "x", name: "a", arguments: "{"), Part(arguments: "}"), Part(id: "y", name: "b", arguments: "[]")]));
        var (reply, _) = Chat(service);
        Assert.AreEqual("x function a {}\ny function b {}", Calls(reply));
        Assert.AreEqual("y", string.Join(' ', reply.Broken!));
    }

    [TestMethod] public void OtherServicesGetNoThoughts() {
        var bodies = new List<JsonObject>();
        List<JsonObject> old = [User("做"), new() { ["role"] = "assistant", ["content"] = "好", ["reasoning_content"] = "想" }, User("再")];
        using var service = Says(Stream([Delta("content", "好")], "stop"), bodies);
        foreach (string url in (string[])["https://dashscope.aliyuncs.com/v1", "https://api.example.com"]) Chat(service, url, old);
        Assert.AreEqual("False true False 16000 False False\nFalse  False  False False", string.Join('\n', bodies.Select(b =>
            $"{b.ContainsKey("thinking")} {b["enable_thinking"]} {PyJson.Write(b).Contains('想')} {b["max_tokens"]} {b.ContainsKey("reasoning_effort")} {b.ContainsKey("temperature")}")));
        Assert.IsTrue(old[1].ContainsKey("reasoning_content"));
    }

    /// <summary>Some services refuse the next request without them, and others may refuse what they did not write themselves.</summary>
    [TestMethod] public void ThoughtsGoBackToTheModelTheyCameFrom() {
        var signed = Part(0, "x", "read", "{}");
        signed["tool_calls"]![0]!["extra_content"] = new JsonObject { ["google"] = new JsonObject { ["thought_signature"] = "sig" } };
        var bodies = new List<JsonObject>();
        using var service = Says(Stream([Delta("reasoning_content", "想"), signed, Part(1, "y", "read", "{}")]), bodies);
        using var client = Model.Client(30, 55, real => new Here(real, service.Port));
        Loop.Run(async () => {
            Model At(string host, string name) => new(client, $"https://{host}/v1", "k", name);
            async Task<string> Sent(Model to, JsonObject message) {
                await to.Chat([User("做"), message], null);
                return PyJson.Write(bodies[^1]["messages"]![1]);
            }
            var first = At("api.example.com", "a");
            var message = (await first.Chat([User("做")], null)).Message!;
            const string Calls = """[{"id": "x", "type": "function", "function": {"name": "read", "arguments": "{}"}, "extra_content": {"google": {"thought_signature": "sig"}}}, {"id": "y", "type": "function", "function": {"name": "read", "arguments": "{}"}}]""";
            string plain = Calls.Replace(""", "extra_content": {"google": {"thought_signature": "sig"}}""", "");
            string kept = $$"""{"role": "assistant", "content": "", "reasoning_content": "想", "tool_calls": {{Calls}}}""";
            string bare = $$"""{"role": "assistant", "content": "", "tool_calls": {{plain}}}""";
            Assert.AreEqual(kept, await Sent(first, message));
            Assert.AreEqual(kept, await Sent(At("api.example.com", "a"), message.DeepClone().AsObject()));   // a job gone on with later
            Assert.AreEqual(bare, await Sent(At("api.example.com", "b"), message));
            Assert.AreEqual(bare, await Sent(At("api.other.com", "a"), message));
            Assert.AreEqual(kept.Replace(Calls, plain), await Sent(At("api.deepseek.com", "a"), message));   // refuses calls without any thoughts
            var qwen = At("dashscope.aliyuncs.com", "a");
            Assert.IsFalse((await Sent(qwen, (await qwen.Chat([User("做")], null)).Message!)).Contains('想'));
        });
    }

    /// <summary>An address that only passes requests on to DeepSeek is told by the name of the model.</summary>
    [TestMethod] public void DeepSeekBehindAnotherAddress() {
        var bodies = new List<JsonObject>();
        string? status = null, why = null;
        using var service = new Service(async (_, body, to) => {
            var asked = PyJson.Parse(Encoding.UTF8.GetString(body))!.AsObject();
            foreach (string k in (string[])["model", "stream", "stream_options"]) asked.Remove(k);
            bodies.Add(asked);
            await to.WriteAsync(Encoding.UTF8.GetBytes(status is not null && asked.ContainsKey("thinking") ? Http(why!, status) : Http(Stop)));
            return true;
        });
        using var client = Model.Client(30, 55, real => new Here(real, service.Port));
        const string Off = """{"thinking": {"type": "disabled"}, "max_tokens": 4000, "temperature": 0, "stop": ["\n用户"]}""";
        string Asked(string url, string name, string finish = "stop") {
            bodies.Clear();
            Loop.Run(async () => Assert.AreEqual(finish, (await new Model(client, url, "secret-key", name).Ask([User("【快层】")], "off")).Finish));
            return string.Join('\n', bodies.Select(b => { b.Remove("messages"); return PyJson.Write(b); }));
        }
        foreach (string url in (string[])["https://relay.example.com/v1", "http://127.0.0.1:8080"]) Assert.AreEqual(Off, Asked(url, "deepseek-flash"));
        // named by those who host it themselves, or another model
        foreach (string name in (string[])["deepseek/deepseek-flash", "deepseek-ai/DeepSeek-V3", "deepseek-r1:8b", "own"]) Assert.AreEqual("{}", Asked("https://relay.example.com/v1", name));
        StringAssert.StartsWith(Asked("https://dashscope.aliyuncs.com/v1", "deepseek-flash"), """{"enable_thinking": false""");

        // thoughts of another model are passed on as well, as DeepSeek refuses calls without
        Loop.Run(async () => {
            var call = new JsonObject { ["role"] = "assistant", ["content"] = "", ["reasoning_content"] = "想", ["tool_calls"] = new JsonArray() };
            await new Model(client, "https://relay.example.com/v1", "k", "deepseek-flash").Chat([User("做"), call], null);
        });
        Assert.AreEqual("想", S(bodies[^1]["messages"]![1]!["reasoning_content"]));
        Assert.AreEqual(("high", 16000), (S(bodies[^1]["reasoning_effort"]), bodies[^1]["max_tokens"]!.GetValue<int>()));

        // one that does not know the words is asked without them from then on
        foreach (var (host, code, text) in ((string, string, string)[])[("a", "400 X", "Unknown parameter: 'thinking'."), ("b", "422 X", "body.thinking: extra fields not permitted")]) {
            (status, why) = (code, $$$"""{"error":{"message":"{{{text}}}"}}""");
            Assert.AreEqual(Off + "\n{}", Asked($"https://{host}.example.com/v1", "deepseek-flash"));
            Assert.AreEqual("{}", Asked($"https://{host}.example.com/v1", "deepseek-flash"));
        }
        // refused for something else
        (status, why) = ("400 X", """{"error":{"message":"The reasoning_content in the thinking mode must be passed back."}}""");
        for (int i = 0; i < 2; i++) Assert.AreEqual(Off, Asked("https://c.example.com/v1", "deepseek-flash", "http-400"));
    }

    /// <summary>Two asked at once are refused both, and both are asked again.</summary>
    [TestMethod] public void TwoAtOnceLearnTheSame() {
        int refused = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new Service(async (_, body, to) => {
            bool told = PyJson.Parse(Encoding.UTF8.GetString(body))!.AsObject().ContainsKey("thinking");
            if (told) {
                if (Interlocked.Increment(ref refused) == 2) both.SetResult();
                await both.Task;
            }
            await to.WriteAsync(Encoding.UTF8.GetBytes(told ? Http("""{"error":{"message":"Unknown parameter: 'thinking'."}}""", "400 X") : Http(Stop)));
            return true;
        });
        using var client = Model.Client(30, 55, real => new Here(real, service.Port));
        var model = new Model(client, "https://two.example.com/v1", "secret-key", "deepseek-flash");
        Loop.Run(async () => {
            var replies = await Task.WhenAll(model.Ask([User("【快层】")], "off"), model.Ask([User("【慢层】")], "off"));
            Assert.AreEqual("stop stop", string.Join(' ', replies.Select(r => r.Finish)));
        });
    }

    /// <summary>Aliyun refuses to turn thinking off for some models, and the switch altogether for others. That is learned once.</summary>
    [TestMethod] public void OneThatCannotButThinkIsAskedAgain() {
        var bodies = new List<JsonObject>();
        string why = "";
        using var service = new Service(async (_, body, to) => {
            var asked = PyJson.Parse(Encoding.UTF8.GetString(body))!.AsObject();
            foreach (string k in (string[])["model", "messages", "stream", "stream_options"]) asked.Remove(k);
            bodies.Add(asked);
            await to.WriteAsync(Encoding.UTF8.GetBytes(asked.ContainsKey("enable_thinking")
                ? Http($$$"""data: {"error":{"code":"invalid_parameter_error","message":"{{{why}}}"}}""" + "\n\n", "400 X") : Http(Stop)));
            return true;
        });
        using var client = Model.Client(30, 55, real => new Here(real, service.Port));
        var notes = new List<JsonObject>();
        string Asked(string host, string name, string finish = "stop") {
            bodies.Clear();
            Loop.Run(async () => {
                var m = new Model(client, $"https://{host}/v1", "secret-key", name, notes.Add);   // "k" would be taken out of what the service says
                Assert.AreEqual(finish, (await m.Ask([User("【快层】")], "off")).Finish);
                Assert.AreEqual(finish, (await m.Ask([User("【慢层】")], "low")).Finish);
                Assert.AreEqual(finish, (await m.Chat([User("做")], null)).Finish);
            });
            return string.Join('\n', bodies.Select(b => PyJson.Write(b)));
        }
        const string Aliyun = "dashscope.aliyuncs.com", Off = """{"enable_thinking": false, "max_tokens": 4000, "temperature": 0, "stop": ["\n用户"]}""";
        const string Low = """{"max_tokens": 4000, "reasoning_effort": "low"}""", Work = """{"max_tokens": 16000}""";
        why = "The value of the enable_thinking parameter is restricted to True.";
        Assert.AreEqual(string.Join('\n', Off, Low, Low, Work), Asked(Aliyun, "only-thinks"));
        Assert.AreEqual("error ok ok ok", string.Join(' ', notes.Select(n => S(n["result"]))));
        Assert.AreEqual(string.Join('\n', Low, Low, Work), Asked(Aliyun, "only-thinks"));
        Assert.AreEqual(string.Join('\n', Off, """{"max_tokens": 4000}""", """{"max_tokens": 4000}""", Work), Asked(Aliyun, "kimi/only-thinks"));   // takes "max" only
        Assert.AreEqual(string.Join('\n', Low, Low, Work), Asked(Aliyun, "MiniMax/MiniMax-M4"));   // would think all the same, and say nothing
        why = "The model never-thinks does not support enable_thinking.";
        Assert.AreEqual(string.Join('\n', Off, """{"max_tokens": 4000, "temperature": 0, "stop": ["\n用户"]}""", """{"max_tokens": 4000}""", Work), Asked(Aliyun, "never-thinks"));
        why = "Something else";
        Assert.AreEqual(3, Asked(Aliyun, "refused", "http-400").Split('\n').Length);
    }

    /// <summary>Mistral writes its thoughts into the content, which is a list then, and refuses fields it does not know.</summary>
    [TestMethod] public void ContentInAList() {
        JsonObject List(params string[] parts) => new() { ["content"] = PyJson.Parse($"[{string.Join(',', parts)}]") };
        const string Think = """{"type":"thinking","thinking":[{"type":"text","text":"Delete? {\"do\":1}"}]}""";
        var bodies = new List<JsonObject>();
        using var service = Says(Stream([List(Think), List(Think, """{"type":"text","text":"{\"do\""}"""), Delta("content", ":2}"), Part(0, "x", "read", "{}")]), bodies);
        using var client = Model.Client(30, 55, real => new Here(real, service.Port));
        Loop.Run(async () => {
            var m = new Model(client, "https://api.mistral.ai/v1", "k", "mistral-large-latest");
            var heard = new List<string>();
            var reply = await m.Ask([User("【快层】")], "off", heard.Add);
            Assert.AreEqual(("{\"do\":2}", "tool_calls", "{\"do\":2}"), (reply.Raw, reply.Finish, string.Concat(heard)));
            var chat = await m.Chat([User("做")], null);
            Assert.AreEqual("""{"do":2}""", S(chat.Message!["content"]));
            Assert.AreEqual("x function read {}", Calls(chat));
            await m.Chat([User("做"), chat.Message], null);
        });
        Assert.IsTrue(bodies.TrueForAll(b => !b.ContainsKey("stream_options")));
        Assert.AreEqual("role content tool_calls", string.Join(' ', bodies[^1]["messages"]![1]!.AsObject().Select(p => p.Key)));
    }

    /// <summary>Where thinking cannot be turned off, it is as short as it gets, but for a worker.</summary>
    [TestMethod] public void HowHardOthersThink() {
        var bodies = new List<JsonObject>();
        using var service = Says(Http(Stop), bodies);
        using var client = Model.Client(30, 55, real => new Here(real, service.Port));
        Loop.Run(async () => {
            foreach (var (host, name) in ((string, string)[])[("api.moonshot.ai", "kimi-k3.1-pro"), ("api.moonshot.cn", "kimi-k3"), ("generativelanguage.googleapis.com", "gemini-3-flash"),
                ("api.mistral.ai", "mistral-large-latest"), ("api.mistral.ai", "mistral-medium-3-5"), ("api.moonshot.ai", "kimi-k2.6"), ("generativelanguage.googleapis.com", "gemma-4"), ("api.example.com", "gemini-3-flash")]) {
                var m = new Model(client, $"https://{host}/v1", "k", name);
                await m.Ask([User("【快层】")], "off");
                await m.Ask([User("【慢层】")], "low");
                await m.Chat([User("做")], null);
            }
        });
        foreach (var b in bodies)
            foreach (string k in (string[])["model", "messages", "stream", "stream_options"]) b.Remove(k);
        const string Low = """{"reasoning_effort": "low"}""", High = """{"reasoning_effort": "high"}""";
        Assert.AreEqual(string.Join('\n', [Low, Low, High, Low, Low, High, Low, Low, High, Low, Low, High, .. Enumerable.Repeat("{}", 12)]), string.Join('\n', bodies.Select(b => PyJson.Write(b))));
    }

    [TestMethod] public void FailuresOfAChat() {
        void Fails(Service service, string finish, string error) {
            var (reply, note) = Chat(service);
            Assert.AreEqual((null, finish, "error", error), (reply.Message, reply.Finish, S(note["result"]), S(note["error"])));
        }
        JsonObject[] Half() => [Delta("content", "半")];
        foreach (var (answer, finish, error) in ((string, string, string)[])[(Http("", "503 X"), "http-503", "503"), (Stream(Half(), null), "network:incomplete", "incomplete"),
                     (Stream(Half(), null, """data: {"error":{"message":"x"}}""" + "\n\n"), "network:stream", "stream"), (Stream([], "content_filter"), "content_filter", "content_filter")]) {
            using var service = Says(answer);
            Fails(service, finish, error);
        }
        int port;
        using (var gone = Says("")) port = gone.Port;   // nobody there
        var notes = new List<JsonObject>();
        using var client = Model.Client(30, 55);
        Loop.Run(async () => {
            var reply = await new Model(client, $"http://127.0.0.1:{port}", "k", "m1", notes.Add).Chat([User("做")], null);
            Assert.AreEqual((null, "network:ConnectError", "error", "ConnectError"), (reply.Message, reply.Finish, S(notes[0]["result"]), S(notes[0]["error"])));
        });
    }

    /// <summary>In Python the clock is put forward by 50 s; here the time a connection is kept is short, and that of the product looked at.</summary>
    [TestMethod] public void APauseDoesNotCostANewConnection() {
        using var service = new Service(Http(Stop));
        using HttpClient kept = Model.Client(30, 55), dropped = Model.Client(30, 0.2);
        Loop.Run(async () => {
            async Task<int> Opened(HttpClient client) {
                int before = service.Opened;
                var m = new Model(client, service.Url, "k", "m");
                Assert.AreEqual("1", (await m.Ask([User("【快层】")], "off")).Raw);
                await Task.Delay(2500);
                Assert.AreEqual("1", (await m.Ask([User("【快层】")], "off")).Raw);
                return service.Opened - before;
            }
            Assert.AreEqual(1, await Opened(kept));
            Assert.AreEqual(2, await Opened(dropped));
        });
    }

    [TestMethod] public void TheModelOfTheSettings() {
        using var service = new Service(Http(Stop));
        Loop.Run(async () => {
            var connect = Model.Connector();
            JsonObject Setup(string? key) => new() { ["model"] = new JsonObject { ["url"] = service.Url, ["name"] = "m", ["key"] = key } };
            Assert.IsNull(connect([], _ => { }));
            Assert.IsNull(connect(new() { ["model"] = null }, _ => { }));
            Assert.IsNull(connect(Setup(null), _ => { }));
            Assert.IsNull(connect(Setup(""), _ => { }));
            var notes = new List<JsonObject>();
            var m = connect(Setup("k"), notes.Add)!;
            Assert.AreEqual((service.Url + "/chat/completions", "m"), (m.Url, m.Name));
            await m.Ask([User("x")], "off");
            await connect(Setup("k2"), notes.Add)!.Ask([User("x")], "off");
            Assert.AreEqual((2, 1), (notes.Count, service.Opened));   // all share the connections
        });
    }

    // ---------- the proxy of Windows ----------

    /// <summary>For everything, this computer too: whoever does not want that has to see to it.</summary>
    sealed class ForAll(string? url) : IWebProxy {
        public ICredentials? Credentials { get; set; }
        public Uri? GetProxy(Uri to) => url is null ? null : new(url);
        public bool IsBypassed(Uri to) => url is null;
    }

    /// <summary>Has Windows name this proxy meanwhile, null for none.</summary>
    static void WithProxy(string? url, Func<Task> act) {
        var before = HttpClient.DefaultProxy;
        HttpClient.DefaultProxy = new ForAll(url);
        try {
            Loop.Run(act);
        } finally {
            HttpClient.DefaultProxy = before;
        }
    }

    [TestMethod] public void WhichServicesAreAskedDirectly() {
        foreach (string url in (string[])["https://api.deepseek.com", "https://dashscope.aliyuncs.com/compatible-mode/v1", "http://localhost:11434/v1", "http://127.0.0.1:1", "http://127.8.8.8/v1", "http://[::1]:8080",
                "https://192.168.1.2/v1", "http://10.0.0.5:11434/v1", "http://[fd00::1]:8080"])
            Assert.IsTrue(Model.Direct(url), url);
        foreach (string url in (string[])["https://api.example.com/v1", "https://deepseek.com.example.com", "https://192.168.1.2.example.com/v1", "https://172.32.0.1/v1"]) Assert.IsFalse(Model.Direct(url), url);
    }

    [TestMethod, DoNotParallelize] public void OtherServicesGoThroughTheProxy() {
        var heads = new List<string>();
        using var here = new Service(Http(Stop));
        using var proxy = new Service(async (head, _, to) => {
            lock (heads) heads.Add(head);
            await to.WriteAsync(Encoding.ASCII.GetBytes(Http("", "502 X")));
            return true;
        });
        WithProxy(proxy.Url, async () => {
            var connect = Model.Connector();
            async Task<string?> Finish(string url) =>
                (await connect(new() { ["model"] = new JsonObject { ["url"] = url, ["name"] = "m", ["key"] = "sk-secret" } }, _ => { })!.Ask([User("x")], "off")).Finish;
            Assert.AreEqual(("stop", 0), (await Finish(here.Url), heads.Count));
            Assert.AreEqual("network:ProxyError", await Finish("https://model.invalid/v1"));
        });
        Assert.IsTrue(heads.Count > 0);
        foreach (string head in heads) {
            StringAssert.StartsWith(head, "CONNECT model.invalid:443 ");
            Assert.IsFalse(head.Contains("sk-secret", StringComparison.Ordinal));
        }
    }

    [TestMethod, DoNotParallelize] public void WhatIsWrongWithTheProxyIsTold() {
        void Fails(string? proxy, string finish) => WithProxy(proxy, async () => {
            using var client = Model.Client(30, 55, proxy: true);
            Assert.AreEqual(finish, (await new Model(client, "https://model.invalid/v1", "k", "m").Ask([User("x")], "off")).Finish);
        });
        foreach (string status in (string[])["407 X", "502 X"]) {
            using var service = new Service(Http("", status));
            Fails(service.Url, "network:ProxyError");
        }
        string url;
        using (var gone = new Service("")) url = gone.Url;   // nobody there
        Fails(url, "network:ProxyError");
        Fails(null, "network:ConnectError");   // there is none: it is the service that is not there
        Assert.AreEqual("通过系统代理连不上模型，请检查代理软件", S(HostText.ErrorOf("network:ProxyError")["text"]));
    }

    /// <summary>All the way to the service, with the time limits there are without a proxy.</summary>
    [TestMethod, DoNotParallelize] public void AnsweredThroughTheProxy() {
        using var rsa = RSA.Create(2048);
        using var made = new CertificateRequest("CN=model.invalid", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        using var own = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);   // Windows serves with none that is only in memory
        var keys = new List<string?>();
        using var proxy = new Service(async (_, _, to) => {
            await to.WriteAsync("HTTP/1.1 200 OK\r\n\r\n"u8.ToArray());
            using var tls = new SslStream(to, true);
            await tls.AuthenticateAsServerAsync(own);
            using var lines = new StreamReader(tls, Encoding.Latin1);
            while (await lines.ReadLineAsync() is { } first) {
                string head = first;
                while (await lines.ReadLineAsync() is { Length: > 0 } line) head += "\r\n" + line;
                await lines.ReadBlockAsync(new char[int.Parse(Service.Header(head, "content-length")!)]);
                lock (keys) keys.Add(Service.Header(head, "authorization"));
                if (first.StartsWith("POST /never/", StringComparison.Ordinal)) continue;
                await tls.WriteAsync(Encoding.UTF8.GetBytes(Http(Stop)));
            }
            return false;
        });
        WithProxy(proxy.Url, async () => {
            using var client = Model.Client(4, 55, real => {
                ((SocketsHttpHandler)real).SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
                return real;
            }, proxy: true);
            Task<Reply> Ask(string way) => new Model(client, $"https://model.invalid/{way}", "k", "m").Ask([User("x")], "off");
            for (int i = 0; i < 2; i++) Assert.AreEqual("1", (await Ask("v1")).Raw);
            Assert.AreEqual(1, proxy.Opened);
            var late = await Ask("never");
            Assert.IsTrue(late is { Finish: "network:ReadTimeout", Ms: >= 3900 and < 20_000 }, $"{late.Finish} {late.Ms}");
        });
        CollectionAssert.AreEqual((string[])["Bearer k", "Bearer k", "Bearer k"], keys);
    }

    // ---------- what .NET does by itself and must not, or the other way round ----------

    [TestMethod] public void ClosedWhileNothingWasAsked() {
        using var service = new Service(async (_, _, to) => {
            await to.WriteAsync(Encoding.UTF8.GetBytes(Http(Stop)));
            await Task.Delay(100);   // only after the client is done with it
            return false;
        });
        using var client = Model.Client(30, 55);
        Loop.Run(async () => {
            var m = new Model(client, service.Url, "k", "m");
            for (int i = 0; i < 4; i++) {
                Assert.AreEqual("1", (await m.Ask([User("x")], "off")).Raw);
                for (int n = 0; service.Closed <= i && n < 1000; n++) await Task.Delay(20);
                await Task.Delay(200);
            }
        });
        Assert.AreEqual((4, 4), (service.Opened, service.Asked));
    }

    /// <summary>One request is sent once: the core decides about another try.</summary>
    [TestMethod] public void GoneWithoutAnAnswer() {
        int n = 0;
        using var service = new Service(async (_, _, to) => {
            if (++n == 2) return false;
            await to.WriteAsync(Encoding.UTF8.GetBytes(Http(Stop)));
            return true;
        });
        using var client = Model.Client(30, 55);
        Loop.Run(async () => {
            var m = new Model(client, service.Url, "k", "m");
            Assert.AreEqual("stop", (await m.Ask([User("x")], "off")).Finish);
            Assert.AreEqual("network:RemoteProtocolError", (await m.Ask([User("x")], "off")).Finish);
            Assert.AreEqual("stop", (await m.Ask([User("x")], "off")).Finish);
        });
        Assert.AreEqual((2, 3), (service.Opened, service.Asked));
    }

    /// <summary>The time is for each step: an answer that keeps coming may take longer, also after a pause on a connection kept open.</summary>
    [TestMethod] public void SlowIsNotSilent() {
        const double Limit = 4;   // far more than each step takes, as the computer may be busy
        using var service = new Service(async (head, _, to) => {
            string way = head.Split(' ')[1].Split('/')[1];
            if (way == "late") await Task.Delay(2200);
            if (way == "never") await Service.Silent(to);
            await to.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {5 * 14 + Stop.Length}\r\n\r\n"));
            for (int i = 0; i < 5; i++) {
                if (way == "slow") await Task.Delay(1000);
                await to.WriteAsync(": keep-alive\n\n"u8.ToArray());
            }
            if (way == "stuck") await Service.Silent(to);
            await to.WriteAsync(Encoding.UTF8.GetBytes(Stop));
            return true;
        });
        using var client = Model.Client(Limit, 55);
        Loop.Run(async () => {
            async Task<(string?, long)> Took(string way) {
                var r = await new Model(client, $"{service.Url}/{way}", "k", "m").Ask([User("x")], "off");
                return (r.Finish, r.Ms!.Value);
            }
            var first = Took("slow");
            var others = (Took("never"), Took("stuck"));
            Assert.IsTrue(await first is ("stop", >= 4500));
            foreach (var (finish, ms) in new[] { await others.Item1, await others.Item2 })
                Assert.IsTrue(finish == "network:ReadTimeout" && ms is >= 3900 and < 20_000, $"{finish} {ms}");
            await Task.Delay(2200);   // the wait for the next answer does not begin here
            Assert.AreEqual("stop", (await Took("late")).Item1);
        });
    }

    /// <summary>What was answered before all of the request was taken is read all the same.</summary>
    [TestMethod] public void RefusedInTheMiddle() {
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen();
        var served = Task.Run(async () => {
            var c = await listener.AcceptAsync();
            await c.ReceiveAsync(new byte[100]);
            await c.SendAsync(Encoding.ASCII.GetBytes("HTTP/1.1 413 Too Large\r\nContent-Length: 0\r\n\r\n"));
            c.Shutdown(SocketShutdown.Send);
            var rest = new byte[1 << 20];
            while (await c.ReceiveAsync(rest) > 0) { }
            c.Dispose();
        });
        using var client = Model.Client(30, 55);
        Loop.Run(async () => {
            var reply = await new Model(client, $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndPoint!).Port}", "k", "m").Ask([User(new string('x', 20_000_000))], "off");
            Assert.AreEqual("http-413", reply.Finish);
        });
        Assert.IsTrue(served.Wait(30_000));
    }

    [TestMethod] public void CancelledIsNotedOnceAsCut() {
        using var service = new Service(async (head, _, to) => {
            if (!head.StartsWith("POST /mute")) await to.WriteAsync(Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 9999\r\n\r\n" + Stop));
            await Service.Silent(to);
            return false;
        });
        using var client = Model.Client(30, 55);
        var notes = new List<JsonObject>();
        Loop.Run(async () => {
            foreach (string way in (string[])["mute", "half"])
                foreach (bool chat in (bool[])[false, true]) {
                    using var stop = new CancellationTokenSource();
                    var m = new Model(client, $"{service.Url}/{way}", "k", "m", notes.Add);
                    var came = new TaskCompletionSource();
                    List<JsonObject> messages = [User("【慢层】")];
                    Task call = chat ? m.Chat(messages, null, cancel: stop.Token) : m.Ask(messages, "off", _ => came.TrySetResult(), cancel: stop.Token);
                    await Task.WhenAny(came.Task, Task.Delay(way == "mute" ? 500 : chat ? 3000 : 20_000));
                    stop.Cancel();
                    var e = await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => call);
                    Assert.AreEqual(stop.Token, e.CancellationToken);
                }
        });
        Assert.AreEqual("slow work slow work", string.Join(' ', notes.Select(n => S(n["purpose"]))));
        foreach (var n in notes) Assert.AreEqual(("cut", null, null), (S(n["result"]), n["error"], n["input"]));
        Assert.AreEqual((true, true, false, false), (notes[0]["firstMs"] is null, notes[1]["firstMs"] is null, notes[2]["firstMs"] is null, notes[3]["firstMs"] is null));
    }

    [TestMethod] public void KeysAndAddressesThatCannotBeSent() {
        using var service = new Service(Http(Stop));
        using var client = Model.Client(30, 55);
        string Finish(string url, string key) {
            string? finish = null;
            Loop.Run(async () => finish = (await new Model(client, url, key, "m").Ask([User("x")], "off")).Finish);
            return finish!;
        }
        foreach (var (key, finish) in Keys) Assert.AreEqual(finish, Finish(service.Url, key), PyJson.Write(key, ascii: true));
        foreach (string url in (string[])["api.example.com/v1", "127.0.0.1:1/v1", "ftp://127.0.0.1/v1", ""]) Assert.AreEqual("network:UnsupportedProtocol", Finish(url, "k"), url);
    }

    /// <summary>What Python made of them, tried by hand with httpx 0.29.0.</summary>
    static readonly (string Key, string Finish)[] Keys = [("sk-1", "stop"), ("密钥", "network:UnicodeEncodeError"), ("k\n", "network:LocalProtocolError"), ("k ", "network:LocalProtocolError"),
        ("a\nb", "network:LocalProtocolError"), ("a b", "stop"), ("a\tb", "stop"), (" k", "stop"), ("a\u0001b", "stop"), ("a\u0000b", "network:LocalProtocolError"), ("a\u001cb", "stop"), ("", "network:LocalProtocolError"), ("a\u007f", "stop")];

    /// <summary>"localhost" is IPv6 first, where nobody listens.</summary>
    [TestMethod] public void TheNextAddressIsNotWaitedForLong() {
        using var service = new Service(Http(Stop));
        Loop.Run(async () => {
            var took = new List<long>();
            for (int i = 0; i < 5 && took.All(ms => ms >= 1800); i++) {   // by itself .NET takes 2 s and more, each time; we do on a busy computer, now and then
                using var client = Model.Client(30, 55);
                var reply = await new Model(client, $"http://localhost:{service.Port}", "k", "m").Ask([User("x")], "off");
                Assert.AreEqual("stop", reply.Finish);
                took.Add(reply.Ms!.Value);
            }
            Assert.IsTrue(took[^1] < 1800, string.Join(' ', took));
        });
    }

    [TestMethod] public void NoSuchHost() {
        using var client = Model.Client(30, 55);
        Loop.Run(async () => Assert.AreEqual("network:ConnectError", (await new Model(client, "http://nobody.invalid", "k", "m").Ask([User("x")], "off")).Finish));
    }

    /// <summary>It speaks no TLS, or says nothing at all.</summary>
    [TestMethod] public void NoTls() {
        using var service = new Service(Http(Stop));
        using var noise = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        noise.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        noise.Listen();
        _ = Task.Run(async () => {
            using var c = await noise.AcceptAsync();
            await c.SendAsync(Encoding.ASCII.GetBytes(Http(Stop)));
            await c.ReceiveAsync(new byte[1000]);
            await c.ReceiveAsync(new byte[1000]);
        });
        using var client = Model.Client(4, 55);
        Loop.Run(async () => {
            var silent = new Model(client, $"https://127.0.0.1:{service.Port}", "k", "m").Ask([User("x")], "off");
            var talks = new Model(client, $"https://127.0.0.1:{((IPEndPoint)noise.LocalEndPoint!).Port}", "k", "m").Ask([User("x")], "off");
            Assert.AreEqual(("network:ConnectTimeout", "network:ConnectError"), ((await silent).Finish, (await talks).Finish));
        });
    }

    // ---------- the same as in Python ----------

    [TestMethod] public void TheSameAsPython() => Golden.Check("models", q => {
        var a = q!.AsArray();
        switch (S(a[0])) {
            case "host":
                return Model.HostOf(S(a[1])!);
            case "after":
                using (var r = new HttpResponseMessage()) {
                    if (S(a[1]) != "") r.Headers.TryAddWithoutValidation("Retry-After", S(a[1]));
                    return Model.After(r.Headers);
                }
            case "asked":
                return Model.Asked(S(a[1])!, a[2]!.GetValue<bool>(), a[3]!.GetValue<int>(), S(a[4]));
            case "counts":
                return Model.Counts(a[1]);
            case "purpose":
                return Model.PurposeOf([.. a[1]!.AsArray().Select(m => m!.AsObject())]);
            case "pictures":
                return Model.Pictures([.. a[1]!.AsArray().Select(m => m!.AsObject())]);
            default:
                try {
                    return Encoding.UTF8.GetString(Model.Sent(a[1]!));
                } catch (IOException e) {
                    return new JsonObject { ["fails"] = e.Message };
                }
        }
    });

    [TestMethod] public void ServedTheSameAsPython() {
        var scenarios = new System.Collections.Concurrent.ConcurrentDictionary<int, JsonObject>();
        var got = new System.Collections.Concurrent.ConcurrentDictionary<int, JsonArray>();
        using var service = new Service(async (head, body, to) => {
            string first = head.Split("\r\n")[0];
            int n = int.Parse(first.Split(' ')[1].Split('/')[1]);
            var s = scenarios[n];
            var headers = new JsonObject();
            foreach (string k in (string[])["accept", "accept-encoding", "authorization", "content-length", "content-type", "user-agent"]) headers[k] = Service.Header(head, k);
            string sent = Encoding.UTF8.GetString(body), then = sent.Replace("\"max_tokens\":12000", "\"max_tokens\":4000");   // Python left no more room to think
            headers["content-length"] = S(headers["content-length"]) is { } length ? $"{int.Parse(length) - sent.Length + then.Length}" : null;
            got.GetOrAdd(n, _ => []).Add(new JsonObject { ["line"] = first.Replace($"/{n}/", "/"), ["headers"] = headers, ["body"] = then });
            return await Play(s, to);
        });
        var clients = new Dictionary<double, HttpClient>();
        foreach (double limit in (double[])[0.5, 30]) clients[limit] = Model.Client(Math.Max(limit, 3), 55, real => new Here(real, service.Port));
        Golden.Check("models_served", q => {
            int n = q!["n"]!.GetValue<int>();
            scenarios[n] = q["answer"]!.AsObject();
            JsonObject answer = [];
            Loop.Run(async () => answer = await One(clients[q["answer"]!["limit"]!.GetValue<double>()], q.AsObject()));
            answer["sent"] = got.TryRemove(n, out var sent) ? sent : null;
            return answer;
        }, 12);
        foreach (var c in clients.Values) c.Dispose();
    }

    static async Task<JsonObject> One(HttpClient client, JsonObject q) {
        var notes = new List<JsonObject>();
        var pieces = new List<string>();
        var m = new Model(client, $"{S(q["host"])}/{q["n"]}/", "k", "m1", notes.Add);
        List<JsonObject> messages = [.. q["messages"]!.AsArray().Select(x => x!.AsObject())];
        JsonNode reply;
        try {
            if (S(q["call"]) == "ask") {
                var r = await m.Ask(messages, S(q["think"])!, q["sink"]!.GetValue<bool>() ? pieces.Add : null, S(q["purpose"]));
                reply = new JsonObject { ["raw"] = r.Raw, ["finish"] = r.Finish, ["usage"] = r.Usage?.DeepClone(), ["after"] = r.After };
            } else {
                var r = await m.Chat(messages, q["tools"] as JsonArray, q["max_tokens"]!.GetValue<int>(), think: S(q["think"])!);
                r.Message?.Remove(OwnThoughts.By);   // Python did not note it
                reply = new JsonObject { ["message"] = r.Message, ["finish"] = r.Finish, ["usage"] = r.Usage?.DeepClone(), ["broken"] = r.Broken is null ? null : new JsonArray([.. r.Broken.Select(b => (JsonNode)b)]) };
            }
        } catch (Exception e) when (e is not AssertFailedException) {
            reply = "raises";
        }
        var note = new JsonObject();
        if (notes.Count > 0)
            foreach (var (k, v) in notes[0])
                if (k is not ("at" or "ms")) note[k] = k == "firstMs" ? v is not null : v?.DeepClone();
        return new() { ["reply"] = reply, ["notes"] = notes.Count, ["note"] = note.Count > 0 ? note : null, ["pieces"] = new JsonArray([.. pieces.Select(p => (JsonNode)p)]) };
    }

    /// <summary>As play() of golden_models.py. Whether the connection stays.</summary>
    static async Task<bool> Play(JsonObject s, NetworkStream to) {
        string end = S(s["end"])!, framing = S(s["framing"])!;
        switch (end) {
            case "mute":
                await Service.Silent(to);
                return false;
            case "gone":
                return false;
            case "reset at once":
                return Service.Reset(to);
            case "garbage":
                await to.WriteAsync("garbage\r\n\r\n"u8.ToArray());
                return false;
        }
        var pieces = s["pieces"]!.AsArray().Select(p => Convert.FromBase64String(S(p)!)).ToList();
        string more = framing switch { "length" => $"Content-Length: {pieces.Sum(p => p.Length) + (end == "ok" ? 0 : 5)}", "chunked" => "Transfer-Encoding: chunked", _ => "Connection: close" };
        await to.WriteAsync(Encoding.Latin1.GetBytes($"HTTP/1.1 {s["status"]} X\r\n{string.Concat(s["headers"]!.AsObject().Select(h => $"{h.Key}: {S(h.Value)}\r\n"))}{more}\r\n\r\n"));
        foreach (var p in pieces) await to.WriteAsync(framing == "chunked" ? [.. Encoding.ASCII.GetBytes($"{p.Length:x}\r\n"), .. p, 13, 10] : p);
        switch (end) {
            case "silent":
                await Service.Silent(to);
                return false;
            case "reset":
                await Task.Delay(700);   // what came before it is not to be lost
                return Service.Reset(to);
            case "cut":
                return false;
        }
        if (framing == "chunked") await to.WriteAsync("0\r\n\r\n"u8.ToArray());
        return framing != "close";
    }
}
