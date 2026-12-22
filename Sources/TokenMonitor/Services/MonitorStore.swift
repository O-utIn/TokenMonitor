import Foundation
import SwiftUI
import Combine

struct BuiltInProviderInfo: Identifiable {
    let id: String
    let displayName: String
    let iconName: String
    let accentColor: Color
}

@MainActor
final class MonitorStore: ObservableObject {
    @Published var snapshots: [ToolSnapshot] = []
    @Published var isCollapsed: Bool = false
    @Published var isRefreshing: Bool = false
    @Published var lastRefreshDate: Date = Date()
    @Published var disabledProviderIDs: Set<String> = []
    @Published var customConfigs: [CustomProviderConfig] = []

    private static let disabledKey = "TokenMonitor.disabledProviderIDs"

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

    @Published var statusInterval: TimeInterval = 3.0 {
        didSet { restartTimers() }
    }
    @Published var quotaInterval: TimeInterval = 30.0 {
        didSet { restartTimers() }
    }

    private var providers: [ToolProvider] = []
    private var statusTimer: Timer?
    private var quotaTimer: Timer?

    init() {
        let saved = UserDefaults.standard.stringArray(forKey: Self.disabledKey) ?? []
        self.disabledProviderIDs = Set(saved)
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
        reloadProviders()
    }

    func reloadProviders() {
        let loadedCustom = CustomConfigProvider.loadAllCustomConfigs()
        self.customConfigs = loadedCustom

        var allProviders: [ToolProvider] = builtInProviders
        allProviders.append(contentsOf: loadedCustom.map { CustomConfigProvider(config: $0) })

        let enabledProviders = allProviders.filter { !disabledProviderIDs.contains($0.id) }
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
