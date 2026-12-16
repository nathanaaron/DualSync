# Changelog

All notable changes to HueDualSync. Versions are numeric (v0.1, v0.2, …); v1.0 will be the first
stable, complete build. Format loosely follows [Keep a Changelog](https://keepachangelog.com/).

## [0.14] – 2026-12-16

### Added
- Options → *TV*: **follow the TV's own power**. Windows only notices the display turning off when it
  turns it off itself (display sleep); a TV switched off with its remote keeps the HDMI link up, so the
  lights stayed on. The app now asks the TV every 3 s, and the TV going to standby / coming on counts as the
  display turning off / on (the same *Display* options apply).
  - **Find TV** searches the network (SSDP) and fills in the address, name and how to ask it; several
    TVs give a list. **Check** identifies a typed address and shows whether the TV is on.
  - Read directly, with no key or pairing: **Sony Bravia** (`getPowerStatus`), **Samsung** 2018+
    (`:8001/api/v2/` `PowerState`; older sets count as on while they answer), **Roku TVs** – TCL,
    Hisense, Sharp … (`:8060/query/device-info` `power-mode`; Roku sticks are skipped) and **Philips**
    (`:1925/6/powerstate`). Only the Sony is tested on real hardware.
  - Any other TV: **network presence** (ping, or a common TV port) – works for TVs that drop off the
    network in standby. Can also be chosen by hand under *Ask it as*.
  - A TV that stops answering counts as off only after 4 polls (~12 s), so a network hiccup doesn't
    switch the lights off.
  - While the TV is off, Windows waking the screen (e.g. a mouse nudge) doesn't turn the lights on.
  - CLI: `--cli tv [find|off|<ip> [kind]]`.
- 4 unit tests (each brand's answer, standby / unreachable → off, the Windows + TV rule) – 38 in total.

## [0.13] – 2026-12-15

### Added
- Options → *Startup*: **Start HueDualSync when Windows starts** (in the tray, via the current user's Run
  key – no admin rights) and **Start sync when HueDualSync starts**. The startup entry is refreshed if the
  app has moved. CLI: `--cli autostart [on|off]`.

### Fixed
- A bridge that can't be reached when sync starts no longer fails for good: it shows *Waiting for the
  bridge…* and retries every 5 s until it answers, then joins the sync. Found when the genuine bridge
  installed a firmware update (2026-12-15 14:48) and refused connections / answered HTTP 500 while
  restarting. Wrong certificates and missing areas still fail straight away.
- Bridge server errors (HTTP 5xx) are reported as "Bridge is busy or restarting" instead of dumping the
  bridge's HTML error page into the log; full details go on a separate log line.
- Stopping sync while a bridge is still connecting no longer leaves its stream open.
- 1 unit test (which errors are retried) – 34 in total.

## [0.12] – 2026-12-15

### Changed
- The **brightness sliders** (master and per bridge) now also work when not syncing: while the lights
  are on, moving a slider sets the lights' brightness (master × bridge, 0 % = dimmest, not off).
  Changes are coalesced so dragging doesn't flood the bridges (the Hue bridge allows about one group
  command per second). The **Lights** switch and the display option turn the lights on at that
  brightness, so the sliders work like a dimmer either way.
- 1 unit test (slider → Hue brightness) – 33 in total.

## [0.11] – 2026-12-15

### Added
- **Lights switch** on the main window (and *Turn lights on/off* in the tray menu): switches the selected
  bridges' entertainment-area lights on – to their last colour and brightness – or off, separate from
  sync. Turning off while syncing stops sync first (the stream overrides on/off). The switch follows the
  real state (checked every 20 s while not syncing, so changes from other apps show up).
- Display options to **turn the lights on** when the display turns on and **turn them off** when it
  turns off (stopping sync first), alongside the existing start/stop sync options.
- **Options…** window on the main window for app-wide options; the display options moved there.

### Changed
- Display handling split into detecting real changes and deciding what to do from the options;
  tests updated – 32 in total.

## [0.10] – 2026-12-15

### Added
- **Master brightness** slider on the main window, next to Start sync: dims every bridge at once,
  multiplied with each bridge's own brightness. Applies live and is saved.
- **Start sync when the display turns on** and **Stop sync when the display turns off** (both off by
  default), using Windows' display power notifications. Only real changes act – not the display state
  when the app starts – and dimming doesn't count as turning on. After the display turns on, sync starts
  after 2 s so the network is back after waking from sleep. Display changes are logged.
- 4 unit tests (master brightness, display on/off decisions) – 32 in total.

### Notes
- The genuine Hue bridge has been paired and tested, streaming alongside diyHue.

## [0.9] – 2026-12-15

### Added
- **Find a light**: picking a light under *Adjust* flashes it white so you can tell which physical light it
  is; a **Flash** button next to the list flashes it again. While syncing it blinks through the stream
  (about 2.4 s, the other lights keep syncing); otherwise it blinks 3 times with ordinary light commands
  and then restores the light's previous state (works with every diyHue light type, unlike the bridge's
  own identify alert).
