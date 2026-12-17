# Gearfuel

[![CI](https://github.com/mpfluger/gearfuel/actions/workflows/ci.yml/badge.svg)](https://github.com/mpfluger/gearfuel/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/mpfluger/gearfuel)](https://github.com/mpfluger/gearfuel/releases/latest)

Battery levels of your wireless mice, keyboards, controllers and headsets in one Windows tray icon, with how long each will last.

![Clicking Gearfuel's tray icon shows each device's battery and time left, the rings change color, and a notification says to charge a controller that's running low](docs/demo.webp)

## Install

Download **Gearfuel-win-Setup.exe** from the [latest release](https://github.com/mpfluger/gearfuel/releases/latest) and run it. It installs for your user only (no admin rights needed), sets Gearfuel to start with Windows, and installs the .NET runtime if it's missing. A notification then says where Gearfuel is. Gearfuel then keeps itself up to date.

The installer isn't code-signed yet, so Windows SmartScreen may warn about it: choose *More info → Run anyway*.

Windows hides new tray icons in the overflow menu; drag Gearfuel's onto the taskbar to keep it in sight. To uninstall, use *Settings → Apps*.

## Supported devices

| Devices | Connection |
| --- | --- |
| Bluetooth devices that Windows itself shows a battery level for in *Settings → Bluetooth & devices* (mostly Bluetooth LE mice, keyboards and headsets) | Bluetooth |
| Razer wireless mice and keyboards | Razer USB receiver, or cable |
| Logitech devices with HID++ 2.0 battery reporting (most current mice and keyboards) | LIGHTSPEED, Bolt or Unifying receiver, or cable |
| Sony DualShock 4, DualSense, DualSense Edge | USB or Bluetooth |
| Xbox controllers (level in four steps) | Xbox Wireless Adapter, or Bluetooth |
| HyperX Cloud II Wireless, SteelSeries Arctis Nova 7 and Arctis 7 / Pro, Corsair Void headsets | USB dongle |

Tested with a Razer DeathAdder V3 HyperSpeed and a Logitech PRO X TKL on their receivers, and a DualShock 4 over Bluetooth. The rest follow documented protocols but haven't been tried yet. If your device doesn't show up or reads wrong, [open an issue](https://github.com/mpfluger/gearfuel/issues/new?template=device-support.yml) with the report from *Copy diagnostics* in the icon's menu.

## Usage

- The icon has up to two rings: outside, the lowest battery; inside, the next one. Devices nearly empty (red) come first, then those running low (orange), charging ones last, in the icon, the card and its tooltip alike. A full ring is a full battery; with no devices found, both rings are empty.
- **Red**: nearly empty, at 10% or less, or with less than half an hour of use left. **Orange**: running low, at 20% or less, or with less than 2 hours of use left. **Green**: charging. **Gray**: no answer for 15 minutes, usually because it's asleep; it keeps its last level and time left, and the card says *Asleep*. After a restart, devices asleep behind a receiver that's plugged in are listed from their last level until they wake, if used in the last 30 days. A device goes away when its connection does, like a controller switched off or a receiver unplugged. Bluetooth devices and Xbox controllers, whose connection Gearfuel can't see, go away after an hour without an answer.
- Click the icon for every device, with the ring from the icon, its battery, and its hours of use left: how long it lasts while you use it, whether that's all day or once a week (*40h of use*). Gearfuel learns this from about an hour of use; a device that has barely drained yet shows how long it lasts at least (*100h+*). While charging, it shows the time until full, at first how long it takes at least (*20m+*), until the level has risen a couple of steps.
- Next to it, how long until it's empty at your pace (*9 days*), once a device has been used on a whole day. Red, orange and reminders go by the hours of use alone.
- Click a device on the card for its battery over time, and click it again, chart included, to close it: since the charge before the last, so a whole charge shows, at least a week and at most a month back. Its line is the ring's color, green while charging; it holds level while the device sleeps, and is dashed where Gearfuel couldn't see it and the level changed meanwhile, like a controller charged on a console, and since a device was last seen. Point at the line for the time and level of a reading near the pointer. A device gets its chart once Gearfuel has known it for a day, and shows all of its history until it has a week of it.
- When a device turns orange, a Windows notification says so; when it turns red, a reminder stays on screen until you snooze or dismiss it, as Calendar's do. In a full-screen game, whose mouse can't reach its buttons, it's a notification that goes away by itself, with the reminder's sound. Each comes once per charge, even as Gearfuel starts again with Windows or after an update, and Gearfuel also says when a charging device is fully charged. Windows' Do Not Disturb (Focus assist on Windows 10) holds notifications back but lets reminders through, unless that's turned off in its settings.
- Readings refresh every minute, right away when a device is plugged in, removed or connects, after waking or unlocking, when you open the card, and a second after you come back to your mouse or keyboard after a minute or more without input, when one asleep behind its receiver wakes. The minute's refresh waits for a second without mouse or keyboard input, e.g. between rounds: asking a receiver for its battery can delay a mouse report by a millisecond while you aim (about 1 report in 80 during the request, measured on a Razer receiver at 1000 Hz).
- Right-click the icon for *Ring color*, *Charge reminders*, *Start with Windows*, *Copy diagnostics* (what Gearfuel sees and the end of its log, for an issue; the log, of when it started and exited and any problems, is in `%LOCALAPPDATA%\Gearfuel\gearfuel.log`) and *Exit*. Rings are white or black like other tray icons, or your Windows accent color, blue, purple or pink. An accent that could be mistaken for red, orange, yellow, green or gray falls back to white or black.
- Hover over the icon for each device's battery and time left, in the card's order, without opening the card.
- Click the icon again, click elsewhere or press Esc to close the card; right-click the icon for the menu. With the keyboard, press Win+B, move to the icon with the arrow keys, and press Enter for the card or the menu key for the menu, where typing an item's first letter picks it. Starting Gearfuel again, e.g. from the Start menu, opens the card too. Tab and the arrow keys move between devices on the card, and Enter opens or closes one's chart. Screen readers read every device on the card as it opens, each device as you move to it, and what its chart shows, and in high contrast the card and menu take the theme's colors.

Everything runs locally. The only network access is a daily check for updates on GitHub, first five minutes after Gearfuel starts, so it adds nothing to Windows starting up.

## Build from source

Requires Windows 10 or later and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet test
dotnet run --project src/Gearfuel
```

CI also checks formatting, so run `dotnet format` before pushing. Pushing a `v*` tag builds the installer and publishes a release, with a signed attestation of where it was built (see [SECURITY.md](SECURITY.md)).

## How it works

Windows only knows the battery level of some Bluetooth devices. For everything else, Gearfuel talks to each device family in its own protocol over raw HID. Each family is an `IBatterySource` in [`src/Gearfuel/Devices`](src/Gearfuel/Devices):

- **Bluetooth**: the battery level Windows stores on the device's Bluetooth device node.
- **Razer**: request/response feature reports, as documented by [OpenRazer](https://github.com/openrazer/openrazer).
- **Logitech**: HID++ 2.0 requests, directly or through the receiver, as documented by [Solaar](https://github.com/pwr-Solaar/Solaar). Devices that report a voltage instead of a percentage go through the Linux driver's voltage curve.
- **PlayStation**: the battery byte in the controller's regular input reports, as laid out in the Linux `hid-playstation` driver. A DualShock 4 counts its level in elevenths on the cable and eighths on battery, which Gearfuel reads as DS4Windows does, so a full controller shows 100% once unplugged too. A controller is known by its Bluetooth address, which it also gives over USB, so it stays one device, with one history, as it's plugged in to charge.
- **Xbox**: Windows' XInput battery information.
- **Headsets**: vendor-specific requests, as documented by [HeadsetControl](https://github.com/Sapd/HeadsetControl).

The tests check each protocol against byte sequences captured from real devices, or against a simulated Logitech receiver.

Time left comes from how fast each device's level drops while it answers. Idle mice and keyboards fall asleep and controllers are switched off, so neither the time asleep nor what's lost meanwhile counts. Recent use counts most, and charging doesn't reset what's learned. Days until empty divide the hours of use left by the device's hours of use a day, over the last two weeks' days the PC was on: a day the device wasn't used counts as a day without use. What Gearfuel learns stays on your PC, in `%LOCALAPPDATA%\Gearfuel\forecast.json`; a device not seen for 90 days is forgotten.

Each device's chart comes from its history in `%LOCALAPPDATA%\Gearfuel\history`, a small text file per device: a reading each time its level moves, rather than every minute, with a wobble back ignored, and a line for each charge, for how its battery holds up over time. Readings are kept for 90 days and charges for 2 years, about 100 KB per device. It says when each device was in use, so it stays on your PC, out of *Copy diagnostics*, and goes when Gearfuel is uninstalled.

## Known limitations

- Razer Synapse and Logitech G HUB talk to the same devices. Gearfuel tells its replies apart from theirs, but under heavy traffic a reading can be skipped until the next refresh.
- Some devices report only a few levels (Xbox controllers, some Logitech and SteelSeries devices) or a voltage (some Logitech G mice). Their percentage is approximate and shows with a ~.
- Over Bluetooth, a PlayStation controller reports its battery only once Steam, DS4Windows or a game has switched it to its full mode. Gearfuel doesn't switch it itself, as games that use DirectInput then lose the controller until it's turned off and on. Until then, the card lists the controller and says so. Over USB, the battery always shows.
- Controllers that another app opens exclusively can't be read; the card lists them and says so. Ones that another app hides (e.g. DS4Windows with *Hide DS4 Controller* on) don't show at all.
- Windows doesn't tell whether a Bluetooth device is charging, so those never show as charging.

## License

[MIT](LICENSE)
