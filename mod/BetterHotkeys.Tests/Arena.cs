// Builds the test arena in memory: the scenario and battle plan objects the game loads through ConfigService
// are patched before the match starts (config.dat is never touched):
// AI off, fog off, starting armies removed, extra spawns / exact resources / income off appended to the
// battle plan's InstantActions. New actions are built from game JSON by the game's own deserializer
// (Newtonsoft with KingArt's serializer settings), exactly as if they were in the config file.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using HarmonyLib;
using KingArt.BattleLib.BattlePlan;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Resources;
using KingArt.Serialization;

namespace BetterHotkeys.Tests;

public static class Arena
{
    /// <summary>The arena of the current request, and its scenario. A new request bumps the generation: configs
    /// patched for an older one are restored to the game's values first, then patched again.</summary>
    public static ArenaSpec Current;
    public static string Scenario;
    public static int Generation;
    public static readonly List<string> Notes = new();

    private class ScenarioUndo
    {
        public int Generation;
        public bool Fog, Ai;
        public readonly List<(AIConfig ai, bool enabled, bool production, int units, int tasks, int productions)> AiConfigs = new();
        public readonly List<(BattleSlotConfig slot, bool ignore)> Research = new();
    }
    private class PlanUndo
    {
        public int Generation;
        public readonly List<AbstractScriptingActionConfig> Disabled = new();
        public readonly List<AbstractScriptingActionConfig> Added = new();
    }
    private static readonly Dictionary<IntPtr, (ScenarioConfig obj, ScenarioUndo undo)> Scenarios = new();
    private static readonly Dictionary<IntPtr, (BattlePlanConfig obj, PlanUndo undo)> Plans = new();

    private static bool Ours(string id) => Current != null && string.Equals(id, Scenario, StringComparison.OrdinalIgnoreCase);

    internal static void Note(string msg)
    {
        Notes.Add(msg);
        TestPlugin.L.LogInfo("Arena: " + msg);
    }

    public static bool IsPatched(ScenarioConfig sc) => sc != null && Scenarios.TryGetValue(sc.Pointer, out var u) && u.undo.Generation == Generation;
    public static bool IsPatched(BattlePlanConfig bp) => bp != null && Plans.TryGetValue(bp.Pointer, out var u) && u.undo.Generation == Generation;

    public static void PatchScenario(ScenarioConfig sc)
    {
        if (sc == null || !Ours(sc.Identifier)) return;
        if (Scenarios.TryGetValue(sc.Pointer, out var old))
        {
            if (old.undo.Generation == Generation) return;
            Restore(sc, old.undo);
        }
        var u = new ScenarioUndo { Generation = Generation, Fog = sc.FogOfWarEnabled, Ai = sc.AIBehaviourEnabled };
        Scenarios[sc.Pointer] = (sc, u);
        var a = Current;
        if (a.FogOff) sc.FogOfWarEnabled = false;
        if (a.AiOff) sc.AIBehaviourEnabled = false;
        foreach (var slot in Slots(sc))
        {
            var id = (int)slot.BattleSlotId;
            if (id == a.EnemySlot && a.AiOff && slot.AiConfig != null)
            {
                var ai = slot.AiConfig;
                u.AiConfigs.Add((ai, ai.Enabled, ai.ProductionEnabled, ai.MaxUsableUnits, ai.MaxOngoingTasks, ai.MaxOngoingProductions));
                ai.Enabled = false;
                ai.ProductionEnabled = false;
                ai.MaxUsableUnits = 0;
                ai.MaxOngoingTasks = 0;
                ai.MaxOngoingProductions = 0;
            }
            if (id == a.PlayerSlot && a.IgnoreUpgradeResearch)
            {
                u.Research.Add((slot, slot.IgnoreResearchConditionsForUpgrades));
                slot.IgnoreResearchConditionsForUpgrades = true;
            }
        }
        Note($"scenario {sc.Identifier} patched (fog off {a.FogOff}, AI off {a.AiOff}, upgrades without research {a.IgnoreUpgradeResearch}).");
    }

    private static void Restore(ScenarioConfig sc, ScenarioUndo u)
    {
        sc.FogOfWarEnabled = u.Fog;
        sc.AIBehaviourEnabled = u.Ai;
        foreach (var (ai, enabled, production, units, tasks, productions) in u.AiConfigs)
        {
            ai.Enabled = enabled; ai.ProductionEnabled = production; ai.MaxUsableUnits = units;
            ai.MaxOngoingTasks = tasks; ai.MaxOngoingProductions = productions;
        }
        foreach (var (slot, ignore) in u.Research) slot.IgnoreResearchConditionsForUpgrades = ignore;
    }

