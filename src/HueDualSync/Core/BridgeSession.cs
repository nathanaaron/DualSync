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
    private readonly Func<int> _master;
    private readonly object _gate = new();
    private readonly Queue<(long Ticks, float[] Rgb)> _history = new();
    private float[] _latest = [];
    private int[] _channelIds = [];
    private string[] _channelLights = [];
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

    public BridgeSession(BridgeSettings cfg, Func<Intensity> intensity, Func<int>? masterBrightness = null)
    {
        _cfg = cfg;
        _intensity = intensity;
        _master = masterBrightness ?? (() => 100);
    }

    public async Task StartAsync()
    {
        if (_running) return;
        _running = true;
        SetState(SessionState.Starting, "Connecting…");
        try
        {
            await ConnectAsync();
            if (!await StartSenderUnlessStoppedAsync()) return;
        }
        catch (Exception ex) when (IsTemporary(ex))
        {
            // e.g. the bridge is restarting after a firmware update: keep trying in the background
            await SafeStopRemoteAsync();
            SetState(SessionState.Reconnecting, $"Waiting for the bridge… ({Describe(ex)})");
            Log.Write($"[{_cfg.Name}] not reachable yet, retrying: {Describe(ex)}");
            _ = Task.Run(RetryStartAsync);
        }
        catch (Exception ex)
        {
            _running = false;
            await SafeStopRemoteAsync();
            SetState(SessionState.Failed, Describe(ex));
            Log.Write($"[{_cfg.Name}] start failed: {Describe(ex)}");
            Log.Write($"[{_cfg.Name}] details: {ex}");
        }
    }

    /// <summary>Start sending, unless sync was stopped while connecting – then close the new stream again.</summary>
    private async Task<bool> StartSenderUnlessStoppedAsync()
    {
        if (_running) { StartSender(); return true; }
        _stream?.Dispose();
        _stream = null;
        await SafeStopRemoteAsync();
        SetState(SessionState.Stopped, "Idle");
        return false;
    }

    private void StartSender()
    {
        _sender = new Thread(SendLoop) { IsBackground = true, Name = $"Send {_cfg.Name}", Priority = ThreadPriority.AboveNormal };
        _sender.Start();
    }

    private async Task RetryStartAsync()
    {
        while (_running)
        {
            for (int i = 0; i < 50 && _running; i++) await Task.Delay(100);   // 5 s, stopping promptly
            if (!_running) return;
            try
            {
                await ConnectAsync();
                if (await StartSenderUnlessStoppedAsync()) Log.Write($"[{_cfg.Name}] reachable again");
                return;
            }
            catch (Exception ex) when (IsTemporary(ex))
            {
                SetState(SessionState.Reconnecting, $"Waiting for the bridge… ({Describe(ex)})");
            }
            catch (Exception ex)
            {
                _running = false;
                SetState(SessionState.Failed, Describe(ex));
                Log.Write($"[{_cfg.Name}] start failed: {Describe(ex)}");
                return;
            }
        }
    }

    /// <summary>Errors that go away by themselves: the bridge is unreachable, slow or restarting.</summary>
    public static bool IsTemporary(Exception ex) => ex is HttpRequestException { InnerException: not System.Security.Authentication.AuthenticationException }
        or TaskCanceledException or TimeoutException or BridgeBusyException or System.Net.Sockets.SocketException
        or Org.BouncyCastle.Tls.TlsTimeoutException;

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
        _channelLights = area.Channels.Take(_channelIds.Length).Select(c => c.LightId).ToArray();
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
                float bri = ScreenMapping.CombinedBrightness(_master(), _cfg.Brightness);
                var lights = _channelLights;
                bool white = _cfg.WhitePreview;
                var identify = _cfg.Identify;
                double identifyMs = identify is null ? -1 : Stopwatch.GetElapsedTime(identify.StartTimestamp).TotalMilliseconds;
                if (identifyMs >= ScreenMapping.IdentifyMs) identify = null;
                // keep following the picture during a white preview, so letting go returns straight to it
                for (int i = 0; i < smoothed.Length; i++)
                    smoothed[i] += (target[i] - smoothed[i]) * alpha;
                for (int ch = 0; ch < smoothed.Length; ch += 3)
                {
                    string? light = ch / 3 < lights.Length && lights[ch / 3] != "" ? lights[ch / 3] : null;
                    var sat = SaturationTuning.From(_cfg, light);
                    var wb = WhiteBalance.From(_cfg, light);
                    ScreenMapping.ComposeOutput(smoothed.AsSpan(ch, 3), output.AsSpan(ch, 3), sat, wb, bri, white);
                    if (identify is not null && light == identify.LightId) ScreenMapping.IdentifyFlash(output.AsSpan(ch, 3), identifyMs);
                }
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
        BridgeBusyException => "Bridge is busy or restarting, e.g. after a firmware update",
        Org.BouncyCastle.Tls.TlsTimeoutException => "Entertainment handshake timed out",
        _ => ex.Message
    };
}

/// <summary>Saturation factors (1 = unchanged): the bridge's values times the light's own.</summary>
public readonly record struct SaturationTuning(float Overall, float Red, float Green, float Blue)
{
    public static SaturationTuning From(LightAdjust a) => new(
        Math.Clamp(a.Saturation, 0, BridgeSettings.MaxSaturation) / 100f,
        Math.Clamp(a.SaturationRed, 0, BridgeSettings.MaxColourSaturation) / 100f,
        Math.Clamp(a.SaturationGreen, 0, BridgeSettings.MaxColourSaturation) / 100f,
        Math.Clamp(a.SaturationBlue, 0, BridgeSettings.MaxColourSaturation) / 100f);

    public static SaturationTuning From(BridgeSettings b, string? lightId = null)
    {
        var bridge = From(b.GetAdjust(null));
        if (lightId is null || !b.Lights.TryGetValue(lightId, out var own)) return bridge;
        var l = From(own);
        return new(bridge.Overall * l.Overall, bridge.Red * l.Red, bridge.Green * l.Green, bridge.Blue * l.Blue);
    }
}

