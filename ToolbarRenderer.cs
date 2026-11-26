using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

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
    public Rectangle Bounds { get; set; }
}

public sealed class ToolbarLayout
{
    public Rectangle BarBounds { get; init; }
    public List<ToolbarItem> Items { get; } = [];
    public float Scale { get; init; } = 1f;
    public Rectangle MonitorClientBounds { get; init; }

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
        int pad = (int)Math.Ceiling(42 * Scale);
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
        int padY = (int)Math.Round(6 * scale);
        int btnSize = (int)Math.Round(32 * scale);
        int gap = (int)Math.Round(3 * scale);
        int divW = (int)Math.Round(10 * scale);
        int swatchSize = (int)Math.Round(22 * scale);
        int swatchGap = (int)Math.Round(3 * scale);
        int copyBtnW = (int)Math.Round(108 * scale);
        int barH = btnSize + padY * 2;

        // First compute total width
        var specs = new List<(ToolbarItem Item, int Width, int Height, int RightGap)>();

        void AddTool(DrawingTool tool, string tip)
        {
            specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Tool, Tool = tool, Tooltip = tip }, btnSize, btnSize, gap));
        }

        AddTool(DrawingTool.Arrow, "Стрелка (1)");
        AddTool(DrawingTool.Line, "Линия (2)");
        AddTool(DrawingTool.Rectangle, "Рамка (3)");
        AddTool(DrawingTool.Pen, "Карандаш (4)");
        AddTool(DrawingTool.Highlight, "Маркер (5)");
        AddTool(DrawingTool.Text, "Текст (6)");
        AddTool(DrawingTool.Blur, "Размытие (7)");

        // Extra spacing for divider after tools
        var lastTool = specs[^1];
        specs[^1] = (lastTool.Item, lastTool.Width, lastTool.Height, divW);

        for (int i = 0; i < Palette.Length; i++)
        {
            var (col, name) = Palette[i];
            int rg = i == Palette.Length - 1 ? divW : swatchGap;
            specs.Add((new ToolbarItem { Kind = ToolbarItemKind.ColorSwatch, SwatchColor = col, Tooltip = name }, swatchSize, swatchSize, rg));
        }

        specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Undo, Tooltip = "Отменить (Ctrl+Z)" }, btnSize, btnSize, gap));
        specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Save, Tooltip = "Сохранить PNG (Ctrl+S)" }, btnSize, btnSize, gap + (int)Math.Round(2 * scale)));
        specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Copy, Tooltip = "Копировать (Enter / Ctrl+C)" }, copyBtnW, btnSize, gap));
        specs.Add((new ToolbarItem { Kind = ToolbarItemKind.Cancel, Tooltip = "Отмена (Esc)" }, btnSize, btnSize, 0));

        int contentW = 0;
        foreach (var s in specs) contentW += s.Width + s.RightGap;
        int barW = contentW + padX * 2;

        int margin = (int)Math.Round(10 * scale);
        int barX = selectionClient.Right - barW;
        int barY = selectionClient.Bottom + margin;

        // Vertical placement: below selection -> above selection -> inside bottom-right
        if (barY + barH > monClient.Bottom - margin)
        {
            int aboveY = selectionClient.Top - margin - barH;
            if (aboveY >= monClient.Top + margin)
            {
                barY = aboveY;
            }
            else
            {
                barY = Math.Min(selectionClient.Bottom - barH - margin, monClient.Bottom - barH - margin);
                barY = Math.Max(barY, monClient.Top + margin);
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
            MonitorClientBounds = monClient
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
        float radius = 11f * s;

        // Outer soft shadow
        for (int i = 3; i >= 1; i--)
        {
            var sr = new RectangleF(bar.X - i * s, bar.Y + (i * 1.4f) * s, bar.Width + i * 2 * s, bar.Height + i * 1.4f * s);
            using var sp = Annotation.CreateRoundedRectPath(sr, radius + i * s);
            using var sb = new SolidBrush(Color.FromArgb(26, 0, 0, 0));
            g.FillPath(sb, sp);
        }

        // Dark frosted background
        using (var bgPath = Annotation.CreateRoundedRectPath(bar, radius))
        {
            using var bgBrush = new SolidBrush(Color.FromArgb(238, 24, 26, 32));
            g.FillPath(bgBrush, bgPath);

            using var borderPen = new Pen(Color.FromArgb(58, 255, 255, 255), Math.Max(1f, s));
            g.DrawPath(borderPen, bgPath);
        }

        // Draw subtle dividers between tools/colors/actions
        DrawDividerAfterKind(g, layout, ToolbarItemKind.Tool, s);
        DrawDividerAfterKind(g, layout, ToolbarItemKind.ColorSwatch, s);

        // Draw each item
        foreach (var item in layout.Items)
        {
            bool isHover = ReferenceEquals(item, hoveredItem);
            bool isActive = item.Kind == ToolbarItemKind.Tool && item.Tool == activeTool;

            switch (item.Kind)
            {
                case ToolbarItemKind.Tool:
                    DrawIconButtonBackground(g, item.Bounds, isActive, isHover, s);
                    DrawToolIcon(g, item.Tool!.Value, item.Bounds, isActive ? Color.White : Color.FromArgb(220, 224, 232), s);
                    break;

                case ToolbarItemKind.ColorSwatch:
                    DrawColorSwatch(g, item.Bounds, item.SwatchColor!.Value, IsSameRgb(item.SwatchColor.Value, activeColor), isHover, s);
                    break;

                case ToolbarItemKind.Undo:
                    DrawIconButtonBackground(g, item.Bounds, false, isHover && canUndo, s);
                    DrawUndoIcon(g, item.Bounds, canUndo ? Color.FromArgb(228, 232, 240) : Color.FromArgb(95, 130, 138, 150), s);
                    break;

                case ToolbarItemKind.Save:
                    DrawIconButtonBackground(g, item.Bounds, false, isHover, s);
                    DrawSaveIcon(g, item.Bounds, Color.FromArgb(228, 232, 240), s);
                    break;

                case ToolbarItemKind.Copy:
                    DrawCopyPrimaryButton(g, item.Bounds, isHover, s);
                    break;

                case ToolbarItemKind.Cancel:
                    DrawCancelButton(g, item.Bounds, isHover, s);
                    break;
            }
        }

        // Draw hover tooltip pill
        if (hoveredItem is not null && !string.IsNullOrEmpty(hoveredItem.Tooltip))
        {
            DrawTooltip(g, layout, hoveredItem);
        }
    }

    private static void DrawDividerAfterKind(Graphics g, ToolbarLayout layout, ToolbarItemKind kind, float s)
    {
        ToolbarItem? last = null;
        int lastIdx = -1;
        for (int i = 0; i < layout.Items.Count; i++)
        {
            if (layout.Items[i].Kind == kind)
            {
                last = layout.Items[i];
                lastIdx = i;
            }
        }
        if (last is null || lastIdx + 1 >= layout.Items.Count) return;

        var next = layout.Items[lastIdx + 1];
        float x = (last.Bounds.Right + next.Bounds.Left) / 2f;
        float top = layout.BarBounds.Top + 9f * s;
        float bot = layout.BarBounds.Bottom - 9f * s;

        using var pen = new Pen(Color.FromArgb(46, 255, 255, 255), Math.Max(1f, s));
        g.DrawLine(pen, x, top, x, bot);
    }

    private static void DrawIconButtonBackground(Graphics g, Rectangle bounds, bool active, bool hover, float s)
    {
        if (!active && !hover) return;

        using var path = Annotation.CreateRoundedRectPath(bounds, 7f * s);
        Color fill = active
            ? Color.FromArgb(255, 10, 132, 255)
            : Color.FromArgb(40, 255, 255, 255);
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, path);
    }

    private static void DrawColorSwatch(Graphics g, Rectangle bounds, Color color, bool selected, bool hover, float s)
    {
        float cx = bounds.X + bounds.Width / 2f;
        float cy = bounds.Y + bounds.Height / 2f;
        float r = (selected || hover ? 7.5f : 6.4f) * s;

        if (selected)
        {
            using var ringPen = new Pen(Color.White, 1.8f * s);
            g.DrawEllipse(ringPen, cx - r - 2.3f * s, cy - r - 2.3f * s, (r + 2.3f * s) * 2f, (r + 2.3f * s) * 2f);
        }

        using var fill = new SolidBrush(color);
        g.FillEllipse(fill, cx - r, cy - r, r * 2f, r * 2f);

        // Subtle rim so black swatch is visible on dark toolbar
        using var rim = new Pen(Color.FromArgb(95, 255, 255, 255), Math.Max(1f, 0.9f * s));
        g.DrawEllipse(rim, cx - r, cy - r, r * 2f, r * 2f);
    }

    private static void DrawCopyPrimaryButton(Graphics g, Rectangle bounds, bool hover, float s)
    {
        Color bg = hover
            ? Color.FromArgb(255, 56, 210, 102)
            : Color.FromArgb(255, 42, 184, 86);

        using var path = Annotation.CreateRoundedRectPath(bounds, 7.5f * s);
        using var brush = new SolidBrush(bg);
        g.FillPath(brush, path);

        // Centered copy icon + "Копировать" label
        using var font = new Font("Segoe UI", 12.2f * s, FontStyle.Bold, GraphicsUnit.Pixel);
        SizeF textSz = g.MeasureString("Копировать", font);
        float iconS = 11.5f * s;
        float gap = 5f * s;
        float totalW = iconS + gap + textSz.Width;
        float ix = bounds.X + Math.Max(6f * s, (bounds.Width - totalW) / 2f);
        float iy = bounds.Y + (bounds.Height - iconS) / 2f;

        using var pen = new Pen(Color.White, 1.5f * s) { LineJoin = LineJoin.Round };
        g.DrawRectangle(pen, ix + 3f * s, iy, iconS - 3f * s, iconS - 3f * s);
        g.DrawLine(pen, ix, iy + 3f * s, ix, iy + iconS);
        g.DrawLine(pen, ix, iy + iconS, ix + iconS - 3f * s, iy + iconS);

        using var textBrush = new SolidBrush(Color.White);
        var textRect = new RectangleF(ix + iconS + gap, bounds.Y, bounds.Right - (ix + iconS + gap) - 3f * s, bounds.Height);
        using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        g.DrawString("Копировать", font, textBrush, textRect, sf);
    }

    private static void DrawCancelButton(Graphics g, Rectangle bounds, bool hover, float s)
    {
        if (hover)
        {
            using var path = Annotation.CreateRoundedRectPath(bounds, 7f * s);
            using var brush = new SolidBrush(Color.FromArgb(220, 235, 64, 52));
            g.FillPath(brush, path);
        }

        float m = 10f * s;
        using var pen = new Pen(hover ? Color.White : Color.FromArgb(215, 220, 228), 1.8f * s)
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

        using var pen = new Pen(color, 1.8f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };

        switch (tool)
        {
            case DrawingTool.Arrow:
            {
                var p1 = new PointF(cx - r, cy + r);
                var p2 = new PointF(cx + r, cy - r);
                g.DrawLine(pen, p1, p2);
                g.DrawLine(pen, p2, new PointF(p2.X - 6.2f * s, p2.Y + 0.8f * s));
                g.DrawLine(pen, p2, new PointF(p2.X - 0.8f * s, p2.Y + 6.2f * s));
                break;
            }
            case DrawingTool.Line:
            {
                g.DrawLine(pen, cx - r, cy + r, cx + r, cy - r);
                break;
            }
            case DrawingTool.Rectangle:
            {
                using var path = Annotation.CreateRoundedRectPath(new RectangleF(cx - r, cy - r * 0.8f, r * 2f, r * 1.6f), 2.5f * s);
                g.DrawPath(pen, path);
                break;
            }
            case DrawingTool.Pen:
            {
                // Smooth squiggle
                PointF[] pts =
                [
                    new(cx - r, cy + r * 0.5f),
                    new(cx - r * 0.35f, cy - r * 0.65f),
                    new(cx + r * 0.35f, cy + r * 0.55f),
                    new(cx + r, cy - r * 0.45f)
                ];
                g.DrawCurve(pen, pts, 0.5f);
                break;
            }
            case DrawingTool.Highlight:
            {
                using var hlPen = new Pen(Color.FromArgb(165, 255, 214, 10), 5.2f * s)
                {
                    StartCap = LineCap.Flat,
                    EndCap = LineCap.Flat
                };
                g.DrawLine(hlPen, cx - r, cy + r * 0.3f, cx + r, cy - r * 0.3f);
                g.DrawLine(pen, cx - r * 0.85f, cy + r * 0.85f, cx + r * 0.85f, cy + r * 0.85f);
                break;
            }
            case DrawingTool.Text:
            {
                using var font = new Font("Segoe UI", 16f * s, FontStyle.Bold, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(color);
                using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString("T", font, brush, b, sf);
                break;
            }
            case DrawingTool.Blur:
            {
                // 3x3 pixel grid icon
                float cell = 4.2f * s;
                float startX = cx - cell * 1.5f;
                float startY = cy - cell * 1.5f;
                for (int row = 0; row < 3; row++)
                {
                    for (int col = 0; col < 3; col++)
                    {
                        int alpha = ((row + col) % 2 == 0) ? 235 : 95;
                        using var br = new SolidBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
                        g.FillRectangle(br, startX + col * cell + 0.5f, startY + row * cell + 0.5f, cell - 1f, cell - 1f);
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
        using var pen = new Pen(color, 1.8f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        // Curved undo arrow
        g.DrawArc(pen, cx - 5.5f * s, cy - 3.5f * s, 12f * s, 10f * s, -150, 210);
        g.DrawLine(pen, cx - 5.5f * s, cy - 1.5f * s, cx - 6.8f * s, cy - 6.0f * s);
        g.DrawLine(pen, cx - 5.5f * s, cy - 1.5f * s, cx - 1.0f * s, cy - 2.3f * s);
    }

    private static void DrawSaveIcon(Graphics g, Rectangle b, Color color, float s)
    {
        float cx = b.X + b.Width / 2f;
        float cy = b.Y + b.Height / 2f;
        float r = 7.2f * s;
        using var pen = new Pen(color, 1.7f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        // Down arrow into tray (universal save/download icon)
        g.DrawLine(pen, cx, cy - r, cx, cy + r * 0.35f);
        g.DrawLine(pen, cx - 4.2f * s, cy - 0.8f * s, cx, cy + r * 0.35f);
        g.DrawLine(pen, cx + 4.2f * s, cy - 0.8f * s, cx, cy + r * 0.35f);
        g.DrawLine(pen, cx - r, cy + r * 0.5f, cx - r, cy + r);
        g.DrawLine(pen, cx - r, cy + r, cx + r, cy + r);
        g.DrawLine(pen, cx + r, cy + r * 0.5f, cx + r, cy + r);
    }

    private static void DrawTooltip(Graphics g, ToolbarLayout layout, ToolbarItem item)
    {
        float s = layout.Scale;
        using var font = new Font("Segoe UI", 11.5f * s, FontStyle.Regular, GraphicsUnit.Pixel);
        SizeF textSz = g.MeasureString(item.Tooltip, font);

        float padX = 8f * s;
        float padY = 4f * s;
        float w = textSz.Width + padX * 2f;
        float h = textSz.Height + padY * 2f;

        float x = item.Bounds.X + (item.Bounds.Width - w) / 2f;
        x = Math.Clamp(x, layout.MonitorClientBounds.Left + 6f * s, layout.MonitorClientBounds.Right - 6f * s - w);

        float y = layout.BarBounds.Top - h - 6f * s;
        if (y < layout.MonitorClientBounds.Top + 6f * s)
        {
            y = layout.BarBounds.Bottom + 6f * s;
        }

        var rect = new RectangleF(x, y, w, h);
        using var path = Annotation.CreateRoundedRectPath(rect, 6f * s);
        using var bg = new SolidBrush(Color.FromArgb(240, 18, 20, 26));
        using var border = new Pen(Color.FromArgb(65, 255, 255, 255), Math.Max(1f, s));
        using var fg = new SolidBrush(Color.FromArgb(240, 244, 248));
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        g.FillPath(bg, path);
        g.DrawPath(border, path);
        g.DrawString(item.Tooltip, font, fg, rect, sf);
    }

    public static Rectangle DrawDimensionBadge(Graphics g, Rectangle selection, Rectangle monitorClient, float scale)
    {
        string label = $"{selection.Width} × {selection.Height}";
        using var font = new Font("Segoe UI", 12f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        SizeF sz = g.MeasureString(label, font);

        float w = sz.Width + 14f * scale;
        float h = sz.Height + 6f * scale;
        float x = selection.Left;
        float y = selection.Top - h - 8f * scale;
        if (y < monitorClient.Top + 6f * scale)
        {
            y = selection.Top + 8f * scale;
            x = selection.Left + 8f * scale;
        }
        x = Math.Clamp(x, monitorClient.Left + 6f * scale, Math.Max(monitorClient.Left + 6f * scale, monitorClient.Right - 6f * scale - w));

        var rect = new RectangleF(x, y, w, h);
        using var path = Annotation.CreateRoundedRectPath(rect, 6f * scale);
        using var bg = new SolidBrush(Color.FromArgb(225, 20, 22, 28));
        using var border = new Pen(Color.FromArgb(60, 255, 255, 255), Math.Max(1f, scale));
        using var fg = new SolidBrush(Color.White);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        g.FillPath(bg, path);
        g.DrawPath(border, path);
        g.DrawString(label, font, fg, rect, sf);

        var bounds = Rectangle.Ceiling(rect);
        bounds.Inflate(4, 4);
        return bounds;
    }

    public static void DrawHintPill(Graphics g, string text, Rectangle monitorClient, float scale)
    {
        using var font = new Font("Segoe UI", 13.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        SizeF sz = g.MeasureString(text, font);

        float w = sz.Width + 28f * scale;
        float h = sz.Height + 14f * scale;
        float x = monitorClient.Left + (monitorClient.Width - w) / 2f;
        float y = monitorClient.Top + 26f * scale;

        var rect = new RectangleF(x, y, w, h);
        using var path = Annotation.CreateRoundedRectPath(rect, h / 2f);
        using var bg = new SolidBrush(Color.FromArgb(225, 20, 22, 28));
        using var border = new Pen(Color.FromArgb(65, 255, 255, 255), Math.Max(1f, scale));
        using var fg = new SolidBrush(Color.FromArgb(245, 248, 252));
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        g.FillPath(bg, path);
        g.DrawPath(border, path);
        g.DrawString(text, font, fg, rect, sf);
    }

    private static bool IsSameRgb(Color a, Color b) => a.R == b.R && a.G == b.G && a.B == b.B;
}
