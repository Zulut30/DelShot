using System.Drawing;
using System.Drawing.Drawing2D;

namespace DelShot;

/// <summary>Shared visual language: dark glass surfaces, one blue accent, soft shadows.</summary>
public static class Theme
{
    public static readonly Color Accent = Color.FromArgb(10, 132, 255);
    public static readonly Color AccentTop = Color.FromArgb(52, 156, 255);
    public static readonly Color AccentBottom = Color.FromArgb(10, 112, 238);
    public static readonly Color SelectionLine = Color.FromArgb(64, 160, 255);
    public static readonly Color SurfaceTop = Color.FromArgb(246, 42, 45, 54);
    public static readonly Color SurfaceBottom = Color.FromArgb(246, 25, 27, 34);
    public static readonly Color Border = Color.FromArgb(40, 255, 255, 255);
    public static readonly Color TextPrimary = Color.FromArgb(244, 246, 250);
    public static readonly Color TextSecondary = Color.FromArgb(160, 167, 180);
    public static readonly Color Icon = Color.FromArgb(206, 212, 222);
    public static readonly Color SuccessTop = Color.FromArgb(58, 214, 102);
    public static readonly Color SuccessBottom = Color.FromArgb(34, 176, 76);
    public static readonly Color Danger = Color.FromArgb(255, 69, 58);

    public const string FontRegular = "Segoe UI";
    public const string FontSemibold = "Segoe UI Semibold";

    private static readonly StringFormat Typographic = CreateTypographic();

    private static StringFormat CreateTypographic()
    {
        var sf = (StringFormat)StringFormat.GenericTypographic.Clone();
        sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
        return sf;
    }

    public static GraphicsPath RoundRect(RectangleF r, float radius) => Annotation.CreateRoundedRectPath(r, radius);

    public static SizeF Measure(Graphics g, string text, Font font) =>
        text.Length == 0 ? SizeF.Empty : g.MeasureString(text, font, PointF.Empty, Typographic);

    /// <summary>Draws text left-aligned at <paramref name="x"/>, vertically centered on <paramref name="centerY"/>.</summary>
    public static float DrawText(Graphics g, string text, Font font, Color color, float x, float centerY)
    {
        SizeF sz = Measure(g, text, font);
        using var brush = new SolidBrush(color);
        g.DrawString(text, font, brush, x, centerY - sz.Height / 2f, Typographic);
        return sz.Width;
    }

    /// <summary>Layered soft drop shadow approximated with stacked translucent rounded rects.</summary>
    public static void DrawSoftShadow(Graphics g, RectangleF rect, float radius, float s, float spread = 10f, int strength = 56)
    {
        const int steps = 6;
        int alpha = Math.Max(1, strength / steps);
        using var brush = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0));
        for (int i = steps; i >= 1; i--)
        {
            float grow = spread * s * i / steps;
            var r = new RectangleF(rect.X - grow, rect.Y - grow + 2.5f * s, rect.Width + grow * 2f, rect.Height + grow * 2f);
            using var path = RoundRect(r, radius + grow);
            g.FillPath(brush, path);
        }
    }

    /// <summary>Dark glass panel: soft shadow, vertical gradient, hairline border and a top inner highlight.</summary>
    public static void DrawSurface(Graphics g, RectangleF rect, float radius, float s, float shadowSpread = 10f, int shadowStrength = 56)
    {
        if (shadowSpread > 0)
        {
            DrawSoftShadow(g, rect, radius, s, shadowSpread, shadowStrength);
        }

        using var path = RoundRect(rect, radius);
        using (var fill = new LinearGradientBrush(Inflate(rect, 0, 1), SurfaceTop, SurfaceBottom, LinearGradientMode.Vertical))
        {
            g.FillPath(fill, path);
        }

        var inner = Inflate(rect, -1f, -1f);
        if (inner.Width > 2 && inner.Height > 2)
        {
            using var innerPath = RoundRect(inner, Math.Max(0f, radius - 1f));
            using var hlBrush = new LinearGradientBrush(Inflate(inner, 0, 1), Color.FromArgb(30, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical);
            var blend = new Blend { Positions = [0f, 0.45f, 1f], Factors = [0f, 1f, 1f] };
            hlBrush.Blend = blend;
            using var hlPen = new Pen(hlBrush, 1f);
            g.DrawPath(hlPen, innerPath);
        }

        using var border = new Pen(Border, Math.Max(1f, 0.8f * s));
        g.DrawPath(border, path);
    }

    /// <summary>Glossy vertical-gradient button face with an inner top highlight.</summary>
    public static void DrawGlossyFace(Graphics g, RectangleF rect, float radius, Color top, Color bottom)
    {
        using var path = RoundRect(rect, radius);
        using (var fill = new LinearGradientBrush(Inflate(rect, 0, 1), top, bottom, LinearGradientMode.Vertical))
        {
            g.FillPath(fill, path);
        }

        var inner = Inflate(rect, -0.8f, -0.8f);
        using var innerPath = RoundRect(inner, Math.Max(0f, radius - 0.8f));
        using var hlBrush = new LinearGradientBrush(Inflate(inner, 0, 1), Color.FromArgb(70, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Vertical);
        hlBrush.Blend = new Blend { Positions = [0f, 0.5f, 1f], Factors = [0f, 1f, 1f] };
        using var hlPen = new Pen(hlBrush, 1f);
        g.DrawPath(hlPen, innerPath);
    }

    /// <summary>Small key cap chip ("Ctrl+Z"); returns its width.</summary>
    public static float DrawKeyCap(Graphics g, string key, float x, float centerY, float s, Font font)
    {
        SizeF sz = Measure(g, key, font);
        float padX = 5.5f * s;
        float h = Math.Max(sz.Height + 3f * s, 17f * s);
        float w = Math.Max(sz.Width + padX * 2f, h);
        var rect = new RectangleF(x, centerY - h / 2f, w, h);

        using (var path = RoundRect(rect, 4.5f * s))
        {
            using var fill = new SolidBrush(Color.FromArgb(30, 255, 255, 255));
            using var border = new Pen(Color.FromArgb(46, 255, 255, 255), Math.Max(1f, 0.8f * s));
            g.FillPath(fill, path);
            g.DrawPath(border, path);
        }

        // Key "depth": slightly darker bottom edge
        using (var depth = new Pen(Color.FromArgb(70, 0, 0, 0), Math.Max(1f, 0.9f * s)))
        {
            float r = 4.5f * s;
            g.DrawLine(depth, rect.Left + r, rect.Bottom + 0.6f * s, rect.Right - r, rect.Bottom + 0.6f * s);
        }

        DrawText(g, key, font, TextPrimary, x + (w - sz.Width) / 2f, centerY);
        return w;
    }

    public static Color Lighten(Color c, float amount) => Color.FromArgb(
        c.A,
        (int)Math.Round(c.R + (255 - c.R) * amount),
        (int)Math.Round(c.G + (255 - c.G) * amount),
        (int)Math.Round(c.B + (255 - c.B) * amount));

    public static RectangleF Inflate(RectangleF r, float x, float y)
    {
        var copy = r;
        copy.Inflate(x, y);
        return copy;
    }
}
