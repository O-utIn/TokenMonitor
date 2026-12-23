using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TokenMonitor.Providers;
using TokenMonitor.Services;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;

namespace TokenMonitor;

public partial class CustomProviderDialog : Window
{
    private readonly CustomProviderConfig? _existing;
    private bool _loading = true;

    public CustomProviderConfig? Result { get; private set; }

    public CustomProviderDialog(CustomProviderConfig? existing)
    {
        InitializeComponent();
        _existing = existing;

        Title = existing is null ? "添加自定义工具" : "编辑自定义工具";
        TitleText.Text = Title;

        if (existing is not null)
        {
            IdBox.Text = existing.Id;
            IdBox.IsEnabled = false;
            NameBox.Text = existing.DisplayName;
            ModelBox.Text = existing.ModelName ?? "";
            AccentHexBox.Text = NormalizeHex(existing.AccentHex ?? "F59E0B");
            KeywordsBox.Text = string.Join(", ", existing.ProcessKeywords);
            CpuThresholdBox.Text = (existing.ActiveCpuThreshold ?? 2.0).ToString("0.##", CultureInfo.InvariantCulture);
            QuotaCommandBox.Text = existing.QuotaCommand ?? "";
            QuotaFileBox.Text = existing.QuotaFile ?? "";
        }
        else
        {
            AccentHexBox.Text = "F59E0B";
            CpuThresholdBox.Text = "2";
        }

        _loading = false;
        UpdateColorSelection();
        UpdateSaveState();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DarkTitleBar.Apply(this);
    }

    private void FormField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        UpdateSaveState();
    }

    private void AccentHexBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        UpdateColorSelection();
    }

    private void ColorPreset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string hex })
        {
            AccentHexBox.Text = hex;
        }
    }

    private void UpdateColorSelection()
    {
        var current = NormalizeHex(AccentHexBox.Text);
        foreach (var child in ColorPresetPanel.Children)
        {
            if (child is Button { Tag: string hex } btn)
            {
                btn.BorderBrush = string.Equals(hex, current, StringComparison.OrdinalIgnoreCase)
                    ? Brushes.White
                    : Brushes.Transparent;
            }
        }
    }

    private void UpdateSaveState()
    {
        SaveButton.IsEnabled = IsValid();
    }

    private bool IsValid()
    {
        return !string.IsNullOrWhiteSpace(IdBox.Text) &&
               !string.IsNullOrWhiteSpace(NameBox.Text) &&
               ParseKeywords(KeywordsBox.Text).Count > 0;
    }

    private static List<string> ParseKeywords(string text)
    {
        return text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
    }

    private void BrowseQuotaFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择配额文件",
            Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*",
            CheckFileExists = false
        };
        if (dialog.ShowDialog(this) == true)
        {
            QuotaFileBox.Text = dialog.FileName;
        }
    }

    private async void TestQuota_Click(object sender, RoutedEventArgs e)
    {
        TestButton.IsEnabled = false;
        TestResultText.Foreground = BrushFromHex("#8B93A1");
        TestResultText.Text = "正在测试...";
        try
        {
            var cmd = QuotaCommandBox.Text.Trim();
            var file = QuotaFileBox.Text.Trim();
            var model = NullIfEmpty(ModelBox.Text);

            if (!string.IsNullOrEmpty(cmd))
            {
                var output = await ProcessProbe.RunShellCommandAsync(cmd);
                if (!string.IsNullOrWhiteSpace(output))
                {
                    var parsed = CustomConfigProvider.ParseQuotaPayload(output, model);
                    if (parsed is not null)
                    {
                        SetTestResult($"命令解析成功：{parsed.PrimaryDisplayText}", true);
                        return;
                    }
                    SetTestResult($"命令返回无法解析为 JSON：{output}", false);
                    return;
                }
            }

            if (!string.IsNullOrEmpty(file))
            {
                var expanded = CustomConfigProvider.ExpandHome(file);
                var parsed = CustomConfigProvider.ReadQuotaFile(expanded, model);
                if (parsed is not null)
                {
                    SetTestResult($"文件解析成功：{parsed.PrimaryDisplayText}", true);
                }
                else
                {
                    SetTestResult($"未能读取或解析文件：{expanded}", false);
                }
                return;
            }

            SetTestResult("请先填写配额命令或配额文件路径。", false);
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    private void SetTestResult(string message, bool success)
    {
        TestResultText.Text = message;
        TestResultText.Foreground = BrushFromHex(success ? "#34D399" : "#FBBF24");
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!IsValid())
        {
            MessageBox.Show(this, "请填写 ID、显示名称和至少一个进程关键词。", "TokenMonitor", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Result = new CustomProviderConfig
        {
            Id = IdBox.Text.Trim(),
            DisplayName = NameBox.Text.Trim(),
            IconName = _existing?.IconName,
            AccentHex = NormalizeHex(AccentHexBox.Text),
            ProcessKeywords = ParseKeywords(KeywordsBox.Text),
            ActiveCpuThreshold = ParseCpuThreshold(CpuThresholdBox.Text),
            QuotaCommand = NullIfEmpty(QuotaCommandBox.Text),
            QuotaFile = NullIfEmpty(QuotaFileBox.Text),
            ModelName = NullIfEmpty(ModelBox.Text)
        };
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private static double ParseCpuThreshold(string text)
    {
        if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            return Math.Clamp(value, 0.1, 100.0);
        }
        return 2.0;
    }

    private static string? NullIfEmpty(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    private static string NormalizeHex(string hex)
    {
        var cleaned = hex.Trim().TrimStart('#').ToUpperInvariant();
        if (cleaned.Length == 6 && cleaned.All(Uri.IsHexDigit)) return cleaned;
        return "F59E0B";
    }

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
}
