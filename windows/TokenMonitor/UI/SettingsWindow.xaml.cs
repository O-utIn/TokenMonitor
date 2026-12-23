using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using System.Windows.Shapes;
using TokenMonitor.Models;
using TokenMonitor.Providers;
using TokenMonitor.Services;

namespace TokenMonitor;

public partial class SettingsWindow : Window
{
    private const string ProviderDragFormat = "TokenMonitor.ProviderId";

    private readonly MonitorStore _store;
    private readonly Dictionary<string, TextBlock> _statusTexts = new();
    private Point _dragStart;
    private string? _dragProviderId;

    private static readonly SolidColorBrush DropHighlightBrush = new(Color.FromArgb(0x26, 0x3B, 0x82, 0xF6));

    public SettingsWindow(MonitorStore store)
    {
        InitializeComponent();
        _store = store;
        _store.SnapshotsUpdated += Store_SnapshotsUpdated;
        InitThemeSelection();
        StartupToggle.IsChecked = StartupService.IsEnabled();
        SpriteToggle.IsChecked = SpriteSettings.IsEnabled;
        RenderProviderOrderList();
    }

    private bool _loadingTheme;

    private void InitThemeSelection()
    {
        _loadingTheme = true;
        var radio = HudThemeService.Current switch
        {
            HudTheme.Light => ThemeLight,
            HudTheme.Dark => ThemeDark,
            _ => ThemeSystem
        };
        radio.IsChecked = true;
        _loadingTheme = false;
    }

    private void SpriteToggle_Click(object sender, RoutedEventArgs e)
    {
        SpriteSettings.SetEnabled(SpriteToggle.IsChecked == true);
    }

    private void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        var enabled = StartupToggle.IsChecked == true;
        if (!StartupService.SetEnabled(enabled))
        {
            StartupToggle.IsChecked = !enabled;
            MessageBox.Show("设置开机自启失败，请检查注册表权限。", "TokenMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ThemeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_loadingTheme) return;
        var theme = sender == ThemeLight ? HudTheme.Light
            : sender == ThemeDark ? HudTheme.Dark
            : HudTheme.System;
        HudThemeService.Set(theme);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkTitleBar.Apply(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _store.SnapshotsUpdated -= Store_SnapshotsUpdated;
        base.OnClosed(e);
    }

    private void Store_SnapshotsUpdated()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(UpdateStatuses);
            return;
        }
        UpdateStatuses();
    }

    private void UpdateStatuses()
    {
        foreach (var (id, block) in _statusTexts)
        {
            if (!_store.IsProviderEnabled(id))
            {
                block.Text = "已禁用";
                block.Foreground = BrushFromHex("#8B93A1");
                continue;
            }

            var snap = _store.Snapshots.FirstOrDefault(s => s.Id == id);
            if (snap is null)
            {
                block.Text = "正在检测...";
                block.Foreground = BrushFromHex("#8B93A1");
            }
            else
            {
                block.Text = snap.TaskState.GetLabel();
                block.Foreground = BrushFromHex(snap.TaskState.GetColorHex());
            }
        }
    }

    private void RenderProviderOrderList()
    {
        OrderListPanel.Children.Clear();
        _statusTexts.Clear();

        var rows = _store.ProviderRows;
        for (var i = 0; i < rows.Count; i++)
        {
            OrderListPanel.Children.Add(BuildProviderRow(rows[i], i, rows.Count));
        }
        UpdateStatuses();
    }

    private UIElement BuildProviderRow(ProviderRowInfo info, int index, int count)
    {
        var enabled = _store.IsProviderEnabled(info.Id);
        var customConfig = _store.CustomConfigs.FirstOrDefault(c => c.Id == info.Id);
        var accent = BrushFromHex(info.AccentHex);

        var row = new Border
        {
            Style = (Style)FindResource("ProviderRow"),
            Tag = info.Id,
            AllowDrop = true
        };
        row.DragOver += Row_DragOver;
        row.DragLeave += Row_DragLeave;
        row.Drop += Row_Drop;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // 拖动把手
        var handle = new TextBlock
        {
            Text = "≡",
            FontSize = 15,
            Foreground = BrushFromHex("#6B7280"),
            Cursor = Cursors.SizeAll,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
            ToolTip = "拖动调整顺序",
            Tag = info.Id
        };
        handle.PreviewMouseLeftButtonDown += DragHandle_PreviewMouseLeftButtonDown;
        handle.PreviewMouseMove += DragHandle_PreviewMouseMove;
        handle.PreviewMouseLeftButtonUp += DragHandle_PreviewMouseLeftButtonUp;
        grid.Children.Add(handle);

        // 图标
        var icon = BuildIcon(info, accent);
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);

