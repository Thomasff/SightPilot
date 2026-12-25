using System.Runtime.InteropServices;
using SightPilot.Agent.Work;

namespace SightPilot.Agent.Desktop;

/// <summary>A picture in color, as Pixels.Gray takes it: 4 bytes a pixel, blue, green, red and one that does not count, row by
/// row without gaps.</summary>
public sealed class Picture {
    public Picture(int width, int height, byte[] data) {
        if (data.Length != width * height * 4) throw new ArgumentException($"{data.Length} bytes for {width}x{height}");
        (Width, Height, Data) = (width, height, data);
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Data { get; }

    internal Span<byte> Row(int y) => Data.AsSpan(y * Width * 4, Width * 4);

    /// <summary>Image.crop((left, top, right, bottom)): what lies outside is black.</summary>
    public Picture Crop(int left, int top, int right, int bottom) {
        if (right < left) throw new ToolError("Coordinate 'right' is less than 'left'");
        if (bottom < top) throw new ToolError("Coordinate 'lower' is less than 'upper'");
        var part = new Picture(right - left, bottom - top, new byte[(right - left) * (bottom - top) * 4]);
        int from = Math.Max(0, left), to = Math.Min(Width, right);
        if (from < to)
            for (int y = Math.Max(0, top); y < Math.Min(Height, bottom); y++) Row(y)[(from * 4)..(to * 4)].CopyTo(part.Row(y - top)[((from - left) * 4)..]);
        return part;
    }
}

/// <summary>Pictures of the window: capture() of desk.py and what it needs. This process has to be aware of the display scaling
/// of each monitor, else Windows tells other sizes than those of the pixels.</summary>
public partial class WindowReader {
    const int Style = -16, Caption = 0xC00000, FrameBounds = 9, CaptionButtons = 5, Bits = 22;
    const int Tries = 3;

    /// <summary>The size a window draws itself at, as a share of its size on screen: below 1 for apps that know nothing of the
    /// display scaling, or only of another screen's.</summary>
    public static double DrawnScale(nint h) {
        if (GetDpiForMonitor(MonitorFromWindow(h, 2), 0, out uint x, out _) != 0) return 1;   // the nearest one; its effective DPI
        return GetDpiForWindow(h) is var dpi and not 0 ? dpi / (double)x : 1;
    }

    /// <summary>The display scaling of the screen at a point: 1.5 for 150 %.</summary>
    internal static double ScaleAt(Spot at) => GetDpiForMonitor(MonitorFromPoint(at, 2), 0, out uint x, out _) == 0 ? x / 96.0 : 1;   // the nearest one

    internal static Rect WindowRect(nint h) {
        GetWindowRect(h, out var r);
        return r;
    }

    public virtual Rect WindowRect() => WindowRect(window);

    /// <summary>The visible bounds of the window or of one of its popups; WindowRect also counts the invisible resize borders.</summary>
    public virtual Rect FrameRect() => FrameRect(window);

    internal virtual Rect FrameRect(nint h) => DwmGetWindowAttribute(h, FrameBounds, out var r, Marshal.SizeOf<Rect>()) == 0 ? r : WindowRect(h);

    /// <summary>How much of the top of the window's picture is its title bar, 0 without one. Many apps draw their own: then it is
    /// as high as the buttons Windows puts there, or as a plain one.</summary>
    public virtual int TitleHeight() {
        if ((GetWindowLongW(window, Style) & Caption) != Caption) return 0;
        int top = FrameRect().Top, all = WindowRect().Top;
        uint dpi = GetDpiForWindow(window);
        int plain = GetSystemMetricsForDpi(4, dpi) + GetSystemMetricsForDpi(33, dpi) + GetSystemMetricsForDpi(92, dpi);   // SM_CYCAPTION, SM_CYSIZEFRAME, SM_CXPADDEDBORDER
        var corner = new Point();
        ClientToScreen(window, ref corner);
        int buttons = DwmGetWindowAttribute(window, CaptionButtons, out var r, Marshal.SizeOf<Rect>()) == 0 ? r.Bottom : 0;
        return Math.Max(corner.Y, all + Math.Max(plain, buttons)) - top;
    }

