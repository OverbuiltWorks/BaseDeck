# Other Arctis Nova headsets, read-only for now

BaseDeck is made for the Arctis Nova Pro Wireless. It also recognises other Arctis Nova headsets and shows what they report. It only reads them: nothing on the headset is changed until an owner has tested it.

| Headset | What is shown |
|---|---|
| Nova Pro (wired) | Volume, output gain, microphone volume, sidetone, line out, dial, EQ. No battery, it has none |
| Nova Elite, Nova Pro Omni | Battery and spare battery in percent, microphone mute, dial, volume, noise control, settings, EQ |
| Nova 7 / 7P / 7X, first generation | Battery in quarters only (the headset doesn't know more), charging, dial |
| Nova 7 family, second generation | Battery in percent, charging, microphone mute, dial, settings, EQ |
| Nova 7X (white, USB id 2258) | Connected and dial. Battery is "unknown": it isn't clear yet how it counts |
| Nova 5 / 5X | Battery in percent, charging, settings, EQ; the dial on the 5X |
| Nova 3P / 3X Wireless | Battery in percent, charging, microphone mute, settings, EQ |
| Nova 3 (wired) | Only that it is connected |

What you should know:

- The support for these headsets was built from published notes and tested with simulated headsets, not with real ones. If something looks wrong, please tell us.
- Everything on the Mix, Games and Microphone pages that works through Windows works with these headsets too. Switching the headset's own EQ with a game doesn't.
- Windows' own volume control changes their volume.
- The Nova 5 is only asked when it connects, comes back on, or you press "Read again", because some owners heard a crackle whenever it was asked something. After that BaseDeck waits for what the headset reports by itself.
- If several are plugged in, the Nova Pro Wireless comes first. The Headset page names the others.
- An Elite or Omni base station on the wrong USB port can't be read. BaseDeck tells you which port to use.

**Is one of these yours?** Open the Headset page, compare what it shows with your headset, press "Copy a test report" and paste it into a new issue. The report holds the model, its firmware and its answers. It holds no serial number and nothing about you.

To look at it without the headset, run `BaseDeck.exe --demo=nova7`. Other names: `prowired`, `elite`, `omni`, `nova7gen2`, `nova7white`, `nova5`, `nova5x`, `nova3wireless`, `nova3`.
