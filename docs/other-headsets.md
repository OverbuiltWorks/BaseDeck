# Other Arctis Nova headsets

BaseDeck is built primarily for the Arctis Nova Pro Wireless. It also recognizes other Arctis Nova models and displays what they report. It stays strictly read-only unless the owner turns on [experimental writes](#experimental-writes).

| Headset | What is shown |
|---|---|
| Nova Pro (wired) | Volume, output gain, microphone volume, sidetone, line out, dial, EQ (wired, no battery) |
| Nova Elite, Nova Pro Omni | Battery and spare battery percentages, mic mute, dial, volume, noise control, settings, EQ |
| Nova 7 / 7P / 7X (Gen 1) | Battery in 25% steps (hardware limit), charging state, dial |
| Nova 7 family (Gen 2) | Battery percentage, charging state, mic mute, dial, settings, EQ |
| Nova 7X (white, USB ID 2258) | Connection state and dial (battery reads "unknown" until its scale is confirmed) |
| Nova 5 / 5X | Battery percentage, charging state, settings, EQ, plus dial on the 5X |
| Nova 3P / 3X Wireless | Battery percentage, charging state, mic mute, settings, EQ |
| Nova 3 (wired) | Connection state only |

Notes:

- Support for these models was implemented from community protocol documentation and tested with simulated devices, not real hardware. Please open an issue if anything reads wrong.
- Features that work through Windows (Mix and Microphone) work on these headsets too. Per-game EQ switching doesn't apply yet because it writes to the headset.
- Windows volume control adjusts their volume normally.
- The Nova 5 is only queried on connect, when it powers back on, or when you click **Refresh**, because some owners reported crackling when polling it regularly. Between refreshes, BaseDeck listens for events pushed by the headset.
- If multiple SteelSeries headsets are connected, the Nova Pro Wireless takes priority and the Headset page lists the others.
- If an Elite or Omni base station is plugged into the wrong USB port, BaseDeck tells you which port to use.

## Experimental writes

Write commands for these models come from community protocol notes. Nobody has confirmed them with BaseDeck on real hardware, so they're off by default. If you own one and want to help test, open **Settings** and check **Enable experimental writes for this model**. The controls then appear on the Headset page.

What BaseDeck does to keep this safe:

- **Backup first.** Before the first change, it saves the settings the headset reports to `headset-before-<id>.json`. If that file can't be written, or the headset doesn't answer every question about its settings in a form BaseDeck knows, nothing is sent. Use **Restore original settings…** in Settings to put them back.
- **Documented values only.** Every command is checked against the list of known commands and value ranges right before it's sent. Volume and firmware commands are never sent.
- **Every change is checked.** BaseDeck asks the headset for the setting afterward and shows whether it was confirmed.
- **Automatic read-only.** If the headset rejects a command, stops answering, answers in an unknown format, or keeps the old value, BaseDeck turns experimental writes off again and tells you why.

| Headset | What can be changed | Backup and check |
|---|---|---|
| Nova Pro (wired) | EQ, output gain, microphone volume, sidetone, line out, screen brightness | Yes |
| Nova Elite, Nova Pro Omni | EQ (Custom slot), noise control and levels, volume limiter, microphone volume, sidetone, mute light, idle timer, line out, Bluetooth, screen brightness; mic noise reduction on the Omni only | Yes |
| Nova 7 family (Gen 2) | EQ, microphone volume, sidetone, volume limiter, mute light, idle timer, Bluetooth | Yes |
| Nova 5 / 5X, Nova 3P / 3X Wireless | EQ, microphone volume, sidetone, volume limiter, idle timer, wireless mode; mute light on the Nova 5 | Yes, except wireless mode |
| Nova 7 / 7P / 7X (Gen 1) | EQ, microphone volume, sidetone, volume limiter, mute light, idle timer, Bluetooth | No, this model can't report its settings |
| Nova 7X (white, USB ID 2258) | The same without EQ, because its EQ format isn't known | No |
| Nova 3 (wired) | Microphone volume, sidetone, mute light | No |

Where there's no backup or check, note your current settings first and verify each change yourself. The test report lists which settings were changed, so please send one whether it worked or not.

## Test reports

**Own one of these models?** Open the Headset page, compare what BaseDeck shows against your headset, click **Copy test report**, and paste it into a new GitHub issue. The report includes the model, firmware, and device responses, with no serial number or personal info.

To preview without hardware, run `BaseDeck.exe --demo=nova7`. Other demo targets: `prowired`, `elite`, `omni`, `nova7gen2`, `nova7white`, `nova5`, `nova5x`, `nova3wireless`, `nova3`.
