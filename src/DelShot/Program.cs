namespace DelShot;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\DelShot_SingleInstance_v1";

    [STAThread]
    private static void Main(string[] args)
    {
        NativeMethods.SetProcessDpiAwarenessContext(NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            if (TrayAppContext.WmTriggerCapture != 0)
            {
                NativeMethods.PostMessage(NativeMethods.HWND_BROADCAST, TrayAppContext.WmTriggerCapture, IntPtr.Zero, IntPtr.Zero);
            }
            return;
        }

        bool silentStart = args.Any(a => string.Equals(a, "--autostart", StringComparison.OrdinalIgnoreCase));

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => LogError(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex) LogError(ex);
        };

        var settings = AppSettings.Load();
        using var context = new TrayAppContext(settings, silentStart);
        Application.Run(context);
    }

    private static void LogError(Exception ex)
    {
        try
        {
            string logPath = Path.Combine(AppSettings.GetSettingsDirectory(), "error.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Ignore logging failures.
        }
    }
}
