using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using TokenMonitor.Models;
using TokenMonitor.Providers;

namespace TokenMonitor;

public sealed record BuiltInProviderInfo(string Id, string DisplayName, string AccentHex);

public sealed record ProviderRowInfo(string Id, string DisplayName, string AccentHex, bool IsBuiltIn);

public sealed class MonitorStore : IDisposable
{
    private sealed class MonitorSettings
    {
        public List<string> DisabledProviderIds { get; set; } = [];
        public List<string> ProviderOrder { get; set; } = [];
    }

    private static string SettingsPath => Path.Combine(CustomConfigProvider.ConfigRootDir, "settings.json");

    private readonly List<IToolProvider> _builtInProviders =
    [
        new AntigravityProvider(),
        new CodexProvider(),
        new WorkBuddyCNProvider(),
        new WorkBuddyAIProvider(),
        new DeepSeekHarnessProvider()
    ];

    private List<IToolProvider> _providers = [];
    private List<IToolProvider> _allOrderedProviders = [];
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _quotaTimer;

    public List<ToolSnapshot> Snapshots { get; private set; } = [];
    public HashSet<string> DisabledProviderIds { get; private set; } = [];
    public List<CustomProviderConfig> CustomConfigs { get; private set; } = [];
    public List<string> ProviderOrder { get; private set; } = [];
    public bool IsRefreshing { get; private set; }
    public DateTime LastRefreshDate { get; private set; } = DateTime.Now;

    public IReadOnlyList<BuiltInProviderInfo> BuiltInProviderInfos =>
        _builtInProviders.Select(p => new BuiltInProviderInfo(p.Id, p.DisplayName, p.AccentHex)).ToList();

    /// <summary>设置页展示的所有工具（内置 + 自定义），按用户自定义顺序排列。</summary>
    public IReadOnlyList<ProviderRowInfo> ProviderRows
    {
        get
        {
            var builtInIds = _builtInProviders.Select(p => p.Id).ToHashSet();
            return _allOrderedProviders
                .Select(p => new ProviderRowInfo(p.Id, p.DisplayName, p.AccentHex, builtInIds.Contains(p.Id)))
                .ToList();
        }
    }

    public event Action? SnapshotsUpdated;

    public MonitorStore()
    {
        LoadSettings();
        ReloadProviders();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _statusTimer.Tick += async (_, _) => await RefreshStatusesAsync();
        _statusTimer.Start();

        _quotaTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _quotaTimer.Tick += async (_, _) => await RefreshQuotasAsync();
        _quotaTimer.Start();

        _ = RefreshAllAsync();
    }

    public bool IsProviderEnabled(string id) => !DisabledProviderIds.Contains(id);

    public void SetProviderEnabled(string id, bool enabled)
    {
        if (enabled)
            DisabledProviderIds.Remove(id);
        else
            DisabledProviderIds.Add(id);

        SaveSettings();
        ReloadProviders();
        if (enabled)
        {
            _ = RefreshAllAsync();
        }
    }

    public void SaveCustomProvider(CustomProviderConfig config)
    {
        CustomConfigProvider.SaveCustomConfig(config);
        ReloadProviders();
        _ = RefreshAllAsync();
    }

    public void DeleteCustomProvider(string id)
    {
        CustomConfigProvider.DeleteCustomConfig(id);
        DisabledProviderIds.Remove(id);
        ProviderOrder.RemoveAll(x => x == id);
        SaveSettings();
        ReloadProviders();
    }

    /// <summary>将工具列表按用户保存的顺序排序；未记录过的新工具保持默认位置（追加到末尾）。</summary>
    private List<IToolProvider> ApplyUserOrder(List<IToolProvider> list)
    {
        var orderIndex = new Dictionary<string, int>();
        for (var i = 0; i < ProviderOrder.Count; i++)
        {
            orderIndex.TryAdd(ProviderOrder[i], i);
        }

        return list
            .Select((provider, index) => (provider, index))
            .OrderBy(t => orderIndex.TryGetValue(t.provider.Id, out var order) ? order : int.MaxValue)
            .ThenBy(t => t.index)
            .Select(t => t.provider)
            .ToList();
    }

