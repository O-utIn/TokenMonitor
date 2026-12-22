using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using TokenMonitor.Models;
using TokenMonitor.Providers;

namespace TokenMonitor;

public sealed record BuiltInProviderInfo(string Id, string DisplayName, string AccentHex);

public sealed class MonitorStore : IDisposable
{
    private sealed class MonitorSettings
    {
        public List<string> DisabledProviderIds { get; set; } = [];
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
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _quotaTimer;

    public List<ToolSnapshot> Snapshots { get; private set; } = [];
    public HashSet<string> DisabledProviderIds { get; private set; } = [];
    public List<CustomProviderConfig> CustomConfigs { get; private set; } = [];
    public bool IsRefreshing { get; private set; }
    public DateTime LastRefreshDate { get; private set; } = DateTime.Now;

    public IReadOnlyList<BuiltInProviderInfo> BuiltInProviderInfos =>
        _builtInProviders.Select(p => new BuiltInProviderInfo(p.Id, p.DisplayName, p.AccentHex)).ToList();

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
        SaveSettings();
        ReloadProviders();
    }

    public void ReloadProviders()
    {
        CustomConfigs = CustomConfigProvider.LoadAllCustomConfigs();
        var all = new List<IToolProvider>(_builtInProviders);
        all.AddRange(CustomConfigs.Select(c => new CustomConfigProvider(c)));

        _providers = all.Where(p => !DisabledProviderIds.Contains(p.Id)).ToList();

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
            var settings = new MonitorSettings { DisabledProviderIds = [.. DisabledProviderIds] };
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
