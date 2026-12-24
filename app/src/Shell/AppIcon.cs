using System.Drawing.Drawing2D;

namespace SightPilot.Shell;

/// <summary>The app's icon, drawn: a pointer in flight. In the tray it is one colour, with a dot when there is news.</summary>
public static class AppIcon {
    public enum Look { App, Idle, Working, Needed }

    static readonly PointF[] Pointer = [new(0.95f, 0.05f), new(0.63f, 0.95f), new(0.44f, 0.56f), new(0.05f, 0.37f)];

    public static Icon Make(int size, Look look, bool darkTaskbar = true) {
        using var picture = Draw(size, look, darkTaskbar);
        IntPtr h = picture.GetHicon();
        using var borrowed = Icon.FromHandle(h);
        var own = (Icon)borrowed.Clone();   // the clone copies the picture, the original does not own its handle
        Native.DestroyIcon(h);
        return own;
    }

    public static Bitmap Draw(int size, Look look, bool darkTaskbar) {
        // Drawn large and shrunk: the cut around the dot has no soft edge of its own.
        using var large = DrawLarge(size * 4, look, darkTaskbar);
        var picture = new Bitmap(size, size);
        using var g = Graphics.FromImage(picture);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.DrawImage(large, 0, 0, size, size);
        return picture;
    }

    static Bitmap DrawLarge(float s, Look look, bool darkTaskbar) {
        var picture = new Bitmap((int)s, (int)s);
        using var g = Graphics.FromImage(picture);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (look == Look.App) {
            using var tile = new GraphicsPath();
            float d = s * 0.44f;
            tile.AddArc(0, 0, d, d, 180, 90);
            tile.AddArc(s - d, 0, d, d, 270, 90);
            tile.AddArc(s - d, s - d, d, d, 0, 90);
            tile.AddArc(0, s - d, d, d, 90, 90);
            tile.CloseFigure();
            using var blue = new LinearGradientBrush(new RectangleF(0, 0, s, s), Color.FromArgb(0x3d, 0x8b, 0xff), Color.FromArgb(0x14, 0x57, 0xc8), 90f);
            g.FillPath(blue, tile);
            Point(g, Brushes.White, s * 0.23f, s * 0.54f);
            return picture;
        }
        using var ink = new SolidBrush(darkTaskbar ? Color.White : Color.FromArgb(0x1b, 0x1d, 0x21));
        Point(g, ink, s * 0.06f, s * 0.86f);
        if (look == Look.Idle) return picture;
        float dot = s * 0.46f;
        var at = new RectangleF(s - dot, s - dot, dot, dot);
        // Cut out a ring, so the dot stands apart whatever the taskbar's colour.
        g.CompositingMode = CompositingMode.SourceCopy;
        g.FillEllipse(Brushes.Transparent, RectangleF.Inflate(at, s * 0.07f, s * 0.07f));
        g.CompositingMode = CompositingMode.SourceOver;
        using var news = new SolidBrush(look == Look.Working
            ? darkTaskbar ? Color.FromArgb(0x4c, 0x9a, 0xff) : Color.FromArgb(0x1f, 0x6f, 0xeb)
            : darkTaskbar ? Color.FromArgb(0xff, 0xb8, 0x2e) : Color.FromArgb(0xd9, 0x7a, 0x00));
        g.FillEllipse(news, at);
        return picture;
    }

    static void Point(Graphics g, Brush brush, float offset, float size) =>
        g.FillPolygon(brush, Pointer.Select(p => new PointF(offset + p.X * size, offset + p.Y * size)).ToArray());
}
