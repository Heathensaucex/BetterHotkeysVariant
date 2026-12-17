// Tooltips for the editor's right panel: the game's own tooltip text, then every number and flag of the item's
// game data, including what the game never shows (cooldown randomness, charges, upgrade time, research
// prerequisites...). Read-only: the game's data objects are read through their properties, nothing is changed.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Il2CppInterop.Runtime.InteropTypes;
using KingArt.Data;

namespace BetterHotkeys;

public static class Tooltips
{
    public class Tip
    {
        public string Text;
        public List<(string name, string value)> Details = new();
        /// <summary>The stats that matter, computed (Stats.cs).</summary>
        public List<Stats.Section> Stats = new();
    }

    private static readonly Dictionary<string, Tip> _cache = new();

    /// <summary>kind: "ability", "upgrade", "research", "unit" (units and buildings). Null when the game has no data.</summary>
    public static Tip For(string kind, string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var key = kind + ":" + id;
        if (_cache.TryGetValue(key, out var t)) return t;
        try
        {
            t = Read(kind, id);
            if (t != null)
                try { t.Stats = Stats.For(kind, id); }
                catch (Exception e) { Plugin.L.LogWarning($"Stats {key}: {e}"); }
        }
        catch (Exception e) { Plugin.Dbg($"Tooltip {key}: {e.Message}"); t = null; }
        if (Loca.Ready && t != null) _cache[key] = t;
        return t;
    }

    private static Tip Read(string kind, string id)
    {
        var tip = new Tip();
        switch (kind)
        {
            case "ability":
            {
                if (!AbstractAbilityData.TryGetData(id, out var a) || a == null) return null;
                string k1 = null, k2 = null;
                try { k1 = a.ToolTipLocaKeyDescriptionOverride; } catch { }
                try { k2 = a.ToolTipLocaKeyDescription; } catch { }
                tip.Text = Loca.First(null, k1, k2, $"tooltip_{id}_description", id + "_description");
                object sim = null;
                try { sim = a.GetSimulationData(); } catch { }
                Dump(sim, "", 2, tip.Details);
                break;
            }
            case "upgrade":
            {
                if (!UpgradeData.TryGetData(id, out var u) || u == null) return null;
                tip.Text = Loca.First(null, u.LocaKeyDescriptionOverride, u.LocaKeyDescription, id + "_description");
                Dump(u.SimulationData, "", 2, tip.Details);
                break;
            }
            case "research":
            {
                if (!ResearchData.TryGetData(id, out var r) || r == null) return null;
                tip.Text = Loca.First(null, r.LocaKeyDescription, id + "_description");
                Dump(r.SimulationData, "", 2, tip.Details);
                break;
            }
            case "unit":
            {
                object data = null;
                if (UnitData.TryGetData(id, out var u) && u != null) data = u;
                else if (StructureData.TryGetData(id, out var s) && s != null) data = s;
                if (data == null) return null;
                tip.Text = Loca.First(null, id + "_description");
                if (data is UnitData ud)
                {
                    // Armor, vision, ranges, default stance; then each model kind: health, speeds, the game's DPS figures.
                    Dump(ud.SimulationData, "", 1, tip.Details);
                    var models = (Items(ud.Models) ?? new List<object>()).Concat(Items(ud.Vehicles) ?? new List<object>()).ToList();
                    var done = new HashSet<string>();
                    for (var m = 0; m < models.Count; m++)
                    {
                        // A model amount: the model's data and how many.
                        var ma = Concrete(models[m]);
                        object md = null;
                        try { md = ma?.GetType().GetProperty("Model")?.GetValue(ma) ?? ma?.GetType().GetProperty("Vehicle")?.GetValue(ma); } catch { }
                        md = Concrete(md) ?? ma;
                        var mid = Name(md) ?? $"model {m + 1}";
                        if (!done.Add(mid)) continue;
                        var label = $"{Pretty(ShortId(mid))} · ";
                        if (md != ma) Dump(ma, label, 0, tip.Details);
                        Dump(md, label, 3, tip.Details);
                    }
                }
                // The unit's systems (health, movement, sight, combat...), each a group of values.
                var systems = (data as UnitData)?.UnitySystemData?._list ?? (data as StructureData)?.UnitySystemData?._list;
                for (var i = 0; systems != null && i < systems.Count; i++)
                {
                    var sys = Concrete(systems[i]);
                    if (sys == null) continue;
                    var name = Pretty(sys.GetType().Name.Replace("Data", "").Replace("System", ""));
                    object simData = null;
                    try { simData = sys.GetType().GetProperty("SimulationData")?.GetValue(sys); } catch { }
                    Dump(simData ?? sys, name + " · ", 1, tip.Details);
                }
                break;
            }
            default: return null;
        }
        // "Damage 150" + "Damage per minute yes" -> "Damage 150 per minute".
        foreach (var flag in tip.Details.Where(d => d.name.EndsWith("Damage per minute") && d.value == "yes").ToList())
        {
            var dmg = flag.name.Substring(0, flag.name.Length - " per minute".Length);
            var i = tip.Details.FindIndex(d => d.name == dmg);
            if (i < 0) continue;
            tip.Details[i] = (dmg, tip.Details[i].value + " per minute");
            tip.Details.Remove(flag);
        }
        return tip;
    }

