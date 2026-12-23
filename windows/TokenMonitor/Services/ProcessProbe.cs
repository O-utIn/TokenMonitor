using System.Diagnostics;

namespace TokenMonitor.Services;

public sealed record ProcessMatch(int Pid, string Name, double CpuPercent);

public static class ProcessProbe
{
    public static async Task<List<ProcessMatch>> FindProcessesAsync(IEnumerable<string> keywords)
    {
        var keywordList = keywords
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.ToLowerInvariant())
            .ToList();

        if (keywordList.Count == 0)
        {
            return [];
        }

        return await Task.Run(() =>
        {
            var matches = new List<ProcessMatch>();
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    var name = proc.ProcessName;
                    var lower = name.ToLowerInvariant();
                    if (!keywordList.Any(lower.Contains))
                    {
                        continue;
                    }

                    // Lightweight CPU estimate using TotalProcessorTime
                    double cpuPercent = 0;
                    try
                    {
                        var startCpu = proc.TotalProcessorTime;
                        var startTime = DateTime.UtcNow;
                        Thread.Sleep(80);
                        proc.Refresh();
                        var endCpu = proc.TotalProcessorTime;
                        var endTime = DateTime.UtcNow;
                        var elapsedMs = (endTime - startTime).TotalMilliseconds;
                        if (elapsedMs > 0)
                        {
                            var cpuUsedMs = (endCpu - startCpu).TotalMilliseconds;
                            cpuPercent = (cpuUsedMs / (Environment.ProcessorCount * elapsedMs)) * 100.0;
                        }
                    }
                    catch
                    {
                        // Access denied or process exited; treat as 0% CPU
                    }

                    matches.Add(new ProcessMatch(proc.Id, name, cpuPercent));
                }
                catch
                {
                    // Ignore inaccessible processes
                }
                finally
                {
                    proc.Dispose();
                }
            }

            return matches;
        });
    }

    /// <summary>记录各工具上一次是否处于「运行中」，用于状态滞回</summary>
    private static readonly Dictionary<string, bool> LastRunningState = new(StringComparer.Ordinal);

    public static (Models.ToolTaskState State, string? Summary) EvaluateState(
        List<ProcessMatch> processes,
        double activeCpuThreshold = 2.0,
        bool logRecentlyActive = false,
        string? stateKey = null)
    {
        if (processes.Count == 0)
        {
            if (stateKey is not null) LastRunningState[stateKey] = false;
            return logRecentlyActive
                ? (Models.ToolTaskState.Running, "检测到近期活动")
                : (Models.ToolTaskState.NotStarted, "未检测到运行进程");
        }

        var maxCpu = processes.Max(p => p.CpuPercent);
        // 滞回：进入「任务运行中」用较高阈值，退出用较低阈值，避免临界值来回跳
        var wasRunning = stateKey is not null && LastRunningState.TryGetValue(stateKey, out var prev) && prev;
        var threshold = wasRunning ? activeCpuThreshold * 0.45 : activeCpuThreshold;
        var isRunning = maxCpu >= threshold || logRecentlyActive;
        if (stateKey is not null) LastRunningState[stateKey] = isRunning;

        if (isRunning)
        {
            return (Models.ToolTaskState.Running, $"活跃进程 {processes.Count} 个 (CPU {maxCpu:F1}%)");
        }

        return (Models.ToolTaskState.Idle, $"进程待命中 ({processes.Count} 个)");
    }

    public static async Task<string?> RunShellCommandAsync(string command, double timeoutSeconds = 10.0)
    {
        var result = await RunShellCommandDetailedAsync(command, timeoutSeconds);
        return string.IsNullOrWhiteSpace(result.StdOut) ? null : result.StdOut.Trim();
    }

    /// <summary>通过 cmd.exe /c 执行命令，返回标准输出、标准错误与退出码（超时会杀掉子进程）。</summary>
    public static Task<(string? StdOut, string? StdErr, int ExitCode)> RunShellCommandDetailedAsync(
        string command, double timeoutSeconds = 10.0, bool utf8Output = false)
    {
        return RunProcessAsync("cmd.exe", $"/c {command}", timeoutSeconds, utf8Output);
    }

    /// <summary>直接启动可执行文件（不经过 shell），避免路径带空格时的引号问题。</summary>
    public static async Task<(string? StdOut, string? StdErr, int ExitCode)> RunProcessAsync(
        string fileName, string arguments, double timeoutSeconds = 10.0, bool utf8Output = false)
    {
        try
        {
            using var process = new Process();
            var startInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            if (utf8Output)
            {
                startInfo.StandardOutputEncoding = System.Text.Encoding.UTF8;
                startInfo.StandardErrorEncoding = System.Text.Encoding.UTF8;
            }
            process.StartInfo = startInfo;

            process.Start();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            var outputTask = process.StandardOutput.ReadToEndAsync(cts.Token);
            var errorTask = process.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await process.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Ignore kill errors
                }
            }

            var output = await SafeAwait(outputTask);
            var error = await SafeAwait(errorTask);
            var exitCode = -1;
            try
            {
                if (process.HasExited) exitCode = process.ExitCode;
            }
            catch
            {
                // Ignore exit code errors
            }

            return (
                string.IsNullOrWhiteSpace(output) ? null : output.Trim(),
                string.IsNullOrWhiteSpace(error) ? null : error.Trim(),
                exitCode
            );
        }
        catch
        {
            return (null, null, -1);
        }
    }

    private static async Task<string> SafeAwait(Task<string> task)
    {
        try
        {
            return await task;
        }
        catch
        {
            return string.Empty;
        }
    }
}
