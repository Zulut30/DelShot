using System.Drawing;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace DelShot;

public enum HotkeyPreset
{
    Delete,
    CtrlDelete,
    AltDelete,
    PrintScreen,
    Paused
}

public sealed class AppSettings
{
    private const string AutostartRegPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string AutostartValueName = "DelShot";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public HotkeyPreset Hotkey { get; set; } = HotkeyPreset.Delete;
    public HotkeyPreset LastActiveHotkey { get; set; } = HotkeyPreset.Delete;
    public string ColorHex { get; set; } = "#FF3B30";
    public float StrokeWidth { get; set; } = 4f;
    public string? SaveDirectory { get; set; }

    [JsonIgnore]
    public Color ActiveColor
    {
        get
        {
            try
            {
                return ColorTranslator.FromHtml(ColorHex);
            }
            catch
            {
                return Color.FromArgb(0xFF, 0x3B, 0x30);
            }
        }
        set => ColorHex = $"#{value.R:X2}{value.G:X2}{value.B:X2}";
    }

    public string GetEffectiveSaveDirectory()
    {
        if (!string.IsNullOrWhiteSpace(SaveDirectory) && Directory.Exists(SaveDirectory))
        {
            return SaveDirectory;
        }

        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        string screenshots = Path.Combine(pictures, "Screenshots");
        Directory.CreateDirectory(screenshots);
        return screenshots;
    }

    public static string GetSettingsDirectory()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DelShot");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string GetSettingsPath() => Path.Combine(GetSettingsDirectory(), "settings.json");

    public static AppSettings Load()
    {
        try
        {
            string path = GetSettingsPath();
            if (File.Exists(path))
            {
                string json = File.ReadAllText(path);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.StrokeWidth = Math.Clamp(loaded.StrokeWidth, 2f, 16f);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupt settings file.
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            string path = GetSettingsPath();
            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch
        {
            // Ignore settings write failures.
        }
    }

    public static (uint Modifiers, uint VirtualKey, string Label) GetHotkeySpec(HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.Delete => (NativeMethods.MOD_NONE | NativeMethods.MOD_NOREPEAT, NativeMethods.VK_DELETE, "Del"),
        HotkeyPreset.CtrlDelete => (NativeMethods.MOD_CONTROL | NativeMethods.MOD_NOREPEAT, NativeMethods.VK_DELETE, "Ctrl + Del"),
        HotkeyPreset.AltDelete => (NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, NativeMethods.VK_DELETE, "Alt + Del"),
        HotkeyPreset.PrintScreen => (NativeMethods.MOD_NONE | NativeMethods.MOD_NOREPEAT, NativeMethods.VK_SNAPSHOT, "Print Screen"),
        _ => (0, 0, "Отключена")
    };

    public static bool IsAutostartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutostartRegPath, writable: false);
            return key?.GetValue(AutostartValueName) is string val && !string.IsNullOrWhiteSpace(val);
        }
        catch
        {
            return false;
        }
    }

    public static void SetAutostart(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(AutostartRegPath, writable: true);
            if (key is null) return;

            if (enabled)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    key.SetValue(AutostartValueName, $"\"{exePath}\" --autostart");
                }
            }
            else
            {
                key.DeleteValue(AutostartValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry errors.
        }
    }
}
