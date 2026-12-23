import Foundation

struct ProcessMatch {
    let pid: Int32
    let cpuPercent: Double
    let command: String
}

enum ProcessProbe {
    /// 解析 ps 的累计 CPU 时间（格式 [[HH:]MM:]SS.ss）为秒
    private static func parseCPUTime(_ text: String) -> Double? {
        let parts = text.split(separator: ":").compactMap { Double($0) }
        guard !parts.isEmpty else { return nil }
        var seconds = 0.0
        for part in parts {
            seconds = seconds * 60 + part
        }
        return seconds
    }

    /// 采样一次所有进程的 pid、累计 CPU 秒数与命令行
    private static func snapshotProcessCPU() -> [Int32: (cpuSeconds: Double, command: String)] {
        let task = Process()
        task.executableURL = URL(fileURLWithPath: "/bin/ps")
        task.arguments = ["-axo", "pid=,time=,args="]

        let pipe = Pipe()
        task.standardOutput = pipe
        task.standardError = Pipe()

        do {
            try task.run()
            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            task.waitUntilExit()
            guard let output = String(data: data, encoding: .utf8) else { return [:] }

            var result: [Int32: (cpuSeconds: Double, command: String)] = [:]
            for line in output.split(separator: "\n") {
                let trimmed = line.trimmingCharacters(in: .whitespaces)
                let parts = trimmed.split(maxSplits: 2, omittingEmptySubsequences: true, whereSeparator: { $0.isWhitespace })
                guard parts.count == 3,
                      let pid = Int32(parts[0]),
                      let cpu = parseCPUTime(String(parts[1])) else {
                    continue
                }
                result[pid] = (cpu, String(parts[2]))
            }
            return result
        } catch {
            return [:]
        }
    }

    /// 通过两次采样累计 CPU 时间差计算瞬时 CPU 占用率（%）。
    /// ps 的 pcpu 是进程生命周期平均值，Electron 应用空闲时也可能长期 >2%，
    /// 因此改用瞬时采样，避免无对话时误报「任务运行中」。
    static func findProcesses(matching keywords: [String]) async -> [ProcessMatch] {
        await withCheckedContinuation { continuation in
            DispatchQueue.global(qos: .utility).async {
                let first = snapshotProcessCPU()
                let wallStart = Date()
                Thread.sleep(forTimeInterval: 0.25)
                let second = snapshotProcessCPU()
                let wallElapsed = Date().timeIntervalSince(wallStart)
                guard wallElapsed > 0 else {
                    continuation.resume(returning: [])
                    return
                }

                let lowerKeywords = keywords.map { $0.lowercased() }
                let coreCount = Double(max(ProcessInfo.processInfo.activeProcessorCount, 1))
                var matches: [ProcessMatch] = []

                for (pid, sample) in second {
                    let args = sample.command
                    let lowerArgs = args.lowercased()
                    // Skip grep/ps/TokenMonitor itself
                    if lowerArgs.contains("tokenmonitor") { continue }
                    guard lowerKeywords.contains(where: { lowerArgs.contains($0) }) else { continue }
                    let cpuDelta = sample.cpuSeconds - (first[pid]?.cpuSeconds ?? sample.cpuSeconds)
                    let cpuPercent = max(0, cpuDelta) / (wallElapsed * coreCount) * 100.0
                    matches.append(ProcessMatch(pid: pid, cpuPercent: cpuPercent, command: args))
                }

                continuation.resume(returning: matches)
            }
        }
    }

    /// 记录各工具上一次是否处于「运行中」，用于状态滞回
    private static var lastRunningState: [String: Bool] = [:]

    static func evaluateState(
        processes: [ProcessMatch],
        activeCpuThreshold: Double = 2.0,
        logRecentlyActive: Bool = false,
        stateKey: String? = nil
    ) -> (ToolTaskState, String?) {
        guard !processes.isEmpty else {
            if let key = stateKey { lastRunningState[key] = false }
            return (.notStarted, "未检测到进程")
        }

        let maxCpu = processes.map(\.cpuPercent).max() ?? 0
        // 主进程通常 PID 最小，固定展示它，避免字典遍历导致 PID 跳动
        let primaryPid = processes.map(\.pid).min() ?? 0
        // 滞回：进入「任务运行中」用较高阈值，退出用较低阈值，避免临界值来回跳
        let wasRunning = stateKey.flatMap { lastRunningState[$0] } ?? false
        let threshold = wasRunning ? activeCpuThreshold * 0.45 : activeCpuThreshold
        let isRunning = maxCpu >= threshold || logRecentlyActive
        if let key = stateKey { lastRunningState[key] = isRunning }

        if isRunning {
            return (.running, String(format: "PID %d · CPU %.1f%%", primaryPid, maxCpu))
        } else {
            return (.idle, String(format: "PID %d · 待命中 (%.1f%%)", primaryPid, maxCpu))
        }
    }

    static func runShellCommand(_ command: String, timeoutSeconds: TimeInterval = 5.0) async -> String? {
        await withCheckedContinuation { continuation in
            DispatchQueue.global(qos: .utility).async {
                let task = Process()
                task.executableURL = URL(fileURLWithPath: "/bin/zsh")
                task.arguments = ["-lc", command]

                let pipe = Pipe()
                task.standardOutput = pipe
                task.standardError = Pipe()

                do {
                    try task.run()
                    let deadline = Date().addingTimeInterval(timeoutSeconds)
                    while task.isRunning && Date() < deadline {
                        Thread.sleep(forTimeInterval: 0.05)
                    }
                    if task.isRunning {
                        task.terminate()
                        continuation.resume(returning: nil)
                        return
                    }
                    let data = pipe.fileHandleForReading.readDataToEndOfFile()
                    let output = String(data: data, encoding: .utf8)?.trimmingCharacters(in: .whitespacesAndNewlines)
                    continuation.resume(returning: output)
                } catch {
                    continuation.resume(returning: nil)
                }
            }
        }
    }
}
