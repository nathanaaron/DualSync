# TODO

Planned changes and known bugs. Move items to `CHANGELOG.md` when they ship.

## Next up
- [ ] Tune the per-bridge delay so the genuine bridge and diyHue line up (both stream fine together).

## Features
- [ ] Global hotkey to start/stop sync.
- [ ] TV power for **LG webOS** and **Vizio** (both need a one-time pairing prompt on the TV for a real
      power reading; today they fall back to network presence) and Android / Google TV.
- [ ] Test the Samsung, Roku and Philips TV power readers on real TVs (only the Sony is tested).
- [ ] Optionally switch the TV off too when turning the lights off (needs the TV's key / pairing).
- [ ] PC monitors: read power over DDC/CI (VCP 0xD6) for monitors switched off with their button.
- [ ] Find bridges automatically (mDNS / Hue discovery) instead of typing the IP.
- [ ] Follow a bridge whose IP changes (look it up again by bridge id instead of needing a re-pair).
- [ ] Per-light brightness and delay, alongside the per-light colour settings.
- [ ] White-balance preview without syncing (start a short stream just for the preview).
- [ ] Letterbox / black-bar detection so lights don't go dark for widescreen films
      (ScreenCapture.NET has `BlackBarDetection`).
- [ ] HDR content: test and offer the capture library's HDR tone-mapping (`CaptureHdr`).
- [ ] Light-position editor / preview: show which screen region each light samples and allow adjusting
      it (front/back position `y` is currently ignored).
- [ ] Minimum brightness option, so lights don't switch off on very dark scenes.
- [ ] Remember the main window's size and position.
- [ ] Apply a theme change without restarting.
- [ ] Windows Graphics Capture backend as a fallback for hybrid-GPU laptops where DXGI duplication fails.
- [ ] Installer / single-file build and an update check.

## Bugs / known issues
- [ ] **Delay buffer can be too short at very high frame rates**: the history keeps 400 frames, so at
      a capture rate above ~200 fps a 2000 ms delay is cut short.
- [ ] The light outside the selected entertainment area reports no colour in diyHue's API (`xy`
      0,0) – diyHue-side, harmless.
- [ ] diyHue logs `last_button_press is not current_time, please check timezone setting` for pairing
      attempts made before the link button is pressed – diyHue-side, cosmetic.
- [ ] Collapsible section headers in the settings window draw a button border in dark mode (cosmetic).
- [ ] Desktop shortcut can keep showing the old generic icon until Windows' icon cache refreshes
      (sign out and in).
- [ ] The commit messages of v0.1 and v0.2 still say "v0.1a" / "v0.1b" (cosmetic; history not rewritten).

## Known limitations (by design / platform)
- Protected video (e.g. Netflix in a browser) captures as black, as with Hue Sync.
- A bridge serves one entertainment stream at a time: don't run the Hue Sync app against a bridge that
  HueDualSync is streaming to.
- Capture only delivers frames when the screen changes; smoothing covers the gaps.
