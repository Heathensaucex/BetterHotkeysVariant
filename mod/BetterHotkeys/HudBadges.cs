// The HUD's key badges (each button's ControlsInfo) show the game's key for the button's slot. Where the mod gives a
// button another key (a key per unit, per building, per build menu item, the default card), the badge would lie:
// it is rewritten to the mod's key, and given back to the game's text when the button's key is the game's again.
// The game fills a badge in ControlsInfoViewModel.SetInputAction; a badge the mod wrote is written again after it.
using System;
using System.Collections.Generic;
using KingArt.UI.DataBindingItems.InGameHud;
using KingArt.UI.ViewModels;

namespace BetterHotkeys;

public static class HudBadges
{
    /// <summary>Badges the mod wrote: ControlsInfo pointer → (chord shown, input action it was set for).</summary>
    private static readonly Dictionary<IntPtr, (Chord chord, string action)> Written = new();
    private static bool _restoring;

    /// <summary>Show this chord on the button's badge (default: no key, the badge hidden).</summary>
    public static void Set(BaseInteractableViewModel vm, Chord chord)
    {
        var ci = Info(vm);
        if (ci == null) return;
        var action = Action(ci);
        if (!Written.TryGetValue(ci.Pointer, out var was) || !was.chord.Equals(chord) || was.action != action)
            Plugin.Dbg($"HUD badge {action}: {(chord.Valid ? chord.ToLabel() : "no key")}.");
        Written[ci.Pointer] = (chord, action);
        Write(ci, chord);
    }

    /// <summary>True when the game is currently showing the badge at all.</summary>
    internal static bool Visible(BaseInteractableViewModel vm)
    {
        try { return Info(vm)?.IsVisible ?? false; }
        catch { return false; }
    }

    /// <summary>True when the badge already shows this chord (or is hidden for no chord), so no write is needed.
    /// The game's badge may show a different key than the slot action (a wargear ability's own key); the caller
    /// compares the badge itself before deciding the game's key is right.</summary>
    internal static bool Shows(BaseInteractableViewModel vm, Chord chord)
    {
        var ci = Info(vm);
        if (ci == null) return true;
        try
        {
            if (!chord.Valid) return !ci.IsVisible;
            return ci.IsVisible &&
                   string.Equals(ci.PrimaryKey ?? "", PrimaryText(chord), StringComparison.OrdinalIgnoreCase) &&
                   string.IsNullOrEmpty(ci.PlusKey) && string.IsNullOrEmpty(ci.SecondaryKey);
        }
        catch { return false; }
    }

    /// <summary>The button's key is the game's: give the badge back to the game if the mod wrote it.</summary>
    public static void Restore(BaseInteractableViewModel vm)
    {
        var ci = Info(vm);
        if (ci == null || !Written.Remove(ci.Pointer)) return;
        Plugin.Dbg($"HUD badge {Action(ci)}: the game's key again.");
        try
        {
            _restoring = true;
            var action = ci._setInputAction;
            if (!string.IsNullOrEmpty(action)) ci.SetInputAction(action);
        }
        catch (Exception ex) { Plugin.Dbg($"Badge restore: {ex.Message}"); }
        finally { _restoring = false; }
    }

    /// <summary>The game wrote a badge again (a new slot, a key rebound): keep the mod's key on it when it's still
    /// the same action; if the HUD reused the view-model for another action, stop overriding it.</summary>
    internal static void AfterGameSet(ControlsInfoViewModel ci)
    {
        if (_restoring || ci == null || !Written.TryGetValue(ci.Pointer, out var entry)) return;
        var current = Action(ci);
        if (!string.IsNullOrEmpty(entry.action) && !string.IsNullOrEmpty(current) && current != entry.action)
        {
            Written.Remove(ci.Pointer);
            return;
        }
        Write(ci, entry.chord);
    }

    private static string Action(ControlsInfoViewModel ci)
    {
        try { return ci._setInputAction; } catch { return "?"; }
    }

    public static void ResetBattle() => Written.Clear();

    private static ControlsInfoViewModel Info(BaseInteractableViewModel vm)
    {
        try { return vm == null || vm.WasCollected ? null : vm.ControlsInfo; } catch { return null; }
    }

    private static string PrimaryText(Chord chord) =>
        $"{(chord.Ctrl ? "ctrl+" : "")}{(chord.Shift ? "shift+" : "")}{(chord.Alt ? "alt+" : "")}{KeyNames.Of(chord.Key)}";

    private static void Write(ControlsInfoViewModel ci, Chord chord)
    {
        try
        {
            if (!chord.Valid)
            {
                ci.PrimaryKey = ""; ci.PlusKey = ""; ci.SecondaryKey = "";
                ci.IsVisible = false;
                return;
            }
            // As the game writes it: the whole chord in PrimaryKey, modifiers in lower case ("ctrl+F8").
            ci.PrimaryKey = PrimaryText(chord);
            ci.PlusKey = ""; ci.SecondaryKey = "";
            ci.IsVisible = true;
        }
        catch (Exception ex) { Plugin.Dbg($"Badge write: {ex.Message}"); }
    }
}
