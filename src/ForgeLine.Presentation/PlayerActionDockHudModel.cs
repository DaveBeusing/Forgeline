using ForgeLine.Combat;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Input;
using ForgeLine.Logistics;

namespace ForgeLine.Presentation;

internal readonly record struct PlayerActionDockItemState(
    bool CanActivate,
    string DisabledReason)
{
    public static PlayerActionDockItemState Enabled =>
        new(
            true,
            string.Empty);

    public static PlayerActionDockItemState Disabled(
        string reason) =>
        new(
            false,
            reason);
}

internal static class PlayerActionDockHudModel
{
    public static bool MatchesSelection(PlayerActionSnapshot? actions, SelectionSet? selection)
    {
        if (selection is null) return true;
        if (actions is null) return false;
        if (actions.Tactical is not { } tactical) return selection.Count == 0;
        if (tactical.SelectedEntities.Count != selection.Count) return false;
        for (int i = 0; i < tactical.SelectedEntities.Count; i++)
            if (!selection.Contains(tactical.SelectedEntities[i])) return false;
        return true;
    }

    public static PlayerActionSnapshot? ResolveActions(PresentationSnapshot? snapshot) =>
        snapshot is not null && snapshot.SessionId.IsSpecified &&
        snapshot.PlayerActions is { } actions && actions.SessionId == snapshot.SessionId &&
        actions.Tick == snapshot.Tick && snapshot.PlayerExperience is not { IsMatchComplete: true }
            ? actions : null;

    /// <summary>What the entry costs, or null if it costs nothing by itself.</summary>
    public static IReadOnlyList<PlayerActionResourceAmount>? ResolveCosts(PlayerActionPanelMode mode, int index, PlayerActionSnapshot? actions) => index < 0 ? null : mode switch
    {
        PlayerActionPanelMode.Construction when index < actions?.Construction.Count => actions.Construction[index].Costs,
        PlayerActionPanelMode.Production when actions?.Production is { } plant && index < plant.QueueRecipes.Count => plant.QueueRecipes[index].Inputs,
        PlayerActionPanelMode.UnitProduction when actions?.UnitProduction is { } factory && index < factory.Units.Count => factory.Units[index].Costs,
        PlayerActionPanelMode.Technology when index < actions?.Technology.Count => actions.Technology[index].Costs,
        _ => null
    };

    public static string ResolveModeLabel(
        PlayerActionPanelMode mode) =>
        mode switch
        {
            PlayerActionPanelMode.Construction =>
                "BUILD",
            PlayerActionPanelMode.Production =>
                "PROCESS",
            PlayerActionPanelMode.UnitProduction =>
                "UNITS",
            PlayerActionPanelMode.Logistics =>
                "LOGISTICS",
            PlayerActionPanelMode.Supply =>
                "SUPPLY",
            PlayerActionPanelMode.Tactical =>
                "COMBAT",
            PlayerActionPanelMode.Technology =>
                "TECH",
            _ =>
                "ACTIONS"
        };

    public static string ResolveModeShortcut(PlayerActionPanelMode mode, GameplayBindingRegistry? bindings = null) =>
        mode == PlayerActionPanelMode.Closed ? string.Empty : (bindings ?? GameplayBindingRegistry.Default).Prompt(ModeAction(mode));
    public static GameplayAction ModeAction(PlayerActionPanelMode mode) => mode switch
    {
        PlayerActionPanelMode.Construction => GameplayAction.Build, PlayerActionPanelMode.Production => GameplayAction.Process,
        PlayerActionPanelMode.UnitProduction => GameplayAction.Units, PlayerActionPanelMode.Logistics => GameplayAction.Logistics,
        PlayerActionPanelMode.Supply => GameplayAction.Supply, PlayerActionPanelMode.Tactical => GameplayAction.Combat,
        _ => GameplayAction.Technology
    };

    public static RtsUiIcon ResolveModeIcon(
        PlayerActionPanelMode mode) =>
        mode switch
        {
            PlayerActionPanelMode.Construction =>
                RtsUiIcon.CommandBuild,
            PlayerActionPanelMode.Production =>
                RtsUiIcon.BuildingProcessing,
            PlayerActionPanelMode.UnitProduction =>
                RtsUiIcon.BuildingFactory,
            PlayerActionPanelMode.Logistics =>
                RtsUiIcon.UnitLogistics,
            PlayerActionPanelMode.Supply =>
                RtsUiIcon.CommandSupply,
            PlayerActionPanelMode.Tactical =>
                RtsUiIcon.CommandAttack,
            PlayerActionPanelMode.Technology =>
                RtsUiIcon.BuildingProcessing,
            _ =>
                RtsUiIcon.CursorSelect
        };

    public static RtsUiIcon ResolveItemIcon(
        PlayerActionPanelMode mode,
        int index,
        PlayerActionSnapshot? actions)
    {
        if (actions is null ||
            index < 0)
        {
            return RtsUiIcon.CursorInvalid;
        }

        switch (mode)
        {
            case PlayerActionPanelMode.Construction:
                return index <
                    actions.Construction.Count
                    ? RtsUiIconCatalog.ResolveBuildingSymbol(
                        actions.Construction[index].BuildingId)
                    : RtsUiIcon.CursorInvalid;

            case PlayerActionPanelMode.Production:
                if (actions.Production is not
                    PlayerProductionFacilityActionReadModel production)
                {
                    return RtsUiIcon.CursorInvalid;
                }

                return index <
                    production.QueueRecipes.Count
                    ? RtsUiIcon.BuildingProcessing
                    : RtsUiIcon.StatusAlert;

            case PlayerActionPanelMode.UnitProduction:
                if (actions.UnitProduction is not
                    PlayerUnitProductionFacilityActionReadModel units)
                {
                    return RtsUiIcon.CursorInvalid;
                }

                if (index < units.Units.Count)
                {
                    return RtsUiIconCatalog.ResolveUnitSymbol(
                        units.Units[index].UnitId);
                }

                return RtsUiIcon.StatusAlert;

            case PlayerActionPanelMode.Logistics:
                return RtsUiIcon.UnitLogistics;

            case PlayerActionPanelMode.Supply:
                return index switch
                {
                    0 =>
                        RtsUiIcon.StatusFuel,
                    1 =>
                        RtsUiIcon.StatusAmmunition,
                    2 =>
                        RtsUiIcon.CommandSupply,
                    8 => RtsUiIcon.CommandStop,
                    9 => RtsUiIcon.CommandHold,
                    10 => RtsUiIcon.CommandAttack,
                    _ =>
                        RtsUiIcon.CursorInvalid
                };

            case PlayerActionPanelMode.Technology:
                if (index >=
                    actions.Technology.Count)
                {
                    return RtsUiIcon.CursorInvalid;
                }

                return actions.Technology[index].Domain switch
                {
                    TechnologyDomain.Industry =>
                        RtsUiIcon.BuildingProcessing,
                    TechnologyDomain.Logistics =>
                        RtsUiIcon.UnitLogistics,
                    TechnologyDomain.Warfare =>
                        RtsUiIcon.UnitArmor,
                    TechnologyDomain.Intelligence =>
                        RtsUiIcon.UnitReconnaissance,
                    _ =>
                        RtsUiIcon.BuildingProcessing
                };

            case PlayerActionPanelMode.Tactical:
                return index switch
                {
                    0 =>
                        RtsUiIcon.CommandAttack,
                    1 =>
                        RtsUiIcon.CommandAttackMove,
                    2 =>
                        RtsUiIcon.CommandStop,
                    3 =>
                        RtsUiIcon.CommandHold,
                    4 =>
                        RtsUiIcon.CommandMove,
                    5 =>
                        RtsUiIcon.UnitArtillery,
                    6 =>
                        RtsUiIcon.CommandCancel,
                    7 =>
                        RtsUiIcon.CommandSupply,
                    33 or 34 or 35 => RtsUiIcon.UnitDrone,
                    36 or 37 => RtsUiIcon.CommandMove,
                    38 or 39 => actions.Tactical is { LauncherRadarCount: > 0 } ? RtsUiIcon.UnitAirDefenceLauncher : RtsUiIcon.UnitJammer,
                    >= 41 and <= 54 => RtsUiIcon.UnitTransportHelicopter,
                    >= 55 and <= 60 => RtsUiIcon.UnitGunship,
                    61 or 62 => RtsUiIcon.CommandAttack,
                    63 or 64 => RtsUiIcon.CommandMove,
                    >= 65 and <= 67 => RtsUiIcon.UnitGroundAttackAircraft,
                    _ =>
                        RtsUiIcon.CursorInvalid
                };

            default:
                return RtsUiIcon.CursorInvalid;
        }
    }

