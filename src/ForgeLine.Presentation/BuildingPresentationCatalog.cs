using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

public enum BuildingPresentationState : byte
{
    None = 0,
    ConstructionFoundation = 1,
    ConstructionFrame = 2,
    ConstructionShell = 3,
    Operational = 4,
    Idle = 5,
    Unpowered = 6,
    Damaged = 7,
    Critical = 8,
    Destroyed = 9
}

public enum BuildingAssetLod : byte
{
    Lod0 = 0,
    Lod1 = 1,
    Lod2 = 2
}

public readonly record struct BuildingPresentationDefinition(
    BuildingId Building,
    string MeshAssetId,
    string Lod1AssetId,
    string Lod2AssetId,
    string MaterialAssetId,
    string CollisionAssetId,
    string StrategicSymbolAssetId,
    Vector4 FallbackTint,
    float Lod1DistanceMeters,
    float Lod2DistanceMeters)
{
    public string GetMeshAssetId(BuildingAssetLod lod) =>
        lod switch
        {
            BuildingAssetLod.Lod0 => MeshAssetId,
            BuildingAssetLod.Lod1 => Lod1AssetId,
            BuildingAssetLod.Lod2 => Lod2AssetId,
            _ => throw new ArgumentOutOfRangeException(nameof(lod))
        };
}

public readonly record struct BuildingFeaturePresentationMetadata(
    BuildingId Building,
    BuildingPresentationState State,
    float ConstructionProgress = 1.0f)
{
    public static BuildingFeaturePresentationMetadata None => default;

    /// <summary>A falling copy above the wreck. It shows the last damage state but no longer counts as a building.</summary>
    public bool IsCollapsing { get; init; }

    /// <summary>Direction of a built gun, relative to its own building.</summary>
    public float AimYawRadians { get; init; }

    /// <summary>How the halves of a finished trench meet their neighbours. Without it the trench is drawn alone.</summary>
    public TrenchJoints Joints { get; init; }

    /// <summary>Nets lie over the position.</summary>
    public bool IsCamouflaged { get; init; }

    public bool IsSpecified =>
        Building.IsSpecified &&
        State != BuildingPresentationState.None;

    public bool IsConstruction =>
        State is
            BuildingPresentationState.ConstructionFoundation or
            BuildingPresentationState.ConstructionFrame or
            BuildingPresentationState.ConstructionShell;

    public bool IsDestroyed =>
        IsCollapsing || State == BuildingPresentationState.Destroyed;
}

public static class BuildingPresentationCatalog
{
    public const string FoundationAssetId =
        "building.directorate.module.foundation";
    public const string StructuralFrameAssetId =
        "building.directorate.module.structural_frame";
    public const string PartialShellAssetId =
        "building.directorate.module.partial_shell";
    public const string IdleStateAssetId =
        "building.directorate.module.state_idle";
    public const string UnpoweredStateAssetId =
        "building.directorate.module.state_unpowered";
    public const string DamagedStateAssetId =
        "building.directorate.module.state_damaged";
    public const string CriticalStateAssetId =
        "building.directorate.module.state_critical";
    public const string DestroyedAssetId =
        "building.directorate.module.destroyed";
    public const string CollisionAssetId =
        "building.directorate.module.collision_box";

    public const string StructuralMaterialAssetId =
        "material.directorate.building.structural";
    public const string UnpoweredMaterialAssetId =
        "material.directorate.building.unpowered";
    public const string DamagedMaterialAssetId =
        "material.directorate.building.damaged";
    public const string CriticalMaterialAssetId =
        "material.directorate.building.critical";
    public const string DestroyedMaterialAssetId =
        "material.directorate.building.destroyed";

    private static readonly Dictionary<
        BuildingId,
        BuildingPresentationDefinition> Definitions =
        CreateDefinitions();

    public static IReadOnlyCollection<BuildingPresentationDefinition> All => Definitions.Values;

    public static BuildingPresentationDefinition Get(
        BuildingId building) =>
        Definitions.TryGetValue(
            building,
            out BuildingPresentationDefinition definition)
            ? definition
            : throw new KeyNotFoundException(
                $"Building '{building}' has no Directorate presentation definition.");

    public static bool TryGet(
        BuildingId building,
        out BuildingPresentationDefinition definition) =>
        Definitions.TryGetValue(
            building,
            out definition);

