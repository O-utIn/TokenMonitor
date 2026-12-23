using System.Drawing;
using System.Windows;
using TokenMonitor.Services;
using Forms = System.Windows.Forms;

namespace TokenMonitor;

public partial class App : System.Windows.Application
{
    private Forms.NotifyIcon? _trayIcon;
    private FloatingHudWindow? _hudWindow;
    private SpriteWindow? _spriteWindow;
    private SettingsWindow? _settingsWindow;
    private MonitorStore? _store;

    protected override void OnStartup(StartupEventArgs e)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogCrash("UnhandledException", args.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, args) =>
        {
            LogCrash("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
        };

        base.OnStartup(e);

        try
        {
            _store = new MonitorStore();
            _hudWindow = new FloatingHudWindow(_store, OpenSettings, HideHud)
            {
                Icon = IconHelper.CreateWindowIcon()
            };

            InitializeTrayIcon();
            SpriteSettings.Changed += () => Dispatcher.Invoke(SyncPanelAndSprite);
            SyncPanelAndSprite(initial: true);
        }
        catch (Exception ex)
        {
            LogCrash("OnStartup", ex);
            System.Windows.MessageBox.Show(
                $"TokenMonitor 启动失败：\n{ex.Message}\n\n详情已保存至 ~/.config/tokenmonitor/crash.log",
                "TokenMonitor",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static void LogCrash(string source, Exception? ex)
    {
        try
        {
            var dir = Providers.CustomConfigProvider.ConfigRootDir;
            System.IO.Directory.CreateDirectory(dir);
            var logPath = System.IO.Path.Combine(dir, "crash.log");
            System.IO.File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [{source}] {ex}\n\n");
        }
        catch
        {
            // Ignore logging errors
        }
    }

    private void InitializeTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip
        {
            ShowImageMargin = false,
            BackColor = Color.FromArgb(24, 26, 32),
            ForeColor = Color.FromArgb(243, 244, 246),
            Font = new Font("Microsoft YaHei UI", 9.5f),
            Renderer = new DarkMenuRenderer()
        };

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
            Icon = IconHelper.CreateTrayIcon(),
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

    private void ShowHud()
    {
        if (_hudWindow is null) return;
        _hudWindow.Show();
        _hudWindow.Activate();
        SyncPanelAndSprite();
    }

    private void HideHud()
    {
        _hudWindow?.Hide();
        SyncPanelAndSprite();
    }

    private void ToggleHud()
    {
        if (_hudWindow is null) return;
        if (_hudWindow.IsVisible) HideHud();
        else ShowHud();
    }

    /// <summary>精灵开启时，浮窗展开则精灵隐身，浮窗收起则精灵现身。</summary>
    private void SyncPanelAndSprite(bool initial = false)
    {
        if (SpriteSettings.IsEnabled)
        {
            if (_spriteWindow is null && _store is not null)
            {
                _spriteWindow = new SpriteWindow(_store, ShowHud)
                {
                    Icon = IconHelper.CreateWindowIcon()
                };
            }
            if (initial && _hudWindow is not null && _hudWindow.IsVisible)
            {
                _hudWindow.Hide();
            }
            if (_hudWindow?.IsVisible == true) _spriteWindow?.Hide();
            else _spriteWindow?.Show();
        }
        else
        {
            _spriteWindow?.Hide();
            _spriteWindow?.Close();
            _spriteWindow = null;
        }
    }

    private void OpenSettings()
    {
        if (_store is null) return;
        if (_settingsWindow is null || !_settingsWindow.IsLoaded)
        {
            _settingsWindow = new SettingsWindow(_store)
            {
                Icon = IconHelper.CreateWindowIcon()
            };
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

    private sealed class DarkMenuRenderer : Forms.ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkColorTable()) { }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Color.FromArgb(243, 244, 246);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            var g = e.Graphics;
            var y = e.Item.Height / 2;
            using var pen = new Pen(Color.FromArgb(45, 255, 255, 255));
            g.DrawLine(pen, 8, y, e.Item.Width - 8, y);
        }
    }

    private sealed class DarkColorTable : Forms.ProfessionalColorTable
    {
        public override Color MenuBorder => Color.FromArgb(55, 60, 72);
        public override Color MenuItemBorder => Color.Transparent;
        public override Color MenuItemSelected => Color.FromArgb(59, 130, 246);
        public override Color ToolStripDropDownBackground => Color.FromArgb(24, 26, 32);
    }
}