    public static string ResolveItemTitle(
        PlayerActionPanelMode mode,
        int index,
        PlayerActionSnapshot? actions)
    {
        if (actions is null ||
            index < 0)
        {
            return string.Empty;
        }

        switch (mode)
        {
            case PlayerActionPanelMode.Construction:
                return index <
                    actions.Construction.Count
                    ? actions.Construction[index].DisplayName
                    : string.Empty;

            case PlayerActionPanelMode.Production:
                if (actions.Production is not
                    PlayerProductionFacilityActionReadModel production)
                {
                    return string.Empty;
                }

                if (index <
                    production.QueueRecipes.Count)
                {
                    return production.QueueRecipes[index].DisplayName;
                }

                int productionRequestIndex =
                    index -
                    production.QueueRecipes.Count;

                return productionRequestIndex >= 0 &&
                       productionRequestIndex <
                           production.Requests.Count
                    ? production.Requests[
                        productionRequestIndex].DisplayName
                    : string.Empty;

            case PlayerActionPanelMode.UnitProduction:
                if (actions.UnitProduction is not
                    PlayerUnitProductionFacilityActionReadModel units)
                {
                    return string.Empty;
                }

                if (index <
                    units.Units.Count)
                {
                    return units.Units[index].DisplayName;
                }

                int unitRequestIndex =
                    index -
                    units.Units.Count;

                return unitRequestIndex >= 0 &&
                       unitRequestIndex <
                           units.Requests.Count
                    ? units.Requests[
                        unitRequestIndex].DisplayName
                    : string.Empty;

            case PlayerActionPanelMode.Logistics:
                if (actions.BridgeRepairs.Count > 0)
                    return index >= 0 && index < actions.BridgeRepairs.Count ? actions.BridgeRepairs[index].Title : string.Empty;
                if (actions.ConveyorRouting is { } routing)
                    return ConveyorRoutingActionReadModel.Title(index) +
                        ((int)routing.Preference == index ? " (SET)" : "");
                return actions.Logistics is PlayerLogisticsActionReadModel logistics &&
                       index < logistics.ItemCount
                    ? index < logistics.Policies.Count ? logistics.Policies[index].DisplayName
                        : index < logistics.OrderStartIndex
                            ? logistics.Requirements[index - logistics.Policies.Count].Title
                            : logistics.Orders[index - logistics.OrderStartIndex].ResourceName
                    : string.Empty;

            case PlayerActionPanelMode.Supply:
                return index switch
                {
                    0 =>
                        "FUEL THRESHOLD",
                    1 =>
                        "AMMO THRESHOLD",
                    2 =>
                        "REQUEST RESUPPLY",
                    _ =>
                        string.Empty
                };

            case PlayerActionPanelMode.Technology:
                return index <
                    actions.Technology.Count
                    ? actions.Technology[index].DisplayName
                    : string.Empty;

            case PlayerActionPanelMode.Tactical:
                return index switch
                {
                    0 =>
                        "ATTACK",
                    1 =>
                        "ATTACK MOVE",
                    2 =>
                        "STOP",
                    3 =>
                        "HOLD",
                    4 =>
                        "RETREAT",
                    5 =>
                        "FIRE MISSION",
                    6 =>
                        "CANCEL FIRE",
                    7 =>
                        "RECOVERY",
                    8 => "HOLD FIRE",
                    9 => "RETURN FIRE",
                    10 => "FIRE AT WILL",
                    11 => "SUPPRESS AREA",
                    12 => "USE COVER",
                    13 => "HOLD EXACT POSITION",
                    14 => "LAUNCH SMOKE",
                    15 => "RETREAT WITH SMOKE",
                    16 => "SMOKE FIRE MISSION",
                    17 => "ADVANCE FAST",
                    18 => "ADVANCE BALANCED",
                    19 => "ADVANCE CAREFUL",
                    20 => "SMOKE WHEN AIMED AT",
                    21 => "SMOKE ON ORDER ONLY",
                    22 => "BOARD",
                    23 => "UNLOAD HERE",
                    24 => "UNLOAD UNDER SMOKE",
                    25 => "REINFORCE",
                    26 => "PROTECT",
                    27 => "AIR TARGETS ONLY",
                    28 => "HOLD FOR AIR TARGETS",
                    29 => "WEAPON CREWS FIRST",
                    30 => "SPECIALISTS FIRST",
                    31 => "NEAREST TARGET FIRST",
                    32 => "BRING TO",
                    33 => "DRONE: WATCH OR FOLLOW",
                    34 => "DRONE: CIRCLE AN AREA",
                    35 => "DRONE: COME BACK",
                    36 => "FLY LOW",
                    37 => "FLY HIGH",
                    38 => actions.Tactical is not { LauncherRadarCount: > 0 } on ? "JAM RADIO LINKS" : on.LauncherRadarCount == on.JammerCount ? "RADAR ON" : "TRANSMITTERS ON",
                    39 => actions.Tactical is not { LauncherRadarCount: > 0 } off ? "STOP JAMMING" : off.LauncherRadarCount == off.JammerCount ? "RADAR OFF" : "TRANSMITTERS OFF",
                    40 => "HUNT",
                    41 => "LAND HERE",
                    42 => "ROPE DOWN HERE",
                    43 => "PICK UP HERE",
                    44 => "LAND UNDER FIRE",
                    45 => "BREAK OFF UNDER FIRE",
                    >= 46 and <= 49 => AirCargoText.NameOf((CargoLoad)(index - 46)),
                    50 => "FLY ONCE",
                    51 => "KEEP FLYING",
                    52 => "LOAD FIRST",
                    53 => "LOAD AFTER OTHERS",
                    54 => AirCargoText.LimitOf(actions.Tactical?.CargoLimit ?? 0),
                    55 => "CREW CHOOSES THE WEAPON",
                    56 => "MISSILES ONLY",
                    57 => "ROCKETS ONLY",
                    58 => "NOSE GUN ONLY",
                    59 => "ATTACK FROM HOVER",
                    60 => "ATTACK IN RUNS",
                    61 => "AIR STRIKE",
                    62 => "ATTACK ALONG A LINE",
                    63 => "AIR PATROL",
                    64 => "AIR ESCORT",
                    65 => "LOAD BOMBS",
                    66 => "LOAD SMALL BOMBS",
                    67 => "LOAD ROCKETS",
                    _ =>
                        string.Empty
                };

            default:
                return string.Empty;
        }
    }