    public static BuildingAssetLod SelectLod(
        in BuildingFeaturePresentationMetadata feature,
        float distanceMeters)
    {
        if (!feature.IsSpecified ||
            feature.IsConstruction ||
            feature.IsDestroyed ||
            !float.IsFinite(distanceMeters) ||
            distanceMeters < 0.0f)
        {
            return BuildingAssetLod.Lod0;
        }

        BuildingPresentationDefinition definition =
            Get(feature.Building);

        if (distanceMeters >=
            definition.Lod2DistanceMeters)
        {
            return BuildingAssetLod.Lod2;
        }

        return distanceMeters >=
            definition.Lod1DistanceMeters
            ? BuildingAssetLod.Lod1
            : BuildingAssetLod.Lod0;
    }

    public static string ResolveMeshAssetId(
        in BuildingFeaturePresentationMetadata feature,
        BuildingAssetLod lod)
    {
        if (!feature.IsSpecified)
        {
            throw new ArgumentException(
                "Building presentation metadata must be specified.",
                nameof(feature));
        }

        if (ProductionStates.TryGetValue(feature.Building, out ProductionStateAssets? states))
        {
            string? representation = feature.State switch
            {
                BuildingPresentationState.ConstructionFoundation => states.Foundation,
                BuildingPresentationState.ConstructionFrame => states.StructuralFrame,
                BuildingPresentationState.ConstructionShell => states.PartialShell,
                BuildingPresentationState.Destroyed => states.Destroyed,
                _ => null
            };
            if (representation is not null)
                return representation;
        }

        return feature.State switch
        {
            BuildingPresentationState.ConstructionFoundation =>
                FoundationAssetId,
            BuildingPresentationState.ConstructionFrame =>
                StructuralFrameAssetId,
            BuildingPresentationState.ConstructionShell =>
                PartialShellAssetId,
            BuildingPresentationState.Destroyed =>
                DestroyedAssetId,
            _ =>
                Get(feature.Building)
                    .GetMeshAssetId(lod)
        };
    }

    public static string? ResolveStateAttachmentAssetId(
        in BuildingFeaturePresentationMetadata feature)
    {
        if (ProductionStates.TryGetValue(feature.Building, out ProductionStateAssets? states))
        {
            string? attachment = feature.State switch
            {
                BuildingPresentationState.Idle when feature.Building != BuildingIds.CommandCore => states.Idle,
                BuildingPresentationState.Unpowered => states.Unpowered,
                BuildingPresentationState.Damaged => states.Damaged,
                BuildingPresentationState.Critical => states.Critical,
                _ => null
            };
            if (attachment is not null)
                return attachment;
        }

        return feature.State switch
        {
            BuildingPresentationState.Idle =>
                IdleStateAssetId,
            BuildingPresentationState.Unpowered =>
                UnpoweredStateAssetId,
            BuildingPresentationState.Damaged =>
                DamagedStateAssetId,
            BuildingPresentationState.Critical =>
                CriticalStateAssetId,
            _ =>
                null
        };
    }

    /// <summary>The nets over a position, or null if there are none.</summary>
    public static string? ResolveNetsAssetId(in BuildingFeaturePresentationMetadata feature) =>
        !feature.IsCamouflaged || feature.IsConstruction || feature.IsDestroyed ? null
        : feature.Building == BuildingIds.Trench ? "building.directorate.trench_nets"
        : feature.Building == BuildingIds.WeaponPosition ? "building.directorate.weapon_position_nets"
        : feature.Building == BuildingIds.AirDefencePosition ? "building.directorate.air_defence_position_nets"
        : feature.Building == BuildingIds.Bunker ? "building.directorate.bunker_nets" : null;

    private sealed record ProductionStateAssets(string Foundation, string StructuralFrame,
        string PartialShell, string? Idle, string Unpowered, string Damaged, string Critical, string Destroyed);

