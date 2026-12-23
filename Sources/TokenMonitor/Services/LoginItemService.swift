import Foundation
import ServiceManagement

/// 开机自启（登录项）管理，使用 macOS 13+ 的 SMAppService.mainApp。
enum LoginItemService {
    static var isEnabled: Bool {
        guard #available(macOS 13.0, *) else { return false }
        return SMAppService.mainApp.status == .enabled
    }

    static func setEnabled(_ enabled: Bool) throws {
        guard #available(macOS 13.0, *) else {
            throw NSError(domain: "TokenMonitor", code: 1,
                          userInfo: [NSLocalizedDescriptionKey: "系统版本不支持登录项设置（需 macOS 13 及以上）"])
        }
        if enabled {
            try SMAppService.mainApp.register()
        } else {
            try SMAppService.mainApp.unregister()
        }
    }
}
