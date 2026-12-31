using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using ForgeLine.Combat;
using ForgeLine.Core;
using ForgeLine.Economy;

namespace ForgeLine.Game;

public readonly record struct BuildingId(uint Value) : IComparable<BuildingId>
{
    public static BuildingId None => default;

    public bool IsSpecified => Value != 0;

    public int CompareTo(BuildingId other) => Value.CompareTo(other.Value);

    public static bool operator <(BuildingId left, BuildingId right) =>
        left.CompareTo(right) < 0;

    public static bool operator <=(BuildingId left, BuildingId right) =>
        left.CompareTo(right) <= 0;

    public static bool operator >(BuildingId left, BuildingId right) =>
        left.CompareTo(right) > 0;

    public static bool operator >=(BuildingId left, BuildingId right) =>
        left.CompareTo(right) >= 0;

    public override string ToString() =>
        Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public static class BuildingIds
{
    public static readonly BuildingId CommandCore = new(1);
    public static readonly BuildingId PowerPlant = new(2);
    public static readonly BuildingId Extractor = new(3);
    public static readonly BuildingId StorageDepot = new(4);
    public static readonly BuildingId Smelter = new(5);
    public static readonly BuildingId Refinery = new(6);
    public static readonly BuildingId ElectronicsPlant = new(7);
    public static readonly BuildingId LogisticsHub = new(8);
    public static readonly BuildingId AmmunitionPlant = new(9);
    public static readonly BuildingId SupplyDepot = new(10);
    public static readonly BuildingId Barracks = new(11);
    public static readonly BuildingId VehicleFactory = new(12);
    public static readonly BuildingId Radar = new(13);
    public static readonly BuildingId Trench = new(14);
    public static readonly BuildingId BarrierWall = new(15);
    public static readonly BuildingId WeaponPosition = new(16);
    public static readonly BuildingId AidStation = new(17);
    public static readonly BuildingId BarbedWire = new(18);
    public static readonly BuildingId TankTraps = new(19);
    public static readonly BuildingId Minefield = new(20);
    public static readonly BuildingId Bunker = new(21);
    public static readonly BuildingId AirDefencePosition = new(24);
    public static readonly BuildingId Helipad = new(22);
    public static readonly BuildingId FieldHelipad = new(23);
    public static readonly BuildingId Airfield = new(25);
}

public enum BuildingOrientation : byte
{
    North = 0,
    East = 1,
    South = 2,
    West = 3
}

[Flags]
public enum BuildingCapability : uint
{
    None = 0,
    Command = 1 << 0,
    PowerGeneration = 1 << 1,
    PowerConsumption = 1 << 2,
    Extraction = 1 << 3,
    Storage = 1 << 4,
    Processing = 1 << 5,
    Distribution = 1 << 6,
    Supply = 1 << 7,
    UnitProduction = 1 << 8,
    Radar = 1 << 9,

    /// <summary>Helicopters land here.</summary>
    Helipad = 1 << 10,

    /// <summary>Aircraft land here.</summary>
    Airfield = 1 << 11
}

public readonly record struct BuildingFootprint
{
    public BuildingFootprint(float width, float depth, float height)
    {
        if (!float.IsFinite(width) || width <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(width));
        }

        if (!float.IsFinite(depth) || depth <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(depth));
        }

        if (!float.IsFinite(height) || height <= 0.0f)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }

        Width = width;
        Depth = depth;
        Height = height;
    }

    public float Width { get; }

    public float Depth { get; }

    public float Height { get; }

    public Vector3 GetHalfExtents(BuildingOrientation orientation)
    {
        ValidateOrientation(orientation);

        bool rotated =
            orientation is BuildingOrientation.East or BuildingOrientation.West;
        float width = rotated ? Depth : Width;
        float depth = rotated ? Width : Depth;

        return new Vector3(width * 0.5f, Height * 0.5f, depth * 0.5f);
    }

    public static Quaternion GetRotation(BuildingOrientation orientation)
    {
        ValidateOrientation(orientation);

        float yaw = orientation switch
        {
            BuildingOrientation.North => 0.0f,
            BuildingOrientation.East => MathF.PI * 0.5f,
            BuildingOrientation.South => MathF.PI,
            BuildingOrientation.West => MathF.PI * 1.5f,
            _ => throw new ArgumentOutOfRangeException(nameof(orientation))
        };

        return Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
    }

    private static void ValidateOrientation(BuildingOrientation orientation)
    {
        if (!Enum.IsDefined(orientation))
        {
            throw new ArgumentOutOfRangeException(nameof(orientation));
        }
    }
}

