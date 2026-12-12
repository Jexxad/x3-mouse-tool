# X3 Mouse Tool

A fast, lightweight replacement for the Attack Shark X3 mouse software. Native Windows 11 app (WinUI 3, Mica, light/dark theme), no driver DLLs, no background services.

Changes stay on your PC until you press **Apply**, and only the parts you changed are sent to the mouse.

## Features

- **Buttons 1–5**: every action from the official app (clicks, DPI, scroll, media, browser, Office shortcuts), custom key shortcuts, and macros
- **Macros**: record keys and mouse clicks (left, right, middle, back, forward) in any app, with real timing. Edit delays, add clicks by hand, and pick a repeat mode. Macros live in a named library: edit one and every button using it updates
- **DPI**: 6 stages, 50–26000 in steps of 50, plus the active stage
- **Performance**: polling rate (125–1000 Hz), lift-off distance, key response time, ripple control, angle snap, motion sync
- **Power**: sleep and deep sleep timers
- **Profiles**: save setups on this PC, rename, import and export as JSON. The mouse itself stores one setup, like with the official app
- **System tray** (optional): hover for battery, DPI and profile; right-click to switch DPI stage or profile instantly
- **Live status**: connection type, battery, sleep state, and DPI changes made on the mouse
- **Factory reset**

## Install

1. Download `X3Tool-win-x64.zip` from [Releases](../../releases).
2. Unzip anywhere and run `X3Tool.exe`.

It needs the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). Everything else is bundled.

Close the official app first so the two don't write to the mouse at the same time. Bluetooth mode isn't supported, so use the cable or the 2.4 GHz dongle.

Settings are saved to `%APPDATA%\X3Tool\settings.json`.

## Build

Needs only the .NET 10 SDK.

```
dotnet publish -c Release -o out
out\X3Tool.exe --selftest   # packet checks
out\X3Tool.exe --listen     # print mouse events for 10 s (read-only)
out\X3Tool.exe --list       # list the mouse's HID interfaces
```

Pushing a `v*` tag builds a release on GitHub Actions.

## Protocol

Reverse-engineered from the official `X3.exe` and `hiddriver.dll`.

| | Wired | 2.4 GHz dongle |
|---|---|---|
| USB ID | `1D57:FA61` | `1D57:FA60` |
| Writes | HID feature reports, usage page `0x0B` | same, retried until the mouse acks |
| Events | input report `0x03`, usage page `0x0A` | same |

Feature reports are `[id][length][0x01] … [16-bit big-endian sum of bytes 3…n]`:

| Id | Length | Content |
|---|---|---|
| `0x04` | 56 | lift-off, ripple, stage mask, angle snap, motion sync, 8×DPI (DPI/50−1), active stage, stage colors |
| `0x05` | 15 | lighting (unused on X3), deep sleep, sleep time, key response time |
| `0x06` | 9 | polling interval in ms and its complement |
| `0x08` | 59 | 18 button slots × 3 bytes |
| `0x09` | 131 | macro for one slot, sent as three 64-byte chunks |
| `0x0C` | 10 | factory reset |

Macro events are 2 bytes: `delay/10` OR'd with `0x81` for press or `0x01` for release, then a HID key code, or `0xF1`–`0xF5` for left, right, middle, back and forward mouse buttons.

Input events (`code`, `value`): `0x1000` DPI stage, `0x4010` status (low byte 0 = asleep, high byte = battery/10), `0x5010` write ack.

## License

[MIT](LICENSE). Not affiliated with or endorsed by Attack Shark. "Attack Shark" is a trademark of its owner and is used here only to name the mouse this tool works with. Use at your own risk: writing settings to the mouse is done without any warranty.
