using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text.RegularExpressions;

namespace DelShot;

public enum ToolbarItemKind
{
    Tool,
    ColorSwatch,
    Undo,
    Save,
    Copy,
    Cancel
}

public sealed class ToolbarItem
{
    public ToolbarItemKind Kind { get; init; }
    public DrawingTool? Tool { get; init; }
    public Color? SwatchColor { get; init; }
    public string Tooltip { get; init; } = "";
    /// <summary>Keyboard shortcut shown as key caps in the tooltip ("A / B" renders two caps).</summary>
    public string Shortcut { get; init; } = "";
    public Rectangle Bounds { get; set; }
}

public sealed class ToolbarLayout
{
    public Rectangle BarBounds { get; init; }
    public List<ToolbarItem> Items { get; } = [];
    public float Scale { get; init; } = 1f;
    public Rectangle MonitorClientBounds { get; init; }
    /// <summary>Tooltips and HUD go on the side of the bar facing away from the selection.</summary>
    public bool PopupsBelow { get; init; } = true;

    public ToolbarItem? HitTest(Point pt)
    {
        if (!BarBounds.Contains(pt)) return null;
        foreach (var item in Items)
        {
            if (item.Bounds.Contains(pt)) return item;
        }
        return null;
    }

    public Rectangle GetPaintBounds()
    {
        var r = BarBounds;
        int pad = (int)Math.Ceiling(50 * Scale);
        r.Inflate(pad, pad);
        return r;
    }
}

public static class ToolbarRenderer
{
    public static readonly (Color Color, string Name)[] Palette =
    [
        (Color.FromArgb(0xFF, 0x3B, 0x30), "Красный"),
        (Color.FromArgb(0xFF, 0xCC, 0x00), "Жёлтый"),
        (Color.FromArgb(0x34, 0xC7, 0x59), "Зелёный"),
        (Color.FromArgb(0x0A, 0x84, 0xFF), "Синий"),
        (Color.FromArgb(0xFF, 0xFF, 0xFF), "Белый"),
        (Color.FromArgb(0x1C, 0x1C, 0x1E), "Чёрный")
    ];

    private static readonly Regex KeyCapToken = new(@"\[([^\]]+)\]", RegexOptions.Compiled);