- 2 unit tests (flash pattern, never saved) – 28 in total.

## [0.8] – 2026-12-15

### Added
- **Per-light settings**: an *Adjust* choice at the top of the settings window picks **All lights** or one
  light (named after its device, from the bridge). Saturation and white balance work the same way for both:
  a light's own values stack on the All lights values (saturation and gains multiply, temperature and tint
  add). Lights with their own values are marked *(adjusted)*; **Reset** acts on the current choice
  (*Reset everything* for All lights clears the per-light values too).
- **Colour temperature** (cooler ↔ warmer, black-body 12000 K … 2700 K around 6500 K, even steps in mired)
  and **tint** (green ↔ magenta) as the main white-balance controls. Whites never get brighter, only shift.
- The hold-to-white preview shows every light with its own balance, so one light can be matched to the others.
- 8 unit tests for per-light stacking, temperature, tint and saving – 26 in total.

### Changed
- Red / green / blue white-balance gains moved under a collapsed **Advanced** part (opens by itself
  when they are not at 100 %). Existing values carry over as the All lights values.
- CLI: `saturation` and `whitebalance` are replaced by one command,
  `--cli adjust <bridge> [--light <name>] [key=value …]`.

## [0.7] – 2026-12-15

### Added
- **White balance** per bridge: red, green and blue gains (50–150 %, default 100 %), applied after
  saturation and before brightness. Meant for lights whose whites have a tint.
- **Hold-to-white preview**: while a white-balance slider is held (or nudged with the keyboard or
  mouse wheel), that bridge's lights show white through the white balance so they can be matched to
  other lights; they return to the picture as soon as the slider is released. Needs sync running;
  the window says so otherwise. The preview is never saved and is cleared if the window closes.
- "White as sent" swatch in the white-balance section; the saturation preview now includes white balance.
- CLI: `--cli whitebalance <bridge> <red> <green> <blue>`.
- 5 more unit tests (white balance, output order, white preview, defaults) – 18 in total.

### Changed
- The settings window is organised in collapsible sections (**Saturation**, **White balance**) that
  work as an accordion – one open at a time, so the window always fits on screen. The open section
  is remembered while the app runs.
- **Reset all to 100%** and **Cancel** now cover white balance too.

## [0.6] – 2026-12-15

### Changed
- The bridge **Settings…** window no longer blocks the main window. It has its own taskbar entry and
  minimise button, and minimising the main window leaves it open, so saturation can be tuned while
  media plays.
- **Keep on top** option in the settings window (on by default) so it stays above a playing video.
- One settings window per bridge: clicking **Settings…** again brings the open one back.

### Fixed
- Cancelling the settings window could leave unconfirmed saturation values in `settings.json` if
  another setting was saved while the window was open; closing now always saves the confirmed values.
- Removing a bridge closes its open settings window.

### Added
- `CHANGELOG.md` (this file, back-filled to v0.1) and `TODO.md`.

## [0.5] – 2026-12-15

### Added
- Per-colour **Red / Green / Blue** saturation (0–200 %) for each bridge, multiplied on top of the
  overall saturation. Colours between the primaries blend the two nearest (yellow = red + green,
  purple = red + blue); greys are never affected. Meant to make up for lights that render some
  colours weakly.
- **Reset all to 100%** in the settings window; Cancel reverts all four values.
- CLI: `--cli saturation <bridge> <overall> [red green blue]`.
- Solution file and xUnit test project (`tests/HueDualSync.Tests`): 13 tests for the colour maths,
  clamping, and loading older settings files.

