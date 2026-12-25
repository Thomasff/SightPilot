using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using SightPilot.Core;
using static SightPilot.Shell.Native;

namespace SightPilot.Shell;

/// <summary>The window for history, memory and settings. Made when first opened, then kept; closing only hides it.</summary>
public class ManagerWindow : Form {
    static readonly Size Smallest = new(640, 480), Usual = new(1000, 700), Narrow = new(440, 480);   // the last only beside another window
    const int Gap = 8;

    record Saved(int Width, int Height, bool Maximized);

    readonly ForegroundWatch foreground;
    readonly string file;
    readonly System.Windows.Forms.Timer resized = new() { Interval = 800 }, held = new() { Interval = 500 };
    bool quietly, pinned;
    JsonNode? page;       // for the page, once it says hello
    bool ready, dark;
    (Rectangle bounds, bool maximized)? before;   // where it was, while it keeps clear of another window
    bool moved;                                   // by the user since then
    Size least;                                   // instead of MinimumSize: setting that takes the keyboard

    public WebPage Page { get; }

    /// <summary>The user closed it.</summary>
    public event Action? Shut;

    public ManagerWindow(WebHost host, ForegroundWatch foreground, string home, bool dark) {
        this.foreground = foreground;
        this.dark = dark;
        file = Path.Combine(home, "window.json");
        Text = "SightPilot";
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        Icon = new(GetType().Assembly.GetManifestResourceStream("app.ico")!, SystemInformation.IconSize);   // it holds the small one as well
        Page = new(host, "manager.html", Ground);
        Controls.Add(Page);
        resized.Tick += (_, _) => Save();
        held.Tick += (_, _) => {
            held.Stop();
            OnTop(Handle, false);
        };
        Resize += (_, _) => {
            if (!Visible) return;
            resized.Stop();
            resized.Start();
        };
    }

    protected override bool ShowWithoutActivation => quietly;

    protected override void OnHandleCreated(EventArgs e) {
        base.OnHandleCreated(e);
        KeepOutOfCapture(Handle);
        ColourTitle();
    }

    // ---------- opening and closing ----------

    /// <param name="to">The page to show; null leaves it where it was.</param>
    /// <param name="quiet">In view but without taking the keyboard: nobody asked with their own hands.</param>
    public void Open(JsonNode? to, bool quiet) {
        if (to is not null) {
            page = to.DeepClone();
            if (ready) TellPage();
        }
        bool first = !IsHandleCreated;
        if (!Visible) {
            quietly = quiet;
            if (first) Restore();
            Show();
            if (first) Page.Start();
        }
        if (WindowState == FormWindowState.Minimized) Unminimize(Handle, quiet);
        StepAside(false);
        if (!pinned) Raise(Handle);
        if (!quiet) Native.Activate(Handle);
    }

    /// <summary>Stays in front while another window is given the keyboard. That one comes to the front by it, only when it
    /// gets to it, so raising this one afterwards may be too early.</summary>
    public void HoldFront() {
        if (pinned) return;
        OnTop(Handle, true);
        held.Stop();
        held.Start();
    }

    /// <summary>In front of all other windows until told otherwise. Raising it as each of them comes is not enough: a busy
    /// one may come only after that.</summary>
    public void Pin(bool on) {
        if (on == pinned || !IsHandleCreated) return;
        held.Stop();
        OnTop(Handle, pinned = on);
    }

    /// <summary>The page is listening now, or again.</summary>
    public void PageReady() {
        ready = true;
        TellPage();
    }

    void TellPage() {
        if (page is null) return;
        Page.Send(new() { ["type"] = "host.page", ["page"] = page });
        page = null;
    }

    public void Dismiss() {
        if (!Visible) return;
        bool active = GetForegroundWindow() == Handle;
        Save();
        Hide();
        // Left alone, Windows would pick another window of ours.
        if (active) Native.Activate(foreground.Last);
    }

    protected override void OnFormClosing(FormClosingEventArgs e) {
        base.OnFormClosing(e);
        if (e.CloseReason != CloseReason.UserClosing) return;
        e.Cancel = true;
        Dismiss();
        Shut?.Invoke();
    }

