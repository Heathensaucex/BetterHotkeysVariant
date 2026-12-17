// A key for one item of a faction's build menu (Gauss Pylon on F, wherever it sits). The game gives build menu
// items the slot keys only (Building_Slot_N, the same for every faction). The mod watches the menu's items (the game
// fills one per slot when the menu opens), fires an item's own hotkey handler on its own key (what its slot key
// does), and holds the slot key back for that item. Keys are stored per faction menu: Units["buildmenu:Necron"].
using System;
using System.Collections.Generic;
using System.Linq;
using KingArt.BattleLib.Entities;
using KingArt.UI.DataBindingItems.InGameHud.Construction;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class BuildMenuKeys
{
    public const string Prefix = "buildmenu:";
    private static readonly Dictionary<IntPtr, ConstructionItemViewModel> Items = new();
    private static readonly Dictionary<IntPtr, Chord> CachedChords = new();
    private static readonly List<IntPtr> Dead = new();
    private static Profile _cacheProfile;
    private static string _faction;

    public static void Track(ConstructionItemViewModel vm)
    {
        if (vm == null) return;
        if (Items.TryAdd(vm.Pointer, vm)) Plugin.Dbg($"Build menu item seen: {vm.Identifier ?? vm._identifier} ({vm._inputAction}).");
        else Items[vm.Pointer] = vm;
        CachedChords.Remove(vm.Pointer);
        var own = CachedKeyOf(vm.Pointer, vm);
        if (own.Valid) HudBadges.Set(vm, own); else HudBadges.Restore(vm);
    }

    /// <summary>Re-apply build-menu badges after a profile or keyboard-layout change.</summary>
    public static void RefreshBadges()
    {
        CachedChords.Clear();
        _cacheProfile = Engine.Profile;
        foreach (var (ptr, vm) in Items)
        {
            if (vm == null || vm.WasCollected) continue;
            var own = CachedKeyOf(ptr, vm);
            if (own.Valid) HudBadges.Set(vm, own); else HudBadges.Restore(vm);
        }
    }

    /// <summary>Live build-menu chords currently in play (for ModifierGuard).</summary>
    public static IEnumerable<Chord> ActiveChords()
    {
        if (Items.Count == 0 || !HasProfileBindings()) yield break;
        EnsureCache();
        foreach (var (ptr, vm) in Items)
        {
            if (!Live(vm)) continue;
            var c = CachedKeyOf(ptr, vm);
            if (c.Valid) yield return c;
        }
    }

    /// <summary>The structures the HUD's menu shows now, by slot (Building_Slot_N), when every slot up to the last is known.</summary>
    public static List<string> HudMenu()
    {
        var bySlot = new SortedDictionary<int, string>();
        foreach (var vm in Items.Values)
        {
            if (!Live(vm)) continue;
            var a = vm._inputAction ?? "";
            var n = a.LastIndexOf('_');
            if (!a.StartsWith("Building_Slot_") || !int.TryParse(a.Substring(n + 1), out var i)) continue;
            bySlot[i] = Structure(vm);
        }
        if (bySlot.Count == 0 || bySlot.Keys.Last() != bySlot.Count - 1) return null;
        return bySlot.Values.ToList();
    }

    public static void ResetBattle() { Items.Clear(); CachedChords.Clear(); _cacheProfile = null; _faction = null; }

    /// <summary>The player's faction (its build menu), once per battle.</summary>
    private static string Faction() => _faction ??= BuildMenuCheck.LocalFaction();

    private static bool HasProfileBindings()
    {
        var f = Faction();
        var p = Engine.Profile;
        return f != null && p?.Units != null && p.Units.TryGetValue(Prefix + f, out var u) && u != null && u.Count > 0;
    }

    private static void EnsureCache()
    {
        if (!ReferenceEquals(_cacheProfile, Engine.Profile))
            RefreshBadges();
    }

    private static Chord CachedKeyOf(IntPtr ptr, ConstructionItemViewModel vm)
    {
        EnsureCache();
        if (CachedChords.TryGetValue(ptr, out var c)) return c;
        c = KeyOf(vm);
        CachedChords[ptr] = c;
        return c;
    }

    private static string Structure(ConstructionItemViewModel vm)
    {
        var id = vm.Identifier ?? vm._identifier;
        if (string.IsNullOrEmpty(id)) return null;
        return BuildMenuCheck.Options().TryGetValue(id, out var o) && o.structure != null ? o.structure : id;
    }

    /// <summary>The key the player gave this item in their faction's build menu (none: its slot key).</summary>
    private static Chord KeyOf(ConstructionItemViewModel vm)
    {
        var f = Faction();
        var st = Structure(vm);
        if (f == null || st == null) return default;
        var p = Engine.Profile;
        if (!p.Units.TryGetValue(Prefix + f, out var u) || u == null) return default;
        var cu = UnitCatalog.Get(st);
        if (u.TryGetValue(st, out var s1) && s1?.Key != null) return Chord.Parse(s1.Key);
        if (cu?.Id != null && u.TryGetValue(cu.Id, out var s2) && s2?.Key != null) return Chord.Parse(s2.Key);
        return default;
    }

    private static bool Live(ConstructionItemViewModel vm)
    {
        try { return vm != null && !vm.WasCollected && vm._inputRegistered && vm._hasOptionSet; } catch { return false; }
    }

    /// <summary>The game's slot key reached an item that has its own key: hold it back.</summary>
    public static bool Blocks(IntPtr vm)
    {
        if (Engine.Dispatching || !Items.TryGetValue(vm, out var item) || !Live(item)) return false;
        return CachedKeyOf(vm, item).Valid;
    }

    public static void OnKeys(Keyboard kb)
    {
        if (Items.Count == 0) return; // (anyKey.wasPressedThisFrame misses F7 while Ctrl is already held)
        EnsureCache();
        if (!HasProfileBindings()) return;
        Dead.Clear();
        ConstructionItemViewModel hit = null;
        Chord hitChord = default;
        foreach (var (ptr, vm) in Items)
        {
            if (!Live(vm))
            {
                if (vm == null || vm.WasCollected) Dead.Add(ptr);
                continue;
            }
            var c = CachedKeyOf(ptr, vm);
            if (!c.Valid || !c.PressedExactly(kb)) continue;
            hit = vm;
            hitChord = c;
            break;
        }
        for (var i = 0; i < Dead.Count; i++) { Items.Remove(Dead[i]); CachedChords.Remove(Dead[i]); }
        if (hit == null) return;
        Plugin.Dbg($"Key {hitChord} -> {Structure(hit)} (build menu, {Faction()}).");
        Engine.Dispatching = true;
        try { hit.OnHotKeyPressed(true, false); hit.OnHotKeyPressed(false, false); }
        catch (Exception e) { Plugin.L.LogError(e); }
        finally { Engine.Dispatching = false; }
    }
}
