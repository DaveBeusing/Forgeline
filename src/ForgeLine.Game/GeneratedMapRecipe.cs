using System.Text.Json.Serialization;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>Integer inputs to the complete, application-owned map pipeline.</summary>
public sealed record GeneratedMapRecipe
{
    public const int CurrentVersion = 1;
    public int GeneratorVersion { get; init; } = CurrentVersion;
    public ProceduralTerrainRecipe Terrain { get; init; } = new()
    {
        Generation = new()
        {
            Seed = 17, WidthInChunks = 12, HeightInChunks = 12,
            TerrainProfileId = ProceduralTerrainRecipe.ProfileId,
            ClimateProfileId = "climate.temperate.v1",
            GeographyProfileId = ProceduralStrategicLayoutGenerator.GeographyProfile,
            RulesProfileId = ProceduralStrategicLayoutGenerator.RulesProfile
        }
    };
    public string TacticalProfileId { get; init; } = "tactical.site-cover.v1";
    public string ScatterProfileId { get; init; } = EnvironmentScatterProfile.TemperateId;
    public string MaterialProfileId { get; init; } = "terrain.biome.v1";
    /// <summary>Villages, towns and fields. Null leaves them out and is not written, so older packages keep their identity.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SettlementProfileId { get; init; }
    /// <summary>The climate, which only changes the picture. Null is the temperate one and is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BiomeProfileId { get; init; }
    /// <summary>How many villages, towns, factories and farms, compared with the usual 1,000. Null is the usual number and is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SettlementDensityPermille { get; init; }
    /// <summary>How cover, open ground and landmarks are arranged around the places. Null leaves them as they fall and is not written.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CompositionProfileId { get; init; }
    public int ScatterDensityPermille { get; init; } = 650;
    public int MaximumScatterInstances { get; init; } = 1_000_000;

    /// <summary>The same recipe for another size, with the geography profile of that size.</summary>
    public GeneratedMapRecipe WithSize(int widthInChunks, int heightInChunks) => this with
    {
        // The limit is shared by all chunks. Twice as many keep a large map as green as a small one.
        MaximumScatterInstances = widthInChunks * heightInChunks > ProceduralStrategicLayoutGenerator.StandardSideInChunks * ProceduralStrategicLayoutGenerator.StandardSideInChunks
            ? Math.Max(MaximumScatterInstances, 2_000_000) : MaximumScatterInstances,
        Terrain = Terrain with
        {
            Generation = Terrain.Generation with
            {
                WidthInChunks = widthInChunks, HeightInChunks = heightInChunks,
                GeographyProfileId = ProceduralStrategicLayoutGenerator.ProfileFor(widthInChunks, heightInChunks, Rivers, CornerStarts, Coast)
            }
        }
    };

    /// <summary>How many rivers cross the map.</summary>
    [JsonIgnore]
    public int Rivers => ProceduralStrategicLayoutGenerator.RiversOf(Terrain.Generation.GeographyProfileId);

    /// <summary>The same recipe with none, one or two rivers. Without a river it is exactly the recipe of older maps.</summary>
    public GeneratedMapRecipe WithRivers(int count) => this with
    {
        Terrain = Terrain with
        {
            Generation = Terrain.Generation with
            {
                TerrainProfileId = count == 0 ? ProceduralTerrainRecipe.ProfileId : ProceduralTerrainRecipe.RiverProfileId,
                GeographyProfileId = ProceduralStrategicLayoutGenerator.ProfileFor(Terrain.Generation.WidthInChunks, Terrain.Generation.HeightInChunks, count, CornerStarts)
            }
        }
    };

    /// <summary>Whether a sea covers one border.</summary>
    [JsonIgnore]
    public bool Coast => ProceduralStrategicLayoutGenerator.HasCoast(Terrain.Generation.GeographyProfileId);

    /// <summary>The same recipe with a sea along one border and without rivers. Its contested resources lie in fields, and its bases always stand on opposite sides.</summary>
    public GeneratedMapRecipe WithCoast()
    {
        GeneratedMapRecipe dry = WithRivers(0).WithFields();
        return dry with { Terrain = dry.Terrain with { Generation = dry.Terrain.Generation with { GeographyProfileId = ProceduralStrategicLayoutGenerator.CoastGeographyProfile } } };
    }

