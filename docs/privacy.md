# Privacy

BaseDeck collects nothing. There is no account, no tracking, no advertising and no server of its own.

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

**The internet.** BaseDeck connects to the internet in one case only: when you import a preset from a SteelSeries share link. It then fetches that one preset from SteelSeries' preset server, which sees your IP address, as with any web page you open. Nothing else is sent. Links in the app open in your browser.

**What is stored.** Everything stays on your PC, in `%LOCALAPPDATA%\BaseDeck`:

- `settings.json`: the app's settings
- `my-presets`: presets you saved
- `headset-before-….json`: your headset's settings from before the first change
- `mix.json`, `before-game.json` and `screen-is-off`: short-lived notes about what has to be put back, such as a program's volume, if BaseDeck ends unexpectedly
- `error.log`: errors, if there were any. It is never sent anywhere. It can contain folder names of your PC, so look through it before you attach it to a report.

The version from the Microsoft Store keeps the same files in a private folder of its own.

**The microphone.** It is only open while you have switched on "Send my voice to other programs" or while a test records, and Windows shows its microphone icon then. The sound is processed on your PC and never saved or sent by BaseDeck. A test recording stays in memory until you leave the page.

**Your programs.** For the game and chat mix, BaseDeck reads which programs play sound to the headset. For game profiles it asks Windows which program is in front, and only once you have added a game. The names of the programs you sorted or added are in `settings.json`; nothing else about them is kept.

**Deleting it.** When you uninstall BaseDeck, you are asked whether to delete these files. Windows deletes the ones of the Store version by itself; to keep a copy, use **Save a copy in Documents** first.

**On your PC.** BaseDeck talks to the headset or its base station over USB and to Windows' sound settings. Other programs that run under your Windows account can read the volume and the battery and change the volume through a local pipe; it can't be reached over the network.
