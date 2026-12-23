import Foundation
import SQLite3

/// 通过 WorkBuddy 本地会话数据库判断「是否有对话正在进行」。
/// 相比 CPU 占用：LLM 对话大部分时间在等待 API 返回，本地 CPU 几乎为 0，
/// 因此 sessions.status == "working" 是更可靠的任务进行中信号。
enum WorkBuddySessionActivity {
    /// 返回指定版本是否存在进行中的会话；nil 表示数据库不可读，调用方应回退到 CPU 判断。
    static func isWorking(instance: WorkBuddyInstance) -> Bool? {
        let dbPath = NSHomeDirectory() + "/" + instance.configDirectoryName + "/workbuddy.db"
        guard FileManager.default.isReadableFile(atPath: dbPath) else { return nil }

        var db: OpaquePointer?
        guard sqlite3_open_v2(dbPath, &db, SQLITE_OPEN_READONLY, nil) == SQLITE_OK,
              let handle = db else {
            if let db { sqlite3_close(db) }
            return nil
        }
        defer { sqlite3_close(handle) }
        // 客户端可能正在写库，短暂等待写锁，避免直接失败
        sqlite3_busy_timeout(handle, 200)

        var stmt: OpaquePointer?
        let sql = "SELECT 1 FROM sessions WHERE status = 'working' AND (deleted_at IS NULL OR deleted_at = 0) LIMIT 1"
        guard sqlite3_prepare_v2(handle, sql, -1, &stmt, nil) == SQLITE_OK,
              let statement = stmt else {
            return nil
        }
        defer { sqlite3_finalize(statement) }

        let step = sqlite3_step(statement)
        guard step == SQLITE_ROW || step == SQLITE_DONE else { return nil }
        return step == SQLITE_ROW
    }

    /// 综合状态：进程存在时优先以会话数据库为准；数据库不可读时回退到 CPU 判断。
    static func evaluateState(
        processes: [ProcessMatch],
        instance: WorkBuddyInstance,
        stateKey: String,
        cpuThreshold: Double = 5.0
    ) -> (ToolTaskState, String?) {
        guard !processes.isEmpty else {
            return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: cpuThreshold, stateKey: stateKey)
        }
        let primaryPid = processes.map(\.pid).min() ?? 0
        if let working = isWorking(instance: instance) {
            return working
                ? (.running, String(format: "PID %d · 对话进行中", primaryPid))
                : (.idle, String(format: "PID %d · 待命中", primaryPid))
        }
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: cpuThreshold, stateKey: stateKey)
    }
}