    /// <summary>The window's own pixels through PrintWindow, so a window on top of it never leaks into the picture, and where it
    /// is on screen. Popups of the app are separate windows and are not included.</summary>
    /// <param name="popup">One of them (see Tops) instead of the main window.</param>
    public virtual (Picture Image, Rect At) Capture(nint popup = 0) {
        nint shown = popup != 0 ? popup : window;
        for (int i = 1; ; i++) {
            var frame = FrameRect(shown);
            var fields = PasswordFields();
            var (img, at) = Shoot(shown);
            fields.UnionWith(PasswordFields());
            List<Rect> boxes = [.. fields.Where(f => f.Window == shown).Select(f => f.At)];
            if (boxes.Count > 0 && (frame != at || at != FrameRect(shown))) {
                if (i < Tries) continue;
                boxes = [at];   // being moved: where the fields are said to be comes late, so nothing is shown
            }
            Cover(img, boxes, at);
            return (img, at);
        }
    }

    /// <summary>The password fields of the last read, as they are now. The windows are those of Tops().</summary>
    HashSet<(nint Window, Rect At)> PasswordFields() {
        static Rect? Now(Node n) => n.Element.CurrentBoundingRectangle(out var r) >= 0
            && (r.Right - r.Left, r.Bottom - r.Top) == (n.Rect.Right - n.Rect.Left, n.Rect.Bottom - n.Rect.Top) ? r : null;
        List<(Node Node, Rect? At)> found = [.. SecretFields().Select(n => (n, Now(n)))];
        if (found.Exists(f => f.At is null)) {   // partly scrolled out, or another control took its place
            Read();
            found = [.. SecretFields().Select(n => (n, (Rect?)n.Rect))];
        }
        if (found.Count == 0) return [];
        var tops = Tops();
        return [.. found.Select(f => (RootOf(f.Node) is var top && tops.Contains(top) ? top : window, f.At!.Value))];
    }

    /// <summary>The native window handle UIA cached for a node, or 0.</summary>
    public static nint HandleOf(Node n) {
        try {
            return n.Element?.GetCachedPropertyValue(Handle) is int h ? h : 0;   // tests have nodes without one
        } catch (Exception e) when (Uia.Failed(e)) {
            return 0;
        }
    }

    /// <summary>The top-level window a node is in, or 0. Dialogs may be nested under the window that owns them.</summary>
    internal virtual nint RootOf(Node n) => TopOf(n);

    internal static nint TopOf(Node n) {
        for (var at = n; at is not null; at = at.Parent)
            if (HandleOf(at) is var h and not 0) return GetAncestor(h, 2);   // GA_ROOT
        return 0;
    }

    /// <summary>How long a program may be busy, a large sheet being worked out for example, before it counts as one that hangs.</summary>
    internal int AnswerMs = 60000;

    /// <summary>Whether the program of a window still takes messages. To draw or restore one that hangs would hold up the desktop
    /// thread, and with it every task from then on, until that program is ended.</summary>
    internal bool Answers(nint h) => SendMessageTimeoutW(h, 0, 0, 0, 0, (uint)AnswerMs, out _) != 0 || Marshal.GetLastPInvokeError() != 1460;   // WM_NULL, ERROR_TIMEOUT

    /// <summary>The pixels as they are, password fields and all: only for Capture.</summary>
    internal virtual (Picture Image, Rect At) Shoot(nint h) {
        var all = WindowRect(h);
        int w = all.Right - all.Left, high = all.Bottom - all.Top;
        if (!Answers(h)) throw new ToolError(Lang.Of("截图失败", "The screenshot failed"));
        var img = Drawn(w, high, dc => {
            if (!PrintWindow(h, dc, 2)) throw new ToolError(Lang.Of("截图失败", "The screenshot failed"));   // PW_RENDERFULLCONTENT
        });
        // It draws itself smaller, and Windows enlarges that on screen.
        if (DrawnScale(h) is var k and < 1) img = Enlarged(img, (int)Math.Round(w * k), (int)Math.Round(high * k), w, high);
        var at = FrameRect(h);
        return (img.Crop(at.Left - all.Left, at.Top - all.Top, at.Right - all.Left, at.Bottom - all.Top), at);
    }

