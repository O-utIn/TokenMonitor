import Foundation
import CryptoKit

// MARK: - WorkBuddy 额度采集（经客户端本地 IPC）
//
// WorkBuddy 两版客户端（海外版 WorkBuddy AI / 中国大陆版 WorkBuddy）都不会把积分额度落盘，
// 但都在本地开了一条受保护的 IPC（wbipc），并注册了通用 HTTP 转发管道 `wb.request`。
// 请求由客户端进程发出，自动携带当前登录态（Bearer token / X-User-Id / X-Enterprise-Id），
// 所以 TokenMonitor 只需要提供接口路径，不接触也不保存任何凭据。
//
// 协议（取自两版客户端 _main_server.js 的 startWbipcBroker / createWbRequestPipe）：
//   1. Unix domain socket，NDJSON 帧（一行一个 JSON）
//   2. 握手：session_hello -> session_challenge -> HMAC-SHA256(ticket, transcript) 证明
//      -> session_prove -> session_hello_ack
//   3. broker/GetPipe {"pipe":"wb.request"} -> {"channel":"c:wb.request"}
//   4. JSON-RPC：{"id":n,"method":"c:wb.request/http.fetch","mode":"call","params":{method,path,headers?,body_b64?}}

enum WorkBuddyInstance {
    case cn
    case ai

    /// 两版数据根目录互相隔离
    var configDirectoryName: String {
        switch self {
        case .cn: return ".workbuddy"
        case .ai: return ".workbuddy-ai"
        }
    }

    var fallbackModelName: String {
        switch self {
        case .cn: return "国内版"
        case .ai: return "海外版"
        }
    }

    var lastQuotaCacheFileName: String {
        switch self {
        case .cn: return "workbuddy_cn_last_quota.json"
        case .ai: return "workbuddy_ai_last_quota.json"
        }
    }
}

struct WorkBuddyEndpoint {
    let endpoint: String
    let ticket: String
}

enum WbipcError: Error, LocalizedError {
    case notInstalled
    case noEndpoint(String)
    case connect(String)
    case io(String)
    case timeout
    case closed
    case handshake(String)
    case protocolError(String)
    case api(String)

    var errorDescription: String? {
        switch self {
        case .notInstalled: return "未检测到 WorkBuddy 客户端"
        case .noEndpoint(let msg): return msg
        case .connect(let msg): return "连接 WorkBuddy 失败：\(msg)"
        case .io(let msg): return "IPC 读写失败：\(msg)"
        case .timeout: return "WorkBuddy 响应超时"
        case .closed: return "WorkBuddy 已关闭连接"
        case .handshake(let msg): return "IPC 握手失败：\(msg)"
        case .protocolError(let msg): return "IPC 协议错误：\(msg)"
        case .api(let msg): return "额度接口失败：\(msg)"
        }
    }
}

/// 最小可用的 wbipc 客户端（Unix socket + NDJSON + HMAC 握手 + JSON-RPC）。
final class WbipcConnection {
    private var fd: Int32 = -1
    private var buffer = Data()
    private var nextId = 0
    private var channel: String?
    private let endpoint: String
    private let ticket: String
    private let timeoutSeconds: Int32

    init(endpoint: String, ticket: String, timeoutSeconds: Int32 = 8) {
        self.endpoint = endpoint
        self.ticket = ticket
        self.timeoutSeconds = timeoutSeconds
    }

    deinit {
        close()
    }

    func close() {
        if fd >= 0 {
            Darwin.close(fd)
            fd = -1
        }
    }

    // MARK: 连接与握手

