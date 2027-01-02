using System.Numerics;
using ForgeLine.Core;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>
/// The river of a map together with the ground it runs through. Inside the blockers, where no unit can go, the drawn
/// ground is cut down to a gorge. Where a blocker contains a build area, the river runs underground. Everywhere else the drawn ground is the ground of the simulation, and the water is a
/// shallow layer on top of it.
/// A map with two rivers has one of these for each. The last one also answers for the ones before it.
/// In a real place the bed belongs to the ground of the simulation, and <see cref="PlaceWaterSheet"/> knows where all waters are. Only
/// below the decks of the bridges the picture cuts the bed again, because there the simulation has the height of the deck.
/// </summary>
public sealed class MapWater
{
    /// <summary>Vehicles can drive through water up to this depth.</summary>
    public const float FordableDepthMeters = .6f;

    internal const float RowMeters = 4;
    private const float BlockerRowMeters = 16, ValleyBankMeters = 20, ValleyDrop = .4f;
    private const float BankMeters = 3, BankHeight = .7f, MouthMeters = 72, EndMeters = 16, ShortestMeters = 48, RoundMeters = 56, RaggedMeters = 14, ShoalMeters = 40, DeckHalfWidth = 9, DeckHalfLength = 21, RoadHalfWidth = 7, DampHeight = 1.1f;

    private readonly TerrainWorld _original;
    private readonly AxisAlignedBounds[] _blockers;
    private readonly BattlefieldCrossingDefinition[] _crossings;
    private readonly PlayerId[] _players;
    private readonly BattlefieldBuildableAreaQuery _buildable;
    private readonly bool[] _underground;
    private readonly float[] _levels, _slopes, _rapids, _open;

    // The rivers of generated maps run through a valley of the simulation ground, and their blockers follow every bend.
    private readonly bool _valley;
    private readonly AxisAlignedBounds?[] _blockedRows;

    private MapWater(WaterCourse course, BattlefieldDefinition map, TerrainWorld terrain, MapWater? before = null)
    {
        (Course, Before, Coast) = (course, before, map.Coast);
        if (course.LevelMeters is not null) Sheet = new(map, before?.Ground ?? terrain, course.IsStill);
        _original = before?.Ground ?? terrain;
        _valley = map.Rivers.Count > 0;
        // Walls of houses are blockers as well, but the river does not run through them.
        _blockers = [.. map.StaticNavigationObstacles.Where(b => course.At(b.Center.Z).Position.X is var x && x > b.Minimum.X && x < b.Maximum.X)];
        _crossings = [.. map.Crossings.Where(c => !_valley || c.PassageBounds.Minimum.X <= course.At(c.Position.Z).Position.X && c.PassageBounds.Maximum.X >= course.At(c.Position.Z).Position.X)];
        _blockedRows = _valley ? new AxisAlignedBounds?[(int)MathF.Ceiling(terrain.WorldBounds.Maximum.Z / BlockerRowMeters)] : [];
        for (int row = 0; row < _blockedRows.Length; row++)
            _blockedRows[row] = _blockers.Cast<AxisAlignedBounds?>().FirstOrDefault(b => (row + .5f) * BlockerRowMeters is var z && z > b!.Value.Minimum.Z && z < b.Value.Maximum.Z);
        _players = [.. map.Starts.Select(start => start.Player)];
        _buildable = new(map);
        _levels = new float[(int)MathF.Ceiling((terrain.WorldBounds.Maximum.Z - terrain.WorldBounds.Minimum.Z) / RowMeters) + 1];
        _slopes = new float[_levels.Length];
        _rapids = new float[_levels.Length];
        _underground = new bool[_levels.Length];
        _open = new float[_levels.Length];
        if (Sheet is null)
        {
            FillLevels();
            FillOpenings();
        }
        else
        {
            Array.Fill(_levels, course.LevelMeters!.Value);
            Array.Fill(_open, 1);
        }
        Ground = Sheet?.Ground ?? Cut();
        for (int row = 0; row < _underground.Length; row++)
            _underground[row] = !_valley && Sheet is null && DepthHere(course.At(RowPosition(row)).Position.X, RowPosition(row)) <= 0;
        Surface = [.. before?.Surface ?? [], .. course.IsStill ? [] : CreateRegions()];
        Reaches = [.. before?.Reaches ?? [], .. Sheet is null ? CreateReaches() : []];
    }

