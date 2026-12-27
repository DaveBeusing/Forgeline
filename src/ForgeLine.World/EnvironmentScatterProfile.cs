namespace ForgeLine.World;

public enum ScatterClassification : byte { Tree = 1, Shrub = 2, Grass = 3, Rock = 4, IndustrialProp = 5, Landmark = 6 }

/// <summary>Physical sizes and conservative spacing are independent of presentation LOD.</summary>
public sealed record ScatterSpecies(string AssetId, ScatterClassification Classification,
    int WidthMillimeters, int HeightMillimeters, int DepthMillimeters, int RadiusMillimeters,
    ushort MinimumScalePermille, ushort MaximumScalePermille, ushort PivotHeightPermille,
    BiomeWeights Affinity, ushort MaximumSlope = 6000, ushort MinimumSoil = 0,
    ushort MinimumMoisture = 0, ushort MaximumMoisture = ushort.MaxValue,
    int MinimumTemperatureMilliCelsius = -50_000, int MaximumTemperatureMilliCelsius = 50_000);

/// <summary>
/// Where trees stand close together. A smooth field of random values decides it: above the threshold grows a wood, and
/// the band just above the threshold is its bushy edge.
/// </summary>
public sealed record ScatterWoods
{
    public int PeriodMillimeters { get; init; } = 288_000;
    /// <summary>Value of the field from 0 to 65535 where the edge begins, before the biome shifts it.</summary>
    public int Threshold { get; init; } = 37_000;
    public int EdgeWidth { get; init; } = 7_000;
    public int ClearingPeriodMillimeters { get; init; } = 88_000;
    /// <summary>Value of a second field above which a wood opens into a clearing.</summary>
    public int ClearingThreshold { get; init; } = 50_000;
    /// <summary>Share of the full distance that trees and shrubs of a wood keep, so that crowns touch and overlap.</summary>
    public int SpacingPermille { get; init; } = 300;
    /// <summary>Width of the strip along roads and fields that can carry a row of trees.</summary>
    public int LineWidthMillimeters { get; init; } = 6_000;
    /// <summary>Value of a third field above which such a strip has trees.</summary>
    public int LineThreshold { get; init; } = 42_000;

    internal bool IsValid => PeriodMillimeters is >= 64_000 and <= 1_024_000 && ClearingPeriodMillimeters is >= 32_000 and <= 1_024_000 &&
        Threshold is >= 0 and <= 65_535 && EdgeWidth is >= 1 and <= 65_535 && ClearingThreshold is >= 0 and <= 65_535 &&
        SpacingPermille is >= 200 and <= 1000 && LineWidthMillimeters is >= 0 and <= 16_000 && LineThreshold is >= 0 and <= 65_535;
}

/// <summary>Copied, bounded, versioned scatter rules. No mutable asset registry or render settings.</summary>
public sealed class EnvironmentScatterProfile
{
    private readonly ScatterSpecies[] _species;

    public EnvironmentScatterProfile(string id, IEnumerable<ScatterSpecies> species,
        int densityPermille = 650, int clusterPeriodMillimeters = 192_000,
        int maximumInstancesPerChunk = 4096, int maximumTotalInstances = 1_000_000, uint version = 1, ScatterWoods? woods = null)
    {
        if (version != (woods is null ? 1u : 2u) || woods is { IsValid: false } || !WorldGenerationRecipe.IsProfileId(id) || densityPermille is < 0 or > 1000 ||
            clusterPeriodMillimeters is < 64_000 or > 1_024_000 ||
            maximumInstancesPerChunk is < 1 or > 4096 || maximumTotalInstances is < 1 or > 4_000_000)
            throw new ArgumentException("Unsupported scatter profile or budgets.");
        ArgumentNullException.ThrowIfNull(species);
        var entries = new List<ScatterSpecies>();
        foreach (var item in species)
        {
            if (item is null || entries.Count == 64) throw new ArgumentException("Scatter palette exceeds 64 entries.", nameof(species));
            if (!WorldGenerationRecipe.IsProfileId(item.AssetId) || !Enum.IsDefined(item.Classification) ||
                item.WidthMillimeters is < 1 or > 32_000 || item.HeightMillimeters is < 1 or > 64_000 ||
                item.DepthMillimeters is < 1 or > 32_000 || item.RadiusMillimeters is < 250 or > 16_000 ||
                item.MinimumScalePermille is < 250 or > 2000 || item.MaximumScalePermille < item.MinimumScalePermille ||
                item.MaximumScalePermille > 2000 || item.PivotHeightPermille > 1000 ||
                item.MinimumMoisture > item.MaximumMoisture || item.Affinity.Sum == 0 ||
                item.MinimumTemperatureMilliCelsius < -50_000 || item.MaximumTemperatureMilliCelsius > 50_000 ||
                item.MinimumTemperatureMilliCelsius > item.MaximumTemperatureMilliCelsius)
                throw new ArgumentException("Invalid scatter species.", nameof(species));
            // Radius covers the maximum-scale rotated horizontal mesh bounding circle.
            long radius = (long)item.RadiusMillimeters * 2000;
            long sizeSquared = (long)item.WidthMillimeters * item.WidthMillimeters + (long)item.DepthMillimeters * item.DepthMillimeters;
            if (radius * radius < sizeSquared * item.MaximumScalePermille * item.MaximumScalePermille)
                throw new ArgumentException("Spacing radius does not contain the maximum scaled footprint.", nameof(species));
            entries.Add(item);
        }
        _species = entries.OrderBy(s => s.AssetId, StringComparer.Ordinal).ToArray();
        if (_species.Length == 0 || _species.Select(s => s.AssetId).Distinct(StringComparer.Ordinal).Count() != _species.Length)
            throw new ArgumentException("A nonempty unique asset palette is required.", nameof(species));
        Id = id; Version = version; Woods = woods; DensityPermille = densityPermille;
        ClusterPeriodMillimeters = clusterPeriodMillimeters;
        MaximumInstancesPerChunk = maximumInstancesPerChunk; MaximumTotalInstances = maximumTotalInstances;
        Species = Array.AsReadOnly(_species);
    }

