// Starts a local single-player match on the arena scenario, the way the skirmish lobby does at the end:
// ILoadingManager.StartSingleplayerScenario(scenario id, BattleSetup, difficulty, ...). The BattleSetup is
// built from the scenario's own battle slots (BattleSetup.InitFromBattleSlotsConfig), then the factions,
// heroes and the AI opponent are set. Purely local: no lobby, no network.
using System;
using System.Linq;
using KingArt.Application;
using KingArt.BattleLib.Config;
using KingArt.BattleLib.Config.OperatorConfigs;
using KingArt.GameCore;
using KingArt.GameCore.ApplicationState;
using KingArt.Serialization;

namespace BetterHotkeys.Tests;

public static class MatchStarter
{
    public static Il2CppSystem.Threading.Tasks.Task StartTask;

    public static ILoadingManager LoadingManager()
    {
        try { return ServiceLocator.GetService<ILoadingManager>(); } catch { return null; }
    }

    public static IConfigService ConfigService()
    {
        try { return ServiceLocator.GetService<IConfigService>(); } catch { return null; }
    }

    public static ApplicationState? AppState()
    {
        try
        {
            var h = ServiceLocator.GetService<IApplicationStateHandler>();
            if (h != null) return h.CurrentState;
        }
        catch { /* not registered */ }
        return null;
    }

    /// <summary>Returns an error message, or null when the start was requested.</summary>
    public static string Start(RunRequest request)
    {
        var cs = ConfigService();
        if (cs == null) return "IConfigService not found in the ServiceLocator.";
        var lm = LoadingManager();
        if (lm == null) return "ILoadingManager not found in the ServiceLocator.";
        var spec = request.Tests[0];
        var scenario = request.Scenario;
        if (!cs.TryGetScenarioConfig(scenario, out var sc, true) || sc == null) return $"Scenario {scenario} not found.";
        Arena.PatchScenario(sc); // the postfix does it too; idempotent
        if (cs.TryGetBattlePlan(scenario, out var bp, true) && bp != null) Arena.PatchPlan(bp);
        else Arena.Note($"no battle plan named {scenario} (will patch whatever the loader returns).");

        var a = Arena.Current;
        var difficulty = Enum.Parse<GameDifficulty>(spec.Difficulty, true);
        var setup = new BattleSetup();
        setup.InitFromBattleSlotsConfig(sc.BattleSlotsConfig);
        setup.GameDifficulty = difficulty;
        setup.ScenarioModes = ScenarioModes.Skirmish;
        var slots = setup.Slots;
        for (var i = 0; slots != null && i < slots.Count; i++)
        {
            var s = slots[i];
            var id = (int)s.BattleSlotId;
            if (id == a.PlayerSlot) Configure(sc, s, a.PlayerFaction, a.PlayerHero, AIType.None);
            else if (id == a.EnemySlot) Configure(sc, s, a.EnemyFaction, a.EnemyHero, AIType.Skirmish);
        }
        Arena.Note("battle setup: " + string.Join("; ", Enumerable.Range(0, slots?.Count ?? 0).Select(i =>
        {
            var s = slots[i];
            return $"slot {(int)s.BattleSlotId} {s.ChosenFaction} team {(int)s.ChosenTeam} AI {s.AIType} heroes [{string.Join(",", ToList(s.ChosenHeroIdentifiers))}]";
        })));
        // lightingOverride: an empty Il2CppSystem.Nullable<...> (interop wrappers are objects: default would be a null pointer).
        var method = typeof(ILoadingManager).GetMethod(nameof(ILoadingManager.StartSingleplayerScenario));
        var noLighting = Activator.CreateInstance(method.GetParameters()[3].ParameterType);
        Arena.Note($"lightingOverride: empty {noLighting.GetType().FullName}");
        StartTask = (Il2CppSystem.Threading.Tasks.Task)method.Invoke(lm, new object[] { scenario, setup, difficulty, noLighting, 0, false, true, spec.Seed });
        return null;
    }

    private static System.Collections.Generic.List<string> ToList(Il2CppSystem.Collections.Generic.List<string> l)
    {
        var r = new System.Collections.Generic.List<string>();
        for (var i = 0; l != null && i < l.Count; i++) r.Add(l[i]);
        return r;
    }

    private static void Configure(ScenarioConfig sc, BattleSetup.Slot s, string faction, string hero, AIType ai)
    {
        var f = Enum.Parse<Faction>(faction, true);
        s.ChosenFaction = f;
        s.AIType = ai;
        if (ai != AIType.None) s.AIDifficulty = AIDifficulty.Easy;
        if (string.IsNullOrEmpty(hero))
        {
            try
            {
                var heroes = sc.FactionsAvailableHeroes;
                if (heroes != null && heroes.ContainsKey(f) && heroes[f].Count > 0) hero = heroes[f][0];
            }
            catch (Exception e) { Arena.Note($"hero lookup failed: {e.Message}"); }
        }
        var list = new Il2CppSystem.Collections.Generic.List<string>();
        if (!string.IsNullOrEmpty(hero)) list.Add(hero);
        s.ChosenHeroIdentifiers = list;
    }
}
