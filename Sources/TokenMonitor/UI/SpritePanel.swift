import AppKit

/// 桌面精灵面板：常驻桌面的小悬浮球，可拖动，点击展开主浮窗。
/// 尺寸比球体本身大一圈，为阴影与角标留出边距，避免边缘被裁成方形。
final class SpritePanel: NSPanel {
    static let side: CGFloat = 76
    static let ballInset: CGFloat = 14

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

/// 直接用 AppKit 绘制精灵球体并处理拖拽/点击，不叠加 NSHostingView 子视图，
/// 避免子视图拦截鼠标事件，同时保证圆形阴影与边缘不被裁切。
final class SpriteContainerView: NSView {
    var onTap: (() -> Void)?
    var onDragEnd: ((NSPoint) -> Void)?
    var runningCount: Int = 0 {
        didSet { if oldValue != runningCount { needsDisplay = true } }
    }

    private var lastMouseLocation: NSPoint?
    private var didDrag = false

    override func acceptsFirstMouse(for event: NSEvent?) -> Bool { true }

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)
        let inset = SpritePanel.ballInset
        let ballRect = bounds.insetBy(dx: inset, dy: inset)
        let ballPath = NSBezierPath(ovalIn: ballRect)

        NSGraphicsContext.saveGraphicsState()
        let shadow = NSShadow()
        shadow.shadowColor = NSColor.black.withAlphaComponent(0.32)
        shadow.shadowBlurRadius = 7
        shadow.shadowOffset = NSSize(width: 0, height: -2)
        shadow.set()

        let blue = NSColor(srgbRed: 0.23, green: 0.51, blue: 0.96, alpha: 1)
        let indigo = NSColor(srgbRed: 0.39, green: 0.40, blue: 0.95, alpha: 1)
        NSGradient(starting: blue, ending: indigo)?.draw(in: ballPath, angle: 45)
        NSGraphicsContext.restoreGraphicsState()

        NSColor.white.withAlphaComponent(0.35).setStroke()
        ballPath.lineWidth = 1
        ballPath.stroke()

        drawGaugeIcon(in: ballRect)

        if runningCount > 0 {
            drawBadge(number: runningCount, ballRect: ballRect)
        }
    }

    private func drawGaugeIcon(in rect: NSRect) {
        let center = NSPoint(x: rect.midX, y: rect.midY)
        let radius = rect.width * 0.24

        NSColor.white.setStroke()
        let arc = NSBezierPath()
        arc.lineWidth = 2.2
        arc.lineCapStyle = .round
        arc.appendArc(withCenter: center, radius: radius, startAngle: 210, endAngle: 330, clockwise: false)
        arc.stroke()

        let needle = NSBezierPath()
        needle.lineWidth = 2.2
        needle.lineCapStyle = .round
        needle.move(to: center)
        let angle: CGFloat = 55 * .pi / 180
        needle.line(to: NSPoint(x: center.x + cos(angle) * radius * 0.85,
                                y: center.y + sin(angle) * radius * 0.85))
        needle.stroke()

        let dot = NSBezierPath(ovalIn: NSRect(x: center.x - 1.8, y: center.y - 1.8, width: 3.6, height: 3.6))
        NSColor.white.setFill()
        dot.fill()
    }

    private func drawBadge(number: Int, ballRect: NSRect) {
        let text = "\(number)" as NSString
        let font = NSFont.boldSystemFont(ofSize: 9.5)
        let textSize = text.size(withAttributes: [.font: font])
        let badgeW = max(16, textSize.width + 8)
        let badgeH: CGFloat = 16
        let badgeRect = NSRect(
            x: ballRect.maxX - badgeW + 5,
            y: ballRect.maxY - badgeH + 3,
            width: badgeW,
            height: badgeH
        )
        let badgePath = NSBezierPath(roundedRect: badgeRect, xRadius: badgeH / 2, yRadius: badgeH / 2)
        NSColor.systemRed.setFill()
        badgePath.fill()

        let style = NSMutableParagraphStyle()
        style.alignment = .center
        text.draw(
            in: NSRect(x: badgeRect.minX, y: badgeRect.minY + 2, width: badgeRect.width, height: badgeRect.height - 2),
            withAttributes: [.font: font, .foregroundColor: NSColor.white, .paragraphStyle: style]
        )
    }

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
