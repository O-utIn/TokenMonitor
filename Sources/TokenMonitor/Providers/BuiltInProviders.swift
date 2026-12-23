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
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: 3.0, logRecentlyActive: logActive, stateKey: id)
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
                    // 周额度用具体日期（x月x日），其余窗口保留星期
                    df.dateFormat = window == "weekly" ? "M月d日 HH:mm" : "E HH:mm"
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
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: 2.0, stateKey: id)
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

        let codexDir = Self.codexHomeDir()
        let fm = FileManager.default
        let message: String
        if !fm.fileExists(atPath: codexDir) {
            message = "未检测到 ~/.codex"
        } else if !Self.isLoggedIn(codexDir: codexDir) {
            message = "Codex 未登录，请先运行 codex login"
        } else if !fm.fileExists(atPath: codexDir + "/sessions") {
            message = "已配置 (~/.codex)，未找到 sessions 目录"
        } else {
            message = "已配置 (~/.codex)，暂无会话用量"
        }
        return QuotaInfo(
            used: nil,
            limit: nil,
            remaining: nil,
            unit: .tokens,
            modelName: "OpenAI Codex",
            resetDescription: nil,
            statusMessage: message,
            lastUpdated: Date()
        )
    }

    /// Codex 数据目录：优先 CODEX_HOME 环境变量，否则 ~/.codex。
    private static func codexHomeDir() -> String {
        if let env = ProcessInfo.processInfo.environment["CODEX_HOME"]?.trimmingCharacters(in: .whitespacesAndNewlines),
           !env.isEmpty {
            return env
        }
        return NSHomeDirectory() + "/.codex"
    }

    /// 通过 ~/.codex/auth.json 判断是否已登录（存在 API Key 或任一 OAuth token）。
    private static func isLoggedIn(codexDir: String) -> Bool {
        let authPath = codexDir + "/auth.json"
        guard let data = FileManager.default.contents(atPath: authPath),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return false
        }
        if let apiKey = json["OPENAI_API_KEY"] as? String, !apiKey.isEmpty {
            return true
        }
        if let tokens = json["tokens"] as? [String: Any] {
            for key in ["id_token", "access_token", "refresh_token"] {
                if let value = tokens[key] as? String, !value.isEmpty {
                    return true
                }
            }
        }
        return false
    }

    private static func parseLatestCodexSessionQuota() -> QuotaInfo? {
        let sessionsDir = codexHomeDir() + "/sessions"
        let fm = FileManager.default
        guard let enumerator = fm.enumerator(atPath: sessionsDir) else { return nil }

        var files: [(path: String, modDate: Date)] = []
        while let relPath = enumerator.nextObject() as? String {
            guard relPath.hasSuffix(".jsonl") else { continue }
            let fullPath = sessionsDir + "/" + relPath
            if let attrs = try? fm.attributesOfItem(atPath: fullPath),
               let modDate = attrs[.modificationDate] as? Date {
                files.append((fullPath, modDate))
            }
        }
        files.sort { $0.modDate > $1.modDate }

        // 最近几个会话文件都看一下：新会话可能还没产生额度事件，数据在稍早的会话里
        var tokenFallback: QuotaInfo?
        for file in files.prefix(3) {
            guard let result = Self.parseSessionFile(path: file.path) else { continue }
            if result.isRateLimit { return result.quota }
            if tokenFallback == nil { tokenFallback = result.quota }
        }

        return tokenFallback
    }

    /// 解析单个会话文件。会话文件可能上百 MB 且正被 Codex 进程写入，
    /// 因此先只读尾部 2MB 反向扫描；尾部没有可用事件时再回退整文件读取。
    private static func parseSessionFile(path: String) -> (quota: QuotaInfo, isRateLimit: Bool)? {
        if let tail = Self.readTail(ofFile: path, maxBytes: 2 * 1024 * 1024),
           let result = Self.parseLines(Array(tail.split(separator: "\n"))) {
            return result
        }
        guard let full = try? String(contentsOfFile: path, encoding: .utf8) else { return nil }
        return Self.parseLines(Array(full.split(separator: "\n")))
    }

    /// 读取文件末尾最多 maxBytes 字节；若从中间截断会丢弃第一行（可能不完整）。
    private static func readTail(ofFile path: String, maxBytes: Int) -> String? {
        guard let handle = FileHandle(forReadingAtPath: path) else { return nil }
        defer { try? handle.close() }

        let size = (try? handle.seekToEnd()) ?? 0
        let start = size > UInt64(maxBytes) ? size - UInt64(maxBytes) : 0
        try? handle.seek(toOffset: start)
        guard let data = try? handle.readToEnd(), !data.isEmpty else { return nil }

        var text = String(decoding: data, as: UTF8.self)
        if start > 0, let newline = text.firstIndex(of: "\n") {
            text = String(text[text.index(after: newline)...])
        }
        return text
    }

    /// 反向扫描行，返回最近一条有效额度事件（rate_limits）或累计 token 兜底。
    private static func parseLines(_ lines: [Substring]) -> (quota: QuotaInfo, isRateLimit: Bool)? {
        var fileTokenQuota: QuotaInfo?
        for line in lines.reversed() {
            guard line.contains("rate_limits") || line.contains("token_count"),
                  let data = line.data(using: .utf8),
                  let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                continue
            }

            let payload = (json["payload"] as? [String: Any]) ?? json

            // 限额用尽时 Codex 会追加 primary/secondary 为 null 的事件（limit_id = "premium"），
            // 这类事件没有额度数据，跳过并继续向前查找最近一条有效事件。
            if let rateLimits = payload["rate_limits"] as? [String: Any],
               let quota = Self.quotaFromRateLimits(rateLimits) {
                return (quota, true)
            }

            if fileTokenQuota == nil,
               let info = payload["info"] as? [String: Any],
               let totalUsage = info["total_token_usage"] as? [String: Any],
               let totalTokens = totalUsage["total_tokens"] as? Double {
                fileTokenQuota = QuotaInfo(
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

        guard let tokenQuota = fileTokenQuota else { return nil }
        return (tokenQuota, false)
    }

    /// 从一条 rate_limits 事件生成额度信息；缺少有效 primary 数据时返回 nil。
    private static func quotaFromRateLimits(_ rateLimits: [String: Any]) -> QuotaInfo? {
        guard let primary = rateLimits["primary"] as? [String: Any],
              let usedPercent = primary["used_percent"] as? Double else {
            return nil
        }

        let primaryWindow = Self.makeQuotaWindow(
            label: "5小时额度",
            usedPercent: usedPercent,
            resetsAt: primary["resets_at"] as? Double,
            includeWeekday: false
        )
        var subQuotas: [SubQuotaInfo] = [primaryWindow]

        if let secondary = rateLimits["secondary"] as? [String: Any],
           let secUsed = secondary["used_percent"] as? Double {
            subQuotas.append(
                Self.makeQuotaWindow(
                    label: "周额度",
                    usedPercent: secUsed,
                    resetsAt: secondary["resets_at"] as? Double,
                    includeWeekday: true
                )
            )
        }

        return QuotaInfo(
            used: usedPercent,
            limit: 100.0,
            remaining: primaryWindow.remainingPercent,
            unit: .percentage,
            modelName: "OpenAI Codex",
            resetDescription: primaryWindow.resetDescription,
            statusMessage: nil,
            subQuotas: subQuotas,
            lastUpdated: Date()
        )
    }

    /// 生成单个额度窗口。重置时间已过说明窗口已刷新，按 100% 剩余处理，
    /// 避免在下一次会话事件产生前一直停留在旧的 0%。
    private static func makeQuotaWindow(
        label: String,
        usedPercent: Double,
        resetsAt: Double?,
        includeWeekday: Bool
    ) -> SubQuotaInfo {
        if let resetsAt {
            let resetDate = Date(timeIntervalSince1970: resetsAt)
            if resetDate <= Date() {
                return SubQuotaInfo(label: label, remainingPercent: 100.0, resetDescription: "已重置")
            }
            return SubQuotaInfo(
                label: label,
                remainingPercent: max(100.0 - usedPercent, 0.0),
                resetDescription: Self.formatResetTime(resetDate, includeWeekday: includeWeekday)
            )
        }
        return SubQuotaInfo(
            label: label,
            remainingPercent: max(100.0 - usedPercent, 0.0),
            resetDescription: nil
        )
    }

    private static func formatResetTime(_ resetDate: Date, includeWeekday: Bool = false) -> String? {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "zh_CN")
        // 周额度用具体日期（x月x日），5 小时窗口只显示时间
        formatter.dateFormat = includeWeekday ? "M月d日 HH:mm" : "HH:mm"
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
        return WorkBuddySessionActivity.evaluateState(processes: cnOnly, instance: .cn, stateKey: id)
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
        return ProcessProbe.evaluateState(processes: processes, activeCpuThreshold: 5.0, stateKey: id)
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
        return WorkBuddySessionActivity.evaluateState(processes: processes, instance: .ai, stateKey: id)
    }

    func fetchQuota() async -> QuotaInfo? {
        await resolver.fetchQuota()
    }
}
