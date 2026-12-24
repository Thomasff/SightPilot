#pragma warning disable CS9113, CS9124   // an outline so far; goes once it is written
using System.Text.Json.Nodes;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Host;

/// <summary>Makes a Model from the settings, null without a key. note hears of every request.</summary>
public delegate IModel? Connect(JsonObject setup, Action<JsonObject> note);

/// <summary>A question to a model whose answer is a word or two.</summary>
public delegate Task<string?> AskShort(IReadOnlyList<JsonObject> messages);

/// <summary>What takes the user's doings as messages and tells what happens as messages: host.Host. All on the loop.
/// Jobs and Mic use what is public here.</summary>
/// <param name="send">Gives a message to the interface. It must not be changed afterwards. From any thread.</param>
/// <param name="mic">null: the real one.</param>
public sealed partial class Host(Action<JsonObject> send, IDesktop desktop, Connect connect, Func<Host, Mic>? mic = null) {
    public Loop Loop { get; } = Loop.Here;
    public JsonObject Setup { get; } = [];
    public List<JsonObject> Items { get; private set; } = [];
    /// <summary>The id of the open one.</summary>
    public string? Conversation { get; private set; }
    /// <summary>The running task, once it is set up.</summary>
    public Session? Session { get; private set; }
    public TaskExecutor? Ex { get; private set; }
    public JsonObject Status { get; private set; } = new() { ["phase"] = "idle" };
    public Runs Commands => throw new NotImplementedException();
    public Parser Parser => throw new NotImplementedException();
    public Jobs Jobs => throw new NotImplementedException();
    public Mic Mic => throw new NotImplementedException();
    /// <summary>The user is in the input box, or left a draft; and there is something in it.</summary>
    public bool Typing { get; set; }
    public bool Words { get; set; }
    /// <summary>Under which the main agent's changes to files are kept: the task.</summary>
    public string? Changed { get; set; }

    public void Send(JsonObject m) => send(m);
    public IModel? Connect(JsonObject setup, Action<JsonObject> note) => connect(setup, note);
    public void Handle(JsonObject m) => throw new NotImplementedException();
    public Task Close() => throw new NotImplementedException();

    public bool Busy() => throw new NotImplementedException();
    public bool AtWork() => throw new NotImplementedException();
    public bool Reviewing() => throw new NotImplementedException();
    public void Say(string text, bool voice = false) => throw new NotImplementedException();
    /// <summary>Whether words are to do what the button for stopping does.</summary>
    public bool Stops(string text) => throw new NotImplementedException();
    public void Stop() => throw new NotImplementedException();
    public void Proceed() => throw new NotImplementedException();
    public void Unpause() => throw new NotImplementedException();
    public void Hold() => throw new NotImplementedException();
    public void Quiet() => throw new NotImplementedException();
    public void Listening() => throw new NotImplementedException();
    public void Understood() => throw new NotImplementedException();
    /// <summary>What to do about words that are just what stands on a button; null for all others.</summary>
    public Action? Chosen(string text, double? since) => throw new NotImplementedException();
    /// <summary>What is asked of the user: which, and what they can say to it.</summary>
    public (object? Which, IReadOnlyDictionary<string, Answer> Answers) Buttons() => throw new NotImplementedException();
    /// <summary>Something else may be asked now.</summary>
    public void Asks() => throw new NotImplementedException();
    /// <summary>host.wonder. job: the conversation and id of the job that asks, not bound to a task.</summary>
    public void Wonder(Signal? over, JsonObject card, TaskCompletionSource<Answer> answer, (string Conversation, string Id)? job = null) => throw new NotImplementedException();
    /// <summary>Takes back the questions of jobs that ended.</summary>
    public void Withdraw(Func<(string Conversation, string Id), bool> which) => throw new NotImplementedException();
    /// <summary>host.asker: null without such a model. which: "quick" or "model"</summary>
    public AskShort? Asker(string which, string purpose, double seconds, Action<JsonObject> note) => throw new NotImplementedException();
    public void Note(JsonObject record, Signal? over) => throw new NotImplementedException();
    /// <summary>Keeps a task from being forgotten; its error is told.</summary>
    public void Later(Task todo) => throw new NotImplementedException();
    public void Start(string text, bool voice = false, Left? left = null, string? opening = null, IReadOnlyList<string>? words = null, bool? accepted = null) => throw new NotImplementedException();
    /// <summary>What the window in front is called, and its program.</summary>
    public (string Title, string App) Front() => throw new NotImplementedException();
    public void Item(JsonObject item) => throw new NotImplementedException();
    /// <summary>An entry in a conversation, open or not.</summary>
    public void Put(string? conversation, JsonObject item) => throw new NotImplementedException();
    public void Refiled(string? conversation, JsonArray files) => throw new NotImplementedException();
    /// <summary>Changes the status; null takes a part away.</summary>
    public void Patch(params (string Key, JsonNode? Value)[] change) => throw new NotImplementedException();
    public void Toast(string what, string title, string text) => throw new NotImplementedException();
    public string NextId(string kind) => throw new NotImplementedException();
    public static long Now() => Clock.Ms;

    /// <summary>host.card and host.command_card, as sent.</summary>
    public static JsonObject CardOf(Card card) => throw new NotImplementedException();
    public static Card CommandCard(string command, string cwd, string why = "") => throw new NotImplementedException();
    /// <summary>REVIEW_S: which model reviews a command, in this order, and how long it may take.</summary>
    internal OrderedDictionary<string, double> ReviewS = new() { ["quick"] = 3, ["model"] = 5 };
}

/// <summary>What the model said and what came of it, in history\[conversation]\trace.jsonl: host.Trace.</summary>
public sealed class Trace(JsonObject setup, string? conversation, string task) {
    public string? File => throw new NotImplementedException();
    public void Write(JsonObject entry) => throw new NotImplementedException();
}
