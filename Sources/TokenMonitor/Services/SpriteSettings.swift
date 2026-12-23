import AppKit

/// 桌面精灵（悬浮球）偏好设置
enum SpriteSettings {
    static let enabledKey = "TokenMonitor.spriteEnabled"
    static let originKey = "TokenMonitor.spriteOrigin"
    static let didChangeNotification = Notification.Name("TokenMonitor.spriteEnabledDidChange")

    static var isEnabled: Bool {
        get { UserDefaults.standard.bool(forKey: enabledKey) }
        set {
            UserDefaults.standard.set(newValue, forKey: enabledKey)
            NotificationCenter.default.post(name: didChangeNotification, object: newValue)
        }
    }

    static var savedOrigin: NSPoint? {
        guard let text = UserDefaults.standard.string(forKey: originKey) else { return nil }
        return NSPointFromString(text)
    }

    static func saveOrigin(_ origin: NSPoint) {
        UserDefaults.standard.set(NSStringFromPoint(origin), forKey: originKey)
    }
}
