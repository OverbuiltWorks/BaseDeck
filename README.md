# BaseDeck

A small Windows app for the **SteelSeries Arctis Nova Pro Wireless**, without SteelSeries GG: EQ, game and chat mix, a sound for each game, microphone clean-up, noise control, battery and volume.

No account, no tracking, no ads, and no driver of its own. Not made or endorsed by SteelSeries.

![BaseDeck](docs/pictures/main.png)

Made by [Overbuilt Works](https://overbuiltworks.com). Questions: support@overbuiltworks.com

- **EQ in the hardware.** Curves are stored in the base station's own 10-band EQ, so they work in every app and game, and on a console connected to the same base station. Undo, redo, and a button to hear the sound without EQ.
- **Presets.** Ten of BaseDeck's own, [worked out from published measurements](docs/presets.md) of this headset. Save your own, share them as one line of text, and import Sonar share links, AutoEq and Equalizer APO.
- **Blind test.** Compare two EQs with the same music at the same loudness, without knowing which is which.
- **Game and chat mix.** Turn the game down against the call, or the other way round, without virtual audio devices.
- **A sound for each game.** It plays while the game is in front, and your own comes back afterwards.
- **Microphone.** Noise removal, voice shaping and even loudness for Discord and others.
- **3D sound.** Turn Windows Sonic on or off for the headset with one click.
- **Base station.** Turn its screen off while you are away, and change its brightness, Bluetooth, wireless mode and line out.
- **Windows' volume works.** Volume keys, sliders and the mouse wheel over the speaker icon change the headset's own volume.
- **Battery.** Headset and spare, in the window and beside the clock, with a message at 25 % and 12 %.
- **A way back.** The headset's settings are backed up before the first change, and one button puts them back.

## What it works with

| Headset | State |
|---|---|
| Arctis Nova Pro Wireless, PC / PlayStation version (USB `1038:12E0`), firmware 0000.003.082 | Developed with this one and tested on it |
| The same, Xbox version (`12E5`, `225D`) | Should work, not tested. Connect it to the PC input; in Xbox mode Windows doesn't show its controls |
| The same with other firmware | BaseDeck checks that the replies look as expected. If they don't, it only reads and changes nothing |
| Nova Pro wired, Nova Elite, Nova Pro Omni, Nova 7, Nova 5, Nova 3 Wireless | Only shown: battery, settings and EQ, as far as the headset tells them. Nothing is changed until an owner has tested it. [More](docs/other-headsets.md) |
| Nova 3 wired | Only recognised |

Windows 11, 64-bit. Windows 10 from version 1903 should work but hasn't been tried. The base station must be connected by USB. BaseDeck follows Windows' display scale, not its separate **Text size** setting.

**Tried on a real headset:** the Arctis Nova Pro Wireless, PC version, firmware 0000.003.082, on Windows 11. **Not tried on real hardware yet:** the Xbox versions of its base station, game controllers, sending the voice through a virtual cable, and every other headset. Those are tested with simulated devices.

What it doesn't do: update the headset's firmware (use SteelSeries GG for that), or process the sound of games on the PC, as Sonar's own 3D sound does. That would need a [driver](docs/virtual-surround-driver.md).

## Install

1. Download `BaseDeck-<version>-setup.exe` (57 MB) and open it. You choose the shortcuts, whether it starts with Windows, and the folder. It installs for your Windows account and needs no administrator rights.
2. That's all. To remove it, use Windows' Settings > Apps. You are asked whether to keep your presets.

Prefer not to install? `BaseDeck-<version>-portable.zip` is the same program as a folder.

**Windows may warn you.** The program isn't signed yet, so Windows doesn't know who made it. Your browser may hold the file back because few people have downloaded it yet. In Edge, open the downloads list and choose **...** > **Keep** > **Show more** > **Keep anyway**. Then Windows may show "Windows protected your PC". First compare the checksum with `SHA256SUMS.txt`, or check that the file was built from this source: `gh attestation verify <file> --repo OverbuiltWorks/BaseDeck`. Then choose **More info** > **Run anyway**. If Smart App Control is turned on in Windows, it can block unsigned programs without asking.

The headset keeps its settings when you remove BaseDeck. To go back to the earlier ones, use **Put the headset's old settings back** first. For scripts: `BaseDeck-<version>-setup.exe --quiet`; exit code 0 means done, 1 failed, 2 cancelled.

**No headset at hand?** `BaseDeck.exe --demo`, or **Open the demo** in the settings, shows everything with a simulated headset and touches nothing real.

**When it has to run.** EQ and headset settings stay in the base station, also when BaseDeck is closed. Windows' volume, the mix, game profiles, the microphone, turning the screen off and battery messages need it running; beside the clock is enough. Tick **Start with Windows, in the tray** for that.

**Keyboard:** Ctrl+F searches, Ctrl+Z and Ctrl+Y undo and redo EQ changes, Ctrl+S saves the curve, Enter plays the selected preset again, F2 renames one of your own. A right-click on a preset offers the rest.

## Game and chat mix

![The Mix page](docs/pictures/mix.png)

BaseDeck uses the volume Windows already keeps for each program, so there is nothing to choose in your games. Discord, Teams, TeamSpeak and other common chat programs are recognised. For everything else you choose Game, Chat or Leave alone once.

- Use the slider on the page, the one in the tray pop-up or, if you turn it on, the headset's dial.
- Nothing gets louder than you set it. Your own levels are saved before anything is turned down. They come back when you exit BaseDeck, after a crash, and when you uninstall it.
- The mix works per program, so a voice chat in a browser tab can't be separated from the other tabs.
- A program that uses the sound device exclusively isn't affected, and one that keeps setting its own volume is left alone.
- If a program is closed while it is turned down, its level comes back the next time it starts with BaseDeck running.

## A sound for each game

![The Games page](docs/pictures/games-list.png)

Start the game, switch to BaseDeck with Alt+Tab, open **Games** and choose **Add the game I'm playing**. Then pick a preset, and noise control and sidetone if you like.

- Looking at another window for up to 5 minutes changes nothing. After that, or as soon as the game closes, your own sound comes back, even an EQ you had not saved.
- Change the sound during a game and BaseDeck leaves it alone. One click keeps it for that game.
- Switching isn't saved in the base station's permanent memory, so it doesn't wear it out.
- BaseDeck doesn't touch the game. It only asks Windows which program is in front, and only once you have added a game.
- There is no list of known games: you add yours.

## Microphone

![The Microphone page](docs/pictures/voice-on.png)

Windows doesn't let an ordinary program act as a microphone, so this needs a small extra driver once:

1. Get a virtual cable. We suggest [VB-CABLE](https://vb-audio.com/Cable/) by VB-Audio. It is free, they ask for a donation if you like it, and it isn't part of BaseDeck. It is installed once as administrator, then the PC needs a restart.
2. On the Microphone page, switch on **Send my voice to other programs**.
3. In Discord, Teams, Zoom or any other program, choose **CABLE Output** as the microphone, and turn off the program's own noise suppression. In Discord it is under User Settings > Voice & Video > Input Device.

**Hear yourself** records 8 seconds and plays them before and after, also without a cable. The recording stays in memory and is gone when you leave the page.

- All of it happens on your PC. The microphone is only open while the switch is on or a test records, and Windows shows its microphone icon then. While the switch is on, the PC may not go to sleep by itself.
- Others hear you a little later, about 0.1 to 0.2 seconds. If you exit BaseDeck, they hear nothing until you start it again.
- Steady noise such as fans and hiss goes best. Other people talking, music and sudden loud sounds are not removed well. Against typing, also turn on **Silence between words**: it mutes you while you don't speak, and adds 0.2 seconds.

## 3D sound

**Windows Sonic** in the settings helps in games with surround sound. If a game has its own headphone or 3D mode, use only that. BaseDeck changes this Windows setting only when you click and asks before it replaces Dolby Atmos or DTS. If Windows refuses the change, it opens the right page of Windows' settings instead.

**Hear the difference** plays footsteps around you in BaseDeck's own 3D sound. That is a sample only.

## The base station's screen

![The settings](docs/pictures/settings.png)

It glows day and night, and in time its picture burns in. BaseDeck can turn it off after 5, 10 or 30 minutes without anyone at the PC, when Windows is locked, when the PC sleeps, and at shutdown if BaseDeck starts with Windows. The keyboard, the mouse, an Xbox controller, the dial or switching the headset on wakes it. This is off until you choose it.

- There is no "screen off" command, so BaseDeck shows a black picture, which on this kind of screen means no light. When you exit BaseDeck, the base station shows its own screen again; after a crash, or a Windows shutdown that was cancelled, when BaseDeck next starts.
- The screen stays on while you play with an Xbox controller, or one that Windows shows as an Xbox controller, and while a game from the Games page is on. Other controllers and films aren't noticed, so the screen can go dark meanwhile. The sound isn't affected.
- A controller with a badly worn stick, which reports movement while nobody touches it, can keep the screen on.
- While SteelSeries GG runs, BaseDeck leaves the screen alone.
- Bluetooth, phone call and wireless mode can only be changed while the headset is on.

## Together with SteelSeries GG

Both apps set the same headset, so the last one wins, and BaseDeck says so when GG is running. Using one at a time is best.

While Sonar runs, GG makes the headset's dial mix game and chat instead of changing the volume, and it can stay that way after GG is closed. BaseDeck asks before it changes that. **Dial**, at the bottom of the Headset page, gives it back at any time. The commands are the ones documented by the open-source projects below. The base station has no way to read back everything about this setting, so if GG doesn't notice, restart GG.

**Coming from GG**, to use BaseDeck alone:

1. Quit GG with a right-click on its tray icon, and turn it off under Windows' Settings > Apps > Startup, or it is back at the next sign-in. Or uninstall it.
2. In Windows' sound settings, choose the headset as output and as input.
3. In Discord, choose the headset for both too, not a SteelSeries Sonar device. Sonar's microphone carries no sound without GG, so nobody would hear you.

## Windows volume

The base station reports a fixed volume range of 0 dB to 0 dB over USB (seen on a `12E0` with firmware 0000.003.082). Windows therefore keeps its own slider for the headset at 100 %, and moving it has no effect. Sonar hides this behind virtual audio devices.

While the headset is the default output and BaseDeck runs, Windows' volume controls change the base station's own volume instead:

- **Volume keys**, and **the mouse wheel over the taskbar's speaker icon**.
- **Volume sliders** in the taskbar, Settings, the Volume Mixer and third-party mixers, when you drag them. Windows' slider jumps back to 100 %; a small pop-up shows the real volume. With the keyboard, such a slider only turns the volume down.
- **Mute** is Windows' own, which works on this device. Turning the volume up unmutes.

Limits: volume changes that programs make in code can't be followed. While a window that runs as administrator is in front, Windows doesn't let BaseDeck see the volume keys. With another output device selected, BaseDeck leaves the keys alone.

If a firmware ever lets Windows hold a slider value, BaseDeck notices and steps aside.

Other volume apps can show and set the headset's volume through a [local pipe](docs/volume-pipe.md).

## Privacy

BaseDeck collects nothing. It uses the internet only when you import a SteelSeries share link. Everything it stores is in `%LOCALAPPDATA%\BaseDeck`. [Details](docs/privacy.md)

## For developers

| Path | What |
|---|---|
| `src/BaseDeck/Device/StationProtocol.cs` | Every command that may be sent, with its value range |
| `src/BaseDeck/Device/NovaProDevice.cs` | USB HID: pacing, matching replies, reading and writing |
| `src/BaseDeck/Device/Models/` | The headsets that are only read |
| `src/BaseDeck/Device/Simulated*.cs` | Simulated devices for the demo and the tests |
| `src/BaseDeck/Eq/HardwareEq.cs` | Model of the 10-band EQ, and fitting imported curves to it. The filter shape is an assumption, so the match shown is an estimate |
| `src/BaseDeck/Presets/BuiltInPresets.cs` | BaseDeck's own presets |
| `src/BaseDeck/Audio/` | Windows' volume and the game/chat mix |
| `src/BaseDeck/Games/` | Which game is in front, and its sound |
| `src/BaseDeck/Sound/` | Microphone, noise removal, 3D sound and the blind test's music |
| `src/BaseDeck/Install/`, `src/Setup/` | Installing and removing |

- **Build:** `dotnet build src/BaseDeck`. **Release:** [docs/releasing.md](docs/releasing.md).
- **Demo:** `BaseDeck.exe --demo` has its own settings and its own pipe. `--demo=nova7` and [others](docs/other-headsets.md) show another headset.
- **Tests:** `dotnet build tests/BaseDeck.Tests -c Release`, then `sh tests/run.sh`. They use simulated devices only.
- **Diagnostics:** `BaseDeck.exe --probe out.txt` writes a report of the USB interfaces, the base station's replies and Windows' volume range. It only sends queries.

[What changed](CHANGELOG.md), [how to help](CONTRIBUTING.md), [reporting a security problem](SECURITY.md).

## Thanks

The base station's commands were worked out by others; BaseDeck uses their facts, not their code: [HeadsetControl](https://github.com/Sapd/HeadsetControl), [Linux-Arctis-Manager](https://github.com/elegos/Linux-Arctis-Manager), [nova-chatmix-linux](https://github.com/Dymstro/nova-chatmix-linux) and [Arctis Sound Manager](https://github.com/loteran/Arctis-Sound-Manager). [VolumeRelay](https://github.com/SarKurd/VolumeRelay) and [GGWP](https://github.com/hughes/GGWP) explain the Windows volume problem. Commands for firmware updates are never sent. The noise removal is based on [RNNoise](https://github.com/xiph/rnnoise) by Jean-Marc Valin, Mozilla and the Xiph.Org Foundation.

## Licence

[MIT](LICENSE). Other people's work in it: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).

SteelSeries, Arctis and Sonar are trademarks of SteelSeries ApS.
