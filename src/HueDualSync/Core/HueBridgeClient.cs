using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HueDualSync.Core;

public sealed record ChannelPosition(double X, double Y, double Z);
/// <param name="LightId">The light's entertainment service id (shared by all channels of one gradient light).</param>
public sealed record EntertainmentChannel(int ChannelId, ChannelPosition Position, int MemberCount, string LightId = "");
/// <param name="V1Id">The light's number in the v1 API ("/lights/N"), used to flash it when not streaming.</param>
public sealed record EntertainmentLight(string Id, string Name, string V1Id = "")
{
    public override string ToString() => Name;
}
/// <param name="V1GroupId">The area's group number in the v1 API ("/groups/N"), used to switch its lights on/off.</param>
public sealed record EntertainmentArea(string Id, string Name, string Status, IReadOnlyList<EntertainmentChannel> Channels, string V1GroupId = "")
{
    public override string ToString() => $"{Name} ({Channels.Count} ch)";
}
public sealed record BridgeInfo(string Name, string BridgeId, string ModelId, string SwVersion);

public sealed class LinkButtonNotPressedException() : Exception("The link button has not been pressed.");

/// <summary>The bridge answered with a server error (5xx), e.g. while it restarts after a firmware update.</summary>
public sealed class BridgeBusyException(int status) : Exception($"Bridge is busy or restarting (HTTP {status})")
{
    public int Status { get; } = status;
}

