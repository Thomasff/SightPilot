using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>The same made-up jobs as experiments/host/golden_crew.py plays with the Python core.</summary>
[TestClass]
public class CrewGoldenTest {
    const double StuckS = 0.1;   // nothing happened for so long: it waits while the user speaks
    static readonly bool Full = Environment.GetEnvironmentVariable("FULL") is { Length: > 0 };   // as it was recorded

    static string Brief(JsonNode? x) => Brief(PyJson.Write(x, ascii: true));

    static string Brief(string text) => Full ? text : Hash(Encoding.ASCII.GetBytes(PyJson.Write(text, ascii: true)));

    static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data))[..12];

    static string? Str(JsonNode? o) => o?.GetValue<string>();

    static List<string> All(JsonNode? o) => [.. o!.AsArray().Select(x => Str(x)!)];

    static JsonArray Row(IEnumerable<string> texts) => new([.. texts.Select(t => (JsonNode?)t)]);

    static byte[] Unpacked(JsonNode? packed) {
        using var from = new ZLibStream(new MemoryStream(Convert.FromBase64String(Str(packed)!)), CompressionMode.Decompress);
        using var all = new MemoryStream();
        from.CopyTo(all);
        return all.ToArray();
    }

    /// <summary>What the services refuse: a call without its result right after it, or a result without its call.</summary>
    static bool Fine(IReadOnlyList<JsonObject> messages) {
        List<string?> want = [];
        foreach (var m in messages) {
            if (Str(m["role"]) == "tool") {
                if (!want.Remove(Str(m["tool_call_id"]))) return false;
            } else if (want.Count > 0) {
                return false;
            } else {
                want = [.. (m["tool_calls"] as JsonArray ?? []).Select(c => Str(c!["id"]))];
            }
        }
        return want.Count == 0;
    }

    sealed class Play : IHooks, IKit, IModel {
        readonly JsonObject script;
        readonly string folder;
        readonly Queue<JsonNode?> replies, tools;
        public readonly JsonArray Log = [];
        bool full;
        public Crew Crew;

        public Play(JsonObject script, string folder) {
            (this.script, this.folder) = (script, folder);
            (replies, tools) = (new(script["replies"]!.AsArray()), new(script["tools"]!.AsArray()));
            Crew = Made();
        }

        Crew Made() => new(Path.Combine(folder, "k"), this) {
            Pace = new() { RetryS = [0, 0], GraceS = 0.2, KeepRounds = script["keep"]!.GetValue<int>(), KeepChars = script["chars"]!.GetValue<int>() },
        };

        string Plain(string text) {
            string quoted = PyJson.Write(folder, ascii: true)[1..^1];
            return Regex.Replace(text.Replace(folder, "<T>").Replace(quoted, "<T>"), "\"at\": [0-9]+", "\"at\": 0");
        }

        void Note(params ReadOnlySpan<JsonNode?> what) => Log.Add(new JsonArray([.. what]));

        public string Url => "";
        public string Name => "假模型";
        public IModel? Model() => script.ContainsKey("keyless") ? null : this;
        public int? Context() => script["context"]?.GetValue<int>();
        public IKit Toolkit(Worker worker) => this;
        public void Changed(Crew crew) => Note("changed", string.Join(' ', crew.Workers.Select(w => $"{w.Id}:{w.State}:{w.Action}")));
        public void Message(Crew crew, Message m) => Note("message", m.Worker.Id, m.Kind, m.Then, Brief(Plain(m.Text)));
        public bool Spend(Crew crew, JsonObject? usage) => full;
        public string About() => "今天是 2026-12-24 \n";
        public void Trail(Worker worker, JsonObject entry) => Note("trail", worker.Id, Brief(entry));

        public JsonArray Schemas => [new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = "read", ["parameters"] = new JsonObject { ["type"] = "object" } } }];
        public string Compacted(IReadOnlyList<string> files) => string.Concat(files.Select(p => $"正文 {p}"));
        public string UnderWay() => Str(script["under_way"])!;
        public Task LetGo() => Task.CompletedTask;

        public Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) => throw new NotSupportedException();

        public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) {
            var sent = new JsonArray([.. messages.Select(m => m.DeepClone())]);
            if (purpose == "compact")   // its text was changed after the port
                sent[^1]!["content"] = Str(sent[^1]!["content"])!.Replace("、偏好和规则", "").Replace("、还在后台运行的命令、", "、").Replace("前面这些由程序附上，不要写进总结。", "")
                    .Replace("得到什么回答。", "得到什么回答；还在后台运行的命令和编号。");
            Note("asked", purpose, messages.Count, tools!.Count, Fine(messages), Brief(sent));
            if (!replies.TryDequeue(out var step)) return Task.FromResult(new ChatReply(new() { ["role"] = "assistant", ["content"] = "完" }, "stop", 1));
            Do(step!["ops"]);
            var r = step["reply"]!;
            return Task.FromResult(new ChatReply((JsonObject?)r["message"]?.DeepClone(), Str(r["finish"]), r["ms"]!.GetValue<long>(), (JsonObject?)r["usage"]?.DeepClone(), r["broken"] is { } b ? All(b) : null));
        }

        public async Task<(bool Ok, string Text, IReadOnlyList<string> Pictures)> Call(string name, JsonObject? args, Worker worker, Func<bool, Task<bool>> mayStart, Func<bool> stopped) {
            var t = tools.TryDequeue(out var next) ? next! : new JsonObject { ["ok"] = true, ["text"] = "好了" };
            Do(t["ops"]);
            bool? may = t["may"] is { } words ? await mayStart(words.GetValue<bool>()) : null;
            Note("tool", worker.Id, name, may, stopped(), Brief(args));
            if (Str(t["error"]) is { } error)
                throw error switch { "RuntimeError" => new InvalidOperationException("x"), "FileNotFoundError" => new FileNotFoundException("x"), "ValueError" => new ToolError("x"), _ => new UnauthorizedAccessException("x") };
            return (t["ok"]!.GetValue<bool>(), Str(t["text"])!, t["pictures"] is { } p ? [.. All(p).Select(x => x.Replace("<T>", folder))] : []);
        }

        void Do(JsonNode? ops) {
            foreach (var op in ops as JsonArray ?? []) {
                string what = Str(op![0])!;
                try {
                    var got = Op(what, op.AsArray());
                    Note(what, got);
                } catch (ToolError e) {
                    Note(what, "ValueError", e.Message);
                }
            }
        }

        JsonNode? Op(string what, JsonArray a) {
            switch (what) {
                case "dispatch": return Crew.Dispatch(Str(a[1])!, All(a[2]), Str(a[3]), All(a[4]), Str(a[5])!).Id;
                case "tell": return Crew.Tell(Str(a[1])!, Str(a[2])!, All(a[3]), Str(a[4])!, Str(a[5])).State;
                case "stop": return Row(Crew.Stop(Str(a[1]), Str(a[2])!).Select(w => w.Id));
                case "take": return new JsonArray([.. Crew.Take().Select(m => new JsonArray(Brief(Plain(m.ToString())), m.Then))]);
                case "told": return Brief(Plain(Crew.Get(Str(a[1])!).Told()));
                case "roster": return Brief(Plain(Crew.Roster()));
                case "touch": Crew.Get(Str(a[1])!).Touch(Str(a[2])!); break;
                case "full": full = a[1]!.GetValue<bool>(); break;
                case "resume": Crew.Resume(Str(a[1])!); break;
                case "drop": Crew.DropThen(Str(a[1])!); break;
                case "spoke": Crew.Spoke(); break;
                case "hold": Crew.Hold(a[1]!.GetValue<bool>()); break;
                default: throw new InvalidOperationException(what);
            }
            return null;
        }

        /// <summary>Until nothing is under way, or it waits for the user to stop speaking.</summary>
        async Task Quiet() {
            (int seen, double since) = (Log.Count, Clock.Now);
            while (Crew.Workers.Exists(w => w.Job is not null) || Crew.Line.Count > 0) {
                await Task.Yield();
                if (Log.Count != seen) (seen, since) = (Log.Count, Clock.Now);
                else if (Crew.Held && Clock.Now > since + StuckS) return;
            }
        }

        public async Task<JsonArray> Run() {
            Do(script["first"]);
            foreach (var ops in script["later"]!.AsArray()) {
                await Quiet();
                if (ops is JsonArray { Count: 1 } one && one[0] is JsonValue) {
                    await Crew.Close();
                    Note("closed");
                    Crew = Made();
                    continue;
                }
                Do(ops);
            }
            Crew.Hold(false);
            await Quiet();
            Do(new JsonArray([new JsonArray("roster"), .. Crew.Workers.Select(w => new JsonArray("told", w.Id)), new JsonArray("take"), new JsonArray("roster")]));
            await Crew.Close();
            return [Log, Files()];
        }

        JsonArray Files() {
            string top = Path.Combine(folder, "k");
            var all = new JsonArray();
            foreach (string p in Directory.EnumerateFiles(top, "*.*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal)) {
                byte[] data = File.ReadAllBytes(p);
                all.Add(new JsonArray(Path.GetFileName(Path.GetDirectoryName(p)) + "/" + Path.GetFileName(p),
                    p.EndsWith(".jsonl", StringComparison.Ordinal) ? Row(Plain(Encoding.Latin1.GetString(data)).Split('\n').Select(Brief)) : Hash(data)));
            }
            return all;
        }
    }

    static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    [TestMethod] public void JobsAsInPython() => Golden.Check("crew_jobs", q => {
        using var temp = new TempFolder();
        temp.Put("p.png", Png);
        JsonNode? answer = null;
        Loop.Run(async () => answer = await new Play(q!.AsObject(), temp.Path).Run());
        return answer;
    }, 4);

    /// <summary>What is made of files Python wrote, whole or damaged, and how the first job goes on from them.</summary>
    [TestMethod] public void FilesAsInPython() => Golden.Check("crew_files", q => {
        using var temp = new TempFolder();
        foreach (var (name, data) in q!.AsObject()) temp.Put("k/agents/" + name, Unpacked(data));
        JsonNode? answer = null;
        Loop.Run(async () => {
            var script = new JsonObject {
                ["context"] = null, ["keep"] = 3, ["chars"] = 60_000, ["replies"] = new JsonArray(), ["tools"] = new JsonArray(), ["under_way"] = "", ["later"] = new JsonArray(),
            };
            var p = new Play(script, temp.Path);
            JsonNode?[] read = [.. p.Crew.Workers.Select(w => new JsonArray(w.Id, w.Title, Brief(w.Task), Row(w.Files), Row(w.Given), Row(w.Words),
                Brief(PyJson.Write(new JsonArray([.. w.Messages.Select(m => m.DeepClone())]), ascii: true)), w.Heard,
                new JsonArray([.. w.Mail.Select(t => new JsonArray(t.Text, t.Note, Row(t.Words), t.Keep))]), (long)w.Long,
                w.State, w.Then, w.Question, w.Asked, Brief(w.Result ?? ""), Row(w.Changed), Row(w.Fresh), Row(w.Skills), w.Locked, w.Tokens, w.Size.Json(), w.At))];
            long size = Directory.GetFiles(temp.At("k/agents")).Sum(f => new FileInfo(f).Length);
            script["first"] = new JsonArray([.. p.Crew.Workers.Take(1).Select(w => new JsonArray("resume", w.Id))]);
            answer = new JsonArray(p.Crew.Last, size, new JsonArray(read), await p.Run());
        });
        return answer;
    }, 4);

    /// <summary>What becomes of a small picture whose file ends after 0, 1, 2, ... bytes: its pixels, or the error.</summary>
    [TestMethod] public void PicturesCutAnywhereAreAsInPython() {
        var off = new List<string>();
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "golden", "crew_cuts.jsonl"))) {
            var row = PyJson.Parse(line)!.AsArray();
            byte[] data = Unpacked(row[1]);
            string Shown(int n) {
                try {
                    var img = ImageFile.Load(data[..n]);
                    return Hash(img.Data);
                } catch (Exception e) when (FileErrors.Any(e)) {
                    return DeskEx.TypeName(e);
                }
            }
            string whole = Shown(data.Length);
            int n = 0;
            foreach (var part in row[2]!.AsArray())
                for (int k = part![0]!.GetValue<int>(); k > 0; k--, n++) {
                    string got = Shown(n), wanted = Str(part[1])!;
                    if ((got == whole ? "whole" : got) != wanted) off.Add($"{Str(row[0])} cut to {n} of {data.Length}: wanted {wanted}, got {got}");
                }
            Assert.AreEqual(data.Length + 1, n);
        }
        Assert.AreEqual(0, off.Count, "\n" + string.Join('\n', off.Take(60)));
    }

    /// <summary>The size and the pixels shown to the main agent, or the error.</summary>
    [TestMethod] public void PicturesAreShownAsInPython() {
        var off = new List<string>();
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "golden", "crew_pictures.jsonl"))) {
            var row = PyJson.Parse(line)!.AsArray();
            string name = Str(row[0]![0])!;
            Picture img;
            try {
                img = ImageFile.Load(Unpacked(row[0]![2]));
            } catch (Exception e) {
                string told = row[2] is JsonArray ? "a picture" : Str(row[2])!;
                if (!FileErrors.Any(e)) off.Add($"{name}: wanted {told}, and nothing takes {e.GetType().Name}");
                else if (DeskEx.TypeName(e) != told) off.Add($"{name}: wanted {told}, got {DeskEx.TypeName(e)}");
                continue;
            }
            if (row[2] is not JsonArray wanted) {
                off.Add($"{name}: wanted {row[2]}, got a picture");
                continue;
            }
            var got = new byte[img.Width * img.Height * 3];
            for (int i = 0, o = 0; o < got.Length; i += 4, o += 3) (got[o], got[o + 1], got[o + 2]) = (img.Data[i + 2], img.Data[i + 1], img.Data[i]);
            if ((img.Width, img.Height) != (wanted[0]!.GetValue<int>(), wanted[1]!.GetValue<int>())) off.Add($"{name}: wanted {wanted[0]} x {wanted[1]}, got {img.Width} x {img.Height}");
            else if (Str(row[0]![1]) == "exact") {
                if (Hash(got) != Str(wanted[2])) off.Add($"{name}: other pixels");
            } else {
                byte[] pixels = Unpacked(wanted[2]);
                int most = pixels.Zip(got, (a, b) => Math.Abs(a - b)).Max();
                if (most > 24) off.Add($"{name}: pixels off by {most}");
            }
        }
        Assert.AreEqual(0, off.Count, "\n" + string.Join('\n', off));
    }

    /// <summary>The kind sent, the size and the pixels. Those of a format that loses some differ a little by who decodes it.</summary>
    [TestMethod] public void PicturesAsInPython() {
        var off = new List<string>();
        foreach (string line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "golden", "crew_pictures.jsonl"))) {
            var pair = PyJson.Parse(line)!.AsArray();
            string name = Str(pair[0]![0])!, how = Str(pair[0]![1])!;
            byte[] data = Unpacked(pair[0]![2]);
            string wanted = PyJson.Write(pair[1] is JsonArray { Count: > 2 } w ? new JsonArray([.. w.SkipLast(1).Select(x => x!.DeepClone())]) : pair[1]), got;
            PictureFile.Pixels? img = null;
            try {
                var (sent, kind) = PictureFile.Prepared(data);
                if (sent.AsSpan().SequenceEqual(data)) {
                    got = PyJson.Write(new JsonArray(kind, "as it is"));
                } else {
                    var head = PictureFile.Look(sent);
                    img = PictureFile.Read(sent, head);
                    got = PyJson.Write(new JsonArray(kind, img.Width, img.Height, img.Channels, Hash(head.Icc ?? [])));
                }
            } catch (InvalidDataException) {
                got = "null";
            } catch (DecompressionBombError e) {
                got = PyJson.Write(e.GetType().Name);
            }
            if (got != wanted) {
                off.Add($"{name}: wanted {wanted}, got {got}");
                continue;
            }
            if (img is null) continue;
            if (how == "exact") {
                if (Hash(img.Data) != Str(pair[1]!.AsArray()[^1])) off.Add($"{name}: other pixels");
                continue;
            }
            byte[] pixels = Unpacked(pair[1]!.AsArray()[^1]);
            int most = 0;
            long sum = 0;
            for (int i = 0; i < pixels.Length; i++) {
                int d = Math.Abs(pixels[i] - img.Data[i]);
                (most, sum) = (Math.Max(most, d), sum + d);
            }
            if (most > 24 || sum > pixels.Length) off.Add($"{name}: pixels off by {most} at most, {(double)sum / pixels.Length:f3} on average");
        }
        Assert.AreEqual(0, off.Count, "\n" + string.Join('\n', off));
    }
}
