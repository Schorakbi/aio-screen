# AIO Screen

A lightweight replacement for **MSI Center / EZ Display** on the round 480×480 LCD of the
**MSI MPG CoreLiquid P13** liquid cooler, for Windows 10/11.

<p>
  <img src="docs/ring-deep-space.png" width="240" alt="Ring layout on the animated Deep space background">
  <img src="docs/custom-layout.png" width="240" alt="Custom layout with boxes in several styles">
  <img src="docs/stacked-style.png" width="240" alt="Stacked style">
</p>

> Not affiliated with or endorsed by MSI. "MSI", "MSI Center" and "CoreLiquid" are trademarks of Micro-Star International.
> Tested on one PC (Ryzen 9000, NVIDIA GPU, P13 360). Use at your own risk.

## Why

The P13's screen is driven by MSI Center, which runs about 8 processes and 2 Windows services, uses a kernel driver
(NTIOLib) with a published privilege-escalation flaw (CVE-2026-6102), and freezes the screen when its service crashes.

The P13 LCD is in fact a normal Windows monitor (ArtInChip USB display, monitor ID `AIC010E`), so this app simply
draws a borderless window on it. Measured on the same PC, same kind of content:

| | MSI Center + EZ Display | AIO Screen |
|---|---|---|
| Processes | 8 (+ 2 services) | 2–3, no service |
| Memory (private) | ~411 MB | ~70 MB |
| CPU | ~4.4 % of one core (animated background) | ~2.2 % of one core (animated background, 30 fps); ~0.9 % with graphics card drawing (15 fps) |
| Kernel driver | NTIOLib (vulnerable) | none, or PawnIO (optional, for CPU temperature) |

## Features

- **Layouts**: Ring (made for the round screen), Focus, Grid, Carousel (one value at a time with animated transitions),
  Media (video, GIF or image), and **Custom**.
- **Custom layout editor**: drag and resize boxes on a live preview, several pages that take turns, snapping,
  undo, copy/paste between pages, presets. Boxes can be values (8 styles: label + number, number only, arc gauge,
  thin ring, liquid fill, bar, card, stacked), free text or an image/GIF.
- **Values**: clock, date, CPU usage and clock, RAM, GPU temperature/usage/clock/VRAM/power/fan (NVIDIA, through NVML),
  network (physical adapters only, VPN tunnels excluded), disk, optionally **CPU temperature** (AMD Ryzen, see below),
  and **UPS** status, load, battery, runtime and wall voltage when [UPS Guard](https://github.com/Schorakbi/ups-guard) is installed.
- **Backgrounds**: plain color, your image/GIF, Glow, and animated Aurora, Starfield, Pulse rings, Waves, Deep space. Deep space can be drawn by the graphics card (Direct2D, option in Look): about 60 % less CPU for about 55 MB more RAM (the graphics driver).
- **Transitions**: Slide, Slide up, Fade, Zoom, Flip, Circle, Spin, Random.
- **Video**: decoded on the graphics card by Windows' Media Foundation (a few % of one CPU core), looping, no sound.
- **Games first**: animations and videos pause while a fullscreen game is in front.
- **Cursor lock**: stops the mouse from sliding onto the AIO screen (no ClipCursor, so a game's own cursor cage is
  untouched; switched off while a fullscreen game is in front). Windows that open on the AIO are moved to the main screen.
- **Works without MSI Center installed**: after a power cut the P13 loops its MSI logo until the PC claims the screen;
  AIO Screen sends that one command at startup, after sleep and on reconnect, and hands the screen back to the logo at
  shutdown, over the cooler's USB control channel.
- **Brightness** of the AIO panel from the app (5-100 %, live while you drag), with optional **night dimming** between two times.
- **On/Off switch**: off, nothing of AIO Screen runs and the AIO is a normal Windows screen (also after restarts).
- Installs per user (no admin), Start menu shortcut, entry in Settings > Apps; starts with Windows through a hidden
  task (nothing in Task Manager's Startup apps), optional tray icon, °C/°F, 12/24 h.

<p><img src="docs/settings-window.png" width="720" alt="Settings window with live preview and layout editor"></p>

## Install

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64).
2. Download `AioScreen.exe` from the [latest release](../../releases/latest).
3. **Quit MSI Center first** (both would draw on the screen). Its services keep running after "Exit":
   stop them or uninstall MSI Center (MSI's "Clean Master" tool removes everything).
4. Run `AioScreen.exe` and answer **Yes** to "Install AIO Screen on this PC?". It goes to
   `%LOCALAPPDATA%\Programs\AioScreen` (no admin rights), starts with Windows and opens its settings.

**Update:** run the newer `AioScreen.exe` and answer Yes to "Update the installed AIO Screen?".
**Uninstall:** Settings > Apps > AIO Screen > Uninstall (removes the startup task and the CPU temperature task too).

Settings stay in `%APPDATA%\AioScreen\settings.json`, the log in `%LOCALAPPDATA%\AioScreen\aioscreen.log`.

## CPU temperature (optional)

Windows gives no CPU temperature to normal programs on AMD Ryzen; every tool reads it through a kernel driver.
AIO Screen uses [PawnIO](https://pawnio.eu) (open source, Microsoft-signed, administrators only, runs only modules
signed by its author) and its official `AMDFamily17` module, bundled here unchanged (`pawnio/`, LGPL-2.1).

1. Install PawnIO (official edition) from [pawnio.eu](https://pawnio.eu).
2. Settings → Behavior → **CPU temperature through PawnIO** → Apply. Windows asks for admin rights once.

This creates a scheduled task (`AioScreen\CPU temperature`) for a small helper (`AioScreen.exe --sensors`, ~14 MB),
started by the screen when it runs. It only reads the Tctl and chiplet temperature registers (Zen 1 to Zen 5) once a second and
shares them read-only with the screen; the screen itself never runs as admin. Unticking the option removes the task.

Some anti-cheats (FACEIT) refuse PawnIO. Riot Vanguard (Valorant) worked in my test.

Pump and fan speeds are not shown: on the P13 they are on motherboard headers, not on the cooler's USB.

## How it works

| Process | Role |
|---|---|
| `AioScreen.exe --background` | the screen: sensors, drawing, cursor lock. No window, no icon. |
| `AioScreen.exe --tray` | the tray icon only (starts the screen if needed) |
| `AioScreen.exe` | the settings window; ends completely when closed |
| `AioScreen.exe --sensors` | the optional CPU temperature helper (admin, scheduled task, started by the screen) |

At sign-in the hidden task `AioScreen Start` runs `--tray` or `--background`.

They talk through named events and a read-only shared memory block. `AioScreen.exe --exit` closes all of them cleanly.

## Build

```
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Needs the .NET 8 SDK. C# / WinForms, no NuGet packages.

Test modes (no window): `--selftest <folder>` renders every layout, style and background to PNG and times the
backgrounds; `--videotest <file> <folder>` plays a video and reports fps and CPU; `--uitest <folder>` draws the
settings window off screen; `--memtest <seconds>` reports memory while drawing.

## Credits

- [PawnIO](https://github.com/namazso/PawnIO) and [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) by namazso.
- Ryzen temperature registers and formulas as used by [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor).

## License

MIT, see [LICENSE](LICENSE). `pawnio/AMDFamily17.bin` keeps its own license (LGPL-2.1, `pawnio/COPYING-modules.txt`).
