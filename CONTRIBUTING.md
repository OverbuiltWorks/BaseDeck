# Contributing

Reports from people with the headset help the most: see the two forms under Issues.

## Without a headset

You don't need one to work on BaseDeck.

```sh
dotnet build tests/BaseDeck.Tests -c Release
sh tests/run.sh                    # all tests, with a simulated headset; "sh tests/run.sh DeviceTests" runs one class
dotnet run --project src/BaseDeck -- --demo   # the app with a simulated headset; touches nothing real
```

You need Windows, the .NET 10 SDK, and Git for Windows for `sh`. The tests write pictures of the app with `BaseDeck.Tests.exe shots <folder>`. After changes to the connection, games or saving, `BaseDeck.Tests.exe chance <seed> <minutes>` lets random things happen to the simulated headset and prints what went wrong; what it can do is explained in `Chance.cs`.

## Rules

- **No unverified commands.** Every command for the base station is in `StationProtocol.cs`, with its range. A new one needs a source (documentation, another project, or a USB capture of the official app) and a person who tried it on real hardware. Say both in the pull request. Never anything that has to do with firmware.
- **Facts, not code,** from projects under the GPL. BaseDeck is under the MIT licence.
- **Nothing of SteelSeries':** no presets, pictures or files of theirs.
- **The real Windows stays out of the tests.** What touches audio, USB, the registry or the clipboard sits behind an interface with a simulated version.
- **No tracking, no accounts, and no connection to the internet that the user didn't ask for.**
- Plain words in the app. Say what happened and what to do.

By sending a pull request you agree that your work is published under the MIT licence.