    /// <summary>What the page stands on, which goes on into the title bar: --stage in tokens.css.</summary>
    Color Ground => dark ? Color.FromArgb(0x0b, 0x0b, 0x0e) : Color.FromArgb(0xfb, 0xfb, 0xfd);

    public void SetLook(bool dark) {
        this.dark = dark;
        if (IsHandleCreated) ColourTitle();
    }

    void ColourTitle() {
        DarkTitle(Handle, dark);
        TitleColour(Handle, Ground);
    }

    /// <summary>Whether it is on screen, or would be if it had not stepped aside.</summary>
    public bool Covers => Visible && WindowState != FormWindowState.Minimized;

    /// <summary>Out of the way of a click for a moment.</summary>
    public void StepAside(bool on) => Cloak(Handle, IsAside = on);

    public bool IsAside { get; private set; }

    // ---------- beside another window ----------

    /// <summary>Makes room for a window the user has to see as well, until <see cref="GoBack"/>.</summary>
    /// <returns>Whether that window is free now. It is not where there is no room, or the user wants this one there.</returns>
    public bool KeepClear(IntPtr other) {
        var theirs = Seen(other);
        if (!Covers || theirs.IsEmpty) return true;
        bool maximized = WindowState == FormWindowState.Maximized;
        if (!Bounds.IntersectsWith(theirs)) return true;
        var from = maximized ? RestoreBounds : Bounds;
        if (moved || Placement.Beside(from, theirs, Times(Narrow, Density), Native.Monitor.Of(Handle).Work, (int)(Gap * Density)) is not { } to) return false;
        before ??= (from, maximized);
        least = Times(Narrow, Density);
        if (maximized) Unminimize(Handle, quiet: true);
        Bounds = to;
        return true;
    }

    public void GoBack() {
        if (before is not { } was) return;
        before = null;
        moved = false;
        least = Times(Smallest, Density);
        Bounds = was.bounds;
        if (was.maximized) WindowState = FormWindowState.Maximized;
    }

    protected override void OnResizeEnd(EventArgs e) {
        base.OnResizeEnd(e);
        moved = before is not null;
    }

    // ---------- size ----------

    protected override void WndProc(ref Message m) {
        base.WndProc(ref m);
        if (m.Msg != WM_GETMINMAXINFO) return;
        Marshal.WriteInt32(m.LParam, 24, least.Width);   // ptMinTrackSize
        Marshal.WriteInt32(m.LParam, 28, least.Height);
    }

    double Density => DeviceDpi / 96.0;
    static Size Times(Size s, double by) => new((int)Math.Round(s.Width * by), (int)Math.Round(s.Height * by));

    void Restore() {
        Saved saved = new(Usual.Width, Usual.Height, false);
        try {
            if (File.Exists(file)) saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file), Hub.Json) ?? saved;
        } catch (Exception e) when (e is JsonException or IOException) {
            Log.Write(e);
        }
        var monitor = Native.Monitor.Of(foreground.Last);
        least = Times(Smallest, monitor.Scale);
        var want = Times(new(saved.Width, saved.Height), monitor.Scale);
        var work = monitor.Work;
        want = new(Math.Min(want.Width, work.Width), Math.Min(want.Height, work.Height));
        Bounds = new(work.X + (work.Width - want.Width) / 2, work.Y + (work.Height - want.Height) / 2, want.Width, want.Height);
        if (saved.Maximized) WindowState = FormWindowState.Maximized;
    }

    void Save() {
        resized.Stop();
        if (WindowState == FormWindowState.Minimized) return;
        var (bounds, maximized) = before ?? (WindowState == FormWindowState.Normal ? Bounds : RestoreBounds, WindowState == FormWindowState.Maximized);
        var s = Times(bounds.Size, 1 / Density);
        try {
            Files.Write(file, JsonSerializer.Serialize(new Saved(s.Width, s.Height, maximized), Hub.Json));
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            Log.Write(e);
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) {
        least = Times(before is null ? Smallest : Narrow, e.DeviceDpiNew / 96.0);
        base.OnDpiChanged(e);
    }
}
