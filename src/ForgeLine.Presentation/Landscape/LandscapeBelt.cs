using System.Numerics;
using ForgeLine.Presentation.TerrainResidency;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// The country around a map. It continues the ground, the materials and the river of the border and turns into rolling
/// land with fields and woods, which disappears in the haze. It is only a picture: nothing can be done there.
/// </summary>
public sealed class LandscapeBelt
{
    /// <summary>The land is visible at least this far beyond the border.</summary>
    public const float ReachMeters = 1_500;

    internal const int SamplesPerSide = 33;
    private const float PreferredChunkMeters = 512, HazeStartMeters = 450, SkirtMeters = 6;
    private const float BankMeters = 3, BankHeight = .7f;

    private readonly TerrainWorld _map;
    private readonly TerrainPresentationProfile _materials;
    private readonly AxisAlignedBounds _bounds;
    private readonly float _level;
    private readonly TerrainFieldRows _rows;
    private readonly Dictionary<(int, int), Field?> _fields = [];

    private readonly record struct Field(GroundFootprint Footprint, bool Harvested, float Tint);

    private LandscapeBelt(TerrainWorld map, TerrainPresentationProfile materials)
    {
        (_map, _materials, _bounds) = (map, materials, map.WorldBounds);
        _level = BorderLevel();
        float chunk = ChunkSize(map);
        int rings = (int)MathF.Ceiling(ReachMeters / chunk);
        int minX = (int)MathF.Round(_bounds.Minimum.X / chunk), maxX = (int)MathF.Round(_bounds.Maximum.X / chunk);
        int minZ = (int)MathF.Round(_bounds.Minimum.Z / chunk), maxZ = (int)MathF.Round(_bounds.Maximum.Z / chunk);
        Reach = rings * chunk;
        for (int z = CellOf(_bounds.Minimum.Z - Reach); z <= CellOf(_bounds.Maximum.Z + Reach); z++)
        for (int x = CellOf(_bounds.Minimum.X - Reach); x <= CellOf(_bounds.Maximum.X + Reach); x++)
            _fields[(x, z)] = CreateField(x, z);
        _rows = new(_fields.Values.Where(static f => f is not null).Select(static f => new SettlementField(f!.Value.Footprint, f.Value.Harvested)));

        var chunks = new List<TerrainChunk>();
        for (int z = minZ - rings; z < maxZ + rings; z++)
        for (int x = minX - rings; x < maxX + rings; x++)
        {
            if (x >= minX && x < maxX && z >= minZ && z < maxZ) continue;
            var heights = new float[SamplesPerSide * SamplesPerSide];
            for (int row = 0; row < SamplesPerSide; row++)
            for (int column = 0; column < SamplesPerSide; column++)
                heights[row * SamplesPerSide + column] = Height((x + column / (SamplesPerSide - 1f)) * chunk, (z + row / (SamplesPerSide - 1f)) * chunk);
            chunks.Add(new(new(x, z), new(SamplesPerSide, chunk, heights)));
        }
        Ground = new(new() { ChunkSizeMeters = chunk, HeightSamplesPerSide = SamplesPerSide }, chunks);
        var profile = new TerrainPresentationProfile(materials.Materials) { Landscape = this };
        var borders = new TerrainSplatBorders(profile, Ground.Chunks, (item, x, z) =>
        {
            float step = chunk / (TerrainChunkSplatData.ControlSamplesPerSide - 1);
            return Normal(item.Bounds.Minimum.X + x * step, item.Bounds.Minimum.Z + z * step);
        });
        Chunks = [.. Ground.Chunks.Select(item => new Chunk(item, CreateVertices(item), TerrainSplatMapBuilder.Build(item, profile, borders)))];
        Heights = new(Chunks.Min(static c => c.Vertices.Min(static v => v.Position.Y)), Chunks.Max(static c => c.Vertices.Max(static v => v.Position.Y)));
    }

    /// <summary>The ground around the map, without the map itself.</summary>
    public TerrainWorld Ground { get; }

    /// <summary>The drawn ground of the map itself.</summary>
    internal TerrainWorld MapGround => _map;

    /// <summary>How far the ground reaches beyond the border.</summary>
    public float Reach { get; }

    internal readonly record struct Chunk(TerrainChunk Terrain, Vertex[] Vertices, TerrainChunkSplatData Splat);

