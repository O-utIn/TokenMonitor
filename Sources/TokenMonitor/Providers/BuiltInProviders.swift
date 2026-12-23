import Foundation
import SwiftUI

final class AntigravityProvider: ToolProvider {
    let id = "antigravity"
    let displayName = "Antigravity"
    let iconName = "sparkles"
    let accentColor = Color(hex: "4285F4")
    private var lastValidQuota: QuotaInfo?

    func fetchStatus() async -> (ToolTaskState, String?) {
        let processes = await ProcessProbe.findProcesses(matching: ["antigravity", "Antigravity"])
        let logActive = Self.isRecentlyModified(path: NSHomeDirectory() + "/.gemini/antigravity", withinSeconds: 15)
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: 3.0, logRecentlyActive: logActive)
    }

    func fetchQuota() async -> QuotaInfo? {
        let cachePath = NSHomeDirectory() + "/.config/tokenmonitor/antigravity_quota.json"
        if let cached = CustomConfigProvider.readQuotaFile(at: cachePath) {
            lastValidQuota = cached
            return cached
        }

        // Query `agy usage --json` across common install paths
        let agyCandidates = [
            NSHomeDirectory() + "/.local/bin/agy",
            "/opt/homebrew/bin/agy",
            "/usr/local/bin/agy"
        ]
        if let agyPath = agyCandidates.first(where: { FileManager.default.isExecutableFile(atPath: $0) }),
           let output = await ProcessProbe.runShellCommand("\"\(agyPath)\" usage --json 2>/dev/null", timeoutSeconds: 12.0),
           let parsed = Self.parseAgyUsageJSON(output) {
            lastValidQuota = parsed
            Self.saveLastQuotaCache(parsed)
            return parsed
        }

        if let lastValidQuota {
            return lastValidQuota
        }

        if let diskCached = Self.loadLastQuotaCache() {
            lastValidQuota = diskCached
            return diskCached
        }

        let hasLocalDir = FileManager.default.fileExists(atPath: NSHomeDirectory() + "/.gemini/antigravity")
        return QuotaInfo(
            used: nil,
            limit: nil,
            remaining: nil,
            unit: .tokens,
            modelName: "Gemini / Claude",
            resetDescription: nil,
            statusMessage: hasLocalDir ? "正在获取额度..." : "未检测到 ~/.gemini/antigravity",
            lastUpdated: Date()
        )
    }

    private static func isRecentlyModified(path: String, withinSeconds: TimeInterval) -> Bool {
        guard let attrs = try? FileManager.default.attributesOfItem(atPath: path),
              let modDate = attrs[.modificationDate] as? Date else {
            return false
        }
        return Date().timeIntervalSince(modDate) < withinSeconds
    }

    private static let lastQuotaCachePath = NSHomeDirectory() + "/.config/tokenmonitor/antigravity_last_quota.json"

    private static func saveLastQuotaCache(_ info: QuotaInfo) {
        let dir = (lastQuotaCachePath as NSString).deletingLastPathComponent
        try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(info) {
            try? data.write(to: URL(fileURLWithPath: lastQuotaCachePath), options: .atomic)
        }
    }

    private static func loadLastQuotaCache() -> QuotaInfo? {
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: lastQuotaCachePath)),
              let info = try? JSONDecoder().decode(QuotaInfo.self, from: data) else {
            return nil
        }
        return info
    }

    private static func parseAgyUsageJSON(_ output: String) -> QuotaInfo? {
        guard let data = output.data(using: .utf8),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let command = json["command"] as? [String: Any],
              let cmdData = command["data"] as? [String: Any],
              let groups = cmdData["groups"] as? [[String: Any]] else {
            return nil
        }

        let isoFormatter = ISO8601DateFormatter()
        var subQuotas: [SubQuotaInfo] = []

        for group in groups {
            let groupName = (group["name"] as? String) ?? "Antigravity"
            guard let buckets = group["buckets"] as? [[String: Any]] else { continue }
            for bucket in buckets {
                guard let fraction = bucket["remaining_fraction"] as? Double else { continue }
                let remainingPct = min(max(fraction * 100.0, 0.0), 100.0)
                let window = (bucket["window"] as? String) ?? ""
                let label = window == "weekly" ? "周额度 (\(groupName))" : "周期额度 (\(groupName))"

                var resetDesc: String? = nil
                if let resetStr = bucket["reset_time"] as? String,
                   let resetDate = isoFormatter.date(from: resetStr) {
                    let df = DateFormatter()
                    df.locale = Locale(identifier: "zh_CN")
                    df.dateFormat = "E HH:mm"
                    resetDesc = "重置 \(df.string(from: resetDate))"
                }

                subQuotas.append(
                    SubQuotaInfo(
                        label: label,
                        remainingPercent: remainingPct,
                        resetDescription: resetDesc
                    )
                )
            }
        }

        guard !subQuotas.isEmpty else { return nil }
        return QuotaInfo(
            used: nil,
            limit: 100.0,
            remaining: subQuotas.first?.remainingPercent,
            unit: .percentage,
            modelName: "Gemini / Claude",
            resetDescription: subQuotas.first?.resetDescription,
            statusMessage: nil,
            subQuotas: subQuotas,
            lastUpdated: Date()
        )
    }
}