    public static PlayerActionDockItemState ResolveItemState(
        PlayerActionPanelMode mode,
        int index,
        PlayerActionSnapshot? actions,
        bool requestPending = false)
    {
        if (actions is null ||
            index < 0)
        {
            return PlayerActionDockItemState.Disabled(
                "NO DATA");
        }

        if (requestPending || actions.PendingCommandCount > 0)
            return PlayerActionDockItemState.Disabled("REQUEST PENDING");

        switch (mode)
        {
            case PlayerActionPanelMode.Construction:
                if (index >=
                    actions.Construction.Count)
                {
                    return PlayerActionDockItemState.Disabled(
                        "UNAVAILABLE");
                }

                if (actions.Construction[index].MissingTechnology.Length > 0)
                    return PlayerActionDockItemState.Disabled("TECH REQUIRED");

                return actions.Construction[index]
                    .HasRequiredResources
                    ? PlayerActionDockItemState.Enabled
                    : PlayerActionDockItemState.Disabled(
                        "MISSING MATERIALS");

            case PlayerActionPanelMode.Production:
                if (actions.Production is not
                    PlayerProductionFacilityActionReadModel production)
                {
                    return PlayerActionDockItemState.Disabled(
                        "SELECT PROCESSOR");
                }

                if (index <
                    production.QueueRecipes.Count)
                {
                    return production.QueueRecipes[index].HasInputs
                        ? PlayerActionDockItemState.Enabled
                        : PlayerActionDockItemState.Disabled(
                            "MISSING INPUT");
                }

                return index <
                       production.QueueRecipes.Count +
                       production.Requests.Count
                    ? PlayerActionDockItemState.Enabled
                    : PlayerActionDockItemState.Disabled(
                        "UNAVAILABLE");

            case PlayerActionPanelMode.UnitProduction:
                if (actions.UnitProduction is not
                    PlayerUnitProductionFacilityActionReadModel units)
                {
                    return PlayerActionDockItemState.Disabled(
                        "SELECT FACTORY");
                }

                if (index <
                    units.Units.Count)
                {
                    if (!units.Units[index].TechnologyUnlocked)
                    {
                        return PlayerActionDockItemState.Disabled(
                            "TECH REQUIRED");
                    }

                    return units.Units[index].HasInputs
                        ? PlayerActionDockItemState.Enabled
                        : PlayerActionDockItemState.Disabled(
                            "MISSING INPUT");
                }

                return index <
                       units.Units.Count +
                       units.Requests.Count
                    ? PlayerActionDockItemState.Disabled(
                        "CANCEL ONLY")
                    : PlayerActionDockItemState.Disabled(
                        "UNAVAILABLE");

            case PlayerActionPanelMode.Logistics:
                if (actions.BridgeRepairs.Count > 0)
                    return index >= 0 && index < actions.BridgeRepairs.Count &&
                        actions.BridgeRepairs[index].Failure == BridgeRepairFailure.None
                        ? PlayerActionDockItemState.Enabled
                        : PlayerActionDockItemState.Disabled(index >= 0 && index < actions.BridgeRepairs.Count
                            ? BridgeRepairText.Describe(actions.BridgeRepairs[index].Failure) : "SELECT BRIDGE");
                if (actions.ConveyorRouting is { } routing)
                    return routing.Failure(index) == ConveyorRoutingFailure.None
                        ? PlayerActionDockItemState.Enabled
                        : PlayerActionDockItemState.Disabled(ConveyorRoutingPolicy.Describe(routing.Failure(index)));
                return actions.Logistics is PlayerLogisticsActionReadModel logistics &&
                       index < logistics.ItemCount
                    ? index < logistics.Policies.Count &&
                        !logistics.Policies[index].HasPolicy &&
                        logistics.InventoryCapacity > 0 &&
                        logistics.InventoryCapacity < LogisticsQuantityEditor.Minimum
                        ? PlayerActionDockItemState.Disabled("CAPACITY BELOW 50")
                        : index < logistics.OrderStartIndex ? PlayerActionDockItemState.Enabled :
                        PlayerActionDockItemState.Disabled("READ ONLY")
                    : PlayerActionDockItemState.Disabled("SELECT LOGISTICS");

            case PlayerActionPanelMode.Supply:
                if (actions.Supply is { IsStaticProvider: true }) return PlayerActionDockItemState.Disabled("USE LOGISTICS FOR STOCK");
                return actions.Supply.HasValue &&
                       index < 3
                    ? PlayerActionDockItemState.Enabled
                    : PlayerActionDockItemState.Disabled(
                        "SELECT SUPPLY UNIT");

            case PlayerActionPanelMode.Tactical:
                return ResolveTacticalItemState(
                    index,
                    actions.Tactical);

            case PlayerActionPanelMode.Technology:
                if (index >=
                    actions.Technology.Count)
                {
                    return PlayerActionDockItemState.Disabled(
                        "UNAVAILABLE");
                }

                PlayerTechnologyActionReadModel technology =
                    actions.Technology[index];

                return technology.State switch
                {
                    PlayerTechnologyState.Available =>
                        PlayerActionDockItemState.Enabled,
                    PlayerTechnologyState.Completed =>
                        PlayerActionDockItemState.Disabled(
                            "COMPLETED"),
                    PlayerTechnologyState.Researching =>
                        PlayerActionDockItemState.Disabled(
                            "RESEARCHING"),
                    _ =>
                        PlayerActionDockItemState.Disabled(
                            ResolveTechnologyBlockLabel(
                                technology.BlockReason))
                };

            default:
                return PlayerActionDockItemState.Disabled(
                    "CLOSED");
        }
    }

