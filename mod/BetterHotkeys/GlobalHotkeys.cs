// The mod's own global hotkeys: select the closest idle builder, select all army, buildings by type, deploy first reserve,
// buy upgrade plans. Every one of them goes through the selection manager (local selection, synced by the game
// itself), a HUD view-model's own hotkey handler, or a Battle.Request* command.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Entities.Control;
using KingArt.Data;
using KingArt.Selection;
using KingArt.UI.DataBindingItems.InGameHud.Reserve;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class GlobalHotkeys
{
    private static Profile _parsedFor;
    private static Chord _idle, _army, _reserve, _upgrades, _upgrades2, _upgrades3, _aggressive, _defensive, _hold;
    private static readonly List<(string prefix, Chord chord)> _buildings = new();

    /// <summary>Chords of the mod's own global hotkeys, for the conflict checker.</summary>
    public static IEnumerable<(string name, Chord chord)> All()
    {
        Parse();
        yield return ("BetterHotkeys/SelectIdleBuilders", _idle);
        yield return ("BetterHotkeys/SelectAllArmy", _army);
        yield return ("BetterHotkeys/DeployFirstReserve", _reserve);
        yield return ("BetterHotkeys/BuyUpgradePlan", _upgrades);
        yield return ("BetterHotkeys/BuyUpgradePlan2", _upgrades2);
        yield return ("BetterHotkeys/BuyUpgradePlan3", _upgrades3);
        yield return ("BetterHotkeys/StanceAggressive", _aggressive);
        yield return ("BetterHotkeys/StanceDefensive", _defensive);
        yield return ("BetterHotkeys/StanceHold", _hold);
        foreach (var (p, c) in _buildings) yield return ($"BetterHotkeys/Building:{p}", c);
    }

    /// <summary>Chords of the mod's own global hotkeys for a specific profile.</summary>
    public static IEnumerable<(string name, Chord chord)> All(Profile p)
    {
        if (p == null || ReferenceEquals(p, Engine.Profile))
        {
            foreach (var item in All()) yield return item;
            yield break;
        }
        yield return ("BetterHotkeys/SelectIdleBuilders", Chord.Parse(p.SelectIdleBuilders));
        yield return ("BetterHotkeys/SelectAllArmy", Chord.Parse(p.SelectAllArmy));
        yield return ("BetterHotkeys/DeployFirstReserve", Chord.Parse(p.DeployFirstReserve));
        yield return ("BetterHotkeys/BuyUpgradePlan", Chord.Parse(p.BuyUpgradePlan));
        yield return ("BetterHotkeys/BuyUpgradePlan2", Chord.Parse(p.BuyUpgradePlan2));
        yield return ("BetterHotkeys/BuyUpgradePlan3", Chord.Parse(p.BuyUpgradePlan3));
        yield return ("BetterHotkeys/StanceAggressive", Chord.Parse(p.StanceAggressive));
        yield return ("BetterHotkeys/StanceDefensive", Chord.Parse(p.StanceDefensive));
        yield return ("BetterHotkeys/StanceHold", Chord.Parse(p.StanceHold));
        if (p.Buildings != null)
            foreach (var (prefix, key) in p.Buildings)
                if (!string.IsNullOrWhiteSpace(prefix) && !string.IsNullOrWhiteSpace(key))
                    yield return ($"BetterHotkeys/Building:{prefix.Trim()}", Chord.Parse(key));
    }

    /// <summary>"BetterHotkeys/BuyUpgradePlan" -> "Buy upgrade plan".</summary>
    public static string Label(string name)
    {
        var n = name.StartsWith("BetterHotkeys/") ? name.Substring(14) : name;
        if (n.StartsWith("Building:")) return "Building key " + n.Substring(9);
        return n switch
        {
            "SelectIdleBuilders" => "Select closest idle builder",
            "SelectAllArmy" => "Select all army",
            "DeployFirstReserve" => "Deploy first reserve",
            "BuyUpgradePlan" => "Buy upgrade plan",
            "BuyUpgradePlan2" => "Buy upgrade plan 2",
            "BuyUpgradePlan3" => "Buy upgrade plan 3",
            "StanceAggressive" => "Aggressive stance",
            "StanceDefensive" => "Defensive stance",
            "StanceHold" => "Hold position",
            _ => n,
        };
    }

    /// <summary>Mod hotkeys on this chord.</summary>
    public static List<string> On(Chord c) => All().Where(m => m.chord.Valid && m.chord.Equals(c)).Select(m => m.name).ToList();

    private static void Parse()
    {
        var p = Engine.Profile;
        if (ReferenceEquals(p, _parsedFor)) return;
        _parsedFor = p;
        _idle = Chord.Parse(p.SelectIdleBuilders);
        _army = Chord.Parse(p.SelectAllArmy);
        _reserve = Chord.Parse(p.DeployFirstReserve);
        _upgrades = Chord.Parse(p.BuyUpgradePlan);
        _upgrades2 = Chord.Parse(p.BuyUpgradePlan2);
        _upgrades3 = Chord.Parse(p.BuyUpgradePlan3);
        _aggressive = Chord.Parse(p.StanceAggressive);
        _defensive = Chord.Parse(p.StanceDefensive);
        _hold = Chord.Parse(p.StanceHold);
        _buildings.Clear();
        foreach (var (id, key) in p.Buildings)
        {
            var c = Chord.Parse(key);
            if (c.Valid && !string.IsNullOrWhiteSpace(id)) _buildings.Add((id.Trim(), c));
        }
        Plugin.Dbg("Mod hotkeys: " + string.Join(", ", All().Select(x => $"{x.name.Substring(14)}={x.chord}")));
        foreach (var g in All().Where(m => m.chord.Valid).GroupBy(m => m.chord).Where(g => g.Count() > 1))
            Engine.Report($"[global] {g.Key.ToLabel()}: {string.Join(" · ", g.Select(m => Label(m.name)))} (all fire).");
    }

    public static void OnKeys(Keyboard kb)
    {
        Parse();
        // A card button with an override (or a Shared key) takes a mod key while its unit is selected.
        bool Fire(Chord c) => c.PressedExactly(kb) && !Engine.CardTakes(c);
        if (Fire(_idle)) SelectClosestIdleBuilder();
        if (Fire(_army)) SelectAllArmy();
        if (Fire(_reserve)) DeployFirstReserve();
        if (Fire(_upgrades)) UpgradePlans.Buy(1);
        if (Fire(_upgrades2)) UpgradePlans.Buy(2);
        if (Fire(_upgrades3)) UpgradePlans.Buy(3);
        if (Fire(_aggressive)) Stances.Set(KingArt.BattleLib.Combat.CombatStance.Aggressive);
        if (Fire(_defensive)) Stances.Set(KingArt.BattleLib.Combat.CombatStance.Defensive);
        if (Fire(_hold)) Stances.Set(KingArt.BattleLib.Combat.CombatStance.Stationary);
        UpgradePlans.Tick();
        BoxSelect.Tick();
        foreach (var (prefix, c) in _buildings)
            if (Fire(c)) SelectBuilding(prefix);
    }

    // ---------- selection helpers ----------

    private static void Replace(List<int> ids)
    {
        var sel = GameState.Selection;
        sel.ClearSelection(false);
        foreach (var id in ids) sel.SelectEntity(id, false);
    }

    internal static List<int> OwnEntities(EntityType type)
    {
        var result = new List<int>();
        var es = GameState.EntityService;
        if (es == null) return result;
        var all = es.GetSelectableEntities();
        if (all == null) return result;
        foreach (var id in all)
        {
            try { if (es.IsOwner(id) && es.GetEntityType(id) == type) result.Add(id); }
            catch { /* entity gone */ }
        }
        return result;
    }

    /// <summary>True when the entity has an aid ability that repairs (not a reinforcement/heal): the Ork
    /// Gretchin's Repair, the Mekboy's, the Datasmith's. Read from the game's ability actors, not a unit list.</summary>
    internal static bool CanRepair(int entityId)
    {
        try
        {
            var sys = GameState.BattleView?.AbilitySystemActor;
            if (sys == null) return false;
            var abilities = new Il2CppSystem.Collections.Generic.List<IAbilityActor>();
            sys.GetAbilities(entityId, abilities);
            for (var i = 0; i < abilities.Count; i++)
            {
                var a = abilities[i];
                if (a == null || a.AbilityType != AbilityType.Aid) continue;
                var aid = a.TryCast<AidAbilityActor>();
                if (aid != null && aid.OnlyTargetRepairable) return true;
            }
        }
        catch (Exception e) { Plugin.Dbg($"Repair check #{entityId}: {e.GetType().Name} ({e.Message})."); }
        return false;
    }

    private static void SelectClosestIdleBuilder()
    {
        var filter = new IdleBuilderRecommendationEntityFilterData();
        Il2CppSystem.Collections.Generic.List<int> source;
        // The game's builder filter throws in modes without builders (Last Stand) and once a match has ended.
        try { source = filter.GetSource(GameState.BattleManager.LocalPlayerBattleSlotId); }
        catch (Exception e) { Plugin.Dbg($"Idle builders: the game has no builder list here ({e.GetType().Name})."); return; }
        var constructors = GameState.BattleView?.ConstructorSystemActor;
        var ids = new List<int>();
        if (source != null)
            foreach (var id in source)
                try
                {
                    // GetSource lists every own unit. Keep real builders that are not constructing or repairing.
                    // Movement alone does not make a builder busy for this hotkey.
                    if (constructors != null)
                    {
                        if (constructors.IsConstructor(id) && !IsBuildingOrRepairing(id)) ids.Add(id);
                    }
                    else if (filter.IsIdleBuilder(id)) ids.Add(id);
                }
                catch { /* entity gone */ }
        var all = ids.Count;
        if (ids.Count == 0) { Plugin.Dbg($"Idle builders: none of {source?.Count ?? 0} candidates."); return; }
        // The default Repairers filter is repair-capable builders only. On Orks that is Gretchin and Mekboy,
        // never construct-only Boyz. Builders is the explicit opt-in for construct-only builders.
        if (!Engine.Profile.IdleBuilderAllBuilders) ids = ids.Where(CanRepair).ToList();
        if (ids.Count == 0) { Plugin.Dbg($"Idle builders: {all} idle, none repair-capable."); return; }
        // Nearest the mouse pointer first: a press takes the closest, and the next press moves on to the next
        // closest. Screen distance is what the player sees the pointer next to, and it needs no ground picking.
        ids = NearestFirst(ids);
        var which = Engine.Profile.IdleBuilderAllBuilders ? "all builders" : "repair-capable only";
        if (Engine.Profile.IdleBuilderAll)
        {
            Replace(ids);
            Plugin.Dbg($"Closest idle builders: selected all {ids.Count} of {all} ({which}, nearest the cursor first).");
            return;
        }
        // One at a time (like the game's building keys): nearest first, then the next nearest on each press.
        var main = GameState.Selection?.MainSelection ?? -1;
        var next = ids[(ids.IndexOf(main) + 1) % ids.Count];
        Replace(new List<int> { next });
        Plugin.Dbg($"Closest idle builder: #{next} ({GameState.EntityIdentifier(next)}), {ids.IndexOf(next) + 1} of {ids.Count} " +
                   $"by distance from the cursor ({all} idle builders, {which}).");
    }

    /// <summary>A builder is idle for this hotkey when it is not constructing a structure or using an ability
    /// (repair included). Moving alone does not make it busy.</summary>
    private static bool IsBuildingOrRepairing(int entityId)
    {
        try
        {
            var orders = Battle.OrderSystem;
            if (orders != null && (orders.HasOrderOfType(entityId, GivenOrderType.Construct) ||
                                   orders.HasOrderOfType(entityId, GivenOrderType.UseAbility))) return true;
        }
        catch { /* order system not ready */ }
        try
        {
            var sys = GameState.BattleView?.AbilitySystemActor;
            if (sys == null) return false;
            var abilities = new Il2CppSystem.Collections.Generic.List<IAbilityActor>();
            sys.GetAbilities(entityId, abilities);
            for (var i = 0; i < abilities.Count; i++)
            {
                var a = abilities[i];
                if (a == null || a.AbilityType != AbilityType.Aid) continue;
                var aid = a.TryCast<AidAbilityActor>();
                if (aid == null || !aid.OnlyTargetRepairable) continue;
                if (a.IsActive() || a.IsPending() || a.IsExecuting()) return true;
            }
        }
        catch { /* ability actors gone */ }
        return AutoRepair.HasRepairWork(entityId);
    }

    /// <summary>The candidates ordered by their on-screen distance to the mouse pointer, nearest first.
    /// Falls back to entity id order when the camera, pointer or SpatialService isn't available.</summary>
    private static List<int> NearestFirst(List<int> ids)
    {
        try
        {
            var mouse = Mouse.current;
            var camera = Camera.main;
            var spatial = GameState.Selection?.TryCast<SelectionManager>()?.SpatialService;
            if (mouse == null || camera == null || spatial == null) { ids.Sort(); return ids; }
            var pointer = mouse.position.ReadValue();
            return ids
                .Select(id => (id, distance: CursorDistance(spatial, camera, pointer, id)))
                .OrderBy(x => x.distance)
                .ThenBy(x => x.id)
                .Select(x => x.id)
                .ToList();
        }
        catch (Exception e)
        {
            Plugin.Dbg($"Closest idle builder: cursor ordering unavailable ({e.GetType().Name}); using entity id order.");
            ids.Sort();
            return ids;
        }
    }

    private static float CursorDistance(KingArt.Spatial.SpatialService spatial, Camera camera, Vector2 pointer, int entityId)
    {
        try
        {
            if (!spatial.TryGetFloorPosition(entityId, out var world)) return float.MaxValue;
            var screen = camera.WorldToScreenPoint(world);
            if (screen.z <= 0f) return float.MaxValue;
            var dx = screen.x - pointer.x;
            var dy = screen.y - pointer.y;
            return dx * dx + dy * dy;
        }
        catch { return float.MaxValue; }
    }

    private static void SelectAllArmy()
    {
        var units = OwnEntities(EntityType.Unit);
        // Builders = constructors. (The idle-builder filter's GetSource lists every own unit, not only builders.)
        var constructors = GameState.BattleView?.ConstructorSystemActor;
        var unitService = GameState.Selection?.TryCast<SelectionManager>()?.UnitService;
        var army = new List<int>();
        int skippedBuilders = 0, skippedReserve = 0;
        foreach (var id in units)
        {
            var isBuilder = false;
            try { isBuilder = constructors != null && constructors.IsConstructor(id); } catch { }
            if (isBuilder) { skippedBuilders++; continue; }
            try { if (unitService != null && (unitService.IsInReserve(id) || unitService.IsUncontrollable(id))) { skippedReserve++; continue; } } catch { }
            army.Add(id);
        }
        Plugin.Dbg($"Select all army: {army.Count} unit(s) of {units.Count} ({skippedBuilders} builder(s), {skippedReserve} in reserve/uncontrollable left out).");
        if (army.Count > 0) Replace(army);
    }

    private static void SelectBuilding(string prefix)
    {
        var es = GameState.EntityService;
        var matches = OwnEntities(EntityType.Structure)
            .Where(id => (es.GetEntityIdentifier(id) ?? "").StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(id => id).ToList();
        if (matches.Count == 0)
        {
            Plugin.Dbg($"Building hotkey {prefix}: none of yours. Your buildings: " +
                       string.Join(", ", OwnEntities(EntityType.Structure).Select(id => es.GetEntityIdentifier(id)).Distinct()));
            return;
        }
        var main = GameState.Selection.MainSelection;
        var i = matches.IndexOf(main);
        var next = matches[(i + 1) % matches.Count]; // i = -1 -> first
        Replace(new List<int> { next });
        Plugin.Dbg($"Building hotkey {prefix}: selected #{next} ({es.GetEntityIdentifier(next)}), {matches.IndexOf(next) + 1} of {matches.Count}.");
    }

    // ---------- reserve ----------

    internal static ReserveUnitCardModuleViewModel ReserveModule;

    internal static void ResetBattle() => ReserveModule = null;

    private static void DeployFirstReserve()
    {
        var m = ReserveModule;
        if (m == null || m.WasCollected) { Plugin.Dbg("Deploy first reserve: the reserve panel hasn't been seen yet."); return; }
        ReserveItemViewModel item = null;
        var units = m.ReserveUnits;
        for (var i = 0; units != null && i < units.Count && item == null; i++) item = units[i]?.TryCast<ReserveItemViewModel>();
        var groups = m.ReserveUnitGroups;
        for (var g = 0; groups != null && g < groups.Count && item == null; g++)
        {
            var gu = groups[g]?.ReserveUnits;
            for (var i = 0; gu != null && i < gu.Count && item == null; i++) item = gu[i]?.TryCast<ReserveItemViewModel>();
        }
        if (item == null) { Plugin.Dbg("Deploy first reserve: no unit in reserve."); return; }
        Plugin.Dbg($"Deploy first reserve: {item.EntityIdentifier}{(Engine.Profile.DeployReserveAtCursor ? " (at the cursor)" : "")}.");
        if (Engine.Profile.DeployReserveAtCursor) QuickCast.Arm("reserve " + item.EntityIdentifier, "reserve");
        // The reserve card's own hotkey handler: what the game's reserve hotkey calls.
        item.OnHotkeyPressed(true, false);
        item.OnHotkeyPressed(false, false);
    }
}

[HarmonyPatch(typeof(ReserveUnitCardModuleViewModel), nameof(ReserveUnitCardModuleViewModel.UpdateReserves))]
internal static class Patch_ReserveModule
{
    static void Postfix(ReserveUnitCardModuleViewModel __instance)
    {
        try
        {
            if (__instance == null || __instance.WasCollected) return;
            if (GlobalHotkeys.ReserveModule == null || GlobalHotkeys.ReserveModule.WasCollected || GlobalHotkeys.ReserveModule.Pointer != __instance.Pointer)
            {
                GlobalHotkeys.ReserveModule = __instance;
                Plugin.Dbg("Reserve panel found.");
            }
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
