// Quick-cast: a targeted ability pressed from its hotkey is confirmed at the cursor at once.
//
// How: the game's button handler puts the game in a targeting input mode (AbilityTargetInputMode,
// AbilityTargetPositionInputMode, AidAbilityTargetInputMode...). When that happens right after a quick-cast
// hotkey, the mod lets the mode run for a couple of frames (it computes the position and target under the
// cursor itself) and then calls the mode's own left-click handler, press then release: the same path, with the
// same data, as the player's confirm click. Nothing else is sent.
using System;
using System.Linq;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using KingArt.Input.InputModes;
using UnityEngine;

namespace BetterHotkeys;

public static class QuickCast
{
    private const float ArmWindow = 0.5f;
    private const int MinFrames = 2, MaxWaitFrames = 8;

    private static string _armedFor;
    private static float _armedAt = -10f;
    private static float _lastTargeting = -10f;

    private class Pending
    {
        public Il2CppObjectBase Mode;
        public string Kind, What;
        public Func<bool> Active;
        public Func<bool> Busy;          // still waiting for an async query (line of sight...)
        public Func<bool, bool> Confirm; // the mode's own click handler (value = pressed)
        public Func<string> Describe;    // what the mode thinks is under the cursor (for the log)
        public int Frames, After, ActivatedFrame;
        public bool Pressed, Released;
        public string SelectionAtArm;
    }

    private static string _selectionAtArm;

    internal static void ResetBattle()
    {
        _pending = null;
        _armedFor = null;
        _armedAt = -10f;
        _lastTargeting = -10f;
        _selectionAtArm = null;
        Patch_DeployReserveActivate.Instance = null;
    }

    /// <summary>The local selection, for the log: "#12,#40 (main #12)".</summary>
    private static string Selection()
    {
        try
        {
            var sel = MultiCast.Selected();
            return sel.Count == 0 ? "nothing" : $"{string.Join(",", sel.Select(e => "#" + e))} (main #{GameState.Selection?.MainSelection})";
        }
        catch (Exception e) { return $"? ({e.Message})"; }
    }

    private static void LogSelection(Pending p, string when)
    {
        if (!Plugin.DebugLog.Value) return;
        var now = Selection();
        Plugin.Dbg(now == p.SelectionAtArm
            ? $"Quick-cast: {when}; selection unchanged ({now})."
            : $"Quick-cast: {when}; SELECTION CHANGED from {p.SelectionAtArm} to {now}.");
    }

    private static Pending _pending;

    /// <summary>The next targeting mode opened within half a second is confirmed at the cursor.</summary>
    public static void Arm(string what, string unit)
    {
        _armedFor = what;
        _armedAt = Time.unscaledTime;
        _selectionAtArm = Plugin.DebugLog.Value ? Selection() : null;
        if (Plugin.DebugLog.Value) Plugin.Dbg($"Quick-cast armed for {what} ({unit}), selection {_selectionAtArm}.");
    }

    public static void Disarm() => _armedFor = null;

    /// <summary>Did a targeting mode open since this time (whatever opened it)?</summary>
    public static bool TargetingSince(float t) => _lastTargeting >= t;

    internal static void OnActivated(Il2CppObjectBase mode, string kind, Func<bool> active, Func<bool> busy, Func<bool, bool> confirm,
        Func<string> describe = null)
    {
        _lastTargeting = Time.unscaledTime;
        if (_pending != null && !_pending.Released && _pending.ActivatedFrame == Time.frameCount &&
            !_pending.Mode.WasCollected && _pending.Mode.Pointer == mode.Pointer) return; // base + derived Activate
        if (_armedFor == null || Time.unscaledTime - _armedAt > ArmWindow) return;
        Plugin.Dbg($"Quick-cast: {kind} opened for {_armedFor} {Time.unscaledTime - _armedAt:0.00} s after the key, confirming at the cursor.");
        _pending = new Pending
        {
            Mode = mode, Kind = kind, What = _armedFor, Active = active, Busy = busy, Confirm = confirm, Describe = describe,
            SelectionAtArm = _selectionAtArm, ActivatedFrame = Time.frameCount,
        };
        _armedFor = null;
    }

    /// <summary>Called every frame by the runner.</summary>
    public static void Update()
    {
        if (KingArt.BattleLib.Battle.Instance == null || Editor.Visible)
        {
            _pending = null;
            _armedFor = null;
            return;
        }
        var p = _pending;
        if (p == null) return;
        try
        {
            if (!SafeActive(p))
            {
                LogSelection(p, p.Released ? $"{p.Kind} closed {p.After} frame(s) after the release"
                              : p.Pressed ? $"{p.What} done ({p.Kind} closed after the press)"
                              : $"{p.Kind} closed before the confirm (cancelled?)");
                _pending = null;
                return;
            }
            if (p.Released)
            {
                // Watch the mode a little longer: when it stays open, the player's next click goes to it.
                if (++p.After < 60) return;
                LogSelection(p, $"{p.Kind} still open 60 frames after the click");
                _pending = null;
                return;
            }
            p.Frames++;
            if (!p.Pressed)
            {
                if (p.Frames < MinFrames) return;
                if (p.Frames < MaxWaitFrames && p.Busy != null && p.Busy()) return;
                p.Pressed = true;
                var under = Plugin.DebugLog.Value ? Safe(p.Describe) : null;
                var r = p.Confirm(true);
                if (Plugin.DebugLog.Value)
                    Plugin.Dbg($"Quick-cast: click (press) sent to {p.Kind} for {p.What} after {p.Frames} frames (handled={r}); before it: {under}.");
                LogSelection(p, "after the press");
                return;
            }
            // Still open one frame after the press: send the release, as the mouse would.
            var r2 = p.Confirm(false);
            if (Plugin.DebugLog.Value)
                Plugin.Dbg($"Quick-cast: click (release) sent to {p.Kind} (handled={r2}); mode still open: {SafeActive(p)}.");
            LogSelection(p, "after the release");
            p.Released = true;
        }
        catch (Exception e)
        {
            _pending = null;
            Plugin.L.LogError($"Quick-cast failed: {e}");
        }
    }

