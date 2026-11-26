using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace DelShot;

public sealed class ToastForm : Form
{
    private readonly string _message;
    private readonly Color _accent;
    private readonly float _scale;
    private readonly Rectangle _targetBounds;
    private readonly System.Windows.Forms.Timer _timer;
    private int _ticks;

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW
                        | NativeMethods.WS_EX_TOPMOST
                        | NativeMethods.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    private ToastForm(string message, Color accent, Rectangle monitorBounds, float scale)
    {
        _message = message;
        _accent = accent;
        _scale = scale;

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(24, 26, 32);

        using var tmpBmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(tmpBmp);
        using var font = new Font("Segoe UI", 13.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        SizeF textSz = g.MeasureString(message, font);

        int w = (int)Math.Ceiling(textSz.Width + 46f * scale);
        int h = (int)Math.Ceiling(textSz.Height + 22f * scale);
        int margin = (int)Math.Round(24 * scale);

        int x = monitorBounds.Right - w - margin;
        int y = monitorBounds.Bottom - h - margin - (int)Math.Round(42 * scale);
        _targetBounds = new Rectangle(x, y, w, h);

        Bounds = _targetBounds;
        Opacity = 0.96;

        _timer = new System.Windows.Forms.Timer { Interval = 30 };
        _timer.Tick += OnTick;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        using var path = Annotation.CreateRoundedRectPath(new RectangleF(0, 0, _targetBounds.Width, _targetBounds.Height), 10f * _scale);
        Region = new Region(path);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        NativeMethods.SetWindowPos(
            Handle,
            NativeMethods.HWND_TOPMOST,
            _targetBounds.X, _targetBounds.Y, _targetBounds.Width, _targetBounds.Height,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_SHOWWINDOW);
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

    private void OnTick(object? sender, EventArgs e)
    {
        _ticks++;
        if (_ticks > 42) // ~1.26s visible, then fast smooth fade
        {
            double next = Opacity - 0.12;
            if (next <= 0.05)
            {
                _timer.Stop();
                Close();
                Dispose();
            }
            else
            {
                Opacity = next;
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
        using var path = Annotation.CreateRoundedRectPath(rect, 10f * _scale);
        using var bg = new SolidBrush(Color.FromArgb(24, 26, 32));
        using var border = new Pen(Color.FromArgb(72, 255, 255, 255), Math.Max(1f, _scale));

        g.FillPath(bg, path);
        g.DrawPath(border, path);

        // Accent dot / check indicator
        float dotR = 5f * _scale;
        float dotX = 16f * _scale;
        float dotY = Height / 2f;
        using var dotBrush = new SolidBrush(_accent);
        g.FillEllipse(dotBrush, dotX - dotR, dotY - dotR, dotR * 2f, dotR * 2f);

        using var font = new Font("Segoe UI", 13.5f * _scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fg = new SolidBrush(Color.FromArgb(245, 248, 252));
        using var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center };
        var textRect = new RectangleF(dotX + dotR + 10f * _scale, 0, Width - (dotX + dotR + 18f * _scale), Height);
        g.DrawString(_message, font, fg, textRect, sf);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }

    public static void ShowToast(string message, Point screenAnchor, Color? accent = null)
    {
        var (monBounds, scale) = ScreenCapture.GetMonitorInfoAtPhysicalPoint(screenAnchor);
        var toast = new ToastForm(message, accent ?? Color.FromArgb(0x34, 0xC7, 0x59), monBounds, scale);
        toast.Show();
    }
}
