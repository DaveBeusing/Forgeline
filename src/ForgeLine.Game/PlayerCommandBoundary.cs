using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public readonly record struct PlayerCommandCorrelationId(ulong Value)
{
    public static PlayerCommandCorrelationId None => default;

    public bool IsSpecified => Value != 0;
}

public enum PlayerCommandKind : byte
{
    Movement = 1,
    Construction = 2,
    EndMatch = 3,
    Production = 4,
    UnitProduction = 5,
    Logistics = 6,
    Supply = 7,
    Tactical = 8,
    Artillery = 9,
    Surrender = 10,
    Technology = 11,
    Demolition = 12,
    OperationsRule = 13,
    ConveyorConstruction = 14,
    ConveyorRouting = 15,
    BridgeRepair = 16,
    QueuedOrders = 17,
    FlightHeight = 18,
    SwitchJammer = 25,
    LiftRisk = 26,
    AirCargo = 27,
    Gunship = 28,
    AircraftLoad = 29
}

public enum PlayerCommandSubmissionFailure : byte
{
    None = 0,
    BoundaryFull = 1
}

public readonly record struct PlayerCommandSubmissionReceipt(
    SimulationSessionId SessionId,
    PlayerCommandCorrelationId CorrelationId,
    PlayerCommandKind Kind,
    SimulationCommandSource Source,
    SimulationTick SubmittedAtTick,
    SimulationTick TargetTick,
    ulong Sequence,
    bool Accepted,
    PlayerCommandSubmissionFailure Failure);

public readonly record struct PlayerCommandResultReadModel(
    SimulationSessionId SessionId,
    PlayerCommandCorrelationId CorrelationId,
    PlayerCommandKind Kind,
    PlayerCommandFeedbackState State,
    int AcceptedTargets,
    int RejectedTargets,
    BuildCommandRejectionReason BuildRejection,
    BuildingPlacementFailureReason PlacementFailure,
    SimulationTick ResolvedAtTick,
    PlayerLogisticsActionFailureReason ActionFailure =
        PlayerLogisticsActionFailureReason.None,
    PlayerTacticalActionFailureReason TacticalFailure =
        PlayerTacticalActionFailureReason.None,
    BuildingDemolitionTargetResult[]? DemolitionTargets = null,
    OperationsRuleResult OperationsResult = OperationsRuleResult.None,
    ConveyorFailure ConveyorResult = ConveyorFailure.None,
    ConveyorRoutingFailure RoutingResult = ConveyorRoutingFailure.None,
    BridgeRepairFailure BridgeResult = BridgeRepairFailure.None,
    EntityId CreatedSite = default,
    ConveyorCargoRecovery[]? ConveyorRecovery = null);

public sealed class PlayerCommandResultBuffer
{
    private readonly object _gate = new();
    private readonly Queue<PlayerCommandResultReadModel> _results;
    private readonly int _capacity;

    public PlayerCommandResultBuffer(int capacity = 128)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);

        _capacity = capacity;
        _results = new Queue<PlayerCommandResultReadModel>(capacity);
    }

    public int Capacity => _capacity;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _results.Count;
            }
        }
    }

    internal bool TryPublish(in PlayerCommandResultReadModel result)
    {
        lock (_gate)
        {
            if (_results.Count >= _capacity)
            {
                return false;
            }

            _results.Enqueue(result);
            return true;
        }
    }

    public bool TryRead(out PlayerCommandResultReadModel result)
    {
        lock (_gate)
        {
            if (_results.Count == 0)
            {
                result = default;
                return false;
            }

            result = _results.Dequeue();
            return true;
        }
    }
}

public sealed class PlayerCommandGateway : ISimulationTickObserver
{
    private readonly SimulationCoordinator _simulation;
    private readonly BuildingCommandProcessingSystem _buildingCommands;
    private readonly BuildingDemolitionSystem? _demolition;
    private readonly EntityId _matchStateEntity;
    private readonly PlayerCommandResultBuffer _results;
    private readonly List<PendingCommand> _pending = new();
    private readonly int _maximumOutstanding;
    private readonly FactionIntelligenceStore? _intelligence;
    private readonly WeaponCatalog? _weapons;
    private readonly ArtilleryWeaponCatalog? _artilleryWeapons;
    private readonly TechnologyDefinitionCatalog? _technologies;
    private readonly OperationsRuleSystem? _operationsRules;
    private readonly StrategicInfrastructureSystem? _infrastructure;
    private ulong _nextCorrelationId = 1;

