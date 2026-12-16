using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HueDualSync.Core;

public enum BridgeKind { DiyHue, HueBridge }

public enum Intensity { Subtle, Moderate, High, Intense }

public enum AppTheme { Dark, Light, System }

/// <summary>Flash a light (by entertainment id), starting at a <see cref="System.Diagnostics.Stopwatch"/> timestamp.</summary>
public sealed record IdentifyRequest(string LightId, long StartTimestamp);

/// <summary>
/// Colour adjustments for all of a bridge's lights, or for one light on top of those.
/// Percentages are 100 = unchanged; temperature and tint are 0 = unchanged.
/// </summary>
public sealed record LightAdjust
{
    public int Saturation { get; init; } = 100;
    public int SaturationRed { get; init; } = 100;
    public int SaturationGreen { get; init; } = 100;
    public int SaturationBlue { get; init; } = 100;
    /// <summary>-100 cooler … +100 warmer.</summary>
    public int Temperature { get; init; }
    /// <summary>-100 greener … +100 more magenta.</summary>
    public int Tint { get; init; }
    public int WhiteRed { get; init; } = 100;
    public int WhiteGreen { get; init; } = 100;
    public int WhiteBlue { get; init; } = 100;

    public static readonly LightAdjust Neutral = new();
}

/// <summary>One paired bridge. Brightness/delay are read live by the sync engine.</summary>
public sealed class BridgeSettings
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public BridgeKind Kind { get; set; } = BridgeKind.DiyHue;
    public string Ip { get; set; } = "";
    public string BridgeId { get; set; } = "";
    public string Username { get; set; } = "";
    /// <summary>Entertainment client key, encrypted with DPAPI for the current Windows user.</summary>
    public string ClientKeyProtected { get; set; } = "";
    /// <summary>SHA-256 of the bridge's HTTPS certificate, pinned at pairing (trust on first use).</summary>
    public string CertSha256 { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string EntertainmentAreaId { get; set; } = "";
    public string EntertainmentAreaName { get; set; } = "";
    public int Brightness { get; set; } = 100;   // percent
    public int DelayMs { get; set; } = 0;        // extra delay to line bridges up
    public int Saturation { get; set; } = 100;   // percent: 0 = greyscale, 100 = as captured, up to 300
    // Per-colour fine tuning, multiplied on top of Saturation; blended by hue between the primaries
    public int SaturationRed { get; set; } = 100;
    public int SaturationGreen { get; set; } = 100;
    public int SaturationBlue { get; set; } = 100;

    public const int MaxSaturation = 300;
    public const int MaxColourSaturation = 200;

    // White balance: gain per output channel, percent
    public int WhiteRed { get; set; } = 100;
    public int WhiteGreen { get; set; } = 100;
    public int WhiteBlue { get; set; } = 100;
    public const int MinWhite = 50;
    public const int MaxWhite = 150;
    // Colour temperature and tint, -100 … +100
    public int Temperature { get; set; }
    public int Tint { get; set; }
    public const int MaxShift = 100;

    /// <summary>
    /// Per-light adjustments on top of the bridge-wide values, keyed by the light's entertainment id.
    /// Replaced as a whole on every change (never mutated), so the sender thread can read it safely.
    /// </summary>
    public Dictionary<string, LightAdjust> Lights { get; set; } = new();

    /// <summary>The bridge-wide values (<paramref name="lightId"/> null) or one light's own values.</summary>
    public LightAdjust GetAdjust(string? lightId) => lightId is null
        ? new LightAdjust
        {
            Saturation = Saturation, SaturationRed = SaturationRed, SaturationGreen = SaturationGreen, SaturationBlue = SaturationBlue,
            Temperature = Temperature, Tint = Tint, WhiteRed = WhiteRed, WhiteGreen = WhiteGreen, WhiteBlue = WhiteBlue
        }
        : Lights.TryGetValue(lightId, out var a) ? a : LightAdjust.Neutral;

    public void SetAdjust(string? lightId, LightAdjust a)
    {
        if (lightId is null)
        {
            (Saturation, SaturationRed, SaturationGreen, SaturationBlue) = (a.Saturation, a.SaturationRed, a.SaturationGreen, a.SaturationBlue);
            (Temperature, Tint, WhiteRed, WhiteGreen, WhiteBlue) = (a.Temperature, a.Tint, a.WhiteRed, a.WhiteGreen, a.WhiteBlue);
            return;
        }
        var copy = new Dictionary<string, LightAdjust>(Lights);
        if (a == LightAdjust.Neutral) copy.Remove(lightId); else copy[lightId] = a;
        Lights = copy;
    }

    private IdentifyRequest? _identify;
    /// <summary>While streaming: flash this light for a moment so it can be found. Never saved.</summary>
    [JsonIgnore] public IdentifyRequest? Identify { get => Volatile.Read(ref _identify); set => Volatile.Write(ref _identify, value); }

    private volatile bool _whitePreview;
    /// <summary>
    /// While true (only while a white-balance slider is being adjusted) this bridge's lights show white
    /// through the white balance instead of the screen. Never saved.
    /// </summary>
    [JsonIgnore] public bool WhitePreview { get => _whitePreview; set => _whitePreview = value; }

    [JsonIgnore]
    public string ClientKey
    {
        get => string.IsNullOrEmpty(ClientKeyProtected) ? "" :
            Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(ClientKeyProtected), Entropy, DataProtectionScope.CurrentUser));
        set => ClientKeyProtected = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));
    }

    [JsonIgnore] public bool IsPaired => Username.Length > 0 && ClientKeyProtected.Length > 0;

    private static readonly byte[] Entropy = "HueDualSync.v1"u8.ToArray();
}

public sealed class AppSettings
{
    public List<BridgeSettings> Bridges { get; set; } = new();
    public string DisplayDeviceName { get; set; } = "";
    public Intensity Intensity { get; set; } = Intensity.Moderate;
    public bool StartMinimized { get; set; }
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    /// <summary>Master brightness in percent, multiplied with each bridge's own brightness.</summary>
    public int MasterBrightness { get; set; } = 100;
    /// <summary>Start syncing as soon as the app starts (e.g. with Windows).</summary>
    public bool StartSyncOnLaunch { get; set; }
    /// <summary>Start syncing when Windows turns the display back on.</summary>
    public bool StartWhenDisplayOn { get; set; }
    /// <summary>Stop syncing when Windows turns the display off.</summary>
    public bool StopWhenDisplayOff { get; set; }
    /// <summary>Switch the selected bridges' lights on (without syncing) when the display turns on.</summary>
    public bool LightsOnWhenDisplayOn { get; set; }
    /// <summary>Switch the selected bridges' lights off when the display turns off (stops sync first).</summary>
    public bool LightsOffWhenDisplayOff { get; set; }
    /// <summary>Also treat the TV going to standby / coming on as the display turning off / on.</summary>
    public bool FollowTv { get; set; }
    public string TvIp { get; set; } = "";
    public string TvName { get; set; } = "";
    /// <summary>How to ask the TV for its power (found when the TV is chosen; Unknown = find out on first use).</summary>
    public TvKind TvKind { get; set; }

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HueDualSync");
    private static string FilePath => Path.Combine(Folder, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private static readonly object SaveLock = new();

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new AppSettings();
        }
        catch (Exception ex) { Log.Write($"Could not read settings, starting fresh: {ex.Message}"); }
        return new AppSettings();
    }

    public void Save()
    {
        lock (SaveLock)
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
    }
}
