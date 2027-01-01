using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Simulation;

namespace ForgeLine.Game;

public enum SkirmishStrategicState : byte
{
    Bootstrap = 1,
    Recovering = 2,
    Expanding = 3,
    Mobilizing = 4,
    Defending = 5,
    Attacking = 6,
    Resupplying = 7
}

public enum SkirmishStrategicGoal : byte
{
    EstablishPower = 1,
    SecureResources = 2,
    EstablishStorage = 3,
    EstablishIndustry = 4,
    EstablishProduction = 5,
    Expand = 6,
    Scout = 7,
    Defend = 8,
    PrepareOffensive = 9,
    AttackObjective = 10,
    RecoverEconomy = 11,
    RecoverSupply = 12
}

public sealed record SkirmishOpponentConfiguration
{
    public SkirmishRaidConfiguration Raids { get; init; } = new();

    public uint ReactionCadenceTicks { get; init; } = 20;

    public double Aggression { get; init; } = 0.65;

    public double ExpansionReadinessThreshold { get; init; } = 0.55;

    public double OffensiveReadinessThreshold { get; init; } = 0.68;

    public double RetreatThreshold { get; init; } = 0.28;

    public double ResupplyThreshold { get; init; } = 0.30;

    public double OffensiveFuelThreshold { get; init; } = 0.55;

    public int MinimumAttackUnits { get; init; } = 5;

    public int MaximumAttackUnits { get; init; } = 12;

    public int MinimumObjectivePressureUnits { get; init; } = 1;

    public int MaximumQueuedUnitsPerFacility { get; init; } = 2;

    public int MinimumCargoTrucks { get; init; } = 2;

    public int MinimumSupplyTrucks { get; init; } = 1;

    public int ResolveMatureSupplyTruckTarget(
        int supplyDepotCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(
            supplyDepotCount);

        return Math.Max(
            MinimumSupplyTrucks,
            Math.Min(
                supplyDepotCount,
                3));
    }

    public float DefensiveRadiusMeters { get; init; } = 520.0f;

    public float ObjectivePressureLeashMeters { get; init; } = 220.0f;

    public uint ArtilleryCadenceTicks { get; init; } = 80;

    /// <summary>The combat tools that this opponent uses.</summary>
    public OpponentTools Tools { get; init; } = OpponentTools.All;

    /// <summary>The style of the commander on top of the difficulty.</summary>
    public SkirmishCommanderPolicy Commander { get; init; } = new();

    /// <summary>How much sectors count against the enemy base in a Front Line match. Zero ignores them.</summary>
    public double SectorGoalWeight { get; init; } = 1;

    /// <summary>The path that the opponent finishes besides what its units need. Basics is none and is not written.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public TechnologyPath ResearchPath { get; init; }

