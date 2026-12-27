using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>A model at an address compatible with OpenAI's, and the key for it. The key belongs in no message and no log.</summary>
/// <param name="Url">With or without /chat/completions.</param>
/// <param name="Quick">The one for small jobs, for the usage record.</param>
/// <param name="Context">Tokens it takes, if the user told.</param>
public record ModelAt(string Url, string Name, string Key, bool Quick, long? Context = null) {
    public Uri Address => new(Url.TrimEnd('/') is var u && u.EndsWith("/chat/completions") ? u : u + "/chat/completions");

    // The usual one of a record would show the key.
    public override string ToString() => $"{Name}（{Address.Host}）";
}

/// <param name="Purpose">What it is asked for, as the usage page groups it.</param>
/// <param name="Messages">As they are sent, but for what <see cref="OwnThoughts"/> takes out.</param>
public record ModelRequest(string Purpose, JsonArray Messages) {
    /// <summary>Name, description and parameters of each.</summary>
    public JsonArray? Tools { get; init; }
    public bool Think { get; init; }
    public int MaxTokens { get; init; } = 4000;
    /// <summary>For the whole answer.</summary>
    public TimeSpan Limit { get; init; } = TimeSpan.FromMinutes(5);
    public string? Conversation { get; init; }
}

/// <param name="Arguments">JSON, if the model kept to it.</param>
public record ToolCall(string Id, string Name, string Arguments) {
    /// <summary>What the service gave with it, to be sent back.</summary>
    public JsonObject? Extra { get; init; }
}

/// <param name="Full">False if it was too long and ends in the middle.</param>
public record ModelAnswer(string Text, string Reasoning, IReadOnlyList<ToolCall> Calls, bool Full) {
    /// <summary>Tokens of the request, if the service told.</summary>
    public long? Input { get; init; }
    /// <summary>The model thought first, also where its thoughts are not in Reasoning.</summary>
    public bool Thought { get; init; }

    /// <summary>As a message of the conversation, for requests that follow.</summary>
    /// <param name="from">The model that gave it.</param>
    public JsonObject Message(ModelAt from) {
        var message = new JsonObject { ["role"] = "assistant", ["content"] = Text, [OwnThoughts.By] = OwnThoughts.Of(from.Address.Host, from.Name) };
        if (Reasoning != "") message["reasoning_content"] = Reasoning;
        if (Calls.Count == 0) return message;
        var calls = new JsonArray();
        foreach (var c in Calls) {
            var call = new JsonObject { ["id"] = c.Id, ["type"] = "function", ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments } };
            if (c.Extra is not null) call["extra_content"] = c.Extra.DeepClone();
            calls.Add((JsonNode)call);
        }
        message["tool_calls"] = calls;
        return message;
    }
}

/// <summary>A request that failed, in words for the user, with those of the service after them if it gave any, see <see cref="Refusal"/>.</summary>
/// <param name="code">For the usage record: the HTTP status or the kind of failure.</param>
/// <param name="passing">Likely to be over in a moment, and nothing was answered yet.</param>
public class ModelError(string code, string message, bool passing = false) : UserError(message) {
    public string Code => code;
    public bool Passing => passing;
}

