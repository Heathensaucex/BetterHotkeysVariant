# Editor wargear menu and card key scope

*How Wargear_Slot buttons, action maps and HUD badges are derived and checked.*

## Wargear_Slot buttons

The editor builds the wargear menu from `UpgradeSlotsData` in [UnitCatalog](../../mod/BetterHotkeys/UnitCatalog.cs): one group per game upgrade slot that has options, then one menu button per option in the game's order. A `Double` slot is one group spanning two HUD columns and offers its options once; separate slots with the same options each get their own buttons. Canoptek Wraiths have 3 equipment slots × 2 options + 1 squad-size slot = 7 `Wargear_Slot` buttons. There is no runtime-card fallback: the data builds the same buttons in and out of battle. `isolated/wargear_menu_keys` compares the result with the game's HUD keys.

The plan still stores upgrade ids and their `Max`. `WargearMenuGrid` in [Editor](../../mod/BetterHotkeys/Editor.cs) is the menu layout; the slot row below it uses the HUD's physical slots. Duplicate menu buttons get `opt:<upgrade>@<Wargear_Slot>` selection ids so each button shows its own key; the panel strips the `@` part for the upgrade tooltip.

## Action maps and badges

`IHudButton.Map` names the action map: `InGameCommands` for card and wargear-row buttons and wargear abilities, `InGameCommandsWargear` for wargear-menu options, `InGameStructureCommands` for production. `Engine.CheckConflicts` keys its winner table by `(Map, Chord)`. The editor's conflict report groups the same way. The game uses separate maps, so the same key in `InGameCommands` and `InGameCommandsWargear` is not a conflict.

A passive weapon, empty upgrade slot or passive ability is `CardEntry.Passive`: it is excluded from conflicts, badge handling and key dispatch. Wargear-row ability badges can draw the game's own ability key rather than the slot action's key; `HudBadges.Shows` compares the badge itself and wargear kinds force the engine's key. A game-owned command-card button whose badge the game hides keeps it hidden.

## Names

Thothmek is the campaign name of the Chronomancer unit (`unit_nec_chronomancuniq_default`); the editor keeps the skirmish name and no separate unit exists.
