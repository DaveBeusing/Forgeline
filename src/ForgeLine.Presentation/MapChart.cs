using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// The printed part of the situation map: relief, contour lines, woods, water, roads and built-up areas. It is painted once
/// for a match from public map data only, so it says nothing about the enemy. North is at the top.
/// </summary>
public sealed class MapChart
{
    /// <summary>Pixels along the longer side of the map.</summary>
    public const int DetailPixels = 1024, SmallPixels = 320;
    private const float WoodCellMeters = 16;
    // A cell belongs to a wood if this many trees stand on it and the cells around it, on average.
    private const float WoodTrees = .38f;
    private static readonly Vector4 Low = Rgb(29, 37, 38), High = Rgb(70, 77, 73), Wood = Rgb(26, 58, 45, .82f), Field = Rgb(86, 84, 62, .30f),
        ContourLine = Rgb(150, 164, 156, .20f), MainContourLine = Rgb(170, 184, 176, .38f), WaterArea = Rgb(41, 91, 120), Street = Rgb(150, 156, 150, .75f),
        RoadEdge = Rgb(16, 21, 22, .9f), Road = Rgb(196, 200, 190), House = Rgb(134, 141, 137);

    private MapChart(string name, MapChartSheet detail, MapChartSheet small, float contourMeters) => (Name, Detail, Small, ContourMeters) = (name, detail, small, contourMeters);

    public string Name { get; }

    /// <summary>For the situation map on the whole screen.</summary>
    public MapChartSheet Detail { get; }

    /// <summary>For the minimap: no contour lines and wider roads, because at that size only the shape of the land is readable.</summary>
    public MapChartSheet Small { get; }

    /// <summary>Height between two contour lines.</summary>
    public float ContourMeters { get; }

    /// <summary>Paints the map as the match shows it.</summary>
    public static MapChart Create(BattlefieldDefinition map, TerrainWorld terrain, TerrainPresentationProfile? profile, IChunkDecorationProvider? scenery) =>
        Create(map, profile?.Water?.Ground ?? terrain, profile?.Water?.Reaches ?? [], scenery?.Capture());

    /// <param name="map">Roads and settlements.</param>
    /// <param name="ground">The ground that is drawn, with the bed of a river.</param>
    /// <param name="water">Rivers.</param>
    /// <param name="scenery">Trees. Without it the map has no woods.</param>
    public static MapChart Create(BattlefieldDefinition map, TerrainWorld ground, IReadOnlyList<WaterPoint[]> water, ChunkDecorationSnapshot? scenery)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(ground);
        ArgumentNullException.ThrowIfNull(water);
        AxisAlignedBounds world = ground.WorldBounds;
        float[] woods = Woods(world, scenery, out int columns);
        float contour = ContourStep(ground);
        return new(map.Metadata.DisplayName, Paint(DetailPixels, true), Paint(SmallPixels, false), contour);

