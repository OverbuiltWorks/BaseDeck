# Changes

## 1.1.2

**Better**

- Safer uninstall prompt: replaces the old Yes/No/Cancel message with a dark dialog where deleting presets and settings is an opt-in checkbox and Cancel/Esc is the safe default.
- Faster, non-blocking sleep teardown with Modern Standby (S0ix) notifications and automatic wake recovery for read-only headset models.
- Full horizontal and vertical scrolling on the Headset and Games pages so small and highly scaled screens (1080p at 225-250% or 768p at 175%) never clip controls.
- High Contrast theme brushes and explicit disabled states, Windows 10 dark title bar and flyout borders, Per-Monitor V2 DPI setup window, and persisted window bounds.
- Tray flyout and OSD polish: interactive microphone mute button, double-click debounce, foreground-monitor OSD placement with priority alert protection, hotplug refresh, and US English copy throughout.
- Digitally signed and RFC-3161 timestamped with Microsoft Azure Artifact Signing (`BaseDeck.exe`, `BaseDeck.dll`, and `BaseDeck-1.1.2-setup.exe`).

## 1.1.1

**Signed release & hardening**

- Releases from 1.1.1 on are digitally signed and RFC-3161 timestamped with Microsoft Azure Artifact Signing (`BaseDeck.exe`, `BaseDeck.dll`, and `BaseDeck-1.1.1-setup.exe`).
- Safer post-exit uninstall cleanup: passes the install folder via process environment to non-interactive PowerShell instead of shell-interpolated command strings.
- Overlapped HID feature I/O (`DeviceIoControl` with `CancelIoEx`) and disconnect-aware cleanup so unresponsive base-station reads never stall retries or shutdown.
- Atomic rollback-safe staging of user data during uninstall so presets and settings are preserved if program-file removal fails.

## 1.1.0

**New**

- Game and chat mix: turn the game down against the call, or the other way round, with Windows' own volume for each program. Works from the window, the tray and, if you want, the headset's dial.
- A sound for each game. It plays while the game is in front, and your own comes back afterwards.
- Microphone: noise removal, voice shaping and even loudness for Discord and others. Needs a free virtual cable.
- 3D sound: Windows Sonic for the headset with one click, and a sample to hear the difference.
- Base station: turn its screen off while you are away, and change its brightness, home screen, Bluetooth, wireless mode and line out.
- Blind test: find out which of two EQs you really prefer, with the same music at the same loudness.
- Other Arctis Nova headsets are recognised and shown. Nothing is changed on them until an owner has tested it.
- A first start that shows what matters on one page.
- One setup file. Double-click it and BaseDeck is installed, for your Windows account and without administrator rights. You choose the shortcuts, the folder, and whether it starts with Windows. Or a portable zip.
- Ten presets of its own, worked out from published measurements of this headset.
- Rename your presets; games and favourites follow. Share a preset as one line of text, and import from share links, Equalizer APO, AutoEq or plain numbers.
- Undo, redo, and a button to hear the sound without the equalizer.
- The headset's settings are backed up before the first change. One button puts them back.
- A message when the headset's battery is low, and more in the tray menu: presets, noise control, battery.
- Mute buttons for the sound and the microphone, and the pop-up shows when either is muted.
- A demo with a simulated headset: `BaseDeck.exe --demo`.
- Licence and third-party notices under Settings > About.

**Better**

- The settings are on pages of their own, and the window works on small and scaled screens.
- Everything can be used with the keyboard and a screen reader, and Windows' contrast themes are followed.
- Without a headset, and at the first start, the app says what to do.
- The volume never jumps when the app starts or when the headset is connected.
- Only known commands are sent, within their ranges. If the base station answers in an unexpected way, BaseDeck only reads and changes nothing.
- BaseDeck says so when SteelSeries GG is running, because both set the same headset.
