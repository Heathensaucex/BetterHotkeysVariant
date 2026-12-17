// Read-only views of the game state for the assertions: own units, resources, upgrades, auto-cast, selection,
// control groups. Uses the services Better Hotkeys already found (GameState), with ServiceLocator fallbacks.
using System;
using System.Collections.Generic;
using System.Linq;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Factions;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.BattleLib.Public.Actors;
using KingArt.BattleLib.Resources;
using KingArt.GameCore;
using KingArt.Selection;

namespace BetterHotkeys.Tests;

public static class Probes
{
    public static bool BattleReady =>
        KingArt.BattleLib.Battle.Instance != null && GameState.BattleView != null && Selection != null && Entities != null;

    public static ISelectionManager Selection
    {
        get
        {
            if (GameState.Selection != null) return GameState.Selection;
            try { GameState.Selection = ServiceLocator.GetService<ISelectionManager>(); } catch { }
            return GameState.Selection;
        }
    }

    public static Assets.Code.Entities.EntityService Entities
    {
        get
        {
            if (GameState.EntityService != null) return GameState.EntityService;
            try { GameState.EntityService = ServiceLocator.GetService<Assets.Code.Entities.EntityService>(); } catch { }
            return GameState.EntityService;
        }
    }

    public static int LocalSlot
    {
        get
        {
            try { if (GameState.BattleManager != null) return (int)GameState.BattleManager.LocalPlayerBattleSlotId; } catch { }
            return Arena.Current?.PlayerSlot ?? 1;
        }
    }

    public static string Id(int entity)
    {
        try { return Entities?.GetEntityIdentifier(entity); } catch { return null; }
    }

    /// <summary>Own units (or structures) whose identifier starts with prefix ("" = all), by entity id.</summary>
    public static List<int> Own(string prefix, List<float> spot, EntityType type = EntityType.Unit) =>
        Own(prefix, type).Where(e => InSpot(e, spot)).ToList();

    /// <summary>Inside the test's area [x, y, radius] (null = anywhere).</summary>
    public static bool InSpot(int entity, List<float> spot)
    {
        if (spot == null || spot.Count < 3) return true;
        try { return Entities.EntityIsInRange(entity, new Vectrics.Vector2D(spot[0], spot[1]), spot[2] * spot[2]); }
        catch { return true; }
    }

    public static List<int> Own(string prefix, EntityType type = EntityType.Unit)
    {
        var result = new List<int>();
        var es = Entities;
        if (es == null) return result;
        var all = es.GetSelectableEntities();
        if (all == null) return result;
        foreach (var id in all)
        {
            try
            {
                if (!es.IsOwner(id) || es.GetEntityType(id) != type) continue;
                var ident = es.GetEntityIdentifier(id) ?? "";
                if (string.IsNullOrEmpty(prefix) || ident.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) result.Add(id);
            }
            catch { /* gone */ }
        }
        result.Sort();
        return result;
    }

    public static Dictionary<string, int> OwnUnitCounts() =>
        Own("").GroupBy(id => Id(id) ?? "?").ToDictionary(g => g.Key, g => g.Count());

    public static float Resource(string type, int? slot = null)
    {
        var rs = GameState.BattleView?.ResourceSystemActor;
        if (rs == null) return float.NaN;
        return rs.GetResource((BattleSlotId)(slot ?? LocalSlot), Enum.Parse<ResourceType>(type, true));
    }

    public static float NetIncome(string type, int? slot = null)
    {
        var rs = GameState.BattleView?.ResourceSystemActor;
        if (rs == null) return float.NaN;
        return rs.GetResourceNetIncomePerSecond((BattleSlotId)(slot ?? LocalSlot), Enum.Parse<ResourceType>(type, true));
    }

    public static bool? CanGather(int? slot = null)
    {
        try { return GameState.BattleView?.ResourceSystemActor?.CanBattleSlotGatherResources((BattleSlotId)(slot ?? LocalSlot)); }
        catch { return null; }
    }

    public static List<int> Selected() => MultiCast.Selected();

    /// <summary>The selection with the main selection first (the order upgrade plans use).</summary>
    public static List<int> SelectedMainFirst()
    {
        var s = Selected();
        var main = Selection?.MainSelection ?? -1;
        if (s.Remove(main)) s.Insert(0, main);
        return s;
    }

    public static void Select(IEnumerable<int> ids)
    {
        var sel = Selection;
        sel.ClearSelection(false);
        foreach (var id in ids) sel.SelectEntity(id, false);
    }