public readonly record struct BuildingResourceCost
{
    public BuildingResourceCost(ResourceId resourceId, double quantity)
    {
        if (!resourceId.IsSpecified)
        {
            throw new ArgumentException(
                "Building costs require a stable resource ID.",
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

public sealed record BuildingDefinition
{
    public required BuildingId Id { get; init; }

    public required string Key { get; init; }

    public required string DisplayName { get; init; }

    public required BuildingFootprint Footprint { get; init; }

    public BuildingLoadingDock? LoadingDock { get; init; }

    public required uint ConstructionTicks { get; init; }

    public required IReadOnlyList<BuildingResourceCost> Costs { get; init; }

    public BuildingCapability Capabilities { get; init; }

    public float MaximumSlopeDegrees { get; init; } = 12.0f;

    public uint VisualId { get; init; } = 1;

    public double MaximumHealth { get; init; } = 600.0;

    public int TargetPriority { get; init; }

    public ArmorProfileId ArmorProfileId { get; init; }

    public double PowerGeneration { get; init; }

    public double PowerDemand { get; init; }

    public PowerPriority PowerPriority { get; init; } = PowerPriority.Industrial;

    public double StorageCapacity { get; init; }

    public double ExtractionRatePerSecond { get; init; }

    public bool RequiresResourceDeposit { get; init; }

    public ProductionCapability ProductionCapabilities { get; init; }

    public double ProductionInputCapacity { get; init; }

    public double ProductionOutputCapacity { get; init; }

    public UnitProductionCapability UnitProductionCapabilities { get; init; }

    public double UnitProductionInputCapacity { get; init; }

    public Vector3 UnitSpawnOffset { get; init; } = new(0.0f, 0.0f, 14.0f);

    public float RadarDetectionRangeMeters { get; init; }

    public float RadarIdentificationRangeMeters { get; init; }

    public int RadarUpdateIntervalTicks { get; init; } = 4;

    /// <summary>The radar only guides the gun. It finds nothing on the ground.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RadarSeesOnlyAir { get; init; }

    public FortificationKind Fortification { get; init; }

    /// <summary>Own combat troops nearby are enough to build it. It does not need a building area.</summary>
    public bool StandsInField { get; init; }

    /// <summary>It may also stand outside a building area, this far from the own Command Core.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float BaseRadiusMeters { get; init; }

    /// <summary>The ground below it may not rise more than this from its lowest to its highest place. Zero means that only the slope counts.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public float MaximumReliefMeters { get; init; }

    /// <summary>Only for buildings that need a finished research project.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public TechnologyCapabilityId RequiredTechnologyCapability { get; init; }

    public WeaponId WeaponId { get; init; }

    public double AmmunitionCapacity { get; init; }

    /// <summary>Ammunition in place at completion. It is part of <see cref="Costs"/>.</summary>
    public double InitialAmmunition { get; init; }

    public float VisualSensorRangeMeters { get; init; }

    public void Validate()
    {
        if (!Id.IsSpecified)
        {
            throw new InvalidOperationException(
                "Building definitions require a stable ID.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(Key);
        ArgumentException.ThrowIfNullOrWhiteSpace(DisplayName);

        if (LoadingDock is BuildingLoadingDock dock && !dock.IsValid)
            throw new InvalidOperationException($"Building {Key} has invalid loading geometry.");

        if (ConstructionTicks == 0)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' must require at least one construction tick.");
        }

        if (!float.IsFinite(MaximumSlopeDegrees) ||
            MaximumSlopeDegrees < 0.0f ||
            MaximumSlopeDegrees >= 90.0f)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' has an invalid maximum slope.");
        }

        if (VisualId == 0)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' requires a non-zero visual ID.");
        }

        if (!double.IsFinite(MaximumHealth) || MaximumHealth <= 0.0)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' requires positive finite durability.");
        }

        if (!double.IsFinite(PowerGeneration) || PowerGeneration < 0.0 ||
            !double.IsFinite(PowerDemand) || PowerDemand < 0.0 ||
            !double.IsFinite(StorageCapacity) || StorageCapacity < 0.0 ||
            !double.IsFinite(ExtractionRatePerSecond) || ExtractionRatePerSecond < 0.0 ||
            !double.IsFinite(ProductionInputCapacity) || ProductionInputCapacity < 0.0 ||
            !double.IsFinite(ProductionOutputCapacity) || ProductionOutputCapacity < 0.0 ||
            !double.IsFinite(UnitProductionInputCapacity) || UnitProductionInputCapacity < 0.0)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' contains invalid capability values.");
        }

        if (!float.IsFinite(UnitSpawnOffset.X) ||
            !float.IsFinite(UnitSpawnOffset.Y) ||
            !float.IsFinite(UnitSpawnOffset.Z))
        {
            throw new InvalidOperationException(
                $"Building '{Key}' has an invalid unit spawn offset.");
        }

        if (!float.IsFinite(RadarDetectionRangeMeters) ||
            RadarDetectionRangeMeters < 0.0f ||
            !float.IsFinite(RadarIdentificationRangeMeters) ||
            RadarIdentificationRangeMeters < 0.0f ||
            RadarIdentificationRangeMeters > RadarDetectionRangeMeters)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' contains invalid radar ranges.");
        }

        if (!Enum.IsDefined(Fortification) ||
            WeaponId.IsSpecified != Game.Fortification.HasGun(Fortification))
        {
            throw new InvalidOperationException(
                $"Building '{Key}' has a fortification kind that does not match its weapon.");
        }

        if (WeaponId.IsSpecified
                ? !double.IsFinite(AmmunitionCapacity) || AmmunitionCapacity <= 0.0 ||
                  !(InitialAmmunition >= 0.0 && InitialAmmunition <= AmmunitionCapacity) ||
                  InitialAmmunition > Costs.Where(cost => cost.ResourceId == ResourceIds.Ammunition).Sum(cost => cost.Quantity) ||
                  !float.IsFinite(VisualSensorRangeMeters) || VisualSensorRangeMeters <= 0.0f
                : AmmunitionCapacity != 0.0 || InitialAmmunition != 0.0 || VisualSensorRangeMeters != 0.0f)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' contains invalid weapon values.");
        }

        // Digging a trench only takes time.
        if (Costs.Count == 0 && Fortification != FortificationKind.Trench)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' requires at least one construction resource.");
        }

        var resourceIds = new HashSet<ResourceId>();
        for (int index = 0; index < Costs.Count; index++)
        {
            BuildingResourceCost cost = Costs[index];
            if (!resourceIds.Add(cost.ResourceId))
            {
                throw new InvalidOperationException(
                    $"Building '{Key}' contains duplicate resource costs.");
            }
        }

        ValidateCapability(
            BuildingCapability.PowerGeneration,
            PowerGeneration > 0.0,
            nameof(PowerGeneration));
        ValidateCapability(
            BuildingCapability.PowerConsumption,
            PowerDemand > 0.0,
            nameof(PowerDemand));
        ValidateCapability(
            BuildingCapability.Storage,
            StorageCapacity > 0.0,
            nameof(StorageCapacity));
        ValidateCapability(
            BuildingCapability.Extraction,
            ExtractionRatePerSecond > 0.0 && RequiresResourceDeposit,
            nameof(ExtractionRatePerSecond));

        bool processingEnabled =
            Capabilities.HasFlag(BuildingCapability.Processing);
        bool processingConfigured =
            ProductionCapabilities != ProductionCapability.None &&
            ProductionInputCapacity > 0.0 &&
            ProductionOutputCapacity > 0.0;

        if (processingEnabled != processingConfigured)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' processing capability does not match its production configuration.");
        }

        if (!processingEnabled &&
            (ProductionCapabilities != ProductionCapability.None ||
             ProductionInputCapacity != 0.0 ||
             ProductionOutputCapacity != 0.0))
        {
            throw new InvalidOperationException(
                $"Building '{Key}' defines production values without the processing capability.");
        }

        if (Capabilities.HasFlag(BuildingCapability.Supply) &&
            (!Capabilities.HasFlag(BuildingCapability.Storage) ||
             !Capabilities.HasFlag(BuildingCapability.Distribution)))
        {
            throw new InvalidOperationException(
                $"Building '{Key}' supply capability requires storage and distribution.");
        }

        bool unitProductionEnabled =
            Capabilities.HasFlag(BuildingCapability.UnitProduction);
        bool unitProductionConfigured =
            UnitProductionCapabilities != UnitProductionCapability.None &&
            (UnitProductionCapabilities & ~UnitProductionCapability.All) == 0 &&
            UnitProductionInputCapacity > 0.0;

        if (unitProductionEnabled != unitProductionConfigured)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' unit-production capability does not match its production configuration.");
        }

        if (!unitProductionEnabled &&
            (UnitProductionCapabilities != UnitProductionCapability.None ||
             UnitProductionInputCapacity != 0.0))
        {
            throw new InvalidOperationException(
                $"Building '{Key}' defines unit-production values without the capability.");
        }

        bool makesHelicopters = UnitProductionCapabilities.HasFlag(UnitProductionCapability.Air);
        if (Capabilities.HasFlag(BuildingCapability.Helipad)
                ? !makesHelicopters && !Capabilities.HasFlag(BuildingCapability.Storage)
                : makesHelicopters)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' needs a landing place to make helicopters, and a stock to serve them.");
        }

        if (Capabilities.HasFlag(BuildingCapability.Airfield) != UnitProductionCapabilities.HasFlag(UnitProductionCapability.Runway))
            throw new InvalidOperationException($"Building '{Key}' must make aircraft if, and only if, it has a runway.");

        if (!float.IsFinite(BaseRadiusMeters) || BaseRadiusMeters < 0 || !float.IsFinite(MaximumReliefMeters) || MaximumReliefMeters < 0)
            throw new InvalidOperationException($"Building '{Key}' contains invalid limits for its place.");

        bool radarEnabled =
            Capabilities.HasFlag(BuildingCapability.Radar);
        bool radarConfigured =
            RadarDetectionRangeMeters > 0.0f &&
            RadarUpdateIntervalTicks > 0;

        if (radarEnabled != radarConfigured)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' radar capability does not match its sensor configuration.");
        }
    }

    private void ValidateCapability(
        BuildingCapability capability,
        bool configured,
        string propertyName)
    {
        bool enabled = Capabilities.HasFlag(capability);
        if (enabled != configured)
        {
            throw new InvalidOperationException(
                $"Building '{Key}' capability '{capability}' does not match '{propertyName}'.");
        }
    }
}