    // ---------- generic reading ----------

    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Pointer", "ObjectClass", "WasCollected", "isWrapped", "pooledPtr", "Faction", "Identifier", "SlotTag", "DisplayName",
        "ToolTipLocaKeyName", "ToolTipLocaKeyDescription", "LocaKeyName", "LocaKeyDescription", "Icon", "SkirmishOverrides",
        "TypedTags", "TagSet", "AutoAbilityInfoIdentifier", "CachedCombinedUpgradeCosts", "RatingForSkirmishAddition",
        "RatingForSkirmishMultiplier", "hideFlags", "name", "OwnerIdentifier", "UniqueId", "Models", "Vehicles",
        "UnitySystemData", "CommandGridElements", "Animations", "Bones", "SelectionCircle", "SelectionCircleOffset",
        "HoveredWidth", "HoveredLenght", "CustomCircleDimensions", "SubModelSorting", "ShowInArmyPainter",
        "WorkInProgress3DModel", "VerticalHitPositionOffset", "LastStandPreviewConfig", "ArmyPainterArchetypeConfig",
        "ArmyPainterExtraVariants", "Components", "GameplayTags", "AiTags", "SpawnlordTags", "ShoutTags", "ScriptingLabels",
        "DisplayFolder", "BaseUnitIdentifier", "ShoutIdentifier", "CoverConfigurations", "ComponentMap", "Version", "Capacity",
        "Size", "Count", "Items", "PreInstalledUpgradeIdentifier", "SlotType", "UpgradeSlots", "DevStage",
        "HasValue", "IsSome", "IsNone", "Buckets", "FreeList", "FreeCount", "Entries", "Comparer", "Keys", "Values",
        "AnimationSetSimulationData", "AnimationSetSimulationDataDict", "Reactions", "LateralShoveDistance",
        "AheadShoveDistance", "ExitShoveDistance", "FrustumCullingDistance", "VisibilityDistanceGroup", "AllowCombatDirector",
        "TurnAngleThreshold", "DeathOrder", "TLSScoreValue", "BodyToSpacing", "BodyMass", "BodyRadius", "Rating",
        "RatingForSkirmish", "DelayTimings", "SpawnlordTagSet", "NavMeshType", "SpawnMovementType", "AllowResolvePathTarget",
        "HostileReactionRange", "FriendlyReactionRange", "RetreatBuffIdentifier", "VeterancyIdentifier", "DefaultModel",
        "Barrels", "MuzzleIdentifier", "AnimationIdentifier", "CGuid", "Guid", "SerializedGuid", "AimLeftAngle",
        "AimRightAngle", "AimUpAngle", "AimDownAngle", "CanBeSharedWithOtherMembers", "Enabled", "RangeBasedOnModelCenter",
        "RelaxAfterSeconds", "RotateWhileShooting", "ChargeDetachThreshold", "KeepChargeOnSameTarget", "AreaForceTarget",
        "AreaForcePowerLevel", "AreaForceType", "AreaDamageTarget", "ChargeForceType", "ReactionType", "ReactionForce",
        "ReactionChance", "DeathType", "OverkillDeathType", "DestructibleForceScale", "RandomizeBurstEntryOnReset",
        "RevealInFogOfWar", "RevealInFogOfWarDuration", "UseSizeAndDistanceInHitChance", "MemberType", "DisabledInCombatStyle",
        "WeaponEx", "WeaponSharedIdentifier", "FieldOfView", "Extensions", "NoosphereVisionHeat", "FlyingType",
        "CanBeMeleeBound", "CombatStyleChange", "Execution", "Prominence", "LegalizeType", "ExecutionConditions",
        "HaltBeforeTriggering", "CancellableDuringExecution", "StopMovingAfterCancellation", "DisableBehaviourType",
        "SteeringModel", "SupportsCombatDirectorActively", "SupportsCombatDirectorPassively", "AvoidancePriority",
        "RunOverSlowdownFactor", "BodyLength", "BodyWidth", "AimSpeed", "HitChancePerSize", "ChargeDuration",
        "UsesShootIntoMeleeFightMultiplier", "AttachAbilityIdentifier", "ArmorOfContemptMultiplierPerModelKill",
        "InvisibleRange", "ConcealedRange", "DamageToExperienceMultiplier", "MatchSpeedWithAttached",
    };

    /// <summary>Wrapper levels left out of the labels ("Radium · Simulation data · Max health" -> "Radium · Max health").</summary>
    private static readonly HashSet<string> Transparent = new(StringComparer.OrdinalIgnoreCase)
        { "Simulation data", "Shared simulation data", "Weapon simulation data dict", "Upgrade effects", "Veterancy simulation data" };

    private static string Nest(string label)
    {
        var parts = label.Split(" · ").ToList();
        if (parts.Count > 0 && Transparent.Contains(parts[^1])) parts.RemoveAt(parts.Count - 1);
        return parts.Count == 0 ? "" : string.Join(" · ", parts) + " · ";
    }

    private static readonly string[] SkipPrefixes = { "Puppet", "Visual", "Audio", "Sfx", "SFX", "Shout", "ArmyPainter" };

    private static string Name(object o)
    {
        foreach (var n in new[] { "Identifier", "WeaponSharedIdentifier", "name" })
            try { var v = o?.GetType().GetProperty(n)?.GetValue(o)?.ToString(); if (!string.IsNullOrEmpty(v)) return v; } catch { }
        return null;
    }

    /// <summary>"mdl_adm_skivanguard_radium" -> "skivanguard radium".</summary>
    private static string ShortId(string id)
    {
        var parts = id.Split('_');
        return parts.Length > 2 ? string.Join(" ", parts.Skip(2)) : id;
    }

    private const int MaxLines = 140;

    private static void Dump(object o, string prefix, int depth, List<(string, string)> lines)
    {
        o = Concrete(o);
        if (o == null || lines.Count >= MaxLines) return;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (lines.Count >= MaxLines) return;
            if (p.GetIndexParameters().Length > 0 || !p.CanRead || p.Name.Contains('.')) continue; // explicit interface copies
            if (p.DeclaringType == typeof(Il2CppObjectBase) || p.DeclaringType == typeof(Il2CppSystem.Object) || p.DeclaringType == typeof(UnityEngine.Object)) continue;
            var name = Clean(p.Name);
            if (Skip.Contains(name) || SkipPrefixes.Any(x => name.StartsWith(x)) || !seen.Add(name)) continue;
            object v;
            try { v = p.GetValue(o); } catch { continue; }
            Add(prefix + Pretty(name), v, depth, lines);
        }
    }

    private static void Add(string label, object v, int depth, List<(string, string)> lines)
    {
        if (v == null) return;
        var s = Scalar(v);
        if (s != null) { if (s != "") Put(lines, (label, s)); return; }
        // Arrays and lists: their items (a cost is a list of resource amounts).
        var items = Items(v);
        if (items != null)
        {
            var texts = items.Select(x => Scalar(x) ?? StructText(x)).ToList();
            if (texts.Count > 0 && texts.All(x => x != null)) { var j = string.Join(", ", texts.Where(x => x != "")); if (j != "") Put(lines, (label, j)); return; }
            if (depth <= 0) return;
            for (var i = 0; i < items.Count; i++)
            {
                // Named by the item when it has a name (a weapon, a system), else numbered.
                var item = Concrete(items[i]);
                var n = Name(item);
                var typeName = item?.GetType().Name ?? "";
                var itemLabel = n != null ? Pretty(ShortId(n)) :
                    label.StartsWith("System data") || label.EndsWith("System data") ? Pretty(typeName.Replace("SimulationData", "").Replace("Data", "")) :
                    items.Count > 1 ? $"{label} {i + 1}" : label;
                Dump(item, Nest(itemLabel), depth - 1, lines);
            }
            return;
        }
        if (v.GetType().IsValueType) { var st = StructText(v); if (!string.IsNullOrEmpty(st)) Put(lines, (label, st)); return; }
        if (depth > 0 && v is Il2CppObjectBase) Dump(v, Nest(label), depth - 1, lines);
    }

    /// <summary>Add a line unless the same one is there already (the game lists some data twice).</summary>
    private static void Put(List<(string, string)> lines, (string, string) line)
    {
        if (!lines.Contains(line)) lines.Add(line);
    }

    /// <summary>The items of a managed or game list / array (at most <paramref name="max"/>); null when v isn't one.</summary>
    internal static List<object> Items(object v, int max = 9)
    {
        if (v is string) return null;
        var items = new List<object>();
        if (v is IEnumerable en)
        {
            try { foreach (var x in en) { items.Add(x); if (items.Count >= max) break; } } catch { }
            return items;
        }
        if (v is not Il2CppObjectBase) return null;
        var t = v.GetType();
        if (t.Name.StartsWith("Dictionary"))
        {
            try
            {
                var e = t.GetMethod("GetEnumerator", Type.EmptyTypes)?.Invoke(v, null);
                var move = e?.GetType().GetMethod("MoveNext");
                var cur = e?.GetType().GetProperty("Current");
                while (e != null && (bool)move.Invoke(e, null) && items.Count < max)
                {
                    var kv = cur.GetValue(e);
                    items.Add(kv?.GetType().GetProperty("Value")?.GetValue(kv));
                }
                return items;
            }
            catch { return items; }
        }
        var count = t.GetProperty("Count");
        var get = t.GetMethod("get_Item", new[] { typeof(int) });
        if (count == null || get == null) return null;
        try
        {
            var n = Convert.ToInt32(count.GetValue(v));
            for (var i = 0; i < Math.Min(n, max); i++) items.Add(get.Invoke(v, new object[] { i }));
        }
        catch { }
        return items;
    }

    /// <summary>A simple value as text; "" for an empty / zero / false one (not shown); null when not simple.</summary>
    internal static string Scalar(object v)
    {
        switch (v)
        {
            case null: return "";
            case string s: return s;
            case bool b: return b ? "yes" : "";
            case float f: return Math.Abs(f) < 1e-6 || f == -1f ? "" : f.ToString("0.###"); // -1: none
            case double d: return Math.Abs(d) < 1e-9 ? "" : d.ToString("0.###");
            case int or long or short or byte or uint: return Convert.ToInt64(v) is 0 or -1 ? "" : v.ToString();
            case Enum e: return Convert.ToInt64(e) == 0 && !Enum.IsDefined(e.GetType(), e) ? "" : Pretty(e.ToString());
            case Il2CppSystem.String ils: return ils.ToString();
        }
        return null;
    }

    /// <summary>A struct such as a resource amount: "60 Requisition".</summary>
    internal static string StructText(object v)
    {
        if (v == null || !v.GetType().IsValueType) return null;
        var parts = new List<string>();
        foreach (var f in v.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            object x;
            try { x = f.GetValue(v); } catch { continue; }
            var s = Scalar(x);
            if (!string.IsNullOrEmpty(s)) parts.Add(s);
        }
        foreach (var p in v.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0 || parts.Count > 4) continue;
            object x;
            try { x = p.GetValue(v); } catch { continue; }
            var s = Scalar(x);
            if (!string.IsNullOrEmpty(s) && !parts.Contains(s)) parts.Add(s);
        }
        return string.Join(" ", parts);
    }

    private static readonly Dictionary<IntPtr, (Type type, System.Reflection.MethodInfo cast)> _types = new();
    private static readonly System.Reflection.MethodInfo _tryCastOpen = typeof(Il2CppObjectBase).GetMethod("TryCast");

    /// <summary>The object as its real (most derived) wrapper type, so that its own properties are visible.</summary>
    internal static object Concrete(object o)
    {
        if (o is not Il2CppObjectBase ob || ob.WasCollected || ob.Pointer == IntPtr.Zero) return o;
        try
        {
            var cls = Il2CppInterop.Runtime.IL2CPP.il2cpp_object_get_class(ob.Pointer);
            if (cls == IntPtr.Zero) return o;
            if (!_types.TryGetValue(cls, out var entry))
            {
                var ns = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_namespace(cls));
                var nm = System.Runtime.InteropServices.Marshal.PtrToStringAnsi(Il2CppInterop.Runtime.IL2CPP.il2cpp_class_get_name(cls));
                var full = string.IsNullOrEmpty(ns) ? nm : ns + "." + nm;
                var t = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => { try { return a.GetType("Il2Cpp" + full) ?? a.GetType(full); } catch { return null; } })
                    .FirstOrDefault(x => x != null && typeof(Il2CppObjectBase).IsAssignableFrom(x));
                var cast = t != null && _tryCastOpen != null ? _tryCastOpen.MakeGenericMethod(t) : null;
                entry = (t, cast);
                _types[cls] = entry;
            }
            if (entry.type == null || entry.cast == null || entry.type == o.GetType()) return o;
            return entry.cast.Invoke(o, null) ?? o;
        }
        catch { return o; }
    }

    private static string Clean(string n)
    {
        n = n.Replace("k__BackingField", "").Trim('<', '>', '_');
        return n;
    }

    /// <summary>"ChargeRefillCooldown" -> "Charge refill cooldown".</summary>
    public static string Pretty(string n)
    {
        if (string.IsNullOrEmpty(n)) return n;
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < n.Length; i++)
        {
            var c = n[i];
            if (c == '_') { sb.Append(' '); continue; }
            if (i > 0 && char.IsUpper(c) && (char.IsLower(n[i - 1]) || (i + 1 < n.Length && char.IsLower(n[i + 1]) && char.IsUpper(n[i - 1]))))
                sb.Append(' ').Append(char.ToLowerInvariant(c));
            else sb.Append(i == 0 ? char.ToUpperInvariant(c) : c);
        }
        return sb.ToString().Replace("  ", " ").Trim();
    }
}