    /// <param name="Position">A point of the ground, or the foot of the wall at the border.</param>
    /// <param name="Ground">Brightness, direction of field rows, and wetness above zero or stubble below it. Below minus one: haze.</param>
    internal readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector4 Ground);

    /// <summary>It is worked out once, while the match loads.</summary>
    internal Chunk[] Chunks { get; }

    /// <summary>The lowest and the highest vertex, with the walls at the border.</summary>
    internal Vector2 Heights { get; }

    /// <summary>The vertices as the textures that <see cref="TerrainTexels"/> describes.</summary>
    internal static (byte[] Surface, byte[] Work) CreateTiles(in Chunk chunk, float lowest, float range)
    {
        const int last = SamplesPerSide - 1;
        var surface = new byte[chunk.Vertices.Length * 4];
        var work = new byte[surface.Length];
        for (int index = 0; index < chunk.Vertices.Length; index++)
        {
            Vertex vertex = chunk.Vertices[index];
            TerrainTexels.Surface(surface.AsSpan(index * 4, 4), (vertex.Position.Y - lowest) / range, vertex.Normal,
                chunk.Terrain.Coordinate.X * last + index % SamplesPerSide, chunk.Terrain.Coordinate.Z * last + index / SamplesPerSide);
            float haze = vertex.Ground.W < -1 ? (-1 - vertex.Ground.W) / 8 : 0;
            TerrainTexels.Work(work.AsSpan(index * 4, 4), new(new(vertex.Ground.Y, vertex.Ground.Z), haze > 0 ? 0 : vertex.Ground.W) { Brightness = vertex.Ground.X, Haze = haze });
        }
        return (surface, work);
    }

    internal MapWater? Water => _materials.Water;

    /// <param name="map">The drawn ground of the map.</param>
    public static LandscapeBelt Create(TerrainWorld map, TerrainPresentationProfile materials)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(materials);
        return new(map, materials);
    }

    /// <summary>Distance from the border. Zero on the map.</summary>
    internal float Outside(float x, float z) => Vector2.Distance(new(x, z), Nearest(x, z));

    /// <summary>Zero near the map, one where only haze is left.</summary>
    internal float Haze(float x, float z) => Smooth(HazeStartMeters, Reach * .97f, Outside(x, z));

    public float Height(float x, float z)
    {
        Vector2 border = Nearest(x, z);
        float outside = Vector2.Distance(border, new(x, z));
        float edge = MapHeight(border.X, border.Y);
        if (outside <= 0) return edge;
        // The mirrored ground, turned upside down, continues a slope without a bend.
        Vector2 mirrored = Mirror(border, x, z);
        float near = edge + Math.Clamp(edge - MapHeight(mirrored.X, mirrored.Y), -14, 14);
        float hills = Smooth(0, ReachMeters, outside);
        float far = _level + (Noise(new Vector2(x, z) / 760) - .5f) * float.Lerp(24, 130, hills) + (Noise(new Vector2(x, z) / 210 + new Vector2(7)) - .5f) * float.Lerp(7, 26, hills);
        // A real place continues with its real ground, as far as the survey reaches.
        float height = _materials.Place is { MarginMeters: > 0 } place
            ? float.Lerp(edge + place.Height(x, z) - place.Height(border.X, border.Y), far, Smooth(place.MarginMeters * .5f, place.MarginMeters, outside))
            : float.Lerp(near, far, Smooth(40, 460, outside));
        if (Water?.Coast is { } coast)
        {
            // The sea goes on beyond the border. Right at it the ground is that of the map.
            return coast.Height(x, z, height) + (edge - coast.Height(border.X, border.Y, edge)) * (1 - Smooth(0, 60, outside));
        }
        if (River(x, z) is not { } river) return height;
        // The valley of the river is as narrow as its gorge at the border and opens up outside.
        float half = river.Width / 2;
        if (river.Across <= half)
        {
            float share = river.Across / half;
            return river.Level - river.Depth * (1 - share * share * share * share);
        }
        if (river.Across <= half + BankMeters) return river.Level + (river.Across - half) / BankMeters * BankHeight;
        float valley = 20 + 130 * Smooth(0, 500, outside);
        return float.Lerp(river.Level + BankHeight, height, Smooth(0, valley, river.Across - half - BankMeters));
    }

    internal Vector3 Normal(float x, float z)
    {
        const float step = 8;
        return Vector3.Normalize(new(Height(x - step, z) - Height(x + step, z), 2 * step, Height(x, z - step) - Height(x, z + step)));
    }

    internal readonly record struct RiverPlace(float Across, float Width, float Depth, float Level);

    /// <summary>The river beyond the south and the north border. Null without a river there.</summary>
    internal RiverPlace? River(float x, float z)
    {
        if (Water is null || z >= _bounds.Minimum.Z && z <= _bounds.Maximum.Z) return null;
        RiverPlace? nearest = null;
        for (MapWater? river = Water; river is not null; river = river.Before)
        {
            if (river.Course.IsStill) continue;
            WaterPoint middle = RiverMiddle(river, z);
            float across = MathF.Abs(x - middle.Position.X);
            if (nearest is null || across < nearest.Value.Across) nearest = new(across, middle.WidthMeters, middle.DepthMeters, RiverLevel(river, z));
        }
        return nearest;
    }

    internal WaterPoint RiverMiddle(MapWater river, float z)
    {
        WaterPoint middle = river.Course.At(z);
        // The survey of a real river continues beyond the border.
        float first = MathF.Min(_bounds.Minimum.Z, river.Course.Points[0].Position.Y), last = MathF.Max(_bounds.Maximum.Z, river.Course.Points[^1].Position.Y);
        float outside = MathF.Max(first - z, z - last);
        if (outside <= 0) return middle;
        // It leaves the map straight and then swings from side to side.
        float swing = (1 - MathF.Cos(outside / 330)) * 85 * Smooth(0, 500, outside) * (z < _bounds.Minimum.Z ? 1 : -1);
        return middle with { Position = middle.Position with { X = middle.Position.X + swing } };
    }

    internal float RiverLevel(MapWater river, float z) => river.Level(z) - .002f * MathF.Max(0, MathF.Max(_bounds.Minimum.Z - z, z - _bounds.Maximum.Z));

    /// <summary>Shares of the ground materials.</summary>
    internal void Weights(Vector3 position, Vector3 normal, Span<float> weights)
    {
        weights.Clear();
        float x = position.X, z = position.Z, outside = Outside(x, z);
        Vector2 point = new(x, z);
        float steep = Math.Clamp((1 - normal.Y) * 5 - .25f, 0, 1), dry = Noise(point / 130 + new Vector2(3)) * .5f + Noise(point / 37) * .25f;
        weights[(int)TerrainMaterialSlot.GrassGround] = 1;
        Blend(weights, TerrainMaterialSlot.Dirt, Math.Clamp(dry - .25f + (position.Y - _level) * .004f, 0, .5f));
        Blend(weights, TerrainMaterialSlot.Mud, .3f * Wood(x, z));
        Blend(weights, TerrainMaterialSlot.Rock, steep);
        if (FieldAt(point) is { } field) Blend(weights, TerrainMaterialSlot.Dirt, (field.Harvested ? .75f : .9f) * Smooth(0, 6, Inside(field.Footprint, point)));
        float near = 1 - Smooth(15, 190, outside + (Noise(point / 46 + new Vector2(11)) - .5f) * 90);
        if (outside <= 0) near = 1;
        if (near > 0)
        {
            Span<float> map = stackalloc float[TerrainPresentationProfile.MaterialSlotCount];
            Vector2 mirrored = Mirror(Nearest(x, z), x, z);
            _materials.CalculateMaterialWeights(new(mirrored.X, MapHeight(mirrored.X, mirrored.Y), mirrored.Y), MapNormal(mirrored.X, mirrored.Y), map);
            // Yards and pavement end at the border.
            foreach (TerrainMaterialSlot built in (ReadOnlySpan<TerrainMaterialSlot>)[TerrainMaterialSlot.Concrete, TerrainMaterialSlot.IndustrialGround, TerrainMaterialSlot.Scorched])
                (map[(int)TerrainMaterialSlot.Dirt], map[(int)built]) = (map[(int)TerrainMaterialSlot.Dirt] + map[(int)built], 0);
            for (int slot = 0; slot < map.Length; slot++) weights[slot] = float.Lerp(weights[slot], map[slot], near);
        }
        if (Water?.Coast is { } coast) CoastGround.Blend(coast, x, z, weights);
        if (River(x, z) is { } river)
        {
            float bank = river.Across - river.Width / 2;
            Blend(weights, TerrainMaterialSlot.Mud, .8f * (1 - Smooth(3, 18, bank)));
            Blend(weights, TerrainMaterialSlot.Gravel, .85f * (1 - Smooth(-4, 3, bank)));
        }
    }

    /// <summary>Brightness, direction of field rows, and wetness, like the vertices of the map.</summary>
    internal Vector4 Tint(Vector3 position)
    {
        Vector2 point = new(position.X, position.Z);
        Vector3 rows = _rows.Sample(point);
        float wet = River(point.X, point.Y) is { } river && river.Across < river.Width / 2 + 12 ? Math.Clamp(1 - (position.Y - river.Level) / 1.1f, 0, 1) : 0;
        if (Water?.Coast is not null) wet = Water.Wetness(point.X, point.Y, position.Y);
        float brightness = FieldAt(point)?.Tint ?? 1 - .38f * Wood(point.X, point.Y);
        return new(brightness, rows.X, rows.Y, Math.Clamp(wet - rows.Z, -1, 1));
    }

    /// <summary>One in a wood, zero in the open.</summary>
    internal float Wood(float x, float z)
    {
        Vector2 point = new(x, z);
        if (IsOpen(x, z)) return 0;
        float density = Noise(point / 420 + new Vector2(31)) * .7f + Noise(point / 120 + new Vector2(13)) * .3f;
        return Smooth(.50f, .57f, density) * Smooth(10, 60, Outside(x, z));
    }

    /// <summary>The surveyed waters of a place go on beyond its border.</summary>
    private bool IsFlooded(float x, float z) => Water?.Coast is { } coast ? coast.Inland(x, z) < 14 : Water is { Course.IsStill: true } && _materials.Place is { } place && Outside(x, z) < place.MarginMeters && place.WaterDepth(x, z) > 0;

    /// <summary>Fields and water, where no tree stands.</summary>
    internal bool IsOpen(float x, float z) => IsFlooded(x, z) ||
        River(x, z) is { } river && river.Across < river.Width / 2 + 14 || FieldAt(new(x, z)) is not null;

    private const float FieldCellMeters = 300;
    private static int CellOf(float value) => (int)MathF.Floor(value / FieldCellMeters);

    private Field? CreateField(int cellX, int cellZ)
    {
        float Pick(uint salt) => Hash(cellX * 7 + (int)salt, cellZ * 13 - (int)salt);
        Vector2 center = (new Vector2(cellX, cellZ) + new Vector2(.44f + .12f * Pick(1), .44f + .12f * Pick(2))) * FieldCellMeters;
        // Neighboring fields share their direction.
        float yaw = Noise(center / 1400 + new Vector2(5)) * MathF.PI;
        var footprint = new GroundFootprint(center, 85 + 35 * Pick(3), 55 + 40 * Pick(4), yaw);
        float reach = new Vector2(footprint.HalfWidth, footprint.HalfDepth).Length();
        if (Noise(center / 900 + new Vector2(17)) < .42f || Outside(center.X, center.Y) < reach + 25) return null;
        if (River(center.X, center.Y) is { } river && river.Across < river.Width / 2 + reach + 40) return null;
        if (Normal(center.X, center.Y).Y < .985f) return null;
        for (float side = -reach; side <= reach; side += reach / 2)
            if (Water?.Coast?.Inland(center.X, center.Y) < reach + 50 || IsFlooded(center.X + side, center.Y - reach) || IsFlooded(center.X + side, center.Y) || IsFlooded(center.X + side, center.Y + reach)) return null;
        return new(footprint, Pick(5) < .5f, .84f + .34f * Pick(6));
    }

    private Field? FieldAt(Vector2 point)
    {
        int cellX = CellOf(point.X), cellZ = CellOf(point.Y);
        for (int z = cellZ - 1; z <= cellZ + 1; z++)
        for (int x = cellX - 1; x <= cellX + 1; x++)
            if (_fields.GetValueOrDefault((x, z)) is { } field && field.Footprint.Contains(point)) return field;
        return null;
    }

    private static float Inside(in GroundFootprint footprint, Vector2 point)
    {
        Vector2 offset = point - footprint.Center;
        var (sine, cosine) = MathF.SinCos(footprint.Yaw);
        return MathF.Min(footprint.HalfWidth - MathF.Abs(offset.X * cosine - offset.Y * sine), footprint.HalfDepth - MathF.Abs(offset.X * sine + offset.Y * cosine));
    }

    /// <summary>
    /// The vertices of one chunk. Next to the map the last row of cells ends in a wall that hangs down at the border. It
    /// closes the gaps to the finer ground of the map.
    /// </summary>
    internal Vertex[] CreateVertices(TerrainChunk chunk)
    {
        const int last = SamplesPerSide - 1;
        float size = chunk.Heightfield.ChunkSizeMeters, spacing = chunk.Heightfield.SampleSpacing;
        AxisAlignedBounds place = chunk.Bounds;
        var (west, east, south, north) = Borders(chunk);
        var vertices = new Vertex[SamplesPerSide * SamplesPerSide];
        for (int row = 0; row <= last; row++)
        for (int column = 0; column <= last; column++)
        {
            int u = west && column == last - 1 ? last : east && column == 1 ? 0 : column, v = south && row == last - 1 ? last : north && row == 1 ? 0 : row;
            bool hangs = west && column == last || east && column == 0 || south && row == last || north && row == 0;
            float x = place.Minimum.X + u * spacing, z = place.Minimum.Z + v * spacing;
            bool border = west && u == last || east && u == 0 || south && v == last || north && v == 0;
            float height = border ? CoveringHeight(x, z, west || east, spacing) : Height(x, z);
            // The neighbor at a corner of the map has one vertex less on the shared side.
            if (!border && Joins(x, z, spacing) is { } along) height = (CoveringHeight(x - along.X, z - along.Y, along.X != 0, spacing) + Height(x + along.X, z + along.Y)) / 2;
            Vector3 position = new(x, height, z);
            Vector4 ground = Tint(position);
            float haze = Haze(x, z);
            // The far land has no rows. The shader reads values below minus one as haze.
            if (haze > 0) ground = new(ground.X, 0, 0, -1 - 8 * haze);
            vertices[row * SamplesPerSide + column] = new(hangs ? position - new Vector3(0, SkirtMeters, 0) : position, Normal(x, z), ground);
        }
        return vertices;
    }

    /// <summary>On which sides of the map a chunk lies directly at its border.</summary>
    internal (bool West, bool East, bool South, bool North) Borders(TerrainChunk chunk)
    {
        AxisAlignedBounds place = chunk.Bounds;
        Vector3 center = place.Center;
        bool besideX = center.Z > _bounds.Minimum.Z && center.Z < _bounds.Maximum.Z, besideZ = center.X > _bounds.Minimum.X && center.X < _bounds.Maximum.X;
        return (besideX && Touches(place.Maximum.X, _bounds.Minimum.X), besideX && Touches(place.Minimum.X, _bounds.Maximum.X),
            besideZ && Touches(place.Maximum.Z, _bounds.Minimum.Z), besideZ && Touches(place.Minimum.Z, _bounds.Maximum.Z));
    }

    private static bool Touches(float a, float b) => MathF.Abs(a - b) < .5f;

    /// <summary>The direction away from the map if this place lies one step beyond a corner on the line of a border.</summary>
    private Vector2? Joins(float x, float z, float spacing)
    {
        if (Touches(z, _bounds.Minimum.Z) || Touches(z, _bounds.Maximum.Z))
        {
            if (Touches(x, _bounds.Minimum.X - spacing)) return new(-spacing, 0);
            if (Touches(x, _bounds.Maximum.X + spacing)) return new(spacing, 0);
        }
        if (Touches(x, _bounds.Minimum.X) || Touches(x, _bounds.Maximum.X))
        {
            if (Touches(z, _bounds.Minimum.Z - spacing)) return new(0, -spacing);
            if (Touches(z, _bounds.Maximum.Z + spacing)) return new(0, spacing);
        }
        return null;
    }

    /// <summary>A little above the finer ground of the map between this vertex and its neighbors.</summary>
    private float CoveringHeight(float x, float z, bool alongZ, float spacing)
    {
        float height = MapHeight(x, z), lift = 0;
        foreach (float side in (ReadOnlySpan<float>)[-spacing, spacing])
        {
            float next = alongZ ? MapHeight(x, z + side) : MapHeight(x + side, z);
            for (int i = 1; i < 8; i++)
            {
                float share = i / 8f, ground = alongZ ? MapHeight(x, z + side * share) : MapHeight(x + side * share, z);
                lift = MathF.Max(lift, ground - float.Lerp(height, next, share));
            }
        }
        return height + MathF.Min(lift, 3);
    }

    private Vector2 Nearest(float x, float z) =>
        new(Math.Clamp(x, _bounds.Minimum.X, _bounds.Maximum.X), Math.Clamp(z, _bounds.Minimum.Z, _bounds.Maximum.Z));

    private Vector2 Mirror(Vector2 border, float x, float z)
    {
        Vector2 inward = border - new Vector2(x, z);
        // Far away only a strip at the border is used. The land there no longer looks like it.
        if (inward.Length() > 480) inward *= 480 / inward.Length();
        return Nearest(border.X + inward.X, border.Y + inward.Y);
    }

    private float MapHeight(float x, float z)
    {
        // The far border itself belongs to no chunk.
        return _map.TrySampleHeight(Math.Clamp(x, _bounds.Minimum.X, _bounds.Maximum.X - .01f), Math.Clamp(z, _bounds.Minimum.Z, _bounds.Maximum.Z - .01f), out float height)
            ? height : throw new InvalidOperationException("The map has a gap at its border.");
    }

    private Vector3 MapNormal(float x, float z) =>
        _map.TrySampleNormal(Math.Clamp(x, _bounds.Minimum.X, _bounds.Maximum.X - .01f), Math.Clamp(z, _bounds.Minimum.Z, _bounds.Maximum.Z - .01f), out Vector3 normal) ? normal : Vector3.UnitY;

    private float BorderLevel()
    {
        double total = 0;
        int count = 0;
        const int steps = 128;
        for (int i = 0; i < steps; i++)
        {
            float share = (i + .5f) / steps, x = float.Lerp(_bounds.Minimum.X, _bounds.Maximum.X, share), z = float.Lerp(_bounds.Minimum.Z, _bounds.Maximum.Z, share);
            foreach (Vector2 place in (ReadOnlySpan<Vector2>)[new(x, _bounds.Minimum.Z), new(x, _bounds.Maximum.Z), new(_bounds.Minimum.X, z), new(_bounds.Maximum.X, z)])
            {
                // The bed of the sea says nothing about the country.
                if (Water?.Coast?.Inland(place.X, place.Y) < 100) continue;
                total += MapHeight(place.X, place.Y);
                count++;
            }
        }
        return (float)(total / count);
    }

    /// <summary>Large chunks need fewer draw calls, but they have to fit the borders of the map.</summary>
    private static float ChunkSize(TerrainWorld map)
    {
        float unit = map.Settings.ChunkSizeMeters;
        for (int count = Math.Max(1, (int)(PreferredChunkMeters / unit)) + 1; count > 1; count--)
            if (new[] { map.WorldBounds.Minimum.X, map.WorldBounds.Minimum.Z, map.WorldBounds.Maximum.X, map.WorldBounds.Maximum.Z }
                .All(border => MathF.Abs(MathF.IEEERemainder(border, unit * count)) < .01f)) return unit * count;
        return unit;
    }

    private static void Blend(Span<float> weights, TerrainMaterialSlot slot, float share)
    {
        for (int i = 0; i < weights.Length; i++) weights[i] *= 1 - share;
        weights[(int)slot] += share;
    }

    private static float Smooth(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static float Noise(Vector2 point)
    {
        int x = (int)MathF.Floor(point.X), z = (int)MathF.Floor(point.Y);
        float u = point.X - x, v = point.Y - z;
        u = u * u * (3 - 2 * u); v = v * v * (3 - 2 * v);
        return float.Lerp(float.Lerp(Hash(x, z), Hash(x + 1, z), u), float.Lerp(Hash(x, z + 1), Hash(x + 1, z + 1), u), v);
    }

    private static float Hash(int x, int z)
    {
        uint hash = unchecked((uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u ^ 0x4C414E44u);
        hash ^= hash >> 15; hash = unchecked(hash * 0x2C1B3C6Du); hash ^= hash >> 12; hash = unchecked(hash * 0x297A2D39u); hash ^= hash >> 15;
        return (hash >> 8) / 16777216f;
    }
}
