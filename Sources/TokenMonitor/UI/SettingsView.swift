import SwiftUI
import AppKit

struct SettingsView: View {
    @ObservedObject var store: MonitorStore
    @State private var editingConfig: CustomProviderConfig?
    @State private var isCreatingNew = false
    @State private var configToDelete: CustomProviderConfig?
    @State private var errorMessage: String?
    @State private var showDeepSeekKeySheet = false
    @State private var launchAtLogin = LoginItemService.isEnabled
    @State private var spriteEnabled = SpriteSettings.isEnabled

    var body: some View {
        VStack(spacing: 0) {
            List {
                Section {
                    Toggle("开机自启", isOn: $launchAtLogin)
                        .onChange(of: launchAtLogin) { newValue in
                            do {
                                try LoginItemService.setEnabled(newValue)
                            } catch {
                                launchAtLogin = !newValue
                                errorMessage = "设置开机自启失败：\(error.localizedDescription)"
                            }
                        }
                } header: {
                    Text("启动")
                } footer: {
                    Text("开启后登录 macOS 时自动运行 TokenMonitor。若在系统设置中手动更改了登录项，可重新打开此页面同步状态。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    Toggle("桌面精灵", isOn: $spriteEnabled)
                        .onChange(of: spriteEnabled) { newValue in
                            SpriteSettings.isEnabled = newValue
                        }
                } header: {
                    Text("精灵")
                } footer: {
                    Text("开启后桌面上显示可拖动的精灵悬浮球：点击精灵展开浮窗，展开时精灵自动隐身，收起浮窗后精灵重新出现。可拖动精灵调整位置。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    Picker("浮窗主题", selection: $store.hudTheme) {
                        ForEach(HUDTheme.allCases) { theme in
                            Text(theme.displayName).tag(theme)
                        }
                    }
                    .pickerStyle(.segmented)
                } header: {
                    Text("外观")
                } footer: {
                    Text("「跟随背景」会随系统明暗外观自动切换浮窗样式。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Section {
                    ForEach(store.providerRows) { info in
                        providerRow(info)
                    }
                    .onMove { source, destination in
                        store.moveProviders(fromOffsets: source, toOffset: destination)
                    }
                } header: {
                    HStack {
                        Text("工具与展示顺序")
                            .font(.headline)
                        Spacer()
                        Button {
                            NSWorkspace.shared.open(URL(fileURLWithPath: CustomConfigProvider.providersDir))
                        } label: {
                            Label("配置目录", systemImage: "folder")
                                .font(.caption)
                        }
                        .buttonStyle(.borderless)
                        .help("在 Finder 中打开 ~/.config/tokenmonitor/providers")

                        Button {
                            isCreatingNew = true
                        } label: {
                            Label("添加自定义工具", systemImage: "plus")
                                .font(.caption)
                        }
                        .buttonStyle(.bordered)
                        .controlSize(.small)
                    }
                } footer: {
                    Text("拖动行，或点击右侧 ↑ ↓ 按钮调整顺序，顺序会同步到浮窗中工具的展示次序；关闭开关的工具不会显示在浮窗中。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            .listStyle(.inset(alternatesRowBackgrounds: true))
        }
        .frame(minWidth: 520, minHeight: 460)
        .sheet(isPresented: $isCreatingNew) {
            CustomProviderEditorSheet(
                existingConfig: nil,
                onSave: { newConfig in
                    do {
                        try store.saveCustomProvider(newConfig)
                        isCreatingNew = false
                    } catch {
                        errorMessage = error.localizedDescription
                    }
                },
                onCancel: {
                    isCreatingNew = false
                }
            )
        }
        .sheet(item: $editingConfig) { config in
            CustomProviderEditorSheet(
                existingConfig: config,
                onSave: { updated in
                    do {
                        try store.saveCustomProvider(updated)
                        editingConfig = nil
                    } catch {
                        errorMessage = error.localizedDescription
                    }
                },
                onCancel: {
                    editingConfig = nil
                }
            )
        }
        .alert("确认删除", isPresented: Binding(
            get: { configToDelete != nil },
            set: { if !$0 { configToDelete = nil } }
        )) {
            Button("取消", role: .cancel) { configToDelete = nil }
            Button("删除", role: .destructive) {
                if let target = configToDelete {
                    do {
                        try store.deleteCustomProvider(id: target.id)
                    } catch {
                        errorMessage = error.localizedDescription
                    }
                    configToDelete = nil
                }
            }
        } message: {
            Text("确定要删除「\(configToDelete?.displayName ?? "")」吗？对应的配置文件将被移除。")
        }
        .alert("操作失败", isPresented: Binding(
            get: { errorMessage != nil },
            set: { if !$0 { errorMessage = nil } }
        )) {
            Button("好", role: .cancel) { errorMessage = nil }
        } message: {
            Text(errorMessage ?? "")
        }
        .sheet(isPresented: $showDeepSeekKeySheet) {
            DeepSeekKeySheet(
                onSave: { key in
                    do {
                        try DeepSeekHarnessProvider.saveDeepSeekApiKey(key)
                        showDeepSeekKeySheet = false
                        Task { await store.refreshAll() }
                    } catch {
                        errorMessage = error.localizedDescription
                    }
                },
                onCancel: {
                    showDeepSeekKeySheet = false
                }
            )
        }
    }

    private func providerRow(_ info: ProviderRowInfo) -> some View {
        let enabled = store.isProviderEnabled(info.id)
        let snapshot = store.snapshots.first(where: { $0.id == info.id })
        let customConfig = store.customConfigs.first(where: { $0.id == info.id })
        let rows = store.providerRows
        let index = rows.firstIndex(where: { $0.id == info.id }) ?? 0

        return HStack(spacing: 10) {
            Image(systemName: "line.3.horizontal")
                .font(.system(size: 10, weight: .semibold))
                .foregroundStyle(.tertiary)
                .help("拖动调整顺序")

            ZStack {
                if let nativeIcon = ProviderIcon.image(for: info.id) {
                    Image(nsImage: nativeIcon)
                        .resizable()
                        .interpolation(.high)
                        .aspectRatio(contentMode: .fit)
                        .frame(width: 28, height: 28)
                } else {
                    RoundedRectangle(cornerRadius: 7, style: .continuous)
                        .fill(info.accentColor.opacity(0.16))
                        .frame(width: 28, height: 28)
                    Image(systemName: info.iconName)
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(info.accentColor)
                }
            }

            VStack(alignment: .leading, spacing: 2) {
                HStack(spacing: 6) {
                    Text(info.displayName)
                        .font(.system(size: 13, weight: .medium))
                    Text(info.isBuiltIn ? "内置" : "自定义")
                        .font(.system(size: 10))
                        .foregroundStyle(.secondary)
                        .padding(.horizontal, 5)
                        .padding(.vertical, 1)
                        .background(Color.secondary.opacity(0.12))
                        .clipShape(RoundedRectangle(cornerRadius: 4))
                    if let customConfig {
                        Text(customConfig.id)
                            .font(.system(size: 10, design: .monospaced))
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    }
                }
                if enabled, let snapshot {
                    Text(snapshot.taskState.label)
                        .font(.system(size: 11))
                        .foregroundStyle(snapshot.taskState.color)
                } else {
                    Text("已禁用")
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                }
                if let customConfig {
                    Text("关键词: \(customConfig.processKeywords.joined(separator: ", "))")
                        .font(.system(size: 11))
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }

            Spacer()

            if info.id == "deepseek_harness" {
                Button("配置 Key") {
                    showDeepSeekKeySheet = true
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
            }

            if let customConfig {
                Button("编辑") {
                    editingConfig = customConfig
                }
                .buttonStyle(.bordered)
                .controlSize(.small)

                Button {
                    configToDelete = customConfig
                } label: {
                    Image(systemName: "trash")
                        .foregroundStyle(.red)
                }
                .buttonStyle(.borderless)
                .help("删除")
            }

            HStack(spacing: 2) {
                Button {
                    store.moveProvider(id: info.id, by: -1)
                } label: {
                    Image(systemName: "chevron.up")
                        .font(.system(size: 10, weight: .semibold))
                        .frame(width: 18, height: 18)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .disabled(index == 0)
                .help("上移")

                Button {
                    store.moveProvider(id: info.id, by: 1)
                } label: {
                    Image(systemName: "chevron.down")
                        .font(.system(size: 10, weight: .semibold))
                        .frame(width: 18, height: 18)
                        .contentShape(Rectangle())
                }
                .buttonStyle(.borderless)
                .disabled(index == rows.count - 1)
                .help("下移")
            }

            Toggle("", isOn: Binding(
                get: { store.isProviderEnabled(info.id) },
                set: { store.setProviderEnabled(info.id, enabled: $0) }
            ))
            .labelsHidden()
            .toggleStyle(.switch)
        }
        .padding(.vertical, 4)
    }
}

struct CustomProviderEditorSheet: View {
    let existingConfig: CustomProviderConfig?
    let onSave: (CustomProviderConfig) -> Void
    let onCancel: () -> Void

    @State private var id: String = ""
    @State private var displayName: String = ""
    @State private var iconName: String = "cpu"
    @State private var accentHex: String = "F59E0B"
    @State private var keywordsText: String = ""
    @State private var cpuThreshold: Double = 2.0
    @State private var modelName: String = ""
    @State private var quotaCommand: String = ""
    @State private var quotaFile: String = ""

    @State private var isTesting = false
    @State private var testResultMessage: String?
    @State private var testSucceeded = false

    private let iconPresets = [
        "cpu", "terminal", "chevron.left.forwardslash.chevron.right",
        "sparkles", "bolt.fill", "server.rack", "brain", "network"
    ]

    private let colorPresets = [
        "F59E0B", "3B82F6", "10B981", "EC4899", "8B5CF6", "EF4444", "06B6D4"
    ]

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text(existingConfig == nil ? "添加自定义工具" : "编辑自定义工具")
                    .font(.headline)
                Spacer()
            }
            .padding()

            Divider()

            Form {
                Section("基本信息") {
                    TextField("唯一标识 (ID，如 opencode)", text: $id)
                        .disabled(existingConfig != nil)
                    TextField("显示名称 (如 OpenCode)", text: $displayName)
                    TextField("默认模型名称 (可选)", text: $modelName)

                    HStack {
                        Text("图标")
                        Spacer()
                        ForEach(iconPresets, id: \.self) { symbol in
                            Button {
                                iconName = symbol
                            } label: {
                                Image(systemName: symbol)
                                    .frame(width: 24, height: 24)
                                    .background(iconName == symbol ? Color.accentColor.opacity(0.2) : Color.clear)
                                    .clipShape(RoundedRectangle(cornerRadius: 5))
                            }
                            .buttonStyle(.plain)
                        }
                    }

                    HStack {
                        Text("主题色")
                        Spacer()
                        ForEach(colorPresets, id: \.self) { hex in
                            Button {
                                accentHex = hex
                            } label: {
                                Circle()
                                    .fill(Color(hex: hex))
                                    .frame(width: 18, height: 18)
                                    .overlay(
                                        Circle()
                                            .stroke(Color.primary, lineWidth: accentHex.uppercased() == hex ? 2 : 0)
                                    )
                            }
                            .buttonStyle(.plain)
                        }
                        TextField("Hex", text: $accentHex)
                            .frame(width: 70)
                    }
                }

                Section("进程监控") {
                    TextField("进程关键词 (逗号分隔，如 opencode, open-code)", text: $keywordsText)
                    HStack {
                        Text("活跃 CPU 阈值 (%)")
                        Spacer()
                        TextField("", value: $cpuThreshold, format: .number)
                            .frame(width: 60)
                            .multilineTextAlignment(.trailing)
                        Stepper("", value: $cpuThreshold, in: 0.1...100.0, step: 0.5)
                            .labelsHidden()
                    }
                }

                Section("配额数据源 (可选，优先使用命令)") {
                    TextField("配额命令 (输出 QuotaPayload JSON)", text: $quotaCommand)
                    HStack {
                        TextField("配额文件路径 (如 ~/.config/tokenmonitor/quota.json)", text: $quotaFile)
                        Button("选择文件...") {
                            chooseQuotaFile()
                        }
                    }

                    HStack {
                        Button {
                            runQuotaTest()
                        } label: {
                            HStack(spacing: 6) {
                                if isTesting {
                                    ProgressView()
                                        .controlSize(.small)
                                }
                                Text("测试配额命令 / 文件")
                            }
                        }
                        .disabled(isTesting)

                        Spacer()
                    }

                    if let msg = testResultMessage {
                        Text(msg)
                            .font(.caption)
                            .foregroundStyle(testSucceeded ? .green : .orange)
                            .textSelection(.enabled)
                    }
                }
            }
            .formStyle(.grouped)

            Divider()

            HStack {
                Button("取消") {
                    onCancel()
                }
                .keyboardShortcut(.cancelAction)

                Spacer()

                Button("保存") {
                    save()
                }
                .buttonStyle(.borderedProminent)
                .keyboardShortcut(.defaultAction)
                .disabled(!isValid)
            }
            .padding()
        }
        .frame(width: 520, height: 580)
        .onAppear {
            if let cfg = existingConfig {
                id = cfg.id
                displayName = cfg.displayName
                iconName = cfg.iconName ?? "cpu"
                accentHex = cfg.accentHex ?? "F59E0B"
                keywordsText = cfg.processKeywords.joined(separator: ", ")
                cpuThreshold = cfg.activeCpuThreshold ?? 2.0
                modelName = cfg.modelName ?? ""
                quotaCommand = cfg.quotaCommand ?? ""
                quotaFile = cfg.quotaFile ?? ""
            }
        }
    }

    private var parsedKeywords: [String] {
        keywordsText
            .split(separator: ",")
            .map { $0.trimmingCharacters(in: .whitespacesAndNewlines) }
            .filter { !$0.isEmpty }
    }

    private var isValid: Bool {
        !id.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty &&
        !displayName.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty &&
        !parsedKeywords.isEmpty
    }

    private func chooseQuotaFile() {
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        if panel.runModal() == .OK, let url = panel.url {
            quotaFile = url.path
        }
    }

    private func runQuotaTest() {
        isTesting = true
        testResultMessage = nil
        let cmd = quotaCommand
        let file = quotaFile
        let model = modelName.isEmpty ? nil : modelName
        Task {
            let (info, message) = await CustomConfigProvider.testQuota(command: cmd, file: file, defaultModel: model)
            await MainActor.run {
                isTesting = false
                testSucceeded = (info != nil)
                testResultMessage = message
            }
        }
    }

    private func save() {
        let cleanId = id.trimmingCharacters(in: .whitespacesAndNewlines)
        let cleanName = displayName.trimmingCharacters(in: .whitespacesAndNewlines)
        let cleanCmd = quotaCommand.trimmingCharacters(in: .whitespacesAndNewlines)
        let cleanFile = quotaFile.trimmingCharacters(in: .whitespacesAndNewlines)
        let cleanModel = modelName.trimmingCharacters(in: .whitespacesAndNewlines)

        let config = CustomProviderConfig(
            id: cleanId,
            displayName: cleanName,
            iconName: iconName.isEmpty ? "cpu" : iconName,
            accentHex: accentHex.isEmpty ? "F59E0B" : accentHex,
            processKeywords: parsedKeywords,
            activeCpuThreshold: cpuThreshold,
            quotaCommand: cleanCmd.isEmpty ? nil : cleanCmd,
            quotaFile: cleanFile.isEmpty ? nil : cleanFile,
            modelName: cleanModel.isEmpty ? nil : cleanModel
        )
        onSave(config)
    }
}

struct DeepSeekKeySheet: View {
    let onSave: (String) -> Void
    let onCancel: () -> Void

    @State private var apiKey: String = ""

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Text("配置 DeepSeek API Key")
                    .font(.headline)
                Spacer()
            }
            .padding()

            Divider()

            Form {
                Section {
                    SecureField("sk-...", text: $apiKey)
                    Text("将保存至 ~/.config/tokenmonitor/deepseek_api_key，留空保存可清除。")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            .formStyle(.grouped)

            Divider()

            HStack {
                Button("取消") {
                    onCancel()
                }
                .keyboardShortcut(.cancelAction)

                Spacer()

                Button("保存") {
                    onSave(apiKey)
                }
                .buttonStyle(.borderedProminent)
                .keyboardShortcut(.defaultAction)
            }
            .padding()
        }
        .frame(width: 420, height: 220)
        .onAppear {
            apiKey = DeepSeekHarnessProvider.loadDeepSeekApiKey()
        }
    }
}
