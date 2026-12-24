using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Text.Json.Nodes;

namespace SightPilot.Shell;

/// <summary>A mark as it was asked for (Mark in web/src/protocol.ts), in screen pixels.</summary>
public record MarkSpec(string Id, string Text, Rectangle[] Targets, int[] Numbers, string Shape, Point? At, MarkStyle Style, bool Draft = false) {
    /// <summary>Null when it says nothing that could be drawn.</summary>
    /// <param name="desktop">All screens together. Boxes are cut to it, and dropped when they lie outside.</param>
    public static MarkSpec? Read(JsonObject m, Rectangle desktop) {
        string text = ((string?)m["text"] ?? "").Trim();
        // The others keep their numbers when one is dropped: the question was worded with them.
        var several = (m["boxes"] as JsonArray ?? []).Select((b, i) => (box: Box(b, desktop), number: i + 1)).Where(b => b.box is not null).ToList();
        Rectangle[] boxes = [.. several.Select(b => b.box!.Value)];
        int[] numbers = [.. several.Select(b => b.number)];
        if (boxes.Length == 0 && Box(m["rect"], desktop) is { } one) boxes = [one];
        if (text.Length == 0 && boxes.Length == 0 || (string?)m["id"] is not { } id) return null;
        var at = Integers(m["at"], 2);
        string shape = numbers.Length > 0 ? "box" : (string?)m["shape"] ?? "box";
        var (ink, back) = (MarkStyle.Colour((string?)m["color"]), MarkStyle.Colour((string?)m["background"]));
        var style = MarkStyle.For(ink, back);
        if (text.Length == 0 && back is null && ink is { } line) style = style with { Frame = line };
        return new(id, text, boxes, numbers, shape, at is null ? null : new(at[0], at[1]), style, (bool?)m["draft"] ?? false);
    }

    /// <summary>The same mark, of which only the words went on.</summary>
    public bool GoesOn(MarkSpec before) =>
        before.Draft && Id == before.Id && Shape == before.Shape && At == before.At && Targets.SequenceEqual(before.Targets);

    static Rectangle? Box(JsonNode? n, Rectangle desktop) {
        if (Integers(n, 4) is not { } v) return null;
        int left = Math.Min(v[0], v[2]), top = Math.Min(v[1], v[3]);
        var r = Rectangle.Intersect(new(left, top, Math.Max(1, Math.Abs(v[2] - v[0])), Math.Max(1, Math.Abs(v[3] - v[1]))), desktop);
        return r.Width > 0 && r.Height > 0 ? r : null;
    }

    // Limited so that sums of them stay integers.
    static int[]? Integers(JsonNode? n, int count) =>
        n is JsonArray a && a.Count == count ? [.. a.Select(v => (int)Math.Clamp(Math.Round(v!.GetValue<double>()), -1e6, 1e6))] : null;
}

/// <summary>Draws marks. Sizes are for 96 DPI and grow with <paramref name="scale"/>.</summary>
public class MarkPainter(double scale) {
    const TextRenderingHint Smooth = TextRenderingHint.AntiAliasGridFit;

    int Px(double v) => (int)Math.Round(v * scale);
    float F(double v) => (float)(v * scale);

    int Shadow => Px(10);
    int TailHeight => Px(7);

    /// <summary>From the frame to the words: room for the tail, or for the arrow.</summary>
    public int Gap(MarkSpec m) => m.Shape == "arrow" ? Px(56) : m.Numbers.Length > 0 ? Px(10) : TailHeight + Px(4);

    // ---------- measuring ----------

    static StringFormat Format => new(StringFormat.GenericTypographic) { FormatFlags = 0, Trimming = StringTrimming.EllipsisCharacter };

    Font TextFont => new("Microsoft YaHei UI", F(14), FontStyle.Regular, GraphicsUnit.Pixel);
    Size Padding => new(Px(13), Px(9));

    /// <summary>As large as most answers get.</summary>
    public Size Usual => new(Px(320) + 2 * Padding.Width, Px(80) + 2 * Padding.Height);

    /// <summary>The bubble around the words; empty without words.</summary>
    public Size Measure(string text, Rectangle work) {
        if (text.Length == 0) return Size.Empty;
        using var any = new Bitmap(1, 1);
        using var g = Graphics.FromImage(any);
        g.TextRenderingHint = Smooth;
        using var font = TextFont;
        using var format = Format;
        int most = work.Width - 2 * Padding.Width;
        var s = g.MeasureString(text, font, Math.Min(Px(320), most), format);
        if (s.Height > font.GetHeight(g) * 6.5) s = g.MeasureString(text, font, Math.Min(Px(480), most), format);
        int h = Math.Min((int)Math.Ceiling(s.Height), work.Height * 2 / 3);
        // One pixel more: the same width measured and drawn can still break differently.
        return new((int)Math.Ceiling(s.Width) + 1 + 2 * Padding.Width, h + 1 + 2 * Padding.Height);
    }

