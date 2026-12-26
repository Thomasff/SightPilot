using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentCheck;

/// <summary>The core for twin.py of the Python core, which runs it beside the Python one: SightPilot.AgentCheck --twin FOLDER.
/// All of it is real but for the desktop (World, the same as there), the recycle bin and the program that listens, which
/// SIGHTPILOT_EARS names.</summary>
static class Twin {
    static readonly UTF8Encoding utf8 = new(false);

    public static int Run(string folder) {
        var world = new World(folder);
        // As Core.Run, but that the recycle bin has to be replaced before the first message.
        Stream input = Console.OpenStandardInput(), output = Console.OpenStandardOutput();
        Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        Console.SetOut(Console.Error);
        int code = 0;
        try {
            Loop.Run(() => Core.Serve(input, output, send => {
                world.Loop = Loop.Here;
                new Thread(world.Listen) { IsBackground = true }.Start();
                var host = new SightPilot.Agent.Host.Host(send, new TwinDesktop(world), Connector());
                host.Jobs.Recycle = world.Recycle;
                return host;
            }));
        } catch (Exception e) {
            Console.Error.WriteLine(e);
            code = 1;
        }
        Environment.Exit(code);
        return code;
    }

    /// <summary>The real one, but that the services that get more in a request, by their name, are the one on this computer too.</summary>
    static Connect Connector() {
        var real = Model.Connector();
        var here = Model.Client(120, 55, inner => new Here { InnerHandler = inner });
        return (setup, note) => {
            if (setup["model"] is not JsonObject m || !Replies.Truthy(m["key"]) || !Named(new Uri(m["url"]!.GetValue<string>()).Host)) return real(setup, note);
            return new Model(here, m["url"]!.GetValue<string>(), m["key"]!.GetValue<string>(), m["name"]!.GetValue<string>(), note);
        };
    }

    static bool Named(string host) => host.EndsWith(".deepseek.com", StringComparison.Ordinal) || host.EndsWith(".aliyuncs.com", StringComparison.Ordinal);

    sealed class Here : DelegatingHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) {
            if (Named(request.RequestUri!.Host)) {
                request.Headers.Host = request.RequestUri.Authority;
                request.RequestUri = new UriBuilder(request.RequestUri) { Host = "127.0.0.1" }.Uri;
            }
            return base.SendAsync(request, cancel);
        }
    }
}

/// <summary>World of twin.py: see there. What is changed here is to be changed there.</summary>
sealed class World {
    public readonly Lock Gate = new();
    public readonly Halt Halt = new();
    readonly string folder;
    readonly JsonObject s;
    readonly Dictionary<nint, JsonObject> wins = [];
    readonly Dictionary<JsonNode, int> counts = [];
    readonly StreamWriter log;
    int done, nap;

    public List<nint> Order;
    public JsonArray Lines, Fields;
    public bool Near;
    public double Input;
    public Loop? Loop;
    public Session? Session;
    public Action<string, Touch>? Touched;

