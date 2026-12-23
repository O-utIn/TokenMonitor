import Foundation

/// 通过 DeepSeek Harness（dsh）本地会话投影缓存判断「是否有对话正在进行」。
/// 与 WorkBuddy 同理：LLM 对话大部分时间在等待 API 返回，本地 CPU 几乎为 0，
/// 因此会话状态字段比 CPU 占用更可靠。
enum DshSessionActivity {
    /// 返回是否有进行中的 turn / step；nil 表示无法判断，调用方应回退到 CPU 判断。
    static func isWorking() -> Bool? {
        let cacheDir = NSHomeDirectory() + "/.dsh/storages/session_projcache/sessions"
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: cacheDir) else {
            return nil
        }
        let files = names.filter { ($0 as NSString).pathExtension == "json" }
        guard !files.isEmpty else { return nil }

        var sawAny = false
        for name in files {
            let url = URL(fileURLWithPath: cacheDir).appendingPathComponent(name)
            guard let data = try? Data(contentsOf: url),
                  let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let record = obj["record"] as? [String: Any],
                  let rows = record["rows"] as? [String: Any] else {
                continue
            }
            sawAny = true
            if isRowActive(rows) { return true }
        }
        return sawAny ? false : nil
    }

    private static func isRowActive(_ rows: [String: Any]) -> Bool {
        // turnBoundary.openTurnStartSeq 非 null：存在未结束的对话轮次
        // 或 lastStepStartSeq 大于 lastStepBoundary.seq：有尚未结束的 step
        if let turn = rows["turnBoundary"] as? [String: Any],
           let val = turn["val"] as? [String: Any] {
            if val["openTurnStartSeq"] is NSNumber { return true }
            if let stepStart = (val["lastStepStartSeq"] as? NSNumber)?.intValue,
               let boundary = val["lastStepBoundary"] as? [String: Any],
               let boundarySeq = (boundary["seq"] as? NSNumber)?.intValue,
               stepStart > boundarySeq {
                return true
            }
        }
        // approvalState.turnOpen：turn 处于打开状态（可能为 Bool 或 0/1 数字）
        if let approval = rows["approvalState"] as? [String: Any],
           let val = approval["val"] as? [String: Any] {
            if let flag = val["turnOpen"] as? Bool, flag { return true }
            if let num = val["turnOpen"] as? NSNumber, num.boolValue { return true }
        }
        // sessionStats.openStep 非 null 或 pendingCalls 非空：有执行中的步骤 / 待调用工具
        if let stats = rows["sessionStats"] as? [String: Any],
           let val = stats["val"] as? [String: Any] {
            // JSON null 会被解析为 NSNull，需排除
            if let openStep = val["openStep"], !(openStep is NSNull) { return true }
            if let pending = val["pendingCalls"] as? [String: Any], !pending.isEmpty { return true }
        }
        return false
    }

    /// 综合状态：进程存在时优先以会话状态为准；不可判断时回退到 CPU 判断。
    static func evaluateState(
        processes: [ProcessMatch],
        stateKey: String,
        cpuThreshold: Double = 5.0
    ) -> (ToolTaskState, String?) {
        guard !processes.isEmpty else {
            return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: cpuThreshold, stateKey: stateKey)
        }
        let primaryPid = processes.map(\.pid).min() ?? 0
        if let working = isWorking() {
            return working
                ? (.running, String(format: "PID %d · 对话进行中", primaryPid))
                : (.idle, String(format: "PID %d · 待命中", primaryPid))
        }
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: cpuThreshold, stateKey: stateKey)
    }
}
