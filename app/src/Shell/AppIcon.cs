using System.Drawing.Drawing2D;

namespace SightPilot.Shell;

/// <summary>The icon in the tray, drawn: a hollow pointer in flight in one colour, with a dot when there is news. That of the
/// app and its window is app.ico, the same pointer on a dark tile.</summary>
public static class AppIcon {
    public enum Look { Idle, Working, Needed }

    public static Icon Make(int size, Look look, bool darkTaskbar) {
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
        using var ink = new SolidBrush(darkTaskbar ? Color.FromArgb(0xf7, 0xf8, 0xfa) : Color.FromArgb(0x18, 0x1d, 0x26));
        using var pointer = Pointer(s);
        g.FillPath(ink, pointer);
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

    /// <summary>The finished drawing, which has a box of 100 by 100.</summary>
    static GraphicsPath Pointer(float size) {
        var path = new GraphicsPath(FillMode.Alternate);
        path.AddPolygon([new PointF(0, 0), new(100, 11.8f), new(14.1f, 65), new(28, 41.3f)]);
        // Hollow, with the corner at the notch rounded.
        path.StartFigure();
        PointF from = new(41.01638f, 35.905705f), corner = new(32.7f, 39.6f), to = new(28.395761f, 31.582299f);
        path.AddLines([new PointF(17.4f, 11.1f), new(82, 17.7f), from]);
        path.AddBezier(from, Toward(from), Toward(to), to);
        path.CloseFigure();
        using var place = new Matrix();
        place.Scale(size / 100, size / 100);
        place.Translate(8.5f, 23.27f);
        place.Scale(0.83f, 0.83f);
        place.RotateAt(7.270218f, new(50, 38));
        path.Transform(place);
        return path;

        PointF Toward(PointF p) => new(p.X + (corner.X - p.X) * 2 / 3, p.Y + (corner.Y - p.Y) * 2 / 3);
    }
}
