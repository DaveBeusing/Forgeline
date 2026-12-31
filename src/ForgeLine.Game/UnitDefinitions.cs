using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Navigation;

namespace ForgeLine.Game;

public readonly record struct UnitId(uint Value) : IComparable<UnitId>
{
    public static UnitId None => default;

    public bool IsSpecified => Value != 0;

    public int CompareTo(UnitId other) => Value.CompareTo(other.Value);

    public static bool operator <(UnitId left, UnitId right) =>
        left.CompareTo(right) < 0;

    public static bool operator <=(UnitId left, UnitId right) =>
        left.CompareTo(right) <= 0;

    public static bool operator >(UnitId left, UnitId right) =>
        left.CompareTo(right) > 0;

    public static bool operator >=(UnitId left, UnitId right) =>
        left.CompareTo(right) >= 0;

    public override string ToString() =>
        Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public static class UnitIds
{
    public static readonly UnitId RifleSquad = new(1);
    public static readonly UnitId CombatEngineer = new(2);
    public static readonly UnitId ScoutVehicle = new(3);
    public static readonly UnitId MainBattleTank = new(4);
    public static readonly UnitId MobileArtillery = new(5);
    public static readonly UnitId CargoTruck = new(6);
    public static readonly UnitId SupplyTruck = new(7);
    public static readonly UnitId MachineGunTeam = new(8);
    public static readonly UnitId AntiTankTeam = new(9);
    public static readonly UnitId MortarTeam = new(10);
    public static readonly UnitId InfantryFightingVehicle = new(11);
    public static readonly UnitId FieldMedic = new(12);
    public static readonly UnitId FlakTank = new(20);
    public static readonly UnitId ReconTeam = new(21);
    public static readonly UnitId MarksmanTeam = new(22);
    public static readonly UnitId PatrolVehicle = new(23);
    public static readonly UnitId AssaultSquad = new(24);
    public static readonly UnitId TroopTruck = new(25);
    public static readonly UnitId ArmouredCarrier = new(26);
    public static readonly UnitId MissileCarrier = new(27);
    public static readonly UnitId LightTank = new(28);
    public static readonly UnitId AssaultTank = new(29);
    public static readonly UnitId AirDefenceTeam = new(30);
    public static readonly UnitId AirDefenceLauncher = new(31);
    public static readonly UnitId ReconDrone = new(40);
    public static readonly UnitId DroneTeam = new(41);
    public static readonly UnitId AttackDrone = new(42);
    public static readonly UnitId JammingVehicle = new(43);
    public static readonly UnitId TransportHelicopter = new(44);
    public static readonly UnitId Gunship = new(45);
    public static readonly UnitId GroundAttackAircraft = new(46);
    public static readonly UnitId Fighter = new(47);
}

[Flags]
public enum UnitProductionCapability : byte
{
    None = 0,
    Infantry = 1 << 0,
    Vehicle = 1 << 1,
    Logistics = 1 << 2,
    /// <summary>Helicopters. They start from the deck of the building.</summary>
    Air = 1 << 3,
    /// <summary>Aircraft that need a runway. They start on a stand of the airfield.</summary>
    Runway = 1 << 4,
    /// <summary>No building makes it. Another unit starts it in the field.</summary>
    Field = 1 << 7,
    All = Infantry | Vehicle | Logistics | Air | Runway
}

public readonly record struct UnitResourceCost
{
    public UnitResourceCost(ResourceId resourceId, double quantity)
    {
        if (!resourceId.IsSpecified)
        {
            throw new ArgumentException(
                "Unit costs require a stable resource ID.",
                nameof(resourceId));
        }

        if (!double.IsFinite(quantity) || quantity <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity));
        }

        ResourceId = resourceId;
        Quantity = quantity;
    }

    public ResourceId ResourceId { get; }

    public double Quantity { get; }
}

public sealed record UnitDefinition
{
    public required UnitId Id { get; init; }

    public required FactionId Faction { get; init; }

    public required string Key { get; init; }

    public required string DisplayName { get; init; }

    public required UnitProductionCapability RequiredProductionCapability
    {
        get;
        init;
    }

    public TechnologyCapabilityId RequiredTechnologyCapability { get; init; } =
        TechnologyCapabilityId.None;

    public required uint ProductionTicks { get; init; }

    public required IReadOnlyList<UnitResourceCost> Costs { get; init; }