    func connectAndHandshake() throws {
        fd = try Self.openSocket(path: endpoint, timeoutSeconds: timeoutSeconds)

        let clientNonce = Self.randomBase64URL(byteCount: 12)
        let ticketId = String(Self.sha256Hex(ticket).prefix(16))
        try sendFrame([
            "type": "session_hello",
            "protocol_min": 1,
            "protocol_max": 1,
            "client_nonce": clientNonce,
            "ticket_id": ticketId,
            "client": ["kind": "float", "id": "tokenmonitor"]
        ])

        let challenge = try readFrame()
        if (challenge["type"] as? String) == "session_hello_error" {
            throw WbipcError.handshake("握手被拒绝：\((challenge["code"] as? String) ?? "unknown")")
        }
        guard (challenge["type"] as? String) == "session_challenge",
              let serverNonce = challenge["server_nonce"] as? String,
              let serverProof = challenge["server_proof"] as? String else {
            throw WbipcError.handshake("未收到 session_challenge")
        }

        let expected = Self.proof(ticket: ticket, server: true, endpoint: endpoint, clientNonce: clientNonce, serverNonce: serverNonce)
        guard expected == serverProof else {
            throw WbipcError.handshake("服务端证明校验失败")
        }

        let clientProof = Self.proof(ticket: ticket, server: false, endpoint: endpoint, clientNonce: clientNonce, serverNonce: serverNonce)
        try sendFrame(["type": "session_prove", "client_proof": clientProof])

        let ack = try readFrame()
        guard (ack["type"] as? String) == "session_hello_ack" else {
            let code = (ack["code"] as? String) ?? "unknown"
            throw WbipcError.handshake("握手被拒绝：\(code)")
        }
    }

    // MARK: JSON-RPC

    func rpc(method: String, params: [String: Any]? = nil, mode: String? = nil) throws -> [String: Any] {
        nextId += 1
        let id = nextId
        var frame: [String: Any] = ["jsonrpc": "2.0", "id": id, "method": method]
        if let params { frame["params"] = params }
        if let mode { frame["mode"] = mode }
        try sendFrame(frame)

        // 跳过非本次请求的帧（理论上不会出现，防御性处理）
        for _ in 0..<8 {
            let reply = try readFrame()
            guard (reply["id"] as? Int) == id || (reply["id"] as? NSNumber)?.intValue == id else { continue }
            if let error = reply["error"] as? [String: Any] {
                let code = (error["code"] as? String) ?? "E_RPC"
                let message = (error["message"] as? String) ?? "rpc failed"
                throw WbipcError.api("\(code) \(message)")
            }
            return (reply["result"] as? [String: Any]) ?? [:]
        }
        throw WbipcError.protocolError("未收到 RPC 响应")
    }

    private func resolveChannel() throws -> String {
        if let channel { return channel }
        let result = try rpc(method: "broker/GetPipe", params: ["pipe": "wb.request"])
        guard let name = result["channel"] as? String else {
            throw WbipcError.protocolError("GetPipe 未返回 channel")
        }
        channel = name
        return name
    }

    /// 经客户端转发 HTTP 请求（只允许 content-type / accept 两个请求头）。
    func httpFetch(method: String, path: String, body: Data? = nil) throws -> (status: Int, body: Data) {
        let channel = try resolveChannel()
        var params: [String: Any] = ["method": method, "path": path]
        if let body, !body.isEmpty {
            params["headers"] = ["content-type": "application/json"]
            params["body_b64"] = body.base64EncodedString()
        }
        let result = try rpc(method: "\(channel)/http.fetch", params: params, mode: "call")
        let status = (result["status"] as? Int) ?? (result["status"] as? NSNumber)?.intValue ?? 0
        let bodyB64 = (result["body_b64"] as? String) ?? ""
        return (status, Data(base64Encoded: bodyB64) ?? Data())
    }

    /// 转发并解析 JSON；非 2xx 或业务 code != 0 抛错。
    func jsonFetch(method: String, path: String, body: [String: Any]? = nil) throws -> [String: Any] {
        let payload: Data?
        if let body {
            payload = try JSONSerialization.data(withJSONObject: body)
        } else {
            payload = method == "GET" ? nil : Data("{}".utf8)
        }
        let response = try httpFetch(method: method, path: path, body: payload)
        guard let json = try? JSONSerialization.jsonObject(with: response.body) as? [String: Any] else {
            throw WbipcError.api("HTTP \(response.status) 返回非 JSON")
        }
        guard (200..<300).contains(response.status) else {
            let msg = (json["msg"] as? String) ?? (json["message"] as? String) ?? ""
            throw WbipcError.api("HTTP \(response.status) \(msg)".trimmingCharacters(in: .whitespaces))
        }
        if let code = json["code"], let codeValue = WorkBuddyNumbers.int(code), codeValue != 0 {
            let msg = (json["msg"] as? String) ?? ""
            throw WbipcError.api("code=\(Int(codeValue)) \(msg)")
        }
        return json
    }