    public static bool CanUseControl(
        PlayerActionDockControlKind control,
        PlayerActionPanelMode mode,
        int index,
        in PlayerActionPanelView panel,
        PlayerActionSnapshot? actions) =>
        actions is not null && actions.PendingCommandCount == 0 &&
        !(panel.ContextualPending && panel.ContextualActivationTick == actions.Tick &&
          panel.ContextualSessionId == actions.SessionId) &&
        !(mode == PlayerActionPanelMode.Logistics && (actions.ConveyorRouting is not null || actions.BridgeRepairs.Count > 0) &&
          control != PlayerActionDockControlKind.Activate) &&
        !(mode == PlayerActionPanelMode.Logistics && actions.Logistics is { } orders &&
          index >= orders.OrderStartIndex) &&
        control switch
        {
            PlayerActionDockControlKind.Activate =>
                ResolveItemState(
                    mode,
                    index,
                    actions).CanActivate,
            PlayerActionDockControlKind.Cancel =>
                CanCancel(
                    mode,
                    index,
                    actions),
            PlayerActionDockControlKind.CyclePrimary =>
                CanCyclePrimary(
                    mode,
                    actions),
            PlayerActionDockControlKind.CycleSecondary =>
                CanCycleSecondary(
                    mode,
                    actions),
            PlayerActionDockControlKind.DecreaseMinimum or PlayerActionDockControlKind.IncreaseMinimum or
            PlayerActionDockControlKind.DecreaseMaximum or PlayerActionDockControlKind.IncreaseMaximum =>
                mode == PlayerActionPanelMode.Logistics && actions.Logistics is { IsCommandCore: true } coreStock &&
                index >= 0 && index < coreStock.Policies.Count &&
                DecideBandAdjustment(panel, coreStock, control).Allowed,
            PlayerActionDockControlKind.Decrease or
            PlayerActionDockControlKind.Increase =>
                CanAdjust(
                    mode,
                    index,
                    panel,
                    actions,
                    control == PlayerActionDockControlKind.Increase ? 1 : -1),
            _ =>
                false
        };

    public static string ResolvePrimaryActionLabel(PlayerActionPanelMode mode, int index, PlayerActionSnapshot? actions) =>
        mode switch
        {
            PlayerActionPanelMode.Construction => "PLACE",
            PlayerActionPanelMode.Production when actions?.Production is { } production && index >= production.QueueRecipes.Count &&
                index - production.QueueRecipes.Count < production.Requests.Count =>
                production.Requests[index - production.QueueRecipes.Count].Paused ? "RESUME" : "PAUSE",
            PlayerActionPanelMode.Production or PlayerActionPanelMode.UnitProduction => "QUEUE",
            PlayerActionPanelMode.Logistics when actions?.Logistics is { } logistics && index >= logistics.OrderStartIndex => "VIEW ORDER",
            PlayerActionPanelMode.Logistics when actions?.Logistics is { } logistics && index >= logistics.Policies.Count => "USE INPUTS",
            PlayerActionPanelMode.Logistics when actions?.BridgeRepairs.Count > 0 => "REPAIR / RESUME",
            PlayerActionPanelMode.Logistics when actions?.ConveyorRouting is not null => "APPLY ROUTING",
            PlayerActionPanelMode.Logistics when actions?.Logistics is { IsCommandCore: true } => "EDIT STOCK",
            PlayerActionPanelMode.Logistics => "APPLY POLICY",
            PlayerActionPanelMode.Supply => index < 2 ? "APPLY AUTO" : "REQUEST SUPPLY",
            PlayerActionPanelMode.Technology => "START RESEARCH",
            PlayerActionPanelMode.Tactical => ResolveItemTitle(mode, index, actions),
            _ => "ACT"
        };

    public static bool CanCancel(
        PlayerActionPanelMode mode,
        int index,
        PlayerActionSnapshot? actions,
        int direction = 0)
    {
        if (actions is null ||
            index < 0)
        {
            return false;
        }

        if (mode ==
                PlayerActionPanelMode.Production &&
            actions.Production is
                PlayerProductionFacilityActionReadModel production)
        {
            int requestIndex =
                index -
                production.QueueRecipes.Count;

            return !production.IsAutomatic && requestIndex >= 0 &&
                   requestIndex <
                       production.Requests.Count;
        }

        if (mode ==
                PlayerActionPanelMode.UnitProduction &&
            actions.UnitProduction is
                PlayerUnitProductionFacilityActionReadModel units)
        {
            int requestIndex =
                index -
                units.Units.Count;

            return requestIndex >= 0 &&
                   requestIndex <
                       units.Requests.Count;
        }

        if (mode ==
                PlayerActionPanelMode.Technology &&
            index < actions.Technology.Count)
        {
            return actions.Technology[index].CanCancel;
        }

        return mode ==
                   PlayerActionPanelMode.Logistics &&
               actions.Logistics is
                   PlayerLogisticsActionReadModel logistics &&
               (index == 0 && logistics.SelectedConvoy.HasValue ||
                index < logistics.Policies.Count &&
                logistics.Policies[index].HasPolicy);
    }

    public static bool CanCyclePrimary(
        PlayerActionPanelMode mode,
        PlayerActionSnapshot? actions) =>
        mode switch
        {
            PlayerActionPanelMode.Production =>
                actions?.Production is { IsAutomatic: false },
            PlayerActionPanelMode.UnitProduction =>
                actions?.UnitProduction is not null,
            PlayerActionPanelMode.Logistics =>
                actions?.Logistics is not null,
            PlayerActionPanelMode.Supply =>
                actions?.Supply is { IsStaticProvider: false },
            _ =>
                false
        };

    public static bool CanCycleSecondary(
        PlayerActionPanelMode mode,
        PlayerActionSnapshot? actions) =>
        mode switch
        {
            PlayerActionPanelMode.Production =>
                actions?.Production is { IsAutomatic: false },
            PlayerActionPanelMode.Logistics =>
                actions?.Logistics is not null,
            PlayerActionPanelMode.Supply =>
                actions?.Supply is { IsStaticProvider: false },
            _ =>
                false
        };

    public static bool CanAdjust(
        PlayerActionPanelMode mode,
        int index,
        in PlayerActionPanelView panel,
        PlayerActionSnapshot? actions,
        int direction = 0)
    {
        if (actions is null ||
            index < 0)
        {
            return false;
        }

        if (mode ==
                PlayerActionPanelMode.Production &&
            panel.ProductionMode ==
                ProductionRequestMode.DesiredStock &&
            actions.Production is
                PlayerProductionFacilityActionReadModel production &&
            index <
                production.QueueRecipes.Count)
        {
            return production.QueueRecipes[index]
                .Outputs.Count >
                0;
        }

        if (mode == PlayerActionPanelMode.Logistics &&
            actions.Logistics is PlayerLogisticsActionReadModel logistics)
        {
            if (index >= logistics.Policies.Count && index < logistics.OrderStartIndex)
                return direction == 0 || (direction > 0 ? panel.LogisticsSteps < 100 : panel.LogisticsSteps > 1);
            if (index < 0 || index >= logistics.Policies.Count) return false;
            if (direction == 0) return true;
            return DecideStockAdjustment(panel, logistics, direction).Allowed;
        }

        return mode ==
                   PlayerActionPanelMode.Supply &&
               actions.Supply is { IsStaticProvider: false } &&
               index <= 1;
    }

    internal static (double Next, bool Allowed, string Reason) DecideStockAdjustment(
        in PlayerActionPanelView panel, PlayerLogisticsActionReadModel logistics, int direction)
    {
        return logistics.IsCommandCore
            ? LogisticsQuantityEditor.DecideBand(panel.StockThresholdField, panel.StockMinimum, panel.StockMaximum, logistics.InventoryCapacity, direction)
            : LogisticsQuantityEditor.DecideField(panel.StockThresholdField, panel.StockMinimum, panel.StockTarget,
                panel.StockMaximum, logistics.InventoryCapacity, direction);
    }

