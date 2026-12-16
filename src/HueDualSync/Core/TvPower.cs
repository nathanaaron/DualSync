using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HueDualSync.Core;

/// <summary>How the app asks a TV whether it is on.</summary>
public enum TvKind
{
    Unknown,
    Sony,      // Bravia REST API: system.getPowerStatus (no key)
    Samsung,   // Tizen: GET :8001/api/v2/ → device.PowerState (2018+; older ones: answering = on)
    Roku,      // Roku TVs (TCL, Hisense, Sharp, …): GET :8060/query/device-info → power-mode
    Philips,   // JointSpace: GET :1925/6/powerstate
    Network,   // anything else: answering on the network = on (only works if it drops off in standby)
}

/// <summary>A TV found on the network.</summary>
public sealed record TvInfo(string Ip, string Name, string Model, TvKind Kind)
{
    public string Brand => TvPower.Describe(Kind);
    public override string ToString() => $"{Name} ({string.Join(", ", new[] { Brand, Model, Ip }.Where(s => s.Length > 0))})";
}

/// <summary>
/// Asks a TV whether it is on. Windows never hears about a TV switched off with its own remote (the HDMI
/// link stays up), so this is the only way to notice it. Every brand here is read without a key or pairing.
/// </summary>
public static class TvPower
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(2) })
        { Timeout = TimeSpan.FromSeconds(2.5) };

    public static string Describe(TvKind k) => k switch
    {
        TvKind.Sony => "Sony Bravia",
        TvKind.Samsung => "Samsung",
        TvKind.Roku => "Roku TV",
        TvKind.Philips => "Philips",
        TvKind.Network => "network presence",
        _ => ""
    };

    /// <summary>On or Off (standby); null if the TV did not answer, or answered something unexpected.</summary>
    public static async Task<DisplayState?> GetPowerAsync(TvKind kind, string ip, CancellationToken ct = default)
    {
        try
        {
            return kind switch
            {
                TvKind.Sony => ParseSony(await PostAsync($"http://{ip}/sony/system", """{"method":"getPowerStatus","id":50,"params":[],"version":"1.0"}""", ct)),
                TvKind.Samsung => ParseSamsung(await Http.GetStringAsync($"http://{ip}:8001/api/v2/", ct)),
                TvKind.Roku => ParseRoku(await Http.GetStringAsync($"http://{ip}:8060/query/device-info", ct)),
                TvKind.Philips => ParsePhilips(await Http.GetStringAsync($"http://{ip}:1925/6/powerstate", ct)),
                TvKind.Network => await AnswersAsync(ip, ct) ? DisplayState.On : null,
                _ => null
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException or InvalidOperationException or PingException)
        {
            return null;
        }
    }

    private static async Task<string> PostAsync(string url, string json, CancellationToken ct)
    {
        using var body = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await Http.PostAsync(url, body, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    public static DisplayState? ParseSony(string json) => Json(json)?["result"]?[0]?["status"]?.GetValue<string>() switch
    {
        "active" => DisplayState.On,
        "standby" => DisplayState.Off,
        _ => null
    };

    public static DisplayState? ParseSamsung(string json)
    {
        var device = Json(json)?["device"];
        if (device is null) return null;
        return device["PowerState"]?.GetValue<string>()?.ToLowerInvariant() switch
        {
            "standby" => DisplayState.Off,
            _ => DisplayState.On   // "on", or a pre-2018 set without PowerState that only answers while on
        };
    }

    public static DisplayState? ParseRoku(string xml) => Tag(xml, "power-mode") switch
    {
        "PowerOn" => DisplayState.On,
        "DisplayOff" or "Ready" or "Headless" or "Suspend" => DisplayState.Off,
        _ => null
    };

    public static DisplayState? ParsePhilips(string json) => Json(json)?["powerstate"]?.GetValue<string>()?.ToLowerInvariant() switch
    {
        "on" => DisplayState.On,
        "standby" or "standbykeep" => DisplayState.Off,
        _ => null
    };

    private static JsonNode? Json(string s)
    {
        try { return JsonNode.Parse(s); } catch (Exception) { return null; }
    }

    private static string Tag(string xml, string tag)
    {
        var m = Regex.Match(xml, $"<{tag}>([^<]*)</{tag}>");
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value.Trim()) : "";
    }

    /// <summary>Ping, or (for devices that ignore ping) a port that TVs commonly listen on.</summary>
    private static async Task<bool> AnswersAsync(string ip, CancellationToken ct)
    {
        try
        {
            using var ping = new Ping();
            if ((await ping.SendPingAsync(ip, 1200)).Status == IPStatus.Success) return true;
        }
        catch (PingException) { }
        int[] ports = [8008, 8009, 8001, 3000, 3001, 7345, 9000, 1925, 8060, 80];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(1500);
        var tries = ports.Select(async port =>
        {
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(ip, port, cts.Token);
                return true;
            }
            catch (Exception) { return false; }
        }).ToList();
        while (tries.Count > 0)
        {
            var done = await Task.WhenAny(tries);
            if (await done) return true;
            tries.Remove(done);
        }
        return false;
    }

    /// <summary>What kind of TV is at this address (tries each brand's API); Network if only it answers; null if nothing does.</summary>
    public static async Task<TvInfo?> IdentifyAsync(string ip, bool alsoNetwork = true)
    {
        async Task<TvInfo?> Try(Func<Task<TvInfo?>> f) { try { return await f(); } catch (Exception) { return null; } }
        var probes = new[]
        {
            Try(async () =>
            {
                var j = Json(await PostAsync($"http://{ip}/sony/system", """{"method":"getInterfaceInformation","id":33,"params":[],"version":"1.0"}""", default));
                var r = j?["result"]?[0];
                // soundbars and receivers speak the same API
                return r?["productCategory"]?.GetValue<string>() != "tv" ? null : new TvInfo(ip, "Sony TV", r["modelName"]?.GetValue<string>() ?? "", TvKind.Sony);
            }),
            Try(async () =>
            {
                var d = Json(await Http.GetStringAsync($"http://{ip}:8001/api/v2/"))?["device"];
                return d is null ? null : new TvInfo(ip, d["name"]?.GetValue<string>() ?? "Samsung TV", d["modelName"]?.GetValue<string>() ?? "", TvKind.Samsung);
            }),
            Try(async () =>
            {
                var x = await Http.GetStringAsync($"http://{ip}:8060/query/device-info");
                if (!x.Contains("<power-mode>")) return null;
                var name = Tag(x, "user-device-name") is { Length: > 0 } n ? n : Tag(x, "friendly-device-name");
                return new TvInfo(ip, name.Length > 0 ? name : "Roku TV", Tag(x, "model-name"), TvKind.Roku);
            }),
            Try(async () =>
            {
                var j = Json(await Http.GetStringAsync($"http://{ip}:1925/6/system"));
                return j is null ? null : new TvInfo(ip, j["name"]?.GetValue<string>() ?? "Philips TV", j["model"]?.GetValue<string>() ?? "", TvKind.Philips);
            }),
        };
        var nameTask = FriendlyNameAsync(ip);
        var found = (await Task.WhenAll(probes)).FirstOrDefault(t => t is not null);
        if (found is null && (!alsoNetwork || !await AnswersAsync(ip, default))) return null;
        found ??= new TvInfo(ip, "TV", "", TvKind.Network);
        // the name the user gave the TV, if it says (the brand APIs mostly don't)
        return await nameTask is { Length: > 0 } name && found.Kind != TvKind.Roku ? found with { Name = name } : found;
    }

    /// <summary>The device's UPnP friendly name (from an SSDP search, keeping only its replies), or "".</summary>
    private static async Task<string> FriendlyNameAsync(string ip)
    {
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            var msg = Encoding.ASCII.GetBytes("M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: ssdp:all\r\n\r\n");
            await udp.SendAsync(msg, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
            using var cts = new CancellationTokenSource(2000);
            var tried = new HashSet<string>();
            while (true)
            {
                var r = await udp.ReceiveAsync(cts.Token);
                if (r.RemoteEndPoint.Address.ToString() != ip) continue;
                var loc = Regex.Match(Encoding.ASCII.GetString(r.Buffer), @"^LOCATION:\s*(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase);
                if (!loc.Success || !tried.Add(loc.Groups[1].Value)) continue;
                var name = Tag(await Http.GetStringAsync(loc.Groups[1].Value, cts.Token), "friendlyName");
                if (name.Length > 0) return name;
            }
        }
        catch (Exception) { return ""; }
    }

    /// <summary>Finds TVs on the local network (SSDP), with their names and how to ask them.</summary>
    public static async Task<List<TvInfo>> DiscoverAsync(TimeSpan wait)
    {
        var replies = new Dictionary<string, List<string>>();   // ip → SSDP replies
        using (var udp = new UdpClient(AddressFamily.InterNetwork))
        {
            var group = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            foreach (var st in new[] { "ssdp:all", "urn:schemas-sony-com:service:ScalarWebAPI:1", "roku:ecp",
                                       "urn:samsung.com:device:RemoteControlReceiver:1", "urn:dial-multiscreen-org:service:dial:1" })
            {
                var msg = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {st}\r\n\r\n");
                await udp.SendAsync(msg, group);
            }
            using var cts = new CancellationTokenSource(wait);
            try
            {
                while (true)
                {
                    var r = await udp.ReceiveAsync(cts.Token);
                    var ip = r.RemoteEndPoint.Address.ToString();
                    if (!replies.TryGetValue(ip, out var list)) replies[ip] = list = new();
                    list.Add(Encoding.ASCII.GetString(r.Buffer));
                }
            }
            catch (OperationCanceledException) { }
        }
        var tvs = await Task.WhenAll(replies.Select(kv => FromSsdpAsync(kv.Key, kv.Value)));
        return tvs.OfType<TvInfo>().OrderBy(t => t.Kind == TvKind.Network).ThenBy(t => t.Name).ToList();
    }

    /// <summary>A TV from its SSDP replies, or null for things that aren't TVs (Hue bridges, routers, speakers…).</summary>
    private static async Task<TvInfo?> FromSsdpAsync(string ip, List<string> replies)
    {
        string all = string.Join("\n", replies);
        bool Has(string s) => all.Contains(s, StringComparison.OrdinalIgnoreCase);
        TvKind kind = Has("schemas-sony-com:service:ScalarWebAPI") ? TvKind.Sony
            : Has("roku:ecp") ? TvKind.Roku
            : Has("samsung.com:device") || Has("Samsung") ? TvKind.Samsung
            : Has("lge-com") || Has("webos") || Has("dial-multiscreen-org") ? TvKind.Network
            : TvKind.Unknown;
        if (kind == TvKind.Unknown) return null;

        // name and model from the device description
        string name = "", model = "";
        foreach (var loc in replies.Select(r => Regex.Match(r, @"^LOCATION:\s*(\S+)", RegexOptions.Multiline | RegexOptions.IgnoreCase))
                                   .Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().Take(3))
        {
            try
            {
                var xml = await Http.GetStringAsync(loc);
                if (name.Length == 0) name = Tag(xml, "friendlyName");
                if (model.Length == 0) model = Tag(xml, "modelName");
                if (name.Length > 0 && model.Length > 0) break;
            }
            catch (Exception) { }
        }
        // Sony soundbars and other Samsung gear answer too: confirm it is a TV
        if (kind is TvKind.Sony or TvKind.Samsung)
        {
            var tv = await IdentifyAsync(ip, alsoNetwork: false);
            if (tv?.Kind != kind) return Has("dial-multiscreen-org") ? new TvInfo(ip, name.Length > 0 ? name : "TV or media device", model, TvKind.Network) : null;
            if (kind == TvKind.Samsung && name.Length == 0) name = tv!.Name;
            if (tv!.Model.Length > 0) model = tv.Model;   // the API's model beats a media-renderer description
        }
        // Roku boxes/sticks answer too, but their power says nothing about the TV
        if (kind == TvKind.Roku)
        {
            try
            {
                var x = await Http.GetStringAsync($"http://{ip}:8060/query/device-info");
                if (Tag(x, "is-tv") != "true") return null;
                if (Tag(x, "user-device-name") is { Length: > 0 } n) name = n;
                if (Tag(x, "model-name") is { Length: > 0 } m) model = m;
            }
            catch (Exception) { }
        }
        string fallback = kind == TvKind.Network ? "TV or media device" : $"{Describe(kind)} TV";
        return new TvInfo(ip, name.Length > 0 ? name : fallback, model, kind);
    }
}

/// <summary>
/// Turns TV power polls into display changes. A TV that stops answering (many switch their network off in
/// standby) only counts as off after several polls in a row, so a network hiccup doesn't switch the lights off.
/// </summary>
public sealed class TvPowerTracker
{
    public const int MissesForOff = 4;
    private readonly DisplayStateTracker _state = new();
    private int _misses;

    /// <summary>Off once the TV is in standby or has stopped answering; null before the first answer.</summary>
    public DisplayState? Current => _state.Current;
    public bool Unreachable => _misses >= MissesForOff;

    public DisplayChange Update(DisplayState? polled)
    {
        if (polled is { } s) { _misses = 0; return _state.Update(s); }
        if (++_misses != MissesForOff || _state.Current is null) return DisplayChange.None;
        return _state.Update(DisplayState.Off);
    }
}
