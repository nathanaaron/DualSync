namespace HueDualSync.Core;

/// <summary>Switches the selected bridges' entertainment-area lights on or off (outside of syncing).</summary>
public static class LightPower
{
    private static IEnumerable<BridgeSettings> Targets(IEnumerable<BridgeSettings> bridges) =>
        bridges.Where(b => b.Enabled && b.IsPaired && b.EntertainmentAreaId != "").ToList();

    private static async Task<EntertainmentArea> AreaAsync(HueBridgeClient client, BridgeSettings b) =>
        (await client.GetEntertainmentAreasAsync()).FirstOrDefault(a => a.Id == b.EntertainmentAreaId)
        ?? throw new InvalidOperationException("its entertainment area no longer exists");

    /// <summary>Returns true if every bridge did it.</summary>
    public static async Task<bool> SetAsync(IEnumerable<BridgeSettings> bridges, bool on)
    {
        var results = await Task.WhenAll(Targets(bridges).Select(async b =>
        {
            try
            {
                using var client = HueBridgeClient.For(b);
                await client.SetAreaOnAsync(await AreaAsync(client, b), on);
                Log.Write($"[{b.Name}] lights {(on ? "on" : "off")}");
                return true;
            }
            catch (Exception ex)
            {
                Log.Write($"[{b.Name}] could not turn the lights {(on ? "on" : "off")}: {ex.Message}");
                return false;
            }
        }));
        return results.All(r => r);
    }

    /// <summary>True if any selected bridge has a light on; null if no bridge could be asked.</summary>
    public static async Task<bool?> AnyOnAsync(IEnumerable<BridgeSettings> bridges)
    {
        var results = await Task.WhenAll(Targets(bridges).Select(async b =>
        {
            try
            {
                using var client = HueBridgeClient.For(b);
                return (bool?)await client.IsAreaOnAsync(await AreaAsync(client, b));
            }
            catch { return null; }
        }));
        return results.All(r => r is null) ? null : results.Any(r => r == true);
    }
}
