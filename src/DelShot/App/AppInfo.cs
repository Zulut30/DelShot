using System.Diagnostics;
using System.Reflection;

namespace DelShot;

internal static class AppInfo
{
    public const string RepositoryUrl = "https://github.com/Zulut30/DelShot";

    /// <summary>Product version without the "+commit" build metadata.</summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        string? v = typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(v)) return "1.0";
        int plus = v.IndexOf('+');
        return plus > 0 ? v[..plus] : v;
    }

    public static void OpenRepository()
    {
        try
        {
            Process.Start(new ProcessStartInfo(RepositoryUrl) { UseShellExecute = true });
        }
        catch
        {
            // No default browser registered: nothing useful to do.
        }
    }
}
