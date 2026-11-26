using System.Drawing;
using System.Drawing.Imaging;

namespace DelShot;

public readonly record struct MonitorMetrics(Rectangle ScreenBounds, Rectangle ClientBounds, float DpiScale);

public sealed class ScreenSnapshot : IDisposable
{
    public Rectangle VirtualBounds { get; }
    public Bitmap RawBitmap { get; }
    public Bitmap DimmedBitmap { get; }
    public IReadOnlyList<MonitorMetrics> Monitors { get; }

    public ScreenSnapshot(
        Rectangle virtualBounds,
        Bitmap rawBitmap,
        Bitmap dimmedBitmap,
        IReadOnlyList<MonitorMetrics> monitors)
    {
        VirtualBounds = virtualBounds;
        RawBitmap = rawBitmap;
        DimmedBitmap = dimmedBitmap;
        Monitors = monitors;
    }

    public MonitorMetrics FindMonitorAtClientPoint(Point clientPoint)
    {
        foreach (var mon in Monitors)
        {
            if (mon.ClientBounds.Contains(clientPoint))
            {
                return mon;
            }
        }

        // Nearest monitor fallback
        MonitorMetrics best = Monitors[0];
        long bestDist = long.MaxValue;
        foreach (var mon in Monitors)
        {
            int cx = Math.Clamp(clientPoint.X, mon.ClientBounds.Left, mon.ClientBounds.Right);
            int cy = Math.Clamp(clientPoint.Y, mon.ClientBounds.Top, mon.ClientBounds.Bottom);
            long dx = clientPoint.X - cx;
            long dy = clientPoint.Y - cy;
            long dist = dx * dx + dy * dy;
            if (dist < bestDist)
            {
                bestDist = dist;
                best = mon;
            }
        }
        return best;
    }

    public void Dispose()
    {
        RawBitmap.Dispose();
        DimmedBitmap.Dispose();
    }
}

public static class ScreenCapture
{
    public static Rectangle GetVirtualScreenBounds()
    {
        int x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        int y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        int w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        int h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        return new Rectangle(x, y, Math.Max(1, w), Math.Max(1, h));
    }

    public static List<MonitorMetrics> GetAllMonitors(Rectangle virtualBounds)
    {
        var list = new List<MonitorMetrics>();
        foreach (var screen in Screen.AllScreens)
        {
            var sb = screen.Bounds;
            var center = new Point(sb.X + sb.Width / 2, sb.Y + sb.Height / 2);
            var (monScreen, scale) = GetMonitorInfoAtPhysicalPoint(center);
            var client = new Rectangle(
                monScreen.X - virtualBounds.X,
                monScreen.Y - virtualBounds.Y,
                monScreen.Width,
                monScreen.Height);
            list.Add(new MonitorMetrics(monScreen, client, scale));
        }

        if (list.Count == 0)
        {
            list.Add(new MonitorMetrics(virtualBounds, new Rectangle(0, 0, virtualBounds.Width, virtualBounds.Height), 1f));
        }
        return list;
    }

    public static ScreenSnapshot CaptureVirtualScreen()
    {
        Rectangle bounds = GetVirtualScreenBounds();
        var monitors = GetAllMonitors(bounds);

        // Format32bppPArgb is GDI+'s native fast-path (~8x faster DrawImage than Format32bppRgb)
        var raw = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);

        IntPtr hdcScreen = NativeMethods.GetDC(IntPtr.Zero);
        if (hdcScreen == IntPtr.Zero)
        {
            raw.Dispose();
            throw new InvalidOperationException("Не удалось получить DC экрана.");
        }

