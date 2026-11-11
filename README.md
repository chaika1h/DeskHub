# Viper Control

A small Windows 11 app for the **Razer Viper V3 HyperSpeed** (USB `1532:00B8`). It shows the battery level in the notification area and lets you change the mouse's settings. It doesn't need Razer Synapse.

- **Battery:** the percentage is drawn as the tray icon itself, with a level bar. You get a Windows notification when it reaches the warning level.
- **DPI stages:** 1–5 stages, 100–30000 DPI in steps of 50, and which stage is active. Type `800 x 1600` for separate X and Y values.
- **Polling rate:** 125, 500 or 1000 Hz.
- **Sleep timer:** 1–15 minutes.
- **Low-battery warning level:** 5–50%.
- **Battery type:** alkaline, rechargeable NiMH or lithium, so the percentage matches the AA cell you use.
- **Start with Windows:** starts minimised to the tray.
- **Theme:** use the system setting (followed live, including PowerToys Light Switch), or always light or always dark.
- **Language:** English or Turkish, following the Windows display language by default.
- **DPI on screen:** when you press the DPI button, the new DPI and stage appear briefly above the taskbar. The pop-up never takes focus. The app listens on the receiver's event channel and reads the DPI once per event. It doesn't poll, so it costs no extra battery. If the pop-up doesn't appear, the first reports the receiver sent are in `%LOCALAPPDATA%\ViperControl\events.log`.

Settings are stored in the mouse itself, so they still apply when the app isn't running.

## Running it

Close Razer Synapse first, and uninstall it if you're replacing it. Two programs talking to the receiver at once causes errors.

Pick one build:

| File | Size | Needs |
|---|---|---|
| `ViperControl-small.zip` | under 1 MB | [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) installed once |
| `ViperControl-standalone.zip` | about 60 MB | nothing |

Unzip it and put `ViperControl.exe` wherever you want it to live, for example `%LOCALAPPDATA%\Programs\ViperControl\`. Then run it. The exe isn't code-signed, so Windows SmartScreen will warn you the first time: choose **More info → Run anyway**.

- Closing the window leaves the tray icon running. To quit, right-click the tray icon and choose **Exit**.
- Left-click the tray icon to open the window.
- If the icon is hidden, drag it from the taskbar overflow (^) onto the taskbar.

The app doesn't need administrator rights and never connects to the internet. Its only files are `%LOCALAPPDATA%\ViperControl\settings.json` and, if you turn on start-with-Windows, one entry under the current user's `Run` registry key.


## Building from source

You need the .NET 10 SDK. It builds on Windows, or on Linux/macOS using `EnableWindowsTargeting`, which the project already sets.

```bash
dotnet test tests/ViperControl.Tests
dotnet publish src/ViperControl -c Release -p:SelfContained=false -o dist/small
dotnet publish src/ViperControl -c Release --self-contained true -p:EnableCompressionInSingleFile=true -o dist/standalone
```

Project layout:

- `src/ViperControl.Core`: the protocol, with no Windows dependencies. It handles packet layout, the checksum, retries, and verified writes.
- `src/ViperControl`: the WPF app with the Windows 11 Fluent theme, plus HID access, the tray icon and settings.
- `tests/ViperControl.Tests`: the simulated mouse and protocol tests.

## License

AGPL-3.0, matching OpenSynapse, whose device documentation this is based on. Not affiliated with or endorsed by Razer.
