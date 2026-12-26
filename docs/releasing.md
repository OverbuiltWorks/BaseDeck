# Making a release

1. Update the version in `src/Directory.Build.props`, add release notes under that exact version heading in `CHANGELOG.md` (the release workflow copies that section), and update the download URL and version text in `site/index.html`.
2. Build and test locally:

   ```powershell
   .\tools\Make-Release.ps1 -Output .\release\1.1.0
   .\tools\Test-Release.ps1 -Setup .\release\1.1.0\files\BaseDeck-1.1.0-setup.exe
   ```

   If the script reports that your .NET SDK is too old, install the latest .NET 10 SDK. Because releases bundle .NET 10, ship a new BaseDeck release whenever .NET gets a security update and bump `$minimumRuntime` in `tools\Make-Release.ps1`.
3. Tag and push (for example `v1.1.0`):

   ```powershell
   git tag v1.1.0
   git push origin v1.1.0
   ```

   The **Release** GitHub Actions workflow rebuilds, runs all tests, and creates a **draft** release.
4. Smoke-test the installer from the draft release on a PC with a real headset, click **Publish**, and then push `main` (`git push origin main`) so the website download link goes live right after the asset is published.

| File | Purpose |
|---|---|
| `BaseDeck-<version>-setup.exe` | Standard per-user installer for most users (no admin rights required) |
| `BaseDeck-<version>-portable.zip` | Portable folder build to run without installing |
| `SHA256SUMS.txt` | Release checksums |

We don't ship a smaller framework-dependent build because requiring a separate ~55 MB .NET Desktop Runtime install adds admin prompts and extra friction. If you prefer a framework-dependent build, run `dotnet publish src/BaseDeck -c Release`.

ARM64 builds aren't published yet (`Make-Release.ps1 -Architecture arm64` builds one, though it hasn't been tested on real hardware). On Windows 11 on ARM, the x64 build runs via emulation.

Verify build provenance with GitHub CLI: `gh attestation verify <file> --repo OverbuiltWorks/BaseDeck`

## winget

After publishing the release:

1. Download the published release files into a local folder so checksums match exactly.
2. Generate and validate manifests: `.\tools\Make-Winget.ps1 -Files <folder> -Owner OverbuiltWorks -Repo BaseDeck -Output .\release\winget`
3. Optional local install test: run `winget settings --enable LocalManifestFiles` in an elevated terminal, then `winget install --manifest <manifest-folder>`.
4. Fork https://github.com/microsoft/winget-pkgs, copy the `manifests` directory in, and open a PR for the new version (first-time contributors will need to accept Microsoft's CLA).

Once merged, `winget install OverbuiltWorks.BaseDeck` works out of the box. Each release requires a new PR.

See also [Microsoft Store packaging](store.md) and [code signing](signing.md).
