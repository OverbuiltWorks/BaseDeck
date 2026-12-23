# Volume pipe, for other volume apps

Other volume UIs (tray mixers and the like) can show and set the real headset volume, and show headset status, through a local named pipe, `\\.\pipe\NovaLite.Volume`. It is reachable only by the current Windows user. Messages are flat JSON objects in UTF-8, one per line, of at most 64 KB.

BaseDeck keeps the latest message of each type. On connect a client gets the latest `state` line, then the latest `headset` line.

- **BaseDeck → client, `state`:** volume, sent when anything in it changes (knob, keys, any slider, mute) and as the answer to a volume command:
  `{"type":"state","version":1,"active":true,"isDefault":true,"endpointId":"{0.0.0.00000000}.{…}","endpointName":"Headphones (Arctis Nova Pro Wireless)","percent":54,"muted":false}`
  - `active`: BaseDeck is controlling this endpoint's volume. When it is false, use Windows volume as usual.
  - `endpointId` is the IMMDevice ID.
- **BaseDeck → client, `headset`:** sent whenever any field changes, from any source (device events, polls, BaseDeck's UI, pipe commands); identical lines aren't repeated:
  `{"type":"headset","version":1,"station":true,"headsetOn":true,"battery":75,"charging":false,"spare":100,"anc":"anc","transparency":6,"sidetone":2,"micVolume":7,"micMuted":false}`
  - `station`: the base station is connected by USB. When false, that is the whole message.
  - `headsetOn`: the headset is on and linked. When false, only `station`, `headsetOn` and `spare` are sent.
  - `battery`, `spare`: percent (the hardware reports eighths). `spare` is `null` when the slot is empty.
  - `charging`: the headset is charging by cable.
  - `anc`: `"off"`, `"transparency"` or `"anc"`. `transparency`: level 1–10. `sidetone`: 0 (off) to 3. `micVolume`: 1–10. `micMuted`: the headset's own mic mute.
  - A field not read yet is left out.
  - Battery and mic mute are re-read every 20 s and on battery events; sidetone and mic volume with the volume, two to four times a second; noise control and transparency on device events.
- **Client → BaseDeck:**
  - `{"type":"set","percent":40}`
  - `{"type":"step","delta":-2}` (in percent)
  - `{"type":"mute","muted":true}`
  - `{"type":"setAnc","mode":"off"}` (`"off"`, `"transparency"` or `"anc"`)
  - `{"type":"setSidetone","level":2}` (0–3)
  - `{"type":"get"}`: both snapshots. `{"type":"getHeadset"}`: the headset snapshot only.
- `set`, `step` and `mute` may also carry `"endpointId"`, copied from the `state` line. A command for another device is then ignored instead of changing the headset.
- Messages are checked strictly: `percent` must be a number from 0 to 100, `delta` from -100 to 100, `level` 0, 1, 2 or 3, `muted` true or false. A message with a wrong or missing value, an unknown type, nested objects or broken JSON does nothing. Unknown extra members are ignored.
- `set` and `step` unmute only when they turn the volume up.
- `setAnc` and `setSidetone` work whatever `active` is. They go through the same path as BaseDeck's own controls (its UI moves too, and the change is saved to the headset) and are answered with a `headset` line.
- Volume commands apply while `active` is true; otherwise BaseDeck answers with the current `state`.
- The hardware has 56 steps, so the `percent` that comes back can differ by ±1 from the one sent.
