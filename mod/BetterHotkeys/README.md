# Better Hotkeys (Dawn of War IV)

*Runtime hotkey remapping, command control and an in-game editor for Dawn of War IV.*

A BepInEx 6 (IL2CPP) mod that brings StarCraft II-style hotkeys to Dawn of War IV: one generic layout,
with an override for any unit and any ability.

Selection and order actions go through the game's own HUD objects and commands (selection manager,
command-card buttons, `Battle.Request…`), so the game receives the same commands a click or a normal
hotkey would send. Auto-cast defaults and the repair auto-cast driver use the game's ability system
directly and are local, so they apply without changing the selection. It is an unofficial mod: no developer
support or endorsement, and online or ranked use is unsupported. Try it in skirmish first, and read
[Support and online play](#support-and-online-play).

## Support and online play

The mod is not supported or endorsed by PLAION or KING Art. No public permission has been announced for using
mods in multiplayer or ranked play, and the game's [EULA](https://store.steampowered.com/eula/2272360_eula_0?eulaLang=english)
and the developer's anti-cheat enforcement still apply. The developer has issued bans and removed leaderboard entries for cheating
([Hotfix 1.0.5](https://www.deepsilver.com/games/dawn-of-war-iv/news/hotfix-update-105)).

The mod uses the game's normal command path, but that is a technical fact, not permission. The automation
features (auto-cast defaults, auto-repair, multicast and quick-cast) can be treated as macros, and any
third-party tool can be treated as a cheat utility. Treat online and ranked use as unsupported and at your
own risk. For any official use, get written permission from the publisher and developer. This is not legal
advice.

## Features

| Feature | Status |
|---|---|
| **Select closest idle builder** hotkey (default `Backquote`, the `²` key on AZERTY): **one idle builder per press**, the one nearest the mouse pointer first and the next nearest on the following press. A builder is idle when it is not constructing or repairing; moving alone does not make it busy. Only repair-capable builders are picked by default (Orks: Gretchin and Mekboy, never a construct-only Boyz squad); the `Builders` setting includes construct-only builders. | ✅ v0.1, cursor priority and nearest-first cycling in v0.9.4, idle definition and repair-capable-only default in v0.9.6; **auto-tested** (`idle_builder_cycle`, `manual/manual_ork_gretchin_autorepair`, `manual/manual_ork_mekboy_autorepair`) |
| **Auto-cast by default**: abilities matching a list (default: reinforcement) start with auto-cast on. The default is applied once to every owned squad as soon as its ability exists, even one that was never selected, through the ability system itself rather than by selecting the squad; a failed request is retried. The ability state is local and never changes your selection. It is an initial state, not enforced on: **turning it off by hand sticks** (Alt + key, or right-click). | ✅ v0.1 (reinforce tested), generalized in v0.4; all owned squads and selection-free application in v0.9.4; one-shot application fixed in v0.9.9; **auto-tested** (`gretchin_autocast`, `autocast_late`, `autocast_right_click`) |
| **Auto-repair** (v0.9.5, combat priority v0.9.7): when a repair unit's Repair is auto-cast and a nearby own building is damaged, the mod adds a UseAbility order for that unit. It takes priority over automatic shooting, so the unit keeps repairing even when enemies are in range. Manual moves, attacks and attack-moves are respected: the unit finishes them and then auto-repair resumes. The game's own auto-cast turned the button on without starting the repair. Turn auto-cast off to stop it; a manual target still works. | ✅ v0.9.5, combat priority v0.9.7; tested with the Ork Gretchin and Mekboy and the Adeptus Mechanicus Datasmith (`manual/manual_ork_gretchin_autorepair`, `manual/manual_ork_mekboy_autorepair`, `manual/manual_admech_autorepair`) |
| **Traditional Chinese editor UI**: `UiLanguage` = `Auto` (the game's text language) / `English` / `繁體中文`. The editor's own labels and section headings are translated; the game's own names, descriptions and tooltips always follow the game. Some data-driven stat lines still mix English values with the translated headings. | ✅ v0.9.3 first pass; **native speaker validation welcome**; **auto-tested** (`locale_zh_hant`) |
| **[modifier] + [ability hotkey] toggles that ability's auto-cast** (default modifier `Alt`), on every selected squad that has the ability | ✅ v0.4, tested on unit reinforce (Alt+D); on hero wargear abilities (v0.5) and upgrade-granted ones (v0.6, Alt+A on the Datasmith's Repair). **Auto-tested** (`smoke` spec) |
| **Hero / wargear abilities** handled like card abilities: overrides, shift-queue, auto-cast toggle | ✅ v0.5 |
| **Upgrade-granted card abilities** (e.g. the Datasmith's Repair) handled the same way; their auto-cast state is read from the game's own ability actor | ✅ v0.6, tested (Datasmith Repair) |
| **Live reload** of `profile.json` | ✅ v0.6, **auto-tested** (`live_reload`: the file is edited on disk mid-battle, the new key works) |
| **Generic command-card layout**: set the key of each slot (`Order_Slot_0..14`, `Wargear_Slot_0..9`) | ✅ v0.4, **auto-tested** (`slot_keys`: the new key fires the slot, the old one no longer does) |
| **Per-ability override**: a key for one ability on every unit | ✅ v0.4, **auto-tested** (`ability_unit_overrides`) |
| **Per-unit override**: a key for one ability on one unit | ✅ v0.4, **auto-tested** (`ability_unit_overrides`: it wins over the ability override) |
| **Shift + hotkey queues** the order instead of being swallowed | ✅ v0.4, **auto-tested** that Shift + key still fires (`slot_keys`); the queue itself is the game's |
| **Conflict warnings** with the priority rules below, logged and written to `conflicts.txt`; the editor marks clashing keys red on the shown card (orders, stances, wargear, build menu, production, research) and lists them | ✅ v0.8, **auto-tested** (`shared_keys_conflicts`, `editor_look`) |
| Quick-cast (cast at the cursor on key press, no confirm click), selectable by default + override per unit/ability | ✅ v0.7, selection **auto-tested** (`quickcast_selection` spec: Repair and a hero ability with the pointer on empty ground, on another squad and over the HUD, then the player's next click; the selection never changes). The verbose log records the selection around every quick cast (`SELECTION CHANGED` if it ever does) |
| Ability multicast: all units or the closest unit (hold the key to keep casting with the next one) | ✅ v0.8, Single **auto-tested** (`several_units`), Closest **auto-tested** (`multicast_closest`: the squad 6.1 m from the target casts, not the one 9.2 m away); hold-to-repeat and All untested. The mod catches the ability command where the game queues it |
| **Modifiers on any hotkey**: every binding, the game's own global ones included, can be a chord (`Ctrl+Shift+X`), and the modifier keys themselves (queue = Shift, auto-cast toggle = Alt, add-to-selection...) can be rebound | ✅ v0.7, game-key rebinds **auto-tested** (`game_key_rebind` spec: a plain key and a chord; fixed in v0.8, before that any `GameActionKeys` entry stopped all game-key rebinds). Modifier rebinds (`QueueModifier`, `AddToSelectionModifier`) untested |
| **Mouse buttons as keys**: Mouse 1-5 (left, right, middle, back, forward) can be used in any mod binding, chord or game-action rebind, and in the modifier settings. The editor captures them and `profile.json` uses `Mouse1`..`Mouse5`. The mod reads the game's own mouse bindings for key handling, conflicts and rebinding. Mouse 1-3 are also the game's select/order/camera clicks, so assigning one to a mod key shadows that game action while the key is set (reported in `conflicts.txt`; card overrides also show it in the editor); Mouse 4-5 are the side buttons. A game hotkey the player bound to a mouse button before installing the mod (for example Attack Move on Mouse 4) is read, shown in the editor and left to the game; it is not swallowed. | ✅ v0.9.10, **auto-tested** (`mouse_keys`, `mouse_game_action`, `mouse_editor_capture`, `mouse_attack_move`) |
| **Shared keys without conflict**: one key bound to several things that can never fire together (abilities of different units, a unit ability and a building action...) is accepted silently. A key shared with a global hotkey can be marked *shared*: the selected unit's button takes it when it has one, otherwise the global action runs. | ✅ v0.7, **auto-tested** (`shared_keys_conflicts`: a Shared key fires silently, unshared it warns) |
| **Select all army** hotkey (every combat unit, builders excluded) | ✅ v0.7, **auto-tested** (`select_all_army` spec; `SelectAllArmy`, unbound) |
| **Control groups**: a setting to let a unit be in several groups at once, and a *remove from group* modifier ([modifier] + group key takes the selected units out of that group; the game has no such key). Control groups are local selection state (`ISelectionManager.AssignSelectedEntitiesToGroup` / `ClearGroup`), so nothing extra is sent to other players. Confirmed in game: today, adding a unit to a group removes it from its old one. | ✅ v0.7, **auto-tested** (`control_groups` spec; `ControlGroupMode`, `RemoveFromGroupModifier`, unbound) |
| Hotkeyable buildings (a key per building type) | ✅ v0.7, **auto-tested** (`building_keys`, `Buildings`) |
| **A key per stance** (the game only toggles): Aggressive, Defensive, Hold position. The key clicks the HUD stance panel's own button (its `Execute`), which sends the game's stance command for the selection | ✅ v0.8, **auto-tested** (`stance_keys` spec: each key sets that stance, read back from the game's unit state; pressing it again doesn't toggle). `StanceAggressive`, `StanceDefensive`, `StanceHold`, unbound |
| Deploy first reserve unit hotkey | 🧪 v0.7, key path auto-tested (`deploy_reserve_key`); the deployment itself untested (skirmish has no reserve) |
| **Upgrade plans on one hotkey**: pre-select a unit's upgrades in the mod (e.g. Skitarii Vanguard: 3× plasma culverin, no model upgrade); in game, one key buys the planned upgrades on the selected squads, as many as resources and free slots allow. It finishes one squad's plan before starting the next. The key has no default: the player assigns it (so it never collides with the game's upgrade-menu key unless they choose to). Uses the game's own upgrade command (`Battle.RequestStartUpgrade`), the same one a click sends. A plan can also hold **building research**, started at the building that offers it with the game's `Battle.RequestStartResearch`. Research costs only time; a research whose prerequisite isn't met yet (Noosphere network level, an earlier research, HQ tier) is skipped and logged, and the rest of the plan goes on: press again once it's unlocked. Every variant of a unit (weapon or upgrade variants) shares one plan. Options the game refuses (locked, e.g. by noosphere level) are skipped and logged, never paid for. | ✅ v0.7, **auto-tested** (`upgrade_plan`, `upgrade_plan_unavailable`, `research_plan` specs; `UpgradePlans`, `BuyUpgradePlan`). `research_plan` covers a research locked by a prerequisite (Battle Codifier II before I) being skipped while the rest starts |
| In-game editor window (SC2-style: pick a unit, see its command card, click an ability, press a key or mouse button). Built in uGUI from the game's own assets: **the true icons are required** (each ability/upgrade names its icon, e.g. `AbilityIcon`, resolved through the game's `SpriteAtlas.GetSprite`), plus the HUD's slot, frame and panel sprites, ideally the game's own `UnitSkill`/`UnitCard` prefabs. Nothing is redistributed: the mod loads them from the installed game at runtime. | ✅ v0.8, open with **Ctrl+Shift+F10** (`Editor.OpenKey` in `dow4.betterhotkeys.cfg`). The card copies the HUD panel's layout (orders, wargear, stances, attach) with the game's sprites, icons and translated names; screenshots checked by the `editor_look` spec. The game's prefabs are not instantiated (rebuilt from their measured layout) |
| Reliable retreat: the retreat hotkey sometimes doesn't register, and retreating units take poor paths | ✅ input side **auto-tested** (`retreat_key`: the game's own key retreats the squad); pathing is the game's simulation |
| **Necron resurrection galleries**: the resurrection choice defaults to Necron Warriors, and the choice can be made while the gallery is still being built. Multiplayer-safe only through the game's own choice command: if the game refuses it during construction, the mod remembers the choice and sends it the moment the building completes (what a player clicking at that moment would send). | 📋 backlog |
| **Game data with exact numbers** in the editor (damage per minute per target type, AP, ranges, costs, ability, upgrade and research effects, hidden modifiers) taken from the game's own data. Local UI only, nothing is sent. | ✅ **auto-tested** (`stats`) |

## Key priority and conflicts

While a unit is selected, when several bindings want the same key, the strongest wins:

1. **Unit override**: `Units[unit][ability].Key`
2. **Ability override**: `Abilities[ability].Key` (every unit)
3. **Global game hotkey**: actions in the game's `Gameplay`, `UI` and `Camera` input maps (Select HQ,
   control groups, stratagems, camera keys...) plus this mod's global keys
4. **Generic card slot**: `GenericUnitLayout[slot]`, or else the key set in the game's Controls menu

Consequences, all reported as warnings:

- Two buttons on one card resolve to the same key: the stronger one keeps it (same tier: the lower slot).
  The other has no working key.
- A generic slot key that is also a global hotkey: the global hotkey wins, so the ability has no working key
  until you give it an override.
- An override that uses a global hotkey's key: the override wins, and that global hotkey is switched off
  only while that unit is the main selection.
- **Shared** keys (`Shared: true` on an ability / unit setting, or the key listed in `SharedKeys`): a card
  button may use a global hotkey's key without a warning. It takes the key while it is on the card (the
  global action is switched off meanwhile); with no such button on the card the global action runs.
  Keys of different units never conflict (the check is per card), so sharing a key between unit abilities,
  or between a unit ability and a building action, needs nothing.
- A chord that already contains the auto-cast toggle modifier (e.g. `Alt+G` with modifier `Alt`): that
  ability's auto-cast can't be toggled from the keyboard.

The warnings go to `BepInEx/LogOutput.log` and to `BepInEx/config/BetterHotkeys/conflicts.txt`. The file is
rewritten at each game start and filled as you select units.

## Auto-cast toggle

Press the ability's hotkey with the toggle modifier held (default `Alt`). Auto-cast flips for every selected
squad that has that ability. All of them take the new state of the main selection. Abilities that can't
auto-cast behave as a normal press (v0.7: before, the press was swallowed). Set `AutoCastToggleModifier` to `"Ctrl"`, `"Shift"` or `""` (off). `Shift` is a
poor choice because Shift also queues orders.

## Auto-cast at spawn

`AutoCastByDefault` (the editor's *Auto-cast at spawn* setting, per ability or per unit) is applied once to
every owned squad as soon as its ability actor exists, whether or not its card has ever been shown and whether or
not the squad is selected. The mod sets the game's own local ability auto-cast state directly and never changes
your selection. A request the game wasn't ready for is retried. The setting is an initial state, not a standing
rule: turning auto-cast off by hand (`Alt` + the ability's key, or right-clicking the ability button) sticks,
and the default does not turn it back on. The real state is read from the game's ability actor, so the editor and
the HUD agree.

## Shift-queue

A hotkey without Shift in its chord still fires when Shift is held, and the game treats Shift as "queue
this order". A chord that includes Shift (`Shift+G`) needs Shift and can't be queued that way. With
`QueueModifier` set, the same holds for that modifier instead of Shift.

## Who fires a card button (v0.7)

A card button whose key is still the game's own key for its slot is left to the game: its own input action
fires it, exactly as without the mod (shown as `(game)` in the verbose card log). The mod only fires the
buttons it re-keyed (overrides, `GenericUnitLayout`), and the auto-cast toggle.

## Retreat

Investigation (v0.7). **Input path**: before v0.7 the mod suppressed the game's handler of every card button
and re-fired it itself. Any press its own matcher refused was lost: a stray Ctrl or Alt held, the auto-cast
toggle modifier held on a button that can't auto-cast (retreat), or the first key press right after a
selection change, when the mod's card was still the previous unit's. v0.7 leaves unremapped keys to the
game, rebuilds the card as soon as the main selection changes, and never swallows a press on a button that
can't auto-cast. If retreat still misses, the log shows `Game key -> ...retreat...` for every press the game
delivered; no such line means the game's own input action didn't fire. **Pathing**: retreat is a simulation
ability (`AbilityType.Retreat`); the destination and the path are chosen by the simulation's
`RetreatSystem` (threat-aware retreat target finder, navigation). The client only sends "retreat"; there is
nothing a client order could change without sending something a click can't, so this is out of scope.

## Quick-cast and several units

- **Quick-cast** (`QuickCast`, default `false`; per ability / unit `QuickCast: true|false`): after the
  ability's hotkey opens the game's targeting mode, the mod sends that mode's own left click (press, then
  release) a couple of frames later, at the cursor. Same path and data as your confirm click. Works for
  ability targeting (`AbilityTargetInputMode`), position abilities (`AbilityTargetPositionInputMode`, jump
  packs) and aid (repair / heal) targeting. Instant abilities are unaffected.
- **Ability multicast** (`SeveralUnits`: `All` (default) / `Closest`, also `Single` / `Default` in the file;
  per ability / unit too): when several selected squads have the pressed ability. The game's ability command
  names no caster, the simulation uses your selection. `All` makes every ready squad cast; `Closest` makes
  the ready squad nearest the target cast (an untargeted ability: the next ready one, in turn); `Single`
  makes the next ready squad cast, in turn. The mod wraps the
  game's own command in `RequestSelect(caster)` … `RequestSelect(your selection)`, as you would by clicking
  one squad, casting and re-selecting. What you see selected doesn't change. Holding the key with `Closest` / `Single`
  re-casts with the next squad every `SingleCastRepeatSeconds` (needs quick-cast for targeted abilities).
  Applies to mouse-clicked buttons too. `Default` leaves the game's behaviour alone.

## Control groups

- `ControlGroupMode`: `"One"` (game) or `"Several"`: assigning units to a group keeps them in their other
  groups. The HUD's group badges may only show one group per unit.
- `RemoveFromGroupModifier` (unbound): hold it and press a group key (select, create, append or the
  double-tap focus): the selected units leave that group instead. Pick a modifier the game doesn't use on
  group keys (e.g. `Alt` if you moved the auto-cast toggle, or a key such as `CapsLock`).

## In-game editor

`Ctrl+Shift+F10`, in battle or in the menus (`Editor.OpenKey` in `dow4.betterhotkeys.cfg`; not Ctrl+F*n*, which many Linux
desktops such as XFCE keep for switching workspaces, so the game never sees it). Esc closes it. While it is open, the
game's input maps except UI are off (clicks and keys don't reach the battle), but **the battle keeps running**.
It opens on the *Global* tab (in battle, the selected unit is already picked in *Units & buildings*).
*Units & buildings*: every unit and building of every faction, read from the game's own data, in collapsible faction
sections (in battle, the selected unit is picked and its faction opened). Names, roles and descriptions are the game's
own translated texts, read from its text table (no hook). Variants of one base unit (weapon or upgrade variants) are
one entry, named as in game, and share their settings and plan. The card is built from the unit's
data (order grid, then abilities of pre-installed upgrades); once the mod has seen that unit's card in a
battle, the exact HUD layout is used instead (remembered in `BetterHotkeys/cards.json`). Same window and
code in the menus and in battle. Pick a unit, click a button of its card, then set its key ("Only this unit" / "Every unit with it"), quick-cast,
several-units mode, auto-cast at spawn, shared. The card copies the game's HUD panel: orders row, *Wargear* row (granted
abilities, then planned upgrades faded with their place in the plan), stance column and attach button (their keys are
the game's own `InGameCommands`, rebindable here). Each planned upgrade sits in the slot that offers it, as in game,
and shows the key its ability will get: the game puts a bought upgrade's ability in the next free ability slot, so the
key depends on the buying order, unless the ability has a key of its own (set it in the upgrade's panel, e.g. the
Chronomancer's Chronometron always on `C`). Slots the HUD hides (an attach buff, like the Time Splitter Mantle) are
hidden here too; a double slot (two picks from the same options) shows as two.
Below the card, the *Wargear* menu as the game lays it out: one `Wargear_Slot` button per option of each game
upgrade slot, each with that button's key, then the slot row with the plan in it (it scrolls when it is long).
A double slot offers its options once across its two columns; separate slots that offer the same options each
get their own buttons (Canoptek Wraiths: 7 buttons, the same Particle Caster/Beamer repeated).
Each faction has a *Build Menu* entry at the top of its list:
the structures its builders offer in the game's 5 × 2 grid, with the build menu's keys (Necrons and Space Marines
build without a builder, from the build menu key: their page lists the same structures). A building shows its
orders row, then its *Upgrades* (a power node's generators...), *Production* and *Research* panels with their keys.
The map's requisition point is listed under each faction with that faction's upgrade (Protocol Relay, Sensorium...).
Tiers of one building upgrade (Sensorium I → III, Tomb Citadel II → IV) are one place with one key: the game shows the
next tier in the same spot once the previous one is done, so they can't be planned. Upgrades that only share a name
(a power node's three generators) stay separate and plannable (test `building_upgrade_chain`).

A build menu item can have its own key for that faction's menu (Gauss Pylon on F wherever it sits): it fires the item
as its slot key does (placement starts), and the slot key no longer fires that item (test `build_menu_item_key`).

Clicking a wargear option adds it to the plan, clicking a planned item takes it out, and clicking a building's
upgrade or research adds it or takes it out. Every click also opens the item in the right panel.

**The right panel has one layout**: whatever is selected (a card button, a stance, a wargear option, production,
research, the build menu, a planned upgrade), the same rows sit in the same place: two key boxes, Cast mode, Auto-cast,
Ability multicast, then Reset. The left key box is for this unit (or building) only; the right one is the slot's key on
every unit (the generic layout, first read from the game's Controls menu), struck through when the left one is set.
Rows that don't apply are greyed. A wargear option is the upgrade: its keys buy it from the open wargear menu (this unit
only; the menu slot's key on every unit). A planned item on the card is the ability it unlocks: its key for this unit,
the generic key of the card slot it lands in, and its Cast mode / Auto-cast (when it can auto-cast) / multicast
(test `wargear_option_key`). A building's slots are the game's Structure Hotkeys: its "every building" box and the Global tab's row are one
setting. The game's Controls menu swaps two names (it calls the rally point's slot "Demolish"); the editor names them
as the HUD uses them. Clear in a key capture leaves a game action with no key; "Game key" gives the game's back
(test `structure_keys`). The Global tab also lists a mod hotkey on a default unit card key (Retreat and
Buy upgrade plan on F) as a conflict. In battle, the HUD's key badges show the key each button really has: the mod's
key where it isn't the game's (per unit, per building, default card, build menu item), none where the key does nothing
for that button, and the game's own text again once the key is the game's (tests `hud_badges`, `build_menu_item_key`).
A key shared between `InGameCommands` (card) and `InGameCommandsWargear` (wargear menu) is not a conflict: the game
uses separate action maps. Wargear-row ability badges show the slot action's key even when the game draws its own
ability key there (test `wargear_menu_keys`).
The tooltip comes last, so its height
never moves the fields (tests `panel_layout`, `passive_and_unlockable_abilities`).

**Passive abilities get no key**: an ability the game data marks passive or hidden (Self-Repair Mechanisms,
Autodivinator, Cantic Thrallnet) shows no key on the card or in the plan, as in the game's HUD.

**Production keys per building**: a production slot's key is the game's (the same slot on every building). The
production slot's panel also has *Hotkey at <building> only*: a key for that unit at that building alone (stored as a
unit override, `Units.<building>.<unit>.Key`). With the building selected, the mod presses that production button
(what a click does); the slot's own key then no longer produces that unit there. Other buildings keep the slot's key.

**One entry per building**: a building upgraded in place is listed once: the Necrons' Tomb Citadel I-IV, two-tier
production buildings, the requisition point with the faction's listening post (Protocol Relay, Auspex Shrine...,
all its upgrades together) and the power node with its generator. Keys and plans set there apply to every form
(test `building_tiers`).

**Character slot**: a faction's HQ produces the one character picked before the battle, in the first production
slot. The editor shows one *Character* slot there (the first character's icon); a key set on it applies to every
character, so the other production slots line up with the game's.

**Build menus and production, checked in battle**: the editor's faction build menu is the game's global construction
options that aren't hidden, in their display order (no HQ, no power generator). In battle, the mod compares the
game's own build menu (the faction's, a selected builder's) and a building's production slots with the editor's, and
logs `Editor build menu differs` / `Editor production differs` when they don't match. Menus keep the game's list
order (a builder's own order; a faction menu's by option id), not DisplayOrder, and are also checked against the HUD's
own slots (`Editor build menu matches the HUD`) (tests `structure_keys`, `build_menu_necron`,
`build_menu_spacemarine`, `card_guard`).

**The editor reopens where it was**: the first time in a game session it opens on Global with the selected unit ready
in the Units tab; after that it keeps its tab, unit, selected slot and scroll positions (test `editor_reopen`).

**Weapon slots**: a hero's pre-installed weapon (the Chronomancer's staff, the Technoarcheologist's) sits in the
first skill slot with no key, as in the game's HUD; that slot's key does nothing for the hero and the abilities start
at the next slot. Wargear bought in a battle (three Plasma Calivers on Vanguards) is never taken for the unit's own
card from `cards.json`. A guard compares each card the HUD builds with the editor's and logs
`Editor card differs from the game's HUD` when they don't match (test `card_guard`).

**Up to three upgrade plans per unit** (and per building), each bought with its own key: *Plan 1 · 2 · 3* tabs in
the Wargear title bar (and under a building's research) pick the plan shown and edited; a dot marks a plan with
items. Set the keys in *Global* → Buy upgrade plan / 2 / 3 (unbound by default).

**Tooltips**: the right panel ends with the tooltip of what is shown (the unit when no button is picked, the card
button's ability, the upgrade, research, produced unit or structure): the game's own text, then its game data,
including what the game's tooltip leaves out: armor, invulnerability save, vision and ranges, upkeep, model health
and speeds, each weapon's damage (per minute), armor penetration and ranges, ability cooldowns and blocking time,
upgrade time and cost, research duration. Read from the game's data at runtime, nothing changed.

**Game data** (under the tooltip), in sections:

- *Unit*: health per model × models, armor and invulnerable save, target type, speeds (run, in combat, charge,
  turn), vision and ranges, cost and build time (and where it's built), upkeep, population, forced retreat.
  Buildings: health, armor, vision, cost.
- *Weapons (per squad, before armor)*: damage per minute against each target type (light infantry … structures,
  grouped when equal; "all targets" when the same), per model and how (damage × shots every N s), AP, range, the
  moving and shooting-into-melee multipliers, area, invulnerable-save piercing, and what a hit does (Radium: −1 armor
  on the target for 5 s, doesn't stack). Grenade launchers that pick a projectile by target type (frag against
  infantry, krak against vehicles) are counted per type. Flamers show their area damage and cone. The game's own
  damage rating is shown as a cross-check. Armor: each point above the weapon's AP removes 8% (10% always gets
  through).
- *Wargear weapons (per model)*: the weapons each wargear upgrade gives.
- *Hidden modifiers*: retreat damage reduction, veterancy per level, armour of contempt, when the first model dies.
- Abilities: cooldown, charges, duration, radius, range, the time the unit is busy, damage per hit against each
  target type, and their effects with numbers ("+0.1 invulnerability", "−95% firing rate on the target for 5 s").
  Upgrades: cost, time, weapons, effects, abilities given. Research: time and effects ("+25% all damage · necron
  warrior").

*Show all game data* lists every raw value read, for anything the curated view leaves out. Values are the base
data: the game's own global multipliers (moving, shooting into melee) are noted where they apply; a research or
buff stacks on top of them.

*Global*, right, at the top: the **default unit card**: the HUD card with no unit, to set the keys every unit uses
(orders row: retreat, reinforce, attack move, halt, melee / ranged; the five ability slots; the stance column; attach)
unless a unit or an ability sets its own. Slot keys go to `GenericUnitLayout`, the stances to the stance keys, melee /
ranged and attach to the game's own actions (`GameActionKeys`). A unit's card shows the same stance keys.

*Global*, left: **every hotkey of the game's own Controls menu**, under the game's names and groups (Game, Unit
Hotkeys, Wargear, Structure, Build Menu, Reserve, UI, Camera), so every key can be set in one place. Debug actions,
mouse axes and UI plumbing are left out, a modifier the game repeats in several groups is listed once, and numbered
families are in order. A row shows the game's key, or the mod's key in gold; clicking it captures a new key (a
modifier for modifier actions), "Game key" gives the game's back. The mod's key goes to `GameActionKeys` (the queue
modifier to `QueueModifier`), applied while the game runs and kept out of the game's own saved keys. The game's keys
are saved in `profile.json` (`GameKeys`) the first time the mod sees them in a battle, with the mod's rebinds taken
out; "Re-read the game's keys" refreshes that after a change in the game's Controls menu. Actions bound to several
keys at once (W A S D style) are shown but changed in the game's menu.
*Global*, right: the key conflicts first (short lines; click one to jump to the hotkey, marked in the list, whose
name and key are red), then the mod's own hotkeys and modifiers, buildings (select one in game, then "Add key"),
defaults. Group headers count their conflicts and changed keys. The lists keep their scroll position after a change.
Every change is saved to `profile.json` at once and applied to the game in a few milliseconds.

*Defaults* → **Keyboard layout**: `Auto` (the system's), `QWERTY`, `AZERTY` or `QWERTZ`. Keys are shown and saved as
printed on that layout (`A` on an AZERTY keyboard is the key QWERTY calls `Q`); switching keeps every binding on the
same physical key. *Editor language* switches the mod's own texts between `Auto` (the game's language), `English`
and `繁體中文`. *Idle builder hotkey* and *Idle builders selected* hold the nearest-first one-at-a-time and
repair-capable-only defaults described above.

## Configuration

`BepInEx/config/BetterHotkeys/profile.json` is created on first start. **Edits apply live**: save the file
and the mod reloads it within a second, even mid-battle. A new mod version (`BetterHotkeys.dll`) needs a game
restart, because BepInEx loads plugins only at startup.
Example:

```json
{
  "AutoCastToggleModifier": "Alt",
  "SelectIdleBuilders": "²",
  "GenericUnitLayout": {
    "Order_Slot_0": "Q", "Order_Slot_1": "W", "Order_Slot_2": "E", "Order_Slot_3": "R"
  },
  "AutoCastByDefault": [ "_reinforcement" ],
  "Abilities": {
    "abi_spm_general_unit_reinforcement": { "Key": "V" }
  },
  "Units": {
    "unit_spm_tactical_squad": {
      "abi_spm_frag_grenade": { "Key": "G", "AutoCastByDefault": false }
    }
  }
}
```

All fields (every hotkey of the mod ships unbound except `SelectIdleBuilders`):

| Field | Default | Meaning |
|---|---|---|
| `AutoCastToggleModifier` | `"Alt"` | modifier + ability key toggles auto-cast; `""` off |
| `QueueModifier` | `""` (game: Shift) | rebinds the game's `QueueOrder` action (e.g. `"Ctrl"`) |
| `AddToSelectionModifier` | `""` (game) | rebinds the game's `Control` selection action |
| `StanceAggressive`, `StanceDefensive`, `StanceHold` | `""` | a key per stance (the stance panel's buttons) |
| `GameActionKeys` | `{}` | `{ "Map/Action": "Ctrl+H" }` rebinds any game action, chords allowed (up to 2 modifiers). Set from the editor's *Global* tab, or by hand (names: the `Game input actions` log line) |
| `GameKeys` | `{}` | the game's own keys, saved by the mod the first time it sees them (reference only; the editor's "Re-read the game's keys" refreshes it) |
| `SharedKeys` | `[]` | keys card buttons may share with global hotkeys silently |
| `BuyUpgradePlan2`, `BuyUpgradePlan3`, `UpgradePlans2`, `UpgradePlans3` | `""`, `{}` | second and third plans, with their own keys |
| `BoxSelectSkipsBuilders` | `false` | a mouse box over army units and builders selects the army units only (a box over builders alone still selects them) |
| `KeyboardLayout` | `"Auto"` | `Auto` / `QWERTY` / `AZERTY` / `QWERTZ`: how letter keys are shown and written in this file |
| `UiLanguage` | `"Auto"` | language of the mod's own editor texts: `Auto` (the game's text language), `English` or `繁體中文`. The game's own names and tooltips always follow the game |
| `SelectIdleBuilders` | `"Backquote"` | select-closest-idle-builder hotkey |
| `IdleBuilderSelection` | `"One"` | `One` (each press selects the nearest idle builder, then the next nearest) or `All` (every idle builder). A builder that is constructing or repairing is not idle |
| `IdleBuilderFilter` | `"Repairers"` | `Repairers` (only repair-capable idle builders; Orks: Gretchin, Mekboy) or `Builders` (every idle builder, construct-only included). A builder that is constructing or repairing is never idle |
| `SelectAllArmy` | `""` | select every unit except builders, reserves, uncontrollable units |
| `QuickCast` | `false` | default quick-cast for targeted abilities |
| `SeveralUnits` | `"All"` | Ability multicast: `All` / `Closest` (/ `Single` / `Default`: the game's behaviour) |
| `SingleCastRepeatSeconds` | `0.35` | hold-to-repeat interval for `Single`; `0` off |
| `ControlGroupMode` | `"One"` | `One` / `Several` |
| `RemoveFromGroupModifier` | `""` | modifier + group key removes the selection from that group |
| `Buildings` | `{}` | `{ "bdg_adm_hq": "F1" }`: building id or id start -> key; each press selects the next one |
| `DeployFirstReserve` | `""` | deploys the first reserve unit (opens the game's placement) |
| `DeployReserveAtCursor` | `false` | place it at the cursor at once |
| `BuyUpgradePlan` | `""` | buys the plans of the selected squads |
| `UpgradePlans` | `{}` | `{ "unit_id": [ "upg_id*3", "upg_other" ] }`, bought in order |
| `GenericUnitLayout`, `AutoCastByDefault`, `Abilities`, `Units` | | as before; ability / unit settings also take `QuickCast`, `SeveralUnits`, `Shared` |

A **mod hotkey wins over a game action on the same key**: with the Buy upgrade plan key on `U`, the game's
open-wargear-menu action loses `U` while that is set (reported in `conflicts.txt` and the editor). Card buttons
on a mod key lose it too, unless they have an override or are Shared. The game's keys ignore modifiers (its `F3`
would also fire on `Ctrl+F3`): while the modifiers of **any chord** are held (a mod hotkey, a game action rebound
through `GameActionKeys` such as the wargear menu on `Alt+Q`, or a chord the game itself binds), the game's
actions on that key alone are switched off, and back on when the modifiers are released. So with Attack on `Q`
and Upgrade/Wargear on `Alt+Q`, pressing `Alt+Q` no longer also fires Attack (tests `modifier_guard`,
`modifier_game_chord`).

Upgrade plan example (identifiers: the verbose log prints `Upgrades of <unit>: slot N [...]: upg_x (60 req), …`
once per unit and battle; the editor lists them too):

```json
"BuyUpgradePlan": "Ctrl+U",
"UpgradePlans": { "unit_adm_skivanguard_radium_default": [ "upg_adm_skivanguard_plasmacaliv*3" ] }
```

A plan entry is bought only if the game marks it available in a free slot (its conditions too, e.g. a Noosphere
network level: the log says `unavailable: Requires Network Strength 4`) and your current resources cover it; if
a squad's next entry is too expensive the mod stops there (one squad's plan before the next). 1.5 s later the log
says how many requested upgrades really started.

- **Keys**: `[Ctrl+][Shift+][Alt+]Key`. `Key` is either the character on your keyboard (`²`, `&`, `é`,
  `A`), a Unity key name, which is a physical position on a US layout (`Backquote`, `Digit1`, `Q`,
  `F10`, `Numpad5`), or a mouse button: `Mouse1` (left), `Mouse2` (right), `Mouse3` (middle),
  `Mouse4` (back/first side button), `Mouse5` (forward/second side button). The aliases `MouseLeft`,
  `MouseRight`, `MouseMiddle`, `MouseBack` and `MouseForward` are accepted. The game's Input System exposes
  these five mouse buttons; buttons beyond them are not seen by the game.
- **Identifiers**: with `Debug.Verbose = true` (in `BepInEx/config/dow4.betterhotkeys.cfg`), the log prints
  every command card, for example
  `Card for unit_x (#226): Order_Slot_0=abi_y:F, …`. Copy the unit and ability identifiers from there.
  The in-game editor (Ctrl+Shift+F10) shows them too.
- `dow4.betterhotkeys.cfg` → `General.HotkeyEngine = false` hands command-card hotkeys back to the game.
  Idle builders and auto-cast defaults keep working.

## Install / uninstall

Requires the DoW4 BepInEx pack (BepInEx 6.0.0-be.793 with the DoW4 LibCpp2IL/Il2CppInterop patches) and
the Steam launch option `WINEDLLOVERRIDES="winhttp=n,b" %command%` on Linux/Proton. The release zip
(`tools/package_release.sh`) contains `BepInEx/plugins/BetterHotkeys.dll` and `LICENSE`; unzip it into the
game folder (the one that holds DawnOfWar4.exe). To uninstall, delete the DLL, `BepInEx/config/BetterHotkeys/`,
`BepInEx/config/dow4.betterhotkeys.cfg`, and the `LICENSE` file if you extracted it.

Build: `dotnet build -c Release`. It needs the .NET 8 SDK (the projects target `net6.0`) and the game's generated
`BepInEx/interop` folder. Set `GameDir` if the game isn't in the default Steam path. See
[CONTRIBUTING.md](../../CONTRIBUTING.md) for the repository setup and test workflow.

## License

MIT. See [LICENSE](../../LICENSE).
