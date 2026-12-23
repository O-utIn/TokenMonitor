import AppKit
import SwiftUI

final class FloatingPanel: NSPanel {
    static let minimumSize = NSSize(width: 260, height: 180)
    static let maximumSize = NSSize(width: 640, height: 900)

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
        self.isMovableByWindowBackground = true
        self.hidesOnDeactivate = false
        self.minSize = Self.minimumSize
        self.maxSize = Self.maximumSize
    }

    override var canBecomeKey: Bool { true }
    override var canBecomeMain: Bool { false }
}
