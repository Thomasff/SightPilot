using System.Drawing.Drawing2D;

namespace SightPilot.Shell;

/// <summary>Shows one menu at a time. Its windows never belong to the program in front, so whoever watches the mouse has to
/// close it on a press elsewhere, see <see cref="Covers"/>.</summary>
public sealed class Popup : IDisposable {
    PopupMenu? menu;

    /// <summary>One came up or went.</summary>
    public event Action? Toggled;

    public bool IsOpen => menu is not null;

    /// <param name="over">Called once it is gone and what was chosen is done.</param>
    public void Show(PopupMenu m, Point at, ToolStripDropDownDirection way = ToolStripDropDownDirection.BelowRight, Action? over = null) {
        Close();
        menu = m;
        m.Closed += (_, _) => {
            if (menu == m) menu = null;
            Toggled?.Invoke();
            // The choice itself comes after this.
            SynchronizationContext.Current!.Post(_ => {
                over?.Invoke();
                m.Dispose();
            }, null);
        };
        m.Show(at, way);
        Toggled?.Invoke();
    }

    /// <summary>Lets the keys work in it.</summary>
    public void TakeKeyboard() {
        if (menu is not null && Native.Activate(menu.Handle)) menu.Focus();
    }

    public void Close() => menu?.Close();

    public void Dispose() => Close();

    /// <summary>Whether the point is on it or on a part that unfolded.</summary>
    public bool Covers(Point p) => menu is not null && (menu.Bounds.Contains(p) || menu.Unfolded?.DropDown.Bounds.Contains(p) == true);
}

/// <summary>A menu that looks like those of the pages. What an item holds unfolds as soon as the mouse is on it, unless the
/// mouse is only passing on its way to what is unfolded already.</summary>
public sealed class PopupMenu : ToolStripDropDown {
    const int Recent = 80;   // ms that tell where the mouse is going
    const int Rest = 250;    // ms without a move after which it is not going anywhere

    readonly Queue<(long At, Point Point)> way = new();
    readonly System.Windows.Forms.Timer rest = new() { Interval = Rest };

    public PopupMenu(MenuLook look, params ToolStripItem[] items) {
        Items.AddRange(items);
        look.Dress(this);
        rest.Tick += (_, _) => Settle(way.Last().Point);
    }

    /// <summary>The item whose part is unfolded.</summary>
    public ToolStripMenuItem? Unfolded => Items.OfType<ToolStripMenuItem>().FirstOrDefault(i => i.HasDropDownItems && i.DropDown.Visible);

    protected override void OnMouseMove(MouseEventArgs e) {
        long now = Environment.TickCount64;
        while (way.Count > 1 && now - way.Peek().At > Recent) way.Dequeue();
        bool passing = Unfolded is { } open && GetItemAt(e.Location) != open && way.Count > 0
            && Heads(PointToScreen(way.Peek().Point), PointToScreen(e.Location), open.DropDown.Bounds, Bounds);
        way.Enqueue((now, e.Location));
        rest.Stop();
        if (passing) rest.Start();
        else Settle(e.Location);
    }

    protected override void OnMouseLeave(EventArgs e) {
        rest.Stop();
        way.Clear();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e) {
        rest.Stop();
        Settle(e.Location);
        base.OnMouseDown(e);
    }

    /// <summary>The mouse means what it is on.</summary>
    void Settle(Point p) {
        rest.Stop();
        base.OnMouseMove(new(MouseButtons.None, 0, p.X, p.Y, 0));
        // Not selected: the menu came up under a mouse that has not moved since.
        if (GetItemAt(p) is not { Selected: true } on || on == Unfolded) return;
        Unfolded?.HideDropDown();
        if (on is ToolStripMenuItem { Enabled: true, HasDropDownItems: true } group) group.ShowDropDown();
    }

    /// <summary>Whether a move goes towards the unfolded part: it stays in the triangle from where it began to the two corners
    /// of the near side, the "safe triangle" of menus.</summary>
    public static bool Heads(Point from, Point to, Rectangle unfolded, Rectangle menu) {
        bool right = unfolded.Left + unfolded.Right > menu.Left + menu.Right;
        int near = right ? unfolded.Left : unfolded.Right;
        double gone = right ? to.X - from.X : from.X - to.X, whole = right ? near - from.X : from.X - near;
        if (gone <= 0) return false;
        double part = whole <= gone ? 1 : gone / whole;
        const int Slack = 2;   // the mouse moves in steps
        return to.Y >= from.Y + part * (unfolded.Top - from.Y) - Slack && to.Y <= from.Y + part * (unfolded.Bottom - from.Y) + Slack;
    }

