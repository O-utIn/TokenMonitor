using System.IO;
using Microsoft.Data.Sqlite;

namespace TokenMonitor.Services;

/// <summary>
/// 通过 WorkBuddy 本地会话数据库判断「是否有对话正在进行」。
/// LLM 对话大部分时间在等待 API 返回，本地 CPU 几乎为 0，
/// 因此 sessions.status == "working" 比 CPU 占用更可靠。
/// </summary>
public static class WorkBuddySessionActivity
{
    /// <summary>返回是否存在进行中的会话；null 表示数据库不可读，调用方应回退到 CPU 判断。</summary>
    public static bool? IsWorking(WorkBuddyInstance instance)
    {
        foreach (var dir in WorkBuddyQuotaService.ConfigDirCandidates(instance))
        {
            var path = Path.Combine(dir, "workbuddy.db");
            if (!File.Exists(path)) continue;

            try
            {
                var csb = new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                    DefaultTimeout = 1
                };
                using var conn = new SqliteConnection(csb.ToString());
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT 1 FROM sessions WHERE status = 'working' AND (deleted_at IS NULL OR deleted_at = 0) LIMIT 1";
                return cmd.ExecuteScalar() is not null;
            }
            catch
            {
                // 数据库被占用或不可读时返回 null，由调用方回退 CPU 判断
                return null;
            }
        }
        return null;
    }

    /// <summary>综合状态：进程存在时优先以会话数据库为准；数据库不可读时回退到 CPU 判断。</summary>
    public static (Models.ToolTaskState State, string? Summary) EvaluateState(
        List<ProcessMatch> processes,
        WorkBuddyInstance instance,
        string stateKey,
        double cpuThreshold = 5.0)
    {
        if (processes.Count == 0)
        {
            return ProcessProbe.EvaluateState(processes, cpuThreshold, stateKey: stateKey);
        }

        var primaryPid = processes.Min(p => p.Pid);
        var working = IsWorking(instance);
        if (working is { } isWorking)
        {
            return isWorking
                ? (Models.ToolTaskState.Running, $"PID {primaryPid} · 对话进行中")
                : (Models.ToolTaskState.Idle, $"PID {primaryPid} · 待命中");
        }
        return ProcessProbe.EvaluateState(processes, cpuThreshold, stateKey: stateKey);
    }
}
