// .NET Framework 4.8. Mark overlay driven over stdin, one mark at a time.
//   in:  show<TAB>left<TAB>top<TAB>right<TAB>bottom<TAB>boxed(0/1)<TAB>text   (screen pixels; boxed=0 means text only)
//        an optional last field l,t,r,b;l,t,r,b;... draws several boxes numbered 1, 2, ...; the rect is then their union
//        hold (an action of ours is running: pause change detection) | rebase (it finished: retake the
//        baseline once the screen settles) | clear | quit
//   out: shown | gone click | gone focus | gone change | gone replaced | gone clear
// The mark goes away when the user clicks it (injected input such as our own clicks is ignored), the
// foreground window changes, or the boxed region visibly changes (small changes like a caret are ignored).
// Click-through, never takes focus, excluded from screen capture. Pass --capturable to allow screenshots
// of the overlay for layout checks.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

class Mark : Form {
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc fn, IntPtr mod, uint thread);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential)]
    struct MSLL { public int x, y; public uint data, flags, time; public IntPtr extra; }

    const int PAD = 6, LINE = 4, GAP = 6, SETTLE_MS = 700;
    static readonly Color KEY = Color.FromArgb(255, 0, 255);
    static readonly Color INK = Color.FromArgb(230, 80, 20);
    static bool capturable;
    static System.IO.StreamWriter output;

    Rectangle box, label, hot;   // target region, text bubble, region that a user click dismisses
    Rectangle[] many = new Rectangle[0];   // numbered candidate boxes, when there are several
    bool boxed, active, held;
    DateTime? rebaseAt;
    string text = "";
    IntPtr owner;
    Bitmap baseline;
    HookProc hookFn;
    readonly Font font = new Font("Microsoft YaHei", 12, FontStyle.Bold);

    Mark() {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = KEY;
        TransparencyKey = KEY;
        Bounds = new Rectangle(0, 0, 1, 1);
        hookFn = OnMouse;
        SetWindowsHookEx(14, hookFn, GetModuleHandle(null), 0);   // WH_MOUSE_LL
        var t = new System.Windows.Forms.Timer { Interval = 300 };
        t.Tick += (s, e) => Watch();
        t.Start();
    }

    void Show(Rectangle target, bool withBox, string words, IntPtr fg, Rectangle[] candidates) {
        if (active) Gone("replaced");
        many = candidates;
        boxed = withBox;
        text = words;
        owner = fg;
        box = Rectangle.Inflate(target, PAD, PAD);
        // Measure the way OnPaint draws (TextRenderer); Graphics.MeasureString runs short and cut the last words off.
        var sz = TextRenderer.MeasureText(text, font, new Size(520, 0), TextFormatFlags.WordBreak);
        sz = new Size(sz.Width + 16, sz.Height + 10);
        var screen = Screen.FromRectangle(target).WorkingArea;
        int y = boxed ? box.Bottom + GAP : target.Top;
        if (y + sz.Height > screen.Bottom) y = box.Top - GAP - sz.Height;
        int x = Math.Max(screen.Left, Math.Min(boxed ? box.Left : target.Left, screen.Right - sz.Width));
        label = new Rectangle(x, y, sz.Width, sz.Height);
        hot = boxed ? Rectangle.Union(box, label) : label;
        var all = Rectangle.Inflate(hot, LINE, LINE);
        if (many.Length > 1) all = Rectangle.FromLTRB(all.Left, all.Top - 28, all.Right, all.Bottom);   // number tags
        if (baseline != null) baseline.Dispose();
        baseline = boxed ? Grab(target) : null;
        held = false;
        rebaseAt = null;
        Bounds = all;
        active = true;
        Visible = true;
        SetWindowPos(Handle, new IntPtr(-1), all.X, all.Y, all.Width, all.Height, 0x10 | 0x40);   // NOACTIVATE | SHOWWINDOW
        Invalidate();
        output.WriteLine("shown");
    }

    void Gone(string why) {
        if (!active) return;
        active = false;
        Visible = false;
        output.WriteLine("gone " + why);
    }

    void Watch() {
        if (!active) return;
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x2 | 0x1 | 0x10);
        if (GetAncestor(GetForegroundWindow(), 2) != owner) { Gone("focus"); return; }   // GA_ROOT
        if (rebaseAt != null && DateTime.Now >= rebaseAt.Value) {
            // Our own action may have changed the region; only later changes should dismiss the mark.
            if (baseline != null) { baseline.Dispose(); baseline = Grab(Rectangle.Inflate(box, -PAD, -PAD)); }
            rebaseAt = null;
            held = false;
        }
        if (baseline != null && !held) {
            using (var now = Grab(Rectangle.Inflate(box, -PAD, -PAD)))
                if (Changed(baseline, now) > 0.06) Gone("change");
        }
    }

    IntPtr OnMouse(int code, IntPtr w, IntPtr l) {
        if (code >= 0 && active && (w.ToInt32() == 0x201 || w.ToInt32() == 0x204)) {   // L/R button down
            var m = (MSLL)Marshal.PtrToStructure(l, typeof(MSLL));
            if ((m.flags & 1) == 0 && hot.Contains(m.x, m.y))   // LLMHF_INJECTED unset: a real user click
                BeginInvoke(new Action(() => Gone("click")));
        }
        return CallNextHookEx(IntPtr.Zero, code, w, l);
    }

    static Bitmap Grab(Rectangle r) {
        var b = new Bitmap(Math.Max(1, r.Width), Math.Max(1, r.Height), PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) g.CopyFromScreen(r.Location, Point.Empty, b.Size);
        return b;
    }

    // Share of pixels whose colour moved noticeably.
    static double Changed(Bitmap a, Bitmap b) {
        if (a.Size != b.Size) return 1;
        var r = new Rectangle(Point.Empty, a.Size);
        var da = a.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var db = b.LockBits(r, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var pa = new int[a.Width * a.Height];
        var pb = new int[pa.Length];
        Marshal.Copy(da.Scan0, pa, 0, pa.Length);
        Marshal.Copy(db.Scan0, pb, 0, pb.Length);
        a.UnlockBits(da);
        b.UnlockBits(db);
        int moved = 0;
        for (int i = 0; i < pa.Length; i++) {
            int x = pa[i], y = pb[i];
            int d = Math.Abs((x & 255) - (y & 255)) + Math.Abs((x >> 8 & 255) - (y >> 8 & 255))
                + Math.Abs((x >> 16 & 255) - (y >> 16 & 255));
            if (d > 60) moved++;
        }
        return (double)moved / pa.Length;
    }

    protected override void OnPaint(PaintEventArgs e) {
        if (!active) return;
        var g = e.Graphics;
        var o = Location;
        if (boxed && many.Length > 1) {
            using (var pen = new Pen(INK, LINE))
            using (var bg = new SolidBrush(INK))
                for (int i = 0; i < many.Length; i++) {
                    var c = Rectangle.Inflate(many[i], PAD, PAD);
                    g.DrawRectangle(pen, c.X - o.X, c.Y - o.Y, c.Width, c.Height);
                    var tag = new Rectangle(c.X - o.X, c.Y - o.Y - 26, 26, 26);
                    if (tag.Y < 0) tag.Y = c.Y - o.Y;
                    g.FillRectangle(bg, tag);
                    TextRenderer.DrawText(g, (i + 1).ToString(), font, tag, Color.White,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
        } else if (boxed) {
            using (var pen = new Pen(INK, LINE))
                g.DrawRectangle(pen, box.X - o.X, box.Y - o.Y, box.Width, box.Height);
        }
        var lr = new Rectangle(label.X - o.X, label.Y - o.Y, label.Width, label.Height);
        using (var bg = new SolidBrush(INK)) g.FillRectangle(bg, lr);
        TextRenderer.DrawText(g, text, font, Rectangle.Inflate(lr, -8, -5), Color.White,
            TextFormatFlags.WordBreak | TextFormatFlags.Left);
    }

    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
        get {
            var p = base.CreateParams;
            p.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8;   // layered, transparent, toolwindow, noactivate, topmost
            return p;
        }
    }
    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        if (!capturable) SetWindowDisplayAffinity(Handle, 0x11);   // WDA_EXCLUDEFROMCAPTURE
    }

    void Command(string line) {
        var f = line.Split('\t');
        if (f[0] == "show" && f.Length >= 7) {
            var r = Rectangle.FromLTRB(int.Parse(f[1]), int.Parse(f[2]), int.Parse(f[3]), int.Parse(f[4]));
            var list = new System.Collections.Generic.List<Rectangle>();
            if (f.Length >= 8 && f[7].Length > 0)
                foreach (var part in f[7].Split(';')) {
                    var v = Array.ConvertAll(part.Split(','), int.Parse);
                    list.Add(Rectangle.FromLTRB(v[0], v[1], v[2], v[3]));
                }
            Show(r, f[5] == "1", f[6].Replace("\\n", "\n"), GetAncestor(GetForegroundWindow(), 2), list.ToArray());
        } else if (f[0] == "hold") { held = true; rebaseAt = null; }
        else if (f[0] == "rebase") { held = true; rebaseAt = DateTime.Now.AddMilliseconds(SETTLE_MS); }
        else if (f[0] == "clear") Gone("clear");
        else if (f[0] == "quit") Close();
    }

    [STAThread]
    static void Main(string[] args) {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        capturable = Array.IndexOf(args, "--capturable") >= 0;
        // Raw std streams: a winexe has no console, so the Console encoding setters would fail.
        var utf8 = new System.Text.UTF8Encoding(false);
        output = new System.IO.StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        var input = new System.IO.StreamReader(Console.OpenStandardInput(), utf8);
        var form = new Mark();
        var h = form.Handle;   // create the window before the reader posts to it
        new Thread(() => {
            string line;
            while ((line = input.ReadLine()) != null) {
                var l = line;
                form.BeginInvoke(new Action(() => form.Command(l)));
            }
            form.BeginInvoke(new Action(() => form.Close()));
        }) { IsBackground = true }.Start();
        Application.Run(form);
    }
}
