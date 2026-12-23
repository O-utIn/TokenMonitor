using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TokenMonitor.Models;
using TokenMonitor.Providers;
using TokenMonitor.Services;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace TokenMonitor;

public partial class FloatingHudWindow : Window
{
    private readonly MonitorStore _store;
    private readonly Action _openSettings;
    private readonly Action _onHide;

    private static string SizeSettingsPath => System.IO.Path.Combine(CustomConfigProvider.ConfigRootDir, "hud_size.json");

    private sealed class HudSizeSettings
    {
        public double Width { get; set; }
        public double Height { get; set; }
    }

    public FloatingHudWindow(MonitorStore store, Action openSettings, Action onHide)
    {
        InitializeComponent();
        _store = store;
        _openSettings = openSettings;
        _onHide = onHide;

        ApplySavedSize();
        HudThemeService.ApplyTo(Resources);
        HudThemeService.Changed += HudThemeService_Changed;
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
        Closed += (_, _) =>
        {
            HudThemeService.Changed -= HudThemeService_Changed;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        };

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 16;
        Top = workArea.Top + 16;

        _store.SnapshotsUpdated += () => Dispatcher.Invoke(RenderSnapshots);
        RenderSnapshots();
    }

    private void HudThemeService_Changed() => Dispatcher.Invoke(ApplyTheme);

