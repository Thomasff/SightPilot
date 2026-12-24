using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent;

// Asks the C# helpers what experiments/correction/golden.py asked the Python ones, and shows where the answers differ.
// SightPilot.AgentCheck [folder of answers]
// SightPilot.AgentCheck --live PID,PID... FOLDER is the core for a live test instead, see Live.
// SightPilot.AgentCheck --twin FOLDER, --broken and --command COMMAND FOLDER are the core over a made-up desktop, see Twin.cs.

if (args is ["--live", var pids, var room]) return SightPilot.AgentCheck.Live.Run(pids, room);
if (args is ["--twin", var home]) return SightPilot.AgentCheck.Twin.Run(home);
if (args is ["--broken"]) return SightPilot.AgentCheck.Broken.Run();
if (args is ["--command", var command, var cwd]) return SightPilot.AgentCheck.OneCommand.Run(command, cwd);

static string Text(JsonNode? o) => o!.GetValue<string>();
static int Int(JsonNode? o) => o!.GetValue<int>();
static List<string> Texts(JsonNode? o) => [.. o!.AsArray().Select(Text)];
static JsonNode? Json(string? s) => s;
static JsonArray List(IEnumerable<string> all) => new([.. all.Select(Json)]);
static string? Loads(string s) {
    try {
        return PyJson.Write(PyJson.Parse(s), ascii: true);
    } catch (JsonException) {
        return null;
    }
}

var asks = new Dictionary<string, Func<JsonArray, JsonNode?>> {
    ["matcher"] = g => {
        var m = new SequenceMatcher<int>(PyText.Chars(Text(g[0])), PyText.Chars(Text(g[1])), g[2]!.GetValue<bool>());
        return new JsonArray(PyText.Repr(m.Ratio()), PyText.Repr(m.QuickRatio()),
            new JsonArray([.. m.Opcodes().Select(c => new JsonArray(c.Tag, c.A1, c.A2, c.B1, c.B2))]));
    },
    ["close"] = g => List(Difflib.CloseMatches(Text(g[0]), Texts(g[1]), Int(g[2]), g[3]!.GetValue<double>())),
    ["ndiff"] = g => List(Difflib.Ndiff(Texts(g[0]), Texts(g[1]))),
    ["dumps"] = g => {
        var v = PyJson.Parse(Text(g[0]));
        return List([PyJson.Write(v, ascii: true), PyJson.Write(v), PyJson.Write(v, ascii: true, sorted: true), PyJson.Write(v, indent: 1)]);
    },
    ["loads"] = g => Loads(Text(g[0])),
    ["text"] = g => {
        string s = Text(g[0]);
        int i = Int(g[1]), j = Int(g[2]);
        return new JsonArray(List(PyText.Lines(s)), PyText.Len(s), PyText.Strip(s), PyText.LeftStrip(s), PyText.RightStrip(s), PyText.Slice(s, i, j), PyText.Slice(s, -i - 1),
            PyText.WordsOnly(s), PyText.NoSpaces(s), List(PyText.Split(s)));
    },
    ["number"] = g => {
        double v = double.Parse(Text(g[0]), CultureInfo.InvariantCulture);
        return List([PyText.Repr(v), PyText.Fixed(v, Int(g[1])), PyText.Repr(PyText.Round(v, 6)), Math.Round(v).ToString("F0", CultureInfo.InvariantCulture).Replace("-0", "0")]);
    },
    ["view_delta"] = g => Replies.ViewDelta(Text(g[0]), Text(g[1])),
    ["reply"] = g => {
        var o = Replies.Parse(Text(g[0]));
        return new JsonArray(o is null ? null : PyJson.Write(o, ascii: true), Replies.OwnWords(Text(g[0])), Replies.ValidSlow(o));
    },
    ["steps"] = g => {
        var o = PyJson.Parse(Text(g[0]))!.AsObject();
        var steps = Replies.StepsOf(o["act"]);
        string before = steps is null ? "null" : PyJson.Write(new JsonArray([.. steps.Select(a => a.DeepClone())]), ascii: true);
        var on = List((steps ?? []).Select(Replies.Subject));
        Replies.FoldCheck(o);
        return new JsonArray(before, on, PyJson.Write(o, ascii: true));
    },
    ["alike"] = g => Replies.Alike(Text(g[0]), Text(g[1])),
    ["past"] = g => Replies.PastText(Texts(g[0])),
    ["touches"] = g => Replies.TouchSummary(Texts(g[0])),
};

string folder = args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, "golden");
int wrong = 0;
foreach (var (name, ask) in asks) {
    int all = 0, off = 0;
    var clock = Stopwatch.StartNew();
    foreach (string line in File.ReadLines(Path.Combine(folder, name + ".jsonl"))) {
        var c = PyJson.Parse(line)!;
        all++;
        string want = PyJson.Write(c["gives"], ascii: true), got;
        try {
            got = PyJson.Write(ask(c["given"]!.AsArray()), ascii: true);
        } catch (Exception e) {
            got = e.GetType().Name + ": " + e.Message;
        }
        if (got == want) continue;
        if (off++ < 2) Console.WriteLine($"{name} {all}\n  given {PyJson.Write(c["given"], ascii: true)}\n  want  {want}\n  got   {got}");
    }
    Console.WriteLine($"{(off == 0 ? "ok   " : "WRONG")} {name}: {all - off}/{all}, {clock.ElapsedMilliseconds} ms");
    wrong += off;
}
return wrong == 0 ? 0 : 1;
