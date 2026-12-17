// The game marks a repair ability as auto-cast but does not start the repair for an idle unit. This pass
// sends the same UseAbility order a manual target uses when a damaged owned structure is near. It never
// changes the selection. The auto-cast toggle stays the player's control: turn it off and the unit stops.
using System;
using System.Collections.Generic;
using KingArt.BattleLib;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Control;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Entities.Control;
using KingArt.BattleLib.Navigation;
using KingArt.Selection;
using UnityEngine;
using Vectrics;

namespace BetterHotkeys;

internal static class AutoRepair
{
    private const float ScanSeconds = 0.5f;
    private const float SearchRadius = 40f;
    private const float RetrySeconds = 2f;
    private static float _nextScan;
    private static readonly Dictionary<int, float> NextTry = new();
    private static readonly HashSet<string> Logged = new();

    internal static void ResetBattle()
    {
        _nextScan = 0f;
        NextTry.Clear();
        Logged.Clear();
        ManualOrders.Reset();
    }

    internal static void Tick()
    {
        try
        {
            if (Battle.Instance == null || GameState.BattleView == null || Time.timeScale <= 0f) return;
            var now = Time.unscaledTime;
            if (now < _nextScan) return;
            _nextScan = now + ScanSeconds;

            var view = GameState.BattleView;
            var orders = Battle.OrderSystem;
            var actors = view.AbilitySystemActor;
            var selection = GameState.Selection?.TryCast<SelectionManager>();
            var spatial = selection?.SpatialService;
            var health = selection?.CombatSystemService;
            var units = selection?.UnitService;
            if (orders == null || actors == null || spatial == null || health == null || units == null) return;

            var targets = new List<(int id, Vector3 pos)>();
            foreach (var id in GlobalHotkeys.OwnEntities(EntityType.Structure))
            {
                try
                {
                    if (!health.TryGetHealthRatio(id, out var ratio) || ratio >= 0.999f) continue;
                    if (!spatial.TryGetFloorPosition(id, out var pos)) continue;
                    targets.Add((id, pos));
                }
                catch { /* structure gone */ }
            }
            if (targets.Count == 0) return;

            foreach (var unitId in GlobalHotkeys.OwnEntities(EntityType.Unit))
            {
                if (NextTry.TryGetValue(unitId, out var next) && now < next) continue;
                try
                {
                    if (units.IsInReserve(unitId) || units.IsUncontrollable(unitId)) continue;
                }
                catch { /* unit gone */ }

                var abilities = new Il2CppSystem.Collections.Generic.List<IAbilityActor>();
                try { actors.GetAbilities(unitId, abilities); } catch { continue; }
                IAbilityActor repair = null;
                for (var i = 0; i < abilities.Count; i++)
                {
                    var a = abilities[i];
                    if (a == null || a.AbilityType != AbilityType.Aid) continue;
                    var aid = a.TryCast<AidAbilityActor>();
                    if (aid == null || !aid.OnlyTargetRepairable) continue;
                    if (!a.IsAutoExecuting()) continue;
                    if (a.IsActive() || a.IsPending() || a.IsExecuting()) continue;
                    repair = a;
                    break;
                }
                if (repair == null) continue;

                if (units.TryGetCurrentOrder(unitId, out var order))
                {
                    var manual = ManualOrders.Blocks(unitId, order);
                    if (manual || !CanAutoRepair(order))
                    {
                        var key = unitId + ":" + (manual ? "manual:" : "") + order;
                        if (Logged.Add(key)) Plugin.Dbg("Auto-repair: #" + unitId + " " + GameState.EntityIdentifier(unitId) + (manual ? " is following a manual order (" : " is busy (") + order + ").");
                        continue;
                    }
                }
                if (!spatial.TryGetFloorPosition(unitId, out var unitPos)) continue;

                var best = -1;
                var bestDist = SearchRadius * SearchRadius;
                for (var i = 0; i < targets.Count; i++)
                {
                    var dx = unitPos.x - targets[i].pos.x;
                    var dz = unitPos.z - targets[i].pos.z;
                    var d = dx * dx + dz * dz;
                    if (d > bestDist) continue;
                    bestDist = d;
                    best = i;
                }
                if (best < 0) continue;

                var target = targets[best];
                var targetPos = new Vector2D(target.pos.x, -target.pos.z);
                var direction = new Vector2D(target.pos.x - unitPos.x, -(target.pos.z - unitPos.z));
                var ok = false;
                try
                {
                    orders.AddUseAbilityOrder(unitId, target.id, targetPos, direction, repair.AbilityType, repair.AbilityId, repair.Identifier,
                        false, PathGroupId.Invalid, false, false, false, OrderExecutionType.Override);
                    ok = true;
                }
                catch (Exception e)
                {
                    Plugin.Dbg("Auto-repair: order failed for #" + unitId + ": " + e.GetType().Name + " (" + e.Message + ").");
                }
                NextTry[unitId] = now + RetrySeconds;
                if (ok)
                    Plugin.Dbg("Auto-repair: " + GameState.EntityIdentifier(unitId) + " #" + unitId + " -> " + GameState.EntityIdentifier(target.id) + " #" + target.id + " (" + repair.Identifier + ").");
                else
                    Plugin.Dbg("Auto-repair: order for #" + unitId + " was not accepted.");
            }
        }
        catch (Exception e)
        {
            Plugin.Dbg("Auto-repair: " + e.GetType().Name + " (" + e.Message + ").");
        }
    }

