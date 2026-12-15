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
                "saturation" when a.Length >= 3 => SetSaturation(a[1], a.Skip(2).Select(int.Parse).ToArray()),
                "whitebalance" when a.Length >= 5 => SetWhiteBalance(a[1], int.Parse(a[2]), int.Parse(a[3]), int.Parse(a[4])),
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
              saturation <bridge> <overall 0-300> [red green blue 0-200]  saturation in percent (100 = as captured)
              whitebalance <bridge> <red> <green> <blue>  white balance gains in percent, 50-150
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

    private static int SetSaturation(string key, int[] percent)
    {
        var s = AppSettings.Load();
        var b = Find(s, key);
        b.Saturation = Math.Clamp(percent[0], 0, BridgeSettings.MaxSaturation);
        if (percent.Length >= 4)
        {
            b.SaturationRed = Math.Clamp(percent[1], 0, BridgeSettings.MaxColourSaturation);
            b.SaturationGreen = Math.Clamp(percent[2], 0, BridgeSettings.MaxColourSaturation);
            b.SaturationBlue = Math.Clamp(percent[3], 0, BridgeSettings.MaxColourSaturation);
        }
        s.Save();
        Console.WriteLine($"{b.Name}: overall {b.Saturation}%, red {b.SaturationRed}%, green {b.SaturationGreen}%, blue {b.SaturationBlue}%");
        return 0;
    }

    private static int SetWhiteBalance(string key, int r, int g, int b)
    {
        var s = AppSettings.Load();
        var x = Find(s, key);
        x.WhiteRed = Math.Clamp(r, BridgeSettings.MinWhite, BridgeSettings.MaxWhite);
        x.WhiteGreen = Math.Clamp(g, BridgeSettings.MinWhite, BridgeSettings.MaxWhite);
        x.WhiteBlue = Math.Clamp(b, BridgeSettings.MinWhite, BridgeSettings.MaxWhite);
        s.Save();
        Console.WriteLine($"{x.Name}: white balance red {x.WhiteRed}%, green {x.WhiteGreen}%, blue {x.WhiteBlue}%");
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
