using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace DelShot;

public enum DrawingTool
{
    Arrow,
    Line,
    Rectangle,
    Pen,
    Highlight,
    Text,
    Blur
}

public abstract class Annotation : IDisposable
{
    public Color Color { get; set; }
    public float StrokeWidth { get; set; }

    protected Annotation(Color color, float strokeWidth)
    {
        Color = color;
        StrokeWidth = strokeWidth;
    }

    public abstract Rectangle GetBounds();
    public abstract void Render(Graphics g, Bitmap? rawSource = null);
    public virtual bool IsValid => true;
    public virtual void Dispose() { }

    public static PointF SnapAngle45(PointF start, PointF end)
    {
        float dx = end.X - start.X;
        float dy = end.Y - start.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist < 1e-3f) return end;

        double angle = Math.Atan2(dy, dx);
        double snapped = Math.Round(angle / (Math.PI / 4.0)) * (Math.PI / 4.0);
        return new PointF(
            start.X + (float)(Math.Cos(snapped) * dist),
            start.Y + (float)(Math.Sin(snapped) * dist));
    }

    public static PointF[] BuildArrowPolygon(PointF start, PointF end, float strokeWidth)
    {
        float dx = end.X - start.X;
        float dy = end.Y - start.Y;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1f) return [];

        float ux = dx / len;
        float uy = dy / len;
        float nx = -uy;
        float ny = ux;

        float headLen = Math.Min(Math.Max(strokeWidth * 4.3f, 15f), len * 0.62f);
        float headHalfW = headLen * 0.45f;
        float neckBack = headLen * 0.78f;

        float tailHalfW = Math.Max(1.3f, strokeWidth * 0.34f);
        float neckHalfW = Math.Max(2.0f, strokeWidth * 0.64f);
        if (neckHalfW > headHalfW * 0.55f)
        {
            neckHalfW = headHalfW * 0.55f;
        }
        if (tailHalfW > neckHalfW)
        {
            tailHalfW = neckHalfW * 0.75f;
        }

        PointF tip = end;
        PointF wingLeft = new(end.X - ux * headLen + nx * headHalfW, end.Y - uy * headLen + ny * headHalfW);
        PointF notchLeft = new(end.X - ux * neckBack + nx * neckHalfW, end.Y - uy * neckBack + ny * neckHalfW);
        PointF tailLeft = new(start.X + nx * tailHalfW, start.Y + ny * tailHalfW);
        PointF tailRight = new(start.X - nx * tailHalfW, start.Y - ny * tailHalfW);
        PointF notchRight = new(end.X - ux * neckBack - nx * neckHalfW, end.Y - uy * neckBack - ny * neckHalfW);
        PointF wingRight = new(end.X - ux * headLen - nx * headHalfW, end.Y - uy * headLen - ny * headHalfW);

        return [tip, wingLeft, notchLeft, tailLeft, tailRight, notchRight, wingRight];
    }

    public static GraphicsPath CreateRoundedRectPath(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float r = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2f);
        if (r <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }

        float d = r * 2f;
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Bitmap RenderFinalImage(Bitmap rawCapture, Rectangle selection, IReadOnlyList<Annotation> annotations)
    {
        Rectangle clamped = Rectangle.Intersect(selection, new Rectangle(0, 0, rawCapture.Width, rawCapture.Height));
        if (clamped.Width <= 0 || clamped.Height <= 0)
        {
            throw new ArgumentException("Область выделения пуста.", nameof(selection));
        }

        var output = new Bitmap(clamped.Width, clamped.Height, PixelFormat.Format32bppRgb);
        using Graphics g = Graphics.FromImage(output);

        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(
            rawCapture,
            new Rectangle(0, 0, clamped.Width, clamped.Height),
            clamped,
            GraphicsUnit.Pixel);

        g.CompositingMode = CompositingMode.SourceOver;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        g.TranslateTransform(-clamped.X, -clamped.Y);
        foreach (Annotation ann in annotations)
        {
            if (ann.IsValid)
            {
                ann.Render(g, rawCapture);
            }
        }

        return output;
    }
}

public sealed class ArrowAnnotation : Annotation
{
    public PointF Start { get; set; }
    public PointF End { get; set; }

    public ArrowAnnotation(PointF start, PointF end, Color color, float strokeWidth)
        : base(color, strokeWidth)
    {
        Start = start;
        End = end;
    }

    public override bool IsValid
    {
        get
        {
            float dx = End.X - Start.X;
            float dy = End.Y - Start.Y;
            return dx * dx + dy * dy >= 36f; // >= 6px
        }
    }

