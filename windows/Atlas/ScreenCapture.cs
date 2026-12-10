using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using static Atlas.Native;

namespace Atlas;

/// <summary>
/// Screenshots for Claude. Atlas's own windows (island, ghost cursor, cards) are marked
/// WDA_EXCLUDEFROMCAPTURE, so Claude never sees or clicks on them.
/// </summary>
internal static class ScreenCapture
{
    /// <summary>A screenshot plus the mapping from image pixels back to screen pixels.</summary>
    public sealed record Shot(byte[] Jpeg, IntPtr Monitor, RECT Bounds, int ImageWidth, int ImageHeight)
    {
        public POINT GlobalPoint(double x, double y) => new(
            (int)Math.Round(Bounds.Left + x * Bounds.Width / ImageWidth),
            (int)Math.Round(Bounds.Top + y * Bounds.Height / ImageHeight));

        public (double X, double Y) ImagePoint(POINT p) => (
            (p.X - Bounds.Left) * (double)ImageWidth / Bounds.Width,
            (p.Y - Bounds.Top) * (double)ImageHeight / Bounds.Height);
    }

    /// <summary>1,280 px on the long edge: Anthropic's recommended size for desktop tasks (fewer image tokens, faster steps).</summary>
    public const int MaxLongEdge = 1280;

    public static IntPtr MonitorUnderMouse() => Native.Monitor(CursorPos()).Handle;

    /// <summary>
    /// The monitor Claude should look at: the one showing the focused window (that's where typing and
    /// shortcuts land), or the one under the mouse when nothing meaningful has focus (desktop, taskbar).
    /// </summary>
    public static IntPtr ActiveMonitor()
    {
        var hwnd = Native.GetForegroundWindow();
        if (hwnd != IntPtr.Zero && !Native.IsIconic(hwnd))
        {
            var cls = new System.Text.StringBuilder(64);
            Native.GetClassName(hwnd, cls, cls.Capacity);
            if (cls.ToString() is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"))
            {
                var m = Native.MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
                if (m != IntPtr.Zero) return m;
            }
        }
        return MonitorUnderMouse();
    }

    public static Task<Shot> Capture(IntPtr monitor) => Task.Run(() =>
    {
        var info = Describe(monitor);
        var b = info.Bounds;
        using var full = Grab(b.Left, b.Top, b.Width, b.Height, drawCursor: true);
        double scale = Math.Min(1.0, MaxLongEdge / (double)Math.Max(b.Width, b.Height));
        int w = Math.Max(1, (int)Math.Round(b.Width * scale)), h = Math.Max(1, (int)Math.Round(b.Height * scale));
        using var scaled = Resize(full, w, h);
        return new Shot(Jpeg(scaled), monitor, b, w, h);
    });

    /// <summary>Captures a region (in the reference screenshot's pixel space) at full screen detail, for zoom.</summary>
    public static Task<byte[]> CaptureZoom(double x0, double y0, double x1, double y1, Shot reference) => Task.Run(() =>
    {
        var b = reference.Bounds;
        double sx = b.Width / (double)reference.ImageWidth, sy = b.Height / (double)reference.ImageHeight;
        int left = (int)Math.Clamp(Math.Min(x0, x1) * sx, 0, b.Width - 8);
        int top = (int)Math.Clamp(Math.Min(y0, y1) * sy, 0, b.Height - 8);
        int width = (int)Math.Clamp(Math.Abs(x1 - x0) * sx, 8, b.Width - left);
        int height = (int)Math.Clamp(Math.Abs(y1 - y0) * sy, 8, b.Height - top);
        using var region = Grab(b.Left + left, b.Top + top, width, height, drawCursor: true);
        // Up to 2x detail for small regions, capped at the long-edge limit.
        double scale = Math.Min(2.0, MaxLongEdge / (double)Math.Max(width, height));
        using var scaled = Resize(region, Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
        return Jpeg(scaled);
    });

    private static Bitmap Grab(int x, int y, int w, int h, bool drawCursor)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.CopyFromScreen(x, y, 0, 0, new Size(w, h), CopyPixelOperation.SourceCopy);
        if (drawCursor) DrawCursor(g, x, y);
        return bmp;
    }

    private static void DrawCursor(Graphics g, int originX, int originY)
    {
        var ci = new CURSORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;
        int hx = 0, hy = 0;
        if (GetIconInfo(ci.hCursor, out var ii))
        {
            hx = ii.xHotspot; hy = ii.yHotspot;
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
        var hdc = g.GetHdc();
        try { DrawIconEx(hdc, ci.ptScreenPos.X - originX - hx, ci.ptScreenPos.Y - originY - hy, ci.hCursor, 0, 0, 0, IntPtr.Zero, DI_NORMAL); }
        finally { g.ReleaseHdc(hdc); }
    }

    private static Bitmap Resize(Bitmap source, int w, int h)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;
        g.DrawImage(source, new Rectangle(0, 0, w, h));
        return bmp;
    }

    private static readonly ImageCodecInfo JpegCodec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);

    private static byte[] Jpeg(Bitmap bmp)
    {
        using var ms = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
        bmp.Save(ms, JpegCodec, parameters);
        return ms.ToArray();
    }
}