    /// <summary>What is painted on a bitmap of this size.</summary>
    internal static unsafe Picture Drawn(int width, int height, Action<nint> paint) {
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen), bitmap = CreateCompatibleBitmap(screen, width, height), old = SelectObject(dc, bitmap);
        try {
            paint(dc);
            var img = new Picture(width, height, new byte[width * height * 4]);
            var info = new BitmapInfo { Size = sizeof(BitmapInfo), Width = width, Height = -height, Planes = 1, BitCount = 32 };   // from the top down
            fixed (byte* to = img.Data) GetDIBits(dc, bitmap, 0, (uint)height, to, &info, 0);
            return img;
        } finally {
            SelectObject(dc, old);
            DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }

    /// <summary>from.crop((0, 0, width, height)).resize((toWidth, toHeight), Image.BILINEAR), to at least the size it has.</summary>
    internal static Picture Enlarged(Picture from, int width, int height, int toWidth, int toHeight) {
        // For each pixel the first of the two it lies between, and the share of both.
        static (int At, int One, int Two)[] Shares(int size, int to) {
            var all = new (int, int, int)[to];
            double scale = (double)size / to;
            for (int i = 0; i < to; i++) {
                double center = (i + 0.5) * scale;
                int at = Math.Max(0, (int)(center - 0.5)), n = Math.Min(size, (int)(center + 1.5)) - at;
                double one = 1 - Math.Abs(at - center + 0.5), two = n > 1 ? 1 - Math.Abs(at + 1 - center + 0.5) : 0, sum = one + two;
                all[i] = (at, (int)(one / sum * (1 << Bits) + 0.5), (int)(two / sum * (1 << Bits) + 0.5));
            }
            return all;
        }
        const int Half = 1 << Bits - 1;
        var wide = new Picture(toWidth, height, new byte[toWidth * height * 4]);
        var columns = Shares(width, toWidth);
        for (int y = 0; y < height; y++) {
            Span<byte> source = from.Row(y), to = wide.Row(y);
            for (int x = 0; x < columns.Length; x++) {
                var (at, one, two) = columns[x];
                int a = at * 4, b = two > 0 ? a + 4 : a;
                for (int c = 0; c < 3; c++) to[x * 4 + c] = (byte)(source[a + c] * one + source[b + c] * two + Half >> Bits);
            }
        }
        var img = new Picture(toWidth, toHeight, new byte[toWidth * toHeight * 4]);
        var rows = Shares(height, toHeight);
        for (int y = 0; y < toHeight; y++) {
            var (at, one, two) = rows[y];
            Span<byte> a = wide.Row(at), b = two > 0 ? wide.Row(at + 1) : a, to = img.Row(y);
            for (int x = 0; x < to.Length; x++) to[x] = (byte)(a[x] * one + b[x] * two + Half >> Bits);
        }
        return img;
    }

    /// <summary>Paint over the password fields in a picture that shows this part of the screen.</summary>
    /// <param name="boxes">Where they are on screen.</param>
    public static void Cover(Picture img, IEnumerable<Rect> boxes, Rect at) {
        foreach (var box in boxes) {
            int l = box.Left - at.Left, t = box.Top - at.Top, r = box.Right - at.Left, b = box.Bottom - at.Top;
            if (l >= r || t >= b) continue;
            int from = Math.Max(0, l), to = Math.Min(img.Width, r);
            for (int y = Math.Max(0, t); y < Math.Min(img.Height, b) && from < to; y++) img.Row(y)[(from * 4)..(to * 4)].Clear();
            int size = Math.Min((b - t) * 3 / 5, (r - l) / Wide);
            if (size < 8) continue;   // else a model takes it for a black bar
            var label = Label(size);
            Paste(label, img, (l + r - label.Width) / 2, (t + b - label.Height) / 2);
        }
    }