/// <summary>
/// REST access to a Hue bridge or diyHue (both speak the same API).
/// HTTPS is used throughout; the certificate is pinned by SHA-256 after pairing.
/// </summary>
public sealed class HueBridgeClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _ip;
    private readonly string? _appKey;
    private string? _seenCertSha256;

    public string? SeenCertSha256 => _seenCertSha256;

    /// <param name="pinnedCertSha256">Expected certificate hash, or empty to accept and record whatever is presented (pairing).</param>
    public HueBridgeClient(string ip, string? appKey, string? pinnedCertSha256)
    {
        _ip = ip.Trim();
        _appKey = appKey;
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(4),
            SslOptions = new SslClientAuthenticationOptions
            {
                // Bridges use self-signed / Signify-CA certificates whose name is the bridge id, not the IP.
                // Instead of CA validation we pin the exact certificate seen when pairing.
                RemoteCertificateValidationCallback = (_, cert, _, _) =>
                {
                    if (cert is null) return false;
                    var sha = Convert.ToHexString(SHA256.HashData(cert.GetRawCertData()));
                    _seenCertSha256 = sha;
                    return string.IsNullOrEmpty(pinnedCertSha256) || string.Equals(sha, pinnedCertSha256, StringComparison.OrdinalIgnoreCase);
                }
            }
        };
        _http = new HttpClient(handler) { BaseAddress = new Uri($"https://{_ip}/"), Timeout = TimeSpan.FromSeconds(8) };
        if (!string.IsNullOrEmpty(appKey))
            _http.DefaultRequestHeaders.Add("hue-application-key", appKey);
    }

    public static HueBridgeClient For(BridgeSettings b) => new(b.Ip, b.Username, b.CertSha256);

    public async Task<BridgeInfo> GetInfoAsync(CancellationToken ct = default)
    {
        var j = await _http.GetFromJsonAsync<JsonObject>("api/config", ct) ?? throw new InvalidOperationException("Empty response from bridge");
        return new BridgeInfo(
            (string?)j["name"] ?? "Hue bridge",
            (string?)j["bridgeid"] ?? "",
            (string?)j["modelid"] ?? "",
            (string?)j["swversion"] ?? "");
    }

    /// <summary>One pairing attempt. Throws <see cref="LinkButtonNotPressedException"/> until the button is pressed.</summary>
    public async Task<(string Username, string ClientKey)> TryPairAsync(string deviceType, CancellationToken ct = default)
    {
        var resp = await _http.PostAsJsonAsync("api", new { devicetype = deviceType, generateclientkey = true }, ct);
        var arr = await resp.Content.ReadFromJsonAsync<JsonArray>(ct);
        var first = arr?.FirstOrDefault() as JsonObject;
        if (first?["success"] is JsonObject ok)
        {
            var user = (string?)ok["username"];
            var key = (string?)ok["clientkey"];
            if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(key))
                throw new InvalidOperationException("Bridge paired but returned no entertainment client key (streaming unsupported?)");
            return (user, key);
        }
        if (first?["error"] is JsonObject err)
        {
            if ((int?)err["type"] == 101) throw new LinkButtonNotPressedException();
            throw new InvalidOperationException($"Bridge error: {(string?)err["description"]}");
        }
        throw new InvalidOperationException($"Unexpected pairing response: {arr?.ToJsonString()}");
    }

    public async Task<IReadOnlyList<EntertainmentArea>> GetEntertainmentAreasAsync(CancellationToken ct = default)
    {
        var j = await GetV2Async("clip/v2/resource/entertainment_configuration", ct);
        var list = new List<EntertainmentArea>();
        foreach (var node in j["data"]?.AsArray() ?? new JsonArray())
        {
            if (node is not JsonObject a) continue;
            var channels = new List<EntertainmentChannel>();
            foreach (var c in a["channels"]?.AsArray() ?? new JsonArray())
            {
                if (c is not JsonObject ch) continue;
                var p = ch["position"] as JsonObject;
                channels.Add(new EntertainmentChannel(
                    (int?)ch["channel_id"] ?? 0,
                    new ChannelPosition(Num(p?["x"]), Num(p?["y"]), Num(p?["z"])),
                    ch["members"]?.AsArray().Count ?? 0,
                    (string?)ch["members"]?.AsArray().FirstOrDefault()?["service"]?["rid"] ?? ""));
            }
            list.Add(new EntertainmentArea(
                (string?)a["id"] ?? "",
                (string?)a["metadata"]?["name"] ?? (string?)a["name"] ?? "Entertainment area",
                (string?)a["status"] ?? "",
                channels,
                (string?)a["id_v1"] is { } g && g.StartsWith("/groups/") ? g["/groups/".Length..] : ""));
        }
        return list;
    }

    /// <summary>The lights of an area, in channel order, named after their devices.</summary>
    public async Task<IReadOnlyList<EntertainmentLight>> GetLightsAsync(EntertainmentArea area, CancellationToken ct = default)
    {
        var services = await GetV2Async("clip/v2/resource/entertainment", ct);
        var devices = await GetV2Async("clip/v2/resource/device", ct);
        var deviceNames = new Dictionary<string, string>();
        foreach (var d in devices["data"]?.AsArray() ?? new JsonArray())
            if ((string?)d?["id"] is { } id) deviceNames[id] = (string?)d!["metadata"]?["name"] ?? id;
        var owner = new Dictionary<string, string>();
        var v1Ids = new Dictionary<string, string>();
        foreach (var e in services["data"]?.AsArray() ?? new JsonArray())
        {
            if ((string?)e?["id"] is not { } id) continue;
            if ((string?)e!["owner"]?["rid"] is { } dev) owner[id] = dev;
            if ((string?)e["id_v1"] is { } v1 && v1.StartsWith("/lights/")) v1Ids[id] = v1["/lights/".Length..];
        }

        var result = new List<EntertainmentLight>();
        foreach (var lightId in area.Channels.Select(c => c.LightId).Where(id => id != "").Distinct())
        {
            var name = owner.TryGetValue(lightId, out var dev) && deviceNames.TryGetValue(dev, out var n) ? n : $"Light {result.Count + 1}";
            result.Add(new EntertainmentLight(lightId, name, v1Ids.GetValueOrDefault(lightId, "")));
        }
        return result;
    }

    /// <summary>
    /// Flash a light white a few times with ordinary light commands, then put its previous state back.
    /// For when the bridge is not streaming (while streaming, the stream overrides light commands).
    /// Not every diyHue light protocol supports the bridge's own "identify" alert, so this works on all of them.
    /// </summary>
    public async Task BlinkLightAsync(string v1Id, int times = 3, CancellationToken ct = default)
    {
        string path = $"api/{_appKey}/lights/{v1Id}";
        var light = await _http.GetFromJsonAsync<JsonObject>(path, ct);
        var st = light?["state"] as JsonObject ?? throw new InvalidOperationException($"Light {v1Id} not found");
        bool wasOn = (bool?)st["on"] ?? false;
        var restore = new JsonObject { ["on"] = wasOn, ["transitiontime"] = 0 };
        if (wasOn)
        {
            if (st["bri"] is { } bri) restore["bri"] = bri.DeepClone();
            switch ((string?)st["colormode"])
            {
                case "ct" when st["ct"] is { } ctv: restore["ct"] = ctv.DeepClone(); break;
                case "hs" when st["hue"] is { } hue && st["sat"] is { } sat: restore["hue"] = hue.DeepClone(); restore["sat"] = sat.DeepClone(); break;
                default: if (st["xy"] is JsonArray xy && xy.Count == 2) restore["xy"] = xy.DeepClone(); break;
            }
        }
        try
        {
            for (int i = 0; i < times; i++)
            {
                await PutStateAsync(path, new JsonObject { ["on"] = true, ["bri"] = 254, ["xy"] = new JsonArray(0.3227, 0.329), ["transitiontime"] = 0 }, ct);
                await Task.Delay(350, ct);
                await PutStateAsync(path, new JsonObject { ["on"] = false, ["transitiontime"] = 0 }, ct);
                await Task.Delay(350, ct);
            }
        }
        finally
        {
            await PutStateAsync(path, restore, CancellationToken.None);
        }
    }

    /// <summary>Switch all lights of an area on (to their last colour/brightness) or off.</summary>
    public Task SetAreaOnAsync(EntertainmentArea area, bool on, CancellationToken ct = default) =>
        SetAreaAsync(area, new JsonObject { ["on"] = on }, ct);

    /// <summary>Set the brightness (1–254) of an area's lights that are on.</summary>
    public Task SetAreaBrightnessAsync(EntertainmentArea area, int bri, CancellationToken ct = default) =>
        SetAreaAsync(area, new JsonObject { ["bri"] = Math.Clamp(bri, 1, 254) }, ct);

    /// <summary>Send a v1 group action (e.g. on, bri) to an area's lights.</summary>
    public async Task SetAreaAsync(EntertainmentArea area, JsonObject action, CancellationToken ct = default)
    {
        if (area.V1GroupId == "") throw new InvalidOperationException($"'{area.Name}' has no group id");
        var resp = await _http.PutAsync($"api/{_appKey}/groups/{area.V1GroupId}/action",
            new StringContent(action.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (body.Contains("\"error\"")) throw new InvalidOperationException($"Bridge error: {Trim(body)}");
    }

    /// <summary>Whether any light of an area is on.</summary>
    public async Task<bool> IsAreaOnAsync(EntertainmentArea area, CancellationToken ct = default)
    {
        if (area.V1GroupId == "") throw new InvalidOperationException($"'{area.Name}' has no group id");
        var g = await _http.GetFromJsonAsync<JsonObject>($"api/{_appKey}/groups/{area.V1GroupId}", ct);
        return (bool?)g?["state"]?["any_on"] ?? false;
    }

    private async Task PutStateAsync(string lightPath, JsonObject state, CancellationToken ct)
    {
        var resp = await _http.PutAsync($"{lightPath}/state",
            new StringContent(state.ToJsonString(), System.Text.Encoding.UTF8, "application/json"), ct);
        resp.EnsureSuccessStatusCode();
    }

    public Task StartStreamingAsync(string areaId, CancellationToken ct = default) => PutActionAsync(areaId, "start", ct);
    public Task StopStreamingAsync(string areaId, CancellationToken ct = default) => PutActionAsync(areaId, "stop", ct);

    private async Task PutActionAsync(string areaId, string action, CancellationToken ct)
    {
        var resp = await _http.PutAsJsonAsync($"clip/v2/resource/entertainment_configuration/{areaId}", new { action }, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if ((int)resp.StatusCode >= 500) throw new BridgeBusyException((int)resp.StatusCode);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"Bridge refused '{action}' ({(int)resp.StatusCode}): {Trim(body)}");
        var j = JsonNode.Parse(body) as JsonObject;
        if (j?["errors"] is JsonArray errs && errs.Count > 0)
            throw new InvalidOperationException($"Bridge refused '{action}': {Trim(errs.ToJsonString())}");
    }

    private async Task<JsonObject> GetV2Async(string path, CancellationToken ct)
    {
        var resp = await _http.GetAsync(path, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if ((int)resp.StatusCode >= 500) throw new BridgeBusyException((int)resp.StatusCode);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"GET {path} failed ({(int)resp.StatusCode}): {Trim(body)}");
        return JsonNode.Parse(body) as JsonObject ?? new JsonObject();
    }

    private static double Num(JsonNode? n) => n is null ? 0 : n.GetValueKind() == JsonValueKind.Number ? n.GetValue<double>() : 0;
    private static string Trim(string s) => s.Length > 300 ? s[..300] + "…" : s;

    public void Dispose() => _http.Dispose();
}