    /// <summary>The waters of a real place, or null.</summary>
    internal PlaceWaterSheet? Sheet { get; }

    /// <summary>The sea of a generated map, or null. The sheet holds its surface.</summary>
    internal MapCoast? Coast { get; }

    /// <summary>The river before this one, on a map with two.</summary>
    internal MapWater? Before { get; }

    internal IEnumerable<MapWater> Rivers => Before is null ? [this] : [.. Before.Rivers, this];

    public WaterCourse Course { get; }

    /// <summary>The ground to draw. It differs from the ground of the simulation only inside the blockers.</summary>
    public TerrainWorld Ground { get; }

    /// <summary>Gravel in the bed and mud along the banks.</summary>
    internal TerrainBlendRegion[] Surface { get; }

    /// <summary>The parts of the river that can be seen, each from south to north.</summary>
    public IReadOnlyList<WaterPoint[]> Reaches { get; }

    internal int Rows => _levels.Length;
    internal float RowPosition(int row) => MathF.Min(_original.WorldBounds.Minimum.Z + row * RowMeters, _original.WorldBounds.Maximum.Z);

    /// <summary>Null for maps without water.</summary>
    public static MapWater? Create(BattlefieldDefinition map, TerrainWorld terrain)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        MapWater? water = null;
        foreach (WaterCourse course in AuthoredWater.All(map))
        {
            course.Validate();
            water = new(course, map, terrain, water);
        }
        return water;
    }

    public static MapWater Create(BattlefieldDefinition map, TerrainWorld terrain, WaterCourse course)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentNullException.ThrowIfNull(course);
        course.Validate();
        return new(course, map, terrain);
    }

    /// <summary>
    /// Throws if water lies outside of blockers and crossings, if it is too deep for the vehicles in a crossing, or if a
    /// part of a blocker stays dry although nothing can be built there. Toward a crossing the river becomes shallow.
    /// </summary>
    public void Validate()
    {
        Before?.Validate();
        if (Sheet is not null) return;
        AxisAlignedBounds bounds = _original.WorldBounds;
        foreach (AxisAlignedBounds blocker in _blockers)
            for (float z = blocker.Minimum.Z + 2; z < blocker.Maximum.Z; z += RowMeters)
                if (Course.At(z).Position.X is var x && !IsBuildable(x, z, 24) && (x <= blocker.Minimum.X || x >= blocker.Maximum.X || DepthHere(x, z) <= (MathF.Min(z - blocker.Minimum.Z, blocker.Maximum.Z - z) > ShoalMeters || z < bounds.Minimum.Z + ShoalMeters || z > bounds.Maximum.Z - ShoalMeters ? FordableDepthMeters : 0)))
                    throw new InvalidOperationException($"River '{Course.Key}' leaves the blocker at z={z:F0} dry.");
        for (float z = bounds.Minimum.Z + 1; z < bounds.Maximum.Z; z += 2)
        {
            WaterPoint middle = Course.At(z);
            for (float x = middle.Position.X - middle.WidthMeters; x <= middle.Position.X + middle.WidthMeters; x += 2)
            {
                float depth = DepthHere(x, z);
                if (depth <= 0 || IsBlocked(x, z)) continue;
                if (Crossing(x, z) is not { } crossing)
                    throw new InvalidOperationException($"River '{Course.Key}' covers open ground at ({x:F0}, {z:F0}).");
                if (depth > FordableDepthMeters)
                    throw new InvalidOperationException($"River '{Course.Key}' is {depth:F1} m deep in crossing '{crossing.Key}', where vehicles drive.");
            }
        }
    }

    /// <summary>Depth of the water above the drawn ground. Zero or less on dry ground.</summary>
    public float Depth(float x, float z) => Nearest(x, z).DepthHere(x, z);

    private float DepthHere(float x, float z) => Sheet?.Level(x, z) is null && Sheet is not null ? float.NegativeInfinity :
        Ground.TrySampleHeight(x, z, out float ground) ? SurfaceHere(x, z) - ground : float.NegativeInfinity;

    /// <summary>Whether the drawn ground lies clearly below the ground of the simulation.</summary>
    internal bool IsCut(float x, float z) => Nearest(x, z).IsCutHere(x, z);

    private bool IsCutHere(float x, float z) => _original.TrySampleHeight(x, z, out float before) && Ground.TrySampleHeight(x, z, out float after) && before - after > 1;

    /// <summary>Height of the water surface. Next to the river it continues below the ground.</summary>
    internal float SurfaceHeight(float x, float z) => Nearest(x, z).SurfaceHere(x, z);

    private MapWater Nearest(float x, float z)
    {
        MapWater nearest = this;
        for (MapWater? other = Before; other is not null; other = other.Before)
            if (MathF.Abs(other.Course.At(z).Position.X - x) < MathF.Abs(nearest.Course.At(z).Position.X - x)) nearest = other;
        return nearest;
    }

    private float SurfaceHere(float x, float z)
    {
        if (Sheet is not null) return Sheet.Level(x, z) ?? float.NegativeInfinity;
        WaterPoint middle = Course.At(z);
        float across = MathF.Abs(x - middle.Position.X) / (middle.WidthMeters / 2);
        if (IsBlockedRow(z)) return across <= 1.25f ? Level(z) : float.NegativeInfinity;
        // Shallow water follows the ground that vehicles drive on.
        float depth = middle.DepthMeters * MathF.Max(1 - across * across, -2);
        depth *= .75f + .5f * Noise(new Vector2(x, z) / 9);
        return Height(x, z) + MathF.Min(depth, DeckDepth(x, z));
    }

    internal float Level(float z) => Sample(_levels, z);

    /// <summary>Speed along the course in meters per second. Water runs down its own slope.</summary>
    internal float Speed(float z)
    {
        if (Sheet is not null) return Course.Flow;
        float slope = Sample(_slopes, z), steep = MathF.Abs(slope);
        return -slope / (steep + .002f) * (.35f + 7 * MathF.Min(steep, .3f));
    }

    /// <summary>Broken water in rapids, beside a bridge deck and where a road runs through a ford.</summary>
    internal float Foam(float x, float z)
    {
        if (Sheet is not null) return 0;
        float foam = Sample(_rapids, z) * (.55f + .9f * Noise(new Vector2(x, z) / 13 + new Vector2(9)));
        foreach (BattlefieldCrossingDefinition crossing in _crossings)
        {
            float along = MathF.Abs(z - crossing.Position.Z);
            if (!IsBridge(crossing)) foam = MathF.Max(foam, .45f * (1 - Smooth(RoadHalfWidth, RoadHalfWidth + 5, along)));
            else if (MathF.Abs(x - crossing.Position.X) < DeckHalfLength) foam = MathF.Max(foam, .5f * (1 - Smooth(DeckHalfWidth, DeckHalfWidth + 6, along)));
        }
        return foam;
    }

    /// <summary>One at the water, zero on dry ground above it.</summary>
    internal float Wetness(float x, float z, float height) => Nearest(x, z).WetnessHere(x, z, height);

    private float WetnessHere(float x, float z, float height)
    {
        // Waves keep only the lowest strip of a beach wet.
        if (Coast is not null) return Coast.Inland(x, z) < 30 ? Math.Clamp(1 - (height - Coast.LevelMeters) / .55f, 0, 1) : 0;
        if (Sheet is not null) return Sheet.Level(x, z) is { } surface ? Math.Clamp(1 - (height - surface) / DampHeight, 0, 1) : 0;
        WaterPoint middle = Course.At(z);
        float across = MathF.Abs(x - middle.Position.X) - middle.WidthMeters / 2;
        if (across > 12) return 0;
        float above = IsBlockedRow(z) ? height - Level(z) : MathF.Max(across, 0) * .1f;
        return Math.Clamp(1 - above / DampHeight, 0, 1);
    }

    private void FillLevels()
    {
        if (_valley) { FillValleyLevels(); return; }
        // In a crossing the water follows the ground. Between two crossings it connects their levels.
        for (int row = 0; row < _levels.Length; row++)
        {
            float z = RowPosition(row);
            _levels[row] = IsBlockedRow(z) ? float.NaN : Height(Course.At(z).Position.X, z) + Course.At(z).DepthMeters;
        }
        for (int row = 0; row < _levels.Length;)
        {
            if (!float.IsNaN(_levels[row])) { row++; continue; }
            int end = row;
            while (end < _levels.Length && float.IsNaN(_levels[end])) end++;
            float? south = row > 0 ? _levels[row - 1] : null, north = end < _levels.Length ? _levels[end] : null;
            if ((south ?? north) is null) throw new InvalidOperationException($"River '{Course.Key}' has no crossing that sets its level.");
            int length = end - row + 1;
            for (int i = row; i < end; i++)
            {
                float share = (i - row + 1) / (float)length;
                // Toward the border the river falls a little, so that it runs out of the map.
                _levels[i] = south is { } a && north is { } b ? float.Lerp(a, b, share) :
                    south is { } from ? from - .002f * RowMeters * (i - row + 1) : north!.Value - .002f * RowMeters * (end - i);
            }
            row = end;
        }
        for (int row = 0; row < _slopes.Length; row++)
        {
            int from = Math.Max(0, row - 3), to = Math.Min(_levels.Length - 1, row + 3);
            _slopes[row] = (_levels[to] - _levels[from]) / ((to - from) * RowMeters);
        }
        FillRapids();
    }

    /// <summary>The valley already falls evenly, so the water runs just below its floor all the way.</summary>
    private void FillValleyLevels()
    {
        var floor = new float[_levels.Length];
        for (int row = 0; row < _levels.Length; row++) floor[row] = Height(Course.At(RowPosition(row)).Position.X, RowPosition(row));
        int dry = int.MaxValue / 2;
        var near = new int[_levels.Length];
        for (int row = 0; row < near.Length; row++) near[row] = dry = IsBlockedRow(RowPosition(row)) ? dry + 1 : 0;
        dry = int.MaxValue / 2;
        for (int row = near.Length - 1; row >= 0; row--) near[row] = Math.Min(near[row], dry = near[row] == 0 ? 0 : dry + 1);
        float trend = MathF.Sign(floor[^1] - floor[0]) * .003f;
        for (int row = 0; row < _levels.Length; row++)
        {
            float gorge = near[row] == 0 ? 0 : Smooth(0, 40, near[row] * RowMeters);
            _levels[row] = floor[row] + float.Lerp(near[row] == 0 ? Course.At(RowPosition(row)).DepthMeters : -.1f, -ValleyDrop, gorge);
            int from = Math.Max(0, row - 8), to = Math.Min(_levels.Length - 1, row + 8);
            float slope = (floor[to] - floor[from]) / ((to - from) * RowMeters);
            _slopes[row] = trend == 0 || MathF.Sign(slope) != MathF.Sign(trend) || MathF.Abs(slope) < MathF.Abs(trend) ? trend : slope;
        }
        FillRapids();
    }

    private void FillRapids()
    {
        // Rapids begin and end gradually.
        const int reach = 6;
        for (int row = 0; row < _rapids.Length; row++)
        {
            for (int i = -reach; i <= reach; i++)
                _rapids[row] += Math.Clamp((MathF.Abs(_slopes[Math.Clamp(row + i, 0, _slopes.Length - 1)]) - .02f) * 6, 0, .37f) / (2 * reach + 1);
        }
    }

    /// <summary>The gorge narrows to a cave mouth where the river goes underground.</summary>
    private void FillOpenings()
    {
        Array.Fill(_open, 1);
        int reach = (int)(MouthMeters / RowMeters);
        for (int row = 0; row < _open.Length; row++)
        {
            float z = RowPosition(row);
            if (!IsBlockedRow(z) || !IsBuildable(Course.At(z).Position.X, z, 0)) continue;
            for (int near = Math.Max(0, row - reach); near <= Math.Min(_open.Length - 1, row + reach); near++)
                _open[near] = MathF.Min(_open[near], .3f + .7f * Smooth(0, reach, Math.Abs(near - row)));
        }
    }

    private TerrainWorld Cut()
    {
        var covered = new Dictionary<(int, int), bool>();
        bool[] filled = FillShortGaps();
        var chunks = new List<TerrainChunk>(_original.Chunks.Count);
        foreach (TerrainChunk chunk in _original.Chunks)
        {
            TerrainHeightfield source = chunk.Heightfield;
            int side = source.SamplesPerSide;
            float[]? heights = null;
            for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                float worldX = chunk.Bounds.Minimum.X + x * source.SampleSpacing, worldZ = chunk.Bounds.Minimum.Z + z * source.SampleSpacing;
                // A sample shapes the ground up to its neighbors, so all of that has to be blocked.
                if (Inside(worldX, worldZ, source.SampleSpacing) is not { } blocker) continue;
                if (IsBuildable(worldX, worldZ, source.SampleSpacing)) continue;
                if (filled[Math.Clamp((int)MathF.Round((worldZ - _original.WorldBounds.Minimum.Z) / RowMeters), 0, filled.Length - 1)]) continue;
                float end = EndDistance(worldX, worldZ, source.SampleSpacing, covered);
                float height = source.GetHeight(x, z), cut = GorgeHeight(worldX, worldZ, blocker, end);
                if (cut >= height) continue;
                cut = float.Lerp(height, cut, MathF.Min(end / EndMeters, 1));
                if (heights is null)
                {
                    heights = new float[side * side];
                    for (int i = 0; i < heights.Length; i++) heights[i] = source.GetHeight(i % side, i / side);
                }
                heights[z * side + x] = cut;
            }
            chunks.Add(heights is null ? chunk : new(chunk.Coordinate, new(side, source.ChunkSizeMeters, heights)));
        }
        return new(_original.Settings, chunks);
    }

    /// <summary>Rows between two build areas that are too close together for a gorge. A small pit alone in a meadow is not a river.</summary>
    private bool[] FillShortGaps()
    {
        var filled = new bool[_levels.Length];
        int covered = -1;
        for (int row = 0; row < filled.Length; row++)
        {
            float z = RowPosition(row);
            if (!IsBlockedRow(z)) { covered = -1; continue; }
            if (!IsBuildable(Course.At(z).Position.X, z, 0)) continue;
            if (covered >= 0 && (row - covered) * RowMeters < ShortestMeters) Array.Fill(filled, true, covered, row - covered);
            covered = row;
        }
        return filled;
    }

    /// <summary>
    /// Distance to ground that stays whole because something can be built on it. The gorge falls and widens over some distance from there,
    /// because an upright wall across it looks like the side of a box.
    /// </summary>
    private float EndDistance(float x, float z, float spacing, Dictionary<(int, int), bool> covered)
    {
        int reach = (int)MathF.Ceiling(RoundMeters / spacing), column = (int)MathF.Round(x / spacing), row = (int)MathF.Round(z / spacing);
        float nearest = RoundMeters;
        for (int dz = -reach; dz <= reach; dz++)
        for (int dx = -reach; dx <= reach; dx++)
        {
            float away = MathF.Sqrt(dx * dx + dz * dz) * spacing;
            if (away >= nearest) continue;
            (int, int) place = (column + dx, row + dz);
            if (!covered.TryGetValue(place, out bool whole))
                covered.Add(place, whole = IsBuildable((column + dx) * spacing, (row + dz) * spacing, spacing));
            if (whole) nearest = away;
        }
        return nearest;
    }

    private float GorgeHeight(float x, float z, in AxisAlignedBounds blocker, float end)
    {
        WaterPoint middle = Course.At(z);
        float level = Level(z), side = x - middle.Position.X, half = middle.WidthMeters / 2 * Sample(_open, z), across = MathF.Abs(side);
        // Seen from above the end is round.
        float toEnd = 1 - MathF.Min(end / RoundMeters, 1);
        across /= MathF.Max(MathF.Sqrt(1 - toEnd * toEnd), .01f);
        if (across <= half)
        {
            float share = across / half;
            return level - middle.DepthMeters * (1 - share * share * share * share);
        }
        if (across <= half + BankMeters) return level + (across - half) / BankMeters * BankHeight;
        float edge = side < 0 ? blocker.Minimum.X : blocker.Maximum.X;
        // The boxes step from cell to cell, the bank does not.
        if (_valley) edge = side < 0 ? MathF.Max(edge, middle.Position.X - middle.WidthMeters / 2 - ValleyBankMeters) : MathF.Min(edge, middle.Position.X + middle.WidthMeters / 2 + ValleyBankMeters);
        float wall = MathF.Abs(edge - middle.Position.X);
        // The edge at the top runs in and out as well. A blocker is a box, and its side would be a ruled line in the meadow.
        if (!_valley)
        {
            wall -= MathF.Min(RaggedMeters, MathF.Max(wall - half - BankMeters, 0) / 2) * Noise(new Vector2(z / 19, MathF.Sign(side) * 7 + 3));
            if (across >= wall) return float.PositiveInfinity;
            edge = middle.Position.X + side / MathF.Max(across, .01f) * wall;
        }
        float climb = Math.Clamp((across - half - BankMeters) / MathF.Max(wall - half - BankMeters, 1), 0, 1);
        // Ledges and gullies: the wall leans back in some places and stands steep in others.
        climb = Math.Clamp(climb + (Noise(new Vector2(x, z) / 21 + new Vector2(5)) - .5f) * 1.1f * climb * (1 - climb) * 2, 0, 1);
        return float.Lerp(level + BankHeight, MathF.Max(Height(edge, z), level + BankHeight), climb);
    }

    private AxisAlignedBounds? Inside(float x, float z, float margin)
    {
        AxisAlignedBounds map = _original.WorldBounds;
        if (_valley)
        {
            foreach (float along in (ReadOnlySpan<float>)[MathF.Max(z - margin, map.Minimum.Z), MathF.Min(z + margin, map.Maximum.Z)])
                if (Row(along) is not { } row || x - margin < row.Minimum.X || x + margin > row.Maximum.X) return null;
            return Row(z);
        }
        foreach (AxisAlignedBounds blocker in _blockers)
            if (x - margin >= blocker.Minimum.X && x + margin <= blocker.Maximum.X &&
                MathF.Max(z - margin, map.Minimum.Z) >= blocker.Minimum.Z && MathF.Min(z + margin, map.Maximum.Z) <= blocker.Maximum.Z) return blocker;
        return null;
    }

    private AxisAlignedBounds? Row(float z) => _blockedRows[Math.Clamp((int)(z / BlockerRowMeters), 0, _blockedRows.Length - 1)];

    private bool IsBlocked(float x, float z) => _valley ? Row(z) is { } row && x >= row.Minimum.X && x <= row.Maximum.X : Array.Exists(_blockers, b => x > b.Minimum.X && x < b.Maximum.X && z >= b.Minimum.Z && z <= b.Maximum.Z);

    /// <summary>Whether the river runs through a blocker at this line. The ground next to a crossing is not cut yet.</summary>
    private bool IsBlockedRow(float z) => Inside(Course.At(z).Position.X, z, _original.Chunks[0].Heightfield.SampleSpacing) is not null;

    private BattlefieldCrossingDefinition? Crossing(float x, float z) => Array.Find(_crossings, c =>
        x >= c.PassageBounds.Minimum.X && x <= c.PassageBounds.Maximum.X && z >= c.PassageBounds.Minimum.Z && z <= c.PassageBounds.Maximum.Z);

    /// <summary>A deck lies directly on the ground, so the water beside it stays low and does not come through.</summary>
    private float DeckDepth(float x, float z)
    {
        float limit = float.PositiveInfinity;
        foreach (BattlefieldCrossingDefinition crossing in _crossings)
        {
            float along = MathF.Abs(z - crossing.Position.Z) - DeckHalfWidth;
            if (!IsBridge(crossing) || MathF.Abs(x - crossing.Position.X) > DeckHalfLength || along > 14) continue;
            limit = MathF.Min(limit, along <= 0 ? -.5f : .06f + .24f * Smooth(0, 14, along));
        }
        return limit;
    }

    private static bool IsBridge(BattlefieldCrossingDefinition crossing) => crossing.LogisticsEdgeKey.Contains("bridge", StringComparison.OrdinalIgnoreCase);

    private IEnumerable<WaterPoint[]> CreateReaches()
    {
        const int step = 8;
        var reach = new List<WaterPoint>();
        for (int row = 0; row < _levels.Length; row++)
        {
            bool last = row == _levels.Length - 1;
            if (!_underground[row] && (reach.Count == 0 || row % step == 0 || last || _underground[row + 1])) reach.Add(Course.At(RowPosition(row)));
            if (!_underground[row] && !last) continue;
            if (reach.Count > 1) yield return [.. reach];
            reach.Clear();
        }
    }

    private IEnumerable<TerrainBlendRegion> CreateRegions()
    {
        const int step = 12;
        foreach (var (slot, margin, feather, strength) in new[] { (TerrainMaterialSlot.Mud, 7f, 12f, .8f), (TerrainMaterialSlot.Gravel, -1f, 6f, .85f) })
            for (int row = 0; row < _levels.Length - 1; row += step)
            {
                int end = Math.Min(row + step, _levels.Length - 1);
                if (Sample(_open, RowPosition(row)) < 1 || Sample(_open, RowPosition(end)) < 1) continue;
                WaterPoint from = Course.At(RowPosition(row)), to = Course.At(RowPosition(end));
                Vector2 along = to.Position - from.Position;
                yield return new(slot, (from.Position + to.Position) / 2, new(along.Length() / 2, MathF.Min(from.WidthMeters, to.WidthMeters) / 2 + margin), feather,
                    MathF.Atan2(along.Y, along.X), strength);
            }
    }

    /// <summary>Whether a player may build close to this place. Such ground has to look like the ground of the simulation.</summary>
    private bool IsBuildable(float x, float z, float margin)
    {
        foreach (PlayerId player in _players)
        foreach (float dx in (ReadOnlySpan<float>)[-margin, 0, margin])
        foreach (float dz in (ReadOnlySpan<float>)[-margin, 0, margin])
        {
            var point = new Vector3(x + dx, 0, z + dz);
            if (_buildable.IsBuildable(player, new AxisAlignedBounds(point, point))) return true;
        }
        return false;
    }

    private float Height(float x, float z)
    {
        // The far border itself belongs to no chunk.
        AxisAlignedBounds map = _original.WorldBounds;
        return _original.TrySampleHeight(Math.Clamp(x, map.Minimum.X, map.Maximum.X - .01f), Math.Clamp(z, map.Minimum.Z, map.Maximum.Z - .01f), out float height)
            ? height : throw new InvalidOperationException($"River '{Course.Key}' lies outside of the terrain.");
    }

    private float Sample(float[] rows, float z)
    {
        float row = Math.Clamp((z - _original.WorldBounds.Minimum.Z) / RowMeters, 0, rows.Length - 1);
        int from = Math.Min((int)row, rows.Length - 2);
        return float.Lerp(rows[from], rows[from + 1], row - from);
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

        static float Hash(int x, int z)
        {
            uint hash = unchecked((uint)x * 0x9E3779B1u ^ (uint)z * 0x85EBCA77u ^ 0x57415445u);
            hash ^= hash >> 15; hash = unchecked(hash * 0x2C1B3C6Du); hash ^= hash >> 12; hash = unchecked(hash * 0x297A2D39u); hash ^= hash >> 15;
            return (hash >> 8) / 16777216f;
        }
    }
}
