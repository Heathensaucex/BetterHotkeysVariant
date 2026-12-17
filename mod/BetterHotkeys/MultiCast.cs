// "Several units selected": who casts when several selected squads have the ability.
//
// The game's ability command (Battle.RequestUseAbility) names no caster: the simulation uses the player's
// synced selection (Battle.RequestSelect). So, exactly like a player who clicks one squad, casts, then
// re-selects the group, the mod sends:
//   RequestSelect(Replace, [caster]) -> the game's own RequestUseAbility call -> RequestSelect(Replace, selection)
// Single = the next squad that can cast (round robin, skipping cooldowns / no charges / disabled ones);
// Closest = the squad that can cast nearest the target (an untargeted ability: the next one, as Single);
// All = every squad that can cast, one after another. Default = untouched.
// The local selection (what you see) is not changed by the mod.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using KingArt.BattleLib;
using KingArt.BattleLib.Abilities;
using KingArt.BattleLib.Actors;
using KingArt.BattleLib.Control.Commands;
using KingArt.BattleLib.Systems;
using Vectrics;

namespace BetterHotkeys;

[HarmonyPatch]
internal static class Patch_RequestUseAbility
{
    static IEnumerable<MethodBase> TargetMethods() =>
        AccessTools.GetDeclaredMethods(typeof(Battle)).Where(m => m.Name == nameof(Battle.RequestUseAbility));

    static bool Prefix(Battle __instance, object[] __args)
    {
        try { return MultiCast.OnRequest(__instance, __args); }
        catch (Exception e) { Plugin.L.LogError(e); MultiCast.Inside = false; return true; }
    }
}

/// <summary>
/// The command queue every local request goes through (Battle.Request* -> handler.Request(command)). The game's
/// targeting modes don't go through Battle.RequestUseAbility (the patch above never fires for them), so the
/// ability command is caught here, where it is queued to be sent.
/// </summary>
[HarmonyPatch]
internal static class Patch_CommandRequest
{
    // The handlers override Request: the local one (skirmish, campaign) and the online one (multiplayer).
    static IEnumerable<MethodBase> TargetMethods() => new[]
    {
        AccessTools.Method(typeof(KingArt.GameLib.Control.LocalCommandHandler), nameof(KingArt.GameLib.Control.LocalCommandHandler.Request)),
        AccessTools.Method(typeof(KingArt.GameLib.Control.RemoteCommandHandler), nameof(KingArt.GameLib.Control.RemoteCommandHandler.Request)),
    }.Where(m => m != null);

    static bool Prefix(KingArt.CommandStream.Control.AbstractCommandHandler __instance, KingArt.CommandStream.Control.ICommand cmd)
    {
        if (MultiCast.Inside || cmd == null) return true;
        try
        {
            var use = cmd.TryCast<UseAbilityCommand>();
            return use == null || MultiCast.OnCommand(__instance, cmd, use);
        }
        catch (Exception e) { Plugin.L.LogError(e); MultiCast.Inside = false; return true; }
    }
}

public static class MultiCast
{
    internal static bool Inside;
    private static readonly Dictionary<string, int> LastCaster = new();

    internal static void ResetBattle() => LastCaster.Clear();

