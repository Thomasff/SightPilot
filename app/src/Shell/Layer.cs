using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using static SightPilot.Shell.Native;

namespace SightPilot.Shell;

/// <summary>A picture on top of everything, transparent pixel by pixel. Never takes the focus.</summary>
public class Layer : NativeWindow, IDisposable {
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool UpdateLayeredWindow(IntPtr h, IntPtr screen, ref Point at, ref Size size, IntPtr source, ref Point from, uint key,
        ref Blend blend, uint flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int how);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct Blend { public byte Op, Flags, Alpha, Format; }

    /// <param name="clicks">Takes the mouse where it is painted. Otherwise clicks go to whatever is below.</param>
    public Layer(bool clicks) {
        CreateHandle(new CreateParams {
            Caption = Texts.MarksTitle, Style = unchecked((int)0x80000000),   // WS_POPUP
            ExStyle = WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | (clicks ? 0 : WS_EX_TRANSPARENT),
        });
        KeepOutOfCapture(Handle);
    }

    public bool Visible { get; private set; }

    /// <param name="alpha">Of the whole picture, 255 for as it is painted.</param>
    public void Show(Bitmap picture, Point at, byte alpha = 255) {
        IntPtr dc = CreateCompatibleDC(0), bits = picture.GetHbitmap(Color.FromArgb(0)), old = SelectObject(dc, bits);
        try {
            Size size = picture.Size;
            Point from = default;
            var blend = new Blend { Alpha = alpha, Format = 1 };   // AC_SRC_ALPHA
            if (!UpdateLayeredWindow(Handle, 0, ref at, ref size, dc, ref from, 0, ref blend, 2))   // ULW_ALPHA
                throw new Win32Exception();
        } finally {
            SelectObject(dc, old);
            DeleteObject(bits);
            DeleteDC(dc);
        }
        if (Visible) return;
        Visible = true;
        ShowWindow(Handle, 4);   // SW_SHOWNOACTIVATE
    }

    public void Hide() {
        if (!Visible) return;
        Visible = false;
        ShowWindow(Handle, 0);
    }

    public void Dispose() {
        Visible = false;
        DestroyHandle();
        GC.SuppressFinalize(this);
    }
}

/// <summary>The X that closes a mark. A window of its own, since the marks let every click through.</summary>
public class CloseButton() : Layer(clicks: true) {
    public event Action? Clicked;

    protected override void WndProc(ref Message m) {
        switch (m.Msg) {
            case WM_MOUSEACTIVATE: m.Result = MA_NOACTIVATE; return;
            case WM_SETCURSOR: Cursor.Current = Cursors.Hand; m.Result = 1; return;
            case WM_LBUTTONUP: Clicked?.Invoke(); return;
        }
        base.WndProc(ref m);
    }
}

/// <summary>What a part of the screen looks like, small enough to compare often. Our own windows are not in it.</summary>
public sealed class Glimpse {
    const int Most = 160;   // pixels on a side

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")]
    static extern bool StretchBlt(IntPtr to, int x, int y, int w, int h, IntPtr from, int sx, int sy, int sw, int sh, uint op);

    readonly int[] pixels;

    public Glimpse(Rectangle r) {
        int w = Math.Clamp(r.Width, 1, Most), h = Math.Clamp(r.Height, 1, Most);
        using var small = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(small)) {
            IntPtr to = g.GetHdc(), screen = GetDC(0);
            StretchBlt(to, 0, 0, w, h, screen, r.X, r.Y, r.Width, r.Height, 0xCC0020);   // SRCCOPY
            ReleaseDC(0, screen);
            g.ReleaseHdc(to);
        }
        var data = small.LockBits(new(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        pixels = new int[w * h];
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        small.UnlockBits(data);
    }

    /// <summary>The share of it that looks clearly different.</summary>
    public double Changed(Glimpse other) {
        int moved = 0;
        for (int i = 0; i < pixels.Length; i++) {
            int a = pixels[i], b = other.pixels[i];
            int d = Math.Abs((a & 255) - (b & 255)) + Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) + Math.Abs((a >> 16 & 255) - (b >> 16 & 255));
            if (d > 60) moved++;
        }
        return (double)moved / pixels.Length;
    }
}
