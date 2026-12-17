# Better Hotkeys in-game test harness

*Scripted in-game tests for hotkeys, mouse input and command behavior.*

A separate BepInEx plugin (`BetterHotkeys.Tests.dll`) that runs scripted test scenarios inside Dawn of War IV
and writes pass/fail results to a file. **It is never shipped with Better Hotkeys** and is never left installed:
the game loads it through the **test host** (`mod/BetterHotkeys.TestHost`, also never shipped), which
`tools/run_tests.sh` copies into `BepInEx/plugins` for a launch and deletes as soon as the game has loaded it.
Without a run request (`BepInEx/config/BetterHotkeys.Tests/run.json`) at start-up both do nothing.

**The test host** lets a rebuild go into the running game instead of a relaunch. BepInEx loads plugins only at
start-up, so the host loads `BetterHotkeys.dll` and `BetterHotkeys.Tests.dll` itself, as bytes from
`BepInEx/config/BetterHotkeys.Tests/host/`, into an `AssemblyLoadContext` per build (the same assembly names can
load again). When `host/generation` changes and the harness is idle, the host calls each plugin's `HostUnload`
(Harmony patches removed, the game's key bindings restored, the editor UI destroyed, injected keys released),
then loads the new builds. IL2CPP types register once per process, so hosted plugins add no MonoBehaviour: the
host's own `HostPump` calls their `HostTick` each frame. After each load the host checks that every Harmony
patch is applied once ("Patches: N methods, each patch once." in the log); run_tests.sh warns otherwise.

Better Hotkeys itself only gained these seams: `InternalsVisibleTo("BetterHotkeys.Tests")`, and
`Plugin.Hosted` / `HostTick` / `HostUnload`, which only the test host uses (BepInEx's normal load is unchanged).

## Usage

```sh
tools/run_tests.sh                       # every spec in specs/, one batch, one mission, then quit
tools/run_tests.sh smoke upgrade_plan    # some specs
tools/run_tests.sh --keep smoke          # leave the game running (harness idle) for the next call
tools/run_tests.sh --stop                # quit the harness game, restore everything
```

Results: `mod/BetterHotkeys.Tests/results/<time>/summary.txt` (human), `results.json` (every step: expected,
observed, timing), `LogOutput.log` (the BepInEx log of the run). The summary is also printed.

What the launcher does:

1. Refuses to do anything while a `DawnOfWar4.exe` runs without a live harness heartbeat
   (`BetterHotkeys.Tests/status.json`, rewritten every 2 s): that is the player's game. It never kills a process
   it didn't launch.
2. Builds Better Hotkeys, the harness and the test host. If its own harness game is running with the same dlls,
   it just drops a new request. If the mod or the harness changed, it puts the new builds in `host/` and waits
   (up to 60 s, usually 4 s) for the heartbeat to report them loaded: no relaunch. Only a changed test host (or a
   game started before the host existed) means quitting that game and relaunching.
3. On a launch: backs up `BepInEx/config/BetterHotkeys/` (profile.json, cards.json, conflicts.txt),
   `dow4.betterhotkeys.cfg` and `LogOutput.log`, checksums `Config/config.dat`, puts the builds in `host/`,
   installs the test host alone (`BetterHotkeys.dll` is taken out of `BepInEx/plugins` so BepInEx doesn't load
   the mod too), writes the request, runs `steam -applaunch 2272360`. Once the host is loaded, it leaves
   `BepInEx/plugins` and the latest `BetterHotkeys.dll` goes back.
4. Waits for `summary-<id>.txt`, copies the results, and (without `--keep`) lets the harness quit the game,
   then restores the backed-up files byte for byte and checks profile.json, the cfg and config.dat.

A full default run (every spec in `specs/`) is **one launch** and takes several minutes. With `--keep`,
later batches need no launch at all, only a fresh mission; rebuilds included.

## How it works

- **Starting a match**: in the main menu the harness calls the game's own
  `ILoadingManager.StartSingleplayerScenario(scenario, BattleSetup, difficulty, …)` (services from
  `KingArt.GameCore.ServiceLocator`), the call the skirmish lobby ends with. The `BattleSetup` comes from the
  scenario's own slots (`BattleSetup.InitFromBattleSlotsConfig`); the player slot gets the chosen faction and
  hero and no AI, the enemy slot a skirmish AI (switched off by the arena). Purely local: no lobby, no network.
  The start-up "press any key" screen is skipped by pressing Space. A new request leaves the current mission
  (`ApplicationDebugCommandProvider.BacKToMainMenu`) and starts a fresh one.
- **The arena, in memory**: Harmony postfixes on `ConfigService.TryGetScenarioConfig` / `TryGetBattlePlan`
  patch the objects the game loads for the test scenario (default `HiveCity_HighStratum_mp_2p_01`, "Enduring
  Citadel"): fog off, enemy AI off (scenario flag + the slot's
  `AiConfig`), enemy starting army and hero disabled, optional player upgrades without research. New
  scripting actions (`SpawnUnitScriptingActionConfig`, `SetResourceAmountScriptingActionConfig`,
  `ToggleGatherResourcesScriptingActionConfig`, or any raw game JSON with a `$type`) are built by the game's own
  deserializer (Newtonsoft with `KingArt.GameCore.Utils.JsonUtility.SerializerSettings`) and appended to the
  battle plan's `InstantActions`. `config.dat` is never touched. The edits are undone and redone for each request.
- **Batches**: every spec of a request runs in the same mission. The arena is the union of the specs' arenas
  (factions / AI / fog from the first spec), so each spec spawns its own units at its own `spot` and only sees
  own units inside it (`select`, `units`, `autocast` with `unit`). Each spec gets its own in-memory profile.
  `arena_default` (order 1) anchors the default batch on Adeptus Mechanicus; the three `build_menu_*` specs
  set another player faction, so they fail in that batch and must be run one at a time.
- **Keys and mouse buttons**: real Input System state events on the keyboard or mouse device (`StateEvent.From` +
  `InputSystem.QueueEvent`), so the game's input actions and the mod's `Keyboard.current` / `Mouse.current` polling
  both see them, as from a physical device. The game's background behaviour is set to `IgnoreFocus`, so the test
  steps need no window focus once a mission has loaded. The start-up screen is different: if the harness keeps
  repeating `Start-up screen: pressing Space` after a crash relaunch, focus the `DawnOfWar4` window once. Key
  names in specs use the profile format (`Chord.Parse`: layout characters such as `A` / `²`
  on your layout, Unity key names which are US physical positions, or mouse buttons `Mouse1`..`Mouse5`);
  `{ability-id}` or `pressAbility` takes the key the mod's current command card has for that ability (whatever the
  binding is). The log line `Pressing … -> physical …` shows what was injected. A spec can also bind one of the
  game's own actions directly with `nativeGameAction`; this changes the Input System binding, not the mod's
  `GameActionKeys`, and is restored before the next test and at the end of the run.
- **Profile**: each spec's `profile` (profile.json format) replaces `Engine.Profile` in memory; no `profile` =
  the mod's defaults. The player's profile.json is never read for a test, never written. `Debug.Verbose` is forced
  on in memory (`SaveOnConfigSet` off, so the cfg isn't saved).
- **Resources during a test**: `setResource` uses the game's resource commands (`Game.AddResource` /
  `RemoveResource`) and waits until the value is exact. Income is switched off at the start with a
  `ToggleGatherResources` action (`arena.income`).
- **Structures during a test**: `spawnStructure` uses the game's `Game.SpawnStructure` (finished, `LastPhase`).
  (Structures added to the battle plan's start actions crashed the game while loading, once: hence at runtime.)

### Known prerequisite: faction-gated upgrades

Some upgrades are offered by the squad but only start when a faction condition holds; the game then ignores the
request silently. Adeptus Mechanicus: the Skitarii Vanguard's Plasma Caliver option needs **Noosphere network
level 4 achieved** (`HasNoosphereNetworkLevelBeenAchieved`, Level 4, on the unit's slot option, not on the upgrade).
The level comes from network points of connected structures (HQ 3 points, Large Shield Generator 3, range 40;
the HQ's `RequiredPointsPerLevel` is 6, 10, 14, 18, 22, 27, 30, ...: level 4 at 18 points). No scenario or
battle-slot setting gives a starting level (checked: scenario/battle-plan configs, scripting actions), so
`upgrade_plan` spawns 8 Large Shield Generators in a chain south of the HQ and checks the level with a
**setup** step (`"setup": true`): if the arena can't provide it, the test ends as `SETUP FAILED (the arena, not the
mod)` instead of reporting a mod failure. Do the same for any other faction-gated upgrade (check the unit's
`UpgradeSlotData` conditions with `tools/dw.py`).

## Spec format

```jsonc
{
  "name": "upgrade_plan",
  "description": "…",
  "spot": [-176, 12, 25],                // x, y, radius: this test's units
  "timeoutSeconds": 180,
  "order": 50,                           // batch order (then name); tests that change slot-wide state go last
  "arena": {                             // merged with the other specs of the batch
    "playerFaction": "AdeptusMechanicus", "enemyFaction": "Necron",   // first spec decides
    "aiOff": true, "fogOff": true, "removeEnemyArmy": true, "removePlayerArmy": false,
    "ignoreUpgradeResearch": true,
    "spawns": [ { "unit": "unit_adm_skivanguard_radium_default", "slot": 1, "x": -176, "y": 12, "count": 2,
                  "spacing": 6, "stance": 2, "passive": false, "unaware": false } ],
    "resources": [ { "slot": 1, "type": "Requisition", "amount": 600, "adjust": "Set" } ],  // at mission start
    "income": [ { "slot": 1, "gather": false } ],
    "extraActions": [ { "$type": "KingArt.BattleLib.BattlePlan.…, KingArt.BattleLib.Public", … } ]
  },
  "profile": { "BuyUpgradePlan": "Ctrl+F8", "UpgradePlans": { … } },
  "steps": [ … ]
}
```

Known-walkable spots on Enduring Citadel: (2, 44), (-176, 12), (289, -156),
(166, 95), (-69, -86), (-152, -348), (147, -213). Player 1 HQ (22, 225), player 2 HQ (0, -265).

Steps (`"do"`):

| Step | Fields | |
|---|---|---|
| `wait` | `seconds` | |
| `note` | `text` | puts a message in the results |
| `select` | `unit` (id prefix), `count` (-1 all), `skip` | own units in the spot, by entity id, through the selection manager |
| `cursor` | `world` (`[x, y]` map coordinates) or `screen` (`[fx, fy]`), `focus`, `button` (`down`/`up`), `click`, `after` | moves the game's virtual pointer; with `click`, presses the left button there |
| `press` | `keys` (`"Ctrl+F8"`, `"Alt+{repair}"`, `"CapsLock+Digit1"`, `"Mouse4"`), `holdFrames`, `repeat`, `interval`, `after` | snapshots the state first (for `toggled`, `upgradePlan`, `log since press`); mouse buttons 1-5 are injected as real Input System mouse states |
| `nativeGameAction` | `action` (full path, e.g. `InGameCommands/Order_Slot_2`; enabled in the current context), `keys` (one plain key or mouse button), `after` | rebinds the game's own action directly, as the Controls menu would, without touching profile.json; restored before the next test and at run end |
| `pressAbility` | `pressAbility` (ability id), `modifiers` | the card's current key for it |
| `keyDown` / `keyUp` | `keys`, `frames` | injects a press or a release without the usual press/release cycle |
| `alternativeExecute` | `ability` (id), `after` | calls the selected HUD ability button's own `AlternativeExecute` (the right-click handler), not a key |
| `setResource` | `type`, `amount` | exact, during the battle |
| `spawnStructure` | `structure`, `at` ([[x, y], ...]), `slot`, `phase`, `direction` | finished structures, during the battle |
| `attack` | `unit` (enemy prefix), `target` (own structure prefix) | gives those enemies an explicit attack order on that structure |
| `setHealth` | `unit` (own structure prefix), `percent` | sets an own structure's health; the manual arenas use it to damage the HQ with the warriors passive |
| `move` | `unit` (own prefix), `to` `[x, y]`, `queued` | issues a real player move request through `Battle.RequestMove`, after selecting the units; the mod's manual-order hook is exercised |
| `snapshot` | `name` | remembers the selection and the log position (for `group sameAs`, `selectionIs`, `log since <name>`) |
| `profile` | `set` | merges keys into the in-memory profile |
| `profileFile` | `set` | writes `profile.json` on disk (the test profile plus these keys), for live reload |
| `dump` | `unit`, `max` | abilities (auto-cast) and upgrade slots (costs, availability) into the results |
| `editor` | `unit`, `slot`, `tab`, `faction`, `capture`, `click`, `setField`, `value`, `close`, `reopen`, `settle`, `contains`, `lacks` | drives the in-game editor without a mouse |
| `stats` | `kind`, `id`, `contains` | checks the editor's computed stats for an item |
| `screenshot` | `name` | writes `shot-<name>.png` into the test result folder |
| `assert` / `waitUntil` | `what` + fields below, `timeout`, `optional` | |

Any step can carry `"setup": true`: if it fails, the test stops there and is reported as a setup failure.

Checks (`"what"`): `uiText` (`contains`, `lacks`: the editor's currently drawn texts), `repairers` (every selected unit has a repair ability), `units` (`unit`, `min`/`equals`), `positions` (`unit` prefix: world x/y of own and enemy entities, `min` count), `order` (`unit` prefix, `equals`/`notEquals` current `UnitOrderType`), `health` (`unit`, `type`, `min`/`max` health ratio), `resource` (`type`, `equals`/`min`/`max`, `tolerance`),
`income` (`gather`, `maxNetIncome`), `selection` (`count`, `include`, `exclude`, `allOwn`: every own unit with
that prefix, minus `exclude`, is selected; `notNear`: `[x, y, radius]`, no selected unit within that map circle), `selectionIs` (`snapshot`), `autocast` (`ability` text, `on` or
`toggled`, `unit` or the selection), `upgrades` (`upgrade`, `perSquad` in selection order main first, `total`,
`state` any/installed/upgrading), `upgradePlan` (`unit`, `upgrade`, `plan`: the plan rule computed from the costs
and resources captured just before the last key press, compared with the new upgrades per squad and the
resources spent), `noosphere` (`min`, `max`, `slot`: Noosphere level achieved), `card` (`contains`, `lacks`: the engine's current card entries, with kind, slot, order, chord, blocked, owned, passive and the HUD badge's shown key), `log` (`contains`, `since` press/start/snapshot, `absent`), `group` (`group`, `count`, `sameAs`), `stance` (`equals`), `attackMoveMode` (`active`: the game's `UnitAttackMoveInputMode.IsAttackMoveActive()`), `gameAction` (`action`, `keys`, `absent`: the key chords an enabled game action has now), `research` (`research`, `state` started/locked/not started), `file` (`name` in the mod's config folder, `contains`). `autocast` also takes
`unchanged`; `log` takes `count` (at least that many lines). Key tokens: `{ability}` is the card's key for it, `{slot:Order_Slot_5}` the
game's own key for that slot. A test that starts with the game paused first closes the pause menu.

## Specs

The isolated specs live under `specs/isolated/` (the default run only reads `specs/*.json`): they spawn
builders, heroes or extra units that would change other specs' shared arena (`select_all_army`,
`box_select_builders`, ...). They are the stable gate. The default suite shares one arena and is flaky; rerun
a default failure alone before treating it as a regression.
Run them explicitly:

```sh
tools/run_tests.sh --keep mod/BetterHotkeys.Tests/specs/isolated/*.json
```

The manual arena specs live under `specs/manual/`. `manual/manual_ork_gretchin_autorepair` and
`manual/manual_ork_mekboy_autorepair` each spawn a remote Ork HQ with one repairer in enemy range, and two
Unaware, passive (DealNoDamage) Necron Warrior squads to the south. The two specs run in the same arena batch,
each with its own HQ, because only one unit can repair a building at a time. The Warriors are left without
orders and each spec damages its HQ with `setHealth`, so the repairer works with enemies in range without
the enemies chasing or killing it. Each spec checks the HQ health repairs, auto-cast at spawn, health, and
that a manual move stays in effect while the HQ is damaged; once the move finishes, auto-repair resumes. The
HQ health is the repair outcome; the game's own auto-cast can also start the repair, so the initial phase does
not require a driver log. The manual move phase verifies the driver holds and resumes. Each spec also checks
that the idle-builder hotkey skips the repairing repairer and construct-only Boyz, then leaves the game
running.
`manual/manual_admech_autorepair` is the same with an Adeptus Mechanicus HQ and a Cybernetica Datasmith; it
checks auto-repair, auto-cast and health. Run the Ork pair and/or the AdMech spec with `--keep`:

```sh
tools/run_tests.sh --keep mod/BetterHotkeys.Tests/specs/manual/manual_ork_gretchin_autorepair.json mod/BetterHotkeys.Tests/specs/manual/manual_ork_mekboy_autorepair.json
tools/run_tests.sh --keep mod/BetterHotkeys.Tests/specs/manual/manual_admech_autorepair.json
```

The table below highlights selected specs. Every `specs/*.json` is also run by default and carries its own `description`.

| Spec | Covers |
|---|---|
| `arena_default` | the default batch starts on Adeptus Mechanicus with the player's HQ (order 1 anchor) |
| `smoke` | match starts, a spawned Datasmith is selectable, Alt + its Repair key toggles Repair auto-cast |
| `upgrade_plan` | Noosphere level 4 (setup), 2 Vanguard squads, 90 requisition, no income, plan 3x Plasma Caliver (20 req + 2 power each): exactly 4 calivers, squad 1's 3 before squad 2's 1, nothing more without money, the rest once money is back |
| `upgrade_plan_unavailable` | without the Noosphere network (order 10, before `upgrade_plan`): the mod logs the Plasma Caliver as unavailable ("Requires Network Strength 4"), requests nothing, spends nothing |
| `select_all_army` | every own unit and hero selected, no Datasmith (builder) |
| `control_groups` | `Several` keeps B in group 1 when it joins group 2; group keys select the groups; `CapsLock` + 1 takes B out of group 1 |
| `slot_keys` | generic layout: Repair's slot on Ctrl+F9 fires it, the old key doesn't, Shift + key still fires |
| `ability_unit_overrides` | ability override, then a unit override that wins over it |
| `several_units` | `Single`: two Technoarcheologists, one servo-skull cast per press, the second press uses the other, selection kept |
| `shared_keys_conflicts` | a Shared key on Tab fires silently and switches the game's Tab off; unshared it warns; two buttons on one key go to `conflicts.txt` |
| `building_keys` | a building key selects the HQ |
| `deploy_reserve_key` | the deploy-reserve key reaches the mod (no reserve in skirmish) |
| `retreat_key` | the game's own retreat key retreats a squad (game-owned) |
| `buy_plan_key_on_game_key` | the plan key on U takes U from the game's wargear-menu action, reported |
| `live_reload` | `profile.json` edited on disk mid-battle is reloaded, its new key works (last: order 99) |
| `isolated/gretchin_autocast` | Ork Gretchin's pre-installed Repair gets Auto-cast at spawn (selected for the check) |
| `isolated/autocast_late` | enabling Auto-cast at spawn mid-battle reaches an unselected Ork Mekboy's Repair (periodic pass) without changing the selection, and Alt + its key turns it off; off by hand sticks |
| `isolated/autocast_right_click` | Auto-cast at spawn applied once; right-clicking the Mekboy's Repair button turns it off and the default does not turn it back on |
| `isolated/idle_builder_cycle` | the closest-idle-builder hotkey selects the repair-capable builder nearest the mouse pointer, then the next nearest, never the construct-only Shootaboy |
| `isolated/modifier_game_chord` | a game action rebound to Alt+Q cycles the selection without also firing the plain-Q Attack-Move (modifier guard) |
| `isolated/mouse_keys` | Mouse 1/2/3 set stances, Mouse 4 selects the closest idle builder, Mouse 5 retreats through a card ability; the game's Gameplay left/right/middle mouse actions are reported in `conflicts.txt` |
| `isolated/mouse_game_action` | Gameplay/SelectHq rebound to Mouse 4 selects the HQ |
| `isolated/mouse_editor_capture` | the editor's key capture records a mouse button (Mouse 4) |
| `isolated/mouse_attack_move` | the game's own Attack Move hotkey (`InGameCommands/Order_Slot_2`) already on Mouse 4: the card stays game-owned, the editor shows Mouse 4, and the game receives the key |
| `isolated/wargear_menu_keys` | Chronomancer and Wraiths with shared card/wargear keys: Wraiths' 7 `Wargear_Slot` buttons (repeated options included), no cross-map blocking, the HUD badges showing the engine's key, and the editor's matching menu grid |
| `manual/manual_ork_gretchin_autorepair` | remote arena: a new Ork HQ, Gretchin in enemy range, 20 Unaware passive Necron Warriors left without orders, HQ damaged by `setHealth`; checks the HQ health repairs, auto-cast, health, a manual move being respected, that the driver resumes after the move, and the idle-builder hotkey; runs in the same arena as the Mekboy spec |
| `manual/manual_ork_mekboy_autorepair` | same remote arena with a Mekboy and its own Ork HQ; checks the HQ health repairs, auto-cast, health, manual move respect, resumed driver and the idle-builder hotkey; runs in the same arena as the Gretchin spec |
| `manual/manual_admech_autorepair` | remote AdMech arena: a new AdMech HQ, Cybernetica Datasmith in enemy range, 20 Unaware Necron Warriors left without orders, HQ damaged by `setHealth`; checks auto-repair, auto-cast at spawn and health; leaves the game running |
| `locale_zh_hant` | UiLanguage 繁體中文 shows the editor's own labels in Traditional Chinese |

Not covered: deploying a reserve unit (only the key path is). Skirmish has no reserve: the HQ's reserve production offers no options and
skirmish units carry no reservable data (reserves come with Crusade modifiers and Last Stand), so the local
arena can't put a unit in reserve without writing the reserve simulation directly. Online and ranked sessions are
not tested and are not supported; the harness starts a local mission. Windows-run harnesses are not covered.