    // MARK: 帧读写

    private func sendFrame(_ frame: [String: Any]) throws {
        var data = try JSONSerialization.data(withJSONObject: frame)
        data.append(0x0A)
        try writeAll(data)
    }

    private func readFrame() throws -> [String: Any] {
        while true {
            if let newline = buffer.firstIndex(of: 0x0A) {
                let line = buffer.subdata(in: buffer.startIndex..<newline)
                buffer.removeSubrange(buffer.startIndex...newline)
                if line.isEmpty { continue }
                guard let json = try? JSONSerialization.jsonObject(with: line) as? [String: Any] else {
                    throw WbipcError.protocolError("收到非法 JSON 帧")
                }
                return json
            }
            try fill()
        }
    }

    private func fill() throws {
        var chunk = [UInt8](repeating: 0, count: 4096)
        let n = Darwin.recv(fd, &chunk, chunk.count, 0)
        if n > 0 {
            buffer.append(contentsOf: chunk[0..<n])
        } else if n == 0 {
            throw WbipcError.closed
        } else {
            let err = errno
            if err == EAGAIN || err == EWOULDBLOCK { throw WbipcError.timeout }
            throw WbipcError.io(String(cString: strerror(err)))
        }
    }

    private func writeAll(_ data: Data) throws {
        try data.withUnsafeBytes { (raw: UnsafeRawBufferPointer) in
            guard let base = raw.bindMemory(to: UInt8.self).baseAddress else { return }
            var offset = 0
            while offset < data.count {
                let n = Darwin.send(fd, base + offset, data.count - offset, 0)
                if n > 0 {
                    offset += n
                } else if n < 0 && errno == EINTR {
                    continue
                } else {
                    throw WbipcError.io(String(cString: strerror(errno)))
                }
            }
        }
    }

    // MARK: 平台细节

    private static func openSocket(path: String, timeoutSeconds: Int32) throws -> Int32 {
        let pathBytes = Array(path.utf8)
        var addr = sockaddr_un()
        let maxPath = MemoryLayout.size(ofValue: addr.sun_path)
        guard pathBytes.count < maxPath else {
            throw WbipcError.connect("socket 路径过长")
        }

        let fd = socket(AF_UNIX, SOCK_STREAM, 0)
        guard fd >= 0 else {
            throw WbipcError.connect("socket() 失败")
        }

        // 防止对端关闭后写入触发 SIGPIPE 让 TokenMonitor 崩溃
        var one: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &one, socklen_t(MemoryLayout<Int32>.size))

        var tv = timeval(tv_sec: Int(timeoutSeconds), tv_usec: 0)
        let tvSize = socklen_t(MemoryLayout<timeval>.size)
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, tvSize)
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &tv, tvSize)

        addr.sun_family = sa_family_t(AF_UNIX)
        withUnsafeMutableBytes(of: &addr.sun_path) { raw in
            for (index, byte) in pathBytes.enumerated() {
                raw[index] = byte
            }
            raw[pathBytes.count] = 0
        }

        let rc = withUnsafePointer(to: &addr) { ptr in
            ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                Darwin.connect(fd, sa, socklen_t(MemoryLayout<sockaddr_un>.size))
            }
        }
        guard rc == 0 else {
            let err = errno
            Darwin.close(fd)
            if err == ENOENT || err == ECONNREFUSED {
                throw WbipcError.noEndpoint("WorkBuddy 未启动或未登录")
            }
            throw WbipcError.connect(String(cString: strerror(err)))
        }
        return fd
    }

    private static func randomBase64URL(byteCount: Int) -> String {
        var bytes = [UInt8]()
        bytes.reserveCapacity(byteCount)
        for _ in 0..<byteCount {
            bytes.append(UInt8.random(in: 0...255))
        }
        return Data(bytes).base64URLNoPadding
    }

    private static func sha256Hex(_ text: String) -> String {
        SHA256.hash(data: Data(text.utf8)).map { String(format: "%02x", $0) }.joined()
    }

    /// HMAC-SHA256(ticket, transcript)，transcript 每段前置 4 字节大端长度。
    private static func proof(ticket: String, server: Bool, endpoint: String, clientNonce: String, serverNonce: String) -> String {
        let parts = [server ? "wbipc-s" : "wbipc-c", "1", endpoint, clientNonce, serverNonce]
        var transcript = Data()
        for part in parts {
            let bytes = Data(part.utf8)
            var length = UInt32(bytes.count).bigEndian
            transcript.append(Data(bytes: &length, count: 4))
            transcript.append(bytes)
        }
        let key = SymmetricKey(data: Data(ticket.utf8))
        let mac = HMAC<SHA256>.authenticationCode(for: transcript, using: key)
        return Data(mac).base64URLNoPadding
    }
}

