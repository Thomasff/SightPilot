// .NET Framework 4.8. Status lamp for the person sharing this computer: red while the sentinel
// file exists (a test is driving the desktop), then green for 15 minutes. Click-through,
// never takes focus, excluded from screen capture. Usage: Lamp.exe <sentinel-path>
using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

class Lamp : Form {
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint a);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr c);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int ht, uint f);

    string sentinel;
    DateTime? doneAt;
    Label label;

    Lamp(string path) {
        sentinel = path;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        var screen = Screen.PrimaryScreen.Bounds;
        Bounds = new Rectangle(screen.Left + screen.Width / 2 - 260, screen.Top + 6, 520, 44);
        label = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Microsoft YaHei", 13, FontStyle.Bold), ForeColor = Color.White };
        Controls.Add(label);
        Opacity = 0.88;
        Busy();
        var t = new Timer { Interval = 500 };
        t.Tick += (s, e) => Tick();
        t.Start();
    }

    void Busy() {
        BackColor = Color.FromArgb(200, 30, 30);
        label.Text = "● SightPilot 测试中，请勿操作键鼠";
    }

    void Tick() {
        // Re-assert topmost without activating: SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE
        SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x2 | 0x1 | 0x10);
        if (File.Exists(sentinel)) { if (doneAt != null) { doneAt = null; Busy(); } return; }
        if (doneAt == null) {
            doneAt = DateTime.Now;
            BackColor = Color.FromArgb(30, 140, 60);
            label.Text = "● 测试结束，可以用电脑了（" + DateTime.Now.ToString("HH:mm") + "）";
        } else if ((DateTime.Now - doneAt.Value).TotalMinutes > 15) Close();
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
        SetWindowDisplayAffinity(Handle, 0x11);   // WDA_EXCLUDEFROMCAPTURE
    }

    [STAThread]
    static void Main(string[] args) {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.Run(new Lamp(args[0]));
    }
}
