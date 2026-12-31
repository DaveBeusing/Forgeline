using ForgeLine.Core;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public static class PlayerActionRequestDispatcher
{
    public static bool TryDispatch(
        in PlayerActionRequest request,
        PlayerId player,
        PlayerCommandGateway gateway,
        SimulationTick observedTick,
        out PlayerCommandSubmissionReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(gateway);

        if (request.AppendOrders && request.Kind is PlayerActionRequestKind.SubmitAttack or PlayerActionRequestKind.SubmitAttackMove)
        {
            receipt = gateway.SubmitQueuedOrders(player, request.TacticalEntities ?? [],
                request.TacticalWorldTarget, request.TacticalTarget,
                request.Kind == PlayerActionRequestKind.SubmitAttack ? QueuedOrderKind.Attack : QueuedOrderKind.AttackMove,
                QueuedOrderEdit.Append, false, observedTick, request.TacticalFormation);
            return true;
        }
        if (request.Kind is PlayerActionRequestKind.BoardVehicles or PlayerActionRequestKind.SubmitUnload or PlayerActionRequestKind.SubmitLift or PlayerActionRequestKind.SubmitBring or PlayerActionRequestKind.SubmitHunt or PlayerActionRequestKind.SubmitFlight or PlayerActionRequestKind.ReinforceSquads)
        {
            MoveShape shape = request.Kind == PlayerActionRequestKind.SubmitFlight
                ? new(request.FlightHeading) { Flight = request.Flight, FlightTarget = request.TacticalTarget.IsValid ? request.TacticalTarget : null } : new()
            {
                Reinforce = request.Kind == PlayerActionRequestKind.ReinforceSquads,
                Hunt = request.Kind == PlayerActionRequestKind.SubmitHunt,
                Load = request.Kind == PlayerActionRequestKind.SubmitLift && request.Lift == LiftTask.Deliver ? request.Load : default,
                Transport = request.Kind is PlayerActionRequestKind.ReinforceSquads or PlayerActionRequestKind.SubmitHunt ? TransportOrder.None
                    : request.Kind == PlayerActionRequestKind.BoardVehicles ? TransportOrder.Board
                    : request.Kind == PlayerActionRequestKind.SubmitLift ? AirLiftRules.OrderOf(request.Lift)
                    : request.Kind == PlayerActionRequestKind.SubmitBring ? TransportOrder.BringTo
                    : request.Smoke ? TransportOrder.UnloadUnderSmoke : TransportOrder.Unload
            };
            receipt = request.AppendOrders
                ? gateway.SubmitQueuedOrders(player, request.TacticalEntities ?? [], request.TacticalWorldTarget, default, QueuedOrderKind.Move,
                    QueuedOrderEdit.Append, false, observedTick, request.TacticalFormation, shape)
                : gateway.SubmitMovement(player, request.TacticalEntities ?? [], request.TacticalWorldTarget, observedTick, request.TacticalFormation, shape);
            return true;
        }
        switch (request.Kind)
        {
            case PlayerActionRequestKind.RepairBridge:
                receipt = gateway.SubmitBridgeRepair(player,
                    request.TacticalEntities is { Length: 1 } ? request.TacticalEntities[0] : EntityId.Invalid,
                    request.TacticalTarget, request.Facility, request.ExpectedInfrastructureRevision, observedTick);
                return true;

            case PlayerActionRequestKind.SetConveyorRouting:
                receipt = gateway.SubmitConveyorRouting(player, request.Facility,
                    request.RoutingPreference, request.ExpectedRoutingRevision, observedTick);
                return true;

            case PlayerActionRequestKind.SubmitOperationsRule:
                receipt = gateway.SubmitOperationsRule(request.RuleOperation,
                    request.RuleDefinition with { Owner = player }, request.ExpectedRuleRevision,
                    request.Enabled, observedTick);
                return true;

            case PlayerActionRequestKind.QueueProduction:
                receipt =
                    gateway.SubmitProduction(
                        player,
                        request.Facility,
                        request.RecipeId,
                        observedTick,
                        request.Priority,
                        request.ProductionMode,
                        request.DesiredStockResourceId,
                        request.DesiredStockQuantity);
                return true;

            case PlayerActionRequestKind.SetProductionPaused:
                receipt =
                    gateway.SubmitProductionPaused(
                        player,
                        request.RequestEntity,
                        request.Paused,
                        observedTick);
                return true;

            case PlayerActionRequestKind.CancelProduction:
                receipt =
                    gateway.SubmitProductionCancel(
                        player,
                        request.RequestEntity,
                        observedTick);
                return true;

            case PlayerActionRequestKind.QueueUnitProduction:
                receipt =
                    gateway.SubmitUnitProduction(
                        player,
                        request.Facility,
                        request.UnitId,
                        observedTick,
                        request.Priority,
                        Math.Clamp(request.UnitCount, 1, RepeatOrder.MaximumBatch));
                return true;

            case PlayerActionRequestKind.RepeatUnitProduction:
                receipt = gateway.SubmitUnitProductionRepeat(player, request.Facility, request.UnitId, observedTick);
                return true;

            case PlayerActionRequestKind.CancelUnitProduction:
                receipt =
                    gateway.SubmitUnitProductionCancel(
                        player,
                        request.RequestEntity,
                        observedTick);
                return true;

            case PlayerActionRequestKind.CreateCargoConvoy:
                receipt = gateway.SubmitCargoConvoy(
                    player, request.ConvoyTrucks ?? [],
                    request.ConvoyEscorts ?? [], observedTick);
                return true;

            case PlayerActionRequestKind.DissolveCargoConvoy:
                receipt = gateway.SubmitCargoConvoyDissolve(
                    player, request.ConvoyGroup, observedTick);
                return true;

            case PlayerActionRequestKind.SetStockPolicy:
                receipt =
                    gateway.SubmitLogisticsStockPolicy(
                        player,
                        request.Facility,
                        request.StockResourceId,
                        request.StockMinimum,
                        request.StockTarget,
                        request.StockMaximum,
                        request.StockPriority,
                        request.Enabled,
                        observedTick);
                return true;

            case PlayerActionRequestKind.RemoveStockPolicy:
                receipt =
                    gateway.SubmitRemoveLogisticsStockPolicy(
                        player,
                        request.RequestEntity,
                        observedTick);
                return true;

            case PlayerActionRequestKind.SetAutomaticResupplyPolicy:
                receipt =
                    gateway.SubmitAutomaticResupplyPolicy(
                        player,
                        request.Facility,
                        request.AutomaticAmmunitionThreshold,
                        request.AutomaticFuelThreshold,
                        request.Enabled,
                        observedTick);
                return true;

            case PlayerActionRequestKind.RequestResupply:
                receipt =
                    gateway.SubmitResupply(
                        player,
                        request.Facility,
                        observedTick);
                return true;

            case PlayerActionRequestKind.SetSupplyPriority:
                receipt =
                    gateway.SubmitSupplyPriority(
                        player,
                        request.Facility,
                        request.SupplyPriority,
                        observedTick);
                return true;

            case PlayerActionRequestKind.SubmitStopCombat:
                receipt =
                    gateway.SubmitStopCombat(
                        player,
                        request.TacticalEntities ?? [],
                        observedTick);
                return true;

            case PlayerActionRequestKind.LaunchSmoke:
                receipt = gateway.SubmitLaunchSmoke(player, request.TacticalEntities ?? [], observedTick);
                return true;

            case PlayerActionRequestKind.SubmitRetreat when request.Smoke:
                receipt = gateway.SubmitRetreatWithSmoke(player, request.TacticalEntities ?? [], request.TacticalWorldTarget,
                    observedTick, request.TacticalFormation);
                return true;

            case PlayerActionRequestKind.SubmitFireMissionCoordinate when request.Smoke:
                receipt = gateway.SubmitSmokeMission(player, request.TacticalEntities ?? [], request.TacticalWorldTarget,
                    request.TacticalRounds, observedTick);
                return true;

            case PlayerActionRequestKind.UseCover:
            case PlayerActionRequestKind.StayInPlace:
                receipt = gateway.SubmitCoverUse(player, request.TacticalEntities ?? [],
                    request.Kind == PlayerActionRequestKind.UseCover, observedTick);
                return true;

            case PlayerActionRequestKind.SmokeWhenAimedAt:
            case PlayerActionRequestKind.SmokeOnOrder:
                receipt = gateway.SubmitAutomaticSmoke(player, request.TacticalEntities ?? [],
                    request.Kind == PlayerActionRequestKind.SmokeWhenAimedAt, observedTick);
                return true;

            case PlayerActionRequestKind.AdvanceBalanced:
            case PlayerActionRequestKind.AdvanceFast:
            case PlayerActionRequestKind.AdvanceCareful:
                receipt = gateway.SubmitAdvance(player, request.TacticalEntities ?? [], request.Kind switch
                {
                    PlayerActionRequestKind.AdvanceFast => AdvanceBehaviour.Fast,
                    PlayerActionRequestKind.AdvanceCareful => AdvanceBehaviour.Careful,
                    _ => AdvanceBehaviour.Balanced
                }, observedTick);
                return true;

            case PlayerActionRequestKind.CrewsFirst:
            case PlayerActionRequestKind.SpecialistsFirst:
            case PlayerActionRequestKind.NearestFirst:
                receipt = gateway.SubmitTargetChoice(player, request.TacticalEntities ?? [], request.Kind switch
                {
                    PlayerActionRequestKind.SpecialistsFirst => TargetChoice.SpecialistsFirst,
                    PlayerActionRequestKind.NearestFirst => TargetChoice.Nearest,
                    _ => TargetChoice.CrewsFirst
                }, observedTick);
                return true;

            case PlayerActionRequestKind.SubmitProtect:
                receipt = gateway.SubmitMovement(player, request.TacticalEntities ?? [], request.TacticalWorldTarget, observedTick,
                    request.TacticalFormation, new MoveShape { Protect = request.TacticalTarget });
                return true;

            case PlayerActionRequestKind.SubmitDrone:
                receipt = gateway.SubmitMovement(player, request.TacticalEntities ?? [], request.TacticalWorldTarget, observedTick,
                    request.TacticalFormation, new MoveShape { Drone = request.Drone, DroneTarget = request.TacticalTarget.IsValid ? request.TacticalTarget : null });
                return true;

            case PlayerActionRequestKind.SetFlightHeight:
                receipt = gateway.SubmitFlightHeight(player, request.TacticalEntities ?? [], request.FlightHeight, observedTick);
                return true;

            case PlayerActionRequestKind.SwitchJammer:
                receipt = gateway.SubmitJammer(player, request.TacticalEntities ?? [], request.JammerOn, observedTick);
                return true;

            case PlayerActionRequestKind.SetAirCargo:
                receipt = gateway.SubmitAirCargo(player, request.TacticalEntities ?? [], request.AirCargo.Setting, request.AirCargo.Value, observedTick);
                return true;

            case PlayerActionRequestKind.SetAircraftLoad:
                receipt = gateway.SubmitAircraftLoad(player, request.TacticalEntities ?? [], request.AircraftLoad, observedTick);
                return true;

            case PlayerActionRequestKind.SetGunship:
                receipt = gateway.SubmitGunship(player, request.TacticalEntities ?? [], request.Gunship.Weapon, request.Gunship.Attack, observedTick);
                return true;

            case PlayerActionRequestKind.SetLiftRisk:
                receipt = gateway.SubmitLiftRisk(player, request.TacticalEntities ?? [], request.PressesOn, observedTick);
                return true;

            case PlayerActionRequestKind.SetFirePolicy:
                receipt = gateway.SubmitFirePolicy(player, request.TacticalEntities ?? [], request.FirePolicy, observedTick);
                return true;

            case PlayerActionRequestKind.SubmitHoldPosition:
                receipt =
                    gateway.SubmitHoldPosition(
                        player,
                        request.TacticalEntities ?? [],
                        observedTick);
                return true;

            case PlayerActionRequestKind.CancelFireMission:
                receipt =
                    gateway.SubmitCancelFireMission(
                        player,
                        request.TacticalEntities ?? [],
                        observedTick);
                return true;

            case PlayerActionRequestKind.SubmitAttack:
                receipt =
                    gateway.SubmitAttack(
                        player,
                        request.TacticalEntities ?? [],
                        request.TacticalTarget,
                        observedTick);
                return true;

            case PlayerActionRequestKind.SubmitAttackMove:
                receipt =
                    gateway.SubmitAttackMove(
                        player,
                        request.TacticalEntities ?? [],
                        request.TacticalWorldTarget,
                        observedTick,
                        request.TacticalFormation);
                return true;

            case PlayerActionRequestKind.SubmitRetreat:
                receipt =
                    gateway.SubmitRetreat(
                        player,
                        request.TacticalEntities ?? [],
                        request.TacticalWorldTarget,
                        observedTick,
                        request.TacticalFormation);
                return true;

            case PlayerActionRequestKind.SubmitSuppressArea:
                receipt =
                    gateway.SubmitSuppressArea(
                        player,
                        request.TacticalEntities ?? [],
                        request.TacticalWorldTarget,
                        observedTick);
                return true;

            case PlayerActionRequestKind.SubmitRetreatToRecovery:
                receipt =
                    gateway.SubmitRetreatToRecovery(
                        player,
                        request.TacticalEntities ?? [],
                        observedTick,
                        request.TacticalFormation);
                return true;

            case PlayerActionRequestKind.SubmitFireMissionCoordinate:
                receipt =
                    gateway.SubmitFireMission(
                        player,
                        request.TacticalEntities ?? [],
                        request.TacticalWorldTarget,
                        request.TacticalRounds,
                        observedTick);
                return true;

            case PlayerActionRequestKind.SubmitFireMissionContact:
                receipt =
                    gateway.SubmitFireMission(
                        player,
                        request.TacticalEntities ?? [],
                        request.TacticalContactKey,
                        request.TacticalRounds,
                        observedTick);
                return true;

            case PlayerActionRequestKind.StartTechnologyResearch:
                receipt =
                    gateway.SubmitTechnologyResearch(
                        player,
                        request.TechnologyId,
                        request.Facility,
                        request.TechnologySourceInventory,
                        observedTick);
                return true;

            case PlayerActionRequestKind.CancelTechnologyResearch:
                receipt =
                    gateway.SubmitTechnologyResearchCancel(
                        player,
                        request.RequestEntity,
                        observedTick);
                return true;

            case PlayerActionRequestKind.Surrender:
                receipt =
                    gateway.SubmitSurrender(
                        player,
                        observedTick);
                return true;

            default:
                receipt = default;
                return false;
        }
    }
}