    internal static (double Next, bool Allowed, string Reason) DecideBandAdjustment(
        in PlayerActionPanelView panel, PlayerLogisticsActionReadModel logistics, PlayerActionDockControlKind control) =>
        LogisticsQuantityEditor.DecideBand(
            control is PlayerActionDockControlKind.DecreaseMinimum or PlayerActionDockControlKind.IncreaseMinimum
                ? PlayerStockThresholdField.Minimum : PlayerStockThresholdField.Maximum,
            panel.StockMinimum, panel.StockMaximum, logistics.InventoryCapacity,
            control is PlayerActionDockControlKind.IncreaseMinimum or PlayerActionDockControlKind.IncreaseMaximum ? 1 : -1);

    public static string ResolveFooterLabel(
        PlayerActionDockControlKind control,
        PlayerActionPanelMode mode) =>
        control switch
        {
            PlayerActionDockControlKind.DecreaseMinimum => "MIN -",
            PlayerActionDockControlKind.IncreaseMinimum => "MIN +",
            PlayerActionDockControlKind.DecreaseMaximum => "MAX -",
            PlayerActionDockControlKind.IncreaseMaximum => "MAX +",
            PlayerActionDockControlKind.Activate =>
                mode ==
                    PlayerActionPanelMode.Technology
                    ? "START"
                    : "ACT",
            PlayerActionDockControlKind.Cancel =>
                "CANCEL",
            PlayerActionDockControlKind.CyclePrimary =>
                mode switch
                {
                    PlayerActionPanelMode.Production or
                    PlayerActionPanelMode.UnitProduction =>
                        "PRIOR",
                    PlayerActionPanelMode.Logistics =>
                        "PRIOR",
                    PlayerActionPanelMode.Supply =>
                        "PRIOR",
                    _ =>
                        string.Empty
                },
            PlayerActionDockControlKind.CycleSecondary =>
                mode switch
                {
                    PlayerActionPanelMode.Production =>
                        "MODE",
                    PlayerActionPanelMode.Logistics =>
                        "FIELD",
                    PlayerActionPanelMode.Supply =>
                        "AUTO",
                    _ =>
                        string.Empty
                },
            PlayerActionDockControlKind.Decrease =>
                "-",
            PlayerActionDockControlKind.Increase =>
                "+",
            _ =>
                string.Empty
        };

    public static string ResolveTechnologyBlockLabel(
        TechnologyResearchBlockReason reason) =>
        reason switch
        {
            TechnologyResearchBlockReason.None =>
                "READY",
            TechnologyResearchBlockReason.InvalidTechnology =>
                "INVALID",
            TechnologyResearchBlockReason.AlreadyCompleted =>
                "COMPLETED",
            TechnologyResearchBlockReason.UnmetPrerequisite =>
                "PREREQUISITE",
            TechnologyResearchBlockReason.MissingFacility =>
                "NO FACILITY",
            TechnologyResearchBlockReason.MissingInventory =>
                "NO INVENTORY",
            TechnologyResearchBlockReason.MissingMaterials =>
                "MATERIALS",
            TechnologyResearchBlockReason.InsufficientPower =>
                "NO POWER",
            TechnologyResearchBlockReason.ResearchInProgress =>
                "RESEARCH ACTIVE",
            _ =>
                "BLOCKED"
        };

    public static string ResolveTechnologyDomainLabel(
        TechnologyDomain domain) =>
        domain switch
        {
            TechnologyDomain.Industry =>
                "INDUSTRY",
            TechnologyDomain.Logistics =>
                "LOGISTICS",
            TechnologyDomain.Warfare =>
                "WARFARE",
            TechnologyDomain.Intelligence =>
                "INTEL",
            _ =>
                "TECH"
        };

    public static string ResolveTechnologyPhaseLabel(
        TechnologyPhase phase) =>
        phase switch
        {
            TechnologyPhase.Bootstrap =>
                "T0",
            TechnologyPhase.IndustrialFoundation =>
                "T1",
            TechnologyPhase.MechanizedWarfare =>
                "T2",
            TechnologyPhase.IntegratedWarfare =>
                "T3",
            TechnologyPhase.StrategicWarfare =>
                "T4",
            TechnologyPhase.IndustrialSupremacy =>
                "T5",
            _ =>
                "T?"
        };

    public static string ResolvePlacementFailureLabel(
        BuildingPlacementFailureReason failure) =>
        failure switch
        {
            BuildingPlacementFailureReason.None =>
                "VALID",
            BuildingPlacementFailureReason.UnknownBuilding =>
                "UNKNOWN BUILDING",
            BuildingPlacementFailureReason.TerrainUnavailable =>
                "NO TERRAIN",
            BuildingPlacementFailureReason.OutsideWorldBounds =>
                "OUT OF BOUNDS",
            BuildingPlacementFailureReason.SlopeTooSteep =>
                "SLOPE",
            BuildingPlacementFailureReason.Obstructed =>
                "OBSTRUCTED",
            BuildingPlacementFailureReason.OutsideBuildableArea =>
                "NO BUILD AREA",
            BuildingPlacementFailureReason.ResourceDepositRequired =>
                "DEPOSIT REQUIRED",
            BuildingPlacementFailureReason.LoadingCorridorUnavailable =>
                "LOADING LANE BLOCKED",
            BuildingPlacementFailureReason.GridAlignmentRequired =>
                "OFF GRID",
            BuildingPlacementFailureReason.ServiceLaneUnavailable =>
                "TOO CLOSE TO A BUILDING",
            BuildingPlacementFailureReason.FortificationLimitReached =>
                "FIELD DEFENCE LIMIT REACHED",
            BuildingPlacementFailureReason.TroopsRequired =>
                "OWN TROOPS REQUIRED NEARBY",
            BuildingPlacementFailureReason.GroundNotLevel =>
                "GROUND NOT LEVEL",
            BuildingPlacementFailureReason.TooFarFromBase =>
                "TOO FAR FROM THE COMMAND CORE",
            BuildingPlacementFailureReason.NoRoomToFly =>
                "NO ROOM FOR THE APPROACH",
            BuildingPlacementFailureReason.TechnologyRequired =>
                "TECH REQUIRED",
            _ =>
                "INVALID"
        };

    public static string ResolveFeedbackStateLabel(
        PlayerCommandFeedbackState state) =>
        state switch
        {
            PlayerCommandFeedbackState.Accepted =>
                "OK",
            PlayerCommandFeedbackState.Partial =>
                "PART",
            PlayerCommandFeedbackState.Rejected =>
                "FAIL",
            _ =>
                "NONE"
        };

