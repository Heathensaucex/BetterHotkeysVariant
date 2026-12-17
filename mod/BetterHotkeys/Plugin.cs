// Better Hotkeys for Dawn of War IV. See README.md for the feature list.
// Every action goes through the same objects the HUD uses (selection manager, skill buttons,
// Battle.Request* commands), so the game receives exactly what a click or a normal hotkey sends.
using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Code.Data.EntityOrders;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using KingArt.Battle;
using KingArt.BattleLib;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Control.Commands;
using KingArt.BattleLib.Entities;
using KingArt.Data;
using KingArt.Input.InputModes;
using KingArt.Selection;
using KingArt.UI.DataBindingItems.InGameHud;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BetterHotkeys;

[BepInPlugin(Guid, "Better Hotkeys", Version)]
public class Plugin : BasePlugin
{
    public const string Guid = "dow4.betterhotkeys";
    public const string Version = "0.9.10";
    internal static ManualLogSource L;
    internal static ConfigEntry<bool> EngineEnabled;
    internal static ConfigEntry<bool> DebugLog;
    private static Harmony _harmony;

    /// <summary>Set only by the test harness's host (BetterHotkeys.TestHost, never shipped), which loads the mod from
    /// bytes so a rebuilt mod can replace this one in a running game: it calls <see cref="HostTick"/> every frame
    /// instead of a MonoBehaviour (an IL2CPP type registers once per process) and <see cref="HostUnload"/> before
    /// loading the next build. Never set when BepInEx loads the mod.</summary>
    public static bool Hosted;

    public override void Load()
    {
        L = Log;
        EngineEnabled = Config.Bind("General", "HotkeyEngine", true,
            "Let the mod handle command-card hotkeys (overrides, shift-queue, auto-cast toggle). " +
            "false = the game handles them as usual; idle builders and auto-cast defaults still work.");
        DebugLog = Config.Bind("Debug", "Verbose", true, "Log every action to BepInEx/LogOutput.log.");
        Editor.OpenKey = Config.Bind("Editor", "OpenKey", "Ctrl+Shift+F10",
            "Opens / closes the in-game Better Hotkeys editor (in battle). Same key format as profile.json.");
        Engine.Init();
        _harmony = new Harmony(Guid);
        _harmony.PatchAll(typeof(Plugin).Assembly);
        if (!Hosted) AddComponent<HotkeyRunner>();
        L.LogInfo($"Better Hotkeys {Version} loaded{(Hosted ? " by the test host" : "")}. Profile: {Profile.FilePath}");
    }

    internal static void Dbg(string msg) { if (DebugLog.Value) L.LogInfo(msg); }

    /// <summary>Test host: one frame.</summary>
    public static void HostTick() => HotkeyRunner.Tick();

    /// <summary>Test host: undo what this copy changed in the game (key bindings, editor UI, Harmony patches)
    /// so the next build starts clean.</summary>
    public static void HostUnload()
    {
        try { ModifierGuard.Release(); } catch { /* best effort */ }
        try { Editor.Unload(); } catch (Exception e) { L.LogWarning($"Unload: editor: {e.Message}"); }
        try { GameActions.Unload(); } catch (Exception e) { L.LogWarning($"Unload: game keys: {e.Message}"); }
        _harmony?.UnpatchSelf();
        L.LogInfo($"Better Hotkeys {Version} unloaded (test host).");
    }
}