    protected override void Dispose(bool disposing) {
        if (disposing) rest.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>Drawn like the menus of the pages: see .menu in history.css, and tokens.css.</summary>
public sealed class MenuLook(bool dark, double scale) : ToolStripRenderer {
    const int Row = 32, Between = 9, Edge = 4, Gap = 8, Round = 5, Narrowest = 128;   // CSS pixels

    readonly Color back = dark ? Color.FromArgb(0x47, 0x4a, 0x52) : Color.White;
    readonly Color over = dark ? Color.FromArgb(0x54, 0x57, 0x5e) : Color.FromArgb(0xf2, 0xf2, 0xf2);
    readonly Color line = dark ? Color.FromArgb(0x56, 0x5a, 0x63) : Color.FromArgb(0xc4, 0xc8, 0xce);
    readonly Color ink = dark ? Color.FromArgb(0xec, 0xee, 0xf1) : Color.FromArgb(0x1b, 0x1d, 0x21);
    readonly Color faint = dark ? Color.FromArgb(0x96, 0x9c, 0xa7) : Color.FromArgb(0x6c, 0x71, 0x7b);
    readonly Font font = new("Microsoft YaHei UI", (float)(13 * scale), GraphicsUnit.Pixel), small = new("Microsoft YaHei UI", (float)(12 * scale), GraphicsUnit.Pixel);

    int Px(double css) => (int)Math.Round(css * scale);

    static int Wide(string? text, Font font) => string.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(text, font, Size.Empty, TextFormatFlags.NoPadding).Width;

    /// <summary>An item that unfolds.</summary>
    public ToolStripMenuItem Group(string name, params ToolStripItem[] items) => new(name) { DropDown = new PopupMenu(this, items) };

    /// <summary>Sizes a menu, once its items are in it.</summary>
    public void Dress(ToolStripDropDown menu) {
        menu.Renderer = this;
        menu.Font = font;
        menu.LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow;
        menu.BackColor = back;
        menu.Padding = new(Px(Edge));
        int width = Px(Narrowest);
        foreach (var i in menu.Items.OfType<ToolStripMenuItem>()) {
            i.Text = i.Text?.Replace("&", "&&");   // one alone would mark a letter to press
            int more = i.HasDropDownItems ? Px(14) : Wide(i.ShortcutKeyDisplayString, small);
            width = Math.Max(width, Wide(i.Text, font) + (more > 0 ? more + Px(2 * Gap) : 0) + Px(2 * Gap));
        }
        foreach (ToolStripItem i in menu.Items)
            (i.AutoSize, i.Margin, i.Padding, i.Size) = (false, default, default, new(width, Px(i is ToolStripSeparator ? Between : Row)));
        menu.HandleCreated += (_, _) => {
            Native.KeepOutOfCapture(menu.Handle);
            Native.RoundCorners(menu.Handle, line);
        };
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(back);

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) {
        if (Native.Rounds) return;   // the system draws it, around the corners
        using var pen = new Pen(line);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) {
        using var pen = new Pen(line);
        e.Graphics.DrawLine(pen, Px(Gap), e.Item.Height / 2, e.Item.Width - Px(Gap) - 1, e.Item.Height / 2);
    }

    // All of an item: what the system would add to this is laid out for its own look.
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e) {
        var (g, item) = (e.Graphics, (ToolStripMenuItem)e.Item);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (item.Enabled && (item.Selected || item.Pressed)) {
            using var shape = new GraphicsPath();
            shape.AddRoundedRectangle(new RectangleF(0, 0, item.Width, item.Height), new SizeF(Px(2 * Round), Px(2 * Round)));
            using var brush = new SolidBrush(over);
            g.FillPath(brush, shape);
        }
        var room = new Rectangle(Px(Gap), 0, item.Width - Px(2 * Gap), item.Height);
        const TextFormatFlags Line = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(g, item.Text, font, room, item.Enabled ? ink : faint, Line);
        if (item.HasDropDownItems) Chevron(g, room);
        else TextRenderer.DrawText(g, item.ShortcutKeyDisplayString, small, room, faint, Line | TextFormatFlags.Right);
    }

    /// <summary>The ChevronRight of the pages, 14 pixels for its 24 units.</summary>
    void Chevron(Graphics g, Rectangle room) {
        float unit = Px(14) / 24f, left = room.Right - Px(14), top = (room.Height - Px(14)) / 2f;
        PointF At(float x, float y) => new(left + x * unit, top + y * unit);
        using var pen = new Pen(faint, 2 * unit) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, [At(9, 18), At(15, 12), At(9, 6)]);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { }
}
