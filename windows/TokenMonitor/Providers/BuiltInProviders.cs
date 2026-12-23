using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using TokenMonitor.Models;
using TokenMonitor.Services;

namespace TokenMonitor.Providers;

public sealed class AntigravityProvider : IToolProvider
{
    public string Id => "antigravity";
    public string DisplayName => "Antigravity";
    public string AccentHex => "#4285F4";

    private QuotaInfo? _lastValidQuota;

    private static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private static string LastQuotaCachePath => Path.Combine(CustomConfigProvider.ConfigRootDir, "antigravity_last_quota.json");

    public async Task<(ToolTaskState State, string? Summary)> FetchStatusAsync()
    {
        var processes = await ProcessProbe.FindProcessesAsync(["antigravity"]);
        var agyDir = Path.Combine(HomeDir, ".gemini", "antigravity");
        var logActive = Directory.Exists(agyDir) &&
                        (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(agyDir)).TotalSeconds < 15;
        return ProcessProbe.EvaluateState(processes, activeCpuThreshold: 3.0, logRecentlyActive: logActive);
    }

    public async Task<QuotaInfo?> FetchQuotaAsync()
    {
        var cachePath = Path.Combine(CustomConfigProvider.ConfigRootDir, "antigravity_quota.json");
        var cached = CustomConfigProvider.ReadQuotaFile(cachePath);
        if (cached is not null)
        {
            _lastValidQuota = cached;
            return cached;
        }

        // Try `agy usage --json` from PATH or common Windows install locations
        var candidates = new[]
        {
            "agy",
            Path.Combine(HomeDir, ".local", "bin", "agy.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Antigravity", "agy.exe")
        };

        foreach (var candidate in candidates)
        {
            var cmd = candidate == "agy" ? "agy usage --json 2>nul" : $"\"{candidate}\" usage --json 2>nul";
            var output = await ProcessProbe.RunShellCommandAsync(cmd, timeoutSeconds: 12.0);
            if (!string.IsNullOrWhiteSpace(output))
            {
                var parsed = ParseAgyUsageJson(output);
                if (parsed is not null)
                {
                    _lastValidQuota = parsed;
                    SaveLastQuotaCache(parsed);
                    return parsed;
                }
            }
        }

        if (_lastValidQuota is not null) return _lastValidQuota;

        var diskCached = LoadLastQuotaCache();
        if (diskCached is not null)
        {
            _lastValidQuota = diskCached;
            return diskCached;
        }

        var hasLocalDir = Directory.Exists(Path.Combine(HomeDir, ".gemini", "antigravity"));
        return new QuotaInfo
        {
            Unit = QuotaUnit.Tokens,
            ModelName = "Gemini / Claude",
            StatusMessage = hasLocalDir ? "正在获取额度..." : "未检测到 ~/.gemini/antigravity",
            LastUpdated = DateTime.Now
        };
    }

    private static QuotaInfo? ParseAgyUsageJson(string output)
    {
        try
        {
            using var doc = JsonDocument.Parse(output);
            if (!doc.RootElement.TryGetProperty("command", out var cmd) ||
                !cmd.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("groups", out var groups))
            {
                return null;
            }

            var subQuotas = new List<SubQuotaInfo>();
            var zhCulture = CultureInfo.GetCultureInfo("zh-CN");

            foreach (var group in groups.EnumerateArray())
            {
                var groupName = group.TryGetProperty("name", out var gn) ? gn.GetString() ?? "Antigravity" : "Antigravity";
                if (!group.TryGetProperty("buckets", out var buckets)) continue;

                foreach (var bucket in buckets.EnumerateArray())
                {
                    if (!bucket.TryGetProperty("remaining_fraction", out var fracEl) ||
                        !fracEl.TryGetDouble(out var fraction))
                    {
                        continue;
                    }

                    var remainingPct = Math.Clamp(fraction * 100.0, 0.0, 100.0);
                    var window = bucket.TryGetProperty("window", out var wEl) ? wEl.GetString() ?? "" : "";
                    var label = window == "weekly" ? $"周额度 ({groupName})" : $"周期额度 ({groupName})";

                    string? resetDesc = null;
                    if (bucket.TryGetProperty("reset_time", out var rtEl) &&
                        rtEl.GetString() is { } rtStr &&
                        DateTimeOffset.TryParse(rtStr, out var resetDto))
                    {
                        resetDesc = $"重置 {resetDto.ToLocalTime().ToString("ddd HH:mm", zhCulture)}";
                    }

                    subQuotas.Add(new SubQuotaInfo
                    {
                        Label = label,
                        RemainingPercent = remainingPct,
                        ResetDescription = resetDesc
                    });
                }
            }

            if (subQuotas.Count == 0) return null;

            return new QuotaInfo
            {
                Limit = 100.0,
                Remaining = subQuotas[0].RemainingPercent,
                Unit = QuotaUnit.Percentage,
                ModelName = "Gemini / Claude",
                ResetDescription = subQuotas[0].ResetDescription,
                SubQuotas = subQuotas,
                LastUpdated = DateTime.Now
            };
        }
        catch
        {
            return null;
        }
    }

