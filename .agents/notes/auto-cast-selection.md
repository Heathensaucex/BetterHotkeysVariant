# Auto-cast defaults without selecting squads

*Auto-cast defaults go through the ability system, so they never change the selection.*

GameState.SetAutoCastDirect in [Plugin.cs](../../mod/BetterHotkeys/Plugin.cs) reads the owned squad's ability actor from BattleView.AbilitySystemActor and calls BattleView._abilitySystem.ToggleAutoExecute(type, actor.AbilityId, on, false). The generated interop exposes _abilitySystem as a public property even though the game signature has it private. This applies to the squad named, selected or not, and sets the game's own auto-cast state read by the unit card. GameState.AutoCastDefault decides which units and abilities get it; a failed attempt is retried.

The setting is an initial state, not a standing rule. A successful application, and an ability that was already on when first seen, is recorded in AutoCastSeeded; later passes skip that entity and ability. This is what makes a manual off stick even when the toggle did not go through Battle.RequestToggleAutoAbility (the HUD right-click handler, AlternativeExecute, does not record it). AutoCastHandled still records explicit toggles. Verified in autocast_right_click: right-clicking the Mekboy's Repair turns it off and the default does not restore it.

Verified in autocast_late: an unselected Mekboy gets Repair auto-cast, selection stays empty, and Alt+key turns it off for good. gretchin_autocast covers the pre-installed Ork Gretchin repair.

Alternatives that did not work in game for an unselected squad: Battle.RequestToggleAutoAbility (only reaches selected squads), and the same ToggleAutoAbilityCommand sent directly through Battle._commandHandler.Request (the cast to ICommand succeeds and the local handler receives it, but the squad's actor stays off). The default is therefore local ability state, not a battle command; the mod's README says so. Manual HUD toggles still use the game's command.

Nexus mod #23 Auto Cast by Default is the precedent: it sets every newly gained ability, with the player's off choices sticking, and configures AutoAbilities, AutoReinforce and ReinforceAbilities. Its page was Cloudflare-blocked to fetch and no local DLL or source was found; the implementation above is from the game's own API. The repair driver that makes a Gretchin actually repair is separate: [auto-repair.md](auto-repair.md).