    public override Rectangle GetBounds()
    {
        int pad = (int)Math.Ceiling(StrokeWidth * 3.0f) + 18;
        int minX = (int)Math.Floor(Math.Min(Start.X, End.X)) - pad;
        int minY = (int)Math.Floor(Math.Min(Start.Y, End.Y)) - pad;
        int maxX = (int)Math.Ceiling(Math.Max(Start.X, End.X)) + pad;
        int maxY = (int)Math.Ceiling(Math.Max(Start.Y, End.Y)) + pad;
        return Rectangle.FromLTRB(minX, minY, maxX, maxY);
    }

    public override void Render(Graphics g, Bitmap? rawSource = null)
    {
        PointF[] poly = BuildArrowPolygon(Start, End, StrokeWidth);
        if (poly.Length == 0) return;

        float tailR = Math.Max(1.3f, StrokeWidth * 0.34f);

        // Soft drop shadow for contrast on any background
        var shadowPoly = new PointF[poly.Length];
        for (int i = 0; i < poly.Length; i++)
        {
            shadowPoly[i] = new PointF(poly[i].X + 1.5f, poly[i].Y + 2.0f);
        }

        using (var shadowBrush = new SolidBrush(Color.FromArgb(105, 0, 0, 0)))
        {
            g.FillPolygon(shadowBrush, shadowPoly);
            g.FillEllipse(shadowBrush, Start.X + 1.5f - tailR, Start.Y + 2.0f - tailR, tailR * 2f, tailR * 2f);
        }

        // Subtle crisp dark outline so light colors (yellow/white) stand out on white backgrounds
        using (var outlinePen = new Pen(Color.FromArgb(120, 0, 0, 0), 1.4f) { LineJoin = LineJoin.Round })
        {
            g.DrawPolygon(outlinePen, poly);
        }

        using var fillBrush = new SolidBrush(Color);
        g.FillPolygon(fillBrush, poly);
        g.FillEllipse(fillBrush, Start.X - tailR, Start.Y - tailR, tailR * 2f, tailR * 2f);
    }
}

public sealed class LineAnnotation : Annotation
{
    public PointF Start { get; set; }
    public PointF End { get; set; }

    public LineAnnotation(PointF start, PointF end, Color color, float strokeWidth)
        : base(color, strokeWidth)
    {
        Start = start;
        End = end;
    }

    public override bool IsValid
    {
        get
        {
            float dx = End.X - Start.X;
            float dy = End.Y - Start.Y;
            return dx * dx + dy * dy >= 16f;
        }
    }

    public override Rectangle GetBounds()
    {
        int pad = (int)Math.Ceiling(StrokeWidth) + 10;
        int minX = (int)Math.Floor(Math.Min(Start.X, End.X)) - pad;
        int minY = (int)Math.Floor(Math.Min(Start.Y, End.Y)) - pad;
        int maxX = (int)Math.Ceiling(Math.Max(Start.X, End.X)) + pad;
        int maxY = (int)Math.Ceiling(Math.Max(Start.Y, End.Y)) + pad;
        return Rectangle.FromLTRB(minX, minY, maxX, maxY);
    }

    public override void Render(Graphics g, Bitmap? rawSource = null)
    {
        using (var shadowPen = new Pen(Color.FromArgb(95, 0, 0, 0), StrokeWidth + 1.5f)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        })
        {
            g.DrawLine(shadowPen, Start.X + 1.2f, Start.Y + 1.8f, End.X + 1.2f, End.Y + 1.8f);
        }

        using var pen = new Pen(Color, StrokeWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawLine(pen, Start, End);
    }
}

public sealed class RectAnnotation : Annotation
{
    public PointF Start { get; set; }
    public PointF End { get; set; }

    public RectAnnotation(PointF start, PointF end, Color color, float strokeWidth)
        : base(color, strokeWidth)
    {
        Start = start;
        End = end;
    }

    public RectangleF NormalizedRect => RectangleF.FromLTRB(
        Math.Min(Start.X, End.X),
        Math.Min(Start.Y, End.Y),
        Math.Max(Start.X, End.X),
        Math.Max(Start.Y, End.Y));

    public override bool IsValid
    {
        get
        {
            var r = NormalizedRect;
            return r.Width >= 4f && r.Height >= 4f;
        }
    }

    public override Rectangle GetBounds()
    {
        var r = NormalizedRect;
        int pad = (int)Math.Ceiling(StrokeWidth) + 10;
        return Rectangle.FromLTRB(
            (int)Math.Floor(r.Left) - pad,
            (int)Math.Floor(r.Top) - pad,
            (int)Math.Ceiling(r.Right) + pad,
            (int)Math.Ceiling(r.Bottom) + pad);
    }

