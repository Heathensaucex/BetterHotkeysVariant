# Better Hotkeys

*An unofficial BepInEx hotkey and command-control mod for Dawn of War IV.*

Better Hotkeys remaps unit, command-card and game hotkeys into one layout, adds an in-game editor, and offers optional ability and order automation. It runs inside the game through BepInEx 6 and Harmony, using the game's own HUD buttons and command APIs. Game files are not modified.

The current release is 0.9.10. The mod is unofficial and is not supported or endorsed by PLAION or KING Art. It has been tested in local skirmish matches only; online and ranked use is not supported and the developer's moderation and anti-cheat rules still apply. Read [Support and online play](mod/BetterHotkeys/README.md#support-and-online-play) before using it against other players.

## Documentation

- [Player guide](mod/BetterHotkeys/README.md): features, installation, editor use and the profile format.
- [Test harness](mod/BetterHotkeys.Tests/README.md): how the automated in-game tests work, how to write a spec, and what each spec covers.
- [Nexus release kit](mod/BetterHotkeys/nexus/README.md): the text and fields for a Nexus Mods upload.
- [Working agreement](.agents/conventions.md): repository layout, test commands, module seams and known traps. Agents start at [AGENTS.md](AGENTS.md).
- [Live work](.agents/status.md): the current release state, remaining problems and next work.
- [Contributing](CONTRIBUTING.md): the human workflow for changes.

## Repository

| Path | What it holds |
| --- | --- |
| [mod/BetterHotkeys](mod/BetterHotkeys) | shipped plugin source, player documentation and Nexus copy |
| [mod/BetterHotkeys.Tests](mod/BetterHotkeys.Tests) | in-game test plugin and specs; never shipped |
| [mod/BetterHotkeys.TestHost](mod/BetterHotkeys.TestHost) | test-only plugin loader that swaps rebuilt DLLs into a running game; never shipped |
| [tools](tools) | test and release scripts |
| `research/` | private datamining, ignored by git and never published |

## Build

You need Dawn of War IV with the [BepInEx Pack for Dawn of War 4](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2), started once so that BepInEx creates `BepInEx/interop`, and the .NET 8 SDK. The projects target `net6.0`.

```sh
~/.dotnet/dotnet build mod/BetterHotkeys/BetterHotkeys.csproj -c Release
```

On Windows use `dotnet build` and pass `GameDir`. On Linux the default is the Steam path; set `GameDir` if the game is elsewhere. It must point at the folder containing `DawnOfWar4.exe`:

```sh
~/.dotnet/dotnet build mod/BetterHotkeys/BetterHotkeys.csproj -c Release -p:GameDir="/path/to/DawnOfWar4"
```

The plugin is written to `mod/BetterHotkeys/bin/Release/net6.0/BetterHotkeys.dll`; copy it to `BepInEx/plugins/`. `tools/package_release.sh` builds the release zip and refuses to pack if the version in [Plugin.cs](mod/BetterHotkeys/Plugin.cs) and [BetterHotkeys.csproj](mod/BetterHotkeys/BetterHotkeys.csproj) differ.

## Test

The automated harness is written for Linux with Steam and Proton. Read [the test harness guide](mod/BetterHotkeys.Tests/README.md) before running it: it starts the game, swaps test builds into the running process, and backs up and restores the player's configuration.

```sh
tools/run_tests.sh
tools/run_tests.sh --keep smoke
tools/run_tests.sh --stop
```

Specs run in one shared mission and arena by default. Isolated specs live under `mod/BetterHotkeys.Tests/specs/isolated/`; run those explicitly. Results are under `mod/BetterHotkeys.Tests/results/`. The shared arena makes some default specs flaky; rerun a failure alone before treating it as a regression. The isolated specs are the stable gate.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Do not add game DLLs, generated BepInEx interop assemblies, game assets, or decompiled game code to the repository. The `research/` directory is local datamining and stays out of git and releases.

## License

MIT. See [LICENSE](LICENSE).
