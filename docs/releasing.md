# Making a release

1. Set the version in `src/Directory.Build.props`, and describe the changes in `CHANGELOG.md` under a heading with exactly that version. The workflow copies that part into the release. In `site/index.html`, put the version into the download link and the line under it.
2. Try it on this PC:

   ```powershell
   .\tools\Make-Release.ps1 -Output .\release\1.1.0
   .\tools\Test-Release.ps1 -Setup .\release\1.1.0\files\BaseDeck-1.1.0-setup.exe
   ```

   If it says that .NET is too old, install the newest .NET 10 SDK. The downloads carry .NET with them, so a security update of .NET 10 is a reason for a new version of BaseDeck: raise `$minimumRuntime` in `tools\Make-Release.ps1` then.
3. Push the tag, for example `v1.1.0`:

   ```powershell
   git tag v1.1.0
   git push origin v1.1.0
   ```

   The workflow "Release" builds and tests everything again and makes a **draft** release on GitHub.
4. Look at the draft, install the setup file from it on a PC with the headset, and press **Publish**. Then `git push origin main`, so that the web page's new download link goes online only when its file is there.

| File | For |
|---|---|
| `BaseDeck-<version>-setup.exe` | Nearly everyone. One file, installs with a double-click, for the current Windows account |
| `BaseDeck-<version>-portable.zip` | The same program as a folder, to run without installing |
| `SHA256SUMS.txt` | Checksums |

There is no small download without .NET. It would need a separate .NET installation of about 55 MB with administrator rights, and be one more unsigned file that Windows doesn't know. Whoever wants it can run `dotnet publish src/BaseDeck -c Release`.

There is no version for PCs with an ARM processor yet. `Make-Release.ps1 -Architecture arm64` builds one, but nobody has used it with a headset. On Windows 11 the normal version runs on ARM PCs too, only slower.

Anyone can check that a file was built by this repository: `gh attestation verify <file> --repo OverbuiltWorks/BaseDeck`

## winget

After the release is public:

1. Download its files into a folder. They must be the published ones, because the checksums have to match.
2. `.\tools\Make-Winget.ps1 -Files <folder> -Owner OverbuiltWorks -Repo BaseDeck -Output .\release\winget` fills in the manifests and checks them with `winget validate`.
3. Optional, installs it for real: `winget settings --enable LocalManifestFiles` in a terminal with administrator rights, then `winget install --manifest <folder with the three files>`.
4. Fork https://github.com/microsoft/winget-pkgs, copy the `manifests` folder into it and open a pull request with one version. The first time, a bot asks you to accept Microsoft's contributor agreement.

Afterwards `winget install OverbuiltWorks.BaseDeck` works. Every new version needs a new pull request.

The Microsoft Store has [its own page](store.md), and so does [code signing](signing.md).
