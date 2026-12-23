using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TokenMonitor.Models;
using TokenMonitor.Providers;

namespace TokenMonitor.Services;

/// <summary>
/// WorkBuddy 两版客户端（海外版 WorkBuddy AI / 中国大陆版 WorkBuddy）的积分额度采集。
///
/// 客户端不会把积分额度落盘，但都在本地开了一条受保护的 IPC（wbipc），并注册了通用 HTTP 转发管道
/// `wb.request`：请求由客户端进程发出，自动携带当前登录态（Bearer token / X-User-Id / X-Enterprise-Id），
/// 因此这里只提供接口路径，不接触也不保存任何凭据。
///
/// 协议：Unix domain socket（Windows 上为命名管道 \\.\pipe\wbipc-*），NDJSON 帧；
/// session_hello -> session_challenge -> HMAC-SHA256(ticket, transcript) 证明 -> session_hello_ack；
/// broker/GetPipe {"pipe":"wb.request"} -> c:wb.request/http.fetch（JSON-RPC，顶层 mode=call）。
/// </summary>
public enum WorkBuddyInstance
{
    CN,
    AI
}

public sealed class WbipcException : Exception
{
    public WbipcException(string message) : base(message) { }
}

internal sealed class WbipcTransport : IDisposable
{
    private readonly Stream _stream;
    private readonly byte[] _buffer = new byte[8192];
    private int _length;

    private WbipcTransport(Stream stream)
    {
        _stream = stream;
    }

    public static async Task<WbipcTransport> ConnectAsync(string endpoint, int timeoutMs, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);

        if (endpoint.StartsWith(@"\\.\pipe\", StringComparison.OrdinalIgnoreCase))
        {
            var pipeName = endpoint[@"\\.\pipe\".Length..];
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(timeoutCts.Token);
                return new WbipcTransport(pipe);
            }
            catch
            {
                pipe.Dispose();
                throw;
            }
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), timeoutCts.Token);
            return new WbipcTransport(new NetworkStream(socket, ownsSocket: true));
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task WriteLineAsync(string line, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(line + "\n");
        await _stream.WriteAsync(bytes, ct);
        await _stream.FlushAsync(ct);
    }

    public async Task<string?> ReadLineAsync(CancellationToken ct)
    {
        while (true)
        {
            var newline = Array.IndexOf(_buffer, (byte)'\n', 0, _length);
            if (newline >= 0)
            {
                var line = Encoding.UTF8.GetString(_buffer, 0, newline);
                var remaining = _length - newline - 1;
                if (remaining > 0)
                {
                    Buffer.BlockCopy(_buffer, newline + 1, _buffer, 0, remaining);
                }
                _length = remaining;
                if (line.Length > 0) return line;
                continue;
            }

            if (_length >= _buffer.Length)
            {
                throw new WbipcException("wbipc 帧过大");
            }

            var read = await _stream.ReadAsync(_buffer.AsMemory(_length), ct);
            if (read <= 0) return null;
            _length += read;
        }
    }

    public void Dispose() => _stream.Dispose();
}

internal sealed class WbipcClient : IDisposable
{
    private readonly WbipcTransport _transport;
    private readonly string _endpoint;
    private readonly string _ticket;
    private int _nextId;
    private string? _channel;

    public WbipcClient(WbipcTransport transport, string endpoint, string ticket)
    {
        _transport = transport;
        _endpoint = endpoint;
        _ticket = ticket;
    }

