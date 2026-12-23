using System.IO;
using System.Text.Json;

namespace TokenMonitor.Services;

/// <summary>
/// 通过 DeepSeek Harness（dsh）本地会话投影缓存判断「是否有对话正在进行」。
/// LLM 对话大部分时间在等待 API 返回，本地 CPU 几乎为 0，
/// 因此会话状态字段比 CPU 占用更可靠。
/// </summary>
public static class DshSessionActivity
{
    /// <summary>返回是否有进行中的 turn / step；null 表示无法判断，调用方应回退到 CPU 判断。</summary>
    public static bool? IsWorking()
    {
        var cacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".dsh", "storages", "session_projcache", "sessions");
        if (!Directory.Exists(cacheDir)) return null;

        string[] files;
        try
        {
            files = Directory.GetFiles(cacheDir, "*.json");
        }
        catch
        {
            return null;
        }
        if (files.Length == 0) return null;

        var sawAny = false;
        foreach (var file in files)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (!doc.RootElement.TryGetProperty("record", out var record) ||
                    !record.TryGetProperty("rows", out var rows) ||
                    rows.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                sawAny = true;
                if (IsRowActive(rows)) return true;
            }
            catch
            {
                // 会话文件可能正在被写入，跳过单个文件
            }
        }
        return sawAny ? false : null;
    }

    private static bool IsRowActive(JsonElement rows)
    {
        if (rows.TryGetProperty("turnBoundary", out var turn) &&
            turn.TryGetProperty("val", out var turnVal))
        {
            // openTurnStartSeq 非 null：存在未结束的对话轮次
            if (turnVal.TryGetProperty("openTurnStartSeq", out var openSeq) &&
                openSeq.ValueKind != JsonValueKind.Null)
            {
                return true;
            }
            // lastStepStartSeq > lastStepBoundary.seq：有尚未结束的 step
            if (turnVal.TryGetProperty("lastStepStartSeq", out var startSeq) &&
                startSeq.TryGetInt64(out var start) &&
                turnVal.TryGetProperty("lastStepBoundary", out var boundary) &&
                boundary.TryGetProperty("seq", out var boundarySeqEl) &&
                boundarySeqEl.TryGetInt64(out var boundarySeq) &&
                start > boundarySeq)
            {
                return true;
            }
        }

        if (rows.TryGetProperty("approvalState", out var approval) &&
            approval.TryGetProperty("val", out var approvalVal) &&
            approvalVal.TryGetProperty("turnOpen", out var turnOpen))
        {
            if (turnOpen.ValueKind == JsonValueKind.True) return true;
            if (turnOpen.ValueKind == JsonValueKind.Number && turnOpen.TryGetInt32(out var n) && n != 0)
                return true;
        }

        if (rows.TryGetProperty("sessionStats", out var stats) &&
            stats.TryGetProperty("val", out var statsVal))
        {
            if (statsVal.TryGetProperty("openStep", out var openStep) &&
                openStep.ValueKind != JsonValueKind.Null)
            {
                return true;
            }
            if (statsVal.TryGetProperty("pendingCalls", out var pending) &&
                pending.ValueKind == JsonValueKind.Object &&
                pending.EnumerateObject().Any())
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>综合状态：进程存在时优先以会话状态为准；不可判断时回退到 CPU 判断。</summary>
    public static (Models.ToolTaskState State, string? Summary) EvaluateState(
        List<ProcessMatch> processes,
        string stateKey,
        double cpuThreshold = 5.0)
    {
        if (processes.Count == 0)
        {
            return ProcessProbe.EvaluateState(processes, cpuThreshold, stateKey: stateKey);
        }

        var primaryPid = processes.Min(p => p.Pid);
        var working = IsWorking();
        if (working is { } isWorking)
        {
            return isWorking
                ? (Models.ToolTaskState.Running, $"PID {primaryPid} · 对话进行中")
                : (Models.ToolTaskState.Idle, $"PID {primaryPid} · 待命中");
        }
        return ProcessProbe.EvaluateState(processes, cpuThreshold, stateKey: stateKey);
    }
}
