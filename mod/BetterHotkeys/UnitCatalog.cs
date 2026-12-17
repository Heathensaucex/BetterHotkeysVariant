// Every unit and building of every faction, read from the game's own configs (UnitData / StructureData /
// ResearchData registries, loaded at game start, so it works in the main menu too). The single source of units
// for the editor, in battle and in the menus.
//   one entry per unit as the game shows it: variants (more models, weapon swaps, stages...) that share the
//             translated name are one entry, keyed by a representative identifier (ProfileOf maps any variant to it,
//             so settings made in the editor apply to every variant);
//   card    = UIEntityData.GridElementsNew (Order_Slot_0..n, in grid order), then the abilities granted by
//             pre-installed upgrades (e.g. the Datasmith's Repair) appended after the grid, as the HUD does;
//   options = the upgrade slots' options (pre-installed ones excluded: they are the unit's own abilities);
//   research = the research options of the faction's buildings (ResearchOptionData), for plans.
// A card the mod has seen in battle (cards.json) is the HUD's exact layout and replaces the data-built one.
using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Code.Data.EntityOrders;
using KingArt.Data;

namespace BetterHotkeys;

public class CatalogButton
{
    public string Slot, OrderId, Icon, Icon2, Name;
    public bool IsAbility, CanAutoCast;
    /// <summary>Granted by a pre-installed upgrade: the HUD shows it in the skills & upgrades row.</summary>
    public bool FromUpgrade;
    /// <summary>Granted by an upgrade the unit hasn't bought: the slot exists, empty, until then.</summary>
    public bool Unbought;
}

public class CatalogUpgrade
{
    public string Id, Icon, Name, Cost;
    /// <summary>Research: the building that offers it (translated name); null for a unit upgrade.</summary>
    public string Building;
    /// <summary>Abilities the upgrade gives the unit once bought (a hero's wargear item, the Datasmith's Repair).</summary>
    public List<CatalogButton> Abilities = new();
    /// <summary>How many of it a unit can have: the number of its upgrade slots offering it (research: 1).</summary>
    public int Max = 1;
    public bool IsResearch => Building != null;
    /// <summary>A production slot that stands for several units: the faction's characters (the player picks one
    /// before the battle, and the HQ offers only that one). Null for a single unit.</summary>
    public List<string> Ids;
    /// <summary>The unit ids of a production slot.</summary>
    public IEnumerable<string> AllIds => Ids ?? new List<string> { Id };
}

/// <summary>One game upgrade slot that offers wargear-menu buttons. A Double slot is one menu group
/// spanning two HUD columns; it offers its options once, not once per HUD column.</summary>
public class WargearMenuGroup
{
    /// <summary>Index of the group's first HUD slot in CatalogUnit.SlotOptions.</summary>
    public int FirstSlot;
    /// <summary>Number of HUD columns the group spans (1, or 2 for a Double slot).</summary>
    public int Span = 1;
    /// <summary>The upgrade options in the order the game shows them.</summary>
    public List<string> Options = new();
}

public class CatalogUnit
{
    public string Id, Name, Faction, Portrait, Card, Role, Description;
    public bool IsBuilding;
    /// <summary>Number of upgrade slots (the "skills & upgrades" row of the HUD).</summary>
    public int UpgradeSlots;
    /// <summary>Per upgrade slot: the upgrades it offers (pre-installed one excluded), and its pre-installed upgrade.</summary>
    public List<List<string>> SlotOptions = new();
    public List<string> SlotPre = new();
    /// <summary>The wargear menu's Wargear_Slot buttons, one group per game upgrade slot with options.</summary>
    public List<WargearMenuGroup> MenuGroups = new();
    /// <summary>Per upgrade slot: the HUD doesn't show it (an attach buff, like the Chronomancer's Time Splitter Mantle).</summary>
    public List<bool> SlotHidden = new();
    /// <summary>The first card slot a bought upgrade's ability goes in (after the order grid and the abilities of
    /// pre-installed upgrades), from the data.</summary>
    public int FirstOptionSlot = 5;
    /// <summary>The pre-installed upgrades (icon and name), by id.</summary>
    public Dictionary<string, CatalogUpgrade> Preinstalled = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>A building's production (unit ids, in the game's order) and a builder's build menu (structure ids).</summary>
    public List<CatalogUpgrade> Production = new();
    public List<CatalogUpgrade> BuildMenu = new();
    /// <summary>Abilities the slots' optional upgrades grant, in slot order (fill the game's empty ability slots).</summary>
    public List<CatalogButton> OptionAbilities = new();
    public List<string> Variants = new();
    public List<CatalogButton> Buttons = new();
    public List<CatalogUpgrade> Upgrades = new();
    /// <summary>The card layout comes from a card seen in battle (exact), not only from the data.</summary>
    public bool Seen;

    /// <summary>On the card only once bought: an optional wargear upgrade (a weapon sits in a skill slot once bought,
    /// like the Vanguards' Plasma Caliver) or the ability one grants. Not part of the unit's own card.</summary>
    public bool OnlyOnceBought(string orderId) =>
        !string.IsNullOrEmpty(orderId) &&
        (Upgrades.Any(x => x.Building == null && string.Equals(x.Id, orderId, StringComparison.OrdinalIgnoreCase)) && !Preinstalled.ContainsKey(orderId) ||
         OptionAbilities.Any(o => string.Equals(o.OrderId, orderId, StringComparison.OrdinalIgnoreCase)));
}

public static class UnitCatalog
{
    private static List<CatalogUnit> _fromData;
    private static List<CatalogUnit> _merged;
    private static Dictionary<string, CatalogUnit> _byId;
    private static int _mergedCacheVersion = -1;
    private static string _lastCardArt;
    private static bool _translated;
    private static readonly Dictionary<string, string> _profileOf = new(StringComparer.OrdinalIgnoreCase);
    private static HashSet<string> _research;
    private static readonly Dictionary<string, List<CatalogUpgrade>> _researchByFaction = new();

