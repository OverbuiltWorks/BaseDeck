# Privacy

BaseDeck doesn't collect any data. It doesn't require an account, run telemetry, show ads, or phone home to any Overbuilt Works server.

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

**Internet access.** BaseDeck only makes a network request when you explicitly paste a SteelSeries Sonar share link to import a preset. That downloads the preset JSON from SteelSeries' CDN (which sees your IP address just like visiting any web page). External links inside the app open in your default browser.

**Local storage.** Everything stays on your PC in `%LOCALAPPDATA%\BaseDeck`:

- `settings.json`: app settings
- `my-presets`: custom and imported presets
- `headset-before-….json`: original headset settings backed up before BaseDeck's first change
- `mix.json`, `before-game.json`, and `screen-is-off`: temporary state files used to restore app volumes, game EQ, or the OLED screen after an unexpected exit
- `error.log`: local error log (never uploaded automatically; review it before sharing because stack traces or paths may contain local folder names)

The Microsoft Store package stores these same files inside its private app data folder.

**Microphone.** BaseDeck only opens your microphone while **Send my voice to other apps** is turned on or while recording a test clip (Windows shows its taskbar microphone indicator). Audio is processed locally in memory and is never saved to disk or transmitted. Test recordings are discarded when you leave the Microphone page.

**Hotkeys.** Global hotkeys use Windows' own hotkey registration. Windows tells BaseDeck only when one of the key combinations you set is pressed. BaseDeck doesn't see or record anything else you type through them.

**Running apps.** For the game/chat mix, BaseDeck inspects active Windows audio sessions on the headset output. For game profiles, once you've added at least one game, BaseDeck asks Windows which window currently has focus. Only the names and paths of apps you configure are stored in `settings.json`.

**Deleting your data.** When uninstalling BaseDeck, you can check the option to delete all presets, settings, and backups. Uninstalling the Microsoft Store version deletes its app data automatically; use **Save a copy in Documents** first if you want to keep a backup.

**Local IPC.** BaseDeck communicates with the headset over USB HID and with Windows audio APIs. Other apps running under the same Windows user account can read status and control headset volume via a local named pipe (not accessible over the network).
