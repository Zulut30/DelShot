using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace DelShot;

public enum ToastKind
{
    Success,
    Info,
    Error
}

/// <summary>
/// Notification card rendered into a per-pixel-alpha layered window: anti-aliased corners,
/// soft shadow, slide/fade animation and a thin countdown line. Click-through and never activates.
/// </summary>
public sealed class ToastForm : Form
{
    private const int FadeInMs = 180;
    private const int VisibleMs = 1900;
    private const int FadeOutMs = 240;

    private readonly string _title;
    private readonly string? _subtitle;
    private readonly Color _accent;
    private readonly ToastKind _kind;
    private readonly float _scale;
    private readonly Rectangle _windowBounds;   // final position, includes shadow margin
    private readonly RectangleF _cardRect;      // card inside the window bitmap
    private readonly int _slide;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly Stopwatch _clock = new();

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW
                        | NativeMethods.WS_EX_TOPMOST
                        | NativeMethods.WS_EX_NOACTIVATE
                        | WS_EX_LAYERED
                        | WS_EX_TRANSPARENT;
            return cp;
        }
    }

    private ToastForm(string message, Color accent, ToastKind kind, Rectangle monitorBounds, float scale)
    {
        (_title, _subtitle) = SplitMessage(message);
        _accent = accent;
        _kind = kind;
        _scale = scale;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;

        SizeF card = MeasureCard(_title, _subtitle, scale);
        int shadow = ShadowMargin(scale);
        int w = (int)Math.Ceiling(card.Width) + shadow * 2;
        int h = (int)Math.Ceiling(card.Height) + shadow * 2;
        _cardRect = new RectangleF(shadow, shadow, card.Width, card.Height);

        int margin = (int)Math.Round(20 * scale);
        int x = monitorBounds.Right - w - margin + shadow;
        int y = monitorBounds.Bottom - h - margin - (int)Math.Round(42 * scale) + shadow;
        _windowBounds = new Rectangle(x, y, w, h);
        _slide = (int)Math.Round(14 * scale);
        Bounds = _windowBounds;

        _timer = new System.Windows.Forms.Timer { Interval = 15 };
        _timer.Tick += (_, _) => Animate();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _clock.Start();
        Animate();
        _timer.Start();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            m.Result = (IntPtr)NativeMethods.MA_NOACTIVATE;
            return;
        }
        if (m.Msg == NativeMethods.WM_DPICHANGED)
        {
            return;
        }
        base.WndProc(ref m);
    }

    private void Animate()
    {
        double t = _clock.Elapsed.TotalMilliseconds;
        double alpha;
        double offset;
        double remaining;

        if (t < FadeInMs)
        {
            double p = EaseOutCubic(t / FadeInMs);
            alpha = p;
            offset = (1 - p) * _slide;
            remaining = 1;
        }
        else if (t < FadeInMs + VisibleMs)
        {
            alpha = 1;
            offset = 0;
            remaining = 1 - (t - FadeInMs) / VisibleMs;
        }
        else if (t < FadeInMs + VisibleMs + FadeOutMs)
        {
            double p = (t - FadeInMs - VisibleMs) / FadeOutMs;
            alpha = 1 - p;
            offset = 0;
            remaining = 0;
        }
        else
        {
            _timer.Stop();
            Close();
            Dispose();
            return;
        }

        Present((byte)Math.Clamp(alpha * 255, 0, 255), (int)Math.Round(offset), (float)remaining);
    }

    private static double EaseOutCubic(double x)
    {
        double inv = 1 - Math.Clamp(x, 0, 1);
        return 1 - inv * inv * inv;
    }

    private void Present(byte alpha, int yOffset, float remaining)
    {
        if (!IsHandleCreated) return;

        using var bmp = new Bitmap(_windowBounds.Width, _windowBounds.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            Theme.DrawSoftShadow(g, _cardRect, 13f * _scale, _scale, spread: 11f, strength: 90);
            PaintCard(g, _cardRect, _title, _subtitle, _accent, _kind, _scale, remaining);
        }

        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr memDc = NativeMethods.CreateCompatibleDC(screenDc);
        IntPtr hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr oldBitmap = NativeMethods.SelectObject(memDc, hBitmap);
        try
        {
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new NativeMethods.POINT { X = 0, Y = 0 };
            var dst = new NativeMethods.POINT { X = _windowBounds.X, Y = _windowBounds.Y + yOffset };
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = alpha, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, ULW_ALPHA);
        }
        finally
        {
            NativeMethods.SelectObject(memDc, oldBitmap);
            NativeMethods.DeleteObject(hBitmap);
            NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    // ---- Layout & painting (static so it can be previewed off-screen) ----

    public static int ShadowMargin(float s) => (int)Math.Ceiling(16 * s);

    public static (string Title, string? Subtitle) SplitMessage(string message)
    {
        int idx = message.IndexOf('•');
        if (idx <= 0) return (message.Trim(), null);
        string title = message[..idx].Trim();
        string sub = message[(idx + 1)..].Trim();
        return (title, sub.Length > 0 ? sub : null);
    }

    public static SizeF MeasureCard(string title, string? subtitle, float s)
    {
        using var tmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(tmp);
        using var titleFont = new Font(Theme.FontSemibold, 14.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var subFont = new Font(Theme.FontRegular, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);

        float textW = Theme.Measure(g, title, titleFont).Width;
        if (subtitle is not null)
        {
            textW = Math.Max(textW, Theme.Measure(g, subtitle, subFont).Width);
        }

        float maxText = 380f * s;
        float w = 14f * s + 34f * s + 13f * s + Math.Min(textW, maxText) + 20f * s;
        float h = (subtitle is null ? 58f : 66f) * s;
        return new SizeF((float)Math.Ceiling(w), (float)Math.Ceiling(h));
    }

    public static void PaintCard(Graphics g, RectangleF card, string title, string? subtitle, Color accent, ToastKind kind, float s, float remaining)
    {
        float radius = 13f * s;
        Theme.DrawSurface(g, card, radius, s, shadowSpread: 0);

        // Icon badge
        float iconD = 34f * s;
        var iconRect = new RectangleF(card.X + 14f * s, card.Y + (card.Height - iconD) / 2f, iconD, iconD);
        using (var badge = new SolidBrush(Color.FromArgb(48, accent)))
        {
            g.FillEllipse(badge, iconRect);
        }
        using (var ring = new Pen(Color.FromArgb(90, accent), Math.Max(1f, 0.9f * s)))
        {
            g.DrawEllipse(ring, iconRect);
        }
        DrawKindGlyph(g, iconRect, kind, Theme.Lighten(accent, 0.28f), s);

        // Text
        using var titleFont = new Font(Theme.FontSemibold, 14.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var subFont = new Font(Theme.FontRegular, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        float textX = iconRect.Right + 13f * s;
        float textW = card.Right - 20f * s - textX;
        using var sf = new StringFormat(StringFormat.GenericTypographic)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap,
            LineAlignment = StringAlignment.Center
        };

        float cy = card.Y + card.Height / 2f;
        if (subtitle is null)
        {
            using var tb = new SolidBrush(Theme.TextPrimary);
            g.DrawString(title, titleFont, tb, new RectangleF(textX, cy - 12f * s, textW, 24f * s), sf);
        }
        else
        {
            using var tb = new SolidBrush(Theme.TextPrimary);
            using var sb = new SolidBrush(Theme.TextSecondary);
            g.DrawString(title, titleFont, tb, new RectangleF(textX, cy - 21f * s, textW, 22f * s), sf);
            g.DrawString(subtitle, subFont, sb, new RectangleF(textX, cy + 1f * s, textW, 20f * s), sf);
        }

        // Countdown line along the bottom edge
        if (remaining > 0.001f)
        {
            var state = g.Save();
            using var clip = Theme.RoundRect(card, radius);
            g.SetClip(clip);
            float lineH = 2.5f * s;
            var line = new RectangleF(card.X, card.Bottom - lineH, card.Width * Math.Clamp(remaining, 0f, 1f), lineH);
            using var lineBrush = new SolidBrush(Color.FromArgb(200, accent));
            g.FillRectangle(lineBrush, line);
            g.Restore(state);
        }
    }

    private static void DrawKindGlyph(Graphics g, RectangleF r, ToastKind kind, Color color, float s)
    {
        float cx = r.X + r.Width / 2f;
        float cy = r.Y + r.Height / 2f;
        using var pen = new Pen(color, 2.3f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        switch (kind)
        {
            case ToastKind.Success:
                g.DrawLines(pen, [new PointF(cx - 6.5f * s, cy + 0.5f * s), new PointF(cx - 2f * s, cy + 5f * s), new PointF(cx + 7f * s, cy - 5f * s)]);
                break;

            case ToastKind.Error:
            {
                g.DrawLine(pen, cx, cy - 7f * s, cx, cy + 1.5f * s);
                using var dot = new SolidBrush(color);
                float d = 1.6f * s;
                g.FillEllipse(dot, cx - d, cy + 5.5f * s - d, d * 2f, d * 2f);
                break;
            }

            default:
            {
                // Selection brackets glyph (app identity)
                using var thin = new Pen(color, 2f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                float h = 7.5f * s;
                float l = 4.5f * s;
                g.DrawLines(thin, [new PointF(cx - h, cy - h + l), new PointF(cx - h, cy - h), new PointF(cx - h + l, cy - h)]);
                g.DrawLines(thin, [new PointF(cx + h - l, cy - h), new PointF(cx + h, cy - h), new PointF(cx + h, cy - h + l)]);
                g.DrawLines(thin, [new PointF(cx + h, cy + h - l), new PointF(cx + h, cy + h), new PointF(cx + h - l, cy + h)]);
                g.DrawLines(thin, [new PointF(cx - h + l, cy + h), new PointF(cx - h, cy + h), new PointF(cx - h, cy + h - l)]);
                using var dot = new SolidBrush(color);
                float d = 2f * s;
                g.FillEllipse(dot, cx - d, cy - d, d * 2f, d * 2f);
                break;
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }

    public static void ShowToast(string message, Point screenAnchor, Color? accent = null, ToastKind kind = ToastKind.Success)
    {
        var (monBounds, scale) = ScreenCapture.GetMonitorInfoAtPhysicalPoint(screenAnchor);
        var toast = new ToastForm(message, accent ?? Color.FromArgb(0x34, 0xC7, 0x59), kind, monBounds, scale);
        toast.Show();
    }

    // ---- Layered window interop ----

    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int ULW_ALPHA = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(
        IntPtr hwnd, IntPtr hdcDst, ref NativeMethods.POINT pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref NativeMethods.POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
}
