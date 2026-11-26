using System.Drawing;
using System.Drawing.Drawing2D;

namespace DelShot;

/// <summary>Dark tray menu matching the overlay: rounded hover, accent check marks, Windows 11 rounded corners.</summary>
public sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    private static readonly Color Back = Color.FromArgb(31, 33, 40);
    private static readonly Color HoverFill = Color.FromArgb(52, 56, 67);
    private static readonly Color TextColor = Color.FromArgb(236, 239, 244);
    private static readonly Color TextDisabled = Color.FromArgb(118, 124, 136);
    private static readonly Color SeparatorColor = Color.FromArgb(55, 58, 67);
    private static readonly Color BorderColor = Color.FromArgb(64, 67, 78);
    private static readonly bool IsWin11 = Environment.OSVersion.Version.Build >= 22000;

    public DarkMenuRenderer()
    {
        RoundedEdges = false;
    }

    public static void Apply(ToolStripDropDown menu)
    {
        menu.Renderer = new DarkMenuRenderer();
        menu.BackColor = Back;
        menu.ForeColor = TextColor;
        menu.Font = new Font("Segoe UI", 9.75f);
        menu.Padding = new Padding(6, 6, 4, 6);
        if (IsWin11)
        {
            menu.DropShadowEnabled = false; // DWM draws the shadow for rounded popups
        }
        menu.HandleCreated += (_, _) => NativeMethods.TryRoundCorners(menu.Handle, NativeMethods.DWMWCP_ROUND, BorderColor);
        menu.ItemAdded += (_, e) =>
        {
            if (e.Item is null) return;
            float k = menu.DeviceDpi / 96f;
            int v = (int)Math.Round(4 * k);
            e.Item.Padding = new Padding(e.Item.Padding.Left, v, e.Item.Padding.Right, v);
            e.Item.ForeColor = TextColor;
        };
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var brush = new SolidBrush(Back);
        e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.ToolStrip.Size));
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        if (IsWin11) return; // DWM draws a rounded border in BorderColor
        using var pen = new Pen(BorderColor);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        // Same surface as the menu itself
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;

        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = e.ToolStrip?.DeviceDpi / 96f ?? 1f;
        var rect = new RectangleF(2f * k, 1f, e.Item.Width - 4f * k, e.Item.Height - 2f);
        using var path = Annotation.CreateRoundedRectPath(rect, 5f * k);
        using var brush = new SolidBrush(HoverFill);
        g.FillPath(brush, path);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? TextColor : TextDisabled;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == false ? TextDisabled : TextColor;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        float k = e.ToolStrip?.DeviceDpi / 96f ?? 1f;
        int y = e.Item.Height / 2;
        int inset = (int)Math.Round(10 * k);
        using var pen = new Pen(SeparatorColor);
        e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset, y);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Rectangle area = e.ImageRectangle;
        float d = Math.Min(area.Width, area.Height) * 0.86f;
        float s = d / 16f;
        var box = new RectangleF(area.X + (area.Width - d) / 2f, area.Y + (area.Height - d) / 2f, d, d);

        using (var path = Annotation.CreateRoundedRectPath(box, 4f * s))
        using (var fill = new LinearGradientBrush(Theme.Inflate(box, 0, 1), Theme.AccentTop, Theme.AccentBottom, LinearGradientMode.Vertical))
        {
            g.FillPath(fill, path);
        }

        using var pen = new Pen(Color.White, 1.8f * s)
        {
            StartCap = LineCap.Round,
            EndCap = LineCap.Round,
            LineJoin = LineJoin.Round
        };
        float cx = box.X + box.Width / 2f;
        float cy = box.Y + box.Height / 2f;
        g.DrawLines(pen, [new PointF(cx - 4f * s, cy + 0.2f * s), new PointF(cx - 1.2f * s, cy + 3f * s), new PointF(cx + 4.2f * s, cy - 3.2f * s)]);
    }
}