        // 名称 / 状态
        var infoStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 8, 0)
        };

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = info.DisplayName,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = BrushFromHex("#F3F4F6"),
            VerticalAlignment = VerticalAlignment.Center
        });
        titleRow.Children.Add(new Border
        {
            Background = BrushFromHex("#1FFFFFFF"),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = info.IsBuiltIn ? "内置" : "自定义",
                FontSize = 10,
                Foreground = BrushFromHex("#9CA3AF")
            }
        });
        if (customConfig is not null)
        {
            titleRow.Children.Add(new TextBlock
            {
                Text = customConfig.Id,
                FontFamily = new FontFamily("Consolas, Cascadia Mono, Courier New"),
                FontSize = 10,
                Foreground = BrushFromHex("#9CA3AF"),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
        }
        infoStack.Children.Add(titleRow);

        var status = new TextBlock { FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
        _statusTexts[info.Id] = status;
        infoStack.Children.Add(status);

        if (customConfig is not null)
        {
            infoStack.Children.Add(new TextBlock
            {
                Text = "关键词: " + string.Join(", ", customConfig.ProcessKeywords),
                FontSize = 11,
                Foreground = BrushFromHex("#8B93A1"),
                Margin = new Thickness(0, 1, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }
        Grid.SetColumn(infoStack, 2);
        grid.Children.Add(infoStack);

        // 操作区
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (info.Id == "deepseek_harness")
        {
            var keyBtn = new Button
            {
                Content = "配置 Key",
                Style = (Style)FindResource("GhostButton"),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 4, 0),
                ToolTip = "配置 DeepSeek API Key"
            };
            keyBtn.Click += (_, _) => OpenDeepSeekKeyDialog();
            actions.Children.Add(keyBtn);
        }

        if (customConfig is not null)
        {
            var cfg = customConfig;
            var editBtn = new Button
            {
                Content = "编辑",
                Style = (Style)FindResource("GhostButton"),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 2, 0)
            };
            editBtn.Click += (_, _) => OpenCustomProviderDialog(cfg);
            actions.Children.Add(editBtn);

            var deleteBtn = new Button
            {
                Content = "\uE74D",
                Style = (Style)FindResource("IconButton"),
                Foreground = BrushFromHex("#F87171"),
                ToolTip = "删除"
            };
            deleteBtn.Click += (_, _) => DeleteCustomProvider(cfg);
            actions.Children.Add(deleteBtn);
        }

        var upBtn = new Button
        {
            Content = "\uE70E",
            Style = (Style)FindResource("IconButton"),
            ToolTip = "上移",
            IsEnabled = index > 0
        };
        upBtn.Click += (_, _) =>
        {
            _store.MoveProvider(info.Id, -1);
            RenderProviderOrderList();
        };
        actions.Children.Add(upBtn);

        var downBtn = new Button
        {
            Content = "\uE70D",
            Style = (Style)FindResource("IconButton"),
            ToolTip = "下移",
            IsEnabled = index < count - 1
        };
        downBtn.Click += (_, _) =>
        {
            _store.MoveProvider(info.Id, 1);
            RenderProviderOrderList();
        };
        actions.Children.Add(downBtn);

        var toggle = new ToggleButton
        {
            Style = (Style)FindResource("ToggleSwitch"),
            IsChecked = enabled,
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = enabled ? "点击隐藏该工具" : "点击在浮窗中显示该工具"
        };
        toggle.Checked += (_, _) =>
        {
            _store.SetProviderEnabled(info.Id, true);
            RenderProviderOrderList();
        };
        toggle.Unchecked += (_, _) =>
        {
            _store.SetProviderEnabled(info.Id, false);
            RenderProviderOrderList();
        };
        actions.Children.Add(toggle);

        Grid.SetColumn(actions, 3);
        grid.Children.Add(actions);

        row.Child = grid;
        return row;
    }

    private static UIElement BuildIcon(ProviderRowInfo info, Brush accent)
    {
        var native = ProviderIconResolver.GetIcon(info.Id);
        if (native is not null)
        {
            return new Image
            {
                Source = native,
                Width = 28,
                Height = 28,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        return new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = BrushWithAlpha(accent, 0x28),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = accent,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    // ---- 拖动排序 ----

    private void DragHandle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is not string id) return;
        _dragProviderId = id;
        _dragStart = e.GetPosition(this);
        element.CaptureMouse();
    }

    private void DragHandle_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _dragProviderId is null) return;
        if (sender is not FrameworkElement element) return;

        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var id = _dragProviderId;
        _dragProviderId = null;
        if (element.IsMouseCaptured) element.ReleaseMouseCapture();
        try
        {
            DragDrop.DoDragDrop(element, new DataObject(ProviderDragFormat, id), DragDropEffects.Move);
        }
        catch (COMException)
        {
            // Drag operation cancelled
        }
    }

    private void DragHandle_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragProviderId = null;
        if (sender is UIElement element && element.IsMouseCaptured)
        {
            element.ReleaseMouseCapture();
        }
    }

    private void Row_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ProviderDragFormat))
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;

        if (sender is Border row && row.Tag is string targetId &&
            e.Data.GetData(ProviderDragFormat) is string draggedId && draggedId != targetId)
        {
            row.Background = DropHighlightBrush;
        }
    }

    private void Row_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is Border row) row.ClearValue(Border.BackgroundProperty);
    }

    private void Row_Drop(object sender, DragEventArgs e)
    {
        if (sender is not Border row || row.Tag is not string targetId) return;
        row.ClearValue(Border.BackgroundProperty);
        if (e.Data.GetData(ProviderDragFormat) is not string draggedId) return;
        e.Handled = true;
        if (draggedId == targetId) return;

        var ids = _store.ProviderRows.Select(r => r.Id).ToList();
        if (!ids.Contains(draggedId) || !ids.Contains(targetId)) return;

        ids.Remove(draggedId);
        var targetIndex = ids.IndexOf(targetId);
        var dropBelow = e.GetPosition(row).Y > row.ActualHeight / 2;
        ids.Insert(dropBelow ? targetIndex + 1 : targetIndex, draggedId);

        _store.SetProviderOrder(ids);
        RenderProviderOrderList();
    }

    // ---- 按钮操作 ----

    private void OpenConfigDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(CustomConfigProvider.ConfigRootDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", CustomConfigProvider.ConfigRootDir)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore explorer launch errors
        }
    }

    private void AddCustomTool_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new CustomProviderDialog(null) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } config)
        {
            SaveCustomProvider(config);
        }
    }

    private void OpenCustomProviderDialog(CustomProviderConfig existing)
    {
        var dialog = new CustomProviderDialog(existing) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } config)
        {
            SaveCustomProvider(config);
        }
    }

    private void SaveCustomProvider(CustomProviderConfig config)
    {
        try
        {
            _store.SaveCustomProvider(config);
            RenderProviderOrderList();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "保存自定义工具失败：" + ex.Message, "TokenMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void DeleteCustomProvider(CustomProviderConfig cfg)
    {
        var result = MessageBox.Show(
            this,
            $"确定要删除「{cfg.DisplayName}」吗？对应的配置文件将被移除。",
            "确认删除",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (result != MessageBoxResult.Yes) return;

        _store.DeleteCustomProvider(cfg.Id);
        RenderProviderOrderList();
    }

    private void OpenDeepSeekKeyDialog()
    {
        var dialog = new DeepSeekKeyDialog(DeepSeekHarnessProvider.LoadDeepSeekApiKey()) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            DeepSeekHarnessProvider.SaveDeepSeekApiKey(dialog.ApiKey);
            _ = _store.RefreshAllAsync();
        }
    }

    private async void DiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        DiagnosticsButton.IsEnabled = false;
        DiagnosticsButton.Content = "正在收集诊断信息...";
        try
        {
            var report = await Diagnostics.BuildReportAsync(_store);
            var path = Diagnostics.Save(report);
            try
            {
                System.Windows.Clipboard.SetText(report);
            }
            catch
            {
                // Clipboard may be busy; the file is still saved
            }

            MessageBox.Show(
                this,
                $"诊断报告已生成并复制到剪贴板：\n{path}\n\n请把剪贴板内容或该文件发送给开发者。",
                "TokenMonitor",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                "生成诊断报告失败：" + ex.Message,
                "TokenMonitor",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            DiagnosticsButton.IsEnabled = true;
            DiagnosticsButton.Content = "生成诊断报告并复制";
        }
    }

    // ---- 颜色工具 ----

    private static SolidColorBrush BrushFromHex(string hex)
    {
        try
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            return new SolidColorBrush(color);
        }
        catch
        {
            return new SolidColorBrush(Colors.Gray);
        }
    }

    private static SolidColorBrush BrushWithAlpha(Brush brush, byte alpha)
    {
        if (brush is SolidColorBrush scb)
        {
            var c = scb.Color;
            return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
        }
        return new SolidColorBrush(Color.FromArgb(alpha, 128, 128, 128));
    }
}