    public static string ResolveCommandFeedbackReason(
        in PlayerCommandFeedback feedback)
    {
        if (feedback.BridgeFailure != BridgeRepairFailure.None)
            return BridgeRepairText.Describe(feedback.BridgeFailure);
        if (feedback.RoutingFailure != ConveyorRoutingFailure.None)
            return ConveyorRoutingPolicy.Describe(feedback.RoutingFailure);
        if (feedback.PlacementFailure !=
            BuildingPlacementFailureReason.None)
        {
            return ResolvePlacementFailureLabel(
                feedback.PlacementFailure);
        }

        if (feedback.BuildRejection !=
            BuildCommandRejectionReason.None)
        {
            return feedback.BuildRejection switch
            {
                BuildCommandRejectionReason.UnknownBuilding =>
                    "UNKNOWN BUILDING",
                BuildCommandRejectionReason.InvalidSourceInventory =>
                    "INVALID SOURCE",
                BuildCommandRejectionReason.SourceInventoryOwnershipMismatch =>
                    "SOURCE OWNER",
                BuildCommandRejectionReason.InsufficientResources =>
                    "NO MATERIALS",
                BuildCommandRejectionReason.PlacementInvalid =>
                    "PLACEMENT",
                _ =>
                    "BUILD REJECTED"
            };
        }

        if (feedback.ActionFailure !=
            PlayerLogisticsActionFailureReason.None)
        {
            return feedback.ActionFailure switch
            {
                PlayerLogisticsActionFailureReason.InvalidTarget =>
                    "INVALID TARGET",
                PlayerLogisticsActionFailureReason.ForeignOwnership =>
                    "FOREIGN TARGET",
                PlayerLogisticsActionFailureReason.UnsupportedTarget =>
                    "UNSUPPORTED",
                PlayerLogisticsActionFailureReason.MissingPolicy =>
                    "NO POLICY",
                PlayerLogisticsActionFailureReason.InvalidThresholds =>
                    "THRESHOLDS",
                PlayerLogisticsActionFailureReason.ResupplyUnavailable =>
                    "NO RESUPPLY",
                PlayerLogisticsActionFailureReason.InvalidPriority =>
                    "INVALID PRIORITY",
                PlayerLogisticsActionFailureReason.ConvoyIneligible =>
                    "CONVOY INELIGIBLE",
                _ =>
                    "ACTION REJECTED"
            };
        }

        if (feedback.TacticalFailure !=
            PlayerTacticalActionFailureReason.None)
        {
            return feedback.TacticalFailure switch
            {
                PlayerTacticalActionFailureReason.NoEligibleUnits =>
                    "NO UNITS",
                PlayerTacticalActionFailureReason.TargetUnavailable =>
                    "NO TARGET",
                PlayerTacticalActionFailureReason.TargetNotIdentified =>
                    "TARGET UNKNOWN",
                PlayerTacticalActionFailureReason.FriendlyTarget =>
                    "FRIENDLY TARGET",
                PlayerTacticalActionFailureReason.TargetNotTargetable =>
                    "NOT TARGETABLE",
                PlayerTacticalActionFailureReason.UnsupportedTargetClass =>
                    "NO WEAPON",
                PlayerTacticalActionFailureReason.NoEligibleArtillery =>
                    "NO ARTILLERY",
                PlayerTacticalActionFailureReason.ArtilleryTargetUnavailable =>
                    "NO ARTY TARGET",
                PlayerTacticalActionFailureReason.ArtilleryOutOfRange =>
                    "OUT OF RANGE",
                PlayerTacticalActionFailureReason.NoRecoveryProvider =>
                    "NO RECOVERY",
                PlayerTacticalActionFailureReason.NoSuppressiveWeapon =>
                    "NO SUPPRESSIVE WEAPON",
                PlayerTacticalActionFailureReason.NoSmoke =>
                    "NO SMOKE CHARGES",
                _ =>
                    "TACTICAL REJECTED"
            };
        }

        return string.Empty;
    }

    public static string ResolveProductionStatusLabel(
        ProductionStatus status) =>
        status switch
        {
            ProductionStatus.Idle =>
                "IDLE",
            ProductionStatus.Running =>
                "RUNNING",
            ProductionStatus.NoInput =>
                "NO INPUT",
            ProductionStatus.OutputFull =>
                "OUTPUT FULL",
            ProductionStatus.NoPower =>
                "NO POWER",
            ProductionStatus.Paused =>
                "PAUSED",
            _ =>
                "BLOCKED"
        };

    public static string ResolveUnitProductionStatusLabel(
        UnitProductionStatus status) =>
        status switch
        {
            UnitProductionStatus.Idle =>
                "IDLE",
            UnitProductionStatus.Running =>
                "RUNNING",
            UnitProductionStatus.NoInput =>
                "NO INPUT",
            UnitProductionStatus.NoPower =>
                "NO POWER",
            UnitProductionStatus.Paused =>
                "PAUSED",
            UnitProductionStatus.OutputBlocked =>
                "EXIT BLOCKED",
            _ =>
                "BLOCKED"
        };

    public static string ResolveDistributionStateLabel(
        PlayerDistributionActionState state) =>
        state switch
        {
            PlayerDistributionActionState.Pending =>
                "PENDING",
            PlayerDistributionActionState.Assigned =>
                "ASSIGNED",
            PlayerDistributionActionState.Loading =>
                "LOADING",
            PlayerDistributionActionState.Traveling =>
                "TRAVELING",
            PlayerDistributionActionState.Unloading =>
                "UNLOADING",
            PlayerDistributionActionState.Waiting =>
                "WAITING",
            PlayerDistributionActionState.Failed =>
                "FAILED",
            _ =>
                "IDLE"
        };

    public static string ResolveCargoStateLabel(
        CargoTransportLifecycleState state) =>
        state switch
        {
            CargoTransportLifecycleState.Idle =>
                "IDLE",
            CargoTransportLifecycleState.ToOrigin =>
                "TO ORIGIN",
            CargoTransportLifecycleState.Loading =>
                "LOADING",
            CargoTransportLifecycleState.ToDestination =>
                "TRAVELING",
            CargoTransportLifecycleState.Unloading =>
                "UNLOADING",
            CargoTransportLifecycleState.Waiting =>
                "WAITING",
            CargoTransportLifecycleState.Failed =>
                "FAILED",
            _ =>
                "CARGO"
        };

    public static string ResolveSupplyProviderStateLabel(
        PlayerSupplyProviderState state) =>
        state switch
        {
            PlayerSupplyProviderState.Available =>
                "AVAILABLE",
            PlayerSupplyProviderState.Assigned =>
                "ASSIGNED",
            PlayerSupplyProviderState.Traveling =>
                "TRAVELING",
            PlayerSupplyProviderState.Transferring =>
                "TRANSFER",
            PlayerSupplyProviderState.Empty =>
                "EMPTY",
            PlayerSupplyProviderState.Blocked =>
                "BLOCKED",
            _ =>
                "NONE"
        };

    public static string ResolveProductionBlockLabel(
        ProductionBlockReason reason) =>
        reason switch
        {
            ProductionBlockReason.None =>
                string.Empty,
            ProductionBlockReason.NoInput =>
                "NO INPUT",
            ProductionBlockReason.OutputFull =>
                "OUTPUT FULL",
            ProductionBlockReason.NoPower =>
                "NO POWER",
            ProductionBlockReason.Paused =>
                "PAUSED",
            ProductionBlockReason.DesiredStockReached =>
                "TARGET REACHED",
            ProductionBlockReason.UnsupportedRecipe =>
                "UNSUPPORTED",
            ProductionBlockReason.InvalidInventory =>
                "INVENTORY",
            _ =>
                "BLOCKED"
        };

