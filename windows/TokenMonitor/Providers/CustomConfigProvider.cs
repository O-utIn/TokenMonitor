using System.IO;
using System.Text.Json;
using TokenMonitor.Models;
using TokenMonitor.Services;

namespace TokenMonitor.Providers;

public sealed class CustomProviderConfig
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? IconName { get; set; }
    public string? AccentHex { get; set; }
    public List<string> ProcessKeywords { get; set; } = [];
    public double? ActiveCpuThreshold { get; set; }
    public string? QuotaCommand { get; set; }
    public string? QuotaFile { get; set; }
    public string? ModelName { get; set; }
}

public sealed class QuotaPayload
{
    public double? Used { get; set; }
    public double? Limit { get; set; }
    public double? Remaining { get; set; }
    public QuotaUnit? Unit { get; set; }
    public string? ModelName { get; set; }
    public string? ResetDescription { get; set; }
    public string? StatusMessage { get; set; }
}

public sealed class CustomConfigProvider : IToolProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly CustomProviderConfig _config;

    public string Id => _config.Id;
    public string DisplayName => _config.DisplayName;
    public string AccentHex => string.IsNullOrWhiteSpace(_config.AccentHex) ? "#F59E0B" : NormalizeHex(_config.AccentHex);

    public CustomConfigProvider(CustomProviderConfig config)
    {
        _config = config;
    }

    public async Task<(ToolTaskState State, string? Summary)> FetchStatusAsync()
    {
        var processes = await ProcessProbe.FindProcessesAsync(_config.ProcessKeywords);
        return ProcessProbe.EvaluateState(processes, _config.ActiveCpuThreshold ?? 2.0, stateKey: Id);
    }

    public async Task<QuotaInfo?> FetchQuotaAsync()
    {
        if (!string.IsNullOrWhiteSpace(_config.QuotaCommand))
        {
            var output = await ProcessProbe.RunShellCommandAsync(_config.QuotaCommand);
            if (!string.IsNullOrWhiteSpace(output))
            {
                var parsed = ParseQuotaPayload(output, _config.ModelName);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(_config.QuotaFile))
        {
            var expanded = ExpandHome(_config.QuotaFile);
            var info = ReadQuotaFile(expanded, _config.ModelName);
            if (info is not null)
            {
                return info;
            }
        }

        return new QuotaInfo
        {
            Unit = QuotaUnit.Tokens,
            ModelName = _config.ModelName,
            StatusMessage = "自定义插件已就绪",
            LastUpdated = DateTime.Now
        };
    }

    public static QuotaInfo? ParseQuotaPayload(string jsonText, string? fallbackModelName = null)
    {
        try
        {
            var payload = JsonSerializer.Deserialize<QuotaPayload>(jsonText, JsonOptions);
            if (payload is null) return null;
            return new QuotaInfo
            {
                Used = payload.Used,
                Limit = payload.Limit,
                Remaining = payload.Remaining,
                Unit = payload.Unit ?? QuotaUnit.Tokens,
                ModelName = payload.ModelName ?? fallbackModelName,
                ResetDescription = payload.ResetDescription,
                StatusMessage = payload.StatusMessage,
                LastUpdated = DateTime.Now
            };
        }
        catch
        {
            return null;
        }
    }

    public static QuotaInfo? ReadQuotaFile(string path, string? fallbackModelName = null)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path);
            return ParseQuotaPayload(text, fallbackModelName);
        }
        catch
        {
            return null;
        }
    }

    public static string ConfigRootDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "tokenmonitor");

    public static string ProvidersDir => Path.Combine(ConfigRootDir, "providers");

    public static string ExpandHome(string path)
    {
        if (path.StartsWith("~/") || path.StartsWith("~\\"))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, path[2..]);
        }
        return path;
    }

    public static List<CustomProviderConfig> LoadAllCustomConfigs()
    {
        Directory.CreateDirectory(ProvidersDir);
        var configs = new List<CustomProviderConfig>();

        foreach (var file in Directory.GetFiles(ProvidersDir, "*.json"))
        {
            try
            {
                var json = File.ReadAllText(file);
                var cfg = JsonSerializer.Deserialize<CustomProviderConfig>(json, JsonOptions);
                if (cfg is not null && !string.IsNullOrWhiteSpace(cfg.Id))
                {
                    configs.Add(cfg);
                }
            }
            catch
            {
                // Skip malformed config
            }
        }

        return [.. configs.OrderBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)];
    }

    public static void SaveCustomConfig(CustomProviderConfig config)
    {
        Directory.CreateDirectory(ProvidersDir);
        var path = Path.Combine(ProvidersDir, $"{config.Id}.json");
        var json = JsonSerializer.Serialize(config, JsonOptions);
        File.WriteAllText(path, json);
    }

    public static void DeleteCustomConfig(string id)
    {
        var path = Path.Combine(ProvidersDir, $"{id}.json");
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private static string NormalizeHex(string hex) => hex.StartsWith('#') ? hex : $"#{hex}";
}
