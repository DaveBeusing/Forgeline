using System.Numerics;
using System.Text.Json.Serialization;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Logistics;
using ForgeLine.World;

namespace ForgeLine.Game;

public readonly record struct BattlefieldMapMetadata(
    string Key,
    string DisplayName,
    float WidthMeters,
    float HeightMeters,
    int RecommendedPlayers);

public enum BattlefieldTerrainControlEncoding : byte
{
    RgbaFourLayer = 1
}

public sealed record BattlefieldTerrainVisualDefinition(
    string ProfileId,
    BattlefieldTerrainControlEncoding ControlEncoding,
    int ActiveLayerLimit,
    int ControlSamplesPerSide,
    string[] MaterialAssetIds)
{
    /// <summary>The climate of <see cref="BiomeProfiles"/>. Null is the temperate one and is not written, so older maps keep their form.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? BiomeProfileId { get; init; }

    public void Validate()
    {
        if (!BiomeProfiles.IsValidChoice(BiomeProfileId))
            throw new InvalidOperationException($"Unknown biome profile {BiomeProfileId}.");
        ArgumentException.ThrowIfNullOrWhiteSpace(
            ProfileId);
        ArgumentNullException.ThrowIfNull(
            MaterialAssetIds);

        if (ControlEncoding !=
            BattlefieldTerrainControlEncoding.RgbaFourLayer)
        {
            throw new InvalidOperationException(
                $"Unsupported terrain control encoding {ControlEncoding}.");
        }

        if (ActiveLayerLimit != 4)
        {
            throw new InvalidOperationException(
                "The current terrain renderer requires exactly four active layers per chunk.");
        }

        if (ControlSamplesPerSide < 2)
        {
            throw new InvalidOperationException(
                "Terrain control maps require at least two samples per side.");
        }

        if (MaterialAssetIds.Length == 0 ||
            MaterialAssetIds.Any(
                static id =>
                    string.IsNullOrWhiteSpace(
                        id)) ||
            MaterialAssetIds.Distinct(
                StringComparer.Ordinal)
            .Count() !=
            MaterialAssetIds.Length)
        {
            throw new InvalidOperationException(
                "Terrain material asset IDs must be non-empty and unique.");
        }
    }
}


public readonly record struct BattlefieldStartPosition(
    PlayerId Player,
    Vector3 Position,
    Vector3 CommandCorePosition,
    AxisAlignedBounds BuildArea);

public readonly record struct BattlefieldResourceDepositDefinition(
    string Key,
    ResourceId ResourceId,
    Vector3 Center,
    Vector3 HalfExtents,
    double TotalQuantity,
    double ExtractionRatePerSecond,
    bool Contested);

public readonly record struct BattlefieldWorldObjectDefinition(
    string Key,
    WorldVisualId Visual,
    WorldPresentationKind Kind,
    Vector3 Position,
    Vector3 Scale,
    float RotationDegrees,
    bool PresentationOnly = false);

public enum BattlefieldSiteKind : byte
{
    Expansion = 1,
    MiningOutpost = 2,
    ForwardOperatingBase = 3
}

public readonly record struct BattlefieldSiteDefinition(
    string Key,
    string DisplayName,
    BattlefieldSiteKind Kind,
    Vector3 Position,
    AxisAlignedBounds BuildArea);

public readonly record struct BattlefieldRoadNodeDefinition(
    string Key,
    Vector3 Position);

public readonly record struct BattlefieldRoadEdgeDefinition(
    string Key,
    string SourceNodeKey,
    string DestinationNodeKey,
    double BaseCost,
    double CapacityPerSecond);

public readonly record struct BattlefieldCrossingDefinition(
    string Key,
    string DisplayName,
    Vector3 Position,
    AxisAlignedBounds PassageBounds,
    string LogisticsEdgeKey,
    bool InitiallyOperational,
    bool Restorable,
    uint RestorationTicks)
{
    /// <summary>Whether the crossing is too weak for heavy vehicles. Without this entry it carries all of them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsWeak { get; init; }
}

public readonly record struct BattlefieldObjectiveDefinition(
    string Key,
    PlayerId Owner,
    Vector3 CommandCorePosition);

public sealed class BattlefieldDefinition
{
    private readonly AxisAlignedBounds[] _staticNavigationObstacles;

    public BattlefieldDefinition(
        BattlefieldMapMetadata metadata,
        BattlefieldStartPosition[] starts,
        BattlefieldResourceDepositDefinition[] resources,
        BattlefieldWorldObjectDefinition[] worldObjects,
        BattlefieldSiteDefinition[] sites,
        BattlefieldRoadNodeDefinition[] roadNodes,
        BattlefieldRoadEdgeDefinition[] roadEdges,
        BattlefieldCrossingDefinition[] crossings,
        BattlefieldObjectiveDefinition[] objectives,
        AxisAlignedBounds[] staticNavigationObstacles,
        BattlefieldTerrainVisualDefinition terrainVisual)
    {
        Metadata = metadata;
        Starts = starts;
        Resources = resources;
        WorldObjects = worldObjects;
        Sites = sites;
        RoadNodes = roadNodes;
        RoadEdges = roadEdges;
        Crossings = crossings;
        Objectives = objectives;
        _staticNavigationObstacles = staticNavigationObstacles;
        TerrainVisual = terrainVisual ??
            throw new ArgumentNullException(nameof(terrainVisual));
        TerrainVisual.Validate();
    }

