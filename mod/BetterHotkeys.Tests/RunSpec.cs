// The run request (BepInEx/config/BetterHotkeys.Tests/run.json, written by tools/run_tests.sh): a batch of
// test specs from specs/ run one after another in ONE mission. The arena is the union of the specs' arenas
// (each test spawns its own units at its own spot). See README.md for the format.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BetterHotkeys.Tests;

public class RunRequest
{
    /// <summary>Unique per request; results go to results-&lt;Id&gt;.json / summary-&lt;Id&gt;.txt.</summary>
    public string Id { get; set; } = "run";
    /// <summary>After the batch: wait in game for the next request (true) or quit (false).</summary>
    public bool KeepAlive { get; set; }
    /// <summary>Quit the game now (no tests).</summary>
    public bool Quit { get; set; }
    /// <summary>Whole batch, from the request being picked up to the results, seconds.</summary>
    public int TimeoutSeconds { get; set; } = 1200;
    public List<RunSpec> Tests { get; set; } = new();

    public static RunRequest Load(string path) => JsonSerializer.Deserialize<RunRequest>(File.ReadAllText(path), RunSpec.Json);

    /// <summary>The batch's arena: global settings of the first test, spawns / resources / income / extra actions of all.</summary>
    public ArenaSpec MergedArena()
    {
        var first = Tests.FirstOrDefault()?.Arena ?? new ArenaSpec();
        var m = new ArenaSpec
        {
            PlayerSlot = first.PlayerSlot, PlayerFaction = first.PlayerFaction, PlayerHero = first.PlayerHero,
            EnemySlot = first.EnemySlot, EnemyFaction = first.EnemyFaction, EnemyHero = first.EnemyHero,
            AiOff = first.AiOff, FogOff = first.FogOff, RemoveEnemyArmy = first.RemoveEnemyArmy,
            RemovePlayerArmy = Tests.Any(t => t.Arena.RemovePlayerArmy),
            IgnoreUpgradeResearch = Tests.Any(t => t.Arena.IgnoreUpgradeResearch),
        };
        foreach (var t in Tests)
        {
            m.Spawns.AddRange(t.Arena.Spawns);
            m.Resources.AddRange(t.Arena.Resources);
            foreach (var i in t.Arena.Income) if (!m.Income.Any(x => x.Slot == i.Slot)) m.Income.Add(i);
            m.ExtraActions.AddRange(t.Arena.ExtraActions);
        }
        return m;
    }

    public string Scenario => Tests.FirstOrDefault()?.Scenario ?? "HiveCity_HighStratum_mp_2p_01";
}

public class RunSpec
{
    public string Name { get; set; } = "unnamed";
    public string Description { get; set; } = "";
    /// <summary>Scenario identifier (the arena is built on it in memory).</summary>
    public string Scenario { get; set; } = "HiveCity_HighStratum_mp_2p_01";
    /// <summary>This test's steps, seconds.</summary>
    public int TimeoutSeconds { get; set; } = 180;
    /// <summary>Position in a batch (the launcher sorts by it, default 50): tests that change slot-wide state go last.</summary>
    public int Order { get; set; } = 50;
    /// <summary>Seconds to wait in the main menu before starting the match (first test of the batch decides).</summary>
    public float MenuSettleSeconds { get; set; } = 3f;
    /// <summary>Seconds to wait once the battle runs before the first test (spawns, HUD).</summary>
    public float BattleSettleSeconds { get; set; } = 6f;
    public int Seed { get; set; } = 12345;
    public string Difficulty { get; set; } = "Normal";
    /// <summary>This test's area: [x, y, radius]. "select" / "units" only see own units inside it (others' tests
    /// share the map). Null = the whole map.</summary>
    public List<float> Spot { get; set; }
    public ArenaSpec Arena { get; set; } = new();
    /// <summary>A Better Hotkeys profile (profile.json format), used in memory instead of the player's. Null = the player's.</summary>
    public JsonElement? Profile { get; set; }
    public List<JsonElement> Steps { get; set; } = new();

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
    };

}

public class ArenaSpec
{
    public int PlayerSlot { get; set; } = 1;
    public string PlayerFaction { get; set; } = "AdeptusMechanicus";
    /// <summary>Hero unit id; null = the scenario's first hero for that faction.</summary>
    public string PlayerHero { get; set; }
    public int EnemySlot { get; set; } = 2;
    public string EnemyFaction { get; set; } = "Necron";
    public string EnemyHero { get; set; }
    /// <summary>Enemy AI off (scenario AIBehaviourEnabled false and the enemy slot's AiConfig disabled).</summary>
    public bool AiOff { get; set; } = true;
    public bool FogOff { get; set; } = true;
    /// <summary>Disable the enemy's starting army and hero (its HQ stays, so the match doesn't end).</summary>
    public bool RemoveEnemyArmy { get; set; } = true;
    /// <summary>Disable the player's starting army and hero (HQ stays).</summary>
    public bool RemovePlayerArmy { get; set; } = false;
    /// <summary>Player slot: upgrades need no research.</summary>
    public bool IgnoreUpgradeResearch { get; set; } = false;
    public List<SpawnSpec> Spawns { get; set; } = new();
    /// <summary>Exact resources at start (SetResourceAmountScriptingActionConfig).</summary>
    public List<ResourceSpec> Resources { get; set; } = new();
    /// <summary>Income on/off per slot (ToggleGatherResourcesScriptingActionConfig).</summary>
    public List<IncomeSpec> Income { get; set; } = new();
    /// <summary>Raw scripting action configs (game JSON with "$type"), appended to the battle plan's InstantActions.</summary>
    public List<JsonElement> ExtraActions { get; set; } = new();
}

public class SpawnSpec
{
    public string Unit { get; set; }
    public int Slot { get; set; } = 1;
    public float X { get; set; }
    public float Y { get; set; }
    public int Count { get; set; } = 1;
    /// <summary>Spacing between copies along X, metres.</summary>
    public float Spacing { get; set; } = 6f;
    /// <summary>CombatStance value (2 = hold position); null = the unit's default.</summary>
    public int? Stance { get; set; }
    /// <summary>DealNoDamage.</summary>
    public bool Passive { get; set; }
    /// <summary>Unaware: the unit does not acquire targets on its own; an explicit order still works.</summary>
    public bool Unaware { get; set; }
    public bool Invulnerable { get; set; }
    public float Direction { get; set; }
}

public class ResourceSpec
{
    public int Slot { get; set; } = 1;
    /// <summary>KingArt.BattleLib.Resources.ResourceType name: Requisition, Power, Dominion, ...</summary>
    public string Type { get; set; } = "Requisition";
    public float Amount { get; set; }
    /// <summary>ResourceAdjustment: Set, Add, Subtract.</summary>
    public string Adjust { get; set; } = "Set";
}

public class IncomeSpec
{
    public int Slot { get; set; } = 1;
    public bool Gather { get; set; }
}
