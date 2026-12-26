using System.Drawing.Drawing2D;

namespace SightPilot.Shell;

/// <summary>The icon in the tray, drawn: a pointer with an eye in it, in one colour, with a dot when there is news. That of the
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
        using var ink = new SolidBrush(darkTaskbar ? Color.FromArgb(0xf7, 0xf8, 0xfa) : Color.FromArgb(0x19, 0x1b, 0x20));
        using var pointer = Pointer(s);
        g.FillPath(ink, pointer);
        if (look == Look.Idle) return picture;
        float dot = s * 0.36f;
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
        path.AddLines([new PointF(87.369f, 41.413f), new(14.828f, 25.203f), new(20.688777f, 34)]);
        Curve(new(38.676837f, 61), new(62.834f, 58.675f));
        path.CloseFigure();
        // Hollow, but for the pupil that hangs from its upper edge.
        path.AddLine(72.843f, 44.053f, 57.193f, 40.44f);
        Curve(new(50.113f, 49.285f), new(44.489f, 37.469f));
        path.AddLine(path.GetLastPoint(), new(28.809f, 33.951f));
        Curve(new(50.851f, 63.194f), new(72.843f, 44.053f));
        path.CloseFigure();
        // The lower corner, which stands apart.
        path.AddLine(54, 84, 58, 62.5f);
        Curve(new(39.676837f, 61), new(26.018572f, 42));
        path.CloseFigure();
        using var place = new Matrix();
        place.Scale(size / 100, size / 100);
        place.Translate(-11, -11);
        place.Scale(1.22f, 1.22f);
        path.Transform(place);
        return path;

        void Curve(PointF corner, PointF to) {
            var from = path.GetLastPoint();
            path.AddBezier(from, Toward(from, corner), Toward(to, corner), to);
        }

        static PointF Toward(PointF p, PointF corner) => new(p.X + (corner.X - p.X) * 2 / 3, p.Y + (corner.Y - p.Y) * 2 / 3);
    }
}