    private static void SaveLastQuotaCache(QuotaInfo info)
    {
        try
        {
            Directory.CreateDirectory(CustomConfigProvider.ConfigRootDir);
            File.WriteAllText(LastQuotaCachePath, JsonSerializer.Serialize(info));
        }
        catch
        {
            // Ignore cache write errors
        }
    }

    private static QuotaInfo? LoadLastQuotaCache()
    {
        try
        {
            if (!File.Exists(LastQuotaCachePath)) return null;
            return JsonSerializer.Deserialize<QuotaInfo>(File.ReadAllText(LastQuotaCachePath));
        }
        catch
        {
            return null;
        }
    }
}

public sealed class CodexProvider : IToolProvider
{
    public string Id => "codex";
    public string DisplayName => "Codex";
    public string AccentHex => "#10A37F";

    private static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public async Task<(ToolTaskState State, string? Summary)> FetchStatusAsync()
    {
        var processes = await ProcessProbe.FindProcessesAsync(["codex"]);
        return ProcessProbe.EvaluateState(processes, activeCpuThreshold: 2.0);
    }

    public Task<QuotaInfo?> FetchQuotaAsync()
    {
        var cachePath = Path.Combine(CustomConfigProvider.ConfigRootDir, "codex_quota.json");
        var cached = CustomConfigProvider.ReadQuotaFile(cachePath);
        if (cached is not null) return Task.FromResult<QuotaInfo?>(cached);

        var sessionQuota = ParseLatestCodexSessionQuota();
        if (sessionQuota is not null) return Task.FromResult<QuotaInfo?>(sessionQuota);

        var codexDir = Path.Combine(HomeDir, ".codex");
        var hasConfig = Directory.Exists(codexDir);
        return Task.FromResult<QuotaInfo?>(new QuotaInfo
        {
            Unit = QuotaUnit.Tokens,
            ModelName = "OpenAI Codex",
            StatusMessage = hasConfig ? "已配置 (~/.codex)，暂无会话用量" : "未检测到 ~/.codex",
            LastUpdated = DateTime.Now
        });
    }

    private static QuotaInfo? ParseLatestCodexSessionQuota()
    {
        var sessionsDir = Path.Combine(HomeDir, ".codex", "sessions");
        if (!Directory.Exists(sessionsDir)) return null;

        var recentFiles = Directory.EnumerateFiles(sessionsDir, "*.jsonl", SearchOption.AllDirectories)
            .Select(f => new FileInfo(f))
            .OrderByDescending(fi => fi.LastWriteTimeUtc)
            .Take(3)
            .ToList();
        if (recentFiles.Count == 0) return null;

        // 最近几个会话文件都看一下：新会话可能还没产生额度事件，数据在稍早的会话里
        QuotaInfo? tokenFallback = null;
        foreach (var file in recentFiles)
        {
            try
            {
                var lines = File.ReadAllLines(file.FullName);
                QuotaInfo? fileTokenQuota = null;
                for (var i = lines.Length - 1; i >= 0; i--)
                {
                    var line = lines[i];
                    if (!line.Contains("rate_limits") && !line.Contains("token_count")) continue;

                    using var doc = JsonDocument.Parse(line);
                    var payload = doc.RootElement.TryGetProperty("payload", out var p) && p.ValueKind == JsonValueKind.Object
                        ? p
                        : doc.RootElement;
                    if (payload.ValueKind != JsonValueKind.Object) continue;

                    // 限额用尽时 Codex 会追加 primary/secondary 为 null 的事件（limit_id = "premium"），
                    // 这类事件没有额度数据，跳过并继续向前查找最近一条有效事件。
                    if (payload.TryGetProperty("rate_limits", out var rateLimits) &&
                        rateLimits.ValueKind == JsonValueKind.Object)
                    {
                        var quota = QuotaFromRateLimits(rateLimits);
                        if (quota is not null) return quota;
                    }

                    if (fileTokenQuota is null &&
                        payload.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object &&
                        info.TryGetProperty("total_token_usage", out var totalUsage) && totalUsage.ValueKind == JsonValueKind.Object &&
                        totalUsage.TryGetProperty("total_tokens", out var totalEl) && totalEl.TryGetDouble(out var totalTokens))
                    {
                        fileTokenQuota = new QuotaInfo
                        {
                            Used = totalTokens,
                            Unit = QuotaUnit.Tokens,
                            ModelName = "OpenAI Codex",
                            LastUpdated = DateTime.Now
                        };
                    }
                }

                tokenFallback ??= fileTokenQuota;
            }
            catch
            {
                // Ignore malformed JSONL
            }
        }

        return tokenFallback;
    }