    public override void Render(Graphics g, Bitmap? rawSource = null)
    {
        var r = NormalizedRect;
        if (r.Width < 1f || r.Height < 1f) return;

        float radius = Math.Min(6f, Math.Min(r.Width, r.Height) * 0.18f);

        var shadowRect = new RectangleF(r.X + 1.2f, r.Y + 1.8f, r.Width, r.Height);
        using (var shadowPath = CreateRoundedRectPath(shadowRect, radius))
        using (var shadowPen = new Pen(Color.FromArgb(95, 0, 0, 0), StrokeWidth + 1.5f) { LineJoin = LineJoin.Round })
        {
            g.DrawPath(shadowPen, shadowPath);
        }

        using var path = CreateRoundedRectPath(r, radius);
        using var pen = new Pen(Color, StrokeWidth) { LineJoin = LineJoin.Round };
        g.DrawPath(pen, path);
    }
}

public sealed class PenAnnotation : Annotation
{
    public List<PointF> Points { get; } = [];
    private float _minX = float.MaxValue, _minY = float.MaxValue, _maxX = float.MinValue, _maxY = float.MinValue;

    public PenAnnotation(PointF start, Color color, float strokeWidth)
        : base(color, strokeWidth)
    {
        AddPoint(start);
    }

    public void AddPoint(PointF pt)
    {
        if (Points.Count > 0)
        {
            var last = Points[^1];
            float dx = pt.X - last.X;
            float dy = pt.Y - last.Y;
            if (dx * dx + dy * dy < 3.5f) return;
        }

        Points.Add(pt);
        if (pt.X < _minX) _minX = pt.X;
        if (pt.Y < _minY) _minY = pt.Y;
        if (pt.X > _maxX) _maxX = pt.X;
        if (pt.Y > _maxY) _maxY = pt.Y;
    }

    public override bool IsValid => Points.Count >= 2;

    public override Rectangle GetBounds()
    {
        if (Points.Count == 0) return Rectangle.Empty;
        int pad = (int)Math.Ceiling(StrokeWidth) + 10;
        return Rectangle.FromLTRB(
            (int)Math.Floor(_minX) - pad,
            (int)Math.Floor(_minY) - pad,
            (int)Math.Ceiling(_maxX) + pad,
            (int)Math.Ceiling(_maxY) + pad);
    }

    public override void Render(Graphics g, Bitmap? rawSource = null)
    {
        if (Points.Count < 2) return;

        var pts = Points.ToArray();
        using (var path = new GraphicsPath())
        {
            path.AddLines(pts);

            using (var shadowMatrix = new Matrix())
            {
                shadowMatrix.Translate(1.2f, 1.8f);
                using var shadowPath = (GraphicsPath)path.Clone();
                shadowPath.Transform(shadowMatrix);
                using var shadowPen = new Pen(Color.FromArgb(90, 0, 0, 0), StrokeWidth + 1.5f)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                    LineJoin = LineJoin.Round
                };
                g.DrawPath(shadowPen, shadowPath);
            }

            using var pen = new Pen(Color, StrokeWidth)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
            g.DrawPath(pen, path);
        }
    }
}

public sealed class HighlightAnnotation : Annotation
{
    public List<PointF> Points { get; } = [];
    private float _minX = float.MaxValue, _minY = float.MaxValue, _maxX = float.MinValue, _maxY = float.MinValue;

    public HighlightAnnotation(PointF start, Color color, float strokeWidth)
        : base(color, strokeWidth)
    {
        AddPoint(start);
    }

    public void AddPoint(PointF pt)
    {
        if (Points.Count > 0)
        {
            var last = Points[^1];
            float dx = pt.X - last.X;
            float dy = pt.Y - last.Y;
            if (dx * dx + dy * dy < 4.0f) return;
        }

        Points.Add(pt);
        if (pt.X < _minX) _minX = pt.X;
        if (pt.Y < _minY) _minY = pt.Y;
        if (pt.X > _maxX) _maxX = pt.X;
        if (pt.Y > _maxY) _maxY = pt.Y;
    }

    private float MarkerWidth => Math.Max(16f, StrokeWidth * 4.5f);

    public override bool IsValid => Points.Count >= 2;

    public override Rectangle GetBounds()
    {
        if (Points.Count == 0) return Rectangle.Empty;
        int pad = (int)Math.Ceiling(MarkerWidth) + 8;
        return Rectangle.FromLTRB(
            (int)Math.Floor(_minX) - pad,
            (int)Math.Floor(_minY) - pad,
            (int)Math.Ceiling(_maxX) + pad,
            (int)Math.Ceiling(_maxY) + pad);
    }

