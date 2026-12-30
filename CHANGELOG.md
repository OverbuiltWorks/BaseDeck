# Changes

## 1.1.4

**New**

- Battery percentage on the tray icon: the headset's level as a number, amber at 30% and red at 15% or less, and green with a bolt while charging. It's on by default, switches back to the BaseDeck icon when the headset is off, and can be turned off in Settings.
- Global hotkeys for the next and previous EQ preset, mic mute, ANC/Transparency, and the game/chat mix. None are set until you choose them in Settings, and BaseDeck tells you when another app already uses the keys.
- Experimental writes for the other Arctis Nova models: owners can turn on write commands for their own headset in Settings. BaseDeck backs up the current settings first where the model can report them, only sends documented values, checks each change, and goes back to read-only at the first unexpected answer. These commands haven't been confirmed on real hardware.
- The setup screen offers to turn off the base station's OLED screen when you're away, to prevent burn-in.

**Better**

- **Silence between words** now adds 0.05 seconds of delay instead of 0.2, and opens and closes more smoothly. Next to a loud fan, very soft first sounds of a word may be cut off.
- The tray icon stays sharp when the display scale changes while BaseDeck is running.
- "Unchanged" is no longer cut off under **Game audio during phone calls**.

## 1.1.3

**Fixed & Hardened**

- Recovers cleanly from aborted USB HID reads, stale device handles, and cut-off flash saves.
- Preserves installer uninstall metadata before creating shortcuts and adds Overbuilt Works `URLInfoAbout` and `HelpLink` entries.
- Hardens named-pipe command backpressure, COM/GDI/handle lifecycles, UTF-8 Sonar fallback, and installer defaults.
- Digitally signed and RFC-3161 timestamped with Microsoft Azure Artifact Signing (`BaseDeck.exe`, `BaseDeck.dll`, and `BaseDeck-1.1.3-setup.exe`).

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

- Game and chat mix: lower game audio against voice chat (or the other way around) using Windows per-app volume, from the main window, tray pop-up, or headset dial.
- Per-game audio profiles that switch automatically while a game is in focus and restore your normal settings when it closes.
- Microphone cleanup: noise removal, voice EQ, and loudness leveling for Discord and other voice apps (requires a free virtual audio cable).
- 3D sound: one-click Windows Sonic toggle for the headset, plus a binaural preview sample.
- Base station controls: OLED screen blanking when away, brightness, home screen layout, Bluetooth, wireless mode, and line out.
- Blind test: compare two EQs using the same loudness-matched track in a hidden order.
- Read-only support for other Arctis Nova headsets (write commands stay disabled until an owner tests real hardware).
- Single-page first-launch setup screen covering device connection, preset preview, volume keys, and startup.
- Self-contained per-user installer (`BaseDeck-setup.exe`, no admin rights needed) with customizable shortcuts and folder, plus a portable zip.
- Ten built-in EQ presets calculated from published measurements of the Arctis Nova Pro Wireless.
- Custom preset renaming (automatically updating linked games and favorites), one-line text sharing, and import from Sonar links, Equalizer APO, AutoEq, or plain 10-band numbers.
- EQ undo/redo and a toggle to compare your curve against flat sound.
- Automatic backup of original headset settings before the first change, with one-click restore.
- Low-battery notifications and an expanded tray menu with favorite presets, noise control, and battery status.
- Mute buttons for audio output and microphone, reflected in the volume pop-up.
- Demo mode with a simulated headset (`BaseDeck.exe --demo`).
- License and third-party notices under Settings > About.

**Improved**

- Dedicated settings pages and responsive layout support for small and high-DPI screens.
- Full keyboard navigation, screen reader support, and Windows High Contrast theme compatibility.
- Clear setup guidance on first launch and when no headset is connected.
- Volume never jumps on app launch or headset reconnect.
- Strict command and range validation; falls back to read-only mode if base station replies look unfamiliar.
- Warns when SteelSeries GG is running at the same time so both apps don't fight over headset settings.