/// <summary>Live game services and the HUD's skill buttons.</summary>
internal static class GameState
{
    internal static ISelectionManager Selection;
    internal static IBattleManager BattleManager;
    internal static Assets.Code.Entities.EntityService EntityService;
    internal static KingArt.GameLib.Game Game;
    internal static KingArt.BattleLib.BattleView BattleView
    {
        get { try { return Game?.BattleView; } catch { return null; } }
    }
    /// <summary>Every hotkey-able HUD button seen this battle, oldest first.</summary>
    internal static readonly List<IHudButton> Buttons = new();
    /// <summary>"entityId:abilityIdentifier" toggled by hand this battle: the auto-cast default leaves it alone.</summary>
    internal static readonly HashSet<string> AutoCastHandled = new();
    /// <summary>"entityId:abilityIdentifier" whose auto-cast default is settled this battle. The setting is applied
    /// once when the ability exists (at spawn or when an upgrade grants it); it does not keep enforcing the state.</summary>
    private static readonly HashSet<string> AutoCastSeeded = new();
    private static readonly Dictionary<string, float> AutoCastNext = new();
    private static readonly Dictionary<string, int> AutoCastTries = new();
    private static float _autoCastScan;
    private static IntPtr _battlePtr;

    internal static void CheckNewBattle()
    {
        var b = Battle.Instance;
        var ptr = b == null ? IntPtr.Zero : b.Pointer;
        if (ptr == _battlePtr) return;
        _battlePtr = ptr;
        if (ptr == IntPtr.Zero)
        {
            Selection = null;
            BattleManager = null;
            EntityService = null;
        }
        AutoCastHandled.Clear();
        AutoCastSeeded.Clear();
        AutoCastState.Clear();
        ResetAutoCastAttempts();
        _autoCastScan = 0;
        Buttons.Clear();
        Engine.ResetBattle();
        QuickCast.ResetBattle();
        MultiCast.ResetBattle();
        Stances.ResetBattle();
        BoxSelect.ResetBattle();
        GlobalHotkeys.ResetBattle();
        UpgradePlans.ResetBattle();
        GameActions.ResetBattle();
        AutoRepair.ResetBattle();
        Plugin.Dbg(ptr == IntPtr.Zero ? "Battle ended: per-battle state reset." : "New battle: per-battle state reset.");
    }

    internal static void Track(IHudButton button)
    {
        CheckNewBattle();
        Buttons.RemoveAll(b => !b.Alive || b.Ptr == button.Ptr);
        if (Buttons.Count > 400) Buttons.RemoveRange(0, Buttons.Count - 200);
        Buttons.Add(button);
    }

    internal static string EntityIdentifier(int entityId)
    {
        try { return EntityService?.GetEntityIdentifier(entityId); } catch { return null; }
    }

    internal static void ResetAutoCastAttempts()
    {
        AutoCastNext.Clear();
        AutoCastTries.Clear();
    }

    /// <summary>The game's own auto-cast state of a squad ability, else the last toggle seen.</summary>
    internal static bool IsAutoExecuting(int entityId, KingArt.Data.AbstractAbilityData ability)
    {
        if (ability == null) return false;
        try
        {
            var a = BattleView?.AbilitySystemActor?.GetAbilityActor(entityId, ability.Type, ability.Identifier);
            if (a != null && !a.WasCollected) return a.IsAutoExecuting();
        }
        catch { /* actor gone */ }
        return AutoCastState.Get(entityId, ability.Identifier);
    }

    /// <summary>Turn auto-cast on for this squad's ability if the profile says so. A failure (the ability actor
    /// wasn't registered yet) is retried a few times; a toggle by hand sticks.</summary>
    internal static void ApplyAutoCastDefault(int entityId, KingArt.Data.AbstractAbilityData ability, bool isAuto)
    {
        if (ability == null || !ability.CanAutoExecute) return;
        ApplyAutoCastDefault(entityId, ability.Type, ability.Identifier, isAuto);
    }