    public World(string folder) {
        this.folder = folder;
        s = PyJson.Parse(File.ReadAllText(Path.Combine(folder, "world.json")))!.AsObject();
        foreach (var w in s["windows"]!.AsArray()) wins[Int(w!["h"])] = w.AsObject();
        Order = [.. wins.Where(w => !True(w.Value["hidden"])).Select(w => w.Key)];
        (Lines, Fields, Near) = (s["lines"]?.AsArray() ?? [], s["fields"]?.AsArray() ?? [], True(s["near"]));
        log = new(Path.Combine(folder, "desk.log"), true, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
    }

    public static int Int(JsonNode? o) => o!.GetValue<int>();
    public static bool True(JsonNode? o) => o?.GetValueKind() == JsonValueKind.True;
    public static string? Str(JsonNode? o) => o?.GetValueKind() == JsonValueKind.String ? o.GetValue<string>() : null;
    public static Rect Box(JsonNode? o) => new(Int(o![0]), Int(o[1]), Int(o[2]), Int(o[3]));

    public JsonArray Apps => s["apps"]?.AsArray() ?? [];
    public bool There(nint h) => Order.Contains(h);
    public JsonNode? Get(nint h, string key) => There(h) ? wins[h][key] : null;
    public JsonObject Win(nint h) => wins[h];
    public nint Owner(nint h) => wins[h]["owner"] is { } o ? Int(o) : 0;

    public void Note(params JsonNode?[] what) {
        lock (Gate) {
            done++;
            string verb = Str(what[0])!;
            nint h = Order.Count > 0 ? Order[0] : 0;
            foreach (var n in Get(h, "nodes")?.AsArray() ?? [])
                if (Str(n!["name"]) == "状态") n["value"] = $"{done} {verb}";
                else if (Str(n["name"]) == "正文" && verb == "type") n["value"] = (Str(n["value"]) ?? "") + Str(what[1]);
            if (verb is "click_at" or "drag" && h != 0) {
                var f = Box(wins[h]["frame"]);
                if (wins[h]["spots"] is not JsonArray spots) wins[h]["spots"] = spots = [];
                int x = Int(what[1]) - f.Left, y = Int(what[2]) - f.Top;
                spots.Add(new JsonArray(x - 15, y - 10, x + 15, y + 10, 40 * (done % 6)));
            }
            log.WriteLine(PyJson.Write(new JsonArray(what)));
            foreach (var rule in s["on"]?.AsArray() ?? []) {
                var at = rule!["at"]!.AsArray();
                if (at.Count > what.Length || at.Where((x, i) => PyJson.Write(x) != PyJson.Write(what[i])).Any()) continue;
                int n = counts[rule] = counts.GetValueOrDefault(rule) + 1;
                if (rule["nth"] is { } nth && Int(nth) != n) continue;
                foreach (var e in rule["do"]!.AsArray()) Event(e!.AsArray());
            }
        }
        Thread.Sleep(nap);
        nap = 0;
    }

    void Event(JsonArray e) {
        lock (Gate) {
            switch (Str(e[0])) {
                case "halt": Halt.Set(); break;
                case "sleep": nap = Int(e[1]); break;
                case "close": Order = [.. Order.Where(h => h != Int(e[1]))]; break;
                case "front" or "show": Up(Int(e[1])); break;
                case "set": wins[Int(e[1])][Str(e[2])!] = e[3]?.DeepClone(); break;
                case "node":
                    foreach (var n in wins[Int(e[1])]["nodes"]!.AsArray())
                        if (Str(n!["name"]) == Str(e[2])) n[Str(e[3])!] = e[4]?.DeepClone();
                    break;
                case "world":
                    if (Str(e[1]) == "lines") Lines = e[2]!.DeepClone().AsArray();
                    else if (Str(e[1]) == "fields") Fields = e[2]!.DeepClone().AsArray();
                    else if (Str(e[1]) == "near") Near = True(e[2]);
                    else if (Str(e[1]) == "input") Input = e[2]!.GetValue<double>();
                    break;
                case "file": File.WriteAllText(Str(e[1])!, Str(e[2])); break;
                case "touch":
                    Halt.Set();
                    string kind = Str(e[1])!;
                    var info = e[2] is JsonArray p ? new Touch(At: new(Int(p[0]), Int(p[1]))) : new Touch(Key: Str(e[2]));
                    Loop!.Soon(() => Touched?.Invoke(kind, info));
                    break;
                case "cover":
                    bool on = True(e[1]);
                    Loop!.Soon(() => Session?.Cover(on));
                    break;
                case "esc": Loop!.Soon(() => Session?.Stop()); break;
            }
        }
    }

    public void Listen() {
        int done = 0;
        string file = Path.Combine(folder, "desk.in"), answered = Path.Combine(folder, "desk.ack");
        while (true) {
            Thread.Sleep(10);
            byte[] data;
            try {
                using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                data = new byte[f.Length];
                f.ReadExactly(data);
            } catch (IOException) {
                continue;
            }
            int end = Array.LastIndexOf(data, (byte)'\n') + 1;
            if (end <= done) continue;
            foreach (string line in Encoding.UTF8.GetString(data[done..end]).Split('\n', StringSplitOptions.RemoveEmptyEntries)) {
                Event(PyJson.Parse(line)!.AsArray());
                File.AppendAllText(answered, ".");
            }
            done = end;
        }
    }

    public void Up(nint h) => Order = [h, .. Order.Where(x => x != h)];

    public List<nint> Main(IReadOnlySet<int> mine) {
        lock (Gate) return [.. Order.Where(h => Owner(h) == 0 && !mine.Contains(Int(wins[h]["pid"])))];
    }

    public nint At(Spot? point) {
        lock (Gate) return point is not { } p ? Order.FirstOrDefault() : Order.Find(h => Box(wins[h]["frame"]) is var r && r.Left <= p.X && p.X < r.Right && r.Top <= p.Y && p.Y < r.Bottom);
    }

    public void Shows(string key) {
        if (s["starts"]?[key] is not { } h) return;
        lock (Gate) Up(Int(h));
    }

    public Picture Drawn(nint h) {
        var w = wins[h];
        var f = Box(w["frame"]);
        byte shade = (byte)Int(w["shade"]);
        var img = Shots.Plain(f.Right - f.Left, f.Bottom - f.Top, shade, shade, shade);
        foreach (var spot in w["spots"]?.AsArray() ?? []) {
            var r = Box(spot);
            byte c = (byte)Int(spot![4]);
            Shots.Paste(img, Shots.Plain(r.Right - r.Left, r.Bottom - r.Top, c, c, c), r.Left, r.Top);
        }
        return img;
    }

    public void Recycle(string path) {
        Note("recycle", path);
        File.Delete(path);
    }
}

/// <summary>The real one over the made-up windows. Only the hooks for the user's own hands are not set: what they do comes from the test.</summary>
sealed class TwinDesktop : IDesktop {
    readonly World world;
    readonly RealDesktop real;

