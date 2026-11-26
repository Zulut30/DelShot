using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace DelShot;

public sealed class TrayAppContext : ApplicationContext
{
    private const int HotkeyId = 0xD315;
    public static readonly uint WmTriggerCapture = NativeMethods.RegisterWindowMessage("DelShot_TriggerCapture_Msg");

    private readonly AppSettings _settings;
    private readonly HotkeyMessageWindow _hotkeyWindow;
    private readonly NotifyIcon _trayIcon;
    private readonly Icon _activeIcon;
    private readonly Icon _pausedIcon;

    private readonly ToolStripMenuItem _captureItem;
    private readonly ToolStripMenuItem _pauseItem;
    private readonly Dictionary<HotkeyPreset, ToolStripMenuItem> _hotkeyMenuItems = new();
    private readonly ToolStripMenuItem _autostartItem;

    private OverlayForm? _activeOverlay;
    private bool _hotkeyRegistered;

    public TrayAppContext(AppSettings settings, bool silentStart = false)
    {
        _settings = settings;
        _activeIcon = CreateAppIcon(paused: false);
        _pausedIcon = CreateAppIcon(paused: true);

        _hotkeyWindow = new HotkeyMessageWindow(
            onHotkey: BeginCapture,
            onExternalTrigger: BeginCapture);

        var menu = new ContextMenuStrip();

        _captureItem = new ToolStripMenuItem("Сделать скриншот (Del)")
        {
            Font = new Font(menu.Font, FontStyle.Bold)
        };
        _captureItem.Click += (_, _) => BeginCapture();
        menu.Items.Add(_captureItem);

        _pauseItem = new ToolStripMenuItem("Пауза горячей клавиши")
        {
            Checked = _settings.Hotkey == HotkeyPreset.Paused
        };
        _pauseItem.Click += (_, _) => TogglePauseHotkey();
        menu.Items.Add(_pauseItem);

        var hotkeyMenu = new ToolStripMenuItem("Горячая клавиша");
        AddHotkeyOption(hotkeyMenu, HotkeyPreset.Delete, "Del (по умолчанию)");
        AddHotkeyOption(hotkeyMenu, HotkeyPreset.CtrlDelete, "Ctrl + Del");
        AddHotkeyOption(hotkeyMenu, HotkeyPreset.AltDelete, "Alt + Del");
        AddHotkeyOption(hotkeyMenu, HotkeyPreset.PrintScreen, "Print Screen");
        hotkeyMenu.DropDownItems.Add(new ToolStripSeparator());
        AddHotkeyOption(hotkeyMenu, HotkeyPreset.Paused, "Отключена (пауза)");
        menu.Items.Add(hotkeyMenu);

        menu.Items.Add(new ToolStripSeparator());

        var openFolderItem = new ToolStripMenuItem("Открыть папку скриншотов");
        openFolderItem.Click += (_, _) => OpenScreenshotsFolder();
        menu.Items.Add(openFolderItem);

        _autostartItem = new ToolStripMenuItem("Автозапуск с Windows")
        {
            Checked = AppSettings.IsAutostartEnabled()
        };
        _autostartItem.Click += (_, _) => ToggleAutostart();
        menu.Items.Add(_autostartItem);

        menu.Items.Add(new ToolStripSeparator());

        var exitItem = new ToolStripMenuItem("Выход");
        exitItem.Click += (_, _) => ExitThread();
        menu.Items.Add(exitItem);

        _trayIcon = new NotifyIcon
        {
            Icon = _activeIcon,
            ContextMenuStrip = menu,
            Visible = true,
            Text = "DelShot — скриншот области"
        };
        _trayIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                BeginCapture();
            }
        };

        ApplyHotkey(_settings.Hotkey, notifyOnError: true);

        if (!silentStart)
        {
            var (_, _, hkLabel) = AppSettings.GetHotkeySpec(_settings.Hotkey);
            string startMsg = _settings.Hotkey == HotkeyPreset.Paused
                ? "DelShot запущен (горячая клавиша на паузе)"
                : $"DelShot готов  •  Нажмите {hkLabel} для скриншота";
            ToastForm.ShowToast(startMsg, ScreenCapture.GetPhysicalCursorPosition(), Color.FromArgb(0x0A, 0x84, 0xFF));
        }
    }

    private void AddHotkeyOption(ToolStripMenuItem parent, HotkeyPreset preset, string text)
    {
        var item = new ToolStripMenuItem(text)
        {
            Checked = _settings.Hotkey == preset
        };
        item.Click += (_, _) =>
        {
            if (preset != HotkeyPreset.Paused)
            {
                _settings.LastActiveHotkey = preset;
            }
            _settings.Hotkey = preset;
            _settings.Save();
            ApplyHotkey(preset, notifyOnError: true);
        };
        _hotkeyMenuItems[preset] = item;
        parent.DropDownItems.Add(item);
    }

    private void TogglePauseHotkey()
    {
        if (_settings.Hotkey == HotkeyPreset.Paused)
        {
            var restore = _settings.LastActiveHotkey == HotkeyPreset.Paused
                ? HotkeyPreset.Delete
                : _settings.LastActiveHotkey;
            _settings.Hotkey = restore;
        }
        else
        {
            _settings.LastActiveHotkey = _settings.Hotkey;
            _settings.Hotkey = HotkeyPreset.Paused;
        }
        _settings.Save();
        ApplyHotkey(_settings.Hotkey, notifyOnError: true);
    }

    private void ApplyHotkey(HotkeyPreset preset, bool notifyOnError)
    {
        UnregisterCurrentHotkey();

        foreach (var (p, mi) in _hotkeyMenuItems)
        {
            mi.Checked = p == preset;
        }

        bool isPaused = preset == HotkeyPreset.Paused;
        _pauseItem.Checked = isPaused;
        _trayIcon.Icon = isPaused ? _pausedIcon : _activeIcon;

        var (mods, vk, label) = AppSettings.GetHotkeySpec(preset);
        _captureItem.Text = isPaused
            ? "Сделать скриншот"
            : $"Сделать скриншот ({label})";
        _pauseItem.Text = isPaused
            ? "Возобновить горячую клавишу"
            : $"Пауза клавиши {label}";
        _trayIcon.Text = isPaused
            ? "DelShot (клавиша на паузе • ЛКМ — скриншот)"
            : $"DelShot — {label} или ЛКМ для скриншота";

        if (isPaused || vk == 0)
        {
            return;
        }

        _hotkeyRegistered = NativeMethods.RegisterHotKey(_hotkeyWindow.Handle, HotkeyId, mods, vk);
        if (!_hotkeyRegistered && notifyOnError)
        {
            _trayIcon.ShowBalloonTip(
                4000,
                "DelShot",
                $"Клавиша {label} уже занята другим приложением. Выберите другую в меню трея.",
                ToolTipIcon.Warning);
        }
    }

    private void UnregisterCurrentHotkey()
    {
        if (_hotkeyRegistered)
        {
            NativeMethods.UnregisterHotKey(_hotkeyWindow.Handle, HotkeyId);
            _hotkeyRegistered = false;
        }
    }

    private void BeginCapture()
    {
        if (_activeOverlay is not null)
        {
            _activeOverlay.Activate();
            return;
        }

        // Temporarily release global hotkey so Delete works inside inline Text tool
        UnregisterCurrentHotkey();

        ScreenSnapshot? snapshot = null;
        try
        {
            snapshot = ScreenCapture.CaptureVirtualScreen();
            var overlay = new OverlayForm(snapshot, _settings);
            _activeOverlay = overlay;
            overlay.FormClosed += (_, _) =>
            {
                _activeOverlay = null;
                overlay.Dispose();
                ApplyHotkey(_settings.Hotkey, notifyOnError: false);
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            };
            overlay.Show();
        }
        catch (Exception ex)
        {
            snapshot?.Dispose();
            _activeOverlay = null;
            ApplyHotkey(_settings.Hotkey, notifyOnError: false);
            ToastForm.ShowToast($"Ошибка захвата: {ex.Message}", ScreenCapture.GetPhysicalCursorPosition(), Color.FromArgb(0xFF, 0x3B, 0x30));
        }
    }

    private void ToggleAutostart()
    {
        bool next = !_autostartItem.Checked;
        AppSettings.SetAutostart(next);
        _autostartItem.Checked = AppSettings.IsAutostartEnabled();
    }

    private void OpenScreenshotsFolder()
    {
        try
        {
            string dir = _settings.GetEffectiveSaveDirectory();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        }
        catch
        {
            // Ignore explorer launch errors.
        }
    }

    protected override void ExitThreadCore()
    {
        UnregisterCurrentHotkey();
        _activeOverlay?.Close();
        _hotkeyWindow.DestroyHandle();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
        base.ExitThreadCore();
    }

    public static Icon CreateAppIcon(bool paused = false)
    {
        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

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

    private sealed class HotkeyMessageWindow : NativeWindow
    {
        private readonly Action _onHotkey;
        private readonly Action _onExternalTrigger;

        public HotkeyMessageWindow(Action onHotkey, Action onExternalTrigger)
        {
            _onHotkey = onHotkey;
            _onExternalTrigger = onExternalTrigger;
            CreateHandle(new CreateParams { Caption = "DelShot_HotkeySink" });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
            {
                _onHotkey();
                return;
            }
            if (WmTriggerCapture != 0 && (uint)m.Msg == WmTriggerCapture)
            {
                _onExternalTrigger();
                return;
            }
            base.WndProc(ref m);
        }
    }
}
