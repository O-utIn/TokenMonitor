using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TokenMonitor.Services;

/// <summary>给标准窗口标题栏启用 Windows 深色模式（Win10 1809+ / Win11）。</summary>
public static class DarkTitleBar
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void Apply(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var enabled = 1;
            // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Win10 2004+ / Win11)，19 为旧版兼容值
            if (DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
            }
        }
        catch
        {
            // Non-critical: keep default title bar if DWM is unavailable
        }
    }
}
