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


Run `ViperControl.exe` from wherever you downloaded or built it. If you downloaded it, SmartScreen may warn you because the exe isn't code-signed: choose **More info → Run anyway**, or unblock the zip first (Properties → Unblock).

### Installing

In the window, under **App**, choose **Install**. The app copies itself to `%LOCALAPPDATA%\Programs\ViperControl`, adds a **Viper Control** shortcut to the Start menu (so Windows search finds it), and adds an entry to **Settings → Apps**. Then it restarts from the installed copy, and you can delete the downloaded file. No administrator rights are needed.

- **Updating:** run a newer `ViperControl.exe`. If the installed copy is running, it asks whether to update it; otherwise use **Update** under **App**.
- **Uninstalling:** **Settings → Apps → Viper Control → Uninstall**. This closes the app if it's running and removes the app, its shortcut, its start-with-Windows entry and its settings.

### Using it

- Closing the window leaves the tray icon running. To quit, right-click the tray icon and choose **Exit**.
- Left-click the tray icon to open the window.
- If the icon is hidden, drag it from the taskbar overflow (^) onto the taskbar.
- While the mouse is asleep, the tray shows its last battery reading dimmed. The mouse outline appears only when the receiver isn't found or nothing has been read yet. Connection drops and recoveries are recorded in `%LOCALAPPDATA%\ViperControl\device.log`.

The app doesn't need administrator rights and never connects to the internet. It stores settings and logs in `%LOCALAPPDATA%\ViperControl`. Installing adds the files and entries described above, and turning on start-with-Windows adds one entry under the current user's `Run` registry key.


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