    public TwinDesktop(World world) {
        this.world = world;
        var windows = new TwinWindows(world);
        var apps = new TwinApps(world, windows);
        apps.Warm();
        real = new(world.Halt, windows, apps) { Connect = () => new Connection(), Ring = () => world.Note("chime") };
    }

    public string App(nint h) => real.App(h);

    public async Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model) {
        var ex = (LiveEx)await real.Open(ui, target, setup, model);
        ex.Reader = new TwinReader(world);
        return ex;
    }

    public void Watch(Session session, TaskExecutor ex, Func<bool> asking) {
        var live = (LiveEx)ex;
        world.Session = session;
        world.Touched = (kind, info) => {
            if (asking()) {
                Free();
                return;
            }
            session.Grab(live.Touch(kind, info), live.Elsewhere(kind, info));
            if (!session.Paused) Free();
        };
    }

    public void Unwatch() {
        (world.Session, world.Touched) = (null, null);
        real.Unwatch();
    }

    public void Halt() => real.Halt();
    public void Free() => real.Free();
    public void Chime() => real.Chime();
    public double? Touched() => real.Touched();
}

sealed class TwinWindows(World w) : Windows(w.Halt) {
    static readonly Rect all = new(0, 0, 1280, 800);

    public override string Title(nint h) => World.Str(w.Get(h, "title")) ?? "";
    public override string ExeOf(nint h) => World.Str(w.Get(h, "exe")) ?? "";
    public override int PidOf(nint h) => w.Get(h, "pid") is { } pid ? World.Int(pid) : 0;
    public override List<nint> All() => [.. w.Order];
    public override nint Foreground() => w.At(null);
    public override bool Flyout(nint h) => World.True(w.Get(h, "menu"));
    public override bool ClickThrough(nint h) => false;
    public override Rect DesktopRect() => all;
    public override bool Alive(nint h) => w.There(h);
    public override bool Exists(nint h) => w.There(h);
    public override bool Minimised(nint h) => false;
    public override bool Holding() => false;
    public override Spot Pointer() => new(5, 5);
    public override bool TakesOver(nint h) => true;
    public override bool Elevated(nint h) => World.True(w.Get(h, "locked"));
    public override List<nint> MainWindows(IReadOnlySet<int> mine) => w.Main(mine);
    public override nint FrontWindow(IReadOnlySet<int> mine) => w.Main(mine).FirstOrDefault();
    public override nint MainOf(nint h) => w.Owner(h) is var owner and not 0 ? owner : h;
    public override nint At(Spot? point = null) => w.At(point);
    public override bool OursNear(IReadOnlyList<Spot> points, IReadOnlySet<int> mine) => w.Near;
    public override double LastInput() => w.Input != 0 ? Clock.Now - w.Input : 0;
    public override Rect ScreenOf(nint h) => all;
    public override List<Rect> PasswordFields(Connection shared, Rect at, IReadOnlySet<int> mine) => [.. w.Fields.Select(World.Box)];
    public override string DefaultBrowser() => "chrome";
    public override Desk Window(Connection shared, nint h) => new TwinDesk(w, h);

