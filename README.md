# BaseDeck

A lightweight Windows app for the **SteelSeries Arctis Nova Pro Wireless** if you'd rather skip SteelSeries GG. It covers hardware EQ, game/chat mix, per-game audio profiles, microphone cleanup, noise control, battery status, and Windows volume.

It runs locally without an account, ads, telemetry, or a custom audio driver. Independent open-source project, not affiliated with or endorsed by SteelSeries.

![BaseDeck](docs/pictures/main.png)

Made by [Overbuilt Works](https://overbuiltworks.com). Questions: support@overbuiltworks.com

- **Hardware EQ.** Curves are saved in the base station's 10-band EQ, so they apply across every app, game, and connected console. Includes undo/redo and a quick toggle to compare against flat sound.
- **Presets.** Ten built-in presets [calculated from published measurements](docs/presets.md) of this headset. Save custom curves, share them as a single line of text, and import Sonar share links, AutoEq, or Equalizer APO configs.
- **Blind test.** Compare two EQs using the same loudness-matched track without knowing which one is active.
- **Game and chat mix.** Turn down game audio against voice chat (or the other way around) using Windows per-app volume, without virtual audio devices.
- **Per-game profiles.** Switch EQ, noise control, and sidetone automatically while a game is in focus, then restore your normal settings when it closes.
- **Microphone.** Noise removal, voice EQ, and loudness leveling for Discord and other voice apps.
- **3D sound.** Toggle Windows Sonic for the headset in one click.
- **Base station.** Blank the OLED screen when you're away to prevent burn-in, and adjust screen brightness, Bluetooth, wireless mode, and line out.
- **Battery in the tray.** The tray icon shows the headset's battery percentage as a number, with clear low-battery and charging states.
- **Global hotkeys.** Switch EQ presets, mute the mic, toggle ANC/Transparency, or shift the game/chat mix while a game is in front.
- **Working Windows volume.** Keyboard volume keys, Windows sliders, and scrolling over the taskbar speaker icon control the headset's real volume.
- **Battery.** Shows both headset and spare battery levels in the main window and system tray, with alerts at 25% and 12%.
- **Automatic backup.** BaseDeck saves your headset's original settings before making any changes, and lets you restore them in one click.

## What it works with

| Headset | Status |
|---|---|
| Arctis Nova Pro Wireless, PC / PlayStation version (USB `1038:12E0`), firmware 0000.003.082 | Developed and tested on real hardware |
| Arctis Nova Pro Wireless, Xbox version (`12E5`, `225D`) | Expected to work, not tested on real hardware. Connect to the PC USB input; Windows doesn't expose HID controls in Xbox mode |
| Arctis Nova Pro Wireless on other firmware | BaseDeck validates the base station's responses first. If anything looks unfamiliar, it stays read-only |
| Nova Pro wired, Nova Elite, Nova Pro Omni, Nova 7, Nova 5, Nova 3 Wireless | Read-only by default (battery, settings, and EQ as reported by the device). Owners can turn on experimental writes in Settings. [Details](docs/other-headsets.md) |
| Nova 3 wired | Detected only, with the same experimental writes |

Requires 64-bit Windows 11 (Windows 10 version 1903 and later should work, though untested). Connect the base station via USB. BaseDeck follows Windows display scaling, not the separate **Text size** setting.

**Tested on real hardware:** Arctis Nova Pro Wireless (PC version, firmware 0000.003.082) on Windows 11. **Tested via simulation only:** Xbox base station variants, game controllers, virtual-cable mic routing, and all other Arctis Nova models.

What it doesn't do: firmware updates (use SteelSeries GG for those) or PC-side game audio processing like Sonar's 7.1 surround, which would require a [Windows audio driver](docs/virtual-surround-driver.md).

## Install

1. Download `BaseDeck-<version>-setup.exe` (57 MB) and run it. Pick your shortcuts, install folder, and whether to launch at sign-in. It installs for your Windows account without administrator rights.
2. To uninstall, use Windows Settings > Apps. You'll be asked whether to keep or remove your presets and settings.

Prefer portable mode? Grab `BaseDeck-<version>-portable.zip` and extract it anywhere.

**Windows SmartScreen notice.** Releases from 1.1.1 onward are digitally signed and timestamped with Microsoft Azure Artifact Signing, though Windows SmartScreen or your browser may still show a brief warning until a new release builds download reputation. You can verify the SHA-256 hash against `SHA256SUMS.txt` or check Digital Signatures in File Properties, then click **More info** > **Run anyway** if prompted.

Uninstalling BaseDeck leaves your headset's current settings in place. If you want to revert them first, click **Restore original settings…** under Settings > Original settings. For scripted installs, run `BaseDeck-<version>-setup.exe --quiet` (exit code 0 = done, 1 = failed, 2 = canceled).

**No headset handy?** Run `BaseDeck.exe --demo` (or click **Open demo** in Settings) to try the full interface with a simulated headset without touching real hardware.

**When BaseDeck needs to run.** Hardware EQ and headset settings stay stored on the base station even after you close BaseDeck. Windows volume control, game/chat mix, game profiles, mic processing, OLED blanking, low-battery alerts, and global hotkeys require it running in the system tray. Check **Start with Windows, in the tray** in Settings to keep those active.

**Keyboard shortcuts:** Ctrl+F searches presets, Ctrl+Z and Ctrl+Y (or Ctrl+Shift+Z) undo and redo EQ edits, Ctrl+S saves the current curve, Enter re-applies the selected preset, F2 renames custom presets, and Ctrl+1 through Ctrl+5 switch tabs. Right-click any preset for more options.

**Global hotkeys** work while another app or game is in front. Set them under **Settings > Global hotkeys**: next and previous EQ preset (cycles through your favorites if you have at least two, otherwise all presets), mic mute, ANC/Transparency, and the game/chat mix in 10% steps. None are set by default. Use at least two of Ctrl, Alt, and Shift, or a function key with one of them. If another app already uses the keys, BaseDeck says so and keeps your previous hotkey. EQ and noise control hotkeys need the Arctis Nova Pro Wireless; mic mute and mix work with every supported headset.

**Battery on the tray icon.** While the headset is on, the tray icon shows its battery percentage: amber at 30% or less, red at 15% or less, and green with a bolt while charging. The Nova Pro Wireless reports its battery in steps of about 12%. Turn it off with **Show the battery percentage on the tray icon** in Settings. If Windows hides the icon, drag it out of the **^** menu onto the taskbar.

## Game and chat mix

![The Mix page](docs/pictures/mix.png)

BaseDeck adjusts the per-app volume levels Windows already tracks, so you don't have to change audio devices inside your games. Common voice apps like Discord, Teams, and TeamSpeak are detected as Chat automatically; for anything else, tag it as Game, Chat, or Leave alone once.

- Control the mix from the Mix page, the tray pop-up, or (optionally) the headset's own dial.
- Apps are never boosted above their set volume. BaseDeck records your original levels before lowering anything and restores them when you exit, after a crash, or on uninstall.
- Because mixing works per executable, voice chat in a browser tab can't be separated from other tabs in the same browser.
- Apps using exclusive-mode audio aren't affected, and apps that repeatedly override their own Windows volume are left alone.
- If an app closes while lowered, BaseDeck restores its level the next time it launches while BaseDeck is running.

## Game profiles

![The Games page](docs/pictures/games-list.png)

Launch your game, Alt+Tab to BaseDeck, open **Games**, and click **Add the game I'm playing**. Pick an EQ preset, plus noise control and sidetone if you want.

- Alt+Tabbing away for up to 5 minutes keeps the profile active. After 5 minutes away, or as soon as the game closes, your normal settings are restored (even unsaved EQ tweaks).
- If you tweak the sound mid-game, BaseDeck leaves your change alone and offers a one-click option to save it to that game's profile.
- Profile switches aren't written to the base station's flash memory, avoiding unnecessary flash wear.
- BaseDeck never hooks or modifies your games. Once you add a game, it only asks Windows which window is in focus.
- There's no built-in database of games; you add the ones you play.

## Microphone

![The Microphone page](docs/pictures/voice-on.png)

Windows doesn't let a regular desktop app appear as a microphone directly, so routing processed audio to other apps requires a free virtual audio cable once:

1. Install a virtual audio cable. We recommend [VB-CABLE](https://vb-audio.com/Cable/) by VB-Audio (free donationware, separate from BaseDeck). Run its installer as administrator once and restart your PC.
2. On the Microphone page, check **Send my voice to other apps**.
3. In Discord, Teams, Zoom, or other voice apps, select **CABLE Output** as your microphone and turn off that app's built-in noise suppression (in Discord: User Settings > Voice & Video > Input Device).

**Hear yourself** records an 8-second clip and plays it back raw or processed, even without a virtual cable. The clip stays in memory and is cleared as soon as you leave the page.

- All processing runs locally on your PC. The mic is only active while routing is enabled or while recording a test clip (Windows shows its taskbar mic icon). Keeping routing enabled may prevent automatic sleep.
- Routing adds about 0.1 to 0.2 seconds of latency. If you exit BaseDeck, apps listening to the cable won't receive mic audio until you launch BaseDeck again.
- Works best on steady noise like fans and mic hiss; background voices, music, and sharp impacts are harder to suppress. To block keyboard typing, also enable **Silence between words** (mutes the mic when you stop speaking and adds about 0.05 seconds of delay; next to a loud fan, very soft first sounds of a word may be cut off).

## 3D sound

Enabling **Windows Sonic** in Settings helps in games that output surround channels. If a game has its own headphone or 3D audio mode, use that instead. BaseDeck only changes this Windows setting when you click it and asks before replacing Dolby Atmos or DTS. If Windows blocks the change, BaseDeck opens the right page in Windows Settings for you.

**Hear the difference** plays a short demo of footsteps circling around you using BaseDeck's own binaural renderer (preview only).

## Base station screen

![The settings](docs/pictures/settings.png)

The OLED display stays lit day and night and can burn in over time. BaseDeck can blank it after 5, 10, or 30 minutes of inactivity, when Windows is locked, while the PC sleeps, and at shutdown (when BaseDeck starts with Windows). Pressing a key, moving the mouse, using an Xbox controller, turning the dial, or powering on the headset wakes it. This feature is off until you enable it, either on the setup screen or in Settings.

- The base station has no dedicated "screen off" command, so BaseDeck draws an all-black frame (on OLED, black pixels emit no light). Exiting BaseDeck restores the normal display; after a crash or canceled shutdown, it recovers the next time BaseDeck starts.
- The screen stays awake while using an Xbox controller (or any controller Windows sees as one) and while any app from the Games page is running. Videos and non-Xbox controllers don't count as activity, so the screen may blank during playback without affecting audio.
- A controller with severe stick drift can keep the screen awake.
- While SteelSeries GG is running, BaseDeck leaves the OLED screen alone.
- Bluetooth, phone call ducking, and wireless mode can only be changed while the headset is powered on.

## Using BaseDeck alongside SteelSeries GG

Both apps talk to the same base station, so whichever writes last wins. BaseDeck warns you if GG is running; running one at a time avoids conflicts.

While Sonar is active, GG switches the headset dial to ChatMix mode and can leave it stuck that way after closing. BaseDeck asks before changing it back, and you can switch modes anytime under **Dial** at the bottom of the Headset page. Because the base station doesn't report every Sonar flag back, restart GG if it doesn't pick up a change.

**Switching from GG to BaseDeck alone:**

1. Right-click GG's tray icon and choose Quit, then disable it in Windows Settings > Apps > Startup (or uninstall it).
2. In Windows sound settings, select the headset directly as your output and input device.
3. In Discord and other voice apps, select the headset directly instead of a SteelSeries Sonar device. Sonar microphones output silence when GG isn't running.

## Windows volume

Over USB, the base station reports a fixed 0 dB to 0 dB volume range (observed on `12E0`, firmware 0000.003.082). Because of that, Windows locks the headset slider at 100% and moving it does nothing. Sonar works around this with virtual audio devices.

While the headset is your default output and BaseDeck is running, standard Windows controls adjust the base station's hardware volume instead:

- **Keyboard volume keys** and **scrolling over the taskbar speaker icon**.
- **Dragging volume sliders** in the taskbar, Windows Settings, Volume Mixer, or third-party mixers. The Windows slider snaps back to 100%, and a small pop-up shows the actual level. (Using arrow keys on a Windows slider can only turn the volume down.)
- **Mute** uses native Windows mute, which already works on this headset. Turning volume up automatically unmutes.

Limitations: programmatic volume changes made directly by other apps aren't intercepted. While an elevated (administrator) window has focus, Windows prevents BaseDeck from seeing media volume keys. Whenever another audio device is selected as default, BaseDeck steps aside.

If future firmware exposes a real USB volume range to Windows, BaseDeck detects it and hands volume control back to Windows.

Third-party volume apps can read and control headset volume over a [local named pipe](docs/volume-pipe.md).

## Privacy

BaseDeck collects no data. The only time it connects to the internet is when you explicitly import a SteelSeries Sonar share link. All local files live in `%LOCALAPPDATA%\BaseDeck`. [Details](docs/privacy.md)

## For developers

| Path | What it does |
|---|---|
| `src/BaseDeck/Device/StationProtocol.cs` | Whitelisted base station commands and valid value ranges |
| `src/BaseDeck/Device/NovaProDevice.cs` | USB HID transport: command pacing, reply matching, reading and writing |
| `src/BaseDeck/Device/Models/` | Other Arctis Nova headsets: reading, and experimental writes with backup and read-back |
| `src/BaseDeck/Device/Simulated*.cs` | Simulated hardware for demo mode and automated tests |
| `src/BaseDeck/Eq/HardwareEq.cs` | 10-band EQ model and curve fitting for imported presets (filter Q is assumed, so match numbers are estimates) |
| `src/BaseDeck/Presets/BuiltInPresets.cs` | Built-in presets |
| `src/BaseDeck/Audio/` | Windows volume bridge and per-app game/chat mixer |
| `src/BaseDeck/Input/` | Global hotkeys |
| `src/BaseDeck/Games/` | Active window tracking and per-game profile switching |
| `src/BaseDeck/Sound/` | Mic cleanup, noise removal, binaural 3D preview, and blind test audio |
| `src/BaseDeck/Install/`, `src/Setup/` | Installer and uninstaller |

- **Build:** `dotnet build src/BaseDeck`. **Release:** [docs/releasing.md](docs/releasing.md).
- **Demo:** `BaseDeck.exe --demo` uses isolated settings and its own pipe. Pass `--demo=nova7` or [other model names](docs/other-headsets.md) to preview read-only headsets.
- **Tests:** `dotnet build tests/BaseDeck.Tests -c Release`, then `sh tests/run.sh`. All tests run against simulated devices.
- **Diagnostics:** `BaseDeck.exe --probe out.txt` dumps USB HID interfaces, base station replies, and Windows volume ranges. Read-only queries only.

See [CHANGELOG.md](CHANGELOG.md), [CONTRIBUTING.md](CONTRIBUTING.md), and [SECURITY.md](SECURITY.md).

## Acknowledgments

Protocol details were documented by community reverse-engineering projects (BaseDeck uses documented protocol facts, not their code): [HeadsetControl](https://github.com/Sapd/HeadsetControl), [Linux-Arctis-Manager](https://github.com/elegos/Linux-Arctis-Manager), [nova-chatmix-linux](https://github.com/Dymstro/nova-chatmix-linux), and [Arctis Sound Manager](https://github.com/loteran/Arctis-Sound-Manager). [VolumeRelay](https://github.com/SarKurd/VolumeRelay) and [GGWP](https://github.com/hughes/GGWP) documented the Windows volume quirk. Firmware update commands are never sent. Noise removal is based on [RNNoise](https://github.com/xiph/rnnoise) by Jean-Marc Valin, Mozilla, and the Xiph.Org Foundation.

## License

[MIT](LICENSE). Third-party notices: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

SteelSeries, Arctis, and Sonar are trademarks of SteelSeries ApS.
