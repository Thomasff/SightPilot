using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;

namespace SightPilot.AgentTests;

/// <summary>Whole sessions against what the Python core made of them, see golden_session.py: made-up replies,
/// screens and users, played the same way here.</summary>
[TestClass]
public sealed partial class SessionGoldenTest {
    [TestMethod]
    public void Sessions_go_as_in_python() => Golden.Check("session", sc => Stand.Play((JsonObject)sc!), 4,
        except: [81, 100],   // there the user had to say go on after acting while a mark or a wait was held
        drop: a => {   // each task was followed by a review
            a.AsObject().Remove("reviews");
            foreach (var x in a["log"]!.AsArray().Where(x => (string?)x!["kind"] == "review").ToList()) a["log"]!.AsArray().Remove(x);
            foreach (var x in a["did"]!.AsArray().Where(x => PyJson.Write(x).Contains("\"remember\"")).ToList()) a["did"]!.AsArray().Remove(x);
        });

    /// <summary>A model that raises. The log has the name of the type.</summary>
    sealed class Broken : Exception;

    /// <summary>The model, the desktop and the user of one scenario: Stand of golden_session.py, under the same names.</summary>
    sealed partial class Stand(JsonObject sc) {
        static readonly JsonArray StopNow = [new JsonObject { ["do"] = "stop" }];

        readonly FakeTime time = new();
        Session s = null!;
        readonly Dictionary<string, int> taken = [];
        readonly JsonArray log = [], did = [], main = [], sums = [];
        List<string> last = [];
        int v, ended, freed, stir;
        readonly Signal gate = new();
        // The desktop: the views to come (the last one stays), and what goes with the next result.
        List<(string Window, string Text)> views = Views(sc["views"]!);
        string window = "", changed = "", news = "", going = (string?)sc["going"] ?? "";
        List<string> pictures = [], box = [];
        readonly List<bool> moved = [];
        string? intruder, ident;
        bool gone, drift, urgent, busy;
        double? since;

        [GeneratedRegex(@"现在是 \d{4}-\d\d-\d\d 周. \d\d:\d\d。")]
        private static partial Regex Told();
        [GeneratedRegex(@"- 发现以后还用得上的做法[^\n]*\n")]
        private static partial Regex NoteLine();
        [GeneratedRegex(@"等了 \d+\.\d 秒")]
        private static partial Regex Waited();

        /// <summary>The time came before the record.</summary>
        [GeneratedRegex(@"(这个对话里之前的记录，(?:(?!（记录结束）).)*（记录结束）\\n)(现在是 T。\\n)")]
        private static partial Regex Recorded();

        /// <summary>Without what is time in it, and with the old words for a wait that may not be in a list: there none might.</summary>
        static string Timeless(string text) => Waited().Replace(Recorded().Replace(Told().Replace(text, "现在是 T。"), "$2$1"), "等了 T 秒").Replace("等密码、change、run、agent 的 wait", "带 until、run 或 agent 的 wait");
        static JsonNode? Timeless(JsonNode? o) => PyJson.Parse(Timeless(PyJson.Write(o)));

        static List<(string, string)> Views(JsonNode o) => o.AsArray().Select(x => ((string)x![0]!, (string)x[1]!)).ToList();
        static bool Is(JsonNode? o, string key, bool other = false) => (bool?)o?[key] ?? other;

        /// <summary>What comes of a scenario.</summary>
        public static JsonNode Play(JsonObject sc) {
            var p = new Stand(sc);
            return p.time.Run(p.Go, 5000);
        }

