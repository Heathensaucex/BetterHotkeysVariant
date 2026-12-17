// The game's own hotkeys as its Controls menu lists them, for the editor's Global tab: every action the game
// names in its Controls menu (text key settings_control_<action>_name), grouped like the game's menu, debug
// actions left out. Their keys are read with the mod's rebinds taken out, so they are the game's (and the
// player's own Controls-menu changes), and snapshotted into profile.json (GameKeys) the first time the mod sees
// them. Editing one goes through GameActionKeys (GameActions.cs), local input settings only.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public class GameKey
{
    /// <summary>"Map/Action", the GameActionKeys key.</summary>
    public string Path, Map, Action, Name, Group;
    /// <summary>The game's key(s) in profile form ("U", "Ctrl+A", "Shift" for a modifier), "" when none.</summary>
    public string Keys = "";
    /// <summary>A modifier action (Shift / Ctrl / Alt held with something else).</summary>
    public bool IsModifier;
    /// <summary>Bound only through a multi-part composite (e.g. W A S D): shown, changed in the game's menu.</summary>
    public bool CompositeOnly;
    public int Order;
}

public static class GameKeys
{
    // Maps in the game's menu order; the ones the game's text has no group name for get one here.
    private static readonly (string map, string fallback)[] Maps =
    {
        ("Gameplay", "Game"), ("InGameCommands", "Unit Hotkeys"), ("InGameCommandsWargear", "Wargear"),
        ("InGameStructureCommands", "Building Hotkeys"), ("InGameCommandsBuilding", "Building Placement"),
        ("InGameReserveCommands", "Reserves"), ("UI", "UI"), ("Camera", "Camera"), ("General", "General"),
    };

    private static List<GameKey> _cache;

    /// <summary>Forget the list (the game's keys may have changed).</summary>
    public static void Forget() => _cache = null;