    public override void Render(Graphics g, Bitmap? rawSource = null)
    {
        if (Points.Count < 2) return;

        using var path = new GraphicsPath();
        path.AddLines(Points.ToArray());
        using var pen = new Pen(Color.FromArgb(95, Color.R, Color.G, Color.B), MarkerWidth)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawPath(pen, path);
    }
}

public sealed class TextAnnotation : Annotation
{
    public PointF Location { get; set; }
    public string Text { get; set; }
    public float FontSizePx { get; set; }

    public TextAnnotation(PointF location, string text, Color color, float strokeWidth, float dpiScale = 1f)
        : base(color, strokeWidth)
    {
        Location = location;
        Text = text;
        FontSizePx = Math.Clamp((14f + strokeWidth * 2.2f) * dpiScale, 14f, 72f);
    }

    public override bool IsValid => !string.IsNullOrWhiteSpace(Text);

    public override Rectangle GetBounds()
    {
        if (string.IsNullOrWhiteSpace(Text)) return Rectangle.Empty;
        using var font = new Font("Segoe UI", FontSizePx, FontStyle.Bold, GraphicsUnit.Pixel);
        Size sz = TextRenderer.MeasureText(Text, font);
        return new Rectangle(
            (int)Math.Floor(Location.X) - 6,
            (int)Math.Floor(Location.Y) - 6,
            sz.Width + 24,
            sz.Height + 16);
    }

    public override void Render(Graphics g, Bitmap? rawSource = null)
    {
        if (string.IsNullOrWhiteSpace(Text)) return;

        using var font = new Font("Segoe UI", FontSizePx, FontStyle.Bold, GraphicsUnit.Pixel);
        using var shadowBrush = new SolidBrush(Color.FromArgb(165, 0, 0, 0));
        using var mainBrush = new SolidBrush(Color);

        // Crisp 4-way outline shadow + drop offset for high contrast on any background
        g.DrawString(Text, font, shadowBrush, Location.X + 1.5f, Location.Y + 1.8f);
        g.DrawString(Text, font, shadowBrush, Location.X - 0.8f, Location.Y + 0.8f);
        g.DrawString(Text, font, mainBrush, Location.X, Location.Y);
    }
}

public sealed class BlurAnnotation : Annotation
{
    public PointF Start { get; set; }
    public PointF End { get; set; }
    private Bitmap? _cachedPatch;
    private Rectangle _cachedRect;

    public BlurAnnotation(PointF start, PointF end, float strokeWidth)
        : base(Color.Transparent, strokeWidth)
    {
        Start = start;
        End = end;
    }

    public Rectangle PixelRect => Rectangle.FromLTRB(
        (int)Math.Floor(Math.Min(Start.X, End.X)),
        (int)Math.Floor(Math.Min(Start.Y, End.Y)),
        (int)Math.Ceiling(Math.Max(Start.X, End.X)),
        (int)Math.Ceiling(Math.Max(Start.Y, End.Y)));

    public override bool IsValid
    {
        get
        {
            var r = PixelRect;
            return r.Width >= 6 && r.Height >= 6;
        }
    }

    public override Rectangle GetBounds()
    {
        var r = PixelRect;
        r.Inflate(4, 4);
        return r;
    }

    public void RefreshCache(Bitmap rawSource)
    {
        var rect = Rectangle.Intersect(PixelRect, new Rectangle(0, 0, rawSource.Width, rawSource.Height));
        if (rect.Width <= 0 || rect.Height <= 0) return;
        if (_cachedPatch is not null && _cachedRect == rect) return;

        _cachedPatch?.Dispose();
        int blockSize = Math.Clamp((int)(StrokeWidth * 3f), 8, 28);
        _cachedPatch = ScreenCapture.CreatePixelatedPatch(rawSource, rect, blockSize);
        _cachedRect = rect;
    }

    public override void Render(Graphics g, Bitmap? rawSource = null)
    {
        if (rawSource is not null)
        {
            RefreshCache(rawSource);
        }

        if (_cachedPatch is not null && _cachedRect.Width > 0 && _cachedRect.Height > 0)
        {
            var prevInterp = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.DrawImageUnscaled(_cachedPatch, _cachedRect.X, _cachedRect.Y);
            g.InterpolationMode = prevInterp;
        }
    }

    public override void Dispose()
    {
        _cachedPatch?.Dispose();
        _cachedPatch = null;
    }
}
