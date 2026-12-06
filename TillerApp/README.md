# Tiller Reborn: Windows app

## Build (once)
1. Install the .NET 8 SDK: `winget install Microsoft.DotNet.SDK.8`
2. Double-click `build.bat`
   (or `dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish`)
3. The app is `publish\Tiller.exe`

## Usage
- **Turn** the Tiller: the project dial opens in the middle of the screen.
- **Tap** with the dial open: starts the selected project (or stops it if it is already running).
- **Tap** without the dial: stops the running timer and shows the elapsed time,
  or restarts the last project if nothing is running.
- The LED is on while a timer is running.
- Minimising or closing the window sends it to the notification area;
  to quit: right-click the icon > Quit.
- Language: English or Français, from the drop-down in the main window.

## Data
`%APPDATA%\TillerNova\data.json` (plain JSON, back it up if needed).

## Tuning (`TillerDevice.cs`, class `GestureDetector`)
- `StepUnits = 64`: rotation per virtual detent (≈ 640 units per turn)
- `TapMaxMs = 350`: longest contact still counted as a tap
- `TapRotTolerance = 16`: rotation tolerated during a tap

## Start with Windows
Win+R → `shell:startup` → put a shortcut to `Tiller.exe` there.
