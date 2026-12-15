namespace HueDualSync.Core;

/// <summary>Switches the selected bridges' entertainment-area lights on or off (outside of syncing).</summary>
public static class LightPower
{
    private static IEnumerable<BridgeSettings> Targets(IEnumerable<BridgeSettings> bridges) =>
        bridges.Where(b => b.Enabled && b.IsPaired && b.EntertainmentAreaId != "").ToList();

    private static async Task<EntertainmentArea> AreaAsync(HueBridgeClient client, BridgeSettings b) =>
        (await client.GetEntertainmentAreasAsync()).FirstOrDefault(a => a.Id == b.EntertainmentAreaId)
        ?? throw new InvalidOperationException("its entertainment area no longer exists");

    /// <summary>Hue brightness (1–254) for the master and a bridge's brightness sliders.</summary>
    public static int HueBrightness(int masterPercent, BridgeSettings b) =>
        Math.Clamp((int)Math.Round(ScreenMapping.CombinedBrightness(masterPercent, b.Brightness) * 254), 1, 254);

    /// <summary>
    /// Switch the lights on (at the brightness the sliders give) or off. Returns true if every bridge did it.
    /// </summary>
    public static async Task<bool> SetAsync(IEnumerable<BridgeSettings> bridges, bool on, int masterPercent)
    {
        var results = await Task.WhenAll(Targets(bridges).Select(async b =>
        {
            try
            {
                using var client = HueBridgeClient.For(b);
                var action = new System.Text.Json.Nodes.JsonObject { ["on"] = on };
                if (on) action["bri"] = HueBrightness(masterPercent, b);
                await client.SetAreaAsync(await AreaAsync(client, b), action);
                Log.Write($"[{b.Name}] lights {(on ? $"on ({HueBrightness(masterPercent, b) * 100 / 254}%)" : "off")}");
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

    /// <summary>Set the brightness of lights that are on (while not syncing) from the sliders.</summary>
    public static async Task SetBrightnessAsync(IEnumerable<BridgeSettings> bridges, int masterPercent)
    {
        await Task.WhenAll(Targets(bridges).Select(async b =>
        {
            try
            {
                using var client = HueBridgeClient.For(b);
                await client.SetAreaBrightnessAsync(await AreaAsync(client, b), HueBrightness(masterPercent, b));
            }
            catch (Exception ex) { Log.Write($"[{b.Name}] could not set brightness: {ex.Message}"); }
        }));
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
