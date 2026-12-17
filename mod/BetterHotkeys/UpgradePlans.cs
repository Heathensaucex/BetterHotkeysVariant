// Upgrade plans: one key buys the planned upgrades (and research, see ResearchPlans) of the selected squads or buildings.
//
// Each request is Battle.RequestStartUpgrade(entity, your battle slot, option id, slot id) built from the
// game's own upgrade actors (EntityUpgradesActor -> EntityUpgradeSlotActor -> UpgradeOptionActor): the same
// four values the wargear panel's upgrade button (UpgradeItemViewModel.Execute -> GetTargetSlot) sends.
// Only options the game marks Available whose slot-option conditions hold (e.g. a Noosphere network level), in a
// Free slot, affordable with your current resources. Requests the game doesn't start are logged 1.5 s later.
using System;
using System.Collections.Generic;
using System.Linq;
using KingArt.BattleLib;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Public.Actors;
using KingArt.BattleLib.Public.Upgrades;
using KingArt.BattleLib.Resources;

namespace BetterHotkeys;

public static class UpgradePlans
{
    private static readonly HashSet<string> Logged = new();
    private static readonly Dictionary<(int entity, int slot), (string upgrade, float until)> InFlight = new();

    internal static void ResetBattle() { Logged.Clear(); _pending.Clear(); InFlight.Clear(); ResearchPlans.ResetBattle(); }

    // Requests waiting to show up as started (the game ignores a request it doesn't accept).
    private static readonly List<(int entity, int slot, string upgrade)> _pending = new();
    private static float _checkAt;

    private static void Watch(List<(int entity, int slot, string upgrade)> requests)
    {
        if (requests.Count == 0) return;
        _pending.AddRange(requests);
        _checkAt = UnityEngine.Time.realtimeSinceStartup + 1.5f;
    }

    /// <summary>Every frame: once the requests had time to run, log which really started.</summary>
    internal static void Tick()
    {
        if (_pending.Count == 0 || UnityEngine.Time.realtimeSinceStartup < _checkAt) return;
        try
        {
            int started = 0;
            foreach (var (entity, slotId, upgrade) in _pending)
            {
                var s = Slots(UpgradesOf(entity)).FirstOrDefault(x => x.Id == slotId);
                var ok = s != null && s.SlotState != UpgradeSlotState.Free &&
                         string.Equals(Installed(s), upgrade, StringComparison.OrdinalIgnoreCase);
                if (ok) started++;
                else Plugin.Dbg($"Upgrade plan: #{entity} {upgrade} in slot {slotId} did not start (the game refused the request).");
            }
            Plugin.Dbg($"Upgrade plan: {started} of {_pending.Count} requested upgrade(s) started.");
        }
        catch (Exception e) { Plugin.L.LogError($"Upgrade plan check: {e.Message}"); }
        finally { _pending.Clear(); }
    }

    /// <summary>Null when the option can be bought now (resources aside), else why not. Read-only: the option's
    /// availability and the conditions of the unit's slot option (e.g. a Noosphere network level), which the wargear
    /// panel also uses to grey out the button.</summary>
    private static string WhyUnavailable(UpgradeOptionActor o, string unitId, int slotId)
    {
        if (!o.Available) return o.UnavailableReason.ToString();
        ConditionsActor ca = null;
        try { ca = o.ConditionsActor; } catch { }
        if (ca == null || ca.AllValid) return null;
        if (!Plugin.DebugLog.Value) return "conditions not met";
        var states = ca.Conditions;
        var failed = new List<int>();
        for (var i = 0; states != null && i < states.Count; i++) if (states[i] != null && !states[i].IsValid) failed.Add(i);
        var texts = ConditionTexts(unitId, slotId, o.Identifier);
        var why = failed.Select(i => texts != null && texts.Count == states.Count && !string.IsNullOrWhiteSpace(texts[i]) ? texts[i]
                                      : !string.IsNullOrWhiteSpace(states[i].AdditionalTooltip) ? states[i].AdditionalTooltip : null)
                        .Where(t => t != null).ToList();
        return why.Count > 0 ? string.Join("; ", why) : $"{failed.Count} of {states?.Count ?? 0} condition(s) not met";
    }

    /// <summary>The game's descriptions of the slot option's conditions, from the unit's data (in data order).</summary>
    private static List<string> ConditionTexts(string unitId, int slotId, string upgrade)
    {
        try
        {
            if (unitId == null || !KingArt.Data.UnitData.TryGetData(unitId, out var unit) || unit == null) return null;
            var systems = unit.UnitySystemData?._list;
            for (var i = 0; systems != null && i < systems.Count; i++)
            {
                var us = systems[i]?.TryCast<KingArt.Data.UpgradeSlotsData>();
                var slots = us?.UpgradeSlots?._list;
                if (slots == null) continue;
                // The slot with this id first, then any slot offering the upgrade.
                var order = Enumerable.Range(0, slots.Count).OrderBy(k => k == slotId ? 0 : 1);
                foreach (var k in order)
                {
                    var opts = slots[k]?.AvailableUpgradeOptions?._list;
                    for (var j = 0; opts != null && j < opts.Count; j++)
                    {
                        var so = opts[j];
                        if (so?.Upgrade == null || !string.Equals(so.Upgrade.Identifier, upgrade, StringComparison.OrdinalIgnoreCase)) continue;
                        var conds = so.UpgradeConditions?._list;
                        var result = new List<string>();
                        for (var c = 0; conds != null && c < conds.Count; c++)
                        {
                            string t = null;
                            try { t = conds[c]?.GetLocalizedDescription(); } catch { }
                            if (string.IsNullOrWhiteSpace(t)) t = conds[c]?.GetIl2CppType().Name;
                            result.Add(t);
                        }
                        return result;
                    }
                }
            }
        }
        catch (Exception e) { Plugin.Dbg($"Upgrade plan: condition texts unavailable ({e.Message})."); }
        return null;
    }