    /// <summary>How long the opponent waits for a tank and a supply truck before it attacks without them.</summary>
    public uint OffensivePatienceTicks { get; init; } = 3_600;

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Raids);
        Raids.Validate();
        ArgumentNullException.ThrowIfNull(Commander);
        Commander.Validate();
        if (!double.IsFinite(SectorGoalWeight) || SectorGoalWeight < 0) throw new ArgumentOutOfRangeException(nameof(SectorGoalWeight));
        if (!Enum.IsDefined(ResearchPath)) throw new ArgumentOutOfRangeException(nameof(ResearchPath));
        if ((Tools & ~OpponentTools.All) != 0) throw new ArgumentOutOfRangeException(nameof(Tools));
        ArgumentOutOfRangeException.ThrowIfZero(ReactionCadenceTicks);
        ValidateFraction(Aggression, nameof(Aggression));
        ValidateFraction(
            ExpansionReadinessThreshold,
            nameof(ExpansionReadinessThreshold));
        ValidateFraction(
            OffensiveReadinessThreshold,
            nameof(OffensiveReadinessThreshold));
        ValidateFraction(
            RetreatThreshold,
            nameof(RetreatThreshold));
        ValidateFraction(
            ResupplyThreshold,
            nameof(ResupplyThreshold));
        ValidateFraction(
            OffensiveFuelThreshold,
            nameof(OffensiveFuelThreshold));

        if (OffensiveFuelThreshold <
            ResupplyThreshold)
        {
            throw new InvalidOperationException(
                "Offensive fuel threshold must not be below the general resupply threshold.");
        }

        if (RetreatThreshold >= OffensiveReadinessThreshold)
        {
            throw new InvalidOperationException(
                "Retreat threshold must remain below offensive readiness.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(
            MinimumAttackUnits,
            1);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            MaximumAttackUnits,
            MinimumAttackUnits);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            MinimumObjectivePressureUnits,
            1);

        if (MinimumObjectivePressureUnits >
            MaximumAttackUnits)
        {
            throw new InvalidOperationException(
                "Objective-pressure unit minimum cannot exceed the maximum attack force.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(
            MaximumQueuedUnitsPerFacility,
            1);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            MinimumCargoTrucks,
            1);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            MinimumSupplyTrucks,
            1);
        ArgumentOutOfRangeException.ThrowIfZero(
            ArtilleryCadenceTicks);
        ArgumentOutOfRangeException.ThrowIfZero(OffensivePatienceTicks);

        if (!float.IsFinite(DefensiveRadiusMeters) ||
            DefensiveRadiusMeters <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(DefensiveRadiusMeters));
        }

        if (!float.IsFinite(ObjectivePressureLeashMeters) ||
            ObjectivePressureLeashMeters <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ObjectivePressureLeashMeters));
        }
    }

    private static void ValidateFraction(
        double value,
        string parameterName)
    {
        if (!double.IsFinite(value) ||
            value < 0.0 ||
            value > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                parameterName);
        }
    }
}

public readonly record struct SkirmishOpponentController
{
    public SkirmishOpponentController(
        PlayerId player,
        FactionId faction,
        EntityId preferredConstructionSource,
        Vector3 homePosition)
    {
        if (!player.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(player));
        }

        if (!faction.IsSpecified)
        {
            throw new ArgumentOutOfRangeException(nameof(faction));
        }

        if (!preferredConstructionSource.IsValid)
        {
            throw new ArgumentOutOfRangeException(
                nameof(preferredConstructionSource));
        }

        if (!IsFinite(homePosition))
        {
            throw new ArgumentOutOfRangeException(
                nameof(homePosition));
        }

        Player = player;
        Faction = faction;
        PreferredConstructionSource =
            preferredConstructionSource;
        HomePosition = homePosition;
    }

    public PlayerId Player { get; }

    public FactionId Faction { get; }

    public EntityId PreferredConstructionSource { get; }

    public Vector3 HomePosition { get; }


    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z);
}

public readonly record struct SkirmishOpponentState(
    SkirmishStrategicState StrategicState,
    SkirmishStrategicGoal ActiveGoal,
    SimulationTick LastDecisionTick,
    SimulationTick LastArtilleryTick,
    int ExpansionSiteCursor,
    int ScoutSiteCursor,
    int DecisionsTaken)
{
    public bool DeepOffensiveCommitted { get; init; }

    /// <summary>When the opponent last had an attack under way.</summary>
    public SimulationTick LastOffensiveTick { get; init; }

    /// <summary>The current attack goes on without a tank or a supply truck, because waiting for them took too long.</summary>
    public bool LastPush { get; init; }

    /// <summary>Since when the opponent gathers a force that is larger than usual. Zero while it does not, and then it is not written.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public ulong GatheringSince { get; init; }

    public static SkirmishOpponentState Initial =>
        new(
            SkirmishStrategicState.Bootstrap,
            SkirmishStrategicGoal.EstablishPower,
            SimulationTick.Zero,
            SimulationTick.Zero,
            ExpansionSiteCursor: 0,
            ScoutSiteCursor: 0,
            DecisionsTaken: 0);
}