    /// <summary>The game's named hotkeys, null while the game's text or input actions aren't loaded yet.</summary>
    public static List<GameKey> All()
    {
        if (_cache != null) return _cache;
        if (!Loca.Ready) return null;
        var list = new List<GameKey>();
        var suspended = GameActions.Suspend(); // read the game's keys, not the mod's
        try
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var asset in Bindings.InputAssets())
            {
                if (asset == null) continue;
                var maps = asset.actionMaps.ToArray();
                foreach (var map in maps)
                {
                    if (map == null) continue;
                    var mi = Array.FindIndex(Maps, m => string.Equals(m.map, map.name, StringComparison.OrdinalIgnoreCase));
                    if (mi < 0) continue; // Debug, DebugEditor and anything unknown
                    var group = Loca.First(Maps[mi].fallback, $"settings_control_group_{map.name.ToLowerInvariant()}_name");
                    var actions = map.actions.ToArray();
                    for (var i = 0; i < actions.Length; i++)
                    {
                        var a = actions[i];
                        if (a == null) continue;
                        var path = $"{map.name}/{a.name}";
                        if (!seen.Add(path)) continue;
                        var name = Loca.First(null, $"settings_control_{a.name.ToLowerInvariant()}_name");
                        if (name == null || name.StartsWith("DEBUG", StringComparison.OrdinalIgnoreCase)) continue;
                        // The game's Controls menu has these two swapped: the HUD puts Self Destruction (Demolish) in
                        // Structure_Order_Slot_0 and Place Rally Point in Structure_Order_Slot_1. Named as the HUD uses them.
                        if (map.name == "InGameStructureCommands" && (a.name == "Structure_Order_Slot_0" || a.name == "Structure_Order_Slot_1"))
                            name = Loca.First(null, $"settings_control_{(a.name.EndsWith("0") ? "structure_order_slot_1" : "structure_order_slot_0")}_name") ?? name;
                        var k = new GameKey { Path = path, Map = map.name, Action = a.name, Name = name, Group = group, Order = mi * 1000 + i };
                        Read(a, k);
                        list.Add(k);
                    }
                }
            }
        }
        catch (Exception e) { Plugin.L.LogError($"Reading the game's hotkeys failed: {e}"); }
        finally { GameActions.Resume(suspended); }
        if (list.Count == 0) return null;
        // Clean-up: a modifier the game repeats in several maps (Control / Shift modifier) once, in its first group;
        // modifiers after the keys of their group.
        var modsSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        list = list.OrderBy(k => k.Order).Where(k => !k.IsModifier || modsSeen.Add(k.Name)).ToList();
        var groupOrder = list.Select(k => k.Group).Distinct().ToList();
        // Numbered families (Order_Slot_0..14, Structure_Research_0..4...) are stored backwards: each family in
        // ascending number, at the place of its first member.
        string Family(GameKey k) => k.Action.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        int Number(GameKey k) => int.TryParse(k.Action.Substring(Family(k).Length), out var n) ? n : -1;
        var familyRank = list.GroupBy(Family).ToDictionary(g => g.Key, g => g.OrderBy(Number).First().Order);
        _cache = list.OrderBy(k => groupOrder.IndexOf(k.Group)).ThenBy(k => k.IsModifier ? 1 : 0)
                     .ThenBy(k => familyRank[Family(k)]).ThenBy(Number).ThenBy(k => k.Order).ToList();
        Plugin.Dbg($"Game hotkeys: {_cache.Count} named actions in {groupOrder.Count} groups: " +
                   string.Join(" | ", _cache.GroupBy(k => k.Group).Select(g => $"{g.Key}: " + string.Join(", ", g.Select(k => $"{k.Name}={(k.CompositeOnly ? "(composite)" : k.Keys)}")))));
        return _cache;
    }

    private static void Read(InputAction a, GameKey k)
    {
        var keys = new List<string>();
        var b = a.bindings.ToArray();
        var composite = false;
        for (var i = 0; i < b.Length; i++)
        {
            var bi = b[i];
            if (bi.isPartOfComposite) continue;
            if (!bi.isComposite)
            {
                var key = Chord.KeyFromPath(bi.effectivePath);
                if (!key.Valid) continue;
                if (key.IsModifier) { k.IsModifier = true; keys.Add(ModifierName(key.KeyboardKey)); }
                else keys.Add(new Chord(key).ToProfileString());
                continue;
            }
            // Modifier composites become a chord; other composites (2D vectors, W A S D) stay the game's.
            bool ctrl = false, shift = false, alt = false, other = false;
            var main = default(InputKey);
            for (var j = i + 1; j < b.Length && b[j].isPartOfComposite; j++)
            {
                var part = b[j];
                var pk = Chord.KeyFromPath(part.effectivePath);
                if (!pk.Valid) continue;
                var pn = (part.name ?? "").ToLowerInvariant();
                if (pn.StartsWith("modifier"))
                {
                    if (pk.IsMouse) { other = true; continue; }
                    var kbk = pk.KeyboardKey;
                    ctrl |= kbk is Key.LeftCtrl or Key.RightCtrl;
                    shift |= kbk is Key.LeftShift or Key.RightShift;
                    alt |= kbk is Key.LeftAlt or Key.RightAlt;
                }
                else if (pn == "binding" || pn == "button") main = pk;
                else other = true;
            }
            if (main.Valid && !other) keys.Add(new Chord(main, ctrl, shift, alt).ToProfileString());
            else composite = true;
        }
        k.Keys = string.Join(" / ", keys.Distinct());
        k.CompositeOnly = composite && keys.Count == 0;
    }

    private static string ModifierName(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl ? "Ctrl" : key is Key.LeftShift or Key.RightShift ? "Shift" : key is Key.LeftAlt or Key.RightAlt ? "Alt" : key.ToString();

    private static bool _snapshotDone;

    /// <summary>The battle maps are loaded too (in the menus only some are): a snapshot of fewer would be partial.</summary>
    public static bool Complete(List<GameKey> keys) =>
        keys != null && keys.Any(k => k.Map == "Gameplay") && keys.Any(k => k.Map == "InGameCommands");

    /// <summary>First launch: the game's keys go into profile.json (GameKeys) once, as soon as they can be read.
    /// Called once a second; nothing to do after that.</summary>
    public static void SnapshotOnce()
    {
        if (_snapshotDone) return;
        if (Engine.Profile.GameKeys.Count > 0) { _snapshotDone = true; return; }
        if (GameState.BattleManager == null) return;
        var keys = All();
        if (!Complete(keys)) { Forget(); return; }
        TakeSnapshot(keys);
        _snapshotDone = true;
    }

    /// <summary>Store the game's current keys in profile.json (first launch, or the editor's re-read button).</summary>
    public static void TakeSnapshot(List<GameKey> keys)
    {
        var p = Engine.Profile.Clone();
        p.GameKeys = keys.ToDictionary(k => k.Path, k => k.CompositeOnly ? "(composite)" : k.Keys, StringComparer.OrdinalIgnoreCase);
        Engine.SaveAndApply(p);
        Plugin.L.LogInfo($"Game hotkeys: the game's {keys.Count} named keys saved in profile.json (GameKeys).");
    }
}
