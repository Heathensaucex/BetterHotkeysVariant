// The hotkey profile: BepInEx/config/BetterHotkeys/profile.json.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BetterHotkeys;

/// <summary>Settings for one ability (or any command-card order) of one unit, or of every unit.</summary>
public class AbilitySettings
{
    /// <summary>Key chord, e.g. "G", "Shift+G", "²". Null = inherit from the next tier.</summary>
    public string Key { get; set; }
    /// <summary>Turn auto-cast on for new squads that have this ability. Null = inherit.</summary>
    public bool? AutoCastByDefault { get; set; }
    /// <summary>Targeted ability: cast at the cursor on key press, without the confirm click. Null = inherit.</summary>
    public bool? QuickCast { get; set; }
    /// <summary>Ability multicast: "All" (every ready squad casts), "Closest" (the ready squad nearest the
    /// target), "Single" (the next ready one) or "Default" (the game's behaviour). Null = inherit.</summary>
    public string SeveralUnits { get; set; }
    /// <summary>The key is shared with a global hotkey: this button takes it while it is on the card,
    /// the global hotkey runs otherwise. No conflict warning. Null = inherit.</summary>
    public bool? Shared { get; set; }
}

public enum SeveralUnitsMode { Default, Single, All, Closest }

public class Profile
{
    /// <summary>Holding this modifier while pressing an ability hotkey toggles that ability's auto-cast.
    /// "Alt", "Ctrl" or "Shift"; empty disables the feature.</summary>
    public string AutoCastToggleModifier { get; set; } = "Alt";

    /// <summary>The game's "queue this order" modifier (its QueueOrder input action). Empty = the game's own
    /// key (Shift). E.g. "Ctrl", "Alt", "Shift", or any key name.</summary>
    public string QueueModifier { get; set; } = "";

    /// <summary>The game's selection modifier used to add to the selection (its "Control" input action).
    /// Empty = the game's own key.</summary>
    public string AddToSelectionModifier { get; set; } = "";

    /// <summary>Rebind any of the game's own input actions, chords allowed: "Map/Action" or "Action" -> key.
    /// E.g. { "Gameplay/SelectAll": "Ctrl+A" }. The log lists every action at battle start (Debug.Verbose).
    /// Empty value = leave the game's binding alone.</summary>
    public Dictionary<string, string> GameActionKeys { get; set; } = new();

    /// <summary>The game's own keys as its Controls menu had them when the mod first ran ("Map/Action" -> keys),
    /// read with the mod's rebinds taken out. Reference only: the editor shows them next to GameActionKeys and can
    /// re-read them. Changing them here changes nothing in game.</summary>
    public Dictionary<string, string> GameKeys { get; set; } = new();

    /// <summary>Keys that card buttons may share with a global hotkey without a conflict: the selected unit's
    /// button takes the key if it has one, the global action runs otherwise.</summary>
    public List<string> SharedKeys { get; set; } = new();

    /// <summary>How key names are shown and typed characters read: "Auto" (the system's layout), "QWERTY", "AZERTY"
    /// or "QWERTZ". Keys themselves are physical and don't change.</summary>
    public string KeyboardLayout { get; set; } = "Auto";

    /// <summary>Language of the mod's own editor texts: "Auto" (the game's text language), "English" or
    /// "繁體中文". The game's own names, descriptions and tooltips always follow the game.</summary>
    public string UiLanguage { get; set; } = "Auto";

    /// <summary>The select-closest-idle-builder hotkey. Empty disables it.</summary>
    public string SelectIdleBuilders { get; set; } = "Backquote";

    /// <summary>"One" (default: each press selects the nearest idle builder, then the next nearest) or "All"
    /// (select every idle builder).</summary>
    public string IdleBuilderSelection { get; set; } = "One";

    /// <summary>"Repairers" (default: only repair-capable idle builders — the Orks' Gretchin and Mekboy — are
    /// selected) or "Builders" (every idle builder, construct-only ones included). A builder constructing or
    /// repairing is not idle.</summary>
    public string IdleBuilderFilter { get; set; } = "Repairers";

