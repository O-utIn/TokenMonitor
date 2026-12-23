import Foundation
import SwiftUI
import Combine

struct BuiltInProviderInfo: Identifiable {
    let id: String
    let displayName: String
    let iconName: String
    let accentColor: Color
}

struct ProviderRowInfo: Identifiable {
    let id: String
    let displayName: String
    let iconName: String
    let accentColor: Color
    let isBuiltIn: Bool
}

@MainActor
final class MonitorStore: ObservableObject {
    @Published var snapshots: [ToolSnapshot] = []
    @Published var isCollapsed: Bool = false
    @Published var isRefreshing: Bool = false
    @Published var lastRefreshDate: Date = Date()
    @Published var disabledProviderIDs: Set<String> = []
    @Published var customConfigs: [CustomProviderConfig] = []
    /// 用户自定义的展示顺序（工具 id 列表），持久化在 UserDefaults。
    @Published var providerOrder: [String] = []
    /// 浮窗外观主题，持久化在 UserDefaults。
    @Published var hudTheme: HUDTheme {
        didSet {
            UserDefaults.standard.set(hudTheme.rawValue, forKey: Self.themeKey)
            NotificationCenter.default.post(name: Self.themeDidChangeNotification, object: hudTheme)
        }
    }

    static let themeDidChangeNotification = Notification.Name("TokenMonitor.hudThemeDidChange")

    private static let disabledKey = "TokenMonitor.disabledProviderIDs"
    private static let orderKey = "TokenMonitor.providerOrder"
    private static let themeKey = "TokenMonitor.hudTheme"

    let builtInProviders: [ToolProvider] = [
        AntigravityProvider(),
        CodexProvider(),
        WorkBuddyCNProvider(),
        WorkBuddyAIProvider(),
        DeepSeekHarnessProvider()
    ]

    var builtInProviderInfos: [BuiltInProviderInfo] {
        builtInProviders.map {
            BuiltInProviderInfo(
                id: $0.id,
                displayName: $0.displayName,
                iconName: $0.iconName,
                accentColor: $0.accentColor
            )
        }
    }

    /// 设置页展示的所有工具（内置 + 自定义），按用户自定义顺序排列。
    var providerRows: [ProviderRowInfo] {
        let builtInIDs = Set(builtInProviders.map(\.id))
        return allOrderedProviders.map { provider in
            ProviderRowInfo(
                id: provider.id,
                displayName: provider.displayName,
                iconName: provider.iconName,
                accentColor: provider.accentColor,
                isBuiltIn: builtInIDs.contains(provider.id)
            )
        }
    }

    @Published var statusInterval: TimeInterval = 3.0 {
        didSet { restartTimers() }
    }
    @Published var quotaInterval: TimeInterval = 30.0 {
        didSet { restartTimers() }
    }

    private var providers: [ToolProvider] = []
    /// 全部工具（含已禁用），按用户顺序排列，供设置页排序使用。
    private var allOrderedProviders: [ToolProvider] = []
    private var statusTimer: Timer?
    private var quotaTimer: Timer?

    init() {
        let saved = UserDefaults.standard.stringArray(forKey: Self.disabledKey) ?? []
        self.disabledProviderIDs = Set(saved)
        self.providerOrder = UserDefaults.standard.stringArray(forKey: Self.orderKey) ?? []
        self.hudTheme = HUDTheme(rawValue: UserDefaults.standard.string(forKey: Self.themeKey) ?? "") ?? .system
        reloadProviders()
        restartTimers()
        Task {
            await refreshAll()
        }
    }

    func isProviderEnabled(_ id: String) -> Bool {
        !disabledProviderIDs.contains(id)
    }

    func setProviderEnabled(_ id: String, enabled: Bool) {
        if enabled {
            disabledProviderIDs.remove(id)
        } else {
            disabledProviderIDs.insert(id)
        }
        UserDefaults.standard.set(Array(disabledProviderIDs), forKey: Self.disabledKey)
        reloadProviders()
        if enabled {
            Task { await refreshAll() }
        }
    }

    func saveCustomProvider(_ config: CustomProviderConfig) throws {
        try CustomConfigProvider.saveCustomConfig(config)
        reloadProviders()
        Task { await refreshAll() }
    }

    func deleteCustomProvider(id: String) throws {
        try CustomConfigProvider.deleteCustomConfig(id: id)
        disabledProviderIDs.remove(id)
        UserDefaults.standard.set(Array(disabledProviderIDs), forKey: Self.disabledKey)
        providerOrder.removeAll { $0 == id }
        UserDefaults.standard.set(providerOrder, forKey: Self.orderKey)
        reloadProviders()
    }

    // MARK: - 展示顺序

