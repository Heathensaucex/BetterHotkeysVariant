using System.Collections.Generic;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Entities.Control;

namespace BetterHotkeys;

/// <summary>The player's explicit move/attack/attack-move requests. Auto-repair may override automatic combat orders,
/// but never these. The entries clear once the unit has finished the manual order and has no queued order.</summary>
internal static class ManualOrders
{
    private static readonly Dictionary<int, List<UnitOrderType>> Expected = new();

    internal static void MarkMove(bool queued) => Mark(new[] { UnitOrderType.Move }, queued);
    internal static void MarkAttack(bool queued) => Mark(new[] { UnitOrderType.AttackRanged, UnitOrderType.AttackMelee }, queued);
    internal static void MarkAttackMove(bool queued) => Mark(new[] { UnitOrderType.AttackMove, UnitOrderType.AttackRanged, UnitOrderType.AttackMelee }, queued);

    private static void Mark(UnitOrderType[] types, bool queued)
    {
        foreach (var id in MultiCast.Selected())
        {
            try
            {
                if (!queued || !Expected.TryGetValue(id, out var list))
                {
                    list = new List<UnitOrderType>();
                    Expected[id] = list;
                }
                foreach (var type in types)
                    if (!list.Contains(type)) list.Add(type);
            }
            catch { /* selection gone */ }
        }
    }

    /// <summary>True while the unit's current order is (or queues) a manual order.</summary>
    internal static bool Blocks(int unitId, UnitOrderType current)
    {
        if (!Expected.TryGetValue(unitId, out var list) || list.Count == 0) return false;
        if (list.Contains(current)) return true;
        try
        {
            var orders = Battle.OrderSystem;
            if (orders != null && orders.HasQueuedOrder(unitId)) return true;
        }
        catch { /* order system gone */ }
        Expected.Remove(unitId);
        return false;
    }

    internal static void Reset() => Expected.Clear();
}

[HarmonyPatch(typeof(Battle), nameof(Battle.RequestMove))]
internal static class Patch_RequestMove
{
    private static void Postfix(object[] __args)
    {
        var queued = __args != null && __args.Length > 0 && __args[__args.Length - 1] is bool b && b;
        ManualOrders.MarkMove(queued);
    }
}

[HarmonyPatch(typeof(Battle), nameof(Battle.RequestAttack), new[] { typeof(int), typeof(bool) })]
internal static class Patch_RequestAttackInt
{
    private static void Postfix(object[] __args)
    {
        var queued = __args != null && __args.Length > 0 && __args[__args.Length - 1] is bool b && b;
        ManualOrders.MarkAttack(queued);
    }
}

[HarmonyPatch(typeof(Battle), nameof(Battle.RequestAttack), new[] { typeof(Il2CppSystem.Collections.Generic.List<int>), typeof(bool) })]
internal static class Patch_RequestAttackList
{
    private static void Postfix(object[] __args)
    {
        var queued = __args != null && __args.Length > 0 && __args[__args.Length - 1] is bool b && b;
        ManualOrders.MarkAttack(queued);
    }
}

[HarmonyPatch(typeof(Battle), nameof(Battle.RequestAttackMove))]
internal static class Patch_RequestAttackMove
{
    private static void Postfix(object[] __args)
    {
        var queued = __args != null && __args.Length > 0 && __args[__args.Length - 1] is bool b && b;
        ManualOrders.MarkAttackMove(queued);
    }
}