    private void SystemEvents_UserPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        // 跟随背景模式下，系统明暗主题变化时同步刷新
        if (HudThemeService.Current == HudTheme.System &&
            e.Category is Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.VisualStyle)
        {
            Dispatcher.Invoke(ApplyTheme);
        }
    }

    private void ApplyTheme()
    {
        HudThemeService.ApplyTo(Resources);
        RenderSnapshots();
    }

    private Brush BrushFromResource(string key) =>
        FindResource(key) as Brush ?? System.Windows.Media.Brushes.Transparent;

    private void ApplySavedSize()
    {
        try
        {
            if (!File.Exists(SizeSettingsPath)) return;
            var saved = JsonSerializer.Deserialize<HudSizeSettings>(File.ReadAllText(SizeSettingsPath));
            if (saved is null) return;

            var workArea = SystemParameters.WorkArea;
            var maxW = Math.Min(MaxWidth, Math.Max(MinWidth, workArea.Width));
            var maxH = Math.Min(MaxHeight, Math.Max(MinHeight, workArea.Height));
            if (saved.Width > 0) Width = Math.Clamp(saved.Width, MinWidth, maxW);
            if (saved.Height > 0) Height = Math.Clamp(saved.Height, MinHeight, maxH);
        }
        catch
        {
            // Ignore corrupt size settings
        }
    }

    private void SaveSize()
    {
        try
        {
            Directory.CreateDirectory(CustomConfigProvider.ConfigRootDir);
            var settings = new HudSizeSettings { Width = Width, Height = Height };
            File.WriteAllText(SizeSettingsPath, JsonSerializer.Serialize(settings));
        }
        catch
        {
            // Ignore write errors
        }
    }

    private void ResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        var workArea = SystemParameters.WorkArea;
        var maxW = Math.Min(MaxWidth, Math.Max(MinWidth, workArea.Width));
        var maxH = Math.Min(MaxHeight, Math.Max(MinHeight, workArea.Height));

        var newWidth = Math.Clamp(Width + e.HorizontalChange, MinWidth, maxW);
        var newHeight = Math.Clamp(Height + e.VerticalChange, MinHeight, maxH);

        // 向右下扩展时若超出屏幕右边缘，向左收回，保证手柄始终可见
        if (Left + newWidth > workArea.Right)
        {
            Left = Math.Max(workArea.Left, workArea.Right - newWidth);
        }

        Width = newWidth;
        Height = newHeight;
    }

    private void ResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e) => SaveSize();

    private void HeaderBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await _store.RefreshAllAsync();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => _openSettings();

    private void HideButton_Click(object sender, RoutedEventArgs e) => _onHide();

    private void RenderSnapshots()
    {
        var runningCount = _store.Snapshots.Count(s => s.TaskState == ToolTaskState.Running);
        var activeCount = _store.Snapshots.Count(s => s.TaskState != ToolTaskState.NotStarted);

        if (runningCount > 0)
        {
            StatusPill.Background = BrushFromResource("HudStatusPillBg");
            StatusPillText.Foreground = BrushFromResource("HudStatusPillText");
            StatusPillText.Text = $"{runningCount} 运行中";
        }
        else
        {
            StatusPill.Background = System.Windows.Media.Brushes.Transparent;
            StatusPillText.Foreground = BrushFromResource("HudTextSecondaryBrush");
            StatusPillText.Text = $"{activeCount}/{_store.Snapshots.Count} 在线";
        }

        LastUpdatedText.Text = _store.IsRefreshing
            ? "正在刷新..."
            : $"更新于 {_store.LastRefreshDate:HH:mm}";

        CardsContainer.Children.Clear();

        if (_store.Snapshots.Count == 0)
        {
            CardsContainer.Children.Add(new TextBlock
            {
                Text = "暂无启用的监控工具，请在设置中开启。",
                Foreground = BrushFromResource("HudTextSecondaryBrush"),
                FontSize = 11.5,
                Margin = new Thickness(4, 8, 4, 8)
            });
            return;
        }

        foreach (var snap in _store.Snapshots)
        {
            CardsContainer.Children.Add(BuildToolCard(snap));
        }
    }

    private UIElement BuildToolCard(ToolSnapshot snap)
    {
        var accentBrush = BrushFromHex(snap.AccentHex);
        var accentBgBrush = BrushFromHexWithAlpha(snap.AccentHex, 0x28);
        var stateBrush = BrushFromHex(snap.TaskState.GetColorHex());
        var stateBgBrush = BrushFromHexWithAlpha(snap.TaskState.GetColorHex(), 0x20);

        var card = new Border
        {
            Background = BrushFromResource("HudCardBrush"),
            BorderBrush = BrushFromResource("HudCardBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var root = new StackPanel();

        // Top row: 26x26 Icon + Name/Model/Summary + State Capsule Badge
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nativeIcon = ProviderIconResolver.GetIcon(snap.Id);
        UIElement iconChild;
        if (nativeIcon is null)
        {
            iconChild = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = accentBrush,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
        }
        else
        {
            iconChild = new System.Windows.Controls.Image
            {
                Source = nativeIcon,
                Width = 26,
                Height = 26,
                Stretch = System.Windows.Media.Stretch.Uniform
            };
        }

        var iconBox = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(7),
            Background = nativeIcon is null ? accentBgBrush : System.Windows.Media.Brushes.Transparent,
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = iconChild
        };
        topGrid.Children.Add(iconBox);

        var middleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        titleRow.Children.Add(new TextBlock
        {
            Text = snap.Name,
            Foreground = BrushFromResource("HudTextPrimaryBrush"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        });
        if (!string.IsNullOrWhiteSpace(snap.Quota?.ModelName))
        {
            titleRow.Children.Add(new TextBlock
            {
                Text = snap.Quota.ModelName,
                Foreground = BrushFromResource("HudTextSecondaryBrush"),
                FontSize = 9.5,
                Margin = new Thickness(5, 2, 0, 0)
            });
        }
        middleStack.Children.Add(titleRow);

        if (!string.IsNullOrWhiteSpace(snap.TaskSummary))
        {
            middleStack.Children.Add(new TextBlock
            {
                Text = snap.TaskSummary,
                Foreground = BrushFromResource("HudTextSecondaryBrush"),
                FontSize = 10,
                Margin = new Thickness(0, 1, 0, 0)
            });
        }
        Grid.SetColumn(middleStack, 1);
        topGrid.Children.Add(middleStack);

        var stateBadge = new Border
        {
            Background = stateBgBrush,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(6, 3, 6, 3),
            VerticalAlignment = VerticalAlignment.Center
        };
        var badgeContent = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        badgeContent.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = stateBrush,
            Margin = new Thickness(0, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        badgeContent.Children.Add(new TextBlock
        {
            Text = snap.TaskState.GetLabel(),
            Foreground = stateBrush,
            FontSize = 10,
            FontWeight = FontWeights.Medium
        });
        stateBadge.Child = badgeContent;
        Grid.SetColumn(stateBadge, 2);
        topGrid.Children.Add(stateBadge);

        root.Children.Add(topGrid);

        // Quota section
        if (snap.Quota is { } quota)
        {
            if (quota.SubQuotas is { Count: > 0 } subs)
            {
                foreach (var sub in subs)
                {
                    var ratio = Math.Clamp(sub.RemainingPercent / 100.0, 0, 1);
                    var isLow = sub.RemainingPercent < 20;
                    root.Children.Add(BuildQuotaRow(
                        sub.Label,
                        sub.ResetDescription,
                        $"{(int)sub.RemainingPercent}%",
                        ratio,
                        isLow ? BrushFromHex("#EF4444") : accentBrush,
                        isLow));
                }
            }
            else
            {
                var ratio = quota.ShowsProgress ? quota.RemainingRatio : null;
                var isLow = ratio is < 0.2;
                var pctText = ratio is { } r ? $"{(int)(r * 100)}%" : null;
                root.Children.Add(BuildQuotaRow(
                    quota.PrimaryDisplayText,
                    quota.ResetDescription,
                    pctText,
                    ratio,
                    isLow ? BrushFromHex("#EF4444") : accentBrush,
                    isLow));
            }
        }

        card.Child = root;
        return card;
    }

    private UIElement BuildQuotaRow(
        string leftLabel,
        string? resetDescription,
        string? rightPercent,
        double? ratio,
        System.Windows.Media.Brush barBrush,
        bool isLow)
    {
        var container = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftPanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        leftPanel.Children.Add(new TextBlock
        {
            Text = leftLabel,
            Foreground = BrushFromResource("HudTextPrimaryBrush"),
            FontSize = 10.5,
            FontWeight = FontWeights.Medium
        });
        if (!string.IsNullOrWhiteSpace(resetDescription))
        {
            leftPanel.Children.Add(new TextBlock
            {
                Text = $"· {resetDescription}",
                Foreground = BrushFromResource("HudTextSecondaryBrush"),
                FontSize = 9.5,
                Margin = new Thickness(4, 1, 0, 0)
            });
        }
        row.Children.Add(leftPanel);

        if (!string.IsNullOrWhiteSpace(rightPercent))
        {
            var pct = new TextBlock
            {
                Text = rightPercent,
                Foreground = isLow ? BrushFromHex("#EF4444") : BrushFromResource("HudTextSecondaryBrush"),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            };
            Grid.SetColumn(pct, 1);
            row.Children.Add(pct);
        }

        container.Children.Add(row);

        if (ratio is { } r)
        {
            container.Children.Add(new System.Windows.Controls.ProgressBar
            {
                Minimum = 0,
                Maximum = 1,
                Value = r,
                Height = 5,
                Margin = new Thickness(0, 3, 0, 0),
                Foreground = barBrush,
                Background = BrushFromResource("HudProgressTrackBrush"),
                BorderThickness = new Thickness(0)
            });
        }

        return container;
    }

    private static SolidColorBrush BrushFromHex(string hex)
    {
        try
        {
            var color = (MediaColor)MediaColorConverter.ConvertFromString(hex);
            return new SolidColorBrush(color);
        }
        catch
        {
            return new SolidColorBrush(Colors.DodgerBlue);
        }
    }

    private static SolidColorBrush BrushFromHexWithAlpha(string hex, byte alpha)
    {
        try
        {
            var color = (MediaColor)MediaColorConverter.ConvertFromString(hex);
            return new SolidColorBrush(MediaColor.FromArgb(alpha, color.R, color.G, color.B));
        }
        catch
        {
            return new SolidColorBrush(MediaColor.FromArgb(alpha, 59, 130, 246));
        }
    }
}
