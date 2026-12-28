using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Agent.Host;

/// <summary>models.Model: requests to an OpenAI-compatible address, each noted for the usage figures.</summary>
/// <param name="client">See Client(): the time limits and the names of what fails are its.</param>
/// <param name="note">Hears of every request.</param>
public sealed class Model(HttpClient client, string url, string key, string name, Action<JsonObject>? note = null) : IModel {
    const int FastTokens = 4000, SlowTokens = 12000, WorkTokens = 16000;   // DeepSeek counts the thoughts too: planning under many conditions took up to 9000
    /// <summary>How a turn of the user begins that the model writes itself after its action; in JSON a line break is escaped.</summary>
    static string MadeUp => Lang.Of("\n用户", "\nThe user");

    public string Url { get; } = url.TrimEnd('/') is var u && u.EndsWith("/chat/completions", StringComparison.Ordinal) ? u : u + "/chat/completions";
    public string Name => name;

    /// <summary>One provider's usage fields as ours; null for what it does not tell.</summary>
    internal static JsonObject Counts(JsonNode? usage) {
        var u = OrEmpty(usage);
        return new() {
            ["input"] = u["prompt_tokens"]?.DeepClone(),
            ["cached"] = (u["prompt_cache_hit_tokens"] ?? OrEmpty(u["prompt_tokens_details"])["cached_tokens"])?.DeepClone(),
            ["output"] = u["completion_tokens"]?.DeepClone(),
            ["reasoning"] = OrEmpty(u["completion_tokens_details"])["reasoning_tokens"]?.DeepClone(),
        };
    }

    internal static long Pictures(IReadOnlyList<JsonObject> messages) =>
        messages.Sum(m => m["content"] is JsonArray parts ? parts.LongCount(p => Is(Dict(p)["type"], "image_url")) : 0);

    /// <summary>slow, fast, compact or review: what a call is asked for, from its last message (see Session.Ask and Lessons).</summary>
    public static string PurposeOf(IReadOnlyList<JsonObject> messages) {
        string last = messages[^1]["content"] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";
        bool Begins(string with, string english) => last.StartsWith(with, StringComparison.Ordinal) || last.StartsWith(english, StringComparison.Ordinal);
        return Begins("【慢层】", "[SLOW LAYER]") ? "slow" : Begins("【快层】", "[FAST LAYER]") ? "fast" : Begins("【总结】", "[SUMMARY]") ? "compact" : "review";
    }

    /// <summary>What to add to a request. Every service has its own word for thinking, and may refuse one it does not know, or a
    /// limit or a temperature under this name: one we do not know gets none of them. As app/src/Core/ModelClient.cs.</summary>
    internal static JsonObject Asked(string host, bool think, int maxTokens, string? effort = null, string model = "") {
        var more = new JsonObject();
        bool deepSeek = OwnThoughts.DeepSeek(host, model);
        if (deepSeek) {
            more["thinking"] = new JsonObject { ["type"] = think ? "enabled" : "disabled" };
            if (think) more["reasoning_effort"] = effort;
        } else if (OwnThoughts.Switch(host, model)) more["enable_thinking"] = think;
        if (deepSeek || host.EndsWith("aliyuncs.com", StringComparison.Ordinal)) {
            more["max_tokens"] = maxTokens;
            if (!think && !OwnThoughts.Always(host, model)) more["temperature"] = 0;
        }
        return more;
    }

    static readonly Encoding Utf8 = Encoding.GetEncoding("utf-8", new EncoderReplacementFallback("?"), new DecoderReplacementFallback("\ufffd"));

    /// <summary>The bytes of a request. Half an emoji, which windows and models do write, becomes a question mark.</summary>
    internal static byte[] Sent(JsonNode body) {
        try {
            return Utf8.GetBytes(PyJson.Tight(body));
        } catch (JsonException e) {
            throw new Failure("ValueError", e);
        }
    }

    /// <summary>Seconds the service asks to wait before the next request; null if it does not say, or tells a date instead.</summary>
    internal static int? After(HttpResponseHeaders headers) {
        string s = headers.NonValidated.TryGetValues("Retry-After", out var all) ? string.Join(", ", all) : "";
        return s == "" || s.AsSpan().ContainsAnyExceptInRange('0', '9') ? null : int.TryParse(s, out int n) ? n : int.MaxValue;
    }