/// <summary>Asks a model, streaming. Every request is noted once, with the fields of a line in UsageLog.cs.</summary>
public static class ModelClient {
    const int Attempts = 2;
    static readonly TimeSpan Pause = TimeSpan.FromSeconds(1.5);
    /// <summary>Between two lines. A busy service sends empty ones to say that it is still there.</summary>
    static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);
    /// <summary>One close by has to load the model first, which may take longer than that.</summary>
    static readonly TimeSpan Loading = TimeSpan.FromMinutes(2);

    /// <summary>How long to wait for a model, if that is enough for one in the cloud.</summary>
    public static TimeSpan Patience(ModelAt model, TimeSpan usual) => Near.Is(model.Address) && usual < Loading ? Loading : usual;

    static readonly HttpClient Straight = Client(proxy: false), Proxied = Client(proxy: true);

    // To the address and no further: a redirect would take the key elsewhere.
    static HttpClient Client(bool proxy) => new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseProxy = proxy, UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(15), PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = (c, stop) => Connected(c.DnsEndPoint, stop),
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Tries the addresses of a host a quarter of a second apart, IPv6 and IPv4 in turn, and takes the first that answers.
    /// By itself .NET waits for each to fail, which takes all the time there is where IPv6 leads nowhere.
    /// As app/src/Agent/Host/Models.cs.</summary>
    static async ValueTask<Stream> Connected(DnsEndPoint to, CancellationToken stop) {
        var found = await Dns.GetHostAddressesAsync(to.Host, stop);
        var left = new Queue<IPAddress>(found.GroupBy(a => a.AddressFamily).SelectMany(g => g.Select((a, i) => (a, i))).OrderBy(x => x.i).Select(x => x.a));
        using var over = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var tries = new List<Task<Socket>>();
        try {
            while (true) {
                if (left.TryDequeue(out var next)) tries.Add(Try(next));
                var wait = Task.Delay(left.Count > 0 ? 250 : Timeout.Infinite, over.Token);
                var done = await Task.WhenAny([.. tries, wait]);
                stop.ThrowIfCancellationRequested();
                if (done is not Task<Socket> tried) continue;
                tries.Remove(tried);
                if (tried.IsCompletedSuccessfully) return new NetworkStream(tried.Result, ownsSocket: true);
                if (tries.Count == 0 && left.Count == 0) await tried;   // throws why
            }
        } finally {
            over.Cancel();
            foreach (var late in tries) _ = late.ContinueWith(t => { if (t.IsCompletedSuccessfully) t.Result.Dispose(); else _ = t.Exception; }, TaskScheduler.Default);
        }

        async Task<Socket> Try(IPAddress a) {
            var s = new Socket(a.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try {
                await s.ConnectAsync(a, to.Port, over.Token);
                return s;
            } catch {
                s.Dispose();
                throw;
            }
        }
    }

    /// <summary>Whether a service is asked without the proxy of Windows: one close by, and those we name ourselves.
    /// As app/src/Agent/Host/Models.cs.</summary>
    static bool Direct(Uri at) => Near.Is(at) || at.Host.EndsWith("deepseek.com") || at.Host.EndsWith("aliyuncs.com");

    /// <summary>Stays on the queue it is called from. A failure is a <see cref="ModelError"/>.</summary>
    /// <param name="note">Hears of every request, those that failed or were stopped included.</param>
    /// <param name="say">Gets the text while it comes: all of it so far.</param>
    public static async Task<ModelAnswer> Ask(ModelAt model, ModelRequest request, Action<JsonObject> note, Action<string>? say, CancellationToken stop) {
        bool learned = false;
        for (int attempt = 1; ; attempt++) {
            try {
                return await Once(model, request, note, say, stop);
            } catch (ModelError e) when (e.Code is "400" or "422" && !learned) {
                if (!OwnThoughts.Learn(model.Address.Host, model.Name, e.Message)) throw;
                learned = true;
            } catch (ModelError e) when (e.Passing && attempt < Attempts) {
                await Task.Delay(Pause, stop);
            }
        }
    }

    static async Task<ModelAnswer> Once(ModelAt model, ModelRequest request, Action<JsonObject> note, Action<string>? say, CancellationToken stop) {
        stop.ThrowIfCancellationRequested();
        long at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), start = Stopwatch.GetTimestamp();
        long Ms() => (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long? first = null;
        string result = "error", error = "";
        var got = new Incoming(model);
        using var limit = new CancellationTokenSource(request.Limit);
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(stop, limit.Token);
        var silence = Patience(model, Silence);
        quiet.CancelAfter(silence);
        try {
            using var message = new HttpRequestMessage(HttpMethod.Post, model.Address) {
                Content = new StringContent(Body(model, request).ToJsonString(Hub.Json), Encoding.UTF8, "application/json"),
            };
            message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + model.Key);
            var http = Direct(model.Address) ? Straight : Proxied;
            // Not on the queue: which proxy to take is looked up before anything is awaited, and may take seconds.
            using var answer = await Task.Run(() => http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, quiet.Token), quiet.Token);
            if (answer.StatusCode != HttpStatusCode.OK) throw Refused((int)answer.StatusCode, await Refusal.Read(answer, model.Address.Host, model.Key, quiet.Token), model);
            using var lines = new StreamReader(await answer.Content.ReadAsStreamAsync(quiet.Token));
            while (await lines.ReadLineAsync(quiet.Token) is { } line) {
                quiet.CancelAfter(silence);
                if (!line.StartsWith("data:")) continue;
                if (line[5..].Trim() is var data && data == "[DONE]") break;
                int before = got.Text.Length;
                if (got.Take(data)) first ??= Ms();
                if (got.Text.Length > before) say?.Invoke(got.Text.ToString());
            }
            var whole = got.Answer();
            result = "ok";
            return whole;
        } catch (Exception) when (stop.IsCancellationRequested) {
            result = "cut";
            throw new OperationCanceledException(stop);
        } catch (OperationCanceledException) {
            throw Failed("timeout", Texts.ModelSilent);
        } catch (HttpRequestException e) {
            throw Failed(e.HttpRequestError.ToString(), Texts.ModelUnreached, passing: true);
        } catch (IOException e) {
            throw Failed(e.GetType().Name, Texts.ModelCut);
        } catch (Exception e) {
            error = e is ModelError known ? known.Code : e.GetType().Name;
            throw;
        } finally {
            // Long throughout: a number made in C# converts to its own type only.
            note(new() {
                ["at"] = at, ["conversation"] = request.Conversation, ["task"] = null, ["purpose"] = request.Purpose,
                ["host"] = model.Address.Host, ["model"] = model.Name, ["quick"] = model.Quick,
                ["input"] = got.Count("prompt_tokens"),
                ["cached"] = got.Count("prompt_cache_hit_tokens") ?? got.Count("prompt_tokens_details", "cached_tokens"),
                ["output"] = got.Count("completion_tokens"), ["reasoning"] = got.Count("completion_tokens_details", "reasoning_tokens"),
                ["images"] = Images(request.Messages), ["firstMs"] = first, ["ms"] = Ms(), ["result"] = result, ["error"] = result == "error" ? error : null,
            });
        }

        ModelError Failed(string code, string text, bool passing = false) {
            error = code;
            return new(code, text, passing);
        }
    }

    static long Images(JsonArray messages) =>
        messages.Sum(m => m!["content"] is JsonArray parts ? parts.LongCount(p => (string?)p!["type"] == "image_url") : 0);

    static ModelError Refused(int status, Refusal why, ModelAt model) => new(status.ToString(), Says(status switch {
        _ when why.Spent && status != 402 => Texts.ModelSpent,
        >= 300 and < 400 => Texts.ModelMoved,
        400 or 413 or 422 => string.Format(Texts.ModelRefused, status),
        401 => model.Address.Host.EndsWith("deepseek.com") ? Texts.ModelNotDeepSeeks : Texts.ModelBadKey,   // others offer its models too, with keys of their own
        402 => Texts.ModelNoMoney,
        403 => Texts.ModelNotAllowed,
        404 => Whole(Texts.ModelNotFound, model),
        429 => why.Few ? Texts.ModelTooFew : Texts.ModelTooMany,
        _ => string.Format(Texts.ModelError, status),
    }, why), passing: !why.Spent && !(why.Few && status == 429) && status is 429 or 500 or 502 or 503 or 504);

    static string Says(string text, Refusal why) => why.Said is null ? text : string.Format(Texts.ModelSays, text, why.Said);

    /// <summary>With a word on the address where it has no path: DeepSeek is asked that way, nearly all others are not.</summary>
    static string Whole(string text, ModelAt model) =>
        new Uri(model.Url).AbsolutePath == "/" && !model.Address.Host.EndsWith("deepseek.com") ? string.Format(Texts.ModelNoVersion, text) : text;

    static JsonObject Body(ModelAt model, ModelRequest request) {
        string host = model.Address.Host;
        bool deepSeek = OwnThoughts.DeepSeek(host, model.Name), qwen = host.EndsWith("aliyuncs.com");
        var messages = request.Messages.DeepClone().AsArray();
        OwnThoughts.Keep(messages, host, model.Name);
        var body = new JsonObject {
            ["model"] = model.Name, ["messages"] = messages, ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
        };
        if (host.EndsWith("mistral.ai")) body.Remove("stream_options");   // may refuse it, and tells the usage anyway
        if (request.Tools is { } tools)
            body["tools"] = new JsonArray([.. tools.Select(t => (JsonNode)new JsonObject { ["type"] = "function", ["function"] = t!.DeepClone() })]);
        // Every service has its own word for thinking, and others may refuse one they do not know.
        if (deepSeek) {
            body["thinking"] = new JsonObject { ["type"] = request.Think ? "enabled" : "disabled" };
            if (request.Think) body["reasoning_effort"] = "low";
        } else if (OwnThoughts.Switch(host, model.Name)) body["enable_thinking"] = request.Think;
        else if (OwnThoughts.Effort(host, model.Name, hard: false) is { } effort) body["reasoning_effort"] = effort;
        if (deepSeek || qwen) {
            body["max_tokens"] = request.MaxTokens;
            if (!request.Think && !OwnThoughts.Always(host, model.Name)) body["temperature"] = 0;
        }
        return body;
    }

    /// <summary>An answer put together from its pieces.</summary>
    sealed class Incoming(ModelAt model) {
        sealed class Piece {
            public string Id = "", Name = "";
            public JsonObject? Extra;
            public readonly StringBuilder Arguments = new();
        }

        public StringBuilder Text { get; } = new();
        readonly StringBuilder reasoning = new();
        readonly Thoughts thoughts = new();
        readonly SortedDictionary<int, Piece> calls = [];
        string? finish;
        JsonObject? usage;
        bool listed;

        /// <summary>True if there was something of the answer in it.</summary>
        public bool Take(string data) {
            bool any = false;
            try {
                var chunk = JsonNode.Parse(data)!.AsObject();
                if (chunk["error"] is not null) {
                    var why = Refusal.Of(chunk, model.Address.Host, model.Key);
                    throw new ModelError("stream", Says(why.Spent ? Texts.ModelSpent : Texts.ModelBroke, why));
                }
                usage = chunk["usage"] as JsonObject ?? usage;
                foreach (var choice in chunk["choices"] as JsonArray ?? []) {
                    finish = (string?)choice!["finish_reason"] ?? finish;
                    if (choice["delta"] is not JsonObject delta) continue;
                    string said = (string?)Thoughts.Told(delta["content"]) ?? "";
                    Text.Append(thoughts.Take(said));
                    bool thought = Thoughts.In(delta["content"]);
                    listed |= thought;
                    any |= thought | said.Length > 0 | Add(reasoning, delta["reasoning_content"]);
                    foreach (var part in delta["tool_calls"] as JsonArray ?? []) {
                        string id = (string?)part!["id"] ?? "";
                        // Some leave the index out; then an id tells that another one begins.
                        int index = (int?)part["index"] ?? (id != "" ? calls.Count : calls.Count - 1);
                        if (!calls.TryGetValue(index, out var call)) calls[index] = call = new();
                        if (call.Id == "") call.Id = id;
                        if (call.Name == "") call.Name = (string?)part["function"]?["name"] ?? "";
                        Add(call.Arguments, part["function"]?["arguments"]);
                        if (part["extra_content"] is JsonObject extra) call.Extra = extra;
                        any = true;
                    }
                }
            } catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or FormatException or NullReferenceException) {
                throw new ModelError("format", NotAnAnswer);
            }
            return any;
        }

        string NotAnAnswer => Whole(Texts.ModelNoAnswer, model);

        static bool Add(StringBuilder to, JsonNode? piece) {
            int before = to.Length;
            return to.Append((string?)piece).Length > before;
        }

        public ModelAnswer Answer() => finish switch {
            // Such as the sign-in page of a network, or a line that was cut.
            null => throw (Text.Length + reasoning.Length + calls.Count == 0 && !listed ? new ModelError("format", NotAnAnswer) : new("incomplete", Texts.ModelCut)),
            "content_filter" => throw new ModelError(finish, Texts.ModelBlocked),
            "insufficient_system_resource" => throw new ModelError(finish, Texts.ModelOverloaded),
            _ => Made(Text.Append(thoughts.Rest()).ToString()),
        };

        ModelAnswer Made(string text) {
            string said = Thoughts.After(text);
            return new(said, reasoning.ToString(),
                [.. calls.Select(c => new ToolCall(c.Value.Id != "" ? c.Value.Id : $"call_{c.Key}", c.Value.Name, c.Value.Arguments.ToString()) { Extra = c.Value.Extra })], finish != "length") {
                Input = Count("prompt_tokens"),
                Thought = listed || thoughts.Any || reasoning.Length > 0 || said.Length < text.Length || Count("completion_tokens_details", "reasoning_tokens") > 0,
            };
        }

        /// <summary>null for what the service did not tell.</summary>
        public long? Count(string name, string? part = null) =>
            (part is null ? usage?[name] : (usage?[name] as JsonObject)?[part]) is JsonValue v && v.TryGetValue(out long n) ? n : null;
    }
}
