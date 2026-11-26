using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace DelShot;

public sealed class OverlayForm : Form
{
    private enum InteractionMode
    {
        None,
        Selecting,
        MovingSelection,
        ResizingSelection,
        DrawingAnnotation
    }

    private enum ResizeHandle
    {
        None,
        TopLeft,
        Top,
        TopRight,
        Right,
        BottomRight,
        Bottom,
        BottomLeft,
        Left
    }

    private readonly ScreenSnapshot _snapshot;
    private readonly AppSettings _settings;
    private readonly Rectangle _virtualBounds;
    private readonly MonitorMetrics _initialMonitor;

    private readonly List<Annotation> _annotations = [];
    private readonly Stack<Annotation> _redoStack = new();

    private DrawingTool _activeTool = DrawingTool.Arrow;
    private Color _activeColor;
    private float _strokeWidth;

    private Rectangle _selection = Rectangle.Empty;
    private Rectangle _lastDimensionBadgeBounds = Rectangle.Empty;
    private Rectangle _lastLoupeBounds = Rectangle.Empty;
    private bool _hasSelection;
    private InteractionMode _mode = InteractionMode.None;
    private ResizeHandle _activeHandle = ResizeHandle.None;
    private Point _dragStart;
    private Rectangle _selectionAtDragStart;
    private Annotation? _activeAnnotation;

    private Point _cursorClient;
    private bool _hasCursorClient;

    private ToolbarLayout? _toolbarLayout;
    private ToolbarItem? _hoveredItem;
    private bool _spaceHeld;

    private TextBox? _inlineTextBox;
    private Point _inlineTextLocation;

    private string? _hudMessage;
    private readonly System.Windows.Forms.Timer _hudTimer;

