# Contributing

Test reports from real headset owners help the most. Use the issue templates under Issues on GitHub.

## Developing without a headset

You don't need physical hardware to work on BaseDeck.

```sh
dotnet build tests/BaseDeck.Tests -c Release
sh tests/run.sh                    # run all tests with simulated hardware ("sh tests/run.sh DeviceTests" runs one class)
dotnet run --project src/BaseDeck -- --demo   # launch with a simulated headset without touching real hardware
```

You need Windows, the .NET 10 SDK, and Git for Windows for `sh`. You can capture UI screenshots with `BaseDeck.Tests.exe shots <folder>`. After changes to device connections, game profiles, or flash saves, run `BaseDeck.Tests.exe chance <seed> <minutes>` to fuzz-test the simulated headset (see `Chance.cs` for options).

## Rules

- **No unverified commands.** Every base station command and valid range lives in `StationProtocol.cs`. Any new command requires a documented source (protocol docs, an existing project, or a USB capture of SteelSeries GG) and verification on real hardware; note both in your PR. Never add firmware update commands.
- **Protocol facts only from GPL projects.** Don't copy GPL code. BaseDeck is MIT-licensed.
- **No SteelSeries assets.** Don't include SteelSeries presets, images, or files.
- **Keep tests isolated from Windows.** Everything touching audio, USB, the registry, or the clipboard must sit behind an interface with a simulated test double.
- **Keep it strictly local and private.** Don't add telemetry, accounts, or background network requests the user didn't explicitly trigger.
- **Keep UI copy clear and direct.** Explain what happened and what the user can do next.

By opening a pull request, you agree that your contribution is licensed under the MIT license.
