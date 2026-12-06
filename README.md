# Tiller Reborn

A new companion app and a documented USB protocol for the **Tiller** time tracker.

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
> UI and the bilingual interface, and tested every build on the real Tiller.
> Claude decoded the captures, wrote the reverse-engineering tools and the app code,
> and iterated on them from her feedback.

## The app (`TillerApp/`)

Windows 10/11 desktop app, C# / .NET 8, WPF with [WPF-UI](https://github.com/lepoco/wpfui)
(Fluent / Windows 11 look, follows the system light/dark theme) and [HidSharp](https://www.nuget.org/packages/HidSharp).

- Create, rename and delete projects; see every time entry and the total per project.
- **Turn the Tiller**: an on-screen dial opens to pick a project (about 10 projects per full turn).
- **Tap**: starts the timer on the selected project and lights the LED.
  Tap again to stop: the elapsed time is shown on screen.
- Lives in the notification area; reconnects automatically when the Tiller is unplugged;
  a running timer survives an app restart.
- Data is stored locally in `%APPDATA%\TillerNova\data.json`.

The UI is available in English (default) and French: pick the language in the main window.

### Build
1. Install the .NET 8 SDK: `winget install Microsoft.DotNet.SDK.8`
2. Run `TillerApp\build.bat` (or `dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish`)
3. Start `TillerApp\publish\Tiller.exe`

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

## Reverse-engineering tools (`tools/`)

Python 3, `pip install hidapi` (the comments and prompts are in French).

- `tiller_sniff.py`: live report viewer, keyboard markers, CSV log
- `tiller_led_probe.py`: guided LED command tests
- `tiller_led_fuzz.py`: fast command sweep with a "press space when the LED changes" workflow
- `tiller_led_explore.py`: interactive console (send raw bytes, sweep one byte)
- `tiller_log.csv`: reference capture (one full turn left, one full turn right)
- `tiller_led_found.csv`: the LED command discovery

## Credits

- [DJRHails/rudder](https://github.com/DJRHails/rudder), for the first notes on the VID/PID and descriptors.
- Nova Chervet: project lead, hardware testing, product and UX decisions.
- Claude by Anthropic: AI pair-programmer (capture analysis, tools and app code).
- Tiller hardware by Joan, Melbourne. This project is not affiliated with them.

## License

[MIT](LICENSE)
