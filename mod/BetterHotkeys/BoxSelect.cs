// Box select without builders (setting BoxSelectSkipsBuilders): after a mouse drag that selected army units and
// builders together, the builders the box added are deselected. A box that caught only builders keeps them, and
// builders already selected before the drag (Shift+drag) stay. Selection is local to this client, as with the
// game's own selection hotkeys.
using System.Collections.Generic;
using System.Linq;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class BoxSelect
{
    private const float DragPixels = 10f;
    private static bool _down;
    private static bool _addHeld;
    private static UnityEngine.Vector2 _from;
    private static HashSet<int> _before = new();
    private static float _watchUntil;

    internal static void ResetBattle()
    {
        _down = false;
        _addHeld = false;
        _before.Clear();
        _watchUntil = 0;
    }

    /// <summary>Every frame in battle.</summary>
    internal static void Tick()
    {
        if (!Engine.Profile.BoxSelectSkipsBuilders) { _down = false; _watchUntil = 0; return; }
        var m = Mouse.current;
        if (m == null) return;
        var now = UnityEngine.Time.realtimeSinceStartup;
        if (m.leftButton.wasPressedThisFrame)
        {
            _down = true;
            _from = m.position.ReadValue();
            _before = new HashSet<int>(MultiCast.Selected());
            _watchUntil = 0;
        }
        if (_down && !m.leftButton.isPressed)
        {
            _down = false;
            var kb = Keyboard.current;
            var addMod = Modifier.Parse(string.IsNullOrWhiteSpace(Engine.Profile.AddToSelectionModifier) ? "Shift" : Engine.Profile.AddToSelectionModifier);
            _addHeld = kb != null && ((addMod.Valid && addMod.Held(kb)) || kb.shiftKey.isPressed || kb.ctrlKey.isPressed);
            if ((m.position.ReadValue() - _from).magnitude >= DragPixels) _watchUntil = now + 0.15f;
        }
        if (_watchUntil <= 0) return;
        if (now > _watchUntil) { _watchUntil = 0; return; }
        if (Keyboard.current?.anyKey.wasPressedThisFrame == true) { _watchUntil = 0; return; }
        var sel = MultiCast.Selected();
        if (sel.Count == _before.Count && sel.All(_before.Contains)) return; // the game hasn't applied the box yet
        _watchUntil = 0;
        var candidates = _addHeld ? sel.Where(id => !_before.Contains(id)).ToList() : sel;
        var constructors = GameState.BattleView?.ConstructorSystemActor;
        bool Builder(int id) { try { return constructors != null && constructors.IsConstructor(id); } catch { return false; } }
        var builders = candidates.Where(Builder).ToList();
        if (builders.Count == 0 || builders.Count == candidates.Count) return; // none, or only builders: as the game did
        var keep = sel.Where(id => !builders.Contains(id)).ToList();
        var s = GameState.Selection;
        if (s == null) return;
        s.ClearSelection(false);
        foreach (var id in keep) s.SelectEntity(id, false);
        Plugin.Dbg($"Box select: left out {builders.Count} builder(s), kept {keep.Count} unit(s).");
    }
}
