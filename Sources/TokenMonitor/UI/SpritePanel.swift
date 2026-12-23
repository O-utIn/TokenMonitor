import AppKit
import SwiftUI

/// 桌面精灵面板：常驻桌面的小悬浮球，可拖动，点击展开主浮窗。
final class SpritePanel: NSPanel {
    static let side: CGFloat = 52

    init(contentRect: NSRect) {
        super.init(
            contentRect: contentRect,
            styleMask: [.nonactivatingPanel, .borderless, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        self.isFloatingPanel = true
        self.level = .floating
        self.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        self.backgroundColor = .clear
        self.isOpaque = false
        self.hasShadow = false
        self.isMovableByWindowBackground = false
        self.hidesOnDeactivate = false
    }

    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

/// 承载 SwiftUI 内容的容器视图，处理拖拽与点击（区分拖动与单击）。
final class SpriteContainerView: NSView {
    var onTap: (() -> Void)?
    var onDragEnd: ((NSPoint) -> Void)?

    private var lastMouseLocation: NSPoint?
    private var didDrag = false

    override func mouseDown(with event: NSEvent) {
        lastMouseLocation = NSEvent.mouseLocation
        didDrag = false
    }

    override func mouseDragged(with event: NSEvent) {
        guard let last = lastMouseLocation, let window else { return }
        let current = NSEvent.mouseLocation
        let dx = current.x - last.x
        let dy = current.y - last.y
        lastMouseLocation = current

        if abs(dx) > 0.5 || abs(dy) > 0.5 { didDrag = true }

        var origin = NSPoint(x: window.frame.origin.x + dx, y: window.frame.origin.y + dy)
        let visible = (window.screen ?? NSScreen.main)?.visibleFrame
        if let visible {
            origin.x = min(max(origin.x, visible.minX), visible.maxX - window.frame.width)
            origin.y = min(max(origin.y, visible.minY), visible.maxY - window.frame.height)
        }
        window.setFrameOrigin(origin)
    }

    override func mouseUp(with event: NSEvent) {
        if didDrag, let window {
            onDragEnd?(window.frame.origin)
        } else if !didDrag {
            onTap?()
        }
        lastMouseLocation = nil
    }
}

struct SpriteContentView: View {
    @ObservedObject var store: MonitorStore

    var body: some View {
        ZStack {
            Circle()
                .fill(
                    LinearGradient(
                        colors: [Color.blue, Color(hex: "6366F1")],
                        startPoint: .topLeading,
                        endPoint: .bottomTrailing
                    )
                )
                .overlay(
                    Circle().stroke(Color.white.opacity(0.35), lineWidth: 1)
                )
                .shadow(color: Color.black.opacity(0.35), radius: 8, x: 0, y: 3)

            Image(systemName: "gauge.with.dots.needle.67percent")
                .font(.system(size: 18, weight: .semibold))
                .foregroundStyle(.white)

            if store.runningCount > 0 {
                Text("\(store.runningCount)")
                    .font(.system(size: 9, weight: .bold))
                    .foregroundStyle(.white)
                    .frame(minWidth: 15, minHeight: 15)
                    .padding(.horizontal, 3)
                    .background(Capsule().fill(Color.red))
                    .offset(x: 17, y: -17)
            }
        }
        .frame(width: SpritePanel.side, height: SpritePanel.side)
        .allowsHitTesting(false)
    }
}