    public override void Browse(string url) {
        w.Note("browse", url);
        w.Shows("page");
    }

    public override Picture Screenshot(Rect at) {
        var img = Shots.Plain(at.Right - at.Left, at.Bottom - at.Top, 77, 77, 77);
        lock (w.Gate)
            foreach (nint h in Enumerable.Reverse(w.Order)) {
                var f = World.Box(w.Win(h)["frame"]);
                Shots.Paste(img, w.Drawn(h), f.Left - at.Left, f.Top - at.Top);
            }
        return img;
    }
}

sealed class TwinDesk(World w, nint h) : Desk(null, w.Halt, h) {
    public override List<nint> Tops() {
        lock (w.Gate) return [Hwnd, .. w.Order.Where(x => w.Owner(x) == Hwnd)];
    }

    public override bool Ahead(nint x) => x != 0 && (x == Hwnd || w.There(x) && w.Owner(x) == Hwnd);
    internal override nint Foreground() => w.At(null);

    public override void Front() {
        if (!w.There(Hwnd)) throw new ToolError("这个窗口已经关了，未执行");
        if (Ahead(w.At(null))) return;
        Halt.Check();
        w.Note("front", (int)Hwnd);
        if (World.True(w.Win(Hwnd)["stuck"])) throw new ToolError("没能把这个窗口切到前面，未执行");
        w.Up(Hwnd);
    }

    public override Rect FrameRect() => FrameRect(Hwnd);
    internal override Rect FrameRect(nint x) => w.Get(x, "frame") is { } f ? World.Box(f) : default;
    public override Rect WindowRect() => FrameRect();
    public override int TitleHeight() => 10;

    public override (Picture Image, Rect At) Capture(nint popup = 0) {
        nint x = popup != 0 ? popup : Hwnd;
        lock (w.Gate) return w.There(x) ? (w.Drawn(x), FrameRect(x)) : throw new ToolError("截图失败");
    }

    public override List<Node> Read() {
        lock (w.Gate) {
            var all = new List<Node>();
            foreach (var n in w.Get(Hwnd, "nodes")?.AsArray() ?? []) {
                var parent = n!["parent"] is { } p ? all[World.Int(p)] : null;
                var node = new Node {
                    Element = null!, Parent = parent, Depth = parent is null ? 0 : parent.Depth + 1, Name = World.Str(n["name"])!, Type = World.Str(n["type"])!,
                    Control = World.Int(n["control"]), Rect = World.Box(n["rect"]), HasText = World.True(n["texty"]), Secret = World.True(n["secret"]), Value = World.Str(n["value"]),
                };
                if (n["doc"] is { } doc) node.Doc = (World.Str(doc[0])!, doc[1] is { } from ? World.Int(from) : null, doc[2] is { } to ? World.Int(to) : null);
                node.States.AddRange((n["states"]?.AsArray() ?? []).Select(x => World.Str(x)!));
                all.Add(node);
            }
            return all;
        }
    }

    void Goes(Spot[] points, bool stay, Action? last, params JsonNode?[] what) {
        Front();
        void Body() {
            Front();
            last?.Invoke();
            Halt.Check();
            w.Note(what);
        }
        if (Aside is { } aside) aside(points, stay, Body);
        else Body();
    }

    static JsonArray Mods(IReadOnlyList<string>? mods) => new([.. (mods ?? []).Select(m => (JsonNode?)m)]);

    public override string Click(Node n, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null) {
        Goes([new((n.Rect.Left + n.Rect.Right) / 2, (n.Rect.Top + n.Rect.Bottom) / 2)], false, null, "click", n.Name, twice, right, Mods(mods));
        return twice ? "double" : "mouse";
    }