    public static List<BattleSlotConfig> Slots(ScenarioConfig sc)
    {
        var result = new List<BattleSlotConfig>();
        var list = sc?.BattleSlotsConfig?.BattleSlotConfigs;
        if (list == null) return result;
        for (var i = list.MinIndex; i <= list.MaxIndex; i++)
        {
            BattleSlotConfig s = null;
            try { s = list[i]; } catch { /* hole */ }
            if (s != null) result.Add(s);
        }
        return result;
    }

    public static void PatchPlan(BattlePlanConfig bp)
    {
        if (bp == null || !Ours(bp.Identifier)) return;
        var data = bp.Data;
        var actions = data.InstantActions;
        if (Plans.TryGetValue(bp.Pointer, out var old))
        {
            if (old.undo.Generation == Generation) return;
            foreach (var x in old.undo.Added) actions.Remove(x);
            foreach (var x in old.undo.Disabled) x.Enabled = true;
        }
        var u = new PlanUndo { Generation = Generation };
        Plans[bp.Pointer] = (bp, u);
        var a = Current;
        for (var i = 0; i < actions.Count; i++)
        {
            var act = actions[i];
            if (!act.Enabled) continue;
            var typeName = act.GetIl2CppType().Name;
            if (!typeName.Contains("SpawnUnitByTag") && !typeName.Contains("SpawnChosenHero")) continue;
            var spawn = act.TryCast<AbstractSpawnEntityScriptingActionConfig>();
            if (spawn == null) continue;
            var slot = (int)spawn.BattleSlotId;
            if ((slot == a.EnemySlot && a.RemoveEnemyArmy) || (slot == a.PlayerSlot && a.RemovePlayerArmy))
            {
                act.Enabled = false;
                u.Disabled.Add(act);
            }
        }
        var added = new List<string>();
        foreach (var s in a.Spawns)
            for (var k = 0; k < Math.Max(1, s.Count); k++)
                if (Add(actions, SpawnJson(data.GetNextSUID(), s, s.X + k * s.Spacing, s.Y), u)) added.Add(s.Unit);
        foreach (var r in a.Income)
            Add(actions, $"{{\"$type\":\"KingArt.BattleLib.BattlePlan.ToggleGatherResourcesScriptingActionConfig, KingArt.BattleLib.Public\"," +
                         $"\"SUID\":{data.GetNextSUID()},\"Enabled\":true,\"BattleSlotId\":{r.Slot},\"Gather\":{(r.Gather ? "true" : "false")}}}", u);
        // Resources last, so they run after anything else that may touch them.
        foreach (var r in a.Resources) Add(actions, ResourceJson(data.GetNextSUID(), r), u);
        foreach (var raw in a.ExtraActions) Add(actions, raw.GetRawText(), u);
        Note($"battle plan {bp.Identifier} patched: {u.Disabled.Count} starting spawn(s) disabled, {added.Count} spawn(s) added " +
             $"({string.Join(", ", added.GroupBy(x => x).Select(g => $"{g.Count()}x {g.Key}"))}), {a.Resources.Count} resource set(s), " +
             $"{a.Income.Count} income toggle(s), {a.ExtraActions.Count} extra action(s); {actions.Count} instant actions now.");
    }

    public static string ResourceJson(int suid, ResourceSpec r)
    {
        var type = (int)Enum.Parse<ResourceType>(r.Type, true);
        var adj = (int)Enum.Parse<ResourceAdjustment>(r.Adjust, true);
        return $"{{\"$type\":\"KingArt.BattleLib.BattlePlan.SetResourceAmountScriptingActionConfig, KingArt.BattleLib.Public\"," +
               $"\"SUID\":{suid},\"Enabled\":true,\"Adjustment\":{adj},\"Amount\":{F(r.Amount)},\"Resource\":{type},\"BattleSlotId\":{r.Slot}}}";
    }

    private static string F(float v) => v.ToString("0.0###", CultureInfo.InvariantCulture);

    private static string SpawnJson(int suid, SpawnSpec s, float x, float y)
    {
        // Same shape as the spawn actions in the game's own battle plans.
        var o = new Dictionary<string, object>
        {
            ["$type"] = "KingArt.BattleLib.BattlePlan.SpawnUnitScriptingActionConfig, KingArt.BattleLib.Public",
            ["SUID"] = suid, ["Enabled"] = true, ["ScriptGroupSUIDs"] = Array.Empty<int>(), ["BattleSlotId"] = s.Slot, ["PositionType"] = 0,
            ["Position"] = new { X = x, Y = y },
            ["PositionScriptGroupSUID"] = -1, ["PositionVariableSUID"] = -1, ["ScriptGroupPositionMethod"] = 0,
            ["Direction"] = s.Direction, ["HasInitialTarget"] = false,
            ["SpawnPosition"] = new Dictionary<string, object>
            {
                ["$type"] = "KingArt.BattleLib.BattlePlan.WorldScriptingPosition, KingArt.BattleLib.Public",
                ["Position"] = new { X = x, Y = y },
            },
            ["TargetPosition"] = new { X = 0f, Y = 0f }, ["SpawnzoneSUID"] = -1, ["HasSpawnzone"] = false,
            ["UseFactionDeploy"] = false,
            ["Stance"] = new { Enabled = s.Stance.HasValue, Value = s.Stance ?? 0 },
            ["Style"] = new { Enabled = false, Value = 0 },
            ["HealthPercent"] = 100, ["Invulnerable"] = s.Invulnerable, ["DealNoDamage"] = s.Passive, ["BehaviourSUID"] = -1,
            ["UnlockForAI"] = false, ["VisualBattleSlot"] = -100, ["UnitIdentifier"] = s.Unit, ["Unaware"] = s.Unaware,
            ["EnterCover"] = false, ["VeterancyLevel"] = 0, ["ModelCount"] = -1,
        };
        return JsonSerializer.Serialize(o);
    }

