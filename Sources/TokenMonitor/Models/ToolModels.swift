import Foundation
import SwiftUI

enum ToolTaskState: String, Codable, CaseIterable {
    case notStarted = "not_started"
    case idle = "idle"
    case running = "running"
    case error = "error"

    var label: String {
        switch self {
        case .notStarted: return "未启动"
        case .idle: return "空闲待命"
        case .running: return "任务运行中"
        case .error: return "异常"
        }
    }

    var symbolName: String {
        switch self {
        case .notStarted: return "circle.dotted"
        case .idle: return "checkmark.circle.fill"
        case .running: return "bolt.circle.fill"
        case .error: return "exclamationmark.triangle.fill"
        }
    }

    var color: Color {
        switch self {
        case .notStarted: return .secondary
        case .idle: return .green
        case .running: return .blue
        case .error: return .red
        }
    }
}

enum QuotaUnit: String, Codable {
    case tokens
    case usd
    case requests
    case percentage
    case credits

    func format(_ value: Double) -> String {
        switch self {
        case .tokens:
            if value >= 1_000_000 {
                return String(format: "%.2fM", value / 1_000_000)
            } else if value >= 1_000 {
                return String(format: "%.1fK", value / 1_000)
            } else {
                return String(format: "%.0f", value)
            }
        case .usd:
            return String(format: "$%.2f", value)
        case .requests:
            return String(format: "%.0f req", value)
        case .percentage:
            return String(format: "%.0f%%", value)
        case .credits:
            if value >= 100_000 {
                return String(format: "%.1fK", value / 1_000)
            }
            // 积分保留一位小数，整数时不显示多余的 .0
            let text = String(format: "%.1f", value)
            return text.hasSuffix(".0") ? String(text.dropLast(2)) : text
        }
    }
}

struct SubQuotaInfo: Codable, Identifiable {
    var id: String { label }
    let label: String
    let remainingPercent: Double
    let resetDescription: String?
}

struct QuotaInfo: Codable {
    var used: Double?
    var limit: Double?
    var remaining: Double?
    var unit: QuotaUnit
    var modelName: String?
    var resetDescription: String?
    var statusMessage: String?
    var subQuotas: [SubQuotaInfo]?
    var lastUpdated: Date

    var remainingRatio: Double? {
        if let remaining, let limit, limit > 0 {
            return min(max(remaining / limit, 0), 1)
        }
        if let used, let limit, limit > 0 {
            return min(max((limit - used) / limit, 0), 1)
        }
        if unit == .percentage, let remaining {
            return min(max(remaining / 100.0, 0), 1)
        }
        return nil
    }

    /// 积分（WorkBuddy）只展示余额，不展示上限与占比。
    var showsProgress: Bool { unit != .credits }

    var primaryDisplayText: String {
        if let statusMessage, !statusMessage.isEmpty {
            return statusMessage
        }
        if unit == .credits {
            if let remaining {
                return "积分余额：\(unit.format(remaining))"
            }
            if let used, let limit {
                return "积分余额：\(unit.format(max(limit - used, 0)))"
            }
            if let used {
                return "已用 \(unit.format(used))"
            }
            return "暂无额度数据"
        }
        if let remaining, let limit {
            return "\(unit.format(remaining)) / \(unit.format(limit))"
        }
        if let remaining {
            return "剩余 \(unit.format(remaining))"
        }
        if let used, let limit {
            let rem = max(limit - used, 0)
            return "\(unit.format(rem)) / \(unit.format(limit))"
        }
        if let used {
            return "已用 \(unit.format(used))"
        }
        return statusMessage ?? "暂无额度数据"
    }
}

struct ToolSnapshot: Identifiable {
    let id: String
    let name: String
    let iconName: String
    let accentColor: Color
    var taskState: ToolTaskState
    var taskSummary: String?
    var quota: QuotaInfo?
}
