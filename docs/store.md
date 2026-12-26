# Microsoft Store

The package is prepared, not submitted. It has never been installed or run as a package: `makeappx` accepts it, and the parts that differ in the Store version are tested with a simulated Windows.

## What is different in the Store version

| | |
|---|---|
| Installing, removing, updating | Done by Windows. The app hides its own installer |
| Start at sign-in | Uses the Windows startup task API instead of the registry. If disabled in Windows Settings, only the user can re-enable it there (BaseDeck explains this) |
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
   - Start at sign-in: check it, sign out and back in, and verify BaseDeck starts minimized in the tray.
   - Disable it in Windows Settings > Apps > Startup and verify the app reflects that state.
   - Save a backup copy, uninstall the package, re-register, and launch to verify the restore prompt appears.
   - Verify a setup.exe install detects the Store package and vice versa.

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

**Short description:** Lightweight control app for the SteelSeries Arctis Nova Pro Wireless: hardware EQ, game/chat mix, per-game profiles, microphone cleanup, battery status, and Windows volume.

**Description:**

> An independent open-source app, not affiliated with or endorsed by SteelSeries. Controls the SteelSeries Arctis Nova Pro Wireless via its USB base station, and displays read-only status for other Arctis Nova models.
>
> BaseDeck is lightweight, launches quickly, and runs locally without an account, ads, or telemetry.
>
> Equalizer: 10-band EQ stored directly in the base station so your tuning carries over across every app, game, and connected console. Includes built-in presets, custom saves, and import/export.
>
> Game and chat mix: lower game audio against voice chat (or the other way around) using Windows per-app volume, without virtual audio devices.
>
> Game profiles: switch EQ, noise control, and sidetone automatically while a game is in focus, then restore your normal settings when it closes.
>
> Microphone: noise removal, voice EQ, and loudness leveling for voice apps (requires a free virtual audio cable).
>
> Headset controls: noise canceling, transparency, sidetone, mic volume, output gain, and auto-off timer.
>
> Battery: monitor headset and spare battery levels in the main window and tray, with low-battery alerts.
>
> Windows volume: use your keyboard volume keys and Windows volume slider to control the headset's real hardware volume.
>
> Automatic backup: BaseDeck backs up your headset's original settings before making any change and lets you restore them in one click. It never updates firmware.
>
> No headset handy? Open Settings > About > Open demo to explore the full app with a simulated headset.

**What's new:** leave blank for initial submission; keep future notes concise (under 1,500 characters).

**Search terms** (up to 7, no third-party brand names): headset, equalizer, EQ presets, noise canceling, headset battery, microphone, volume

**Category:** Utilities & tools. **Price:** free. **Privacy policy:** https://github.com/OverbuiltWorks/BaseDeck/blob/main/docs/privacy.md (required by Partner Center even when no data is collected). **Support:** https://github.com/OverbuiltWorks/BaseDeck/issues

**Personal information:** No. **Age rating:** standard all-ages questionnaire (no user-to-user contact or purchases).

## Notes for certification

> This app controls a USB headset base station (SteelSeries Arctis Nova Pro Wireless). Hardware is not required for testing:
>
> 1. Launch the app. Without hardware connected, it reports that no base station was found.
> 2. Open Settings and click "Open demo" under About (or press Windows+R and run: BaseDeck.exe --demo).
> 3. A second window opens with a simulated headset where presets, sliders, noise control, and battery status can all be tested without changing any real device or Windows setting.
>
> Closing the window minimizes BaseDeck to the system tray when background features are enabled. Right-click the tray icon and choose Exit to quit.
>
> Start at sign-in is disabled by default until enabled under Settings.

**Why runFullTrust** (Partner Center prompt): Desktop WPF app. Communicates with the USB base station via Windows HID APIs and reads/adjusts app volumes through Windows Core Audio. Optional microphone cleanup routes processed audio to a user-installed virtual audio cable. Includes a system tray icon and optional media-key volume hook. Runs under standard user privileges without administrator rights, kernel drivers, or background services.

## Rules that limit what the Store version may do

- Only documented Windows interfaces. Switching the default Windows sound device, for example, has no documented API; if a future version adds that, the Store package must exclude it (`StorePackage.Running`).
- Other products' names only to say what the app works with, never in the name or the search terms.
- The privacy policy must stay true. Something that connects to the internet by itself would need a new text.
