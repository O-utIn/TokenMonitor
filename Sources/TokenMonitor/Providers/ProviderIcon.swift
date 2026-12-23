import AppKit

/// 内置工具的原生应用图标（打包在 Resources/icons 下）。
/// 自定义工具没有原生图标，继续使用用户选择的 SF Symbol。
enum ProviderIcon {
    private static let fileNameByProvider: [String: String] = [
        "antigravity": "antigravity",
        "codex": "codex",
        "workbuddy_cn": "workbuddy",
        "workbuddy_ai": "workbuddy",
        "deepseek_harness": "deepseek"
    ]

    private static var cache: [String: NSImage?] = [:]

    static func image(for providerId: String) -> NSImage? {
        if let cached = cache[providerId] {
            return cached
        }
        guard let name = fileNameByProvider[providerId] else {
            cache[providerId] = NSImage?.none
            return nil
        }

        let url = Bundle.module.url(forResource: name, withExtension: "png", subdirectory: "icons")
            ?? Bundle.module.url(forResource: name, withExtension: "png")
        let image = url.flatMap { NSImage(contentsOf: $0) }
        image?.isTemplate = false
        cache[providerId] = image
        return image
    }
}