public readonly record struct SkirmishEconomyAssessment(
    double FerrousOre,
    double Volatiles,
    double Silicates,
    double Steel,
    double Fuel,
    double Electronics,
    double Ammunition,
    double PowerGeneration,
    double PowerDemand,
    int OfflineConsumers,
    int ActiveConstructionSites,
    int ProductionFacilities,
    int UnitProductionFacilities,
    double HealthScore)
{
    public bool PowerConstrained =>
        PowerDemand > 0.0 &&
        PowerGeneration < PowerDemand;

    public bool RawResourceConstrained =>
        FerrousOre < 120.0 ||
        Volatiles < 80.0 ||
        Silicates < 80.0;
}

public readonly record struct SkirmishForceAssessment(
    int TotalUnits,
    int CombatUnits,
    int Scouts,
    int Tanks,
    int Artillery,
    int CargoTrucks,
    int SupplyTrucks,
    double AverageReadiness,
    double MinimumSupply,
    int KnownHostileContacts,
    int CurrentHostileContacts);

public readonly record struct SkirmishOpponentWorkMetrics(
    long Executions,
    long OwnedStateCaptures,
    long IntelligenceCaptures,
    long EconomyAssessments,
    long ForceAssessments,
    long DecisionEvaluations,
    long NonDecisionEvaluations,
    long ScratchStatesCreated,
    long ScratchStatesReleased);

public enum SkirmishOperationalObjective : byte
{
    None = 0,
    StabilizeEconomy = 1,
    EstablishInfrastructure = 2,
    Expand = 3,
    Defend = 4,
    RecoverForce = 5,
    Reconnoiter = 6,
    PrepareOffensive = 7,
    PressureObjective = 8
}

[Flags]
public enum SkirmishSupplyRequirement : byte
{
    None = 0,
    Fuel = 1 << 0,
    Ammunition = 1 << 1,
    Repair = 1 << 2
}

public enum SkirmishRetreatReason : byte
{
    None = 0,
    LowReadiness = 1,
    LowFuel = 2,
    LowAmmunition = 3,
    LowFuelAndAmmunition = 4,
    RepairRequired = 5,
    RepairAndSupply = 6
}

public enum SkirmishOffensiveAdmissionReason : byte
{
    Ready = 0,
    InsufficientCombatUnits = 1,
    InsufficientReadyUnits = 2,
    InsufficientObjectivePressure = 3,
    MissingForwardSupply = 4
}

public readonly record struct SkirmishOffensiveAdmissionReadModel(
    SkirmishOffensiveAdmissionReason Reason,
    int CombatUnitCount,
    int EligibleAttackerCount,
    int ObjectivePressureUnitCount,
    bool ForwardSupplyReady)
{
    public bool IsReady =>
        Reason == SkirmishOffensiveAdmissionReason.Ready;
}

public readonly record struct SkirmishGroupObjectiveReadModel(
    EntityId Group,
    CombatOrderKind Order,
    Vector3 Destination,
    bool HasDestination,
    EntityId ExplicitTarget,
    FormationTemplate Formation,
    int InitialMemberCount,
    int SurvivingMemberCount)
{
    public bool IsSpecified =>
        Group.IsValid;
}

public readonly record struct SkirmishOpponentDebugReadModel(
    EntityId Controller,
    PlayerId Player,
    SkirmishStrategicState StrategicState,
    SkirmishStrategicGoal ActiveGoal,
    SkirmishEconomyAssessment Economy,
    SkirmishForceAssessment Force,
    Vector3 HomePosition,
    Vector3 ChosenObjective,
    bool HasChosenObjective,
    SimulationTick LastDecisionTick,
    int DecisionsTaken,
    SkirmishOperationalObjective OperationalObjective =
        SkirmishOperationalObjective.None,
    SkirmishGroupObjectiveReadModel GroupObjective = default,
    SkirmishSupplyRequirement SupplyRequirement =
        SkirmishSupplyRequirement.None,
    SkirmishRetreatReason RetreatReason =
        SkirmishRetreatReason.None,
    SkirmishOffensiveAdmissionReadModel OffensiveAdmission =
        default,
    SkirmishRaidReadModel Raid = default,
    SkirmishResearchReadModel Research = default);
