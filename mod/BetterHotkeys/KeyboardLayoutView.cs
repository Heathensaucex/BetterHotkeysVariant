using System;
using System.Collections.Generic;
using System.Linq;

namespace BetterHotkeys;

/// <summary>Built-in keyboard layout grid model for inspecting and rebinding Dawn of War IV hotkeys.</summary>
public static class KeyboardLayoutView
{
    public sealed class KeyCell
    {
        public string KeyLabel { get; set; } = "";
        public string ProfileToken { get; set; } = "";
        public List<string> BoundActions { get; } = new();
        public bool HasOverride { get; set; }
        public bool HasConflict => BoundActions.Count > 1;
    }

    public static readonly string[][] StandardRows =
    {
        new[] { "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" },
        new[] { "Q", "W", "E", "R", "T", "Y", "U", "I", "O", "P", "[", "]", "\\" },
        new[] { "A", "S", "D", "F", "G", "H", "J", "K", "L", ";", "'" },
        new[] { "Z", "X", "C", "V", "B", "N", "M", ",", ".", "/" },
    };

    public static List<List<KeyCell>> BuildGrid(IEnumerable<(string label, Chord chord, bool overridden)> bindings, string[][] rows = null)
    {
        var activeRows = rows ?? StandardRows;
        var map = new Dictionary<string, KeyCell>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in activeRows)
        {
            foreach (var k in row)
            {
                if (!map.ContainsKey(k))
                    map[k] = new KeyCell { KeyLabel = k, ProfileToken = k };
            }
        }

        if (bindings != null)
        {
            foreach (var item in bindings)
            {
                if (!item.chord.Valid) continue;
                var shortKey = item.chord.ToShortString()?.Trim() ?? "";
                if (string.IsNullOrEmpty(shortKey)) continue;

                var parts = shortKey.Split('+');
                var baseKey = parts[parts.Length - 1].Trim();
                if (!map.TryGetValue(baseKey, out var cell))
                {
                    cell = new KeyCell { KeyLabel = baseKey, ProfileToken = item.chord.ToProfileString() };
                    map[baseKey] = cell;
                }

                var entryText = parts.Length > 1 ? $"{shortKey}: {item.label}" : item.label;
                if (!cell.BoundActions.Contains(entryText))
                    cell.BoundActions.Add(entryText);
                if (item.overridden)
                    cell.HasOverride = true;
            }
        }

        return activeRows
            .Select(r => r.Select(k => map[k]).ToList())
            .ToList();
    }
}