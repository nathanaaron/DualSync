# HueDualSync

Screen-to-light sync for **several Hue bridges at once** (genuine Hue bridge and/or diyHue) from a
single Windows app — like running two copies of the Hue Sync app.

## Run

`publish\HueDualSync.exe` — needs the .NET 10 Desktop Runtime (installed).

* **Start sync / Stop sync** — or from the tray icon menu. Closing the window keeps it running in the tray; use *Exit* in the tray menu to quit.
* **Bridges** — tick a bridge to include it, untick to leave it out. This works while syncing too.
* Per bridge: **Area** (entertainment area), **Brightness**, **Delay ms** (to line up a slower bridge).
* **Capture** picks the display; **Intensity** is the smoothing (Subtle … Intense), as in Hue Sync.
* `HueDualSync.exe --minimized` starts in the tray.

Theme: Dark by default; Light or System via the Theme menu (restarts the app).

Settings: `%APPDATA%\HueDualSync\settings.json` (client keys are DPAPI-encrypted to your Windows user).
Log: `%APPDATA%\HueDualSync\log.txt`.

## Command-line (setup / testing)

```
HueDualSync.exe --cli pair <ip>              pair (press the link button within 30 s)
HueDualSync.exe --cli list                   bridges, areas, channel positions
HueDualSync.exe --cli area <bridge> <areaId> choose area
HueDualSync.exe --cli enable <bridge> on|off select / deselect
HueDualSync.exe --cli sweep [s]              colour-sweep test
HueDualSync.exe --cli sync [s]               headless screen sync
```

## How it works

| Part | File |
|---|---|
| REST: pairing (`generateclientkey`), entertainment areas, start/stop (CLIP v2), certificate pinning | `Core/HueBridgeClient.cs`, `Core/Pairing.cs` |
| DTLS 1.2 PSK (`TLS_PSK_WITH_AES_128_GCM_SHA256`) to UDP 2100, HueStream v2 RGB frames | `Core/EntertainmentStream.cs` |
| DXGI desktop duplication, GPU-downscaled to ~256 px wide | `Core/ScreenSampler.cs` |
| Per bridge: channel → screen region, delay buffer, smoothing, 50 Hz sender, auto-reconnect | `Core/BridgeSession.cs` |
| One capture fanned out to all enabled bridges | `Core/SyncEngine.cs` |

Channel position → screen: `x` (-1 left … 1 right) picks the column, `z` (-1 floor … 1 ceiling) the
row; each light samples a 34 % × 40 % window there (`ScreenMapping.RegionFor`).

A bridge serves one entertainment stream at a time, so don't run the Hue Sync app against the same
bridge while this app streams to it.

Build: `%USERPROFILE%\.dotnet\dotnet publish src\HueDualSync -c Release -o publish`
