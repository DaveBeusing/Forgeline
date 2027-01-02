using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public interface IChunkDecorationProvider
{
    // Only immutable public scenery. No live entities, intelligence or simulation queries.
    ChunkDecorationSnapshot Capture();
}

public sealed class ChunkDecorationProvider(ChunkDecorationSnapshot snapshot) : IChunkDecorationProvider
{
    private readonly ChunkDecorationSnapshot _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    public ChunkDecorationSnapshot Capture() => _snapshot;
}

public sealed class ChunkDecorationSnapshot
{
    public const int MaximumChunks = 4096, MaximumInstances = 2_000_000, MaximumAssets = 192;
    internal readonly ChunkDecorationChunk[] Chunks;
    public int ChunkCount => Chunks.Length;
    public int InstanceCount { get; }
    /// <summary>Camera distance where small ground detail starts to thin out; zero keeps it up to the overview.</summary>
    public float FadeStartMeters { get; init; }
    public float FadeEndMeters { get; init; }
    /// <summary>The clothes of all plants of the forest kit.</summary>
    public ForestSeason Season { get; init; }
    internal SettlementPlan Settlement { get; }
    /// <summary>The ground below, on which broken plants come to rest.</summary>
    internal ITerrainQuery? Ground { get; }
    public long CompactInstanceBytes => (long)InstanceCount * 28;

    /// <param name="chunks">Wild plants and rocks.</param>
    /// <param name="settlement">Buildings, vehicles, fields and planted trees of the same map.</param>
    /// <param name="keepSettlementTrees">Keeps planted trees and hedges when the small ground detail fades out.</param>
    /// <param name="ground">The ground below the settlement. Without it the yards stay empty.</param>
    /// <param name="climate">Decides the season of the plants and what lies on fields and in yards.</param>
    public ChunkDecorationSnapshot(IEnumerable<EnvironmentScatterChunk> chunks, SettlementPlan? settlement = null, bool keepSettlementTrees = false,
        ITerrainQuery? ground = null, BiomeLook? climate = null)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        climate ??= BiomeLook.Temperate;
        Season = climate.Season;
        var copied = new List<ChunkDecorationChunk>();
        var coordinates = new HashSet<ChunkCoordinate>();
        var identities = new HashSet<ulong>();
        var assets = new HashSet<string>(StringComparer.Ordinal);
        Settlement = settlement ?? SettlementPlan.Empty;
        Ground = ground;
        var built = SettlementDecoration.CreateChunks(Settlement, keepSettlementTrees, ground, climate.Harvest);
        foreach (var chunk in chunks)
        {
            ArgumentNullException.ThrowIfNull(chunk);
            if (copied.Count == MaximumChunks || !coordinates.Add(chunk.Coordinate))
                throw new ArgumentException("Decoration chunk budget or unique ownership violated.", nameof(chunks));
            ScatterSpecies[] species = chunk.Profile.Species.ToArray();
            ScatterInstance[] instances = chunk.Instances.ToArray();
            if (built.TryGetValue(chunk.Coordinate, out var settled))
            {
                instances = [.. instances, .. settled.Instances.Select(i => i with { SpeciesIndex = (ushort)(i.SpeciesIndex + species.Length) })];
                species = [.. species, .. settled.Species];
            }
            if ((long)InstanceCount + instances.Length > MaximumInstances)
                throw new ArgumentException("Decoration instance budget exceeded.", nameof(chunks));
            foreach (var item in species)
                if (assets.Add(item.AssetId) && assets.Count > MaximumAssets)
                    throw new ArgumentException("Decoration asset palette exceeds its budget.", nameof(chunks));
            Array.Sort(instances, (a, b) => a.StableId.CompareTo(b.StableId));
            foreach (var item in instances)
                if (!identities.Add(item.StableId))
                    throw new ArgumentException("Decoration stable identities must be globally unique.", nameof(chunks));
            copied.Add(new(chunk.Coordinate, species, instances));
            InstanceCount += instances.Length;
        }
        Chunks = copied.OrderBy(c => c.Coordinate.Z).ThenBy(c => c.Coordinate.X).ToArray();
        uint ordinal = 1;
        for (int number = 0; number < Chunks.Length; number++) Chunks[number].Number = number;
        foreach (var chunk in Chunks) { chunk.FirstOrdinal = ordinal; ordinal = checked(ordinal + (uint)chunk.Instances.Length); }
    }

    /// <summary>Share of items that stays at this camera distance.</summary>
    internal float DetailShare(RtsCamera camera) => MathF.Min(RtsOverviewDetail.SceneryShare(camera),
        FadeStartMeters > 0 && FadeEndMeters > FadeStartMeters
            ? RtsOverviewDetail.FadeShare(camera.Distance, FadeStartMeters, FadeEndMeters) : 1);

    public ScatterInstance[] CaptureInstances(ChunkCoordinate coordinate) =>
        Chunks.Single(c => c.Coordinate == coordinate).Instances.ToArray();
}