    private static EntityUpgradesActor UpgradesOf(int entity)
    {
        var sys = GameState.BattleView?.UpgradeSystemActor;
        if (sys == null) return null;
        EntityUpgradesActor a = null;
        try { if (!sys.TryGetUpgradeOptionsActor(entity, out a)) return null; } catch { return null; }
        return a;
    }

    private static List<EntityUpgradeSlotActor> Slots(EntityUpgradesActor a)
    {
        var result = new List<EntityUpgradeSlotActor>();
        var dict = a?._upgradeSlotDictionary;
        if (dict == null) return result;
        foreach (var kv in dict) if (kv.Value != null) result.Add(kv.Value);
        return result.OrderBy(s => s.Id).ToList();
    }

    /// <summary>Every upgrade option of a squad as (identifier, icon), for the editor's plan list.</summary>
    internal static List<(string id, string icon)> Options(int entity)
    {
        var result = new List<(string, string)>();
        foreach (var s in Slots(UpgradesOf(entity)))
        {
            var list = s.UpgradeOptions;
            for (var i = 0; list != null && i < list.Count; i++)
            {
                var o = list[i];
                if (o == null || result.Any(r => r.Item1 == o.Identifier)) continue;
                string icon = null;
                try { if (KingArt.Data.UpgradeData.TryGetData(o.Identifier, out var d)) icon = d?.Icon; } catch { /* no lookup */ }
                result.Add((o.Identifier, icon));
            }
        }
        return result;
    }

    /// <summary>Debug.Verbose: list each unit's upgrade slots and options once per battle, to fill UpgradePlans.</summary>
    internal static void LogOptions(int entity, string unitId)
    {
        if (unitId == null || !Logged.Add(unitId)) return;
        var a = UpgradesOf(entity);
        if (a == null) return;
        var lines = new List<string>();
        foreach (var s in Slots(a))
        {
            var opts = new List<string>();
            var list = s.UpgradeOptions;
            for (var i = 0; list != null && i < list.Count; i++)
            {
                var o = list[i];
                if (o == null) continue;
                opts.Add($"{o.Identifier} ({Cost(o)}{(o.Available ? "" : ", " + o.UnavailableReason)})");
            }
            lines.Add($"slot {s.Id} [{s.SlotType}, {s.SlotState}{(string.IsNullOrEmpty(s.SlottedUpgrade) ? "" : ": " + s.SlottedUpgrade)}]: " +
                      (opts.Count == 0 ? "-" : string.Join(", ", opts)));
        }
        if (lines.Count > 0) Plugin.Dbg($"Upgrades of {unitId}: " + string.Join(" | ", lines));
    }

    private static string Cost(UpgradeOptionActor o)
    {
        try
        {
            var c = o.UpgradeCost;
            if (c == null || c.Length == 0) return "free";
            var parts = new List<string>();
            for (var i = 0; i < c.Length; i++) parts.Add($"{c[i].Amount:0} {(int)c[i].TypeOfResource switch { 0 => "req", 1 => "power", var n => "res" + n }}");
            return string.Join(" + ", parts);
        }
        catch { return "?"; }
    }

    private static string Installed(EntityUpgradeSlotActor s)
    {
        if (s.SlotState == UpgradeSlotState.Free) return null;
        if (!string.IsNullOrEmpty(s.SlottedUpgrade)) return s.SlottedUpgrade;
        return s.UpgradeOptionActor?.Identifier;
    }