private extension Data {
    var base64URLNoPadding: String {
        base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .replacingOccurrences(of: "=", with: "")
    }
}

// MARK: - 数值解析辅助

enum WorkBuddyNumbers {
    static func double(_ any: Any?) -> Double? {
        if let value = any as? Double { return value }
        if let value = any as? Int { return Double(value) }
        if let value = any as? NSNumber { return value.doubleValue }
        if let text = any as? String { return Double(text) }
        return nil
    }

    /// 与客户端 toCount 一致：非数值 / <=0 记 0
    static func count(_ any: Any?) -> Double {
        guard let value = double(any), value.isFinite, value > 0 else { return 0 }
        return value
    }

    static func int(_ any: Any?) -> Double? {
        double(any)
    }
}

// MARK: - 额度服务

enum WorkBuddyQuotaService {
    private static let paidPackageCodes: [String] = [
        "TCACA_code_002_AkiJS3ZHF5", "TCACA_code_003_FAnt7lcmRT", "TCACA_code_005_maRGyrHhw1",
        "TCACA_code_023_4xbGhMrE6q", "TCACA_code_026_BaESVICNoi", "TCACA_code_027_0FCGVA6vSa",
        "TCACA_code_006_DbXS0lrypC", "TCACA_code_009_0XmEQc2xOf", "TCACA_code_036_lupO5WgNdG",
        "TCACA_code_038_OhvqZtiPKr", "TCACA_code_039_KRcQj7wUat", "TCACA_code_040_mi",
        "TCACA_code_028_NtpWi0jzXs", "TCACA_code_029_6wCGEWquyY", "TCACA_code_030_BjSt89qTvr",
        "TCACA_code_037_WxOD3MpI2o"
    ]

    private static let freePackageCodes: [String] = [
        "TCACA_code_001_PqouKr6QWV", "TCACA_code_007_nzdH5h4Nl0",
        "TCACA_code_008_cfWoLwvjU4", "TCACA_code_035_ArVxJcGDsm"
    ]

    /// 套餐码 -> 展示档位（仅用于文案，不参与数值）
    private static let editionByCodePrefix: [String: String] = [
        "TCACA_code_002": "Pro",
        "TCACA_code_003": "Pro",
        "TCACA_code_005": "Pro",
        "TCACA_code_039": "Pro 试用",
        "TCACA_code_040": "Pro 试用",
        "TCACA_code_023": "青春版",
        "TCACA_code_026": "进阶版",
        "TCACA_code_027": "旗舰版",
        "TCACA_code_006": "赠送",
        "TCACA_code_001": "免费",
        "TCACA_code_007": "活动赠送",
        "TCACA_code_008": "免费",
        "TCACA_code_035": "免费"
    ]

    struct FetchResult {
        let quota: QuotaInfo?
        let failureReason: String?
    }

    // MARK: 对外入口

    static func fetchQuota(instance: WorkBuddyInstance, timeoutSeconds: Int32 = 8) async -> FetchResult {
        await withCheckedContinuation { continuation in
            DispatchQueue.global(qos: .utility).async {
                let result = fetchQuotaSync(instance: instance, timeoutSeconds: timeoutSeconds)
                continuation.resume(returning: result)
            }
        }
    }

    // MARK: 缓存（沿用上次成功值）

    private static var cacheDirectory: String {
        NSHomeDirectory() + "/.config/tokenmonitor"
    }