    static void Paste(Picture part, Picture img, int left, int top) {
        int from = Math.Max(0, -left), to = Math.Min(part.Width, img.Width - left);
        for (int y = Math.Max(0, -top); y < Math.Min(part.Height, img.Height - top) && from < to; y++)
            part.Row(y)[(from * 4)..(to * 4)].CopyTo(img.Row(top + y)[((left + from) * 4)..]);
    }

    /// <summary>How many times its size the label is wide.</summary>
    static int Wide => Lang.En ? 6 : 4;

    /// <summary>White on black, and no larger than the field it is for.</summary>
    static Picture Label(int size) {
        string text = Lang.Of("密码框", "Password");
        int width = size * Wide, height = size * 5 / 3;
        return Drawn(width, height, dc => {
            PatBlt(dc, 0, 0, width, height, 0x42);   // BLACKNESS
            nint font = CreateFontW(-size, 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 4, 0, "Microsoft YaHei"), old = SelectObject(dc, font);   // ANTIALIASED_QUALITY: in gray
            try {
                SetTextColor(dc, 0xFFFFFF);
                SetBkMode(dc, 1);   // TRANSPARENT
                var area = new Rect(0, 0, width, height);
                DrawTextW(dc, text, text.Length, ref area, 0x125);   // DT_CENTER, DT_VCENTER, DT_SINGLELINE, DT_NOCLIP
            } finally {
                SelectObject(dc, old);
                DeleteObject(font);
            }
        });
    }

    internal struct Point {
        public int X, Y;
    }

    struct BitmapInfo {   // BITMAPINFOHEADER
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetWindowRect(nint h, out Rect r);
    [LibraryImport("user32")] internal static partial int GetWindowLongW(nint h, int index);
    [LibraryImport("user32")] internal static partial nint GetAncestor(nint h, uint which);
    [LibraryImport("user32")] internal static partial nint MonitorFromWindow(nint h, uint otherwise);
    [LibraryImport("user32")] private static partial nint MonitorFromPoint(Spot at, uint otherwise);
    [LibraryImport("user32")] private static partial uint GetDpiForWindow(nint h);
    [LibraryImport("user32")] private static partial int GetSystemMetricsForDpi(int index, uint dpi);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ClientToScreen(nint h, ref Point p);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool PrintWindow(nint h, nint dc, uint flags);
    [LibraryImport("user32", SetLastError = true)] private static partial nint SendMessageTimeoutW(nint h, uint message, nint w, nint l, uint how, uint ms, out nint answer);
    [LibraryImport("user32")] internal static partial nint GetDC(nint h);
    [LibraryImport("user32")] internal static partial int ReleaseDC(nint h, nint dc);
    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial int DrawTextW(nint dc, string text, int length, ref Rect area, uint format);
    [LibraryImport("shcore")] private static partial int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
    [LibraryImport("dwmapi")] internal static partial int DwmGetWindowAttribute(nint h, int attribute, out Rect r, int size);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport("gdi32")] private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);
    [LibraryImport("gdi32")] private static partial nint SelectObject(nint dc, nint what);
    [LibraryImport("gdi32")] private static partial int DeleteObject(nint what);
    [LibraryImport("gdi32")] private static partial int DeleteDC(nint dc);
    [LibraryImport("gdi32")] private static unsafe partial int GetDIBits(nint dc, nint bitmap, uint first, uint lines, byte* to, BitmapInfo* info, uint usage);
    [LibraryImport("gdi32")] private static partial int PatBlt(nint dc, int x, int y, int width, int height, uint how);
    [LibraryImport("gdi32")] private static partial uint SetTextColor(nint dc, uint color);
    [LibraryImport("gdi32")] private static partial int SetBkMode(nint dc, int mode);
    [LibraryImport("gdi32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateFontW(int height, int width, int slant, int turn, int weight, uint italic, uint underline, uint strike,
        uint charset, uint precision, uint clip, uint quality, uint family, string face);
}
