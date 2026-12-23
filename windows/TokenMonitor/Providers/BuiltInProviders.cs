using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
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
    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string LastQuotaCachePath => Path.Combine(CustomConfigProvider.ConfigRootDir, "antigravity_last_quota.json");

    public async Task<(ToolTaskState State, string? Summary)> FetchStatusAsync()
    {
        var processes = await ProcessProbe.FindProcessesAsync(["antigravity"]);
        var agyDir = Path.Combine(HomeDir, ".gemini", "antigravity");
        var logActive = Directory.Exists(agyDir) &&
                        (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(agyDir)).TotalSeconds < 15;
        return ProcessProbe.EvaluateState(processes, activeCpuThreshold: 3.0, logRecentlyActive: logActive, stateKey: Id);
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

        // Try `agy usage --json` from PATH, common Windows install locations, or a bounded directory search
        var probe = await ProbeAgyAsync();
        if (probe.Quota is not null)
        {
            _lastValidQuota = probe.Quota;
            SaveLastQuotaCache(probe.Quota);
            return probe.Quota;
        }

        if (_lastValidQuota is not null) return _lastValidQuota;

        var diskCached = LoadLastQuotaCache();
        if (diskCached is not null)
        {
            _lastValidQuota = diskCached;
            return diskCached;
        }

        var hasLocalDir = Directory.Exists(Path.Combine(HomeDir, ".gemini", "antigravity"));
        var message = probe.AgyFound
            ? "agy 未返回额度数据"
            : hasLocalDir
                ? "未找到 agy 命令（Antigravity CLI）"
                : "未检测到 ~/.gemini/antigravity";

        return new QuotaInfo
        {
            Unit = QuotaUnit.Tokens,
            ModelName = "Gemini / Claude",
            StatusMessage = message,
            LastUpdated = DateTime.Now
        };
    }

    internal sealed record AgyProbeResult(QuotaInfo? Quota, bool AgyFound, string Diagnostic);

    /// <summary>常见 agy 可执行文件位置（Windows）。</summary>
    internal static IReadOnlyList<string> AgyCandidatePaths()
    {
        var list = new List<string>();
        void Add(string path)
        {
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
        }

        Add(Path.Combine(HomeDir, ".local", "bin", "agy.exe"));
        Add(Path.Combine(HomeDir, ".local", "bin", "agy.cmd"));
        Add(Path.Combine(HomeDir, ".antigravity", "bin", "agy.exe"));
        Add(Path.Combine(HomeDir, ".antigravity", "bin", "agy.cmd"));
        Add(Path.Combine(LocalAppData, "Programs", "Antigravity", "agy.exe"));
        Add(Path.Combine(LocalAppData, "Programs", "Antigravity", "bin", "agy.exe"));
        Add(Path.Combine(LocalAppData, "Programs", "Antigravity CLI", "agy.exe"));
        Add(Path.Combine(LocalAppData, "Antigravity", "agy.exe"));
        Add(Path.Combine(LocalAppData, "Antigravity", "bin", "agy.exe"));
        Add(Path.Combine(AppData, "npm", "agy.cmd"));
        Add(Path.Combine(AppData, "npm", "agy.exe"));
        return list;
    }

    private static IEnumerable<string> AgySearchRoots()
    {
        yield return Path.Combine(LocalAppData, "Programs", "Antigravity");
        yield return Path.Combine(LocalAppData, "Programs", "Antigravity CLI");
        yield return Path.Combine(LocalAppData, "Antigravity");
        yield return Path.Combine(HomeDir, ".local");
        yield return Path.Combine(HomeDir, ".antigravity");
    }

    /// <summary>在指定目录下有限深度查找 agy.exe / agy.cmd / agy.bat（最多访问 600 个目录）。</summary>
    private static IEnumerable<string> SearchAgyIn(string root, int maxDepth = 4)
    {
        if (!Directory.Exists(root)) yield break;

        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((root, 0));
        var visited = 0;

        while (queue.Count > 0 && visited < 600)
        {
            var (dir, depth) = queue.Dequeue();
            visited++;

            string[] files;
            try
            {
                files = Directory.GetFiles(dir);
            }
            catch
            {
                files = [];
            }

            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                if (name.Equals("agy.exe", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("agy.cmd", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("agy.bat", StringComparison.OrdinalIgnoreCase))
                {
                    yield return file;
                }
            }

            if (depth >= maxDepth) continue;

            string[] subDirs;
            try
            {
                subDirs = Directory.GetDirectories(dir);
            }
            catch
            {
                subDirs = [];
            }

            foreach (var sub in subDirs)
            {
                var name = Path.GetFileName(sub);
                if (name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals(".git", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("locales", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                queue.Enqueue((sub, depth + 1));
            }
        }
    }

    /// <summary>探测并调用 agy usage --json，返回额度、是否找到 agy 以及诊断文本。</summary>
    internal static async Task<AgyProbeResult> ProbeAgyAsync(double timeoutSeconds = 12.0)
    {
        var diag = new StringBuilder();
        var executables = new List<string>();

        // 1. PATH 中的 agy
        var (whereOut, whereErr, whereCode) = await ProcessProbe.RunShellCommandDetailedAsync("where agy", 4.0);
        diag.AppendLine($"> where agy (exit {whereCode})");
        if (!string.IsNullOrWhiteSpace(whereOut))
        {
            diag.AppendLine(whereOut);
            foreach (var line in whereOut.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (File.Exists(line) && !executables.Contains(line, StringComparer.OrdinalIgnoreCase))
                {
                    executables.Add(line);
                }
            }
        }
        if (!string.IsNullOrWhiteSpace(whereErr)) diag.AppendLine($"stderr: {whereErr}");

        // 2. 常见位置
        foreach (var candidate in AgyCandidatePaths())
        {
            if (File.Exists(candidate) && !executables.Contains(candidate, StringComparer.OrdinalIgnoreCase))
            {
                executables.Add(candidate);
            }
        }

        // 3. 有限深度目录搜索
        foreach (var root in AgySearchRoots())
        {
            foreach (var found in SearchAgyIn(root))
            {
                if (!executables.Contains(found, StringComparer.OrdinalIgnoreCase))
                {
                    executables.Add(found);
                }
            }
        }

        diag.AppendLine("agy candidate paths:");
        foreach (var path in AgyCandidatePaths())
        {
            diag.AppendLine($"  {(File.Exists(path) ? "[exists]" : "[missing]")} {path}");
        }
        diag.AppendLine($"resolved executables: {(executables.Count == 0 ? "none" : string.Join("; ", executables))}");

        // 4. 依次尝试执行
        foreach (var exe in executables)
        {
            var isScript = exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
                           exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
            var result = isScript
                ? await ProcessProbe.RunShellCommandDetailedAsync($"\"{exe}\" usage --json", timeoutSeconds, utf8Output: true)
                : await ProcessProbe.RunProcessAsync(exe, "usage --json", timeoutSeconds, utf8Output: true);

            diag.AppendLine($"> \"{exe}\" usage --json (exit {result.ExitCode})");
            if (!string.IsNullOrWhiteSpace(result.StdOut)) diag.AppendLine("stdout: " + Truncate(result.StdOut, 600));
            if (!string.IsNullOrWhiteSpace(result.StdErr)) diag.AppendLine("stderr: " + Truncate(result.StdErr, 400));

            if (!string.IsNullOrWhiteSpace(result.StdOut))
            {
                var parsed = ParseAgyUsageJson(result.StdOut);
                if (parsed is not null) return new AgyProbeResult(parsed, true, diag.ToString());
            }
        }

        // 5. 兜底：直接交给 cmd 按 PATH 解析（有些环境 where 不可用）
        if (executables.Count == 0)
        {
            var result = await ProcessProbe.RunShellCommandDetailedAsync("agy usage --json", timeoutSeconds, utf8Output: true);
            diag.AppendLine($"> agy usage --json (exit {result.ExitCode})");
            if (!string.IsNullOrWhiteSpace(result.StdOut))
            {
                diag.AppendLine("stdout: " + Truncate(result.StdOut, 600));
                var parsed = ParseAgyUsageJson(result.StdOut);
                if (parsed is not null) return new AgyProbeResult(parsed, true, diag.ToString());
            }
            if (!string.IsNullOrWhiteSpace(result.StdErr)) diag.AppendLine("stderr: " + Truncate(result.StdErr, 400));
            return new AgyProbeResult(null, false, diag.ToString());
        }

        return new AgyProbeResult(null, true, diag.ToString());
    }

    private static string Truncate(string text, int maxLength)
    {
        var singleLine = text.Replace("\r", " ").Replace("\n", " ");
        return singleLine.Length <= maxLength ? singleLine : singleLine[..maxLength] + "...";
    }

    internal static string DescribeLocalDir()
    {
        var dir = Path.Combine(HomeDir, ".gemini", "antigravity");
        if (!Directory.Exists(dir)) return $"~/.gemini/antigravity: missing ({dir})";

        var lines = new List<string> { $"~/.gemini/antigravity: exists ({dir})" };
        try
        {
            var entries = Directory.GetFileSystemEntries(dir)
                .Select(p =>
                {
                    var isDir = Directory.Exists(p);
                    var mtime = isDir ? Directory.GetLastWriteTime(p) : File.GetLastWriteTime(p);
                    return $"  {(isDir ? "[dir] " : "[file]")} {Path.GetFileName(p)} ({mtime:yyyy-MM-dd HH:mm:ss})";
                })
                .Take(20);
            lines.AddRange(entries);
        }
        catch (Exception ex)
        {
            lines.Add("  enumerate failed: " + ex.Message);
        }
        return string.Join("\n", lines);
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
                        // 周额度用具体日期（x月x日），其余窗口保留星期
                        var fmt = window == "weekly" ? "M月d日 HH:mm" : "ddd HH:mm";
                        resetDesc = $"重置 {resetDto.ToLocalTime().ToString(fmt, zhCulture)}";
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

    /// <summary>Codex 数据目录：优先 CODEX_HOME 环境变量，否则 ~/.codex。</summary>
    internal static string ResolveCodexHome()
    {
        var env = Environment.GetEnvironmentVariable("CODEX_HOME");
        return !string.IsNullOrWhiteSpace(env) ? env.Trim() : Path.Combine(HomeDir, ".codex");
    }

    public async Task<(ToolTaskState State, string? Summary)> FetchStatusAsync()
    {
        var processes = await ProcessProbe.FindProcessesAsync(["codex"]);
        return ProcessProbe.EvaluateState(processes, activeCpuThreshold: 2.0, stateKey: Id);
    }

    public Task<QuotaInfo?> FetchQuotaAsync()
    {
        var cachePath = Path.Combine(CustomConfigProvider.ConfigRootDir, "codex_quota.json");
        var cached = CustomConfigProvider.ReadQuotaFile(cachePath);
        if (cached is not null) return Task.FromResult<QuotaInfo?>(cached);

        var sessionQuota = ParseLatestCodexSessionQuota();
        if (sessionQuota is not null) return Task.FromResult<QuotaInfo?>(sessionQuota);

        var codexDir = ResolveCodexHome();
        var hasConfig = Directory.Exists(codexDir);
        var hasSessionsDir = Directory.Exists(Path.Combine(codexDir, "sessions"));
        var message = !hasConfig
            ? "未检测到 ~/.codex"
            : !IsLoggedIn(codexDir)
                ? "Codex 未登录，请先运行 codex login"
                : hasSessionsDir
                    ? "已配置 (~/.codex)，暂无会话用量"
                    : "已配置 (~/.codex)，未找到 sessions 目录";

        return Task.FromResult<QuotaInfo?>(new QuotaInfo
        {
            Unit = QuotaUnit.Tokens,
            ModelName = "OpenAI Codex",
            StatusMessage = message,
            LastUpdated = DateTime.Now
        });
    }

    /// <summary>通过 auth.json 判断是否已登录（存在 API Key 或任一 OAuth token）。</summary>
    internal static bool IsLoggedIn(string codexHome)
    {
        try
        {
            var authPath = Path.Combine(codexHome, "auth.json");
            if (!File.Exists(authPath)) return false;

            using var doc = JsonDocument.Parse(File.ReadAllText(authPath));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            if (root.TryGetProperty("OPENAI_API_KEY", out var keyEl) &&
                keyEl.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(keyEl.GetString()))
            {
                return true;
            }

            if (root.TryGetProperty("tokens", out var tokens) && tokens.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "id_token", "access_token", "refresh_token" })
                {
                    if (tokens.TryGetProperty(name, out var value) &&
                        value.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(value.GetString()))
                    {
                        return true;
                    }
                }
            }
        }
        catch
        {
            // Corrupt or unreadable auth file: treat as not logged in
        }
        return false;
    }

    internal static string DescribeEnvironment()
    {
        var sb = new StringBuilder();
        var env = Environment.GetEnvironmentVariable("CODEX_HOME");
        var codexHome = ResolveCodexHome();
        sb.AppendLine($"CODEX_HOME env: {env ?? "(not set)"}");
        sb.AppendLine($"resolved codex dir: {codexHome} (exists={Directory.Exists(codexHome)})");
        sb.AppendLine($"logged in (auth.json): {(Directory.Exists(codexHome) && IsLoggedIn(codexHome))}");

        if (Directory.Exists(codexHome))
        {
            try
            {
                var entries = Directory.GetFileSystemEntries(codexHome)
                    .Select(p => Path.GetFileName(p) + (Directory.Exists(p) ? "/" : ""))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .Take(40)
                    .ToList();
                sb.AppendLine("entries: " + string.Join(", ", entries));
            }
            catch (Exception ex)
            {
                sb.AppendLine("entries failed: " + ex.Message);
            }

            var sessionsDir = Path.Combine(codexHome, "sessions");
            sb.AppendLine($"sessions dir: {sessionsDir} (exists={Directory.Exists(sessionsDir)})");
            if (Directory.Exists(sessionsDir))
            {
                try
                {
                    var files = Directory.EnumerateFiles(sessionsDir, "*.jsonl", SearchOption.AllDirectories)
                        .Select(f => new FileInfo(f))
                        .OrderByDescending(fi => fi.LastWriteTimeUtc)
                        .ToList();
                    sb.AppendLine($"jsonl count: {files.Count}");
                    foreach (var fi in files.Take(3))
                    {
                        sb.AppendLine($"  latest: {fi.FullName} ({fi.Length} bytes, {fi.LastWriteTime:yyyy-MM-dd HH:mm:ss})");
                    }

                    // 尝试解析最近会话，便于诊断 IDE 场景下是否读到额度（文件被占用/格式变化等）
                    foreach (var fi in files.Take(3))
                    {
                        var parsed = ParseSessionFile(fi.FullName);
                        sb.AppendLine("  parse " + Path.GetFileName(fi.FullName) + ": " +
                            (parsed is null
                                ? "no quota events"
                                : $"{(parsed.Value.IsRateLimit ? "rate_limits" : "token_count")} used={parsed.Value.Quota.Used} subs={parsed.Value.Quota.SubQuotas?.Count ?? 0}"));
                    }
                }
                catch (Exception ex)
                {
                    sb.AppendLine("sessions scan failed: " + ex.Message);
                }
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static QuotaInfo? ParseLatestCodexSessionQuota()
    {
        var sessionsDir = Path.Combine(ResolveCodexHome(), "sessions");
        if (!Directory.Exists(sessionsDir)) return null;

        List<FileInfo> recentFiles;
        try
        {
            recentFiles = Directory.EnumerateFiles(sessionsDir, "*.jsonl", SearchOption.AllDirectories)
                .Select(f => new FileInfo(f))
                .OrderByDescending(fi => fi.LastWriteTimeUtc)
                .Take(3)
                .ToList();
        }
        catch
        {
            return null;
        }
        if (recentFiles.Count == 0) return null;

        // 最近几个会话文件都看一下：新会话可能还没产生额度事件，数据在稍早的会话里
        QuotaInfo? tokenFallback = null;
        foreach (var file in recentFiles)
        {
            var result = ParseSessionFile(file.FullName);
            if (result is null) continue;
            if (result.Value.IsRateLimit) return result.Value.Quota;
            tokenFallback ??= result.Value.Quota;
        }

        return tokenFallback;
    }

    /// <summary>
    /// 解析单个会话文件。会话文件可能上百 MB 且正被 Codex（IDE 插件常驻进程）写入，
    /// 因此先以共享读写方式只读尾部 2MB 反向扫描；尾部没有可用事件时再回退整文件读取。
    /// </summary>
    private static (QuotaInfo Quota, bool IsRateLimit)? ParseSessionFile(string path)
    {
        var tail = ReadTail(path, 2 * 1024 * 1024);
        if (tail is not null)
        {
            var tailResult = ParseLines(tail);
            if (tailResult is not null) return tailResult;
        }

        string[] full;
        try
        {
            full = ReadAllLinesShared(path);
        }
        catch
        {
            return null;
        }
        return ParseLines(full);
    }

    /// <summary>以 FileShare.ReadWrite | FileShare.Delete 读取全部行，避免与 Codex 进程的写入冲突。</summary>
    private static string[] ReadAllLinesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return lines.ToArray();
    }

    /// <summary>读取文件末尾最多 maxBytes 字节；若从中间截断会丢弃第一行（可能不完整）。</summary>
    private static string[]? ReadTail(string path, int maxBytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = stream.Length;
            var start = size > maxBytes ? size - maxBytes : 0;
            if (start > 0) stream.Seek(start, SeekOrigin.Begin);

            using var reader = new StreamReader(stream, Encoding.UTF8);
            var text = reader.ReadToEnd();
            if (text.Length == 0) return null;

            var lines = text.Split('\n');
            // 从文件中间开始读时，第一行可能是不完整的一行，丢弃
            if (start <= 0) return lines;
            return lines.Length > 1 ? lines[1..] : Array.Empty<string>();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>反向扫描行，返回最近一条有效额度事件（rate_limits）或累计 token 兜底。</summary>
    private static (QuotaInfo Quota, bool IsRateLimit)? ParseLines(IReadOnlyList<string> lines)
    {
        QuotaInfo? fileTokenQuota = null;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (!line.Contains("rate_limits") && !line.Contains("token_count")) continue;

            try
            {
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
                    if (quota is not null) return (quota, true);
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
            catch
            {
                // Ignore malformed JSONL lines
            }
        }

        return fileTokenQuota is null ? null : (fileTokenQuota, false);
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
        // 周额度用具体日期（x月x日），5 小时窗口只显示时间
        var fmt = includeWeekday ? "M月d日 HH:mm" : "HH:mm";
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
        return ProcessProbe.EvaluateState(cnOnly, activeCpuThreshold: 5.0, stateKey: Id);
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
        return ProcessProbe.EvaluateState(processes, activeCpuThreshold: 5.0, stateKey: Id);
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
        return ProcessProbe.EvaluateState(processes, activeCpuThreshold: 2.0, stateKey: Id);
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
