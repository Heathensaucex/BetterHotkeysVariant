# Live work

*What is current, what is verified, and what is still open before sharing the repository.*

The current release is 0.9.10. The game's own mouse bindings are now read: the editor shows a game hotkey that already uses a mouse button (for example Attack Move on Mouse 4, the raw action `InGameCommands/Order_Slot_2`), and the game itself fires it. [isolated/mouse_attack_move](../mod/BetterHotkeys.Tests/specs/isolated/mouse_attack_move.json) is the regression. The shipped plugin source is unchanged; the 0.9.10 DLL already has the fix. The code is MIT licensed and the release zip includes `LICENSE`.

The isolated suite passes 10/10 and the targeted batch `arena_default`, `hud_badges`, `box_select_builders`, `research_plan` and `building_keys` passes 5/5. The default suite shares one mission and arena; `arena_default` (order 1) anchors it on Adeptus Mechanicus. The three `build_menu_*` specs set another player faction and fail in that batch, so they need their own runs. Other shared-arena outcomes are intermittent; rerun a failure alone before treating it as a mod regression. The [test harness guide](../mod/BetterHotkeys.Tests/README.md) has the details.

Before sharing with a contributor:

- The repository is private. Invite the contributor or make it public; the local master is synchronized with origin/master.
- The automated harness is Linux/Steam/Proton only; Windows contributors can build the plugin but cannot run it without porting.

Known limits: reserve deployment is untested, the game exposes only Mouse 1-5, and online or ranked use is unsupported.
