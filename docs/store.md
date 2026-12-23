# Microsoft Store

The package is prepared, not submitted. It has never been installed or run as a package: `makeappx` accepts it, and the parts that differ in the Store version are tested with a simulated Windows.

## What is different in the Store version

| | |
|---|---|
| Installing, removing, updating | Done by Windows. The app hides its own installer |
| Start at sign-in | Windows' own startup setting instead of the registry. If it was turned off in Windows' Settings, only the user can turn it on again there; the app says so |
| Settings, presets, headset backup | In a private folder that Windows deletes with the app. Settings > About says so and saves a copy in Documents; after installing again, the app offers to take it back |
| Signing | Done by the Store. No certificate is needed |

## Steps for the owner

1. Register at https://storedeveloper.microsoft.com as an individual: free, with an ID document and a selfie.
2. Reserve the app's name in Partner Center.
3. Under Product identity, copy the three values, then:

   ```powershell
   .\tools\Make-Release.ps1 -Output .\release\1.1.0
   .\tools\Make-Msix.ps1 -Program .\release\1.1.0\program -Output .\release\1.1.0-store -Identity <Package/Identity/Name> -Publisher <Package/Identity/Publisher> -PublisherName <PublisherDisplayName>
   ```

4. Try it before you submit. Turn on developer mode in Windows, then `Add-AppxPackage -Register .\release\1.1.0-store\work\x64\AppxManifest.xml`. Check with the headset connected:
   - It finds the headset, and the volume keys work.
   - Start at sign-in: tick it, sign out and in; the app must start in the tray without opening its window.
   - Turn it off in Windows' Settings > Apps > Startup: the app must say so.
   - Save a copy, remove the app, register it again, start it: it must offer the copy.
   - A copy installed with the setup file must notice the Store version, and the other way round.

   Before you remove it, run the Windows App Certification Kit from the Windows SDK on the installed app. In a PowerShell window with administrator rights:

   ```powershell
   cd "C:\Program Files (x86)\Windows Kits\10\App Certification Kit"
   .\appcert.exe reset
   .\appcert.exe test -packagefullname (Get-AppxPackage *BaseDeck*).PackageFullName -reportoutputpath "$env:TEMP\appcert.xml"
   ```

   This hasn't been tried yet. Then remove the app with `Get-AppxPackage *BaseDeck* | Remove-AppxPackage` (use the name from Product identity).
5. Start a submission, upload the `.msixbundle` and paste the texts below. Pictures: at least one, 1366 x 768 or larger. Use pictures of the app only, not SteelSeries' product photos or logo.

## Listing

**Name:** BaseDeck

**Short description:** Small control app for the SteelSeries Arctis Nova Pro Wireless: equalizer, game and chat mix, a sound for each game, microphone, battery and Windows volume.

**Description:**

> An independent app, not made or endorsed by SteelSeries. It controls one headset: the SteelSeries Arctis Nova Pro Wireless with its base station, connected by USB. Some other Arctis Nova headsets are recognised and shown, but nothing is changed on them.
>
> BaseDeck is small and starts quickly. It needs no account, shows no advertising and collects nothing.
>
> Equalizer: ten bands, stored in the base station itself, so the sound is the same in every app, in every game and on a console. Presets are included, and you can save your own.
>
> Game and chat: turn the game down against the call, or the other way round, with Windows' own volume for each program.
>
> A sound for each game: it plays while the game is in front, and your own comes back afterwards.
>
> Microphone: noise removal, voice shaping and even loudness for voice chats. This needs a virtual audio cable, a separate free driver.
>
> Headset: noise cancelling and transparency, sidetone, microphone volume, output gain and the auto-off timer.
>
> Battery: the headset and the spare battery at a glance, with a message before they run out.
>
> Volume: your keyboard's volume keys and Windows' volume slider change the volume of the headset itself.
>
> Safe: BaseDeck saves the headset's settings before its first change and puts them back with one button. It never updates the firmware.
>
> No headset at hand? Settings > About > Open the demo shows the app with a simulated one.

**What's new:** leave it empty the first time. Later a few lines, 1,500 characters at most.

**Search terms** (seven at most, no names of other products): headset, equalizer, EQ presets, noise cancelling, headset battery, microphone, volume

**Category:** Utilities & tools. **Price:** free. **Privacy policy:** https://github.com/OverbuiltWorks/BaseDeck/blob/main/docs/privacy.md. Programs like this one always need the address, also when they collect nothing. **Support:** https://github.com/OverbuiltWorks/BaseDeck/issues

**Personal information:** No. **Age rating:** nothing applies; no contact between users, no purchases.

## Notes for certification

> This app controls a USB headset base station (SteelSeries Arctis Nova Pro Wireless). You don't need the hardware to test it:
>
> 1. Start the app. Without the headset it says that no base station was found.
> 2. Go to Settings and press "Open the demo" under About. Or press Windows+R and enter: BaseDeck.exe --demo
> 3. A second window opens with a simulated headset. Everything can be tried there: presets, sliders, noise control, battery. No device and no Windows setting is changed.
>
> The app keeps running in the notification area when its window is closed. To quit: right-click its icon and choose Exit.
>
> Start at sign-in is off until the user ticks it under Settings.

**Why runFullTrust** (Partner Center asks): Desktop app (WPF). It talks to the base station through the Windows HID API and reads and sets volumes through Windows Core Audio. If the user turns it on, it cleans up the microphone and plays the result into a virtual audio cable. It shows a tray icon and handles the volume keys if the user wants that. No administrator rights, no driver, no service.

## Rules that limit what the Store version may do

- Only documented Windows interfaces. Switching Windows' default sound device, for example, has no documented one: if a version does that, the Store package must leave it out (`StorePackage.Running`).
- Other products' names only to say what the app works with, never in the name or the search terms.
- The privacy policy must stay true. Something that connects to the internet by itself would need a new text.
