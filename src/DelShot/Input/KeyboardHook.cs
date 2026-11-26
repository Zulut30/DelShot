using System.Runtime.InteropServices;

namespace DelShot;

/// <summary>
/// Global low-level keyboard hook (WH_KEYBOARD_LL) running on its own thread.
/// RegisterHotKey never fires while a fullscreen app or game owns the keyboard through
/// Raw Input with RIDEV_NOHOTKEYS (or DirectInput exclusive mode); a low-level hook still sees the key.
/// The hook thread only filters one key and posts a message, so typing system-wide never waits on UI work.
/// </summary>
internal sealed class LowLevelKeyboardHook : IDisposable
{
    private const uint WmReinstall = 0x8000 + 0x51; // WM_APP + n, thread message
    private const uint RepeatWindowMs = 700;

    private readonly IntPtr _targetWindow;
    private readonly uint _triggerMessage;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new(false);
    private NativeMethods.LowLevelKeyboardProc? _proc;
    private IntPtr _hook;
    private uint _threadId;

    private volatile bool _installed;
    private volatile uint _vk;
    private volatile uint _modifiers;
    private volatile bool _armed;

    // Hook-thread-only state: lets us swallow auto-repeat and key-up of a press we consumed.
    private bool _consumedDown;
    private uint _lastDownTime;

    public LowLevelKeyboardHook(IntPtr targetWindow, uint triggerMessage)
    {
        _targetWindow = targetWindow;
        _triggerMessage = triggerMessage;
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "DelShot keyboard hook",
            Priority = ThreadPriority.Highest
        };
        _thread.Start();
        _ready.Wait(2000);
    }

    public bool IsInstalled => _installed;

    /// <summary>Watch <paramref name="vk"/> with exact <paramref name="modifiers"/> (MOD_*); vk = 0 disables.</summary>
    public void Configure(uint vk, uint modifiers)
    {
        _modifiers = modifiers & 0x000F;
        _vk = vk;
        _armed = vk != 0;

        // Windows silently drops low-level hooks that ever time out, so re-hook on every (re)arm.
        if (_threadId != 0)
        {
            NativeMethods.PostThreadMessage(_threadId, WmReinstall, IntPtr.Zero, IntPtr.Zero);
        }
    }

    /// <summary>Let the key through (e.g. while the capture overlay is open and Delete edits text).</summary>
    public void Disarm() => _armed = false;

    private void Run()
    {
        _threadId = NativeMethods.GetCurrentThreadId();
        NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE); // create the queue
        _proc = HookProc;
        Install();
        _ready.Set();

        while (NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            if (msg.hwnd == IntPtr.Zero && msg.message == WmReinstall)
            {
                Install();
            }
        }

        Uninstall();
    }

    private void Install()
    {
        Uninstall();
        _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _proc!, NativeMethods.GetModuleHandle(null), 0);
        _installed = _hook != IntPtr.Zero;
    }

    private void Uninstall()
    {
        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        _installed = false;
    }

    private IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        uint vk = _vk;
        if (nCode >= 0 && vk != 0)
        {
            var data = Marshal.PtrToStructure<NativeMethods.KBDLLHOOKSTRUCT>(lParam);
            if (data.vkCode == vk)
            {
                int msg = wParam.ToInt32();
                if (msg is NativeMethods.WM_KEYDOWN or NativeMethods.WM_SYSKEYDOWN)
                {
                    if (_consumedDown && unchecked(data.time - _lastDownTime) < RepeatWindowMs)
                    {
                        _lastDownTime = data.time; // auto-repeat of the press we already handled
                        return (IntPtr)1;
                    }

                    _consumedDown = false;
                    if (_armed && ModifiersMatch(_modifiers))
                    {
                        _consumedDown = true;
                        _lastDownTime = data.time;
                        NativeMethods.PostMessage(_targetWindow, _triggerMessage, IntPtr.Zero, IntPtr.Zero);
                        return (IntPtr)1;
                    }
                }
                else if ((msg is NativeMethods.WM_KEYUP or NativeMethods.WM_SYSKEYUP) && _consumedDown)
                {
                    _consumedDown = false;
                    return (IntPtr)1;
                }
            }
        }

        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private static bool ModifiersMatch(uint mods)
    {
        static bool Down(int key) => (NativeMethods.GetAsyncKeyState(key) & 0x8000) != 0;

        bool ctrl = Down(NativeMethods.VK_CONTROL);
        bool alt = Down(NativeMethods.VK_MENU);
        bool shift = Down(NativeMethods.VK_SHIFT);
        bool win = Down(NativeMethods.VK_LWIN) || Down(NativeMethods.VK_RWIN);

        return ctrl == ((mods & NativeMethods.MOD_CONTROL) != 0)
            && alt == ((mods & NativeMethods.MOD_ALT) != 0)
            && shift == ((mods & NativeMethods.MOD_SHIFT) != 0)
            && win == ((mods & NativeMethods.MOD_WIN) != 0);
    }

    public void Dispose()
    {
        _vk = 0;
        if (_threadId != 0)
        {
            NativeMethods.PostThreadMessage(_threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread.Join(1000);
        }
        _ready.Dispose();
    }
}