    static func saveLastQuota(_ quota: QuotaInfo, for instance: WorkBuddyInstance) {
        let path = cacheDirectory + "/" + instance.lastQuotaCacheFileName
        try? FileManager.default.createDirectory(atPath: cacheDirectory, withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(quota) {
            try? data.write(to: URL(fileURLWithPath: path), options: .atomic)
        }
    }

    static func loadLastQuota(for instance: WorkBuddyInstance) -> QuotaInfo? {
        let path = cacheDirectory + "/" + instance.lastQuotaCacheFileName
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: path)),
              let info = try? JSONDecoder().decode(QuotaInfo.self, from: data) else {
            return nil
        }
        return info
    }

    // MARK: 同步取数

    private static func fetchQuotaSync(instance: WorkBuddyInstance, timeoutSeconds: Int32) -> FetchResult {
        let configDir = NSHomeDirectory() + "/" + instance.configDirectoryName
        guard FileManager.default.fileExists(atPath: configDir) else {
            return FetchResult(quota: nil, failureReason: "未检测到 WorkBuddy 客户端")
        }

        let endpointFile = configDir + "/wbipc/endpoint.json"
        guard let data = try? Data(contentsOf: URL(fileURLWithPath: endpointFile)),
              let json = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let endpoint = json["endpoint"] as? String,
              let ticket = json["ticket"] as? String,
              !endpoint.isEmpty, !ticket.isEmpty else {
            return FetchResult(quota: nil, failureReason: "WorkBuddy 未启动或未登录")
        }

        let client = WbipcConnection(endpoint: endpoint, ticket: ticket, timeoutSeconds: timeoutSeconds)
        defer { client.close() }

        do {
            try client.connectAndHandshake()
            return try fetchWithClient(client: client, instance: instance)
        } catch {
            let message = (error as? WbipcError)?.errorDescription ?? error.localizedDescription
            return FetchResult(quota: nil, failureReason: message)
        }
    }

    private static func fetchWithClient(client: WbipcConnection, instance: WorkBuddyInstance) throws -> FetchResult {
        // 1. 当前账号（判断是否企业账号）
        let accountsResponse = try? client.jsonFetch(method: "GET", path: "/console/accounts")
        let accounts = (accountsResponse?["data"] as? [String: Any])?["accounts"] as? [[String: Any]] ?? []
        let account = accounts.first(where: { ($0["lastLogin"] as? Bool) == true }) ?? accounts.first
        let enterpriseId = (account?["enterpriseId"] as? String) ?? ""

        // 2. 企业账号走企业额度接口（客户端会自动注入 X-Enterprise-Id）
        if !enterpriseId.isEmpty {
            let response = try client.jsonFetch(method: "POST", path: "/billing/meter/get-enterprise-user-usage", body: [:])
            let data = (response["data"] as? [String: Any]) ?? [:]
            let limitNum = WorkBuddyNumbers.double(data["limit_num"] ?? data["limitNum"]) ?? 0
            let usedNum = WorkBuddyNumbers.double(data["used_num"] ?? data["usedNum"]) ?? 0
            let unlimited = limitNum == -1
            let enterpriseName = (account?["enterpriseName"] as? String) ?? "企业版"
            let info = QuotaInfo(
                used: unlimited ? usedNum : usedNum,
                limit: unlimited ? nil : limitNum,
                remaining: unlimited ? nil : max(limitNum - usedNum, 0),
                unit: .credits,
                modelName: enterpriseName,
                resetDescription: nil,
                statusMessage: unlimited ? String(format: "不限额 · 已用 %.1f", usedNum) : nil,
                subQuotas: nil,
                lastUpdated: Date()
            )
            return FetchResult(quota: info, failureReason: nil)
        }

        // 3. 个人账号：额度汇总
        let summaryResponse = try client.jsonFetch(method: "POST", path: "/billing/meter/get-user-resource-summary", body: [:])
        let summaryData = (summaryResponse["data"] as? [String: Any]) ?? [:]
        let packages = summaryData["Packages"] as? [[String: Any]] ?? []

        var total = 0.0
        var remaining = 0.0
        var used = 0.0
        for package in packages {
            let cycleTotal = WorkBuddyNumbers.count(package["CycleTotalCapacity"])
            let cycleRemain = WorkBuddyNumbers.count(package["CycleRemainCapacity"])
            let cycleUsed = WorkBuddyNumbers.count(package["CycleUsedCapacity"])
            total += cycleTotal
            remaining += cycleRemain
            used += cycleUsed
        }

        let packageName = (summaryData["SubscriptionPackageName"] as? String) ?? ""
        let isPaid = (summaryData["IsPaidUser"] as? Bool) ?? false
        let subscriptionCode = (summaryData["SubscriptionPackageCode"] as? String) ?? ""

        var modelName = packageName
        if modelName.isEmpty {
            modelName = editionLabel(subscriptionCode: subscriptionCode, packages: packages) ?? instance.fallbackModelName
        }

        // 4. 可选增强：查周期重置时间（失败不影响主数据）
        var resetDescription: String? = nil
        if !packages.isEmpty {
            resetDescription = fetchResetDescription(client: client, isPaid: isPaid, summaryPackages: packages)
        }

        if packages.isEmpty {
            let info = QuotaInfo(
                used: nil,
                limit: nil,
                remaining: nil,
                unit: .credits,
                modelName: modelName.isEmpty ? instance.fallbackModelName : modelName,
                resetDescription: nil,
                statusMessage: "未找到积分包（账号可能未开通套餐）",
                subQuotas: nil,
                lastUpdated: Date()
            )
            return FetchResult(quota: info, failureReason: nil)
        }

        let info = QuotaInfo(
            used: used,
            limit: total,
            remaining: remaining,
            unit: .credits,
            modelName: modelName,
            resetDescription: resetDescription,
            statusMessage: nil,
            subQuotas: nil,
            lastUpdated: Date()
        )
        return FetchResult(quota: info, failureReason: nil)
    }

    /// 查询套餐周期结束时间（= 额度重置时间）。仅取容量最大的那个包的 CycleEndTime。
    private static func fetchResetDescription(client: WbipcConnection, isPaid: Bool, summaryPackages: [[String: Any]]) -> String? {
        let codes = summaryPackages.compactMap { $0["PackageCode"] as? String }.filter { !$0.isEmpty }
        let packageCodes = codes.isEmpty ? (isPaid ? paidPackageCodes : freePackageCodes) : codes

        var body: [String: Any] = [
            "PageNumber": 1,
            "PageSize": 50,
            "PackageCodes": packageCodes,
            "Status": [0, 1, 2, 3]
        ]
        let path: String
        if isPaid {
            path = "/billing/meter/get-user-resource-paid-packages"
            body["NeedRenewInfo"] = true
        } else {
            path = "/billing/meter/get-user-resource-free-packages"
            let formatter = DateFormatter()
            formatter.locale = Locale(identifier: "en_US_POSIX")
            formatter.dateFormat = "yyyy-MM-dd"
            let day = formatter.string(from: Date())
            body["SlicePeriodStartTime"] = "\(day) 00:00:00"
            body["SlicePeriodEndTime"] = "\(day) 23:59:59"
        }

        guard let response = try? client.jsonFetch(method: "POST", path: path, body: body),
              let data = response["data"] as? [String: Any],
              let accounts = data["Accounts"] as? [[String: Any]] else {
            return nil
        }

        var bestEnd: String? = nil
        var bestCapacity = -1.0
        for item in accounts {
            guard let end = item["CycleEndTime"] as? String, !end.isEmpty else { continue }
            let capacity = WorkBuddyNumbers.count(item["CycleCapacitySizePrecise"])
            if capacity > bestCapacity {
                bestCapacity = capacity
                bestEnd = end
            }
        }

        guard let end = bestEnd, let date = parseBillingDate(end) else { return nil }
        let output = DateFormatter()
        output.locale = Locale(identifier: "zh_CN")
        output.dateFormat = "MM-dd HH:mm"
        return "重置 \(output.string(from: date))"
    }

    private static func parseBillingDate(_ text: String) -> Date? {
        if text.allSatisfy({ $0.isNumber }), let ms = Double(text) {
            return Date(timeIntervalSince1970: ms / 1000.0)
        }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH:mm:ss"
        return formatter.date(from: text)
    }

    private static func editionLabel(subscriptionCode: String, packages: [[String: Any]]) -> String? {
        if !subscriptionCode.isEmpty, let label = editionByCodePrefix[String(subscriptionCode.prefix(14))] {
            return label
        }
        for package in packages {
            if let code = package["PackageCode"] as? String,
               let label = editionByCodePrefix[String(code.prefix(14))] {
                return label
            }
        }
        return nil
    }
}
