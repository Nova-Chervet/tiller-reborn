<img src="TillerApp/Assets/TillerReborn.png" width="96" align="right" alt="Tiller Reborn icon">

[![Build](https://github.com/Nova-Chervet/tiller-reborn/actions/workflows/build.yml/badge.svg)](https://github.com/Nova-Chervet/tiller-reborn/actions/workflows/build.yml)

# Tiller Reborn

A new companion app and a documented USB protocol for the **Tiller** time tracker.

> 🌐 **Web app and sync: [tiller.novamisoft.ch](https://tiller.novamisoft.ch)**
>
> Sign in from the Windows app to sync your projects and times between several computers,
> and track from any browser, even without the Tiller at hand: start and stop timers, manage
> projects and folders, see your statistics. 30 days free, no card needed.
> The Windows app itself stays free and works fully offline without an account.

Tiller was a USB desktop time tracker designed by Joan, a digital product agency in Melbourne,
launched on Kickstarter in 2017: a machined aluminium, touch-sensitive dial. You turn it to pick
a project and tap it to start or stop a timer. The product has been discontinued and the original
companion app can no longer be downloaded, which left the hardware unusable.
This project brings it back to life.

> A project by **Nova Chervet**, built with the help of **Claude** (Anthropic's AI assistant).
>
> Nova led the project: she decided to revive the device, ran every hands-on session with the
> hardware (captures, turns, taps, watching the LED through the command sweeps, noticing the
> disconnect/reconnect sequence on plug-in), defined what the app should do, chose the stack, the modern
> UI and the multilingual interface, and tested every build on the real Tiller.
> Claude decoded the captures, wrote the reverse-engineering tools and the app code,
> and iterated on them from her feedback.

## The app (`TillerApp/`)

Windows 10/11 desktop app, C# / .NET 10, WPF with [WPF-UI](https://github.com/lepoco/wpfui)
(Fluent / Windows 11 look, follows the system light/dark theme) and [HidSharp](https://www.nuget.org/packages/HidSharp).

- **Timer**: a big clock that takes the colour of the running project, one-click buttons to start any
  project, and today's entries.
- **Projects**: create, rename, delete, pick a colour; every time entry and the total per project.
- **Folders**: group projects (e.g. a company and its products). Each project keeps its own time;
  the folder shows their sum. Statistics can be grouped by project or by folder.
- **Statistics**: today / this week / this month / daily average / top project, time per project,
  time per day of the week (do you really work more on Thursdays?), and a day-by-day or month-by-month
  history, over 7 days, 30 days, 12 months or all time. Charts are coloured by project (or folder).
- **Settings**: language (English, French, German, Italian, Spanish, Russian), Tiller sensitivity, minimum entry length, grace delay (restart the same project within a few seconds of stopping it and the timer carries on, without a new entry — handy when a brush on the Tiller stops it by mistake), away detection, start with Windows.
- **Away detection**: while a timer runs, no keyboard or mouse for a while (10 minutes by default, 0 = off), or a
  locked or sleeping PC, counts as time away. Back at the PC, the app asks: keep that time, remove it and carry on,
  or remove it and stop. The delay is shared with your account (also adjustable on the website).
- **Updates**: the app checks GitHub for a new release at startup and every 6 hours, shows a notification,
  and updates itself in one click (download, SHA-256 check, restart; a running timer keeps running).
  Automatic checks can be turned off in Settings.
- **Turn the Tiller**: an on-screen dial opens to pick a project. **Tap** to start, tap again to stop;
  the LED is on while a timer runs. A folder shows as a ring: tap it to open its projects, and
  **↩ Back** returns to the top level. The dial opens straight inside the folder of the current project.
- **Double tap** a project or a folder for quick insights, like the original app: time on it today and
  this week against your total, a timeline of the day, a bar per day and its share of your week.
  With the dial closed, a double tap shows them for the current project. Any gesture goes back.
- **⚙ Settings** in the dial: adjust rotation sensitivity, the minimum entry length
  (shorter entries are discarded) and the grace delay with the Tiller itself, or open the app window.
- **Teams** (signed in, Team plan on the website): the team's projects appear on the Timer page, in a
  group of their own, and behind a single **Team** entry on the dial, so they never mix with your
  personal ones. There is still one timer: starting a team project stops a personal one and back.
  Folders and projects of a team are managed by its leader on the website; a member sees only their
  own time (and their own private rate, if they set one). Signed out, there are no teams.
- Lives in the notification area; reconnects automatically when the Tiller is unplugged;
  a running timer survives an app restart.
- Data is stored locally in `%APPDATA%\TillerNova\data.json`.

## Download

Get `TillerReborn.exe` from the [Releases](https://github.com/Nova-Chervet/tiller-reborn/releases) page.
On its first start the app renames itself `Tiller Reborn.exe` (any downloaded name works), and keeps that name
across updates.
It is a single, self-contained file: nothing to install, no .NET runtime needed. Plug in the Tiller and run it.
From version 1.2.0 on, the app updates itself: **Settings > Updates**.

The exe is not code-signed, so Windows SmartScreen may show a warning the first time:
click **More info**, then **Run anyway**.

## Build from source

### Requirements
- Windows 10 or 11 (the app uses WPF, so it only builds and runs on Windows)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0): `winget install Microsoft.DotNet.SDK.10`
- Git

NuGet packages (WPF-UI, HidSharp) are restored automatically on the first build.

### Quick build
```
git clone https://github.com/Nova-Chervet/tiller-reborn.git
cd tiller-reborn\TillerApp
build.bat
```
`build.bat` compiles the app into `TillerApp\publish\Tiller.exe` and starts it.
This build is framework-dependent: it needs the .NET 10 Desktop Runtime, which the SDK already includes.

### Self-contained build (same as the releases)
```
dotnet publish TillerApp\TillerApp.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true -o publish
```
The resulting `publish\Tiller.exe` runs on any 64-bit Windows 10/11 PC without .NET installed.

### Publishing a new version (maintainer)
```
release.bat 1.3.0
```
(or double-click `release.bat`: it asks for the version.) The script checks the repository is up to date,
shows the commits since the last version, opens Notepad to write the release notes (drafted from the commit
messages), asks for confirmation, then sets the version in `TillerApp.csproj`, commits, tags and pushes.
The notes are stored in the tag and shown on the GitHub release page. GitHub Actions builds the exe and creates the release; the app's update check
picks it up.

### Developing
Open `TillerApp/TillerApp.csproj` in Visual Studio 2022, JetBrains Rider or VS Code (C# Dev Kit) and run it (F5).
Close any other program using the Tiller first (for example the Python tools): the app needs the HID device.

## Continuous integration and releases

A GitHub Actions workflow (`.github/workflows/build.yml`) builds the self-contained exe on Windows
for every push and pull request. The exe is attached to each workflow run as a downloadable artifact.

To publish a release, push a version tag (`v1.1.0` or `1.1.0`):
```
git tag v1.1.0
git push origin v1.1.0
```
The workflow builds the app with that version number and creates a GitHub Release
with `TillerReborn.exe` attached (plus `Tiller-1.1.0-win-x64.exe`, the name the updater of versions up to 1.5.0
looks for) and auto-generated release notes.

## USB protocol

HID device, VID `0x16D0`, PID `0x0DE0`, product string `Tiller-T1.01`,
usage page `0x01` / usage `0x37` (Dial). No report IDs.
One 10-byte input report and one 8-byte output report.

### Input: 10 bytes, sent continuously (~125 Hz)

| Byte | Meaning |
|---|---|
| 0 | finger touching: `00` / `01` |
| 1 | signed rotation delta since the previous report (±1 when slow, up to ±3 when fast); **~640 units per full turn**, positive = clockwise |
| 2 | slow value updated once per second (`4a`–`63`), meaning unknown (temperature? sensor baseline?) |
| 3–5 | constant `12 c2 0c` |
| 6 | capacitive proximity, `00` → `ff`; rises ~60 ms before the touch is registered |
| 7–8 | constant `40 18` |
| 9 | `00` |

The dial has no detents. Taps and double taps are **not** detected by the firmware: they are short
contacts (~70–100 ms) without rotation and have to be recognised on the host side.

### Output: 8 bytes

| Command | Effect |
|---|---|
| `30 00 00 00 00 00 00 00` | LED off |
| `30 xx ...` (xx ≠ 0) | LED on, solid white |

No other command was found (all single-byte commands, colour layouts and checksum variants were swept).
Feature reports are not supported. On power-up the firmware plays a red/green/blue animation, so the LED
is RGB, but its colour is not controllable with the known commands. Contributions welcome.

On plug-in the device enumerates briefly, disconnects, then reconnects, which suggests a bootloader;
it does not show up under VID `0x16D0`.

## Timeular cube (beta)

Tiller Reborn can also use a Timeular tracker (the 8-sided cube, now sold by EARLY) over Bluetooth, without an account or subscription: Settings > Timeular cube, switch it on, flip the cube and choose a project for each face. The dock pauses. Tested on the original ZEI (Kickstarter); the current Tracker most likely uses the same protocol. Not affiliated with Timeular or EARLY.

Protocol: service `c7e70010-c847-11e6-8175-8c89a55d403c`, characteristic `c7e70012-…` (read + indicate), one byte: `0` = on the dock, `1`–`8` = face on top. The cube drops the connection now and then; the app reconnects and reads the face again.

## Reverse-engineering tools (`tools/`)

Python 3, `pip install hidapi` (the comments and prompts are in French).

- `tiller_sniff.py`: live report viewer, keyboard markers, CSV log
- `tiller_led_probe.py`: guided LED command tests
- `tiller_led_fuzz.py`: fast command sweep with a "press space when the LED changes" workflow
- `tiller_led_explore.py`: interactive console (send raw bytes, sweep one byte)
- `tiller_log.csv`: reference capture (one full turn left, one full turn right)
- `tiller_led_found.csv`: the LED command discovery
- `timeular_sniff.py`: Timeular cube (ZEI / Tracker) BLE explorer: scans, lists every service and characteristic, reads what is readable, subscribes to every notification, keyboard markers for the top face, CSV log (`pip install bleak`; work in progress)
- `make_icon.py`: generates the app icons in `TillerApp/Assets/` (`pip install pillow numpy`)

## Credits

- [DJRHails/rudder](https://github.com/DJRHails/rudder), for the first notes on the VID/PID and descriptors.
- Nova Chervet: project lead, hardware testing, product and UX decisions.
- Claude by Anthropic: AI pair-programmer (capture analysis, tools and app code).
- Tiller hardware by Joan, Melbourne. This project is not affiliated with them.

## License

[MIT](LICENSE)
