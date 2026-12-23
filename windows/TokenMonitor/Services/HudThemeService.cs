using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;

namespace TokenMonitor.Services;

public enum HudTheme
{
    Light,
    Dark,
    System
}

/// <summary>
/// 浮窗主题服务：管理「明亮 / 暗色 / 跟随背景」偏好并应用动态画刷资源。
/// 与 macOS 端保持一致，默认跟随系统外观。
/// </summary>
public static class HudThemeService
{
    private static readonly string SettingsPath =
        System.IO.Path.Combine(Providers.CustomConfigProvider.ConfigRootDir, "hud_theme.json");

    private sealed class ThemeSettings
    {
        public string Theme { get; set; } = "system";
    }

    public static HudTheme Current { get; private set; } = Load();
    public static event Action? Changed;

    public static HudTheme Load()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return HudTheme.System;
            var saved = JsonSerializer.Deserialize<ThemeSettings>(File.ReadAllText(SettingsPath));
            return Parse(saved?.Theme);
        }
        catch
        {
            return HudTheme.System;
        }
    }

    public static void Set(HudTheme theme)
    {
        if (Current == theme) return;
        Current = theme;
        try
        {
            Directory.CreateDirectory(Providers.CustomConfigProvider.ConfigRootDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new ThemeSettings { Theme = theme.ToString().ToLowerInvariant() }));
        }
        catch
        {
            // 忽略写入失败
        }
        Changed?.Invoke();
    }

    private static HudTheme Parse(string? text) => text?.ToLowerInvariant() switch
    {
        "light" => HudTheme.Light,
        "dark" => HudTheme.Dark,
        _ => HudTheme.System
    };

    /// <summary>解析当前实际使用的明暗模式（跟随背景时读取 Windows 系统设置）。</summary>
    public static bool IsDarkEffective(HudTheme theme) => theme switch
    {
        HudTheme.Light => false,
        HudTheme.Dark => true,
        _ => IsSystemDark()
    };

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int i) return i == 0;
        }
        catch
        {
            // 读取失败时默认暗色
        }
        return true;
    }

    /// <summary>把当前主题对应的画刷应用到窗口资源字典中（XAML 使用 DynamicResource）。</summary>
    public static void ApplyTo(ResourceDictionary dict)
    {
        var dark = IsDarkEffective(Current);
        SetBrush(dict, "HudBackgroundBrush", dark ? "#E616181D" : "#F2F4F8");
        SetBrush(dict, "HudCardBrush", dark ? "#0DFFFFFF" : "#0A000000");
        SetBrush(dict, "HudCardBorderBrush", dark ? "#18FFFFFF" : "#14000000");
        SetBrush(dict, "HudBorderBrush", dark ? "#24FFFFFF" : "#22000000");
        SetBrush(dict, "HudDividerBrush", dark ? "#22FFFFFF" : "#18000000");
        SetBrush(dict, "HudTextPrimaryBrush", dark ? "#F3F4F6" : "#1F2937");
        SetBrush(dict, "HudTextSecondaryBrush", dark ? "#9CA3AF" : "#6B7280");
        SetBrush(dict, "HudProgressTrackBrush", dark ? "#1AFFFFFF" : "#12000000");
        SetBrush(dict, "HudResizeGripBrush", dark ? "#99FFFFFF" : "#66000000");
        SetBrush(dict, "HudStatusPillBg", dark ? "#333B82F6" : "#1A3B82F6");
        SetBrush(dict, "HudStatusPillText", dark ? "#60A5FA" : "#2563EB");
        SetBrush(dict, "HudIconButtonHoverBrush", dark ? "#1FFFFFFF" : "#14000000");
    }

    private static void SetBrush(ResourceDictionary dict, string key, string hex)
    {
        var color = (System.Windows.Media.Color)ColorConverter.ConvertFromString(hex);
        if (dict[key] is SolidColorBrush existing)
        {
            existing.Color = color;
        }
        else
        {
            dict[key] = new SolidColorBrush(color);
        }
    }
}
