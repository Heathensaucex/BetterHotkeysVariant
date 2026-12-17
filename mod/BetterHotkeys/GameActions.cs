// Rebinding the game's own input actions (local input settings only, nothing is sent to other players):
//   GameActionKeys { "Map/Action" or "Action": "Ctrl+H" }, QueueModifier (action "QueueOrder"),
//   AddToSelectionModifier (action "Control").
// A plain key is a binding override of the action's keyboard binding(s). A chord disables the keyboard bindings
// (override path "") and adds a "OneModifier"/"TwoModifiers" composite named "BetterHotkeys". Everything the
// mod changed is undone before re-applying (profile reload), and the player's own Controls-menu overrides are
// restored exactly.
// The game saves its Controls-menu keys with Unity's SaveBindingOverridesAsJson (HotkeyPreset_Custom.json). The
// mod's rebinds are taken out around every such save and put back after it, so they live only in profile.json.
// A key the player changes in the Controls menu while a mod rebind is active is kept as the player's.
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

public static class GameActions
{
    private const string Marker = "BetterHotkeys";
    private static Profile _appliedFor;
    private static readonly HashSet<IntPtr> AppliedAssets = new();
    private static float _nextAssetCheck;
    private static bool _dumped;
    /// <summary>(action, binding index, override path before the mod touched it, override path the mod set).</summary>
    private static readonly List<(InputAction action, int index, string previous, string mine)> Undo = new();
    private static int _suspendDepth;
    private static readonly List<InputAction> Added = new();

    public static void ResetBattle() { _dumped = false; _appliedFor = null; AppliedAssets.Clear(); _nextAssetCheck = 0f; }

    /// <summary>Called every frame; applies once per profile and whenever a new InputActionAsset appears.</summary>
    public static void EnsureApplied()
    {
        var sameProfile = ReferenceEquals(_appliedFor, Engine.Profile);
        if (sameProfile && UnityEngine.Time.unscaledTime < _nextAssetCheck) return;
        _nextAssetCheck = UnityEngine.Time.unscaledTime + 0.5f;
        var actions = InputSystem.ListEnabledActions();
        if (actions.Count == 0) return;
        if (sameProfile)
        {
            var hasNew = false;
            for (var i = 0; i < actions.Count; i++)
            {
                var asset = actions[i]?.actionMap?.asset;
                if (asset != null && !AppliedAssets.Contains(asset.Pointer)) { hasNew = true; break; }
            }
            if (!hasNew) return;
        }
        _appliedFor = Engine.Profile;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // Binding changes on an enabled map re-resolve its bindings each time: switch the maps off for the batch
        // so they resolve once when switched back on.
        var paused = new List<InputActionMap>();
        try
        {
            if (!_dumped && Plugin.DebugLog.Value) { Dump(actions); _dumped = true; }
            AppliedAssets.Clear();
            for (var i = 0; i < actions.Count; i++)
            {
                var asset = actions[i]?.actionMap?.asset;
                if (asset == null || !AppliedAssets.Add(asset.Pointer)) continue;
                foreach (var m in asset.actionMaps.ToArray())
                    if (m != null && m.enabled) { m.Disable(); paused.Add(m); }
            }
            Revert();
            Apply(actions);
        }
        catch (Exception e) { Plugin.L.LogError($"Game action rebinding failed: {e}"); }
        finally
        {
            foreach (var m in paused) try { m.Enable(); } catch { /* best-effort */ }
            Engine.ReapplyShadowing();
            ModifierGuard.Reapply();
        }
        Plugin.Dbg($"Game keys applied in {sw.ElapsedMilliseconds} ms ({paused.Count} input maps paused).");
    }

