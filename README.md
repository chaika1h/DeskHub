# DeskHub

A lightweight Windows 11 Fluent control hub for your PC peripherals—built to replace bloated vendor suites with a single low-memory tray app. Zero third-party packages, zero admin rights, zero telemetry.

## Supported devices

DeskHub separates **Hardware-verified** devices (tested directly on real hardware) from **Experimental** devices (built from public protocol specifications and community captures). Experimental devices display an in-app badge and can export a redacted debug log under **Settings → Debug log** to help troubleshoot protocol quirks.

### Hardware-verified

- **Razer Viper V3 HyperSpeed** *(USB HID `1532:00B8`)*
  - Live battery percentage & low-battery alerts, battery chemistry calibration (Alkaline / NiMH / Lithium)
  - 1–5 DPI stages (100–30,000 DPI, independent X × Y support) & active stage selection
  - Polling rate (125 / 500 / 1000 Hz) & sleep timer (1–15 min)
  - Focus-free Fluent DPI OSD popup when pressing the mouse DPI button
- **CMF Headphone Pro** *(Model `B175`, Bluetooth RFCOMM Nothing NT Link)*
  - Live headphone battery & charging state
  - Noise Control (ANC / Off / Transparency) + 4-step ANC strength (Low / Mid / High / Adaptive)
  - Equalizer presets (Pop, Rock, Electronic, Enhance vocals, Classical, Custom) + live 3-band Custom EQ (−6 to +6 dB)
  - Spatial Audio (Off / Concert / Cinema), Personal Sound toggle, Low Latency mode, Quick Disconnect
- **Samsung Galaxy Buds 2** *(SM-R177, Bluetooth RFCOMM Samsung SPP)*
  - Live Left / Right / Case battery levels, charging state & wear detection
  - Noise Control (ANC / Off / Ambient) + 3-step Ambient Sound volume slider (Low / Medium / High)
  - Equalizer presets (Normal, Bass boost, Soft, Dynamic, Clear, Treble boost)
  - Gaming Mode (low latency), Touchpad Lock, Seamless Earbud Connection, Find My Earbuds beep, Quick Disconnect
- **Soundcore Liberty 5 Pro** *(D1203, Bluetooth RFCOMM Soundcore TLV)*
  - Live Left / Right / Case battery levels & charging state
  - Noise Control (ANC / Off / Transparency), Manual vs Adaptive ANC, 5-step dotted ANC slider, Transparency vocal mode
  - Parametric 8-band EQ (`03 8A`) with firmware-aware presets & Custom EQ
  - Dual Connection, Wearing Detection, LDAC, Sound Field, Easy Chat, Touch / Low-Battery / In-Ear Tones, Auto Power Off, Volume Limit, Find Device

### Experimental

- **Razer wireless & wired mice** *(14 additional Razer 90-byte HID models: Viper V3 Pro, Viper V2 Pro, DeathAdder V3 Pro / HyperSpeed, Basilisk V3 Pro / V3 X HyperSpeed, Cobra Pro, Orochi V2)*
- **Logitech HID++ 2.0 mice** *(13 Lightspeed, Unifying & Logi Bolt receivers plus wired USB mice: G Pro X Superlight 1/2/2 DEX, G Pro Wireless, G305, G502 X / Lightspeed, G703, G903, MX Master 3/3S, MX Anywhere 3/3S — dynamic feature discovery for battery, DPI, up to 8000 Hz polling rate, and onboard memory mode)*
- **Nothing / CMF audio** *(Nothing Headphone (1), Nothing Ear, Nothing Ear (a), CMF Buds)*
- **Samsung Galaxy Buds** *(Buds 2 Pro, Buds Pro, Buds FE, Buds Live, Buds+, Buds 3, Buds 3 Pro)*
- **Anker Soundcore** *(Liberty 5 Pro Max `D1204`, Liberty 5, Liberty 4 / 4 NC / 4 Pro, Space One / One Pro, Space Q45, Space 2, Q20i / Q21i NC, Life Q30 / Q35, Sport X20, P30i / P40i, and generic Soundcore fallback)*
- **Generic Bluetooth audio** *(Any standard Bluetooth headset/speaker with Windows battery reporting and Quick Disconnect)*

## Daily workflow features

