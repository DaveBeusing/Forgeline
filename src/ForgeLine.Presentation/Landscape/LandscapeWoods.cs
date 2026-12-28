using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Trees and shrubs in the woods of the country around a map. Only the part next to the border has them.</summary>
internal static class LandscapeWoods
{
    // The renderer keeps this many chunks of plants at once, and the overview shows all of them.
    private const int MaximumChunks = 256, MaximumRings = 2;
    private const ulong Seed = 0x574F4F4453;

    private static readonly EnvironmentScatterProfile Profile = CreateProfile();

    /// <param name="map">The chunks of the map, which carry their own plants.</param>
    internal static IEnumerable<EnvironmentScatterChunk> Create(LandscapeBelt belt, TerrainWorld map, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(belt);
        ArgumentNullException.ThrowIfNull(map);
        int minX = map.Chunks.Min(static c => c.Coordinate.X), minZ = map.Chunks.Min(static c => c.Coordinate.Z);
        int width = map.Chunks.Max(static c => c.Coordinate.X) - minX + 1, height = map.Chunks.Max(static c => c.Coordinate.Z) - minZ + 1;
        int rings = MaximumRings;
        while (rings > 0 && (width + 2 * rings) * (height + 2 * rings) > MaximumChunks) rings--;
        if (rings == 0 || map.Settings.ChunkSizeMeters != 256) yield break;
        // One more ring, because no plant stands on the outermost line of the area.
        var recipe = new WorldGenerationRecipe
        {
            Seed = Seed, Origin = new(minX - rings - 1, minZ - rings - 1), WidthInChunks = width + 2 * rings + 2, HeightInChunks = height + 2 * rings + 2
        };
        var generator = new EnvironmentScatterGenerator(recipe, Profile, new Country(belt), new ScatterClearanceIndex([]));
        for (int z = minZ - rings; z < minZ + height + rings; z++)
        for (int x = minX - rings; x < minX + width + rings; x++)
        {
            if (x >= minX && x < minX + width && z >= minZ && z < minZ + height) continue;
            cancellationToken.ThrowIfCancellationRequested();
            yield return generator.GenerateChunk(new(x, z));
        }
    }

    private static EnvironmentScatterProfile CreateProfile()
    {
        EnvironmentScatterProfile woods = EnvironmentScatterProfile.TemperateWoods();
        return new("scatter.landscape.v1", woods.Species.Where(static s => s.Classification is ScatterClassification.Tree or ScatterClassification.Shrub),
            densityPermille: 120, maximumInstancesPerChunk: 700, version: 2, woods: new() { LineWidthMillimeters = 0, SpacingPermille = 330 });
    }

    private sealed class Country(LandscapeBelt belt) : IEnvironmentQuery
    {
        public bool TrySample(long worldXMillimeters, long worldZMillimeters, out EnvironmentSample sample, EnvironmentSurface surface = EnvironmentSurface.Natural)
        {
            float x = worldXMillimeters / 1000f, z = worldZMillimeters / 1000f;
            sample = default;
            if (belt.Outside(x, z) < 12) return false;
            bool open = belt.IsOpen(x, z);
            ushort wood = (ushort)(belt.Wood(x, z) * 65535);
            sample = new((int)MathF.Round(belt.Height(x, z) * 1000), 12_000, (ushort)(Math.Clamp(1 - belt.Normal(x, z).Y, 0, 1) * 65535), 32_768, 32_768,
                open ? EnvironmentSurface.Built : EnvironmentSurface.Natural, new(wood, (ushort)(65535 - wood), 0, 0, 0));
            return true;
        }
    }
}
