using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using TokenMonitor.Providers;

namespace TokenMonitor.Services;

/// <summary>
/// 收集本机与额度采集相关的环境信息，生成诊断报告，方便用户反馈"读不到额度"时排查。
/// 报告只包含目录/文件名、命令输出与状态文案，不包含任何 API Key 或 token 内容。
/// </summary>
public static class Diagnostics
{
    public static string ReportPath => Path.Combine(CustomConfigProvider.ConfigRootDir, "diagnostics.txt");

    public static async Task<string> BuildReportAsync(MonitorStore store)
    {
        var sb = new StringBuilder();
        var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";

        sb.AppendLine("==== TokenMonitor Windows 诊断报告 ====");
        sb.AppendLine($"time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"app version: {version}");
        sb.AppendLine($"os: {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "x64" : "x86")})");
        sb.AppendLine($"culture: {System.Globalization.CultureInfo.CurrentUICulture.Name}");
        sb.AppendLine($"USERPROFILE: {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}");
        sb.AppendLine($"APPDATA: {Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)}");
        sb.AppendLine($"LOCALAPPDATA: {Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}");
        sb.AppendLine($"config dir: {CustomConfigProvider.ConfigRootDir}");
        sb.AppendLine($"CODEX_HOME: {Environment.GetEnvironmentVariable("CODEX_HOME") ?? "(not set)"}");
        var deepSeekEnv = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY");
        sb.AppendLine($"DEEPSEEK_API_KEY env: {(string.IsNullOrWhiteSpace(deepSeekEnv) ? "(not set)" : "(set)")}");
        sb.AppendLine();

        sb.AppendLine("==== 当前快照 ====");
        foreach (var snap in store.Snapshots)
        {
            sb.AppendLine($"[{snap.Id}] {snap.Name} | state={snap.TaskState} | {snap.TaskSummary}");
            if (snap.Quota is { } q)
            {
                sb.AppendLine($"  quota: unit={q.Unit} model={q.ModelName} used={q.Used} limit={q.Limit} remaining={q.Remaining} msg={q.StatusMessage}");
            }
            else
            {
                sb.AppendLine("  quota: (null)");
            }
        }
        sb.AppendLine();

        sb.AppendLine("==== Codex ====");
        sb.AppendLine(CodexProvider.DescribeEnvironment());
        sb.AppendLine();

        sb.AppendLine("==== Antigravity ====");
        sb.AppendLine(AntigravityProvider.DescribeLocalDir());
        try
        {
            var probe = await AntigravityProvider.ProbeAgyAsync();
            sb.AppendLine(probe.Diagnostic.TrimEnd());
        }
        catch (Exception ex)
        {
            sb.AppendLine("agy probe failed: " + ex.Message);
        }
        sb.AppendLine();

        sb.AppendLine("==== WorkBuddy ====");
        try
        {
            sb.AppendLine(WorkBuddyQuotaService.DescribeEnvironment());
        }
        catch (Exception ex)
        {
            sb.AppendLine("workbuddy probe failed: " + ex.Message);
        }
        sb.AppendLine();

        sb.AppendLine("==== DeepSeek ====");
        sb.AppendLine($"key file: {DeepSeekHarnessProvider.DeepSeekKeyFile} (exists={File.Exists(DeepSeekHarnessProvider.DeepSeekKeyFile)})");
        sb.AppendLine();

        sb.AppendLine("==== 进程快照 ====");
        try
        {
            var names = Process.GetProcesses()
                .Select(p =>
                {
                    try
                    {
                        return p.ProcessName;
                    }
                    catch
                    {
                        return null;
                    }
                    finally
                    {
                        p.Dispose();
                    }
                })
                .Where(n => n is not null)
                .Select(n => n!)
                .Where(n => n.Contains("antigravity", StringComparison.OrdinalIgnoreCase) ||
                            n.Contains("codex", StringComparison.OrdinalIgnoreCase) ||
                            n.Contains("workbuddy", StringComparison.OrdinalIgnoreCase) ||
                            n.Contains("deepseek", StringComparison.OrdinalIgnoreCase))
                .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(g => $"{g.Key} x{g.Count()}")
                .OrderBy(s => s, StringComparer.OrdinalIgnoreCase);
            sb.AppendLine(string.Join(", ", names));
        }
        catch (Exception ex)
        {
            sb.AppendLine("process scan failed: " + ex.Message);
        }

        return sb.ToString();
    }

    public static string Save(string report)
    {
        Directory.CreateDirectory(CustomConfigProvider.ConfigRootDir);
        File.WriteAllText(ReportPath, report, new UTF8Encoding(false));
        return ReportPath;
    }
}