    public bool IdleBuilderAll => string.Equals(IdleBuilderSelection?.Trim(), "All", StringComparison.OrdinalIgnoreCase);
    public bool IdleBuilderAllBuilders => string.Equals(IdleBuilderFilter?.Trim(), "Builders", StringComparison.OrdinalIgnoreCase);

    /// <summary>Selects every combat unit (builders and reserves excluded). Empty (default) = unbound.</summary>
    public string SelectAllArmy { get; set; } = "";

    /// <summary>Default for targeted abilities: cast at the cursor on key press (true) or wait for the
    /// confirm click like the game does (false). Overridden per ability / per unit.</summary>
    public bool QuickCast { get; set; } = false;

    /// <summary>Attack-move at the cursor on key press without waiting for the confirm click.</summary>
    public bool QuickAttackMove { get; set; } = false;

    /// <summary>Ability multicast, when several selected squads have the pressed ability: "All" (every ready
    /// squad casts), "Closest" (the ready squad nearest the target casts), "Single" (the next ready one, in turn)
    /// or "Default" (the game's behaviour, untouched). Overridden per ability / per unit.</summary>
    public string SeveralUnits { get; set; } = "All";

    /// <summary>Single-cast: holding the key re-casts with the next squad every this many seconds
    /// (0 disables the repeat).</summary>
    public float SingleCastRepeatSeconds { get; set; } = 0.35f;

    /// <summary>"One" (game default: a unit is in one control group) or "Several" (assigning a unit to a group
    /// keeps it in its other groups).</summary>
    public string ControlGroupMode { get; set; } = "One";

    /// <summary>Hold this modifier and press a control-group key: the selected units leave that group.
    /// Empty (default) = off. E.g. "Alt".</summary>
    public string RemoveFromGroupModifier { get; set; } = "";

    /// <summary>Building identifier (or its start, e.g. "bdg_adm_hq") -> key. Selects your buildings of that
    /// type; each press cycles to the next one. Unbound by default.</summary>
    public Dictionary<string, string> Buildings { get; set; } = new();

    /// <summary>Deploys the first unit of your reserve (the same as clicking its reserve card). Unbound by default.</summary>
    public string DeployFirstReserve { get; set; } = "";

    /// <summary>A key per stance (the game only toggles): the stance panel's own buttons. Unbound by default.</summary>
    public string StanceAggressive { get; set; } = "";
    public string StanceDefensive { get; set; } = "";
    public string StanceHold { get; set; } = "";

    /// <summary>With DeployFirstReserve: place it at the cursor at once instead of waiting for the click.</summary>
    public bool DeployReserveAtCursor { get; set; } = false;

    /// <summary>A mouse box that catches army units and builders selects the army units only.</summary>
    public bool BoxSelectSkipsBuilders { get; set; } = false;

    /// <summary>Buys the upgrade plans of the selected squads. Unbound by default.</summary>
    public string BuyUpgradePlan { get; set; } = "";

    /// <summary>Unit identifier -> upgrade identifiers to buy, in order. "upg_x*3" = three times.</summary>
    public Dictionary<string, List<string>> UpgradePlans { get; set; } = new();

    /// <summary>Second and third plans, each bought with its own key (e.g. an anti-tank and an anti-infantry
    /// loadout). Unbound by default.</summary>
    public string BuyUpgradePlan2 { get; set; } = "";
    public string BuyUpgradePlan3 { get; set; } = "";
    public Dictionary<string, List<string>> UpgradePlans2 { get; set; } = new();
    public Dictionary<string, List<string>> UpgradePlans3 { get; set; } = new();

    /// <summary>Plan n (1 to 3).</summary>
    public Dictionary<string, List<string>> Plans(int n) => n == 2 ? UpgradePlans2 : n == 3 ? UpgradePlans3 : UpgradePlans;

    /// <summary>The key that buys plan n.</summary>
    public string BuyKey(int n) => n == 2 ? BuyUpgradePlan2 : n == 3 ? BuyUpgradePlan3 : BuyUpgradePlan;

    /// <summary>Generic command-card layout: slot name (Order_Slot_0..14) -> key.
    /// Slots not listed keep the key set in the game's own Controls menu.</summary>
    public Dictionary<string, string> GenericUnitLayout { get; set; } = new();

