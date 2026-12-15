namespace HueDualSync.Core;

/// <summary>One screen capture feeding any number of independently started/stopped bridge sessions.</summary>
public sealed class SyncEngine : IDisposable
{
    private readonly AppSettings _settings;
    private readonly ScreenSampler _sampler = new();
    private readonly Dictionary<string, BridgeSession> _sessions = new();
    private readonly object _gate = new();

    public bool IsRunning { get; private set; }
    public double CaptureFps => _sampler.Fps;
    public event Action<BridgeSession>? SessionChanged;

    public SyncEngine(AppSettings settings)
    {
        _settings = settings;
        _sampler.Frame += image =>
        {
            BridgeSession[] sessions;
            lock (_gate) sessions = _sessions.Values.ToArray();
            foreach (var s in sessions) s.OnScreen(image);
        };
    }

    public IReadOnlyList<DisplayChoice> GetDisplays() => _sampler.GetDisplays();

    public BridgeSession? SessionFor(string bridgeId)
    {
        lock (_gate) return _sessions.GetValueOrDefault(bridgeId);
    }

    public async Task StartAsync()
    {
        if (IsRunning) return;
        IsRunning = true;
        _sampler.Start(_settings.DisplayDeviceName);
        var starts = _settings.Bridges.Where(b => b.Enabled && b.IsPaired).Select(StartBridgeAsync).ToList();
        if (starts.Count == 0) Log.Write("Sync started, but no bridge is enabled");
        await Task.WhenAll(starts);
    }

    /// <summary>Start (or restart) one bridge while syncing.</summary>
    public async Task StartBridgeAsync(BridgeSettings b)
    {
        if (!IsRunning) return;
        await StopBridgeAsync(b);
        var session = new BridgeSession(b, () => _settings.Intensity, () => _settings.MasterBrightness);
        session.Changed += s => SessionChanged?.Invoke(s);
        lock (_gate) _sessions[b.Id] = session;
        await session.StartAsync();
    }

    public async Task StopBridgeAsync(BridgeSettings b)
    {
        BridgeSession? s;
        lock (_gate)
        {
            if (!_sessions.Remove(b.Id, out s)) return;
        }
        await s.StopAsync();
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        IsRunning = false;
        _sampler.Stop();
        BridgeSession[] sessions;
        lock (_gate)
        {
            sessions = _sessions.Values.ToArray();
            _sessions.Clear();
        }
        await Task.WhenAll(sessions.Select(s => s.StopAsync()));
    }

    public void Dispose()
    {
        StopAsync().GetAwaiter().GetResult();
        _sampler.Dispose();
    }
}
