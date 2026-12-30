using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Economy;
using ForgeLine.Game;
using ForgeLine.Presentation;
using ForgeLine.World;

namespace ForgeLine.Client;

/// <summary>Draws the picture of a generated map from the compiled map itself, never from the choices that led to it.</summary>
internal static class GeneratedMapPreview
{
    internal static readonly Vector4 Ore = new(.80f, .84f, .88f, 1), Volatiles = new(1, .72f, .30f, 1), Silicates = new(.38f, .86f, .92f, 1),
        Town = new(.62f, .16f, .12f, 1), Own = new(.34f, .82f, .92f, 1), Opponent = new(.95f, .30f, .20f, 1);
    private const int TreeHeightMillimeters = 4_000;

    internal static MapPreviewPicture Create(GeneratedMapPackage package, CancellationToken token)
    {
        const int side = MapPreviewPicture.Side;
        BattlefieldDefinition map = package.Definition;
        TerrainWorld terrain = package.CreateTerrain();
        float size = map.Metadata.WidthMeters, depth = map.Metadata.HeightMeters, cell = size / side, cellDepth = depth / side;
        var heights = new float[side * side];
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
                heights[z * side + x] = terrain.TrySampleHeight((x + .5f) * cell, (z + .5f) * cellDepth, out float height) ? height
                    : throw new InvalidOperationException("The preview asks for ground outside of the map.");
        float lowest = heights.Min();

        var trees = new int[side * side];
        foreach (EnvironmentScatterChunk chunk in package.GenerateDecorations(token))
        {
            float left = chunk.Coordinate.X * terrain.Settings.ChunkSizeMeters, top = chunk.Coordinate.Z * terrain.Settings.ChunkSizeMeters;
            foreach (ScatterInstance plant in chunk.Instances)
                if (chunk.Profile.Species[plant.SpeciesIndex].HeightMillimeters >= TreeHeightMillimeters)
                    trees[CellAt((left + plant.LocalXMillimeters / 1000f) / size, (top + plant.LocalZMillimeters / 1000f) / depth)]++;
        }

        var (land, wood, field) = Colors(package.Manifest.Recipe.BiomeProfileId);
        var fields = new bool[side * side];
        foreach (SettlementGround ground in map.Settlement.Grounds)
            if (ground.Kind == SettlementGroundKind.Field) MarkField(ground);
        var colors = new Vector4[side * side];
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                int at = z * side + x;
                // Height gives the brightness, the slope toward the light from the upper left makes the hills readable.
                float slope = heights[at] - heights[Math.Min(z + 1, side - 1) * side + Math.Min(x + 1, side - 1)];
                float light = Math.Clamp(.62f + (heights[at] - lowest) * .011f + slope / cell * 2.2f, .3f, 1.35f);
                Vector3 color = fields[at] ? field : land;
                float cover = Math.Clamp(trees[at] * 90f / (cell * cellDepth), 0, .85f);
                // Few steps keep long runs of one color, which the menu draws as one rectangle.
                color = Vector3.Lerp(color, wood, MathF.Round(cover * 6) / 6) * (MathF.Round(light * 20) / 20);
                colors[at] = new(Vector3.Clamp(color, Vector3.Zero, Vector3.One), 1);
            }

        var scale = new Vector2(1 / size, 1 / depth);
        var lines = new List<MapPreviewLine>();
        var water = new Vector4(.16f, .42f, .60f, 1);
        foreach (MapRiver river in map.Rivers)
            for (int i = 1; i < river.Points.Count; i++)
            {
                RiverPoint a = river.Points[i - 1], b = river.Points[i];
                lines.Add(new(new Vector2(a.X, a.Z) * scale, new Vector2(b.X, b.Z) * scale, MathF.Max((a.WidthMeters + b.WidthMeters) / 2, size * .012f) / size, water));
            }
        var nodes = map.RoadNodes.ToDictionary(node => node.Key, node => node.Position, StringComparer.Ordinal);
        var road = new Vector4(.90f, .82f, .62f, 1);
        foreach (var edge in map.RoadEdges)
        {
            Vector3 a = nodes[edge.SourceNodeKey], b = nodes[edge.DestinationNodeKey];
            lines.Add(new(new Vector2(a.X, a.Z) * scale, new Vector2(b.X, b.Z) * scale, .007f, road));
        }

        var marks = new List<MapPreviewMark>();
        // Every building counts, so a town looks larger than a farm.
        var taken = new HashSet<(int, int)>();
        foreach (SettlementObject building in map.Settlement.Objects)
        {
            if (SettlementCatalog.Models[building.Model].Role != SettlementRole.Building) continue;
            Vector2 position = new Vector2(building.X, building.Z) / 1000 * scale;
            if (taken.Add(((int)(position.X * 128), (int)(position.Y * 128)))) marks.Add(new(position, .009f, Town));
        }
        foreach (var deposit in map.Resources)
            marks.Add(new(new Vector2(deposit.Center.X, deposit.Center.Z) * scale, .024f,
                deposit.ResourceId == ResourceIds.FerrousOre ? Ore : deposit.ResourceId == ResourceIds.Volatiles ? Volatiles : Silicates));
        foreach (var start in map.Starts)
            marks.Add(new(new Vector2(start.CommandCorePosition.X, start.CommandCorePosition.Z) * scale, .07f,
                start.Player.Value == 1 ? Own : Opponent, start.Player.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        return new(colors, lines, marks);

        static int CellAt(float x, float z) => Math.Clamp((int)(z * side), 0, side - 1) * side + Math.Clamp((int)(x * side), 0, side - 1);

        void MarkField(SettlementGround ground)
        {
            var (sin, cos) = MathF.SinCos(ground.YawCentidegrees / 100f * MathF.PI / 180);
            float reach = (ground.HalfWidth + ground.HalfDepth) / 1000f, centerX = ground.X / 1000f, centerZ = ground.Z / 1000f;
            for (int z = Math.Max(0, (int)((centerZ - reach) / cellDepth)); z <= Math.Min(side - 1, (int)((centerZ + reach) / cellDepth)); z++)
                for (int x = Math.Max(0, (int)((centerX - reach) / cell)); x <= Math.Min(side - 1, (int)((centerX + reach) / cell)); x++)
                {
                    float dx = (x + .5f) * cell - centerX, dz = (z + .5f) * cellDepth - centerZ;
                    if (MathF.Abs(dx * cos - dz * sin) * 1000 <= ground.HalfWidth && MathF.Abs(dx * sin + dz * cos) * 1000 <= ground.HalfDepth) fields[z * side + x] = true;
                }
        }
    }

    private static (Vector3 Land, Vector3 Wood, Vector3 Field) Colors(string? biome) => BiomeProfiles.Resolve(biome) switch
    {
        BiomeProfiles.Winter => (new(.80f, .84f, .88f), new(.30f, .38f, .40f), new(.70f, .72f, .72f)),
        BiomeProfiles.Autumn => (new(.52f, .47f, .27f), new(.50f, .26f, .10f), new(.62f, .52f, .30f)),
        BiomeProfiles.Desert => (new(.78f, .63f, .42f), new(.42f, .45f, .22f), new(.56f, .56f, .30f)),
        _ => (new(.42f, .52f, .28f), new(.14f, .27f, .12f), new(.66f, .60f, .32f))
    };
}