    /// <summary>Default auto-cast: abilities whose identifier contains one of these texts start with
    /// auto-cast on. Overridden per ability or per unit.</summary>
    public List<string> AutoCastByDefault { get; set; } = new() { "_reinforcement" };

    /// <summary>Per-ability settings for every unit: ability/order identifier -> settings.</summary>
    public Dictionary<string, AbilitySettings> Abilities { get; set; } = new();

    /// <summary>Per-unit overrides: unit identifier -> (ability/order identifier -> settings).</summary>
    public Dictionary<string, Dictionary<string, AbilitySettings>> Units { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Dir => DirOverride ?? Path.Combine(BepInEx.Paths.ConfigPath, "BetterHotkeys");

    /// <summary>Test harness only: the folder used while tests run, so they never write the player's files.</summary>
    public static string DirOverride;
    public static string FilePath => Path.Combine(Dir, "profile.json");

    /// <summary>True when the last Load() failed to parse profile.json (corrupt file on disk).</summary>
    internal static bool LastLoadFailed;

    public static Profile Load()
    {
        Directory.CreateDirectory(Dir);
        if (!File.Exists(FilePath))
        {
            LastLoadFailed = false;
            var p = new Profile();
            p.Save();
            return p;
        }
        try
        {
            var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(FilePath), Json) ?? new Profile();
            p.Normalize();
            LastLoadFailed = false;
            return p;
        }
        catch (Exception e)
        {
            LastLoadFailed = true;
            Plugin.L.LogError($"Could not read {FilePath}: {e.Message}. Using defaults (file left untouched).");
            return new Profile();
        }
    }

