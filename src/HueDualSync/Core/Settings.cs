using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HueDualSync.Core;

public enum BridgeKind { DiyHue, HueBridge }

public enum Intensity { Subtle, Moderate, High, Intense }

public enum AppTheme { Dark, Light, System }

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
