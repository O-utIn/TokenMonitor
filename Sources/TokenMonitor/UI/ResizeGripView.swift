import AppKit
import SwiftUI

/// 浮窗右下角的拖拽缩放手柄。
///
/// 用 AppKit 视图而不是 SwiftUI DragGesture：`NSEvent.deltaX/deltaY` 是屏幕坐标下的
/// 逐帧位移，窗口在拖动过程中改变尺寸时不会反馈成抖动。
struct ResizeGripView: NSViewRepresentable {
    var onDrag: (CGSize) -> Void
    var onDragEnd: () -> Void = {}

    func makeNSView(context: Context) -> ResizeGripNSView {
        let view = ResizeGripNSView()
        view.onDrag = onDrag
        view.onDragEnd = onDragEnd
        return view
    }

    func updateNSView(_ nsView: ResizeGripNSView, context: Context) {
        nsView.onDrag = onDrag
        nsView.onDragEnd = onDragEnd
    }
}

final class ResizeGripNSView: NSView {
    var onDrag: ((CGSize) -> Void)?
    var onDragEnd: (() -> Void)?

    private var isDragging = false
    private var isHovering = false
    private var trackingArea: NSTrackingArea?

    override var acceptsFirstResponder: Bool { true }

    /// 浮窗开启了 isMovableByWindowBackground，手柄区域必须自己消费鼠标事件，
    /// 否则按住手柄拖动会变成移动整个窗口。
    override var mouseDownCanMoveWindow: Bool { false }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let trackingArea {
            removeTrackingArea(trackingArea)
        }
        let area = NSTrackingArea(
            rect: bounds,
            options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect],
            owner: self,
            userInfo: nil
        )
        addTrackingArea(area)
        trackingArea = area
    }

    override func resetCursorRects() {
        addCursorRect(bounds, cursor: .crosshair)
    }

    override func mouseEntered(with event: NSEvent) {
        isHovering = true
        needsDisplay = true
    }

    override func mouseExited(with event: NSEvent) {
        isHovering = false
        needsDisplay = true
    }

    override func mouseDown(with event: NSEvent) {
        isDragging = true
        needsDisplay = true
    }

    override func mouseDragged(with event: NSEvent) {
        guard isDragging else { return }
        // deltaY 为正表示向下拖动：向右下拖动时宽高同时增大
        onDrag?(CGSize(width: event.deltaX, height: event.deltaY))
    }

    override func mouseUp(with event: NSEvent) {
        guard isDragging else { return }
        isDragging = false
        needsDisplay = true
        onDragEnd?()
    }

    override func draw(_ dirtyRect: NSRect) {
        super.draw(dirtyRect)

        // 右下角三条 45° 斜线，类似原生窗口的缩放手柄
        let inset: CGFloat = 3.5
        let step: CGFloat = 4.0
        let width = bounds.width

        let path = NSBezierPath()
        path.lineWidth = 1.2
        path.lineCapStyle = .round
        for index in 1...3 {
            let offset = CGFloat(index) * step
            path.move(to: NSPoint(x: width - inset - offset, y: inset))
            path.line(to: NSPoint(x: width - inset, y: inset + offset))
        }

        let base = isDragging ? NSColor.labelColor : NSColor.secondaryLabelColor
        base.withAlphaComponent(isHovering || isDragging ? 0.9 : 0.55).setStroke()
        path.stroke()
    }
}
