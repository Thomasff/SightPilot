using System.Text.Json.Nodes;

namespace SightPilot.Shell;

/// <summary>The icon in the taskbar, its menu, and notifications.</summary>
public sealed class Tray : IDisposable {
    readonly NotifyIcon icon = new();
    JsonArray demos = [];
    string phase = "idle";

    /// <summary>The user wants the window with everything in it.</summary>
    public event Action? Clicked;
    /// <summary>The user wants the bar.</summary>
    public event Action? Called;
    /// <summary>The user clicked a notification.</summary>
    public event Action? Noticed;
    /// <summary>"history", "memory" or "settings".</summary>
    public event Action<string>? Opened;
    public event Action<string>? Played;
    public event Action? SteppingAside;
    /// <summary>The user wants to see the first steps again.</summary>
    public event Action? Toured;
    public event Action? Quit;

    public Tray(Popup menus, Func<bool> dark) {
        icon.MouseClick += (_, e) => {
            if (e.Button == MouseButtons.Left) Clicked?.Invoke();
        };
        icon.MouseUp += (_, e) => {
            if (e.Button != MouseButtons.Right) return;
            var at = Cursor.Position;
            menus.Show(Menu(new(dark(), Native.Monitor.At(at).Scale)), at, ToolStripDropDownDirection.AboveLeft);
            menus.TakeKeyboard();
        };
        icon.BalloonTipClicked += (_, _) => Noticed?.Invoke();
        Show(phase);
        icon.Visible = true;
    }

    public void SetDemos(JsonArray scenarios) => demos = scenarios;

    public PopupMenu Menu(MenuLook look) {
        ToolStripMenuItem Item(string text, Action does) => new(text, null, (_, _) => does());
        List<ToolStripItem> items = [
            Item(Texts.TrayBar, () => Called?.Invoke()),
            new ToolStripSeparator(),
            Item(Texts.TrayHistory, () => Opened?.Invoke("history")),
            Item(Texts.TrayMemory, () => Opened?.Invoke("memory")),
            Item(Texts.TraySettings, () => Opened?.Invoke("settings")),
            new ToolStripSeparator(),
        ];
        if (demos.Count > 0) items.Add(look.Group(Texts.TrayDemos, [
            .. demos.Select(s => Item((string)s!["title"]!, () => Played?.Invoke((string)s["name"]!))),
            new ToolStripSeparator(),
            Item(Texts.TrayAside, () => SteppingAside?.Invoke()),
        ]));
        items.Add(Item(Texts.TrayTour, () => Toured?.Invoke()));
        items.Add(Item(Texts.TrayQuit, () => Quit?.Invoke()));
        return new(look, [.. items]);
    }

    /// <summary>Shows what the assistant is doing (Phase in web/src/protocol.ts). Also after the theme or the language changed.</summary>
    public void Show(string? now = null) {
        phase = now ?? phase;
        var look = phase switch {
            "working" => AppIcon.Look.Working,
            "asking" or "error" or "paused" => AppIcon.Look.Needed,
            _ => AppIcon.Look.Idle,
        };
        var old = icon.Icon;
        icon.Icon = AppIcon.Make(SystemInformation.SmallIconSize.Width, look, Theme.TaskbarDark);
        old?.Dispose();
        icon.Text = "SightPilot" + (phase switch {
            "working" => Texts.TrayWorking, "paused" => Texts.TrayPaused, "asking" => Texts.TrayAsking, "error" => Texts.TrayError, "done" => Texts.TrayDone, _ => null,
        } is { } doing ? " · " + doing : "");
    }

    public void Toast(string title, string text) => icon.ShowBalloonTip(5000, title, text.Length > 0 ? text : " ", ToolTipIcon.None);

    public void Dispose() {
        icon.Visible = false;
        icon.Icon?.Dispose();
        icon.Dispose();
    }
}
