using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TokenMonitor.Models;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;

namespace TokenMonitor;

public partial class FloatingHudWindow : Window
{
    private readonly MonitorStore _store;
    private readonly Action _openSettings;
    private bool _isCollapsed;

    public FloatingHudWindow(MonitorStore store, Action openSettings)
    {
        InitializeComponent();
        _store = store;
        _openSettings = openSettings;

        // Position near top-right of primary work area
        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 16;
        Top = workArea.Top + 16;

        _store.SnapshotsUpdated += () => Dispatcher.Invoke(RenderSnapshots);
        RenderSnapshots();
    }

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

    private void CollapseButton_Click(object sender, RoutedEventArgs e)
    {
        _isCollapsed = !_isCollapsed;
        CardsContainer.Visibility = _isCollapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapseButton.Content = _isCollapsed ? "▸" : "▾";
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => _openSettings();

    private void HideButton_Click(object sender, RoutedEventArgs e) => Hide();

    private void RenderSnapshots()
    {
        LastUpdatedText.Text = _store.IsRefreshing
            ? "刷新中..."
            : _store.LastRefreshDate.ToString("HH:mm:ss");

        CardsContainer.Children.Clear();

        if (_store.Snapshots.Count == 0)
        {
            CardsContainer.Children.Add(new TextBlock
            {
                Text = "暂无启用的监控工具，请在设置中开启。",
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                FontSize = 12,
                Margin = new Thickness(4, 6, 4, 6)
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
        var stateBrush = BrushFromHex(snap.TaskState.GetColorHex());

        var card = new Border
        {
            Background = (System.Windows.Media.Brush)FindResource("HudCardBrush"),
            BorderBrush = (System.Windows.Media.Brush)FindResource("HudBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var root = new StackPanel();

        // Top row: Name + State badge
        var topGrid = new Grid();
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titlePanel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        titlePanel.Children.Add(new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = accentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 7, 0)
        });
        titlePanel.Children.Add(new TextBlock
        {
            Text = snap.Name,
            Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold
        });
        topGrid.Children.Add(titlePanel);

        var stateBadge = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        stateBadge.Children.Add(new Ellipse
        {
            Width = 6,
            Height = 6,
            Fill = stateBrush,
            Margin = new Thickness(0, 0, 5, 0)
        });
        stateBadge.Children.Add(new TextBlock
        {
            Text = snap.TaskState.GetLabel(),
            Foreground = stateBrush,
            FontSize = 11
        });
        Grid.SetColumn(stateBadge, 1);
        topGrid.Children.Add(stateBadge);
        root.Children.Add(topGrid);

        // Task summary
        if (!string.IsNullOrWhiteSpace(snap.TaskSummary))
        {
            root.Children.Add(new TextBlock
            {
                Text = snap.TaskSummary,
                Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                FontSize = 11,
                Margin = new Thickness(0, 3, 0, 0)
            });
        }

        // Quota section
        if (snap.Quota is { } quota)
        {
            var quotaRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            quotaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            quotaRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            quotaRow.Children.Add(new TextBlock
            {
                Text = quota.PrimaryDisplayText,
                Foreground = (System.Windows.Media.Brush)FindResource("TextPrimaryBrush"),
                FontSize = 11.5,
                FontWeight = FontWeights.Medium
            });

            if (!string.IsNullOrWhiteSpace(quota.ResetDescription))
            {
                var resetText = new TextBlock
                {
                    Text = quota.ResetDescription,
                    Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                    FontSize = 10.5
                };
                Grid.SetColumn(resetText, 1);
                quotaRow.Children.Add(resetText);
            }

            root.Children.Add(quotaRow);

            if (quota.RemainingRatio is { } ratio)
            {
                root.Children.Add(new System.Windows.Controls.ProgressBar
                {
                    Minimum = 0,
                    Maximum = 1,
                    Value = ratio,
                    Height = 4,
                    Margin = new Thickness(0, 5, 0, 0),
                    Foreground = accentBrush,
                    Background = BrushFromHex("#26FFFFFF"),
                    BorderThickness = new Thickness(0)
                });
            }

            if (quota.SubQuotas is { Count: > 0 } subs)
            {
                foreach (var sub in subs)
                {
                    var subRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                    subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    subRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    subRow.Children.Add(new TextBlock
                    {
                        Text = $"{sub.Label}: {sub.RemainingPercent:F0}%",
                        Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                        FontSize = 10.5
                    });

                    if (!string.IsNullOrWhiteSpace(sub.ResetDescription))
                    {
                        var subReset = new TextBlock
                        {
                            Text = sub.ResetDescription,
                            Foreground = (System.Windows.Media.Brush)FindResource("TextSecondaryBrush"),
                            FontSize = 10.5
                        };
                        Grid.SetColumn(subReset, 1);
                        subRow.Children.Add(subReset);
                    }

                    root.Children.Add(subRow);
                }
            }
        }

        card.Child = root;
        return card;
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
}
