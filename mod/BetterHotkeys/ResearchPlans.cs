// Research in upgrade plans. A plan entry that names a research (ResearchData identifier) is started at one of
// your own buildings that offers it, with Battle.RequestStartResearch(building, your battle slot, option id): the
// same command the building's research button sends. Read-only checks first, from the game's own research actors
// (ResearchSystemActor -> EntityResearchOptionsActor -> ResearchOptionActor): skipped when already researched,
// queued or being researched anywhere, not available (locked, conditions), or not affordable.
using System;
using System.Collections.Generic;
using System.Linq;
using KingArt.BattleLib;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Entities;
using KingArt.BattleLib.Resources;
using KingArt.BattleLib.Research;

namespace BetterHotkeys;

public static class ResearchPlans
{
    private static readonly Dictionary<string, float> InFlight = new(StringComparer.OrdinalIgnoreCase);

    internal static void ResetBattle() => InFlight.Clear();

    /// <summary>Every research option of your own buildings now: (building entity, option).</summary>
    internal static List<(int building, ResearchOptionActor option)> Offers()
    {
        var result = new List<(int, ResearchOptionActor)>();
        var sys = GameState.BattleView?.ResearchSystemActor;
        if (sys == null) return result;
        foreach (var b in GlobalHotkeys.OwnEntities(EntityType.Structure))
        {
            KingArt.BattleLib.Public.Actors.EntityResearchOptionsActor a = null;
            try { if (!sys.TryGetResearchOptionsActor(b, out a) || a == null) continue; } catch { continue; }
            var opts = a.ResearchOptions;
            for (var i = 0; opts != null && i < opts.Count; i++) if (opts[i] != null) result.Add((b, opts[i]));
        }
        return result;
    }

    /// <summary>Why a research can't start now. Research costs only time; what gates it are prerequisites (a
    /// Noosphere network level, an earlier research, the HQ tier...), the option's conditions. The locked reason
    /// only means something when the status is Locked.</summary>
    internal static string WhyUnavailable(ResearchOptionActor o)
    {
        if (o.IsResearched) return "already researched";
        if (o.Status == ResearchOptionModel.ResearchOptionStatus.Locked) return $"locked: {o.LockedReason}";
        var why = new List<string>();
        var failed = 0; var total = 0;
        foreach (var ca in new[] { Safe(() => o.GlobalConditionsActor), Safe(() => o.LocalConditionsActor) })
        {
            var states = ca?.Conditions;
            for (var i = 0; states != null && i < states.Count; i++)
            {
                if (states[i] == null) continue;
                total++;
                if (states[i].IsValid) continue;
                failed++;
                var t = states[i].AdditionalTooltip;
                if (!string.IsNullOrWhiteSpace(t)) why.Add(t);
            }
        }
        if (why.Count > 0) return string.Join("; ", why);
        return failed > 0 ? $"prerequisite not met: {failed} of {total} condition(s)" : "prerequisite not met";
    }

    private static T Safe<T>(Func<T> f) where T : class { try { return f(); } catch { return null; } }

    private static string Cost(ResearchOptionActor o)
    {
        try
        {
            var c = o.BuildCost;
            if (c == null || c.Length == 0) return "free";
            var parts = new List<string>();
            for (var i = 0; i < c.Length; i++) parts.Add($"{c[i].Amount:0} {c[i].TypeOfResource}");
            return string.Join(" + ", parts);
        }
        catch { return "?"; }
    }

    /// <summary>Start the plan's research entries, in plan order, within the shared budget. Returns false when the
    /// budget ran out (the caller stops the whole plan there, like for upgrades).</summary>
    internal static bool Run(IEnumerable<string> researchIds, Func<ResourceType, float> budget, Action<ResourceType, float> spend,
        ref int requested, HashSet<string> alreadyRequested = null, HashSet<int> busy = null,
        List<(int building, ResearchOptionActor option)> cachedOffers = null)
    {
        var battle = Battle.Instance;
        if (battle == null || GameState.BattleManager == null) return true;
        var slot = GameState.BattleManager.LocalPlayerBattleSlotId;
        var now = UnityEngine.Time.realtimeSinceStartup;
        var offers = cachedOffers ?? Offers();
        busy ??= new HashSet<int>();
        alreadyRequested ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in researchIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!alreadyRequested.Add(id)) continue;
            if (InFlight.TryGetValue(id, out var until) && now < until)
            {
                Plugin.Dbg($"Research plan: {id} already requested just now; skipped.");
                continue;
            }
            var mine = offers.Where(x => string.Equals(x.option.Identifier, id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (mine.Count == 0) { Plugin.Dbg($"Research plan: none of your buildings offers {id} now."); continue; }
            if (mine.Any(x => x.option.IsResearched)) { Plugin.Dbg($"Research plan: {id} already researched."); continue; }
            if (mine.Any(x => x.option.QueuePosition >= 0 || x.option.IsOtherResearching)) { Plugin.Dbg($"Research plan: {id} already in progress."); continue; }
            var pick = mine.Where(x => x.option.IsAvailable).OrderBy(x => busy.Contains(x.building) ? 1 : 0).FirstOrDefault();
            if (pick.option == null)
            {
                if (Plugin.DebugLog.Value)
                    Plugin.Dbg($"Research plan: {id} unavailable ({WhyUnavailable(mine[0].option)}); skipped, the rest of the plan goes on.");
                continue;
            }
            var cost = pick.option.BuildCost;
            if (cost != null && cost.Length > 0)
            {
                var totals = new Dictionary<ResourceType, float>();
                for (var i = 0; i < cost.Length; i++)
                    totals[cost[i].TypeOfResource] = totals.GetValueOrDefault(cost[i].TypeOfResource) + cost[i].Amount;
                foreach (var (rt, amt) in totals)
                    if (budget(rt) + 0.01f < amt)
                    {
                        Plugin.Dbg($"Research plan: can't afford {id} ({Cost(pick.option)}); stopping.");
                        return false;
                    }
                foreach (var (rt, amt) in totals) spend(rt, amt);
            }
            battle.RequestStartResearch(pick.building, slot, pick.option.ModelId);
            InFlight[id] = now + 1.0f;
            busy.Add(pick.building);
            requested++;
            Plugin.Dbg($"Research plan: requesting {id} at {GameState.EntityIdentifier(pick.building)} #{pick.building} ({Cost(pick.option)}).");
        }
        return true;
    }
}
