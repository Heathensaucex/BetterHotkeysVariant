// One interface over the HUD's different hotkey-able button types.
using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Code.Data.EntityOrders;
using KingArt.Data;
using KingArt.UI.DataBindingItems.InGameHud;

namespace BetterHotkeys;

public interface IHudButton
{
    IntPtr Ptr { get; }
    bool Alive { get; }
    int EntityId { get; }
    /// <summary>The game input action the button listens to, e.g. "Order_Slot_3" or "Wargear_Slot_1".</summary>
    string InputAction { get; }
    /// <summary>The input action map the button belongs to: InGameCommands, InGameCommandsWargear... The same
    /// key in two maps is not a conflict: the game enables its maps independently.</summary>
    string Map { get; }
    /// <summary>Ability or order identifier, used as the key in the profile.</summary>
    string OrderId { get; }
    /// <summary>The ability behind the button, null for plain orders (move, halt...).</summary>
    AbstractAbilityData Ability { get; }
    bool IsAutoExecuting { get; }
    /// <summary>Calls the button's own hotkey handler (down = press, false = release).</summary>
    void Hotkey(bool down);
    string Kind { get; }
    /// <summary>The game is still filling the button (its ids are the "-" placeholder): read it again later.</summary>
    bool Filling => false;
    /// <summary>Sprite name of the button's icon in the game's atlases (for the editor).</summary>
    string Icon { get; }
    /// <summary>The button's view model: its ControlsInfo is the key badge the HUD draws.</summary>
    KingArt.UI.ViewModels.BaseInteractableViewModel View { get; }
}

/// <summary>Unit command card: retreat, reinforce, attack-move, unit abilities.</summary>
public sealed class UnitSkillButton : IHudButton
{
    public readonly UnitSkillViewModel Vm;
    public UnitSkillButton(UnitSkillViewModel vm) { Vm = vm; }
    public IntPtr Ptr => Vm.Pointer;
    public KingArt.UI.ViewModels.BaseInteractableViewModel View => Vm;
    public bool Alive => Vm != null && !Vm.WasCollected;
    public int EntityId => Vm.EntityId;
    public string InputAction => Vm.InputAction;
    public string Map => "InGameCommands";
    public string Kind => "card";

    private ExecuteAbilityOrder Active
    {
        get
        {
            try
            {
                var a = Vm.DetermineActiveOrder(Vm.Orders)?.TryCast<ExecuteAbilityOrder>();
                if (a?.Ability != null) return a;
            }
            catch { /* fall back below */ }
            return GameState.AbilityOrders(Vm).FirstOrDefault();
        }
    }

    public AbstractAbilityData Ability => Active?.Ability;
    public string OrderId => Ability?.Identifier ?? HudIds.Real(Vm.UnitOrderIdentifier) ?? Engine.SlotName(InputAction);
    public bool Filling => Ability == null && Vm.UnitOrderIdentifier == "-";
    public bool IsAutoExecuting => Active?.IsAutoExecuting() ?? false;
    public string Icon
    {
        get
        {
            try
            {
                var o = Vm.DetermineActiveOrder(Vm.Orders);
                if (o != null && !string.IsNullOrEmpty(o.Icon)) return o.Icon;
            }
            catch { /* fall back */ }
            return Ability?.Icon;
        }
    }
    public void Hotkey(bool down) => Vm.OnHotKeyPressed(down, false);
}

/// <summary>Wargear / hero ability slot (e.g. the Datasmith's abilities).</summary>
public sealed class WargearButton : IHudButton
{
    public readonly SingleUpgradeSlotItemViewModel Vm;
    public WargearButton(SingleUpgradeSlotItemViewModel vm) { Vm = vm; }
    public IntPtr Ptr => Vm.Pointer;
    public KingArt.UI.ViewModels.BaseInteractableViewModel View => Vm;
    public bool Alive => Vm != null && !Vm.WasCollected;
    public int EntityId => Vm.EntityId;
    public string InputAction => Vm.InputAction;
    public string Map => (Vm.InputAction ?? "").StartsWith("Wargear_", StringComparison.OrdinalIgnoreCase)
        ? "InGameCommandsWargear" : "InGameCommands";
    public string Kind => "wargear";
    public AbstractAbilityData Ability => Vm.IsAbility ? Vm._ability : null;
    public string OrderId => HudIds.Real(Vm.AbilityIdentifier) ?? HudIds.Real(Vm.Identifier) ?? Engine.SlotName(InputAction);
    public bool Filling => (Vm.IsAbility && Vm.AbilityIdentifier == "-") || Vm.Identifier == "-";
    public bool IsAutoExecuting => Vm.IsAutoExecuting;
    public string Icon => !string.IsNullOrEmpty(Vm.AbilityIcon) ? Vm.AbilityIcon : Vm._ability?.Icon ?? Vm.UpgradeData?.Icon;
    public void Hotkey(bool down) => Vm.OnHotKeyPressed(down, false);
}

