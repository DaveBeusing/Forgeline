using System.Numerics;
using ForgeLine.Assets;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// Grass, low scrub and stones for the authored battlefields. It follows the ground materials the
/// player sees and is presentation only: nothing here blocks movement, sight or construction.
/// </summary>
public static class AuthoredGroundDetail
{
    /// <summary>Camera distance up to which every item is drawn, and the one where the last is gone.</summary>
    public const float FadeStartMeters = 300, FadeEndMeters = 900;

    private const string CentralDivideProfileId = "central_divide.production";
    private const ulong Seed = 0x47524F554E44;
    private const int RoadClearanceMillimeters = 11_000, ResourceClearanceMillimeters = 4_000, TrackClearanceMillimeters = 6_500;

    // Everything stays below 1 m, so that it cannot hide or be mistaken for a squad.
    private static readonly EnvironmentScatterProfile Profile = new("scatter.authored_detail.v1",
    [
        new("mesh.world.vegetation.grass_clump", ScatterClassification.Grass, 1600, 900, 1600, 700, 350, 600, 0, new(0, 6000, 1200, 150, 2500), MaximumSlope: 20_000),
        new("mesh.world.vegetation.scrub", ScatterClassification.Shrub, 3000, 2000, 3000, 1200, 300, 450, 0, new(0, 350, 700, 60, 250), MaximumSlope: 20_000),
        new("mesh.world.prop.rock", ScatterClassification.Rock, 3200, 1800, 2600, 900, 250, 420, 350, new(0, 180, 1500, 4000, 700), MaximumSlope: 30_000),
        new("mesh.world.environment.rock_leaning", ScatterClassification.Rock, 3400, 1700, 2800, 950, 250, 420, 350, new(0, 90, 700, 2000, 300), MaximumSlope: 30_000)
    ], densityPermille: 700, clusterPeriodMillimeters: 64_000, maximumInstancesPerChunk: 1500, maximumTotalInstances: 400_000);

    public static ChunkDecorationSnapshot Create(BattlefieldDefinition map, TerrainWorld terrain,
        TerrainPresentationProfile? profile = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(terrain);
        profile ??= CreateTerrainProfile(map, terrain);
        TerrainWorld ground = profile.Water?.Ground ?? terrain;
        int minX = terrain.Chunks.Min(c => c.Coordinate.X), minZ = terrain.Chunks.Min(c => c.Coordinate.Z);
        var recipe = new WorldGenerationRecipe
        {
            Seed = Seed,
            Origin = new(minX, minZ),
            WidthInChunks = terrain.Chunks.Max(c => c.Coordinate.X) - minX + 1,
            HeightInChunks = terrain.Chunks.Max(c => c.Coordinate.Z) - minZ + 1
        };
        // A real place has its own woods and parks, which stay visible as far as those of a generated map.
        PlaceGroundCover.Zones? zones = profile.Place is { } place && map.TacticalAreas.Woods is { } woods ? new(place.LandUse, woods) : null;
        var generator = new EnvironmentScatterGenerator(recipe, zones is null ? Profile : PlaceGroundCover.Plants,
            new GroundMaterials(ground, profile), new ScatterClearanceIndex(Clearance(map, profile.Water is not null)), zones);
        IReadOnlyList<TerrainChunk> chunks = terrain.Chunks;
        return new([.. ChunkWork.Run(chunks.Count, index => generator.GenerateChunk(chunks[index].Coordinate), cancellationToken), .. profile.CreateSurroundingPlants(terrain, cancellationToken)],
            map.Settlement, keepSettlementTrees: true, ground, profile.Biome) { FadeStartMeters = zones is null ? FadeStartMeters : 0, FadeEndMeters = zones is null ? FadeEndMeters : 0 };
    }

    /// <summary>
    /// The ground of the authored maps, with worn earth in villages, towns and fields. Central Divide has hand-placed
    /// yards and road traces. Every other map gets bare earth along its own roads and around its own bases and deposits.
    /// </summary>
    /// <param name="place">The survey of a real place, whose ground also continues beyond the border.</param>
    /// <param name="biomeProfileId">Another climate than that of the map, for pictures of one place in all of them.</param>
    public static TerrainPresentationProfile CreateTerrainProfile(BattlefieldDefinition map, TerrainWorld terrain, RuntimeAssetCatalog? assets = null, PlaceTerrainOutput? place = null, string? biomeProfileId = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(terrain);
        MapWater? water = MapWater.Create(map, terrain);
        var profile = TerrainPresentationProfile.CreateCentralDivide(assets).WithBiome(BiomeLook.For(biomeProfileId ?? map.TerrainVisual.BiomeProfileId), assets);
        if (map.TerrainVisual.ProfileId != CentralDivideProfileId)
            return profile.WithOnlyRegions(TerrainInfrastructureMask.ForAuthoredMap(map)).WithPlace(place).WithFields(map.Settlement).WithWater(water);
        return profile.WithRegions(TerrainInfrastructureMask.SettledGround(map.Settlement).Concat(TerrainInfrastructureMask.TrackGround(RoadAxes.Of(map))))
            .WithRegionsBelow([.. TerrainInfrastructureMask.BaseGround(map), .. TerrainInfrastructureMask.CrossingGround(map)])
            .WithFields(map.Settlement).WithWater(water);
    }