- **Tray flyout & combined icon:** Single DeskHub tray icon (with optional pinned device `%` and low-battery indicator) opening a Fluent flyout with **active connected devices sorted to the top** and one-click ANC / Low Latency / Quick Disconnect controls.
- **Editable Home:** **Home → Edit** lets you hide device cards from Home and reorder them; hidden devices stay in the sidebar, tray and hotkeys. Also available per device as **Customize → Show on Home**.
- **Per-app Profiles:** Automatically switch mouse DPI/polling rate and headset ANC/gaming mode when specific games or apps take focus.
- **Global Hotkeys & Fluent OSD:** Focus-free Windows 11 Mica/Acrylic toasts for mouse DPI switches, device connections, and ANC changes (via customizable global shortcuts or physical headset buttons).
- **Redacted Debug Log:** **Settings → Debug log** generates a privacy-safe diagnostic report (salted correlatable MAC/BT hashes, redacted Windows username & custom names, raw protocol hex stripped unless explicitly opted in) with a live preview before copying.
- **Verified Automatic Updates:** Checks GitHub Releases (`chaika1h/DeskHub`) with a 6-hour startup cooldown and verifies every downloaded `DeskHub-win-x64.exe` against the release's `SHA256SUMS.txt` before launching.
- **Theme & Language:** Follows Windows Light/Dark mode live, with full **English** and **Turkish** UI support.

## Running & installing

Download `DeskHub-win-x64.exe` (requires the .NET 10 Desktop Runtime) from [Releases](https://github.com/chaika1h/DeskHub/releases/latest).

Pair your Bluetooth devices in Windows Bluetooth Settings as usual. Close vendor suites (Razer Synapse, Logitech G HUB) before controlling mice with DeskHub.

Run DeskHub. In **Settings → Install on this PC**, DeskHub copies itself to `%LOCALAPPDATA%\Programs\DeskHub`, creates a Start Menu shortcut, adds a **Settings → Apps** uninstall entry, and migrates any previous `ViperControl` settings.

Settings and diagnostic logs (`device.log`, `events.log`, `memory.log`) are stored in `%LOCALAPPDATA%\DeskHub` (overrideable via `DESKHUB_DATA_DIR` for testing). `device.log` also records when DeskHub starts, exits or crashes.

## Building from source

Requires the **.NET 10 SDK**:

```bash
dotnet test tests/DeskHub.Tests -c Release
dotnet test tests/DeskHub.UiTests -c Release   # Windows only (WPF render & binding checks)
dotnet publish src/DeskHub -c Release -p:SelfContained=false -o dist
dist/DeskHub.exe --smoke-test                   # Windows only (real binary startup check)
```

Project layout:

- `src/DeskHub.Core`: Platform-agnostic device protocols (`Razer`, `Logitech`, `Nothing`, `Samsung`, `Soundcore`), `LogRedactor`, and `UpdateIntegrity` with zero NuGet dependencies.
- `src/DeskHub`: Windows 11 Fluent WPF app, Win32 HID & Winsock2 Bluetooth RFCOMM transports, tray flyout, OSD, profiles, hotkeys, and updater. It runs as two processes: the tray process (`TrayHost`) owns the devices and settings and never loads WPF, and the window process (`App`) exists only while a window or the flyout is open and reaches the devices through a named pipe (`DeskHub.Core/Ipc`). WPF keeps Direct3D 9 loaded until its process ends, and that blocks NVIDIA Advanced Optimus GPU switching.
- `tests/DeskHub.Tests`: Cross-platform protocol, redaction, and update integrity unit tests.
- `tests/DeskHub.UiTests`: Windows WPF smoke tests rendering `MainWindow`, every device page, and `TrayFlyoutWindow` across Light/Dark themes and English/Turkish locales with strict binding-error assertions.

## License & credits

AGPL-3.0. Not affiliated with or endorsed by Razer, Logitech, Nothing/CMF, Samsung, or Anker/Soundcore.

Protocol documentation and community references:
- [OpenSynapse](https://github.com/A1mAssist/OpenSynapse) (Razer HID protocol)
- Logitech public HID++ 2.0 protocol specification (Logitech mice & receivers)
- [ear-web](https://github.com/radiance-project/ear-web) / [nothingctl](https://github.com/FormalSnake/nothingctl) (Nothing / CMF NT Link)
- [GalaxyBudsClient](https://github.com/timschneeb/GalaxyBudsClient) (Samsung Galaxy Buds SPP)
- [OpenSCQ30](https://github.com/Oppzippy/OpenSCQ30) (Anker Soundcore protocols & real device captures)
- [PairFree](https://github.com/Omega-Destroyer/PairFree) (Bluetooth quick-disconnect reference)
