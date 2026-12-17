// Control groups (local selection state only: nothing is sent to the other players).
//
// ControlGroupMode "Several": the game's AssignSelectedEntitiesToGroup takes the units out of their other
// groups. The mod remembers the groups just before and puts those units back into their other groups after.
// RemoveFromGroupModifier: with that modifier held, a control-group key (select, create, append or focus)
// takes the selected units out of that group instead (SelectionManager.RemoveEntitiesFromGroup, the game's own
// helper).
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using KingArt.Selection;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class Groups
{
    private static float _lastRemoval = -10f;
    private static int _lastRemovalGroup = -1;

    internal static bool RemoveModifierHeld()
    {
        var m = Modifier.Parse(Engine.Profile.RemoveFromGroupModifier);
        var kb = Keyboard.current;
        return m.Valid && kb != null && m.Held(kb);
    }

    /// <summary>Returns true when the call was turned into a removal (skip the game's method).</summary>
    internal static bool TryRemove(SelectionManager sm, int groupId, string from)
    {
        if (!RemoveModifierHeld()) return false;
        // The double-tap "focus camera" or a second group callback from the same key press: swallow silently.
        if (groupId == _lastRemovalGroup && Time.unscaledTime - _lastRemoval < 0.5f) return true;
        _lastRemoval = Time.unscaledTime;
        _lastRemovalGroup = groupId;
        var selected = sm.CurrentlySelectedEntities;
        var count = selected?.Count ?? 0;
        if (count == 0) { Plugin.Dbg($"Remove from group {groupId}: nothing selected."); return true; }
        var before = Plugin.DebugLog.Value ? Members(sm, groupId).Count : 0;
        sm.RemoveEntitiesFromGroup(selected, groupId);
        if (Plugin.DebugLog.Value)
            Plugin.Dbg($"Remove from group {groupId} (via {from}): {count} selected unit(s); group had {before}, now {Members(sm, groupId).Count}.");
        return true;
    }

    /// <summary>Raw (key, value) pairs of QuickGroupSelectUnits without guessing its orientation.</summary>
    internal static List<(int key, int value)> SnapshotRaw(SelectionManager sm)
    {
        var raw = new List<(int, int)>();
        var dict = sm?.QuickGroupSelectUnits;
        if (dict == null) return raw;
        foreach (var kv in dict)
        {
            if (kv.Value == null) continue;
            for (var i = 0; i < kv.Value.Count; i++) raw.Add((kv.Key, kv.Value[i]));
        }
        return raw;
    }

    private static bool IsGroupKeyed(SelectionManager sm, int knownGroup)
    {
        var dict = sm?.QuickGroupSelectUnits;
        if (dict == null || dict.Count == 0) return true;
        if (knownGroup >= 0 && dict.ContainsKey(knownGroup))
        {
            var list = dict[knownGroup];
            var sel = sm.CurrentlySelectedEntities;
            if (list != null && sel != null)
                for (var i = 0; i < sel.Count; i++)
                    if (list.Contains(sel[i])) return true;
        }
        var keys = new List<int>();
        foreach (var kv in dict) keys.Add(kv.Key);
        return keys.All(k => k >= 0 && k < 32) || (knownGroup >= 0 && keys.Contains(knownGroup) && keys.Count <= 10);
    }

    /// <summary>(group, entity) pairs of every control group. The game's dictionary is read both ways round:
    /// group -> entities, or entity -> groups.</summary>
    internal static HashSet<(int group, int entity)> Snapshot(SelectionManager sm, out bool groupKeyed, int knownGroup)
    {
        groupKeyed = IsGroupKeyed(sm, knownGroup);
        var pairs = new HashSet<(int, int)>();
        foreach (var (k, v) in SnapshotRaw(sm))
            pairs.Add(groupKeyed ? (k, v) : (v, k));
        return pairs;
    }

    internal static List<int> Members(SelectionManager sm, int groupId)
    {
        var all = Snapshot(sm, out _, groupId);
        return all.Where(p => p.group == groupId).Select(p => p.entity).ToList();
    }

    internal static void Restore(SelectionManager sm, List<(int key, int value)> beforeRaw, int assignedGroup)
    {
        var dict = sm?.QuickGroupSelectUnits;
        if (dict == null || beforeRaw == null || beforeRaw.Count == 0) return;
        var groupKeyed = IsGroupKeyed(sm, assignedGroup);
        var before = new HashSet<(int group, int entity)>();
        foreach (var (k, v) in beforeRaw) before.Add(groupKeyed ? (k, v) : (v, k));
        var now = new HashSet<(int group, int entity)>();
        foreach (var (k, v) in SnapshotRaw(sm)) now.Add(groupKeyed ? (k, v) : (v, k));
        var restored = 0;
        foreach (var (g, e) in before)
        {
            if (g == assignedGroup || now.Contains((g, e))) continue;
            try { if (GameState.EntityService != null && !GameState.EntityService.DoesEntityStillExist(e)) continue; } catch { }
            var key = groupKeyed ? g : e;
            var value = groupKeyed ? e : g;
            if (!dict.ContainsKey(key) || dict[key] == null) dict[key] = new Il2CppSystem.Collections.Generic.List<int>();
            var list = dict[key];
            if (!list.Contains(value)) list.Add(value);
            restored++;
        }
        if (restored > 0 || Plugin.DebugLog.Value)
            Plugin.Dbg($"Control groups (Several): assigned to group {assignedGroup}; kept {restored} unit/group membership(s) " +
                       $"the game had removed. Layout: {(groupKeyed ? "group -> units" : "unit -> groups")}.");
    }
}

[HarmonyPatch(typeof(SelectionManager), nameof(SelectionManager.AssignSelectedEntitiesToGroup))]
internal static class Patch_AssignToGroup
{
    static bool Prefix(SelectionManager __instance, int groupId, bool append, out List<(int, int)> __state)
    {
        __state = null;
        try
        {
            if (Groups.TryRemove(__instance, groupId, append ? "append-to-group" : "create-group")) return false;
            if (Engine.Profile.SeveralGroups) __state = Groups.SnapshotRaw(__instance);
            Plugin.Dbg($"Assign selection to group {groupId} (append={append}).");
        }
        catch (Exception e) { Plugin.L.LogError(e); }
        return true;
    }

    static void Postfix(SelectionManager __instance, int groupId, List<(int, int)> __state)
    {
        if (__state == null) return;
        try { Groups.Restore(__instance, __state, groupId); }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(SelectionManager), nameof(SelectionManager.SelectGroup))]
internal static class Patch_SelectGroup
{
    static bool Prefix(SelectionManager __instance, int groupId)
    {
        try { return !Groups.TryRemove(__instance, groupId, "select-group"); }
        catch (Exception e) { Plugin.L.LogError(e); return true; }
    }
}

[HarmonyPatch(typeof(SelectionManager), nameof(SelectionManager.FocusCameraOnGroup))]
internal static class Patch_FocusGroup
{
    static bool Prefix(SelectionManager __instance, int groupId)
    {
        try { return !Groups.TryRemove(__instance, groupId, "focus-group"); }
        catch (Exception e) { Plugin.L.LogError(e); return true; }
    }
}