    public required NavigationMovementClass MovementClass { get; init; }

    public required GroundMovement Movement { get; init; }

    /// <summary>Only for units that fly. Left out of the content identity while no unit does.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AirMovement? Flight { get; init; }

    /// <summary>Only for drones that need a team nearby. They carry no fuel or ammunition, because their time is limited.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DroneLinkSetup? Link { get; init; }

    /// <summary>The drone that this unit carries. Its costs include the first one.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public UnitId LaunchedDrone { get; init; }

    /// <summary>How many drones it carries as its weapon. Zero for a team with one drone for reconnaissance.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int AttackDrones { get; init; }

    /// <summary>Breaks the links of drones around it. Null for units without a jammer.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public JammerSetup? Jammer { get; init; }

    /// <summary>The unit fires only with its own radar, which the player can switch off. Null for all others.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LauncherRadarSetup? LauncherRadar { get; init; }

    public required Vector3 VisualScale { get; init; }

    public required uint VisualId { get; init; }

    public required TargetClass TargetClass { get; init; }

    /// <summary>
    /// What the unit is there for. Not part of the content identity: the program decided it by ID before, and saved
    /// matches must still load.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public UnitRole Roles { get; init; }

    /// <summary>Soldiers of a full squad, or 0 for vehicles. Not part of the content identity, like <see cref="Roles"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public byte Soldiers { get; init; }

    public required double MaximumHealth { get; init; }

    public ArmorProfileId ArmorProfileId { get; init; }

    public WeaponId WeaponId { get; init; }

    public WeaponId ArtilleryWeaponId { get; init; }

    public float VisualSensorRangeMeters { get; init; }

    public int VisualSensorUpdateIntervalTicks { get; init; } = 1;

    /// <summary>
    /// The part of their range from which enemies detect the unit while it neither moves nor fires. 0 means that it cannot
    /// hide. Left out of the content identity while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float StillDetectionFactor { get; init; }

    /// <summary>Only for units that see farther ahead once they stand still. Some of them also mark targets for the guns.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ObservationSetup? Observation { get; init; }

    public float RadarDetectionRangeMeters { get; init; }

    public float RadarIdentificationRangeMeters { get; init; }

    public int RadarUpdateIntervalTicks { get; init; } = 4;

    /// <summary>The radar finds only targets in flight. Left out of the content identity while it is not set.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RadarSeesOnlyAir { get; init; }

    /// <summary>The weapon sits on a mount that needs time to turn.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasGunMount { get; init; }

    public double FuelCapacity { get; init; }

    public double AmmunitionCapacity { get; init; }

    public double FuelConsumptionPerMeter { get; init; }

    /// <summary>Smoke charges of the vehicle's launcher. 0 means that it has none.</summary>
    public int SmokeCharges { get; init; }

    /// <summary>Burning lures that lead missiles away from an aircraft. A helipad refills them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int Flares { get; init; }

    /// <summary>The three weapons of a gunship. Its missiles are also its main weapon.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public GunshipArms? Arms { get; init; }

    /// <summary>What an aircraft can carry below its wings besides its gun.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AircraftLoads? Loads { get; init; }

    /// <summary>The missiles and the gun of a fighter, which hunts other aircraft on its own.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public FighterArms? Fighter { get; init; }

    /// <summary>Seconds for a full tank and full weapons on an airfield, or nothing for the usual time.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double? ServiceSeconds { get; init; }

    /// <summary>How many squads the vehicle can carry.</summary>
    public int PassengerCapacity { get; init; }

    /// <summary>
    /// How fast squads inside fire compared with squads outside. 0 means that the vehicle is closed. Left out of the content
    /// identity while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float PassengerFire { get; init; }

    /// <summary>
    /// Squads leave on the side away from the enemy, the standing hull is cover, and the vehicle behaves as it was told once they
    /// are out. Left out of the content identity while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool SideDoors { get; init; }

    /// <summary>
    /// Loads its rack one missile after the other and leaves its place after it has fired. Left out of the content identity
    /// while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ChangesPosition { get; init; }

    /// <summary>
    /// The vehicle fires while it drives, with this share of its rate of fire, and takes the order to hunt. Left out of the content
    /// identity while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float DrivingFire { get; init; }

    /// <summary>
    /// A machine gun that fires at infantry on its own. Left out of the content identity while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public WeaponId SecondWeaponId { get; init; }