    public class UpgradeSlotView
    {
        public int Id; public string State; public string Upgrade;
        public List<(string id, bool available, string reason, List<(string type, float amount)> cost)> Options = new();
    }

    public static List<UpgradeSlotView> UpgradeSlots(int entity)
    {
        var result = new List<UpgradeSlotView>();
        var sys = GameState.BattleView?.UpgradeSystemActor;
        if (sys == null) return result;
        EntityUpgradesActor a = null;
        try { if (!sys.TryGetUpgradeOptionsActor(entity, out a) || a == null) return result; } catch { return result; }
        var dict = a._upgradeSlotDictionary;
        if (dict == null) return result;
        foreach (var kv in dict)
        {
            var s = kv.Value;
            if (s == null) continue;
            var v = new UpgradeSlotView { Id = s.Id, State = s.SlotState.ToString() };
            v.Upgrade = s.SlotState == UpgradeSlotState.Free ? null
                : !string.IsNullOrEmpty(s.SlottedUpgrade) ? s.SlottedUpgrade : s.UpgradeOptionActor?.Identifier;
            var opts = s.UpgradeOptions;
            for (var i = 0; opts != null && i < opts.Count; i++)
            {
                var o = opts[i];
                if (o == null) continue;
                var cost = new List<(string, float)>();
                try
                {
                    var c = o.UpgradeCost;
                    for (var j = 0; c != null && j < c.Length; j++) cost.Add((c[j].TypeOfResource.ToString(), c[j].Amount));
                }
                catch { }
                string reason = null;
                try { reason = o.UnavailableReason.ToString(); } catch { }
                v.Options.Add((o.Identifier, o.Available, reason, cost));
            }
            result.Add(v);
        }
        return result.OrderBy(x => x.Id).ToList();
    }

    /// <summary>How many slots of the squad hold this upgrade: (installed, upgrading).</summary>
    public static (int installed, int upgrading) UpgradeCount(int entity, string upgrade)
    {
        int inst = 0, up = 0;
        foreach (var s in UpgradeSlots(entity))
        {
            if (!string.Equals(s.Upgrade, upgrade, StringComparison.OrdinalIgnoreCase)) continue;
            if (s.State == nameof(UpgradeSlotState.Installed)) inst++;
            else if (s.State == nameof(UpgradeSlotState.Upgrading)) up++;
        }
        return (inst, up);
    }

    /// <summary>Abilities of an entity whose identifier contains the text: (identifier, auto-cast on).</summary>
    public static List<(string id, bool auto)> Abilities(int entity, string contains)
    {
        var result = new List<(string, bool)>();
        var sys = GameState.BattleView?.AbilitySystemActor;
        if (sys == null) return result;
        var list = new Il2CppSystem.Collections.Generic.List<IAbilityActor>();
        try { sys.GetAbilities(entity, list); } catch { return result; }
        for (var i = 0; i < list.Count; i++)
        {
            var a = list[i];
            if (a == null) continue;
            var id = a.Identifier ?? "";
            if (!string.IsNullOrEmpty(contains) && id.IndexOf(contains, StringComparison.OrdinalIgnoreCase) < 0) continue;
            bool auto;
            try { auto = a.IsAutoExecuting(); } catch { auto = false; }
            result.Add((id, auto));
        }
        return result;
    }

    public static List<int> GroupMembers(int group)
    {
        var sm = Selection?.TryCast<SelectionManager>();
        return sm == null ? new List<int>() : Groups.Members(sm, group).OrderBy(x => x).ToList();
    }

    /// <summary>Map positions of all entities whose identifier starts with prefix: (id, identifier, own, x, y).
    /// The game's floor z is the negated map y, so return it as map y.</summary>
    public static List<(int id, string ident, bool own, float x, float y)> Positions(string prefix)
    {
        var result = new List<(int id, string ident, bool own, float x, float y)>();
        var es = Entities;
        var spatial = Selection?.TryCast<SelectionManager>()?.SpatialService;
        if (es == null || spatial == null) return result;
        Il2CppSystem.Collections.Generic.List<int> all;
        try { all = es.GetSelectableEntities(); } catch { return result; }
        if (all == null) return result;
        foreach (var id in all)
        {
            try
            {
                var ident = es.GetEntityIdentifier(id) ?? "";
                if (!string.IsNullOrEmpty(prefix) && !ident.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!spatial.TryGetFloorPosition(id, out var pos)) continue;
                result.Add((id, ident, es.IsOwner(id), pos.x, -pos.z));
            }
            catch { /* entity gone */ }
        }
        return result.OrderBy(x => x.id).ToList();
    }

