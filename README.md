# TempMonitor

Lightweight CPU/GPU temperature monitor for Windows 10/11.

- Two tray icons show the CPU and GPU temperature as numbers (blue bar = CPU, green bar = GPU).
  Text turns orange/red when warm/hot. Hover for load, power, hottest core and GPU hot spot.
- An in-game overlay (top-left by default) appears automatically while a fullscreen or borderless
  game is focused. It is a click-through topmost window: nothing is injected into the game, so it is
  safe with anti-cheat. It does not show over true exclusive-fullscreen games; use borderless.
- `Ctrl+Shift+O` hides/shows the overlay.

## Setup

1. Install the PawnIO driver (needed for CPU temperature; GPU works without it):
   `winget install namazso.PawnIO` or https://pawnio.eu/
2. Run `publish\TempMonitor.exe` (asks for admin, required to read CPU sensors).
3. Right-click a tray icon > **Start with Windows** to launch at logon without a UAC prompt.

On Windows 11, new tray icons go into the overflow (^) menu. Drag them onto the taskbar, or enable
them in Settings > Personalization > Taskbar > Other system tray icons.

Requires the .NET 10 Desktop Runtime (included with the .NET 10 SDK).

## Settings

Most options are in the tray menu. Everything else (thresholds, offsets, excluded processes for
Auto mode such as browsers and video players) is in `%AppData%\TempMonitor\settings.json`.

## Build

```
dotnet publish TempMonitor -c Release -o publish
```
