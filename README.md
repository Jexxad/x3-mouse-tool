# X3 Mouse Tool

A small, fast replacement for the Attack Shark X3 configuration app. Native Windows 11 look (WinUI 3 / Fluent: Mica, Settings-style cards, follows light/dark theme), .NET 10, no driver DLLs.

Edits stay local until you press **Apply**. Apply sends only the sections that changed since the mouse last accepted them.

## Settings

- **Buttons 1–5**: every action from the official menu (clicks, DPI, scroll, media, browser, Office shortcuts), plus custom key shortcuts and macros (record keys, add mouse clicks, delays, repeat modes)
- **DPI**: 6 stages, 50–26000 in steps of 50, and the active stage
- **Performance**: polling rate (125/250/500/1000 Hz), lift-off distance (1/2 mm), key response time (2–25 ms), ripple control, angle snap, motion sync
- **Power**: sleep time (0.5–30 min) and deep sleep (1–60 min)
- **Status**: connection type, battery level, sleep state; DPI button presses on the mouse update the UI
- **Profiles**: saved setups on this PC (new, rename, delete, import/export as JSON). Picking one loads it; Apply sends it. The mouse itself holds one config, same as with the official app.
- **Macro manager**: a named macro library. Assign a macro to any button; editing a macro updates every button that uses it, in every profile.
- **System tray** (optional): closing keeps it in the tray; hover for battery, DPI and profile, right-click to switch DPI stage or profile (takes effect immediately)
- **Factory reset**

## Download

Grab `X3Tool-win-x64.zip` from Releases (pushing a `v*` tag builds one), unzip anywhere and run `X3Tool.exe`. It needs the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (the plain one; the Desktop Runtime also covers it); the Windows App SDK is bundled, so nothing else to install.

Close the official app while using this one, so the two don't write to the mouse at the same time.

## How it talks to the mouse

Reverse-engineered from the official `X3.exe` and `hiddriver.dll`:

| | Wired | 2.4 GHz dongle |
|---|---|---|
| USB ID | `1D57:FA61` | `1D57:FA60` |
| Writes | HID feature reports on the usage page `0x0B` collection | same, retried until the mouse acks |
| Events | input report `0x03` on the usage page `0x0A` collection | same |

Feature reports start with `[id][length][0x01]` and end with a big-endian 16-bit sum of bytes 3…n:

| Id | Length | Content |
|---|---|---|
| `0x04` | 56 | lift-off, ripple, stage mask, angle snap, motion sync, 8×DPI (DPI/50−1, low bytes then high bytes), active stage, stage colors |
| `0x05` | 15 | lighting (unused on X3), deep sleep, sleep time, key response time |
| `0x06` | 9 | polling interval in ms and its complement |
| `0x08` | 59 | 18 button slots × 3 bytes |
| `0x09` | 131 | macro for one slot, sent as three 64-byte chunks |
| `0x0C` | 10 | factory reset |

Input events (`code`, `value`): `0x1000` DPI stage, `0x4010` status (low byte 0 = asleep, high byte = battery/10), `0x5010` write ack.

Bluetooth mode is not supported (the official app uses GATT characteristics `0xFEE3`/`0xFEE4` for that).

## Build

```
dotnet publish -c Release -o out
out\X3Tool.exe --selftest   # packet checks
out\X3Tool.exe --listen     # print mouse events for 10 s (read-only)
out\X3Tool.exe --list       # list the mouse's HID interfaces
```

Settings are saved to `%APPDATA%\X3Tool\settings.json`.
