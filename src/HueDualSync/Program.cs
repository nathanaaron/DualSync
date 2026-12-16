using System.Runtime.InteropServices;
using HueDualSync.Core;
using HueDualSync.UI;

namespace HueDualSync;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--cli")
            return Cli.Run(args.Skip(1).ToArray());

        using var single = new Mutex(false, @"Local\HueDualSync.SingleInstance");
        // after a restart (theme change) the previous instance may need a moment to exit
        bool acquired;
        try { acquired = single.WaitOne(args.Contains("--restarted") ? 10_000 : 0); }
        catch (AbandonedMutexException) { acquired = true; } // previous instance ended without releasing
        if (!acquired)
        {
            MessageBox.Show("HueDualSync is already running – look for it in the system tray.", "HueDualSync");
            return 0;
        }
        var settings = AppSettings.Load();
        ApplicationConfiguration.Initialize();
        Theme.Apply(settings.Theme);
        Application.Run(new MainForm(settings, startHidden: args.Contains("--minimized")));
        single.ReleaseMutex();
        return 0;
    }
}

/// <summary>Headless commands for setup and testing: HueDualSync.exe --cli &lt;command&gt;</summary>
internal static class Cli
{
    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

    public static int Run(string[] a)
    {
        if (!Console.IsOutputRedirected) AttachConsole(-1);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Log.ToConsole = true;
        try
        {
            return (a.FirstOrDefault() ?? "") switch
            {
                "pair" when a.Length >= 2 => Pair(a[1]).GetAwaiter().GetResult(),
                "list" => List().GetAwaiter().GetResult(),
                "area" when a.Length >= 3 => SetArea(a[1], a[2]),
                "enable" when a.Length >= 3 => SetEnabled(a[1], a[2] == "on"),
                "autostart" => SetAutostart(a.Length > 1 ? a[1] : null),
                "tv" => Tv(a.Skip(1).ToArray()).GetAwaiter().GetResult(),
                "adjust" when a.Length >= 2 => Adjust(a[1], a.Skip(2).ToArray()).GetAwaiter().GetResult(),
                "sweep" => Sweep(a.Length > 1 ? int.Parse(a[1]) : 10).GetAwaiter().GetResult(),
                "sync" => Sync(a.Length > 1 ? int.Parse(a[1]) : 15).GetAwaiter().GetResult(),
                _ => Usage()
            };
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ERROR: {ex}");
            return 1;
        }
    }

    private static int Usage()
    {
        Console.WriteLine("""
            HueDualSync.exe --cli <command>
              pair <ip>              pair a bridge (press its link button first / within 30 s)
              list                   show paired bridges and their entertainment areas
              area <bridge> <areaId> choose the entertainment area (bridge = name, ip or id)
              enable <bridge> on|off select / deselect a bridge
              autostart [on|off]             start with Windows (in the tray); no argument shows it
              tv [find|off|<ip> [kind]] follow a TV's own power (find = search the network; kind = sony, samsung,
                                     roku, philips or network to force how it is asked); no argument
                                     shows the TV and whether it is on
              adjust <bridge> [--light <name>] [key=value ...]
                                     colour settings for all lights, or one light on top of those;
                                     no key=value shows the current values. Keys: saturation (0-300),
                                     red green blue (per-colour saturation 0-200), temperature tint
                                     (-100..100, + = warmer / magenta), gain-red gain-green gain-blue (50-150)
              sweep [seconds]        stream a test colour sweep to the enabled bridges
              sync [seconds]         run screen sync headless for a while
            """);
        return 2;
    }