        async Task<JsonNode> Go() {
            var o = sc["options"]!;
            List<string> Texts(string key) => o[key]?.AsArray().Select(x => (string)x!).ToList() ?? [];
            s = new((string)sc["goal"]!, new Able(this), Model, new() {
                Hook = Hook, Listen = Is(o, "listen"), Patient = Is(o, "patient"), Voice = Is(o, "voice"), Views = (string)o["views"]!, SlowThink = (string)o["slow_think"]!,
                IdleS = (double)o["idle_s"]!, Past = Texts("past"), Opening = (string?)o["opening"] ?? "", Words = Texts("words"), Touched = Is(o, "touched") ? time.Now : null,
            }, Paces()) { Room = (int?)sc["room"] };
            s.Trunk[0]["content"] = ((string)s.Trunk[0]["content"]!).Replace("（type 已经打出的字除外，会写明打到哪里）", "").Replace("，type 已经打出的字会留着。", "。")
                .Replace("0.5 秒；打开链接、加载、上传说不准要多久，能用 until 等就不要猜秒数；", "0.5 秒，打开链接、加载、上传可能要几秒；")
                .Replace(NoteLine().Match(Session.System).Value, "").Replace("note 只由慢层写，快层不用写。", "");   // came after the port
            User();
            await s.Run();
            return new JsonObject {
                ["status"] = s.Status, ["log"] = log, ["main"] = main, ["sums"] = sums,
                ["trunk"] = new JsonArray([.. Request(s.Trunk, "").Asked.Skip(1).Select(x => x!.DeepClone())]), ["did"] = did,
                ["end"] = new JsonArray(s.Calls, s.Actions, s.Spent, s.Fails, s.NeedSlow is { } why ? Timeless(why) : null, List(s.Words), List(s.Latest), List(s.Said.Select(x => x.Text))),
            };
        }

        static JsonArray List(IEnumerable<string> texts) => new([.. texts.Select(x => (JsonNode?)x)]);

        /// <summary>The constants of core.py as the scenario has them, MAX_ACTIONS being MaxActions here. AskedS is 0: there it waited
        /// after reading, too, and for 3 s at most whatever was done.</summary>
        Pace Paces() {
            var pace = new Pace { SettleMs = 0, FirstMs = 0, SettleCapMs = 3000, PollMs = 1, QuietS = 0, AskedS = 0, StepGapS = 0.001, SlowAfterSum = false, RetryS = [0.001, 0.001], Now = () => time.Now, Sleep = time.Sleep };
            foreach (var (name, value) in sc["pace"]!.AsObject()) {
                var field = typeof(Pace).GetField(string.Concat(name.Split('_').Select(w => w[0] + w[1..].ToLowerInvariant())))!;
                field.SetValue(pace, value!.Deserialize(field.FieldType));
            }
            return pace;
        }

        JsonObject Take(string kind) {
            int n = taken.GetValueOrDefault(kind);
            taken[kind] = n + 1;
            var all = sc[kind]!.AsArray();
            return n < all.Count ? (JsonObject)all[n]! : [];
        }

        /// <summary>Something that takes a moment, but no time.</summary>
        static async Task Turns() {
            for (int i = 0; i < 3; i++) await Task.Yield();
        }

        // ---------- the user ----------

        void Hook(string kind, JsonObject entry) {
            if (kind is "trouble" or "note") return;   // came after the port
            stir++;
            if (kind == "call") v = (int)entry["v"]!;
            entry = (JsonObject)entry.DeepClone();
            entry.Remove("t");
            entry.Remove("ms");
            if (kind != "review" && (string?)entry["raw"] is { Length: > 0 } raw) entry["raw"] = PyText.Slice(raw, -20);
            log.Add(Timeless(entry));
            foreach (var on in sc["on"]!.AsArray())
                if ((int)on![0]! == log.Count - 1) Soon(on[1]);
        }

        async void Soon(JsonNode? ops) {
            for (int i = 0; i < 2; i++) await Task.Yield();
            Do(ops);
        }

        void Do(JsonNode? ops) {
            foreach (var o in ops?.AsArray() ?? [])
                if (s.Status is null) Op(o!);
        }

