using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TokenMonitor.Services;

/// <summary>
/// 内置工具的原生应用图标（打包在 Assets/icons 下）。
/// 自定义工具没有原生图标，继续使用原有的色点 / 图标。
/// </summary>
public static class ProviderIconResolver
{
    private static readonly Dictionary<string, string> FileNameByProvider = new(StringComparer.Ordinal)
    {
        ["antigravity"] = "antigravity",
        ["codex"] = "codex",
        ["workbuddy_cn"] = "workbuddy",
        ["workbuddy_ai"] = "workbuddy",
        ["deepseek_harness"] = "deepseek"
    };

    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.Ordinal);

    public static ImageSource? GetIcon(string providerId)
    {
        if (Cache.TryGetValue(providerId, out var cached)) return cached;
        if (!FileNameByProvider.TryGetValue(providerId, out var name))
        {
            Cache[providerId] = null;
            return null;
        }

        ImageSource? image = null;
        try
        {
            var uri = new Uri($"pack://application:,,,/Assets/icons/{name}.png", UriKind.Absolute);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = uri;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            image = bitmap;
        }
        catch
        {
            image = null;
        }

        Cache[providerId] = image;
        return image;
    }
}
