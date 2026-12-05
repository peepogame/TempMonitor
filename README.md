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


## Security & Transparency

- **Zero network / telemetry:** No `HttpClient`, `WebClient`, `Socket`, or background network requests exist anywhere in the codebase. The only URL in the source is `https://pawnio.eu/`, opened in your browser only if you click the PawnIO menu item.
- **Single dependency:** Only [`LibreHardwareMonitorLib`](https://www.nuget.org/packages/LibreHardwareMonitorLib) (`0.9.6`) in `TempMonitor/TempMonitor.csproj`.
- **No game injection:** The overlay is a standard click-through topmost Win32 window (`WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_TOPMOST`). Nothing is injected into games.
- **Why admin is requested:** `app.manifest` requests elevation only because the PawnIO kernel driver used by `LibreHardwareMonitorLib` requires admin rights to read CPU sensors. To build an unelevated binary (GPU readings only):
  ```
  dotnet publish TempMonitor -c Release -p:NoAdminManifest=true -o publish
  ```
- **OS interactions:**
  - `TempMonitor/Native.cs`: Standard Win32 UI, GDI, DPI, and hotkey P/Invokes (`user32.dll`, `gdi32.dll`, `shell32.dll`, `shcore.dll`, `kernel32.dll`).
  - `TempMonitor/Startup.cs`: Uses `schtasks.exe` only when you toggle **Start with Windows**.
  - `TempMonitor/TrayApp.cs`: Reads `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize` to match Windows light/dark theme, and opens `%AppData%\TempMonitor\settings.json` in `notepad.exe` on request.