    /// <summary>Returns true to let the game's call through unchanged.</summary>
    internal static bool OnRequest(Battle battle, object[] args)
    {
        if (Inside) return true;
        var type = (AbilityType)args[0];
        string identifier = null;
        AbilityId? abilityId = null;
        if (args.Length == 7 && args[1] is string s) identifier = s;
        else if (args.Length == 7 && args[1] is AbilityId id) abilityId = id;

        var abilities = GameState.BattleView?.AbilitySystemActor;
        if (identifier == null && abilityId.HasValue && abilities != null)
        {
            try { identifier = abilities.GetAbilityActor(type, abilityId.Value)?.Identifier; } catch { /* unknown id */ }
        }
        var sel = GameState.Selection;
        var selected = Selected();
        var main = sel?.MainSelection ?? -1;
        var mainUnit = GameState.EntityIdentifier(main);
        var mode = identifier == null ? SeveralUnitsMode.Default : Engine.Profile.SeveralUnitsFor(mainUnit, identifier);
        Plugin.Dbg($"RequestUseAbility({type}, {(abilityId.HasValue ? $"id {(int)abilityId.Value} " : "")}{identifier ?? "?"}, " +
                   $"{args.Length}-arg overload) with {selected.Count} selected; several-units mode {mode}.");
        if (mode == SeveralUnitsMode.Default || identifier == null || abilities == null || selected.Count < 2) return true;

        // Squads of the selection that have this ability, in selection order, and which of them can cast now.
        var owners = new List<(int entity, IAbilityActor actor)>();
        foreach (var e in selected)
        {
            IAbilityActor a = null;
            try { a = abilities.GetAbilityActor(e, type, identifier); } catch { /* none */ }
            if (a != null) owners.Add((e, a));
        }
        var ready = owners.Where(o => Ready(o.actor)).ToList();
        Plugin.Dbg($"  {identifier}: {owners.Count} selected squad(s) have it, {ready.Count} can cast now.");
        if (ready.Count == 0 || owners.Count < 2) return true; // let the game answer (cooldown sound etc.)

        var target = args.Length == 7 ? Target((int)args[2], (Vector2D)args[3]) : Target((int)args[1], (Vector2D)args[2]);
        var casters = Casters(mode, identifier, owners, ready, target);

        if (battle == null || GameState.BattleManager == null) return true;
        var slot = GameState.BattleManager.LocalPlayerBattleSlotId;
        Inside = true;
        try
        {
            foreach (var (entity, actor) in casters)
            {
                battle.RequestSelect(SelectMode.Replace, IntList(entity), slot);
                var callArgs = (object[])args.Clone();
                if (abilityId.HasValue) callArgs[1] = actor.AbilityId;
                Invoke(battle, callArgs);
                Plugin.Dbg($"  {mode}: {identifier} cast by #{entity} ({GameState.EntityIdentifier(entity)}).");
            }
        }
        finally
        {
            try { battle.RequestSelect(SelectMode.Replace, IntList(selected.ToArray()), slot); }
            catch (Exception e) { Plugin.L.LogError(e); }
            Inside = false;
        }
        return false;
    }

    /// <summary>A UseAbilityCommand about to be queued. Returns true to let it go unchanged.</summary>
    internal static bool OnCommand(KingArt.CommandStream.Control.AbstractCommandHandler handler,
        KingArt.CommandStream.Control.ICommand cmd, UseAbilityCommand use)
    {
        var type = use.Type;
        var identifier = string.IsNullOrEmpty(use.Identifier) ? null : use.Identifier;
        var abilities = GameState.BattleView?.AbilitySystemActor;
        if (identifier == null && abilities != null)
        {
            try { identifier = abilities.GetAbilityActor(type, use.Id)?.Identifier; } catch { /* unknown id */ }
        }
        var selected = Selected();
        var main = GameState.Selection?.MainSelection ?? -1;
        var mode = identifier == null ? SeveralUnitsMode.Default : Engine.Profile.SeveralUnitsFor(GameState.EntityIdentifier(main), identifier);
        Plugin.Dbg($"Ability command {type} {identifier ?? "?"} with {selected.Count} selected; several-units mode {mode}.");
        if (mode == SeveralUnitsMode.Default || identifier == null || abilities == null || selected.Count < 2) return true;

        var owners = new List<(int entity, IAbilityActor actor)>();
        foreach (var e in selected)
        {
            IAbilityActor a = null;
            try { a = abilities.GetAbilityActor(e, type, identifier); } catch { /* none */ }
            if (a != null) owners.Add((e, a));
        }
        var ready = owners.Where(o => Ready(o.actor)).ToList();
        Plugin.Dbg($"  {identifier}: {owners.Count} selected squad(s) have it, {ready.Count} can cast now.");
        if (ready.Count == 0 || owners.Count < 2) return true;

        var casters = Casters(mode, identifier, owners, ready, Target(use.TargetEntityId, use.TargetPosition));

        var battle = Battle.Instance;
        if (battle == null || GameState.BattleManager == null) return true;
        var slot = GameState.BattleManager.LocalPlayerBattleSlotId;
        var byId = string.IsNullOrEmpty(use.Identifier);
        var targetEntity = use.TargetEntityId;
        var targetPos = use.TargetPosition;
        var targetDir = use.TargetDirection;
        var useMod = use.UseModifier;
        var queued = use.IsQueuedOrder;
        Inside = true;
        try
        {
            // The same commands a player sends who clicks one squad, casts, then re-selects the group.
            // Use Battle.RequestUseAbility so each caster gets its own UseAbilityCommand instance.
            foreach (var (entity, actor) in casters)
            {
                battle.RequestSelect(SelectMode.Replace, IntList(entity), slot);
                if (byId) battle.RequestUseAbility(type, actor.AbilityId, targetEntity, targetPos, targetDir, useMod, queued);
                else battle.RequestUseAbility(type, use.Identifier, targetEntity, targetPos, targetDir, useMod, queued);
                Plugin.Dbg($"  {mode}: {identifier} cast by #{entity} ({GameState.EntityIdentifier(entity)}).");
            }
        }
        finally
        {
            try { battle.RequestSelect(SelectMode.Replace, IntList(selected.ToArray()), slot); }
            catch (Exception e) { Plugin.L.LogError(e); }
            Inside = false;
        }
        return false;
    }

