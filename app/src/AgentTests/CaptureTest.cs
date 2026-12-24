using System.Runtime.InteropServices;
using SightPilot.Agent.Desktop;

namespace SightPilot.AgentTests;

/// <summary>CoverTest of test_view.py: what the pictures show of password fields. The window, 1, is at (100, 50) and all white,
/// and so is its dialog, 7.</summary>
[TestClass] public class CaptureTest {
    static readonly Rect Frame = new(100, 50, 300, 150);

    /// <summary>A field at a place on screen.</summary>
    sealed class Placed {
        public Placed(bool password, Rect at, nint window = 1, string name = "密码", params Placed[] kids) {
            var inside = Fake.Of<IUIAutomationElementArray>((m, a) => m == "Length" ? kids.Length : kids[(int)a[0]!].Element);
            (At, Now, Window) = (at, at, window);
            Element = Fake.Of<IUIAutomationElement>((m, a) => {
                if (m == "CurrentBoundingRectangle") {
                    a[0] = Now ?? default;
                    return Now is null ? unchecked((int)0x80040201) : 0;   // UIA_E_ELEMENTNOTAVAILABLE
                }
                if (m == "GetCachedChildren") return kids.Length > 0 ? inside : null;
                return m == "CachedBoundingRectangle" ? At : m != "GetCachedPropertyValue" ? null : (int)a[0]! switch {
                    30005 => name, 30004 => "编辑", 30003 => 50004, 30019 => password, 30022 => Away, _ => null,
                };
            });
        }

        public IUIAutomationElement Element { get; }
        /// <summary>Where a read finds it, and where it is by the time a picture is taken: null once it is gone.</summary>
        public Rect At { get; set; }
        public Rect? Now { get; set; }
        public nint Window { get; set; }
        public bool Away { get; init; }
    }

    /// <summary>The window with these fields in it. Nothing of it is on the real screen.</summary>
    sealed class Screen(IUIAutomation uia, HashSet<object>? secrets = null, nint window = 1) : WindowReader(uia, window, "lihua", secrets) {
        public List<Placed> Fields = [], Ever = [];
        public int Reads;
        public Rect At = Frame;
        public Action Meanwhile = () => { };

        public static Screen With(params Placed[] fields) => With(null, 1, fields);

        public static Screen With(HashSet<object>? secrets, nint window, params Placed[] fields) {
            Screen s = null!;
            var request = Fake.Of<IUIAutomationCacheRequest>((_, _) => null);
            var inside = Fake.Of<IUIAutomationElementArray>((m, a) => m == "Length" ? s.Fields.Count : s.Fields[(int)a[0]!].Element);
            var root = Fake.Of<IUIAutomationElement>((m, a) => m switch {
                "CachedBoundingRectangle" => new Rect(0, 0, 9, 9),
                "GetCachedChildren" => inside,
                "GetCachedPropertyValue" => (int)a[0]! switch { 30005 => "窗口", 30004 => "窗口", 30003 => 50032, 30019 => false, _ => null },
                _ => null,
            });
            var uia = Fake.Of<IUIAutomation>((m, a) => {
                if (m == "CreateCacheRequest") return request;
                if (m == "ControlViewCondition") return (nint)0;
                if (m != "ElementFromHandleBuildCache") return null;
                if ((nint)a[0]! != window) throw new COMException();
                s.Reads++;
                s.Ever.AddRange(s.Fields);
                return root;
            });
            s = new Screen(uia, secrets, window);
            s.Fields.AddRange(fields);
            s.Read();
            return s;
        }

        public override List<nint> Tops() => [1, 7];
        internal override Rect FrameRect(nint h) => At;
        internal override nint RootOf(Node n) => Ever.Find(f => f.Element == n.Element)?.Window ?? 0;

        internal override (Picture, Rect) Shoot(nint h) {
            Meanwhile();
            var white = new byte[200 * 100 * 4];
            Array.Fill(white, (byte)255);
            return (new(200, 100, white), At);
        }

        /// <summary>The part of the picture that is not white any more; null: none.</summary>
        public Rect? Black(nint popup = 0) {
            var img = Capture(popup).Image;
            int l = img.Width, t = img.Height, r = 0, b = 0;
            for (int y = 0; y < img.Height; y++)
                for (int x = 0; x < img.Width; x++)
                    if (img.Data.AsSpan((y * img.Width + x) * 4, 3).ContainsAnyExcept((byte)255)) (l, t, r, b) = (Math.Min(l, x), Math.Min(t, y), Math.Max(r, x + 1), Math.Max(b, y + 1));
            return r == 0 ? null : new(l, t, r, b);
        }
    }

    static void Check(Screen s, Rect? black, int reads) => Assert.AreEqual((black, reads), (s.Black(), s.Reads));

    [TestMethod] public void APasswordFieldIsPaintedOver() =>
        Check(Screen.With(new Placed(true, new(120, 60, 220, 90)), new Placed(false, new(120, 100, 220, 130), name: "邮箱")), new(20, 10, 120, 40), 1);

    [TestMethod] public void OneNamedAfterTheUserIsPaintedOverToo() {
        Placed inside = new(false, new(0, 0, 9, 9), 1, "LiHua 的账户", new Placed(true, new(120, 60, 220, 90)), new Placed(false, new(120, 100, 220, 130), name: "邮箱"));
        foreach (var field in (Placed[])[new(true, new(120, 60, 220, 90), name: "lihua 的密码"), inside]) {
            var s = Screen.With(field);
            Assert.AreEqual("窗口", s.Read().Single().Name);
            Assert.AreEqual(new Rect(20, 10, 120, 40), s.Black());
            s.Fields.Clear();
            s.Read();
            Assert.IsNull(s.Black());   // the page is left
        }
    }

    [TestMethod] public void OneNamedAfterTheUserThatMovedIsLookedForAgain() {
        Placed old = new(true, new(120, 60, 220, 90), name: "lihua 的密码"), next = new(true, new(120, 80, 220, 110), name: "lihua 的密码");
        var s = Screen.With(old);
        (s.Fields[0], old.Now) = (next, null);
        Assert.AreEqual((new Rect(20, 30, 120, 60), 2), (s.Black()!.Value, s.Reads));
    }

    [TestMethod] public void WhatIsOutOfSightUnderTheNameOfTheUserDoesNoHarm() {
        Rect any = new(0, 0, 9, 9);
        var s = Screen.With(new Placed(false, any, 1, "lihua", new Placed(false, any, 1, "组", new Placed(false, any, name: "看不见") { Away = true }, new Placed(true, new(120, 60, 220, 90)))));
        Assert.AreEqual("窗口", s.Read().Single().Name);
        Assert.AreEqual(new Rect(20, 10, 120, 40), s.Black());
    }

    [TestMethod] public void OneThatMovedOrIsGoneIsLookedForAgain() {
        Placed old = new(true, new(120, 60, 220, 90)), next = new(true, new(120, 80, 220, 110)), shown = new(false, new(120, 60, 220, 90));
        var s = Screen.With(old);
        s.Fields = [next];
        old.Now = next.Now;
        Check(s, new(20, 30, 120, 60), 1);   // still there, as after a scroll
        old.Now = new(120, 80, 130, 110);
        Check(s, new(20, 30, 120, 60), 2);
        (s.Fields, next.Now) = ([shown], null);   // shown, and another control by now
        Check(s, new(20, 10, 120, 40), 3);
        (shown.Now, s.Fields) = (null, []);   // the page is left
        Check(s, null, 4);
        Check(s, null, 4);
    }

    [TestMethod] public void OneThatMovesWhileThePictureIsTakenIsCoveredAtBothPlaces() {
        var field = new Placed(true, new(120, 60, 220, 90));
        var s = Screen.With(field);
        s.Meanwhile = () => field.Now = field.At = new(120, 70, 220, 100);
        Assert.AreEqual(new Rect(20, 10, 120, 50), s.Black());
    }

    [TestMethod] public void AWindowBeingMovedIsTakenAgainOrNotShown() {
        var field = new Placed(true, new(120, 60, 220, 90));
        var s = Screen.With(field);
        int moves = 1;
        s.Meanwhile = () => {
            if (moves-- <= 0) return;
            s.At = s.At with { Left = s.At.Left + 15, Right = s.At.Right + 15 };
            field.Now = new(s.At.Left + 20, 60, s.At.Left + 120, 90);
        };
        Assert.AreEqual(new Rect(20, 10, 120, 40), s.Black());   // it stopped
        moves = 99;
        Assert.AreEqual(new Rect(0, 0, 200, 100), s.Black());
        (s.Fields, field.Now) = ([], null);   // none in it: moving does not matter
        Assert.IsNull(s.Black());
    }

    [TestMethod] public void OneInADialogIsPaintedOverThere() {
        var field = new Placed(true, new(120, 60, 220, 90), 7);
        var s = Screen.With(field);
        Assert.AreEqual((null, new Rect(20, 10, 120, 40)), (s.Black(), s.Black(7)));
        field.Window = 99;   // not a window that pictures are taken of: part of the main one, then
        Assert.AreEqual((new Rect(20, 10, 120, 40), null), (s.Black(), s.Black(7)));
    }

    [TestMethod] public void SmallAndCutOffOnesDoNotBreakThePicture() =>
        Assert.AreEqual(new Rect(0, 10, 200, 100), Screen.With(
            new Placed(true, new(120, 60, 122, 61)), new Placed(true, new(90, 140, 400, 170)), new Placed(true, new(0, 0, 0, 0))).Black());

    [TestMethod] public void TheFieldIsLabelled() {
        var img = Screen.With(new Placed(true, new(120, 60, 220, 90))).Capture().Image;   // 18 pixels high, so 54 wide
        bool Lit(int l, int r) => Enumerable.Range(10, 30).Any(y => Enumerable.Range(l, r - l).Any(x => img.Data[(y * 200 + x) * 4] > 128));
        Assert.IsTrue(Lit(43, 61) && Lit(61, 79) && Lit(79, 97) && !Lit(20, 42) && !Lit(98, 120));
    }

    /// <summary>What windows.py does with the set of its base: test_password_fields_are_known_beyond_a_task, and the last case of
    /// test_other_fields_are_not_taken_for_the_password_field.</summary>
    [TestMethod] public void PasswordFieldsAreKnownToAllReadersThatShareTheSet() {
        Rect hidden = new(120, 60, 220, 90), at = new(120, 80, 220, 110);
        HashSet<object> secrets = [];
        Screen.With(secrets, 1, new Placed(true, hidden));
        Assert.AreEqual(new Rect(20, 30, 120, 60), Screen.With(secrets, 1, new Placed(false, at)).Black());
        Assert.IsNull(Screen.With(secrets, 2, new Placed(false, at)).Black());   // of the same name, but in another window
        Assert.IsNull(Screen.With(new Placed(false, at)).Black());
    }

    /// <summary>img.crop((0, 0, 3, 2)).resize((5, 3), Image.BILINEAR) of Pillow 13.</summary>
    [TestMethod] public void AWindowThatDrawsItselfSmallerIsEnlargedAsWithPillow() {
        var from = new Picture(4, 3, [.. Enumerable.Range(0, 48).Select(i => (byte)(i * i * 37 % 256))]);
        var to = WindowReader.Enlarged(from, 3, 2, 5, 3);
        Assert.AreEqual((5, 3), (to.Width, to.Height));
        CollectionAssert.AreEqual((int[])[
            0, 37, 148, 32, 85, 110, 80, 157, 52, 70, 171, 90, 64, 181, 116,
            0, 117, 180, 58, 140, 168, 144, 173, 148, 96, 149, 148, 64, 133, 148,
            0, 197, 212, 83, 194, 225, 208, 189, 244, 122, 127, 206, 64, 85, 180,
        ], to.Data.Where((_, i) => i % 4 < 3).Select(v => (int)v).ToArray());
    }
}
