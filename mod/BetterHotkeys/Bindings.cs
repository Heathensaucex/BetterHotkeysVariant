// Reads the game's live key bindings (defaults + the player's own Controls-menu changes).
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class Bindings
{
    /// <summary>Maps whose actions count as global (non-unit) hotkeys.</summary>
    public static readonly HashSet<string> GlobalMaps = new(StringComparer.OrdinalIgnoreCase) { "Gameplay", "UI", "Camera" };
    public const string UnitCommandMap = "InGameCommands";

    /// <summary>"Map/Action" -> chords currently bound to it.</summary>
    public static readonly Dictionary<string, List<Chord>> Live = new();
    /// <summary>Chord -> global actions using it.</summary>
    public static readonly Dictionary<Chord, List<string>> GlobalByChord = new();
    /// <summary>Global action name -> InputAction, to switch one off while a unit override shadows it.</summary>
    public static readonly Dictionary<string, InputAction> GlobalActions = new();
    private static int _lastCount = -1;

    /// <summary>Re-read the bindings. Cheap enough to call on each new command card.</summary>
    public static void Refresh()
    {
        // Global actions the mod switched off itself (a card button took their key) are still the game's
        // hotkeys: keep them in the index, or the next card would neither warn about them nor keep them off.
        var keep = GlobalActions.Where(kv => Engine.IsShadowed(kv.Key)).Select(kv => kv.Value).ToList();
        Live.Clear();
        GlobalByChord.Clear();
        GlobalActions.Clear();
        var enabled = InputSystem.ListEnabledActions();
        var actions = new List<InputAction>();
        for (var i = 0; i < enabled.Count; i++) actions.Add(enabled[i]);
        foreach (var a in keep) if (a != null && !a.WasCollected && !actions.Contains(a)) actions.Add(a);
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            if (action == null || action.WasCollected) continue;
            try
            {
                var map = action.actionMap?.name ?? "";
                var full = $"{map}/{action.name}";
                var chords = ReadChords(action);
                Live[full] = chords;
                if (!GlobalMaps.Contains(map)) continue;
                GlobalActions[full] = action;
                foreach (var c in chords)
                {
                    if (!GlobalByChord.TryGetValue(c, out var list)) GlobalByChord[c] = list = new List<string>();
                    if (!list.Contains(full)) list.Add(full);
                }
            }
            catch { /* action collected or gone */ }
        }
        if (actions.Count != _lastCount)
        {
            _lastCount = actions.Count;
            Plugin.Dbg($"Bindings: {actions.Count} enabled actions, {GlobalByChord.Count} global key chords.");
        }
    }

    /// <summary>Current key of a HUD slot action (Order_Slot_3, Wargear_Slot_1...), from the game's own settings.
    /// Looks in the unit command map first, then in any non-global map that has an action of that name.</summary>
    public static Chord SlotChord(string slot)
    {
        if (Live.TryGetValue($"{UnitCommandMap}/{slot}", out var list) && list.Count > 0) return list[0];
        foreach (var (name, chords) in Live)
        {
            if (chords.Count == 0 || !name.EndsWith("/" + slot)) continue;
            if (GlobalMaps.Contains(name.Substring(0, name.IndexOf('/')))) continue;
            return chords[0];
        }
        return default;
    }

    private static readonly Dictionary<string, Chord> AnyState = new();

    /// <summary>Forget the keys read by <see cref="SlotChordAnywhere"/> (the player may have changed them).</summary>
    public static void ForgetAnywhere() => AnyState.Clear();

    private static List<InputActionAsset> _assets;
    private static float _assetsAt = -1000f;

    /// <summary>The game's loaded input assets. Resources.FindObjectsOfTypeAll scans every object, so the list is
    /// kept for a few seconds (the editor asks for it many times per redraw).</summary>
    public static List<InputActionAsset> InputAssets()
    {
        var now = UnityEngine.Time.realtimeSinceStartup;
        if (_assets == null || now - _assetsAt > 5f)
        {
            _assets = new List<InputActionAsset>();
            try { foreach (var a in UnityEngine.Resources.FindObjectsOfTypeAll<InputActionAsset>()) if (a != null) _assets.Add(a); }
            catch (Exception e) { Plugin.Dbg($"Input assets: {e.Message}"); }
            _assetsAt = now;
        }
        return _assets;
    }

    /// <summary>
    /// The game's key for a HUD slot, also outside battle (main menu): the enabled actions first, else the slot's
    /// action in any loaded input asset, even a disabled one.
    /// </summary>
    public static Chord SlotChordAnywhere(string slot)
    {
        var live = SlotChord(slot);
        if (live.Valid) return live;
        if (AnyState.TryGetValue(slot, out var c)) return c;
        try
        {
            foreach (var asset in InputAssets())
            {
                if (asset == null) continue;
                var action = asset.FindAction($"{UnitCommandMap}/{slot}", false);
                if (action == null) continue;
                var chords = ReadChords(action);
                if (chords.Count > 0) { c = chords[0]; break; }
            }
        }
        catch (Exception e) { Plugin.Dbg($"Slot key {slot}: {e.Message}"); }
        AnyState[slot] = c;
        return c;
    }

    /// <summary>The first action of the unit command map whose name contains one of the keywords (case-insensitive),
    /// as ("InGameCommands/Name", its key); (null, default) when the game has none.</summary>
    public static (string path, Chord key) CommandAnywhere(params string[] keywords)
    {
        var cacheKey = "?" + string.Join("|", keywords);
        try
        {
            foreach (var asset in InputAssets())
            {
                if (asset == null) continue;
                var map = asset.FindActionMap(UnitCommandMap, false);
                if (map == null) continue;
                var actions = map.actions.ToArray();
                foreach (var kw in keywords)
                    foreach (var a in actions)
                        if (a != null && a.name.Contains(kw, StringComparison.OrdinalIgnoreCase))
                        {
                            var path = $"{UnitCommandMap}/{a.name}";
                            if (!AnyState.TryGetValue(path, out var c)) { var ch = ReadChords(a); AnyState[path] = c = ch.Count > 0 ? ch[0] : default; }
                            return (path, c);
                        }
            }
        }
        catch (Exception e) { Plugin.Dbg($"Command {cacheKey}: {e.Message}"); }
        return (null, default);
    }

    internal static List<Chord> ReadChords(InputAction action, bool includeMultiPart = false)
    {
        var result = new List<Chord>();
        var bindings = action.bindings.ToArray();
        for (var i = 0; i < bindings.Length; i++)
        {
            var b = bindings[i];
            if (b.isPartOfComposite) continue;
            if (!b.isComposite)
            {
                var k = Chord.KeyFromPath(b.effectivePath);
                if (k.Valid && !k.IsModifier) result.Add(new Chord(k));
                continue;
            }
            // Composite: either a modifier chord ("OneModifier"/"TwoModifiers": modifier part(s) + binding/button)
            // or a multi-part composite ("2DVector"/"1DAxis", e.g. Camera WASD).
            bool ctrl = false, shift = false, alt = false, other = false;
            var parts = new List<(string name, InputKey key)>();
            for (var j = i + 1; j < bindings.Length && bindings[j].isPartOfComposite; j++)
            {
                var part = bindings[j];
                var k = Chord.KeyFromPath(part.effectivePath);
                if (!k.Valid) continue;
                var name = (part.name ?? "").ToLowerInvariant();
                if (name.StartsWith("modifier") || k.IsModifier)
                {
                    if (k.IsMouse) { other = true; continue; }
                    var kbk = k.KeyboardKey;
                    if (kbk is Key.LeftCtrl or Key.RightCtrl) ctrl = true;
                    else if (kbk is Key.LeftShift or Key.RightShift) shift = true;
                    else if (kbk is Key.LeftAlt or Key.RightAlt) alt = true;
                    else other = true;
                }
                else parts.Add((name, k));
            }
            if (!other && parts.Count == 1 && (parts[0].name == "binding" || parts[0].name == "button" || ctrl || shift || alt))
                result.Add(new Chord(parts[0].key, ctrl, shift, alt));
            else if (!other && includeMultiPart)
                foreach (var (_, k) in parts) result.Add(new Chord(k));
        }
        return result;
    }
}
