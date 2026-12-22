using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace TokenMonitor;

public partial class App : System.Windows.Application
{
    private Forms.NotifyIcon? _trayIcon;
    private FloatingHudWindow? _hudWindow;
    private SettingsWindow? _settingsWindow;
    private MonitorStore? _store;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _store = new MonitorStore();
        _hudWindow = new FloatingHudWindow(_store, OpenSettings);

        InitializeTrayIcon();
        _hudWindow.Show();
    }

    private void InitializeTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("显示 / 隐藏浮窗", null, (_, _) => ToggleHud());
        menu.Items.Add("立即刷新", null, async (_, _) =>
        {
            if (_store is not null)
            {
                await _store.RefreshAllAsync();
            }
        });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("设置...", null, (_, _) => OpenSettings());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出 TokenMonitor", null, (_, _) => ExitApplication());

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "TokenMonitor - AI 用量监控",
            Icon = SystemIcons.Application,
            Visible = true,
            ContextMenuStrip = menu
        };
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                ToggleHud();
            }
        };
    }

    private void ToggleHud()
    {
        if (_hudWindow is null) return;
        if (_hudWindow.IsVisible)
        {
            _hudWindow.Hide();
        }
        else
        {
            _hudWindow.Show();
            _hudWindow.Activate();
        }
    }

    private void OpenSettings()
    {
        if (_store is null) return;
        if (_settingsWindow is null || !_settingsWindow.IsLoaded)
        {
            _settingsWindow = new SettingsWindow(_store);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void ExitApplication()
    {
        _store?.Dispose();
        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _store?.Dispose();
        _trayIcon?.Dispose();
        base.OnExit(e);
    }
}
