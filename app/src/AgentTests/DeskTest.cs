using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>A window whose keys and clicks go into a list. In front, and the focus in no password field, unless a test says so.</summary>
class ListedDesk(Halt halt, Connection? shared = null) : Desk(shared, halt, 1) {
    public readonly List<InputEvent[]> Sent = [];
    public readonly List<string> Log = [];
    public Rect All = new(0, 0, 1920, 1080);
    /// <summary>What happens after each call that sends.</summary>
    public Action Then = () => { };
    public Spot? Hit = new(3, 4);

    public ListedDesk Ready() {
        Send = events => {
            Sent.Add(events);
            Log.Add("input");
            Then();
        };
        return this;
    }

    public override void Front() => Log.Add("front");
    internal override void Rest(double seconds) { }
    internal override Rect Screens() => All;
    internal override Spot? HitPoint(IUIAutomationElement el) => Hit;
}

/// <summary>TypingTest, TypeTest and BehindTest of test_view.py, and what goes out for each action.</summary>
[TestClass] public class DeskTest {
    // ---------- what is typed with the focus in one field or another ----------

    sealed class Typing(Connection shared) : ListedDesk(new Halt(), shared) {
        public bool Ours = true;
        public nint InFront = 1;
        public override bool Ahead(nint h) => Ours;
        internal override nint Foreground() => InFront;
    }

    sealed class Focus {
        public Func<IUIAutomationElement?> On = () => null;
        public Connection Shared;
        public Typing D;

        public Focus() {
            Shared = new(Fake.Of<IUIAutomation>((m, _) => m == "GetFocusedElement" ? On() : null));
            D = new(Shared);
            D.Ready();
        }

        public void Refused(Action act) => StringAssert.Contains(Assert.ThrowsException<ToolError>(act).Message, "密码由用户自己输");
    }

    static Func<IUIAutomationElement?> Field(bool password, string name = "密码", int id = 7, int top = 0) {
        var el = Fake.Of<IUIAutomationElement>((m, a) => {
            if (m == "CurrentBoundingRectangle") a[0] = new Rect(0, top, 100, top + 20);
            return m switch { "CurrentIsPassword" => password, "CurrentName" => name, "CurrentControlType" => 50004, "GetRuntimeId" => new[] { 42, id }, "CurrentBoundingRectangle" => 0, _ => null };
        });
        return () => el;
    }

    [TestMethod] public void NothingIsTypedIntoAPasswordField() {
        var f = new Focus { On = Field(true) };
        f.Refused(() => f.D.Type("Hunter2"));
        foreach (string combo in (string[])["a", "shift+a", "7", "space"]) f.Refused(() => f.D.Keys(combo));
        Assert.AreEqual(0, f.D.Sent.Count);
    }

    [TestMethod] public void KeysThatTypeNothingStillWorkThere() {
        var f = new Focus { On = Field(true) };
        foreach (string combo in (string[])["tab", "enter", "esc", "ctrl+a", "backspace"]) f.D.Keys(combo);
        Assert.AreEqual(5, f.D.Sent.Count);
    }

    /// <summary>Known from a read: the set is filled the way WindowReader does it.</summary>
    [TestMethod] public void OneWhoseTextIsShownIsStillOne() {
        foreach (var (name, id) in ((string, int)[])[("密码 隐藏", 7), ("密码\n必填", 8)]) {
            var f = new Focus { On = Field(false, name, id) };
            var root = Fake.Of<IUIAutomationElement>((m, a) => m switch {
                "CachedBoundingRectangle" => new Rect(0, 0, 100, 20),
                "GetCachedPropertyValue" => (int)a[0]! switch { 30005 => "密码\n必填", 30004 => "编辑", 30003 => 50004, 30019 => true, 30000 => new[] { 42, 7 }, _ => null },
                _ => null,
            });
            var request = Fake.Of<IUIAutomationCacheRequest>((_, _) => null);
            new Alone(Fake.Of<IUIAutomation>((m, _) => m switch { "CreateCacheRequest" => request, "ControlViewCondition" => (nint)0, "ElementFromHandleBuildCache" => root, _ => null }), f.Shared.Secrets).Read();
            Assert.AreEqual(2, f.Shared.Secrets.Count);
            f.Refused(() => f.D.Type("Hunter2"));
        }
    }

    sealed class Alone(IUIAutomation uia, HashSet<object> secrets) : WindowReader(uia, 1, "", secrets) {
        public override List<nint> Tops() => [1];
        public override bool Ahead(nint h) => true;
    }

    [TestMethod] public void OtherFieldsTakeText() {
        var f = new Focus { On = Field(false, "用户名") };
        f.D.Type("ab");
        Assert.AreEqual(2, f.D.Sent.Count);
    }

    [TestMethod] public void TheEndOfALineMayLeadIntoOne() {
        var f = new Focus { On = Field(false, "用户名") };
        f.D.Then = () => {
            if (f.D.Sent[^1][0].Vk == 0x0D) f.On = Field(true);
        };
        f.Refused(() => f.D.Type("ab\nHunter2"));
        Assert.AreEqual(3, f.D.Sent.Count);
    }

    static Func<IUIAutomationElement?> Control(int type, string name) {
        var el = Fake.Of<IUIAutomationElement>((m, _) => m switch { "CurrentIsPassword" => false, "CurrentName" => name, "CurrentControlType" => type, "GetRuntimeId" => new[] { 42, type }, _ => null });
        return () => el;
    }

    /// <summary>In Excel the cell has the focus at first, and a pane without a name once something is typed.</summary>
    [TestMethod] public void ACellMayBeEditedInABoxOfItsOwn() {
        var f = new Focus { On = Control(50029, "B2") };
        f.D.Then = () => f.On = f.D.Sent[^1][0].Vk == 0x0D && f.D.Sent.Count == 2 ? Control(50029, "B3") : Control(50033, "");
        f.D.Type("a\nb\nc", "alt+enter");
        Assert.AreEqual(5, f.D.Sent.Count);
    }

    [TestMethod] public void TheEndOfALineMayLeadToWhatTakesNoText() {
        var f = new Focus { On = Field(false, "用户名") };
        f.D.Then = () => {
            if (f.D.Sent.Count == 3) f.On = Control(50019, "第二页");
        };
        string said = Assert.ThrowsException<ToolError>(() => f.D.Type("ab\ncd")).Message;
        foreach (string part in (string[])["前 3 个字", "到了“第二页”上", "不要从头打"]) StringAssert.Contains(said, part);
        Assert.AreEqual(3, f.D.Sent.Count);
    }

    [TestMethod] public void ATabMayLeadIntoOne() {
        var f = new Focus { On = Field(false, "用户名") };
        f.D.Then = () => {
            if (f.D.Sent.Count == 3) f.On = Field(true);
        };
        f.Refused(() => f.D.Type("ab\tHunter2"));
        Assert.AreEqual(3, f.D.Sent.Count);
    }

    [TestMethod] public void OneKeyAtATime() {
        var f = new Focus { On = Field(false, "用户名") };
        void Refused(string combo, string why) => StringAssert.Contains(Assert.ThrowsException<ToolError>(() => f.D.Keys(combo)).Message, why);
        foreach (string combo in (string[])["a+enter", "enter+enter", "a+b", "ctrl+a+b"]) Refused(combo, "一次只能按一个键");
        foreach (string combo in (string[])["\r", "ctrl+\n", "\t", "\x1b", "\x85", "\U0001000d", "ctrl+\U0001006d", "alt+\U00010009", "你"]) Refused(combo, "不认识的按键");
        Assert.AreEqual((0, 9), (f.D.Sent.Count, f.D.Log.Count));   // two keys are refused before the window comes to the front
        foreach (string combo in (string[])["alt", "ctrl+shift+end", "ctrl+-", "?"]) f.D.Keys(combo);
        Assert.AreEqual(4, f.D.Sent.Count);
    }

    [TestMethod] public void AKeyTwiceOrInAnotherOrderIsTheSameKey() {
        var f = new Focus { On = Field(true) };
        foreach (string combo in (string[])["alt+shift+tab", "shift+alt+tab", "alt+alt+tab", "ctrl+ctrl+esc", "ctrl+alt+shift+tab", "alt+shift+esc", "ctrl+control+alt+del"])
            StringAssert.Contains(Assert.ThrowsException<ToolError>(() => f.D.Keys(combo)).Message, "系统快捷键");
        f.Refused(() => f.D.Keys("shift+shift+a"));
        Assert.AreEqual(0, f.D.Sent.Count);
        Assert.AreEqual("ctrl+shift+delete", Input.Canon("Shift+control+shift+ctrl+Del"));
        foreach (string combo in (string[])["ctrl+tab", "ctrl+shift+tab", "shift+esc", "esc", "tab", "alt+f4"]) Assert.IsFalse(Input.SystemKey(combo));
    }

    [TestMethod] public void WhereTheFocusCannotBeReadTypingGoesOn() {
        foreach (var broken in (Exception[])[new COMException(), new TimeoutException()]) {   // what .NET makes of UIA_E_TIMEOUT
            var f = new Focus { On = () => throw broken };
            f.D.Type("ab");
            Assert.AreEqual((2, null), (f.D.Sent.Count, f.D.InPassword()));
        }
        Assert.IsNull(new Focus().D.InPassword());   // nothing has it
    }

    [TestMethod] public void ItIsNotKnownWhileAnotherWindowIsInFront() {
        var f = new Focus { On = Field(true) };
        f.D.Ours = false;
        Assert.IsNull(f.D.InPassword());
    }

    [TestMethod] public void AnotherWindowOfTheSameAppIsNoSignOfHavingLeft() {
        // 2: a dialog, or where the password is copied from
        foreach (var (front, password, told) in ((nint, bool, bool?)[])[(1, true, true), (1, false, false), (2, true, true), (2, false, null)]) {
            var f = new Focus { On = Field(password, "搜索") };
            f.D.InFront = front;
            Assert.AreEqual(told, f.D.InPassword());
        }
    }

    static Func<IUIAutomationElement?> Button(string name) {
        var el = Fake.Of<IUIAutomationElement>((m, _) => m switch { "CurrentName" => name, "CurrentControlType" => 50000, _ => null });
        return () => el;
    }

    [TestMethod] public void AButtonTheTextItselfLeadsToIsNotPressed() {
        foreach (string text in (string[])["a\t\n", "a\n\n"]) {
            var f = new Focus();
            var (field, button) = (Field(false, "用户名"), Button("删除\n全部"));
            f.On = () => (f.D.Sent.Count < 2 ? field : button)();
            StringAssert.Matches(Assert.ThrowsException<ToolError>(() => f.D.Type(text)).Message, new("前 2 个字.*“删除⏎全部”"));
            Assert.AreEqual(2, f.D.Sent.Count);
        }
    }

    [TestMethod] public void TheButtonThatEnterPresses() {
        Assert.AreEqual(("删除", false), new Focus { On = Button("删除") }.D.Pressed());
        Assert.IsNull(new Focus { On = Field(false, "用户名") }.D.Pressed());
        foreach (var nothing in (Func<IUIAutomationElement?>[])[() => throw new COMException(), () => null])   // keys go on as before
            Assert.IsNull(new Focus { On = nothing }.D.Pressed());
    }

    [TestMethod] public void WhatEnterWouldPressIsTheButtonWithTheFocus() {
        foreach (var (control, front, told) in ((int, nint, (string, bool)?)[])[(50000, 1, ("删除", false)), (50031, 1, ("删除", false)), (50005, 1, ("删除", false)), (50011, 2, ("删除", true)), (50004, 1, null)]) {
            var el = Fake.Of<IUIAutomationElement>((m, _) => m switch { "CurrentName" => "删除", "CurrentControlType" => control, _ => null });
            var f = new Focus { On = () => el };
            f.D.InFront = front;
            Assert.AreEqual(told, f.D.Pressed());
        }
    }

    // ---------- what is sent ----------

    static (int, uint)[][] Typed(string text) {
        var d = new ListedDesk(new Halt()).Ready();
        d.Type(text);
        return [.. d.Sent.Select(call => call.Select(e => ((int)(e.Vk != 0 ? e.Vk : e.Scan), e.KeyFlags)).ToArray())];
    }

    static void Same((int, uint)[][] wanted, (int, uint)[][] got) {
        Assert.AreEqual(wanted.Length, got.Length);
        for (int i = 0; i < wanted.Length; i++) CollectionAssert.AreEqual(wanted[i], got[i]);
    }

    [TestMethod] public void LettersAndLines() => Same([[(0x61, 4), (0x61, 6)], [(0x597D, 4), (0x597D, 6)], [(0x0D, 0), (0x0D, 2)]], Typed("a好\n"));

    [TestMethod] public void AnEmojiGoesAsItsTwoHalvesAtOnce() => Same([[(0xD83D, 4), (0xD83D, 6), (0xDE04, 4), (0xDE04, 6)]], Typed("😄"));

    /// <summary>Browsers tell pages which key it was (event.code) by its scan code alone, and some games go by that.</summary>
    [TestMethod] public void KeysHaveTheirScanCodes() {
        foreach (var (keys, scans) in ((string, int[])[])[("left", [0x4B]), ("up", [0x48]), ("right", [0x4D]), ("down", [0x50]), ("enter", [0x1C]), ("space", [0x39]), ("f5", [0x3F]), ("ctrl+shift+end", [0x1D, 0x2A, 0x4F])]) {
            var d = new ListedDesk(new Halt()).Ready();
            d.Keys(keys);
            CollectionAssert.AreEqual((int[])[.. scans, .. scans.Reverse()], d.Sent.SelectMany(call => call).Select(e => (int)e.Scan).ToArray(), keys);
        }
    }

    [TestMethod] public void ADragCanBeStoppedByTheMouseAndEndsWhereItBegan() {
        var halt = new Halt();
        var d = new ListedDesk(halt).Ready();
        var during = new List<bool>();
        d.Then = () => {
            during.Add(halt.Dragging);
            if (during.Count == 4) halt.Set();
        };
        Assert.ThrowsException<Halted>(() => d.Drag(10, 10, 50, 50, ["ctrl"]));
        CollectionAssert.AreEqual((bool[])[false, true, true, true, false, false], during);
        Assert.AreEqual((d.Sent[0][1].X, d.Sent[0][1].Y), (d.Sent[4][2].X, d.Sent[4][2].Y));
        CollectionAssert.AreEqual((uint[])[4, 2], (uint[])[d.Sent[5][0].MouseFlags, d.Sent[5][1].KeyFlags]);   // the button, then ctrl
        Assert.IsFalse(halt.Dragging);
    }

    /// <summary>What of AsideTest in test_host.py is about Desk: the order in which things happen.</summary>
    [TestMethod] public void OurWindowsGoOutOfTheWayOfEveryMouseAction() {
        var node = new Node { Element = null!, Parent = null, Depth = 0, Name = "", Type = "", Control = 0, Rect = default, HasText = false };
        foreach (var (act, points, rests) in ((Action<Desk>, Spot[], bool)[])[
            (d => d.ClickAt(1, 2), [new(1, 2)], false), (d => d.Wheel(1, 2, -3), [new(1, 2)], false), (d => d.Click(node), [new(3, 4)], false),
            (d => d.Hover(1, 2), [new(1, 2)], true), (d => d.Drag(1, 2, 30, 40), [new(1, 2), new(30, 40)], false)]) {
            var d = new ListedDesk(new Halt()).Ready();
            act(d);
            CollectionAssert.AreEqual((string[])["front", "input"], d.Log.Take(2).ToArray());   // without a hook
            d.Log.Clear();
            d.Aside = (at, stay, body) => {
                CollectionAssert.AreEqual(points, at.ToArray());
                Assert.AreEqual(rests, stay);
                d.Log.Add("way");
                body();
                d.Log.Add("done");
            };
            act(d);
            CollectionAssert.AreEqual((string[])["front", "way", "front", "input"], d.Log.Take(4).ToArray());
            Assert.AreEqual("done", d.Log[^1]);
        }
    }

    [TestMethod] public void TheLastLookComesOnceOurWindowsAreAway() {
        foreach (var act in (Action<Desk, Action>[])[(d, last) => d.ClickAt(1, 2, last: last), (d, last) => d.Drag(1, 2, 30, 40, last: last)]) {
            var d = new ListedDesk(new Halt()).Ready();
            d.Aside = (_, _, body) => {
                d.Log.Add("way");
                body();
            };
            act(d, () => d.Log.Add("look"));
            CollectionAssert.AreEqual((string[])["front", "way", "front", "look", "input"], d.Log.Take(5).ToArray());
            d.Log.Clear();
            Assert.AreEqual("变了", Assert.ThrowsException<ToolError>(() => act(d, () => throw new ToolError("变了"))).Message);
            CollectionAssert.AreEqual((string[])["front", "way", "front"], d.Log);
        }
    }

    [TestMethod] public void WithoutAPlaceItIsDoneThroughItsPattern() {
        int selected = 0, invoked = 0;
        var item = Fake.Of<IUIAutomationSelectionItemPattern>((_, _) => { selected++; return null; });
        var button = Fake.Of<IUIAutomationInvokePattern>((_, _) => { invoked++; return null; });
        Node Of(Func<int, object?> pattern) => new() { Element = Fake.Of<IUIAutomationElement>((m, a) => m == "GetCurrentPattern" ? pattern((int)a[0]!) : null),
            Parent = null, Depth = 0, Name = "", Type = "", Control = 0, Rect = default, HasText = false };
        Node both = Of(p => p == 10010 ? item : button), one = Of(p => p == 10010 ? throw new COMException() : button), none = Of(_ => null);
        var halt = new Halt();
        var d = new ListedDesk(halt) { Hit = null }.Ready();
        Assert.AreEqual(("select", "invoke", 1, 1), (d.Click(both), d.Click(one), selected, invoked));
        Assert.AreEqual("目标没有可点击的位置", Assert.ThrowsException<ToolError>(() => d.Click(none)).Message);
        Assert.AreEqual("目标没有可点击的位置，不能右键或按住修饰键点击", Assert.ThrowsException<ToolError>(() => d.Click(both, right: true)).Message);
        halt.Set();
        Assert.ThrowsException<Halted>(() => d.Click(both));
        Assert.AreEqual((1, 1, 0), (selected, invoked, d.Sent.Count));
    }

    // ---------- the window ----------

    sealed class Behind(IUIAutomation uia) : WindowReader(uia, 1, "") {
        public nint InFront;
        public override List<nint> Tops() => [1, 2];
        public override bool Ahead(nint h) => h == 1;
        internal override nint Foreground() => InFront;
    }

    /// <summary>Windows tells of no focus there, but gives it back with the window: nothing has changed for the task.</summary>
    [TestMethod] public void AWindowBehindAnotherKeepsTheFocusItHad() {
        var focus = new bool[3];
        var request = Fake.Of<IUIAutomationCacheRequest>((_, _) => null);
        IUIAutomationElement El(int h, string name, int top) => Fake.Of<IUIAutomationElement>((m, a) => m switch {
            "CachedBoundingRectangle" => new Rect(0, top, 9, top + 9),
            "GetCachedPropertyValue" => (int)a[0]! switch { 30005 => name, 30004 => "编辑", 30003 => 50004, 30008 => focus[h], 30019 => false, _ => null },
            _ => null,
        });
        IUIAutomationElement[] els = [El(1, "甲", 0), El(2, "乙", 20)];
        var d = new Behind(Fake.Of<IUIAutomation>((m, a) => m switch {
            "CreateCacheRequest" => request, "ControlViewCondition" => (nint)0, "ElementFromHandleBuildCache" => els[(int)(nint)a[0]! - 1], _ => null,
        }));
        void States(nint front, bool a, bool b, params bool[] wanted) {
            (d.InFront, focus[1], focus[2]) = (front, a, b);
            CollectionAssert.AreEqual(wanted, d.Read().Select(n => n.States.Contains("焦点")).ToArray());
        }
        States(5, false, false, false, false);
        States(1, false, true, false, true);
        States(5, false, false, false, true);
        States(1, true, false, true, false);
        States(5, false, false, true, false);
        States(1, false, false, false, false);
    }

    // ---------- the thread ----------

    [TestMethod] public void TheDesktopThreadDoesOneThingAfterAnother() {
        using var pool = new DesktopThread();
        var done = new List<int>();
        Loop.Run(async () => {
            int loop = Environment.CurrentManagedThreadId;
            var all = Enumerable.Range(0, 50).Select(i => pool.Run(() => {
                done.Add(i);
                return (Environment.CurrentManagedThreadId, Thread.CurrentThread.GetApartmentState(), Thread.CurrentThread.IsBackground);
            })).ToList();
            var seen = await Task.WhenAll(all);
            CollectionAssert.AreEqual(Enumerable.Range(0, 50).ToArray(), done);
            Assert.AreEqual(1, seen.Distinct().Count());
            Assert.AreEqual((ApartmentState.MTA, true), (seen[0].Item2, seen[0].Item3));
            Assert.AreNotEqual(loop, seen[0].CurrentManagedThreadId);
            Assert.AreEqual(loop, Environment.CurrentManagedThreadId);
            Assert.AreEqual("x", (await Assert.ThrowsExceptionAsync<ToolError>(() => pool.Run<int>(() => throw new ToolError("x")))).Message);
            // Even where nobody has a loop to go back to, what waits does not go on there.
            int after = 0;
            await Task.Run(async () => {
                await pool.Run(() => 0).ConfigureAwait(false);
                after = Environment.CurrentManagedThreadId;
            });
            Assert.AreNotEqual(seen[0].CurrentManagedThreadId, after);
        });
    }

    [TestMethod] public async Task WhatIsCalledOffBeforeItsTurnIsNotDone() {
        using var pool = new DesktopThread();
        using var go = new ManualResetEventSlim();
        using var off = new CancellationTokenSource();
        bool done = false;
        var first = pool.Run(() => { go.Wait(); return 1; }, off.Token);
        var second = pool.Run(() => done = true, off.Token);
        off.Cancel();
        await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => second);
        go.Set();
        await pool.Run(() => 0);
        Assert.IsTrue(first.IsCompleted && !done);
        pool.Dispose();
        Assert.ThrowsException<InvalidOperationException>(() => { _ = pool.Run(() => 0); });
    }

    /// <summary>As with asyncio: whoever waited goes on at once, and what has begun is brought to its end.</summary>
    [TestMethod] public async Task WhatIsCalledOffWhileItIsDoneIsNotWaitedFor() {
        using var pool = new DesktopThread();
        using ManualResetEventSlim begun = new(), go = new();
        using var off = new CancellationTokenSource();
        bool done = false;
        var hung = pool.Run(() => {
            begun.Set();
            go.Wait();
            return done = true;
        }, off.Token);
        begun.Wait();
        off.Cancel();
        try {
            await Assert.ThrowsExceptionAsync<TaskCanceledException>(() => hung.WaitAsync(TimeSpan.FromSeconds(5)));
        } finally {
            go.Set();
        }
        Assert.IsTrue(await pool.Run(() => done));
    }

    [TestMethod] public void ARestIsAsLongAsItSays() {
        double start = Clock.Now;
        for (int i = 0; i < 10; i++) Input.Rest(0.02);
        Assert.IsTrue(Clock.Now - start is >= 0.199 and < 2, $"{Clock.Now - start}");
    }

    // ---------- as in Python ----------

    static int[] Ints(JsonNode? n) => [.. n!.AsArray().Select(x => (int)x!)];

    static JsonNode Told(InputEvent e) => e.Type == 1 ? new JsonArray(1, (int)e.Vk, (int)e.Scan, (int)e.KeyFlags, e.KeyExtra == Input.Ours)
        : new JsonArray(0, e.X, e.Y, e.Data, (long)e.MouseFlags, e.MouseExtra == Input.Ours);

    static JsonNode Bytes(InputEvent e) => Convert.ToHexStringLower(MemoryMarshal.AsBytes(new ReadOnlySpan<InputEvent>(in e)));

    /// <summary>Without the scan code of a key, which came after the port.</summary>
    static InputEvent Ported(InputEvent e) {
        if (e.Type == 1 && e.Vk != 0) e.Scan = 0;
        return e;
    }

    /// <summary>With the focus on a button once On says so.</summary>
    sealed class Acting(Halt halt) : ListedDesk(halt) {
        public Func<(string, bool)?> On = () => null;
        public override (string Name, bool Dialog)? Pressed() => On();
    }

    static JsonArray Acted(JsonArray q, Func<InputEvent, JsonNode> told) {
        var a = q[1]!.AsArray();
        int[] s = Ints(q[2]);
        int? stop = (int?)q[3];
        var halt = new Halt();
        if (stop == 0) halt.Set();
        var d = new Acting(halt) { All = new(s[0], s[1], s[0] + s[2], s[1] + s[3]) };
        d.Ready();
        if (q.Count > 4 && q[4] is { } on) d.On = () => d.Sent.Count >= (int)on[0]! ? ((string)on[1]!, false) : null;
        d.Then = () => {
            if (d.Sent.Count == stop) halt.Set();
        };
        int I(int i) => (int)a[i]!;
        string[] Mods(int i) => [.. a[i]!.AsArray().Select(x => (string)x!)];
        JsonNode? error = null;
        try {
            switch ((string)a[0]!) {
                case "type": d.Type((string)a[1]!); break;
                case "keys": d.Keys((string)a[1]!); break;
                case "click_at": d.ClickAt(I(1), I(2), (bool)a[3]!, (bool)a[4]!, Mods(5)); break;
                case "wheel": d.Wheel(I(1), I(2), I(3), (bool)a[4]!, Mods(5)); break;
                case "hover": d.Hover(I(1), I(2)); break;
                case "drag": d.Drag(I(1), I(2), I(3), I(4), Mods(5)); break;
            }
        } catch (ToolError e) {
            error = new JsonArray(e is Halted, Regex.Replace(e.Message, "（到“.*?”为止）", ""));   // that came after the port
        }
        return new(new JsonArray([.. d.Sent.Select(call => (JsonNode)new JsonArray([.. call.Select(e => told(Ported(e)))]))]), error);
    }

    sealed class Plain() : Desk(null, new Halt(), 1);

    static JsonNode? HitPoint(JsonArray q) {
        int[] r = Ints(q[1]);
        double[]? line = q[2]?.AsArray().Select(x => (double)x!).ToArray();
        var range = Fake.Of<IUIAutomationTextRange>((_, _) => line);
        var pattern = Fake.Of<IUIAutomationTextPattern>((_, _) => range);
        var el = Fake.Of<IUIAutomationElement>((m, a) => {
            if (m != "CurrentBoundingRectangle") return line is null ? null : pattern;
            a[0] = new Rect(r[0], r[1], r[2], r[3]);
            return 0;
        });
        return new Plain().HitPoint(el) is { } at ? new JsonArray(at.X, at.Y) : null;
    }

    [TestMethod] public void AsInPython() => Golden.Check("desk", asked => {
        var q = asked!.AsArray();
        return (string)q[0]! switch {
            "bytes" => Acted(q, Bytes),
            "act" => Acted(q, Told),
            "canon" => new JsonArray(Input.Canon((string)q[1]!), Input.SystemKey((string)q[1]!)),
            "hit" => HitPoint(q),
            "name" => Hands.KeyName((int)q[1]!, q[2]!.AsArray().Select(x => (string)x!).ToHashSet()),
            "touch" => HandsTest.Touches(q),
            "apps" => WindowsTest.Found(q),
            _ => throw new ArgumentException((string)q[0]!),
        };
    }, threads: 4);
}
