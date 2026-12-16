# HueDualSync

<img src="src/HueDualSync/Assets/app.png" width="96" alt="HueDualSync icon">

Screen-to-light sync for **several Hue bridges at once** (genuine Hue bridge and/or diyHue) from a
single Windows app — like running two copies of the Hue Sync app.

## Run

`publish\HueDualSync.exe` — needs the .NET 10 Desktop Runtime (installed).

* **Start sync / Stop sync** — or from the tray icon menu. Closing the window keeps it running in the tray; use *Exit* in the tray menu to quit.
* **Bridges** — tick a bridge to include it, untick to leave it out. This works while syncing too.
* **Brightness** next to Start sync dims all bridges at once (multiplied with each bridge's own brightness). The
  brightness sliders work when not syncing too: they dim the lights themselves, and the Lights switch turns them on
  at that brightness.
* **Lights** switch (next to Start sync, also in the tray menu) turns the selected bridges' entertainment-area lights
  on (to their last colour and brightness) or off, without syncing. Turning them off while syncing stops sync first,
  since the stream overrides on/off.
* **Options…** – app-wide options, separate from each bridge's settings. *Startup*: **start HueDualSync when Windows
  starts** (in the tray) and **start sync when HueDualSync starts**. *Display*: when Windows turns the screen on,
  **turn the lights on** and/or **start sync**; when it turns the screen off (e.g. display sleep), **turn the lights
  off** and/or **stop sync**. Only real changes count, not the state when the app starts.
  *TV*: Windows never hears about a TV switched off with its own remote (the HDMI link stays up), so the app can
  **follow the TV's own power** over the network: **Find TV** searches for it, and standby / on counts as the display
  turning off / on. Sony Bravia, Samsung (2018+), Roku TVs (TCL, Hisense, Sharp …) and Philips report their power
  directly, without a key or pairing; any other TV (LG, Vizio, Android / Google TV …) is followed by whether it
  answers on the network, which only works if it drops off the network in standby. While the TV is off, Windows
  waking the screen doesn't turn the lights on.
* Per bridge: **Area** (entertainment area), **Brightness**, **Delay ms** (to line up a slower bridge).
* A bridge that can't be reached when sync starts (e.g. restarting after a firmware update, or the PC just booted)
  shows *Waiting for the bridge…* and joins by itself once it answers.
* Per bridge **Settings…**, for **All lights** or for **one light** on top of those (pick under *Adjust*):
  * **Saturation**: overall 0–300 % (100 % = as captured) plus per-colour **Red / Green / Blue** 0–200 %
    (blended by hue, multiplied on top of overall), applied live with a before/after preview.
  * **White balance**: **Temperature** (cooler ↔ warmer, 12000 K … 2700 K around daylight white) and **Tint**
    (green ↔ magenta), plus *Advanced* red / green / blue gains 50–150 %. While you hold a white-balance slider
    that bridge's lights show white (each with its own balance) so you can match them, and return to the picture
    when you let go.
  * A light's own values stack on the All lights values (saturation and gains multiply, temperature and tint add);
    lights with their own values are marked *(adjusted)*. Picking a light flashes it (also the **Flash** button),
    so you can tell which physical light it is.
  The settings window stays open (and on top) when the main window is minimised.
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
HueDualSync.exe --cli autostart [on|off]     start with Windows (in the tray)
HueDualSync.exe --cli tv [find|off|<ip> [kind]]
        follow a TV's power; kind = sony, samsung, roku, philips or network to force how it is asked
HueDualSync.exe --cli adjust <bridge> [--light <name>] [key=value …]
        colour settings (no key=value shows them). Keys: saturation (0–300), red green blue (0–200),
        temperature tint (-100…100), gain-red gain-green gain-blue (50–150).
        e.g. --cli adjust 10.0.0.235 --light "Corner 1" temperature=15 tint=-5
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
| Display on/off: Windows (`GUID_CONSOLE_DISPLAY_STATE`) and the TV's own power (SSDP discovery, brand APIs, network presence) | `Core/DisplayPower.cs`, `Core/TvPower.cs` |

Channel position → screen: `x` (-1 left … 1 right) picks the column, `z` (-1 floor … 1 ceiling) the
row; each light samples a 34 % × 40 % window there (`ScreenMapping.RegionFor`).

A bridge serves one entertainment stream at a time, so don't run the Hue Sync app against the same
bridge while this app streams to it.

Build: `%USERPROFILE%\.dotnet\dotnet publish src\HueDualSync -c Release -o publish`
Test:  `%USERPROFILE%\.dotnet\dotnet test HueDualSync.sln`

Versions are numeric (v0.1, v0.2, …) until the first stable, complete build becomes v1.0.
See [CHANGELOG.md](CHANGELOG.md) for what changed and [TODO.md](TODO.md) for what's planned.
The icon is generated by `tools/make-icon.ps1`.