    /// <summary>Deserialize one scripting action from game JSON (its "$type" names the class) and append it.</summary>
    private static bool Add(Il2CppSystem.Collections.Generic.List<AbstractScriptingActionConfig> actions, string json, PlanUndo undo)
    {
        var cfg = Build(json);
        if (cfg == null) return false;
        actions.Add(cfg);
        undo.Added.Add(cfg);
        return true;
    }

    /// <summary>A scripting action config from game JSON, built by the game's own deserializer.</summary>
    public static AbstractScriptingActionConfig Build(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var typeName = doc.RootElement.GetProperty("$type").GetString();
            var type = Il2CppSystem.Type.GetType(typeName);
            if (type == null) { Note($"ERROR unknown type {typeName}"); return null; }
            var settings = KingArt.GameCore.Utils.JsonUtility.SerializerSettings;
            var obj = Newtonsoft.Json.JsonConvert.DeserializeObject(json, type, settings);
            var cfg = obj?.TryCast<AbstractScriptingActionConfig>();
            if (cfg == null) Note($"ERROR could not build {typeName}");
            return cfg;
        }
        catch (Exception e)
        {
            Note($"ERROR building action: {e.Message} :: {json}");
            return null;
        }
    }
}

[HarmonyPatch(typeof(ConfigService), nameof(ConfigService.TryGetScenarioConfig))]
internal static class Patch_TryGetScenarioConfig
{
    static void Postfix(string identifier, ref ScenarioConfig scenarioConfig, bool __result)
    {
        try { if (__result) Arena.PatchScenario(scenarioConfig); if (__result && identifier == Arena.Scenario) TestPlugin.L.LogInfo($"TryGetScenarioConfig({identifier})"); }
        catch (Exception e) { TestPlugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(ConfigService), nameof(ConfigService.TryGetBattlePlan))]
internal static class Patch_TryGetBattlePlan
{
    static void Postfix(string identifier, ref BattlePlanConfig battleplanConfig, bool __result)
    {
        try { if (__result) Arena.PatchPlan(battleplanConfig); if (__result && identifier == Arena.Scenario) TestPlugin.L.LogInfo($"TryGetBattlePlan({identifier})"); }
        catch (Exception e) { TestPlugin.L.LogError(e); }
    }
}

/// <summary>The loader under ConfigService (and whatever else loads battle plans / scenarios): patch what it returns.</summary>
[HarmonyPatch]
internal static class Patch_LoadBattlePlan
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() => new[]
    {
        AccessTools.Method(typeof(KingArt.BattleLib.Util.BattleSerializationUtil), nameof(KingArt.BattleLib.Util.BattleSerializationUtil.LoadBattlePlanConfig)),
        AccessTools.Method(typeof(KingArt.BattleLib.Util.BattleSerializationUtil), nameof(KingArt.BattleLib.Util.BattleSerializationUtil.LoadBattlePlanConfigAtPath)),
    };

    static void Postfix(System.Reflection.MethodBase __originalMethod, object[] __args, BattlePlanConfig __result)
    {
        try
        {
            TestPlugin.L.LogInfo($"{__originalMethod.Name}({__args[0]}) -> {__result?.Identifier ?? "null"}");
            Arena.PatchPlan(__result);
        }
        catch (Exception e) { TestPlugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(KingArt.BattleLib.Util.BattleSerializationUtil), nameof(KingArt.BattleLib.Util.BattleSerializationUtil.LoadScenarioConfigAtPath))]
internal static class Patch_LoadScenario
{
    static void Postfix(string bytesPath, ScenarioConfig __result)
    {
        try
        {
            if (__result != null && Arena.Current != null && string.Equals(__result.Identifier, Arena.Scenario, StringComparison.OrdinalIgnoreCase))
                TestPlugin.L.LogInfo($"LoadScenarioConfigAtPath({bytesPath}) -> {__result.Identifier}");
            Arena.PatchScenario(__result);
        }
        catch (Exception e) { TestPlugin.L.LogError(e); }
    }
}