    /// <summary>保存新的工具顺序并立即刷新浮窗。</summary>
    public void SetProviderOrder(IEnumerable<string> ids)
    {
        var allIds = _allOrderedProviders.Select(p => p.Id).ToList();
        var allSet = allIds.ToHashSet();
        // 只保留仍然存在的 id，并补齐缺失的 id（避免丢工具）
        var cleaned = ids.Where(allSet.Contains).Distinct().ToList();
        foreach (var id in allIds)
        {
            if (!cleaned.Contains(id)) cleaned.Add(id);
        }

        ProviderOrder = cleaned;
        SaveSettings();
        ReloadProviders();
    }

    /// <summary>上移 / 下移一位（direction 为 -1 上移，+1 下移）。</summary>
    public void MoveProvider(string id, int direction)
    {
        var ids = ProviderRows.Select(r => r.Id).ToList();
        var index = ids.IndexOf(id);
        if (index < 0) return;
        var target = index + direction;
        if (target < 0 || target >= ids.Count) return;

        (ids[index], ids[target]) = (ids[target], ids[index]);
        SetProviderOrder(ids);
    }

    public void ReloadProviders()
    {
        CustomConfigs = CustomConfigProvider.LoadAllCustomConfigs();
        var all = new List<IToolProvider>(_builtInProviders);
        all.AddRange(CustomConfigs.Select(c => new CustomConfigProvider(c)));

        var ordered = ApplyUserOrder(all);
        _allOrderedProviders = ordered;
        _providers = ordered.Where(p => !DisabledProviderIds.Contains(p.Id)).ToList();

        var existingById = Snapshots.ToDictionary(s => s.Id);
        Snapshots = _providers.Select(p =>
            existingById.TryGetValue(p.Id, out var existing)
                ? existing
                : new ToolSnapshot
                {
                    Id = p.Id,
                    Name = p.DisplayName,
                    AccentHex = p.AccentHex,
                    TaskState = ToolTaskState.NotStarted,
                    TaskSummary = "正在检测..."
                }).ToList();

        SnapshotsUpdated?.Invoke();
    }

    public async Task RefreshAllAsync()
    {
        IsRefreshing = true;
        SnapshotsUpdated?.Invoke();

        await Task.WhenAll(RefreshStatusesAsync(), RefreshQuotasAsync());

        IsRefreshing = false;
        LastRefreshDate = DateTime.Now;
        SnapshotsUpdated?.Invoke();
    }

    public async Task RefreshStatusesAsync()
    {
        var tasks = _providers.Select(async p => (p.Id, Result: await p.FetchStatusAsync()));
        var results = await Task.WhenAll(tasks);

        foreach (var (id, result) in results)
        {
            var snap = Snapshots.FirstOrDefault(s => s.Id == id);
            if (snap is not null)
            {
                snap.TaskState = result.State;
                snap.TaskSummary = result.Summary;
            }
        }

        LastRefreshDate = DateTime.Now;
        SnapshotsUpdated?.Invoke();
    }

    public async Task RefreshQuotasAsync()
    {
        var tasks = _providers.Select(async p => (p.Id, Quota: await p.FetchQuotaAsync()));
        var results = await Task.WhenAll(tasks);

        foreach (var (id, quota) in results)
        {
            var snap = Snapshots.FirstOrDefault(s => s.Id == id);
            if (snap is not null)
            {
                snap.Quota = quota;
            }
        }

        LastRefreshDate = DateTime.Now;
        SnapshotsUpdated?.Invoke();
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var settings = JsonSerializer.Deserialize<MonitorSettings>(File.ReadAllText(SettingsPath));
            if (settings is not null)
            {
                DisabledProviderIds = [.. settings.DisabledProviderIds];
                ProviderOrder = [.. settings.ProviderOrder];
            }
        }
        catch
        {
            // Ignore corrupt settings
        }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(CustomConfigProvider.ConfigRootDir);
            var settings = new MonitorSettings
            {
                DisabledProviderIds = [.. DisabledProviderIds],
                ProviderOrder = [.. ProviderOrder]
            };
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings));
        }
        catch
        {
            // Ignore write errors
        }
    }

    public void Dispose()
    {
        _statusTimer.Stop();
        _quotaTimer.Stop();
    }
}
