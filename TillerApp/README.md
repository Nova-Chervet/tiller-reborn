# Tiller Reborn: Windows app

## Build (once)
1. Install the .NET 10 SDK: `winget install Microsoft.DotNet.SDK.10`
2. Double-click `build.bat`
   (or `dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish`)
3. The app is `publish\Tiller.exe`

## Usage
- **Turn** the Tiller: the project dial opens in the middle of the screen.
- **Tap** with the dial open: starts the selected project (or stops it if it is already running).
- **Tap** without the dial: stops the running timer and shows the elapsed time,
  or restarts the last project if nothing is running.
- The last entry of the dial, **⚙ Settings**, opens a settings menu driven entirely by the Tiller:
  turn to pick a setting, tap, turn to adjust the value, tap to save.
  - **Rotation**: sensitivity, as entries per full turn (4–20, default 10)
  - **Minimum time**: entries shorter than this are not saved (0–60 s, default 5 s, 0 = off).
    When signed in, it is synced with the account: the website uses (and can change) the same value.
  - **Open app** and **Close**
- The LED is on while a timer is running.
- Minimising or closing the window sends it to the notification area;
  to quit: right-click the icon > Quit.
- Language, sensitivity, minimum time and start with Windows: **Settings** page of the app.

## Data
`%APPDATA%\TillerNova\data.json` (plain JSON, back it up if needed).

## Settings
Rotation sensitivity and minimum time are set from the Tiller (dial > ⚙ Settings)
and stored with the data. Other constants, in `TillerDevice.cs` (class `GestureDetector`):
- `UnitsPerTurn = 640`: rotation units reported for one full turn (measured)
- `TapMaxMs = 350`: longest contact still counted as a tap
- `TapRotTolerance = 16`: rotation tolerated during a tap

## Start with Windows
Toggle it in the app: Settings > Start with Windows. The app then starts in the notification area
(registry value `TillerReborn` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`).
