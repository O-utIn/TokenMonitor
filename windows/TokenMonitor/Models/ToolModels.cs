using System.Text.Json.Serialization;

namespace TokenMonitor.Models;

public enum ToolTaskState
{
    NotStarted,
    Idle,
    Running,
    Error
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum QuotaUnit
{
    [JsonPropertyName("tokens")]
    Tokens,
    [JsonPropertyName("usd")]
    Usd,
    [JsonPropertyName("requests")]
    Requests,
    [JsonPropertyName("percentage")]
    Percentage,
    [JsonPropertyName("credits")]
    Credits
}

public static class ToolModelsExtensions
{
    public static string GetLabel(this ToolTaskState state) => state switch
    {
        ToolTaskState.NotStarted => "未启动",
        ToolTaskState.Idle => "空闲待命",
        ToolTaskState.Running => "任务运行中",
        ToolTaskState.Error => "异常",
        _ => "未知"
    };

    public static string GetColorHex(this ToolTaskState state) => state switch
    {
        ToolTaskState.NotStarted => "#9CA3AF",
        ToolTaskState.Idle => "#22C55E",
        ToolTaskState.Running => "#3B82F6",
        ToolTaskState.Error => "#EF4444",
        _ => "#9CA3AF"
    };

    public static string FormatValue(this QuotaUnit unit, double value) => unit switch
    {
        QuotaUnit.Tokens when value >= 1_000_000 => $"{value / 1_000_000:F2}M",
        QuotaUnit.Tokens when value >= 1_000 => $"{value / 1_000:F1}K",
        QuotaUnit.Tokens => $"{value:F0}",
        QuotaUnit.Usd => $"${value:F2}",
        QuotaUnit.Requests => $"{value:F0} req",
        QuotaUnit.Percentage => $"{value:F0}%",
        QuotaUnit.Credits when value >= 100_000 => $"{value / 1_000:F1}K",
        QuotaUnit.Credits when value >= 100 => $"{value:F0}",
        QuotaUnit.Credits => $"{value:F1}",
        _ => $"{value:F0}"
    };
}

public sealed class SubQuotaInfo
{
    public string Label { get; set; } = string.Empty;
    public double RemainingPercent { get; set; }
    public string? ResetDescription { get; set; }
}

public sealed class QuotaInfo
{
    public double? Used { get; set; }
    public double? Limit { get; set; }
    public double? Remaining { get; set; }
    public QuotaUnit Unit { get; set; } = QuotaUnit.Tokens;
    public string? ModelName { get; set; }
    public string? ResetDescription { get; set; }
    public string? StatusMessage { get; set; }
    public List<SubQuotaInfo>? SubQuotas { get; set; }
    public DateTime LastUpdated { get; set; } = DateTime.Now;

    public double? RemainingRatio
    {
        get
        {
            if (Remaining is { } rem && Limit is { } lim && lim > 0)
            {
                return Math.Clamp(rem / lim, 0, 1);
            }
            if (Used is { } used && Limit is { } lim2 && lim2 > 0)
            {
                return Math.Clamp((lim2 - used) / lim2, 0, 1);
            }
            if (Unit == QuotaUnit.Percentage && Remaining is { } pct)
            {
                return Math.Clamp(pct / 100.0, 0, 1);
            }
            return null;
        }
    }

    public string PrimaryDisplayText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(StatusMessage))
            {
                return StatusMessage;
            }
            if (Remaining is { } rem && Limit is { } lim)
            {
                return $"{Unit.FormatValue(rem)} / {Unit.FormatValue(lim)}";
            }
            if (Remaining is { } remOnly)
            {
                return $"剩余 {Unit.FormatValue(remOnly)}";
            }
            if (Used is { } used && Limit is { } lim2)
            {
                var r = Math.Max(lim2 - used, 0);
                return $"{Unit.FormatValue(r)} / {Unit.FormatValue(lim2)}";
            }
            if (Used is { } usedOnly)
            {
                return $"已用 {Unit.FormatValue(usedOnly)}";
            }
            return StatusMessage ?? "暂无额度数据";
        }
    }
}

public sealed class ToolSnapshot
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string AccentHex { get; set; } = "#3B82F6";
    public ToolTaskState TaskState { get; set; } = ToolTaskState.NotStarted;
    public string? TaskSummary { get; set; }
    public QuotaInfo? Quota { get; set; }
}
