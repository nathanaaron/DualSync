namespace HueDualSync.Core;

public static class Pairing
{
    /// <summary>
    /// Pair with a bridge: retries for up to 30 s while waiting for the link button,
    /// pins its certificate and picks the first entertainment area.
    /// </summary>
    public static async Task<BridgeSettings> PairAsync(string ip, Action<string> progress, CancellationToken ct)
    {
        ip = ip.Trim();
        using var probe = new HueBridgeClient(ip, null, null);
        var info = await probe.GetInfoAsync(ct);
        var kind = info.Name.Contains("diyhue", StringComparison.OrdinalIgnoreCase) ? BridgeKind.DiyHue : BridgeKind.HueBridge;
        progress($"Found '{info.Name}' ({(kind == BridgeKind.DiyHue ? "diyHue" : "Hue bridge")}, {info.BridgeId}).");
        progress(kind == BridgeKind.DiyHue
            ? "Press the link button in the diyHue web interface (Link Button page) now…"
            : "Press the round link button on top of the Hue bridge now…");

        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var (user, key) = await probe.TryPairAsync($"HueDualSync#{Environment.MachineName}".Length > 40
                    ? "HueDualSync#pc" : $"HueDualSync#{Environment.MachineName}", ct);
                var b = new BridgeSettings
                {
                    Name = info.Name,
                    Kind = kind,
                    Ip = ip,
                    BridgeId = info.BridgeId,
                    Username = user,
                    CertSha256 = probe.SeenCertSha256 ?? "",
                };
                b.ClientKey = key;

                using var authed = HueBridgeClient.For(b);
                var areas = await authed.GetEntertainmentAreasAsync(ct);
                var area = areas.FirstOrDefault();
                if (area != null)
                {
                    b.EntertainmentAreaId = area.Id;
                    b.EntertainmentAreaName = area.Name;
                }
                progress(areas.Count == 0
                    ? "Paired. This bridge has no entertainment areas yet – create one in the Hue app / diyHue."
                    : $"Paired. {areas.Count} entertainment area(s) found.");
                return b;
            }
            catch (LinkButtonNotPressedException)
            {
                if (DateTime.UtcNow > deadline) throw new TimeoutException("The link button wasn't pressed within 30 seconds.");
                await Task.Delay(1000, ct);
            }
        }
    }
}