    private static BridgeSettings Find(AppSettings s, string key) =>
        s.Bridges.FirstOrDefault(b => b.Id == key || b.Ip == key || b.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException($"No paired bridge '{key}'");

    private static async Task<int> Pair(string ip)
    {
        var s = AppSettings.Load();
        var result = await Pairing.PairAsync(ip, msg => Console.WriteLine(msg), CancellationToken.None);
        s.Bridges.RemoveAll(b => b.Ip == ip || (b.BridgeId != "" && b.BridgeId == result.BridgeId));
        s.Bridges.Add(result);
        s.Save();
        Console.WriteLine($"Paired '{result.Name}' ({result.Kind}, {result.BridgeId}); area: {result.EntertainmentAreaName}");
        return 0;
    }

    private static async Task<int> List()
    {
        var s = AppSettings.Load();
        foreach (var b in s.Bridges)
        {
            Console.WriteLine($"{(b.Enabled ? "[x]" : "[ ]")} {b.Name}  {b.Kind}  {b.Ip}  id={b.Id}  area={b.EntertainmentAreaName}");
            try
            {
                using var c = HueBridgeClient.For(b);
                foreach (var area in await c.GetEntertainmentAreasAsync())
                {
                    Console.WriteLine($"     {(area.Id == b.EntertainmentAreaId ? "*" : " ")} {area.Id}  {area.Name}  status={area.Status}");
                    foreach (var ch in area.Channels)
                        Console.WriteLine($"         channel {ch.ChannelId}: x={ch.Position.X:0.00} y={ch.Position.Y:0.00} z={ch.Position.Z:0.00} members={ch.MemberCount}");
                }
            }
            catch (Exception ex) { Console.WriteLine($"     (could not read areas: {ex.Message})"); }
        }
        return 0;
    }

    private static int SetArea(string key, string areaId)
    {
        var s = AppSettings.Load();
        Find(s, key).EntertainmentAreaId = areaId;
        s.Save();
        return 0;
    }

    private static int SetEnabled(string key, bool on)
    {
        var s = AppSettings.Load();
        Find(s, key).Enabled = on;
        s.Save();
        return 0;
    }

    private static int SetAutostart(string? onOff)
    {
        if (onOff is not null) Autostart.Set(onOff.Equals("on", StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(Autostart.IsEnabled ? $"Starts with Windows: {(Autostart.IsCurrent ? "yes" : "yes, but from another location")}" : "Starts with Windows: no");
        return 0;
    }

    private static async Task<int> Tv(string[] args)
    {
        var s = AppSettings.Load();
        string arg = args.FirstOrDefault() ?? "";
        if (arg == "find")
        {
            var tvs = await TvPower.DiscoverAsync(TimeSpan.FromSeconds(3));
            foreach (var t in tvs) Console.WriteLine($"  {t}");
            if (tvs.Count == 0) { Console.WriteLine("No TV answered."); return 1; }
            (s.FollowTv, s.TvIp, s.TvName, s.TvKind) = (true, tvs[0].Ip, tvs[0].Name, tvs[0].Kind);
            s.Save();
        }
        else if (arg == "off") { s.FollowTv = false; s.Save(); }
        else if (arg.Length > 0)
        {
            var tv = await TvPower.IdentifyAsync(arg) ?? throw new ArgumentException($"Nothing answered at {arg}");
            if (args.Length > 1) tv = tv with { Kind = Enum.Parse<TvKind>(args[1], ignoreCase: true) };   // force how to ask
            Console.WriteLine($"  {tv}");
            (s.FollowTv, s.TvIp, s.TvName, s.TvKind) = (true, arg, tv.Name, tv.Kind);
            s.Save();
        }
        if (!s.FollowTv) { Console.WriteLine($"Following a TV: no{(s.TvIp.Length > 0 ? $" (last: {s.TvIp})" : "")}"); return 0; }
        var power = await TvPower.GetPowerAsync(s.TvKind, s.TvIp);
        Console.WriteLine($"Following {(s.TvName.Length > 0 ? s.TvName + " " : "")}at {s.TvIp} ({TvPower.Describe(s.TvKind)}): " +
                          (power switch { DisplayState.On => "on", DisplayState.Off => "standby", _ => "not answering" }));
        Console.WriteLine("(a running HueDualSync picks this up after a restart, or set it in Options)");
        return 0;
    }

    private static async Task<int> Adjust(string key, string[] args)
    {
        var s = AppSettings.Load();
        var x = Find(s, key);
        string? lightId = null, label = x.Name;
        int li = Array.IndexOf(args, "--light");
        if (li >= 0)
        {
            if (li + 1 >= args.Length) throw new ArgumentException("--light needs a light name");
            string want = args[li + 1];
            using var client = HueBridgeClient.For(x);
            var area = (await client.GetEntertainmentAreasAsync()).First(a => a.Id == x.EntertainmentAreaId);
            var lights = await client.GetLightsAsync(area);
            var l = lights.FirstOrDefault(l => l.Id == want || l.Name.Equals(want, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"No light '{want}' in '{area.Name}'. Lights: {string.Join(", ", lights.Select(l => l.Name))}");
            (lightId, label) = (l.Id, $"{x.Name} / {l.Name}");
            args = args.Where((_, i) => i != li && i != li + 1).ToArray();
        }
        var v = x.GetAdjust(lightId);
        foreach (var kv in args)
        {
            var parts = kv.Split('=', 2);
            if (parts.Length != 2 || !int.TryParse(parts[1], out int n)) throw new ArgumentException($"Expected key=value, got '{kv}'");
            int Sat(int max) => Math.Clamp(n, 0, max);
            int Shift() => Math.Clamp(n, -BridgeSettings.MaxShift, BridgeSettings.MaxShift);
            int Gain() => Math.Clamp(n, BridgeSettings.MinWhite, BridgeSettings.MaxWhite);
            v = parts[0].ToLowerInvariant() switch
            {
                "saturation" => v with { Saturation = Sat(BridgeSettings.MaxSaturation) },
                "red" => v with { SaturationRed = Sat(BridgeSettings.MaxColourSaturation) },
                "green" => v with { SaturationGreen = Sat(BridgeSettings.MaxColourSaturation) },
                "blue" => v with { SaturationBlue = Sat(BridgeSettings.MaxColourSaturation) },
                "temperature" => v with { Temperature = Shift() },
                "tint" => v with { Tint = Shift() },
                "gain-red" => v with { WhiteRed = Gain() },
                "gain-green" => v with { WhiteGreen = Gain() },
                "gain-blue" => v with { WhiteBlue = Gain() },
                var k => throw new ArgumentException($"Unknown setting '{k}'")
            };
        }
        if (args.Length > 0) { x.SetAdjust(lightId, v); s.Save(); }
        Console.WriteLine($"{label}: saturation {v.Saturation}% (red {v.SaturationRed}%, green {v.SaturationGreen}%, blue {v.SaturationBlue}%), " +
                          $"temperature {v.Temperature:+0;-0;0}, tint {v.Tint:+0;-0;0}, gains {v.WhiteRed}/{v.WhiteGreen}/{v.WhiteBlue}%");
        return 0;
    }

    private static async Task<int> Sweep(int seconds)
    {
        var s = AppSettings.Load();
        s.Intensity = Intensity.Intense;
        var sessions = s.Bridges.Where(b => b.Enabled && b.IsPaired).Select(b => new BridgeSession(b, () => s.Intensity)).ToList();
        foreach (var x in sessions) x.Changed += z => Console.WriteLine($"  {z.StatusText}  send={z.SendFps:0} fps");
        await Task.WhenAll(sessions.Select(x => x.StartAsync()));
        var end = DateTime.UtcNow.AddSeconds(seconds);
        var t0 = DateTime.UtcNow;
        while (DateTime.UtcNow < end)
        {
            double t = (DateTime.UtcNow - t0).TotalSeconds;
            foreach (var x in sessions.Where(x => x.State == SessionState.Streaming))
            {
                var rgb = new float[x.ChannelCount * 3];
                for (int i = 0; i < x.ChannelCount; i++)
                {
                    var (r, g, b) = Hsv((t * 60 + i * 360.0 / Math.Max(1, x.ChannelCount)) % 360);
                    rgb[i * 3] = r; rgb[i * 3 + 1] = g; rgb[i * 3 + 2] = b;
                }
                x.PushTargets(rgb);
            }
            await Task.Delay(20);
        }
        await Task.WhenAll(sessions.Select(x => x.StopAsync()));
        return sessions.All(x => x.State == SessionState.Stopped) ? 0 : 1;
    }

    private static async Task<int> Sync(int seconds)
    {
        var s = AppSettings.Load();
        using var engine = new SyncEngine(s);
        engine.SessionChanged += z => Console.WriteLine($"  {z.StatusText}  send={z.SendFps:0} fps  capture={engine.CaptureFps:0} fps");
        await engine.StartAsync();
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        await engine.StopAsync();
        return 0;
    }

    private static (float, float, float) Hsv(double h)
    {
        double x = 1 - Math.Abs(h / 60 % 2 - 1);
        (double r, double g, double b) = (int)(h / 60) switch { 0 => (1.0, x, 0.0), 1 => (x, 1.0, 0.0), 2 => (0.0, 1.0, x), 3 => (0.0, x, 1.0), 4 => (x, 0.0, 1.0), _ => (1.0, 0.0, x) };
        return ((float)r, (float)g, (float)b);
    }
}