    public string Id { get; }
    public uint Version { get; }
    /// <summary>Set for version 2. Version 1 spreads single trees.</summary>
    public ScatterWoods? Woods { get; }
    public int DensityPermille { get; }
    public int ClusterPeriodMillimeters { get; }
    public int MaximumInstancesPerChunk { get; }
    public int MaximumTotalInstances { get; }
    public IReadOnlyList<ScatterSpecies> Species { get; }

    public const string TemperateId = "scatter.temperate.v1", TemperateWoodsId = "scatter.temperate.v2";
    public static bool IsKnown(string? id) => id is TemperateId or TemperateWoodsId;

    /// <summary>The profile that a map names. Older maps keep version 1 and therefore their hashes.</summary>
    public static EnvironmentScatterProfile ForMap(string id, int densityPermille, int maximumTotalInstances) => id switch
    {
        TemperateId => Temperate(densityPermille, maximumTotalInstances),
        TemperateWoodsId => TemperateWoods(densityPermille, maximumTotalInstances),
        _ => throw new ArgumentException($"Unknown scatter profile '{id}'.", nameof(id))
    };

    public static EnvironmentScatterProfile Temperate(int densityPermille = 650, int maximumTotalInstances = 1_000_000) => new(
        TemperateId,
        [
            new("mesh.world.vegetation.conifer", ScatterClassification.Tree, 6000, 18000, 6000, 5500, 800, 1200, 0, new(6000,100,800,0,400), MinimumSoil: 8000),
            new("mesh.world.environment.conifer_swept", ScatterClassification.Tree, 7000,18000,7000,6500,800,1200,0,new(3000,50,500,0,200),MinimumSoil:8000),
            new("mesh.world.vegetation.broadleaf", ScatterClassification.Tree, 10000,14000,10000,9000,800,1200,0,new(5000,400,100,0,700),MinimumSoil:12000,MinimumMoisture:18000),
            new("mesh.world.environment.broadleaf_asymmetric", ScatterClassification.Tree, 10000,14000,10000,9000,800,1200,0,new(2500,200,50,0,350),MinimumSoil:12000,MinimumMoisture:18000),
            new("mesh.world.vegetation.scrub", ScatterClassification.Shrub,3000,2200,3000,2600,800,1200,0,new(1200,900,2800,200,700),MinimumSoil:3000),
            new("mesh.world.vegetation.grass_clump", ScatterClassification.Grass,1000,800,1000,900,800,1200,0,new(1000,6000,1800,100,3000),MinimumSoil:1000),
            new("mesh.world.prop.rock", ScatterClassification.Rock,4000,2500,3500,3300,800,1200,500,new(200,300,1800,6000,100),MaximumSlope:30000),
            new("mesh.world.environment.rock_leaning",ScatterClassification.Rock,4500,2500,4000,3700,800,1200,500,new(100,150,900,3000,50),MaximumSlope:30000),
            new("mesh.world.prop.crate",ScatterClassification.IndustrialProp,2000,1800,2000,1800,850,1150,500,new(1000,1000,1000,1000,1000),MaximumSlope:1200),
            new("mesh.world.prop.drum",ScatterClassification.IndustrialProp,1200,1800,1200,1100,850,1150,500,new(1000,1000,1000,1000,1000),MaximumSlope:1200),
            new("mesh.world.prop.pallet",ScatterClassification.IndustrialProp,2500,400,2000,1900,850,1150,500,new(1000,1000,1000,1000,1000),MaximumSlope:1200)
        ], densityPermille, maximumTotalInstances: maximumTotalInstances);