    public override void ClickAt(int x, int y, bool twice = false, bool right = false, IReadOnlyList<string>? mods = null, Action? last = null) =>
        Goes([new(x, y)], false, last, "click_at", x, y, twice, right, Mods(mods));
    public override void Wheel(int x, int y, int notches, bool sideways = false, IReadOnlyList<string>? mods = null) =>
        Goes([new(x, y)], false, null, "wheel", x, y, notches, sideways, Mods(mods));
    public override void Hover(int x, int y) => Goes([new(x, y)], true, null, "hover", x, y);
    public override void Drag(int x0, int y0, int x1, int y1, IReadOnlyList<string>? mods = null, Action? last = null) =>
        Goes([new(x0, y0), new(x1, y1)], false, last, "drag", x0, y0, x1, y1, Mods(mods));

    public override void Select(Node n, string text, int? nth = null) {
        Front();
        w.Note("select", n.Name, text, nth);
    }

    public override void Type(string text, string line = "enter", int from = 0, double gap = 0) {
        Front();
        Halt.Check();
        if (InPassword() is true) throw new ToolError("密码框");
        w.Note("type", text[from..]);
    }

    public override void Keys(string combo) {
        Front();
        Halt.Check();
        w.Note("keys", combo);
    }

    IReadOnlyList<string> Focus => [.. (w.Win(Hwnd)["focus"]?.AsArray() ?? []).Select(x => World.Str(x)!)];

    public override IReadOnlyList<string> FocusPath() {
        Front();
        return Focus;
    }

    public override (int Control, IReadOnlyList<string> Names) Focused() {
        Front();
        return (w.Win(Hwnd)["control"] is { } c ? World.Int(c) : 50004, [.. Focus.Take(1)]);
    }

    public override (string Name, bool Dialog)? Pressed() {
        Front();
        return w.Win(Hwnd)["button"] is { } b ? (World.Str(b[0])!, World.True(b[1])) : null;
    }

    public override bool? InPassword() => w.Get(Hwnd, "password") is { } p ? World.True(p) : null;
}

sealed class TwinReader(World w) : ITextReader {
    public string? Broken => null;
    public void Warm() { }
    public JsonArray Read(Picture picture) {
        lock (w.Gate) return w.Lines.DeepClone().AsArray();
    }
    public void Close() { }
}

sealed class TwinApps(World w, Windows windows) : Apps(windows) {
    internal override void Read() => All = [.. w.Apps.Select(x => (World.Str(x![0])!, World.Str(x[1])!))];
    public override void Start(string id) {
        w.Note("start", id);
        w.Shows(id);
    }
}

/// <summary>For real-core.test.mjs, as broken-core.py of the Python core: the program itself with a stand-in desktop and a scripted model. The first
/// task clicks A and then takes the whole process down in the middle of the next click; one that goes on says so.
///   SightPilot.AgentCheck --broken</summary>
static class Broken {
    public static int Run() {
        Environment.SetEnvironmentVariable("SIGHTPILOT_EARS", """["cmd.exe","/c","pause>nul"]""");   // never the real microphone
        return Core.Run(() => new SmallDesktop(_ => new Ex()), (_, _) => new BrokenModel());
    }

    sealed class Ex : TaskExecutor {
        readonly List<string> clicks = [];

        public override string ActionsDoc => "";
        public override nint Hwnd => 7;
        public override string Name(nint h) => "预算.xlsx - Excel";
        public override string App(nint h) => "excel";
        public override Task<string> View() => Task.FromResult($"界面 {string.Join(",", clicks)}");

        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) {
            string target = World.Str(a["target"])!;
            if (target == "崩") Process.GetCurrentProcess().Kill();
            clicks.Add(target);
            return Task.FromResult(new Acted(true, "已点击"));
        }