    private static IEnumerable<ScatterArea> Clearance(BattlefieldDefinition map, bool river)
    {
        var nodes = map.RoadNodes.ToDictionary(n => n.Key, n => n.Position, StringComparer.Ordinal);
        foreach (var edge in map.RoadEdges)
            yield return Corridor(nodes[edge.SourceNodeKey], nodes[edge.DestinationNodeKey], RoadClearanceMillimeters);
        foreach (var crossing in map.Crossings) yield return Rectangle(crossing.PassageBounds);
        // Plants and stones grow on the banks of a river. Without one the divide stays bare.
        if (!river) foreach (var obstacle in map.StaticNavigationObstacles) yield return Rectangle(obstacle);
        foreach (var resource in map.Resources)
            yield return Corridor(resource.Center, resource.Center,
                Radius(resource.HalfExtents.X * 2, resource.HalfExtents.Z * 2) + ResourceClearanceMillimeters);
        foreach (var street in map.Settlement.Streets)
            yield return new(ScatterAreaKind.Corridor, street.StartX, street.StartZ, street.EndX, street.EndZ, street.Width);
        foreach (var field in map.Settlement.Grounds.Where(g => g.Kind == SettlementGroundKind.Field))
        {
            yield return Along(field.X, field.Z, field.HalfWidth, field.HalfDepth, field.YawCentidegrees);
        }
        ushort track = SettlementCatalog.IndexOf("rail_track");
        foreach (var rail in map.Settlement.Objects)
            if (rail.Model == track) yield return new(ScatterAreaKind.Corridor, rail.X, rail.Z, rail.X, rail.Z, TrackClearanceMillimeters);
        if (map.TacticalAreas.Woods is not null)
            foreach (var house in map.Settlement.Objects)
            {
                SettlementModel model = SettlementCatalog.Models[house.Model];
                if (model.Role == SettlementRole.Building) yield return Along(house.X, house.Z, model.Width * house.ScalePermille / 2000, model.Depth * house.ScalePermille / 2000, house.YawCentidegrees);
            }
        foreach (var item in map.WorldObjects)
            yield return Corridor(item.Position, item.Position, Radius(item.Scale.X, item.Scale.Z));

        // A corridor along the middle covers a rectangle except for its corners.
        static ScatterArea Along(int x, int z, int halfWidth, int halfDepth, int yawCentidegrees)
        {
            int radius = Math.Min(halfWidth, halfDepth), rest = Math.Max(halfWidth, halfDepth) - radius;
            float yaw = yawCentidegrees * MathF.PI / 18000 + (halfWidth > halfDepth ? MathF.PI / 2 : 0);
            int right = (int)(MathF.Sin(yaw) * rest), down = (int)(MathF.Cos(yaw) * rest);
            return new(ScatterAreaKind.Corridor, x - right, z - down, x + right, z + down, radius);
        }
        static long Millimeters(float meters) => (long)MathF.Round(meters * 1000);
        static int Radius(float width, float depth) => Math.Min(120_000, (int)(new Vector2(width, depth).Length() * 500));
        static ScatterArea Corridor(Vector3 a, Vector3 b, int radius) => new(ScatterAreaKind.Corridor,
            Millimeters(a.X), Millimeters(a.Z), Millimeters(b.X), Millimeters(b.Z), radius);
        static ScatterArea Rectangle(AxisAlignedBounds b) => new(ScatterAreaKind.Rectangle,
            Millimeters(b.Minimum.X), Millimeters(b.Minimum.Z), Millimeters(b.Maximum.X), Millimeters(b.Maximum.Z));
    }

    /// <summary>Reads the drawn ground materials as growing conditions.</summary>
    private sealed class GroundMaterials(TerrainWorld terrain, TerrainPresentationProfile materials) : IEnvironmentQuery
    {
        private const float BuiltShare = .45f;

        public bool TrySample(long worldXMillimeters, long worldZMillimeters, out EnvironmentSample sample,
            EnvironmentSurface surface = EnvironmentSurface.Natural)
        {
            float x = worldXMillimeters / 1000f, z = worldZMillimeters / 1000f;
            sample = default;
            if (!terrain.TrySampleHeight(x, z, out float height) || !terrain.TrySampleNormal(x, z, out Vector3 normal)) return false;
            Span<float> weights = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
            materials.CalculateMaterialWeights(new(x, height, z), normal, weights);
            float built = weights[(int)TerrainMaterialSlot.IndustrialGround] + weights[(int)TerrainMaterialSlot.Concrete] +
                weights[(int)TerrainMaterialSlot.Scorched];
            ushort slope = (ushort)(Math.Clamp(1 - normal.Y, 0, 1) * 65535);
            int millimeters = (int)MathF.Round(height * 1000);
            if (built > BuiltShare || materials.Water?.Depth(x, z) > .2f)
            {
                sample = new(millimeters, 15_000, slope, 0, 0, EnvironmentSurface.Built, default);
                return true;
            }
            float natural = 1 - built;
            ushort Share(float weight) => (ushort)(Math.Clamp(weight / natural, 0, 1) * 65535);
            ushort dry = Share(weights[(int)TerrainMaterialSlot.Dirt]), wet = Share(weights[(int)TerrainMaterialSlot.Mud]);
            ushort rock = Share(weights[(int)TerrainMaterialSlot.Rock] + weights[(int)TerrainMaterialSlot.Gravel]);
            // Rounding leaves the sum short by a few units; meadow takes the exact remainder.
            ushort meadow = (ushort)Math.Max(0, 65535 - dry - wet - rock);
            sample = new(millimeters, 15_000, slope, 32_768, 32_768, EnvironmentSurface.Natural,
                new(0, meadow, dry, (ushort)(65535 - meadow - dry - wet), wet));
            return true;
        }
    }
}
