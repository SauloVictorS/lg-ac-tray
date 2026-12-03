# LG air conditioners in the Windows tray

A small app to control LG (ThinQ) air conditioners from the Windows tray: power, temperature, mode, fan speed, swing, display light, turn off after a while, and scenes. It uses the **official LG ThinQ Connect API** with your personal access token.

![The panel next to the tray, with two units side by side](docs/screenshots/panel.png)

<details>
<summary>Settings</summary>

![Settings: token, account region, language and keyboard shortcuts](docs/screenshots/settings.png)

</details>

<sub>Screenshots taken in demo mode (`LgAcTray.exe --demo --lang en`), with two made-up units.</sub>

- **Click the icon:** opens the panel next to the clock, with one card per unit.
- **Right click:** quick menu. Turn each unit on and off, scenes, temperature, turn all on or off.
- **Global keyboard shortcuts**, configurable. By default `Ctrl+Alt+A` opens the panel and `Ctrl+Alt+Shift+A` turns all units off.
- **The icon shows the state:**
  - blue circle: some unit is on;
  - just the snowflake: all off;
  - amber dot: the token is missing, there is no network, or a unit reports a fault.
- **The icon tooltip** (hover over it) shows each unit, its target temperature and the room temperature.
- **Portuguese and English.** By default it follows the Windows language (Portuguese if Windows is in Portuguese, English otherwise). You can pin it in Settings → General → **Idioma / Language**; the change applies right away.

C# / WPF, .NET 10, no third-party packages in the app (only xUnit in the tests).

## Download

Get the latest `.exe` from the [Releases page](https://github.com/SauloVictorS/lg-ac-tray/releases/latest):

| File | Size | Needs |
|---|---|---|
| `LgAcTray-<version>-win-x64.exe` | ~0.3 MB | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) |
| `LgAcTray-<version>-win-x64-self-contained.exe` | ~70 MB | nothing |

The executable isn't signed, so Windows SmartScreen may warn the first time (**More info → Run anyway**). See also [Antivirus](#antivirus-kaspersky).

## Requirements

- Windows 10 or 11.
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) for the small `.exe`. The self-contained `.exe` doesn't need it.
- To build: .NET 10 SDK. Visual Studio 2026 or `dotnet` on the command line.
- The units registered in the LG ThinQ app, with remote control enabled.

## First run

1. Sign in at <https://connect-pat.lgthinq.com> with the same LG account as the ThinQ app.
2. Create a token (PAT). Tick the permissions to list devices, read their state and control them.
3. Open the app. Without a token, it opens straight into Settings. Paste the token and click **Test and save**. The app tests the token with LG before saving it and shows the units it found.

The token is kept in the **Windows Credential Manager**, under the name `LgAcTray:lg-thinq-token`, never in a file.

The default region is **Americas (AIC)** and the country **BR**. For an account from another country, change it in Settings → Account region.

### Trying it without a token

```
LgAcTray.exe --demo
```

Opens the panel with two made-up units (a fake API inside the app itself, in `ThinQ/DemoApi.cs`). Nothing leaves the machine and no real air conditioner is touched. It can run alongside the normal app.

To see it in another language for that run only, without changing the settings: `LgAcTray.exe --demo --lang en` (or `pt`).

### Command line

| Argument | What it does |
|---|---|
| `--demo` | Fake units (see above). |
| `--open` | Opens the panel at startup. |
| `--lang pt\|en` | The UI language for this run only. |
| `--make-icon <path>` | Writes the app's `.ico` and exits (used by `scripts/make-icon.ps1`). |
| `--tray` | What "Start with Windows" passes; starts in the tray (the default anyway). |

## Build, test and publish

```powershell
dotnet build                            # builds the solution (LgAcTray.slnx)
dotnet test                             # 78 tests, no network and no device
.\scripts\publish.ps1                   # dist\LgAcTray.exe (~0.3 MB, uses the installed .NET)
.\scripts\publish.ps1 -SelfContained    # dist\LgAcTray.exe (~70 MB, runs without .NET)
```

To publish a release, push a version tag (`git tag v0.1.0`, then `git push origin v0.1.0`). The `Release` workflow in `.github/workflows/release.yml` runs the tests, builds both executables and attaches them to a new GitHub Release.

In Visual Studio, open `LgAcTray.slnx`. To run in demo mode, put `--demo` in the project's command-line arguments.

