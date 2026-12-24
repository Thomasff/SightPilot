using System.Runtime.InteropServices;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;
using SightPilot.Agent.Host;
using SightPilot.Agent.Work;

namespace SightPilot.AgentTests;

/// <summary>What must not hang the core, end it, or stay behind.</summary>
[TestClass] public partial class EndsTest {
    // ---------- programs that hang ----------

    /// <summary>A window on a desktop of its own, which nobody sees. Its thread takes no messages until this is disposed, or for ten
    /// seconds, so that no test waits for ever.</summary>
    sealed partial class Hanging : IDisposable {
        const uint All = 0x10000000;   // GENERIC_ALL

        readonly ManualResetEventSlim shown = new(), over = new();
        readonly Thread owner;
        readonly nint desktop;

        public nint Hwnd { get; private set; }

        public Hanging(bool small) {
            desktop = CreateDesktopW($"sightpilot-test-{Guid.NewGuid():n}", 0, 0, 0, All, 0);
            owner = new Thread(() => {
                SetThreadDesktop(desktop);
                Hwnd = CreateWindowExW(0, "STATIC", "窗口", small ? 0x30CF0000u : 0x10CF0000u, 20, 20, 400, 300, 0, 0, 0, 0);   // WS_OVERLAPPEDWINDOW | WS_VISIBLE, WS_MINIMIZE
                shown.Set();
                over.Wait(10_000);
                DestroyWindow(Hwnd);
            }) { IsBackground = true };
            owner.Start();
            shown.Wait();
            Assert.AreNotEqual(0, Hwnd);
        }

        /// <summary>Does it on that desktop, and tells how long it took.</summary>
        public double Time(Action act) {
            double took = 0;
            Exception? wrong = null;
            var thread = new Thread(() => {
                SetThreadDesktop(desktop);
                double start = Clock.Now;
                try {
                    act();
                } catch (Exception e) {
                    wrong = e;
                }
                took = Clock.Now - start;
            });
            thread.Start();
            thread.Join();
            return wrong is null ? took : throw new AssertFailedException(wrong.ToString());
        }

        public void Dispose() {
            over.Set();
            owner.Join(2000);   // among all the tests DestroyWindow() may not return
            CloseDesktop(desktop);
        }

        [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
        [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetThreadDesktop(nint desktop);
        [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseDesktop(nint desktop);
        [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint CreateWindowExW(uint more, string kind, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint program, nint data);
        [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyWindow(nint h);
    }

    /// <summary>Its program may never go on, and there is one thread for the desktop.</summary>
    [TestMethod] public void APictureOfAWindowThatHangsIsNotWaitedFor() {
        using var w = new Hanging(false);
        double took = w.Time(() => Assert.ThrowsException<ToolError>(() => new WindowReader(null, w.Hwnd, "") { AnswerMs = 200 }.Shoot(w.Hwnd)));
        Assert.IsTrue(took < 5, $"{took} s");
    }

    [TestMethod] public void AWindowThatHangsIsNotRestored() {
        using var w = new Hanging(true);
        var halt = new Halt();
        double took = w.Time(() => {
            var windows = new Windows(halt);
            Assert.IsTrue(windows.Minimised(w.Hwnd));
            Assert.ThrowsException<ToolError>(() => new Window(windows, null, halt, w.Hwnd) { AnswerMs = 200, Send = _ => { } }.Front());
        });
        Assert.IsTrue(took < 5, $"{took} s");
    }

    [TestMethod] public void AWindowThatIsGoneDoesNotHang() => Assert.IsTrue(new WindowReader(null, 0x7ffffff0, "").Answers(0x7ffffff0));

    /// <summary>The desktop thread waits for what is read under a click.</summary>
    [TestMethod] public void TextRecognitionThatHangsIsGivenUp() {
        using var dir = new TempFolder();
        var r = new Reader(TestEnv.Python, dir.Put("hang.py", """
            import sys, time
            print('{"ready": true}', flush=True)
            sys.stdin.readline()
            time.sleep(20)
            """));
        r.Read(null);
        r.AnswerMs = 300;
        double start = Clock.Now;
        Assert.AreEqual(0, r.Read([1]).Count);
        Assert.AreEqual(0, r.Read([1]).Count);
        Assert.IsNotNull(r.Broken);
        r.Close();
        Assert.IsTrue(Clock.Now - start < 5, $"{Clock.Now - start} s");
    }

    [TestMethod] public void TextRecognitionThatIsNeverReadyIsGivenUp() {
        using var dir = new TempFolder();
        var r = new Reader(TestEnv.Python, dir.Put("hang.py", "import time\ntime.sleep(20)\n")) { AnswerMs = 300 };
        double start = Clock.Now;
        Assert.AreEqual(0, r.Read([1]).Count);
        Assert.AreEqual(0, r.Read([1]).Count);
        Assert.IsNotNull(r.Broken);
        r.Close();
        Assert.IsTrue(Clock.Now - start < 5, $"{Clock.Now - start} s");
    }

    // ---------- what stays in memory ----------

    /// <summary>A picture takes some megabytes, and a task may look a hundred times.</summary>
    [TestMethod] public void PicturesThatWereSentAreNotKept() {
        var halt = new Halt();
        var e = new StageEx(new(halt), halt, new(halt), new() { Reader = new StageReader(), Pace = Stage.Pace() });
        for (int i = 0; i < 20; i++) e.Keep(Shots.Plain(200, 100, 0, 0, 0), StageDesk.Frame, "low");
        Assert.AreEqual((20, 20), (e.Pics.Count, e.Images.Count));
        Assert.IsTrue(e.Shots.Count < 5, $"{e.Shots.Count}");
    }

    // ---------- what is nested deep ----------

    /// <summary>On a thread like the main one. Running out of stack would end the program, and the tests with it.</summary>
    static void Alone(Action act) {
        Exception? wrong = null;
        var thread = new Thread(() => {
            try {
                act();
            } catch (Exception e) {
                wrong = e;
            }
        });
        thread.Start();
        thread.Join();
        if (wrong is not null) throw new AssertFailedException(wrong.ToString());
    }

    [TestMethod] public void JsonThatCanBeReadCanBeUsed() => Alone(() => {
        static string Nested(int deep) => string.Concat(Enumerable.Repeat("{\"a\": [", deep / 2)) + "1" + string.Concat(Enumerable.Repeat("]}", deep / 2));
        Assert.ThrowsException<InsufficientExecutionStackException>(() => PyJson.Parse(Nested(1_000_000)));
        int deepest = 0;
        for (int deep = 200; deep < 10_000; deep += 200)
            try {
                PyJson.Parse(Nested(deep));
                deepest = deep;
            } catch (InsufficientExecutionStackException) {
                break;
            }
        var x = PyJson.Parse(Nested(deepest));
        Assert.IsTrue(HostText.Same(x, x!.DeepClone()));
        Assert.IsTrue(DeskEx.Same(x, x.DeepClone()));
        Assert.AreEqual(Nested(deepest), PyJson.Write(x));
        Assert.IsTrue(Left.Str(x).Length > deepest);
    });

    /// <summary>A page may nest its parts as deep as it likes.</summary>
    [TestMethod] public void AWindowNestedTooDeepIsAnError() => Alone(() => {
        IUIAutomationElement? at = null;
        for (int i = 0; i < 20_000; i++) {
            var kid = at;
            var kids = Fake.Of<IUIAutomationElementArray>((m, _) => m == "Length" ? 1 : kid);
            at = Fake.Of<IUIAutomationElement>((m, a) => m switch {
                "CachedBoundingRectangle" => new Rect(0, 0, 9, 9),
                "GetCachedChildren" => kid is null ? null : kids,
                "GetCachedPropertyValue" => (int)a[0]! switch { 30005 => "组", 30004 => "组", 30003 => 50026, 30019 => false, _ => null },
                _ => null,
            });
        }
        var request = Fake.Of<IUIAutomationCacheRequest>((_, _) => null);
        var uia = Fake.Of<IUIAutomation>((m, _) => m switch {
            "CreateCacheRequest" => request, "ControlViewCondition" => (nint)0, "ElementFromHandleBuildCache" => at, _ => null,
        });
        Assert.ThrowsException<InsufficientExecutionStackException>(() => new Deep(uia).Read());
    });

    sealed class Deep(IUIAutomation uia) : WindowReader(uia, 1, "") {
        public override List<nint> Tops() => [1];
        public override bool Ahead(nint h) => true;
        internal override nint Foreground() => 1;
    }
}