    public PlayerCommandGateway(
        SimulationCoordinator simulation,
        BuildingCommandProcessingSystem buildingCommands,
        EntityId matchStateEntity,
        int maximumOutstanding = 128,
        FactionIntelligenceStore? intelligence = null,
        WeaponCatalog? weapons = null,
        ArtilleryWeaponCatalog? artilleryWeapons = null,
        TechnologyDefinitionCatalog? technologies = null,
        BuildingDemolitionSystem? demolition = null,
        OperationsRuleSystem? operationsRules = null,
        StrategicInfrastructureSystem? infrastructure = null)
    {
        _simulation =
            simulation ??
            throw new ArgumentNullException(nameof(simulation));
        _buildingCommands =
            buildingCommands ??
            throw new ArgumentNullException(nameof(buildingCommands));
        _demolition = demolition;
        if (operationsRules is not null && !operationsRules.Matches(simulation))
            throw new ArgumentException("Rule system belongs to a different match.", nameof(operationsRules));
        _operationsRules = operationsRules;
        if (infrastructure is not null && !infrastructure.Matches(simulation))
            throw new ArgumentException("Infrastructure belongs to a different match.", nameof(infrastructure));
        _infrastructure = infrastructure;

        if (!matchStateEntity.IsValid)
        {
            throw new ArgumentOutOfRangeException(nameof(matchStateEntity));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(
            maximumOutstanding,
            1);

        _matchStateEntity = matchStateEntity;
        _maximumOutstanding = maximumOutstanding;
        _intelligence = intelligence;
        _weapons = weapons;
        _artilleryWeapons = artilleryWeapons;
        _technologies = technologies;
        _results =
            new PlayerCommandResultBuffer(
                maximumOutstanding);
    }

    public SimulationSessionId SessionId =>
        _simulation.SessionId;

    public PlayerCommandResultBuffer Results =>
        _results;

    public PlayerCommandFeedback LatestFeedback { get; private set; } =
        PlayerCommandFeedback.None;

    public int PendingCount =>
        _pending.Count;

    public int OutstandingCount =>
        _pending.Count + _results.Count;

    public PlayerCommandSubmissionReceipt SubmitMovement(
        PlayerId issuer,
        ReadOnlySpan<EntityId> targets,
        Vector3 worldTarget,
        SimulationTick observedTick,
        FormationTemplate formation,
        MoveShape? shape = null)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.Movement,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        var command =
            new MoveEntitiesCommand(
                issuer,
                targets,
                worldTarget,
                observedTick,
                formation,
                shape: shape);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForMovement(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.Movement,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitQueuedOrders(PlayerId issuer, ReadOnlySpan<EntityId> targets,
        Vector3 destination, EntityId target, QueuedOrderKind kind, QueuedOrderEdit edit,
        bool patrol, SimulationTick observedTick, FormationTemplate formation = FormationTemplate.Compact,
        MoveShape? shape = null)
    {
        if (targets.Length is < 1 or > QueuedUnitOrders.MaximumUnits)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.QueuedOrders,
                SimulationCommandSource.None, observedTick, observedTick, 0, false,
                PlayerCommandSubmissionFailure.BoundaryFull);
        if (!TryBeginSubmission(PlayerCommandKind.QueuedOrders, issuer, observedTick,
            out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = new QueuedOrdersCommand(issuer, targets,
            new(kind, destination, target, formation, observedTick, shape), edit, patrol, observedTick,
            _intelligence ?? throw new InvalidOperationException("Tactical intelligence is unavailable."));
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.QueuedOrders, envelope,
            null, null, null, null, null, null, null, QueuedCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.QueuedOrders, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitFlightHeight(PlayerId issuer, ReadOnlySpan<EntityId> units, FlightHeight height, SimulationTick observedTick)
    {
        if (!TryBeginSubmission(PlayerCommandKind.FlightHeight, issuer, observedTick,
            out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = new SetFlightHeightCommand(issuer, units, height, observedTick);
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.FlightHeight, envelope,
            null, null, null, null, null, null, null, HeightCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.FlightHeight, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitJammer(PlayerId issuer, ReadOnlySpan<EntityId> units, bool on, SimulationTick observedTick)
    {
        if (!TryBeginSubmission(PlayerCommandKind.SwitchJammer, issuer, observedTick,
            out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = new SwitchJammerCommand(issuer, units, on, observedTick);
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.SwitchJammer, envelope,
            null, null, null, null, null, null, null, JammerCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.SwitchJammer, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitLiftRisk(PlayerId issuer, ReadOnlySpan<EntityId> units, bool pressesOn, SimulationTick observedTick)
    {
        if (!TryBeginSubmission(PlayerCommandKind.LiftRisk, issuer, observedTick,
            out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = new SetLiftRiskCommand(issuer, units, pressesOn, observedTick);
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.LiftRisk, envelope,
            null, null, null, null, null, null, null, RiskCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.LiftRisk, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitAirCargo(PlayerId issuer, ReadOnlySpan<EntityId> units, AirCargoSetting setting, int value, SimulationTick observedTick)
    {
        if (!TryBeginSubmission(PlayerCommandKind.AirCargo, issuer, observedTick,
            out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = new SetAirCargoCommand(issuer, units, setting, value, observedTick);
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.AirCargo, envelope,
            null, null, null, null, null, null, null, CargoCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.AirCargo, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitGunship(PlayerId issuer, ReadOnlySpan<EntityId> units, GunshipWeapon? weapon, GunshipAttack? attack, SimulationTick observedTick)
    {
        if (!TryBeginSubmission(PlayerCommandKind.Gunship, issuer, observedTick,
            out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = new SetGunshipCommand(issuer, units, weapon, attack, observedTick);
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.Gunship, envelope,
            null, null, null, null, null, null, null, GunshipCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.Gunship, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitAircraftLoad(PlayerId issuer, ReadOnlySpan<EntityId> units, AircraftLoad load, SimulationTick observedTick)
    {
        if (!TryBeginSubmission(PlayerCommandKind.AircraftLoad, issuer, observedTick,
            out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = new SetAircraftLoadCommand(issuer, units, load, observedTick);
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.AircraftLoad, envelope,
            null, null, null, null, null, null, null, LoadCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.AircraftLoad, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitBuild(
        PlayerId issuer,
        BuildingId buildingId,
        Vector3 position,
        BuildingOrientation orientation,
        EntityId sourceInventory,
        SimulationTick observedTick,
        bool playerGrid = false)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.Construction,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        var command =
            new BuildCommand(
                issuer,
                buildingId,
                position,
                orientation,
                sourceInventory,
                observedTick,
                correlation,
                playerGrid);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForBuild(
                correlation,
                envelope));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.Construction,
            source,
            observedTick,
            envelope);
    }


    public PlayerCommandSubmissionReceipt SubmitDemolition(
        PlayerId issuer,
        IReadOnlyList<EntityId> targets,
        SimulationTick observedTick)
    {
        if (_demolition is null)
            throw new InvalidOperationException("Building demolition is unavailable in this session.");
        if (!TryBeginSubmission(
                PlayerCommandKind.Demolition,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
            return rejected;

        var command = new DemolishBuildingsCommand(issuer, targets, observedTick, correlation);
        SimulationCommandEnvelope envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(PendingCommand.ForDemolition(correlation, envelope, command));
        return AcceptedReceipt(correlation, PlayerCommandKind.Demolition, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitProduction(
        PlayerId issuer,
        EntityId facility,
        RecipeId recipeId,
        SimulationTick observedTick,
        ProductionPriority priority = ProductionPriority.Normal,
        ProductionRequestMode mode = ProductionRequestMode.OneShot,
        ResourceId desiredStockResourceId = default,
        double desiredStockQuantity = 0.0)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.Production,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        PlayerProductionActionCommand command =
            PlayerProductionActionCommand.Queue(
                issuer,
                facility,
                recipeId,
                observedTick,
                priority,
                mode,
                desiredStockResourceId,
                desiredStockQuantity);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForProduction(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.Production,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitProductionPaused(
        PlayerId issuer,
        EntityId requestEntity,
        bool paused,
        SimulationTick observedTick)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.Production,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        PlayerProductionActionCommand command =
            PlayerProductionActionCommand.SetPaused(
                issuer,
                requestEntity,
                paused,
                observedTick);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForProduction(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.Production,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitProductionCancel(
        PlayerId issuer,
        EntityId requestEntity,
        SimulationTick observedTick)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.Production,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        PlayerProductionActionCommand command =
            PlayerProductionActionCommand.Cancel(
                issuer,
                requestEntity,
                observedTick);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForProduction(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.Production,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitUnitProduction(
        PlayerId issuer,
        EntityId facility,
        UnitId unitId,
        SimulationTick observedTick,
        ProductionPriority priority = ProductionPriority.Normal,
        int count = 1)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.UnitProduction,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        PlayerUnitProductionActionCommand command =
            PlayerUnitProductionActionCommand.Queue(
                issuer,
                facility,
                unitId,
                observedTick,
                priority,
                count);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForUnitProduction(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.UnitProduction,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitUnitProductionCancel(
        PlayerId issuer,
        EntityId requestEntity,
        SimulationTick observedTick)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.UnitProduction,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        PlayerUnitProductionActionCommand command =
            PlayerUnitProductionActionCommand.Cancel(
                issuer,
                requestEntity,
                observedTick);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForUnitProduction(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.UnitProduction,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitUnitProductionRallyPoint(
        PlayerId issuer,
        EntityId facility,
        Vector3 rallyPoint,
        SimulationTick observedTick)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.UnitProduction,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        PlayerUnitProductionActionCommand command =
            PlayerUnitProductionActionCommand.SetRallyPoint(
                issuer,
                facility,
                rallyPoint,
                observedTick);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForUnitProduction(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.UnitProduction,
            source,
            observedTick,
            envelope);
    }

    /// <summary>Without a unit the repeat order of the factory ends.</summary>
    public PlayerCommandSubmissionReceipt SubmitUnitProductionRepeat(PlayerId issuer, EntityId facility, UnitId unitId, SimulationTick observedTick)
    {
        if (!TryBeginSubmission(PlayerCommandKind.UnitProduction, issuer, observedTick,
                out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = PlayerUnitProductionActionCommand.SetRepeat(issuer, facility, unitId, observedTick);
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(PendingCommand.ForUnitProduction(correlation, envelope, command));
        return AcceptedReceipt(correlation, PlayerCommandKind.UnitProduction, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitUnitProductionPriority(PlayerId issuer,
        EntityId request, ProductionPriority priority, SimulationTick observedTick)
    {
        if (!Enum.IsDefined(priority)) throw new ArgumentOutOfRangeException(nameof(priority));
        if (!TryBeginSubmission(PlayerCommandKind.UnitProduction, issuer, observedTick,
                out var correlation, out var targetTick, out var source, out var rejected)) return rejected;
        var command = PlayerUnitProductionActionCommand.SetPriority(issuer, request, priority, observedTick);
        var envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(PendingCommand.ForUnitProduction(correlation, envelope, command));
        return AcceptedReceipt(correlation, PlayerCommandKind.UnitProduction, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitLogisticsStockPolicy(
        PlayerId issuer,
        EntityId target,
        ResourceId resourceId,
        double desiredMinimum,
        double desiredTarget,
        double desiredMaximum,
        LogisticsStockPriority priority,
        bool enabled,
        SimulationTick observedTick) =>
        SubmitLogisticsAction(
            PlayerCommandKind.Logistics,
            issuer,
            observedTick,
            PlayerLogisticsActionCommand.SetStockPolicy(
                issuer,
                target,
                resourceId,
                desiredMinimum,
                desiredTarget,
                desiredMaximum,
                priority,
                enabled,
                observedTick));

    public PlayerCommandSubmissionReceipt SubmitCargoConvoy(
        PlayerId issuer,
        ReadOnlySpan<EntityId> trucks,
        ReadOnlySpan<EntityId> escorts,
        SimulationTick observedTick) =>
        SubmitLogisticsAction(
            PlayerCommandKind.Logistics,
            issuer,
            observedTick,
            PlayerLogisticsActionCommand.CreateCargoConvoy(
                issuer, trucks, escorts, observedTick));

    public PlayerCommandSubmissionReceipt SubmitCargoConvoyDissolve(
        PlayerId issuer,
        EntityId group,
        SimulationTick observedTick) =>
        SubmitLogisticsAction(
            PlayerCommandKind.Logistics,
            issuer,
            observedTick,
            PlayerLogisticsActionCommand.DissolveCargoConvoy(
                issuer, group, observedTick));

    public PlayerCommandSubmissionReceipt SubmitRemoveLogisticsStockPolicy(
        PlayerId issuer,
        EntityId policyEntity,
        SimulationTick observedTick) =>
        SubmitLogisticsAction(
            PlayerCommandKind.Logistics,
            issuer,
            observedTick,
            PlayerLogisticsActionCommand.RemoveStockPolicy(
                issuer,
                policyEntity,
                observedTick));

    public PlayerCommandSubmissionReceipt SubmitAutomaticResupplyPolicy(
        PlayerId issuer,
        EntityId target,
        double ammunitionThreshold,
        double fuelThreshold,
        bool enabled,
        SimulationTick observedTick) =>
        SubmitLogisticsAction(
            PlayerCommandKind.Supply,
            issuer,
            observedTick,
            PlayerLogisticsActionCommand.SetAutomaticResupplyPolicy(
                issuer,
                target,
                ammunitionThreshold,
                fuelThreshold,
                enabled,
                observedTick));

    public PlayerCommandSubmissionReceipt SubmitResupply(
        PlayerId issuer,
        EntityId target,
        SimulationTick observedTick) =>
        SubmitLogisticsAction(
            PlayerCommandKind.Supply,
            issuer,
            observedTick,
            PlayerLogisticsActionCommand.RequestResupply(
                issuer,
                target,
                observedTick));

    public PlayerCommandSubmissionReceipt SubmitSupplyPriority(
        PlayerId issuer,
        EntityId target,
        BattlefieldSupplyPriority priority,
        SimulationTick observedTick) =>
        SubmitLogisticsAction(
            PlayerCommandKind.Supply,
            issuer,
            observedTick,
            PlayerLogisticsActionCommand.SetSupplyPriority(
                issuer,
                target,
                priority,
                observedTick));

    private PlayerCommandSubmissionReceipt SubmitLogisticsAction(
        PlayerCommandKind kind,
        PlayerId issuer,
        SimulationTick observedTick,
        PlayerLogisticsActionCommand command)
    {
        if (!TryBeginSubmission(
                kind,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForLogistics(
                correlation,
                kind,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            kind,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitBridgeRepair(PlayerId issuer, EntityId engineer,
        EntityId bridge, EntityId sourceInventory, uint expectedRevision, SimulationTick observedTick)
    {
        var infrastructure = _infrastructure ?? throw new InvalidOperationException("Bridge repairs are unavailable.");
        if (!TryBeginSubmission(PlayerCommandKind.BridgeRepair, issuer, observedTick,
            out PlayerCommandCorrelationId correlation, out SimulationTick targetTick,
            out SimulationCommandSource source, out PlayerCommandSubmissionReceipt rejected)) return rejected;
        var command = new RepairBridgeCommand(infrastructure, issuer, engineer, bridge, sourceInventory,
            expectedRevision, observedTick);
        SimulationCommandEnvelope envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.BridgeRepair, envelope,
            null, null, null, null, null, null, null, BridgeCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.BridgeRepair, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitConveyorRouting(PlayerId issuer, EntityId target,
        ConveyorRoutingPreference preference, uint expectedRevision, SimulationTick observedTick)
    {
        if (!TryBeginSubmission(PlayerCommandKind.ConveyorRouting, issuer, observedTick,
            out PlayerCommandCorrelationId correlation, out SimulationTick targetTick,
            out SimulationCommandSource source, out PlayerCommandSubmissionReceipt rejected)) return rejected;
        var command = new ConveyorRoutingCommand(issuer, target, preference, expectedRevision, observedTick);
        SimulationCommandEnvelope envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.ConveyorRouting, envelope,
            null, null, null, null, null, null, null, RoutingCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.ConveyorRouting, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitConveyor(
        ConveyorConstructionService service, PlayerId issuer, ConveyorBuildRequest request,
        EntityId payer, SimulationTick observedTick)
    {
        if (!service.Matches(_simulation)) throw new ArgumentException("Conveyor service belongs to another match.", nameof(service));
        if (!TryBeginSubmission(PlayerCommandKind.ConveyorConstruction, issuer, observedTick,
            out PlayerCommandCorrelationId correlation, out SimulationTick targetTick,
            out SimulationCommandSource source, out PlayerCommandSubmissionReceipt rejected)) return rejected;
        var command = new ConveyorConstructionCommand(service, issuer, request, payer, observedTick);
        SimulationCommandEnvelope envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(new(correlation, PlayerCommandKind.ConveyorConstruction, envelope,
            null, null, null, null, null, null, null, ConveyorCommand: command));
        return AcceptedReceipt(correlation, PlayerCommandKind.ConveyorConstruction, source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitOperationsRule(
        OperationsRuleOperation operation, OperationsRuleDefinition definition,
        uint expectedRevision, bool enabled, SimulationTick observedTick) =>
        SubmitOperationsRule(_operationsRules ?? throw new InvalidOperationException("Operations rules are unavailable in this session."),
            operation, definition, expectedRevision, enabled, observedTick);

    public PlayerCommandSubmissionReceipt SubmitOperationsRule(
        OperationsRuleSystem rules,
        OperationsRuleOperation operation,
        OperationsRuleDefinition definition,
        uint expectedRevision,
        bool enabled,
        SimulationTick observedTick)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (!rules.Matches(_simulation))
            throw new ArgumentException("Rule system belongs to a different match.", nameof(rules));
        if (!TryBeginSubmission(PlayerCommandKind.OperationsRule, definition.Owner,
                observedTick, out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick, out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
            return rejected;

        var command = new OperationsRuleCommand(rules, operation,
            definition, expectedRevision, enabled, observedTick);
        SimulationCommandEnvelope envelope = _simulation.SubmitCommand(command, targetTick, source);
        _pending.Add(PendingCommand.ForOperationsRule(correlation, envelope, command));
        return AcceptedReceipt(correlation, PlayerCommandKind.OperationsRule,
            source, observedTick, envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitAttack(
        PlayerId issuer,
        ReadOnlySpan<EntityId> units,
        EntityId target,
        SimulationTick observedTick)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Tactical,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.Attack(
                issuer,
                units,
                target,
                observedTick,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitAttackMove(
        PlayerId issuer,
        ReadOnlySpan<EntityId> units,
        Vector3 destination,
        SimulationTick observedTick,
        FormationTemplate formation)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Tactical,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.AttackMove(
                issuer,
                units,
                destination,
                observedTick,
                formation,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitStopCombat(
        PlayerId issuer,
        ReadOnlySpan<EntityId> units,
        SimulationTick observedTick)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Tactical,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.Stop(
                issuer,
                units,
                observedTick,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitFirePolicy(PlayerId issuer, ReadOnlySpan<EntityId> units,
        ForgeLine.Combat.FirePolicy policy, SimulationTick observedTick)
    {
        if (units.Length is < 1 or > 1024)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.Tactical,
                SimulationCommandSource.None, observedTick, observedTick, 0, false, PlayerCommandSubmissionFailure.BoundaryFull);
        RequireTacticalServices();
        return SubmitTacticalAction(PlayerCommandKind.Tactical, issuer, observedTick,
            PlayerTacticalActionCommand.SetFirePolicy(issuer, units, policy, observedTick,
                _intelligence!, _weapons!, _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitLaunchSmoke(PlayerId issuer, ReadOnlySpan<EntityId> units, SimulationTick observedTick)
    {
        if (units.Length is < 1 or > 1024)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.Tactical,
                SimulationCommandSource.None, observedTick, observedTick, 0, false, PlayerCommandSubmissionFailure.BoundaryFull);
        RequireTacticalServices();
        return SubmitTacticalAction(PlayerCommandKind.Tactical, issuer, observedTick,
            PlayerTacticalActionCommand.LaunchSmoke(issuer, units, observedTick, _intelligence!, _weapons!, _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitRetreatWithSmoke(PlayerId issuer, ReadOnlySpan<EntityId> units,
        Vector3 destination, SimulationTick observedTick, FormationTemplate formation)
    {
        if (units.Length is < 1 or > 1024)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.Tactical,
                SimulationCommandSource.None, observedTick, observedTick, 0, false, PlayerCommandSubmissionFailure.BoundaryFull);
        RequireTacticalServices();
        return SubmitTacticalAction(PlayerCommandKind.Tactical, issuer, observedTick,
            PlayerTacticalActionCommand.RetreatWithSmoke(issuer, units, destination, observedTick, formation,
                _intelligence!, _weapons!, _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitSmokeMission(PlayerId issuer, ReadOnlySpan<EntityId> artillery,
        Vector3 coordinate, int requestedRounds, SimulationTick observedTick)
    {
        if (artillery.Length is < 1 or > 1024)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.Artillery,
                SimulationCommandSource.None, observedTick, observedTick, 0, false, PlayerCommandSubmissionFailure.BoundaryFull);
        RequireTacticalServices();
        return SubmitTacticalAction(PlayerCommandKind.Artillery, issuer, observedTick,
            PlayerTacticalActionCommand.FireSmokeMission(issuer, artillery, coordinate, requestedRounds, observedTick,
                _intelligence!, _weapons!, _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitCoverUse(PlayerId issuer, ReadOnlySpan<EntityId> units,
        bool useCover, SimulationTick observedTick)
    {
        if (units.Length is < 1 or > 1024)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.Tactical,
                SimulationCommandSource.None, observedTick, observedTick, 0, false, PlayerCommandSubmissionFailure.BoundaryFull);
        RequireTacticalServices();
        return SubmitTacticalAction(PlayerCommandKind.Tactical, issuer, observedTick,
            PlayerTacticalActionCommand.SetCoverUse(issuer, units, useCover, observedTick,
                _intelligence!, _weapons!, _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitAutomaticSmoke(PlayerId issuer, ReadOnlySpan<EntityId> units,
        bool automatic, SimulationTick observedTick)
    {
        if (units.Length is < 1 or > 1024)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.Tactical,
                SimulationCommandSource.None, observedTick, observedTick, 0, false, PlayerCommandSubmissionFailure.BoundaryFull);
        RequireTacticalServices();
        return SubmitTacticalAction(PlayerCommandKind.Tactical, issuer, observedTick,
            PlayerTacticalActionCommand.SetAutomaticSmoke(issuer, units, automatic, observedTick,
                _intelligence!, _weapons!, _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitAdvance(PlayerId issuer, ReadOnlySpan<EntityId> units,
        AdvanceBehaviour behaviour, SimulationTick observedTick)
    {
        if (units.Length is < 1 or > 1024)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.Tactical,
                SimulationCommandSource.None, observedTick, observedTick, 0, false, PlayerCommandSubmissionFailure.BoundaryFull);
        RequireTacticalServices();
        return SubmitTacticalAction(PlayerCommandKind.Tactical, issuer, observedTick,
            PlayerTacticalActionCommand.SetAdvance(issuer, units, behaviour, observedTick,
                _intelligence!, _weapons!, _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitTargetChoice(PlayerId issuer, ReadOnlySpan<EntityId> units,
        TargetChoice choice, SimulationTick observedTick)
    {
        if (units.Length is < 1 or > 1024)
            return new(SessionId, PlayerCommandCorrelationId.None, PlayerCommandKind.Tactical,
                SimulationCommandSource.None, observedTick, observedTick, 0, false, PlayerCommandSubmissionFailure.BoundaryFull);
        RequireTacticalServices();
        return SubmitTacticalAction(PlayerCommandKind.Tactical, issuer, observedTick,
            PlayerTacticalActionCommand.SetTargetChoice(issuer, units, choice, observedTick,
                _intelligence!, _weapons!, _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitHoldPosition(
        PlayerId issuer,
        ReadOnlySpan<EntityId> units,
        SimulationTick observedTick)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Tactical,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.HoldPosition(
                issuer,
                units,
                observedTick,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitRetreat(
        PlayerId issuer,
        ReadOnlySpan<EntityId> units,
        Vector3 destination,
        SimulationTick observedTick,
        FormationTemplate formation)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Tactical,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.Retreat(
                issuer,
                units,
                destination,
                observedTick,
                formation,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitSuppressArea(
        PlayerId issuer,
        ReadOnlySpan<EntityId> units,
        Vector3 center,
        SimulationTick observedTick)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Tactical,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.SuppressArea(
                issuer,
                units,
                center,
                observedTick,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitRetreatToRecovery(
        PlayerId issuer,
        ReadOnlySpan<EntityId> units,
        SimulationTick observedTick,
        FormationTemplate formation)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Tactical,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.RetreatToRecovery(
                issuer,
                units,
                observedTick,
                formation,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitFireMission(
        PlayerId issuer,
        ReadOnlySpan<EntityId> artillery,
        Vector3 coordinate,
        int requestedRounds,
        SimulationTick observedTick)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Artillery,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.FireMissionCoordinate(
                issuer,
                artillery,
                coordinate,
                requestedRounds,
                observedTick,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitFireMission(
        PlayerId issuer,
        ReadOnlySpan<EntityId> artillery,
        IntelligenceContactKey contactKey,
        int requestedRounds,
        SimulationTick observedTick)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Artillery,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.FireMissionContact(
                issuer,
                artillery,
                contactKey,
                requestedRounds,
                observedTick,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    public PlayerCommandSubmissionReceipt SubmitCancelFireMission(
        PlayerId issuer,
        ReadOnlySpan<EntityId> artillery,
        SimulationTick observedTick)
    {
        RequireTacticalServices();

        return SubmitTacticalAction(
            PlayerCommandKind.Artillery,
            issuer,
            observedTick,
            PlayerTacticalActionCommand.CancelFireMission(
                issuer,
                artillery,
                observedTick,
                _intelligence!,
                _weapons!,
                _artilleryWeapons!));
    }

    private PlayerCommandSubmissionReceipt SubmitTacticalAction(
        PlayerCommandKind kind,
        PlayerId issuer,
        SimulationTick observedTick,
        PlayerTacticalActionCommand command)
    {
        if (!TryBeginSubmission(
                kind,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForTactical(
                correlation,
                kind,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            kind,
            source,
            observedTick,
            envelope);
    }

    private void RequireTacticalServices()
    {
        if (_intelligence is null ||
            _weapons is null ||
            _artilleryWeapons is null)
        {
            throw new InvalidOperationException(
                "Player tactical commands require intelligence and combat catalogs.");
        }
    }

    public PlayerCommandSubmissionReceipt SubmitEndMatch(
        PlayerId issuer,
        SimulationTick observedTick)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.EndMatch,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        var command =
            new EndMatchCommand(
                issuer,
                _matchStateEntity,
                observedTick);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForEndMatch(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.EndMatch,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitSurrender(
        PlayerId issuer,
        SimulationTick observedTick)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.Surrender,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        var command =
            new SurrenderCommand(
                issuer,
                _matchStateEntity,
                observedTick);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForSurrender(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.Surrender,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitTechnologyResearch(
        PlayerId issuer,
        TechnologyId technologyId,
        EntityId facility,
        EntityId sourceInventory,
        SimulationTick observedTick)
    {
        if (_technologies is null)
        {
            throw new InvalidOperationException(
                "Technology research is not configured for this command gateway.");
        }

        if (!TryBeginSubmission(
                PlayerCommandKind.Technology,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        PlayerTechnologyActionCommand command =
            PlayerTechnologyActionCommand.Start(
                issuer,
                technologyId,
                facility,
                sourceInventory,
                observedTick,
                _technologies);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForTechnology(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.Technology,
            source,
            observedTick,
            envelope);
    }

    public PlayerCommandSubmissionReceipt SubmitTechnologyResearchCancel(
        PlayerId issuer,
        EntityId requestEntity,
        SimulationTick observedTick)
    {
        if (!TryBeginSubmission(
                PlayerCommandKind.Technology,
                issuer,
                observedTick,
                out PlayerCommandCorrelationId correlation,
                out SimulationTick targetTick,
                out SimulationCommandSource source,
                out PlayerCommandSubmissionReceipt rejected))
        {
            return rejected;
        }

        PlayerTechnologyActionCommand command =
            PlayerTechnologyActionCommand.Cancel(
                issuer,
                requestEntity,
                observedTick);

        SimulationCommandEnvelope envelope =
            _simulation.SubmitCommand(
                command,
                targetTick,
                source);

        _pending.Add(
            PendingCommand.ForTechnology(
                correlation,
                envelope,
                command));

        return AcceptedReceipt(
            correlation,
            PlayerCommandKind.Technology,
            source,
            observedTick,
            envelope);
    }

    public void OnTickCompleted(SimulationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.Tick == SimulationTick.Zero)
        {
            return;
        }

        for (int index = 0;
             index < _pending.Count;)
        {
            PendingCommand pending =
                _pending[index];

            if (pending.Result is null)
            {
                PlayerCommandResultReadModel? resolved =
                    TryResolve(
                        pending,
                        context.Tick);

                if (resolved is null)
                {
                    index++;
                    continue;
                }

                pending =
                    pending with
                    {
                        Result = resolved
                    };
                _pending[index] = pending;
                LatestFeedback =
                    ToFeedback(
                        resolved.Value);
            }

            if (!_results.TryPublish(
                    pending.Result!.Value))
            {
                break;
            }

            _pending.RemoveAt(index);
        }
    }

    private PlayerCommandResultReadModel? TryResolve(
        in PendingCommand pending,
        SimulationTick completedTick)
    {
        switch (pending.Kind)
        {
            case PlayerCommandKind.QueuedOrders:
            {
                var command = pending.QueuedCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    ResolveState(command.AcceptedTargetCount, command.RejectedTargetCount),
                    command.AcceptedTargetCount, command.RejectedTargetCount,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None, command.ExecutedAtTick);
            }
            case PlayerCommandKind.SwitchJammer:
            {
                var command = pending.JammerCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    ResolveState(command.AcceptedTargetCount, command.RejectedTargetCount),
                    command.AcceptedTargetCount, command.RejectedTargetCount,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None, command.ExecutedAtTick);
            }
            case PlayerCommandKind.LiftRisk:
            {
                var command = pending.RiskCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    ResolveState(command.AcceptedTargetCount, command.RejectedTargetCount),
                    command.AcceptedTargetCount, command.RejectedTargetCount,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None, command.ExecutedAtTick);
            }
            case PlayerCommandKind.AirCargo:
            {
                var command = pending.CargoCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    ResolveState(command.AcceptedTargetCount, command.RejectedTargetCount),
                    command.AcceptedTargetCount, command.RejectedTargetCount,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None, command.ExecutedAtTick);
            }
            case PlayerCommandKind.Gunship:
            {
                var command = pending.GunshipCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    ResolveState(command.AcceptedTargetCount, command.RejectedTargetCount),
                    command.AcceptedTargetCount, command.RejectedTargetCount,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None, command.ExecutedAtTick);
            }
            case PlayerCommandKind.AircraftLoad:
            {
                var command = pending.LoadCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    ResolveState(command.AcceptedTargetCount, command.RejectedTargetCount),
                    command.AcceptedTargetCount, command.RejectedTargetCount,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None, command.ExecutedAtTick);
            }
            case PlayerCommandKind.FlightHeight:
            {
                var command = pending.HeightCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    ResolveState(command.AcceptedTargetCount, command.RejectedTargetCount),
                    command.AcceptedTargetCount, command.RejectedTargetCount,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None, command.ExecutedAtTick);
            }
            case PlayerCommandKind.Movement:
            {
                MoveEntitiesCommand command =
                    pending.MovementCommand!;

                if (command.ExecutedAtTick == SimulationTick.Zero)
                {
                    return null;
                }

                int accepted =
                    command.AcceptedTargetCount;
                int rejected =
                    command.RejectedTargetCount;

                return new PlayerCommandResultReadModel(
                    SessionId,
                    pending.CorrelationId,
                    pending.Kind,
                    ResolveState(
                        accepted,
                        rejected),
                    accepted,
                    rejected,
                    BuildCommandRejectionReason.None,
                    BuildingPlacementFailureReason.None,
                    command.ExecutedAtTick);
            }

            case PlayerCommandKind.Construction:
            {
                if (!_buildingCommands.TryTakeResult(
                        pending.CorrelationId,
                        out BuildCommandResult buildResult))
                {
                    return null;
                }

                return new PlayerCommandResultReadModel(
                    SessionId,
                    pending.CorrelationId,
                    pending.Kind,
                    buildResult.Accepted
                        ? PlayerCommandFeedbackState.Accepted
                        : PlayerCommandFeedbackState.Rejected,
                    buildResult.Accepted
                        ? 1
                        : 0,
                    buildResult.Accepted
                        ? 0
                        : 1,
                    buildResult.RejectionReason,
                    buildResult.PlacementFailure,
                    buildResult.ResolvedAtTick, CreatedSite: buildResult.CreatedSite);
            }

            case PlayerCommandKind.Demolition:
            {
                if (_demolition is null || !_demolition.TryTakeResult(
                        pending.CorrelationId, out BuildingDemolitionBatchResult demolition))
                    return null;
                return new PlayerCommandResultReadModel(
                    SessionId,
                    pending.CorrelationId,
                    pending.Kind,
                    ResolveState(demolition.AcceptedTargets, demolition.RejectedTargets),
                    demolition.AcceptedTargets,
                    demolition.RejectedTargets,
                    BuildCommandRejectionReason.None,
                    BuildingPlacementFailureReason.None,
                    demolition.ResolvedAtTick,
                    DemolitionTargets: demolition.Targets);
            }

            case PlayerCommandKind.BridgeRepair:
            {
                RepairBridgeCommand command = pending.BridgeCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    command.Accepted ? PlayerCommandFeedbackState.Accepted : PlayerCommandFeedbackState.Rejected,
                    command.Accepted ? 1 : 0, command.Accepted ? 0 : 1,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None,
                    command.ExecutedAtTick, BridgeResult: command.Result);
            }
            case PlayerCommandKind.ConveyorRouting:
            {
                ConveyorRoutingCommand command = pending.RoutingCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    command.Accepted ? PlayerCommandFeedbackState.Accepted : PlayerCommandFeedbackState.Rejected,
                    command.Accepted ? 1 : 0, command.Accepted ? 0 : 1,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None,
                    command.ExecutedAtTick, RoutingResult: command.Result);
            }
            case PlayerCommandKind.ConveyorConstruction:
            {
                ConveyorConstructionCommand command = pending.ConveyorCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new(SessionId, pending.CorrelationId, pending.Kind,
                    command.Accepted ? PlayerCommandFeedbackState.Accepted : PlayerCommandFeedbackState.Rejected,
                    command.Accepted ? 1 : 0, command.Accepted ? 0 : 1,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None,
                    command.ExecutedAtTick, ConveyorResult: command.Result,
                    ConveyorRecovery: command.CargoRecovery);
            }
            case PlayerCommandKind.OperationsRule:
            {
                OperationsRuleCommand command = pending.OperationsCommand!;
                if (command.ExecutedAtTick == SimulationTick.Zero) return null;
                return new PlayerCommandResultReadModel(
                    SessionId, pending.CorrelationId, pending.Kind,
                    command.Accepted ? PlayerCommandFeedbackState.Accepted : PlayerCommandFeedbackState.Rejected,
                    command.Accepted ? 1 : 0, command.Accepted ? 0 : 1,
                    BuildCommandRejectionReason.None, BuildingPlacementFailureReason.None,
                    command.ExecutedAtTick, OperationsResult: command.Result);
            }

            case PlayerCommandKind.Production:
            {
                PlayerProductionActionCommand command =
                    pending.ProductionCommand!;

                if (command.ExecutedAtTick == SimulationTick.Zero)
                {
                    return null;
                }

                return CreateActionResult(
                    pending,
                    command.Accepted,
                    command.ExecutedAtTick);
            }

            case PlayerCommandKind.UnitProduction:
            {
                PlayerUnitProductionActionCommand command =
                    pending.UnitProductionCommand!;

                if (command.ExecutedAtTick == SimulationTick.Zero)
                {
                    return null;
                }

                return CreateActionResult(
                    pending,
                    command.Accepted,
                    command.ExecutedAtTick);
            }

            case PlayerCommandKind.Logistics:
            case PlayerCommandKind.Supply:
            {
                PlayerLogisticsActionCommand command =
                    pending.LogisticsCommand!;

                if (command.ExecutedAtTick == SimulationTick.Zero)
                {
                    return null;
                }

                return CreateActionResult(
                    pending,
                    command.Accepted,
                    command.ExecutedAtTick,
                    command.FailureReason);
            }

            case PlayerCommandKind.Tactical:
            case PlayerCommandKind.Artillery:
            {
                PlayerTacticalActionCommand command =
                    pending.TacticalCommand!;

                if (command.ExecutedAtTick == SimulationTick.Zero)
                {
                    return null;
                }

                return new PlayerCommandResultReadModel(
                    SessionId,
                    pending.CorrelationId,
                    pending.Kind,
                    ResolveState(
                        command.AcceptedTargetCount,
                        command.RejectedTargetCount),
                    command.AcceptedTargetCount,
                    command.RejectedTargetCount,
                    BuildCommandRejectionReason.None,
                    BuildingPlacementFailureReason.None,
                    command.ExecutedAtTick,
                    PlayerLogisticsActionFailureReason.None,
                    command.FailureReason);
            }

            case PlayerCommandKind.Technology:
            {
                PlayerTechnologyActionCommand command =
                    pending.TechnologyCommand!;

                if (command.ExecutedAtTick == SimulationTick.Zero)
                {
                    return null;
                }

                return CreateActionResult(
                    pending,
                    command.Accepted,
                    command.ExecutedAtTick);
            }

            case PlayerCommandKind.EndMatch:
            {
                EndMatchCommand command =
                    pending.EndMatchCommand!;

                if (command.ExecutedAtTick == SimulationTick.Zero)
                {
                    return null;
                }

                return new PlayerCommandResultReadModel(
                    SessionId,
                    pending.CorrelationId,
                    pending.Kind,
                    command.Accepted
                        ? PlayerCommandFeedbackState.Accepted
                        : PlayerCommandFeedbackState.Rejected,
                    command.Accepted
                        ? 1
                        : 0,
                    command.Accepted
                        ? 0
                        : 1,
                    BuildCommandRejectionReason.None,
                    BuildingPlacementFailureReason.None,
                    command.ExecutedAtTick);
            }

            case PlayerCommandKind.Surrender:
            {
                SurrenderCommand command =
                    pending.SurrenderCommand!;

                if (command.ExecutedAtTick == SimulationTick.Zero)
                {
                    return null;
                }

                return new PlayerCommandResultReadModel(
                    SessionId,
                    pending.CorrelationId,
                    pending.Kind,
                    command.Accepted
                        ? PlayerCommandFeedbackState.Accepted
                        : PlayerCommandFeedbackState.Rejected,
                    command.Accepted
                        ? 1
                        : 0,
                    command.Accepted
                        ? 0
                        : 1,
                    BuildCommandRejectionReason.None,
                    BuildingPlacementFailureReason.None,
                    command.ExecutedAtTick);
            }

            default:
                throw new InvalidOperationException(
                    $"Unsupported player command kind '{pending.Kind}'.");
        }
    }

    private PlayerCommandResultReadModel CreateActionResult(
        in PendingCommand pending,
        bool accepted,
        SimulationTick executedAtTick,
        PlayerLogisticsActionFailureReason actionFailure =
            PlayerLogisticsActionFailureReason.None) =>
        new(
            SessionId,
            pending.CorrelationId,
            pending.Kind,
            accepted
                ? PlayerCommandFeedbackState.Accepted
                : PlayerCommandFeedbackState.Rejected,
            accepted ? 1 : 0,
            accepted ? 0 : 1,
            BuildCommandRejectionReason.None,
            BuildingPlacementFailureReason.None,
            executedAtTick,
            actionFailure);

    private bool TryBeginSubmission(
        PlayerCommandKind kind,
        PlayerId issuer,
        SimulationTick observedTick,
        out PlayerCommandCorrelationId correlation,
        out SimulationTick targetTick,
        out SimulationCommandSource source,
        out PlayerCommandSubmissionReceipt rejected)
    {
        if (!issuer.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(issuer));
        }

        correlation =
            AllocateCorrelationId();
        targetTick =
            _simulation.CurrentTick.Next();
        source =
            new SimulationCommandSource(
                issuer.Value);

        if (OutstandingCount >=
            _maximumOutstanding)
        {
            rejected =
                new PlayerCommandSubmissionReceipt(
                    SessionId,
                    correlation,
                    kind,
                    source,
                    observedTick,
                    targetTick,
                    0,
                    Accepted: false,
                    PlayerCommandSubmissionFailure.BoundaryFull);
            return false;
        }

        rejected = default;
        return true;
    }

    private PlayerCommandCorrelationId AllocateCorrelationId()
    {
        ulong value =
            _nextCorrelationId++;

        if (value == 0)
        {
            throw new OverflowException(
                "Player command correlation identifier space has been exhausted.");
        }

        return new PlayerCommandCorrelationId(
            value);
    }

    private PlayerCommandSubmissionReceipt AcceptedReceipt(
        PlayerCommandCorrelationId correlation,
        PlayerCommandKind kind,
        SimulationCommandSource source,
        SimulationTick submittedAtTick,
        in SimulationCommandEnvelope envelope) =>
        new(
            SessionId,
            correlation,
            kind,
            source,
            submittedAtTick,
            envelope.TargetTick,
            envelope.Sequence,
            Accepted: true,
            PlayerCommandSubmissionFailure.None);

    private static PlayerCommandFeedbackState ResolveState(
        int accepted,
        int rejected) =>
        accepted > 0 && rejected > 0
            ? PlayerCommandFeedbackState.Partial
            : accepted > 0
                ? PlayerCommandFeedbackState.Accepted
                : rejected > 0
                    ? PlayerCommandFeedbackState.Rejected
                    : PlayerCommandFeedbackState.None;

    private static PlayerCommandFeedback ToFeedback(
        in PlayerCommandResultReadModel result) =>
        new(
            result.Kind switch
            {
                PlayerCommandKind.Movement =>
                    PlayerCommandFeedbackKind.Movement,
                PlayerCommandKind.QueuedOrders =>
                    PlayerCommandFeedbackKind.QueuedOrders,
                PlayerCommandKind.Construction or PlayerCommandKind.Demolition or PlayerCommandKind.ConveyorConstruction =>
                    PlayerCommandFeedbackKind.Construction,
                PlayerCommandKind.Production =>
                    PlayerCommandFeedbackKind.Production,
                PlayerCommandKind.UnitProduction =>
                    PlayerCommandFeedbackKind.UnitProduction,
                PlayerCommandKind.Logistics or PlayerCommandKind.OperationsRule or PlayerCommandKind.ConveyorRouting or PlayerCommandKind.BridgeRepair =>
                    PlayerCommandFeedbackKind.Logistics,
                PlayerCommandKind.Supply =>
                    PlayerCommandFeedbackKind.Supply,
                PlayerCommandKind.Tactical or PlayerCommandKind.FlightHeight or PlayerCommandKind.SwitchJammer or PlayerCommandKind.LiftRisk or PlayerCommandKind.AirCargo or PlayerCommandKind.Gunship or PlayerCommandKind.AircraftLoad =>
                    PlayerCommandFeedbackKind.Tactical,
                PlayerCommandKind.Artillery =>
                    PlayerCommandFeedbackKind.Artillery,
                PlayerCommandKind.Surrender =>
                    PlayerCommandFeedbackKind.Surrender,
                PlayerCommandKind.Technology =>
                    PlayerCommandFeedbackKind.Technology,
                _ =>
                    PlayerCommandFeedbackKind.None
            },
            result.State,
            result.AcceptedTargets,
            result.RejectedTargets,
            result.BuildRejection,
            result.PlacementFailure,
            result.ResolvedAtTick,
            result.ActionFailure,
            result.TacticalFailure,
            result.RoutingResult,
            result.BridgeResult);

    private readonly record struct PendingCommand(
        PlayerCommandCorrelationId CorrelationId,
        PlayerCommandKind Kind,
        SimulationCommandEnvelope Envelope,
        MoveEntitiesCommand? MovementCommand,
        EndMatchCommand? EndMatchCommand,
        PlayerProductionActionCommand? ProductionCommand,
        PlayerUnitProductionActionCommand? UnitProductionCommand,
        PlayerLogisticsActionCommand? LogisticsCommand,
        PlayerTacticalActionCommand? TacticalCommand,
        PlayerCommandResultReadModel? Result,
        SurrenderCommand? SurrenderCommand = null,
        PlayerTechnologyActionCommand? TechnologyCommand = null,
        DemolishBuildingsCommand? DemolitionCommand = null,
        OperationsRuleCommand? OperationsCommand = null,
        ConveyorConstructionCommand? ConveyorCommand = null,
        ConveyorRoutingCommand? RoutingCommand = null,
        QueuedOrdersCommand? QueuedCommand = null,
        RepairBridgeCommand? BridgeCommand = null,
        SetFlightHeightCommand? HeightCommand = null,
        SwitchJammerCommand? JammerCommand = null,
        SetLiftRiskCommand? RiskCommand = null,
        SetAirCargoCommand? CargoCommand = null,
        SetGunshipCommand? GunshipCommand = null,
        SetAircraftLoadCommand? LoadCommand = null)
    {
        public static PendingCommand ForOperationsRule(
            PlayerCommandCorrelationId correlation, in SimulationCommandEnvelope envelope,
            OperationsRuleCommand command) =>
            new(correlation, PlayerCommandKind.OperationsRule, envelope, null,
                null, null, null, null, null, null, OperationsCommand: command);

        public static PendingCommand ForDemolition(
            PlayerCommandCorrelationId correlation,
            in SimulationCommandEnvelope envelope,
            DemolishBuildingsCommand command) =>
            new(
                correlation,
                PlayerCommandKind.Demolition,
                envelope,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                DemolitionCommand: command);

        public static PendingCommand ForMovement(
            PlayerCommandCorrelationId correlation,
            in SimulationCommandEnvelope envelope,
            MoveEntitiesCommand command) =>
            new(
                correlation,
                PlayerCommandKind.Movement,
                envelope,
                command,
                null,
                null,
                null,
                null,
                null,
                null);

        public static PendingCommand ForBuild(
            PlayerCommandCorrelationId correlation,
            in SimulationCommandEnvelope envelope) =>
            new(
                correlation,
                PlayerCommandKind.Construction,
                envelope,
                null,
                null,
                null,
                null,
                null,
                null,
                null);

        public static PendingCommand ForEndMatch(
            PlayerCommandCorrelationId correlation,
            in SimulationCommandEnvelope envelope,
            EndMatchCommand command) =>
            new(
                correlation,
                PlayerCommandKind.EndMatch,
                envelope,
                null,
                command,
                null,
                null,
                null,
                null,
                null);

        public static PendingCommand ForSurrender(
            PlayerCommandCorrelationId correlation,
            in SimulationCommandEnvelope envelope,
            SurrenderCommand command) =>
            new(
                correlation,
                PlayerCommandKind.Surrender,
                envelope,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                command);

        public static PendingCommand ForProduction(
            PlayerCommandCorrelationId correlation,
            in SimulationCommandEnvelope envelope,
            PlayerProductionActionCommand command) =>
            new(
                correlation,
                PlayerCommandKind.Production,
                envelope,
                null,
                null,
                command,
                null,
                null,
                null,
                null);

        public static PendingCommand ForUnitProduction(
            PlayerCommandCorrelationId correlation,
            in SimulationCommandEnvelope envelope,
            PlayerUnitProductionActionCommand command) =>
            new(
                correlation,
                PlayerCommandKind.UnitProduction,
                envelope,
                null,
                null,
                null,
                command,
                null,
                null,
                null);

        public static PendingCommand ForLogistics(
            PlayerCommandCorrelationId correlation,
            PlayerCommandKind kind,
            in SimulationCommandEnvelope envelope,
            PlayerLogisticsActionCommand command)
        {
            if (kind is not
                    (PlayerCommandKind.Logistics or
                     PlayerCommandKind.Supply))
            {
                throw new ArgumentOutOfRangeException(nameof(kind));
            }

            return new PendingCommand(
                correlation,
                kind,
                envelope,
                null,
                null,
                null,
                null,
                command,
                null,
                null);
        }

        public static PendingCommand ForTechnology(
            PlayerCommandCorrelationId correlation,
            in SimulationCommandEnvelope envelope,
            PlayerTechnologyActionCommand command) =>
            new(
                correlation,
                PlayerCommandKind.Technology,
                envelope,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                command);

        public static PendingCommand ForTactical(
            PlayerCommandCorrelationId correlation,
            PlayerCommandKind kind,
            in SimulationCommandEnvelope envelope,
            PlayerTacticalActionCommand command)
        {
            if (kind is not
                    (PlayerCommandKind.Tactical or
                     PlayerCommandKind.Artillery))
            {
                throw new ArgumentOutOfRangeException(nameof(kind));
            }

            return new PendingCommand(
                correlation,
                kind,
                envelope,
                null,
                null,
                null,
                null,
                null,
                command,
                null);
        }
    }
}
