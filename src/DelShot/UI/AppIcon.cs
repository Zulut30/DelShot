using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace DelShot;

/// <summary>The app glyph: dark rounded tile, white crop corners and a red arrow (grey when paused).</summary>
public static class AppIcon
{
    /// <summary>Icon rendered at the notification-area size for the current DPI, so it is never rescaled.</summary>
    public static Icon CreateForTray(bool paused) => Create(paused, TrayIconSize());

    /// <summary>Renders the glyph at <paramref name="size"/> px (drawn on a 32-unit grid and scaled).</summary>
    public static Icon Create(bool paused = false, int size = 32)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);
            g.ScaleTransform(size / 32f, size / 32f);

            Color borderCol = paused ? Color.FromArgb(165, 140, 145, 155) : Color.FromArgb(215, 95, 165, 255);
            Color arrowCol = paused ? Color.FromArgb(220, 155, 160, 170) : Color.FromArgb(255, 255, 59, 48);

            using (var bgPath = Annotation.CreateRoundedRectPath(new RectangleF(1.5f, 1.5f, 29f, 29f), 7f))
            using (var bgBrush = new SolidBrush(Color.FromArgb(255, 24, 28, 36)))
            using (var borderPen = new Pen(borderCol, 1.6f))
            {
                g.FillPath(bgBrush, bgPath);
                g.DrawPath(borderPen, bgPath);
            }

            using (var cropPen = new Pen(Color.FromArgb(paused ? 140 : 225, 235, 242, 255), 2.0f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            })
            {
                g.DrawLine(cropPen, 7f, 11.5f, 7f, 7f);
                g.DrawLine(cropPen, 7f, 7f, 11.5f, 7f);
                g.DrawLine(cropPen, 25f, 20.5f, 25f, 25f);
                g.DrawLine(cropPen, 25f, 25f, 20.5f, 25f);
            }

            PointF[] arrow = Annotation.BuildArrowPolygon(new PointF(9.5f, 22.5f), new PointF(23.5f, 8.5f), 2.8f);
            if (arrow.Length > 0)
            {
                using var arrowBrush = new SolidBrush(arrowCol);
                g.FillPolygon(arrowBrush, arrow);
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        var cloned = (Icon)Icon.FromHandle(hIcon).Clone();
        NativeMethods.DestroyIcon(hIcon);
        return cloned;
    }

    private static int TrayIconSize()
    {
        try
        {
            int size = NativeMethods.GetSystemMetricsForDpi(NativeMethods.SM_CXSMICON, NativeMethods.GetDpiForSystem());
            return size >= 16 ? size : 16;
        }
        catch
        {
            return 32;
        }
    }
}