        MapChartSheet Paint(int longest, bool detail)
        {
            var brush = new Brush(world, longest);
            PaintGround(brush, ground, woods, columns, detail ? contour : 0);
            foreach (SettlementGround field in map.Settlement.Grounds)
                if (field.Kind == SettlementGroundKind.Field)
                    brush.Box(new(field.X / 1000f, field.Z / 1000f), new(field.HalfWidth / 1000f, field.HalfDepth / 1000f), Yaw(field.YawCentidegrees), Field);
            foreach (WaterPoint[] river in water)
                for (int i = 1; i < river.Length; i++)
                    brush.Line(river[i - 1].Position, river[i].Position, (river[i - 1].WidthMeters + river[i].WidthMeters) * .5f, 2, WaterArea);
            foreach (MapWaterArea area in map.Waters) brush.Area(area.Outline, area.Holes, WaterArea);
            if (detail)
                foreach (SettlementStreet street in map.Settlement.Streets) brush.Line(street.Start, street.End, street.WidthMeters, 1.2f, Street);
            (Vector2 Start, Vector2 End, float Width)[] roads = [.. Roads(map)];
            foreach (var road in roads) brush.Line(road.Start, road.End, road.Width + 3 / brush.PixelsPerMeter, 4, RoadEdge);
            foreach (var road in roads) brush.Line(road.Start, road.End, road.Width, 1.7f, Road);
            foreach (SettlementObject item in map.Settlement.Objects)
            {
                SettlementModel model = SettlementCatalog.Models[item.Model];
                if (model.Role != SettlementRole.Building) continue;
                // A small sheet joins the houses of a street to blocks.
                float scale = item.ScalePermille / 2_000_000f, grow = detail ? 0 : .5f / brush.PixelsPerMeter;
                brush.Box(new(item.X / 1000f, item.Z / 1000f), new(model.Width * scale + grow, model.Depth * scale + grow), Yaw(item.YawCentidegrees), House);
            }
            return brush.Finish();
        }
    }

    private static IEnumerable<(Vector2 Start, Vector2 End, float Width)> Roads(BattlefieldDefinition map)
    {
        const float RoadMeters = 8;
        var nodes = map.RoadNodes.ToDictionary(n => n.Key, n => new Vector2(n.Position.X, n.Position.Z), StringComparer.Ordinal);
        if (RoadVisualNetwork.Create(map) is { } network)
        {
            foreach (Vector2[] line in network.Roads)
                for (int i = 1; i < line.Length; i++) yield return (line[i - 1], line[i], RoadMeters);
            // The network leaves the bridges to their models.
            foreach (BattlefieldCrossingDefinition crossing in map.Crossings)
                if (map.GetRoadEdge(crossing.LogisticsEdgeKey) is var deck) yield return (nodes[deck.SourceNodeKey], nodes[deck.DestinationNodeKey], RoadMeters);
            yield break;
        }
        foreach (BattlefieldRoadEdgeDefinition edge in map.RoadEdges)
            yield return (nodes[edge.SourceNodeKey], nodes[edge.DestinationNodeKey], RoadMeters);
    }

    /// <summary>Round steps, about ten lines between the lowest and the highest place.</summary>
    private static float ContourStep(TerrainWorld ground)
    {
        float range = ground.Chunks.Max(static c => c.Heightfield.MaximumHeight) - ground.Chunks.Min(static c => c.Heightfield.MinimumHeight);
        foreach (float step in (ReadOnlySpan<float>)[1, 2, 5, 10, 20, 50]) if (range <= step * 14) return step;
        return 100;
    }

    private static float[] Woods(in AxisAlignedBounds world, ChunkDecorationSnapshot? scenery, out int columns)
    {
        columns = Math.Max(1, (int)MathF.Ceiling((world.Maximum.X - world.Minimum.X) / WoodCellMeters));
        int rows = Math.Max(1, (int)MathF.Ceiling((world.Maximum.Z - world.Minimum.Z) / WoodCellMeters));
        var trees = new float[columns * rows];
        foreach (ChunkDecorationChunk chunk in scenery?.Chunks ?? [])
            foreach (ScatterInstance item in chunk.Instances)
            {
                if (item.Classification != ScatterClassification.Tree) continue;
                Vector3 place = chunk.Transform(item).PositionMeters;
                int x = (int)MathF.Floor((place.X - world.Minimum.X) / WoodCellMeters), z = (int)MathF.Floor((place.Z - world.Minimum.Z) / WoodCellMeters);
                if (x >= 0 && z >= 0 && x < columns && z < rows) trees[z * columns + x]++;
            }

        // Single trees do not make a wood.
        var share = new float[trees.Length];
        for (int z = 0; z < rows; z++)
        for (int x = 0; x < columns; x++)
        {
            float sum = 0;
            int cells = 0;
            for (int row = Math.Max(0, z - 2); row <= Math.Min(rows - 1, z + 2); row++)
            for (int column = Math.Max(0, x - 2); column <= Math.Min(columns - 1, x + 2); column++) { sum += trees[row * columns + column]; cells++; }
            share[z * columns + x] = sum / cells;
        }
        return share;
    }

    private static void PaintGround(Brush brush, TerrainWorld ground, float[] woods, int columns, float contour)
    {
        int width = brush.Width, height = brush.Height;
        var heights = new float[width * height];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            Vector2 place = brush.Place(x, y);
            heights[y * width + x] = ground.TrySampleHeight(place.X, place.Y, out float value) ? value : 0;
        }
        float lowest = heights.Min(), range = MathF.Max(1, heights.Max() - lowest), meters = 1 / brush.PixelsPerMeter;
        int rows = woods.Length / columns;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            float here = heights[y * width + x], east = heights[y * width + Math.Min(x + 1, width - 1)], south = heights[Math.Min(y + 1, height - 1) * width + x];
            // Light from the north-west, as on printed maps.
            float light = Math.Clamp(1 + ((here - east) + (here - south)) / meters * -1.1f, .72f, 1.4f);
            Vector4 color = Vector4.Lerp(Low, High, (here - lowest) / range) * light;
            Vector2 place = (brush.Place(x, y) - brush.Origin) / WoodCellMeters - new Vector2(.5f);
            float wood = Bilinear(woods, columns, rows, place);
            color = Blend(color, Wood, Math.Clamp((wood - WoodTrees) * 5, 0, 1));
            if (contour > 0)
            {
                int line = (int)MathF.Floor(here / contour), right = (int)MathF.Floor(east / contour), below = (int)MathF.Floor(south / contour);
                if (line != right || line != below)
                    color = Blend(color, Math.Max(line, Math.Max(right, below)) % 5 == 0 ? MainContourLine : ContourLine, 1);
            }
            brush.Set(x, y, color);
        }
    }

    private static float Bilinear(float[] values, int columns, int rows, Vector2 at)
    {
        int x = (int)MathF.Floor(at.X), z = (int)MathF.Floor(at.Y);
        float u = at.X - x, v = at.Y - z;
        return (Value(x, z) * (1 - u) + Value(x + 1, z) * u) * (1 - v) + (Value(x, z + 1) * (1 - u) + Value(x + 1, z + 1) * u) * v;
        float Value(int column, int row) => values[Math.Clamp(row, 0, rows - 1) * columns + Math.Clamp(column, 0, columns - 1)];
    }

    private static float Yaw(ushort centidegrees) => centidegrees * MathF.PI / 18000;
    private static Vector4 Rgb(byte r, byte g, byte b, float a = 1) => new(r / 255f, g / 255f, b / 255f, a);
    private static Vector4 Blend(Vector4 below, Vector4 color, float share) => Vector4.Lerp(below, color with { W = 1 }, color.W * share);

    private sealed class Brush
    {
        private readonly Vector4[] _pixels;
        private readonly AxisAlignedBounds _world;

        internal Brush(in AxisAlignedBounds world, int longest)
        {
            _world = world;
            float width = world.Maximum.X - world.Minimum.X, depth = world.Maximum.Z - world.Minimum.Z;
            PixelsPerMeter = longest / MathF.Max(width, depth);
            Width = Math.Max(1, (int)MathF.Round(width * PixelsPerMeter));
            Height = Math.Max(1, (int)MathF.Round(depth * PixelsPerMeter));
            _pixels = new Vector4[Width * Height];
        }

        internal int Width { get; }
        internal int Height { get; }
        internal float PixelsPerMeter { get; }
        internal Vector2 Origin => new(_world.Minimum.X, _world.Minimum.Z);

        /// <summary>The place in the middle of a pixel. The first row is the north border.</summary>
        internal Vector2 Place(int x, int y) => new(_world.Minimum.X + (x + .5f) / PixelsPerMeter, _world.Minimum.Z + (y + .5f) / PixelsPerMeter);

        internal void Set(int x, int y, Vector4 color) => _pixels[y * Width + x] = color;

        internal void Line(Vector2 from, Vector2 to, float meters, float minimumPixels, Vector4 color)
        {
            Vector2 a = Pixel(from), b = Pixel(to), along = b - a;
            float half = MathF.Max(meters * PixelsPerMeter, minimumPixels) * .5f, length = along.LengthSquared();
            Fill(Vector2.Min(a, b) - new Vector2(half + 1), Vector2.Max(a, b) + new Vector2(half + 1), color, point =>
                half + .5f - Vector2.Distance(point, a + along * (length > 0 ? Math.Clamp(Vector2.Dot(point - a, along) / length, 0, 1) : 0)));
        }

        internal void Box(Vector2 center, Vector2 half, float yaw, Vector4 color)
        {
            Vector2 middle = Pixel(center), size = half * PixelsPerMeter;
            var (sine, cosine) = MathF.SinCos(yaw);
            Fill(middle - new Vector2(size.Length() + 1), middle + new Vector2(size.Length() + 1), color, point =>
            {
                Vector2 from = point - middle;
                Vector2 local = new(MathF.Abs(from.X * cosine - from.Y * sine), MathF.Abs(from.Y * cosine + from.X * sine));
                return MathF.Min(size.X + .5f - local.X, size.Y + .5f - local.Y);
            });
        }

        /// <summary>Fills an outline in decimeters, with four samples per pixel along each axis.</summary>
        internal void Area(int[] outline, int[][] holes, Vector4 color)
        {
            const int samples = 4;
            var cover = new Dictionary<int, int>();
            var sides = new List<float>();
            float step = 1 / (PixelsPerMeter * samples);
            int[][] rings = [outline, .. holes];
            for (int line = 0; line < Height * samples; line++)
            {
                float z = _world.Minimum.Z + (line + .5f) * step;
                sides.Clear();
                foreach (int[] ring in rings)
                    for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2)
                        if (ring[i + 1] / 10f <= z != ring[j + 1] / 10f <= z)
                            sides.Add((ring[i] + (z * 10 - ring[i + 1]) * (ring[j] - ring[i]) / (ring[j + 1] - ring[i + 1])) / 10);
                sides.Sort();
                for (int pair = 0; pair + 1 < sides.Count; pair += 2)
                    for (int sample = Math.Max(0, (int)MathF.Ceiling((sides[pair] - _world.Minimum.X) / step - .5f)); sample < Width * samples && _world.Minimum.X + (sample + .5f) * step <= sides[pair + 1]; sample++)
                    {
                        int pixel = line / samples * Width + sample / samples;
                        cover[pixel] = cover.GetValueOrDefault(pixel) + 1;
                    }
            }
            foreach ((int pixel, int count) in cover) _pixels[pixel] = Blend(_pixels[pixel], color, count / (float)(samples * samples));
        }

        private Vector2 Pixel(Vector2 place) => new((place.X - _world.Minimum.X) * PixelsPerMeter, (place.Y - _world.Minimum.Z) * PixelsPerMeter);

        private void Fill(Vector2 minimum, Vector2 maximum, Vector4 color, Func<Vector2, float> cover)
        {
            for (int y = Math.Max(0, (int)minimum.Y); y <= Math.Min(Height - 1, (int)maximum.Y); y++)
            for (int x = Math.Max(0, (int)minimum.X); x <= Math.Min(Width - 1, (int)maximum.X); x++)
            {
                float share = Math.Clamp(cover(new(x + .5f, y + .5f)), 0, 1);
                if (share > 0) _pixels[y * Width + x] = Blend(_pixels[y * Width + x], color, share);
            }
        }

        internal MapChartSheet Finish()
        {
            var bytes = new byte[_pixels.Length * 4];
            for (int i = 0; i < _pixels.Length; i++)
            {
                Vector4 color = Vector4.Clamp(_pixels[i], Vector4.Zero, Vector4.One) * 255 + new Vector4(.5f);
                (bytes[i * 4], bytes[i * 4 + 1], bytes[i * 4 + 2], bytes[i * 4 + 3]) = ((byte)color.X, (byte)color.Y, (byte)color.Z, 255);
            }
            return new(Width, Height, bytes);
        }
    }
}

/// <summary>One picture of the map, four bytes for each pixel, the north-west corner first.</summary>
public sealed record MapChartSheet(int Width, int Height, byte[] Pixels);