    private static readonly Dictionary<BuildingId, ProductionStateAssets> ProductionStates =
        new[] { BuildingIds.CommandCore, BuildingIds.Extractor, BuildingIds.Smelter,
            BuildingIds.ElectronicsPlant, BuildingIds.Refinery, BuildingIds.AmmunitionPlant,
            BuildingIds.VehicleFactory, BuildingIds.PowerPlant, BuildingIds.Barracks, BuildingIds.Radar,
            BuildingIds.StorageDepot, BuildingIds.SupplyDepot, BuildingIds.LogisticsHub,
            BuildingIds.Trench, BuildingIds.BarrierWall, BuildingIds.WeaponPosition, BuildingIds.AidStation,
            BuildingIds.BarbedWire, BuildingIds.TankTraps, BuildingIds.Minefield, BuildingIds.Bunker,
            BuildingIds.Helipad, BuildingIds.FieldHelipad, BuildingIds.AirDefencePosition, BuildingIds.Airfield }
        .ToDictionary(building => building, building =>
        {
            string prefix = Get(building).MeshAssetId;
            return new ProductionStateAssets(prefix + ".foundation", prefix + ".structural_frame",
                prefix + ".partial_shell",
                building == BuildingIds.Extractor || building == BuildingIds.Smelter ||
                building == BuildingIds.ElectronicsPlant || building == BuildingIds.Refinery ||
                building == BuildingIds.AmmunitionPlant || building == BuildingIds.StorageDepot ||
                building == BuildingIds.SupplyDepot || building == BuildingIds.LogisticsHub ? prefix + ".idle" : null, prefix + ".unpowered",
                prefix + ".damaged", prefix + ".critical", prefix + ".destroyed");
        });

    public static string ResolveMaterialAssetId(
        in BuildingFeaturePresentationMetadata feature)
    {
        if (feature.Building == BuildingIds.CommandCore && !feature.IsConstruction)
        {
            const string core = "material.directorate.building.command_core";
            return feature.State switch
            {
                BuildingPresentationState.Unpowered => core + ".unpowered",
                BuildingPresentationState.Damaged => core + ".damaged",
                BuildingPresentationState.Critical => core + ".critical",
                BuildingPresentationState.Destroyed => core + ".destroyed",
                _ => core
            };
        }

        return
        feature.State switch
        {
            BuildingPresentationState.Unpowered =>
                UnpoweredMaterialAssetId,
            BuildingPresentationState.Damaged =>
                DamagedMaterialAssetId,
            BuildingPresentationState.Critical =>
                CriticalMaterialAssetId,
            BuildingPresentationState.Destroyed =>
                DestroyedMaterialAssetId,
            _ =>
                StructuralMaterialAssetId
        };
    }

    public static Vector4 ResolveFallbackTint(
        in BuildingFeaturePresentationMetadata feature)
    {
        Vector4 baseTint =
            Get(feature.Building).FallbackTint;

        return feature.State switch
        {
            BuildingPresentationState.ConstructionFoundation =>
                Vector4.Min(
                    Vector4.One,
                    baseTint *
                    new Vector4(
                        0.72f,
                        0.74f,
                        0.70f,
                        1.0f)),
            BuildingPresentationState.ConstructionFrame =>
                Vector4.Min(
                    Vector4.One,
                    baseTint *
                    new Vector4(
                        0.84f,
                        0.86f,
                        0.82f,
                        1.0f)),
            BuildingPresentationState.ConstructionShell =>
                baseTint,
            BuildingPresentationState.Idle =>
                baseTint *
                new Vector4(
                    0.82f,
                    0.84f,
                    0.82f,
                    1.0f),
            BuildingPresentationState.Unpowered =>
                new Vector4(
                    0.16f,
                    0.17f,
                    0.16f,
                    1.0f),
            BuildingPresentationState.Damaged =>
                new Vector4(
                    0.23f,
                    0.20f,
                    0.17f,
                    1.0f),
            BuildingPresentationState.Critical =>
                new Vector4(
                    0.16f,
                    0.13f,
                    0.11f,
                    1.0f),
            BuildingPresentationState.Destroyed =>
                new Vector4(
                    0.11f,
                    0.11f,
                    0.10f,
                    1.0f),
            _ =>
                baseTint
        };
    }

