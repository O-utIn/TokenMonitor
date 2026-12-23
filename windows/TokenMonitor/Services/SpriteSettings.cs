using System.IO;
using System.Text.Json;
using System.Windows;

namespace TokenMonitor.Services;

/// <summary>桌面精灵偏好设置（开关与位置持久化）。</summary>
public static class SpriteSettings
{
    private static readonly string SettingsPath =
        System.IO.Path.Combine(Providers.CustomConfigProvider.ConfigRootDir, "sprite.json");

    private sealed class SpriteConfig
    {
        public bool Enabled { get; set; }
        public double X { get; set; } = double.NaN;
        public double Y { get; set; } = double.NaN;
    }

    private static SpriteConfig _config = Load();
    public static event Action? Changed;

    public static bool IsEnabled => _config.Enabled;

    public static void SetEnabled(bool enabled)
    {
        if (_config.Enabled == enabled) return;
        _config.Enabled = enabled;
        Save();
        Changed?.Invoke();
    }

    public static (double X, double Y)? SavedOrigin =>
        double.IsNaN(_config.X) || double.IsNaN(_config.Y) ? null : (_config.X, _config.Y);

    public static void SaveOrigin(double x, double y)
    {
        _config.X = x;
        _config.Y = y;
        Save();
    }

    private static SpriteConfig Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new SpriteConfig();
            return JsonSerializer.Deserialize<SpriteConfig>(File.ReadAllText(SettingsPath)) ?? new SpriteConfig();
        }
        catch
        {
            return new SpriteConfig();
        }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Providers.CustomConfigProvider.ConfigRootDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_config));
        }
        catch
        {
            // 忽略写入失败
        }
    }
}