    private void Normalize()
    {
        GameActionKeys ??= new();
        GameKeys ??= new();
        SharedKeys ??= new();
        Buildings ??= new();
        UpgradePlans ??= new();
        UpgradePlans2 ??= new();
        UpgradePlans3 ??= new();
        GenericUnitLayout ??= new();
        AutoCastByDefault ??= new();
        Abilities ??= new();
        Units ??= new();
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        if (LastLoadFailed && File.Exists(FilePath))
        {
            var bak = Path.Combine(Dir, $"profile.corrupt.{DateTime.Now:yyyyMMdd-HHmmss}.json");
            try { File.Copy(FilePath, bak, true); Plugin.L.LogWarning($"Backed up unreadable profile.json to {bak} before saving."); }
            catch { /* best-effort */ }
            LastLoadFailed = false;
        }
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    public Profile Clone() => JsonSerializer.Deserialize<Profile>(JsonSerializer.Serialize(this, Json), Json);

    /// <summary>The unit setting, then the ability setting, for one order (either may be null).</summary>
    private (AbilitySettings unit, AbilitySettings ability) Settings(string unitId, string orderId)
    {
        AbilitySettings us = null, a = null;
        if (orderId == null) return (null, null);
        if (unitId != null && (Units.TryGetValue(unitId, out var u) || Units.TryGetValue(UnitCatalog.ProfileOf(unitId), out u)))
            u.TryGetValue(orderId, out us);
        Abilities.TryGetValue(orderId, out a);
        return (us, a);
    }

    /// <summary>Resolve the explicit key for an order: unit override first, then per-ability.</summary>
    public (string key, Tier tier) ExplicitKey(string unitId, string orderId)
    {
        var (us, a) = Settings(unitId, orderId);
        if (us?.Key != null) return (us.Key, Tier.UnitOverride);
        if (a?.Key != null) return (a.Key, Tier.AbilityOverride);
        return (null, Tier.Slot);
    }

    public bool AutoCastDefault(string unitId, string abilityId)
    {
        var (us, a) = Settings(unitId, abilityId);
        if (us?.AutoCastByDefault != null) return us.AutoCastByDefault.Value;
        if (a?.AutoCastByDefault != null) return a.AutoCastByDefault.Value;
        foreach (var pattern in AutoCastByDefault)
            if (!string.IsNullOrEmpty(pattern) && abilityId.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    public bool QuickCastFor(string unitId, string abilityId)
    {
        var (us, a) = Settings(unitId, abilityId);
        return us?.QuickCast ?? a?.QuickCast ?? QuickCast;
    }

    public SeveralUnitsMode SeveralUnitsFor(string unitId, string abilityId)
    {
        var (us, a) = Settings(unitId, abilityId);
        return ParseMode(us?.SeveralUnits) ?? ParseMode(a?.SeveralUnits) ?? ParseMode(SeveralUnits) ?? SeveralUnitsMode.Default;
    }

    public bool SharedFor(string unitId, string orderId, Chord chord)
    {
        var (us, a) = Settings(unitId, orderId);
        if (us?.Shared != null) return us.Shared.Value;
        if (a?.Shared != null) return a.Shared.Value;
        return SharedKeys.Any(k => Chord.Parse(k).Equals(chord));
    }

    public static SeveralUnitsMode? ParseMode(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        switch (s.Trim().ToLowerInvariant().Replace("-", "").Replace(" ", ""))
        {
            case "default": case "game": return SeveralUnitsMode.Default;
            case "single": case "singlecast": case "one": return SeveralUnitsMode.Single;
            case "all": case "allatonce": case "allunits": case "rapidfire": return SeveralUnitsMode.All;
            case "closest": case "closestunit": case "nearest": return SeveralUnitsMode.Closest;
            default:
                Plugin.L.LogWarning($"Unknown SeveralUnits value '{s}' (use All, Closest, Single or Default).");
                return null;
        }
    }

    /// <summary>Applies f to every key chord the profile holds (hotkeys, game action keys, layout, overrides).</summary>
    public void MapKeys(Func<string, string> f)
    {
        string M(string v) => string.IsNullOrWhiteSpace(v) ? v : f(v);
        SelectIdleBuilders = M(SelectIdleBuilders); SelectAllArmy = M(SelectAllArmy); DeployFirstReserve = M(DeployFirstReserve);
        BuyUpgradePlan = M(BuyUpgradePlan); BuyUpgradePlan2 = M(BuyUpgradePlan2); BuyUpgradePlan3 = M(BuyUpgradePlan3); StanceAggressive = M(StanceAggressive); StanceDefensive = M(StanceDefensive);
        StanceHold = M(StanceHold);
        foreach (var d in new[] { GameActionKeys, GenericUnitLayout, Buildings })
            foreach (var k in d.Keys.ToList()) d[k] = M(d[k]);
        for (var i = 0; i < SharedKeys.Count; i++) SharedKeys[i] = M(SharedKeys[i]);
        foreach (var a in Abilities.Values) if (a != null) a.Key = M(a.Key);
        foreach (var u in Units.Values) if (u != null) foreach (var a in u.Values) if (a != null) a.Key = M(a.Key);
    }

    public bool SeveralGroups => string.Equals(ControlGroupMode?.Trim(), "Several", StringComparison.OrdinalIgnoreCase);

    /// <summary>The plan of a unit, expanded ("upg_x*3" -> three entries).</summary>
    public List<string> PlanFor(string unitId, int planNumber = 1)
    {
        var result = new List<string>();
        var plans = Plans(planNumber) ?? new();
        // A unit's variants (more models, weapon swaps...) share the plan of the unit shown in the editor.
        if (unitId == null || (!plans.TryGetValue(unitId, out var plan) && !plans.TryGetValue(UnitCatalog.ProfileOf(unitId), out plan)) || plan == null)
            return result;
        foreach (var raw in plan)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var s = raw.Trim();
            var n = 1;
            var star = s.LastIndexOf('*');
            if (star > 0 && int.TryParse(s.Substring(star + 1).Trim(), out var k)) { n = Math.Clamp(k, 0, 20); s = s.Substring(0, star).Trim(); }
            for (var i = 0; i < n; i++) result.Add(s);
        }
        return result;
    }
}

/// <summary>Where a command-card key comes from, strongest first.</summary>
public enum Tier
{
    /// <summary>Set for this ability on this unit.</summary>
    UnitOverride = 0,
    /// <summary>Set for this ability on every unit.</summary>
    AbilityOverride = 1,
    /// <summary>A global (non-unit) game hotkey such as Select HQ or a control group.</summary>
    Global = 2,
    /// <summary>The generic command-card slot key.</summary>
    Slot = 3,
}
