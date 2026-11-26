using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace DelShot;

public readonly record struct MonitorMetrics(Rectangle ScreenBounds, Rectangle ClientBounds, float DpiScale);

/// <summary>Pixels of one capture: the raw frame (backed by a GDI DIB section) and its dimmed copy.</summary>
internal sealed class CapturedFrame : IDisposable
{
    private IntPtr _dib;

    public CapturedFrame(Bitmap raw, Bitmap dimmed, IntPtr dib)
    {
        Raw = raw;
        Dimmed = dimmed;
        _dib = dib;
    }

    public Bitmap Raw { get; }
    public Bitmap Dimmed { get; }

    public void Dispose()
    {
        Raw.Dispose();
        Dimmed.Dispose();
        if (_dib != IntPtr.Zero)
        {
            NativeMethods.DeleteObject(_dib);
            _dib = IntPtr.Zero;
        }
    }
}

/// <summary>
/// A frozen copy of the whole virtual desktop. Geometry is known immediately; the pixels may still be
/// arriving from a background capture, and the first access to a bitmap waits for them.
/// </summary>
public sealed class ScreenSnapshot : IDisposable
{
    private readonly Task<CapturedFrame>? _pending;
    private CapturedFrame? _frame;
    private bool _disposed;

    public Rectangle VirtualBounds { get; }
    public IReadOnlyList<MonitorMetrics> Monitors { get; }
    public Bitmap RawBitmap => Frame.Raw;
    public Bitmap DimmedBitmap => Frame.Dimmed;

    public ScreenSnapshot(
        Rectangle virtualBounds,
        Bitmap rawBitmap,
        Bitmap dimmedBitmap,
        IReadOnlyList<MonitorMetrics> monitors)
    {
        VirtualBounds = virtualBounds;
        Monitors = monitors;
        _frame = new CapturedFrame(rawBitmap, dimmedBitmap, IntPtr.Zero);
    }

    internal ScreenSnapshot(Rectangle virtualBounds, IReadOnlyList<MonitorMetrics> monitors, Task<CapturedFrame> pending)
    {
        VirtualBounds = virtualBounds;
        Monitors = monitors;
        _pending = pending;
    }

    private CapturedFrame Frame => _frame ??= _pending!.GetAwaiter().GetResult();

    /// <summary>Blocks until the background capture has finished; rethrows its error.</summary>
    public void WaitUntilReady() => _ = Frame;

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
        if (_disposed) return;
        _disposed = true;

        if (_frame is null && _pending is not null)
        {
            try
            {
                _frame = _pending.GetAwaiter().GetResult();
            }
            catch
            {
                return; // capture failed: nothing was allocated
            }
        }
        _frame?.Dispose();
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

    /// <summary>
    /// Starts capturing the whole virtual desktop on a worker thread and returns at once, so the caller can
    /// build the overlay window in parallel. Bitmaps become available when the capture completes.
    /// </summary>
    public static ScreenSnapshot BeginCapture()
    {
        Rectangle bounds = GetVirtualScreenBounds();
        var monitors = GetAllMonitors(bounds);
        // The dimmed copy's 50+ MB are allocated and paged in on another core while BitBlt runs.
        var dimTarget = Task.Run(() => AllocatePrefaulted(bounds.Width, bounds.Height));
        var pending = Task.Run(() => CaptureFrame(bounds, dimTarget));
        return new ScreenSnapshot(bounds, monitors, pending);
    }

    private static unsafe Bitmap AllocatePrefaulted(int width, int height)
    {
        var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            byte* p = (byte*)data.Scan0;
            long total = (long)data.Stride * height;
            for (long offset = 0; offset < total; offset += 4096)
            {
                p[offset] = 0; // one write per page
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }

    /// <summary>Synchronously captures a small region; used to warm the capture path up at startup.</summary>
    public static ScreenSnapshot CaptureRegion(Rectangle bounds)
    {
        var monitors = GetAllMonitors(bounds);
        var target = Task.FromResult(new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb));
        var frame = CaptureFrame(bounds, target);
        return new ScreenSnapshot(bounds, monitors, Task.FromResult(frame));
    }

    public static ScreenSnapshot CaptureVirtualScreen()
    {
        var snapshot = BeginCapture();
        try
        {
            snapshot.WaitUntilReady();
            return snapshot;
        }
        catch
        {
            snapshot.Dispose();
            throw;
        }
    }

