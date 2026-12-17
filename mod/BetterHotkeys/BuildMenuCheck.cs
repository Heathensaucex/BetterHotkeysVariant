// Guard: the editor draws each faction's build menu from the game data, without a battle. In battle, the game's
// own list is known: the player's construction options (the faction menu of Necrons and Space Marines, a builder's
// menu for Adeptus Mechanicus and Orks), shown when not hidden, in the list's order. Once per battle (and builder type),
// compare the two slot by slot and warn when they differ, so a test catches a menu the editor would draw wrong.
using System;
using System.Collections.Generic;
using System.Linq;
using KingArt.BattleLib.Actors.Construction;
using KingArt.BattleLib.Entities;
using KingArt.Data;

namespace BetterHotkeys;

public static class BuildMenuCheck
{
    private static readonly HashSet<string> Checked = new();
    private static Dictionary<string, (string structure, int order)> _options;
    private static string _faction;

    /// <summary>The last comparison per menu ("faction:Necron", "builder:unit_adm_datasmith..."), for tests.</summary>
    public static readonly Dictionary<string, string> Results = new();

    public static void ResetBattle() { Checked.Clear(); _faction = null; }

    /// <summary>Construction option id -> its structure and DisplayOrder, from the game data.</summary>
    internal static Dictionary<string, (string structure, int order)> Options()
    {
        if (_options != null && _options.Count > 0) return _options;
        var d = new Dictionary<string, (string, int)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var all = AbstractScriptableData<ConstructionOptionData>.AllEntries();
            if (all != null)
                foreach (var o in all)
                    try { if (!string.IsNullOrEmpty(o?.Identifier)) d[o.Identifier] = (o._previewStructure?.Identifier, o.DisplayOrder); } catch { /* skip */ }
        }
        catch (Exception e) { Plugin.Dbg($"Build menu check: options not read: {e.Message}"); }
        if (d.Count > 0) _options = d;
        return d;
    }

    /// <summary>The menu the HUD shows for these option actors: visible ones, in the list's order, as structure ids.</summary>
    private static List<string> Shown(Il2CppSystem.Collections.Generic.List<ConstructionOptionActor> list, List<string> raw)
    {
        var opts = Options();
        var shown = new List<(string id, int order)>();
        for (var i = 0; i < list.Count; i++)
        {
            var a = list[i];
            if (a == null) continue;
            string id = null; var hidden = false;
            try { id = a.Identifier; hidden = a.Hidden; } catch { continue; }
            var (st, order) = id != null && opts.TryGetValue(id, out var o) ? o : (id, 0);
            raw.Add($"{id}{(st != id ? "=" + st : "")}#{order}{(hidden ? " hidden" : "")} {a.Status}");
            if (!hidden) shown.Add((st ?? id, order));
        }
        return shown.Select(x => x.id).ToList(); // the HUD keeps the list's order (not DisplayOrder)
    }

    /// <summary>In battle, every second or so: check the player's faction menu, and the menu of a selected builder.</summary>
    public static void Update()
    {
        try
        {
            var sys = GameState.BattleView?.ConstructionSystemActor;
            var bm = GameState.BattleManager;
            if (sys == null || bm == null) return;
            var faction = LocalFaction();
            if (faction != null && !Checked.Contains("faction:" + faction))
            {
                var list = new Il2CppSystem.Collections.Generic.List<ConstructionOptionActor>();
                sys.GetGlobalConstructionOptions(bm.LocalPlayerBattleSlotId, list);
                if (list.Count > 0)
                {
                    Checked.Add("faction:" + faction);
                    if (!UnitCatalog.HasBuilders(faction)) Compare("faction:" + faction, list, UnitCatalog.FactionBuildMenu(faction));
                }
            }
            var main = GameState.Selection?.MainSelection ?? -1;
            var unit = GameState.EntityIdentifier(main);
            if (unit != null && !Checked.Contains("builder:" + unit) && sys.EntityHasConstructionOptions(main))
            {
                Checked.Add("builder:" + unit);
                var list = new Il2CppSystem.Collections.Generic.List<ConstructionOptionActor>();
                sys.GetEntityConstructionOptions(main, list);
                var cu = UnitCatalog.Get(unit);
                if (cu != null) Compare("builder:" + unit, list, cu.BuildMenu.Count > 0 ? cu.BuildMenu : UnitCatalog.FactionBuildMenu(cu.Faction));
            }
        }
        catch (Exception e) { Plugin.Dbg($"Build menu check: {e.Message}"); }
        try { CheckHud(); } catch (Exception e) { Plugin.Dbg($"Build menu HUD check: {e.Message}"); }
    }

    /// <summary>The HUD's own menu (its items' slots), against the editor's: the faction's, or the selected builder's.</summary>
    private static void CheckHud()
    {
        var hud = BuildMenuKeys.HudMenu();
        if (hud == null) return;
        var unit = GameState.EntityIdentifier(GameState.Selection?.MainSelection ?? -1);
        var cu = unit != null ? UnitCatalog.Get(unit) : null;
        var faction = LocalFaction();
        var (what, editor) = cu != null && cu.BuildMenu.Count > 0 ? ("hud builder:" + unit, cu.BuildMenu)
            : faction != null && !UnitCatalog.HasBuilders(faction) ? ("hud faction:" + faction, UnitCatalog.FactionBuildMenu(faction)) : (null, null);
        if (what == null || !Checked.Add(what + ":" + string.Join(",", hud))) return;
        var ed = editor.Select(e => e.Id).Take(hud.Count).ToList();
        if (hud.SequenceEqual(ed, StringComparer.OrdinalIgnoreCase))
        {
            Results[what] = "matches";
            Plugin.Dbg($"Editor build menu matches the HUD for {what.Substring(4)}: {string.Join(", ", hud)}.");
            return;
        }
        Results[what] = $"differs: HUD [{string.Join(", ", hud)}], editor [{string.Join(", ", ed)}]";
        Plugin.L.LogWarning($"Editor build menu differs from the HUD for {what.Substring(4)}: HUD [{string.Join(", ", hud)}], editor [{string.Join(", ", ed)}].");
    }

    /// <summary>The player's faction: that of their own structures (their HQ), else units.</summary>
    internal static string LocalFaction()
    {
        if (_faction != null) return _faction;
        foreach (var t in new[] { EntityType.Structure, EntityType.Unit })
            foreach (var e in GlobalHotkeys.OwnEntities(t))
            {
                var f = UnitCatalog.Get(GameState.EntityIdentifier(e))?.Faction;
                if (f != null && f != "Neutral") return _faction = f;
            }
        return null;
    }

    private static void Compare(string what, Il2CppSystem.Collections.Generic.List<ConstructionOptionActor> list, List<CatalogUpgrade> editor)
    {
        var raw = new List<string>();
        var game = Shown(list, raw);
        var ed = editor.Select(e => e.Id).ToList();
        Plugin.Dbg($"Build menu {what}: game options {string.Join(", ", raw)}.");
        if (game.SequenceEqual(ed, StringComparer.OrdinalIgnoreCase))
        {
            Results[what] = "matches";
            Plugin.Dbg($"Editor build menu matches the game's for {what}: {string.Join(", ", game)}.");
            return;
        }
        Results[what] = $"differs: game [{string.Join(", ", game)}], editor [{string.Join(", ", ed)}]";
        Plugin.L.LogWarning($"Editor build menu differs from the game's for {what}: game [{string.Join(", ", game)}], editor [{string.Join(", ", ed)}].");
    }
}