    private static Dictionary<
        BuildingId,
        BuildingPresentationDefinition> CreateDefinitions()
    {
        var result =
            new Dictionary<
                BuildingId,
                BuildingPresentationDefinition>();

        Add(
            BuildingIds.CommandCore,
            "command_core",
            "command",
            new Vector4(
                0.30f,
                0.32f,
                0.29f,
                1.0f));
        Add(
            BuildingIds.Extractor,
            "extractor",
            "extraction",
            new Vector4(
                0.32f,
                0.31f,
                0.27f,
                1.0f));
        Add(
            BuildingIds.Smelter,
            "smelter",
            "processing",
            new Vector4(
                0.34f,
                0.30f,
                0.26f,
                1.0f));
        Add(
            BuildingIds.ElectronicsPlant,
            "electronics_plant",
            "processing",
            new Vector4(
                0.31f,
                0.33f,
                0.31f,
                1.0f));
        Add(
            BuildingIds.Refinery,
            "fuel_refinery",
            "processing",
            new Vector4(
                0.33f,
                0.31f,
                0.27f,
                1.0f));
        Add(
            BuildingIds.VehicleFactory,
            "vehicle_factory",
            "factory",
            new Vector4(
                0.30f,
                0.32f,
                0.29f,
                1.0f));
        Add(
            BuildingIds.StorageDepot,
            "storage_depot",
            "storage",
            new Vector4(
                0.31f,
                0.33f,
                0.29f,
                1.0f));
        Add(
            BuildingIds.SupplyDepot,
            "supply_depot",
            "supply",
            new Vector4(
                0.32f,
                0.35f,
                0.29f,
                1.0f));
        Add(
            BuildingIds.PowerPlant,
            "power_plant",
            "power",
            new Vector4(
                0.31f,
                0.32f,
                0.28f,
                1.0f));

        Add(BuildingIds.LogisticsHub, "logistics_hub", "supply", new Vector4(0.32f, 0.35f, 0.29f, 1.0f));
        Add(BuildingIds.AmmunitionPlant, "ammunition_plant", "processing", new Vector4(0.34f, 0.30f, 0.26f, 1.0f));
        Add(BuildingIds.Barracks, "barracks", "factory", new Vector4(0.30f, 0.32f, 0.29f, 1.0f));
        Add(BuildingIds.Radar, "radar", "command", new Vector4(0.30f, 0.32f, 0.29f, 1.0f));
        Add(BuildingIds.Trench, "trench", "supply", new Vector4(0.36f, 0.33f, 0.24f, 1.0f));
        Add(BuildingIds.BarrierWall, "barrier_wall", "supply", new Vector4(0.36f, 0.35f, 0.27f, 1.0f));
        Add(BuildingIds.WeaponPosition, "weapon_position", "supply", new Vector4(0.34f, 0.34f, 0.27f, 1.0f));
        Add(BuildingIds.AidStation, "aid_station", "supply", new Vector4(0.34f, 0.35f, 0.28f, 1.0f));
        Add(BuildingIds.BarbedWire, "barbed_wire", "supply", new Vector4(0.36f, 0.35f, 0.32f, 1.0f));
        Add(BuildingIds.TankTraps, "tank_traps", "supply", new Vector4(0.36f, 0.33f, 0.29f, 1.0f));
        Add(BuildingIds.Minefield, "minefield", "supply", new Vector4(0.34f, 0.33f, 0.24f, 1.0f));
        Add(BuildingIds.Bunker, "bunker", "supply", new Vector4(0.38f, 0.38f, 0.34f, 1.0f));
        Add(BuildingIds.AirDefencePosition, "air_defence_position", "supply", new Vector4(0.34f, 0.35f, 0.29f, 1.0f));
        Add(BuildingIds.Helipad, "helipad", "factory", new Vector4(0.31f, 0.32f, 0.30f, 1.0f));
        Add(BuildingIds.FieldHelipad, "field_helipad", "supply", new Vector4(0.34f, 0.35f, 0.28f, 1.0f));
        Add(BuildingIds.Airfield, "airfield", "factory", new Vector4(0.31f, 0.32f, 0.30f, 1.0f));

        return result;

        void Add(
            BuildingId building,
            string name,
            string symbol,
            Vector4 tint)
        {
            string mesh =
                $"building.directorate.{name}";

            result.Add(
                building,
                new BuildingPresentationDefinition(
                    building,
                    mesh,
                    $"{mesh}.lod1",
                    $"{mesh}.lod2",
                    building == BuildingIds.CommandCore
                        ? "material.directorate.building.command_core"
                        : StructuralMaterialAssetId,
                    CollisionAssetId,
                    $"material.directorate.symbol.building.{symbol}",
                    tint,
                    220.0f,
                    620.0f));
        }
    }
}
