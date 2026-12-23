import Foundation
import SwiftUI

struct CustomProviderConfig: Codable, Identifiable, Equatable {
    var id: String
    var displayName: String
    var iconName: String?
    var accentHex: String?
    var processKeywords: [String]
    var activeCpuThreshold: Double?
    var quotaCommand: String?
    var quotaFile: String?
    var modelName: String?
}

struct QuotaPayload: Codable {
    let used: Double?
    let limit: Double?
    let remaining: Double?
    let unit: QuotaUnit?
    let modelName: String?
    let resetDescription: String?
    let statusMessage: String?
}

final class CustomConfigProvider: ToolProvider {
    let id: String
    let displayName: String
    let iconName: String
    let accentColor: Color
    private let config: CustomProviderConfig

    init(config: CustomProviderConfig) {
        self.config = config
        self.id = config.id
        self.displayName = config.displayName
        self.iconName = config.iconName ?? "cpu"
        self.accentColor = Color(hex: config.accentHex ?? "F59E0B")
    }

    func fetchStatus() async -> (ToolTaskState, String?) {
        let processes = await ProcessProbe.findProcesses(matching: config.processKeywords)
        return ProcessProbe.evaluateState(
            processes: processes,
            activeCpuThreshold: config.activeCpuThreshold ?? 2.0,
            stateKey: id
        )
    }

    func fetchQuota() async -> QuotaInfo? {
        if let cmd = config.quotaCommand, !cmd.isEmpty {
            if let output = await ProcessProbe.runShellCommand(cmd),
               let data = output.data(using: .utf8),
               let payload = try? JSONDecoder().decode(QuotaPayload.self, from: data) {
                return QuotaInfo(
                    used: payload.used,
                    limit: payload.limit,
                    remaining: payload.remaining,
                    unit: payload.unit ?? .tokens,
                    modelName: payload.modelName ?? config.modelName,
                    resetDescription: payload.resetDescription,
                    statusMessage: payload.statusMessage,
                    lastUpdated: Date()
                )
            }
        }

        if let filePath = config.quotaFile, !filePath.isEmpty {
            let expanded = (filePath as NSString).expandingTildeInPath
            if let info = Self.readQuotaFile(at: expanded) {
                return info
            }
        }

        return QuotaInfo(
            used: nil,
            limit: nil,
            remaining: nil,
            unit: .tokens,
            modelName: config.modelName,
            resetDescription: nil,
            statusMessage: "自定义插件已就绪",
            lastUpdated: Date()
        )
    }

    static func readQuotaFile(at path: String) -> QuotaInfo? {
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: path)),
              let payload = try? JSONDecoder().decode(QuotaPayload.self, from: data) else {
            return nil
        }
        return QuotaInfo(
            used: payload.used,
            limit: payload.limit,
            remaining: payload.remaining,
            unit: payload.unit ?? .tokens,
            modelName: payload.modelName,
            resetDescription: payload.resetDescription,
            statusMessage: payload.statusMessage,
            lastUpdated: Date()
        )
    }

    static let providersDir = NSHomeDirectory() + "/.config/tokenmonitor/providers"

    static func loadAllCustomConfigs() -> [CustomProviderConfig] {
        let dirPath = providersDir
        let fm = FileManager.default

        if !fm.fileExists(atPath: dirPath) {
            try? fm.createDirectory(atPath: dirPath, withIntermediateDirectories: true)
            let example = CustomProviderConfig(
                id: "opencode",
                displayName: "OpenCode",
                iconName: "chevron.left.forwardslash.chevron.right",
                accentHex: "EC4899",
                processKeywords: ["opencode"],
                activeCpuThreshold: 2.0,
                quotaCommand: nil,
                quotaFile: "~/.config/tokenmonitor/opencode_quota.json",
                modelName: "DeepSeek / Claude"
            )
            if let data = try? JSONEncoder().encode(example) {
                let examplePath = dirPath + "/opencode.example.json"
                try? data.write(to: URL(fileURLWithPath: examplePath))
            }
        }

        guard let files = try? fm.contentsOfDirectory(atPath: dirPath) else {
            return []
        }

        var configs: [CustomProviderConfig] = []
        for file in files.sorted() {
            guard file.hasSuffix(".json"), !file.hasSuffix(".example.json") else { continue }
            let fullPath = dirPath + "/" + file
            guard let data = try? Data(contentsOf: URL(fileURLWithPath: fullPath)),
                  let config = try? JSONDecoder().decode(CustomProviderConfig.self, from: data) else {
                continue
            }
            configs.append(config)
        }
        return configs
    }

    static func loadAllCustomProviders() -> [ToolProvider] {
        loadAllCustomConfigs().map { CustomConfigProvider(config: $0) }
    }

    static func saveCustomConfig(_ config: CustomProviderConfig) throws {
        let fm = FileManager.default
        if !fm.fileExists(atPath: providersDir) {
            try fm.createDirectory(atPath: providersDir, withIntermediateDirectories: true)
        }
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        let data = try encoder.encode(config)
        let safeId = config.id.replacingOccurrences(of: "/", with: "_")
        let filePath = providersDir + "/\(safeId).json"
        try data.write(to: URL(fileURLWithPath: filePath), options: .atomic)
    }

    static func deleteCustomConfig(id: String) throws {
        let fm = FileManager.default
        guard let files = try? fm.contentsOfDirectory(atPath: providersDir) else { return }
        for file in files where file.hasSuffix(".json") && !file.hasSuffix(".example.json") {
            let fullPath = providersDir + "/" + file
            if let data = try? Data(contentsOf: URL(fileURLWithPath: fullPath)),
               let config = try? JSONDecoder().decode(CustomProviderConfig.self, from: data),
               config.id == id {
                try fm.removeItem(atPath: fullPath)
            }
        }
    }

    static func testQuota(command: String?, file: String?, defaultModel: String?) async -> (QuotaInfo?, String) {
        if let cmd = command?.trimmingCharacters(in: .whitespacesAndNewlines), !cmd.isEmpty {
            guard let output = await ProcessProbe.runShellCommand(cmd) else {
                return (nil, "命令执行失败或无输出")
            }
            guard let data = output.data(using: .utf8),
                  let payload = try? JSONDecoder().decode(QuotaPayload.self, from: data) else {
                return (nil, "命令输出不是有效的 QuotaPayload JSON：\n\(output.prefix(200))")
            }
            let info = QuotaInfo(
                used: payload.used,
                limit: payload.limit,
                remaining: payload.remaining,
                unit: payload.unit ?? .tokens,
                modelName: payload.modelName ?? defaultModel,
                resetDescription: payload.resetDescription,
                statusMessage: payload.statusMessage,
                lastUpdated: Date()
            )
            return (info, "命令解析成功：\(info.primaryDisplayText)")
        }

        if let filePath = file?.trimmingCharacters(in: .whitespacesAndNewlines), !filePath.isEmpty {
            let expanded = (filePath as NSString).expandingTildeInPath
            guard FileManager.default.fileExists(atPath: expanded) else {
                return (nil, "文件不存在：\(expanded)")
            }
            guard let info = readQuotaFile(at: expanded) else {
                return (nil, "文件内容不是有效的 QuotaPayload JSON")
            }
            return (info, "文件解析成功：\(info.primaryDisplayText)")
        }

        return (nil, "未配置配额命令或配额文件，将仅监控进程状态")
    }
}