    private static string Safe(Func<string> f)
    {
        if (f == null) return "-";
        try { return f(); } catch (Exception e) { return $"? ({e.Message})"; }
    }

    private static bool SafeActive(Pending p)
    {
        try { return !p.Mode.WasCollected && p.Active(); } catch { return false; }
    }
}

[HarmonyPatch(typeof(AbilityTargetInputMode), nameof(AbilityTargetInputMode.Activate))]
internal static class Patch_AbilityTargetActivate
{
    static void Postfix(AbilityTargetInputMode __instance)
    {
        try
        {
            var m = __instance;
            QuickCast.OnActivated(m, "AbilityTargetInputMode", () => m.Active,
                () => m._awaitingLineOfSightQuery || m._awaitingRayCastQuery,
                v => m.LeftMouseButton(v, false),
                () => $"position {m._position} legal {m._isPositionLegal}, over a unit {m._hoverOverUnit}, " +
                      $"special invalid {m._specialInvalidTarget}, selection enabled {m.SelectionEnabled}, executing {m._executingAbility}");
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(AbilityTargetPositionInputMode), nameof(AbilityTargetPositionInputMode.Activate))]
internal static class Patch_AbilityTargetPositionActivate
{
    static void Postfix(AbilityTargetPositionInputMode __instance)
    {
        try
        {
            var m = __instance;
            QuickCast.OnActivated(m, m.GetIl2CppType().Name, () => m.Active, null, v => m.Execute(v, false));
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(Assets.Code.Input.InputModes.RocketJumpAbilityInputMode), nameof(Assets.Code.Input.InputModes.RocketJumpAbilityInputMode.Activate))]
internal static class Patch_RocketJumpActivate
{
    static void Postfix(Assets.Code.Input.InputModes.RocketJumpAbilityInputMode __instance)
    {
        try
        {
            var m = __instance;
            QuickCast.OnActivated(m, "RocketJumpAbilityInputMode", () => m.Active, null, v => m.Execute(v, false));
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(AidAbilityTargetInputMode), nameof(AidAbilityTargetInputMode.Activate))]
internal static class Patch_AidAbilityTargetActivate
{
    static void Postfix(AidAbilityTargetInputMode __instance)
    {
        try
        {
            var m = __instance;
            QuickCast.OnActivated(m, "AidAbilityTargetInputMode", () => m.Active, null, v => m.LeftMouseButton(v, false));
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

[HarmonyPatch(typeof(UnitAttackMoveInputMode), nameof(UnitAttackMoveInputMode.Activate))]
internal static class Patch_AttackMoveActivate
{
    static void Postfix(UnitAttackMoveInputMode __instance)
    {
        try
        {
            var m = __instance;
            QuickCast.OnActivated(m, "UnitAttackMoveInputMode", () => m.Active && UnitAttackMoveInputMode.AttackMoveActive,
                null, v => m.LeftMouseButton(v, false));
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>Deploy-reserve placement: same mechanism, used by DeployFirstReserve + DeployReserveAtCursor.
/// The mode may stay active all battle and switch deployment on with the static ActivateDeployment, so both
/// are watched.</summary>
[HarmonyPatch(typeof(DeployReserveInputMode), nameof(DeployReserveInputMode.Activate))]
internal static class Patch_DeployReserveActivate
{
    internal static DeployReserveInputMode Instance;

    static void Postfix(DeployReserveInputMode __instance)
    {
        Instance = __instance;
        Patch_DeployReserveActivateDeployment.Offer("DeployReserveInputMode.Activate");
    }
}

[HarmonyPatch(typeof(DeployReserveInputMode), nameof(DeployReserveInputMode.ActivateDeployment))]
internal static class Patch_DeployReserveActivateDeployment
{
    static void Postfix() => Offer("DeployReserveInputMode.ActivateDeployment");

    internal static void Offer(string kind)
    {
        try
        {
            var m = Patch_DeployReserveActivate.Instance;
            if (m == null || m.WasCollected) return;
            if (!DeployReserveInputMode.DeploymentActive) return;
            QuickCast.OnActivated(m, kind, () => m.Active && DeployReserveInputMode.DeploymentActive,
                () => m._awaitingPointColliderQuery, v => m.DeployEntity(v, false));
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