public sealed class BuildingDefinitionCatalog
{
    private readonly Dictionary<BuildingId, BuildingDefinition> _byId;
    private readonly Dictionary<string, BuildingId> _byKey;

    public BuildingDefinitionCatalog(IEnumerable<BuildingDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);

        _byId = new Dictionary<BuildingId, BuildingDefinition>();
        _byKey = new Dictionary<string, BuildingId>(StringComparer.Ordinal);

        foreach (BuildingDefinition definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition);
            definition.Validate();

            if (!_byId.TryAdd(definition.Id, definition))
            {
                throw new ArgumentException(
                    $"Duplicate building ID '{definition.Id}'.",
                    nameof(definitions));
            }

            if (!_byKey.TryAdd(definition.Key, definition.Id))
            {
                throw new ArgumentException(
                    $"Duplicate building key '{definition.Key}'.",
                    nameof(definitions));
            }
        }
    }

    public int Count => _byId.Count;

    public IEnumerable<BuildingDefinition> Definitions =>
        _byId.OrderBy(static pair => pair.Key).Select(static pair => pair.Value);

    public BuildingDefinition this[BuildingId id] =>
        _byId.TryGetValue(id, out BuildingDefinition? definition)
            ? definition
            : throw new KeyNotFoundException($"Unknown building ID '{id}'.");

    public bool TryGet(
        BuildingId id,
        [NotNullWhen(true)] out BuildingDefinition? definition) =>
        _byId.TryGetValue(id, out definition);

    public bool TryResolve(string key, out BuildingId id)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _byKey.TryGetValue(key, out id);
    }
}

