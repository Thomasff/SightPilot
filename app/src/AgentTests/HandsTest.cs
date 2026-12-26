using System.Text.Json.Nodes;
using SightPilot.Agent;
using SightPilot.Agent.Desktop;

namespace SightPilot.AgentTests;

/// <summary>hands.py has no tests of its own in Python but those with real input. Here nothing is hooked: the hook procedures are
/// given what Windows would give them.</summary>
[TestClass] public class HandsTest {
    /// <summary>touches() of golden_desk.py: for each event whether it was kept, what was told, and whether we are to halt.</summary>
    internal static JsonArray Touches(JsonArray q) {
        var made = new JsonArray();
        bool? mine = (bool?)q[3];
        var halt = new Halt { Dragging = (bool)q[4]! };
        Loop.Run(async () => {
            JsonArray told = [];
            var h = new Hands(Loop.Here, halt, (kind, info) => told.Add(new JsonArray(kind, info.At is { } p ? new JsonArray(p.X, p.Y) : info.Key, halt.On)), () => told.Add("stop"),
                (bool)q[2]! ? () => told.Add("go") : null, p => mine is bool m && p is null == m) { Scale = _ => double.PositiveInfinity };   // in Python moving the mouse is no touch
            foreach (var each in q[1]!.AsArray().Select(e => e!.AsArray())) {
                halt.Clear();
                told = [];
                nuint extra = (bool)each[3]! ? Input.Ours : 0;
                bool kept = false;
                if ((bool)each[0]!) kept = h.Key((int)each[1]!, (int)each[2]!, extra);
                else h.Mouse((int)each[1]!, new((int)each[2]![0]!, (int)each[2]![1]!), extra);
                Assert.AreEqual(0, told.Count);   // on the loop, not in the hook
                var next = new TaskCompletionSource();
                Loop.Here.Soon(next.SetResult);
                await next.Task;
                made.Add(new JsonArray(kept, told, halt.On));
            }
        });
        return made;
    }

    [TestMethod] public void EscTwiceStopsAndOurOwnInputIsNoTouch() {
        var halt = new Halt();
        int touched = 0, stopped = 0;
        Loop.Run(async () => {
            var h = new Hands(Loop.Here, halt, (_, _) => touched++, () => stopped++);
            async Task Told() {
                var next = new TaskCompletionSource();
                Loop.Here.Soon(next.SetResult);
                await next.Task;
            }
            h.Key(0x100, 0x1B, Input.Ours);
            h.Key(0x100, 0x1B, Input.Ours);
            h.Mouse(0x201, new(1, 2), Input.Ours);
            await Told();
            Assert.AreEqual((0, 0, false), (touched, stopped, halt.On));
            h.Key(0x100, 0x1B, 0);
            Assert.IsTrue(halt.On);   // before the loop hears of it
            await Told();
            Assert.AreEqual((1, 0), (touched, stopped));
            await Task.Delay(700);   // too late for the second
            h.Key(0x100, 0x1B, 0);
            await Told();
            Assert.AreEqual((2, 0), (touched, stopped));
            h.Key(0x100, 0x1B, 0);
            await Told();
            Assert.AreEqual((3, 1), (touched, stopped));
        });
    }

    /// <summary>What is told when the mouse goes through these points, null for a rest.</summary>
    static string Moves(Spot?[] way, double scale = 1, Func<Spot, bool>? mine = null, bool dragging = false, int oursAt = -1, bool typing = false) {
        var halt = new Halt { Dragging = dragging, Typing = typing };
        List<string> told = [];
        Loop.Run(async () => {
            var h = new Hands(Loop.Here, halt, (kind, info) => told.Add($"{kind}{info.At}"), () => { }, null, p => p is { } at && mine?.Invoke(at) is true) { Scale = _ => scale };
            for (int i = 0; i < way.Length; i++) {
                if (way[i] is not { } at) await Task.Delay(700);
                else h.Mouse(0x200, at, i == oursAt ? Input.Ours : 0);
            }
            var next = new TaskCompletionSource();
            Loop.Here.Soon(next.SetResult);
            await next.Task;
        });
        Assert.AreEqual(told.Count > 0, halt.On);
        return string.Join(' ', told);
    }

    static Spot?[] Line(params int[] xs) => [.. xs.Select(x => (Spot?)new Spot(x, 0))];

    [TestMethod] public void MovingTheMouseFarIsATouch() {
        Assert.AreEqual("移动鼠标", Moves(Line(0, 15, 30, 45)));
        Assert.AreEqual("移动鼠标", Moves([new(0, 0), new(-30, -30)]));   // any way, on any screen
        Assert.AreEqual("移动鼠标", Moves(Line(0, 45, 60, 90)));   // not for every report of the mouse
    }

    [TestMethod] public void ItIsToldAsLongAsItGoesOn() {
        var halt = new Halt();
        int told = 0;
        Loop.Run(async () => {
            var h = new Hands(Loop.Here, halt, (_, _) => told++, () => { }) { Scale = _ => 1 };
            h.Mouse(0x200, new(0, 0), 0);
            h.Mouse(0x200, new(50, 0), 0);
            for (int i = 0; i < 4; i++) {   // to and fro, never far
                await Task.Delay(150);
                h.Mouse(0x200, new(i % 2 == 0 ? 60 : 50, 0), 0);
            }
            await Task.Delay(30);
            Assert.AreEqual(5, told);
            for (int i = 0; i < 4; i++) {   // it only trembles
                await Task.Delay(150);
                h.Mouse(0x200, new(51 + i % 2, 0), 0);
            }
            await Task.Delay(30);
            Assert.AreEqual(5, told);
        });
    }

    [TestMethod] public void ALittleIsNone() {
        Assert.AreEqual("", Moves(Line(0, 15, 30, 39)));
        Assert.AreEqual("", Moves(Line(0, 30, 0, 30, 0, 30)));   // to and fro on the spot
        Assert.AreEqual("", Moves([.. Line(0, 30), null, .. Line(60, 90)]));   // a rest in between: starts over
        Assert.AreEqual("", Moves(Line(0, 45, 70), scale: 2));   // the same way on a finer screen
        Assert.AreEqual("移动鼠标", Moves(Line(0, 45, 85), scale: 2));
    }

    [TestMethod] public void OurOwnClickMovesItNoLessFar() {
        Assert.AreEqual("", Moves(Line(0, 500, 510), oursAt: 1));   // from where we put it
        Assert.AreEqual("移动鼠标", Moves(Line(0, 500, 510, 555), oursAt: 1));
    }

    [TestMethod] public void OverTheAssistantItself() {
        Assert.AreEqual("", Moves(Line(0, 50, 100, 150), mine: _ => true));
        Assert.AreEqual("移动鼠标", Moves(Line(0, 50, 100, 150), mine: at => at.X < 120));
    }

    /// <summary>The mouse has to leave the button that lets us go on, and we may click meanwhile.</summary>
    [TestMethod] public void LeavingWhatTheyClickedInTheAssistant() {
        foreach (int rest in (int[])[0, 700]) {
            var halt = new Halt();
            List<string> told = [];
            Loop.Run(async () => {
                var h = new Hands(Loop.Here, halt, (kind, _) => told.Add(kind), () => { }, null, p => p is { X: < 100 }) { Scale = _ => 1 };
                h.Mouse(0x200, new(90, 0), 0);
                h.Mouse(0x201, new(90, 0), 0);
                h.Mouse(0x202, new(90, 0), 0);
                h.Mouse(0x200, new(150, 0), 0);
                h.Mouse(0x200, new(500, 500), Input.Ours);
                h.Mouse(0x200, new(505, 500), 0);
                h.Mouse(0x200, new(600, 500), 0);
                await Task.Delay(rest);
                Assert.IsFalse(halt.On);
                h.Mouse(0x200, new(605, 500), 0);
                h.Mouse(0x200, new(700, 500), 0);
                await Task.Delay(30);
            });
            Assert.AreEqual(rest > 0 ? "移动鼠标" : "", string.Join(' ', told));
        }
    }

    [TestMethod] public void AClickElsewhereEndsTheLeaving() {
        List<string> told = [];
        Loop.Run(async () => {
            var h = new Hands(Loop.Here, new(), (kind, _) => told.Add(kind), () => { }, null, p => p is { X: < 100 }) { Scale = _ => 1 };
            h.Mouse(0x201, new(90, 0), 0);
            h.Mouse(0x200, new(300, 0), 0);
            h.Mouse(0x201, new(300, 0), 0);
            h.Mouse(0x200, new(400, 0), 0);
            await Task.Delay(30);
        });
        Assert.AreEqual("单击 移动鼠标", string.Join(' ', told));
    }

    [TestMethod] public void WhileATextIsTypedNoMoveIs() => Assert.AreEqual("", Moves(Line(0, 45, 90, 200), typing: true));

    [TestMethod] public void DuringADragOfOursAnyMoveIs() =>
        Assert.AreEqual("拖动时移动鼠标", Moves(Line(0, 1, 2), dragging: true));   // once: it is stopped

    /// <summary>Python prints what goes wrong in a hook and goes on. Here it would end the program.</summary>
    [TestMethod] public unsafe void AnErrorInAHookEndsNothing() => Loop.Run(() => {
        var halt = new Halt();
        var h = new Hands(Loop.Here, halt, (_, _) => { }, () => { }, null, _ => throw new InvalidOperationException("just a test"));
        long* info = stackalloc long[4];   // the key 0, or the point 0, 0, of the user's
        new Span<long>(info, 4).Clear();
        Assert.AreEqual((0, 0, false), (h.OnKey(0, 0x100, (nint)info), h.OnMouse(0, 0x201, (nint)info), halt.On));
        return Task.CompletedTask;
    });

    [TestMethod] public void ClosedBeforeItStartedIsNoError() => Loop.Run(() => {
        new Hands(Loop.Here, new Halt(), (_, _) => { }, () => { }).Dispose();
        return Task.CompletedTask;
    });
}
