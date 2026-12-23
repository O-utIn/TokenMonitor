using System.Windows;
using System.Windows.Controls;
using TokenMonitor.Providers;
using TokenMonitor.Services;

namespace TokenMonitor;

public partial class SettingsWindow : Window
{
    private readonly MonitorStore _store;

    public SettingsWindow(MonitorStore store)
    {
        InitializeComponent();
        _store = store;

        DeepSeekKeyBox.Password = DeepSeekHarnessProvider.LoadDeepSeekApiKey();
        RenderProviderOrderList();
        RenderCustomList();
    }

    private void RenderProviderOrderList()
    {
        OrderListPanel.Children.Clear();
        var rows = _store.ProviderRows;
        for (var i = 0; i < rows.Count; i++)
        {
            var info = rows[i];
            var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cb = new System.Windows.Controls.CheckBox
            {
                Content = info.IsBuiltIn ? info.DisplayName : $"{info.DisplayName} ({info.Id})",
                IsChecked = _store.IsProviderEnabled(info.Id),
                Foreground = System.Windows.Media.Brushes.WhiteSmoke,
                VerticalAlignment = VerticalAlignment.Center
            };
            cb.Checked += (_, _) => _store.SetProviderEnabled(info.Id, true);
            cb.Unchecked += (_, _) => _store.SetProviderEnabled(info.Id, false);
            row.Children.Add(cb);

            var upBtn = new System.Windows.Controls.Button
            {
                Content = "↑",
                ToolTip = "上移",
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(6, 0, 0, 0),
                IsEnabled = i > 0,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            upBtn.Click += (_, _) =>
            {
                _store.MoveProvider(info.Id, -1);
                RenderProviderOrderList();
            };
            Grid.SetColumn(upBtn, 1);
            row.Children.Add(upBtn);

            var downBtn = new System.Windows.Controls.Button
            {
                Content = "↓",
                ToolTip = "下移",
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(6, 0, 0, 0),
                IsEnabled = i < rows.Count - 1,
                Cursor = System.Windows.Input.Cursors.Hand
            };
            downBtn.Click += (_, _) =>
            {
                _store.MoveProvider(info.Id, 1);
                RenderProviderOrderList();
            };
            Grid.SetColumn(downBtn, 2);
            row.Children.Add(downBtn);

            OrderListPanel.Children.Add(row);
        }
    }

    private void RenderCustomList()
    {
        CustomListPanel.Children.Clear();
        if (_store.CustomConfigs.Count == 0)
        {
            CustomListPanel.Children.Add(new TextBlock
            {
                Text = "暂无自定义工具",
                Foreground = System.Windows.Media.Brushes.Gray,
                FontSize = 12
            });
            return;
        }

        foreach (var cfg in _store.CustomConfigs)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameText = new TextBlock
            {
                Text = $"{cfg.DisplayName} ({cfg.Id})",
                Foreground = System.Windows.Media.Brushes.WhiteSmoke,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.Children.Add(nameText);

            var delBtn = new System.Windows.Controls.Button
            {
                Content = "删除",
                Padding = new Thickness(10, 3, 10, 3)
            };
            delBtn.Click += (_, _) =>
            {
                _store.DeleteCustomProvider(cfg.Id);
                RenderProviderOrderList();
                RenderCustomList();
            };
            Grid.SetColumn(delBtn, 1);
            row.Children.Add(delBtn);

            CustomListPanel.Children.Add(row);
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

            System.Windows.MessageBox.Show(
                $"诊断报告已生成并复制到剪贴板：\n{path}\n\n请把剪贴板内容或该文件发送给开发者。",
                "TokenMonitor",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show(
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

    private void SaveDeepSeekKey_Click(object sender, RoutedEventArgs e)
    {
        DeepSeekHarnessProvider.SaveDeepSeekApiKey(DeepSeekKeyBox.Password);
        _ = _store.RefreshAllAsync();
        System.Windows.MessageBox.Show("DeepSeek API Key 已保存。", "TokenMonitor", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void TestCustomQuota_Click(object sender, RoutedEventArgs e)
    {
        TestResultText.Text = "正在测试...";
        var cmd = CustomCommandBox.Text.Trim();
        var file = CustomFileBox.Text.Trim();

        if (!string.IsNullOrEmpty(cmd))
        {
            var output = await ProcessProbe.RunShellCommandAsync(cmd);
            if (!string.IsNullOrEmpty(output))
            {
                var parsed = CustomConfigProvider.ParseQuotaPayload(output, CustomModelBox.Text.Trim());
                TestResultText.Text = parsed is not null
                    ? $"命令解析成功：{parsed.PrimaryDisplayText}"
                    : $"命令返回无法解析为 JSON：{output}";
                return;
            }
        }

        if (!string.IsNullOrEmpty(file))
        {
            var expanded = CustomConfigProvider.ExpandHome(file);
            var parsed = CustomConfigProvider.ReadQuotaFile(expanded, CustomModelBox.Text.Trim());
            TestResultText.Text = parsed is not null
                ? $"文件解析成功：{parsed.PrimaryDisplayText}"
                : $"未能读取或解析文件：{expanded}";
            return;
        }

        TestResultText.Text = "请先填写配额命令或配额文件路径。";
    }

    private void SaveCustomTool_Click(object sender, RoutedEventArgs e)
    {
        var id = CustomIdBox.Text.Trim();
        var name = CustomNameBox.Text.Trim();
        if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(name))
        {
            System.Windows.MessageBox.Show("请填写 ID 和显示名称。", "TokenMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var keywords = CustomKeywordsBox.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        var config = new CustomProviderConfig
        {
            Id = id,
            DisplayName = name,
            ProcessKeywords = keywords,
            QuotaCommand = string.IsNullOrWhiteSpace(CustomCommandBox.Text) ? null : CustomCommandBox.Text.Trim(),
            QuotaFile = string.IsNullOrWhiteSpace(CustomFileBox.Text) ? null : CustomFileBox.Text.Trim(),
            ModelName = string.IsNullOrWhiteSpace(CustomModelBox.Text) ? null : CustomModelBox.Text.Trim()
        };

        _store.SaveCustomProvider(config);
        RenderProviderOrderList();
        RenderCustomList();
        TestResultText.Text = $"已保存自定义工具：{name}";
    }
}
