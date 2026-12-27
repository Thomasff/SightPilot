using System.Text.Json.Nodes;

namespace SightPilot.Shell;

/// <summary>Checks what can be checked without a desktop: judging keys, working out places, reading colours.</summary>
static class SelfTest {
    static int failed, passed;

    static void Is(string what, object? got, object? wanted) {
        if (Equals(got, wanted)) {
            passed++;
            return;
        }
        failed++;
        Console.WriteLine($"FAILED {what}: got {got}, wanted {wanted}");
    }

    public static int Run() {
        Taps();
        Escs();
        Holding();
        Combos();
        Places();
        Installed();
        AtStartup();
        Bubbles();
        Colours();
        Paths();
        InFront();
        Boxes();
        Staying();
        WhoseInput();
        Addresses();
        FilesNamed();
        Triangle();
        Console.WriteLine($"{passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }

    // "L+0 L-80" is the left key down at 0 and up at 80; R the right one, X another key, M a mouse button, and a
    // trailing ! a press while something else is down. Returns when it fired.
    static string Play(string keys) {
        var t = new DoubleTap(Keys.LControlKey, Keys.RControlKey);
        var fired = new List<string>();
        foreach (string k in keys.Split(' ')) {
            bool alone = !k.EndsWith('!');
            uint time = uint.Parse(k[2..].TrimEnd('!'));
            if (k[0] == 'M') t.Reset();
            else if (t.Key(k[0] switch { 'L' => Keys.LControlKey, 'R' => Keys.RControlKey, _ => Keys.C }, k[1] == '+', alone, time)) fired.Add(k[2..]);
        }
        return string.Join(",", fired);
    }

    static void Installed() {
        var at = Shell.Places.Find(@"C:\none\SightPilot", false);
        Is("web beside the program", at.Web, @"C:\none\SightPilot\web");
        Is("no repository", at.Root, null);
        foreach (string own in new[] { at.Home, at.Voice }) Is("apart from the program", own.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), true);
    }

    static void AtStartup() {
        const string ours = "\"C:\\some where\\SightPilot.exe\" --startup";
        string State(string? run, params byte[] approved) => Startup.Judge(run, approved.Length > 0 ? approved : null, ours);
        Is("not at startup", State(null), "off");
        Is("at startup", State(ours), "on");
        Is("in other letters", State(ours.ToLowerInvariant()), "on");
        Is("another copy", State("\"D:\\SightPilot.exe\" --startup"), "off");
        Is("left on in Task Manager", State(ours, 2, 0, 0), "on");
        Is("turned off in Task Manager", State(ours, 3, 0, 0), "blocked");
        Is("turned off there, then here", State(null, 3, 0, 0), "off");
    }

    static void Taps() {
        Is("double tap", Play("L+0 L-80 L+200 L-280"), "280");
        Is("right key", Play("R+0 R-80 R+200 R-280"), "280");
        Is("left then right", Play("L+0 L-80 R+200 R-280"), "280");
        Is("one tap", Play("L+0 L-80"), "");
        Is("too far apart", Play("L+0 L-80 L+700 L-780"), "");
        Is("the late second starts again", Play("L+0 L-80 L+700 L-780 L+900 L-980"), "980");
        Is("three taps fire once", Play("L+0 L-50 L+150 L-200 L+300 L-350"), "200");
        Is("four taps fire twice", Play("L+0 L-50 L+150 L-200 L+300 L-350 L+450 L-500"), "200,500");
        Is("held and repeating", Play("L+0 L+500 L+530 L+560 L-600"), "");
        Is("held, then one tap", Play("L+0 L+500 L+530 L-600 L+700 L-750"), "");
        Is("a tap, then held", Play("L+0 L-80 L+200 L+700 L-900"), "");
        Is("Ctrl+C twice", Play("L+0 X+50 X-90 L-120 L+200 X+250 X-290 L-320"), "");
        Is("a tap, then Ctrl+C", Play("L+0 L-80 L+200 X+250 X-290 L-320"), "");
        Is("Ctrl+C, then a tap", Play("L+0 X+50 X-90 L-120 L+200 L-280"), "");
        Is("a key between", Play("L+0 L-80 X+120 X-150 L+200 L-280"), "");
        Is("Ctrl+click twice", Play("L+0 M+50 L-120 L+200 M+250 L-320"), "");
        Is("a click between", Play("L+0 L-80 M+120 L+200 L-280"), "");
        Is("still held and repeating after a click", Play("L+0 M+100 L+500 L+530 L-560 L+650 L-700"), "");
        Is("while another key is down", Play("L+0! L-80 L+200! L-280"), "");
        Is("both sides together", Play("L+0 R+30 L-80 R-90 L+200 L-280"), "");
        Is("the clock wraps around", Play("L+4294967200 L-4294967280 L+100 L-180"), "180");
    }

    // As in Play, with T for the time being up. Returns every change in order.
    static string Hold(string keys) {
        var h = new HeldKey(Keys.RControlKey);
        return string.Join(" ", keys.Split(' ').Select(k => k[0] switch {
            'T' => h.Due() ? "Start" : "None",
            'M' => h.Spoil().ToString(),
            _ => h.Key(k[0] switch { 'R' => Keys.RControlKey, 'L' => Keys.LControlKey, _ => Keys.C }, k[1] == '+', !k.EndsWith('!')).ToString(),
        }).Where(c => c != "None"));
    }

    // Both together, as in Hotkeys: the second press of a double tap may be held to talk as well.
    static string Second(string keys) {
        var t = new DoubleTap(Keys.LControlKey, Keys.RControlKey);
        var h = new HeldKey(Keys.RControlKey);
        var all = new List<string>();
        foreach (string k in keys.Split(' ')) {
            if (k == "T") {
                if (h.Due()) all.Add("Start");
                continue;
            }
            if (k[0] == 'M') t.Reset();
            var key = k[0] switch { 'L' => Keys.LControlKey, 'R' => Keys.RControlKey, _ => Keys.C };
            if (k[0] != 'M' && t.Key(key, k[1] == '+', true, uint.Parse(k[2..]))) all.Add("Call");
            var change = k[0] == 'M' ? h.Spoil() : h.Key(key, k[1] == '+', true, t.Second);
            if (change != HeldKey.Change.None) all.Add(change.ToString());
        }
        return string.Join(" ", all);
    }

    static void Holding() {
        Is("a tap, then held to talk", Second("L+0 L-80 L+200 T L+700 L-900"), "Wait Start End");
        Is("a double tap does not talk", Second("L+0 L-80 L+200 L-280 T"), "Wait Call Forget");
        Is("the first press held", Second("L+0 T L-600"), "");
        Is("held too long after the tap", Second("L+0 L-80 L+700 T L-1200"), "");
        Is("a tap, then Ctrl+C", Second("L+0 L-80 L+200 X+250 T X-290 L-320"), "Wait Forget");
        Is("a tap, then Ctrl+click", Second("L+0 L-80 L+200 M+250 T L+700 L-900"), "Wait Forget");
        Is("another key while talking after a tap", Second("L+0 L-80 L+200 T X+700 X-750 L-900"), "Wait Start Cancel");
        Is("the right key after a tap", Second("L+0 L-80 R+200 T R-900"), "Wait Start End");
        Is("no call after talking", Second("L+0 L-80 L+200 T L-900 L+1000 L-1080"), "Wait Start End");
        Is("held and let go", Hold("R+ T R-"), "Wait Start End");
        Is("held and repeating", Hold("R+ R+ T R+ R+ R-"), "Wait Start End");
        Is("a tap", Hold("R+ R- T"), "Wait Forget");
        Is("right Ctrl+C", Hold("R+ X+ X- T R-"), "Wait Forget");
        Is("right Ctrl+click", Hold("R+ M T R-"), "Wait Forget");
        Is("another key while talking", Hold("R+ T X+ X- R-"), "Wait Start Cancel");
        Is("after another key", Hold("R+! T R-"), "");
        Is("the left key", Hold("L+ T L-"), "");
        Is("again after a cancel", Hold("R+ T X+ X- R- R+ T R-"), "Wait Start Cancel Wait Start End");
    }

    static void Escs() {
        static string Play(params (Keys key, bool down, uint time)[] keys) {
            var e = new DoubleEsc();
            return string.Join(",", keys.Where(k => e.Key(k.key, k.down, k.time)).Select(k => k.time));
        }
        const Keys E = Keys.Escape;
        Is("Esc Esc", Play((E, true, 0), (E, false, 60), (E, true, 300), (E, false, 360)), "300");
        Is("slow Esc Esc", Play((E, true, 0), (E, false, 60), (E, true, 700), (E, false, 760)), "");
        Is("Esc held", Play((E, true, 0), (E, true, 500), (E, true, 530), (E, false, 560)), "");
        Is("Esc, a letter, Esc", Play((E, true, 0), (E, false, 60), (Keys.A, true, 100), (Keys.A, false, 140), (E, true, 300)), "");
        Is("the third Esc starts again", Play((E, true, 0), (E, false, 50), (E, true, 200), (E, false, 250), (E, true, 400), (E, false, 450), (E, true, 600)), "200,600");
    }

    static void Combos() {
        Is("a letter", Combo.Parse("Ctrl+Alt+K"), new Combo(3, Keys.K));
        Is("space", Combo.Parse("Ctrl+Shift+Space"), new Combo(6, Keys.Space));
        Is("a digit", Combo.Parse("Alt+1"), new Combo(1, Keys.D1));
        Is("a function key", Combo.Parse("Ctrl+F12"), new Combo(2, Keys.F12));
        Is("an arrow", Combo.Parse("Alt+Up"), new Combo(1, Keys.Up));
        Is("paging", Combo.Parse("Ctrl+PageDown"), new Combo(2, Keys.PageDown));
        foreach (string bad in (string[])["Ctrl+Alt", "Ctrl+A+B", "Ctrl+Hello", "Ctrl+65", "Ctrl+", ""]) Is("no combination: " + bad, Combo.Parse(bad), null);
    }

    static void Places() {
        var work = new Rectangle(0, 0, 2560, 1528);
        static JsonObject At(string at) => new() { ["at"] = at };
        static JsonObject Custom(double x, double y) => new() { ["at"] = "custom", ["x"] = x, ["y"] = y };
        Is("top", Placement.Of(At("top"), 1200, work), new Placement(new(680, 0, 1200, 1528), true, 0, 1200));
        Is("top left", Placement.Of(At("top-left"), 1200, work), new Placement(new(-600, 0, 1200, 1528), true, 600, 1200));
        Is("bottom right", Placement.Of(At("bottom-right"), 1200, work), new Placement(new(1960, 0, 1200, 1528), false, 0, 600));
        Is("part of the way down", Placement.Of(Custom(0.1, 0.3), 1200, work), new Placement(new(-344, 458, 1200, 1070), true, 344, 1200));
        Is("a screen to the left", Placement.Of(At("top-right"), 1200, new(-1920, 100, 1920, 1000)), new Placement(new(-600, 100, 1200, 1000), true, 0, 600));

        // The middle of the small bar is 117 from the left of what is shown, however wide that is.
        foreach (var (name, bounds, down) in new[] {
            ("upper half", new Rectangle(300, 200, 780, 72), true), ("lower half", new Rectangle(300, 1300, 780, 72), false),
            ("against the bottom", new Rectangle(1780, 1456, 780, 72), false),
        }) {
            var p = Placement.Of(Placement.Dropped(bounds, true, 72, 117, work), 1200, work);
            int edge = down ? p.Bounds.Top - bounds.Top : p.Bounds.Bottom - bounds.Bottom;
            Is("dropped in the " + name, (Math.Abs(p.Bounds.X + 600 - bounds.X - 117) <= 1, Math.Abs(edge) <= 1, p.Down), (true, true, down));
        }
        var open = Placement.Of(Placement.Dropped(new(300, 900, 780, 600), false, 72, 117, work), 1200, work);
        Is("dropped with its panel open upwards", (open.Down, Math.Abs(open.Bounds.Bottom - 1500) <= 1), (false, true));
        var middle = Placement.Of(Placement.Dropped(new(300, 735, 780, 72), true, 72, 117, work), 1200, work);
        Is("dropped across the middle", (middle.Bounds.Top >= 0, middle.Bounds.Bottom <= 1528), (true, true));

        static Rectangle? Beside(Rectangle other, Rectangle? r = null) => Placement.Beside(r ?? new(700, 200, 1100, 1100), other, new(660, 720), new(0, 0, 2560, 1528), 12);
        Is("not in the way", Beside(new(100, 100, 500, 800)), new Rectangle(700, 200, 1100, 1100));
        Is("pushed aside", Beside(new(600, 300, 480, 800)), new Rectangle(1092, 200, 1100, 1100));
        Is("to the roomier side", Beside(new(1500, 300, 480, 800)), new Rectangle(388, 200, 1100, 1100));
        Is("made narrower", Beside(new(1000, 300, 600, 800)), new Rectangle(0, 200, 988, 1100));
        Is("no room beside it", Beside(new(300, 0, 2000, 1528)), null);
        Is("above a low one", Beside(new(0, 900, 2560, 628)), new Rectangle(700, 0, 1100, 888));
    }

    static void Bubbles() {
        var work = new Rectangle(0, 0, 2560, 1528);
        var size = new Size(300, 60);
        void Check(string what, Rectangle target, params Rectangle[] others) {
            var b = MarkLayout.Bubble(size, [target], work, others, 12);
            Is(what + ": on screen", work.Contains(b), true);
            Is(what + ": target free", b.IntersectsWith(target), false);
            Is(what + ": others free", others.Any(b.IntersectsWith), false);
        }
        Check("in the middle", new(1000, 700, 200, 50));
        Check("in the top left corner", new(0, 0, 100, 40));
        Check("in the bottom right corner", new(2460, 1488, 100, 40));
        Check("along the bottom", new(0, 1400, 2560, 128));
        Check("with a neighbour below", new(1000, 700, 200, 50), new Rectangle(950, 760, 300, 60));
        Check("with neighbours below and above", new(1000, 700, 200, 50), new(900, 760, 400, 60), new(900, 620, 400, 60));
        void Grows(string what, Rectangle target, MarkLayout.Side side) {
            var most = new Size(346, 98);
            Is(what + ": side", MarkLayout.SideFor(most, [target], work, [], 12), side);
            var all = Enumerable.Range(1, 10).Select(i => MarkLayout.Growing(new(34 * i, 9 * i), side, [target], work, 12)).ToList();
            Is(what + ": on screen and off the target", all.All(r => work.Contains(r) && !r.IntersectsWith(target)), true);
            Is(what + ": its corner stays", all.Select(r => (r.X, side == MarkLayout.Side.Above ? r.Bottom : r.Y)).Distinct().Count(), 1);
        }
        Grows("grows below", new(1000, 700, 200, 50), MarkLayout.Side.Below);
        Grows("grows above", new(1000, 1470, 200, 50), MarkLayout.Side.Above);
        Grows("grows beside", new(0, 0, 900, 1528), MarkLayout.Side.Right);
        Is("a target as big as the screen", work.Contains(MarkLayout.Bubble(size, [work], work, [], 12)), true);
    }

    static void Colours() {
        Is("#rrggbb", MarkStyle.Colour("#1f6feb"), Color.FromArgb(0x1f, 0x6f, 0xeb));
        Is("#rgb", MarkStyle.Colour("#f80"), Color.FromArgb(0xff, 0x88, 0));
        Is("#rrggbbaa", MarkStyle.Colour("#11223380"), Color.FromArgb(0x11, 0x22, 0x33));
        Is("a name", MarkStyle.Colour("orange"), Color.FromArgb(255, 165, 0));
        foreach (string bad in (string[])["", "#12", "#gggggg", "好看的蓝", "url(x)", "12"]) Is("not a colour: " + bad, MarkStyle.Colour(bad), null);
        var given = MarkStyle.For(null, Color.FromArgb(0xff, 0xe0, 0x66));
        Is("dark words on yellow", given.Ink.GetBrightness() < 0.3, true);
        Is("words given alone stay readable", MarkStyle.Contrast(MarkStyle.For(Color.Blue, null).Back, Color.Blue) >= 3, true);
    }

    static void Boxes() {
        var desktop = new Rectangle(0, 0, 2560, 1600);
        MarkSpec? Read(string json) => MarkSpec.Read(JsonNode.Parse(json)!.AsObject(), desktop);
        Is("far too large", Read("""{"id":"a","rect":[0,0,60000,60000]}""")?.Targets[0], desktop);
        Is("beyond integers", Read("""{"id":"a","rect":[-1e300,-1e300,1e300,1e300]}""")?.Targets[0], desktop);
        Is("half outside", Read("""{"id":"a","rect":[-100,10,50,60]}""")?.Targets[0], new Rectangle(0, 10, 50, 50));
        Is("back to front", Read("""{"id":"a","rect":[50,60,10,20]}""")?.Targets[0], new Rectangle(10, 20, 40, 40));
        Is("a point", Read("""{"id":"a","rect":[50,60,50,60]}""")?.Targets[0], new Rectangle(50, 60, 1, 1));
        Is("outside, no words", Read("""{"id":"a","rect":[9000,9000,9100,9100]}"""), null);
        Is("outside, words stay", Read("""{"id":"a","rect":[9000,9000,9100,9100],"text":"x"}""")?.Targets.Length, 0);
        var three = Read("""{"id":"a","boxes":[[0,0,9,9],[9000,0,9009,9],[20,0,29,9]]}""")!;
        var begun = Read("""{"id":"a","rect":[1,2,3,4],"text":"先","draft":true}""")!;
        Is("goes on", Read("""{"id":"a","rect":[1,2,3,4],"text":"先点"}""")!.GoesOn(begun), true);
        Is("goes on elsewhere", Read("""{"id":"a","rect":[1,2,3,5],"text":"先点"}""")!.GoesOn(begun), false);
        Is("one of three outside", (three.Targets.Length, string.Join(",", three.Numbers)), (2, "1,3"));
    }

    static void Staying() {
        Is("a few words", Reading.Time("点这里保存"), 8000);
        Is("40 characters", Reading.Time(new string('字', 40)), 15000);
        Is("a long answer", Reading.Time(new string('字', 400)), 60000);
        Is("English goes by words", Reading.Time(string.Join(" ", Enumerable.Repeat("word", 25))), 15000);
        Is("nothing said", Reading.Time(""), 8000);

        // Seconds until it is gone, in steps of 100 ms; it is whole at 1000.
        static double Gone(Func<int, bool> stay, Func<int, uint> input) {
            var r = new Reading("点这里保存", 1000);
            for (int t = 100; t <= 100_000; t += 100)
                if (r.Over(100, stay(t), input(t))) return t / 1000.0;
            return -1;
        }
        Is("read, then faded", Gone(_ => false, t => (uint)(1000 + t)), 9.0);
        Is("nobody there", Gone(_ => false, _ => 900), -1.0);
        Is("they come back after 20 s", Gone(_ => false, t => t < 20_000 ? 900u : 21_000u), 24.0);
        Is("the mouse on it from 5 s to 30 s", Gone(t => t is >= 5000 and < 30_000, t => (uint)(1000 + t)), 34.0);
        Is("the mouse on it as it fades", Gone(t => t is >= 8500 and < 10_000, t => (uint)(1000 + t)), 13.9);
        Is("needed", Gone(_ => true, t => (uint)(1000 + t)), -1.0);
        var late = new Reading("好", uint.MaxValue - 10);
        for (int i = 0; i < 80; i++) late.Over(100, false, 20);
        late.Over(500, false, 20);
        Is("half faded, the clock wrapped around", (int)late.Alpha, 127);
        late.Over(100, true, 20);
        Is("back at once", (int)late.Alpha, 255);
    }

    static void WhoseInput() {
        Is("a real key", Hotkeys.IsUsers(0), true);
        Is("another program's", Hotkeys.IsUsers(0x1234), true);
        Is("ours", Hotkeys.IsUsers(0x53505054), false);

        var p = new Presence();
        Is("without a task", p.Last(500), 500u);
        p.Begin(500);
        Is("a task began", p.Last(500), 500u);
        Is("we clicked", p.Last(900), 500u);
        p.Input(1000);
        Is("the user clicked, then we", p.Last(1500), 1000u);
        p.Begin(1500);
        Is("still the same task", p.Last(1500), 1000u);
        p.End(2000);
        Is("after it, nothing since", p.Last(1900), 1000u);
        Is("the user came back", p.Last(2500), 2500u);
        p.Begin(2500);
        Is("the next task", p.Last(2600), 2500u);
        p.End(3000);
        p.Begin(2900);
        Is("a task right after, our input last", p.Last(3100), 2500u);
    }

    static void Addresses() {
        foreach (string url in (string[])["https://github.com/Thomasff", "https://github.com/a/b/issues/new?title=1&body=2", "mailto:thomasstt@163.com", "mailto:thomasstt@163.com?subject=a&body=b",
            "ms-settings:privacy-microphone", "https://developer.microsoft.com/microsoft-edge/webview2/consumer/"])
            Is(url, Links.Allowed(url), true);
        foreach (string url in (string[])["", "github.com", "http://github.com/a", "https://github.com.evil.example/", "https://github.com@evil.example/", "https://me@github.com/",
            "https://github.com:444/", "https://evil.example/github.com", "mailto:other@163.com", "mailto:thomasstt@163.com,other@163.com?subject=a", @"C:\Windows\notepad.exe", "file:///c:/a.exe", "ms-settings:", "ms-settings:privacy-webcam", "https://developer.microsoft.com/"])
            Is(url, Links.Allowed(url), false);
    }

    static void Triangle() {
        Rectangle menu = new(500, 300, 216, 158), right = new(710, 306, 230, 158), left = new(276, 306, 230, 158);
        bool Heads(int x, int y, int toX, int toY, Rectangle to) => PopupMenu.Heads(new(x, y), new(toX, toY), to, menu);
        Is("to the last item", Heads(560, 330, 590, 345, right), true);
        Is("straight across", Heads(560, 330, 600, 330, right), true);
        Is("straight down", Heads(560, 330, 560, 350, right), false);
        Is("down and a little right", Heads(560, 330, 564, 350, right), false);
        Is("away", Heads(560, 330, 540, 340, right), false);
        Is("not at all", Heads(560, 330, 560, 330, right), false);
        Is("above the triangle", Heads(560, 440, 590, 380, right), false);
        Is("already there", Heads(700, 400, 714, 402, right), true);
        Is("to one at the left", Heads(640, 330, 600, 345, left), true);
        Is("away from one at the left", Heads(640, 330, 660, 345, left), false);
    }

    static void FilesNamed() {
        string dir = Directory.CreateTempSubdirectory("sightpilot-files").FullName;
        try {
            string At(string name) => Path.Combine(dir, name);
            foreach (string name in (string[])["报告 (1).docx", "a%20b.txt", "a c.txt", "plain", "run.py", "go.CMD"]) File.WriteAllText(At(name), "");
            string? Find(string path) {
                try {
                    return LocalFiles.Find(path);
                } catch (Core.UserError) {
                    return null;
                }
            }
            Is("a file", Find(At("报告 (1).docx")), At("报告 (1).docx"));
            Is("with other slashes", Find(At("报告 (1).docx").Replace('\\', '/')), At("报告 (1).docx"));
            Is("a folder", Find(dir), dir);
            Is("a folder with its slash", Find(dir + "/"), dir);
            Is("a drive", Find(@"C:/"), @"C:\");
            Is("a name with a percent sign", Find(At("a%20b.txt")), At("a%20b.txt"));
            Is("a space written as in an address", Find(At("a%20c.txt")), At("a c.txt"));
            foreach (string path in (string[])[At("gone.txt"), At("plain") + ":hidden", "", "plain", @"\\localhost\c$\Windows\win.ini", @"\\?\C:\Windows\win.ini", @"\\.\C:", "//localhost/c$", "https://github.com/a",
                "file:///C:/Windows/win.ini", "C:win.ini", @"C:\Windows\win.ini"" /x", "C:/%5C%5Clocalhost/%3A"])
                Is("not " + path, Find(path), null);
            foreach (string name in (string[])["run.py", "go.CMD", "a.exe", "a.lnk", "a.ps1", "a.JS", "a.vbs", "a.url", "a.reg", "a.msi", "a.hta", "a.jar", "a.scr"]) Is("runs " + name, LocalFiles.Runs(At(name)), true);
            foreach (string name in (string[])["报告 (1).docx", "a.xlsx", "a.pdf", "a.txt", "a.md", "a.png", "a.csv", "a.json", "a.zip", "plain"]) Is("opens " + name, LocalFiles.Runs(At(name)), false);
            Is("a folder does not run", LocalFiles.Runs(dir), false);
            Is("within", LocalFiles.Within(dir, At("a c.txt")), "a c.txt");
            Is("within, deeper", LocalFiles.Within(@"C:\a", @"C:\a\b\c.txt"), @"b\c.txt");
            Is("beside", LocalFiles.Within(@"C:\a", @"C:\ab\c.txt"), null);
            Is("above", LocalFiles.Within(@"C:\a\b", @"C:\a"), null);
            Is("on another drive", LocalFiles.Within(@"C:\a", @"D:\a\c.txt"), null);
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void InFront() {
        IntPtr front = 1;
        int changes = 0;
        using var watch = new ForegroundWatch(() => front);
        watch.Changed += () => changes++;
        front = 2;
        watch.Told(2);
        Is("the window in front", (watch.Last, watch.Waiting), ((IntPtr)2, false));
        watch.Told(3);
        Is("told of before it is in front", (watch.Last, watch.Waiting), ((IntPtr)2, true));
        watch.Again();
        Is("not there yet", (watch.Last, watch.Waiting), ((IntPtr)2, true));
        front = 3;
        watch.Again();
        Is("in front at last", (watch.Last, watch.Waiting, changes), ((IntPtr)3, false, 2));
        watch.Told(4);
        for (int i = 0; i < 1000 && watch.Waiting; i++) watch.Again();
        Is("never in front", (watch.Last, watch.Waiting), ((IntPtr)3, false));
    }

    static void Paths() {
        var r = new Rectangle(100, 100, 200, 50);
        Is("a point inside", StepAside.Crosses(r, [new(150, 120)]), true);
        Is("a point outside", StepAside.Crosses(r, [new(50, 120)]), false);
        Is("a drag through it", StepAside.Crosses(r, [new(0, 0), new(400, 250)]), true);
        Is("a drag past it", StepAside.Crosses(r, [new(0, 0), new(400, 0)]), false);
        Is("a drag around it", StepAside.Crosses(r, [new(50, 50), new(350, 50), new(350, 300)]), false);
        Is("looked for at a click", StepAside.Along([new(150, 120)]).Contains(new(150, 120)) && StepAside.Along([new(150, 120)]).All(p => Math.Abs(p.X - 150) <= 4 && Math.Abs(p.Y - 120) <= 4), true);
        Rectangle narrow = new(203, 0, 5, 300);
        Is("looked for along a drag", StepAside.Along([new(0, 0), new(400, 250)]).Any(narrow.Contains), true);
        Is("up to its end", StepAside.Along([new(0, 0), new(401, 251), new(10, 7)]).Intersect([new Point(401, 251), new(10, 7)]).Count(), 2);
    }
}