    /// <summary>
    /// Rollers in front of the hull open wire, mines and walls. Left out of the content identity while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasMineRoller { get; init; }

    /// <summary>
    /// A repair takes this many times longer and as much more material. Left out of the content identity while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float RepairFactor { get; init; }

    /// <summary>
    /// Share of its speed that the unit loses beside the roads. Left out of the content identity while it is not set.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float OffRoadSlowdown { get; init; }

    /// <summary>Material for new soldiers that the vehicle carries from the start. Its costs include it.</summary>
    public IReadOnlyList<UnitResourceCost> ReplacementStock { get; init; } = [];

    /// <summary>What the unit gains with every rank.</summary>
    public RankBonus RankBonus { get; init; } = RankBonus.Default;

    /// <summary>Only for weapons that must be set up before they fire.</summary>
    public WeaponSetup? Setup { get; init; }

    /// <summary>Only for squads that throw grenades and place charges. Left out of the content identity while no unit does.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AssaultKit? Assault { get; init; }

    /// <summary>Must be set exactly for units whose missiles find the target by themselves. Left out of the content identity while it is not set.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasSeeker { get; init; }

    /// <summary>Must be set exactly for units whose weapon fires guided missiles.</summary>
    public bool SteersMissiles { get; init; }

    public double InitialFuelFraction { get; init; } = 1.0;

    public double InitialAmmunitionFraction { get; init; } = 1.0;

    public BattlefieldSupplyPriority SupplyPriority { get; init; } =
        BattlefieldSupplyPriority.Normal;

    public bool AutomaticResupply { get; init; } = true;

    public double CargoCapacity { get; init; }

    public bool IsSupplyTruck { get; init; }

    public double SupplyFuelTarget { get; init; }

    public double SupplyAmmunitionTarget { get; init; }

    public float SupplyLoadRangeMeters { get; init; } = 12.0f;

    public float SupplyRangeMeters { get; init; } = 16.0f;

    public int TargetPriority { get; init; }

    public bool IsCargoTransport => CargoCapacity > 0.0;

    /// <summary>Hovers, burns fuel and needs a pad to fill up.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsHelicopter => Flight is { Hovers: true } && Link is null;

    /// <summary>Cannot hover, burns fuel and needs a runway.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsAircraft => Flight is { Hovers: false } && Link is null;

    public bool HasDirectWeapon => WeaponId.IsSpecified;

    public bool HasArtilleryWeapon => ArtilleryWeaponId.IsSpecified;

    public bool HasRadar => RadarDetectionRangeMeters > 0.0f;

    public void Validate()
    {
        if (!Id.IsSpecified)
        {
            throw new InvalidOperationException(
                "Unit definitions require a stable ID.");
        }

        if (!Faction.IsSpecified)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' requires a valid faction.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Key);
        ArgumentException.ThrowIfNullOrWhiteSpace(DisplayName);

        if (Link is not null != (RequiredProductionCapability == UnitProductionCapability.Field) ||
            Link is { } link && (!link.IsValid || Flight is not { MinimumSpeed: 0.0f }))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' must have a link and hover if, and only if, another unit starts it.");
        }

        if (Roles.Has(UnitRole.Helicopter) != IsHelicopter || RequiredProductionCapability == UnitProductionCapability.Air && !IsHelicopter)
            throw new InvalidOperationException($"Unit '{Key}' must hover without a link if, and only if, it is a helicopter.");

        if (Roles.Has(UnitRole.Aircraft) != IsAircraft || RequiredProductionCapability == UnitProductionCapability.Runway && !IsAircraft)
            throw new InvalidOperationException($"Unit '{Key}' must need a runway if, and only if, it is an aircraft.");