    /// <summary>Enemy units (or structures) whose identifier starts with prefix, optionally inside the test spot.</summary>
    public static List<int> Enemies(string prefix, List<float> spot = null, EntityType type = EntityType.Unit)
    {
        var result = new List<int>();
        var es = Entities;
        if (es == null) return result;
        var all = es.GetSelectableEntities();
        if (all == null) return result;
        foreach (var id in all)
        {
            try
            {
                if (es.IsOwner(id) || es.GetEntityType(id) != type) continue;
                var ident = es.GetEntityIdentifier(id) ?? "";
                if (!string.IsNullOrEmpty(prefix) && !ident.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!InSpot(id, spot)) continue;
                result.Add(id);
            }
            catch { /* gone */ }
        }
        return result.OrderBy(x => x).ToList();
    }

    /// <summary>The map position of one entity: (x, y), or null when the spatial service has none.</summary>
    /// <summary>The current unit order type (Move, AttackRanged, Defensive, ...), or null when unavailable.</summary>
    public static string Order(int entity)
    {
        try
        {
            var units = Selection?.TryCast<SelectionManager>()?.UnitService;
            if (units != null && units.TryGetCurrentOrder(entity, out var order)) return order.ToString();
        }
        catch { /* entity gone */ }
        return null;
    }

    public static (float x, float y)? Position(int entity)
    {
        try
        {
            var spatial = Selection?.TryCast<SelectionManager>()?.SpatialService;
            if (spatial != null && spatial.TryGetFloorPosition(entity, out var pos)) return (pos.x, -pos.z);
        }
        catch { /* entity gone */ }
        return null;
    }

    /// <summary>The current health ratio of an entity, or -1 when the combat service has no health for it.</summary>
    public static float HealthRatio(int entity)
    {
        try
        {
            var svc = Selection?.TryCast<SelectionManager>()?.CombatSystemService;
            if (svc != null && svc.TryGetHealthRatio(entity, out var ratio)) return ratio;
        }
        catch { /* health service gone */ }
        return -1f;
    }

    /// <summary>Per own unit: constructor? in the idle-builder filter's source? idle builder? (diagnostics)</summary>
    public static string BuilderReport()
    {
        var parts = new List<string>();
        HashSet<int> source = new();
        KingArt.Data.IdleBuilderRecommendationEntityFilterData filter = null;
        try
        {
            filter = new KingArt.Data.IdleBuilderRecommendationEntityFilterData();
            var src = filter.GetSource((BattleSlotId)LocalSlot);
            if (src != null) foreach (var id in src) source.Add(id);
        }
        catch (Exception e) { parts.Add("filter error " + e.Message); }
        var ctor = GameState.BattleView?.ConstructorSystemActor;
        foreach (var e in Own(""))
        {
            bool c = false, idle = false;
            try { c = ctor != null && ctor.IsConstructor(e); } catch { }
            try { idle = filter != null && filter.IsIdleBuilder(e); } catch { }
            parts.Add($"#{e} {Id(e)} constructor={c} filterSource={source.Contains(e)} idleBuilder={idle}");
        }
        return string.Join("; ", parts);
    }

    /// <summary>Noosphere network of a slot: (current level, highest level achieved, points of the primary
    /// accumulator); -1 where unknown.</summary>
    public static (int current, int achieved, int points) Noosphere(int slot)
    {
        int cur = -1, ach = -1, pts = -1;
        try
        {
            var sys = KingArt.BattleLib.Battle.Instance == null ? null : KingArt.BattleLib.Battle.NoosphereNetworkSystem;
            if (sys != null)
            {
                cur = sys.GetHighestCurrentNoosphereNetworkLevel((BattleSlotId)slot);
                ach = sys.GetHighestNoosphereNetworkLevelAchieved((BattleSlotId)slot);
            }
        }
        catch { }
        try
        {
            var actor = GameState.BattleView?.NoosphereNetworkSystemActor;
            foreach (var e in Own("", EntityType.Structure))
            {
                var acc = actor?.GetNetworkAccumulatorActor(e);
                if (acc != null && (int)acc.BattleSlotId == slot) pts = Math.Max(pts, acc.CurrentPoints);
            }
        }
        catch { }
        return (cur, ach, pts);
    }
}