final class CodexProvider: ToolProvider {
    let id = "codex"
    let displayName = "Codex"
    let iconName = "terminal.fill"
    let accentColor = Color(hex: "10A37F")

    func fetchStatus() async -> (ToolTaskState, String?) {
        let processes = await ProcessProbe.findProcesses(matching: ["codex"])
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: 2.0)
    }

    func fetchQuota() async -> QuotaInfo? {
        let cachePath = NSHomeDirectory() + "/.config/tokenmonitor/codex_quota.json"
        if let cached = CustomConfigProvider.readQuotaFile(at: cachePath) {
            return cached
        }

        // Parse latest Codex session JSONL in ~/.codex/sessions for rate_limits / token_count
        if let sessionQuota = Self.parseLatestCodexSessionQuota() {
            return sessionQuota
        }

        let codexDir = NSHomeDirectory() + "/.codex"
        let hasConfig = FileManager.default.fileExists(atPath: codexDir)
        return QuotaInfo(
            used: nil,
            limit: nil,
            remaining: nil,
            unit: .tokens,
            modelName: "OpenAI Codex",
            resetDescription: nil,
            statusMessage: hasConfig ? "已配置 (~/.codex)，暂无会话用量" : "未检测到 ~/.codex",
            lastUpdated: Date()
        )
    }

    private static func parseLatestCodexSessionQuota() -> QuotaInfo? {
        let sessionsDir = NSHomeDirectory() + "/.codex/sessions"
        let fm = FileManager.default
        guard let enumerator = fm.enumerator(atPath: sessionsDir) else { return nil }

        var latestFile: String?
        var latestDate: Date = .distantPast

        while let relPath = enumerator.nextObject() as? String {
            guard relPath.hasSuffix(".jsonl") else { continue }
            let fullPath = sessionsDir + "/" + relPath
            if let attrs = try? fm.attributesOfItem(atPath: fullPath),
               let modDate = attrs[.modificationDate] as? Date,
               modDate > latestDate {
                latestDate = modDate
                latestFile = fullPath
            }
        }

        guard let file = latestFile,
              let content = try? String(contentsOfFile: file, encoding: .utf8) else {
            return nil
        }

        // Scan lines in reverse for the latest token_count / rate_limits event
        for line in content.split(separator: "\n").reversed() {
            guard line.contains("rate_limits") || line.contains("token_count"),
                  let data = line.data(using: .utf8),
                  let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                continue
            }

            let payload = (json["payload"] as? [String: Any]) ?? json
            if let rateLimits = payload["rate_limits"] as? [String: Any],
               let primary = rateLimits["primary"] as? [String: Any],
               let usedPercent = primary["used_percent"] as? Double {
                let remainingPercent = max(100.0 - usedPercent, 0.0)
                let primaryReset = Self.formatResetTime(primary["resets_at"] as? Double)

                var subQuotas: [SubQuotaInfo] = [
                    SubQuotaInfo(
                        label: "5小时额度",
                        remainingPercent: remainingPercent,
                        resetDescription: primaryReset
                    )
                ]

                if let secondary = rateLimits["secondary"] as? [String: Any],
                   let secUsed = secondary["used_percent"] as? Double {
                    let secRemaining = max(100.0 - secUsed, 0.0)
                    let secReset = Self.formatResetTime(secondary["resets_at"] as? Double, includeWeekday: true)
                    subQuotas.append(
                        SubQuotaInfo(
                            label: "周额度",
                            remainingPercent: secRemaining,
                            resetDescription: secReset
                        )
                    )
                }

                return QuotaInfo(
                    used: usedPercent,
                    limit: 100.0,
                    remaining: remainingPercent,
                    unit: .percentage,
                    modelName: "OpenAI Codex",
                    resetDescription: primaryReset,
                    statusMessage: nil,
                    subQuotas: subQuotas,
                    lastUpdated: Date()
                )
            }

            if let info = payload["info"] as? [String: Any],
               let totalUsage = info["total_token_usage"] as? [String: Any],
               let totalTokens = totalUsage["total_tokens"] as? Double {
                return QuotaInfo(
                    used: totalTokens,
                    limit: nil,
                    remaining: nil,
                    unit: .tokens,
                    modelName: "OpenAI Codex",
                    resetDescription: nil,
                    statusMessage: nil,
                    lastUpdated: Date()
                )
            }
        }

        return nil
    }

    private static func formatResetTime(_ timestamp: Double?, includeWeekday: Bool = false) -> String? {
        guard let timestamp else { return nil }
        let resetDate = Date(timeIntervalSince1970: timestamp)
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "zh_CN")
        formatter.dateFormat = includeWeekday ? "E HH:mm" : "HH:mm"
        return "重置 \(formatter.string(from: resetDate))"
    }
}