        if (RequiredProductionCapability == UnitProductionCapability.None ||
            (RequiredProductionCapability & ~(UnitProductionCapability.All | UnitProductionCapability.Field)) != 0 ||
            (((byte)RequiredProductionCapability &
              ((byte)RequiredProductionCapability - 1)) != 0))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' requires exactly one supported production capability.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(PassengerCapacity);
        ArgumentOutOfRangeException.ThrowIfNegative(Flares);
        if (Flares > 0 && Flight is null) throw new InvalidOperationException($"Unit '{Key}' has flares, but does not fly.");
        if (!(OffRoadSlowdown is >= 0 and < 1)) throw new InvalidOperationException($"Unit '{Key}' can lose only a part of its speed beside the roads.");
        if (!(PassengerFire is >= 0 and <= 1) || PassengerFire > 0 && PassengerCapacity == 0)
            throw new InvalidOperationException($"Unit '{Key}' lets passengers fire at an invalid speed, or has no room for them.");
        if (!(DrivingFire is >= 0 and <= 1) || DrivingFire > 0 && !WeaponId.IsSpecified)
            throw new InvalidOperationException($"Unit '{Key}' fires at an invalid speed while it drives, or has no gun for it.");
        if (SecondWeaponId.IsSpecified && !WeaponId.IsSpecified) throw new InvalidOperationException($"Unit '{Key}' has a second gun, but no first one.");
        if (RepairFactor != 0 && !(RepairFactor is >= 1 and <= 10)) throw new InvalidOperationException($"Unit '{Key}' takes an invalid time to repair.");
        if (SideDoors && PassengerCapacity == 0) throw new InvalidOperationException($"Unit '{Key}' has doors for squads, but no room for them.");
        ArgumentNullException.ThrowIfNull(ReplacementStock);
        if (ReplacementStock.Any(item => !Costs.Any(cost => cost.ResourceId == item.ResourceId && cost.Quantity >= item.Quantity)))
            throw new InvalidOperationException($"Unit '{Key}' starts with material that its costs do not contain.");

        if (Assault is { } kit && (!kit.IsValid || TargetClass != TargetClass.Infantry))
            throw new InvalidOperationException($"Unit '{Key}' has an invalid assault kit, or is not on foot.");

        if (!RankBonus.IsValid) throw new InvalidOperationException($"Unit '{Key}' has an invalid bonus for its ranks.");