internal sealed class ChunkDecorationChunk
{
    internal readonly ChunkCoordinate Coordinate;
    internal readonly ScatterSpecies[] Species;
    internal readonly ScatterInstance[] Instances;
    internal readonly AxisAlignedBounds Bounds;
    internal uint FirstOrdinal;
    /// <summary>Place in the snapshot.</summary>
    internal int Number;

    /// <summary>
    /// Lower items cast no shadow. At game distance it is hardly visible, but thousands of
    /// them would fill the shadow budget and cost more time than the rest of the frame.
    /// </summary>
    internal const float MinimumCasterHeightMeters = 1;
    internal bool HasShadowCasters { get; }
    private static bool CastsShadow(float heightMeters) => heightMeters >= MinimumCasterHeightMeters;
    internal static bool CastsShadow(RenderInstance item) => CastsShadow(item.Transform.Scale.Y);

    // Population that a scenery share needs, in equal steps. The last level keeps every item.
    internal const int DetailLevels = 8;
    private readonly int[] _levelCounts = new int[DetailLevels + 1];
    internal int Count(int level) => _levelCounts[level];
    internal static int DetailLevel(float share) => (int)MathF.Ceiling(share * DetailLevels);
    internal static bool IncludedAt(int level, in ScatterInstance item) => level == DetailLevels || item.Classification == ScatterClassification.Landmark ||
        RtsOverviewDetail.SceneryScale(level / (float)DetailLevels, VegetationRenderSettings.Rank(item.StableId)) > 0;

    internal ChunkDecorationChunk(ChunkCoordinate coordinate, ScatterSpecies[] species, ScatterInstance[] instances)
    {
        Coordinate = coordinate; Species = species; Instances = instances;
        Vector3 minimum = new(float.PositiveInfinity), maximum = new(float.NegativeInfinity);
        foreach (var item in instances)
        {
            for (int level = 0; level <= DetailLevels; level++) if (IncludedAt(level, item)) _levelCounts[level]++;
            ScatterTransform transform = Transform(item);
            HasShadowCasters |= CastsShadow(transform.SizeMeters.Y);
            // Sphere around the supplied pivot encloses every yaw, local anchor and wind sweep.
            float radius = transform.SizeMeters.Length() * (1 + VegetationVisualMotion.MaximumAngle);
            minimum = Vector3.Min(minimum, transform.PositionMeters - new Vector3(radius));
            maximum = Vector3.Max(maximum, transform.PositionMeters + new Vector3(radius));
        }
        Bounds = instances.Length == 0 ? default : new(minimum, maximum);
    }

    internal ScatterTransform Transform(in ScatterInstance item)
    {
        var s = Species[item.SpeciesIndex];
        return new(new((float)(((long)Coordinate.X * 256_000 + item.LocalXMillimeters) / 1000.0), item.HeightMillimeters / 1000f,
                (float)(((long)Coordinate.Z * 256_000 + item.LocalZMillimeters) / 1000.0)),
            new Vector3(s.WidthMillimeters, s.HeightMillimeters, s.DepthMillimeters) * (item.ScalePermille / 1_000_000f),
            item.YawCentidegrees / 100f, item.TintUnorm8 / 255f);
    }
}

/// <param name="IsLandmark">Keeps its full size while the overview thins out plants and small objects.</param>
public readonly record struct DecorationRenderMetadata(ulong StableId, string? MeshAssetId, float PivotHeight, float Tint, bool IsLandmark = false)
{
    public bool IsSpecified => MeshAssetId is not null;
    /// <summary>The clothes of a plant of the forest kit.</summary>
    public ForestSeason Season { get; init; }
    /// <summary>A model of the settlement kit. It changes its form by the pixels that a meter covers.</summary>
    public bool IsSettlement { get; init; }
    public bool IsCrop { get; init; }
    /// <summary>A piece of a field, with or without plants. It is worked every year, so no moss grows on it.</summary>
    public bool IsField { get; init; }
    /// <summary>Broken by a vehicle or a shell. The wind no longer moves it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsBroken { get; init; }
    /// <summary>A bounded visual part whose copied transform changes between ticks, such as a falling wall section.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasTransformMotion { get; init; }
}