        void Op(JsonNode o) {
            switch ((string)o["do"]!) {
                case "say":
                    s.Say((string)o["text"]!, Is(o, "voice"));
                    break;
                case "hear":
                    s.Hear();
                    break;
                case "misheard":
                    s.Misheard();
                    break;
                case "grab":
                    s.Grab((string?)o["what"], Is(o, "elsewhere"));
                    break;
                case "compose":
                    s.Compose(Is(o, "on"));
                    break;
                case "go_on":
                    s.GoOn();
                    break;
                case "cover":
                    s.Cover(Is(o, "on"));
                    break;
                case "accept":
                    s.Accept(Is(o, "yes"));
                    break;
                case "retry":
                    s.Retry();
                    break;
                case "stop":
                    s.Stop((string?)o["status"] ?? "stopped");
                    break;
                case "gone":
                    gone = Is(o, "on");
                    break;
                case "view":
                    views = Views(o["views"]!);
                    break;
                case "post":
                    box.Add((string)o["text"]!);
                    since ??= time.Now;
                    urgent = Is(o, "urgent", true);
                    s.Nudge();
                    break;
                case "free":
                    freed++;
                    break;
            }
        }

        /// <summary>Does the next thing whenever nothing goes on any more.</summary>
        async void User() {
            for (int seen = -1, still = 0; ;) {
                await time.Sleep(0.03);
                if (stir != seen) {
                    (seen, still) = (stir, 0);
                    continue;
                }
                if (++still != 3) continue;
                stir++;
                int n = taken.GetValueOrDefault("later");
                taken["later"] = n + 1;
                var later = sc["later"]!.AsArray();
                Do(n < later.Count && later[n] is JsonArray { Count: > 0 } ops ? ops : StopNow);
            }
        }

        // ---------- the model ----------

        static bool IsText(JsonNode? o, string text) => o is JsonValue x && x.GetValueKind() == JsonValueKind.String && (string)x! == text;