    /// <summary>从一条 rate_limits 事件生成额度信息；缺少有效 primary 数据时返回 null。</summary>
    private static QuotaInfo? QuotaFromRateLimits(JsonElement rateLimits)
    {
        if (!rateLimits.TryGetProperty("primary", out var primary) || primary.ValueKind != JsonValueKind.Object ||
            !primary.TryGetProperty("used_percent", out var usedEl) || !usedEl.TryGetDouble(out var usedPercent))
        {
            return null;
        }

        var primaryWindow = MakeQuotaWindow("5小时额度", usedPercent, primary, includeWeekday: false);
        var subQuotas = new List<SubQuotaInfo> { primaryWindow };

        if (rateLimits.TryGetProperty("secondary", out var secondary) && secondary.ValueKind == JsonValueKind.Object &&
            secondary.TryGetProperty("used_percent", out var secUsedEl) && secUsedEl.TryGetDouble(out var secUsed))
        {
            subQuotas.Add(MakeQuotaWindow("周额度", secUsed, secondary, includeWeekday: true));
        }

        return new QuotaInfo
        {
            Used = usedPercent,
            Limit = 100.0,
            Remaining = primaryWindow.RemainingPercent,
            Unit = QuotaUnit.Percentage,
            ModelName = "OpenAI Codex",
            ResetDescription = primaryWindow.ResetDescription,
            SubQuotas = subQuotas,
            LastUpdated = DateTime.Now
        };
    }

    /// <summary>生成单个额度窗口；重置时间已过说明窗口已刷新，按 100% 剩余处理。</summary>
    private static SubQuotaInfo MakeQuotaWindow(string label, double usedPercent, JsonElement window, bool includeWeekday)
    {
        if (window.TryGetProperty("resets_at", out var tsEl) && tsEl.TryGetDouble(out var ts))
        {
            var resetDate = DateTimeOffset.FromUnixTimeSeconds((long)ts).LocalDateTime;
            if (resetDate <= DateTime.Now)
            {
                return new SubQuotaInfo
                {
                    Label = label,
                    RemainingPercent = 100.0,
                    ResetDescription = "已重置"
                };
            }
        }

        return new SubQuotaInfo
        {
            Label = label,
            RemainingPercent = Math.Max(100.0 - usedPercent, 0.0),
            ResetDescription = FormatResetTime(window, includeWeekday)
        };
    }

    private static string? FormatResetTime(JsonElement element, bool includeWeekday)
    {
        if (!element.TryGetProperty("resets_at", out var tsEl) || !tsEl.TryGetDouble(out var ts))
        {
            return null;
        }
        var dto = DateTimeOffset.FromUnixTimeSeconds((long)ts).ToLocalTime();
        var zhCulture = CultureInfo.GetCultureInfo("zh-CN");
        var fmt = includeWeekday ? "ddd HH:mm" : "HH:mm";
        return $"重置 {dto.ToString(fmt, zhCulture)}";
    }
}

public sealed class WorkBuddyCNProvider : IToolProvider
{
    public string Id => "workbuddy_cn";
    public string DisplayName => "WorkBuddy (国内版)";
    public string AccentHex => "#8B5CF6";

    private readonly WorkBuddyQuotaResolver _resolver = new(WorkBuddyInstance.CN);

