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

    func applicationDidFinishLaunching(_ notification: Notification) {
        // Hide dock icon; run as menu bar + floating HUD utility
        NSApp.setActivationPolicy(.accessory)

        setupMenuBar()
        setupFloatingPanel()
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
        let panelWidth: CGFloat = 310
        let panelHeight: CGFloat = 360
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
            }
        )
        let hostingView = NSHostingView(rootView: hudView)
        hostingView.sizingOptions = [.intrinsicContentSize]
        panel.contentView = hostingView
        panel.makeKeyAndOrderFront(nil)

        self.floatingPanel = panel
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