/// <summary>
/// White-balance gains per output channel (1 = unchanged), from colour temperature, tint and the
/// red/green/blue gains. A light's own temperature and tint add to the bridge's; gains multiply.
/// </summary>
public readonly record struct WhiteBalance(float Red, float Green, float Blue)
{
    public static WhiteBalance From(BridgeSettings b, string? lightId = null)
    {
        var bridge = b.GetAdjust(null);
        var own = lightId is not null && b.Lights.TryGetValue(lightId, out var l) ? l : LightAdjust.Neutral;
        var (tr, tg, tb) = ColourTemperature.Gains(bridge.Temperature + own.Temperature, bridge.Tint + own.Tint);
        return new(tr * Gain(bridge.WhiteRed) * Gain(own.WhiteRed),
                   tg * Gain(bridge.WhiteGreen) * Gain(own.WhiteGreen),
                   tb * Gain(bridge.WhiteBlue) * Gain(own.WhiteBlue));
    }

    private static float Gain(int percent) => Math.Clamp(percent, BridgeSettings.MinWhite, BridgeSettings.MaxWhite) / 100f;
}

/// <summary>Turns a temperature / tint shift into red, green, blue gains (the largest is 1, so whites never get brighter).</summary>
public static class ColourTemperature
{
    private const double NeutralKelvin = 6500, WarmestKelvin = 2700, CoolestKelvin = 12000;

    /// <summary>Slider position (-100 cooler … +100 warmer) → colour temperature, linear in mired (perceptually even).</summary>
    public static double Kelvin(int shift)
    {
        double s = Math.Clamp(shift, -BridgeSettings.MaxShift, BridgeSettings.MaxShift) / 100.0;
        double m0 = 1e6 / NeutralKelvin;
        double end = 1e6 / (s >= 0 ? WarmestKelvin : CoolestKelvin);
        return 1e6 / (m0 + Math.Abs(s) * (end - m0));
    }

    public static (float R, float G, float B) Gains(int temperature, int tint)
    {
        var (r, g, b) = Rgb(Kelvin(temperature));
        var (r0, g0, b0) = Rgb(NeutralKelvin);
        // ratios are linear light; the bridge takes gamma-encoded RGB, so encode them the same way
        double gr = Math.Pow(r / r0, 1 / 2.2), gg = Math.Pow(g / g0, 1 / 2.2), gb = Math.Pow(b / b0, 1 / 2.2);
        // tint: + takes green away (magenta), - takes red and blue away (green); up to 40 %
        double t = Math.Clamp(tint, -BridgeSettings.MaxShift, BridgeSettings.MaxShift) / 100.0 * 0.4;
        if (t > 0) gg *= 1 - t; else { gr *= 1 + t; gb *= 1 + t; }
        double max = Math.Max(gr, Math.Max(gg, gb));
        return ((float)(gr / max), (float)(gg / max), (float)(gb / max));
    }

    /// <summary>Linear sRGB of a black body (Planckian locus, Kim et al. cubic approximation), luminance 1.</summary>
    private static (double R, double G, double B) Rgb(double k)
    {
        k = Math.Clamp(k, 1667, 25000);
        double x = k <= 4000
            ? -0.2661239e9 / (k * k * k) - 0.2343589e6 / (k * k) + 0.8776956e3 / k + 0.179910
            : -3.0258469e9 / (k * k * k) + 2.1070379e6 / (k * k) + 0.2226347e3 / k + 0.240390;
        double y = k <= 2222 ? -1.1063814 * x * x * x - 1.34811020 * x * x + 2.18555832 * x - 0.20219683
                 : k <= 4000 ? -0.9549476 * x * x * x - 1.37418593 * x * x + 2.09137015 * x - 0.16748867
                 : 3.0817580 * x * x * x - 5.87338670 * x * x + 3.75112997 * x - 0.37001483;
        double X = x / y, Y = 1, Z = (1 - x - y) / y;
        double R = 3.2406 * X - 1.5372 * Y - 0.4986 * Z;
        double G = -0.9689 * X + 1.8758 * Y + 0.0415 * Z;
        double B = 0.0557 * X - 0.2040 * Y + 1.0570 * Z;
        return (Math.Max(R, 1e-4), Math.Max(G, 1e-4), Math.Max(B, 1e-4));
    }
}

public static class ScreenMapping
{
    /// <summary>Master brightness × the bridge's own, both in percent → 0..1.</summary>
    public static float CombinedBrightness(int masterPercent, int bridgePercent) =>
        Math.Clamp(masterPercent, 0, 100) / 100f * (Math.Clamp(bridgePercent, 0, 100) / 100f);

    /// <summary>How long a light flashes when it is picked to adjust.</summary>
    public const double IdentifyMs = 2400;

    /// <summary>Blink full white / off (300 ms each) for identifying a light, whatever the picture is.</summary>
    public static void IdentifyFlash(Span<float> rgb, double elapsedMs) =>
        rgb.Fill(elapsedMs >= 0 && elapsedMs < IdentifyMs && (int)(elapsedMs / 300) % 2 == 0 ? 1f : 0f);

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
