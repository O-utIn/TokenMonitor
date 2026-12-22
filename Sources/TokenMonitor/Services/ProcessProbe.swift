import Foundation

struct ProcessMatch {
    let pid: Int32
    let cpuPercent: Double
    let command: String
}

enum ProcessProbe {
    /// Inspect running processes matching any of the given case-insensitive keywords.
    static func findProcesses(matching keywords: [String]) async -> [ProcessMatch] {
        await withCheckedContinuation { continuation in
            DispatchQueue.global(qos: .utility).async {
                let task = Process()
                task.executableURL = URL(fileURLWithPath: "/bin/ps")
                task.arguments = ["-axo", "pid=,pcpu=,args="]

                let pipe = Pipe()
                task.standardOutput = pipe
                task.standardError = Pipe()

                do {
                    try task.run()
                    let data = pipe.fileHandleForReading.readDataToEndOfFile()
                    task.waitUntilExit()

                    guard let output = String(data: data, encoding: .utf8) else {
                        continuation.resume(returning: [])
                        return
                    }

                    let lowerKeywords = keywords.map { $0.lowercased() }
                    var matches: [ProcessMatch] = []

                    for line in output.split(separator: "\n") {
                        let trimmed = line.trimmingCharacters(in: .whitespaces)
                        let parts = trimmed.split(maxSplits: 2, omittingEmptySubsequences: true, whereSeparator: { $0.isWhitespace })
                        guard parts.count == 3,
                              let pid = Int32(parts[0]),
                              let cpu = Double(parts[1]) else {
                            continue
                        }
                        let args = String(parts[2])
                        let lowerArgs = args.lowercased()
                        // Skip grep/ps/TokenMonitor itself
                        if lowerArgs.contains("tokenmonitor") { continue }
                        if lowerKeywords.contains(where: { lowerArgs.contains($0) }) {
                            matches.append(ProcessMatch(pid: pid, cpuPercent: cpu, command: args))
                        }
                    }

                    continuation.resume(returning: matches)
                } catch {
                    continuation.resume(returning: [])
                }
            }
        }
    }

    static func evaluateState(
        processes: [ProcessMatch],
        activeCpuThreshold: Double = 2.0,
        logRecentlyActive: Bool = false
    ) -> (ToolTaskState, String?) {
        guard !processes.isEmpty else {
            return (.notStarted, "未检测到进程")
        }

        let maxCpu = processes.map(\.cpuPercent).max() ?? 0
        let primaryPid = processes.first?.pid ?? 0

        if maxCpu >= activeCpuThreshold || logRecentlyActive {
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
