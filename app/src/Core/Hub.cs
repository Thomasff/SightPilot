using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SightPilot.Core;

/// <summary>One part of the core, answering the messages whose type starts with its prefix.</summary>
public interface IService {
    /// <summary>"memory." for a section of its own, or a whole type.</summary>
    IEnumerable<string> Handles { get; }

    /// <summary>The events a page needs when it connects.</summary>
    IEnumerable<JsonObject> Snapshot() => [];

    /// <summary>Runs on the hub's queue, one message at a time (others may run while this one awaits). The result
    /// answers a request. Throw a <see cref="UserError"/> to answer with a message the user can read.</summary>
    Task<JsonNode?> Handle(string type, JsonObject message);
}

/// <summary>A failure whose message is shown to the user as it is.</summary>
public class UserError(string message) : Exception(message);

/// <summary>Passes messages between the pages and the parts of the core. See web/src/protocol.ts.</summary>
public class Hub {
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    readonly List<IService> services = [];

    // Everything in the core runs here, one piece at a time, so its parts need no locks.
    readonly TaskFactory queue = new(new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler);

    /// <summary>An event for every page and for the shell. Raised on the hub's queue.</summary>
    public event Action<JsonObject>? Event;

    /// <summary>An unexpected failure, for a log.</summary>
    public event Action<string>? Failed;

    public void Add(IService service) => services.Add(service);

    /// <summary>Call on the hub's queue only.</summary>
    public void Emit(JsonObject message) => Event?.Invoke(message);

    /// <summary>Notes a failure that need not stop anything.</summary>
    public void Report(Exception e) => Report(e.ToString());
    public void Report(string what) => Failed?.Invoke(what);

    /// <summary>Runs something on the hub's queue.</summary>
    public Task Run(Func<Task> work) => queue.StartNew(async () => {
        try {
            await work();
        } catch (OperationCanceledException) {
        } catch (Exception e) {
            Failed?.Invoke(e.ToString());
        }
    }).Unwrap();

    /// <summary>Takes a message from a page. <paramref name="reply"/> sends to that page only, and is called on the
    /// hub's queue.</summary>
    public Task Receive(JsonObject message, Action<JsonObject> reply) => Run(async () => {
        string type = (string?)message["type"] ?? "";
        if (type == "hello") {
            foreach (var e in services.SelectMany(s => s.Snapshot()).ToList()) reply(e);
            return;
        }
        var answer = new JsonObject { ["type"] = "reply", ["req"] = message["req"]?.DeepClone() };
        try {
            answer["data"] = await Call(type, message);
        } catch (UserError e) {
            answer["error"] = e.Message;
        } catch (Exception e) when (e is not OperationCanceledException) {
            Failed?.Invoke(e.ToString());
            answer["error"] = string.Format(Texts.Internal, e.Message);
        }
        if (message.ContainsKey("req")) reply(answer);
    });

    /// <summary>Hands a message to the service it belongs to. Call on the hub's queue only.</summary>
    public Task<JsonNode?> Call(string type, JsonObject message) {
        var service = services.FirstOrDefault(s => s.Handles.Any(h =>
            h == type || h.EndsWith('.') && type.StartsWith(h, StringComparison.Ordinal)));
        // Without a shell nobody handles window requests; a page may still send them.
        if (service is null && type.StartsWith("host.")) return Task.FromResult<JsonNode?>(null);
        return service is null ? throw new UserError(string.Format(Texts.NoFeature, type)) : service.Handle(type, message);
    }
}