        try
        {
            using Graphics g = Graphics.FromImage(raw);
            IntPtr hdcDest = g.GetHdc();
            try
            {
                NativeMethods.BitBlt(
                    hdcDest, 0, 0, bounds.Width, bounds.Height,
                    hdcScreen, bounds.X, bounds.Y,
                    NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT);
            }
            finally
            {
                g.ReleaseHdc(hdcDest);
            }
        }
        finally
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, hdcScreen);
        }

        Bitmap dimmed = CreateDimmedCopyAndNormalizeAlpha(raw, brightnessFactor256: 112);
        return new ScreenSnapshot(bounds, raw, dimmed, monitors);
    }

    public static unsafe Bitmap CreateDimmedCopy(Bitmap source, int brightnessFactor256 = 112)
        => CreateDimmedCopyAndNormalizeAlpha(source, brightnessFactor256, normalizeSourceAlpha: false);

    public static unsafe Bitmap CreateDimmedCopyAndNormalizeAlpha(
        Bitmap source,
        int brightnessFactor256 = 112,
        bool normalizeSourceAlpha = true)
    {
        int w = source.Width;
        int h = source.Height;
        var dest = new Bitmap(w, h, PixelFormat.Format32bppPArgb);

        var rect = new Rectangle(0, 0, w, h);
        var srcLockMode = normalizeSourceAlpha ? ImageLockMode.ReadWrite : ImageLockMode.ReadOnly;
        BitmapData srcData = source.LockBits(rect, srcLockMode, PixelFormat.Format32bppPArgb);
        BitmapData dstData = dest.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);

        try
        {
            nint srcBase = srcData.Scan0;
            nint dstBase = dstData.Scan0;
            int srcStride = srcData.Stride;
            int dstStride = dstData.Stride;
            int factor = Math.Clamp(brightnessFactor256, 0, 256);

            Parallel.For(0, h, y =>
            {
                byte* s = (byte*)srcBase + y * srcStride;
                byte* d = (byte*)dstBase + y * dstStride;
                int bytes = w * 4;
                if (normalizeSourceAlpha)
                {
                    for (int i = 0; i < bytes; i += 4)
                    {
                        s[i + 3] = 255;
                        d[i] = (byte)((s[i] * factor) >> 8);
                        d[i + 1] = (byte)((s[i + 1] * factor) >> 8);
                        d[i + 2] = (byte)((s[i + 2] * factor) >> 8);
                        d[i + 3] = 255;
                    }
                }
                else
                {
                    for (int i = 0; i < bytes; i += 4)
                    {
                        d[i] = (byte)((s[i] * factor) >> 8);
                        d[i + 1] = (byte)((s[i + 1] * factor) >> 8);
                        d[i + 2] = (byte)((s[i + 2] * factor) >> 8);
                        d[i + 3] = 255;
                    }
                }
            });
        }
        finally
        {
            source.UnlockBits(srcData);
            dest.UnlockBits(dstData);
        }

        return dest;
    }

    public static unsafe Bitmap CreatePixelatedPatch(Bitmap source, Rectangle region, int blockSize)
    {
        var clamped = Rectangle.Intersect(region, new Rectangle(0, 0, source.Width, source.Height));
        if (clamped.Width <= 0 || clamped.Height <= 0)
        {
            return new Bitmap(1, 1, PixelFormat.Format32bppPArgb);
        }

        int bs = Math.Max(4, blockSize);
        var patch = new Bitmap(clamped.Width, clamped.Height, PixelFormat.Format32bppPArgb);

        BitmapData srcData = source.LockBits(clamped, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        BitmapData dstData = patch.LockBits(new Rectangle(0, 0, clamped.Width, clamped.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);

        try
        {
            byte* sBase = (byte*)srcData.Scan0;
            byte* dBase = (byte*)dstData.Scan0;
            int sStride = srcData.Stride;
            int dStride = dstData.Stride;
            int pw = clamped.Width;
            int ph = clamped.Height;

            for (int by = 0; by < ph; by += bs)
            {
                int yEnd = Math.Min(by + bs, ph);
                for (int bx = 0; bx < pw; bx += bs)
                {
                    int xEnd = Math.Min(bx + bs, pw);
                    long sumB = 0, sumG = 0, sumR = 0;
                    int count = 0;

                    for (int y = by; y < yEnd; y++)
                    {
                        byte* row = sBase + y * sStride + bx * 4;
                        for (int x = bx; x < xEnd; x++)
                        {
                            sumB += row[0];
                            sumG += row[1];
                            sumR += row[2];
                            row += 4;
                            count++;
                        }
                    }

                    byte avgB = (byte)(sumB / count);
                    byte avgG = (byte)(sumG / count);
                    byte avgR = (byte)(sumR / count);

                    for (int y = by; y < yEnd; y++)
                    {
                        byte* row = dBase + y * dStride + bx * 4;
                        for (int x = bx; x < xEnd; x++)
                        {
                            row[0] = avgB;
                            row[1] = avgG;
                            row[2] = avgR;
                            row[3] = 255;
                            row += 4;
                        }
                    }
                }
            }
        }
        finally
        {
            source.UnlockBits(srcData);
            patch.UnlockBits(dstData);
        }

        return patch;
    }

    public static (Rectangle MonitorBounds, float DpiScale) GetMonitorInfoAtPhysicalPoint(Point screenPoint)
    {
        var pt = new NativeMethods.POINT { X = screenPoint.X, Y = screenPoint.Y };
        IntPtr hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);

        Rectangle monBounds = GetVirtualScreenBounds();
        float scale = 1.0f;

        if (hMon != IntPtr.Zero)
        {
            var info = new NativeMethods.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>() };
            if (NativeMethods.GetMonitorInfo(hMon, ref info))
            {
                monBounds = info.rcMonitor.ToRectangle();
            }

            if (NativeMethods.GetDpiForMonitor(hMon, NativeMethods.MDT_EFFECTIVE_DPI, out uint dpiX, out _) == 0 && dpiX >= 96)
            {
                scale = Math.Clamp(dpiX / 96.0f, 1.0f, 3.0f);
            }
        }

        return (monBounds, scale);
    }

    public static Point GetPhysicalCursorPosition()
    {
        return NativeMethods.GetCursorPos(out var pt) ? new Point(pt.X, pt.Y) : Cursor.Position;
    }
}