        if (ProductionTicks == 0)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' requires at least one production tick.");
        }

        ArgumentNullException.ThrowIfNull(Costs);
        if (Costs.Count == 0)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' requires at least one production resource.");
        }

        var resourceIds = new HashSet<ResourceId>();
        for (int index = 0; index < Costs.Count; index++)
        {
            if (!resourceIds.Add(Costs[index].ResourceId))
            {
                throw new InvalidOperationException(
                    $"Unit '{Key}' contains duplicate resource costs.");
            }
        }

        if (!Enum.IsDefined(MovementClass))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has an invalid movement class.");
        }

        if (!IsFinitePositive(VisualScale))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has invalid presentation scale.");
        }

        if (VisualId == 0)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' requires a non-zero visual ID.");
        }

        if (!Enum.IsDefined(TargetClass))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has an invalid target class.");
        }

        if (Roles == UnitRole.None)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' requires at least one role.");
        }

        if (Roles.Has(UnitRole.Infantry) != (Soldiers > 0) ||
            Roles.Has(UnitRole.Infantry) != (TargetClass == TargetClass.Infantry))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' must have soldiers and the target class of infantry if, and only if, its role is infantry.");
        }

        if (Roles.Has(UnitRole.SupplyTruck) != IsSupplyTruck ||
            Roles.Has(UnitRole.CargoTruck) != (IsCargoTransport && !IsSupplyTruck))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has a truck role that does not match its cargo.");
        }

        if (!double.IsFinite(MaximumHealth) || MaximumHealth <= 0.0)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' requires positive finite health.");
        }

        if (!float.IsFinite(VisualSensorRangeMeters) ||
            VisualSensorRangeMeters < 0.0f)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has an invalid visual sensor range.");
        }

        if (!float.IsFinite(StillDetectionFactor) || StillDetectionFactor is < 0.0f or >= 1.0f)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has an invalid detection range while it is still.");
        }

        if (Observation is { } observation && (!observation.IsValid || observation.RangeMeters < VisualSensorRangeMeters))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has an invalid observation post.");
        }

        if (VisualSensorRangeMeters > 0.0f &&
            VisualSensorUpdateIntervalTicks < 1)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has an invalid visual sensor update interval.");
        }

        if (!float.IsFinite(RadarDetectionRangeMeters) ||
            RadarDetectionRangeMeters < 0.0f ||
            !float.IsFinite(RadarIdentificationRangeMeters) ||
            RadarIdentificationRangeMeters < 0.0f ||
            RadarIdentificationRangeMeters > RadarDetectionRangeMeters)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has invalid radar ranges.");
        }

        if (HasRadar && RadarUpdateIntervalTicks < 1)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has an invalid radar update interval.");
        }

        if (Link is null)
        {
            ValidatePositiveFinite(FuelCapacity, nameof(FuelCapacity));
            ValidatePositiveFinite(AmmunitionCapacity, nameof(AmmunitionCapacity));
        }

        if (!double.IsFinite(FuelConsumptionPerMeter) ||
            FuelConsumptionPerMeter < 0.0)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has invalid fuel consumption.");
        }

        ValidateFraction(InitialFuelFraction, nameof(InitialFuelFraction));
        ValidateFraction(
            InitialAmmunitionFraction,
            nameof(InitialAmmunitionFraction));

        if (Setup is { } setup && (!HasDirectWeapon && !HasArtilleryWeapon || setup.Ticks <= 0))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' sets up a weapon that it does not have, or in no time.");
        }

        if (!Enum.IsDefined(SupplyPriority))
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has an invalid supply priority.");
        }

        if (!double.IsFinite(CargoCapacity) || CargoCapacity < 0.0)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' has invalid cargo capacity.");
        }

        if (IsSupplyTruck && !IsCargoTransport)
        {
            throw new InvalidOperationException(
                $"Unit '{Key}' is a supply truck without cargo capacity.");
        }

        if (IsSupplyTruck)
        {
            ValidatePositiveFinite(
                SupplyFuelTarget,
                nameof(SupplyFuelTarget));
            ValidatePositiveFinite(
                SupplyAmmunitionTarget,
                nameof(SupplyAmmunitionTarget));

            if (!float.IsFinite(SupplyLoadRangeMeters) ||
                SupplyLoadRangeMeters <= 0.0f ||
                !float.IsFinite(SupplyRangeMeters) ||
                SupplyRangeMeters <= 0.0f)
            {
                throw new InvalidOperationException(
                    $"Unit '{Key}' has invalid supply ranges.");
            }

            if (SupplyFuelTarget + SupplyAmmunitionTarget >
                CargoCapacity)
            {
                throw new InvalidOperationException(
                    $"Unit '{Key}' supply targets exceed cargo capacity.");
            }
        }
    }

    private static void ValidatePositiveFinite(
        double value,
        string propertyName)
    {
        if (!double.IsFinite(value) || value <= 0.0)
        {
            throw new InvalidOperationException(
                $"Unit property '{propertyName}' must be positive and finite.");
        }
    }

    private static void ValidateFraction(
        double value,
        string propertyName)
    {
        if (!double.IsFinite(value) ||
            value < 0.0 ||
            value > 1.0)
        {
            throw new InvalidOperationException(
                $"Unit property '{propertyName}' must be between zero and one.");
        }
    }

    private static bool IsFinitePositive(Vector3 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) &&
        value.X > 0.0f &&
        value.Y > 0.0f &&
        value.Z > 0.0f;
}

public sealed class UnitDefinitionCatalog
{
    private readonly Dictionary<UnitId, UnitDefinition> _byId;
    private readonly Dictionary<string, UnitId> _byKey;

    public UnitDefinitionCatalog(IEnumerable<UnitDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        _byId = new Dictionary<UnitId, UnitDefinition>();
        _byKey = new Dictionary<string, UnitId>(StringComparer.Ordinal);

        foreach (UnitDefinition definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition);
            definition.Validate();

            if (!_byId.TryAdd(definition.Id, definition))
            {
                throw new ArgumentException(
                    $"Duplicate unit ID '{definition.Id}'.",
                    nameof(definitions));
            }

            if (!_byKey.TryAdd(definition.Key, definition.Id))
            {
                throw new ArgumentException(
                    $"Duplicate unit key '{definition.Key}'.",
                    nameof(definitions));
            }
        }
    }

    public int Count => _byId.Count;

    public IEnumerable<UnitDefinition> Definitions =>
        _byId.OrderBy(static pair => pair.Key).Select(static pair => pair.Value);

    public UnitDefinition this[UnitId id] =>
        _byId.TryGetValue(id, out UnitDefinition? definition)
            ? definition
            : throw new KeyNotFoundException($"Unknown unit ID '{id}'.");

    public bool TryGet(
        UnitId id,
        [NotNullWhen(true)] out UnitDefinition? definition) =>
        _byId.TryGetValue(id, out definition);

    public bool TryResolve(string key, out UnitId id)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _byKey.TryGetValue(key, out id);
    }
}