/// <summary>An ability granted by an upgrade but shown on the command card (e.g. the Datasmith's Repair).</summary>
public sealed class AbilityUpgradeButton : IHudButton
{
    public readonly AbilityUpgradeSlotItemViewModel Vm;
    public AbilityUpgradeButton(AbilityUpgradeSlotItemViewModel vm) { Vm = vm; }
    public IntPtr Ptr => Vm.Pointer;
    public KingArt.UI.ViewModels.BaseInteractableViewModel View => Vm;
    public bool Alive => Vm != null && !Vm.WasCollected;
    public int EntityId => Vm.EntityId;
    public string InputAction => Vm.InputAction;
    public string Map => "InGameCommands";
    public string Kind => "upgrade-ability";
    public AbstractAbilityData Ability => Vm._ability;
    public string OrderId => HudIds.Real(Vm.AbilityIdentifier) ?? HudIds.Real(Vm.Identifier) ?? Engine.SlotName(InputAction);
    public bool Filling => Vm.AbilityIdentifier == "-" || Vm.Identifier == "-";
    /// <summary>The game's own ability actor has the real auto-cast state; the last toggle seen is the fallback.</summary>
    public bool IsAutoExecuting
    {
        get
        {
            if (Ability == null) return false;
            try
            {
                var actor = Vm._abilityActor;
                if (actor != null && !actor.WasCollected) return actor.IsAutoExecuting();
            }
            catch { /* actor gone: use the last toggle seen */ }
            return AutoCastState.Get(EntityId, Ability.Identifier);
        }
    }
    public string Icon => Vm._ability?.Icon ?? Vm.UpgradeData?.Icon;
    public void Hotkey(bool down) => Vm.OnHotKeyPressed(down, false);
}

/// <summary>A unit in a building's production menu: its key can differ per building (a unit override keyed by the
/// building, the produced unit as the order).</summary>
public sealed class ProductionButton : IHudButton
{
    public readonly KingArt.UI.DataBindingItems.InGameHud.ProductionUnitsViewModel Vm;
    public ProductionButton(KingArt.UI.DataBindingItems.InGameHud.ProductionUnitsViewModel vm) { Vm = vm; }
    public IntPtr Ptr => Vm.Pointer;
    public KingArt.UI.ViewModels.BaseInteractableViewModel View => Vm;
    public bool Alive => Vm != null && !Vm.WasCollected;
    public int EntityId => Vm._entityId;
    public string InputAction => Vm._inputAction;
    public string Map => "InGameStructureCommands";
    public string Kind => "production";
    public AbstractAbilityData Ability => null;
    public string OrderId => HudIds.Real(Vm.Identifier) ?? Engine.SlotName(InputAction);
    public bool IsAutoExecuting => false;
    public string Icon => null;
    public void Hotkey(bool down) => Vm.OnHotKeyPressed(down, false);
}

/// <summary>An option of the open wargear (upgrade) menu: its id is the upgrade's, its key buys it. Alive while the
/// menu has its key registered.</summary>
public sealed class UpgradeMenuButton : IHudButton
{
    public readonly KingArt.UI.DataBindingItems.InGameHud.UpgradeItemViewModel Vm;
    public UpgradeMenuButton(KingArt.UI.DataBindingItems.InGameHud.UpgradeItemViewModel vm) { Vm = vm; }
    public IntPtr Ptr => Vm.Pointer;
    public KingArt.UI.ViewModels.BaseInteractableViewModel View => Vm;
    public bool Alive => Vm != null && !Vm.WasCollected && Vm._inputRegistered;
    public int EntityId => Vm._entityId;
    public string InputAction => Vm._inputAction;
    public string Map => "InGameCommandsWargear";
    public string Kind => "upgrade-menu";
    public AbstractAbilityData Ability => null;
    public string OrderId => HudIds.Real(Vm._upgradeIdentifier) ?? Engine.SlotName(InputAction);
    public bool IsAutoExecuting => false;
    public string Icon => null;
    public void Hotkey(bool down) => Vm.OnHotKeyPressed(down, false);
}

/// <summary>A research option button on the HUD command card / research panel.</summary>
public sealed class ResearchButton : IHudButton
{
    public readonly KingArt.UI.DataBindingItems.InGameHud.Research.ResearchItemViewModel Vm;
    public ResearchButton(KingArt.UI.DataBindingItems.InGameHud.Research.ResearchItemViewModel vm) { Vm = vm; }
    public IntPtr Ptr => Vm.Pointer;
    public KingArt.UI.ViewModels.BaseInteractableViewModel View => Vm;
    public bool Alive => Vm != null && !Vm.WasCollected && Vm._inputRegistered;
    public int EntityId => Vm._entityId;
    public string InputAction => Vm._inputAction;
    public string Map => "InGameStructureCommands";
    public string Kind => "research";
    public AbstractAbilityData Ability => null;
    public string OrderId => HudIds.Real(Vm.ResearchIdentifier) ?? HudIds.Real(Vm._researchIdentifier) ?? Engine.SlotName(InputAction);
    public bool IsAutoExecuting => false;
    public string Icon => Vm.HasIcon ? Vm.Icon : (Vm.HasImageIcon ? Vm.ImageIcon : null);
    public void Hotkey(bool down) => Vm.OnHotKeyPressed(down, false);
}
/// <summary>Auto-cast state per squad and ability, learned from every toggle command (mod or HUD click).</summary>
public static class AutoCastState
{
    private static readonly Dictionary<string, bool> State = new();
    public static bool Get(int entityId, string abilityId) => State.TryGetValue($"{entityId}:{abilityId}", out var v) && v;
    public static void Set(int entityId, string abilityId, bool on) => State[$"{entityId}:{abilityId}"] = on;
    public static void Clear() => State.Clear();
}

/// <summary>A HUD button's id while the game is still filling it is empty or "-": no order yet.</summary>
public static class HudIds
{
    public static string Real(string id) => string.IsNullOrEmpty(id) || id == "-" ? null : id;
}
