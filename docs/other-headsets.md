# Other Arctis Nova headsets (read-only for now)

BaseDeck is built primarily for the Arctis Nova Pro Wireless. It also recognizes other Arctis Nova models and displays what they report, staying strictly read-only until an owner tests write commands on real hardware.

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

**Own one of these models?** Open the Headset page, compare what BaseDeck shows against your headset, click **Copy test report**, and paste it into a new GitHub issue. The report includes the model, firmware, and device responses, with no serial number or personal info.

To preview without hardware, run `BaseDeck.exe --demo=nova7`. Other demo targets: `prowired`, `elite`, `omni`, `nova7gen2`, `nova7white`, `nova5`, `nova5x`, `nova3wireless`, `nova3`.