    internal static void ApplyAutoCastDefault(int entityId, KingArt.BattleLib.Abilities.AbilityType type, string identifier, bool isAuto)
    {
        if (Battle.Instance == null || string.IsNullOrEmpty(identifier)) return;
        var unitId = EntityIdentifier(entityId);
        if (string.IsNullOrEmpty(unitId)) return;
        if (!Engine.Profile.AutoCastDefault(unitId, identifier)) return;
        var key = $"{entityId}:{identifier}";
        if (AutoCastHandled.Contains(key) || AutoCastSeeded.Contains(key)) return;
        if (isAuto)
        {
            // Already on when first seen: the spawn default is satisfied. Remember that, so turning it off by
            // hand later is not undone by another pass (the setting is an initial state, not a standing rule).
            AutoCastSeeded.Add(key);
            return;
        }
        var now = Time.unscaledTime;
        if (AutoCastNext.TryGetValue(key, out var next) && now < next) return;
        var tries = AutoCastTries.TryGetValue(key, out var n) ? n : 0;
        if (tries >= 5) return;
        AutoCastNext[key] = now + 2f;
        if (!SetAutoCastDirect(entityId, type, identifier, true)) return;
        AutoCastTries[key] = tries + 1;
        AutoCastSeeded.Add(key);
        Plugin.Dbg($"{unitId} #{entityId}: auto-cast on by default ({identifier}).");
    }

    /// <summary>Set one squad's ability auto-cast without touching the player's selection. Battle's convenience
    /// request and its ToggleAutoAbilityCommand both left an unselected squad off in game; the ability system's
    /// own per-ability toggle (what a unit's auto-cast button sets) does work, so apply the default directly
    /// through it. Auto-cast is a local ability state, not a selection.</summary>
    private static bool SetAutoCastDirect(int entityId, AbilityType type, string identifier, bool on)
    {
        try
        {
            var view = BattleView;
            var system = view?._abilitySystem;
            var actor = view?.AbilitySystemActor?.GetAbilityActor(entityId, type, identifier);
            if (system == null || actor == null || actor.WasCollected)
            {
                Plugin.Dbg($"Auto-cast direct toggle waiting for #{entityId} {identifier}: system {system != null}, actor {actor != null}.");
                return false;
            }
            system.ToggleAutoExecute(type, actor.AbilityId, on, false);
            AutoCastState.Set(entityId, identifier, on);
            return true;
        }
        catch (Exception e)
        {
            Plugin.Dbg($"Auto-cast direct toggle failed for #{entityId} {identifier}: {e.GetType().Name} ({e.Message}).");
            return false;
        }
    }

    /// <summary>Every half second: the "Auto-cast at spawn" setting reaches every owned squad as soon as its
    /// ability actor exists, even a squad whose card has never been shown.</summary>
    internal static void AutoCastDefaultsTick()
    {
        if (Battle.Instance == null || BattleView == null) return;
        var now = Time.unscaledTime;
        if (now < _autoCastScan) return;
        _autoCastScan = now + 0.5f;
        var sys = BattleView.AbilitySystemActor;
        if (sys == null) return;
        foreach (var type in new[] { EntityType.Unit, EntityType.Structure })
            foreach (var id in GlobalHotkeys.OwnEntities(type))
            {
                var unitId = EntityIdentifier(id);
                if (unitId == null) continue;
                var abilities = new Il2CppSystem.Collections.Generic.List<KingArt.BattleLib.Actors.IAbilityActor>();
                try { sys.GetAbilities(id, abilities); } catch { continue; }
                for (var i = 0; i < abilities.Count; i++)
                {
                    var a = abilities[i];
                    if (a == null) continue;
                    string ident;
                    try { ident = a.Identifier; } catch { continue; }
                    if (string.IsNullOrEmpty(ident)) continue;
                    if (!Engine.Profile.AutoCastDefault(unitId, ident)) continue;
                    bool isAuto;
                    try { isAuto = a.IsAutoExecuting(); } catch { isAuto = false; }
                    // Pass the real state: an ability that is already on still settles its default once, so a
                    // later manual off is not mistaken for a default that was never applied.
                    ApplyAutoCastDefault(id, a.AbilityType, ident, isAuto);
                }
            }
    }

    internal static List<ExecuteAbilityOrder> AbilityOrders(UnitSkillViewModel vm)
    {
        var result = new List<ExecuteAbilityOrder>();
        var orders = vm.Orders;
        if (orders == null) return result;
        foreach (var o in orders)
        {
            var eo = o?.TryCast<ExecuteAbilityOrder>();
            if (eo?.Ability != null) result.Add(eo);
        }
        return result;
    }
}

