// Lets the pages run in an ordinary browser during development: connects them to the stand-in core, or the real one, over a WebSocket.
// Vite serves the pages themselves and passes /ws on to here. Not part of the product.
// Usage: SightPilot.Serve [--home <folder>] [--port 5178] [--releases <address to ask for a newer version>] [--core <program> <script>] [--language <zh-CN or en>] [--voice <folder> [--model <model>]] [--installs]
//   --core       the real core run by this, instead of the stand-in; for tests
//   --language   to be taken for that of Windows; for tests
//   --installs   as if it was installed: tells here which installer it would start
//   --voice      with the real core: where the model that understands speech is kept
//   --model      another one than the real one, as a VoiceModel.Model in JSON
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using SightPilot.Core;

string? Option(string name) => Array.IndexOf(args, name) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;

string root = Files.FindAbove(AppContext.BaseDirectory, Path.Combine("app", "Directory.Build.props")) ?? throw new DirectoryNotFoundException("repository");
string home = Path.GetFullPath(Option("--home") ?? Path.Combine(root, ".lab", "frontend", "home"));
string port = Option("--port") ?? "5178";
// Tests and trying things out leave GitHub alone unless asked: nothing listens there, so a check just fails.
string[]? core = Array.IndexOf(args, "--core") is >= 0 and var c && c + 2 < args.Length ? args[(c + 1)..(c + 3)] : null;
Language.Usual = Option("--language") ?? Language.Usual;
var app = new App(home, Path.Combine(root, "app"), core, Option("--releases") ?? "http://localhost:1/", guard: true, voice: Option("--voice"),
    install: args.Contains("--installs") ? setup => Console.WriteLine("install " + setup) : null,
    other: Option("--model") is { } model ? JsonSerializer.Deserialize<VoiceModel.Model>(model) : null);
app.Hub.Failed += Console.Error.WriteLine;

var listener = new HttpListener();
listener.Prefixes.Add($"http://localhost:{port}/");
listener.Start();
Console.WriteLine($"ws://localhost:{port}/ws  home {home}");
while (true) {
    var context = await listener.GetContextAsync();
    _ = Task.Run(async () => {
        try {
            if (context.Request.IsWebSocketRequest) await Talk(context);
            else context.Response.Close();
        } catch (Exception e) when (e is WebSocketException or HttpListenerException) {
            // The browser went away.
        }
    });
}

async Task Talk(HttpListenerContext context) {
    // Any site can reach localhost from a browser; only our own pages may talk to the core.
    if (!Uri.TryCreate(context.Request.Headers["Origin"], UriKind.Absolute, out var origin) || origin.Host != "localhost") {
        context.Response.StatusCode = 403;
        context.Response.Close();
        return;
    }
    using var socket = (await context.AcceptWebSocketAsync(null)).WebSocket;
    var outbox = Channel.CreateUnbounded<string>();
    void Send(JsonObject m) => outbox.Writer.TryWrite(m.ToJsonString(Hub.Json));
    app.Hub.Event += Send;
    var sending = Task.Run(async () => {
        await foreach (string text in outbox.Reader.ReadAllAsync())
            await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default);
    });
    try {
        var buffer = new byte[64 * 1024];
        while (true) {
            using var message = new MemoryStream();
            WebSocketReceiveResult part;
            do {
                part = await socket.ReceiveAsync(buffer, default);
                message.Write(buffer, 0, part.Count);
            } while (!part.EndOfMessage);
            if (part.MessageType == WebSocketMessageType.Close) return;
            var m = JsonNode.Parse(message.ToArray())!.AsObject();
            // Stands in for the shell's folder dialog.
            if ((string?)m["type"] == "host.pick-folder")
                Send(new() { ["type"] = "reply", ["req"] = m["req"]!.DeepClone(), ["data"] = @"E:\演示\季度报表" });
            else
                _ = app.Hub.Receive(m, Send);
        }
    } finally {
        app.Hub.Event -= Send;
        outbox.Writer.Complete();
        try { await sending; } catch (WebSocketException) { }
    }
}