To start with Windows: icon menu → **Start with Windows**. The app writes an entry to `HKCU\...\Run` pointing to the `.exe` it is running from. So put the `.exe` in a fixed folder before turning this on, for example `%LOCALAPPDATA%\Programs\LgAcTray`.

### Antivirus (Kaspersky)

With the icon embedded in the `.exe`, Kaspersky flagged the executable as `VHO:Trojan.Win32.Sdum.gen`. That is a cloud heuristic detection, common for new, unsigned executables. Without the embedded icon, it didn't complain.

That's why the icon is left out of the `.exe` by default. The tray icon is drawn in code and doesn't change. If you want the icon in Explorer, use `.\scripts\publish.ps1 -EmbedIcon` and add an antivirus exclusion. The definitive fix would be to sign the executable.

## Structure

```
src/LgAcTray/
  ThinQ/Ac.cs              the pure logic: state, commands, steps, scenes, phrases (no network)
  ThinQ/ThinQClient.cs     the HTTP client for the ThinQ Connect API
  ThinQ/DemoApi.cs         the fake API behind --demo
  Services/AcService.cs    the units' state; runs the actions from the panel, the menu and the shortcuts
  Services/HotKeys.cs      global shortcuts (RegisterHotKey)
  Services/CredentialStore.cs   the token in the Credential Manager
  Services/AppConfig.cs    %APPDATA%\LgAcTray\config.json (shortcuts, region, language, client id)
  Localization.cs          Portuguese and English: L.T("texto", "text") wherever text is shown
  UI/PanelWindow.xaml(.cs) the panel near the tray
  UI/UnitCard.cs           the card of each unit
  UI/SettingsView.cs       the settings
  UI/TrayIcon.cs           the icon, the tooltip and the tray menu
  UI/Theme.xaml            colors and styles
scripts/
  publish.ps1              builds dist\LgAcTray.exe
  make-icon.ps1            regenerates Assets\app.ico from the code drawing
tests/LgAcTray.Tests/      xUnit: the logic, the configuration and the HTTP client against a fake API
```

## How the conversation with LG works

There are three calls:
- `GET /devices` lists the devices;
- `GET /devices/{id}/state` reads the state;
- `POST /devices/{id}/control` sends the command.

The headers are the token (`Bearer`), `x-country`, `x-client-id` (one per installation, stored in `config.json`), `x-message-id` (one per call), `x-api-key` (the public key from LG's official SDK) and `x-service-phase: OP`.

What the code already handles, following the original project:
- **A single beep:** several changes go in a single body, because the unit beeps on every command. If the unit rejects the set, they go one by one.
- **Turning on a unit that is already on** (or off one that is already off) makes LG reject the whole command (error 2302). The app reads the state first and drops that part.
- **Changing the mode** makes the unit go back to the temperature and fan speed stored for that mode. The mode goes first, on its own; after a 2.5 s pause the temperature goes, and the fan speed goes in a step of its own.
- **Errors 2208 and 2209** (unit busy) are retried after 1.5 s and 3 s.

These behaviors came from the original project and were tested by its author, on their units (model RAC_0B0001_WW). **They haven't been tested on your units yet.** This repository's tests only check the logic, against a fake API.

The first time with your token, it's worth testing command by command: power, temperature, mode, fan speed, swing, light, turn off after, scenes and power off. Follow along in the log. If something doesn't take, the log shows what was sent and LG's error.

## Files and privacy

- `%APPDATA%\LgAcTray\config.json`: shortcuts, region, language, focused unit and client id. Nothing secret. Files from older versions (with Portuguese keys) are migrated automatically on startup.
- `%APPDATA%\LgAcTray\log.txt`: what was sent to each unit and the errors. Never contains the token. Capped at ~256 KB.
- The app only talks to LG's API (`api-*.lgthinq.com`). No telemetry.

Memory measured on this PC: with the panel open, ~150 MB working set; hidden, in the tray, ~10–15 MB (the app gives back the UI's memory when the panel is hidden). Idle CPU between reads, which happen every 2 minutes.

## Credits

The logic in `ThinQ/Ac.cs` and `ThinQ/ThinQClient.cs` and the UI design were ported to C# from the air conditioner module of Orion Notch, a fork of Coucou by Louis Raillé (MIT license, © 2026 Louis Raillé). The original module, in turn, learned the API's behavior from lg-ac-desktop by gabrielcs-aero (MIT).

The `x-api-key` public key is the one from LG's official SDK (pythinqconnect). It is the same for every client and is not a secret.
