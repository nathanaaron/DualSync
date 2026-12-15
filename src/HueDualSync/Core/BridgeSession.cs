using System.Diagnostics;

namespace HueDualSync.Core;

public enum SessionState { Starting, Streaming, Reconnecting, Stopped, Failed }

/// <summary>
/// Streams to one bridge: maps each entertainment channel to a screen region, keeps a short
/// history of targets for the per-bridge delay, smooths, and sends at ~50 Hz.
/// </summary>
public sealed class BridgeSession
{
    private const int SendHz = 50;

    private readonly BridgeSettings _cfg;
    private readonly Func<Intensity> _intensity;
    private readonly object _gate = new();
    private readonly Queue<(long Ticks, float[] Rgb)> _history = new();
    private float[] _latest = [];
    private int[] _channelIds = [];
    private RectangleF[] _regions = [];
    private EntertainmentArea? _area;
    private EntertainmentStream? _stream;
    private Thread? _sender;
    private volatile bool _running;

    public SessionState State { get; private set; } = SessionState.Stopped;
    public string StatusText { get; private set; } = "Idle";
    public double SendFps { get; private set; }
    public string BridgeId => _cfg.Id;
    public EntertainmentArea? Area => _area;
    public event Action<BridgeSession>? Changed;

    public BridgeSession(BridgeSettings cfg, Func<Intensity> intensity)
    {
        _cfg = cfg;
        _intensity = intensity;
    }

    public async Task StartAsync()
    {
        if (_running) return;
        _running = true;
        SetState(SessionState.Starting, "Connecting…");
        try
        {
            await ConnectAsync();
            _sender = new Thread(SendLoop) { IsBackground = true, Name = $"Send {_cfg.Name}", Priority = ThreadPriority.AboveNormal };
            _sender.Start();
        }
        catch (Exception ex)
        {
            _running = false;
            await SafeStopRemoteAsync();
            SetState(SessionState.Failed, Describe(ex));
            Log.Write($"[{_cfg.Name}] start failed: {ex}");
        }
    }

    private async Task ConnectAsync()
    {
        using var client = HueBridgeClient.For(_cfg);
        var areas = await client.GetEntertainmentAreasAsync();
        var area = areas.FirstOrDefault(a => a.Id == _cfg.EntertainmentAreaId)
                   ?? throw new InvalidOperationException(areas.Count == 0
                       ? "This bridge has no entertainment areas"
                       : "Choose an entertainment area for this bridge");
        if (area.Channels.Count == 0) throw new InvalidOperationException($"'{area.Name}' has no lights");
        _area = area;
        _cfg.EntertainmentAreaName = area.Name;

        _channelIds = area.Channels.Select(c => c.ChannelId).Take(EntertainmentStream.MaxChannels).ToArray();
        _regions = area.Channels.Take(_channelIds.Length).Select(c => ScreenMapping.RegionFor(c.Position)).ToArray();
        lock (_gate) { _history.Clear(); _latest = new float[_channelIds.Length * 3]; }

        await client.StartStreamingAsync(area.Id);
        Log.Write($"[{_cfg.Name}] streaming started on '{area.Name}', channels: " +
                  string.Join(", ", area.Channels.Select(c => $"{c.ChannelId}@({c.Position.X:0.##},{c.Position.Y:0.##},{c.Position.Z:0.##})")));

        _stream = await Task.Run(() => EntertainmentStream.Connect(_cfg.Ip, _cfg.Username, _cfg.ClientKey, area.Id, _channelIds.Length));
        SetState(SessionState.Streaming, $"Streaming to '{area.Name}' ({_channelIds.Length} lights)");
        Log.Write($"[{_cfg.Name}] DTLS connected");
    }

    /// <summary>Called on the capture thread for every new screen frame.</summary>
    public void OnScreen(ScreenImage image)
    {
        var regions = _regions;
        if (!_running || regions.Length == 0) return;
        var rgb = new float[regions.Length * 3];
        for (int i = 0; i < regions.Length; i++)
            image.Average(regions[i], rgb.AsSpan(i * 3, 3));
        PushTargets(rgb);
    }

    /// <summary>Set target colours directly (0..1, 3 per channel, channel order of the area). Used by the test sweep.</summary>
    public void PushTargets(float[] rgb)
    {
        lock (_gate)
        {
            if (rgb.Length != _latest.Length) return;
            _history.Enqueue((Stopwatch.GetTimestamp(), rgb));
            while (_history.Count > 400) _history.Dequeue(); // ~4 s at 100 fps; delay is capped at 2 s
        }
    }

    public int ChannelCount => _channelIds.Length;

    private float[]? TargetFor(long nowTicks)
    {
        long cutoff = nowTicks - (long)(Math.Clamp(_cfg.DelayMs, 0, 2000) / 1000.0 * Stopwatch.Frequency);
        lock (_gate)
        {
            float[]? pick = null;
            // drop entries older than the newest one that is already due
            while (_history.Count > 0 && _history.Peek().Ticks <= cutoff)
                pick = _history.Dequeue().Rgb;
            if (pick != null) _latest = pick;
            return _latest;
        }
    }

