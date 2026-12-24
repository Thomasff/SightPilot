using System.Text.Json.Nodes;
using static SightPilot.Shell.Native;

namespace SightPilot.Shell;

/// <summary>
/// The window around the bar page: the part of it the page asks for, always on top, never in the way of the user's own window.
/// It is there from the start, only cloaked, so the page is laid out and ready when it is called up.
/// </summary>
public class BarWindow : Form {
    const int BarHeight = 40;   // CSS pixels, --bar-h in tokens.css

    readonly ForegroundWatch foreground;
    readonly System.Windows.Forms.Timer dragging = new() { Interval = 8 };
    // CSS pixels, once the page said: the part of it to show, how wide all of it is, and what in it belongs where the
    // setting says.
    RectangleF part = new(0, 0, 1, 1);
    float widest = 1, middle;
    JsonObject position = new() { ["at"] = "top" };
    Point home;               // on the monitor it belongs to
    Placement place;
    (bool down, int room, double from, double to)? told;
    Point grip;
    bool typing, aside;

    public WebPage Page { get; }
    public bool OnScreen { get; private set; }

    /// <summary>Where the bar itself is on the screen. The window is larger.</summary>
    public Rectangle Area { get; private set; }

    /// <summary>The user is typing into the bar.</summary>
    public bool Typing => typing;

    /// <summary>The user dragged it somewhere: the new BarPosition.</summary>
    public event Action<JsonObject>? Moved;

    /// <summary>The keyboard was asked for and could not be had.</summary>
    public event Action? Unfocused;

    /// <summary>The window the user was in is about to get the keyboard back, and comes to the front by that.</summary>
    public event Action? Returning;

    /// <summary>It came on screen or went.</summary>
    public event Action? Toggled;

    /// <summary>Screens or the taskbar changed, or the system theme.</summary>
    public event Action? SystemChanged;

    public BarWindow(WebHost host, ForegroundWatch foreground) {
        this.foreground = foreground;
        Text = "SightPilot 状态条";
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Bounds = new(0, 0, 1, 1);
        Page = new(host, "bar.html", Color.Transparent);
        Page.Dock = DockStyle.None;
        Controls.Add(Page);
        dragging.Tick += (_, _) => Drag();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams {
        get {
            var p = base.CreateParams;
            p.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return p;
        }
    }

    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        KeepOutOfCapture(Handle);
        SeeThrough(Handle);
        Cloak(Handle, !OnScreen || aside);
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
        base.OnFormClosing(e);
        if (e.CloseReason != CloseReason.UserClosing) return;
        e.Cancel = true;   // Alt+F4 while typing
        Dismiss();
    }

    // ---------- showing ----------

    public void Appear() {
        if (!OnScreen && foreground.Last != 0) home = Centre(Native.Monitor.Of(foreground.Last).Area);
        OnScreen = true;
        aside = false;
        Settle();
        AllowActivation(Handle, typing);
        Cloak(Handle, false);
        Toggled?.Invoke();
    }

    public void Dismiss() {
        Focus(false);
        OnScreen = false;
        Cloak(Handle, true);
        Toggled?.Invoke();
    }

    /// <summary>Out of the way of a click for a moment. Everything else about it stays as it is.</summary>
    public void StepAside(bool on) {
        aside = on;
        Cloak(Handle, !OnScreen || aside);
    }

    // ---------- keyboard ----------

    /// <summary>Lets the page take typing, or gives the keyboard back to the window the user was in.</summary>
    public void Focus(bool on) {
        if (on && (!OnScreen || aside)) return;
        typing = on;
        AllowActivation(Handle, on);
        if (on) {
            TakeKeyboard();
        } else if (GetForegroundWindow() == Handle) {
            Return();
        }
    }

    void Return() {
        Returning?.Invoke();
        Native.Activate(foreground.Last);
    }

    async void TakeKeyboard() {
        // Another window may just be coming to the front, so once is not always enough.
        for (int attempt = 0; !Native.Activate(Handle); attempt++) {
            if (attempt == 5) {
                typing = false;
                AllowActivation(Handle, false);
                Log.Write("The bar could not take the keyboard from " + Native.ClassOf(GetForegroundWindow()));
                Unfocused?.Invoke();
                return;
            }
            await Task.Delay(50);
            if (!typing || !OnScreen || aside) return;
        }
        Page.TakeKeyboard();
    }

    // The browser took it on a click, or a dialog of ours closed. After a click into the box the page asks for the
    // keyboard a moment later, so that is waited for.
    async void GiveBack() {
        await Task.Delay(80);
        if (typing || IsDisposed || GetForegroundWindow() != Handle) return;
        Return();
    }

