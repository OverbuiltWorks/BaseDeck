# How the presets were made

The presets that come with BaseDeck are calculated, not copied: run [`tools/design-presets.py`](../tools/design-presets.py) to get the same numbers. Each one is the sum of two parts.

## 1. What the headset itself does

Published measurements of the Arctis Nova Pro Wireless by **oratory1990** (KEMAR head, over Bluetooth, noise cancelling on and off), as collected by the [AutoEq](https://github.com/jaakkopasanen/AutoEq) project, compared with the Harman 2018 target that many listeners prefer:

- too much between about 100 and 250 Hz ("boom"), much more with noise cancelling off;
- a narrow dip at 4 kHz;
- a narrow peak near 8 kHz.

Measurements from other laboratories agree on these three points. They do **not** agree about the deep bass: there they differ by 10 dB. So BaseDeck's correction is used fully between 400 Hz and 5 kHz, by half at 125-250 Hz, and not at all below 90 Hz and above 7 kHz.

| Difference from the target | Without EQ | With "Balanced" |
|---|---|---|
| Noise cancelling on | 1.9 dB | 1.1 dB |
| Noise cancelling off | 3.2 dB | 2.3 dB |

One preset can't be right for both modes: turning noise cancelling off adds about 3-4 dB of bass by itself. If it booms then, try "Less boom".

## 2. What the preset is for

- **Clear voices**: speech is understood mostly from 1-4 kHz (72 % of the weight in the standard ANSI S3.5) and hardly at all from below 200 Hz. An EQ can't separate a voice from noise at the same pitch; it only takes away what covers it.
- **Footsteps**: there are no published measurements of footsteps in games, and real steps cover almost the whole range, depending on shoe and floor. So there is no "footstep frequency" to boost. The preset lowers the rumble that covers them and lifts 2-4 kHz, where hearing is most sensitive.
- **Quiet listening**: at low volume the ear loses bass (ISO 226). The preset gives back most of what is lost when you listen 10 dB quieter.
- **Soft treble**: lowers the peak near 8 kHz.
- **Warm, Deep bass, Less boom, Film, Airy**: taste. The names say what to expect.

## Limits

- The width of the base station's ten filters is not published. The gains were chosen to work for a wide, a medium and a narrow filter.
- No preset boosts by more than 5 dB in total. If loud music distorts with "Deep bass", lower the volume in the player.
- The cut at 125-250 Hz is the least certain part. oratory1990 measured over Bluetooth and by cable, not over the base station's own link, and the one published measurement made over that link shows less excess there.
- The numbers come from someone else's headset. Yours, your head and your glasses make a difference too.

So check with your own ears, without knowing what you hear: **Blind test…** below the presets plays two EQs on the headset in a hidden order, eight times, at the same loudness (ITU-R BS.1770). It says which one you prefer, and how likely that answer would be by guessing. The loudness is matched by turning the music down, never by changing the headset's volume, and nothing is written to the base station's flash.