    /// <summary>True when this unit has an auto-cast repair ability and a damaged owned structure within the
    /// driver's radius. The idle-builder hotkey uses this to keep such a unit out of the idle list even between
    /// repair cycles.</summary>
    internal static bool HasRepairWork(int unitId)
    {
        try
        {
            var view = GameState.BattleView;
            var actors = view?.AbilitySystemActor;
            var selection = GameState.Selection?.TryCast<SelectionManager>();
            var spatial = selection?.SpatialService;
            var health = selection?.CombatSystemService;
            var units = selection?.UnitService;
            if (actors == null || spatial == null || health == null || units == null) return false;
            if (!units.TryGetCurrentOrder(unitId, out var order) || ManualOrders.Blocks(unitId, order) || !CanAutoRepair(order)) return false;
            var abilities = new Il2CppSystem.Collections.Generic.List<IAbilityActor>();
            actors.GetAbilities(unitId, abilities);
            var hasAuto = false;
            for (var i = 0; i < abilities.Count; i++)
            {
                var a = abilities[i];
                if (a == null || a.AbilityType != AbilityType.Aid) continue;
                var aid = a.TryCast<AidAbilityActor>();
                if (aid == null || !aid.OnlyTargetRepairable) continue;
                if (a.IsAutoExecuting()) { hasAuto = true; break; }
            }
            if (!hasAuto) return false;
            if (!spatial.TryGetFloorPosition(unitId, out var unitPos)) return false;
            foreach (var sid in GlobalHotkeys.OwnEntities(EntityType.Structure))
            {
                try
                {
                    if (!health.TryGetHealthRatio(sid, out var ratio) || ratio >= 0.999f) continue;
                    if (!spatial.TryGetFloorPosition(sid, out var pos)) continue;
                    var dx = unitPos.x - pos.x;
                    var dz = unitPos.z - pos.z;
                    if (dx * dx + dz * dz <= SearchRadius * SearchRadius) return true;
                }
                catch { /* structure gone */ }
            }
        }
        catch { /* services gone */ }
        return false;
    }

    // Automatic move/attack orders are allowed so repair takes priority over automatic combat. Manual moves,
    // attacks and attack-moves are marked by ManualOrders and are never overridden; construction, retreat and
    // abilities remain manual tasks. The auto-cast toggle is the player's control.
    private static bool CanAutoRepair(UnitOrderType order) =>
        order == UnitOrderType.Stationary || order == UnitOrderType.DoNothing ||
        order == UnitOrderType.Defensive || order == UnitOrderType.Aggressive ||
        order == UnitOrderType.Move || order == UnitOrderType.AttackRanged ||
        order == UnitOrderType.AttackMelee || order == UnitOrderType.AttackMove;
}
