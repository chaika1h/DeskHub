# DeskHub

A lightweight Windows 11 Fluent control hub for your PC peripherals—built to replace bloated vendor suites with a single low-memory tray app. Zero third-party packages, zero admin rights, zero internet calls.

## Supported devices

- **Razer Viper V3 HyperSpeed** *(USB HID `1532:00B8`)*
  - Live battery percentage & low-battery alerts, battery chemistry calibration (Alkaline / NiMH / Lithium)
  - 1–5 DPI stages (100–30,000 DPI, independent X × Y support) & active stage selection
  - Polling rate (125 / 500 / 1000 Hz) & sleep timer (1–15 min)
  - Focus-free Fluent DPI OSD popup when pressing the mouse DPI button
- **CMF Headphone Pro** *(Model `B175`, Bluetooth RFCOMM Nothing NT Link)*
  - Live headphone battery & charging state
  - Noise Control: Off, Transparency, and ANC (Low, Mid, High, Adaptive)
  - Equalizer presets (Pop, Rock, Electronic, Enhance vocals, Classical, Custom) + live 3-band Custom EQ (Bass / Mid / Treble, −6 to +6 dB)
  - Spatial Audio (Off / Concert / Cinema), Personal Sound toggle, Low Latency mode
  - Quick Disconnect from Windows Bluetooth
- **Samsung Galaxy Buds 2** *(SM-R177, Bluetooth RFCOMM Samsung SPP)*
  - Live Left / Right / Case battery levels, charging state & wear detection
  - Noise Control (Off / Noise Cancelling / Ambient Sound) & Ambient Sound volume (Low / Medium / High)
  - Equalizer presets (Normal, Bass boost, Soft, Dynamic, Clear, Treble boost)
  - Gaming Mode (low latency), Touchpad Lock, Seamless Earbud Connection, Find My Earbuds beep
  - Quick Disconnect from Windows Bluetooth

## Daily workflow features

- **Single combined tray icon:** Clean DeskHub emblem with a red alert dot when any connected device hits low battery (or pin one device's live `%` directly on the icon in Settings).
- **Rich right-click tray menu:** Live battery levels for all devices (click any device to jump straight to its controls) plus quick submenus for ANC mode, Low Latency, Touchpad Lock, and Quick Disconnect.
- **Home overview:** Slim Windows 11 left icon rail + clickable Home device cards with theme-aware vector artwork and live battery bars.
- **Fluent OSD toasts:** Non-intrusive Windows 11 Mica/Acrylic popups above the taskbar for mouse DPI switches, headset connections, and ANC mode changes—whether triggered via the global shortcut (`Ctrl+Alt+A`) or directly from your headset's physical/touch controls.
- **Theme & Language:** Follows Windows Light/Dark mode live, with full **English** and **Turkish** UI support.

## Running & installing

Pair your CMF Headphone Pro and/or Galaxy Buds 2 in Windows Bluetooth Settings as usual. Close Razer Synapse before using the Viper V3 HyperSpeed controls.

Run `DeskHub.exe`. In **Settings → Install on this PC**, DeskHub copies itself to `%LOCALAPPDATA%\Programs\DeskHub`, creates a Start Menu shortcut, adds a **Settings → Apps** uninstall entry, and automatically migrates any previous `ViperControl` settings.

Settings and diagnostic logs (`device.log`, `events.log`, `memory.log`) are stored in `%LOCALAPPDATA%\DeskHub`.

## Building from source

Requires the **.NET 10 SDK**:

```bash
dotnet test tests/DeskHub.Tests
dotnet publish src/DeskHub -c Release -p:SelfContained=false -o dist/small
dotnet publish src/DeskHub -c Release --self-contained true -p:EnableCompressionInSingleFile=true -o dist/standalone
```

Project layout:

- `src/DeskHub.Core`: Platform-agnostic device protocols (`Razer`, `Nothing`, `Samsung`) with zero dependencies.
- `src/DeskHub`: Windows 11 Fluent WPF app, Win32 HID & Winsock2 Bluetooth RFCOMM transports, tray icon, OSD, and settings.
- `tests/DeskHub.Tests`: Unit tests and golden-frame protocol verification for all three devices.

## License & credits

AGPL-3.0. Not affiliated with or endorsed by Razer, Nothing/CMF, or Samsung. Protocol documentation references [OpenSynapse](https://github.com/A1mAssist/OpenSynapse), [ear-web](https://github.com/radiance-project/ear-web) / [nothingctl](https://github.com/FormalSnake/nothingctl), and [GalaxyBudsClient](https://github.com/timschneeb/GalaxyBudsClient).
