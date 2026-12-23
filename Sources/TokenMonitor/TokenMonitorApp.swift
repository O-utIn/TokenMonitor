import SwiftUI
import AppKit

@main
struct TokenMonitorApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) var appDelegate

    var body: some Scene {
        Settings {
            EmptyView()
        }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var statusItem: NSStatusItem?
    private var floatingPanel: FloatingPanel?
    private var settingsWindow: NSWindow?
    private let store = MonitorStore()
    private var themeObserver: NSObjectProtocol?

    private static let panelWidthKey = "TokenMonitor.panelWidth"
    private static let panelHeightKey = "TokenMonitor.panelHeight"
    private static let defaultPanelWidth: CGFloat = 310
    private static let defaultPanelHeight: CGFloat = 360

    func applicationDidFinishLaunching(_ notification: Notification) {
        // Hide dock icon; run as menu bar + floating HUD utility
        NSApp.setActivationPolicy(.accessory)

        setupMenuBar()
        setupFloatingPanel()
        observeThemeChanges()
    }

    private func observeThemeChanges() {
        themeObserver = NotificationCenter.default.addObserver(
            forName: MonitorStore.themeDidChangeNotification,
            object: nil,
            queue: .main
        ) { [weak self] note in
            guard let self, let theme = note.object as? HUDTheme else { return }
            let appearance = theme.nsAppearance
            self.floatingPanel?.appearance = appearance
            self.settingsWindow?.appearance = appearance
        }
    }

    private func setupMenuBar() {
        statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        if let button = statusItem?.button {
            button.image = NSImage(systemSymbolName: "gauge.with.dots.needle.67percent", accessibilityDescription: "TokenMonitor")
            button.action = #selector(handleStatusBarClick)
            button.target = self
            button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        }
    }

    @objc private func handleStatusBarClick() {
        guard let event = NSApp.currentEvent else {
            togglePanel()
            return
        }
        if event.type == .rightMouseUp {
            let menu = NSMenu()
            menu.addItem(NSMenuItem(title: "显示 / 隐藏浮窗", action: #selector(togglePanel), keyEquivalent: "t"))
            menu.addItem(NSMenuItem(title: "立即刷新", action: #selector(refreshNow), keyEquivalent: "r"))
            menu.addItem(NSMenuItem(title: "重新加载自定义插件", action: #selector(reloadProviders), keyEquivalent: ""))
            menu.addItem(NSMenuItem(title: "设置...", action: #selector(openSettings), keyEquivalent: ","))
            menu.addItem(NSMenuItem.separator())
            menu.addItem(NSMenuItem(title: "退出 TokenMonitor", action: #selector(quitApp), keyEquivalent: "q"))
            statusItem?.menu = menu
            statusItem?.button?.performClick(nil)
            statusItem?.menu = nil
        } else {
            togglePanel()
        }
    }

    private func setupFloatingPanel() {
        let screenFrame = NSScreen.main?.visibleFrame ?? NSRect(x: 0, y: 0, width: 1200, height: 800)
        let defaults = UserDefaults.standard
        let savedWidth = defaults.double(forKey: Self.panelWidthKey)
        let savedHeight = defaults.double(forKey: Self.panelHeightKey)
        let panelWidth = clampPanelWidth(savedWidth > 0 ? CGFloat(savedWidth) : Self.defaultPanelWidth)
        let panelHeight = clampPanelHeight(savedHeight > 0 ? CGFloat(savedHeight) : Self.defaultPanelHeight)
        let origin = NSPoint(
            x: screenFrame.maxX - panelWidth - 20,
            y: screenFrame.maxY - panelHeight - 20
        )

        let panel = FloatingPanel(contentRect: NSRect(origin: origin, size: NSSize(width: panelWidth, height: panelHeight)))
        let hudView = FloatingHUDView(
            store: store,
            onHide: { [weak self] in
                self?.floatingPanel?.orderOut(nil)
            },
            onOpenSettings: { [weak self] in
                self?.openSettings()
            },
            onResize: { [weak self] delta in
                self?.resizeFloatingPanel(by: delta)
            },
            onResizeEnd: { [weak self] in
                self?.persistFloatingPanelSize()
            }
        )
        let hostingView = NSHostingView(rootView: hudView)
        // 面板尺寸由 FloatingPanel 自己控制，禁止 NSHostingView 依据内容固有尺寸反向撑开/压缩窗口
        hostingView.sizingOptions = []
        hostingView.autoresizingMask = [.width, .height]
        panel.contentView = hostingView
        panel.appearance = store.hudTheme.nsAppearance
        panel.makeKeyAndOrderFront(nil)

        self.floatingPanel = panel
    }

    private func clampPanelWidth(_ width: CGFloat) -> CGFloat {
        min(max(width, FloatingPanel.minimumSize.width), FloatingPanel.maximumSize.width)
    }

    private func clampPanelHeight(_ height: CGFloat) -> CGFloat {
        min(max(height, FloatingPanel.minimumSize.height), FloatingPanel.maximumSize.height)
    }

    /// 右下角手柄拖动：固定左上角，向右/向下扩展或收缩，并限制在屏幕可见范围内。
    private func resizeFloatingPanel(by delta: CGSize) {
        guard let panel = floatingPanel else { return }
        let frame = panel.frame
        let visible = (panel.screen ?? NSScreen.main)?.visibleFrame ?? frame
        let minW = FloatingPanel.minimumSize.width
        let minH = FloatingPanel.minimumSize.height

        // 顶部固定，向下延伸；宽度向右延伸
        let top = frame.maxY
        let maxWidthByScreen = max(minW, visible.maxX - frame.minX)
        let maxHeightByScreen = max(minH, top - visible.minY)

        let newWidth = min(clampPanelWidth(frame.width + delta.width), maxWidthByScreen)
        let newHeight = min(clampPanelHeight(frame.height + delta.height), maxHeightByScreen)

        var newFrame = frame
        newFrame.size = NSSize(width: newWidth, height: newHeight)
        newFrame.origin.y = top - newHeight
        panel.setFrame(newFrame, display: true)
    }

    private func persistFloatingPanelSize() {
        guard let frame = floatingPanel?.frame else { return }
        let defaults = UserDefaults.standard
        defaults.set(Double(frame.width), forKey: Self.panelWidthKey)
        defaults.set(Double(frame.height), forKey: Self.panelHeightKey)
    }

    @objc private func togglePanel() {
        guard let panel = floatingPanel else { return }
        if panel.isVisible {
            panel.orderOut(nil)
        } else {
            panel.makeKeyAndOrderFront(nil)
            panel.orderFrontRegardless()
        }
    }

    @objc private func refreshNow() {
        Task { await store.refreshAll() }
    }

    @objc private func reloadProviders() {
        store.reloadProviders()
        Task { await store.refreshAll() }
    }

    @objc private func openSettings() {
        if settingsWindow == nil {
            let window = NSWindow(
                contentRect: NSRect(x: 0, y: 0, width: 540, height: 480),
                styleMask: [.titled, .closable, .miniaturizable, .resizable],
                backing: .buffered,
                defer: false
            )
            window.title = "TokenMonitor 设置"
            window.isReleasedWhenClosed = false
            window.contentView = NSHostingView(rootView: SettingsView(store: store))
            window.appearance = store.hudTheme.nsAppearance
            window.center()
            self.settingsWindow = window
        }
        settingsWindow?.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    @objc private func quitApp() {
        NSApp.terminate(nil)
    }
}
