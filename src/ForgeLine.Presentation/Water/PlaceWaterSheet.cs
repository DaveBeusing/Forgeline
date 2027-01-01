using System.Numerics;
using ForgeLine.Game;
using ForgeLine.World;

namespace ForgeLine.Presentation;

/// <summary>Where the waters of a real place are and how high, on the lattice of the ground, and the bed below the decks of the bridges.</summary>
internal sealed class PlaceWaterSheet
{
    /// <summary>The surface continues below the banks, so that the ground cuts it off.</summary>
    private const int BankSamples = 2;
    private const float DeckReachMeters = 44, SurveyMeters = 52, DeepestMeters = 5, BedStepMeters = .7f, JoinMeters = 1;

    private readonly float _spacing;
    private readonly int _columns, _rows;
    /// <summary>Samples beyond the border, before the first one on the map.</summary>
    private readonly int _first;
    private readonly IReadOnlyList<MapWaterArea> _areas;
    private readonly float[] _levels;
    // The number of an area plus one, with and without the strip below the banks.
    private readonly ushort[] _wet, _covered;

    /// <param name="beyond">Whether the surveyed waters go on beyond the border. Otherwise the river alone does.</param>
    internal PlaceWaterSheet(BattlefieldDefinition map, TerrainWorld terrain, bool beyond = false)
    {
        AxisAlignedBounds bounds = terrain.WorldBounds;
        _spacing = terrain.Chunks[0].Heightfield.SampleSpacing;
        (Width, Height) = ((int)bounds.Maximum.X, (int)bounds.Maximum.Z);
        _areas = map.Waters;
        if (beyond) Beyond = StretchMeters * (int)MathF.Ceiling(MathF.Max(0, _areas.Max(area => MathF.Max(-area.Outline.Min(), area.Outline.Max() - 10f * Math.Min(Width, Height))) / 10) / StretchMeters);
        _first = (int)(Beyond / _spacing);
        (_columns, _rows) = ((int)(Width / _spacing) + 1 + 2 * _first, (int)(Height / _spacing) + 1 + 2 * _first);
        _wet = Mark();
        _levels = JoinLevels();
        _covered = Widen(_wet);
        Ground = CutBelowDecks(map, terrain);
    }

    internal const int StretchMeters = 128;

    /// <summary>How far the waters are known beyond the border, in whole stretches.</summary>
    internal int Beyond { get; }

    internal int Width { get; }
    internal int Height { get; }

    /// <summary>The ground of the simulation without the decks over water.</summary>
    internal TerrainWorld Ground { get; }

    /// <summary>The height of the water here, also just below its bank. Null on land.</summary>
    internal float? Level(float x, float z) => Area(x, z) is { } area ? _levels[area] : null;

    internal bool Flows(float x, float z) => Area(x, z) is { } area && _areas[area].Flows;

    /// <summary>The height of the water in a square, or null without any.</summary>
    internal float? LevelOfSquare(int x, int z, int size)
    {
        int reach = (int)(size / _spacing), left = (int)(x / _spacing) + _first, top = (int)(z / _spacing) + _first;
        for (int row = top; row <= Math.Min(top + reach, _rows - 1); row++)
            for (int column = left; column <= Math.Min(left + reach, _columns - 1); column++)
                if (_wet[row * _columns + column] is > 0 and var area) return _levels[area - 1];
        return null;
    }

    internal int CountSquares(int size)
    {
        int count = 0;
        for (int z = -Beyond; z < Height + Beyond; z += size)
            for (int x = -Beyond; x < Width + Beyond; x += size) if (LevelOfSquare(x, z, size) is not null) count++;
        return count;
    }

    private int? Area(float x, float z)
    {
        int column = (int)MathF.Round(x / _spacing) + _first, row = (int)MathF.Round(z / _spacing) + _first;
        return column >= 0 && row >= 0 && column < _columns && row < _rows && _covered[row * _columns + column] is > 0 and var area ? area - 1 : null;
    }