    /// <summary>As Session wants it. A failure is a reply too: Finish "http-503" or "network:ReadTimeout", with an empty Raw, and
    /// After, see After(). Cancelled, it is noted as cut.</summary>
    public async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
        var reply = await AskOnce(messages, think, sink, purpose, cancel);
        return Learned(reply.Finish, reply.Said) ? await AskOnce(messages, think, sink, purpose, cancel) : reply;
    }

    bool Learned(string? finish, string? said) => finish is "http-400" or "http-422" && OwnThoughts.Learn(HostOf(Url) ?? "", name, said);

    async Task<Reply> AskOnce(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink, string? purpose, CancellationToken cancel) {
        cancel.ThrowIfCancellationRequested();
        bool off = think == "off";
        purpose ??= PurposeOf(messages);
        var body = new JsonObject { ["model"] = name, ["messages"] = Copy(messages), ["stream"] = true, ["stream_options"] = new JsonObject { ["include_usage"] = true } };
        string host = HostOf(Url) ?? "";
        if (host.EndsWith("mistral.ai", StringComparison.Ordinal)) body.Remove("stream_options");   // may refuse it, and tells the usage anyway
        Add(body, Asked(host, !off, off || !OwnThoughts.DeepSeek(host, name) ? FastTokens : SlowTokens, think, name));
        if (OwnThoughts.Effort(host, name, hard: false) is { } effort) body["reasoning_effort"] = effort;
        if (off && purpose is ("slow" or "fast") && body.ContainsKey("temperature")) body["stop"] = new JsonArray(MadeUp);   // not with thoughts, which may well speak of the user
        var call = new Call();
        var text = new List<JsonNode?>();
        var thoughts = new Thoughts();
        string? finish = null;
        long ms;
        try {
            var end = await Send(body, call, false, d => {
                var piece = Piece(Thoughts.Told(d["content"]));
                if (Said(piece) is { } words) piece = thoughts.Take(words);
                text.Add(piece);
                sink?.Invoke(Said(piece) ?? throw new Failure("TypeError"));
            }, cancel);
            if (thoughts.Rest() is { Length: > 0 } rest) {
                text.Add(rest);
                sink?.Invoke(rest);
            }
            if (call.Refused) {
                text.Clear();
                finish = Said(end);
            } else {
                if (end is null || Is(end, "insufficient_system_resource")) end = "network:incomplete";   // cut off, by the line or by the service
                finish = Said(end) ?? throw new Failure("AttributeError");
                call.Result = "ok";
                if (finish.StartsWith("network:", StringComparison.Ordinal)) {
                    text.Clear();
                    (call.Result, call.Error) = ("error", finish["network:".Length..]);
                }
            }
        } catch (Exception) when (cancel.IsCancellationRequested) {
            throw new OperationCanceledException(cancel);
        } catch (Exception e) {
            text.Clear();
            (call.Result, call.Error) = ("error", NameOf(e));
            finish = "network:" + call.Error;
        } finally {
            ms = call.Ms();
            Note(call, purpose, HostOf(Url), messages, ms);
        }
        return new(Thoughts.After(Join(text)), finish, ms, call.Usage as JsonObject, call.After, call.Said);
    }

    /// <summary>One turn of a worker, thinking and with tools. The message goes back as it is, thoughts included, or the service refuses
    /// what follows; Broken has the ids of calls whose arguments were no JSON object, {} now. A failure has no message and a
    /// Finish as from Ask(), or "content_filter".</summary>
    public async Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = WorkTokens, string purpose = "work", string think = "high", CancellationToken cancel = default) {
        var reply = await ChatOnce(messages, tools, maxTokens, purpose, think, cancel);
        return Learned(reply.Finish, reply.Said) ? await ChatOnce(messages, tools, maxTokens, purpose, think, cancel) : reply;
    }

    async Task<ChatReply> ChatOnce(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens, string purpose, string think, CancellationToken cancel) {
        cancel.ThrowIfCancellationRequested();
        string host = HostOf(Url) ?? "";
        var body = new JsonObject { ["model"] = name, ["stream"] = true, ["stream_options"] = new JsonObject { ["include_usage"] = true } };
        if (host.EndsWith("mistral.ai", StringComparison.Ordinal)) body.Remove("stream_options");   // as in Ask()
        Add(body, Asked(host, true, maxTokens, think, name));
        if (OwnThoughts.Effort(host, name, think == "high") is { } effort) body["reasoning_effort"] = effort;
        if (tools is { Count: > 0 }) body["tools"] = tools.DeepClone();
        var sent = Copy(messages);
        OwnThoughts.Keep(sent, host, name);
        body["messages"] = sent;
        var call = new Call();
        List<JsonNode?> text = [], thoughts = [];
        var before = new Thoughts();
        var calls = new SortedDictionary<long, Part>();
        string finish;
        bool failed;
        long ms;
        try {
            var end = await Send(body, call, true, d => {
                var piece = Piece(Thoughts.Told(d["content"]));
                text.Add(Said(piece) is { } words ? before.Take(words) : piece);
                thoughts.Add(Piece(d["reasoning_content"]));
                foreach (var p in Each(d["tool_calls"])) {
                    var part = Dict(p);
                    // Some leave the index out; then an id tells that another one begins.
                    long i = part["index"] is { } at ? Index(at) : Replies.Truthy(part["id"]) || calls.Count == 0 ? calls.Count : calls.Count - 1;
                    if (!calls.TryGetValue(i, out var one)) calls[i] = one = new();
                    var f = OrEmpty(part["function"]);
                    if (one.Id == "") one.Id = Word(part["id"]);
                    if (one.Name == "") one.Name = Word(f["name"]);
                    one.Arguments.Append(Word(f["arguments"]));
                    if (part["extra_content"] is JsonObject extra) one.Extra = extra;
                }
            }, cancel);
            text.Add(before.Rest());
            finish = end is null ? "network:incomplete" : Said(end) ?? throw new Failure("AttributeError");   // the line was cut, or this is no model
            failed = finish.StartsWith("http-", StringComparison.Ordinal) || finish.StartsWith("network:", StringComparison.Ordinal)
                || finish is "content_filter" or "insufficient_system_resource";
            if (!call.Refused) (call.Result, call.Error) = failed ? ("error", Without(Without(finish, "http-"), "network:")) : ("ok", null);
        } catch (Exception) when (cancel.IsCancellationRequested) {
            throw new OperationCanceledException(cancel);
        } catch (Exception e) {   // as in Ask()
            failed = true;
            (call.Result, call.Error) = ("error", NameOf(e));
            finish = "network:" + call.Error;
        } finally {
            ms = call.Ms();
            Note(call, purpose, host, messages, ms);
        }
        var usage = call.Usage as JsonObject;
        if (failed) return new(null, finish, ms, usage, Said: call.Said);
        var message = new JsonObject { ["role"] = "assistant", ["content"] = Thoughts.After(Join(text)) };
        var broken = new List<string>();
        if (thoughts.Any(Replies.Truthy)) message["reasoning_content"] = Join(thoughts);
        foreach (var (i, c) in calls) {
            if (c.Id == "") c.Id = $"call_{i}";
            string arguments = c.Arguments.ToString(), bare = PyText.Strip(arguments);
            bool fine;
            try {
                fine = PyJson.Parse(bare == "" ? "{}" : bare) is JsonObject;
            } catch (JsonException) {
                fine = false;
            }
            if (!fine) broken.Add(c.Id);
            if (message["tool_calls"] is not JsonArray all) message["tool_calls"] = all = [];
            var made = new JsonObject {
                ["id"] = c.Id, ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = fine && bare != "" ? arguments : "{}" },
            };
            if (c.Extra is not null) made["extra_content"] = c.Extra.DeepClone();
            all.Add(made);
        }
        if (message.ContainsKey("reasoning_content") || calls.Values.Any(c => c.Extra is not null)) message[OwnThoughts.By] = OwnThoughts.Of(host, name);
        return new(message, finish, ms, usage, broken);
    }

    /// <summary>One request under way, and what is noted of it.</summary>
    sealed class Call {
        public readonly long At = Clock.Ms;
        readonly long start = Stopwatch.GetTimestamp();
        public long? First;
        public JsonNode? Usage;
        public string Result = "cut";
        public string? Error;
        /// <summary>The service did not take the request.</summary>
        public bool Refused;
        public int? After;
        public string? Said;

        public long Ms() => (long)Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    /// <summary>A tool call put together from its pieces.</summary>
    sealed class Part {
        public string Id = "", Name = "";
        public readonly StringBuilder Arguments = new();
        /// <summary>What the service gave with it, to be sent back.</summary>
        public JsonObject? Extra;
    }

    /// <summary>Sends body and hands on every piece of the answer. How it finished: as the service says, null if it did not, "http-503"
    /// if it refused, "http-quota" if the account has nothing left, "http-few" if it may only send too few, "network:stream" if it broke off.</summary>
    /// <param name="tools">Whether a tool call counts as the first of the answer.</param>
    async Task<JsonNode?> Send(JsonObject body, Call call, bool tools, Action<JsonObject> take, CancellationToken cancel) {
        using var request = Request(Sent(body));
        // Not on the loop: which proxy to take is looked up before anything is awaited, and may take seconds.
        using var r = await Task.Run(() => client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel), cancel);
        cancel.ThrowIfCancellationRequested();
        if (r.StatusCode != HttpStatusCode.OK) {
            (call.Refused, call.Result, call.Error, call.After) = (true, "error", $"{(int)r.StatusCode}", After(r.Headers));
            var refusal = await Refusal.Read(r, HostOf(Url) ?? "", key, cancel);
            call.Said = refusal.Said;
            if (refusal is { Few: true, Spent: false } && r.StatusCode == HttpStatusCode.TooManyRequests) {
                call.After = null;   // it says a few seconds, which is not true
                return "http-few";
            }
            return refusal.Spent && r.StatusCode != HttpStatusCode.PaymentRequired ? "http-quota" : $"http-{(int)r.StatusCode}";
        }
        JsonNode? finish = null;
        await foreach (string line in Lines(r, cancel)) {
            if (!line.StartsWith("data:", StringComparison.Ordinal) || PyText.Strip(line[5..]) == "[DONE]") continue;
            var b = Dict(PyJson.Parse(line[5..]));
            if (Replies.Truthy(b["error"])) {
                var refusal = Refusal.Of(b, HostOf(Url) ?? "", key);
                call.Said = refusal.Said;
                if (!refusal.Spent) return "network:stream";
                (call.Refused, call.Result, call.Error) = (true, "error", "stream");
                return "http-quota";
            }
            if (Replies.Truthy(b["usage"])) call.Usage = b["usage"];
            foreach (var choice in Each(b["choices"])) {
                var c = Dict(choice);
                var d = OrEmpty(c["delta"]);
                if (call.First is null && (Replies.Truthy(d["content"]) || Replies.Truthy(d["reasoning_content"]) || tools && Replies.Truthy(d["tool_calls"]))) call.First = call.Ms();
                take(d);
                if (Replies.Truthy(c["finish_reason"])) finish = c["finish_reason"];
            }
        }
        return finish;
    }

    HttpRequestMessage Request(byte[] body) {
        if (!Uri.TryCreate(Url, UriKind.Absolute, out var to) || to.Scheme is not ("http" or "https")) throw new Failure("UnsupportedProtocol");
        // HttpClient would leave out a header it cannot send, and the service would complain about something else.
        if (!Ascii.IsValid(key)) throw new Failure("UnicodeEncodeError");
        if (key == "" || key[^1] is ' ' or '\t' || key.AsSpan().ContainsAny("\0\n\r\v\f")) throw new Failure("LocalProtocolError");
        var request = new HttpRequestMessage(HttpMethod.Post, to) { Content = new ByteArrayContent(body) };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
        return request;
    }

    void Note(Call call, string purpose, string? host, IReadOnlyList<JsonObject> messages, long ms) {
        // Long throughout: a number made in C# converts to its own type only.
        var record = new JsonObject { ["at"] = call.At, ["purpose"] = purpose, ["host"] = host, ["model"] = name };
        Add(record, Counts(call.Usage));
        record["images"] = Pictures(messages);
        record["firstMs"] = call.First;
        record["ms"] = ms;
        record["result"] = call.Result;
        record["error"] = call.Error;
        note?.Invoke(record);
    }

    /// <summary>urlsplit(url).hostname</summary>
    internal static string? HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var at) && at.Host != "" ? at.Host.Trim('[', ']') : null;

    static JsonArray Copy(IReadOnlyList<JsonObject> messages) => new([.. messages.Select(m => m.DeepClone())]);

    static void Add(JsonObject to, JsonObject more) {
        foreach (var (k, v) in more) to[k] = v?.DeepClone();
    }

    static string Without(string s, string start) => s.StartsWith(start, StringComparison.Ordinal) ? s[start.Length..] : s;

    // ---------- what services write, taken as Python takes it ----------

    static string? Said(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;
    static bool Is(JsonNode? o, string text) => Said(o) == text;

    static JsonObject Dict(JsonNode? o) => o as JsonObject ?? throw new Failure("AttributeError");
    static JsonObject OrEmpty(JsonNode? o) => Replies.Truthy(o) ? Dict(o) : [];

    static IEnumerable<JsonNode?> Each(JsonNode? o) => !Replies.Truthy(o) ? [] : o switch {
        JsonArray all => all,
        JsonObject => throw new Failure("AttributeError"),   // its names, which are texts
        _ => throw new Failure(Said(o) is null ? "TypeError" : "AttributeError"),
    };

    /// <summary>A piece of the text. Not always one: some services write a list of parts.</summary>
    static JsonNode? Piece(JsonNode? o) => Replies.Truthy(o) ? o : "";

    static string Join(List<JsonNode?> pieces) => string.Concat(pieces.Select(p => Said(p) ?? throw new InvalidOperationException("a piece of the answer is no text")));

    static string Word(JsonNode? o) => !Replies.Truthy(o) ? "" : Said(o) ?? throw new Failure("TypeError");

    static long Index(JsonNode o) => o.GetValueKind() == JsonValueKind.Number && o.GetValue<double>() is var n && n == Math.Floor(n) && Math.Abs(n) < 1e15 ? (long)n
        : throw new Failure("TypeError");

    // ---------- the connection ----------

    /// <summary>Whether a service is asked without the proxy of Windows: one on this computer, and those we name ourselves.
    /// As app/src/Core/ModelClient.cs.</summary>
    internal static bool Direct(string url) => !Uri.TryCreate(url, UriKind.Absolute, out var at) || Near.Is(at)
        || at.Host.EndsWith("deepseek.com", StringComparison.Ordinal) || at.Host.EndsWith("aliyuncs.com", StringComparison.Ordinal);

    /// <summary>host.connector(): one client for all that are asked directly and one for the others, with connections kept 55 s and no
    /// redirect or cookies.</summary>
    public static Connect Connector() {
        // The user pauses for longer than the 5 s a connection is kept by default there; DeepSeek closes it after 60.
        HttpClient direct = Client(120, 55), proxied = Client(120, 55, proxy: true);
        return (setup, note) => {
            var m = OrEmpty(setup["model"]);
            if (!Replies.Truthy(m["key"])) return null;
            string url = m["url"]!.GetValue<string>();
            return new Model(Direct(url) ? direct : proxied, url, m["key"]!.GetValue<string>(), m["name"]!.GetValue<string>(), note);
        };
    }

    /// <summary>httpx.AsyncClient. What fails is a Failure with the name of the exception there, or gets it from NameOf().</summary>
    /// <param name="limit">Seconds for connecting, for each write and for each read, not for the whole.</param>
    /// <param name="idle">Seconds a connection is kept with nothing to do.</param>
    /// <param name="through">Puts something before it, for tests.</param>
    /// <param name="proxy">Goes by the proxy settings of Windows, as they are at each request.</param>
    internal static HttpClient Client(double limit, double idle, Func<HttpMessageHandler, HttpMessageHandler>? through = null, bool proxy = false) {
        var handler = new SocketsHttpHandler {
            AllowAutoRedirect = false, UseProxy = proxy, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectTimeout = TimeSpan.FromSeconds(limit), PooledConnectionIdleTimeout = TimeSpan.FromSeconds(idle),
            MaxResponseDrainSize = 0,   // an answer nobody reads to its end takes its connection with it
            ConnectCallback = (c, cancel) => proxy ? Reached(c, cancel) : Connected(c.DnsEndPoint, cancel),
            // What goes through a tunnel is timed at its end; two on top of each other would run out at the same moment.
            PlaintextStreamFilter = (c, _) => ValueTask.FromResult(Tunnel(c.InitialRequestMessage) ? c.PlaintextStream : new Timed(c.PlaintextStream, TimeSpan.FromSeconds(limit))),
        };
        var client = new HttpClient(through is null ? handler : through(handler)) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "python-httpx/0.29.0");   // as ever: some gateways refuse a request without one
        return client;
    }

    /// <summary>An error by the name of the exception it is in Python, which the user's messages and the usage record go by.</summary>
    sealed class Failure(string name, Exception? from = null) : IOException(name, from) {
        public string Name { get; } = name;
    }

    static string NameOf(Exception e) {
        for (var x = e; x is not null; x = x.InnerException)
            if (x is Failure f) return f.Name;
        return e switch {
            JsonException => "JSONDecodeError",
            InsufficientExecutionStackException => "RecursionError",
            InvalidDataException => "DecodingError",
            OperationCanceledException => "ConnectTimeout",   // the only time limit that is not Timed's
            HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError } => "ConnectError",
            HttpRequestException { HttpRequestError: HttpRequestError.ProxyTunnelError } => "ProxyError",
            HttpRequestException or HttpIOException => "RemoteProtocolError",
            IOException => "ReadError",
            _ => e.GetType().Name,
        };
    }

    /// <summary>Whether this only asks a proxy for a connection to the service.</summary>
    static bool Tunnel(HttpRequestMessage request) => request.Method == HttpMethod.Connect;

    /// <summary>Connected(), but tells a proxy that is not there from a service that is not.</summary>
    static async ValueTask<Stream> Reached(SocketsHttpConnectionContext c, CancellationToken cancel) {
        try {
            return await Connected(c.DnsEndPoint, cancel).ConfigureAwait(false);
        } catch (Failure e) when (Tunnel(c.InitialRequestMessage) || c.InitialRequestMessage.RequestUri!.IdnHost != c.DnsEndPoint.Host) {
            throw new Failure("ProxyError", e);
        }
    }

    /// <summary>As anyio.connect_tcp: one address of the host after the other, each a quarter of a second after the one before unless
    /// that failed sooner, and the first that answers is taken. By itself .NET waits for each to fail, which takes seconds for
    /// "localhost" where a server only listens on IPv4, and longer where IPv6 leads nowhere.</summary>
    static async ValueTask<Stream> Connected(DnsEndPoint to, CancellationToken cancel) {
        IPAddress[] found;
        try {
            found = IPAddress.TryParse(to.Host, out var own) ? [own] : await Dns.GetHostAddressesAsync(to.Host, cancel).ConfigureAwait(false);
        } catch (SocketException e) {
            throw new Failure("ConnectError", e);
        }
        var addresses = new List<IPAddress>();
        bool six = false, four = false;
        foreach (var a in found)   // the first of IPv6, the first of IPv4, the others as they come
            if (a.AddressFamily == AddressFamily.InterNetworkV6 && !six) {
                six = true;
                addresses.Insert(0, a);
            } else if (a.AddressFamily == AddressFamily.InterNetwork && !four && six) {
                four = true;
                addresses.Insert(1, a);
            } else addresses.Add(a);

        using var over = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        var stop = over.Token;
        var won = new TaskCompletionSource<Socket>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tries = new List<Task>();
        foreach (var a in addresses) {
            tries.Add(Try(a));
            await Task.WhenAny(tries[^1], won.Task, Task.Delay(250, stop)).ConfigureAwait(false);
            if (won.Task.IsCompleted || cancel.IsCancellationRequested) break;
        }
        await Task.WhenAny(won.Task, Task.WhenAll(tries)).ConfigureAwait(false);
        bool failed = won.TrySetCanceled(CancellationToken.None);   // from here on nobody else wins
        over.Cancel();
        if (!failed) return new NetworkStream(won.Task.Result, true);
        cancel.ThrowIfCancellationRequested();
        throw new Failure("ConnectError");

        async Task Try(IPAddress a) {
            Socket? s = null;
            try {
                s = new(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await s.ConnectAsync(a, to.Port, stop).ConfigureAwait(false);
                if (won.TrySetResult(s)) return;
            } catch (Exception e) when (e is SocketException or OperationCanceledException) { }
            s?.Dispose();
        }
    }

    /// <summary>A connection on which each read and each write has its time, and which tells what went wrong as httpx does.</summary>
    sealed class Timed(Stream inner, TimeSpan limit) : Stream {
        readonly Lock gate = new();
        CancellationTokenSource? reading;
        bool broken;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancel = default) {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            lock (gate) reading = stop;
            stop.CancelAfter(limit);
            try {
                return await inner.ReadAsync(buffer, stop.Token).ConfigureAwait(false);
            } catch (OperationCanceledException) when (!cancel.IsCancellationRequested) {
                throw new Failure("ReadTimeout");
            } catch (IOException e) {
                throw new Failure("ReadError", e);
            } finally {
                lock (gate) reading = null;
            }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default) {
            if (broken) return;
            Await(Timeout.InfiniteTimeSpan);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            stop.CancelAfter(limit);
            try {
                await inner.WriteAsync(buffer, stop.Token).ConfigureAwait(false);
            } catch (OperationCanceledException) when (!cancel.IsCancellationRequested) {
                throw new Failure("WriteTimeout");
            } catch (IOException) {
                broken = true;   // the service may have answered before it had all of the request: reading tells
            } finally {
                Await(limit);
            }
        }

        /// <summary>HttpClient may have begun to read before it wrote, while the connection had nothing to do yet.</summary>
        void Await(TimeSpan time) {
            lock (gate) reading?.CancelAfter(time);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => ReadAsync(buffer.AsMemory(offset, count), cancel).AsTask();
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel) => WriteAsync(buffer.AsMemory(offset, count), cancel).AsTask();
        public override Task FlushAsync(CancellationToken cancel) => broken ? Task.CompletedTask : inner.FlushAsync(cancel);
        protected override void Dispose(bool disposing) {
            if (disposing) inner.Dispose();
        }

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    /// <summary>response.aiter_lines(). It breaks where splitlines() does, so also at U+2028 and U+0085, which JSON allows within a text:
    /// such a reply fails there too, with JSONDecodeError.</summary>
    static async IAsyncEnumerable<string> Lines(HttpResponseMessage r, [EnumeratorCancellation] CancellationToken cancel) {
        using var stream = await r.Content.ReadAsStreamAsync(cancel);
        var decoder = Charset(r.Content.Headers).GetDecoder();
        var data = new byte[64 * 1024];
        var text = new char[Utf8.GetMaxCharCount(data.Length)];
        var line = new StringBuilder();
        bool cr = false;   // ended by \r, and \n may follow
        while (true) {
            int size = await stream.ReadAsync(data, cancel);
            cancel.ThrowIfCancellationRequested();
            int n = decoder.GetChars(data, 0, size, text, 0, size == 0);
            for (int i = 0; i < n; i++) {
                char c = text[i];
                if (cr) {
                    cr = false;
                    yield return Taken();
                    if (c == '\n') continue;
                }
                if (c == '\r') cr = true;
                else if (c is '\n' or '\v' or '\f' or '\x1c' or '\x1d' or '\x1e' or '\x85' or '\u2028' or '\u2029') yield return Taken();
                else line.Append(c);
            }
            if (size > 0) continue;
            if (cr || line.Length > 0) yield return Taken();
            yield break;
        }

        string Taken() {
            string s = line.ToString();
            line.Clear();
            return s;
        }
    }

    static Encoding Charset(HttpContentHeaders headers) {
        string? name = null;
        try {
            name = headers.ContentType?.CharSet?.Trim('"', '\'', ' ');
            if (string.IsNullOrEmpty(name)) return Utf8;
            if (name.Equals("latin-1", StringComparison.OrdinalIgnoreCase)) name = "latin1";   // the one common name that .NET does not know
            var bad = new DecoderReplacementFallback("\ufffd");
            return CodePagesEncodingProvider.Instance.GetEncoding(name, EncoderFallback.ReplacementFallback, bad) ?? Encoding.GetEncoding(name, EncoderFallback.ReplacementFallback, bad);
        } catch (ArgumentException) {
            return Utf8;
        }
    }
}