/// WorkBuddy 两版共用的取数/回退逻辑：
/// 1. 手动覆盖文件（`~/.config/tokenmonitor/workbuddy_*_quota.json`）优先，保留原有能力；
/// 2. 经客户端本地 IPC（wbipc）实时读取积分额度；
/// 3. 拉不到数据时沿用上次成功值（内存 -> 磁盘缓存），不把界面清空成占位。
final class WorkBuddyQuotaResolver {
    let instance: WorkBuddyInstance
    private var lastValidQuota: QuotaInfo?

    init(instance: WorkBuddyInstance) {
        self.instance = instance
    }

    private var overridePaths: [String] {
        let base = NSHomeDirectory() + "/.config/tokenmonitor/"
        switch instance {
        case .cn: return [base + "workbuddy_cn_quota.json", base + "workbuddy_quota.json"]
        case .ai: return [base + "workbuddy_ai_quota.json"]
        }
    }

    func fetchQuota() async -> QuotaInfo? {
        for path in overridePaths {
            if let cached = CustomConfigProvider.readQuotaFile(at: path) {
                lastValidQuota = cached
                return cached
            }
        }

        let result = await WorkBuddyQuotaService.fetchQuota(instance: instance)
        if let quota = result.quota {
            lastValidQuota = quota
            WorkBuddyQuotaService.saveLastQuota(quota, for: instance)
            return quota
        }

        if let lastValidQuota {
            return lastValidQuota
        }
        if let diskCached = WorkBuddyQuotaService.loadLastQuota(for: instance) {
            lastValidQuota = diskCached
            return diskCached
        }

        return QuotaInfo(
            used: nil,
            limit: nil,
            remaining: nil,
            unit: .credits,
            modelName: instance.fallbackModelName,
            resetDescription: nil,
            statusMessage: result.failureReason ?? "等待 WorkBuddy 启动",
            subQuotas: nil,
            lastUpdated: Date()
        )
    }
}

final class WorkBuddyCNProvider: ToolProvider {
    let id = "workbuddy_cn"
    let displayName = "WorkBuddy (国内版)"
    let iconName = "person.crop.circle.badge.checkmark"
    let accentColor = Color(hex: "8B5CF6")
    private let resolver = WorkBuddyQuotaResolver(instance: .cn)

    func fetchStatus() async -> (ToolTaskState, String?) {
        let all = await ProcessProbe.findProcesses(matching: ["workbuddy", "WorkBuddy"])
        let cnOnly = all.filter { proc in
            let lower = proc.command.lowercased()
            return !lower.contains("workbuddy ai") && !lower.contains("workbuddy-ai") && !lower.contains("workbuddyai")
        }
        return ProcessProbe.evaluateState(processes: cnOnly, activeCpuThreshold: 2.0)
    }

    func fetchQuota() async -> QuotaInfo? {
        await resolver.fetchQuota()
    }
}

final class DeepSeekHarnessProvider: ToolProvider {
    let id = "deepseek_harness"
    let displayName = "DeepSeekHarness"
    let iconName = "cpu"
    let accentColor = Color(hex: "4F46E5")