    public async Task<(ToolTaskState State, string? Summary)> FetchStatusAsync()
    {
        var all = await ProcessProbe.FindProcessesAsync(["workbuddy"]);
        var cnOnly = all.Where(p =>
        {
            var lower = p.Name.ToLowerInvariant();
            return !lower.Contains("workbuddy ai") && !lower.Contains("workbuddy-ai") && !lower.Contains("workbuddyai");
        }).ToList();
        return ProcessProbe.EvaluateState(cnOnly, activeCpuThreshold: 2.0);
    }

    public Task<QuotaInfo?> FetchQuotaAsync() => _resolver.FetchQuotaAsync();
}

public sealed class WorkBuddyAIProvider : IToolProvider
{
    public string Id => "workbuddy_ai";
    public string DisplayName => "WorkBuddy AI (海外版)";
    public string AccentHex => "#06B6D4";

    private readonly WorkBuddyQuotaResolver _resolver = new(WorkBuddyInstance.AI);

    public async Task<(ToolTaskState State, string? Summary)> FetchStatusAsync()
    {
        var processes = await ProcessProbe.FindProcessesAsync(["workbuddy ai", "workbuddy-ai", "workbuddyai"]);
        return ProcessProbe.EvaluateState(processes, activeCpuThreshold: 2.0);
    }

    public Task<QuotaInfo?> FetchQuotaAsync() => _resolver.FetchQuotaAsync();
}

public sealed class DeepSeekHarnessProvider : IToolProvider
{
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(6) };

    public string Id => "deepseek_harness";
    public string DisplayName => "DeepSeekHarness";
    public string AccentHex => "#4F46E5";

    public static string DeepSeekKeyFile => Path.Combine(CustomConfigProvider.ConfigRootDir, "deepseek_api_key");

    public async Task<(ToolTaskState State, string? Summary)> FetchStatusAsync()
    {
        var processes = await ProcessProbe.FindProcessesAsync([
            "deepseek harness", "deepseekharness", "deepseek-harness", "deepseek_harness"
        ]);
        return ProcessProbe.EvaluateState(processes, activeCpuThreshold: 2.0);
    }

    public async Task<QuotaInfo?> FetchQuotaAsync()
    {
        var cachePath = Path.Combine(CustomConfigProvider.ConfigRootDir, "deepseek_quota.json");
        var cached = CustomConfigProvider.ReadQuotaFile(cachePath);
        if (cached is not null) return cached;

        var apiKey = ResolveApiKey();
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var balance = await FetchDeepSeekBalanceAsync(apiKey);
            if (balance is not null) return balance;
        }

        return new QuotaInfo
        {
            Unit = QuotaUnit.Usd,
            ModelName = "DeepSeek",
            StatusMessage = "未配置 DEEPSEEK_API_KEY",
            LastUpdated = DateTime.Now
        };
    }

    public static string LoadDeepSeekApiKey()
    {
        try
        {
            return File.Exists(DeepSeekKeyFile) ? File.ReadAllText(DeepSeekKeyFile).Trim() : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    public static void SaveDeepSeekApiKey(string key)
    {
        var trimmed = key.Trim();
        Directory.CreateDirectory(CustomConfigProvider.ConfigRootDir);
        if (string.IsNullOrEmpty(trimmed))
        {
            if (File.Exists(DeepSeekKeyFile)) File.Delete(DeepSeekKeyFile);
        }
        else
        {
            File.WriteAllText(DeepSeekKeyFile, trimmed);
        }
    }

    private static string? ResolveApiKey()
    {
        var envKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        if (!string.IsNullOrWhiteSpace(envKey)) return envKey;
        var saved = LoadDeepSeekApiKey();
        return string.IsNullOrWhiteSpace(saved) ? null : saved;
    }

    private static async Task<QuotaInfo?> FetchDeepSeekBalanceAsync(string apiKey)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://api.deepseek.com/user/balance");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            using var resp = await HttpClient.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("balance_infos", out var infos) || infos.GetArrayLength() == 0)
            {
                return null;
            }

            var first = infos[0];
            if (!first.TryGetProperty("total_balance", out var totalEl) ||
                !double.TryParse(totalEl.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var total))
            {
                return null;
            }

            var currency = first.TryGetProperty("currency", out var curEl) ? curEl.GetString() ?? "CNY" : "CNY";
            var symbol = currency == "CNY" ? "¥" : "$";
            return new QuotaInfo
            {
                Remaining = total,
                Unit = QuotaUnit.Usd,
                ModelName = "DeepSeek",
                StatusMessage = $"账户余额 {symbol}{total:F2}",
                LastUpdated = DateTime.Now
            };
        }
        catch
        {
            return null;
        }
    }
}