    public static string ResolveUnitProductionBlockLabel(
        UnitProductionBlockReason reason) =>
        reason switch
        {
            UnitProductionBlockReason.None =>
                string.Empty,
            UnitProductionBlockReason.NoInput =>
                "NO INPUT",
            UnitProductionBlockReason.NoPower =>
                "NO POWER",
            UnitProductionBlockReason.Paused =>
                "PAUSED",
            UnitProductionBlockReason.UnsupportedUnit =>
                "UNSUPPORTED",
            UnitProductionBlockReason.InvalidFacility =>
                "INVALID FACILITY",
            UnitProductionBlockReason.OutputBlocked =>
                "EXIT BLOCKED",
            _ =>
                "BLOCKED"
        };

    public static string ResolveTransportFailureLabel(
        LogisticsTransportRequestFailureReason reason) =>
        reason switch
        {
            LogisticsTransportRequestFailureReason.None =>
                string.Empty,
            LogisticsTransportRequestFailureReason.DestinationUnavailable =>
                "DEST UNAVAILABLE",
            LogisticsTransportRequestFailureReason.NoSourceSurplus =>
                "NO SOURCE STOCK",
            LogisticsTransportRequestFailureReason.NoRoute =>
                "NO ROUTE",
            LogisticsTransportRequestFailureReason.NoTruckAvailable =>
                "NO TRUCK",
            LogisticsTransportRequestFailureReason.NoDriveFuel =>
                "NO DRIVE FUEL",
            LogisticsTransportRequestFailureReason.ReservationFailed =>
                "RESERVATION",
            LogisticsTransportRequestFailureReason.AssignmentFailed =>
                "ASSIGNMENT",
            LogisticsTransportRequestFailureReason.TransportFailed =>
                "TRANSPORT",
            LogisticsTransportRequestFailureReason.RetryLimitReached =>
                "RETRY LIMIT",
            LogisticsTransportRequestFailureReason.CapacitySaturated =>
                "CAPACITY",
            LogisticsTransportRequestFailureReason.DestinationFull =>
                "DEST FULL",
            _ =>
                "DISTRIBUTION"
        };

    public static string ResolveBottleneckLabel(
        LogisticsBottleneckReason reason) =>
        reason switch
        {
            LogisticsBottleneckReason.None =>
                string.Empty,
            LogisticsBottleneckReason.InsufficientSourceStock =>
                "SOURCE STOCK",
            LogisticsBottleneckReason.InsufficientTruckCapacity =>
                "TRUCK CAPACITY",
            LogisticsBottleneckReason.SaturatedLinkOrHub =>
                "LINK SATURATED",
            LogisticsBottleneckReason.DisconnectedRoute =>
                "NO ROUTE",
            LogisticsBottleneckReason.DestinationFull =>
                "DEST FULL",
            LogisticsBottleneckReason.DestinationUnavailable =>
                "DEST UNAVAILABLE",
            LogisticsBottleneckReason.TransportFailure =>
                "TRANSPORT",
            _ =>
                "BOTTLENECK"
        };

    public static string ResolveCargoWaitLabel(
        CargoTransportWaitReason reason) =>
        reason switch
        {
            CargoTransportWaitReason.None =>
                string.Empty,
            CargoTransportWaitReason.OriginUnavailable =>
                "ORIGIN UNAVAILABLE",
            CargoTransportWaitReason.OriginResourceUnavailable =>
                "SOURCE EMPTY",
            CargoTransportWaitReason.RouteUnavailable =>
                "NO ROUTE",
            CargoTransportWaitReason.RouteInvalidated =>
                "ROUTE INVALID",
            CargoTransportWaitReason.DestinationUnavailable =>
                "DEST UNAVAILABLE",
            CargoTransportWaitReason.DestinationCapacity =>
                "DEST FULL",
            _ =>
                "WAITING"
        };

    public static string ResolveCargoFailureLabel(
        CargoTransportFailureReason reason) =>
        reason switch
        {
            CargoTransportFailureReason.None =>
                string.Empty,
            CargoTransportFailureReason.InvalidTransport =>
                "INVALID TRUCK",
            CargoTransportFailureReason.InvalidOrigin =>
                "INVALID ORIGIN",
            CargoTransportFailureReason.InvalidDestination =>
                "INVALID DEST",
            CargoTransportFailureReason.InvalidRouteAnchor =>
                "ROUTE ANCHOR",
            CargoTransportFailureReason.CargoInventoryUnavailable =>
                "CARGO INVENTORY",
            CargoTransportFailureReason.SourceInventoryUnavailable =>
                "SOURCE INVENTORY",
            CargoTransportFailureReason.DestinationInventoryUnavailable =>
                "DEST INVENTORY",
            CargoTransportFailureReason.CargoCapacityInsufficient =>
                "NO CAPACITY",
            CargoTransportFailureReason.TransferFailed =>
                "TRANSFER",
            CargoTransportFailureReason.NavigationFailed =>
                "NAVIGATION",
            _ =>
                "TRANSPORT"
        };

    public static string ResolvePriorityLabel(
        ProductionPriority priority) =>
        priority switch
        {
            ProductionPriority.High =>
                "HIGH",
            ProductionPriority.Low =>
                "LOW",
            _ =>
                "NORMAL"
        };

    public static string ResolveCargoConvoyStatusLabel(
        CargoConvoyStatus status) => status switch
        {
            CargoConvoyStatus.Rendezvous => "RENDEZVOUS",
            CargoConvoyStatus.Holding => "HOLDING",
            CargoConvoyStatus.Moving => "MOVING",
            CargoConvoyStatus.Disrupted => "DISRUPTED",
            CargoConvoyStatus.Dissolved => "DISSOLVED",
            _ => "UNAVAILABLE"
        };

    public static string ResolveLogisticsPriorityLabel(
        LogisticsStockPriority priority) =>
        priority switch
        {
            LogisticsStockPriority.Critical =>
                "CRITICAL",
            LogisticsStockPriority.High =>
                "HIGH",
            LogisticsStockPriority.Low =>
                "LOW",
            _ =>
                "NORMAL"
        };

    public static string ResolveSupplyPriorityLabel(
        BattlefieldSupplyPriority priority) =>
        priority switch
        {
            BattlefieldSupplyPriority.Critical =>
                "CRITICAL",
            BattlefieldSupplyPriority.High =>
                "HIGH",
            BattlefieldSupplyPriority.Low =>
                "LOW",
            _ =>
                "NORMAL"
        };

    public static string ResolveProductionModeLabel(
        ProductionRequestMode mode) =>
        mode switch
        {
            ProductionRequestMode.Repeat =>
                "REPEAT",
            ProductionRequestMode.DesiredStock =>
                "STOCK",
            _ =>
                "ONCE"
        };