[HarmonyPatch(typeof(StructureSelectionHotkeyInputMode), nameof(StructureSelectionHotkeyInputMode.Activate))]
internal static class Patch_StructureHotkeysActivate
{
    static void Postfix(StructureSelectionHotkeyInputMode __instance)
    {
        try
        {
            if (__instance.SelectionManager != null) GameState.Selection = __instance.SelectionManager;
            if (__instance.BattleManager != null) GameState.BattleManager = __instance.BattleManager;
            if (__instance.Game != null) GameState.Game = __instance.Game;
            if (__instance.EntityService != null) GameState.EntityService = __instance.EntityService;
            GameState.CheckNewBattle();
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>Sees every skill button the HUD builds; applies auto-cast defaults once per squad.</summary>
[HarmonyPatch]
internal static class Patch_UnitSkillSetup
{
    static System.Reflection.MethodBase TargetMethod() =>
        AccessTools.GetDeclaredMethods(typeof(UnitSkillViewModel))
            .First(m => m.Name == nameof(UnitSkillViewModel.Setup) && m.GetParameters().Length == 4);

    static void Postfix(UnitSkillViewModel __instance)
    {
        try
        {
            if (__instance.SelectionManager != null) GameState.Selection = __instance.SelectionManager;
            if (__instance.BattleManager != null) GameState.BattleManager = __instance.BattleManager;
            if (__instance.EntityService != null) GameState.EntityService = __instance.EntityService;
            GameState.Track(new UnitSkillButton(__instance));
            foreach (var order in GameState.AbilityOrders(__instance))
                GameState.ApplyAutoCastDefault(__instance.EntityId, order.Ability, order.IsAutoExecuting());
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>Sees every wargear / hero ability slot the HUD builds.</summary>
[HarmonyPatch]
internal static class Patch_WargearInitialize
{
    static System.Reflection.MethodBase TargetMethod() =>
        AccessTools.GetDeclaredMethods(typeof(SingleUpgradeSlotItemViewModel))
            .Where(m => m.Name == nameof(SingleUpgradeSlotItemViewModel.Initialize))
            .OrderByDescending(m => m.GetParameters().Length).First();

    static void Postfix(SingleUpgradeSlotItemViewModel __instance)
    {
        try
        {
            if (!string.IsNullOrEmpty(__instance.InputAction)) GameState.Track(new WargearButton(__instance));
            if (__instance.IsAbility)
                GameState.ApplyAutoCastDefault(__instance.EntityId, __instance._ability, __instance.IsAutoExecuting);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>Sees every unit of a building's production menu (its input action is set when it registers).</summary>
[HarmonyPatch(typeof(ProductionUnitsViewModel), nameof(ProductionUnitsViewModel.RegisterInputAction))]
internal static class Patch_ProductionRegister
{
    static void Postfix(ProductionUnitsViewModel __instance)
    {
        try
        {
            if (string.IsNullOrEmpty(__instance._inputAction) || string.IsNullOrEmpty(__instance.Identifier)) return;
            GameState.Track(new ProductionButton(__instance));
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>Sees every item of the build menu when the game sets its construction option.</summary>
[HarmonyPatch(typeof(KingArt.UI.DataBindingItems.InGameHud.Construction.ConstructionItemViewModel),
    nameof(KingArt.UI.DataBindingItems.InGameHud.Construction.ConstructionItemViewModel.SetConstructionOption))]
internal static class Patch_ConstructionItemSet
{
    static void Postfix(KingArt.UI.DataBindingItems.InGameHud.Construction.ConstructionItemViewModel __instance)
    {
        try { BuildMenuKeys.Track(__instance); }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>The game wrote a HUD key badge: keep the mod's key on a badge the mod rewrote (HudBadges).</summary>
[HarmonyPatch(typeof(ControlsInfoViewModel), nameof(ControlsInfoViewModel.SetInputAction))]
internal static class Patch_BadgeSet
{
    static void Postfix(ControlsInfoViewModel __instance)
    {
        try { HudBadges.AfterGameSet(__instance); }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>Sees every option of the wargear (upgrade) menu when it registers its key.</summary>
[HarmonyPatch(typeof(UpgradeItemViewModel), nameof(UpgradeItemViewModel.RegisterInputAction))]
internal static class Patch_UpgradeMenuRegister
{
    static void Postfix(UpgradeItemViewModel __instance)
    {
        try
        {
            if (string.IsNullOrEmpty(__instance._inputAction) || string.IsNullOrEmpty(__instance._upgradeIdentifier)) return;
            GameState.Track(new UpgradeMenuButton(__instance));
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>Sees every research item when it registers its input action.</summary>
[HarmonyPatch(typeof(KingArt.UI.DataBindingItems.InGameHud.Research.ResearchItemViewModel), nameof(KingArt.UI.DataBindingItems.InGameHud.Research.ResearchItemViewModel.RegisterInputAction))]
internal static class Patch_ResearchRegister
{
    static void Postfix(KingArt.UI.DataBindingItems.InGameHud.Research.ResearchItemViewModel __instance)
    {
        try
        {
            if (string.IsNullOrEmpty(__instance._inputAction)) return;
            GameState.Track(new ResearchButton(__instance));
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
/// <summary>Sees every upgrade-granted ability shown on the command card (e.g. Repair).</summary>
[HarmonyPatch]
internal static class Patch_AbilityUpgradeInitialize
{
    static System.Reflection.MethodBase TargetMethod() =>
        AccessTools.GetDeclaredMethods(typeof(AbilityUpgradeSlotItemViewModel))
            .Where(m => m.Name == nameof(AbilityUpgradeSlotItemViewModel.Initialize))
            .OrderByDescending(m => m.GetParameters().Length).First();

    static void Postfix(AbilityUpgradeSlotItemViewModel __instance)
    {
        try
        {
            // An ability with no hotkey still gets the "Auto-cast at spawn" setting.
            var button = new AbilityUpgradeButton(__instance);
            if (!string.IsNullOrEmpty(__instance.InputAction)) GameState.Track(button);
            GameState.ApplyAutoCastDefault(__instance.EntityId, __instance._ability, button.IsAutoExecuting);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}

/// <summary>Every auto-cast toggle, from the HUD or from the mod: remember the new state.</summary>
[HarmonyPatch(typeof(Battle), nameof(Battle.RequestToggleAutoAbility))]
internal static class Patch_RequestToggleAutoAbility
{
    static void Postfix(bool toggle, string identifier, int ownerEntityId)
    {
        AutoCastState.Set(ownerEntityId, identifier, toggle);
        // A request from the HUD or the mod's manual toggle is the player's choice, so the Auto-cast default
        // leaves it alone from now on.
        GameState.AutoCastHandled.Add($"{ownerEntityId}:{identifier}");
    }
}

/// <summary>
/// The game's own hotkey handler of every HUD button type. Buttons the engine manages are ignored here
/// (the engine calls them itself). For types the engine doesn't handle yet, log them once so they can be added.
/// </summary>
[HarmonyPatch]
internal static class Patch_AllHotkeyHandlers
{
    static IEnumerable<System.Reflection.MethodBase> TargetMethods()
    {
        Type[] types;
        try { types = typeof(UnitSkillViewModel).Assembly.GetTypes(); }
        catch (System.Reflection.ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
        var found = new List<System.Reflection.MethodBase>();
        foreach (var t in types)
        {
            try
            {
                var m = AccessTools.DeclaredMethod(t, "OnHotKeyPressed", new[] { typeof(bool), typeof(bool) });
                if (m != null && m.ReturnType == typeof(bool) && !m.IsAbstract) found.Add(m);
            }
            catch { /* skip types that can't be inspected */ }
        }
        Plugin.Dbg($"Watching {found.Count} HUD hotkey handlers: {string.Join(", ", found.Select(m => m.DeclaringType?.Name))}");
        return found;
    }

    private static readonly HashSet<string> Logged = new();

    // Arguments read by position: (bool value, bool handled), whatever the game names them.
    static bool Prefix(object __instance, object[] __args, ref bool __result)
    {
        if (__instance is not Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase o) return true;
        var value = __args.Length > 0 && __args[0] is bool v && v;
        var handled = __args.Length > 1 && __args[1] is bool h && h;
        if (BuildMenuKeys.Blocks(o.Pointer)) { __result = handled; return false; } // the item has its own key
        if (HotkeyGate.Allow(o.Pointer, value, handled, ref __result))
        {
            // Fire unit command-card hotkeys (Retreat, Attack-Move, abilities) on key DOWN instead of key UP:
            // avoids dropped orders when switching selection or clicking before lifting the key (hold-to-execute
            // abilities take a separate branch in OnHotKeyPressed and are unaffected).
            if (Plugin.EngineEnabled.Value && __instance is UnitSkillViewModel u &&
                u._parent != null && !u._parent.WasCollected && !u._parent._activateOnButtonDown)
                u._parent._activateOnButtonDown = true;
            if (value && !Engine.Dispatching && !Engine.IsManaged(o.Pointer))
            {
                var name = __instance.GetType().Name;
                if (Logged.Add(name)) Plugin.Dbg($"Hotkey on a button type the engine doesn't handle yet: {name}");
            }
            return true;
        }
        return false;
    }
}

internal static class HotkeyGate
{
    internal static bool Allow(IntPtr vm, bool value, bool handled, ref bool result)
    {
        if (Engine.Dispatching || !Plugin.EngineEnabled.Value || !Engine.IsManaged(vm)) return true;
        if (Engine.GameHotkey(vm, value)) return true;
        result = handled;
        return false;
    }
}

/// <summary>Polls the keyboard each frame.</summary>
public class HotkeyRunner : MonoBehaviour
{
    private static float _nextCardCheck, _nextProfileCheck, _nextMenuCheck;
    private static int _lastMain = int.MinValue;

    private void Update() => Tick();

    internal static void Tick()
    {
        try
        {
            GameState.CheckNewBattle();
            if (Time.unscaledTime >= _nextProfileCheck)
            {
                _nextProfileCheck = Time.unscaledTime + 1f;
                Engine.ReloadIfChanged();
                GameKeys.SnapshotOnce();
            }
            var kb = Keyboard.current;
            if (kb == null) return;
            // The editor works everywhere (main menu included); everything else only in battle.
            if (Editor.Visible) { ModifierGuard.Release(); QuickCast.Update(); Editor.OnKeys(kb); return; }
            GameActions.EnsureApplied();
            Editor.CheckOpenKey(kb);
            if (Battle.Instance == null || GameState.Selection == null || GameState.BattleManager == null)
            {
                ModifierGuard.Release();
                QuickCast.Update();
                return;
            }
            QuickCast.Update();
            ModifierGuard.Update(kb);
            if (Time.unscaledTime >= _nextMenuCheck) { _nextMenuCheck = Time.unscaledTime + 1f; BuildMenuCheck.Update(); }
            GlobalHotkeys.OnKeys(kb);
            BuildMenuKeys.OnKeys(kb);
            GameState.AutoCastDefaultsTick();
            AutoRepair.Tick();

            if (!Plugin.EngineEnabled.Value) return;
            var main = GameState.Selection.MainSelection;
            if (main != _lastMain || kb.anyKey.wasPressedThisFrame || Time.unscaledTime >= _nextCardCheck)
            {
                _lastMain = main;
                _nextCardCheck = Time.unscaledTime + 0.25f;
                Engine.RefreshCard();
            }
            Engine.OnKeys(kb);
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }
}