    /// <summary>What the drawing around a target covers.</summary>
    public Rectangle Frame(MarkSpec m, Rectangle target) {
        int pad = Px(4), line = Px(2);
        switch (m.Shape) {
            case "ellipse":
                return Rectangle.Inflate(target, pad + (int)Math.Min(target.Width * 0.15, F(18)), pad + (int)Math.Min(target.Height * 0.2, F(16)));
            case "underline": return new(target.X, target.Y, target.Width, target.Height + Px(7));
            case "arrow": return Rectangle.Inflate(target, line, line);
            default: return Rectangle.Inflate(target, pad, pad);
        }
    }

    // ---------- drawing ----------

    /// <summary>The whole mark as one picture, and where its top left corner goes.</summary>
    public (Bitmap picture, Point at) Paint(MarkSpec m, Rectangle bubble) {
        var frames = m.Targets.Select(t => Frame(m, t)).ToArray();
        var all = frames.Append(bubble).Where(r => !r.IsEmpty).Aggregate(Rectangle.Union);
        all.Inflate(Shadow + Px(12), Shadow + Px(12));   // shadows, and numbers on the corners
        var picture = new Bitmap(all.Width, all.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(picture);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = Smooth;
        g.TranslateTransform(-all.X, -all.Y);

        if (m.Shape == "arrow" && frames.Length > 0) Arrow(g, m.Style, bubble, frames[0]);
        else foreach (var f in frames) Outline(g, m, f);
        for (int i = 0; i < m.Numbers.Length; i++) Number(g, m.Style, frames[i], m.Numbers[i]);
        if (m.Text.Length > 0) Words(g, m, bubble, m.Shape != "arrow" && frames.Length == 1 ? frames[0] : null);
        return (picture, all.Location);
    }

    void Stroke(Graphics g, MarkStyle style, GraphicsPath path, double width = 2.5) {
        using var halo = new Pen(style.Halo, F(width + 2)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var pen = new Pen(style.Frame, F(width)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawPath(halo, path);
        g.DrawPath(pen, path);
    }

    void Outline(Graphics g, MarkSpec m, Rectangle frame) {
        using var path = new GraphicsPath();
        if (m.Shape == "ellipse") {
            path.AddEllipse(frame);
        } else if (m.Shape == "underline") {
            float y = frame.Bottom - F(3);
            path.AddLine(frame.Left + F(2), y, frame.Right - F(2), y);
        } else {
            Round(path, frame, F(6));
        }
        Stroke(g, m.Style, path, m.Shape == "underline" ? 3.5 : 2.5);
    }

    static void Round(GraphicsPath path, RectangleF r, float radius) {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0) return;
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
    }

    void Arrow(Graphics g, MarkStyle style, Rectangle from, Rectangle to) {
        PointF a = Edge(from, Centre(to)), b = Edge(Rectangle.Inflate(to, Px(3), Px(3)), Centre(from));
        double dx = b.X - a.X, dy = b.Y - a.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 1) return;
        var (ux, uy) = ((float)(dx / length), (float)(dy / length));
        float head = F(13), half = F(7.5), bend = (float)length * 0.12f;
        // Leaves sideways a little and lands straight: reads as a pointer, not as part of the picture below.
        var tip = b;
        var neck = new PointF(tip.X - ux * head * 0.8f, tip.Y - uy * head * 0.8f);
        using var shaft = new GraphicsPath();
        shaft.AddBezier(a, new(a.X + ux * (float)length * 0.3f - uy * bend, a.Y + uy * (float)length * 0.3f + ux * bend),
            new(neck.X - ux * (float)length * 0.35f, neck.Y - uy * (float)length * 0.35f), neck);
        using var point = new GraphicsPath();
        point.AddPolygon([tip, new(tip.X - ux * head - uy * half, tip.Y - uy * head + ux * half),
            new(tip.X - ux * head + uy * half, tip.Y - uy * head - ux * half)]);
        using var halo = new Pen(style.Halo, F(4)) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(style.Frame);
        using var edge = new Pen(style.Frame, F(2)) { LineJoin = LineJoin.Round };
        g.DrawPath(halo, point);
        Stroke(g, style, shaft, 3);
        g.FillPath(fill, point);
        g.DrawPath(edge, point);
    }

    static PointF Centre(RectangleF r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>Where the line from the middle of <paramref name="r"/> to a point leaves it.</summary>
    static PointF Edge(RectangleF r, PointF to) {
        var c = Centre(r);
        float dx = to.X - c.X, dy = to.Y - c.Y;
        float t = Math.Min(dx == 0 ? float.MaxValue : r.Width / 2 / Math.Abs(dx), dy == 0 ? float.MaxValue : r.Height / 2 / Math.Abs(dy));
        return t >= 1 ? c : new(c.X + dx * t, c.Y + dy * t);
    }

    void Number(Graphics g, MarkStyle style, Rectangle frame, int n) {
        float d = F(22);
        var r = new RectangleF(frame.Left - d / 2, frame.Top - d / 2, d, d);
        using var ring = new SolidBrush(Color.FromArgb(255, style.Halo));
        using var fill = new SolidBrush(style.Frame);
        g.FillEllipse(ring, RectangleF.Inflate(r, F(1.5), F(1.5)));
        g.FillEllipse(fill, r);
        using var ink = new SolidBrush(MarkStyle.For(null, style.Frame).Ink);
        using var font = new Font("Segoe UI Semibold", F(12.5), FontStyle.Regular, GraphicsUnit.Pixel);
        using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(n.ToString(), font, ink, r, middle);
    }

    void Words(Graphics g, MarkSpec m, Rectangle bubble, Rectangle? target) {
        using var shape = new GraphicsPath();
        Round(shape, bubble, F(8));
        for (int i = Shadow; i > 0; i -= Math.Max(1, Px(1))) {
            using var soft = new GraphicsPath();
            var r = RectangleF.Inflate(bubble, i, i);
            r.Offset(0, F(3));
            Round(soft, r, F(8) + i);
            using var dim = new SolidBrush(Color.FromArgb(5, 0, 0, 0));
            g.FillPath(dim, soft);
        }
        // A fine line in the opposite shade keeps the bubble apart from a background of its own colour.
        using var rim = new Pen(m.Style.Halo.R > 128 ? Color.FromArgb(70, Color.White) : Color.FromArgb(50, Color.Black), F(1) * 2);
        using var fill = new SolidBrush(m.Style.Back);
        using var tail = new GraphicsPath();
        if (target is { } t && Tail(bubble, t) is { } corner) tail.AddPolygon(corner);
        g.DrawPath(rim, tail);
        g.DrawPath(rim, shape);
        g.FillPath(fill, tail);
        g.FillPath(fill, shape);
        using var ink = new SolidBrush(m.Style.Ink);
        using var font = TextFont;
        using var format = Format;
        g.DrawString(m.Text, font, ink, RectangleF.Inflate(bubble, -Padding.Width, -Padding.Height), format);
    }

    /// <summary>The corner pointing at the target, when the bubble sits right beside it.</summary>
    PointF[]? Tail(Rectangle b, Rectangle t) {
        int near = TailHeight + Px(6), half = Px(7), keep = Px(8) + half;
        float x = Math.Clamp(t.X + t.Width / 2f, b.Left + keep, Math.Max(b.Left + keep, b.Right - keep));
        float y = Math.Clamp(t.Y + t.Height / 2f, b.Top + keep, Math.Max(b.Top + keep, b.Bottom - keep));
        if (x > t.Left && x < t.Right) {
            if (b.Top >= t.Bottom && b.Top - t.Bottom <= near) return [new(x - half, b.Top + 1), new(x, b.Top - TailHeight), new(x + half, b.Top + 1)];
            if (b.Bottom <= t.Top && t.Top - b.Bottom <= near) return [new(x - half, b.Bottom - 1), new(x, b.Bottom + TailHeight), new(x + half, b.Bottom - 1)];
        }
        if (y > t.Top && y < t.Bottom) {
            if (b.Left >= t.Right && b.Left - t.Right <= near) return [new(b.Left + 1, y - half), new(b.Left - TailHeight, y), new(b.Left + 1, y + half)];
            if (b.Right <= t.Left && t.Left - b.Right <= near) return [new(b.Right - 1, y - half), new(b.Right + TailHeight, y), new(b.Right - 1, y + half)];
        }
        return null;
    }

    // ---------- the X ----------

    public int CloseSize => Px(24);

    public Bitmap Close(bool hovered) {
        int d = CloseSize;
        var picture = new Bitmap(d, d, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(picture);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var ring = new SolidBrush(Color.White);
        using var fill = new SolidBrush(hovered ? Color.FromArgb(0xc4, 0x2b, 0x1c) : Color.FromArgb(0x3a, 0x3d, 0x44));
        g.FillEllipse(ring, 0.5f, 0.5f, d - 1, d - 1);
        g.FillEllipse(fill, RectangleF.Inflate(new(0, 0, d, d), -F(2), -F(2)));
        using var pen = new Pen(Color.White, F(1.6)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float a = d / 2f - F(3.5), b = d / 2f + F(3.5);
        g.DrawLine(pen, a, a, b, b);
        g.DrawLine(pen, a, b, b, a);
        return picture;
    }
}