    private bool _cloaked;
    private bool _bufferReserved;
    private Size _previousMaxBuffer;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST;
            return cp;
        }
    }

    public OverlayForm(ScreenSnapshot snapshot, AppSettings settings)
    {
        _snapshot = snapshot;
        _settings = settings;
        _virtualBounds = snapshot.VirtualBounds;
        _activeColor = settings.ActiveColor;
        _strokeWidth = settings.StrokeWidth;

        Point cursorScreen = ScreenCapture.GetPhysicalCursorPosition();
        _cursorClient = new Point(cursorScreen.X - _virtualBounds.X, cursorScreen.Y - _virtualBounds.Y);
        _hasCursorClient = true;
        _initialMonitor = snapshot.FindMonitorAtClientPoint(_cursorClient);

        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        Cursor = Cursors.Cross;
        Bounds = _virtualBounds;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer,
            true);
        UpdateStyles();

        _hudTimer = new System.Windows.Forms.Timer { Interval = 950 };
        _hudTimer.Tick += (_, _) =>
        {
            _hudTimer.Stop();
            _hudMessage = null;
            Invalidate();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Appear instantly (no DWM open/close animation) and stay cloaked until the first frame is
        // painted, so the screen never flashes an empty window.
        NativeMethods.SetDwmFlag(Handle, NativeMethods.DWMWA_TRANSITIONS_FORCEDISABLED, true);
        _cloaked = NativeMethods.SetDwmFlag(Handle, NativeMethods.DWMWA_CLOAK, true);
    }

    /// <summary>
    /// Creates the (hidden) window and a pre-faulted full-size back buffer. Called while the screen
    /// capture is still running in the background, so this work is off the critical path.
    /// </summary>
    public void PrepareOffscreen()
    {
        _ = Handle;

        var context = BufferedGraphicsManager.Current;
        if (!_bufferReserved)
        {
            _previousMaxBuffer = context.MaximumBuffer;
            _bufferReserved = true;
        }
        // Keep one buffer for the whole session instead of allocating 50+ MB on every WM_PAINT
        context.MaximumBuffer = new Size(Width + 1, Height + 1);
        using var target = CreateGraphics();
        using var buffer = context.Allocate(target, ClientRectangle);
        buffer.Graphics.Clear(Color.Black); // touch the pages now rather than during the first paint
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        NativeMethods.SetWindowPos(
            Handle,
            NativeMethods.HWND_TOPMOST,
            _virtualBounds.X, _virtualBounds.Y, _virtualBounds.Width, _virtualBounds.Height,
            NativeMethods.SWP_SHOWWINDOW);
        // Triggered from the keyboard hook (fullscreen apps/games) Windows may refuse plain activation.
        NativeMethods.ForceForeground(Handle);
        Activate();
        Focus();

        Update();   // paint the first frame synchronously while still cloaked...
        Uncloak();  // ...then reveal it in one go
    }

    private void Uncloak()
    {
        if (!_cloaked || !IsHandleCreated) return;
        _cloaked = false;
        NativeMethods.SetDwmFlag(Handle, NativeMethods.DWMWA_CLOAK, false);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_ERASEBKGND)
        {
            m.Result = (IntPtr)1;
            return;
        }
        if (m.Msg == NativeMethods.WM_DPICHANGED)
        {
            // Keep exact 1:1 physical virtual-screen dimensions across mixed-DPI monitors
            return;
        }
        base.WndProc(ref m);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        Rectangle clip = e.ClipRectangle;
        if (clip.Width <= 0 || clip.Height <= 0) return;

        // 1. Fast 1:1 copy of pre-dimmed desktop background (Format32bppPArgb fast path ~1ms)
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(_snapshot.DimmedBitmap, clip, clip, GraphicsUnit.Pixel);

        // 2. Fast 1:1 copy of bright selection cutout
        if (_selection.Width > 0 && _selection.Height > 0)
        {
            Rectangle brightClip = Rectangle.Intersect(_selection, clip);
            if (brightClip.Width > 0 && brightClip.Height > 0)
            {
                g.DrawImage(_snapshot.RawBitmap, brightClip, brightClip, GraphicsUnit.Pixel);
            }
        }

        // 3. Vector overlays
        g.CompositingMode = CompositingMode.SourceOver;

        // Crisp 1px crosshair alignment guides before selection starts
        if (!_hasSelection && _mode == InteractionMode.None && _hasCursorClient)
        {
            var curMon = _snapshot.FindMonitorAtClientPoint(_cursorClient);
            ToolbarRenderer.DrawCrosshairGuides(g, _cursorClient, curMon.ClientBounds);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

        if (_selection.Width > 0 && _selection.Height > 0)
        {
            // Annotations clipped inside selection
            var state = g.Save();
            g.SetClip(Rectangle.Intersect(_selection, clip));

            foreach (var ann in _annotations)
            {
                if (ann.IsValid && ann.GetBounds().IntersectsWith(clip))
                {
                    ann.Render(g, _snapshot.RawBitmap);
                }
            }

            if (_activeAnnotation is not null && _activeAnnotation.IsValid && _activeAnnotation.GetBounds().IntersectsWith(clip))
            {
                _activeAnnotation.Render(g, _snapshot.RawBitmap);
            }

            g.Restore(state);

            // Selection outline with corner brackets; edge handles once selection is finalized
            var selMon = _snapshot.FindMonitorAtClientPoint(_selection.Location);
            ToolbarRenderer.DrawSelectionFrame(
                g,
                _selection,
                _toolbarLayout?.Scale ?? selMon.DpiScale,
                showHandles: _hasSelection && _mode != InteractionMode.DrawingAnnotation);

            // Live dimensions pill (W x H) using cached monitor metrics (zero P/Invoke)
            _lastDimensionBadgeBounds = ToolbarRenderer.DrawDimensionBadge(g, _selection, selMon.ClientBounds, selMon.DpiScale);

            // Floating toolbar
            if (_hasSelection && _toolbarLayout is not null && _toolbarLayout.GetPaintBounds().IntersectsWith(clip))
            {
                ToolbarRenderer.DrawToolbar(
                    g,
                    _toolbarLayout,
                    _activeTool,
                    _activeColor,
                    _annotations.Count > 0,
                    _hoveredItem);
            }
        }
        else if (!_hasSelection && _mode != InteractionMode.Selecting)
        {
            ToolbarRenderer.DrawHintPill(
                g,
                "Выделите область    [Ctrl+A] весь экран    [Esc] отмена",
                _initialMonitor.ClientBounds,
                _initialMonitor.DpiScale);
        }

        // Subtle temporary HUD pill (stroke thickness with a live sample in the active color)
        if (!string.IsNullOrEmpty(_hudMessage) && _hasSelection && _toolbarLayout is not null)
        {
            ToolbarRenderer.DrawHudPill(g, _hudMessage, _toolbarLayout, _activeColor, _strokeWidth);
        }

        // Inline text editor frame (the TextBox itself is a borderless child control)
        if (_inlineTextBox is not null)
        {
            DrawInlineTextFrame(g, _inlineTextBox);
        }

        // Magnifier next to the cursor until the area is chosen
        if (!_hasSelection && _hasCursorClient)
        {
            var loupeMon = _snapshot.FindMonitorAtClientPoint(_cursorClient);
            _lastLoupeBounds = ToolbarRenderer.DrawLoupe(
                g, _snapshot.RawBitmap, _cursorClient, loupeMon.ClientBounds, loupeMon.DpiScale, _virtualBounds.Location);
        }

        if (_cloaked)
        {
            BeginInvoke(new Action(Uncloak)); // safety net: reveal after this paint reaches the window
        }
    }

    private float CurrentScale => _toolbarLayout?.Scale ?? _initialMonitor.DpiScale;

    private Rectangle GetInlineFrameBounds(Rectangle box, bool includeShadow)
    {
        float s = CurrentScale;
        var r = box;
        r.Inflate((int)Math.Ceiling(8 * s), (int)Math.Ceiling(5 * s));
        if (includeShadow)
        {
            int shadow = (int)Math.Ceiling(7 * s) + 2;
            r.Inflate(shadow, shadow);
        }
        return r;
    }

    private void DrawInlineTextFrame(Graphics g, TextBox box)
    {
        float s = CurrentScale;
        var frame = GetInlineFrameBounds(box.Bounds, includeShadow: false);
        Theme.DrawSoftShadow(g, frame, 8f * s, s, spread: 5f, strength: 60);
        using var path = Theme.RoundRect(frame, 8f * s);
        using var fill = new SolidBrush(box.BackColor);
        using var border = new Pen(Color.FromArgb(230, Theme.SelectionLine), Math.Max(1.5f, 1.5f * s));
        g.FillPath(fill, path);
        g.DrawPath(border, path);
    }

    private void MoveLoupe(Point cursor)
    {
        _cursorClient = cursor;
        _hasCursorClient = true;
        InvalidateSafe(_lastLoupeBounds);
        var mon = _snapshot.FindMonitorAtClientPoint(cursor);
        InvalidateSafe(ToolbarRenderer.GetLoupeBounds(cursor, mon.ClientBounds, mon.DpiScale));
    }

    private ToolbarLayout ComputeCachedToolbarLayout(Rectangle sel)
    {
        var anchorClient = new Point(sel.Right, sel.Bottom);
        var mon = _snapshot.FindMonitorAtClientPoint(anchorClient);
        return ToolbarRenderer.ComputeLayout(sel, _virtualBounds, mon.ClientBounds, mon.DpiScale);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (_inlineTextBox is not null)
        {
            var hitBar = _toolbarLayout?.HitTest(e.Location);
            if (hitBar is not null && hitBar.Kind == ToolbarItemKind.ColorSwatch && hitBar.SwatchColor.HasValue)
            {
                _activeColor = hitBar.SwatchColor.Value;
                _settings.ActiveColor = _activeColor;
                _settings.Save();
                _inlineTextBox.ForeColor = _activeColor == Color.FromArgb(0x1C, 0x1C, 0x1E) ? Color.White : _activeColor;
                _inlineTextBox.Focus();
                if (_toolbarLayout is not null) InvalidateSafe(_toolbarLayout.GetPaintBounds());
                return;
            }

            CommitInlineText();
            if (hitBar is null)
            {
                return;
            }
        }

        if (e.Button == MouseButtons.Right)
        {
            if (!_hasSelection)
            {
                Close();
                return;
            }

            if (_mode == InteractionMode.DrawingAnnotation)
            {
                var old = _activeAnnotation?.GetBounds() ?? Rectangle.Empty;
                _activeAnnotation?.Dispose();
                _activeAnnotation = null;
                _mode = InteractionMode.None;
                InvalidateSafe(old);
                return;
            }

            if (!_selection.Contains(e.Location))
            {
                ResetSelection();
                return;
            }
            return;
        }

        if (e.Button != MouseButtons.Left) return;

        // 1. Check floating toolbar clicks first
        if (_hasSelection && _toolbarLayout is not null)
        {
            var hit = _toolbarLayout.HitTest(e.Location);
            if (hit is not null)
            {
                HandleToolbarClick(hit);
                return;
            }
        }

        // 2. If no selection yet, start dragging a new selection
        if (!_hasSelection)
        {
            _mode = InteractionMode.Selecting;
            _dragStart = e.Location;
            _selection = new Rectangle(e.X, e.Y, 0, 0);
            Invalidate();
            return;
        }

        // 3. Check 8 resize handles
        ResizeHandle handle = HitTestResizeHandle(e.Location);
        if (handle != ResizeHandle.None)
        {
            _mode = InteractionMode.ResizingSelection;
            _activeHandle = handle;
            _dragStart = e.Location;
            _selectionAtDragStart = _selection;
            return;
        }

        // 4. Space+drag inside selection or edge drag moves selection
        if ((_spaceHeld && _selection.Contains(e.Location)) || IsOnSelectionEdge(e.Location))
        {
            _mode = InteractionMode.MovingSelection;
            _dragStart = e.Location;
            _selectionAtDragStart = _selection;
            Cursor = Cursors.SizeAll;
            return;
        }

        // 5. Inside selection -> draw with active tool (Arrow by default!)
        if (_selection.Contains(e.Location))
        {
            if (_activeTool == DrawingTool.Text)
            {
                StartInlineText(e.Location);
                return;
            }

            _mode = InteractionMode.DrawingAnnotation;
            _dragStart = e.Location;
            _activeAnnotation = CreateAnnotationForTool(_activeTool, e.Location);
            InvalidateSafe(_activeAnnotation.GetBounds());
            return;
        }

        // 6. Click outside selection with no annotations yet -> start fresh selection smoothly!
        if (_annotations.Count == 0)
        {
            _hasSelection = false;
            _toolbarLayout = null;
            _hoveredItem = null;
            _mode = InteractionMode.Selecting;
            _dragStart = e.Location;
            _selection = new Rectangle(e.X, e.Y, 0, 0);
            Invalidate();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        switch (_mode)
        {
            case InteractionMode.Selecting:
            {
                Rectangle oldSel = _selection;
                Point clamped = ClampToClient(e.Location);
                _selection = NormalizeRect(_dragStart, clamped);
                InvalidateSelectionDelta(oldSel, _selection);
                MoveLoupe(clamped);
                return;
            }

            case InteractionMode.MovingSelection:
            {
                Rectangle oldSel = _selection;
                Rectangle oldBar = _toolbarLayout?.GetPaintBounds() ?? Rectangle.Empty;

                int dx = e.X - _dragStart.X;
                int dy = e.Y - _dragStart.Y;
                int nx = Math.Clamp(_selectionAtDragStart.X + dx, 0, Math.Max(0, Width - _selectionAtDragStart.Width));
                int ny = Math.Clamp(_selectionAtDragStart.Y + dy, 0, Math.Max(0, Height - _selectionAtDragStart.Height));
                _selection = new Rectangle(nx, ny, _selectionAtDragStart.Width, _selectionAtDragStart.Height);
                _toolbarLayout = ComputeCachedToolbarLayout(_selection);

                InvalidateSelectionUnion(oldSel, _selection);
                InvalidateSafe(oldBar);
                InvalidateSafe(_toolbarLayout.GetPaintBounds());
                return;
            }

            case InteractionMode.ResizingSelection:
            {
                Rectangle oldSel = _selection;
                Rectangle oldBar = _toolbarLayout?.GetPaintBounds() ?? Rectangle.Empty;

                _selection = ComputeResizedRect(_selectionAtDragStart, _activeHandle, ClampToClient(e.Location));
                _toolbarLayout = ComputeCachedToolbarLayout(_selection);

                InvalidateSelectionDelta(oldSel, _selection, includeHandles: true);
                InvalidateSafe(oldBar);
                InvalidateSafe(_toolbarLayout.GetPaintBounds());
                return;
            }

            case InteractionMode.DrawingAnnotation when _activeAnnotation is not null:
            {
                Rectangle oldBounds = _activeAnnotation.GetBounds();
                PointF pt = ClampPointToRect(e.Location, _selection);
                bool shift = (ModifierKeys & Keys.Shift) != 0;

                switch (_activeAnnotation)
                {
                    case ArrowAnnotation arrow:
                        arrow.End = shift ? Annotation.SnapAngle45(arrow.Start, pt) : pt;
                        break;
                    case LineAnnotation line:
                        line.End = shift ? Annotation.SnapAngle45(line.Start, pt) : pt;
                        break;
                    case RectAnnotation rect:
                        rect.End = pt;
                        break;
                    case PenAnnotation pen:
                        pen.AddPoint(pt);
                        break;
                    case HighlightAnnotation hl:
                        hl.AddPoint(pt);
                        break;
                    case BlurAnnotation blur:
                        blur.End = pt;
                        break;
                }

                Rectangle newBounds = _activeAnnotation.GetBounds();
                InvalidateSafe(Rectangle.Union(oldBounds, newBounds));
                return;
            }

            default:
                if (!_hasSelection)
                {
                    Point prev = _cursorClient;
                    MoveLoupe(e.Location);
                    InvalidateCrosshairStrips(prev);
                    InvalidateCrosshairStrips(_cursorClient);
                }
                UpdateHoverAndCursor(e.Location);
                break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Left) return;

        switch (_mode)
        {
            case InteractionMode.Selecting:
                _mode = InteractionMode.None;
                if (_selection.Width >= 6 && _selection.Height >= 6)
                {
                    _hasSelection = true;
                    _toolbarLayout = ComputeCachedToolbarLayout(_selection);
                }
                else
                {
                    _selection = Rectangle.Empty;
                    _hasSelection = false;
                    _toolbarLayout = null;
                }
                Invalidate();
                break;

            case InteractionMode.MovingSelection:
            case InteractionMode.ResizingSelection:
                _mode = InteractionMode.None;
                _activeHandle = ResizeHandle.None;
                UpdateHoverAndCursor(e.Location);
                Invalidate();
                break;

            case InteractionMode.DrawingAnnotation:
                _mode = InteractionMode.None;
                if (_activeAnnotation is not null)
                {
                    Rectangle bounds = _activeAnnotation.GetBounds();
                    if (_activeAnnotation.IsValid)
                    {
                        _annotations.Add(_activeAnnotation);
                        ClearRedoStack();
                    }
                    else
                    {
                        _activeAnnotation.Dispose();
                    }
                    _activeAnnotation = null;
                    InvalidateSafe(bounds);
                    if (_toolbarLayout is not null)
                    {
                        InvalidateSafe(_toolbarLayout.GetPaintBounds());
                    }
                }
                break;
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!_hasSelection) return;

        float delta = e.Delta > 0 ? 1f : -1f;
        AdjustStrokeWidth(delta);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (_inlineTextBox is not null)
        {
            return;
        }

        if (e.KeyCode == Keys.Space)
        {
            _spaceHeld = true;
            if (_hasSelection && _mode == InteractionMode.None && _selection.Contains(PointToClient(Cursor.Position)))
            {
                Cursor = Cursors.SizeAll;
            }
            return;
        }

        if (e.KeyCode == Keys.Escape)
        {
            e.Handled = true;
            Close();
            return;
        }

        if (e.Control && e.KeyCode == Keys.A)
        {
            e.Handled = true;
            SelectActiveMonitor();
            return;
        }

        if (!_hasSelection) return;

        if (e.Control)
        {
            switch (e.KeyCode)
            {
                case Keys.C:
                    e.Handled = true;
                    CopyToClipboardAndClose();
                    return;
                case Keys.S:
                    e.Handled = true;
                    if (e.Shift) SaveWithDialogAndClose();
                    else QuickSaveAndClose();
                    return;
                case Keys.Z:
                    e.Handled = true;
                    if (e.Shift) Redo();
                    else Undo();
                    return;
                case Keys.Y:
                    e.Handled = true;
                    Redo();
                    return;
            }
        }

        switch (e.KeyCode)
        {
            case Keys.Enter:
                e.Handled = true;
                CopyToClipboardAndClose();
                break;
            case Keys.Back:
                e.Handled = true;
                Undo();
                break;
            case Keys.D1:
            case Keys.A:
                SetActiveTool(DrawingTool.Arrow);
                break;
            case Keys.D2:
            case Keys.L:
                SetActiveTool(DrawingTool.Line);
                break;
            case Keys.D3:
            case Keys.R:
                SetActiveTool(DrawingTool.Rectangle);
                break;
            case Keys.D4:
            case Keys.P:
                SetActiveTool(DrawingTool.Pen);
                break;
            case Keys.D5:
            case Keys.H:
                SetActiveTool(DrawingTool.Highlight);
                break;
            case Keys.D6:
            case Keys.T:
                SetActiveTool(DrawingTool.Text);
                break;
            case Keys.D7:
            case Keys.B:
                SetActiveTool(DrawingTool.Blur);
                break;
            case Keys.OemOpenBrackets:
                AdjustStrokeWidth(-1f);
                break;
            case Keys.OemCloseBrackets:
                AdjustStrokeWidth(1f);
                break;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode == Keys.Space)
        {
            _spaceHeld = false;
            UpdateHoverAndCursor(PointToClient(Cursor.Position));
        }
    }

    private void SelectActiveMonitor()
    {
        Point pt = PointToClient(Cursor.Position);
        var mon = _snapshot.FindMonitorAtClientPoint(pt);
        _selection = mon.ClientBounds;
        _hasSelection = true;
        _mode = InteractionMode.None;
        _toolbarLayout = ComputeCachedToolbarLayout(_selection);
        Invalidate();
    }

    private void HandleToolbarClick(ToolbarItem item)
    {
        switch (item.Kind)
        {
            case ToolbarItemKind.Tool when item.Tool.HasValue:
                SetActiveTool(item.Tool.Value);
                break;

            case ToolbarItemKind.ColorSwatch when item.SwatchColor.HasValue:
                _activeColor = item.SwatchColor.Value;
                _settings.ActiveColor = _activeColor;
                _settings.Save();
                if (_toolbarLayout is not null) InvalidateSafe(_toolbarLayout.GetPaintBounds());
                break;

            case ToolbarItemKind.Undo:
                Undo();
                break;

            case ToolbarItemKind.Save:
                QuickSaveAndClose();
                break;

            case ToolbarItemKind.Copy:
                CopyToClipboardAndClose();
                break;

            case ToolbarItemKind.Cancel:
                Close();
                break;
        }
    }

    private void SetActiveTool(DrawingTool tool)
    {
        if (_activeTool == tool) return;
        _activeTool = tool;
        if (_toolbarLayout is not null) InvalidateSafe(_toolbarLayout.GetPaintBounds());
        UpdateHoverAndCursor(PointToClient(Cursor.Position));
    }

    private void AdjustStrokeWidth(float delta)
    {
        float next = Math.Clamp(_strokeWidth + delta, 2f, 16f);
        if (Math.Abs(next - _strokeWidth) < 0.01f) return;

        _strokeWidth = next;
        _settings.StrokeWidth = _strokeWidth;
        _settings.Save();

        _hudMessage = $"Толщина  {(int)_strokeWidth} px";
        _hudTimer.Stop();
        _hudTimer.Start();
        Invalidate();
    }

    private void Undo()
    {
        if (_annotations.Count == 0) return;
        var last = _annotations[^1];
        _annotations.RemoveAt(_annotations.Count - 1);
        _redoStack.Push(last);
        InvalidateSafe(last.GetBounds());
        if (_toolbarLayout is not null) InvalidateSafe(_toolbarLayout.GetPaintBounds());
    }

    private void Redo()
    {
        if (_redoStack.Count == 0) return;
        var ann = _redoStack.Pop();
        _annotations.Add(ann);
        InvalidateSafe(ann.GetBounds());
        if (_toolbarLayout is not null) InvalidateSafe(_toolbarLayout.GetPaintBounds());
    }

    private void ClearRedoStack()
    {
        while (_redoStack.Count > 0)
        {
            _redoStack.Pop().Dispose();
        }
    }

    private void ResetSelection()
    {
        foreach (var ann in _annotations) ann.Dispose();
        _annotations.Clear();
        ClearRedoStack();
        _activeAnnotation?.Dispose();
        _activeAnnotation = null;
        _selection = Rectangle.Empty;
        _lastDimensionBadgeBounds = Rectangle.Empty;
        _hasSelection = false;
        _toolbarLayout = null;
        _hoveredItem = null;
        _mode = InteractionMode.None;
        Cursor = Cursors.Cross;
        Invalidate();
    }

    private void StartInlineText(Point location)
    {
        float scale = _toolbarLayout?.Scale ?? _initialMonitor.DpiScale;
        float fontSizePx = Math.Clamp((14f + _strokeWidth * 2.2f) * scale, 14f, 72f);

        _inlineTextLocation = location;
        int minW = (int)(130 * scale);
        int maxW = Math.Max(minW, _selection.Right - location.X - 10);

        var tb = new TextBox
        {
            BorderStyle = BorderStyle.None,
            BackColor = Color.FromArgb(30, 32, 40),
            ForeColor = _activeColor == Color.FromArgb(0x1C, 0x1C, 0x1E) ? Color.White : _activeColor,
            Font = new Font("Segoe UI", fontSizePx, FontStyle.Bold, GraphicsUnit.Pixel),
            Location = location,
            Width = Math.Min((int)(220 * scale), maxW),
            Multiline = false
        };

        tb.TextChanged += (_, _) =>
        {
            Rectangle before = GetInlineFrameBounds(tb.Bounds, includeShadow: true);
            Size sz = TextRenderer.MeasureText(tb.Text + "WW", tb.Font);
            tb.Width = Math.Clamp(sz.Width + 16, minW, maxW);
            InvalidateSafe(Rectangle.Union(before, GetInlineFrameBounds(tb.Bounds, includeShadow: true)));
        };

        tb.KeyDown += (_, ke) =>
        {
            if (ke.KeyCode == Keys.Enter)
            {
                ke.Handled = true;
                ke.SuppressKeyPress = true;
                CommitInlineText();
            }
            else if (ke.KeyCode == Keys.Escape)
            {
                ke.Handled = true;
                ke.SuppressKeyPress = true;
                CancelInlineText();
            }
        };

        _inlineTextBox = tb;
        Controls.Add(tb);
        InvalidateSafe(GetInlineFrameBounds(tb.Bounds, includeShadow: true));
        tb.Focus();
    }

    private void CommitInlineText()
    {
        if (_inlineTextBox is null) return;
        string text = _inlineTextBox.Text.Trim();
        var boxBounds = GetInlineFrameBounds(_inlineTextBox.Bounds, includeShadow: true);

        Controls.Remove(_inlineTextBox);
        _inlineTextBox.Dispose();
        _inlineTextBox = null;

        if (!string.IsNullOrWhiteSpace(text))
        {
            float scale = _toolbarLayout?.Scale ?? _initialMonitor.DpiScale;
            var ann = new TextAnnotation(_inlineTextLocation, text, _activeColor, _strokeWidth, scale);
            _annotations.Add(ann);
            ClearRedoStack();
            InvalidateSafe(Rectangle.Union(boxBounds, ann.GetBounds()));
        }
        else
        {
            InvalidateSafe(boxBounds);
        }

        Focus();
    }

    private void CancelInlineText()
    {
        if (_inlineTextBox is null) return;
        var boxBounds = GetInlineFrameBounds(_inlineTextBox.Bounds, includeShadow: true);
        Controls.Remove(_inlineTextBox);
        _inlineTextBox.Dispose();
        _inlineTextBox = null;
        InvalidateSafe(boxBounds);
        Focus();
    }

    private void CopyToClipboardAndClose()
    {
        if (!_hasSelection || _selection.Width <= 0 || _selection.Height <= 0) return;

        CommitInlineText();
        Rectangle sel = _selection;
        Point anchorScreen = new(sel.Right + _virtualBounds.X, sel.Bottom + _virtualBounds.Y);

        using Bitmap finalBmp = Annotation.RenderFinalImage(_snapshot.RawBitmap, sel, _annotations);
        bool ok = TryCopyBitmapToClipboard(finalBmp);

        Hide();
        Close();

        if (ok)
        {
            ToastForm.ShowToast($"Скопировано в буфер  •  {sel.Width} × {sel.Height} px", anchorScreen);
        }
        else
        {
            ToastForm.ShowToast("Не удалось записать в буфер обмена", anchorScreen, Color.FromArgb(0xFF, 0x3B, 0x30), ToastKind.Error);
        }
    }

    private void QuickSaveAndClose()
    {
        if (!_hasSelection || _selection.Width <= 0 || _selection.Height <= 0) return;

        CommitInlineText();
        Rectangle sel = _selection;
        Point anchorScreen = new(sel.Right + _virtualBounds.X, sel.Bottom + _virtualBounds.Y);

        using Bitmap finalBmp = Annotation.RenderFinalImage(_snapshot.RawBitmap, sel, _annotations);

        string dir = _settings.GetEffectiveSaveDirectory();
        string fileName = $"Screenshot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png";
        string fullPath = Path.Combine(dir, fileName);
        int counter = 1;
        while (File.Exists(fullPath))
        {
            fileName = $"Screenshot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}_{counter++}.png";
            fullPath = Path.Combine(dir, fileName);
        }

        finalBmp.Save(fullPath, ImageFormat.Png);
        TryCopyBitmapToClipboard(finalBmp);

        Hide();
        Close();

        ToastForm.ShowToast($"Сохранено и скопировано  •  {fileName}", anchorScreen, Color.FromArgb(0x0A, 0x84, 0xFF));
    }

    private void SaveWithDialogAndClose()
    {
        if (!_hasSelection || _selection.Width <= 0 || _selection.Height <= 0) return;

        CommitInlineText();
        Rectangle sel = _selection;
        Point anchorScreen = new(sel.Right + _virtualBounds.X, sel.Bottom + _virtualBounds.Y);

        using Bitmap finalBmp = Annotation.RenderFinalImage(_snapshot.RawBitmap, sel, _annotations);
        Hide();

        using var dlg = new SaveFileDialog
        {
            Title = "Сохранить скриншот",
            Filter = "PNG изображение (*.png)|*.png|JPEG изображение (*.jpg)|*.jpg",
            InitialDirectory = _settings.GetEffectiveSaveDirectory(),
            FileName = $"Screenshot_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png"
        };

        if (dlg.ShowDialog() == DialogResult.OK)
        {
            var fmt = dlg.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                ? ImageFormat.Jpeg
                : ImageFormat.Png;
            finalBmp.Save(dlg.FileName, fmt);
            _settings.SaveDirectory = Path.GetDirectoryName(dlg.FileName);
            _settings.Save();
            ToastForm.ShowToast($"Сохранено  •  {Path.GetFileName(dlg.FileName)}", anchorScreen, Color.FromArgb(0x0A, 0x84, 0xFF));
        }

        Close();
    }

    public static bool TryCopyBitmapToClipboard(Bitmap bitmap)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var pngStream = new MemoryStream();
                bitmap.Save(pngStream, ImageFormat.Png);
                pngStream.Position = 0;

                var dataObj = new DataObject();
                dataObj.SetData(DataFormats.Bitmap, true, bitmap);
                dataObj.SetData("PNG", false, pngStream);
                Clipboard.SetDataObject(dataObj, true);
                return true;
            }
            catch
            {
                Thread.Sleep(25);
            }
        }
        return false;
    }

    private Annotation CreateAnnotationForTool(DrawingTool tool, Point start)
    {
        float scale = _toolbarLayout?.Scale ?? _initialMonitor.DpiScale;
        float scaledWidth = _strokeWidth * Math.Max(1f, scale * 0.85f);

        return tool switch
        {
            DrawingTool.Arrow => new ArrowAnnotation(start, start, _activeColor, scaledWidth),
            DrawingTool.Line => new LineAnnotation(start, start, _activeColor, scaledWidth),
            DrawingTool.Rectangle => new RectAnnotation(start, start, _activeColor, scaledWidth),
            DrawingTool.Pen => new PenAnnotation(start, _activeColor, scaledWidth),
            DrawingTool.Highlight => new HighlightAnnotation(start, _activeColor, scaledWidth),
            DrawingTool.Blur => new BlurAnnotation(start, start, scaledWidth),
            _ => new ArrowAnnotation(start, start, _activeColor, scaledWidth)
        };
    }

    private void UpdateHoverAndCursor(Point pt)
    {
        if (!_hasSelection)
        {
            Cursor = Cursors.Cross;
            return;
        }

        ToolbarItem? nextHover = _toolbarLayout?.HitTest(pt);
        if (!ReferenceEquals(nextHover, _hoveredItem))
        {
            _hoveredItem = nextHover;
            if (_toolbarLayout is not null)
            {
                InvalidateSafe(_toolbarLayout.GetPaintBounds());
            }
        }

        if (nextHover is not null)
        {
            Cursor = Cursors.Hand;
            return;
        }

        ResizeHandle handle = HitTestResizeHandle(pt);
        if (handle != ResizeHandle.None)
        {
            Cursor = GetCursorForHandle(handle);
            return;
        }

        if ((_spaceHeld && _selection.Contains(pt)) || IsOnSelectionEdge(pt))
        {
            Cursor = Cursors.SizeAll;
            return;
        }

        if (_selection.Contains(pt))
        {
            Cursor = _activeTool == DrawingTool.Text ? Cursors.IBeam : Cursors.Cross;
            return;
        }

        Cursor = Cursors.Cross;
    }

    private IEnumerable<(ResizeHandle Handle, PointF Pt)> GetHandlePoints(Rectangle sel)
    {
        float midX = sel.Left + sel.Width / 2f;
        float midY = sel.Top + sel.Height / 2f;
        yield return (ResizeHandle.TopLeft, new PointF(sel.Left, sel.Top));
        yield return (ResizeHandle.Top, new PointF(midX, sel.Top));
        yield return (ResizeHandle.TopRight, new PointF(sel.Right, sel.Top));
        yield return (ResizeHandle.Right, new PointF(sel.Right, midY));
        yield return (ResizeHandle.BottomRight, new PointF(sel.Right, sel.Bottom));
        yield return (ResizeHandle.Bottom, new PointF(midX, sel.Bottom));
        yield return (ResizeHandle.BottomLeft, new PointF(sel.Left, sel.Bottom));
        yield return (ResizeHandle.Left, new PointF(sel.Left, midY));
    }

    private ResizeHandle HitTestResizeHandle(Point pt)
    {
        float scale = _toolbarLayout?.Scale ?? _initialMonitor.DpiScale;
        float hitRadius = 10f * scale;
        float hitSq = hitRadius * hitRadius;

        foreach (var (handle, hPt) in GetHandlePoints(_selection))
        {
            float dx = pt.X - hPt.X;
            float dy = pt.Y - hPt.Y;
            if (dx * dx + dy * dy <= hitSq)
            {
                return handle;
            }
        }
        return ResizeHandle.None;
    }

    private bool IsOnSelectionEdge(Point pt)
    {
        int tol = (int)Math.Ceiling(6 * (_toolbarLayout?.Scale ?? 1f));
        var outer = _selection;
        outer.Inflate(tol, tol);
        var inner = _selection;
        inner.Inflate(-tol, -tol);
        return outer.Contains(pt) && !inner.Contains(pt);
    }

    private static Cursor GetCursorForHandle(ResizeHandle handle) => handle switch
    {
        ResizeHandle.TopLeft or ResizeHandle.BottomRight => Cursors.SizeNWSE,
        ResizeHandle.TopRight or ResizeHandle.BottomLeft => Cursors.SizeNESW,
        ResizeHandle.Top or ResizeHandle.Bottom => Cursors.SizeNS,
        ResizeHandle.Left or ResizeHandle.Right => Cursors.SizeWE,
        _ => Cursors.Cross
    };

    private static Rectangle ComputeResizedRect(Rectangle orig, ResizeHandle handle, Point cur)
    {
        int l = orig.Left, t = orig.Top, r = orig.Right, b = orig.Bottom;
        switch (handle)
        {
            case ResizeHandle.TopLeft: l = cur.X; t = cur.Y; break;
            case ResizeHandle.Top: t = cur.Y; break;
            case ResizeHandle.TopRight: r = cur.X; t = cur.Y; break;
            case ResizeHandle.Right: r = cur.X; break;
            case ResizeHandle.BottomRight: r = cur.X; b = cur.Y; break;
            case ResizeHandle.Bottom: b = cur.Y; break;
            case ResizeHandle.BottomLeft: l = cur.X; b = cur.Y; break;
            case ResizeHandle.Left: l = cur.X; break;
        }
        return NormalizeRect(new Point(l, t), new Point(r, b));
    }

    private static Rectangle NormalizeRect(Point a, Point b)
    {
        int x1 = Math.Min(a.X, b.X);
        int y1 = Math.Min(a.Y, b.Y);
        int x2 = Math.Max(a.X, b.X);
        int y2 = Math.Max(a.Y, b.Y);
        return new Rectangle(x1, y1, Math.Max(1, x2 - x1), Math.Max(1, y2 - y1));
    }

    private Point ClampToClient(Point pt) => new(
        Math.Clamp(pt.X, 0, Math.Max(0, Width - 1)),
        Math.Clamp(pt.Y, 0, Math.Max(0, Height - 1)));

    private static PointF ClampPointToRect(Point pt, Rectangle r) => new(
        Math.Clamp(pt.X, r.Left, r.Right),
        Math.Clamp(pt.Y, r.Top, r.Bottom));

    private void InvalidateCrosshairStrips(Point pt)
    {
        var mon = _snapshot.FindMonitorAtClientPoint(pt).ClientBounds;
        InvalidateSafe(new Rectangle(mon.Left, pt.Y - 1, mon.Width, 4));
        InvalidateSafe(new Rectangle(pt.X - 1, mon.Top, 4, mon.Height));
    }

    // Ultra-fast XOR delta invalidation: repaints ONLY newly exposed/hidden strips + thin borders + badge!
    private void InvalidateSelectionDelta(Rectangle oldSel, Rectangle newSel, bool includeHandles = false)
    {
        float s = _toolbarLayout?.Scale ?? _initialMonitor.DpiScale;
        // Covers the corner brackets (drawn up to ~5*s px inside the edge) and edge handles
        int borderPad = includeHandles ? (int)Math.Ceiling(10 * s) : (int)Math.Ceiling(6 * s) + 2;

        using var region = new Region();
        region.MakeEmpty();

        if (!oldSel.IsEmpty) region.Union(oldSel);
        if (!newSel.IsEmpty) region.Xor(newSel);

        AddBorderBand(region, oldSel, borderPad);
        AddBorderBand(region, newSel, borderPad);

        if (!_lastDimensionBadgeBounds.IsEmpty)
        {
            region.Union(_lastDimensionBadgeBounds);
        }

        // Include approximate new dimension badge region around top-left of newSel
        var badgeHint = new Rectangle(
            newSel.Left - 8,
            newSel.Top - (int)Math.Ceiling(56 * s),
            (int)Math.Ceiling(190 * s),
            (int)Math.Ceiling(108 * s));
        region.Union(badgeHint);

        region.Intersect(new Rectangle(0, 0, Width, Height));
        Invalidate(region);
    }

    private static void AddBorderBand(Region region, Rectangle r, int pad)
    {
        if (r.IsEmpty) return;
        region.Union(new Rectangle(r.Left - pad, r.Top - pad, r.Width + pad * 2, pad * 2));
        region.Union(new Rectangle(r.Left - pad, r.Bottom - pad, r.Width + pad * 2, pad * 2));
        region.Union(new Rectangle(r.Left - pad, r.Top - pad, pad * 2, r.Height + pad * 2));
        region.Union(new Rectangle(r.Right - pad, r.Top - pad, pad * 2, r.Height + pad * 2));
    }

    private void InvalidateSelectionUnion(Rectangle oldSel, Rectangle newSel)
    {
        float s = _toolbarLayout?.Scale ?? _initialMonitor.DpiScale;
        int padX = (int)Math.Ceiling(160 * s);
        int padY = (int)Math.Ceiling(72 * s);
        Rectangle dirty = oldSel.IsEmpty ? newSel : Rectangle.Union(oldSel, newSel);
        dirty.Inflate(padX, padY);
        InvalidateSafe(dirty);
    }

    private void InvalidateSafe(Rectangle r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        Rectangle clamped = Rectangle.Intersect(r, new Rectangle(0, 0, Width, Height));
        if (clamped.Width > 0 && clamped.Height > 0)
        {
            Invalidate(clamped);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hudTimer.Dispose();
            if (_bufferReserved)
            {
                // Give the session-sized back buffer back to the OS right away
                var context = BufferedGraphicsManager.Current;
                context.Invalidate();
                context.MaximumBuffer = _previousMaxBuffer;
                _bufferReserved = false;
            }
            _inlineTextBox?.Dispose();
            _activeAnnotation?.Dispose();
            foreach (var ann in _annotations) ann.Dispose();
            _annotations.Clear();
            ClearRedoStack();
            _snapshot.Dispose();
        }
        base.Dispose(disposing);
    }
}
