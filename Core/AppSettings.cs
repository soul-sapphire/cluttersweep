using System.IO;
using System.Text.Json;

namespace ClutterSweep.Core;

public sealed class AppSettings
{
    public bool AutoCleanEnabled { get; set; } = false;
    public int AutoCleanRamThresholdPercent { get; set; } = 80;
    public int AutoCleanCooldownMinutes { get; set; } = 5;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool ShowTrayNotifications { get; set; } = true;
    public bool OneClickIncludeRam { get; set; } = true;
    public bool OneClickIncludeJunk { get; set; } = true;
    public bool OneClickIncludeBrowsers { get; set; } = true;
    public bool OneClickIncludeSystemFixes { get; set; } = true;

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "ClutterSweep",
        "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                string json = File.ReadAllText(SettingsPath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded != null) return loaded;
            }
        }
        catch { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            string? dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch { }
    }
}