    public static ToolbarLayout ComputeLayout(
        Rectangle selectionClient,
        Rectangle virtualBounds,
        Rectangle? monitorClientOverride = null,
        float? dpiScaleOverride = null)
    {
        Rectangle monClient;
        float scale;

        if (monitorClientOverride.HasValue && dpiScaleOverride.HasValue)
        {
            monClient = monitorClientOverride.Value;
            scale = dpiScaleOverride.Value;
        }
        else
        {
            var anchorScreen = new Point(
                selectionClient.Right + virtualBounds.X,
                selectionClient.Bottom + virtualBounds.Y);
            var (monScreen, dpiScale) = ScreenCapture.GetMonitorInfoAtPhysicalPoint(anchorScreen);
            monClient = new Rectangle(
                monScreen.X - virtualBounds.X,
                monScreen.Y - virtualBounds.Y,
                monScreen.Width,
                monScreen.Height);
            scale = dpiScale;
        }

        int padX = (int)Math.Round(8 * scale);
        int padY = (int)Math.Round(7 * scale);
        int btnSize = (int)Math.Round(34 * scale);
        int gap = (int)Math.Round(2 * scale);
        int divW = (int)Math.Round(13 * scale);
        int swatchSize = (int)Math.Round(24 * scale);
        int swatchGap = (int)Math.Round(2 * scale);
        int copyBtnW = (int)Math.Round(124 * scale);
        int barH = btnSize + padY * 2;

        var specs = new List<(ToolbarItem Item, int Width, int Height, int RightGap)>();

        void AddTool(DrawingTool tool, string tip, string key)
        {
            specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Tool, Tool = tool, Tooltip = tip, Shortcut = key }, btnSize, btnSize, gap));
        }

        AddTool(DrawingTool.Arrow, "Стрелка", "1");
        AddTool(DrawingTool.Line, "Линия", "2");
        AddTool(DrawingTool.Rectangle, "Рамка", "3");
        AddTool(DrawingTool.Pen, "Карандаш", "4");
        AddTool(DrawingTool.Highlight, "Маркер", "5");
        AddTool(DrawingTool.Text, "Текст", "6");
        AddTool(DrawingTool.Blur, "Размытие", "7");

        var lastTool = specs[^1];
        specs[^1] = (lastTool.Item, lastTool.Width, lastTool.Height, divW);

        for (int i = 0; i < Palette.Length; i++)
        {
            var (col, name) = Palette[i];
            int rg = i == Palette.Length - 1 ? divW : swatchGap;
            specs.Add((new ToolbarItem { Kind = ToolbarItemKind.ColorSwatch, SwatchColor = col, Tooltip = name }, swatchSize, swatchSize, rg));
        }

        specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Undo, Tooltip = "Отменить", Shortcut = "Ctrl+Z" }, btnSize, btnSize, gap));
        specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Save, Tooltip = "Сохранить PNG", Shortcut = "Ctrl+S" }, btnSize, btnSize, gap + (int)Math.Round(4 * scale)));
        specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Copy, Tooltip = "Копировать", Shortcut = "Enter / Ctrl+C" }, copyBtnW, btnSize, gap + (int)Math.Round(2 * scale)));
        specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Cancel, Tooltip = "Закрыть", Shortcut = "Esc" }, btnSize, btnSize, 0));

        int contentW = 0;
        foreach (var s in specs) contentW += s.Width + s.RightGap;
        int barW = contentW + padX * 2;

        int margin = (int)Math.Round(10 * scale);
        int barX = selectionClient.Right - barW;
        int barY = selectionClient.Bottom + margin;
        bool popupsBelow = true;

        // Vertical placement: below selection -> above selection -> inside bottom-right
        if (barY + barH > monClient.Bottom - margin)
        {
            int aboveY = selectionClient.Top - margin - barH;
            if (aboveY >= monClient.Top + margin)
            {
                barY = aboveY;
                popupsBelow = false;
            }
            else
            {
                barY = Math.Min(selectionClient.Bottom - barH - margin, monClient.Bottom - barH - margin);
                barY = Math.Max(barY, monClient.Top + margin);
                popupsBelow = false;
            }
        }

        // Horizontal clamping inside active monitor
        int minX = monClient.Left + margin;
        int maxX = Math.Max(minX, monClient.Right - margin - barW);
        barX = Math.Clamp(barX, minX, maxX);

        var barBounds = new Rectangle(barX, barY, barW, barH);
        var layout = new ToolbarLayout
        {
            BarBounds = barBounds,
            Scale = scale,
            MonitorClientBounds = monClient,
            PopupsBelow = popupsBelow
        };

        int curX = barX + padX;
        foreach (var s in specs)
        {
            int itemY = barY + (barH - s.Height) / 2;
            s.Item.Bounds = new Rectangle(curX, itemY, s.Width, s.Height);
            layout.Items.Add(s.Item);
            curX += s.Width + s.RightGap;
        }

        return layout;
    }

    public static void DrawToolbar(
        Graphics g,
        ToolbarLayout layout,
        DrawingTool activeTool,
        Color activeColor,
        bool canUndo,
        ToolbarItem? hoveredItem)
    {
        float s = layout.Scale;
        var bar = layout.BarBounds;

        Theme.DrawSurface(g, bar, 15f * s, s, shadowSpread: 12f, shadowStrength: 70);

        DrawDividerAfterKind(g, layout, ToolbarItemKind.Tool, s);
        DrawDividerAfterKind(g, layout, ToolbarItemKind.ColorSwatch, s);

        foreach (var item in layout.Items)
        {
            bool isHover = ReferenceEquals(item, hoveredItem);
            bool isActive = item.Kind == ToolbarItemKind.Tool && item.Tool == activeTool;

            switch (item.Kind)
            {
                case ToolbarItemKind.Tool:
                    DrawIconButtonBackground(g, item.Bounds, isActive, isHover, s);
                    DrawToolIcon(g, item.Tool!.Value, item.Bounds, isActive || isHover ? Color.White : Theme.Icon, s);
                    if (isActive && item.Tool != DrawingTool.Blur)
                    {
                        DrawActiveColorDot(g, item.Bounds, activeColor, s);
                    }
                    break;

                case ToolbarItemKind.ColorSwatch:
                    DrawColorSwatch(g, item.Bounds, item.SwatchColor!.Value, IsSameRgb(item.SwatchColor.Value, activeColor), isHover, s);
                    break;

                case ToolbarItemKind.Undo:
                    DrawIconButtonBackground(g, item.Bounds, false, isHover && canUndo, s);
                    DrawUndoIcon(g, item.Bounds, canUndo ? (isHover ? Color.White : Theme.Icon) : Color.FromArgb(90, 150, 156, 168), s);
                    break;

                case ToolbarItemKind.Save:
                    DrawIconButtonBackground(g, item.Bounds, false, isHover, s);
                    DrawSaveIcon(g, item.Bounds, isHover ? Color.White : Theme.Icon, s);
                    break;

                case ToolbarItemKind.Copy:
                    DrawCopyPrimaryButton(g, item.Bounds, isHover, s);
                    break;

                case ToolbarItemKind.Cancel:
                    DrawCancelButton(g, item.Bounds, isHover, s);
                    break;
            }
        }

        if (hoveredItem is not null && !string.IsNullOrEmpty(hoveredItem.Tooltip))
        {
            DrawTooltip(g, layout, hoveredItem);
        }
    }

    private static void DrawDividerAfterKind(Graphics g, ToolbarLayout layout, ToolbarItemKind kind, float s)
    {
        int lastIdx = -1;
        for (int i = 0; i < layout.Items.Count; i++)
        {
            if (layout.Items[i].Kind == kind) lastIdx = i;
        }
        if (lastIdx < 0 || lastIdx + 1 >= layout.Items.Count) return;

        var last = layout.Items[lastIdx];
        var next = layout.Items[lastIdx + 1];
        float x = (float)Math.Round((last.Bounds.Right + next.Bounds.Left) / 2f) + 0.5f;
        float top = layout.BarBounds.Top + 10f * s;
        float bot = layout.BarBounds.Bottom - 10f * s;
        if (bot - top < 2f) return;

        using var brush = new LinearGradientBrush(new RectangleF(x - 1, top - 1, 2, bot - top + 2), Color.Transparent, Color.Transparent, LinearGradientMode.Vertical)
        {
            InterpolationColors = new ColorBlend
            {
                Colors = [Color.FromArgb(0, 255, 255, 255), Color.FromArgb(46, 255, 255, 255), Color.FromArgb(0, 255, 255, 255)],
                Positions = [0f, 0.5f, 1f]
            }
        };
        using var pen = new Pen(brush, 1f);
        g.DrawLine(pen, x, top, x, bot);
    }

    private static void DrawIconButtonBackground(Graphics g, Rectangle bounds, bool active, bool hover, float s)
    {
        if (!active && !hover) return;

        float radius = 10f * s;
        if (active)
        {
            // Soft accent glow + glossy accent face
            using (var glowPath = Theme.RoundRect(Theme.Inflate(bounds, 1.6f * s, 1.6f * s), radius + 1.6f * s))
            using (var glow = new SolidBrush(Color.FromArgb(hover ? 70 : 52, Theme.Accent)))
            {
                g.FillPath(glow, glowPath);
            }
            Theme.DrawGlossyFace(g, bounds, radius, hover ? Theme.Lighten(Theme.AccentTop, 0.12f) : Theme.AccentTop, Theme.AccentBottom);
            return;
        }

        using var path = Theme.RoundRect(bounds, radius);
        using var brush = new SolidBrush(Color.FromArgb(30, 255, 255, 255));
        g.FillPath(brush, path);
    }

    private static void DrawActiveColorDot(Graphics g, Rectangle b, Color color, float s)
    {
        float r = 3.4f * s;
        float cx = b.Right - 6.5f * s;
        float cy = b.Bottom - 6.5f * s;
        using var rim = new SolidBrush(Color.FromArgb(235, 18, 20, 26));
        g.FillEllipse(rim, cx - r - 1.4f * s, cy - r - 1.4f * s, (r + 1.4f * s) * 2f, (r + 1.4f * s) * 2f);
        using var fill = new SolidBrush(Color.FromArgb(255, color));
        g.FillEllipse(fill, cx - r, cy - r, r * 2f, r * 2f);
    }

    private static void DrawColorSwatch(Graphics g, Rectangle bounds, Color color, bool selected, bool hover, float s)
    {
        float cx = bounds.X + bounds.Width / 2f;
        float cy = bounds.Y + bounds.Height / 2f;
        float r = (hover && !selected ? 8.4f : 7.4f) * s;

        if (selected)
        {
            float ringR = r + 3.2f * s;
            using var ringPen = new Pen(Color.FromArgb(240, 255, 255, 255), 1.8f * s);
            g.DrawEllipse(ringPen, cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
        }

        var circle = new RectangleF(cx - r, cy - r, r * 2f, r * 2f);
        using (var fill = new LinearGradientBrush(Theme.Inflate(circle, 0, 1), Theme.Lighten(color, 0.22f), color, LinearGradientMode.Vertical))
        {
            g.FillEllipse(fill, circle);
        }

        bool darkSwatch = color.GetBrightness() < 0.2f;
        using var rim = new Pen(darkSwatch ? Color.FromArgb(120, 255, 255, 255) : Color.FromArgb(60, 0, 0, 0), Math.Max(1f, 0.9f * s));
        g.DrawEllipse(rim, circle);
    }

    private static void DrawCopyPrimaryButton(Graphics g, Rectangle bounds, bool hover, float s)
    {
        float radius = 10f * s;
        if (hover)
        {
            using var glowPath = Theme.RoundRect(Theme.Inflate(bounds, 1.8f * s, 1.8f * s), radius + 1.8f * s);
            using var glow = new SolidBrush(Color.FromArgb(70, Theme.SuccessTop));
            g.FillPath(glow, glowPath);
        }
        Theme.DrawGlossyFace(g, bounds, radius, hover ? Theme.Lighten(Theme.SuccessTop, 0.12f) : Theme.SuccessTop, Theme.SuccessBottom);

        using var font = new Font(Theme.FontSemibold, 13f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        const string label = "Копировать";
        SizeF textSz = Theme.Measure(g, label, font);
        float iconS = 13f * s;
        float gap = 7f * s;
        float totalW = iconS + gap + textSz.Width;
        float ix = bounds.X + (bounds.Width - totalW) / 2f;
        float cy = bounds.Y + bounds.Height / 2f;
        float iy = cy - iconS / 2f;

        using var pen = new Pen(Color.White, 1.6f * s) { LineJoin = LineJoin.Round };
        using (var back = Theme.RoundRect(new RectangleF(ix, iy, iconS * 0.72f, iconS * 0.72f), 2.2f * s))
        {
            g.DrawPath(pen, back);
        }
        using (var front = Theme.RoundRect(new RectangleF(ix + iconS * 0.28f, iy + iconS * 0.28f, iconS * 0.72f, iconS * 0.72f), 2.2f * s))
        using (var frontFill = new SolidBrush(Theme.SuccessBottom))
        {
            g.FillPath(frontFill, front);
            g.DrawPath(pen, front);
        }

        Theme.DrawText(g, label, font, Color.White, ix + iconS + gap, cy);
    }

    private static void DrawCancelButton(Graphics g, Rectangle bounds, bool hover, float s)
    {
        if (hover)
        {
            Theme.DrawGlossyFace(g, bounds, 10f * s, Color.FromArgb(255, 98, 88), Color.FromArgb(226, 52, 44));
        }

        float m = 11.5f * s;
        using var pen = new Pen(hover ? Color.White : Theme.Icon, 1.9f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round
        };
        g.DrawLine(pen, bounds.Left + m, bounds.Top + m, bounds.Right - m, bounds.Bottom - m);
        g.DrawLine(pen, bounds.Right - m, bounds.Top + m, bounds.Left + m, bounds.Bottom - m);
    }

    private static void DrawToolIcon(Graphics g, DrawingTool tool, Rectangle b, Color color, float s)
    {
        float cx = b.X + b.Width / 2f;
        float cy = b.Y + b.Height / 2f;
        float r = 7.5f * s;

        using var pen = new Pen(color, 1.9f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        switch (tool)
        {
            case DrawingTool.Arrow:
            {
                var tail = new PointF(cx - r, cy + r);
                var tip = new PointF(cx + r, cy - r);
                const float inv = 0.70710677f;
                float head = 6.4f * s;
                float half = 3.7f * s;
                var baseC = new PointF(tip.X - head * inv, tip.Y + head * inv);
                g.DrawLine(pen, tail, new PointF(baseC.X + 0.6f * s * inv, baseC.Y - 0.6f * s * inv));
                PointF[] headPoly =
                [
                    tip,
                    new(baseC.X - half * inv, baseC.Y - half * inv),
                    new(baseC.X + half * inv, baseC.Y + half * inv)
                ];
                using var brush = new SolidBrush(color);
                using var headPen = new Pen(color, 1.2f * s) { LineJoin = LineJoin.Round };
                g.FillPolygon(brush, headPoly);
                g.DrawPolygon(headPen, headPoly);
                break;
            }
            case DrawingTool.Line:
            {
                g.DrawLine(pen, cx - r, cy + r, cx + r, cy - r);
                using var dot = new SolidBrush(color);
                float d = 2.3f * s;
                g.FillEllipse(dot, cx - r - d, cy + r - d, d * 2f, d * 2f);
                g.FillEllipse(dot, cx + r - d, cy - r - d, d * 2f, d * 2f);
                break;
            }
            case DrawingTool.Rectangle:
            {
                using var path = Theme.RoundRect(new RectangleF(cx - r, cy - r * 0.78f, r * 2f, r * 1.56f), 3f * s);
                g.DrawPath(pen, path);
                break;
            }
            case DrawingTool.Pen:
            {
                PointF[] pts =
                [
                    new(cx - r, cy + r * 0.45f),
                    new(cx - r * 0.38f, cy - r * 0.7f),
                    new(cx + r * 0.3f, cy + r * 0.6f),
                    new(cx + r, cy - r * 0.5f)
                ];
                g.DrawCurve(pen, pts, 0.55f);
                break;
            }
            case DrawingTool.Highlight:
            {
                using var hlPen = new Pen(Color.FromArgb(170, 255, 214, 10), 6f * s)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round
                };
                g.DrawLine(hlPen, cx - r * 0.75f, cy - r * 0.05f, cx + r * 0.75f, cy - r * 0.05f);
                g.DrawLine(pen, cx - r, cy + r * 0.8f, cx + r, cy + r * 0.8f);
                break;
            }
            case DrawingTool.Text:
            {
                using var font = new Font(Theme.FontSemibold, 17f * s, FontStyle.Regular, GraphicsUnit.Pixel);
                SizeF sz = Theme.Measure(g, "T", font);
                Theme.DrawText(g, "T", font, color, cx - sz.Width / 2f, cy + 0.5f * s);
                break;
            }
            case DrawingTool.Blur:
            {
                float cell = 4.4f * s;
                float startX = cx - cell * 1.5f;
                float startY = cy - cell * 1.5f;
                for (int row = 0; row < 3; row++)
                {
                    for (int col = 0; col < 3; col++)
                    {
                        int alpha = ((row + col) % 2 == 0) ? 240 : 90;
                        using var br = new SolidBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
                        using var cellPath = Theme.RoundRect(new RectangleF(startX + col * cell + 0.5f, startY + row * cell + 0.5f, cell - 1f, cell - 1f), 1.1f * s);
                        g.FillPath(br, cellPath);
                    }
                }
                break;
            }
        }
    }

    private static void DrawUndoIcon(Graphics g, Rectangle b, Color color, float s)
    {
        float cx = b.X + b.Width / 2f;
        float cy = b.Y + b.Height / 2f;
        using var pen = new Pen(color, 1.9f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawArc(pen, cx - 5.5f * s, cy - 3.5f * s, 12f * s, 10f * s, -150, 210);
        g.DrawLine(pen, cx - 5.5f * s, cy - 1.5f * s, cx - 6.8f * s, cy - 6.0f * s);
        g.DrawLine(pen, cx - 5.5f * s, cy - 1.5f * s, cx - 1.0f * s, cy - 2.3f * s);
    }

    private static void DrawSaveIcon(Graphics g, Rectangle b, Color color, float s)
    {
        float cx = b.X + b.Width / 2f;
        float cy = b.Y + b.Height / 2f;
        float r = 7.2f * s;
        using var pen = new Pen(color, 1.9f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        g.DrawLine(pen, cx, cy - r, cx, cy + r * 0.3f);
        g.DrawLines(pen, [new PointF(cx - 4.2f * s, cy - 1.2f * s), new PointF(cx, cy + r * 0.3f), new PointF(cx + 4.2f * s, cy - 1.2f * s)]);
        g.DrawLines(pen, [new PointF(cx - r, cy + r * 0.45f), new PointF(cx - r, cy + r), new PointF(cx + r, cy + r), new PointF(cx + r, cy + r * 0.45f)]);
    }

    private static void DrawTooltip(Graphics g, ToolbarLayout layout, ToolbarItem item)
    {
        float s = layout.Scale;
        using var font = new Font(Theme.FontRegular, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var capFont = new Font(Theme.FontSemibold, 11f * s, FontStyle.Regular, GraphicsUnit.Pixel);

        string[] keys = string.IsNullOrWhiteSpace(item.Shortcut)
            ? Array.Empty<string>()
            : item.Shortcut.Split(" / ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        float padX = 10f * s;
        float gap = 8f * s;
        float capGap = 4f * s;
        SizeF labelSz = Theme.Measure(g, item.Tooltip, font);

        float capsW = 0;
        foreach (var k in keys)
        {
            SizeF ks = Theme.Measure(g, k, capFont);
            float capH = Math.Max(ks.Height + 3f * s, 17f * s);
            capsW += Math.Max(ks.Width + 11f * s, capH) + capGap;
        }
        if (keys.Length > 0) capsW -= capGap;

        float w = padX * 2f + labelSz.Width + (keys.Length > 0 ? gap + capsW : 0);
        float h = 29f * s;

        float x = item.Bounds.X + (item.Bounds.Width - w) / 2f;
        x = Math.Clamp(x, layout.MonitorClientBounds.Left + 6f * s, Math.Max(layout.MonitorClientBounds.Left + 6f * s, layout.MonitorClientBounds.Right - 6f * s - w));

        float y = PopupY(layout, h, 9f * s);
        var rect = new RectangleF(x, y, w, h);
        Theme.DrawSurface(g, rect, 8f * s, s, shadowSpread: 5f, shadowStrength: 48);

        float cy = rect.Y + h / 2f;
        float cursor = rect.X + padX;
        cursor += Theme.DrawText(g, item.Tooltip, font, Theme.TextPrimary, cursor, cy);
        if (keys.Length > 0)
        {
            cursor += gap;
            foreach (var k in keys)
            {
                cursor += Theme.DrawKeyCap(g, k, cursor, cy, s, capFont) + capGap;
            }
        }
    }

    /// <summary>Y for a popup (tooltip/HUD) on the side of the bar facing away from the selection.</summary>
    private static float PopupY(ToolbarLayout layout, float h, float offset)
    {
        var bar = layout.BarBounds;
        var mon = layout.MonitorClientBounds;
        float below = bar.Bottom + offset;
        float above = bar.Top - h - offset;

        if (layout.PopupsBelow)
        {
            return below + h <= mon.Bottom - 4f ? below : above;
        }
        return above >= mon.Top + 4f ? above : below;
    }

    /// <summary>Transient HUD near the toolbar, e.g. stroke width with a live sample in the active color.</summary>
    public static void DrawHudPill(Graphics g, string text, ToolbarLayout layout, Color? sampleColor = null, float sampleWidth = 0)
    {
        float s = layout.Scale;
        using var font = new Font(Theme.FontSemibold, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        SizeF sz = Theme.Measure(g, text, font);

        bool hasSample = sampleColor.HasValue && sampleWidth > 0;
        float sampleLen = 26f * s;
        float padX = 13f * s;
        float w = padX * 2f + sz.Width + (hasSample ? sampleLen + 10f * s : 0);
        float h = 31f * s;
        float x = layout.BarBounds.Left + (layout.BarBounds.Width - w) / 2f;
        float y = PopupY(layout, h, 9f * s);

        var rect = new RectangleF(x, y, w, h);
        Theme.DrawSurface(g, rect, h / 2f, s, shadowSpread: 5f, shadowStrength: 48);

        float cy = y + h / 2f;
        float cursor = x + padX;
        if (hasSample)
        {
            float thickness = Math.Clamp(sampleWidth, 1.5f, 14f) * Math.Min(s, 1.4f);
            using var samplePen = new Pen(Color.FromArgb(255, sampleColor!.Value), thickness)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round
            };
            float half = thickness / 2f;
            g.DrawLine(samplePen, cursor + half, cy, cursor + sampleLen - half, cy);
            cursor += sampleLen + 10f * s;
        }
        Theme.DrawText(g, text, font, Theme.TextPrimary, cursor, cy);
    }

    public static Rectangle DrawDimensionBadge(Graphics g, Rectangle selection, Rectangle monitorClient, float scale)
    {
        using var font = new Font(Theme.FontSemibold, 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        string wTxt = selection.Width.ToString();
        string hTxt = selection.Height.ToString();
        const string times = " × ";
        float ww = Theme.Measure(g, wTxt, font).Width;
        float tw = Theme.Measure(g, times, font).Width;
        float hw = Theme.Measure(g, hTxt, font).Width;

        float padX = 9f * scale;
        float w = padX * 2f + ww + tw + hw;
        float h = 25f * scale;
        float x = selection.Left;
        float y = selection.Top - h - 8f * scale;
        if (y < monitorClient.Top + 6f * scale)
        {
            y = selection.Top + 8f * scale;
            x = selection.Left + 8f * scale;
        }
        x = Math.Clamp(x, monitorClient.Left + 6f * scale, Math.Max(monitorClient.Left + 6f * scale, monitorClient.Right - 6f * scale - w));

        var rect = new RectangleF(x, y, w, h);
        Theme.DrawSurface(g, rect, 7f * scale, scale, shadowSpread: 4f, shadowStrength: 40);

        float cy = y + h / 2f;
        float cursor = x + padX;
        cursor += Theme.DrawText(g, wTxt, font, Theme.TextPrimary, cursor, cy);
        cursor += Theme.DrawText(g, times, font, Theme.TextSecondary, cursor, cy);
        Theme.DrawText(g, hTxt, font, Theme.TextPrimary, cursor, cy);

        var bounds = Rectangle.Ceiling(rect);
        bounds.Inflate((int)Math.Ceiling(6 * scale) + 2, (int)Math.Ceiling(6 * scale) + 2);
        return bounds;
    }

    /// <summary>Hint at the top of the monitor. Text in [brackets] renders as key caps.</summary>
    public static void DrawHintPill(Graphics g, string text, Rectangle monitorClient, float scale)
    {
        float s = scale;
        using var titleFont = new Font(Theme.FontSemibold, 14f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var font = new Font(Theme.FontRegular, 13.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var capFont = new Font(Theme.FontSemibold, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);

        // Split into (text, isKey) runs
        var runs = new List<(string Text, bool IsKey)>();
        int pos = 0;
        foreach (Match m in KeyCapToken.Matches(text))
        {
            if (m.Index > pos) runs.Add((text[pos..m.Index], false));
            runs.Add((m.Groups[1].Value, true));
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) runs.Add((text[pos..], false));

        float iconW = 18f * s;
        float iconGap = 10f * s;
        float capGap = 6f * s;

        float contentW = iconW + iconGap;
        for (int i = 0; i < runs.Count; i++)
        {
            var (t, isKey) = runs[i];
            if (isKey)
            {
                SizeF ks = Theme.Measure(g, t, capFont);
                float capH = Math.Max(ks.Height + 3f * s, 17f * s);
                contentW += Math.Max(ks.Width + 11f * s, capH) + capGap;
            }
            else
            {
                contentW += Theme.Measure(g, t, i == 0 ? titleFont : font).Width;
            }
        }

        float padX = 16f * s;
        float h = 40f * s;
        float w = contentW + padX * 2f;
        float x = monitorClient.Left + (monitorClient.Width - w) / 2f;
        float y = monitorClient.Top + 24f * s;

        var rect = new RectangleF(x, y, w, h);
        Theme.DrawSurface(g, rect, h / 2f, s, shadowSpread: 10f, shadowStrength: 64);

        float cy = y + h / 2f;
        float cursor = x + padX;
        DrawSelectionGlyph(g, new RectangleF(cursor, cy - iconW / 2f, iconW, iconW), s);
        cursor += iconW + iconGap;

        for (int i = 0; i < runs.Count; i++)
        {
            var (t, isKey) = runs[i];
            if (isKey)
            {
                cursor += Theme.DrawKeyCap(g, t, cursor, cy, s, capFont) + capGap;
            }
            else
            {
                cursor += Theme.DrawText(g, t, i == 0 ? titleFont : font, i == 0 ? Theme.TextPrimary : Theme.TextSecondary, cursor, cy);
            }
        }
    }

    private static void DrawSelectionGlyph(Graphics g, RectangleF r, float s)
    {
        using var pen = new Pen(Theme.SelectionLine, 2f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        float l = r.Width * 0.36f;
        g.DrawLines(pen, [new PointF(r.Left, r.Top + l), new PointF(r.Left, r.Top), new PointF(r.Left + l, r.Top)]);
        g.DrawLines(pen, [new PointF(r.Right - l, r.Top), new PointF(r.Right, r.Top), new PointF(r.Right, r.Top + l)]);
        g.DrawLines(pen, [new PointF(r.Right, r.Bottom - l), new PointF(r.Right, r.Bottom), new PointF(r.Right - l, r.Bottom)]);
        g.DrawLines(pen, [new PointF(r.Left + l, r.Bottom), new PointF(r.Left, r.Bottom), new PointF(r.Left, r.Bottom - l)]);
        using var dot = new SolidBrush(Theme.SelectionLine);
        float d = 2f * s;
        g.FillEllipse(dot, r.X + r.Width / 2f - d, r.Y + r.Height / 2f - d, d * 2f, d * 2f);
    }

    /// <summary>
    /// Selection outline: contrast hairline + accent line, "viewfinder" corner brackets and,
    /// once the selection is final, pill handles on the edge midpoints.
    /// Everything stays within ~5*scale px outside the selection (matches the overlay's dirty bands).
    /// </summary>
    public static void DrawSelectionFrame(Graphics g, Rectangle sel, float scale, bool showHandles)
    {
        float s = scale;
        var outer = new RectangleF(sel.X - 0.5f, sel.Y - 0.5f, sel.Width + 1f, sel.Height + 1f);
        using (var darkPen = new Pen(Color.FromArgb(150, 0, 0, 0), 3f))
        {
            g.DrawRectangle(darkPen, outer.X, outer.Y, outer.Width, outer.Height);
        }
        using (var accentPen = new Pen(Theme.SelectionLine, 1.5f))
        {
            g.DrawRectangle(accentPen, outer.X, outer.Y, outer.Width, outer.Height);
        }

        // Corner brackets, drawn just inside the edge so they never spill far outside
        float len = Math.Min(18f * s, Math.Min(sel.Width, sel.Height) / 3f);
        if (len >= 4f)
        {
            float t = Math.Max(2.5f, 3f * s);
            float inset = t / 2f - 1f;
            float l = sel.Left + inset, r = sel.Right - inset, tp = sel.Top + inset, b = sel.Bottom - inset;
            PointF[][] corners =
            [
                [new(l, tp + len), new(l, tp), new(l + len, tp)],
                [new(r - len, tp), new(r, tp), new(r, tp + len)],
                [new(r, b - len), new(r, b), new(r - len, b)],
                [new(l + len, b), new(l, b), new(l, b - len)]
            ];
            using var shadow = new Pen(Color.FromArgb(120, 0, 0, 0), t + 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            using var white = new Pen(Color.White, t) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            foreach (var c in corners) g.DrawLines(shadow, c);
            foreach (var c in corners) g.DrawLines(white, c);
        }

        if (!showHandles) return;

        float hl = 15f * s;
        float ht = 5f * s;
        float midX = sel.Left + sel.Width / 2f;
        float midY = sel.Top + sel.Height / 2f;
        RectangleF[] pills =
        [
            new(midX - hl / 2f, sel.Top - ht / 2f, hl, ht),
            new(midX - hl / 2f, sel.Bottom - ht / 2f, hl, ht),
            new(sel.Left - ht / 2f, midY - hl / 2f, ht, hl),
            new(sel.Right - ht / 2f, midY - hl / 2f, ht, hl)
        ];
        using var fill = new SolidBrush(Color.White);
        using var edge = new Pen(Color.FromArgb(170, 0, 0, 0), Math.Max(1f, 0.9f * s));
        foreach (var p in pills)
        {
            if (sel.Width < hl * 2f && p.Width > p.Height) continue;
            if (sel.Height < hl * 2f && p.Height > p.Width) continue;
            using var path = Theme.RoundRect(p, ht / 2f);
            g.FillPath(fill, path);
            g.DrawPath(edge, path);
        }
    }

    // ---- Magnifier ("loupe") next to the cursor ----

    public const int LoupeCells = 15; // odd: the cursor pixel sits exactly in the middle

    private static (float Cell, float View, float Pad, float InfoH) LoupeMetrics(float s)
    {
        float cell = MathF.Max(5f, MathF.Round(8f * s));
        return (cell, cell * LoupeCells, MathF.Round(5f * s), MathF.Round(42f * s));
    }

    private static RectangleF ComputeLoupeCard(Point cursor, Rectangle mon, float s)
    {
        var (_, view, pad, infoH) = LoupeMetrics(s);
        float w = view + pad * 2f;
        float h = view + pad * 2f + infoH;
        float offset = 26f * s;

        float x = cursor.X + offset;
        float y = cursor.Y + offset;
        if (x + w > mon.Right - 4) x = cursor.X - offset - w;
        if (y + h > mon.Bottom - 4) y = cursor.Y - offset - h;
        x = Math.Clamp(x, mon.Left + 4, Math.Max(mon.Left + 4, mon.Right - 4 - w));
        y = Math.Clamp(y, mon.Top + 4, Math.Max(mon.Top + 4, mon.Bottom - 4 - h));
        return new RectangleF(x, y, w, h);
    }

    /// <summary>Everything the loupe paints, shadow included (for invalidation).</summary>
    public static Rectangle GetLoupeBounds(Point cursor, Rectangle monitorClient, float s)
    {
        var r = Rectangle.Ceiling(ComputeLoupeCard(cursor, monitorClient, s));
        int shadow = (int)Math.Ceiling(11 * s) + 2;
        r.Inflate(shadow, shadow);
        return r;
    }

    /// <summary>Zoomed pixels around the cursor with a grid, the exact pixel, its color and coordinates.</summary>
    public static Rectangle DrawLoupe(Graphics g, Bitmap source, Point cursor, Rectangle monitorClient, float s, Point screenOffset = default)
    {
        var (cell, view, pad, _) = LoupeMetrics(s);
        RectangleF card = ComputeLoupeCard(cursor, monitorClient, s);
        Theme.DrawSurface(g, card, 12f * s, s, shadowSpread: 8f, shadowStrength: 64);

        var viewRect = new RectangleF(card.X + pad, card.Y + pad, view, view);
        int half = LoupeCells / 2;
        var src = new Rectangle(cursor.X - half, cursor.Y - half, LoupeCells, LoupeCells);
        float viewRadius = 8f * s;

        var state = g.Save();
        using (var clip = Theme.RoundRect(viewRect, viewRadius))
        {
            g.SetClip(clip, CombineMode.Intersect);
            using (var empty = new SolidBrush(Color.FromArgb(16, 18, 24)))
            {
                g.FillRectangle(empty, viewRect);
            }

            var available = Rectangle.Intersect(src, new Rectangle(0, 0, source.Width, source.Height));
            if (!available.IsEmpty)
            {
                var dst = new RectangleF(
                    viewRect.X + (available.X - src.X) * cell,
                    viewRect.Y + (available.Y - src.Y) * cell,
                    available.Width * cell,
                    available.Height * cell);
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(source, dst, available, GraphicsUnit.Pixel);
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            }

            // Center row/column tint and pixel grid
            using (var tint = new SolidBrush(Color.FromArgb(34, Theme.Accent)))
            {
                g.FillRectangle(tint, viewRect.X, viewRect.Y + half * cell, view, cell);
                g.FillRectangle(tint, viewRect.X + half * cell, viewRect.Y, cell, view);
            }
            if (cell >= 6f)
            {
                using var grid = new Pen(Color.FromArgb(26, 255, 255, 255), 1f);
                for (int i = 1; i < LoupeCells; i++)
                {
                    float gx = viewRect.X + i * cell;
                    float gy = viewRect.Y + i * cell;
                    g.DrawLine(grid, gx, viewRect.Top, gx, viewRect.Bottom);
                    g.DrawLine(grid, viewRect.Left, gy, viewRect.Right, gy);
                }
            }

            var center = new RectangleF(viewRect.X + half * cell, viewRect.Y + half * cell, cell, cell);
            using (var outer = new Pen(Color.FromArgb(210, 0, 0, 0), 3f))
            {
                g.DrawRectangle(outer, center.X, center.Y, center.Width, center.Height);
            }
            using (var inner = new Pen(Color.White, 1.4f))
            {
                g.DrawRectangle(inner, center.X, center.Y, center.Width, center.Height);
            }
        }
        g.Restore(state);

        using (var path = Theme.RoundRect(viewRect, viewRadius))
        using (var edge = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
        {
            g.DrawPath(edge, path);
        }

        // Info: color swatch + hex, coordinates
        bool inside = cursor.X >= 0 && cursor.Y >= 0 && cursor.X < source.Width && cursor.Y < source.Height;
        Color px = inside ? source.GetPixel(cursor.X, cursor.Y) : Color.Black;
        using var hexFont = new Font(Theme.FontSemibold, 12.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        using var posFont = new Font(Theme.FontRegular, 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);

        float infoTop = viewRect.Bottom + 4f * s;
        float line1 = infoTop + 10f * s;
        float line2 = infoTop + 27f * s;
        float swatch = 12f * s;
        var swatchRect = new RectangleF(viewRect.X + 1f, line1 - swatch / 2f, swatch, swatch);
        using (var swPath = Theme.RoundRect(swatchRect, 3f * s))
        using (var swFill = new SolidBrush(Color.FromArgb(255, px)))
        using (var swEdge = new Pen(Color.FromArgb(110, 255, 255, 255), 1f))
        {
            g.FillPath(swFill, swPath);
            g.DrawPath(swEdge, swPath);
        }
        Theme.DrawText(g, $"#{px.R:X2}{px.G:X2}{px.B:X2}", hexFont, Theme.TextPrimary, swatchRect.Right + 7f * s, line1);
        Theme.DrawText(g, $"{cursor.X + screenOffset.X}, {cursor.Y + screenOffset.Y}", posFont, Theme.TextSecondary, viewRect.X + 1f, line2);

        return GetLoupeBounds(cursor, monitorClient, s);
    }

    public static void DrawCrosshairGuides(Graphics g, Point pt, Rectangle monClient)
    {
        if (!monClient.Contains(pt)) return;
        using var shadowPen = new Pen(Color.FromArgb(80, 0, 0, 0), 1f);
        using var guidePen = new Pen(Color.FromArgb(130, 255, 255, 255), 1f) { DashPattern = [6f, 4f] };
        g.DrawLine(shadowPen, monClient.Left, pt.Y + 1, monClient.Right, pt.Y + 1);
        g.DrawLine(shadowPen, pt.X + 1, monClient.Top, pt.X + 1, monClient.Bottom);
        g.DrawLine(guidePen, monClient.Left, pt.Y, monClient.Right, pt.Y);
        g.DrawLine(guidePen, pt.X, monClient.Top, pt.X, monClient.Bottom);
    }

    private static bool IsSameRgb(Color a, Color b) => a.R == b.R && a.G == b.G && a.B == b.B;
}
