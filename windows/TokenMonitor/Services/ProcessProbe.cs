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

    public static (Models.ToolTaskState State, string? Summary) EvaluateState(
        List<ProcessMatch> processes,
        double activeCpuThreshold = 2.0,
        bool logRecentlyActive = false)
    {
        if (processes.Count == 0)
        {
            return logRecentlyActive
                ? (Models.ToolTaskState.Running, "检测到近期活动")
                : (Models.ToolTaskState.NotStarted, "未检测到运行进程");
        }

        var maxCpu = processes.Max(p => p.CpuPercent);
        if (maxCpu >= activeCpuThreshold || logRecentlyActive)
        {
            return (Models.ToolTaskState.Running, $"活跃进程 {processes.Count} 个 (CPU {maxCpu:F1}%)");
        }

        return (Models.ToolTaskState.Idle, $"进程待命中 ({processes.Count} 个)");
    }

    public static async Task<string?> RunShellCommandAsync(string command, double timeoutSeconds = 10.0)
    {
        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {command}",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            process.Start();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            var outputTask = process.StandardOutput.ReadToEndAsync(cts.Token);
            await process.WaitForExitAsync(cts.Token);
            var output = await outputTask;
            return string.IsNullOrWhiteSpace(output) ? null : output.Trim();
        }
        catch
        {
            return null;
        }
    }
}