    func fetchStatus() async -> (ToolTaskState, String?) {
        let processes = await ProcessProbe.findProcesses(matching: [
            "deepseek harness", "DeepSeek Harness", "deepseekharness", "deepseek-harness", "deepseek_harness", "DeepSeekHarness"
        ])
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: 2.0)
    }

    func fetchQuota() async -> QuotaInfo? {
        let cachePath = NSHomeDirectory() + "/.config/tokenmonitor/deepseek_quota.json"
        if let cached = CustomConfigProvider.readQuotaFile(at: cachePath) {
            return cached
        }

        if let apiKey = Self.resolveApiKey(),
           let balance = await Self.fetchDeepSeekBalance(apiKey: apiKey) {
            return balance
        }

        return QuotaInfo(
            used: nil,
            limit: nil,
            remaining: nil,
            unit: .usd,
            modelName: "DeepSeek",
            resetDescription: nil,
            statusMessage: "未配置 DEEPSEEK_API_KEY",
            lastUpdated: Date()
        )
    }

    static let deepSeekKeyFile = NSHomeDirectory() + "/.config/tokenmonitor/deepseek_api_key"

    static func loadDeepSeekApiKey() -> String {
        if let content = try? String(contentsOfFile: deepSeekKeyFile, encoding: .utf8) {
            return content.trimmingCharacters(in: .whitespacesAndNewlines)
        }
        return ""
    }

    static func saveDeepSeekApiKey(_ key: String) throws {
        let trimmed = key.trimmingCharacters(in: .whitespacesAndNewlines)
        let fm = FileManager.default
        let dir = (deepSeekKeyFile as NSString).deletingLastPathComponent
        if !fm.fileExists(atPath: dir) {
            try fm.createDirectory(atPath: dir, withIntermediateDirectories: true)
        }
        if trimmed.isEmpty {
            if fm.fileExists(atPath: deepSeekKeyFile) {
                try fm.removeItem(atPath: deepSeekKeyFile)
            }
        } else {
            try trimmed.write(toFile: deepSeekKeyFile, atomically: true, encoding: .utf8)
        }
    }

    private static func resolveApiKey() -> String? {
        if let envKey = ProcessInfo.processInfo.environment["DEEPSEEK_API_KEY"], !envKey.isEmpty {
            return envKey
        }
        let saved = loadDeepSeekApiKey()
        return saved.isEmpty ? nil : saved
    }

    private static func fetchDeepSeekBalance(apiKey: String) async -> QuotaInfo? {
        guard let url = URL(string: "https://api.deepseek.com/user/balance") else { return nil }
        var request = URLRequest(url: url)
        request.httpMethod = "GET"
        request.setValue("Bearer \(apiKey)", forHTTPHeaderField: "Authorization")
        request.timeoutInterval = 6.0

        do {
            let (data, response) = try await URLSession.shared.data(for: request)
            guard let http = response as? HTTPURLResponse, http.statusCode == 200,
                  let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let infos = json["balance_infos"] as? [[String: Any]],
                  let first = infos.first,
                  let totalStr = first["total_balance"] as? String,
                  let total = Double(totalStr) else {
                return nil
            }
            let currency = (first["currency"] as? String) ?? "CNY"
            let symbol = currency == "CNY" ? "¥" : "$"
            return QuotaInfo(
                used: nil,
                limit: nil,
                remaining: total,
                unit: .usd,
                modelName: "DeepSeek",
                resetDescription: nil,
                statusMessage: String(format: "账户余额 %@%.2f", symbol, total),
                lastUpdated: Date()
            )
        } catch {
            return nil
        }
    }
}

final class WorkBuddyAIProvider: ToolProvider {
    let id = "workbuddy_ai"
    let displayName = "WorkBuddy AI (海外版)"
    let iconName = "globe.asia.australia.fill"
    let accentColor = Color(hex: "06B6D4")
    private let resolver = WorkBuddyQuotaResolver(instance: .ai)

    func fetchStatus() async -> (ToolTaskState, String?) {
        let processes = await ProcessProbe.findProcesses(matching: ["workbuddy ai", "workbuddy-ai", "workbuddyai", "WorkBuddy AI"])
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: 2.0)
    }

    func fetchQuota() async -> QuotaInfo? {
        await resolver.fetchQuota()
    }
}
