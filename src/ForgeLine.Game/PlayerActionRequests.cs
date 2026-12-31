using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Intelligence;

namespace ForgeLine.Game;

public enum PlayerActionRequestKind : byte
{
    None = 0,
    BeginBuildingPlacement = 1,
    QueueProduction = 2,
    SetProductionPaused = 3,
    CancelProduction = 4,
    QueueUnitProduction = 5,
    CancelUnitProduction = 6,
    SetStockPolicy = 7,
    RemoveStockPolicy = 8,
    SetAutomaticResupplyPolicy = 9,
    RequestResupply = 10,
    BeginAttackTargeting = 11,
    BeginAttackMoveTargeting = 12,
    SubmitStopCombat = 13,
    SubmitHoldPosition = 14,
    BeginRetreatTargeting = 15,
    BeginFireMissionTargeting = 16,
    CancelFireMission = 17,
    SubmitAttack = 18,
    SubmitAttackMove = 19,
    SubmitRetreat = 20,
    SubmitFireMissionCoordinate = 21,
    SubmitFireMissionContact = 22,
    Surrender = 23,
    SetSupplyPriority = 24,
    SubmitRetreatToRecovery = 25,
    StartTechnologyResearch = 26,
    CancelTechnologyResearch = 27,
    CreateCargoConvoy = 28,
    DissolveCargoConvoy = 29,
    SubmitOperationsRule = 30,
    SetConveyorRouting = 31,
    RepairBridge = 32,
    SetFirePolicy = 33,
    BeginSuppressAreaTargeting = 34,
    SubmitSuppressArea = 35,
    UseCover = 36,
    StayInPlace = 37,
    LaunchSmoke = 38,
    AdvanceBalanced = 39,
    AdvanceFast = 40,
    AdvanceCareful = 41,
    SmokeWhenAimedAt = 42,
    SmokeOnOrder = 43,
    BoardVehicles = 44,
    BeginUnloadTargeting = 45,
    SubmitUnload = 46,
    /// <summary>Damaged squads go to the nearest place that sends new soldiers.</summary>
    ReinforceSquads = 47,
    BeginProtectTargeting = 60,
    SubmitProtect = 61,
    CrewsFirst = 62,
    SpecialistsFirst = 63,
    NearestFirst = 64,
    BeginBringTargeting = 65,
    SubmitBring = 66,
    BeginHuntTargeting = 67,
    SubmitHunt = 68,
    RepeatUnitProduction = 69,
    BeginDroneTargeting = 70,
    SubmitDrone = 71,
    SetFlightHeight = 72,
    SwitchJammer = 73,
    BeginLiftTargeting = 74,
    SubmitLift = 75,
    SetLiftRisk = 76,
    SetAirCargo = 77,
    SetGunship = 78,
    BeginFlightTargeting = 79,
    SubmitFlight = 80,
    SetAircraftLoad = 81
}