    private void SendLoop()
    {
        var smoothed = new float[_channelIds.Length * 3];
        var output = new float[smoothed.Length];
        var period = TimeSpan.FromSeconds(1.0 / SendHz);
        var clock = Stopwatch.StartNew();
        var fpsClock = Stopwatch.StartNew();
        int sent = 0, consecutiveErrors = 0;
        long next = 0;

        while (_running)
        {
            var target = TargetFor(Stopwatch.GetTimestamp());
            if (target != null && target.Length == smoothed.Length)
            {
                float alpha = ScreenMapping.SmoothingAlpha(_intensity());
                float bri = Math.Clamp(_cfg.Brightness, 0, 100) / 100f;
                var sat = SaturationTuning.From(_cfg);
                var wb = WhiteBalance.From(_cfg);
                bool white = _cfg.WhitePreview;
                // keep following the picture during a white preview, so letting go returns straight to it
                for (int i = 0; i < smoothed.Length; i++)
                    smoothed[i] += (target[i] - smoothed[i]) * alpha;
                for (int ch = 0; ch < smoothed.Length; ch += 3)
                    ScreenMapping.ComposeOutput(smoothed.AsSpan(ch, 3), output.AsSpan(ch, 3), sat, wb, bri, white);
                try
                {
                    _stream?.Send(_channelIds, output);
                    sent++;
                    consecutiveErrors = 0;
                }
                catch (Exception ex)
                {
                    if (++consecutiveErrors == 1) Log.Write($"[{_cfg.Name}] send error: {ex.Message}");
                    if (consecutiveErrors >= SendHz) // ~1 s of failures: reconnect
                    {
                        Reconnect();
                        consecutiveErrors = 0;
                    }
                }
            }

            if (fpsClock.ElapsedMilliseconds >= 1000)
            {
                SendFps = sent * 1000.0 / fpsClock.ElapsedMilliseconds;
                sent = 0;
                fpsClock.Restart();
                Changed?.Invoke(this);
            }

            next += period.Ticks;
            var wait = TimeSpan.FromTicks(next) - clock.Elapsed;
            if (wait > TimeSpan.Zero) Thread.Sleep(wait);
            else if (wait < -period * 5) next = clock.Elapsed.Ticks; // fell behind, don't burst
        }
    }

    private void Reconnect()
    {
        SetState(SessionState.Reconnecting, "Connection lost, reconnecting…");
        _stream?.Dispose();
        _stream = null;
        while (_running)
        {
            try
            {
                SafeStopRemoteAsync().GetAwaiter().GetResult();
                ConnectAsync().GetAwaiter().GetResult();
                return;
            }
            catch (Exception ex)
            {
                SetState(SessionState.Reconnecting, $"Reconnecting… ({Describe(ex)})");
                for (int i = 0; i < 30 && _running; i++) Thread.Sleep(100);
            }
        }
    }

    public async Task StopAsync()
    {
        if (!_running && _stream is null) { SetState(SessionState.Stopped, "Idle"); return; }
        _running = false;
        _sender?.Join(2000);
        _sender = null;
        _stream?.Dispose();
        _stream = null;
        await SafeStopRemoteAsync();
        SendFps = 0;
        SetState(SessionState.Stopped, "Idle");
        Log.Write($"[{_cfg.Name}] stopped");
    }

    private async Task SafeStopRemoteAsync()
    {
        if (_area is null) return;
        try
        {
            using var client = HueBridgeClient.For(_cfg);
            await client.StopStreamingAsync(_area.Id);
        }
        catch (Exception ex) { Log.Write($"[{_cfg.Name}] stop request failed: {ex.Message}"); }
    }

    private void SetState(SessionState s, string text)
    {
        State = s;
        StatusText = text;
        Changed?.Invoke(this);
    }

    private static string Describe(Exception ex) => ex switch
    {
        HttpRequestException h when h.InnerException is System.Security.Authentication.AuthenticationException
            => "Bridge certificate changed since pairing – re-pair the bridge",
        HttpRequestException h => $"Bridge not reachable ({h.Message})",
        TaskCanceledException => "Bridge did not answer in time",
        Org.BouncyCastle.Tls.TlsTimeoutException => "Entertainment handshake timed out",
        _ => ex.Message
    };
}

/// <summary>Saturation factors (1 = unchanged) read from a bridge's settings.</summary>
public readonly record struct SaturationTuning(float Overall, float Red, float Green, float Blue)
{
    public static SaturationTuning From(BridgeSettings b) => new(
        Math.Clamp(b.Saturation, 0, BridgeSettings.MaxSaturation) / 100f,
        Math.Clamp(b.SaturationRed, 0, BridgeSettings.MaxColourSaturation) / 100f,
        Math.Clamp(b.SaturationGreen, 0, BridgeSettings.MaxColourSaturation) / 100f,
        Math.Clamp(b.SaturationBlue, 0, BridgeSettings.MaxColourSaturation) / 100f);
}

