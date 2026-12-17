// Remembers every command card the mod has seen in battle (BepInEx/config/BetterHotkeys/cards.json): the HUD's
// exact slot layout, which UnitCatalog uses in place of the layout it builds from the game data. Plain data only:
// slot, ability id, icon name, whether it can auto-cast, the game's key for the slot, and upgrade options.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace BetterHotkeys;

public class CachedButton
{
    public string Slot { get; set; }
    public string OrderId { get; set; }
    public string Icon { get; set; }
    public bool IsAbility { get; set; }
    public bool CanAutoCast { get; set; }
    /// <summary>The game's own key for the slot when the card was seen (profile string).</summary>
    public string GameKey { get; set; }
}

public class CachedUpgrade
{
    public string Id { get; set; }
    public string Icon { get; set; }
}

public class CachedUnit
{
    public List<CachedButton> Buttons { get; set; } = new();
    public List<CachedUpgrade> Upgrades { get; set; } = new();
}

public static class CardCache
{
    private static Dictionary<string, CachedUnit> _units;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>Bumped whenever cards.json changes so UnitCatalog can cache merged entries.</summary>
    internal static int Version { get; private set; }

    public static string FilePath => Path.Combine(Profile.Dir, "cards.json");

    public static Dictionary<string, CachedUnit> Units
    {
        get
        {
            if (_units != null) return _units;
            try
            {
                _units = File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<Dictionary<string, CachedUnit>>(File.ReadAllText(FilePath), Json)
                    : null;
            }
            catch (Exception e) { Plugin.L.LogWarning($"cards.json unreadable, starting a new one: {e.Message}"); }
            return _units ??= new Dictionary<string, CachedUnit>();
        }
    }

    /// <summary>Called when the engine builds a unit's card. Saves only when something changed.</summary>
    /// <summary>A production menu slot (Structure_Slot_N), not a card button (Structure_Order_Slot_N).</summary>
    public static bool IsProduction(string slot) => slot != null && slot.StartsWith("Structure_Slot_", StringComparison.Ordinal);

    public static void Remember(string unitId, int entity, IEnumerable<CardEntry> card)
    {
        if (string.IsNullOrEmpty(unitId)) return;
        try
        {
            // The production menu's buttons are tracked with the card (for their keys) but aren't part of it.
            var buttons = card.Where(e => !IsProduction(e.Slot) && e.Button.Kind != "production" && e.Button.Kind != "upgrade-menu").Select(e => new CachedButton
            {
                Slot = e.Slot,
                OrderId = e.OrderId,
                Icon = e.Button.Icon,
                IsAbility = e.Button.Ability != null,
                CanAutoCast = e.Button.Ability != null && e.Button.Ability.CanAutoExecute,
                GameKey = Bindings.SlotChord(e.Slot) is var c && c.Valid ? c.ToProfileString() : null,
            }).OrderBy(b => b.Slot).ToList();
            if (buttons.Count == 0) return;
            var upgrades = (UpgradePlans.Options(entity) ?? new List<(string id, string icon)>())
                .Select(o => new CachedUpgrade { Id = o.id, Icon = o.icon }).ToList();

            Units.TryGetValue(unitId, out var old);
            var now = new CachedUnit { Buttons = buttons, Upgrades = upgrades.Count > 0 ? upgrades : old?.Upgrades ?? new List<CachedUpgrade>() };
            if (old != null && JsonSerializer.Serialize(old) == JsonSerializer.Serialize(now)) return;
            Units[unitId] = now;
            Version++;
            Directory.CreateDirectory(Profile.Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Units, Json));
            File.Move(tmp, FilePath, overwrite: true);
            Plugin.Dbg($"cards.json: {(old == null ? "added" : "updated")} {unitId}.");
        }
        catch (Exception e) { Plugin.L.LogWarning($"cards.json: couldn't remember {unitId}: {e.Message}"); }
    }
}
