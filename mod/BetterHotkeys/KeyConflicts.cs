// Key conflicts outside any card, for the editor's Global tab: the mod's own hotkeys against each other and against
// the game's global actions, and the game's actions against each other once the player changed one of them.
// Card buttons are checked per card (Engine.CheckConflicts, the editor's card view).
using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterHotkeys;

internal class KeyConflict
{
    public Chord Key;
    /// <summary>(shown name, target): "game:Map/Action" or "mod:BetterHotkeys/Name".</summary>
    public readonly List<(string name, string target)> Items = new();
    /// <summary>What happens: "both fire", "the game's key is off while it is set".</summary>
    public string Effect;

    public string Line => $"{Key.ToLabel()}: {string.Join(" · ", Items.Select(i => i.name))} ({Effect})";
}

internal static class KeyConflicts
{
    /// <summary>Input maps that are never on during a battle's gameplay (debug tools, photo mode, the scripting
    /// editor, the splash screen): their keys don't clash with gameplay keys.</summary>
    internal static bool Inactive(string map) =>
        map.StartsWith("Debug", StringComparison.OrdinalIgnoreCase) || map == "General" ||
        map.StartsWith("ScriptingEditor", StringComparison.OrdinalIgnoreCase) ||
        map.StartsWith("Photomode", StringComparison.OrdinalIgnoreCase);

    private static readonly HashSet<string> GlobalMaps = new(StringComparer.OrdinalIgnoreCase) { "Gameplay", "UI", "Camera" };

    /// <summary>Card-slot actions (Order_Slot_n, Structure_Research_n...): the engine checks them per card.</summary>
    internal static bool IsCardSlot(string map, string name) =>
        map.StartsWith("InGame", StringComparison.OrdinalIgnoreCase) &&
        System.Text.RegularExpressions.Regex.IsMatch(name ?? "", @"_(Slot|Research|Skill)_\d+$");

    /// <summary>A game action's keys: the mod's when the profile sets one, else the game's.</summary>
    internal static List<Chord> Chords(Profile p, GameKey k)
    {
        var text = (p.GameActionKeys.TryGetValue(k.Path, out var v1) && !string.IsNullOrWhiteSpace(v1)) ? v1
                 : (p.GameActionKeys.TryGetValue(k.Action, out var v2) && !string.IsNullOrWhiteSpace(v2)) ? v2
                 : k.Keys;
        return (text ?? "").Split(" / ").Select(t => t.Trim()).Where(t => t.Length > 0)
            .Select(Chord.Parse).Where(c => c.Valid).ToList();
    }

    public static List<KeyConflict> Global(Profile p)
    {
        var result = new List<KeyConflict>();
        var mods = GlobalHotkeys.All(p).Where(m => m.chord.Valid).ToList();
        foreach (var g in mods.GroupBy(m => m.chord).Where(g => g.Count() > 1))
        {
            var c = new KeyConflict { Key = g.Key, Effect = "all fire" };
            foreach (var m in g) c.Items.Add((GlobalHotkeys.Label(m.name), "mod:" + m.name));
            result.Add(c);
        }

        // A mod key on a key of the default unit card (Retreat F, Ability 1...): both fire with a unit selected.
        string[] cardNames = { "Retreat", "Reinforce", "Attack move", "Halt", null, "Ability 1", "Ability 2", "Ability 3", "Ability 4", "Ability 5" };
        for (var i = 0; i < cardNames.Length; i++)
        {
            if (cardNames[i] == null) continue;
            var slot = $"Order_Slot_{i}";
            var key = p.GenericUnitLayout.TryGetValue(slot, out var g) && !string.IsNullOrWhiteSpace(g) ? Chord.Parse(g) : Bindings.SlotChordAnywhere(slot);
            var hit = mods.Where(m => key.Valid && m.chord.Equals(key)).ToList();
            if (hit.Count == 0) continue;
            var c = new KeyConflict { Key = key, Effect = "both fire while a unit is selected" };
            c.Items.Add(($"{cardNames[i]} (unit card)", "slot:" + slot));
            foreach (var m in hit) c.Items.Add((GlobalHotkeys.Label(m.name), "mod:" + m.name));
            result.Add(c);
        }

        var keys = GameKeys.All();
        if (keys == null) return result;
        var actions = keys.Where(k => !k.CompositeOnly && !k.IsModifier && !Inactive(k.Map) && !IsCardSlot(k.Map, k.Action))
            .Select(k => (k, chords: Chords(p, k), mine: p.GameActionKeys.ContainsKey(k.Path))).ToList();

        // A mod hotkey takes its key from the game's actions (GameActions.TakeOverForModKeys), unless the player
        // gave that game action the same key on purpose: then both fire.
        foreach (var m in mods)
        {
            var hit = actions.Where(a => a.chords.Contains(m.chord)).ToList();
            if (hit.Count == 0) continue;
            var c = new KeyConflict { Key = m.chord, Effect = hit.Any(a => a.mine) ? "both fire" : "the game's key is off while it is set" };
            c.Items.Add((GlobalHotkeys.Label(m.name), "mod:" + m.name));
            foreach (var a in hit) c.Items.Add((a.k.Name, "game:" + a.k.Path));
            result.Add(c);
        }

        // Game actions sharing a key, one of them set by the mod: both in the global maps, or in the same map.
        var done = new HashSet<string>();
        foreach (var a in actions.Where(a => a.mine))
            foreach (var chord in a.chords)
            {
                var others = actions.Where(b => b.k.Path != a.k.Path && b.chords.Contains(chord) &&
                    (b.k.Map == a.k.Map || GlobalMaps.Contains(a.k.Map) && GlobalMaps.Contains(b.k.Map))).ToList();
                if (others.Count == 0) continue;
                var id = chord + "|" + string.Join("|", others.Select(o => o.k.Path).Append(a.k.Path).OrderBy(x => x));
                if (!done.Add(id) || mods.Any(m => m.chord.Equals(chord))) continue; // listed with the mod key
                var c = new KeyConflict { Key = chord, Effect = "both fire" };
                c.Items.Add((a.k.Name, "game:" + a.k.Path));
                foreach (var o in others) c.Items.Add((o.k.Name, "game:" + o.k.Path));
                result.Add(c);
            }
        return result;
    }
}