    /// <summary>All entries, sorted by faction (buildings after units) then name.</summary>
    public static List<CatalogUnit> All()
    {
        // Built once; again once the game's translations are available (names, grouping).
        if (_fromData == null || _fromData.Count == 0 || (!_translated && Loca.Ready))
        {
            _fromData = ReadData();
            _merged = null;
        }
        if (_merged == null || _mergedCacheVersion != CardCache.Version)
        {
            _merged = _fromData.Select(Merge)
                .OrderBy(u => u.Faction).ThenBy(u => u.IsBuilding).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            _byId = new Dictionary<string, CatalogUnit>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in _merged)
                if (!string.IsNullOrEmpty(u.Id) && !_byId.ContainsKey(u.Id)) _byId[u.Id] = u;
            _mergedCacheVersion = CardCache.Version;
        }
        return _merged;
    }

    /// <summary>The entry of a unit, by its identifier or any of its variants'.</summary>
    private static readonly Dictionary<string, List<(string entity, List<CatalogUpgrade> menu)>> _buildMenus = new();
    private static readonly Dictionary<string, List<CatalogUpgrade>> _factionMenus = new();

    /// <summary>A faction's build menu: what its builders' menus list (every unit or structure of the game data with
    /// build options, listed or not), the biggest menu first, in the game's order; for a faction without builders,
    /// the faction's own build menu (its construction options).</summary>
    public static List<CatalogUpgrade> FactionBuildMenu(string faction)
    {
        if (_fromData == null) try { All(); } catch { /* not loaded */ }
        var result = new List<CatalogUpgrade>();
        if (!_buildMenus.TryGetValue(faction ?? "", out var menus))
            return _factionMenus.TryGetValue(faction ?? "", out var fm) ? fm.ToList() : result;
        foreach (var (_, menu) in menus.OrderByDescending(m => m.menu.Count))
            foreach (var b in menu)
                if (!result.Any(r => string.Equals(r.Id, b.Id, StringComparison.OrdinalIgnoreCase))) result.Add(b);
        return result;
    }

    /// <summary>Build options of every unit and structure (builders the catalog doesn't list included).</summary>
    private static void ReadBuildMenus(Dictionary<string, string> factionOfCode)
    {
        _buildMenus.Clear();
        void Add(string id, string faction, KingArt.ListWrapper.SystemDataList systems)
        {
            if (string.IsNullOrEmpty(id) || faction == null) return;
            var menu = new List<CatalogUpgrade>();
            var sys = systems?._list;
            for (var i = 0; sys != null && i < sys.Count; i++)
            {
                var bo = sys[i]?.TryCast<StructureBuildOptionData>()?.ConstructionOption;
                if (bo == null) continue;
                try
                {
                    var st = bo._previewStructure?.Identifier;
                    if (!string.IsNullOrEmpty(st))
                        menu.Add(new CatalogUpgrade { Id = st, Icon = bo.CardIdentifier, Max = bo.DisplayOrder, Name = Loca.First(Pretty(st), st + "_name") });
                }
                catch { /* skip */ }
            }
            if (menu.Count == 0) return;
            // The HUD keeps the builder's own order (not DisplayOrder): an Adeptus Mechanicus builder lists its
            // fourth production structure last.
            foreach (var m in menu) m.Max = 1;
            if (!_buildMenus.TryGetValue(faction, out var l)) _buildMenus[faction] = l = new();
            l.Add((id, menu));
        }
        try
        {
            var units = AbstractScriptableData<UnitData>.AllEntries();
            if (units != null)
                foreach (var d in units)
                    try { Add(d?.Identifier, d?.Faction.ToString(), d?.UnitySystemData); } catch { /* skip */ }
            var structures = AbstractScriptableData<StructureData>.AllEntries();
            if (structures != null)
                foreach (var d in structures)
                    try
                    {
                        var code = d?.Identifier?.Split('_').ElementAtOrDefault(1);
                        if (code != null && factionOfCode.TryGetValue(code, out var f)) Add(d.Identifier, f, d.UnitySystemData);
                    }
                    catch { /* skip */ }
        }
        catch (Exception e) { Plugin.Dbg($"Unit catalog: build menus not read: {e.Message}"); }
        // Factions without a builder (Necrons, Space Marines...) build from the faction's own menu (the game's
        // Open build menu key): every construction option of the game data, by its structure's faction code.
        _factionMenus.Clear();
        try
        {
            var options = AbstractScriptableData<ConstructionOptionData>.AllEntries();
            if (options != null)
                foreach (var bo in options)
                    try
                    {
                        var st = bo?._previewStructure?.Identifier;
                        if (string.IsNullOrEmpty(st) || !Listed(st, "bdg_")) continue;
                        var name = bo.name ?? "";
                        if (name.Contains("tls", StringComparison.OrdinalIgnoreCase) || name.Contains("test", StringComparison.OrdinalIgnoreCase)) continue;
                        // The faction menu shows the global options that aren't hidden (not the HQ, not a power
                        // generator, which a power node's upgrade builds).
                        var sim = bo.SimulationData;
                        if (sim != null && (sim.Hidden || sim.Provider != KingArt.BattleLib.Production.ConstructionOptionProvider.Global)) continue;
                        var code = st.Split('_').ElementAtOrDefault(1);
                        if (code == null || !factionOfCode.TryGetValue(code, out var f)) continue;
                        if (!_factionMenus.TryGetValue(f, out var l)) _factionMenus[f] = l = new();
                        if (l.Any(x => string.Equals(x.Id, st, StringComparison.OrdinalIgnoreCase))) continue;
                        l.Add(new CatalogUpgrade { Id = st, Icon = bo.CardIdentifier, Max = 1, Building = bo.Identifier, Name = Loca.First(Pretty(st), st + "_name") });
                    }
                    catch { /* skip */ }
            foreach (var f in _factionMenus.Keys.ToList())
            {
                // The HUD lists the faction's global options by option id (con_nec_turretlarge before
                // con_nec_turretsmall), not by DisplayOrder.
                _factionMenus[f] = _factionMenus[f].OrderBy(m => m.Building, StringComparer.Ordinal).ToList();
                foreach (var m in _factionMenus[f]) m.Building = null;
            }
        }
        catch (Exception e) { Plugin.Dbg($"Unit catalog: faction build menus not read: {e.Message}"); }
        Plugin.Dbg("Faction build menus: " + string.Join("; ", _factionMenus.Select(kv => $"{kv.Key} ({kv.Value.Count}): {string.Join(", ", kv.Value.Select(m => m.Id))}")));
        Plugin.Dbg("Build menus: " + string.Join("; ", _buildMenus.Select(kv =>
            $"{kv.Key} <- {string.Join(", ", kv.Value.Select(m => $"{m.entity} ({m.menu.Count})").Take(6))}")));
    }

    /// <summary>The faction builds with builder units (Adeptus Mechanicus, Orks), not from a faction menu.</summary>
    public static bool HasBuilders(string faction)
    {
        if (_fromData == null) try { All(); } catch { /* not loaded */ }
        return _buildMenus.ContainsKey(faction ?? "");
    }

    public static CatalogUnit Get(string id)
    {
        if (id == null) return null;
        var all = All();
        if (_byId.TryGetValue(id, out var exact)) return exact;
        var t = id.IndexOf('~');
        if (t > 0)
        {
            var key = ProfileOf(id.Substring(0, t)) + id.Substring(t);
            return _byId.TryGetValue(key, out var k) ? k : null;
        }
        var p = ProfileOf(id);
        // A shared structure (listed per faction as "id~Faction"): the entry that lists this id (a faction's
        // listening post), else the first faction's.
        if (_byId.TryGetValue(p, out var byProfile)) return byProfile;
        return all.FirstOrDefault(u => u.Id.StartsWith(p + "~", StringComparison.OrdinalIgnoreCase) && u.Variants.Contains(id, StringComparer.OrdinalIgnoreCase)) ??
               all.FirstOrDefault(u => u.Id.StartsWith(p + "~", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The identifier settings are stored under for this unit (its representative variant); never null.</summary>
    /// <summary>The key of a unit's upgrade plan in the profile: a shared structure's per-faction entry uses the
    /// structure's own.</summary>
    public static string PlanKey(string id) => id == null ? "" : (id.Contains('~') ? ProfileOf(id) : id);

    public static string ProfileOf(string id)
    {
        if (id == null) return "";
        if (_fromData == null) try { All(); } catch { }
        return _profileOf.TryGetValue(id, out var p) ? p : id;
    }

    /// <summary>True when the identifier is a research (ResearchData), not a unit upgrade.</summary>
    public static bool IsResearch(string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        if (_research == null || _research.Count == 0)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var all = AbstractScriptableData<ResearchData>.AllEntries();
                if (all != null) foreach (var r in all) if (r != null && !string.IsNullOrEmpty(r.Identifier)) set.Add(r.Identifier);
            }
            catch (Exception e) { Plugin.Dbg($"Unit catalog: research list unavailable: {e.Message}"); }
            if (set.Count > 0) _research = set;
            else return false;
        }
        return _research.Contains(id);
    }

    /// <summary>The research options of a faction's buildings (for plans).</summary>
    public static List<CatalogUpgrade> ResearchOf(string faction)
    {
        if (_fromData == null) All();
        return faction != null && _researchByFaction.TryGetValue(faction, out var l) ? l : new List<CatalogUpgrade>();
    }

    private static CatalogUnit Merge(CatalogUnit u)
    {
        CachedUnit seen = null;
        foreach (var v in u.Variants.Prepend(u.Id))
            if (CardCache.Units.TryGetValue(v, out var s) && s.Buttons.Any(b => !CardCache.IsProduction(b.Slot))) { seen = s; break; }
        if (seen == null) return u;
        var byOrder = u.Buttons.Where(b => b.OrderId != null)
            .GroupBy(b => b.OrderId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var spare = new Queue<CatalogButton>(u.OptionAbilities);
        return new CatalogUnit
        {
            Id = u.Id, Name = u.Name, Faction = u.Faction, Portrait = u.Portrait, IsBuilding = u.IsBuilding, Variants = u.Variants,
            Role = u.Role, Description = u.Description, Card = u.Card,
            UpgradeSlots = u.UpgradeSlots, SlotOptions = u.SlotOptions, SlotPre = u.SlotPre, SlotHidden = u.SlotHidden, MenuGroups = u.MenuGroups, FirstOptionSlot = u.FirstOptionSlot, Preinstalled = u.Preinstalled,
            Production = u.Production, BuildMenu = u.BuildMenu,
            Seen = true, Upgrades = u.Upgrades, OptionAbilities = u.OptionAbilities,
            // Cards saved by 0.7.0 test builds included the production menu's buttons: never part of the card.
            Buttons = seen.Buttons.Where(b => !CardCache.IsProduction(b.Slot)).Select(b =>
            {
                // A card seen in battle may have had upgrades bought: those slots are the unit's empty ones.
                var empty = HudIds.Real(b.OrderId) == null || b.OrderId == b.Slot || u.OnlyOnceBought(b.OrderId);
                if (empty && spare.Count == 0) return null; // nothing there until something is bought
                // A slot the HUD shows without an order: the ability of an upgrade not bought yet.
                if (empty && spare.Count > 0)
                {
                    var o = spare.Dequeue();
                    return new CatalogButton
                    {
                        Slot = b.Slot, OrderId = o.OrderId, Icon = o.Icon, Icon2 = o.Icon2, Name = o.Name,
                        IsAbility = true, CanAutoCast = o.CanAutoCast, FromUpgrade = true, Unbought = true,
                    };
                }
                byOrder.TryGetValue(b.OrderId, out var d);
                return new CatalogButton
                {
                    Slot = b.Slot, OrderId = b.OrderId, Icon = b.Icon, Name = d?.Name ?? Pretty(b.OrderId),
                    Icon2 = new[] { d?.Icon2, d?.Icon }.FirstOrDefault(x => !string.IsNullOrEmpty(x) && x != b.Icon),
                    IsAbility = b.IsAbility, CanAutoCast = b.CanAutoCast, FromUpgrade = d?.FromUpgrade ?? SlotNumber(b.Slot) >= u.Buttons.Count(x => !x.FromUpgrade),
                };
            }).Where(b => b != null).ToList(),
        };
    }

    private static bool IsCharacter(CatalogUpgrade u) => u?.Id != null && u.Id.Contains("uniq_", StringComparison.OrdinalIgnoreCase);

    /// <summary>A building tier's number (bdg_nec_hq_s3: 3), 0 when the id has none.</summary>
    private static int Tier(string id)
    {
        var i = id.LastIndexOf("_s", StringComparison.OrdinalIgnoreCase);
        return i > 0 && int.TryParse(id.Substring(i + 2), out var n) ? n : 0;
    }

    /// <summary>"Tomb Citadel I" -> "Tomb Citadel".</summary>
    internal static string StripTierNumeral(string name) =>
        name == null ? null : System.Text.RegularExpressions.Regex.Replace(name, @"\s+(I|II|III|IV|V|VI)$", "");

    private static int SlotNumber(string slot) => slot != null && int.TryParse(slot.Substring(slot.LastIndexOf('_') + 1), out var n) ? n : 0;

    private static bool Listed(string id, string prefix) =>
        id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        !id.EndsWith("_tls", StringComparison.OrdinalIgnoreCase) &&
        !id.Contains("debug", StringComparison.OrdinalIgnoreCase) &&
        !id.Contains("_test", StringComparison.OrdinalIgnoreCase) &&
        !id.Contains("targetdummy", StringComparison.OrdinalIgnoreCase) &&
        !id.EndsWith("_dummy", StringComparison.OrdinalIgnoreCase) && // stand-ins, not units you build
        !id.EndsWith("_base", StringComparison.OrdinalIgnoreCase) &&
        !id.Contains("_wip", StringComparison.OrdinalIgnoreCase);

    // ---------- reading ----------

    /// <summary>True when two unit identifiers share the same unit_&lt;faction&gt;_&lt;unit&gt; stem
    /// (filters out copy-pasted BaseUnitIdentifier on distinct Ork characters like Wurrboy / Alpha Squig).</summary>
    private static bool SameUnitStem(string a, string b)
    {
        var pa = a.Split('_');
        var pb = b.Split('_');
        return pa.Length >= 3 && pb.Length >= 3 &&
               string.Equals(pa[0], pb[0], StringComparison.OrdinalIgnoreCase) &&
               string.Equals(pa[1], pb[1], StringComparison.OrdinalIgnoreCase) &&
               string.Equals(pa[2], pb[2], StringComparison.OrdinalIgnoreCase);
    }

    private class Raw
    {
        public string Id, Base, Faction, Name, Portrait;
        public bool Building;
        public CatalogUnit Card;
    }

    private static List<CatalogUnit> ReadData()
    {
        _translated = Loca.Ready;
        _profileOf.Clear();
        _researchByFaction.Clear();
        var raws = new List<Raw>();
        var bare = new List<(string id, string faction)>(); // structures with nothing to press (a power generator)
        var factionOfCode = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var units = AbstractScriptableData<UnitData>.AllEntries();
            if (units != null)
                foreach (var data in units)
                {
                    try
                    {
                        var id = data?.Identifier;
                        if (string.IsNullOrEmpty(id) || !Listed(id, "unit_")) continue;
                        var faction = data.Faction.ToString();
                        var code = id.Split('_').ElementAtOrDefault(1);
                        if (code != null) factionOfCode.TryAdd(code, faction);
                        var r = new Raw { Id = id, Faction = faction };
                        try
                        {
                            var bu = data.BaseUnitIdentifier;
                            if (!string.IsNullOrEmpty(bu) && SameUnitStem(id, bu)) r.Base = bu;
                        }
                        catch { }
                        r.Card = ReadCard(id, faction, data.UnitySystemData, out r.Name, out r.Portrait);
                        r.Card.Card = _lastCardArt;
                        if (r.Card.Buttons.Count > 0) raws.Add(r);
                    }
                    catch (Exception e) { Plugin.Dbg($"Unit catalog: skipped a unit: {e.Message}"); }
                }

            var structures = AbstractScriptableData<StructureData>.AllEntries();
            if (structures != null)
                foreach (var data in structures)
                {
                    try
                    {
                        var id = data?.Identifier;
                        if (string.IsNullOrEmpty(id) || !Listed(id, "bdg_")) continue;
                        var code = id.Split('_').ElementAtOrDefault(1);
                        // bdg_com_*: the map's shared structures (power nodes, requisition points), any faction's.
                        string faction = null;
                        if (string.Equals(code, "com", StringComparison.OrdinalIgnoreCase)) faction = "Neutral";
                        else if (code == null || !factionOfCode.TryGetValue(code, out faction)) continue;
                        var r = new Raw { Id = id, Faction = faction, Building = true };
                        r.Card = ReadCard(id, faction, data.UnitySystemData, out r.Name, out r.Portrait);
                        r.Card.Card = _lastCardArt;
                        r.Card.IsBuilding = true;
                        // A structure's HUD: Structure_Order_Slot_N; a slot's Cancel only shows while it is built.
                        foreach (var b in r.Card.Buttons)
                            if (b.Slot.StartsWith("Order_Slot_")) b.Slot = "Structure_" + b.Slot;
                        if (faction == "Neutral")
                            Plugin.Dbg($"Shared structure {id}: {r.Card.Buttons.Count} buttons, slots " +
                                string.Join(" | ", r.Card.SlotOptions.Select((o, i) => $"{i}{(r.Card.SlotPre[i] != null ? " pre " + r.Card.SlotPre[i] : "")}: {string.Join(", ", o)}")) +
                                $", research {r.Card.Upgrades.Count(x => x.IsResearch)}");
                        if (r.Card.Buttons.Count > 0 || r.Card.Upgrades.Count > 0) raws.Add(r);
                        else bare.Add((id, faction));
                    }
                    catch (Exception e) { Plugin.Dbg($"Unit catalog: skipped a building: {e.Message}"); }
                }
        }
        catch (Exception e) { Plugin.L.LogError($"Unit catalog: can't read the game's data: {e}"); }
        ReadBuildMenus(factionOfCode);

        // One entry per unit as the game shows it: variants of one base unit (weapon or upgrade variants) together.
        var list = new List<CatalogUnit>();
        foreach (var g in raws.GroupBy(r => (r.Faction, r.Building, Key: string.IsNullOrEmpty(r.Base) ? r.Id : r.Base)))
        {
            var rep = g.OrderBy(r => r.Name != null ? 0 : 1)
                       .ThenBy(r => r.Id.EndsWith("_default", StringComparison.OrdinalIgnoreCase) || r.Id.EndsWith("_s1", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                       .ThenByDescending(r => r.Card.Buttons.Count).ThenBy(r => r.Id.Length).First();
            var u = rep.Card;
            u.Id = rep.Id;
            // No translated name on the card (a unit the game ships without one): its loca name, else its id.
            var baseId = string.IsNullOrEmpty(rep.Base) ? rep.Id : rep.Base;
            u.Name = !string.IsNullOrWhiteSpace(rep.Name) ? rep.Name : Loca.First(Pretty(baseId), rep.Id + "_name", baseId + "_name");
            u.Portrait = g.Select(r => r.Portrait).FirstOrDefault(p => !string.IsNullOrEmpty(p));
            u.Card = g.Select(r => r.Card.Card).FirstOrDefault(p => !string.IsNullOrEmpty(p)) ?? u.Portrait;
            u.Variants = g.Select(r => r.Id).OrderBy(x => x).ToList();
            u.Role = Loca.First(null, rep.Id + "_role");
            u.Description = Loca.Text(rep.Id + "_description");
            // Upgrades of every variant (a weapon variant may offer other options).
            if (u.OptionAbilities.Count == 0) u.OptionAbilities = g.Select(r => r.Card.OptionAbilities).FirstOrDefault(l => l.Count > 0) ?? u.OptionAbilities;
            foreach (var r in g)
                foreach (var up in r.Card.Upgrades)
                {
                    var have = u.Upgrades.FirstOrDefault(x => string.Equals(x.Id, up.Id, StringComparison.OrdinalIgnoreCase));
                    if (have == null) u.Upgrades.Add(up); else have.Max = Math.Max(have.Max, up.Max);
                }
            if (u.Production.Count == 0) u.Production = g.Select(r => r.Card.Production).FirstOrDefault(l => l.Count > 0) ?? u.Production;
            if (u.BuildMenu.Count == 0) u.BuildMenu = g.Select(r => r.Card.BuildMenu).FirstOrDefault(l => l.Count > 0) ?? u.BuildMenu;
            foreach (var v in u.Variants) _profileOf[v] = u.Id;
            list.Add(u);
        }

        // Tiers of one building (the Necrons' Tomb Citadel I-IV, bdg_nec_hq_s1..s4): the same building, upgraded in
        // place, so one entry under the first tier. Its keys and plans apply to every tier (ProfileOf).
        foreach (var tiers in list.Where(u => u.IsBuilding && Tier(u.Id) > 0)
                     .GroupBy(u => (u.Faction, Stem: u.Id.Substring(0, u.Id.LastIndexOf("_s", StringComparison.OrdinalIgnoreCase))))
                     .Where(g => g.Count() > 1).ToList())
        {
            var ordered = tiers.OrderBy(u => Tier(u.Id)).ToList();
            var keep = ordered[0];
            var ids = ordered.Select(u => u.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var names = ordered.Select(u => u.Name).ToHashSet();
            keep.Name = StripTierNumeral(keep.Name);
            foreach (var other in ordered.Skip(1))
            {
                keep.Variants.AddRange(other.Variants.Where(v => !keep.Variants.Contains(v)));
                foreach (var up in other.Upgrades)
                    if (!keep.Upgrades.Any(x => string.Equals(x.Id, up.Id, StringComparison.OrdinalIgnoreCase))) keep.Upgrades.Add(up);
                foreach (var pr in other.Production)
                    if (!keep.Production.Any(x => string.Equals(x.Id, pr.Id, StringComparison.OrdinalIgnoreCase))) keep.Production.Add(pr);
                foreach (var b in other.BuildMenu)
                    if (!keep.BuildMenu.Any(x => string.Equals(x.Id, b.Id, StringComparison.OrdinalIgnoreCase))) keep.BuildMenu.Add(b);
                foreach (var v in other.Variants) _profileOf[v] = keep.Id;
                list.Remove(other);
            }
            foreach (var up in keep.Upgrades.Where(x => x.Building != null && (ids.Contains(x.Building) || names.Contains(x.Building)))) up.Building = keep.Id;
            Plugin.Dbg($"Unit catalog: {keep.Name} listed once for its tiers {string.Join(", ", ordered.Select(u => u.Id))}.");
        }

        // Base units the game shows under one name (two Necron Warriors bases): one entry, the fuller card first.
        foreach (var same in list.GroupBy(u => (u.Faction, u.IsBuilding, u.Name)).Where(g => g.Count() > 1).ToList())
        {
            // The base whose slots offer the most (Necron Warriors: the default squad offers Undying Legions, the
            // full squad doesn't), so the wargear menu keeps every option in its slot.
            var keep = same.OrderByDescending(u => u.SlotOptions.Sum(o => o.Count)).ThenByDescending(u => u.Buttons.Count + u.Upgrades.Count)
                           .ThenBy(u => u.Id.Length).First();
            foreach (var other in same.Where(u => u != keep))
            {
                keep.Variants.AddRange(other.Variants);
                foreach (var up in other.Upgrades)
                    if (!keep.Upgrades.Any(x => string.Equals(x.Id, up.Id, StringComparison.OrdinalIgnoreCase))) keep.Upgrades.Add(up);
                foreach (var v in other.Variants) _profileOf[v] = keep.Id;
                list.Remove(other);
            }
        }

        // The map's shared structures: one entry per faction, with that faction's upgrades only (a Necron power
        // node offers Power Crucibles). The plan stays the structure's own, for every faction (PlanKey).
        var codeOf = factionOfCode.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.Select(kv => kv.Key).ToList());
        // Variants of one shared structure (corner, edge and open power nodes) offer the same upgrades: one entry.
        foreach (var same in list.Where(u => u.Faction == "Neutral" && u.Upgrades.Count > 0)
                     .GroupBy(u => string.Join(",", u.Upgrades.Select(x => x.Id).OrderBy(x => x))).Where(g => g.Count() > 1).ToList())
        {
            var keep = same.OrderBy(u => u.Id, StringComparer.Ordinal).First();
            foreach (var other in same.Where(u => u != keep))
            {
                keep.Variants.AddRange(other.Variants.Where(v => !keep.Variants.Contains(v)));
                foreach (var v in other.Variants) _profileOf[v] = keep.Id;
                list.Remove(other);
            }
        }
        foreach (var n in list.Where(u => u.Faction == "Neutral").ToList())
        {
            list.Remove(n);
            foreach (var (faction, codes) in codeOf)
            {
                bool Mine(string id) => id != null && (id.StartsWith("upg_com_", StringComparison.OrdinalIgnoreCase) ||
                    codes.Any(c => id.StartsWith($"upg_{c}_", StringComparison.OrdinalIgnoreCase)));
                var ups = n.Upgrades.Where(x => Mine(x.Id)).ToList();
                if (ups.Count == 0) continue;
                var copy = new CatalogUnit
                {
                    Id = n.Id + "~" + faction, Name = n.Name, Faction = faction, Portrait = n.Portrait, Card = n.Card, Role = n.Role,
                    Description = n.Description, IsBuilding = true, UpgradeSlots = n.UpgradeSlots,
                    SlotOptions = n.SlotOptions.Select(o => o.Where(Mine).ToList()).ToList(), SlotPre = n.SlotPre, SlotHidden = n.SlotHidden, MenuGroups = n.MenuGroups,
                    Preinstalled = n.Preinstalled, Buttons = n.Buttons, Upgrades = ups, Variants = n.Variants,
                };
                // The faction's own version (the node once that faction holds it): it takes the upgrades.
                var own = list.FirstOrDefault(u => u.Faction == faction && u.IsBuilding && u.Name == n.Name);
                if (own != null && own.Upgrades.Count > 0) continue; // it has its own upgrades already
                if (own != null)
                {
                    own.Upgrades = ups; own.SlotOptions = copy.SlotOptions; own.SlotPre = n.SlotPre; own.SlotHidden = n.SlotHidden;
                    own.MenuGroups = n.MenuGroups;
                    own.UpgradeSlots = n.UpgradeSlots;
                    foreach (var pi in n.Preinstalled) own.Preinstalled.TryAdd(pi.Key, pi.Value);
                    continue;
                }
                _profileOf[copy.Id] = n.Id;
                list.Add(copy);
            }
        }

        // A map structure once a faction upgrades it is the same structure: the requisition point with its
        // listening post (Protocol Relay, Auspex Shrine...) is one entry, and so is the power node with its
        // generators. Keys and plans set there apply to both (ProfileOf).
        foreach (var faction in list.Select(u => u.Faction).Distinct().ToList())
        {
            var req = list.FirstOrDefault(u => u.Faction == faction && u.Id.StartsWith("bdg_com_requisition", StringComparison.OrdinalIgnoreCase));
            var post = list.FirstOrDefault(u => u.Faction == faction && u.IsBuilding && u.Id.Contains("_listeningpost_", StringComparison.OrdinalIgnoreCase));
            if (req != null && post != null)
            {
                var postName = post.Name;
                req.Variants = req.Variants.Concat(post.Variants).Distinct().ToList();
                foreach (var up in post.Upgrades)
                    if (!req.Upgrades.Any(x => string.Equals(x.Id, up.Id, StringComparison.OrdinalIgnoreCase))) req.Upgrades.Add(up);
                foreach (var up in req.Upgrades.Where(x => x.Building != null && (string.Equals(x.Building, post.Id, StringComparison.OrdinalIgnoreCase) || x.Building == postName))) up.Building = req.Id;
                if (req.Buttons.Count == 0) req.Buttons = post.Buttons;
                foreach (var v in post.Variants) _profileOf[v] = req.Id.Split('~')[0];
                list.Remove(post);
                Plugin.Dbg($"Unit catalog: {faction} {req.Name} listed once with its {postName}.");
            }
            var node = list.FirstOrDefault(u => u.Faction == faction && u.IsBuilding && u.Id.Contains("_powernode_", StringComparison.OrdinalIgnoreCase));
            if (node != null)
                foreach (var (id, _) in bare.Where(b => b.faction == faction && b.id.Contains("_powergenerator", StringComparison.OrdinalIgnoreCase)))
                {
                    if (!node.Variants.Contains(id)) node.Variants.Add(id);
                    _profileOf[id] = node.Id;
                }
        }

        // The faction's characters ("uniq" units): the player picks one before the battle and the HQ offers only that
        // one, in the first character's place. One "Character" slot, with the first character's icon.
        foreach (var b in list.Where(u => u.IsBuilding && u.Production.Count(IsCharacter) > 1))
        {
            var heroes = b.Production.Where(IsCharacter).ToList();
            var at = b.Production.IndexOf(heroes[0]);
            b.Production = b.Production.Where(x => !IsCharacter(x)).ToList();
            b.Production.Insert(at, new CatalogUpgrade
            {
                Id = heroes[0].Id, Icon = heroes[0].Icon, Name = "Character",
                Ids = heroes.Select(h => h.Id).ToList(),
            });
        }

        // Research of each faction's buildings, for every unit's plan.
        foreach (var b in list.Where(u => u.IsBuilding))
        {
            if (!_researchByFaction.TryGetValue(b.Faction, out var l)) _researchByFaction[b.Faction] = l = new List<CatalogUpgrade>();
            foreach (var r in b.Upgrades)
                if (r.IsResearch && !l.Any(x => string.Equals(x.Id, r.Id, StringComparison.OrdinalIgnoreCase))) l.Add(r);
        }

        Plugin.Dbg($"Unit catalog: sample name 'unit_adm_datasmith_standard_default_name' = {Loca.Text("unit_adm_datasmith_standard_default_name") ?? "(none)"}.");
        Plugin.L.LogInfo($"Unit catalog: {list.Count(u => !u.IsBuilding)} units ({raws.Count(r => !r.Building)} variants) and " +
                         $"{list.Count(u => u.IsBuilding)} buildings from the game data, names {(_translated ? "translated" : "not translated yet")} (" +
                         string.Join(", ", list.GroupBy(u => u.Faction).Select(g => $"{g.Key} {g.Count()}")) + ").");
        return list;
    }

    private static CatalogUnit ReadCard(string id, string faction, KingArt.ListWrapper.SystemDataList systems, out string name, out string portrait)
    {
        var u = new CatalogUnit { Id = id, Faction = faction };
        name = null; portrait = null; _lastCardArt = null;
        UIEntityData ui = null;
        UpgradeSlotsData slots = null;
        var sys = systems?._list;
        for (var i = 0; sys != null && i < sys.Count; i++)
        {
            var s = sys[i];
            if (s == null) continue;
            ui ??= s.TryCast<UIEntityData>();
            slots ??= s.TryCast<UpgradeSlotsData>();
            var po = s.TryCast<UnitBuildOptionData>();
            if (po != null)
                try
                {
                    var pu = po.Unit;
                    if (pu != null && !po.AlwaysHide && !string.IsNullOrEmpty(pu.Identifier))
                        u.Production.Add(new CatalogUpgrade { Id = pu.Identifier, Name = Loca.First(Pretty(pu.Identifier), pu.Identifier + "_name") });
                }
                catch { /* skip */ }
            var bo = s.TryCast<StructureBuildOptionData>()?.ConstructionOption;
            if (bo != null)
                try
                {
                    var st = bo._previewStructure?.Identifier;
                    if (!string.IsNullOrEmpty(st))
                        u.BuildMenu.Add(new CatalogUpgrade { Id = st, Icon = bo.CardIdentifier, Max = bo.DisplayOrder, Name = Loca.First(Pretty(st), st + "_name") });
                }
                catch { /* skip */ }
            var ro = s.TryCast<ResearchOptionData>();
            var research = ro?.Research;
            if (research != null && !string.IsNullOrEmpty(research.Identifier))
                u.Upgrades.Add(new CatalogUpgrade
                {
                    Id = research.Identifier, Icon = research.Icon, Building = id,
                    Name = Loca.First(Pretty(research.Identifier), research.Identifier + "_name", research.LocaKeyName),
                });
        }
        if (ui != null)
        {
            try { name = Loca.First(null, id + "_name", ui.LocaKeyName); } catch { name = Loca.First(null, id + "_name"); }
            try { portrait = !string.IsNullOrEmpty(ui.CardSquareIdentifier) ? ui.CardSquareIdentifier : ui.CardIdentifier; } catch { }
            try { _lastCardArt = ui.CardIdentifier; } catch { }
            if (string.IsNullOrEmpty(portrait)) try { portrait = ui.MainIcon; } catch { }
        }

        // The order grid.
        var next = 0;
        var grid = ui?.GridElementsNew?._list;
        if (grid != null)
        {
            for (var i = 0; i < grid.Count; i++)
            {
                var orders = grid[i]?.Orders?._list;
                if (orders == null || orders.Count == 0) continue;
// A slot with several orders: the one the finished unit or structure shows (not the build's Cancel).
                CatalogButton pick = null;
                for (var j = 0; j < orders.Count; j++)
                {
                    if (orders[j] == null) continue;
                    var b = FromOrder(orders[j], $"Order_Slot_{i}");
                    if (pick == null || pick.OrderId == "abi_cancel") pick = b;
                    if (pick.OrderId != "abi_cancel") break;
                }
                if (pick != null) u.Buttons.Add(pick);
            }
            next = grid.Count;
        }

        // Abilities of pre-installed upgrades, after the grid; and every slot's other options.
        var us = slots?.UpgradeSlots?._list;
        u.UpgradeSlots = us?.Count ?? 0;
        for (var i = 0; us != null && i < us.Count; i++)
        {
            var slot = us[i];
            var offered = new List<string>();
            var firstSlot = u.SlotOptions.Count;
            u.SlotOptions.Add(offered);
            u.SlotPre.Add(slot?.PreInstalledUpgradeData?.Identifier);
            var hidden = false;
            var type = "";
            try { type = slot?.SlotType.ToString() ?? ""; } catch { }
            hidden = type == "AttachBuff";
            u.SlotHidden.Add(hidden);
            // A double slot is two slots in the HUD (two picks from the same options, never the same one twice).
            if (type == "Double") { u.SlotOptions.Add(offered); u.SlotPre.Add(null); u.SlotHidden.Add(false); }
            if (slot == null || hidden) continue;
            var pre = slot.PreInstalledUpgradeData;
            if (pre != null && !string.IsNullOrEmpty(pre.Identifier) && !u.Preinstalled.ContainsKey(pre.Identifier))
                u.Preinstalled[pre.Identifier] = new CatalogUpgrade
                {
                    Id = pre.Identifier, Icon = pre.Icon,
                    Name = Loca.First(Pretty(pre.Identifier), pre.Identifier + "_name", pre.LocaKeyName),
                };
            var effects = pre?.UpgradeEffects?._list;
            var before = next;
            for (var j = 0; effects != null && j < effects.Count; j++)
            {
                var ability = effects[j]?.TryCast<AssignAbilityActionConfigData>()?.Ability;
                if (ability == null) continue;
                var b = FromAbility(ability, $"Order_Slot_{next++}", null);
                b.FromUpgrade = true;
                if (string.IsNullOrEmpty(b.Icon)) b.Icon = pre.Icon; else b.Icon2 = pre.Icon; // the HUD shows the upgrade's icon
                u.Buttons.Add(b);
            }
            // A pre-installed upgrade that gives no ability (a weapon) shows itself on the card, in a slot of its own.
            // The HUD shows it with no key (the slot's key does nothing for this unit).
            if (pre != null && !string.IsNullOrEmpty(pre.Identifier) && next == before)
                u.Buttons.Add(new CatalogButton
                {
                    Slot = $"Order_Slot_{next++}", OrderId = pre.Identifier, Icon = pre.Icon, FromUpgrade = true,
                    Name = u.Preinstalled.TryGetValue(pre.Identifier, out var pc) ? pc.Name : Pretty(pre.Identifier),
                });
            var opts = slot.AvailableUpgradeOptions?._list;
            for (var j = 0; opts != null && j < opts.Count; j++)
            {
                var up = opts[j]?.Upgrade;
                if (up == null || up.IsWIP || string.IsNullOrEmpty(up.Identifier)) continue;
                if (pre != null && string.Equals(pre.Identifier, up.Identifier, StringComparison.OrdinalIgnoreCase)) continue;
                offered.Add(up.Identifier);
                var known = u.Upgrades.FirstOrDefault(x => x.Id == up.Identifier);
                if (known != null) { known.Max++; continue; } // offered by one more slot: one more can be bought
                var cu = new CatalogUpgrade
                {
                    Id = up.Identifier, Icon = up.Icon,
                    Name = Loca.First(Pretty(up.Identifier), up.Identifier + "_name", up.LocaKeyName, up.LocaKeyNameOverride),
                };
                var granted = up.UpgradeEffects?._list;
                for (var e = 0; granted != null && e < granted.Count; e++)
                {
                    var ab = granted[e]?.TryCast<AssignAbilityActionConfigData>()?.Ability;
                    if (ab == null) continue;
                    var ob = FromAbility(ab, null, null);
                    ob.FromUpgrade = true; ob.Unbought = true;
                    if (string.IsNullOrEmpty(ob.Icon)) ob.Icon = up.Icon;
                    u.OptionAbilities.Add(ob);
                    cu.Abilities.Add(ob);
                }
                u.Upgrades.Add(cu);
            }
            // The game's Wargear_Slot buttons follow the game's upgrade slots, not the HUD's grouped columns:
            // a Double slot offers its options once, while three separate slots with the same options offer
            // three sets. No-option and hidden slots have no menu buttons.
            if (offered.Count > 0)
                u.MenuGroups.Add(new WargearMenuGroup { FirstSlot = firstSlot, Span = type == "Double" ? 2 : 1, Options = offered });
        }
        u.UpgradeSlots = u.SlotOptions.Count; // double slots counted twice, as the HUD shows them
        u.FirstOptionSlot = next;
        foreach (var b in u.BuildMenu) b.Max = 1;
        return u;
    }

    private static CatalogButton FromOrder(AbstractEntityOrder order, string slot)
    {
        var icon = order.Icon;
        var ability = order.TryCast<ExecuteAbilityOrder>()?.Ability;
        if (ability != null) return FromAbility(ability, slot, icon);
        // Plain orders (attack-move, halt...): the identifier the HUD reports for them.
        string id = null;
        try { id = order.Identifier; } catch { }
        var type = order.GetIl2CppType().Name; // "AttackMoveOrder"
        if (string.IsNullOrEmpty(id))
            id = type switch
            {
                "AttackMoveOrder" => "abi_attack_move",
                "HaltOrder" => "abi_halt",
                _ => "abi_" + System.Text.RegularExpressions.Regex.Replace(type.Replace("Order", ""), "(?<=[a-z])([A-Z])", "_$1").ToLowerInvariant(),
            };
        var name = System.Text.RegularExpressions.Regex.Replace(type.Replace("Order", ""), "(?<=[a-z])([A-Z])", " $1");
        return new CatalogButton { Slot = slot, OrderId = id, Icon = icon, Name = name };
    }

    /// <summary>Abilities the game doesn't give a button key: passive or hidden ones (Self-Repair Mechanisms).</summary>
    public static readonly HashSet<string> PassiveAbilities = new(StringComparer.OrdinalIgnoreCase);
    public static bool IsPassive(string id) => id != null && PassiveAbilities.Contains(id);

    private static CatalogButton FromAbility(AbstractAbilityData ability, string slot, string icon)
    {
        try
        {
            var ex = ability.GetSimulationData()?.Execution;
            if (ex != null && ex != KingArt.BattleLib.Abilities.AbilityExecution.Active) PassiveAbilities.Add(ability.Identifier);
        }
        catch { /* no simulation data */ }
        var b = new CatalogButton
        {
            Slot = slot,
            OrderId = ability.Identifier,
            Icon = string.IsNullOrEmpty(icon) ? ability.Icon : icon,
            IsAbility = true,
            CanAutoCast = ability.CanAutoExecute,
        };
        if (!string.IsNullOrEmpty(icon) && icon != ability.Icon) b.Icon2 = ability.Icon;
        try { b.Name = Loca.First(null, $"tooltip_{ability.Identifier}_title", ability.ToolTipLocaKeyName, ability.ToolTipLocaKeyNameOverride); } catch { }
        b.Name ??= Pretty(ability.Identifier);
        return b;
    }

    /// <summary>"unit_adm_datasmith_standard_default" -> "Datasmith Standard Default" (last resort).</summary>
    internal static string Pretty(string id)
    {
        if (string.IsNullOrEmpty(id)) return id;
        var parts = id.Split('_').ToList();
        if (parts.Count > 2 && parts[0] is "unit" or "bdg" or "upg" or "abi" or "res" or "rsch") parts.RemoveRange(0, 2);
        return string.Join(" ", parts.Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p.Substring(1)));
    }
}