    private static void Dump(Il2CppSystem.Collections.Generic.List<InputAction> actions)
    {
        var lines = new List<string>();
        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            var keys = new List<string>();
            var b = a.bindings.ToArray();
            for (var j = 0; j < b.Length; j++)
            {
                var path = b[j].effectivePath ?? "";
                if (b[j].isComposite || !(path.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase) || path.StartsWith("<Mouse>", StringComparison.OrdinalIgnoreCase))) continue;
                var shown = path.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase)
                    ? path.Substring(11)
                    : "mouse:" + path.Substring(8);
                keys.Add((b[j].isPartOfComposite ? "+" : "") + shown);
            }
            lines.Add($"{a.actionMap?.name}/{a.name}=[{string.Join(" ", keys)}]");
        }
        Plugin.Dbg($"Game input actions ({actions.Count}): " + string.Join(", ", lines));
    }

    private static Dictionary<string, string> Wanted()
    {
        var p = Engine.Profile;
        var want = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(p.QueueModifier)) want["QueueOrder"] = p.QueueModifier;
        if (!string.IsNullOrWhiteSpace(p.AddToSelectionModifier)) want["Control"] = p.AddToSelectionModifier;
        foreach (var (k, v) in p.GameActionKeys)
            if (!string.IsNullOrWhiteSpace(k) && !string.IsNullOrWhiteSpace(v)) want[k.Trim()] = v.Trim();
        return want;
    }

    /// <summary>Every action of the input assets that have an enabled action, disabled maps included (the build
    /// menu's keys are only enabled while it is open, but they must be rebound before it opens).</summary>
    private static List<InputAction> AllActions(Il2CppSystem.Collections.Generic.List<InputAction> enabled)
    {
        var result = new List<InputAction>();
        var assets = new HashSet<IntPtr>();
        var seen = new HashSet<IntPtr>();
        for (var i = 0; i < enabled.Count; i++)
        {
            var asset = enabled[i]?.actionMap?.asset;
            if (asset == null || !assets.Add(asset.Pointer)) continue;
            var maps = asset.actionMaps.ToArray();
            foreach (var m in maps)
            {
                var acts = m.actions.ToArray();
                foreach (var a in acts) if (a != null && seen.Add(a.Pointer)) result.Add(a);
            }
        }
        for (var i = 0; i < enabled.Count; i++) // actions without an asset
            if (enabled[i] != null && seen.Add(enabled[i].Pointer)) result.Add(enabled[i]);
        return result;
    }

    /// <summary>Card-slot actions: the engine handles their keys per card (see Engine.CheckConflicts).</summary>
    private static bool IsCardSlot(string map, string name) => KeyConflicts.IsCardSlot(map, name);

    /// <summary>
    /// A mod hotkey wins over a game action on the same key (the game action is unbound while the mod key is set,
    /// e.g. the plan key on U takes U from the wargear menu). Card slots are left to the engine. A game key with
    /// no modifier would also fire on the mod key with modifiers: ModifierGuard switches it off while they are held.
    /// </summary>
    private static void TakeOverForModKeys(List<InputAction> actions, Dictionary<string, string> want)
    {
        var mods = GlobalHotkeys.All().Where(m => m.chord.Valid).ToList();
        if (mods.Count == 0) return;
        foreach (var a in actions)
        {
            if (a == null || string.IsNullOrEmpty(a.name)) continue;
            var map = a.actionMap?.name ?? "";
            if (KeyConflicts.Inactive(map)) continue; // never on during gameplay: no clash
            var full = $"{map}/{a.name}";
            if (want.ContainsKey(full) || want.ContainsKey(a.name)) continue; // the player chose its key
            var chords = Bindings.ReadChords(a, includeMultiPart: false);
            foreach (var (name, chord) in mods)
            {
                var label = GlobalHotkeys.Label(name);
                if (chords.Contains(chord))
                {
                    if (IsCardSlot(map, a.name)) continue;
                    want[full] = None;
                    Engine.Report($"[global] {chord.ToLabel()}: {label} takes it from the game's {full} (off while set).");
                    break;
                }
            }
        }
    }

    internal const string None = "None";

    private static void Apply(Il2CppSystem.Collections.Generic.List<InputAction> enabled)
    {
        var want = Wanted();
        var actions = AllActions(enabled);
        TakeOverForModKeys(actions, want);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < actions.Count; i++)
        {
            var a = actions[i];
            if (a == null || string.IsNullOrEmpty(a.name)) continue; // the game has a nameless action ("/")
            var full = $"{a.actionMap?.name}/{a.name}";
            string text = null;
            if (want.TryGetValue(full, out var t1)) { text = t1; found.Add(full); }
            else if (want.TryGetValue(a.name, out var t2)) { text = t2; found.Add(a.name); }
            if (text == null) continue;
            Rebind(a, full, text);
        }
        foreach (var k in want.Keys.Where(k => !found.Contains(k)))
            Plugin.L.LogWarning($"GameActionKeys: no game action named '{k}' (see the 'Game input actions' log line).");
    }

    private static void Rebind(InputAction a, string full, string text)
    {
        if (text == None)
        {
            var wasOn = a.actionMap != null && a.actionMap.enabled;
            if (wasOn) a.actionMap.Disable();
            try
            {
                var bs = a.bindings.ToArray();
                for (var j = 0; j < bs.Length; j++)
                {
                    var path = bs[j].effectivePath ?? "";
                    if (bs[j].isComposite || !(path.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase) || path.StartsWith("<Mouse>", StringComparison.OrdinalIgnoreCase))) continue;
                    Undo.Add((a, j, bs[j].overridePath, ""));
                    a.ApplyBindingOverride(j, "");
                }
                Plugin.L.LogInfo($"Game action {full}: no key (a mod hotkey uses it).");
            }
            finally { if (wasOn) a.actionMap.Enable(); }
            return;
        }
        // A lone modifier ("Ctrl") or a single key: override the keyboard and mouse bindings' path.
        var mod = Modifier.Parse(text);
        var chord = Chord.Parse(text);
        var plainPath = !text.Contains('+') ? mod.Path : (chord.Valid && !chord.Ctrl && !chord.Shift && !chord.Alt ? Chord.PathOf(chord.Key) : null);
        List<string> mods = null;
        if (plainPath == null)
        {
            if (!chord.Valid) { Plugin.L.LogWarning($"GameActionKeys: can't parse '{text}' for {full}."); return; }
            mods = new List<string>();
            if (chord.Ctrl) mods.Add("<Keyboard>/ctrl");
            if (chord.Shift) mods.Add("<Keyboard>/shift");
            if (chord.Alt) mods.Add("<Keyboard>/alt");
            if (mods.Count > 2) { Plugin.L.LogWarning($"GameActionKeys: {full}: at most two modifiers ({text})."); return; }
        }
        var b = a.bindings.ToArray();
        var hasPlain = b.Any(bj =>
        {
            var p = bj.effectivePath ?? "";
            return !bj.isComposite && !bj.isPartOfComposite &&
                   (p.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase) || p.StartsWith("<Mouse>", StringComparison.OrdinalIgnoreCase));
        });
        var map = a.actionMap;
        var wasEnabled = map != null && map.enabled;
        if (wasEnabled) map.Disable();
        try
        {
            var first = true;
            string groups = null;
            for (var j = 0; j < b.Length; j++)
            {
                var bj = b[j];
                if (bj.isComposite) continue;
                var path = bj.effectivePath ?? "";
                if (!(path.StartsWith("<Keyboard>", StringComparison.OrdinalIgnoreCase) || path.StartsWith("<Mouse>", StringComparison.OrdinalIgnoreCase))) continue;
                groups ??= bj.groups;
                var newPath = plainPath != null && hasPlain && first && !bj.isPartOfComposite ? plainPath : "";
                if (newPath != "") first = false;
                Undo.Add((a, j, bj.overridePath, newPath));
                a.ApplyBindingOverride(j, newPath);
            }
            if (plainPath != null)
            {
                if (!hasPlain)
                {
                    var added = a.AddBinding(plainPath, null, null, groups);
                    a.ChangeBinding(added.bindingIndex).WithName(Marker);
                    if (!Added.Contains(a)) Added.Add(a);
                }
                Plugin.L.LogInfo($"Game action {full} -> {text}{(hasPlain ? "" : " (binding added)")}.");
                return;
            }
            var cs = mods.Count == 1
                ? a.AddCompositeBinding("OneModifier", null, null).With("Modifier", mods[0], groups, null).With("Binding", Chord.PathOf(chord.Key), groups, null)
                : a.AddCompositeBinding("TwoModifiers", null, null).With("Modifier1", mods[0], groups, null).With("Modifier2", mods[1], groups, null).With("Binding", Chord.PathOf(chord.Key), groups, null);
            a.ChangeBinding(cs.bindingIndex).WithName(Marker);
            if (!Added.Contains(a)) Added.Add(a);
            Plugin.L.LogInfo($"Game action {full} -> {chord} (composite added, old keyboard/mouse keys off).");
        }
        finally { if (wasEnabled) map.Enable(); }
    }

    /// <summary>Takes the mod's rebinds out (before the game saves its own keys). Nested calls are counted.</summary>
    internal static bool Suspend()
    {
        if (_suspendDepth++ > 0 || (Undo.Count == 0 && Added.Count == 0)) return false;
        try { Revert(); Plugin.Dbg("Game key save: mod rebinds taken out."); }
        catch (Exception e) { Plugin.L.LogError($"Taking the mod's rebinds out before a key save failed: {e}"); }
        return true;
    }

    /// <summary>Puts the mod's rebinds back after the save.</summary>
    internal static void Resume(bool suspended)
    {
        _suspendDepth = Math.Max(0, _suspendDepth - 1);
        if (!suspended) return;
        try
        {
            Apply(InputSystem.ListEnabledActions());
            Engine.ReapplyShadowing();
            ModifierGuard.Reapply();
            Plugin.Dbg("Game key save: mod rebinds put back.");
        }
        catch (Exception e) { Plugin.L.LogError($"Putting the mod's rebinds back after a key save failed: {e}"); }
    }

    /// <summary>After the game loads its keys (preset change, Controls menu revert): re-apply on the next frame.</summary>
    internal static void Invalidate() { _appliedFor = null; AppliedAssets.Clear(); _nextAssetCheck = 0f; }

    /// <summary>Test host: give the game back its own bindings before this copy of the mod goes.</summary>
    internal static void Unload()
    {
        Revert();
        _appliedFor = null;
        AppliedAssets.Clear();
        _nextAssetCheck = 0f;
    }

    private static void Revert()
    {
        foreach (var (a, index, previous, mine) in Enumerable.Reverse(Undo))
        {
            if (a == null || a.WasCollected) continue;
            try
            {
                // Changed since by the player (Controls menu) or by a preset load: theirs now, leave it.
                if (a.bindings[index].overridePath != mine) continue;
                if (previous == null) a.RemoveBindingOverride(index);
                else a.ApplyBindingOverride(index, previous);
            }
            catch { /* action gone with its asset */ }
        }
        Undo.Clear();
        foreach (var a in Added)
        {
            if (a == null || a.WasCollected) continue;
            InputActionMap map = null;
            var wasEnabled = false;
            try
            {
                map = a.actionMap;
                wasEnabled = map != null && map.enabled;
                if (wasEnabled) map.Disable();
                var b = a.bindings.ToArray();
                for (var j = b.Length - 1; j >= 0; j--)
                    if (b[j].name == Marker) a.ChangeBinding(j).Erase();
            }
            catch { /* gone */ }
            finally { if (wasEnabled && map != null && !map.WasCollected) try { map.Enable(); } catch { } }
        }
        Added.Clear();
    }
}

/// <summary>Keeps the mod's rebinds out of the game's saved keys (HotkeyPreset_*.json).</summary>
[HarmonyPatch]
internal static class Patch_SaveBindingOverrides
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(InputActionRebindingExtensions))
            .Where(m => m.Name == nameof(InputActionRebindingExtensions.SaveBindingOverridesAsJson));

    static void Prefix(out bool __state) => __state = GameActions.Suspend();
    static Exception Finalizer(bool __state, Exception __exception)
    {
        GameActions.Resume(__state);
        Bindings.ForgetAnywhere();
        GameKeys.Forget();
        Engine.ForceRebuild();
        return __exception;
    }
}

/// <summary>The game loaded keys over ours: re-apply the mod's rebinds on top.</summary>
[HarmonyPatch]
internal static class Patch_LoadBindingOverrides
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(InputActionRebindingExtensions))
            .Where(m => m.Name == nameof(InputActionRebindingExtensions.LoadBindingOverridesFromJson));

    static void Postfix()
    {
        GameActions.Invalidate();
        Bindings.ForgetAnywhere();
        GameKeys.Forget();
        Engine.ForceRebuild();
    }
}