### Changed
- Overall saturation range raised from 0–200 % to **0–300 %**.
- Settings preview widened to eight sample colours.

## [0.4] – 2026-12-15

### Added
- Per-bridge **Settings…** window with a **Saturation** slider (0–200 %, 100 % = as captured),
  applied live while syncing, with a before/after colour preview. Saturation is scaled around
  luminance, so brightness is kept.
- CLI: `--cli saturation <bridge> <percent>`.

## [0.3] – 2026-12-15

### Added
- App icon: two overlapping circles in trans-flag blue (`#5BCEFA`) and pink (`#F5A9B8`) with a purple
  (`#A47FE8`) overlap. Multi-size `.ico` (16–256 px) used for the exe, window and tray, generated by
  `tools/make-icon.ps1`.

### Changed
- Versioning switched to plain numbers. Earlier releases re-tagged `v0.1` (was `v0.1a`) and `v0.2`
  (was `v0.1b`); their commit messages still show the old names.

## [0.2] – 2026-12-15 (tagged `v0.1b` at the time)

### Added
- Dark theme by default; **Theme** menu with Dark / Light / System (restarts the app to apply).
- Version number in the window title.

### Changed
- Buttons have more padding; larger, bold **Start/Stop sync** button.
- Sizes follow the font height and drop-downs fit their longest item, so nothing is cut off at high
  display scaling (e.g. 4K at 300 %).
- Status colours tuned to stay readable on dark backgrounds.

### Fixed
- `--cli` mode was not DPI aware, so screen capture saw a scaled-down 1280×720 desktop on a 4K display.

## [0.1] – 2026-12-15 (tagged `v0.1a` at the time)

First working version: one screen capture streamed to several Hue Entertainment bridges at once,
each selectable on its own. Tested against diyHue.

### Added
- Pairing with a bridge's link button (`generateclientkey`); the HTTPS certificate is pinned on
  first use; client keys stored DPAPI-encrypted in `%APPDATA%\HueDualSync\settings.json`.
- Entertainment areas read over the CLIP v2 API; streaming started and stopped per area.
- DTLS 1.2 PSK (`TLS_PSK_WITH_AES_128_GCM_SHA256`) stream to UDP 2100 with HueStream v2 RGB frames
  (BouncyCastle).
- DXGI desktop-duplication capture, downscaled on the GPU; each channel samples the screen region
  matching its position in the entertainment area.
- Per bridge: enable/disable (also while syncing), entertainment area, brightness, delay (to line up
  bridges); global intensity (smoothing) and display choice; 50 Hz sender with auto-reconnect.
- WinForms window with tray icon (closing the window keeps syncing); single instance.
- `--cli` mode: `pair`, `list`, `area`, `enable`, `sweep` (test colours), `sync` (headless).
- Verified on diyHue: 50 fps, 0 dropped frames, lights restored when the stream stops.

[0.14]: https://github.com/nathanaaron/DualSync/compare/v0.13...v0.14
[0.13]: https://github.com/nathanaaron/DualSync/compare/v0.12...v0.13
[0.12]: https://github.com/nathanaaron/DualSync/compare/v0.11...v0.12
[0.11]: https://github.com/nathanaaron/DualSync/compare/v0.10...v0.11
[0.10]: https://github.com/nathanaaron/DualSync/compare/v0.9...v0.10
[0.9]: https://github.com/nathanaaron/DualSync/compare/v0.8...v0.9
[0.8]: https://github.com/nathanaaron/DualSync/compare/v0.7...v0.8
[0.7]: https://github.com/nathanaaron/DualSync/compare/v0.6...v0.7
[0.6]: https://github.com/nathanaaron/DualSync/compare/v0.5...v0.6
[0.5]: https://github.com/nathanaaron/DualSync/compare/v0.4...v0.5
[0.4]: https://github.com/nathanaaron/DualSync/compare/v0.3...v0.4
[0.3]: https://github.com/nathanaaron/DualSync/compare/v0.2...v0.3
[0.2]: https://github.com/nathanaaron/DualSync/compare/v0.1...v0.2
[0.1]: https://github.com/nathanaaron/DualSync/releases/tag/v0.1
