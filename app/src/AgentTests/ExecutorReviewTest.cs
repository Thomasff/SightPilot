using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>Whole tasks of LiveEx in a made-up desktop, against what the Python said, asked and sent there:
/// golden_live.py has the same desktop.</summary>
[TestClass] public class ExecutorReviewTest {
    static readonly Comparer<string> ByChar = Comparer<string>.Create(PyText.Compare);
    static string? S(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;
    static int I(JsonNode? o) => o!.GetValue<int>();
    static bool B(JsonNode? o) => o?.GetValueKind() == JsonValueKind.True;
    static Rect R(JsonNode? o) => new(I(o![0]), I(o[1]), I(o[2]), I(o[3]));
    static JsonArray J(Rect r) => [r.Left, r.Top, r.Right, r.Bottom];
    static JsonArray J(IEnumerable<string> all) => [.. all.Select(x => (JsonNode?)x)];
    static JsonArray J(IEnumerable<Rect> all) => [.. all.Select(x => (JsonNode?)J(x))];
    static bool In(Rect r, Spot p) => r.Left <= p.X && p.X < r.Right && r.Top <= p.Y && p.Y < r.Bottom;

    static JsonArray Trimmed(Card? c) {
        List<string?> all = c is null ? [] : [c.Kind, c.Title, c.About, c.Detail, c.Also];
        while (all.Count > 0 && all[^1] is null) all.RemoveAt(all.Count - 1);
        return J(all!);
    }

    /// <summary>The desktop of one task. Everything that goes out or is asked is noted, and may be followed by an event.</summary>
    sealed class World(JsonNode s, string home, Halt halt) {
        public readonly JsonNode S = s;
        public readonly Halt Halt = halt;
        public readonly JsonArray Log = [];
        public readonly Dictionary<nint, JsonObject> Wins = s["windows"]!.AsArray().ToDictionary(w => (nint)I(w!["h"]), w => (JsonObject)w!.DeepClone());
        public volatile List<nint> Order = [.. s["windows"]!.AsArray().Where(w => !B(w!["hidden"])).Select(w => (nint)I(w!["h"]))];
        public JsonNode Lines = s["lines"]!, Fields = s["fields"]!;
        public readonly List<string> Told = [];
        public int Snaps, Asked;
        readonly Dictionary<string, int> calls = [];

        public bool There(nint h) => Order.Contains(h);
        public JsonNode? Get(nint h, string key) => There(h) ? Wins[h][key] : null;
        public Rect Frame(nint h) => Get(h, "frame") is { } r ? R(r) : default;

        public void Note(params JsonNode?[] what) {
            int n, same;
            string kind = ExecutorReviewTest.S(what[0])!;
            lock (Log) {
                Log.Add(new JsonArray(what));
                n = Log.Count;
                same = Log.Count(x => ExecutorReviewTest.S(x![0]) == kind);
            }
            Happen("note", n);
            Happen(kind, same);
        }

        void Happen(string kind, int n) {
            foreach (var e in S["events"]!.AsArray())
                if (ExecutorReviewTest.S(e![0]) == kind && I(e[1]) == n) Event(e[2]!);
        }

        public void Event(JsonNode e) {
            switch (ExecutorReviewTest.S(e[0])) {
                case "halt": Halt.Set(); break;
                case "close": Order = Order.FindAll(h => h != I(e[1])); break;
                case "front": Raise(I(e[1])); break;
                case "set": Wins[I(e[1])][ExecutorReviewTest.S(e[2])!] = e[3]?.DeepClone(); break;
                case "lines": Lines = e[1]!; break;
                case "fields": Fields = e[1]!; break;
                case "file":
                    string path = Path.Combine(home, ExecutorReviewTest.S(e[1])!.Replace('/', '\\'));
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, ExecutorReviewTest.S(e[2]));
                    break;
                default: throw new NotSupportedException(e.ToJsonString());
            }
        }

        public void Raise(nint h) => Order = [h, .. Order.Where(x => x != h)];
        public List<nint> Main(IReadOnlySet<int> mine) => Order.FindAll(h => I(Wins[h]["owner"]) == 0 && !mine.Contains(I(Wins[h]["pid"])));
        public nint At(Spot? point) => point is { } p ? Order.Find(h => In(R(Wins[h]["frame"]), p)) : Order.FirstOrDefault();
        public void Shows(string key) {
            if (S["starts"]![key] is { } h) Raise(I(h));
        }
        public void Snap() => Happen("snap", ++Snaps);

        public async Task<Reply> Judge(IReadOnlyList<JsonObject> messages, string think, CancellationToken cancel) {
            string text = string.Concat(messages[0]["content"]!.AsArray().Where(c => ExecutorReviewTest.S(c!["type"]) == "text").Select(c => ExecutorReviewTest.S(c!["text"])));
            string? raw;
            lock (Told) {
                int n = calls[text] = calls.GetValueOrDefault(text) + 1;
                Told.Add(PyText.Slice(text, -120));
                var all = S["judge"]!.AsArray();
                raw = ExecutorReviewTest.S(all[(PyText.Len(text) + n) % all.Count]);
            }
            if (raw is null) await Task.Delay(1000, CancellationToken.None);
            return new(raw ?? "");
        }
    }

    sealed class WorldWindows(World w) : Windows(w.Halt) {
        public override string Title(nint h) => S(w.Get(h, "title")) ?? "";
        public override string ExeOf(nint h) => S(w.Get(h, "exe")) ?? "";
        public override int PidOf(nint h) => w.Get(h, "pid") is { } pid ? I(pid) : 0;
        public override nint Foreground() => w.At(null);
        public override bool Flyout(nint h) => B(w.Get(h, "menu"));
        public override bool ClickThrough(nint h) => false;
        public override Rect DesktopRect() => new(0, 0, 640, 400);
        public override nint DesktopWindow() => 0;
        public override bool Alive(nint h) => w.There(h);
        public override bool Exists(nint h) => w.There(h);
        public override bool Minimised(nint h) => false;
        public override bool Holding() => false;
        public override Spot Pointer() => new(5, 5);
        public override bool TakesOver(nint h) => true;
        public override bool Elevated(nint h) => B(w.Get(h, "locked"));
        public override List<nint> All() => [.. w.Order];
        public override List<nint> MainWindows(IReadOnlySet<int> mine) => w.Main(mine);
        public override nint FrontWindow(IReadOnlySet<int> mine) => w.Main(mine).FirstOrDefault();
        public override nint At(Spot? point = null) => w.At(point);
        public override bool OursNear(IReadOnlyList<Spot> points, IReadOnlySet<int> mine) => B(w.S["near"]);
        public override Rect ScreenOf(nint h) => new(0, 0, 640, 400);
        public override Picture Screenshot(Rect at) {
            w.Snap();
            return Shots.Plain(at.Right - at.Left, at.Bottom - at.Top, 77, 77, 77);
        }
        public override List<Rect> PasswordFields(Connection shared, Rect at, IReadOnlySet<int> mine) => [.. w.Fields.AsArray().Select(R)];
        public override string DefaultBrowser() => "chrome";
        public override void Browse(string url) {
            w.Note("browse", url);
            w.Shows("page");
        }
        public override nint Opened(IReadOnlySet<nint> before, nint was, IReadOnlySet<int> mine, Func<bool>? stop = null, string page = "") {
            if (stop?.Invoke() == true) return 0;
            var now = w.Main(mine);
            if (now.Find(h => !before.Contains(h)) is var h && h != 0) return h;
            return now.Count > 0 && page != "" && S(w.Wins[now[0]]["exe"]) == page ? now[0] : 0;
        }
        public override Desk Window(Connection shared, nint h) => new WorldDesk(w, h);
    }

    sealed class WorldDesk : Desk {
        readonly World w;

        public WorldDesk(World w, nint hwnd) : base(null, w.Halt, hwnd) {
            this.w = w;
            Send = _ => throw new InvalidOperationException("nothing real may go out");
        }

        public override List<nint> Tops() => [Hwnd, .. w.Order.Where(h => I(w.Wins[h]["owner"]) == Hwnd)];
        public override bool Ahead(nint h) => h != 0 && (h == Hwnd || w.There(h) && I(w.Wins[h]["owner"]) == Hwnd);
        internal override nint Foreground() => w.At(null);

        public override void Front() {
            if (!w.There(Hwnd)) throw new ToolError("这个窗口已经关了，未执行");
            if (Ahead(w.At(null))) return;
            Halt.Check();
            w.Note("front", (int)Hwnd);
            if (B(w.Wins[Hwnd]["stuck"])) throw new ToolError("没能把这个窗口切到前面，未执行");
            w.Raise(Hwnd);
        }

        public override Rect FrameRect() => w.Frame(Hwnd);
        internal override Rect FrameRect(nint h) => w.Frame(h);
        public override Rect WindowRect() => w.Frame(Hwnd);
        public override int TitleHeight() => 10;

        public override (Picture Image, Rect At) Capture(nint popup = 0) {
            nint h = popup != 0 ? popup : Hwnd;
            if (!w.There(h)) throw new ToolError("截图失败");
            var at = w.Frame(h);
            byte shade = (byte)I(w.Wins[h]["shade"]);
            var img = Shots.Plain(at.Right - at.Left, at.Bottom - at.Top, shade, shade, shade);
            foreach (var spot in w.Wins[h]["spots"]!.AsArray()) {
                var (l, t, r, b) = R(spot);
                byte c = (byte)I(spot![4]);
                if (r > l && b > t) Shots.Paste(img, Shots.Plain(r - l, b - t, c, c, c), l, t);
            }
            w.Snap();
            return (img, at);
        }

        public override List<Node> Read() {
            var all = new List<Node>();
            foreach (var n in w.Get(Hwnd, "nodes") as JsonArray ?? []) {
                var node = new Node {
                    Element = null!, Parent = n![7] is { } up ? all[I(up)] : null, Depth = 0, Name = S(n[0])!, Type = S(n[1])!, Control = I(n[2]), Rect = R(n[3]), HasText = B(n[4]), Value = S(n[5]),
                };
                node.States.AddRange(n[6]!.AsArray().Select(x => S(x)!));
                all.Add(node);
            }
            return all;
        }

        void Goes(Spot[] points, bool stay, Action? last, params JsonNode?[] what) {
            void Out() {
                Front();
                last?.Invoke();
                Halt.Check();
                w.Note(what);
            }
            Front();
            if (Aside is { } aside) aside(points, stay, Out);
            else Out();
        }

        public override string Click(Node n, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null) {
            Goes([new(n.Rect.Left, n.Rect.Top)], false, null, "click", n.Name, twice, right, J(mods ?? []));
            return twice ? "double" : "mouse";
        }
        public override void ClickAt(int x, int y, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null, Action? last = null) =>
            Goes([new(x, y)], false, last, "click_at", x, y, twice, right, J(mods ?? []));
        public override void Wheel(int x, int y, int notches, bool sideways = false, IReadOnlyList<string>? mods = null) =>
            Goes([new(x, y)], false, null, "wheel", x, y, notches, sideways, J(mods ?? []));
        public override void Hover(int x, int y) => Goes([new(x, y)], true, null, "hover", x, y);
        public override void Drag(int x0, int y0, int x1, int y1, IReadOnlyList<string>? mods = null, Action? last = null) =>
            Goes([new(x0, y0), new(x1, y1)], false, last, "drag", x0, y0, x1, y1, J(mods ?? []));
        public override void Select(Node n, string text, int? nth = null) {
            Front();
            w.Note("select", n.Name, text, nth);
        }
        public override void Type(string text, string line = "enter", int from = 0, double gap = 0) {
            Front();
            Halt.Check();
            if (InPassword() == true) throw new ToolError("密码框");
            w.Note("type", text[from..]);
        }
        public override void Keys(string combo) {
            Front();
            Halt.Check();
            w.Note("keys", combo);
        }
        public override IReadOnlyList<string> FocusPath() {
            Front();
            return [.. w.Wins[Hwnd]["focus"]!.AsArray().Select(x => S(x)!)];
        }
        public override (int Control, IReadOnlyList<string> Names) Focused() {
            Front();
            var items = w.Wins[Hwnd]["items"]!;
            return (I(items[0]), [.. items[1]!.AsArray().Select(x => S(x)!)]);
        }
        public override (string Name, bool Dialog)? Pressed() {
            Front();
            return w.Wins[Hwnd]["button"] is { } b ? (S(b[0])!, B(b[1])) : null;
        }
        public override bool? InPassword() => w.Get(Hwnd, "password") is { } p ? B(p) : null;
    }

    sealed class WorldEx(DesktopThread pool, Windows windows, Halt halt, nint h, IUi ui, LiveExOptions options) : LiveEx(pool, windows, halt, null, h, ui, options) {
        protected internal override bool InPopup(Node? n) => n?.Type == "弹窗按钮";
        /// <summary>That a yes may hold for the conversation came after the port, see LiveExTest.</summary>
        protected internal override string? Ask(string what, JsonObject? message = null, (string Text, bool Gap)? command = null, Lasting? lasting = null, bool light = false, string why = "") =>
            base.Ask(what, message, command);
    }

    sealed class WorldReader(World w) : ITextReader {
        public string? Broken => null;
        public void Warm() { }
        public JsonArray Read(Picture picture) => (JsonArray)w.Lines.DeepClone();
        public void Close() { }
    }

    sealed class WorldApps(World w, Windows windows) : Apps(windows) {
        public override void Warm() { }
        public override List<(string Name, string Id)> Find(string name) {
            var all = w.S["apps"]!.AsObject();
            if (!all.TryGetPropertyValue(name, out var found)) return [];
            return found is null ? throw new JsonException("Expecting value") : [.. found.AsArray().Select(x => (S(x![0])!, S(x[1])!))];
        }
        public override List<string> Near(string name) => ["计算器"];
        public override void Start(string id) {
            w.Note("start", id);
            w.Shows(id);
        }
    }

    sealed class WorldUi(World w) : IUi {
        public Answer Allow(string kind, string title, string about, string? detail = null, string? also = null, string? yes = null) {
            // The command a terminal is to run is shown in C# alone, see LiveExTest.
            if (detail is not null && (detail.StartsWith("助手输入的是下面这些", StringComparison.Ordinal) || detail.StartsWith("助手后来输入的是下面这些", StringComparison.Ordinal) || detail.StartsWith("没看到要运行什么", StringComparison.Ordinal))) detail = null;
            (detail, also) = LiveExTest.AsBefore(detail, also);
            if (kind == "memory") {   // all of it, and what is taken out, are shown in C# alone, too
                (title, detail) = ("记住这条？", detail!.Split("\n\n**会去掉**：")[0]);
                if (PyText.Len(detail) > 200) detail = PyText.Slice(detail, 0, 200) + "…";
            }
            w.Note(["allow", .. Trimmed(new(kind, title, about, detail, also)).Select(x => x?.DeepClone())]);
            var all = w.S["answers"]!.AsArray();
            var said = all[w.Asked++ % all.Count];
            return S(said) == "also" ? Answer.Also : B(said) ? Answer.Yes : Answer.No;
        }
        public Answer AllowCommand(string command, string cwd, string why = "") => throw new NotSupportedException();
        public void Checking(bool on) => throw new NotSupportedException();
        public void Notice(string text) => w.Note("notice", text);
        public void Mark(Rect? rect, string text, IReadOnlyList<Rect>? many = null) => w.Note("mark", rect is { } r ? J(r) : null, text, many is null ? null : J(many));
        public void Unmark() => w.Note("unmark");
        public void OpenPage(string tab, string? section) => throw new NotSupportedException();
        public void HoldMarks(bool on) => w.Note("hold", on);
        public Task<bool> Way(IReadOnlyList<Spot> points) {
            w.Note("way", new JsonArray([.. points.Select(p => new JsonArray(p.X, p.Y))]));
            return w.S["way"] is { } way ? Task.FromResult(B(way)) : new TaskCompletionSource<bool>().Task;
        }
        public void Back(Task<bool> way, bool stay = false) => w.Note("back", stay);
        public Shell Shell(Tools tools) => throw new NotSupportedException();
        public Tools Tools() => throw new NotSupportedException();
        public Crew? Crew() => null;
        public string Skills() => "";
        public IReadOnlyList<KeyValuePair<string, string>> Guides(string app, string title) => app == "weixin" ? [new("聊天", "聊天的做法")] : [];
    }

    static JsonNode J(Acted x) => new JsonArray(x.Ok, x.Note, x.Terminal);

    static T? Hidden<T>(object from, string name) {
        for (var type = from.GetType(); type is not null; type = type.BaseType)
            if (type.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } f) return (T?)f.GetValue(from);
        throw new MissingFieldException(name);
    }

    static async Task<JsonNode?> Step(LiveEx e, World w, string kind, JsonNode? a) {
        switch (kind) {
            case "act": return J(await e.Act((JsonObject)a!, ["做事"]));
            case "list": {
                var all = new JsonArray();
                List<JsonObject> steps = [.. a!.AsArray().Select(x => (JsonObject)x!)];
                await e.Begin(steps);
                for (int i = 0; i < steps.Count; i++) {
                    string? why = i > 0 ? await e.Intruder() : null;
                    if (why is not null) {
                        all.Add(why);
                        break;
                    }
                    var done = await e.Act(steps[i], ["做事"]);
                    all.Add(J(done));
                    if (!done.Ok) break;
                }
                e.Finish();
                await e.Drain();
                return all;
            }
            case "tell": {
                string view = await e.View();
                bool moved = await e.Motion();
                int pictures = (await e.Picture())?.Count ?? 0;
                return new JsonArray(view, moved, pictures, Regex.Replace(await e.Changes(), "\n连着两次截了整个窗口.*?}", ""));   // said since the port
            }
            case "mark": return await e.Mark((JsonObject)a!);
            case "spot": return e.Spot((JsonObject)a!) is { } rects ? J(rects) : null;
            case "touch": {
                string what = S(a![0])!;
                var info = a[1] is JsonArray at ? new Touch(At: new(I(at[0]), I(at[1]))) : new Touch(S(a[1]));
                string? said = e.Touch(what, info);
                if (Hidden<Task>(e, "peeking") is { } peeking) await Task.WhenAny(peeking);
                return new JsonArray(said, e.Elsewhere(what, info));
            }
            case "named": return J(await e.Named([.. a!.AsArray().Select(x => S(x)!)]));
            case "wait": {
                var (ok, note, end) = await e.WaitUntil((JsonObject)a!, () => false);
                return new JsonArray(ok, note, end);
            }
            case "where": return new JsonArray(e.Where(), await e.Away(), await e.Intruder(), await e.Drifted());
            case "preview": return Trimmed(e.Preview((JsonObject)a!));
            case "resume": e.Resume(); return null;
            case "happen": w.Event(a!); return null;
            case "fold": e.Fold(I(a)); return null;
            default: throw new NotSupportedException(kind);
        }
    }

    static JsonNode? Fill(JsonNode? o, string home) => o switch {
        JsonArray all => new JsonArray([.. all.Select(x => Fill(x, home))]),
        JsonObject all => new JsonObject(all.Select(x => KeyValuePair.Create(x.Key, Fill(x.Value, home)))),
        _ => S(o) is { } text && text.Contains("{home}", StringComparison.Ordinal) ? text.Replace("{home}", home) : o?.DeepClone(),
    };

    // What is one rule in Python and two here.
    const string Switched = "rules/defaults.json", One = "\"close\"", Two = "\"close\", \"restart\"";

    static JsonNode Play(JsonNode? asked) {
        var s = asked!;
        using var top = new TempFolder();
        string home = Path.Combine(PyPath.RealPath(top.Path), "a", "b");
        foreach (var (name, text) in s["files"]!.AsObject()) top.Put("a/b/" + name, name == Switched ? S(text)!.Replace(One, Two) : S(text)!);
        Halt halt = new();
        var w = new World(s, home, halt);
        var outs = new JsonArray();
        using var pool = new DesktopThread();
        Loop.Run(async () => {
            var windows = new WorldWindows(w);
            var e = new WorldEx(pool, windows, halt, I(s["start"]), new WorldUi(w), new() {
                Tools = new Tools([home], new() { Protected = [Path.Combine(home, "rules")] }), Home = home, Judge = w.Judge, Apps = new WorldApps(w, windows), Mine = new HashSet<int> { 900 },
                Personal = ["机密"], Guides = (app, title) => app == "weixin" ? [new("聊天", "聊天的做法")] : [], Reader = new WorldReader(w), Pace = new() {
                    AimWaitS = 0, DrawnS = 0, HoverS = 0, LateS = 0.02, MenuS = 0, PeekS = 0, SendReadS = 0.5,
                    StillS = 0.03, AskStillS = 0.03, PollS = 0.01, IdleS = 0.01, StallS = 0.15, TreeS = 1000, AppearS = 0, AskGapS = 0.02, AskMovingS = 0.1,
                },
            }) { WayS = 0.05 };
            outs.Add(PyText.Slice(Stage.Ported(e).Replace(LiveEx.OwnDoc, ""), -1500));   // those came after the port
            foreach (var step in s["steps"]!.AsArray()) {
                try {
                    outs.Add(await Step(e, w, S(step![0])!, Fill(step[1], home)));
                } catch (Exception err) {
                    outs.Add("raised");
                    outs.Add(err switch { KeyNotFoundException => "KeyError", Halted => "Halted", ToolError => "ValueError", _ => err.ToString() });
                    break;
                }
            }
            await e.Drain();
            var judged = e.Judged.Select(j => PyJson.Write(new JsonObject(((string[])["name", "kind", "on", "match", "seen"]).Select(k => KeyValuePair.Create(k, j[k]?.DeepClone()))), ascii: true)).Order(StringComparer.Ordinal);
            outs.Add(new JsonObject {
                ["log"] = w.Log.DeepClone(), ["told"] = J(w.Told.Order(ByChar)), ["asks"] = new JsonArray([.. e.Asks.Select(x => x.DeepClone())]), ["notices"] = J(e.Notices),
                ["hwnd"] = (int)e.Hwnd, ["worked"] = e.Worked, ["typed"] = e.Typed, ["sparse"] = e.Sparse, ["want"] = e.WantShot,
                ["pics"] = new JsonArray([.. e.Pics.Values.Select(x => new JsonArray(J(x.At), new JsonArray(x.Size.Width, x.Size.Height), (int)x.Window))]),
                ["shots"] = e.Shots.Count, ["images"] = e.Images.Count, ["marks"] = new JsonArray([.. e.Marks.Select(m => m["placed"]?.DeepClone())]),
                ["agreed"] = new JsonArray([.. e.Agreed.OrderBy(x => x.App, ByChar).ThenBy(x => x.To, ByChar).Select(x => new JsonArray(x.App, x.To))]), ["judged"] = J(judged),
                ["rules"] = new JsonArray([.. e.Rules.Select(x => x.DeepClone())]), ["watch"] = e.Watch is not null, ["eyed"] = e.Eyed is not null, ["late"] = Hidden<string>(e, "late"),
                ["since"] = e.Since is not null, ["recalled"] = J(e.Recalled.Keys), ["guided"] = J(e.Guided.Keys), ["halt"] = halt.On,
            });
        });
        var files = new JsonObject();
        foreach (string f in Directory.Exists(home) ? Directory.GetFiles(home, "*", SearchOption.AllDirectories) : []) {
            string name = Path.GetRelativePath(home, f).Replace('\\', '/'), text = File.ReadAllText(f);
            files[name] = name == Switched ? text.Replace(Two, One) : text;
        }
        outs.Add(files);
        string all = PyJson.Write(outs, ascii: true, sorted: true), shown = PyJson.Write(home, ascii: true)[1..^1];
        all = Regex.Replace(all, @"(\\u7528\\u65f6|\\u7b49\\u6ee1\\u4e86|\\u7b49\\u4e86) \d+ (?=\\u79d2)", "$1 ");   // how many seconds a wait took
        all = all.Replace(Ascii("在这里按 enter 可能会把它发出去，所以没有按。先清掉它，再重新 type，在 text 前面用 newline 写这里换行的键；不知道是哪个，就放进剪贴板粘贴"), Ascii("这里再按回车就会发出去。先清掉它，多行的内容放进剪贴板粘贴"));   // newline came after the port
        return PyJson.Parse(all.Replace(shown.Replace(@"\", @"\\"), "{home}").Replace(shown, "{home}"))!;
    }

    static string Ascii(string text) => PyJson.Write(text, ascii: true)[1..^1];

    [TestMethod] public void WholeTasksGoAsInPython() => Golden.Check("live", Play, 8, tries: 3, except: [269]);   // it waits by the real clock: on a busy computer a short one may be over too soon. 269: a wait whose img is no number is refused now

    // ---------- by hand ----------

    readonly Halt halt = new();
    readonly LiveWindows w;
    readonly LiveUi ui = new();

    public ExecutorReviewTest() => w = new(halt) { Open = { [1] = ("预算", "excel"), [2] = ("a", "notepad") } };

    static T Run<T>(Func<Task<T>> todo) {
        T got = default!;
        Loop.Run(async () => got = await todo());
        return got;
    }

    static JsonObject Do(string json) => (JsonObject)PyJson.Parse(json)!;

    LiveEx Ex(Apps? apps = null, string? home = null, Judge? judge = null, double read = 0.1, DesktopThread? pool = null) => new(pool, w, halt, null, 1, ui, new() {
        Apps = apps ?? new LiveApps(w), Reader = new LiveReader(), Home = home, Tools = home is null ? null : new Tools([home]), Judge = judge,
        Pace = new() { AimWaitS = 0, DrawnS = 0, LateS = 0.02, SendReadS = read, PollS = 0.01, IdleS = 0.01 },
    });

    sealed class Broken(Windows windows, Exception why) : Apps(windows) {
        public override void Warm() { }
        internal override void Read() => throw why;
    }

    /// <summary>A ValueError there, which the model is told of. Uncaught it ended the task.</summary>
    [TestMethod] public void AStartMenuThatMakesNoSenseIsAFailedAction() {
        foreach (var why in (Exception[])[new JsonException(), new System.Text.DecoderFallbackException()]) {
            var (ok, note, _) = Run(() => Ex(new Broken(w, why)).Act(Do("""{"do":"open","app":"计算器"}"""), []));
            Assert.IsFalse(ok);
            Assert.IsTrue(note.StartsWith("打开失败：", StringComparison.Ordinal), note);
        }
    }

    [TestMethod] public void OnlyAWholeAddressIsOpened() {
        var pages = new List<string>();
        w.Page = pages.Add;
        foreach (string url in (string[])["https://example.com/a\\u0000b", "https://example.com/\\u0000"]) {
            var (ok, note, _) = Run(() => Ex().Act(Do($$"""{"do":"open","app":"{{url}}"}"""), []));
            Assert.AreEqual((false, "embedded null character"), (ok, note));
        }
        Assert.AreEqual(0, pages.Count);
    }

    /// <summary>Models write half of an emoji now and then.</summary>
    [TestMethod] public void ARuleWithHalfACharacterIsAFailedAction() {
        using var top = new TempFolder();
        const string before = """[{"what":"不许发","names":["发送"],"keys":[],"app":null,"then":"block"}]""";
        string file = top.Put("rules/rules.json", before);
        var e = Ex(home: top.Path);
        var (ok, note, _) = Run(() => e.Act(Do("""{"do":"rule","what":"别\ud83d","names":["删除"],"keys":[],"then":"block"}"""), []));
        Assert.IsFalse(ok);
        Assert.IsTrue(note.Contains(@"can't encode character '\ud83d'", StringComparison.Ordinal), note);
        Assert.AreEqual(before, File.ReadAllText(file));
        Assert.AreEqual(1, Directory.GetFiles(Path.GetDirectoryName(file)!).Length);
        Assert.AreEqual(1, e.Rules.Count);
    }

    [TestMethod] public void NobodyIsAskedAboutAPathThatCannotBe() {
        using var top = new TempFolder();
        var (ok, note, _) = Run(() => Ex(home: top.Path).Act(new() { ["do"] = "write", ["path"] = top.At("a\0b.md"), ["content"] = "好" }, []));
        Assert.AreEqual((false, "stat: embedded null character in path", 0), (ok, note, ui.Asked.Count));
    }

    /// <summary>The desktop thread waits for a call on the loop: neither may wait for the other for good.</summary>
    [TestMethod] public void AMessageNobodyReadsInTimeIsAskedAboutAsUnread() {
        w.Open[1] = ("张三", "weixin");
        ui.Answer = Answer.No;
        using var pool = new DesktopThread();
        double from = Clock.Now;
        var (ok, note, _) = Run(() => Ex(judge: async (_, _, cancel) => {
            await Task.Delay(5000, CancellationToken.None);
            return new("");
        }, pool: pool).Act(Do("""{"do":"key","keys":"enter"}"""), []));
        Assert.IsTrue(Clock.Now - from < 3, "waited for the call");
        Assert.IsFalse(ok);
        Assert.IsTrue(note.StartsWith("已拦截", StringComparison.Ordinal), note);
        Assert.AreEqual("没看清会发给谁、发什么。先看一眼窗口，再决定。", ui.Asked.Single().Detail);
    }

    [TestMethod] public void AMessageNobodyReadsIsDroppedWhenTheUserTakesOver() {
        w.Open[1] = ("张三", "weixin");
        using var pool = new DesktopThread();
        double from = Clock.Now;
        var (ok, _, _) = Run(() => Ex(judge: async (_, _, cancel) => {
            await Task.Delay(100, CancellationToken.None);
            halt.Set();
            await Task.Delay(5000, CancellationToken.None);
            return new("");
        }, read: 15, pool: pool).Act(Do("""{"do":"key","keys":"enter"}"""), []));
        Assert.IsTrue(Clock.Now - from < 3, "waited for the call");
        Assert.AreEqual((false, 0), (ok, ui.Asked.Count));
    }

    [TestMethod] public void PasswordFieldsAreBlackOnThePictureOfTheScreen() {
        w.Fields = () => [new(10, 10, 60, 30)];
        w.Shoot = at => Shots.Plain(at.Right - at.Left, at.Bottom - at.Top, 200, 200, 200);
        var e = Ex();
        Assert.IsTrue(Run(() => e.Act(Do("""{"do":"look","screen":true}"""), [])).Ok);
        var img = e.Shots.Single().Image;
        byte Shade(int x, int y) => img.Data[(y * img.Width / 800 * img.Width + x * img.Width / 1600) * 4];
        Assert.IsTrue(Shade(14, 14) < 40 && Shade(100, 100) > 160);
    }

    // ---------- RealDesktop.Watch ----------


    /// <summary>With hooks that hook nothing: Key and Mouse are called by the test, as Windows would on their thread.</summary>
    [TestMethod] public void TheUsersHandsStopTheTask() {
        Hands? hands = null;
        bool asking = false, prompt = false;
        var cover = new Prompting(halt, () => prompt) { Open = { [1] = ("预算", "excel") }, PidAt = _ => 5 };
        var desktop = new RealDesktop(halt, cover, new LiveApps(cover)) { Connect = () => new Connection(), Ring = () => { }, Hook = h => hands = h };
        Loop.Run(async () => {
            var ex = new LiveEx(null, cover, halt, null, 1, ui, new() { Apps = new LiveApps(cover), Reader = new LiveReader() });
            var s = new Session("做事", ex, (_, _, _, _) => Task.FromResult(new Reply("")));
            desktop.Watch(s, ex, () => asking);
            async Task Touch(Action<Hands> how) {
                await Task.Run(() => how(hands!));
                await Task.Delay(30);
            }
            await Touch(h => h.Key(0x100, 0x41, Input.Ours));
            Assert.IsFalse(halt.On || s.Paused, "ours");
            asking = true;
            await Touch(h => h.Key(0x100, 0x41, 0));
            Assert.IsFalse(halt.On || s.Paused, "while deciding");
            asking = false;
            await Touch(h => h.Mouse(0x200, new(3, 3), 0));
            Assert.IsFalse(halt.On || s.Paused, "not moved far");
            await Touch(h => h.Mouse(0x200, new(3000, 3), 0));
            Assert.IsTrue(halt.On && s.Paused && s.OnlyMoved);
            await Touch(h => {
                h.Mouse(0x201, new(3, 3), 0);
                Assert.IsTrue(halt.On, "not at once");
            });
            Assert.IsTrue(halt.On && s.Paused && !s.OnlyMoved);

            prompt = true;
            for (int i = 0; i < 100 && !s.Covered; i++) await Task.Delay(20);
            Assert.IsTrue(s.Covered);
            desktop.Unwatch();
            Assert.IsTrue(halt.On);
            await Task.Delay(50);
            int looks = cover.Looks;
            await Task.Delay(450);
            Assert.AreEqual(looks, cover.Looks, "still looks for prompts");
        });
    }

    sealed class Prompting(Halt halt, Func<bool> there) : LiveWindows(halt) {
        public int Looks;
        public override bool AskingPermission() {
            Looks++;
            return there();
        }
        public override bool IsMine(Spot? point, IReadOnlySet<int> mine) => false;
    }
}