        /// <summary>How many messages it shares with the last one of the main loop, and the rest.</summary>
        (List<string> Texts, JsonArray Asked) Request(IReadOnlyList<JsonObject> messages, string think) {
            var texts = messages.Select(m => Timeless(PyJson.Write(m))).ToList();
            foreach (int i in (int[])[0, messages.Count - 1])   // the long ones that never change
                if (IsText(messages[i]["role"], "system") || IsText(messages[i]["content"], Session.SummaryTail))
                    texts[i] = PyJson.Write(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes((string)messages[i]["content"]!)))[..12]);
            if (IsText(messages[^1]["content"], Session.SummaryTail)) texts[^1] = "\"85b6ab845179\"";   // of the one in Python: ours was changed after the port
            int n = 0;
            while (n < Math.Min(texts.Count, last.Count) && texts[n] == last[n]) n++;
            return (texts, new(think, n, new JsonArray([.. texts.Skip(n).Select(t => PyJson.Parse(t))])));
        }

        async Task<Reply> Model(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, CancellationToken cancel = default) {
            stir++;
            var tail = messages[^1]["content"];
            var (texts, asked) = Request(messages, think);
            if (IsText(tail, Session.SummaryTail)) return await Aside("sums", sums, asked);
            main.Add(asked);
            last = texts;
            var got = Take("calls");
            string raw = (string?)got["raw"] ?? (got.ContainsKey("raw") ? "" : SessionTests.Over);
            if (sink is not null && raw != "") {
                sink(PyText.Slice(raw, 0, 3));
                sink(PyText.Slice(raw, 3, (int?)got["shown"] ?? 3));
            }
            await Turns();   // or the session is not listening yet
            Do(got["begin"]);
            await Turns();
            int before = freed;
            while (Is(got, "hold") && freed == before && !Cut() && !cancel.IsCancellationRequested) await time.Sleep(0.001);
            await Current(cancel);
            ended++;
            gate.Set();
            gate.Clear();
            await Turns();
            await Current(cancel);
            Do(got["end"]);   // too late to abandon the call
            stir++;
            return got.Count > 0 ? Answer(got) : new(raw);
        }

        static Reply Answer(JsonObject got) => new((string?)got["raw"], (string?)got["finish"], Usage: (JsonObject?)got["usage"]?.DeepClone(), After: (int?)got["after"]);

        /// <summary>Whether the user spoke or stopped it meanwhile.</summary>
        bool Cut() => s.Version != v || s.Wake.IsSet;

        /// <summary>Goes on only if the call is not going to be abandoned.</summary>
        async Task Current(CancellationToken cancel) {
            cancel.ThrowIfCancellationRequested();
            if (Cut()) await Task.Delay(-1, cancel);
        }

        async Task<Reply> Aside(string kind, JsonArray to, JsonArray asked) {
            to.Add(asked);
            var got = Take(kind);
            int end = ended + ((int?)got["wait"] ?? 0);
            while (ended < end) await gate.Wait();
            return Is(got, "raise") ? throw new Broken() : Answer(got);
        }

        // ---------- the desktop ----------

        /// <summary>What an action or a wait did to the screen.</summary>
        void Show(JsonObject got) {
            if (got["views"] is JsonArray { Count: > 0 } more) views = Views(more);
            pictures.AddRange(got["pictures"]?.AsArray().Select(x => (string)x!) ?? []);
            moved.AddRange(got["moved"]?.AsArray().Select(x => (bool)x!) ?? []);
            (changed, intruder, drift) = ((string?)got["changed"] ?? "", (string?)got["intruder"], Is(got, "drift"));
            news += (string?)got["news"];
            going = (string?)got["going"] ?? going;
        }

        string Post() {
            string text = string.Join('\n', box);
            (box, since) = ([], null);
            return text;
        }

        /// <summary>What an executor may have, of which it has what the scenario says.</summary>
        sealed class Able(Stand p) : Executor {
            readonly HashSet<string> can = [.. p.Sc["can"]!.AsArray().Select(x => (string)x!)];

            void Note(params JsonNode?[] what) {
                p.stir++;
                p.did.Add(Timeless(new JsonArray([.. what.Select(x => x?.DeepClone())])));
            }

            public override string ActionsDoc => """{"do":"click","target":"名称"}""";
            public override IReadOnlySet<string>? BatchVerbs => can.Contains("batch") ? new HashSet<string> { "click", "type", "press", "nod" } : null;
            public override IReadOnlySet<string> LongVerbs => can.Contains("run") ? new HashSet<string> { "run" } : base.LongVerbs;
            public override IReadOnlySet<string> FreeVerbs => can.Contains("free") ? new HashSet<string> { "read", "run" } : base.FreeVerbs;

            public override async Task<string> View() {
                p.stir++;
                (p.window, string text) = p.views[0];
                if (p.views.Count > 1) p.views.RemoveAt(0);
                await Turns();
                return text;
            }

            public override async Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
                Note("act", a, words.Count);
                var got = p.Take("acts");
                p.Do(got["begin"]);
                await Turns();
                p.Show(got);
                p.Do(got["end"]);
                return new(Is(got, "ok", true), (string?)got["note"] ?? "已点击", Is(got, "terminal"));
            }

            public override async Task<string?> Mark(JsonObject m) {
                Note("mark", m);
                var got = p.Take("marks");
                p.Do(got["begin"]);
                await Turns();
                return (string?)got["missed"];
            }

            public override string Where() => can.Contains("where") ? p.window : "";

            public override Task Begin(IReadOnlyList<JsonObject> steps) {
                if (!can.Contains("lists")) return Task.CompletedTask;
                Note("begin", new JsonArray([.. steps.Select(x => x.DeepClone())]));
                return Turns();
            }

            public override void Finish() {
                if (can.Contains("lists")) Note("finish");
            }

            public override async Task<string?> Intruder() {
                if (!can.Contains("intruder")) return null;
                await Turns();
                string? why = p.intruder;
                p.intruder = null;
                return why;
            }

            public override bool HasWaits => can.Contains("waits");

            public override async Task<Waited> WaitUntil(JsonObject a, Func<bool> stopped) {
                Note("wait", a, Handled!());
                var got = p.Take("waits");
                p.Do(got["begin"]);
                foreach (var on in got["noticed"]?.AsArray() ?? []) Noticed!((bool)on!);
                await Turns();
                int freed = p.freed;
                while (Is(got, "long") && p.freed == freed && !stopped()) await p.time.Sleep(0.001);
                p.stir++;
                bool agent = a.ContainsKey("agent");
                if (stopped() && !(agent && p.since is not null)) return new(true, "没等到", "stopped");
                p.Show(got);
                string note = (string?)got["note"] ?? "变了";
                if (agent) {
                    (p.ident, p.busy) = (null, false);
                    if (p.box.Count > 0) note += "\n" + p.Post();
                }
                return new(Is(got, "ok", true), note, got.ContainsKey("end") ? (string?)got["end"] : "met");
            }

            public override async Task<bool> Drifted() {
                await Turns();
                bool drift = p.drift;
                p.drift = false;
                return drift;
            }

            public override async Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) {
                Note("run", a, words.Count);
                var got = p.Take("runs");
                p.Do(got["begin"]);
                await Turns();
                if (!await mayStart(Is(got, "words", true))) return (false, "没有开始", new() { ["void"] = true });
                int freed = p.freed;
                while (Is(got, "long") && p.freed == freed && !stopped() && leave?.Invoke() is not true) await p.time.Sleep(0.001);
                p.stir++;
                p.Show(got);
                var info = (JsonObject?)got["info"]?.DeepClone() ?? [];
                if (stopped() || leave?.Invoke() is true) info["left"] = true;
                return (Is(got, "ok", true), (string?)got["note"] ?? "退出码 0", info);
            }

            public override bool HasAgents => can.Contains("agents");

            public override async Task<(bool Ok, string Note, string? Ident)> Agent(JsonNode? a, IReadOnlyList<string> words, IReadOnlyList<string> latest) {
                Note("agent", a, words.Count, List(latest));
                var got = p.Take("agents");
                p.Do(got["begin"]);
                await Turns();
                if (!Is(got, "ok", true)) return (false, "没有送到：没有 a9", null);
                (p.ident, p.busy) = (Is(got, "then") ? "a1" : p.ident, Is(got, "busy"));
                return (true, "已派出后台工作 a1", "a1");
            }

            public override string? Awaited() => can.Contains("awaited") ? p.ident : null;
            public override bool AtWork(string ident) => can.Contains("at_work") && ident == "a1" && p.busy;
            public override double? MailSince => can.Contains("mail") ? p.since : null;
            public override bool MailUrgent => can.Contains("mail") && p.urgent;
            public override string Mail() => can.Contains("mail") ? p.Post() : "";
            public override string UnderWay() => can.Contains("going") ? p.going : "";

            public override string News() {
                if (!can.Contains("news")) return "";
                string text = p.news;
                p.news = "";
                return text;
            }

            public override async Task<IReadOnlyList<string>?> Picture() {
                if (!can.Contains("pictures")) return null;
                await Turns();
                var got = p.pictures;
                p.pictures = [];
                return got;
            }

            public override void Fold(int picture) {
                if (can.Contains("fold")) Note("fold", picture);
            }

            public override Task<bool> Motion() {
                if (!can.Contains("motion") || p.moved.Count == 0) return Task.FromResult(false);
                bool first = p.moved[0];
                p.moved.RemoveAt(0);
                return Task.FromResult(first);
            }

            public override Task<string> Changes() {
                if (!can.Contains("changes")) return Task.FromResult("");
                string text = p.changed;
                p.changed = "";
                return Task.FromResult(text);
            }

            public override Task<bool> Away() => Task.FromResult(can.Contains("away") && p.gone);

            public override void Resume() {
                if (can.Contains("resume")) Note("resume");
            }

            public override async Task<IReadOnlyList<string>> Named(IReadOnlyList<string> touches) {
                if (!can.Contains("named")) return touches;
                await Turns();
                return [.. touches.Select(t => t + "·")];
            }

            OrderedDictionary<string, string> Told(string key) => can.Contains("told") && p.Sc[key] is JsonObject all ? new(all.Select(x => KeyValuePair.Create(x.Key, (string)x.Value!))) : [];
            public override OrderedDictionary<string, string> Recalled => Told("recalled");
            public override OrderedDictionary<string, string> Guided => Told("guided");
        }

        JsonObject Sc => sc;
    }
}