        public override Task<string?> Mark(JsonObject m) {
            m = m.DeepClone().AsObject();
            m["placed"] = "text";
            Marks.Add(m);
            return Task.FromResult<string?>(null);
        }
    }

    sealed class BrokenModel : IModel {
        public string Url => "x";
        public string Name => "x";

        public async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            await Task.Delay(300, cancel);
            string told = string.Concat(messages.Skip(1).Select(m => PyJson.Write(m)));
            var (act, mark, plan) = told.Contains("【接着做】", StringComparison.Ordinal) ? ("null", """{"text":"从断的地方接着做完了"}""", "[]")
                : ($$"""{"do":"click","target":"{{(told.Contains("已点击", StringComparison.Ordinal) ? "崩" : "A")}}"}""", "null", """["第一步","第二步"]""");
            return new($$"""{"intent":"目标","done_when":"完成","plan":{{plan}},"act":{{act}},"mark":{{mark}}}""");
        }

        public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) =>
            throw new NotSupportedException();
    }
}

/// <summary>For HostProcessTest, as CORE of ShellGoneTest in test_jobs.py: the program itself with a model that has one command run in
/// the background and then says that all is done.
///   SightPilot.AgentCheck --command COMMAND FOLDER</summary>
static class OneCommand {
    public static int Run(string command, string cwd) {
        Environment.SetEnvironmentVariable("SIGHTPILOT_EARS", """["cmd.exe","/c","pause>nul"]""");   // never the real microphone
        var model = new CommandModel(command, cwd);
        return Core.Run(() => new SmallDesktop(ui => new Ex(ui)), (_, _) => model);
    }

    sealed class Ex : TaskExecutor {
        static readonly HashSet<string> Long = ["run"], Free = ["wait"];
        readonly CommandRunner commands;
        readonly Tools tools;

        public Ex(IUi ui) {
            tools = ui.Tools();
            commands = new("", CommandRunner.MainChars, tools, ui.Shell(tools), ui, [], RulesTold);
        }

        public override string ActionsDoc => "";
        public override nint Hwnd => 7;
        public override string Name(nint h) => "预算.xlsx - Excel";
        public override string App(nint h) => "excel";
        public override Task<string> View() => Task.FromResult("界面");
        public override Task<Acted> Act(JsonObject a, IReadOnlyList<string> words) => throw new NotSupportedException();
        public override Task<string?> Mark(JsonObject m) => throw new NotSupportedException();
        public override Tools? Tools => tools;
        public override IReadOnlySet<string> LongVerbs => Long;
        public override IReadOnlySet<string> FreeVerbs => Free;
        public override Task<(bool Ok, string Note, JsonObject Info)> Run(JsonObject a, IReadOnlyList<string> words, Func<bool, Task<bool>> mayStart, Func<bool> stopped, Func<bool>? leave = null) =>
            commands.Run(a, words, mayStart, stopped, leave);
        public override string News() => commands.News();
        public override string UnderWay() => commands.UnderWay();
    }

    sealed class CommandModel(string command, string cwd) : IModel {
        bool begun;

        public string Url => "x";
        public string Name => "x";

        public async Task<Reply> Ask(IReadOnlyList<JsonObject> messages, string think, Action<string>? sink = null, string? purpose = null, CancellationToken cancel = default) {
            await Task.Delay(begun ? 30_000 : 20, cancel);
            JsonObject? act = begun ? null : new() { ["do"] = "run", ["command"] = command, ["cwd"] = cwd, ["changes"] = new JsonArray(), ["bg"] = true };
            begun = true;
            return new(PyJson.Write(new JsonObject { ["intent"] = "目标", ["done_when"] = "完成", ["plan"] = new JsonArray(), ["act"] = act, ["mark"] = null }));
        }

        public Task<ChatReply> Chat(IReadOnlyList<JsonObject> messages, JsonArray? tools, int maxTokens = 16000, string purpose = "work", string think = "high", CancellationToken cancel = default) =>
            throw new NotSupportedException();
    }
}

/// <summary>A desktop with nothing to be seen but what the executor tells.</summary>
sealed class SmallDesktop(Func<IUi, TaskExecutor> open) : IDesktop {
    public string App(nint h) => "excel";
    public Task<TaskExecutor> Open(IUi ui, nint? target, JsonObject setup, IModel model) => Task.FromResult(open(ui));
    public void Watch(Session session, TaskExecutor ex, Func<bool> asking) { }
    public void Unwatch() { }
    public void Halt() { }
    public void Free() { }
    public void Chime() { }
    public double? Touched() => null;
}
