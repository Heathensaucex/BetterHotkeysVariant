// A key per stance (the game only has a toggle). The key clicks the HUD stance panel's own Aggressive / Defensive /
// Hold button (its Execute, what a mouse click calls): the game's own stance command for the selection, nothing else.
using System;
using Assets.Code.UI.com.kingart.dow.ui.DataBindingItems.InGameHud.Stances;
using HarmonyLib;
using KingArt.BattleLib.Combat;

namespace BetterHotkeys;

public static class Stances
{
    internal static StanceModuleViewModel Module;

    internal static void ResetBattle() => Module = null;

    public static void Set(CombatStance stance)
    {
        var m = Module;
        if (m == null || m.WasCollected) { Plugin.Dbg($"Stance key {stance}: the stance panel hasn't been seen yet."); return; }
        try
        {
            // The panel's button for that stance, clicked: its Execute is what the HUD calls on a click.
            var button = stance switch
            {
                CombatStance.Aggressive => m.AggressiveCombatStance,
                CombatStance.Defensive => m.DefensiveCombatStance,
                _ => m.HoldPositionCombatStance,
            };
            Plugin.Dbg($"Stance key: {stance} for the selection (panel showed {m.CurrentStance}, button {(button == null ? "missing" : "found")}).");
            button?.Execute(); // (the panel's ChangeStance alone only updates the panel: no command)
        }
        catch (Exception e) { Plugin.L.LogError($"Stance key {stance}: {e}"); }
    }
}

[HarmonyPatch(typeof(StanceModuleViewModel), nameof(StanceModuleViewModel.RefreshSelection))]
internal static class Patch_StanceModule
{
    static void Postfix(StanceModuleViewModel __instance)
    {
        try { if (__instance != null && !__instance.WasCollected) Stances.Module = __instance; }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(StanceModuleViewModel), nameof(StanceModuleViewModel.Update))]
internal static class Patch_StanceModuleUpdate
{
    static void Postfix(StanceModuleViewModel __instance)
    {
        try
        {
            if (__instance == null || __instance.WasCollected) return;
            var m = Stances.Module;
            if (m == null || m.WasCollected || m.Pointer != __instance.Pointer) Stances.Module = __instance;
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
