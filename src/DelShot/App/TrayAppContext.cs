using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace DelShot;

public sealed class TrayAppContext : ApplicationContext
{
    private const int HotkeyId = 0xD315;
    private const int WmHookTrigger = 0x8000 + 0x52; // WM_APP + n, posted by the keyboard hook thread
    public static readonly uint WmTriggerCapture = NativeMethods.RegisterWindowMessage("DelShot_TriggerCapture_Msg");

    private readonly AppSettings _settings;
    private readonly HotkeyMessageWindow _hotkeyWindow;
    private readonly LowLevelKeyboardHook _keyboardHook;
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
        _activeIcon = AppIcon.CreateForTray(paused: false);
        _pausedIcon = AppIcon.CreateForTray(paused: true);

        _hotkeyWindow = new HotkeyMessageWindow(
            onHotkey: BeginCapture,
            onExternalTrigger: BeginCapture);
        _keyboardHook = new LowLevelKeyboardHook(_hotkeyWindow.Handle, WmHookTrigger);

        var menu = new ContextMenuStrip();
        DarkMenuRenderer.Apply(menu);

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
        DarkMenuRenderer.Apply(hotkeyMenu.DropDown);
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

        var aboutItem = new ToolStripMenuItem($"О программе  ·  v{AppInfo.Version}");
        aboutItem.Click += (_, _) => AppInfo.OpenRepository();
        menu.Items.Add(aboutItem);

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
        ScheduleWarmUp(_settings);

        if (!silentStart)
        {
            var (_, _, hkLabel) = AppSettings.GetHotkeySpec(_settings.Hotkey);
            string startMsg = _settings.Hotkey == HotkeyPreset.Paused
                ? "DelShot запущен (горячая клавиша на паузе)"
                : $"DelShot готов  •  Нажмите {hkLabel} для скриншота";
            ToastForm.ShowToast(startMsg, ScreenCapture.GetPhysicalCursorPosition(), Color.FromArgb(0x0A, 0x84, 0xFF), ToastKind.Info);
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
            _keyboardHook.Configure(0, 0);
            return;
        }

        // The low-level hook sees the key even inside fullscreen apps and games that block hotkeys;
        // RegisterHotKey stays as the fallback for elevated (admin) windows the hook cannot see.
        _keyboardHook.Configure(vk, mods);
        _hotkeyRegistered = NativeMethods.RegisterHotKey(_hotkeyWindow.Handle, HotkeyId, mods, vk);
        if (!_hotkeyRegistered && !_keyboardHook.IsInstalled && notifyOnError)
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
        _keyboardHook.Disarm();

        ScreenSnapshot? snapshot = null;
        OverlayForm? overlay = null;
        try
        {
            // The screen is captured on a worker thread while the overlay window and its back buffer
            // are prepared here; both halves take tens of milliseconds, so they overlap.
            snapshot = ScreenCapture.BeginCapture();
            overlay = new OverlayForm(snapshot, _settings);
            overlay.PrepareOffscreen();
            snapshot.WaitUntilReady();

            var shown = overlay;
            _activeOverlay = shown;
            shown.FormClosed += (_, _) =>
            {
                _activeOverlay = null;
                shown.Dispose();
                ApplyHotkey(_settings.Hotkey, notifyOnError: false);
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false);
            };
            shown.Show();
        }
        catch (Exception ex)
        {
            if (overlay is not null) overlay.Dispose(); // the overlay owns the snapshot
            else snapshot?.Dispose();
            _activeOverlay = null;
            ApplyHotkey(_settings.Hotkey, notifyOnError: false);
            ToastForm.ShowToast($"Ошибка захвата  •  {ex.Message}", ScreenCapture.GetPhysicalCursorPosition(), Color.FromArgb(0xFF, 0x3B, 0x30), ToastKind.Error);
        }
    }

    /// <summary>
    /// Shortly after start, run the capture pipeline invisibly on a 16×16 region and every drawing path
    /// of the overlay on a tiny bitmap: DLLs, fonts, the thread pool and our code get loaded and compiled
    /// now instead of on the first Del press.
    /// </summary>
    private static void ScheduleWarmUp(AppSettings settings)
    {
        var timer = new System.Windows.Forms.Timer { Interval = 1500 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            try
            {
                // Real capture + a hidden (never shown) overlay window with its back buffer
                var virtualBounds = ScreenCapture.GetVirtualScreenBounds();
                var region = new Rectangle(virtualBounds.X, virtualBounds.Y, 16, 16);
                using (var warmOverlay = new OverlayForm(ScreenCapture.CaptureRegion(region), settings))
                {
                    warmOverlay.PrepareOffscreen();
                }

                using var bmp = new Bitmap(96, 96, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                using var g = Graphics.FromImage(bmp);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                var monitor = new Rectangle(0, 0, 1920, 1080);
                var selection = new Rectangle(40, 40, 400, 300);
                var layout = ToolbarRenderer.ComputeLayout(selection, monitor, monitor, 1f);
                ToolbarRenderer.DrawHintPill(g, "Warm [Esc] up", monitor, 1f);
                ToolbarRenderer.DrawCrosshairGuides(g, new Point(20, 20), monitor);
                ToolbarRenderer.DrawSelectionFrame(g, selection, 1f, showHandles: true);
                ToolbarRenderer.DrawDimensionBadge(g, selection, monitor, 1f);
                ToolbarRenderer.DrawToolbar(g, layout, DrawingTool.Arrow, Color.Red, canUndo: true, hoveredItem: layout.Items[0]);
                ToolbarRenderer.DrawHudPill(g, "4 px", layout, Color.Red, 4f);
                ToolbarRenderer.DrawLoupe(g, bmp, new Point(48, 48), monitor, 1f);
                using var dimmed = ScreenCapture.CreateDimmedCopy(bmp);
            }
            catch
            {
                // Warm-up is best effort only.
            }
        };
        timer.Start();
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
        _keyboardHook.Dispose();
        _activeOverlay?.Close();
        _hotkeyWindow.DestroyHandle();
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
        base.ExitThreadCore();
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
            if ((m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId) || m.Msg == WmHookTrigger)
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