    private static CapturedFrame CaptureFrame(Rectangle bounds, Task<Bitmap> dimTarget)
    {
        IntPtr hdcScreen = NativeMethods.GetDC(IntPtr.Zero);
        if (hdcScreen == IntPtr.Zero)
        {
            DisposeWhenDone(dimTarget);
            throw new InvalidOperationException("Не удалось получить DC экрана.");
        }

        IntPtr memDc = IntPtr.Zero;
        IntPtr dib = IntPtr.Zero;
        IntPtr previous = IntPtr.Zero;
        bool dimTargetTaken = false;
        try
        {
            // BitBlt straight into our own top-down 32bpp DIB section: no GDI+ GetHdc round-trip copies.
            memDc = NativeMethods.CreateCompatibleDC(hdcScreen);
            var header = new NativeMethods.BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                biWidth = bounds.Width,
                biHeight = -bounds.Height,
                biPlanes = 1,
                biBitCount = 32
            };
            dib = NativeMethods.CreateDIBSection(hdcScreen, ref header, 0, out IntPtr bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero)
            {
                throw new InvalidOperationException("Недостаточно памяти для снимка экрана.");
            }

            previous = NativeMethods.SelectObject(memDc, dib);
            if (!NativeMethods.BitBlt(
                    memDc, 0, 0, bounds.Width, bounds.Height,
                    hdcScreen, bounds.X, bounds.Y,
                    NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
            {
                throw new InvalidOperationException("Windows не отдала изображение экрана.");
            }
            NativeMethods.GdiFlush(); // the DIB memory is read directly below

            // Format32bppPArgb is GDI+'s native fast path; the dimming pass also fixes the alpha channel.
            var raw = new Bitmap(bounds.Width, bounds.Height, bounds.Width * 4, PixelFormat.Format32bppPArgb, bits);
            Bitmap dimmed;
            try
            {
                dimTargetTaken = true;
                dimmed = dimTarget.GetAwaiter().GetResult();
                try
                {
                    DimInto(raw, dimmed, brightnessFactor256: 112, normalizeSourceAlpha: true);
                }
                catch
                {
                    dimmed.Dispose();
                    throw;
                }
            }
            catch
            {
                raw.Dispose();
                throw;
            }

            var frame = new CapturedFrame(raw, dimmed, dib);
            dib = IntPtr.Zero; // owned by the frame now
            return frame;
        }
        finally
        {
            if (!dimTargetTaken) DisposeWhenDone(dimTarget);
            if (previous != IntPtr.Zero) NativeMethods.SelectObject(memDc, previous);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            if (dib != IntPtr.Zero) NativeMethods.DeleteObject(dib);
            NativeMethods.ReleaseDC(IntPtr.Zero, hdcScreen);
        }
    }

    private static void DisposeWhenDone(Task<Bitmap> task) =>
        task.ContinueWith(t => { if (t.Status == TaskStatus.RanToCompletion) t.Result.Dispose(); }, TaskScheduler.Default);

    public static unsafe Bitmap CreateDimmedCopy(Bitmap source, int brightnessFactor256 = 112)
        => CreateDimmedCopyAndNormalizeAlpha(source, brightnessFactor256, normalizeSourceAlpha: false);

    public static unsafe Bitmap CreateDimmedCopyAndNormalizeAlpha(
        Bitmap source,
        int brightnessFactor256 = 112,
        bool normalizeSourceAlpha = true)
    {
        var dest = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
        try
        {
            DimInto(source, dest, brightnessFactor256, normalizeSourceAlpha);
        }
        catch
        {
            dest.Dispose();
            throw;
        }
        return dest;
    }

    /// <summary>Writes a dimmed, fully opaque copy of <paramref name="source"/> into <paramref name="dest"/> (same size).</summary>
    public static unsafe void DimInto(Bitmap source, Bitmap dest, int brightnessFactor256 = 112, bool normalizeSourceAlpha = true)
    {
        int w = source.Width;
        int h = source.Height;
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
                DimRow(s, d, w * 4, factor, normalizeSourceAlpha);
            });
        }
        finally
        {
            source.UnlockBits(srcData);
            dest.UnlockBits(dstData);
        }
    }

    /// <summary>d = s * factor / 256 with opaque alpha; optionally forces s's alpha to 255 in place. 8 px per AVX2 step.</summary>
    private static unsafe void DimRow(byte* s, byte* d, int bytes, int factor, bool normalizeSource)
    {
        int i = 0;
        if (Vector256.IsHardwareAccelerated)
        {
            var opaque = Vector256.Create(0xFF000000u).AsByte();
            var mul = Vector256.Create((ushort)factor);
            for (; i <= bytes - 32; i += 32)
            {
                var px = Vector256.Load(s + i);
                if (normalizeSource)
                {
                    px |= opaque;
                    px.Store(s + i);
                }
                var (lo, hi) = Vector256.Widen(px);
                lo = Vector256.ShiftRightLogical(lo * mul, 8);
                hi = Vector256.ShiftRightLogical(hi * mul, 8);
                (Vector256.Narrow(lo, hi) | opaque).Store(d + i);
            }
        }

        for (; i < bytes; i += 4)
        {
            if (normalizeSource) s[i + 3] = 255;
            d[i] = (byte)((s[i] * factor) >> 8);
            d[i + 1] = (byte)((s[i + 1] * factor) >> 8);
            d[i + 2] = (byte)((s[i + 2] * factor) >> 8);
            d[i + 3] = 255;
        }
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
