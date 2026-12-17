# Contributing

*How to make a change to Better Hotkeys and leave the repository testable.*

Read the [player guide](mod/BetterHotkeys/README.md) for what the mod does and the [working agreement](.agents/conventions.md) for the code seams, traps and datamining rules. The [test harness guide](mod/BetterHotkeys.Tests/README.md) is the reference for specs.

## Setup

1. Install Dawn of War IV and the [BepInEx Pack for Dawn of War 4](https://www.nexusmods.com/warhammer40000dawnofwariv/mods/2), then start the game once. BepInEx needs to create `BepInEx/core` and the generated `BepInEx/interop` assemblies.
2. Install the .NET 8 SDK. The projects target `net6.0`.
3. Run `tools/run_tests.sh` only after reading [the test harness guide](mod/BetterHotkeys.Tests/README.md). It is a Linux/Steam/Proton script and it takes over the game process.

The mod build and the release command are in the [root README](README.md#build). On Windows the plugin builds; the automated harness has not been adapted for Windows. Changes that make the harness portable are welcome.

## Where to change what

| Area | Start here |
| --- | --- |
| Key parsing, profile format and dispatch | [Keys.cs](mod/BetterHotkeys/Keys.cs), [Bindings.cs](mod/BetterHotkeys/Bindings.cs), [Engine.cs](mod/BetterHotkeys/Engine.cs) |
| Game-owned action rebinding | [GameActions.cs](mod/BetterHotkeys/GameActions.cs), [GameKeys.cs](mod/BetterHotkeys/GameKeys.cs) |
| Editor UI and capture | [Editor.cs](mod/BetterHotkeys/Editor.cs) |
| Ability, repair and upgrade behavior | [Plugin.cs](mod/BetterHotkeys/Plugin.cs), [AutoRepair.cs](mod/BetterHotkeys/AutoRepair.cs), [UpgradePlans.cs](mod/BetterHotkeys/UpgradePlans.cs) |
| Test actions and checks | [Runner.cs](mod/BetterHotkeys.Tests/Runner.cs), then add a spec under [specs](mod/BetterHotkeys.Tests/specs) |

The [working agreement](.agents/conventions.md) owns the exact seams and the known traps. Follow it when touching the input engine, auto-cast, auto-repair, wargear slots or the editor.

## A change is ready when

- The player-facing behavior is covered by an in-game spec, or the gap is explained in [the test harness guide](mod/BetterHotkeys.Tests/README.md). New probe steps belong in the harness, never in the shipped plugin.
- The relevant specs pass. The isolated specs are the stable gate; some default specs are flaky in the shared arena. Rerun a default failure alone before blaming a change.
- The [player guide](mod/BetterHotkeys/README.md), [test harness guide](mod/BetterHotkeys.Tests/README.md) and [Nexus copy](mod/BetterHotkeys/nexus) match the behavior. Release notes for a release go in [changelog.txt](mod/BetterHotkeys/nexus/changelog.txt).
- The version in [Plugin.cs](mod/BetterHotkeys/Plugin.cs) matches [BetterHotkeys.csproj](mod/BetterHotkeys/BetterHotkeys.csproj).
- The change is committed in small, coherent slices without AI co-author trailers or generated credit.

## Boundaries

- Do not publish `research/`, decompiled game code, game assets or generated interop DLLs. The repository contains the mod's own source only.
- Do not change the player's profile or the harness's saved game files from a test. Tests use in-memory profiles and restore native bindings; see the [test harness guide](mod/BetterHotkeys.Tests/README.md).
- Do not claim official support, developer endorsement, or online/ranked permission. The multiplayer status is in the [player guide](mod/BetterHotkeys/README.md#support-and-online-play).
- Work on a branch and let the maintainer merge it. Push only a development branch, never master.

## License

MIT. See [LICENSE](LICENSE). Contributions are accepted under the MIT License.
