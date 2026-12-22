using TokenMonitor.Models;

namespace TokenMonitor.Providers;

public interface IToolProvider
{
    string Id { get; }
    string DisplayName { get; }
    string AccentHex { get; }

    Task<(ToolTaskState State, string? Summary)> FetchStatusAsync();
    Task<QuotaInfo?> FetchQuotaAsync();
}