    protected override void WndProc(ref Message m) {
        if (m.Msg == WM_MOUSEACTIVATE && !typing) {
            m.Result = MA_NOACTIVATE;
            return;
        }
        base.WndProc(ref m);
        switch (m.Msg) {
            case WM_ACTIVATE:
                bool active = ((int)m.WParam & 0xFFFF) != 0;
                if (!active) {
                    typing = false;
                    AllowActivation(Handle, false);
                } else if (!typing) {
                    GiveBack();
                }
                break;
            case WM_DISPLAYCHANGE or WM_SETTINGCHANGE when IsHandleCreated:
                // Other windows, the taskbar among them, are still adjusting when this arrives.
                BeginInvoke(() => {
                    Settle();
                    SystemChanged?.Invoke();
                });
                break;
        }
    }

    // ---------- place and size ----------

    /// <param name="css">The part of the page the bar takes, now or in a moment.</param>
    /// <param name="whole">The width of the page, which has room for all the bar may take.</param>
    /// <param name="centre">The middle of the bar when it is small.</param>
    public void SetSize(RectangleF css, float whole, float centre) {
        (part, widest, middle) = (css, whole, centre);
        Settle();
        AllowActivation(Handle, typing);
    }

    public void MoveTo(JsonObject to) {
        position = to;
        Settle();
    }

    /// <summary>Tells the page again which way it opens, after it loaded.</summary>
    public void TellSide() {
        told = null;
        Settle();
    }

    static Point Centre(Rectangle r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    static int Up(double css, double scale) => (int)Math.Ceiling(css * scale - 0.01);   // what a float loses is no pixel

    int Start(double scale) => (int)Math.Floor(part.Left * scale + 0.01);

    Size Pixels(double scale) => new(Up(part.Right, scale) - Start(scale), Math.Min(Up(part.Height, scale), place.Bounds.Height));

    /// <summary>The window and the page in it always have the size the bar may get at most, and only the part where the bar is
    /// shows. Nothing moves then when the bar grows or shrinks. Moving the window one way and the page in it the other are
    /// two steps, and a frame drawn between them shows the bar in a wrong place.</summary>
    void Show(Rectangle bar, double scale) {
        int start = Start(scale), room = place.Bounds.Height;
        Area = bar;
        Native.Place(Handle, new(bar.Left - start, place.Down ? bar.Top : bar.Bottom - room, Up(widest, scale), room));
        Native.Clip(Handle, new(start, place.Down ? 0 : room - bar.Height, bar.Width, bar.Height));
        Page.Bounds = new(0, 0, Up(widest, scale), room);
    }

    void Settle() {
        if (dragging.Enabled) return;
        var monitor = Native.Monitor.At(home);
        place = Placement.Of(position, Up(widest, monitor.Scale), monitor.Work);
        var size = Pixels(monitor.Scale);
        Show(new(new(place.Bounds.Left + Start(monitor.Scale), place.Down ? place.Bounds.Top : place.Bounds.Bottom - size.Height), size), monitor.Scale);
        var side = (place.Down, (int)(place.Bounds.Height / monitor.Scale), Math.Round(place.From / monitor.Scale, 2), Math.Round(place.To / monitor.Scale, 2));
        // Before the page said how wide it is, there is no telling which part of it is on the screen.
        if (told == side || widest <= 1) return;
        told = side;
        Page.Send(new() { ["type"] = "host.side", ["opens"] = place.Down ? "down" : "up", ["maxHeight"] = side.Item2, ["from"] = side.Item3, ["to"] = side.Item4 });
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) {
        e.Cancel = true;   // the size comes from the page and the monitor
        base.OnDpiChanged(e);
        BeginInvoke(Settle);
    }

    // ---------- dragging ----------

    // Followed by hand: the system's own window move would activate the window, and the press belongs to the browser.
    public void StartDrag() {
        if (!Pressed || dragging.Enabled) return;
        grip = new(Cursor.Position.X - Area.Left, Cursor.Position.Y - Area.Top);
        dragging.Start();
    }

    static bool Pressed => IsDown(SystemInformation.MouseButtonsSwapped ? Keys.RButton : Keys.LButton);

    void Drag() {
        Point p = Cursor.Position;
        var monitor = Native.Monitor.At(p);
        var to = Placement.Inside(new(new(p.X - grip.X, p.Y - grip.Y), Pixels(monitor.Scale)), monitor.Work);
        if (Pressed) {
            Show(to, monitor.Scale);
            return;
        }
        dragging.Stop();
        home = p;
        position = Placement.Dropped(to, place.Down, Math.Min(to.Height, (int)(BarHeight * monitor.Scale)), Up(middle, monitor.Scale) - Start(monitor.Scale), monitor.Work);
        Settle();
        Moved?.Invoke(position.DeepClone().AsObject());
    }
}