public static class InitialBuildingDefinitions
{
    public static BuildingDefinitionCatalog CreateCatalog()
    {
        return new BuildingDefinitionCatalog(
            [
                new BuildingDefinition
                {
                    Id = BuildingIds.CommandCore,
                    MaximumHealth = 1200.0,
                    TargetPriority = 100,
                    Key = "building.command_core",
                    DisplayName = "Command Core",
                    VisualId = 101,
                    Footprint = new BuildingFootprint(20.0f, 20.0f, 12.0f),
                    LoadingDock = new(new Vector3(0, -12.0f * 0.5f, 20.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 160,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 240.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 80.0),
                        new BuildingResourceCost(ResourceIds.Volatiles, 40.0)
                    ],
                    Capabilities =
                        BuildingCapability.Command |
                        BuildingCapability.Storage |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 20.0,
                    PowerPriority = PowerPriority.Critical,
                    StorageCapacity = 4_000.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.PowerPlant,
                    MaximumHealth = 750.0,
                    Key = "building.power_plant",
                    DisplayName = "Power Plant",
                    VisualId = 102,
                    Footprint = new BuildingFootprint(16.0f, 16.0f, 10.0f),
                    ConstructionTicks = 100,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 160.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 60.0),
                        new BuildingResourceCost(ResourceIds.Volatiles, 20.0)
                    ],
                    Capabilities = BuildingCapability.PowerGeneration,
                    PowerGeneration = 100.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Extractor,
                    MaximumHealth = 600.0,
                    Key = "building.extractor",
                    DisplayName = "Mine / Extractor",
                    VisualId = 103,
                    Footprint = new BuildingFootprint(12.0f, 12.0f, 8.0f),
                    LoadingDock = new(new Vector3(0, -8.0f * 0.5f, 12.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 80,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 100.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 40.0)
                    ],
                    Capabilities =
                        BuildingCapability.Extraction |
                        BuildingCapability.Storage |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 15.0,
                    StorageCapacity = 250.0,
                    ExtractionRatePerSecond = 10.0,
                    RequiresResourceDeposit = true
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.StorageDepot,
                    MaximumHealth = 900.0,
                    Key = "building.storage_depot",
                    DisplayName = "Storage Depot",
                    VisualId = 104,
                    Footprint = new BuildingFootprint(14.0f, 14.0f, 8.0f),
                    LoadingDock = new(new Vector3(0, -8.0f * 0.5f, 14.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 70,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 120.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 40.0)
                    ],
                    Capabilities =
                        BuildingCapability.Storage |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 5.0,
                    StorageCapacity = 5_000.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.LogisticsHub,
                    MaximumHealth = 800.0,
                    Key = "building.logistics_hub",
                    DisplayName = "Logistics Hub",
                    VisualId = 108,
                    Footprint = new BuildingFootprint(18.0f, 18.0f, 9.0f),
                    LoadingDock = new(new Vector3(0, -9.0f * 0.5f, 18.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 100,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 180.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 80.0),
                        new BuildingResourceCost(ResourceIds.Volatiles, 20.0)
                    ],
                    Capabilities =
                        BuildingCapability.Storage |
                        BuildingCapability.Distribution |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 10.0,
                    StorageCapacity = 3_000.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.SupplyDepot,
                    MaximumHealth = 700.0,
                    Key = "building.supply_depot",
                    DisplayName = "Supply Depot",
                    VisualId = 110,
                    Footprint = new BuildingFootprint(16.0f, 16.0f, 8.0f),
                    LoadingDock = new(new Vector3(0.06f * 16, -8.0f * 0.5f, 16.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 90,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 150.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 60.0),
                        new BuildingResourceCost(ResourceIds.Volatiles, 30.0)
                    ],
                    Capabilities =
                        BuildingCapability.Storage |
                        BuildingCapability.Distribution |
                        BuildingCapability.Supply |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 8.0,
                    StorageCapacity = 2_500.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Smelter,
                    MaximumHealth = 900.0,
                    Key = "building.smelter",
                    DisplayName = "Smelter",
                    VisualId = 105,
                    Footprint = new BuildingFootprint(18.0f, 16.0f, 10.0f),
                    LoadingDock = new(new Vector3(0, -10.0f * 0.5f, 16.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 120,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 180.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 80.0),
                        new BuildingResourceCost(ResourceIds.Volatiles, 30.0)
                    ],
                    Capabilities =
                        BuildingCapability.Processing |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 30.0,
                    ProductionCapabilities = ProductionCapability.SteelProcessing,
                    ProductionInputCapacity = 1_000.0,
                    ProductionOutputCapacity = 1_000.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Refinery,
                    MaximumHealth = 800.0,
                    Key = "building.refinery",
                    DisplayName = "Refinery",
                    VisualId = 106,
                    Footprint = new BuildingFootprint(18.0f, 16.0f, 10.0f),
                    LoadingDock = new(new Vector3(0, -10.0f * 0.5f, 16.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 110,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 160.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 60.0),
                        new BuildingResourceCost(ResourceIds.Volatiles, 40.0)
                    ],
                    Capabilities =
                        BuildingCapability.Processing |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 25.0,
                    ProductionCapabilities = ProductionCapability.FuelProcessing,
                    ProductionInputCapacity = 1_000.0,
                    ProductionOutputCapacity = 1_000.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.ElectronicsPlant,
                    MaximumHealth = 700.0,
                    Key = "building.electronics_plant",
                    DisplayName = "Electronics Fabricator",
                    VisualId = 107,
                    Footprint = new BuildingFootprint(18.0f, 18.0f, 10.0f),
                    LoadingDock = new(new Vector3(0, -10.0f * 0.5f, 18.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 130,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 170.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 100.0),
                        new BuildingResourceCost(ResourceIds.Volatiles, 20.0)
                    ],
                    Capabilities =
                        BuildingCapability.Processing |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 35.0,
                    ProductionCapabilities =
                        ProductionCapability.ElectronicsProcessing,
                    ProductionInputCapacity = 1_000.0,
                    ProductionOutputCapacity = 1_000.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.AmmunitionPlant,
                    MaximumHealth = 800.0,
                    Key = "building.ammunition_plant",
                    DisplayName = "Ammunition Plant",
                    VisualId = 109,
                    Footprint = new BuildingFootprint(18.0f, 18.0f, 10.0f),
                    LoadingDock = new(new Vector3(-0.25f * 18, -10.0f * 0.5f, 18.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 130,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.FerrousOre, 190.0),
                        new BuildingResourceCost(ResourceIds.Silicates, 80.0),
                        new BuildingResourceCost(ResourceIds.Volatiles, 30.0)
                    ],
                    Capabilities =
                        BuildingCapability.Processing |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 35.0,
                    ProductionCapabilities =
                        ProductionCapability.AmmunitionProcessing,
                    ProductionInputCapacity = 1_000.0,
                    ProductionOutputCapacity = 1_000.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Barracks,
                    MaximumHealth = 800.0,
                    Key = "building.barracks",
                    DisplayName = "Barracks",
                    VisualId = 111,
                    Footprint = new BuildingFootprint(18.0f, 16.0f, 8.0f),
                    LoadingDock = new(new Vector3(0, -8.0f * 0.5f, 16.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 120,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 180.0),
                        new BuildingResourceCost(ResourceIds.Electronics, 60.0)
                    ],
                    Capabilities =
                        BuildingCapability.UnitProduction |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 20.0,
                    ProductionInputCapacity = 0.0,
                    UnitProductionCapabilities =
                        UnitProductionCapability.Infantry,
                    UnitProductionInputCapacity = 2_000.0,
                    UnitSpawnOffset = new Vector3(0.0f, 0.0f, 22.0f)
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.VehicleFactory,
                    MaximumHealth = 1100.0,
                    Key = "building.vehicle_factory",
                    DisplayName = "Vehicle Factory",
                    VisualId = 112,
                    Footprint = new BuildingFootprint(26.0f, 24.0f, 12.0f),
                    LoadingDock = new(new Vector3(0, -12.0f * 0.5f, 24.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 180,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 320.0),
                        new BuildingResourceCost(ResourceIds.Electronics, 120.0)
                    ],
                    Capabilities =
                        BuildingCapability.UnitProduction |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 40.0,
                    UnitProductionCapabilities =
                        UnitProductionCapability.Vehicle |
                        UnitProductionCapability.Logistics,
                    UnitProductionInputCapacity = 4_000.0,
                    UnitSpawnOffset = new Vector3(0.0f, 0.0f, 32.0f)
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Radar,
                    MaximumHealth = 500.0,
                    Key = "building.radar",
                    DisplayName = "Radar",
                    VisualId = 113,
                    Footprint = new BuildingFootprint(14.0f, 14.0f, 18.0f),
                    ConstructionTicks = 110,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 120.0),
                        new BuildingResourceCost(ResourceIds.Electronics, 80.0)
                    ],
                    Capabilities =
                        BuildingCapability.Radar |
                        BuildingCapability.PowerConsumption,
                    PowerDemand = 18.0,
                    PowerPriority = PowerPriority.Critical,
                    RadarDetectionRangeMeters = 600.0f,
                    RadarIdentificationRangeMeters = 180.0f,
                    RadarUpdateIntervalTicks = 4
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Trench,
                    MaximumHealth = 300.0,
                    Key = "building.trench",
                    DisplayName = "Trench",
                    VisualId = 114,
                    Footprint = new BuildingFootprint(8.0f, 4.0f, 0.8f),
                    ConstructionTicks = 200,
                    Costs = [],
                    MaximumSlopeDegrees = 20.0f,
                    Fortification = FortificationKind.Trench
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.BarrierWall,
                    MaximumHealth = 800.0,
                    Key = "building.barrier_wall",
                    DisplayName = "Barrier Wall",
                    VisualId = 115,
                    Footprint = new BuildingFootprint(14.9f, 2.9f, 2.6f),
                    ConstructionTicks = 200,
                    Costs = [new BuildingResourceCost(ResourceIds.Steel, 20.0)],
                    MaximumSlopeDegrees = 20.0f,
                    Fortification = FortificationKind.Wall
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.WeaponPosition,
                    MaximumHealth = 700.0,
                    TargetPriority = 45,
                    Key = "building.weapon_position",
                    DisplayName = "Weapon Position",
                    VisualId = 116,
                    Footprint = new BuildingFootprint(6.9f, 6.9f, 3.0f),
                    ConstructionTicks = 300,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 60.0),
                        new BuildingResourceCost(ResourceIds.Ammunition, 40.0)
                    ],
                    MaximumSlopeDegrees = 15.0f,
                    Fortification = FortificationKind.WeaponPosition,
                    WeaponId = DirectorateContent.WeaponIds.ScoutAutocannon,
                    AmmunitionCapacity = 120.0,
                    InitialAmmunition = 40.0,
                    VisualSensorRangeMeters = 180.0f
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.BarbedWire,
                    MaximumHealth = 60.0,
                    Key = "building.barbed_wire",
                    DisplayName = "Barbed Wire",
                    VisualId = 118,
                    Footprint = new BuildingFootprint(14.9f, 3.9f, 1.1f),
                    ConstructionTicks = 80,
                    Costs = [new BuildingResourceCost(ResourceIds.Steel, 8.0)],
                    MaximumSlopeDegrees = 25.0f,
                    Fortification = FortificationKind.Wire
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.TankTraps,
                    MaximumHealth = 600.0,
                    Key = "building.tank_traps",
                    DisplayName = "Tank Traps",
                    VisualId = 119,
                    Footprint = new BuildingFootprint(14.9f, 2.4f, 1.5f),
                    ConstructionTicks = 200,
                    Costs = [new BuildingResourceCost(ResourceIds.Steel, 30.0)],
                    MaximumSlopeDegrees = 20.0f,
                    Fortification = FortificationKind.TankTrap
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Minefield,
                    MaximumHealth = 40.0,
                    Key = "building.minefield",
                    DisplayName = "Minefield",
                    VisualId = 120,
                    Footprint = new BuildingFootprint(14.9f, 3.9f, 0.3f),
                    ConstructionTicks = 160,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 10.0),
                        new BuildingResourceCost(ResourceIds.Ammunition, 20.0)
                    ],
                    MaximumSlopeDegrees = 25.0f,
                    Fortification = FortificationKind.Minefield
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Bunker,
                    MaximumHealth = 900.0,
                    TargetPriority = 40,
                    Key = "building.bunker",
                    DisplayName = "Bunker",
                    VisualId = 121,
                    Footprint = new BuildingFootprint(6.9f, 6.9f, 2.6f),
                    ConstructionTicks = 600,
                    Costs = [new BuildingResourceCost(ResourceIds.Steel, 90.0)],
                    MaximumSlopeDegrees = 15.0f,
                    ArmorProfileId = DirectorateContent.ArmorIds.Bunker,
                    Fortification = FortificationKind.Bunker
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.AirDefencePosition,
                    MaximumHealth = 420.0,
                    TargetPriority = 55,
                    Key = "building.air_defence_position",
                    DisplayName = "Air-Defence Position",
                    VisualId = 124,
                    Footprint = new BuildingFootprint(6.9f, 6.9f, 3.2f),
                    ConstructionTicks = 400,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 160.0),
                        new BuildingResourceCost(ResourceIds.Electronics, 50.0),
                        new BuildingResourceCost(ResourceIds.Ammunition, 60.0)
                    ],
                    MaximumSlopeDegrees = 15.0f,
                    Capabilities = BuildingCapability.PowerConsumption | BuildingCapability.Radar,
                    PowerDemand = 6.0,
                    PowerPriority = PowerPriority.Critical,
                    RequiredTechnologyCapability = TechnologyCapabilityIds.FieldEngineering,
                    Fortification = FortificationKind.AirDefencePosition,
                    WeaponId = DirectorateContent.WeaponIds.PositionFlak,
                    AmmunitionCapacity = 240.0,
                    InitialAmmunition = 60.0,
                    VisualSensorRangeMeters = 220.0f,
                    RadarDetectionRangeMeters = 480.0f,
                    RadarIdentificationRangeMeters = 380.0f,
                    RadarUpdateIntervalTicks = 1,
                    RadarSeesOnlyAir = true
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.AidStation,
                    MaximumHealth = 350.0,
                    Key = "building.aid_station",
                    DisplayName = "Aid Station",
                    VisualId = 117,
                    Footprint = new BuildingFootprint(12.0f, 9.0f, 4.0f),
                    LoadingDock = new(new Vector3(0, -4.0f * 0.5f, 9.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 240,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 50.0),
                        new BuildingResourceCost(ResourceIds.Electronics, 15.0)
                    ],
                    MaximumSlopeDegrees = 15.0f,
                    StandsInField = true,
                    Capabilities = BuildingCapability.Storage,
                    StorageCapacity = 200.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Helipad,
                    MaximumHealth = 800.0,
                    Key = "building.helipad",
                    DisplayName = "Helipad",
                    VisualId = 122,
                    Footprint = new BuildingFootprint(26.0f, 26.0f, 5.0f),
                    LoadingDock = new(new Vector3(0, -5.0f * 0.5f, 26.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 200,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 260.0),
                        new BuildingResourceCost(ResourceIds.Electronics, 110.0)
                    ],
                    MaximumSlopeDegrees = 6.0f,
                    RequiredTechnologyCapability = TechnologyCapabilityIds.RotorFlight,
                    Capabilities =
                        BuildingCapability.UnitProduction |
                        BuildingCapability.PowerConsumption |
                        BuildingCapability.Helipad,
                    PowerDemand = 25.0,
                    UnitProductionCapabilities = UnitProductionCapability.Air,
                    UnitProductionInputCapacity = 4_000.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.FieldHelipad,
                    MaximumHealth = 450.0,
                    Key = "building.field_helipad",
                    DisplayName = "Field Helipad",
                    VisualId = 123,
                    Footprint = new BuildingFootprint(26.0f, 26.0f, 3.0f),
                    LoadingDock = new(new Vector3(0, -3.0f * 0.5f, 26.0f * 0.5f + 4.5f), Vector3.UnitX, 12),
                    ConstructionTicks = 140,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 130.0),
                        new BuildingResourceCost(ResourceIds.Electronics, 55.0)
                    ],
                    MaximumSlopeDegrees = 6.0f,
                    StandsInField = true,
                    RequiredTechnologyCapability = TechnologyCapabilityIds.RotorFlight,
                    Capabilities =
                        BuildingCapability.Storage |
                        BuildingCapability.PowerConsumption |
                        BuildingCapability.Helipad,
                    PowerDemand = 10.0,
                    StorageCapacity = 1_500.0
                },
                new BuildingDefinition
                {
                    Id = BuildingIds.Airfield,
                    MaximumHealth = 1_800.0,
                    Key = "building.airfield",
                    DisplayName = "Airfield",
                    VisualId = 125,
                    Footprint = new BuildingFootprint(AirfieldGeometry.WidthMeters, AirfieldGeometry.LengthMeters, 3.0f),
                    LoadingDock = new(new Vector3(AirfieldGeometry.WidthMeters * 0.5f + 6.0f, -3.0f * 0.5f, 95), Vector3.UnitZ, 12),
                    ConstructionTicks = 500,
                    Costs =
                    [
                        new BuildingResourceCost(ResourceIds.Steel, 520.0),
                        new BuildingResourceCost(ResourceIds.Electronics, 260.0)
                    ],
                    MaximumSlopeDegrees = 6.0f,
                    MaximumReliefMeters = AirfieldSites.ReliefMeters,
                    BaseRadiusMeters = AirfieldSites.BaseRadiusMeters,
                    RequiredTechnologyCapability = TechnologyCapabilityIds.JetPower,
                    Capabilities =
                        BuildingCapability.UnitProduction |
                        BuildingCapability.PowerConsumption |
                        BuildingCapability.Airfield,
                    PowerDemand = 60.0,
                    UnitProductionCapabilities = UnitProductionCapability.Runway,
                    UnitProductionInputCapacity = 6_000.0
                }
            ]);
    }
}