    public int MapRevision { get; init; } = 1;
    public TacticalAreaSet TacticalAreas { get; init; } = TacticalAreaSet.Empty;
    /// <summary>Buildings, streets and fields of a generated map. StaticNavigationObstacles already contains their walls.</summary>
    public SettlementPlan Settlement { get; init; } = SettlementPlan.Empty;
    /// <summary>Rivers of a generated map. StaticNavigationObstacles and Crossings already contain what they block.</summary>
    public IReadOnlyList<MapRiver> Rivers { get; init; } = [];

    /// <summary>The surfaces of all waters of a real place, or the sea of a generated map. StaticNavigationObstacles already contains what they block.</summary>
    public IReadOnlyList<MapWaterArea> Waters { get; init; } = [];

    /// <summary>The sea of a generated map with its beaches and harbour places.</summary>
    public MapCoast? Coast
    {
        get => _coast;
        init
        {
            _coast = value;
            if (value is not null) Waters = [value.CreateWater()];
        }
    }
    private readonly MapCoast? _coast;

    /// <summary>Whether the map comes from the survey of a real place.</summary>
    public bool IsRealPlace => Settlement.ExactObstacles;

    /// <summary>Water and rows of houses cut sectors into parts that no vehicle can change between.</summary>
    internal bool HasSplitSectors => Rivers.Count > 0 || Coast is not null || IsRealPlace;

    public BattlefieldMapMetadata Metadata { get; }

    public IReadOnlyList<BattlefieldStartPosition> Starts { get; }

    public IReadOnlyList<BattlefieldResourceDepositDefinition> Resources { get; }

    public IReadOnlyList<BattlefieldWorldObjectDefinition> WorldObjects { get; }

    public IReadOnlyList<BattlefieldSiteDefinition> Sites { get; }

    public IReadOnlyList<BattlefieldRoadNodeDefinition> RoadNodes { get; }

    public IReadOnlyList<BattlefieldRoadEdgeDefinition> RoadEdges { get; }

    public IReadOnlyList<BattlefieldCrossingDefinition> Crossings { get; }

    public IReadOnlyList<BattlefieldObjectiveDefinition> Objectives { get; }

    public BattlefieldTerrainVisualDefinition TerrainVisual { get; }

    public IReadOnlyList<AxisAlignedBounds> StaticNavigationObstacles =>
        _staticNavigationObstacles;

    /// <summary>
    /// The obstacles that really stand on the map. A generated map also stores one area for each deposit, which keeps
    /// roads and houses off the ore. Nothing stands there, and trucks have to reach the extractor on it.
    /// </summary>
    public IReadOnlyList<AxisAlignedBounds> StandingObstacles => _standing ??=
        [.. _staticNavigationObstacles.Where(obstacle => !Resources.Any(deposit => IsDepositArea(obstacle, deposit)))];

    private AxisAlignedBounds[]? _standing;

    private static bool IsDepositArea(in AxisAlignedBounds obstacle, in BattlefieldResourceDepositDefinition deposit) =>
        obstacle.Center.X == deposit.Center.X && obstacle.Center.Z == deposit.Center.Z &&
        obstacle.Extents.X >= deposit.HalfExtents.X && obstacle.Extents.Z >= deposit.HalfExtents.Z;

    public BattlefieldCrossingDefinition GetCrossing(string key)
    {
        for (int index = 0; index < Crossings.Count; index++)
        {
            BattlefieldCrossingDefinition crossing = Crossings[index];
            if (string.Equals(crossing.Key, key, StringComparison.Ordinal))
            {
                return crossing;
            }
        }

        throw new KeyNotFoundException(
            $"Unknown battlefield crossing '{key}'.");
    }

    public BattlefieldRoadEdgeDefinition GetRoadEdge(string key)
    {
        for (int index = 0; index < RoadEdges.Count; index++)
        {
            BattlefieldRoadEdgeDefinition edge = RoadEdges[index];
            if (string.Equals(edge.Key, key, StringComparison.Ordinal))
            {
                return edge;
            }
        }

        throw new KeyNotFoundException(
            $"Unknown battlefield road edge '{key}'.");
    }

    /// <summary>The passages that heavy vehicles cannot use.</summary>
    public IReadOnlyCollection<AxisAlignedBounds> WeakCrossings => [.. Crossings.Where(crossing => crossing.IsWeak).Select(crossing => crossing.PassageBounds)];

    public IReadOnlyList<AxisAlignedBounds> CreateNavigationObstacles(
        IReadOnlyDictionary<string, bool>? crossingAvailability = null)
    {
        var obstacles = new List<AxisAlignedBounds>(
            _staticNavigationObstacles.Length + Crossings.Count);
        obstacles.AddRange(_staticNavigationObstacles);

        for (int index = 0; index < Crossings.Count; index++)
        {
            BattlefieldCrossingDefinition crossing = Crossings[index];
            bool operational =
                crossingAvailability is null ||
                !crossingAvailability.TryGetValue(
                    crossing.Key,
                    out bool explicitAvailability)
                    ? crossing.InitiallyOperational
                    : explicitAvailability;

            if (!operational)
            {
                obstacles.Add(crossing.PassageBounds);
            }
        }

        return obstacles;
    }

}
