// The game's keys ignore modifiers: a game action on F3 also fires on Ctrl+F3. When the mod has a chord with
// modifiers on a key (Ctrl+F3 for a building, Ctrl+F6 for a production, Shift+Q for an ability...), the game's
// actions bound to that key alone are switched off while exactly those modifiers are held, and back on when they
// are released. The modifiers go down before the key, so the game never sees the key press.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class ModifierGuard
{
    private static readonly Dictionary<IntPtr, InputAction> Off = new();
    private static (bool ctrl, bool shift, bool alt) _held;
    private static float _nextScan;

    /// <summary>The game actions switched off now ("Map/Action"), for tests and the log.</summary>
    public static IEnumerable<string> OffNow => Off.Values.Select(a => $"{a.actionMap?.name}/{a.name}");

    /// <summary>Every frame in battle (editor closed).</summary>
    public static void Update(Keyboard kb)
    {
        var held = (kb.ctrlKey.isPressed, kb.shiftKey.isPressed, kb.altKey.isPressed);
        if (!held.Item1 && !held.Item2 && !held.Item3) { Release(); _held = held; return; }
        if (held == _held && Time.unscaledTime < _nextScan)
        {
            // Something (a rebind, the game) may have switched one back on.
            Reapply();
            return;
        }
        _held = held;
        _nextScan = Time.unscaledTime + 0.25f;
        Scan(held.Item1, held.Item2, held.Item3);
    }

    /// <summary>Keep currently guarded actions disabled after an action map is re-enabled.</summary>
    internal static void Reapply()
    {
        foreach (var a in Off.Values)
            if (a != null && !a.WasCollected) try { if (a.enabled) a.Disable(); } catch { /* gone */ }
    }

    /// <summary>The keys whose plain-key actions are switched off now (mod chords, chorded game actions, and the
    /// game's own keys the mod rebound to a chord).</summary>
    internal static HashSet<InputKey> GuardedKeys(bool ctrl, bool shift, bool alt)
    {
        var keys = new HashSet<InputKey>();
        if (!(ctrl || shift || alt)) return keys;
        foreach (var c in ModChords())
            if (c.Valid && c.Ctrl == ctrl && c.Shift == shift && c.Alt == alt) keys.Add(c.Key);
        // The game's own chorded actions (its Controls menu, and GameActionKeys): the game ignores modifiers on
        // its plain-key actions, so those must not also fire while the chord's modifiers are held.
        var enabled = InputSystem.ListEnabledActions();
        for (var i = 0; i < enabled.Count; i++)
        {
            var a = enabled[i];
            if (a == null || a.WasCollected || string.IsNullOrEmpty(a.name)) continue;
            var map = a.actionMap?.name ?? "";
            // Debug/editor and menu chords must not switch off gameplay keys: the debug editor has Ctrl+Y and
            // Ctrl+Z, which would block adding to a control group or undoing with Ctrl held.
            if (map.StartsWith("Debug", StringComparison.OrdinalIgnoreCase) || map == "UI" || map == "General") continue;
            try
            {
                foreach (var c in Bindings.ReadChords(a, includeMultiPart: false))
                    if (c.Valid && c.Ctrl == ctrl && c.Shift == shift && c.Alt == alt) keys.Add(c.Key);
            }
            catch { /* action collected */ }
        }
        if (Engine.Profile?.GameActionKeys != null)
            foreach (var (_, text) in Engine.Profile.GameActionKeys)
            {
                var c = Chord.Parse(text);
                if (c.Valid && c.Ctrl == ctrl && c.Shift == shift && c.Alt == alt) keys.Add(c.Key);
            }
        return keys;
    }

    /// <summary>True when this plain key is another chord's key with these modifiers held: the game's handler of
    /// the plain action must be suppressed so the chord doesn't also fire the base key.</summary>
    internal static bool Guards(Chord own, Keyboard kb)
    {
        if (kb == null) return false;
        var ctrl = kb.ctrlKey.isPressed; var shift = kb.shiftKey.isPressed; var alt = kb.altKey.isPressed;
        if (!(ctrl || shift || alt)) return false;
        if (own.Ctrl == ctrl && own.Shift == shift && own.Alt == alt) return false; // the chord itself
        return GuardedKeys(ctrl, shift, alt).Contains(own.Key);
    }

    private static void Scan(bool ctrl, bool shift, bool alt)
    {
        var keys = GuardedKeys(ctrl, shift, alt);
        var want = new Dictionary<IntPtr, InputAction>();
        if (keys.Count > 0)
        {
            var enabled = InputSystem.ListEnabledActions();
            for (var i = 0; i < enabled.Count; i++)
            {
                var a = enabled[i];
                if (a == null || a.WasCollected || string.IsNullOrEmpty(a.name)) continue;
                try
                {
                    if (Bindings.ReadChords(a, includeMultiPart: true).Any(c => !c.Ctrl && !c.Shift && !c.Alt && keys.Contains(c.Key))) want[a.Pointer] = a;
                }
                catch { /* action collected */ }
            }
            foreach (var (ptr, a) in Off.ToList())
            {
                if (a == null || a.WasCollected) { Off.Remove(ptr); continue; }
                try
                {
                    if (Bindings.ReadChords(a, includeMultiPart: true).Any(c => !c.Ctrl && !c.Shift && !c.Alt && keys.Contains(c.Key)))
                        want[ptr] = a;
                }
                catch { Off.Remove(ptr); }
            }
        }
        foreach (var (ptr, a) in Off.ToList())
            if (!want.ContainsKey(ptr)) { Enable(a); Off.Remove(ptr); }
        foreach (var (ptr, a) in want)
            if (!Off.ContainsKey(ptr))
            {
                try { a.Disable(); } catch { continue; }
                Off[ptr] = a;
                Plugin.Dbg($"Modifier guard: the game's {a.actionMap?.name}/{a.name} off while " +
                           $"{string.Join("+", new[] { ctrl ? "Ctrl" : null, shift ? "Shift" : null, alt ? "Alt" : null }.Where(x => x != null))} is held.");
            }
    }

    /// <summary>The mod's chords in play now: its global keys, shown card's mod keys, and live build-menu mod keys.</summary>
    private static IEnumerable<Chord> ModChords()
    {
        foreach (var (_, c) in GlobalHotkeys.All()) yield return c;
        foreach (var e in Engine.Card)
            if (!e.GameOwned && !e.Blocked) yield return e.Chord;
        foreach (var c in BuildMenuKeys.ActiveChords()) yield return c;
    }

    /// <summary>Everything back on (modifiers released, editor opened, battle over, unload).</summary>
    public static void Release()
    {
        foreach (var a in Off.Values) Enable(a);
        Off.Clear();
        _held = default;
    }

    private static void Enable(InputAction a)
    {
        if (a == null || a.WasCollected) return;
        try
        {
            // A global the card shadows stays off (Engine.ApplyShadowing owns it).
            if (Engine.IsShadowed(a.name) || Engine.IsShadowed($"{a.actionMap?.name}/{a.name}")) return;
            // The game switched the whole map off meanwhile (a menu closed): leave it off.
            if (a.actionMap != null && !a.actionMap.enabled) return;
            a.Enable();
        }
        catch { /* gone */ }
    }
}
