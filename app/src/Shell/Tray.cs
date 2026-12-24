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
            Item("打开状态条", () => Called?.Invoke()),
            new ToolStripSeparator(),
            Item("对话", () => Opened?.Invoke("history")),
            Item("记忆与规则", () => Opened?.Invoke("memory")),
            Item("设置", () => Opened?.Invoke("settings")),
            new ToolStripSeparator(),
        ];
        if (demos.Count > 0) items.Add(look.Group("演示", [
            .. demos.Select(s => Item((string)s!["title"]!, () => Played?.Invoke((string)s["name"]!))),
            new ToolStripSeparator(),
            Item("状态条收起再复位", () => SteppingAside?.Invoke()),
        ]));
        items.Add(Item("首次引导", () => Toured?.Invoke()));
        items.Add(Item("退出", () => Quit?.Invoke()));
        return new(look, [.. items]);
    }

    /// <summary>Shows what the assistant is doing (Phase in web/src/protocol.ts). Also after the theme changed.</summary>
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
        icon.Text = "SightPilot" + phase switch {
            "working" => " · 工作中", "paused" => " · 已暂停", "asking" => " · 等你回答", "error" => " · 出错了", "done" => " · 完成", _ => "",
        };
    }

    public void Toast(string title, string text) => icon.ShowBalloonTip(5000, title, text.Length > 0 ? text : " ", ToolTipIcon.None);

    public void Dispose() {
        icon.Visible = false;
        icon.Icon?.Dispose();
        icon.Dispose();
    }
}