    private ushort[] Mark()
    {
        var wet = new ushort[_columns * _rows];
        var sides = new List<double>();
        for (int area = 0; area < _areas.Count; area++)
        {
            int[][] rings = [_areas[area].Outline, .. _areas[area].Holes];
            for (int row = 0; row < _rows; row++)
            {
                double z = (row - _first) * _spacing * 10d;
                sides.Clear();
                foreach (int[] ring in rings)
                    for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2)
                        if (ring[i + 1] <= z != ring[j + 1] <= z) sides.Add((ring[i] + (z - ring[i + 1]) * (ring[j] - ring[i]) / ((double)ring[j + 1] - ring[i + 1])) / 10);
                sides.Sort();
                for (int pair = 0; pair + 1 < sides.Count; pair += 2)
                    for (int column = Math.Max(0, (int)Math.Ceiling(sides[pair] / _spacing) + _first); column < _columns && (column - _first) * _spacing <= sides[pair + 1]; column++)
                        wet[row * _columns + column] = (ushort)(area + 1);
            }
        }
        return wet;
    }

    /// <summary>
    /// The heights of two waters that touch differ by some centimetres, such as a harbour and its river. The picture shows one surface,
    /// or a crack would open between them. The larger water keeps its height.
    /// </summary>
    private float[] JoinLevels()
    {
        float[] levels = [.. _areas.Select(static area => area.LevelMeters)];
        var sizes = new int[_areas.Count];
        var touching = new HashSet<(int, int)>();
        for (int row = 0; row < _rows; row++)
            for (int column = 0; column < _columns; column++)
            {
                if (_wet[row * _columns + column] is not (> 0 and var area)) continue;
                sizes[area - 1]++;
                for (int z = 0; z <= 2; z++)
                    for (int x = -2; x <= 2; x++)
                        if (row + z < _rows && column + x >= 0 && column + x < _columns && _wet[(row + z) * _columns + column + x] is > 0 and var other && other != area)
                            touching.Add((Math.Min(area, other) - 1, Math.Max(area, other) - 1));
            }
        var done = new bool[_areas.Count];
        foreach (int start in Enumerable.Range(0, _areas.Count).OrderByDescending(area => sizes[area]))
        {
            if (done[start]) continue;
            done[start] = true;
            var next = new Queue<int>([start]);
            while (next.TryDequeue(out int area))
                foreach ((int a, int b) in touching)
                {
                    int other = a == area ? b : b == area ? a : -1;
                    if (other < 0 || done[other] || MathF.Abs(levels[other] - levels[start]) > JoinMeters) continue;
                    done[other] = true;
                    levels[other] = levels[start];
                    next.Enqueue(other);
                }
        }
        return levels;
    }

    private ushort[] Widen(ushort[] wet)
    {
        ushort[] now = wet;
        for (int pass = 0; pass < BankSamples; pass++)
        {
            var next = (ushort[])now.Clone();
            for (int row = 0; row < _rows; row++)
                for (int column = 0; column < _columns; column++)
                {
                    int index = row * _columns + column;
                    if (now[index] == 0) continue;
                    if (column > 0 && next[index - 1] == 0) next[index - 1] = now[index];
                    if (column < _columns - 1 && next[index + 1] == 0) next[index + 1] = now[index];
                    if (row > 0 && next[index - _columns] == 0) next[index - _columns] = now[index];
                    if (row < _rows - 1 && next[index + _columns] == 0) next[index + _columns] = now[index];
                }
            now = next;
        }
        return now;
    }

    /// <summary>The simulation has the height of the deck there. The picture shows the bed, and the deck is a model above it.</summary>
    private TerrainWorld CutBelowDecks(BattlefieldDefinition map, TerrainWorld terrain)
    {
        var nodes = map.RoadNodes.ToDictionary(static node => node.Key, static node => new Vector2(node.Position.X, node.Position.Z), StringComparer.Ordinal);
        var beds = new Dictionary<int, float>();
        foreach (BattlefieldCrossingDefinition crossing in map.Crossings)
        {
            BattlefieldRoadEdgeDefinition edge = map.GetRoadEdge(crossing.LogisticsEdgeKey);
            Vector2 a = nodes[edge.SourceNodeKey], b = nodes[edge.DestinationNodeKey], low = Vector2.Min(a, b) - new Vector2(DeckReachMeters), high = Vector2.Max(a, b) + new Vector2(DeckReachMeters);
            Vector2 along = Vector2.Normalize(b - a), aside = new(-along.Y, along.X);
            for (int row = Math.Max(0, (int)(low.Y / _spacing) + _first); row <= Math.Min(_rows - 1, (int)(high.Y / _spacing) + _first); row++)
                for (int column = Math.Max(0, (int)(low.X / _spacing) + _first); column <= Math.Min(_columns - 1, (int)(high.X / _spacing) + _first); column++)
                {
                    int index = row * _columns + column;
                    if (_wet[index] is not (> 0 and var area) || RoadVisualNetwork.DistanceToSegment(new Vector2(column - _first, row - _first) * _spacing, a, b) > DeckReachMeters) continue;
                    // The bed runs on from one side of the deck to the other. Near the banks it rises to them.
                    Vector2 place = new Vector2(column - _first, row - _first) * _spacing;
                    float level = _levels[area - 1], offset = Vector2.Dot(place - a, aside), bed = level - DeepestMeters;
                    if (Bed(place + aside * (SurveyMeters - offset)) is { } left && Bed(place - aside * (SurveyMeters + offset)) is { } right)
                        bed = float.Lerp(right, left, (offset + SurveyMeters) / (2 * SurveyMeters));
                    beds[index] = MathF.Max(bed, level - BedStepMeters * StepsFromBank(column, row));

                    float? Bed(Vector2 there) => terrain.TrySampleHeight(there.X, there.Y, out float height) && height < level ? height : null;
                }
        }
        if (beds.Count == 0) return terrain;
        var chunks = new List<TerrainChunk>(terrain.Chunks.Count);
        foreach (TerrainChunk chunk in terrain.Chunks)
        {
            int side = chunk.Heightfield.SamplesPerSide, left = (int)(chunk.Bounds.Minimum.X / _spacing) + _first, top = (int)(chunk.Bounds.Minimum.Z / _spacing) + _first;
            float[]? heights = null;
            for (int z = 0; z < side; z++)
                for (int x = 0; x < side; x++)
                {
                    if (!beds.TryGetValue((top + z) * _columns + left + x, out float bed) || bed >= chunk.Heightfield.GetHeight(x, z)) continue;
                    if (heights is null)
                    {
                        heights = new float[side * side];
                        for (int i = 0; i < heights.Length; i++) heights[i] = chunk.Heightfield.GetHeight(i % side, i / side);
                    }
                    heights[z * side + x] = bed;
                }
            chunks.Add(heights is null ? chunk : new(chunk.Coordinate, new(side, chunk.Heightfield.ChunkSizeMeters, heights)));
        }
        return new(terrain.Settings, chunks);
    }

    /// <summary>Samples to the nearest dry one along the axes.</summary>
    private int StepsFromBank(int column, int row)
    {
        int most = 12;
        for (int step = 1; step < most; step++)
            foreach ((int x, int z) in (ReadOnlySpan<(int, int)>)[(step, 0), (-step, 0), (0, step), (0, -step)])
                if (column + x is var c && row + z is var r && c >= 0 && r >= 0 && c < _columns && r < _rows && _wet[r * _columns + c] == 0) return step;
        return most;
    }
}