    /// 将工具列表按用户保存的顺序排序；未记录过的新工具保持默认位置（追加到末尾）。
    private func applyUserOrder(_ list: [ToolProvider]) -> [ToolProvider] {
        let orderIndex = Dictionary(providerOrder.enumerated().map { ($1, $0) }, uniquingKeysWith: { first, _ in first })
        return list.enumerated().sorted { lhs, rhs in
            let li = orderIndex[lhs.element.id] ?? Int.max
            let ri = orderIndex[rhs.element.id] ?? Int.max
            if li != ri { return li < ri }
            return lhs.offset < rhs.offset
        }.map(\.element)
    }

    /// 保存新的工具顺序并立即刷新浮窗。
    func setProviderOrder(_ ids: [String]) {
        let allIDs = Set(allOrderedProviders.map(\.id))
        // 只保留仍然存在的 id，并补齐缺失的 id（避免丢工具）
        var cleaned = ids.filter { allIDs.contains($0) }
        for id in allOrderedProviders.map(\.id) where !cleaned.contains(id) {
            cleaned.append(id)
        }
        providerOrder = cleaned
        UserDefaults.standard.set(cleaned, forKey: Self.orderKey)
        reloadProviders()
    }

    /// 列表拖拽排序（对应 SwiftUI `.onMove`）。
    func moveProviders(fromOffsets source: IndexSet, toOffset destination: Int) {
        var ids = providerRows.map(\.id)
        ids.move(fromOffsets: source, toOffset: destination)
        setProviderOrder(ids)
    }

    /// 上移 / 下移一位（direction 为 -1 上移，+1 下移）。
    func moveProvider(id: String, by direction: Int) {
        var ids = providerRows.map(\.id)
        guard let index = ids.firstIndex(of: id) else { return }
        let target = index + direction
        guard target >= 0, target < ids.count else { return }
        ids.swapAt(index, target)
        setProviderOrder(ids)
    }

    func reloadProviders() {
        let loadedCustom = CustomConfigProvider.loadAllCustomConfigs()
        self.customConfigs = loadedCustom

        var allProviders: [ToolProvider] = builtInProviders
        allProviders.append(contentsOf: loadedCustom.map { CustomConfigProvider(config: $0) })

        let orderedProviders = applyUserOrder(allProviders)
        self.allOrderedProviders = orderedProviders

        let enabledProviders = orderedProviders.filter { !disabledProviderIDs.contains($0.id) }
        self.providers = enabledProviders

        // Preserve existing snapshots where possible
        let existingById = Dictionary(uniqueKeysWithValues: snapshots.map { ($0.id, $0) })
        self.snapshots = enabledProviders.map { provider in
            if let existing = existingById[provider.id] {
                return existing
            }
            return ToolSnapshot(
                id: provider.id,
                name: provider.displayName,
                iconName: provider.iconName,
                accentColor: provider.accentColor,
                taskState: .notStarted,
                taskSummary: "正在检测...",
                quota: nil
            )
        }
    }

    func restartTimers() {
        statusTimer?.invalidate()
        quotaTimer?.invalidate()

        statusTimer = Timer.scheduledTimer(withTimeInterval: statusInterval, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                await self?.refreshStatuses()
            }
        }

        quotaTimer = Timer.scheduledTimer(withTimeInterval: quotaInterval, repeats: true) { [weak self] _ in
            Task { @MainActor [weak self] in
                await self?.refreshQuotas()
            }
        }
    }

    func refreshAll() async {
        isRefreshing = true
        await refreshStatuses()
        await refreshQuotas()
        lastRefreshDate = Date()
        isRefreshing = false
    }

    func refreshStatuses() async {
        let currentProviders = providers
        let results = await withTaskGroup(of: (String, ToolTaskState, String?).self) { group in
            for provider in currentProviders {
                group.addTask {
                    let (state, summary) = await provider.fetchStatus()
                    return (provider.id, state, summary)
                }
            }
            var dict: [String: (ToolTaskState, String?)] = [:]
            for await (id, state, summary) in group {
                dict[id] = (state, summary)
            }
            return dict
        }

        for index in snapshots.indices {
            let id = snapshots[index].id
            if let (state, summary) = results[id] {
                snapshots[index].taskState = state
                snapshots[index].taskSummary = summary
            }
        }
    }

    func refreshQuotas() async {
        let currentProviders = providers
        let results = await withTaskGroup(of: (String, QuotaInfo?).self) { group in
            for provider in currentProviders {
                group.addTask {
                    let quota = await provider.fetchQuota()
                    return (provider.id, quota)
                }
            }
            var dict: [String: QuotaInfo?] = [:]
            for await (id, quota) in group {
                dict[id] = quota
            }
            return dict
        }

        for index in snapshots.indices {
            let id = snapshots[index].id
            if let quota = results[id] {
                snapshots[index].quota = quota
            }
        }
        lastRefreshDate = Date()
    }

    var runningCount: Int {
        snapshots.filter { $0.taskState == .running }.count
    }

    var activeCount: Int {
        snapshots.filter { $0.taskState == .running || $0.taskState == .idle }.count
    }
}