    /// <summary>Who casts: every ready squad (All), the ready one nearest the target (Closest), else the next
    /// ready one in turn (Single, and Closest without a target).</summary>
    private static List<(int entity, IAbilityActor actor)> Casters(SeveralUnitsMode mode, string identifier,
        List<(int entity, IAbilityActor actor)> owners, List<(int entity, IAbilityActor actor)> ready, (float x, float y)? target)
    {
        if (mode == SeveralUnitsMode.All) return ready;
        if (mode == SeveralUnitsMode.Closest && target.HasValue)
        {
            var t = target.Value;
            var best = ready.Select(o => (o, d: Position(o.entity) is { } p ? (p.x - t.x) * (p.x - t.x) + (p.y - t.y) * (p.y - t.y) : float.MaxValue))
                .OrderBy(x => x.d).First();
            Plugin.Dbg($"  Closest: #{best.o.entity} at {Math.Sqrt(best.d):0.#} m of the target ({t.x:0.#}, {t.y:0.#}).");
            LastCaster[identifier] = best.o.entity;
            return new() { best.o };
        }
        LastCaster.TryGetValue(identifier, out var last);
        var lastIndex = owners.FindIndex(o => o.entity == last);
        var next = ready.FirstOrDefault(o => owners.FindIndex(x => x.entity == o.entity) > lastIndex);
        if (next.actor == null) next = ready[0];
        LastCaster[identifier] = next.entity;
        return new() { next };
    }

    /// <summary>The point an ability is aimed at: the target unit's position, else the target position; null when
    /// the ability has no target.</summary>
    private static (float x, float y)? Target(int targetEntity, Vector2D pos)
    {
        if (targetEntity > 0 && Position(targetEntity) is { } p) return p;
        if (Math.Abs(pos.X) > 1e-3f || Math.Abs(pos.Y) > 1e-3f) return (pos.X, pos.Y);
        return null;
    }

    /// <summary>A squad's position in the simulation (read only).</summary>
    private static (float x, float y)? Position(int entity)
    {
        try
        {
            if (Battle.UnitSystem != null && Battle.UnitSystem.TryGetUnit(entity, out KingArt.BattleLib.Entities.Unit u) && u != null)
                return (u.Position.X, u.Position.Y);
        }
        catch { /* not a unit */ }
        return null;
    }

    private static bool Ready(IAbilityActor a)
    {
        try
        {
            if (!a.IsEnabled() || a.IsPending() || a.IsExecuting()) return false;
            if (a.MaxCharges > 0) return a.CurrentCharges > 0 && a.CanAfford;
            return a.CurrentCooldown <= 0.01f && a.CanAfford;
        }
        catch { return false; }
    }

    private static void Invoke(Battle b, object[] a)
    {
        var type = (AbilityType)a[0];
        if (a.Length == 6)
            b.RequestUseAbility(type, (int)a[1], (Vector2D)a[2], (Vector2D)a[3], (bool)a[4], (bool)a[5]);
        else if (a[1] is string id)
            b.RequestUseAbility(type, id, (int)a[2], (Vector2D)a[3], (Vector2D)a[4], (bool)a[5], (bool)a[6]);
        else
            b.RequestUseAbility(type, (AbilityId)a[1], (int)a[2], (Vector2D)a[3], (Vector2D)a[4], (bool)a[5], (bool)a[6]);
    }

    /// <summary>The local selection, in the selection manager's order.</summary>
    public static List<int> Selected()
    {
        var result = new List<int>();
        var list = GameState.Selection?.CurrentlySelectedEntities;
        if (list == null) return result;
        for (var i = 0; i < list.Count; i++) result.Add(list[i]);
        return result;
    }

    public static Il2CppSystem.Collections.Generic.List<int> IntList(params int[] ids)
    {
        var l = new Il2CppSystem.Collections.Generic.List<int>();
        foreach (var id in ids) l.Add(id);
        return l;
    }
}