public readonly record struct PlayerActionRequest(
    PlayerActionRequestKind Kind,
    BuildingId BuildingId,
    EntityId Facility,
    RecipeId RecipeId,
    UnitId UnitId,
    EntityId RequestEntity,
    bool Paused,
    ProductionPriority Priority,
    ProductionRequestMode ProductionMode,
    ResourceId DesiredStockResourceId,
    double DesiredStockQuantity,
    ResourceId StockResourceId = default,
    double StockMinimum = 0.0,
    double StockTarget = 0.0,
    double StockMaximum = 0.0,
    LogisticsStockPriority StockPriority = LogisticsStockPriority.Normal,
    bool Enabled = true,
    double AutomaticFuelThreshold = 0.0,
    double AutomaticAmmunitionThreshold = 0.0,
    EntityId[]? TacticalEntities = null,
    EntityId TacticalTarget = default,
    Vector3 TacticalWorldTarget = default,
    IntelligenceContactKey TacticalContactKey = default,
    int TacticalRounds = 0,
    FormationTemplate TacticalFormation = FormationTemplate.Compact,
    BattlefieldSupplyPriority SupplyPriority = BattlefieldSupplyPriority.Normal,
    TechnologyId TechnologyId = default,
    EntityId TechnologySourceInventory = default,
    EntityId[]? ConvoyTrucks = null,
    EntityId[]? ConvoyEscorts = null,
    EntityId ConvoyGroup = default)
{
    /// <summary>Units in one production order.</summary>
    public int UnitCount { get; init; }

    /// <summary>Retreat behind smoke, or a fire mission with smoke rounds.</summary>
    public bool Smoke { get; init; }

    public ForgeLine.Combat.FirePolicy FirePolicy { get; init; }
    public static PlayerActionRequest SetFirePolicy(IReadOnlyCollection<EntityId> units, ForgeLine.Combat.FirePolicy policy) =>
        new(PlayerActionRequestKind.SetFirePolicy, BuildingId.None, default, RecipeId.None, UnitId.None,
            default, false, ProductionPriority.Normal, ProductionRequestMode.OneShot, ResourceId.None, 0,
            TacticalEntities: units.ToArray()) { FirePolicy = policy };

    /// <summary>What a drone does at the target, also while the player still looks for one.</summary>
    public DroneOrderKind Drone { get; init; }

    public FlightHeight FlightHeight { get; init; }

    public bool JammerOn { get; init; }

    public LiftTask Lift { get; init; }

    public FlightOrderKind Flight { get; init; }

    /// <summary>Direction of an attack that the player chose.</summary>
    public float? FlightHeading { get; init; }

    /// <summary>What transport helicopters bring to the place.</summary>
    public CargoLoad Load { get; init; }

    public (AirCargoSetting Setting, int Value) AirCargo { get; init; }

    public (GunshipWeapon? Weapon, GunshipAttack? Attack) Gunship { get; init; }

    public AircraftLoad AircraftLoad { get; init; }

    /// <summary>Transport helicopters also land under heavy known fire.</summary>
    public bool PressesOn { get; init; }

    public bool AppendOrders { get; init; }
    public uint ExpectedInfrastructureRevision { get; init; }
    public static PlayerActionRequest RepairBridge(EntityId engineer, EntityId bridge, EntityId source, uint revision) =>
        new(PlayerActionRequestKind.RepairBridge, BuildingId.None, source, RecipeId.None,
            UnitId.None, EntityId.Invalid, false, ProductionPriority.Normal,
            ProductionRequestMode.OneShot, ResourceId.None, 0, TacticalEntities: [engineer], TacticalTarget: bridge)
        { ExpectedInfrastructureRevision = revision };

    public ConveyorRoutingPreference RoutingPreference { get; init; }
    public uint ExpectedRoutingRevision { get; init; }
    public static PlayerActionRequest SetConveyorRouting(EntityId splitter,
        ConveyorRoutingPreference preference, uint expectedRevision) =>
        new(PlayerActionRequestKind.SetConveyorRouting, BuildingId.None, splitter, RecipeId.None,
            UnitId.None, EntityId.Invalid, false, ProductionPriority.Normal,
            ProductionRequestMode.OneShot, ResourceId.None, 0)
        { RoutingPreference = preference, ExpectedRoutingRevision = expectedRevision };

    public OperationsRuleDefinition RuleDefinition { get; init; }
    public OperationsRuleOperation RuleOperation { get; init; }
    public uint ExpectedRuleRevision { get; init; }

    public static PlayerActionRequest OperationsRule(OperationsRuleOperation operation,
        OperationsRuleDefinition definition, uint expectedRevision, bool enabled) =>
        new(PlayerActionRequestKind.SubmitOperationsRule, BuildingId.None, definition.Facility,
            RecipeId.None, UnitId.None, EntityId.Invalid, false, ProductionPriority.Normal,
            ProductionRequestMode.OneShot, ResourceId.None, 0, Enabled: enabled)
        { RuleDefinition = definition, RuleOperation = operation, ExpectedRuleRevision = expectedRevision };

    public static PlayerActionRequest BeginBuildingPlacement(
        BuildingId buildingId) =>
        new(
            PlayerActionRequestKind.BeginBuildingPlacement,
            buildingId,
            EntityId.Invalid,
            RecipeId.None,
            UnitId.None,
            EntityId.Invalid,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0);

    public static PlayerActionRequest QueueProduction(
        EntityId facility,
        RecipeId recipeId,
        ProductionPriority priority,
        ProductionRequestMode mode,
        ResourceId desiredStockResourceId,
        double desiredStockQuantity) =>
        new(
            PlayerActionRequestKind.QueueProduction,
            BuildingId.None,
            facility,
            recipeId,
            UnitId.None,
            EntityId.Invalid,
            false,
            priority,
            mode,
            desiredStockResourceId,
            desiredStockQuantity);

    public static PlayerActionRequest SetProductionPaused(
        EntityId requestEntity,
        bool paused) =>
        new(
            PlayerActionRequestKind.SetProductionPaused,
            BuildingId.None,
            EntityId.Invalid,
            RecipeId.None,
            UnitId.None,
            requestEntity,
            paused,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0);

    public static PlayerActionRequest CancelProduction(
        EntityId requestEntity) =>
        new(
            PlayerActionRequestKind.CancelProduction,
            BuildingId.None,
            EntityId.Invalid,
            RecipeId.None,
            UnitId.None,
            requestEntity,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0);

    public static PlayerActionRequest QueueUnitProduction(
        EntityId facility,
        UnitId unitId,
        ProductionPriority priority,
        int count = 1) =>
        new(
            PlayerActionRequestKind.QueueUnitProduction,
            BuildingId.None,
            facility,
            RecipeId.None,
            unitId,
            EntityId.Invalid,
            false,
            priority,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0) { UnitCount = count };

    /// <summary>The factory keeps building this unit. Without a unit the repeat order ends.</summary>
    public static PlayerActionRequest RepeatUnitProduction(EntityId facility, UnitId unitId) =>
        new(PlayerActionRequestKind.RepeatUnitProduction, BuildingId.None, facility, RecipeId.None, unitId, EntityId.Invalid,
            false, ProductionPriority.Normal, ProductionRequestMode.OneShot, ResourceId.None, 0);

    public static PlayerActionRequest CancelUnitProduction(
        EntityId requestEntity) =>
        new(
            PlayerActionRequestKind.CancelUnitProduction,
            BuildingId.None,
            EntityId.Invalid,
            RecipeId.None,
            UnitId.None,
            requestEntity,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0);

    public static PlayerActionRequest CreateCargoConvoy(
        ReadOnlySpan<EntityId> trucks, ReadOnlySpan<EntityId> escorts) =>
        new(PlayerActionRequestKind.CreateCargoConvoy, BuildingId.None,
            EntityId.Invalid, RecipeId.None, UnitId.None, EntityId.Invalid,
            false, ProductionPriority.Normal, ProductionRequestMode.OneShot,
            ResourceId.None, 0,
            ConvoyTrucks: trucks.ToArray(), ConvoyEscorts: escorts.ToArray());

    public static PlayerActionRequest DissolveCargoConvoy(EntityId group) =>
        new(PlayerActionRequestKind.DissolveCargoConvoy, BuildingId.None,
            EntityId.Invalid, RecipeId.None, UnitId.None, EntityId.Invalid,
            false, ProductionPriority.Normal, ProductionRequestMode.OneShot,
            ResourceId.None, 0, ConvoyGroup: group);

    public static PlayerActionRequest SetStockPolicy(
        EntityId target,
        ResourceId resourceId,
        double minimum,
        double desiredTarget,
        double maximum,
        LogisticsStockPriority priority,
        bool enabled) =>
        new(
            PlayerActionRequestKind.SetStockPolicy,
            BuildingId.None,
            target,
            RecipeId.None,
            UnitId.None,
            EntityId.Invalid,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0,
            resourceId,
            minimum,
            desiredTarget,
            maximum,
            priority,
            enabled);

    public static PlayerActionRequest RemoveStockPolicy(
        EntityId policyEntity) =>
        new(
            PlayerActionRequestKind.RemoveStockPolicy,
            BuildingId.None,
            EntityId.Invalid,
            RecipeId.None,
            UnitId.None,
            policyEntity,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0);

    public static PlayerActionRequest SetAutomaticResupplyPolicy(
        EntityId target,
        double fuelThreshold,
        double ammunitionThreshold,
        bool enabled) =>
        new(
            PlayerActionRequestKind.SetAutomaticResupplyPolicy,
            BuildingId.None,
            target,
            RecipeId.None,
            UnitId.None,
            EntityId.Invalid,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0,
            ResourceId.None,
            0.0,
            0.0,
            0.0,
            LogisticsStockPriority.Normal,
            enabled,
            fuelThreshold,
            ammunitionThreshold);

    public static PlayerActionRequest RequestResupply(
        EntityId target) =>
        new(
            PlayerActionRequestKind.RequestResupply,
            BuildingId.None,
            target,
            RecipeId.None,
            UnitId.None,
            EntityId.Invalid,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0);

    public static PlayerActionRequest SetSupplyPriority(
        EntityId target,
        BattlefieldSupplyPriority priority) =>
        new(
            PlayerActionRequestKind.SetSupplyPriority,
            BuildingId.None,
            target,
            RecipeId.None,
            UnitId.None,
            EntityId.Invalid,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0,
            SupplyPriority: priority);

    public static PlayerActionRequest BeginAttackTargeting(
        IReadOnlyList<EntityId> entities) =>
        CreateTactical(
            PlayerActionRequestKind.BeginAttackTargeting,
            entities);

    public static PlayerActionRequest BeginAttackMoveTargeting(
        IReadOnlyList<EntityId> entities) =>
        CreateTactical(
            PlayerActionRequestKind.BeginAttackMoveTargeting,
            entities);

    public static PlayerActionRequest StopCombat(
        IReadOnlyList<EntityId> entities) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitStopCombat,
            entities);

    public static PlayerActionRequest HoldPosition(
        IReadOnlyList<EntityId> entities) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitHoldPosition,
            entities);

    public static PlayerActionRequest BeginRetreatTargeting(
        IReadOnlyList<EntityId> entities) =>
        CreateTactical(
            PlayerActionRequestKind.BeginRetreatTargeting,
            entities);

    public static PlayerActionRequest BeginFireMissionTargeting(
        IReadOnlyList<EntityId> entities) =>
        CreateTactical(
            PlayerActionRequestKind.BeginFireMissionTargeting,
            entities);

    public static PlayerActionRequest LaunchSmoke(IReadOnlyList<EntityId> entities) =>
        CreateTactical(PlayerActionRequestKind.LaunchSmoke, entities);

    /// <summary>The selected squads get into the selected vehicles, or into the ones nearby.</summary>
    public static PlayerActionRequest ReinforceSquads(IReadOnlyList<EntityId> entities) =>
        CreateTactical(PlayerActionRequestKind.ReinforceSquads, entities);

    public static PlayerActionRequest BoardVehicles(IReadOnlyList<EntityId> entities) =>
        CreateTactical(PlayerActionRequestKind.BoardVehicles, entities);

    public static PlayerActionRequest BeginUnloadTargeting(IReadOnlyList<EntityId> entities, bool underSmoke) =>
        CreateTactical(PlayerActionRequestKind.BeginUnloadTargeting, entities) with { Smoke = underSmoke };

    /// <summary>The vehicles drive to the place and let everybody out there.</summary>
    public static PlayerActionRequest Unload(IReadOnlyList<EntityId> entities, Vector3 place, FormationTemplate formation, bool underSmoke) =>
        CreateTactical(PlayerActionRequestKind.SubmitUnload, entities, tacticalWorldTarget: place, tacticalFormation: formation) with { Smoke = underSmoke };

    public static PlayerActionRequest BeginBringTargeting(IReadOnlyList<EntityId> entities) =>
        CreateTactical(PlayerActionRequestKind.BeginBringTargeting, entities);

    /// <summary>Trucks bring the squads to the place.</summary>
    public static PlayerActionRequest Bring(IReadOnlyList<EntityId> entities, Vector3 place, FormationTemplate formation) =>
        CreateTactical(PlayerActionRequestKind.SubmitBring, entities, tacticalWorldTarget: place, tacticalFormation: formation);

    public static PlayerActionRequest BeginHuntTargeting(IReadOnlyList<EntityId> entities) =>
        CreateTactical(PlayerActionRequestKind.BeginHuntTargeting, entities);

    /// <summary>The units look for light targets around the place.</summary>
    public static PlayerActionRequest Hunt(IReadOnlyList<EntityId> entities, Vector3 place, FormationTemplate formation) =>
        CreateTactical(PlayerActionRequestKind.SubmitHunt, entities, tacticalWorldTarget: place, tacticalFormation: formation);

    public static PlayerActionRequest SetCoverUse(IReadOnlyList<EntityId> entities, bool useCover) =>
        CreateTactical(useCover ? PlayerActionRequestKind.UseCover : PlayerActionRequestKind.StayInPlace, entities);

    public static PlayerActionRequest SetAutomaticSmoke(IReadOnlyList<EntityId> entities, bool automatic) =>
        CreateTactical(automatic ? PlayerActionRequestKind.SmokeWhenAimedAt : PlayerActionRequestKind.SmokeOnOrder, entities);

    public static PlayerActionRequest SetAdvance(IReadOnlyList<EntityId> entities, AdvanceBehaviour behaviour) =>
        CreateTactical(behaviour switch
        {
            AdvanceBehaviour.Fast => PlayerActionRequestKind.AdvanceFast,
            AdvanceBehaviour.Careful => PlayerActionRequestKind.AdvanceCareful,
            _ => PlayerActionRequestKind.AdvanceBalanced
        }, entities);

    /// <summary>Whom units with a choice between several groups of targets take first.</summary>
    public static PlayerActionRequest SetTargetChoice(IReadOnlyList<EntityId> entities, TargetChoice choice) =>
        CreateTactical(choice switch
        {
            TargetChoice.SpecialistsFirst => PlayerActionRequestKind.SpecialistsFirst,
            TargetChoice.Nearest => PlayerActionRequestKind.NearestFirst,
            _ => PlayerActionRequestKind.CrewsFirst
        }, entities);

    public static PlayerActionRequest BeginProtectTargeting(IReadOnlyList<EntityId> entities) =>
        CreateTactical(PlayerActionRequestKind.BeginProtectTargeting, entities);

    /// <summary>The units stay with an own unit and everybody who travels with it.</summary>
    public static PlayerActionRequest BeginDroneTargeting(IReadOnlyList<EntityId> entities, DroneOrderKind order) =>
        CreateTactical(PlayerActionRequestKind.BeginDroneTargeting, entities) with { Drone = order };

    /// <summary>Starts the drones of the selected teams, or gives a new task to those in the air.</summary>
    public static PlayerActionRequest SendDrone(IReadOnlyList<EntityId> entities, DroneOrderKind order, Vector3 place = default, EntityId target = default) =>
        CreateTactical(PlayerActionRequestKind.SubmitDrone, entities, tacticalWorldTarget: place) with { Drone = order, TacticalTarget = target };

    public static PlayerActionRequest SwitchJammer(IReadOnlyList<EntityId> entities, bool on) =>
        CreateTactical(PlayerActionRequestKind.SwitchJammer, entities) with { JammerOn = on };

    public static PlayerActionRequest BeginLiftTargeting(IReadOnlyList<EntityId> entities, LiftTask task) =>
        CreateTactical(PlayerActionRequestKind.BeginLiftTargeting, entities) with { Lift = task };

    /// <summary>Transport helicopters land, let squads down on ropes or fetch them. Squads of the selection fly with them.</summary>
    public static PlayerActionRequest SubmitLift(IReadOnlyList<EntityId> entities, LiftTask task, Vector3 place) =>
        CreateTactical(PlayerActionRequestKind.SubmitLift, entities, tacticalWorldTarget: place) with { Lift = task };

    public static PlayerActionRequest BeginDeliveryTargeting(IReadOnlyList<EntityId> entities, CargoLoad load) =>
        BeginLiftTargeting(entities, LiftTask.Deliver) with { Load = load };

    /// <summary>Transport helicopters carry a load from an own stock to the place.</summary>
    public static PlayerActionRequest Deliver(IReadOnlyList<EntityId> entities, CargoLoad load, Vector3 place) =>
        SubmitLift(entities, LiftTask.Deliver, place) with { Load = load };

    public static PlayerActionRequest BeginFlightTargeting(IReadOnlyList<EntityId> entities, FlightOrderKind kind) =>
        CreateTactical(PlayerActionRequestKind.BeginFlightTargeting, entities) with { Flight = kind };

    /// <summary>Gives aircraft a common task at a place, or with a unit that they attack or escort.</summary>
    public static PlayerActionRequest SubmitFlight(IReadOnlyList<EntityId> entities, FlightOrderKind kind, Vector3 place, EntityId target = default, float? heading = null) =>
        CreateTactical(PlayerActionRequestKind.SubmitFlight, entities, tacticalWorldTarget: place, tacticalTarget: target) with { Flight = kind, FlightHeading = heading };

    public static PlayerActionRequest SetAircraftLoad(IReadOnlyList<EntityId> entities, AircraftLoad load) =>
        CreateTactical(PlayerActionRequestKind.SetAircraftLoad, entities) with { AircraftLoad = load };

    public static PlayerActionRequest SetGunship(IReadOnlyList<EntityId> entities, GunshipWeapon? weapon, GunshipAttack? attack) =>
        CreateTactical(PlayerActionRequestKind.SetGunship, entities) with { Gunship = (weapon, attack) };

    public static PlayerActionRequest SetAirCargo(IReadOnlyList<EntityId> entities, AirCargoSetting setting, int value) =>
        CreateTactical(PlayerActionRequestKind.SetAirCargo, entities) with { AirCargo = (setting, value) };

    public static PlayerActionRequest SetLiftRisk(IReadOnlyList<EntityId> entities, bool pressesOn) =>
        CreateTactical(PlayerActionRequestKind.SetLiftRisk, entities) with { PressesOn = pressesOn };

    public static PlayerActionRequest SetFlightHeight(IReadOnlyList<EntityId> entities, FlightHeight height) =>
        CreateTactical(PlayerActionRequestKind.SetFlightHeight, entities) with { FlightHeight = height };

    public static PlayerActionRequest Protect(IReadOnlyList<EntityId> entities, EntityId target, Vector3 place) =>
        CreateTactical(PlayerActionRequestKind.SubmitProtect, entities, tacticalWorldTarget: place) with { TacticalTarget = target };

    public static PlayerActionRequest BeginSuppressAreaTargeting(
        IReadOnlyList<EntityId> entities) =>
        CreateTactical(
            PlayerActionRequestKind.BeginSuppressAreaTargeting,
            entities);

    public static PlayerActionRequest SuppressArea(
        IReadOnlyList<EntityId> entities,
        Vector3 center) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitSuppressArea,
            entities,
            tacticalWorldTarget: center);

    public static PlayerActionRequest CancelFireMission(
        IReadOnlyList<EntityId> entities) =>
        CreateTactical(
            PlayerActionRequestKind.CancelFireMission,
            entities);

    public static PlayerActionRequest Attack(
        IReadOnlyList<EntityId> entities,
        EntityId target) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitAttack,
            entities,
            tacticalTarget: target);

    public static PlayerActionRequest AttackMove(
        IReadOnlyList<EntityId> entities,
        Vector3 destination,
        FormationTemplate formation) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitAttackMove,
            entities,
            tacticalWorldTarget: destination,
            tacticalFormation: formation);

    public static PlayerActionRequest Retreat(
        IReadOnlyList<EntityId> entities,
        Vector3 destination,
        FormationTemplate formation) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitRetreat,
            entities,
            tacticalWorldTarget: destination,
            tacticalFormation: formation);

    public static PlayerActionRequest RetreatToRecovery(
        IReadOnlyList<EntityId> entities,
        FormationTemplate formation) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitRetreatToRecovery,
            entities,
            tacticalFormation: formation);

    public static PlayerActionRequest FireMission(
        IReadOnlyList<EntityId> entities,
        Vector3 coordinate,
        int requestedRounds) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitFireMissionCoordinate,
            entities,
            tacticalWorldTarget: coordinate,
            tacticalRounds: requestedRounds);

    public static PlayerActionRequest FireMission(
        IReadOnlyList<EntityId> entities,
        IntelligenceContactKey contactKey,
        int requestedRounds) =>
        CreateTactical(
            PlayerActionRequestKind.SubmitFireMissionContact,
            entities,
            tacticalContactKey: contactKey,
            tacticalRounds: requestedRounds);

    public static PlayerActionRequest StartTechnologyResearch(
        TechnologyId technologyId,
        EntityId facility,
        EntityId sourceInventory) =>
        new(
            PlayerActionRequestKind.StartTechnologyResearch,
            BuildingId.None,
            facility,
            RecipeId.None,
            UnitId.None,
            EntityId.Invalid,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0,
            TechnologyId: technologyId,
            TechnologySourceInventory: sourceInventory);

    public static PlayerActionRequest CancelTechnologyResearch(
        EntityId requestEntity) =>
        new(
            PlayerActionRequestKind.CancelTechnologyResearch,
            BuildingId.None,
            EntityId.Invalid,
            RecipeId.None,
            UnitId.None,
            requestEntity,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0);

    public static PlayerActionRequest Surrender() =>
        new(
            PlayerActionRequestKind.Surrender,
            BuildingId.None,
            EntityId.Invalid,
            RecipeId.None,
            UnitId.None,
            EntityId.Invalid,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0);

    private static PlayerActionRequest CreateTactical(
        PlayerActionRequestKind kind,
        IReadOnlyList<EntityId> entities,
        EntityId tacticalTarget = default,
        Vector3 tacticalWorldTarget = default,
        IntelligenceContactKey tacticalContactKey = default,
        int tacticalRounds = 0,
        FormationTemplate tacticalFormation = FormationTemplate.Compact) =>
        new(
            kind,
            BuildingId.None,
            EntityId.Invalid,
            RecipeId.None,
            UnitId.None,
            EntityId.Invalid,
            false,
            ProductionPriority.Normal,
            ProductionRequestMode.OneShot,
            ResourceId.None,
            0.0,
            TacticalEntities:
                entities?.ToArray() ??
                throw new ArgumentNullException(nameof(entities)),
            TacticalTarget: tacticalTarget,
            TacticalWorldTarget: tacticalWorldTarget,
            TacticalContactKey: tacticalContactKey,
            TacticalRounds: tacticalRounds,
            TacticalFormation: tacticalFormation);
}