    public static void Buy(int planNumber = 1)
    {
        Plugin.Dbg($"Upgrade plan {planNumber}: buying.");
        var battle = Battle.Instance;
        var resources = GameState.BattleView?.ResourceSystemActor;
        if (battle == null || resources == null || GameState.BattleManager == null || GameState.Selection == null)
        {
            Plugin.Dbg("Upgrade plan: no battle.");
            return;
        }
        var slotId = GameState.BattleManager.LocalPlayerBattleSlotId;
        var now = UnityEngine.Time.realtimeSinceStartup;
        foreach (var k in InFlight.Where(kv => now >= kv.Value.until).Select(kv => kv.Key).ToList()) InFlight.Remove(k);
        var budget = new Dictionary<int, float>();
        float Budget(ResourceType t)
        {
            if (!budget.TryGetValue((int)t, out var v)) budget[(int)t] = v = resources.GetResource(slotId, t);
            return v;
        }

        // Main selection first, then the rest in selection order.
        var selected = MultiCast.Selected();
        var main = GameState.Selection.MainSelection;
        if (selected.Remove(main)) selected.Insert(0, main);
        int bought = 0, squadsWithPlan = 0;
        var pending = new List<(int entity, int slot, string upgrade)>();
        var requestedResearch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var busyBuildings = new HashSet<int>();
        List<(int building, ResearchOptionActor option)> researchOffers = null;
        foreach (var entity in selected)
        {
            var unitId = GameState.EntityIdentifier(entity);
            var all = Engine.Profile.PlanFor(unitId, planNumber);
            if (all.Count == 0) continue;
            squadsWithPlan++;
            // Research entries first (they usually unlock the upgrades), started at your buildings (deduplicated across squads).
            var research = all.Where(UnitCatalog.IsResearch).ToList();
            if (research.Count > 0)
            {
                researchOffers ??= ResearchPlans.Offers();
                if (!ResearchPlans.Run(research, Budget, (t, v) => budget[(int)t] = Budget(t) - v, ref bought,
                        requestedResearch, busyBuildings, researchOffers))
                { Watch(pending); return; }
            }
            var plan = all.Where(x => !UnitCatalog.IsResearch(x)).ToList();
            if (plan.Count == 0) continue;
            var a = UpgradesOf(entity);
            if (a == null) { Plugin.Dbg($"Upgrade plan: {unitId} #{entity} has no upgrade slots."); continue; }
            var slots = Slots(a);
            // What the squad already has, is buying, or has in flight from a recent press.
            var have = slots.Select(Installed).Where(x => x != null).ToList();
            var used = new HashSet<int>();
            foreach (var s in slots)
                if (s.SlotState == UpgradeSlotState.Free && InFlight.TryGetValue((entity, s.Id), out var inf) && now < inf.until)
                {
                    used.Add(s.Id);
                    have.Add(inf.upgrade);
                }
            var remaining = new List<string>();
            foreach (var want in plan)
            {
                var i = have.FindIndex(h => string.Equals(h, want, StringComparison.OrdinalIgnoreCase));
                if (i >= 0) have.RemoveAt(i); else remaining.Add(want);
            }
            if (remaining.Count == 0) { Plugin.Dbg($"Upgrade plan: {unitId} #{entity} complete."); continue; }
            foreach (var want in remaining)
            {
                EntityUpgradeSlotActor slot = null;
                UpgradeOptionActor option = null;
                string unavailable = null;
                foreach (var s in slots)
                {
                    if (used.Contains(s.Id) || s.SlotState != UpgradeSlotState.Free) continue;
                    var opts = s.UpgradeOptions;
                    for (var i = 0; opts != null && i < opts.Count; i++)
                    {
                        var o = opts[i];
                        if (o == null || !string.Equals(o.Identifier, want, StringComparison.OrdinalIgnoreCase)) continue;
                        // What the wargear panel shows as not clickable: skip it, maybe another slot offers it.
                        var why = WhyUnavailable(o, unitId, s.Id);
                        if (why != null) { unavailable ??= why; continue; }
                        slot = s; option = o; break;
                    }
                    if (option != null) break;
                }
                if (option == null)
                {
                    Plugin.Dbg(unavailable != null
                        ? $"Upgrade plan: {unitId} #{entity}: {want} unavailable: {unavailable}."
                        : $"Upgrade plan: {unitId} #{entity}: no free slot offers {want} now.");
                    continue;
                }
                var cost = option.UpgradeCost;
                var totals = new Dictionary<ResourceType, float>();
                for (var i = 0; cost != null && i < cost.Length; i++)
                    totals[cost[i].TypeOfResource] = totals.GetValueOrDefault(cost[i].TypeOfResource) + cost[i].Amount;
                var affordable = true;
                foreach (var (rt, amt) in totals)
                    if (Budget(rt) + 0.01f < amt) affordable = false;
                if (!affordable)
                {
                    // Finish this squad's plan before starting the next: stop here.
                    Plugin.Dbg($"Upgrade plan: {unitId} #{entity}: can't afford {want} ({Cost(option)}); stopping (requested {bought}).");
                    Watch(pending);
                    return;
                }
                foreach (var (rt, amt) in totals) budget[(int)rt] = Budget(rt) - amt;
                used.Add(slot.Id);
                InFlight[(entity, slot.Id)] = (want, now + 1.0f);
                battle.RequestStartUpgrade(entity, slotId, option.ModelId, slot.Id);
                pending.Add((entity, slot.Id, want));
                bought++;
                Plugin.Dbg($"Upgrade plan: {unitId} #{entity}: requesting {want} in slot {slot.Id} ({Cost(option)}).");
            }
        }
        Watch(pending);
        Plugin.Dbg($"Upgrade plan: {bought} upgrade(s) requested for {squadsWithPlan} selected squad(s) with a plan.");
    }
}
