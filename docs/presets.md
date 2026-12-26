# How the presets were designed

BaseDeck's built-in presets are calculated from acoustic measurements rather than copied from another app. Run [`tools/design-presets.py`](../tools/design-presets.py) to reproduce the exact curves. Each preset combines two components:

## 1. Correcting the headset's stock tuning

Published measurements of the Arctis Nova Pro Wireless by **oratory1990** (KEMAR head, over Bluetooth, with noise canceling on and off), collected by [AutoEq](https://github.com/jaakkopasanen/AutoEq) and compared against the Harman 2018 target, consistently show three traits:

- excess energy between 100 and 250 Hz ("boom"), especially with noise canceling off;
- a narrow dip around 4 kHz;
- a narrow peak near 8 kHz.

Independent labs agree on those three features, but disagree by up to 10 dB in the deep sub-bass. Because of that, BaseDeck applies full correction between 400 Hz and 5 kHz, half strength at 125-250 Hz, and leaves frequencies below 90 Hz and above 7 kHz uncorrected.

| Average deviation from target | Without EQ | With "Balanced" |
|---|---|---|
| Noise canceling on | 1.9 dB | 1.1 dB |
| Noise canceling off | 3.2 dB | 2.3 dB |

A single curve can't fit both modes identically because turning noise canceling off adds roughly 3-4 dB of extra bass on its own. If things sound boomy with ANC off, try **Less boom**.

## 2. Preset tuning goals

- **Clear voices**: speech intelligibility comes mostly from 1-4 kHz (72% of the weight in ANSI S3.5) and very little from below 200 Hz. EQ can't separate speech from noise at the same frequency, so this curve focuses on clearing out lower frequencies that mask voices.
- **Footsteps**: there's no universal "footstep frequency" since real footsteps span a wide range depending on game engine and surface. This curve trims low rumble that masks subtle cues and lifts 2-4 kHz where human hearing is most sensitive.
- **Quiet listening**: human ears lose bass sensitivity at low volumes (ISO 226). This preset compensates for most of that loss when listening roughly 10 dB quieter.
- **Soft treble**: attenuates the 8 kHz peak to reduce harshness.
- **Warm, Deep bass, Less boom, Film, Airy**: preference curves tuned around their names.

## Limitations

- SteelSeries doesn't publish the Q-factor (bandwidth) of the base station's 10 hardware filters, so gains were chosen to behave sensibly across wide, medium, and narrow filter assumptions.
- No built-in preset exceeds +5 dB net boost. If loud tracks clip on **Deep bass**, turn down the volume in your player slightly.
- The 125-250 Hz cut is the most uncertain region: oratory1990 measured over Bluetooth and wired connections, while the one published measurement over the base station's 2.4 GHz link shows somewhat less bass bloom.
- Measurements come from one test rig and unit; pad wear, fit, and glasses all shift the real-world frequency response.

The best check is your own ears: click **Blind test…** below the preset list to compare two EQs in a hidden order across 8 loudness-matched rounds (ITU-R BS.1770). It reports which preset you picked and the odds of getting that score by random guessing. Loudness matching only lowers playback gain in software and never writes to the base station's flash.