/// <summary>White-balance gains per output channel (1 = unchanged).</summary>
public readonly record struct WhiteBalance(float Red, float Green, float Blue)
{
    public static WhiteBalance From(BridgeSettings b) => new(
        Math.Clamp(b.WhiteRed, BridgeSettings.MinWhite, BridgeSettings.MaxWhite) / 100f,
        Math.Clamp(b.WhiteGreen, BridgeSettings.MinWhite, BridgeSettings.MaxWhite) / 100f,
        Math.Clamp(b.WhiteBlue, BridgeSettings.MinWhite, BridgeSettings.MaxWhite) / 100f);
}

public static class ScreenMapping
{
    /// <summary>Scale each channel by its white-balance gain, clamped to 0..1.</summary>
    public static void ApplyWhiteBalance(Span<float> rgb, in WhiteBalance wb)
    {
        rgb[0] = Math.Clamp(rgb[0] * wb.Red, 0f, 1f);
        rgb[1] = Math.Clamp(rgb[1] * wb.Green, 0f, 1f);
        rgb[2] = Math.Clamp(rgb[2] * wb.Blue, 0f, 1f);
    }

    /// <summary>
    /// Final colour sent for one channel: saturation, then white balance, then brightness.
    /// With <paramref name="showWhite"/> the picture is replaced by full white (used while white balance is adjusted).
    /// </summary>
    public static void ComposeOutput(ReadOnlySpan<float> picture, Span<float> output, in SaturationTuning sat,
                                     in WhiteBalance wb, float brightness, bool showWhite)
    {
        if (showWhite) output.Fill(1f);
        else
        {
            picture.CopyTo(output);
            ApplySaturation(output, sat);
        }
        ApplyWhiteBalance(output, wb);
        for (int c = 0; c < 3; c++) output[c] *= brightness;
    }

    /// <summary>
    /// Map an entertainment-area position to the screen region it samples.
    /// x: -1 left … 1 right. z: -1 floor … 1 ceiling → bottom … top of the screen.
    /// y (front/back) is not used for the region; lights behind you mirror the same side.
    /// </summary>
    public static RectangleF RegionFor(ChannelPosition p)
    {
        const float w = 0.34f, h = 0.40f;
        float cx = (float)Math.Clamp((p.X + 1) / 2, 0, 1);
        float cy = (float)Math.Clamp((1 - p.Z) / 2, 0, 1);
        float left = Math.Clamp(cx - w / 2, 0, 1 - w);
        float top = Math.Clamp(cy - h / 2, 0, 1 - h);
        return new RectangleF(left, top, w, h);
    }

    /// <summary>
    /// Scale saturation of one RGB colour (0..1) around its luminance, keeping brightness.
    /// factor 0 = grey, 1 = unchanged, 2 = twice as far from grey. Results are clamped to 0..1.
    /// </summary>
    public static void ApplySaturation(Span<float> rgb, float factor)
    {
        if (factor == 1f) return;
        float luma = 0.2126f * rgb[0] + 0.7152f * rgb[1] + 0.0722f * rgb[2];
        for (int i = 0; i < 3; i++)
            rgb[i] = Math.Clamp(luma + (rgb[i] - luma) * factor, 0f, 1f);
    }

    /// <summary>
    /// Saturation factor for one colour: the overall factor times the per-colour factor, where the
    /// per-colour factor is interpolated by hue between red (0°), green (120°) and blue (240°).
    /// </summary>
    public static float SaturationFactor(ReadOnlySpan<float> rgb, in SaturationTuning t)
    {
        if (t.Red == t.Green && t.Green == t.Blue) return t.Overall * t.Red;
        float r = rgb[0], g = rgb[1], b = rgb[2];
        float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b)), chroma = max - min;
        if (chroma < 1e-4f) return t.Overall;   // grey: saturation has no effect anyway
        float h = max == r ? (g - b) / chroma : max == g ? 2 + (b - r) / chroma : 4 + (r - g) / chroma;
        h = (h * 60 + 360) % 360;
        float perColour = h < 120 ? Lerp(t.Red, t.Green, h / 120)
                        : h < 240 ? Lerp(t.Green, t.Blue, (h - 120) / 120)
                        : Lerp(t.Blue, t.Red, (h - 240) / 120);
        return t.Overall * perColour;

        static float Lerp(float a, float c, float x) => a + (c - a) * x;
    }

    /// <summary>Apply overall + per-colour saturation to one colour in place.</summary>
    public static void ApplySaturation(Span<float> rgb, in SaturationTuning t) => ApplySaturation(rgb, SaturationFactor(rgb, t));

    /// <summary>Per-send (50 Hz) exponential smoothing factor.</summary>
    public static float SmoothingAlpha(Intensity i) => i switch
    {
        Intensity.Subtle => 0.05f,
        Intensity.Moderate => 0.12f,
        Intensity.High => 0.25f,
        _ => 0.55f
    };
}
