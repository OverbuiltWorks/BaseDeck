# Virtual surround for every game: what a driver would take

As of December 2026. BaseDeck has no driver. This page says what one would add and what it would cost, so that the decision can be made on facts. Items marked *estimate* have no source.

## Why it needs a driver

Many games look at how many channels the Windows output has and mix for that. The headset is a stereo device, so those games send stereo and the positions are lost before any other program can see the sound. Copying a game's sound (process loopback) doesn't help: it gets the same finished stereo, and the original keeps playing.

What works without a driver:

- **Windows Sonic**, which BaseDeck can toggle. Games using XAudio 2.9 pass surround channels when Windows recognizes them as games ([Microsoft](https://learn.microsoft.com/en-us/windows/win32/xaudio2/xaudio2-redistributable)), as do games using the Windows [spatial sound interface](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound).
- **The game's own headphone mode**, which knows more positions than eight speakers do.

A driver would add a playback device "BaseDeck Game" with 7.1 channels that games see as real speakers. The same work would allow a separate "Chat" device, and a clean microphone device without a third-party virtual cable.

## Where to start

- [simpleaudiosample](https://github.com/microsoft/Windows-driver-samples/tree/main/audio/simpleaudiosample) from Microsoft's driver samples: a speaker and a microphone, much smaller than [SysVAD](https://github.com/microsoft/Windows-driver-samples/tree/main/audio/sysvad).
- **License:** Microsoft Public License (MS-PL). Published modifications stay under MS-PL; compiled drivers can ship under a compatible license.
- **Missing in the samples:** 7.1 formats, the buffer that hands the sound to another program, clock drift, and sleep and wake-up. The sample's microphone returns a test tone.
- **The newer framework** is [ACX](https://learn.microsoft.com/en-us/windows-hardware/drivers/audio/acx-audio-class-extensions-overview). Drivers of the older kind (PortCls), like the samples above, are still supported.
- **Testing** needs the WDK, a spare or virtual PC, and Windows test mode. A bug in a kernel driver causes a blue screen rather than an error message.

## How it would plug into BaseDeck

The driver only moves sound. All processing stays in the app, where a mistake can't stop Windows.

```
game -> "BaseDeck Game" (7.1) -> driver -> shared ring buffer -> BaseDeck: BinauralRenderer -> headset (WASAPI)
```

| Part | Choice |
|---|---|
| Format of the device | 48 kHz, 8 channels, 32-bit float or 24-bit; Windows converts whatever programs play |
| Channel order | front left, front right, center, bass, back left, back right, side left, side right (speaker mask 0x63F), the order `BinauralRenderer` expects |
| Ring buffer | shared memory, one writer (driver) and one reader (app), 40 ms = 1920 frames, write and read positions as 64-bit counters |
| Waking the app | one event for every 10 ms (480 frames) |
| Processing | `new BinauralRenderer(room)`, then `Process(input8, output2)` with 480 frames at a time. It allocates nothing and works with any block size |
| Output | the headset through WASAPI, shared mode, driven by events |
| Clocks | the virtual device has no clock of its own. Let the app's reading set its pace, or resample by a few parts per million to keep the ring half full |
| App not running | the driver goes on taking sound and drops it. Without BaseDeck the device is silent, so the app has to make the headset the default again when it closes |

Delay: `BinauralRenderer` adds 2.4 ms, of which 2 ms are the limiter looking ahead. With one block in the ring and the typical 10 ms Windows output buffer, the total is about 25 to 35 ms (*estimate*).

## Signing in 2026

Windows only loads drivers that Microsoft has signed.

- **Account:** Windows Hardware Developer Program, with an [extended-validation (EV) certificate](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/code-signing-reqs). [Registration](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/hardware-program-register) asks for company details and an Entra ID administrator. It doesn't say whether a private person can join.
- **Attestation signing** needs no test lab, but [Microsoft now describes it](https://learn.microsoft.com/en-us/windows-hardware/drivers/dashboard/code-signing-attestation) as meant for testing.
- **WHCP** (the Windows Hardware Compatibility Program): run Microsoft's hardware lab tests, send in the logs, get the signature. This is the route for a public release.
- Since the April 2026 update, Windows 11 24H2 and later [stop trusting old cross-signed drivers](https://support.microsoft.com/topic/ecd2a78c-750c-415d-93f2-e37302ce0443) after a trial period. Whether attestation-signed drivers are affected isn't stated clearly. Plan for WHCP.

## Cost and effort

| | |
|---|---|
| EV certificate | $349 for one year, down to $149 a year for five, at [SSL.com](https://www.ssl.com/products/software-integrity/code-signing/ev/); hardware key $379 extra. Other sellers about $290 to $690 a year |
| Test lab for WHCP | two PCs: one runs the tests, one is tested |
| Work | 2 to 4 months for a developer who knows drivers, then upkeep with every Windows version (*estimate*) |
| Installing | administrator rights, which BaseDeck doesn't need today |

One alternative not yet evaluated is licensing an existing virtual audio driver from a commercial vendor, which could cost less than building and certifying one from scratch.

## Recommendation

Defer for now. Windows Sonic and built-in game headphone modes already cover most titles for free. A custom driver only makes sense once there is a dedicated business entity for EV signing and clear user demand.