    public async Task HandshakeAsync(CancellationToken ct)
    {
        var clientNonce = RandomBase64Url(12);
        var ticketId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_ticket))).ToLowerInvariant()[..16];

        await SendAsync(new Dictionary<string, object?>
        {
            ["type"] = "session_hello",
            ["protocol_min"] = 1,
            ["protocol_max"] = 1,
            ["client_nonce"] = clientNonce,
            ["ticket_id"] = ticketId,
            ["client"] = new Dictionary<string, object?> { ["kind"] = "float", ["id"] = "tokenmonitor" }
        }, ct);

        var challenge = await ReadFrameAsync(ct) ?? throw new WbipcException("握手失败：未收到 session_challenge");
        if (GetString(challenge, "type") == "session_hello_error")
        {
            throw new WbipcException("握手被拒绝：" + (GetString(challenge, "code") ?? "unknown"));
        }
        if (GetString(challenge, "type") != "session_challenge")
        {
            throw new WbipcException("握手失败：响应类型异常");
        }

        var serverNonce = GetString(challenge, "server_nonce") ?? string.Empty;
        var serverProof = GetString(challenge, "server_proof") ?? string.Empty;
        var expectedProof = BuildProof(server: true, clientNonce: clientNonce, serverNonce: serverNonce);
        if (!FixedTimeEquals(expectedProof, serverProof))
        {
            throw new WbipcException("握手失败：服务端证明校验不通过");
        }

        await SendAsync(new Dictionary<string, object?>
        {
            ["type"] = "session_prove",
            ["client_proof"] = BuildProof(server: false, clientNonce: clientNonce, serverNonce: serverNonce)
        }, ct);

        var ack = await ReadFrameAsync(ct) ?? throw new WbipcException("握手失败：未收到 session_hello_ack");
        if (GetString(ack, "type") != "session_hello_ack")
        {
            throw new WbipcException("握手被拒绝：" + (GetString(ack, "code") ?? "unknown"));
        }
    }

    public async Task<(int Status, string Body)> HttpFetchAsync(string method, string path, string? bodyJson, CancellationToken ct)
    {
        var channel = await ResolveChannelAsync(ct);
        var parameters = new Dictionary<string, object?>
        {
            ["method"] = method,
            ["path"] = path
        };
        if (!string.IsNullOrEmpty(bodyJson))
        {
            parameters["headers"] = new Dictionary<string, object?> { ["content-type"] = "application/json" };
            parameters["body_b64"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(bodyJson));
        }

        var result = await RpcAsync($"{channel}/http.fetch", parameters, "call", ct);
        var status = result.TryGetProperty("status", out var statusEl) && statusEl.TryGetInt32(out var statusValue) ? statusValue : 0;
        var bodyB64 = GetString(result, "body_b64") ?? string.Empty;
        var body = Encoding.UTF8.GetString(Convert.FromBase64String(bodyB64));
        return (status, body);
    }

    private async Task<string> ResolveChannelAsync(CancellationToken ct)
    {
        if (_channel is not null) return _channel;
        var result = await RpcAsync("broker/GetPipe", new Dictionary<string, object?> { ["pipe"] = "wb.request" }, null, ct);
        var channel = GetString(result, "channel") ?? throw new WbipcException("GetPipe 未返回 channel");
        _channel = channel;
        return channel;
    }

    private async Task<JsonElement> RpcAsync(string method, Dictionary<string, object?>? parameters, string? mode, CancellationToken ct)
    {
        var id = ++_nextId;
        var frame = new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method
        };
        if (parameters is not null) frame["params"] = parameters;
        if (mode is not null) frame["mode"] = mode;
        await SendAsync(frame, ct);

        for (var attempt = 0; attempt < 8; attempt++)
        {
            var reply = await ReadFrameAsync(ct) ?? throw new WbipcException("wbipc 连接已关闭");
            if (!reply.TryGetProperty("id", out var replyIdEl) || !replyIdEl.TryGetInt32(out var replyId) || replyId != id)
            {
                continue;
            }
            if (reply.TryGetProperty("error", out var error))
            {
                var code = GetString(error, "code") ?? "E_RPC";
                var message = GetString(error, "message") ?? "rpc failed";
                throw new WbipcException($"{code} {message}");
            }
            if (reply.TryGetProperty("result", out var result))
            {
                return result;
            }
            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }

        throw new WbipcException("wbipc 未返回结果");
    }

    private async Task SendAsync(Dictionary<string, object?> frame, CancellationToken ct)
    {
        await _transport.WriteLineAsync(JsonSerializer.Serialize(frame), ct);
    }

    private async Task<JsonElement?> ReadFrameAsync(CancellationToken ct)
    {
        var line = await _transport.ReadLineAsync(ct);
        if (line is null) return null;
        using var doc = JsonDocument.Parse(line);
        return doc.RootElement.Clone();
    }

    private string BuildProof(bool server, string clientNonce, string serverNonce)
    {
        var parts = new[] { server ? "wbipc-s" : "wbipc-c", "1", _endpoint, clientNonce, serverNonce };
        using var ms = new MemoryStream();
        foreach (var part in parts)
        {
            var bytes = Encoding.UTF8.GetBytes(part);
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)bytes.Length);
            ms.Write(length);
            ms.Write(bytes);
        }
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(_ticket));
        return Base64Url(hmac.ComputeHash(ms.ToArray()));
    }

    private static bool FixedTimeEquals(string left, string right)
    {
        var a = Encoding.UTF8.GetBytes(left);
        var b = Encoding.UTF8.GetBytes(right);
        return a.Length == b.Length && a.Length > 0 && CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string RandomBase64Url(int byteCount)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Base64Url(bytes);
    }

    private static string Base64Url(byte[] bytes)
    {
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    internal static string? GetString(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    public void Dispose()
    {
        _transport.Dispose();
    }
}

public static class WorkBuddyQuotaService
{
    private static readonly string[] PaidPackageCodes =
    [
        "TCACA_code_002_AkiJS3ZHF5", "TCACA_code_003_FAnt7lcmRT", "TCACA_code_005_maRGyrHhw1",
        "TCACA_code_023_4xbGhMrE6q", "TCACA_code_026_BaESVICNoi", "TCACA_code_027_0FCGVA6vSa",
        "TCACA_code_006_DbXS0lrypC", "TCACA_code_009_0XmEQc2xOf", "TCACA_code_036_lupO5WgNdG",
        "TCACA_code_038_OhvqZtiPKr", "TCACA_code_039_KRcQj7wUat", "TCACA_code_040_mi",
        "TCACA_code_028_NtpWi0jzXs", "TCACA_code_029_6wCGEWquyY", "TCACA_code_030_BjSt89qTvr",
        "TCACA_code_037_WxOD3MpI2o"
    ];

    private static readonly string[] FreePackageCodes =
    [
        "TCACA_code_001_PqouKr6QWV", "TCACA_code_007_nzdH5h4Nl0",
        "TCACA_code_008_cfWoLwvjU4", "TCACA_code_035_ArVxJcGDsm"
    ];

    private static string HomeDir => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public static string ConfigDir(WorkBuddyInstance instance) =>
        Path.Combine(HomeDir, instance == WorkBuddyInstance.CN ? ".workbuddy" : ".workbuddy-ai");

    /// <summary>
    /// WorkBuddy 客户端在 Windows 上的数据目录并不固定（可能是 %USERPROFILE%\.workbuddy(-ai)，
    /// 也可能在 %APPDATA% / %LOCALAPPDATA% 下），这里给出候选目录并兜底扫描含 workbuddy 的目录。
    /// </summary>
    public static IEnumerable<string> ConfigDirCandidates(WorkBuddyInstance instance)
    {
        var home = HomeDir;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<string>();

        void Add(string? dir)
        {
            if (!string.IsNullOrWhiteSpace(dir) && seen.Add(dir)) results.Add(dir);
        }

        if (instance == WorkBuddyInstance.CN)
        {
            Add(Path.Combine(home, ".workbuddy"));
            Add(Path.Combine(appData, "workbuddy"));
            Add(Path.Combine(appData, "WorkBuddy"));
            Add(Path.Combine(localAppData, "WorkBuddy"));
            Add(Path.Combine(localAppData, "workbuddy"));
            Add(Path.Combine(localAppData, "Programs", "WorkBuddy"));
        }
        else
        {
            Add(Path.Combine(home, ".workbuddy-ai"));
            Add(Path.Combine(appData, "workbuddy-ai"));
            Add(Path.Combine(appData, "WorkBuddyAI"));
            Add(Path.Combine(appData, "WorkBuddy AI"));
            Add(Path.Combine(localAppData, "WorkBuddyAI"));
            Add(Path.Combine(localAppData, "Programs", "WorkBuddy AI"));
        }

        // 兜底：扫描常见目录下名字含 workbuddy 的子目录，按目录名区分国内版 / 海外版
        foreach (var root in new[] { home, appData, localAppData, Path.Combine(localAppData, "Programs") })
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            string[] children;
            try
            {
                children = Directory.GetDirectories(root);
            }
            catch
            {
                continue;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (!name.Contains("workbuddy", StringComparison.OrdinalIgnoreCase)) continue;
                if (ClassifyInstance(child) == instance) Add(child);
            }
        }

        return results;
    }

    private static WorkBuddyInstance ClassifyInstance(string dir)
    {
        var lower = dir.ToLowerInvariant();
        if (lower.Contains("workbuddy-ai") || lower.Contains("workbuddy ai") ||
            lower.Contains("workbuddyai") || lower.Contains("workbuddy_ai"))
        {
            return WorkBuddyInstance.AI;
        }
        return WorkBuddyInstance.CN;
    }

    /// <summary>找到指定版本的 wbipc endpoint.json（返回 endpoint 路径与所在数据目录）。</summary>
    public static (string? EndpointPath, string? ConfigDir) FindEndpoint(WorkBuddyInstance instance)
    {
        foreach (var dir in ConfigDirCandidates(instance))
        {
            var endpoint = Path.Combine(dir, "wbipc", "endpoint.json");
            if (File.Exists(endpoint)) return (endpoint, dir);

            var legacy = Path.Combine(dir, "endpoint.json");
            if (File.Exists(legacy)) return (legacy, dir);
        }
        return (null, null);
    }

    public static string CachePath(WorkBuddyInstance instance) =>
        Path.Combine(CustomConfigProvider.ConfigRootDir,
            instance == WorkBuddyInstance.CN ? "workbuddy_cn_last_quota.json" : "workbuddy_ai_last_quota.json");

    /// <summary>诊断用：列出候选目录与 endpoint 查找结果。</summary>
    public static string DescribeEnvironment()
    {
        var sb = new StringBuilder();
        foreach (var instance in new[] { WorkBuddyInstance.CN, WorkBuddyInstance.AI })
        {
            sb.AppendLine($"WorkBuddy {(instance == WorkBuddyInstance.CN ? "CN" : "AI")}:");
            var (endpoint, dir) = FindEndpoint(instance);
            sb.AppendLine($"  endpoint found: {endpoint ?? "no"}");
            if (dir is not null) sb.AppendLine($"  config dir: {dir}");
            foreach (var candidate in ConfigDirCandidates(instance))
            {
                if (!Directory.Exists(candidate)) continue;
                var ep = Path.Combine(candidate, "wbipc", "endpoint.json");
                sb.AppendLine($"  candidate exists: {candidate} (wbipc/endpoint.json: {File.Exists(ep)})");
            }
        }
        return sb.ToString().TrimEnd();
    }

    public static void SaveLastQuota(QuotaInfo quota, WorkBuddyInstance instance)
    {
        try
        {
            Directory.CreateDirectory(CustomConfigProvider.ConfigRootDir);
            File.WriteAllText(CachePath(instance), JsonSerializer.Serialize(quota));
        }
        catch
        {
            // 缓存写入失败不影响展示
        }
    }

    public static QuotaInfo? LoadLastQuota(WorkBuddyInstance instance)
    {
        try
        {
            var path = CachePath(instance);
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<QuotaInfo>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    public static async Task<(QuotaInfo? Quota, string? FailureReason)> FetchAsync(
        WorkBuddyInstance instance, int timeoutMs = 8000, CancellationToken ct = default)
    {
        var (endpointPath, _) = FindEndpoint(instance);
        if (endpointPath is null)
        {
            var hasClientDir = ConfigDirCandidates(instance).Any(Directory.Exists);
            return (null, hasClientDir ? "WorkBuddy 未启动或未登录" : "未检测到 WorkBuddy 客户端");
        }

        string endpoint;
        string ticket;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(endpointPath));
            endpoint = WbipcClient.GetString(doc.RootElement, "endpoint") ?? string.Empty;
            ticket = WbipcClient.GetString(doc.RootElement, "ticket") ?? string.Empty;
        }
        catch
        {
            return (null, "读取 WorkBuddy 端点失败");
        }

        if (string.IsNullOrEmpty(endpoint) || string.IsNullOrEmpty(ticket))
        {
            return (null, "WorkBuddy 端点信息不完整");
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeoutMs);
        try
        {
            using var transport = await WbipcTransport.ConnectAsync(endpoint, timeoutMs, timeoutCts.Token);
            using var client = new WbipcClient(transport, endpoint, ticket);
            await client.HandshakeAsync(timeoutCts.Token);
            return await FetchWithClientAsync(client, instance, timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            return (null, "WorkBuddy 响应超时");
        }
        catch (Exception ex)
        {
            var message = ex.Message;
            if (message.Contains("No such file", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("refused", StringComparison.OrdinalIgnoreCase) ||
                message.Contains("cannot find", StringComparison.OrdinalIgnoreCase))
            {
                message = "WorkBuddy 未启动或未登录";
            }
            return (null, message);
        }
    }

    private static async Task<(QuotaInfo? Quota, string? FailureReason)> FetchWithClientAsync(
        WbipcClient client, WorkBuddyInstance instance, CancellationToken ct)
    {
        // 1. 当前账号（判断是否企业账号）
        string? enterpriseId = null;
        string? enterpriseName = null;
        try
        {
            var (status, body) = await client.HttpFetchAsync("GET", "/console/accounts", null, ct);
            if (status is >= 200 and < 300)
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("data", out var data) &&
                    data.TryGetProperty("accounts", out var accounts) &&
                    accounts.ValueKind == JsonValueKind.Array)
                {
                    JsonElement? active = null;
                    foreach (var account in accounts.EnumerateArray())
                    {
                        active ??= account;
                        if (account.TryGetProperty("lastLogin", out var lastLogin) && lastLogin.ValueKind == JsonValueKind.True)
                        {
                            active = account;
                            break;
                        }
                    }
                    if (active is { } current)
                    {
                        enterpriseId = WbipcClient.GetString(current, "enterpriseId");
                        enterpriseName = WbipcClient.GetString(current, "enterpriseName");
                    }
                }
            }
        }
        catch
        {
            // 账号接口失败不阻断额度查询
        }

        // 2. 企业账号走企业额度接口（客户端会自动注入 X-Enterprise-Id）
        if (!string.IsNullOrEmpty(enterpriseId))
        {
            var (status, body) = await client.HttpFetchAsync("POST", "/billing/meter/get-enterprise-user-usage", "{}", ct);
            EnsureOk(status, body);
            using var doc = JsonDocument.Parse(body);
            var data = doc.RootElement.TryGetProperty("data", out var inner) ? inner : doc.RootElement;
            var limitNum = Number(data, "limit_num") ?? Number(data, "limitNum") ?? 0;
            var usedNum = Number(data, "used_num") ?? Number(data, "usedNum") ?? 0;
            var unlimited = limitNum == -1;
            return (new QuotaInfo
            {
                Used = usedNum,
                Limit = unlimited ? null : limitNum,
                Remaining = unlimited ? null : Math.Max(limitNum - usedNum, 0),
                Unit = QuotaUnit.Credits,
                ModelName = string.IsNullOrEmpty(enterpriseName) ? "企业版" : enterpriseName,
                StatusMessage = unlimited ? $"不限额 · 已用 {usedNum:F1}" : null,
                LastUpdated = DateTime.Now
            }, null);
        }

        // 3. 个人账号：额度汇总
        var (summaryStatus, summaryBody) = await client.HttpFetchAsync("POST", "/billing/meter/get-user-resource-summary", "{}", ct);
        EnsureOk(summaryStatus, summaryBody);

        double total = 0, remaining = 0, used = 0;
        var packageCodes = new List<string>();
        var packageName = string.Empty;
        var isPaid = false;
        var subscriptionCode = string.Empty;

        using (var doc = JsonDocument.Parse(summaryBody))
        {
            var data = doc.RootElement.TryGetProperty("data", out var inner) ? inner : default;
            if (data.ValueKind == JsonValueKind.Object)
            {
                if (data.TryGetProperty("Packages", out var packages) && packages.ValueKind == JsonValueKind.Array)
                {
                    foreach (var package in packages.EnumerateArray())
                    {
                        total += Count(Number(package, "CycleTotalCapacity"));
                        remaining += Count(Number(package, "CycleRemainCapacity"));
                        used += Count(Number(package, "CycleUsedCapacity"));
                        var code = WbipcClient.GetString(package, "PackageCode");
                        if (!string.IsNullOrEmpty(code)) packageCodes.Add(code);
                    }
                }
                packageName = WbipcClient.GetString(data, "SubscriptionPackageName") ?? string.Empty;
                isPaid = data.TryGetProperty("IsPaidUser", out var paidEl) && paidEl.ValueKind == JsonValueKind.True;
                subscriptionCode = WbipcClient.GetString(data, "SubscriptionPackageCode") ?? string.Empty;
            }
        }

        var modelName = packageName;
        if (string.IsNullOrEmpty(modelName))
        {
            modelName = ResolveEditionLabel(subscriptionCode, packageCodes)
                        ?? (instance == WorkBuddyInstance.CN ? "国内版" : "海外版");
        }

        if (packageCodes.Count == 0)
        {
            return (new QuotaInfo
            {
                Unit = QuotaUnit.Credits,
                ModelName = modelName,
                StatusMessage = "未找到积分包（账号可能未开通套餐）",
                LastUpdated = DateTime.Now
            }, null);
        }

        var resetDescription = await FetchResetDescriptionAsync(client, isPaid, packageCodes, ct);

        return (new QuotaInfo
        {
            Used = used,
            Limit = total,
            Remaining = remaining,
            Unit = QuotaUnit.Credits,
            ModelName = modelName,
            ResetDescription = resetDescription,
            LastUpdated = DateTime.Now
        }, null);
    }

    /// <summary>查询套餐周期结束时间（= 额度重置时间）。仅取容量最大的那个包的 CycleEndTime。</summary>
    private static async Task<string?> FetchResetDescriptionAsync(
        WbipcClient client, bool isPaid, List<string> packageCodes, CancellationToken ct)
    {
        var codes = packageCodes.Count > 0 ? packageCodes : (isPaid ? PaidPackageCodes : FreePackageCodes).ToList();
        var body = new Dictionary<string, object?>
        {
            ["PageNumber"] = 1,
            ["PageSize"] = 50,
            ["PackageCodes"] = codes,
            ["Status"] = new[] { 0, 1, 2, 3 }
        };

        string path;
        if (isPaid)
        {
            path = "/billing/meter/get-user-resource-paid-packages";
            body["NeedRenewInfo"] = true;
        }
        else
        {
            path = "/billing/meter/get-user-resource-free-packages";
            var day = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            body["SlicePeriodStartTime"] = $"{day} 00:00:00";
            body["SlicePeriodEndTime"] = $"{day} 23:59:59";
        }

        try
        {
            var (status, responseBody) = await client.HttpFetchAsync("POST", path, JsonSerializer.Serialize(body), ct);
            if (status < 200 || status >= 300) return null;

            using var doc = JsonDocument.Parse(responseBody);
            if (!doc.RootElement.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("Accounts", out var accounts) ||
                accounts.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            string? bestEnd = null;
            var bestCapacity = -1.0;
            foreach (var item in accounts.EnumerateArray())
            {
                var end = WbipcClient.GetString(item, "CycleEndTime");
                if (string.IsNullOrEmpty(end)) continue;
                var capacity = Count(Number(item, "CycleCapacitySizePrecise"));
                if (capacity > bestCapacity)
                {
                    bestCapacity = capacity;
                    bestEnd = end;
                }
            }

            if (bestEnd is null) return null;
            if (!DateTime.TryParseExact(bestEnd, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endTime) &&
                !DateTime.TryParse(bestEnd, CultureInfo.InvariantCulture, DateTimeStyles.None, out endTime))
            {
                return null;
            }
            return $"重置 {endTime:MM-dd HH:mm}";
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveEditionLabel(string subscriptionCode, List<string> packageCodes)
    {
        var table = new Dictionary<string, string>
        {
            ["TCACA_code_002"] = "Pro",
            ["TCACA_code_003"] = "Pro",
            ["TCACA_code_005"] = "Pro",
            ["TCACA_code_039"] = "Pro 试用",
            ["TCACA_code_040"] = "Pro 试用",
            ["TCACA_code_023"] = "青春版",
            ["TCACA_code_026"] = "进阶版",
            ["TCACA_code_027"] = "旗舰版",
            ["TCACA_code_006"] = "赠送",
            ["TCACA_code_001"] = "免费",
            ["TCACA_code_007"] = "活动赠送",
            ["TCACA_code_008"] = "免费",
            ["TCACA_code_035"] = "免费"
        };

        if (!string.IsNullOrEmpty(subscriptionCode) &&
            table.TryGetValue(subscriptionCode[..Math.Min(14, subscriptionCode.Length)], out var bySubscription))
        {
            return bySubscription;
        }

        foreach (var code in packageCodes)
        {
            if (table.TryGetValue(code[..Math.Min(14, code.Length)], out var byPackage))
            {
                return byPackage;
            }
        }
        return null;
    }

    private static void EnsureOk(int status, string body)
    {
        if (status < 200 || status >= 300)
        {
            throw new WbipcException($"HTTP {status}");
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("code", out var codeEl) && ToDouble(codeEl) is { } code && code != 0)
        {
            var msg = WbipcClient.GetString(doc.RootElement, "msg") ?? string.Empty;
            throw new WbipcException($"code={(int)code} {msg}".Trim());
        }
    }

    private static double? Number(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value)) return null;
        return ToDouble(value);
    }

    private static double? ToDouble(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number => value.TryGetDouble(out var number) ? number : null,
        JsonValueKind.String => double.TryParse(value.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
        _ => null
    };

    /// <summary>与客户端 toCount 一致：非数值 / &lt;=0 记 0。</summary>
    private static double Count(double? value) => value is { } number && double.IsFinite(number) && number > 0 ? number : 0;
}

/// <summary>
/// WorkBuddy 两版共用的取数/回退逻辑：
/// 1. 手动覆盖文件（~/.config/tokenmonitor/workbuddy_*_quota.json）优先；
/// 2. 经客户端本地 IPC 实时读取积分额度；
/// 3. 拉不到数据时沿用上次成功值（内存 -> 磁盘缓存），不把界面清空成占位。
/// </summary>
public sealed class WorkBuddyQuotaResolver
{
    private readonly WorkBuddyInstance _instance;
    private QuotaInfo? _lastValidQuota;

    public WorkBuddyQuotaResolver(WorkBuddyInstance instance)
    {
        _instance = instance;
    }

    private IEnumerable<string> OverridePaths => _instance == WorkBuddyInstance.CN
        ? new[]
        {
            Path.Combine(CustomConfigProvider.ConfigRootDir, "workbuddy_cn_quota.json"),
            Path.Combine(CustomConfigProvider.ConfigRootDir, "workbuddy_quota.json")
        }
        : new[] { Path.Combine(CustomConfigProvider.ConfigRootDir, "workbuddy_ai_quota.json") };

    public async Task<QuotaInfo?> FetchQuotaAsync()
    {
        foreach (var path in OverridePaths)
        {
            var cached = CustomConfigProvider.ReadQuotaFile(path);
            if (cached is not null)
            {
                _lastValidQuota = cached;
                return cached;
            }
        }

        var (quota, failureReason) = await WorkBuddyQuotaService.FetchAsync(_instance);
        if (quota is not null)
        {
            _lastValidQuota = quota;
            WorkBuddyQuotaService.SaveLastQuota(quota, _instance);
            return quota;
        }

        if (_lastValidQuota is not null) return _lastValidQuota;

        var diskCached = WorkBuddyQuotaService.LoadLastQuota(_instance);
        if (diskCached is not null)
        {
            _lastValidQuota = diskCached;
            return diskCached;
        }

        return new QuotaInfo
        {
            Unit = QuotaUnit.Credits,
            ModelName = _instance == WorkBuddyInstance.CN ? "国内版" : "海外版",
            StatusMessage = failureReason ?? "等待 WorkBuddy 启动",
            LastUpdated = DateTime.Now
        };
    }
}