    private static PlayerActionDockItemState ResolveTacticalItemState(
        int index,
        PlayerTacticalActionReadModel? tactical)
    {
        if (tactical is null)
        {
            return PlayerActionDockItemState.Disabled(
                "SELECT UNITS");
        }

        if (index < 0 ||
            index >= PlayerActionDockInteractionLayout.TacticalItemCount)
        {
            return PlayerActionDockItemState.Disabled(
                "UNAVAILABLE");
        }

        if (tactical.CombatEligibleCount <= 0)
        {
            return PlayerActionDockItemState.Disabled(
                "NO ELIGIBLE UNITS");
        }

        if (index is 8 or 9 or 10 or 12 or 13 or 17 or 18 or 19 or 20 or 21 or 27 or 28 or 29 or 30 or 31 && tactical.RequestedSelectionCount > 1024)
            return PlayerActionDockItemState.Disabled("SELECTION LIMIT 1024");

        if (index is 8 or 9 or 10 && tactical.FirePolicyEligibleCount == 0)
            return PlayerActionDockItemState.Disabled("NO ARMED UNITS");

        if (index is 29 or 30 or 31)
        {
            if (tactical.TargetChoiceCount == 0) return PlayerActionDockItemState.Disabled("NO MARKSMEN");
            if (tactical.CommonTargetChoice == (TargetChoice)(index - 29)) return PlayerActionDockItemState.Disabled("ALREADY SET");
        }

        if (index is 27 or 28 && tactical.AirDefenceCount == 0)
            return PlayerActionDockItemState.Disabled("NO AIR DEFENCE WEAPON");

        if (index == 11 && tactical.SuppressiveCount == 0)
            return PlayerActionDockItemState.Disabled("NO SUPPRESSIVE WEAPON");

        if (index is 12 or 13 && tactical.CoverEligibleCount == 0 || index is 17 or 18 or 19 && tactical.CoverEligibleCount + tactical.SelfActingVehicleCount == 0)
            return PlayerActionDockItemState.Disabled("NO INFANTRY");

        if (index == 22 && tactical.BoardingCount == 0)
            return PlayerActionDockItemState.Disabled(tactical.CoverEligibleCount == 0 ? "NO INFANTRY" : "NO FREE PLACE NEARBY");

        if (index == 32 && tactical.RidingCount == 0)
            return PlayerActionDockItemState.Disabled(tactical.CoverEligibleCount == 0 ? "NO INFANTRY" : "NO FREE TRUCK NEARBY");

        if (index == 40 && tactical.HunterCount == 0)
            return PlayerActionDockItemState.Disabled("NO LIGHT TANK");

        if (index is >= 41 and <= 54 && tactical.LifterCount == 0)
            return PlayerActionDockItemState.Disabled("NO TRANSPORT HELICOPTER");

        if (index is >= 55 and <= 60 && tactical.Gunships.All == 0)
            return PlayerActionDockItemState.Disabled("NO GUNSHIP");

        if (index is >= 61 and <= 64 && tactical.AircraftCount == 0)
            return PlayerActionDockItemState.Disabled("NO AIRCRAFT");

        if (index is >= 65 and <= 67 && tactical.AircraftLoads.All == 0)
            return PlayerActionDockItemState.Disabled("NO GROUND-ATTACK AIRCRAFT");

        if (index == 42 && tactical.LoadedLifterCount == 0)
            return PlayerActionDockItemState.Disabled("NOBODY INSIDE");

        if (index == 43 && tactical.RoomyLifterCount == 0)
            return PlayerActionDockItemState.Disabled("ALL PLACES TAKEN");

        if (index == 44 && tactical.PressingLifterCount == tactical.LifterCount || index == 45 && tactical.PressingLifterCount == 0)
            return PlayerActionDockItemState.Disabled("ALREADY SET");

        if (index is >= 46 and <= 49 && tactical.EmptyLifterCount == 0)
            return PlayerActionDockItemState.Disabled("SQUADS INSIDE");

        if (tactical.LifterCount > 0 && index is >= 50 and <= 53 && tactical.EligibleCount(index) == 0)
            return PlayerActionDockItemState.Disabled("ALREADY SET");

        if (index is >= 55 and <= 60 or >= 65 and <= 67 && tactical.EligibleCount(index) == 0)
            return PlayerActionDockItemState.Disabled("ALREADY SET");

        if (index is 23 or 24 && tactical.CarrierCount == 0)
            return PlayerActionDockItemState.Disabled("NOBODY INSIDE");

        if (index == 24 && tactical.SmokeReadyCount == 0)
            return PlayerActionDockItemState.Disabled("SMOKE EMPTY / RESUPPLY");

        if (index == 25 && tactical.ReinforceableCount == 0)
            return PlayerActionDockItemState.Disabled(tactical.CoverEligibleCount == 0 ? "NO INFANTRY" : tactical.HurtInfantryCount == 0 ? "NO LOSSES" : "NEEDS AID STATION, BARRACKS OR IFV");

        if (index is >= 33 and <= 35 && tactical.DroneCount == 0)
            return PlayerActionDockItemState.Disabled("NO DRONE");

        if (index is 33 or 34 && tactical.DroneReadyCount == 0)
            return PlayerActionDockItemState.Disabled(tactical.DroneWaitsForReplacement ? "DRONE LOST / NEEDS SUPPLY" : "DRONE NOT READY");

        if (index == 35 && tactical.DroneAirborneCount == 0)
            return PlayerActionDockItemState.Disabled("NO DRONE IN THE AIR");

        if (index is 36 or 37 && tactical.FlyingCount == 0)
            return PlayerActionDockItemState.Disabled("NOTHING FLIES");

        if (index is 38 or 39 && tactical.JammerCount == 0)
            return PlayerActionDockItemState.Disabled("NO JAMMER");

        if (index == 38 && tactical.JammerOnCount == tactical.JammerCount)
            return PlayerActionDockItemState.Disabled("ALREADY ON");

        if (index == 39 && tactical.JammerOnCount == 0)
            return PlayerActionDockItemState.Disabled("ALREADY OFF");

        if (index is 20 or 21 && tactical.SmokeLauncherCount == 0)
            return PlayerActionDockItemState.Disabled("NO SMOKE LAUNCHER");

        if (index is 14 or 15 && tactical.SmokeReadyCount == 0)
            return PlayerActionDockItemState.Disabled(tactical.SmokeLauncherCount == 0 ? "NO SMOKE LAUNCHER" : "SMOKE EMPTY / RESUPPLY");

        if (index == 0 &&
            tactical.Targets.Count == 0)
        {
            return PlayerActionDockItemState.Disabled(
                "NO IDENTIFIED TARGET");
        }

        if (index == 5)
        {
            bool hasAmmo = false;

            for (int artilleryIndex = 0;
                 artilleryIndex <
                     tactical.Artillery.Count;
                 artilleryIndex++)
            {
                if (tactical.Artillery[
                        artilleryIndex]
                    .AmmunitionQuantity >
                    0.0)
                {
                    hasAmmo = true;
                    break;
                }
            }

            if (tactical.Artillery.Count == 0)
            {
                return PlayerActionDockItemState.Disabled(
                    "NO ARTILLERY");
            }

            if (!hasAmmo)
            {
                return PlayerActionDockItemState.Disabled(
                    "NO AMMO");
            }
        }

        if (index == 6)
        {
            bool hasMission = false;

            for (int artilleryIndex = 0;
                 artilleryIndex <
                     tactical.Artillery.Count;
                 artilleryIndex++)
            {
                if (tactical.Artillery[
                        artilleryIndex]
                    .HasActiveMission)
                {
                    hasMission = true;
                    break;
                }
            }

            if (!hasMission)
            {
                return PlayerActionDockItemState.Disabled(
                    "NO ACTIVE MISSION");
            }
        }

        return PlayerActionDockItemState.Enabled;
    }
}