    /// <summary>Whether the bases stand in opposite corners instead of opposite sides.</summary>
    [JsonIgnore]
    public bool CornerStarts => ProceduralStrategicLayoutGenerator.HasCornerStarts(Terrain.Generation.GeographyProfileId);

    public GeneratedMapRecipe WithCornerStarts(bool corners) => this with
    {
        Terrain = Terrain with
        {
            Generation = Terrain.Generation with
            {
                GeographyProfileId = ProceduralStrategicLayoutGenerator.ProfileFor(Terrain.Generation.WidthInChunks, Terrain.Generation.HeightInChunks, Rivers, corners, Coast)
            }
        }
    };

    /// <summary>The same recipe with amounts that fit the size, and with contested resources in fields. New maps use it; older recipes keep their deposits.</summary>
    public GeneratedMapRecipe WithFields() => this with
    {
        Terrain = Terrain with { Generation = Terrain.Generation with { RulesProfileId = ProceduralStrategicLayoutGenerator.FieldRulesProfile } }
    };

    public void Validate()
    {
        if (GeneratorVersion != CurrentVersion || Terrain is null)
            throw new InvalidDataException("Unsupported generated map generator version or missing terrain recipe.");
        Terrain.Validate();
        var grid = Terrain.Generation;
        bool river = Rivers > 0, turned = ProceduralStrategicLayoutGenerator.IsTurned(grid.GeographyProfileId);
        bool large = grid.GeographyProfileId == ProceduralStrategicLayoutGenerator.LargeGeographyProfile || turned && grid.WidthInChunks > ProceduralStrategicLayoutGenerator.StandardSideInChunks;
        var (smallest, largest) = large ? (ProceduralStrategicLayoutGenerator.StandardSideInChunks + 1, ProceduralStrategicLayoutGenerator.LargeSideInChunks)
            : (8, ProceduralStrategicLayoutGenerator.StandardSideInChunks);
        if (grid.Origin != new ChunkCoordinate(0, 0) || grid.WidthInChunks < smallest || grid.WidthInChunks > largest ||
            grid.HeightInChunks < smallest || grid.HeightInChunks > largest || grid.RegionSizeInChunks != 8 ||
            grid.ClimateProfileId != "climate.temperate.v1" ||
            !large && !turned && grid.GeographyProfileId != ProceduralStrategicLayoutGenerator.GeographyProfile ||
            river != (grid.TerrainProfileId == ProceduralTerrainRecipe.RiverProfileId) ||
            grid.RulesProfileId is not (ProceduralStrategicLayoutGenerator.RulesProfile or ProceduralStrategicLayoutGenerator.FieldRulesProfile) ||
            TacticalProfileId != "tactical.site-cover.v1" || !EnvironmentScatterProfile.IsKnown(ScatterProfileId) ||
            Coast && grid.RulesProfileId != ProceduralStrategicLayoutGenerator.FieldRulesProfile ||
            MaterialProfileId != "terrain.biome.v1" ||
            SettlementProfileId is not null && !SettlementGenerator.IsProfile(SettlementProfileId) ||
            SettlementDensityPermille is { } density && (SettlementProfileId is null || density is < SettlementGenerator.LowestDensityPermille or > SettlementGenerator.HighestDensityPermille or 1000) ||
            !MapCompositionProfiles.IsKnown(CompositionProfileId) || CompositionProfileId is not null && SettlementProfileId is null ||
            // The desert settlement uses models that no other climate loads.
            SettlementGenerator.IsDesert(SettlementProfileId) && BiomeProfileId != BiomeProfiles.Desert ||
            !BiomeProfiles.IsValidChoice(BiomeProfileId))
            throw new InvalidDataException("Unsupported generated map size or profile; geography version 1 requires 8..16 and version 2 requires 17..32 zero-origin chunks per axis.");
        _ = EnvironmentScatterProfile.ForMap(ScatterProfileId, ScatterDensityPermille, MaximumScatterInstances);
    }
}
