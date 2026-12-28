using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>PasswordFieldsTest, AppsTest and RealWindows of test_host.py.</summary>
[TestClass] public partial class WindowsTest {
    static readonly HashSet<int> None = [];

    [TestMethod] public void PasswordFieldsAreKnownBeyondATask() {
        var shared = new Connection();
        var w = new Windows(new Halt());
        shared.Secrets.Add("field");
        foreach (var each in (Desk[])[w.Window(shared, 1), w.Window(shared, 1)]) Assert.AreSame(shared.Secrets, Secrets(each));
    }

    static object? Secrets(WindowReader w) =>
        typeof(WindowReader).GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Where(f => f.FieldType == typeof(HashSet<object>)).Select(f => f.GetValue(w)).Distinct().Single();

    sealed class Drawn(nint hwnd, Rect frame, List<nint> of, params Node[] nodes) : WindowReader(null, hwnd, "") {
        public override Rect FrameRect() => frame;
        public override List<Node> Read() {
            of.Add(Hwnd);
            return [.. nodes];
        }
        public override IEnumerable<Node> SecretFields() => [.. nodes.Where(n => n.Secret), .. Hwnd == 1 ? (Node[])[Node(true, 0, 40, 10, 50)] : []];   // the last: within what is left out of the view
    }

    sealed class Sighted : Windows {
        public readonly Dictionary<nint, Node[]> Nodes = [];
        public readonly List<nint> Of = [];

        public Sighted() : base(new Halt()) { }
        public override List<nint> All() => [1, 2, 3, 4, 5, 9];
        public override int PidOf(nint h) => (int)h;
        internal override bool Cloaked(nint h) => h == 4;
        internal override bool Hung(nint h) => h == 5;
        public override nint At(Spot? point = null) => point!.Value.X is >= 80 and < 90 ? 9 : point.Value.X is >= 74 and < 78 ? 2 : 1;
        internal override WindowReader Alone(Connection shared, nint h) => new Drawn(h, h == 3 ? new(900, 0, 999, 99) : new(0, 0, 99, 99), Of, Nodes.GetValueOrDefault(h, []));
    }

    static Node Node(bool secret, int l, int t, int r, int b) =>
        new() { Element = null!, Parent = null, Depth = 0, Name = "", Type = "", Control = 0, Rect = new(l, t, r, b), HasText = false, Secret = secret };

    [TestMethod] public void ThoseOnTheWholeScreenAreOfAnyWindowAndInSight() {
        var w = new Sighted();
        w.Nodes[1] = [Node(true, 0, 0, 10, 10), Node(false, 0, 20, 10, 30)];
        w.Nodes[2] = [Node(true, 50, 0, 60, 10), Node(true, 80, 0, 90, 10), Node(true, 70, 0, 78, 10)];   // behind 1, but for the last two
        w.Nodes[3] = [Node(true, 900, 0, 910, 10)];
        w.Nodes[4] = [Node(true, 0, 0, 5, 5)];
        w.Nodes[5] = [Node(true, 0, 0, 6, 6)];
        CollectionAssert.AreEqual((Rect[])[new(0, 0, 10, 10), new(0, 40, 10, 50), new(80, 0, 90, 10), new(70, 0, 78, 10)], w.PasswordFields(new(), new(0, 0, 100, 100), new HashSet<int> { 9 }));
        CollectionAssert.AreEqual((nint[])[1, 2], w.Of);
    }

    // ---------- the start menu ----------

    sealed class Browser(string name) : Windows(new Halt()) {
        public override string DefaultBrowser() => name;
    }

    sealed class Menu(string browser, params (string, string)[] all) : Apps(new Browser(browser)) {
        public int Reads;
        internal override void Read() {
            Reads++;
            All = [.. all];
        }
    }

    /// <summary>apps() of golden_desk.py</summary>
    internal static JsonArray Found(JsonArray q) {
        // Python did not know what comes with Windows by its id: here it is only an id like others.
        const string Known = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", Other = "Microsoft.WindowsCalculator_8wekyb3d8bbwx!App";
        string want = (string)q[2]!;
        var a = new Menu((string)q[3]!, [.. q[1]!.AsArray().Select(x => ((string)x![0]!, ((string)x[1]!).Replace(Known, Other)))]);
        return new(new JsonArray([.. a.Find(want).Select(x => (JsonNode)new JsonArray(x.Name, x.Id.Replace(Other, Known)))]), new JsonArray([.. a.Near(want).Select(x => (JsonNode)x)]), a.Reads);
    }

    [TestMethod] public void Find() {
        var a = new Menu("msedge", [.. ((string[])["QQ音乐", "Google Chrome", "PowerPoint", "Visual Studio Code", "文件资源管理器", "微信", "微信开发者工具", "Microsoft Edge"]).Select((n, i) => (n, $"id-{i}"))]);
        string Names(string name) => string.Join('|', a.Find(name).Select(x => x.Name));
        foreach (var (name, want) in ((string, string)[])[("chrome", "Google Chrome"), ("PPT", "PowerPoint"), ("VS Code", "Visual Studio Code"),
            ("资源管理器", "文件资源管理器"), ("微信", "微信"), ("谷歌浏览器", "Google Chrome"), ("Edge", "Microsoft Edge")]) Assert.AreEqual(want, Names(name));
        Assert.AreEqual(("", "QQ音乐"), (Names("QQ"), string.Join('|', a.Near("QQ"))));
        Assert.AreEqual(("", "PowerPoint"), (Names("PowerPiont"), string.Join('|', a.Near("PowerPiont"))));
        Assert.AreEqual("Microsoft Edge", Names("浏览器"));
    }

    /// <summary>The real start menu.</summary>
    /// <summary>In a language of Windows whose names we do not know.</summary>
    [TestMethod] public void WhatComesWithWindowsIsKnownByItsId() {
        var german = new Menu("", ("HP Calculator", "hp"), ("Rechner", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), ("Editor", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"),
            ("Einstellungen", "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel"));
        foreach (var (name, found) in ((string, string)[])[("计算器", "Rechner"), ("Calculator", "Rechner"), ("calc", "Rechner"), ("记事本", "Editor"), ("Notepad", "Editor"), ("设置", "Einstellungen"), ("Rechner", "Rechner")])
            Assert.AreEqual(found, german.Find(name).Single().Name, name);
        Assert.AreEqual(0, german.Find("画图").Count);
    }

    [TestMethod] public void Apps() {
        var a = new Apps(new Windows(new Halt()));
        CollectionAssert.AreEqual((string[])["计算器"], a.Find("计算器").Select(x => x.Name).ToArray());
        Assert.IsTrue(a.Find("记事本").Count > 0 && a.Find("没有这个软件啊").Count == 0);
    }

    // ---------- only looks at what is open; no title is printed ----------

    [TestMethod] public void Listing() {
        var w = new Windows(new Halt());
        for (int left = 20; ; left--) {   // others may open and close windows meanwhile
            var now = w.MainWindows(None);
            var every = w.All();
            nint front = w.FrontWindow(None);
            bool fits = now.All(h => w.Alive(h) && w.Title(h) != "" && w.Window(new(), h).Tops().Contains(h) && w.MainOf(h) is var main && now.Contains(main))
                && (front == 0 || now.Contains(front)) && every.All(h => w.MainOf(h) is var main && (main == h || main == w.DesktopWindow() || now.Contains(main)))
                && w.FrontWindow(now.Select(w.PidOf).ToHashSet()) == 0;
            if (fits) break;
            if (left == 0 || now.SequenceEqual(w.MainWindows(None)) && left < 10) Assert.Fail("what is told of the windows does not fit together");
            Thread.Sleep(50);
        }
        Assert.IsFalse(w.Alive(0) || w.Alive(1));
    }

    /// <summary>The real ones, only looked at.</summary>
    [TestMethod] public void TheTaskbarBelongsToTheDesktop() {
        var w = new Windows(new Halt());
        nint desktop = w.DesktopWindow(), bar = FindWindowW("Shell_TrayWnd", null);
        if (desktop == 0 || bar == 0) Assert.Inconclusive("no desktop here");
        Assert.AreEqual(desktop, w.MainOf(bar));
        var d = w.Window(new(), desktop);
        Assert.IsTrue(d is DesktopWindow && d.Ahead(bar) && d.Tops().Contains(bar));
        Assert.IsFalse(w.MainWindows(None).Exists(d.Ahead));
        Assert.IsTrue(w.ProductOf(desktop).Contains("windows"));
        Assert.AreEqual("explorer", w.ExeOf(desktop));
        Assert.AreEqual("", w.ProductOf(0));
    }

    sealed class Covered : Windows {
        public nint Under;
        public Covered() : base(new Halt()) { }
        public override nint At(Spot? point = null) => Under;
        public override nint Foreground() => 1;
        public override bool Alive(nint h) => true;
        public override int PidOf(nint h) => h < 5 ? 1 : 2;
        internal override nint OwnerOf(nint h) => h;
        internal override bool IsMain(nint h) => h == 3;
    }

    /// <summary>The desktop stays behind the others: what covers an icon would get the click.</summary>
    [TestMethod] public void OnTheDesktopOnlyWhatIsInSightIsClicked() {
        var w = new Covered();
        var sent = new List<InputEvent[]>();
        var d = new DesktopWindow(w, new(), new Halt(), 1) { Send = sent.Add };
        foreach (nint cover in (nint[])[3, 5, 0]) {   // a folder, another program
            w.Under = cover;
            Assert.ThrowsException<ToolError>(() => d.ClickAt(10, 10));
            Assert.ThrowsException<ToolError>(() => d.Drag(10, 10, 20, 20));
            Assert.ThrowsException<ToolError>(() => d.Wheel(10, 10, 1));
            Assert.ThrowsException<ToolError>(() => d.Hover(10, 10));
        }
        Assert.AreEqual(0, sent.Count);
        foreach (nint own in (nint[])[1, 2]) {
            w.Under = own;
            d.ClickAt(10, 10);
        }
        Assert.AreEqual(2, sent.Count);
    }

    sealed class Stacked : Windows {
        public nint Front;
        public List<nint> Now = [];
        public Stacked() : base(new Halt()) { }
        public override nint Foreground() => Front;
        internal override nint OwnerOf(nint h) => h;
        internal override bool IsMain(nint h) => true;
        public override List<nint> MainWindows(IReadOnlySet<int> mine) => Now;
        public override int PidOf(nint h) => (int)h;
        public override bool Minimised(nint h) => h == 3;
        internal override bool OnTop(nint h) => h == 2;
    }

    [TestMethod] public void BehindOursIsNotWhatAlwaysStaysOnTop() {
        const nint Ours = 1, Ball = 2, Shut = 3, Work = 4;
        var mine = new HashSet<int> { (int)Ours };
        var w = new Stacked { Front = Ours, Now = [Ball, Shut, Work] };
        Assert.AreEqual(Work, w.FrontWindow(mine));
        w.Front = Ball;   // they are in it
        Assert.AreEqual(Ball, w.FrontWindow(mine));
        (w.Now, w.Front) = ([Ball, Shut], Ours);
        Assert.AreEqual(Ball, w.FrontWindow(mine));
        w.Now = [Shut];
        Assert.AreEqual(0, w.FrontWindow(mine));
    }

    [TestMethod] public void OursNear() {
        var w = new Windows(new Halt());
        for (int left = 5; left > 0; left--) {
            nint h = w.MainWindows(None).Find(x => !w.Minimised(x) && !w.ClickThrough(x));
            if (h == 0) Assert.Inconclusive("no window open");
            var r = WindowReader.WindowRect(h);
            var pid = new HashSet<int> { w.PidOf(h) };
            Spot mid = new((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
            bool there = w.OursNear([mid], pid) && w.OursNear([new(r.Left - 900, mid.Y), new(r.Right + 900, mid.Y)], pid);   // only the line crosses it
            if (r != WindowReader.WindowRect(h)) continue;   // moved or closed meanwhile
            Assert.IsTrue(there && !w.OursNear([mid], None) && !w.OursNear([new(90000, 90000)], pid));
            return;
        }
        Assert.Inconclusive("the windows keep moving");
    }

    /// <summary>Windows may ask for permission first, and answers only once the user has: no command is to wait for that.</summary>
    [TestMethod] public void WhatIsOpenedKeepsNoOtherProgramWaiting() {
        using var folder = new TempFolder();
        string missing = folder.At("none.exe");
        lock (Agent.Work.Child.Starting)
            Assert.IsTrue(Task.Run(() => Assert.ThrowsException<IOException>(() => Windows.StartFile(missing))).Wait(5000));
    }

    sealed class Focused : Windows {
        public nint Front;
        public Focused() : base(new Halt()) { }
        public override nint Foreground() => Front;
    }

    /// <summary>With windows of its own that nobody sees: off the screen, and never active.</summary>
    [TestMethod] public void WhatIsAMenu() {
        const uint Quiet = 0x08000000, Tool = 0x80, App = 0x40000, Through = 0x20, Popup = 0x80000000, Seen = 0x10000000, Caption = 0xC00000;
        var made = new List<nint>();
        nint Make(uint style, uint more = Tool, string title = "", int size = 200) {
            nint h = CreateWindowExW(Quiet | more, "STATIC", title, Popup | style, -9000, -9000, size, size, 0, 0, 0, 0);
            Assert.AreNotEqual(0, h);
            made.Add(h);
            return h;
        }
        try {
            var w = new Focused();
            nint menu = Make(Seen), hidden = Make(0);
            nint Found(nint front, params nint[] before) {
                w.Front = front;
                return w.NewMenu(before.ToHashSet(), None);
            }
            Assert.AreEqual(menu, Found(menu));
            Assert.AreEqual(menu, Found(hidden));   // Windows' own menus leave the focus to the window that opened them
            Assert.AreEqual(0, Found(menu, menu));
            Assert.AreEqual(0, Found(0));
            w.Front = menu;
            Assert.AreEqual(0, w.NewMenu(new HashSet<nint>(), new HashSet<int> { Environment.ProcessId }));
            foreach (nint other in (nint[])[Make(Seen, title: "窗口"), Make(Seen, Tool | Through), Make(Seen, size: 1)])
                Assert.AreEqual(0, Found(other, menu));
            nint plain = Make(Seen, App);   // some programs' menus are no tool windows: only with the focus is it clear
            Assert.AreEqual((plain, (nint)0), (Found(plain, menu), Found(hidden, menu)));
            nint framed = Make(Seen | Caption);
            Assert.AreEqual((framed, (nint)0), (Found(framed, menu), Found(hidden, menu)));
            var m = (MenuWindow)w.MenuWindow(null!, menu);
            w.Front = menu;
            m.Front();
            nint unfolded = Make(Seen);
            Assert.IsTrue(m.Ahead(unfolded) && m.Tops()[0] == menu && m.Tops().Contains(unfolded) && !m.Tops().Contains(plain));
            DestroyWindow(menu);
            Assert.ThrowsException<ToolError>(m.Front);
        } finally {
            made.ForEach(h => DestroyWindow(h));
        }
    }

    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateWindowExW(uint ex, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint with);
    [LibraryImport("user32")] private static partial int DestroyWindow(nint h);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowW(string kind, string? title);

    // ---------- a window that is slow to answer ----------

    /// <summary>A window that nobody sees, on a thread of its own, counting the empty messages it gets.</summary>
    sealed partial class Counting : IDisposable {
        delegate nint Proc(nint h, uint message, nint w, nint l);
        readonly Proc mine;
        readonly Thread thread;
        public nint Hwnd;
        public int Empty, SlowMs;

        public Counting() {
            nint old = 0;
            mine = (h, m, w, l) => {
                if (m != 0) return CallWindowProcW(old, h, m, w, l);
                Interlocked.Increment(ref Empty);
                Thread.Sleep(SlowMs);
                return 0;
            };
            using var made = new ManualResetEventSlim();
            thread = new(() => {
                Hwnd = CreateWindowExW(0x08000000, "STATIC", "", 0x80000000, -9000, -9000, 9, 9, 0, 0, 0, 0);   // WS_EX_NOACTIVATE, WS_POPUP
                old = SetWindowLongPtrW(Hwnd, -4, Marshal.GetFunctionPointerForDelegate(mine));   // GWLP_WNDPROC
                made.Set();
                while (GetMessageW(out var m, 0, 0, 0) > 0 && m.Kind != 0x8000) { }   // WM_APP; what is sent is answered in here
                DestroyWindow(Hwnd);
            }) { IsBackground = true };
            thread.Start();
            made.Wait();
        }

        public void Dispose() {
            PostMessageW(Hwnd, 0x8000, 0, 0);
            thread.Join();
        }

        [StructLayout(LayoutKind.Sequential)] struct Message { public nint Hwnd; public uint Kind; public nint W, L; public uint Time; public int X, Y; }
        [LibraryImport("user32")] private static partial nint CallWindowProcW(nint proc, nint h, uint message, nint w, nint l);
        [LibraryImport("user32")] private static partial nint SetWindowLongPtrW(nint h, int what, nint to);
        [LibraryImport("user32")] private static partial int GetMessageW(out Message m, nint h, uint from, uint to);
        [LibraryImport("user32")] private static partial int PostMessageW(nint h, uint message, nint w, nint l);
    }

    sealed class Slow(nint hwnd) : WindowReader(null, hwnd, "") {
        public override List<nint> Tops() {
            Thread.Sleep(150);
            return [];
        }
    }

    [TestMethod] public void AWindowIsKeptAwakeWhileItIsRead() {
        using var w = new Counting();
        new Slow(w.Hwnd).Read();
        int during = w.Empty;
        Assert.IsTrue(during > 5, $"{during}");
        Thread.Sleep(50);   // one may be on its way
        int after = w.Empty;
        Thread.Sleep(100);
        Assert.AreEqual(after, w.Empty);
        w.SlowMs = 1000;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        new Slow(w.Hwnd).Read();
        Assert.IsTrue(clock.ElapsedMilliseconds < 600, $"{clock.ElapsedMilliseconds}");   // one that does not answer holds nothing up
        Assert.IsTrue(w.Empty <= after + 1);   // and is not sent more meanwhile
    }

    // ---------- waiting for the window of an app ----------

    sealed class Opening(Func<double, nint[]> open) : Windows(new Halt()) {
        readonly double start = Clock.Now;
        public nint Front = 1;
        public override List<nint> MainWindows(IReadOnlySet<int> mine) => [.. open(Clock.Now - start)];
        public override nint FrontWindow(IReadOnlySet<int> mine) => Front;
        public override string ExeOf(nint h) => "chrome";
    }

    [TestMethod] public void TheWindowAnAppOpens() {
        var before = new HashSet<nint> { 1 };
        Assert.AreEqual(3, new Opening(t => t < 0.2 ? [1] : t < 0.4 ? [1, 2] : [1, 3]).Opened(before, 1, None));   // 2: a splash screen
        Assert.AreEqual(2, new Opening(t => t < 0.2 ? [1, 2] : [1]).Opened(before, 1, None));
        Assert.AreEqual(1, new Opening(_ => [1]).Opened(before, 1, None, page: "chrome"));
        Assert.AreEqual(0, new Opening(_ => [1]).Opened(before, 1, None, () => true));
    }
}