    /// <summary>Woods with dense cores, bushy edges and clearings, and rows of trees along roads and fields.</summary>
    public static EnvironmentScatterProfile TemperateWoods(int densityPermille = 650, int maximumTotalInstances = 1_000_000) => new(
        TemperateWoodsId,
        [
            Plant("oak_a", new(5000, 700, 200, 0, 300), 12_000), Plant("oak_b", new(3500, 700, 200, 0, 300), 12_000), Plant("oak_c", new(3500, 300, 100, 0, 200), 12_000),
            Plant("beech_a", new(5000, 200, 100, 0, 200), 12_000), Plant("beech_b", new(4000, 300, 100, 0, 200), 12_000), Plant("beech_c", new(3500, 100, 50, 0, 100), 12_000),
            Plant("birch_a", new(2500, 800, 700, 100, 1500), 5_000), Plant("birch_b", new(2500, 800, 700, 100, 1500), 5_000), Plant("birch_c", new(2000, 500, 500, 50, 1200), 5_000),
            Plant("poplar_a", new(300, 300, 0, 0, 1800), 10_000), Plant("poplar_b", new(300, 300, 0, 0, 1800), 10_000), Plant("poplar_c", new(200, 200, 0, 0, 1200), 10_000),
            Plant("spruce_a", new(6000, 200, 700, 300, 500), 6_000), Plant("spruce_b", new(6000, 300, 900, 500, 500), 6_000), Plant("spruce_c", new(4000, 100, 400, 100, 300), 6_000),
            Plant("pine_a", new(3500, 200, 1800, 900, 100), 3_000), Plant("pine_b", new(3000, 200, 1800, 900, 100), 3_000), Plant("pine_c", new(2500, 100, 1200, 500, 50), 3_000),
            Plant("dead_a", new(350, 60, 200, 100, 300), 0), Plant("dead_b", new(350, 60, 200, 100, 300), 0),
            Plant("hazel", new(1800, 500, 400, 0, 700), 5_000), Plant("hawthorn", new(1200, 800, 900, 100, 300), 3_000),
            Plant("elder", new(1500, 600, 300, 0, 900), 5_000), Plant("juniper", new(400, 200, 1500, 700, 0), 1_000),
            Plant("stump_a", new(260, 20, 40, 0, 60), 0), Plant("stump_b", new(260, 20, 60, 0, 60), 0),
            .. Temperate().Species.Where(static s => s.Classification is ScatterClassification.Grass or ScatterClassification.Rock or ScatterClassification.IndustrialProp)
        ], densityPermille, maximumTotalInstances: maximumTotalInstances, version: 2, woods: new());

    private static ScatterSpecies Plant(string name, BiomeWeights affinity, ushort minimumSoil)
    {
        ForestModel model = ForestCatalog.Get(name);
        const int Largest = 1100;
        // Half the diagonal of the square around the plant at its largest size.
        int radius = (int)Math.Ceiling(model.Width * Math.Sqrt(.5) * Largest / 1000) + 1;
        // The part below the ground is not part of the height.
        return new(model.AssetId, model.Plant is ForestPlant.Tree or ForestPlant.DeadTree ? ScatterClassification.Tree : ScatterClassification.Shrub,
            model.Width, model.Height - model.Foot, model.Width, Math.Max(250, radius), 780, Largest, 0, affinity, MinimumSoil: minimumSoil);
    }

    internal void WriteTo(WorldCanonicalWriter writer)
    {
        writer.WriteUInt32(Version); writer.WriteIdentifier(Id); writer.WriteInt32(DensityPermille);
        writer.WriteInt32(ClusterPeriodMillimeters); writer.WriteInt32(MaximumInstancesPerChunk); writer.WriteInt32(MaximumTotalInstances);
        if (Woods is { } woods)
            foreach (int value in new[] { woods.PeriodMillimeters, woods.Threshold, woods.EdgeWidth, woods.ClearingPeriodMillimeters, woods.ClearingThreshold,
                woods.SpacingPermille, woods.LineWidthMillimeters, woods.LineThreshold }) writer.WriteInt32(value);
        writer.WriteInt32(_species.Length);
        foreach (var s in _species)
        {
            writer.WriteIdentifier(s.AssetId); writer.WriteUInt32((uint)s.Classification);
            foreach (int value in new[] { s.WidthMillimeters, s.HeightMillimeters, s.DepthMillimeters, s.RadiusMillimeters,
                s.MinimumScalePermille, s.MaximumScalePermille, s.PivotHeightPermille,
                s.Affinity.Forest, s.Affinity.Meadow, s.Affinity.DrySlope, s.Affinity.Rock, s.Affinity.WetDepression,
                s.MaximumSlope, s.MinimumSoil, s.MinimumMoisture, s.MaximumMoisture,
                s.MinimumTemperatureMilliCelsius, s.MaximumTemperatureMilliCelsius }) writer.WriteInt32(value);
        }
    }
}
