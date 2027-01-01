using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

/// <summary>
/// The water of a map in square cells, with its depth, its surface and the bridges above it. It comes from the same rivers and
/// waters that the picture shows and needs no data of its own.
/// </summary>
public sealed class WaterMap
{
    public const int CellMeters = 8;

    /// <summary>Ships up to this height fit below a standing bridge.</summary>
    public const float BridgeClearanceMeters = 9;

    /// <summary>The water of a generated river lies this far below the floor of its valley.</summary>
    private const float ValleyDropMeters = .4f;
    /// <summary>The ground below a bridge is the height of its deck, so the depth there is not known. Ships of every draft have to fit.</summary>
    private const float BridgeDepthMeters = 5;
    /// <summary>The ground rises to the deck on both sides of it, over at most this many cells. The water goes on there as well.</summary>
    private const int ApproachCells = 3;
    /// <summary>Water that is at least this deep beside a bridge is as deep as it looks.</summary>
    private const float ApproachDepthMeters = 2;
    /// <summary>A lock or a weir lies between two waters that differ by more than this.</summary>
    private const float LargestStepMeters = .5f;

    private readonly float[] _depths, _surfaces;
    private readonly bool[] _decks;

    private WaterMap(int columns, int rows)
    {
        (Columns, Rows) = (columns, rows);
        _depths = new float[columns * rows];
        _surfaces = new float[columns * rows];
        _decks = new bool[columns * rows];
    }

    public int Columns { get; }
    public int Rows { get; }

    /// <summary>The cells below each bridge, by the key of the crossing.</summary>
    public IReadOnlyDictionary<string, int[]> Bridges { get; private set; } = new Dictionary<string, int[]>();

    public int WetCells { get; private set; }

    /// <summary>Null for maps whose definition has no water.</summary>
    public static WaterMap? Create(BattlefieldDefinition map, ITerrainQuery terrain)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(terrain);
        if (map.Rivers.Count == 0 && map.Waters.Count == 0) return null;
        var water = new WaterMap((int)(map.Metadata.WidthMeters / CellMeters), (int)(map.Metadata.HeightMeters / CellMeters));
        if (map.Waters.Count > 0) water.Fill(map.Waters, terrain);
        else foreach (MapRiver river in map.Rivers) water.Fill(river, terrain);
        water.AddCrossings(map.Crossings);
        water.SeparateLevels();
        water.WetCells = water._depths.Count(static depth => depth > 0);
        return water.WetCells > 0 ? water : null;
    }

    /// <summary>Zero on land and in fords.</summary>
    public float Depth(int cell) => _depths[cell];

    public float Surface(int cell) => _surfaces[cell];

    public bool IsBelowDeck(int cell) => _decks[cell];

    public int? CellAt(float x, float z)
    {
        int column = (int)MathF.Floor(x / CellMeters), row = (int)MathF.Floor(z / CellMeters);
        return column < 0 || row < 0 || column >= Columns || row >= Rows ? null : row * Columns + column;
    }

    public Vector3 Center(int cell) => new((cell % Columns + .5f) * CellMeters, _surfaces[cell], (cell / Columns + .5f) * CellMeters);

    private void Fill(MapRiver river, ITerrainQuery terrain)
    {
        for (int row = 0; row < Rows; row++)
        {
            float z = (row + .5f) * CellMeters;
            RiverPoint middle = river.At(z);
            if (!terrain.TrySampleHeight(middle.X, z, out float floor)) continue;
            int from = Math.Max(0, (int)MathF.Ceiling((middle.X - middle.WidthMeters / 2) / CellMeters - .5f));
            int to = Math.Min(Columns - 1, (int)MathF.Floor((middle.X + middle.WidthMeters / 2) / CellMeters - .5f));
            for (int column = from; column <= to; column++) Set(row * Columns + column, middle.DepthMeters, floor - ValleyDropMeters);
        }
    }

    // A cell is water only if all four quarters are, which may belong to different waters. The depth is that of the shallowest one.
    private void Fill(IReadOnlyList<MapWaterArea> areas, ITerrainQuery terrain)
    {
        const float step = CellMeters / 2f;
        int width = Columns * 2;
        var levels = new float[width * Rows * 2];
        Array.Fill(levels, float.NaN);
        var sides = new List<double>();
        foreach (MapWaterArea area in areas)
        {
            int[][] rings = [area.Outline, .. area.Holes];
            int first = int.MaxValue, last = int.MinValue;
            for (int i = 1; i < area.Outline.Length; i += 2) (first, last) = (Math.Min(first, area.Outline[i]), Math.Max(last, area.Outline[i]));
            for (int line = Math.Max(0, (int)(first / 10f / step) - 1); line < Rows * 2 && line * step * 10 <= last; line++)
            {
                float z = (line + .5f) * step;
                sides.Clear();
                foreach (int[] ring in rings)
                    for (int i = 0, j = ring.Length - 2; i < ring.Length; j = i, i += 2)
                        if (ring[i + 1] <= z * 10 != ring[j + 1] <= z * 10)
                            sides.Add((ring[i] + (z * 10 - ring[i + 1]) * (ring[j] - ring[i]) / (ring[j + 1] - (double)ring[i + 1])) / 10);
                sides.Sort();
                for (int side = 0; side + 1 < sides.Count; side += 2)
                    for (int column = Math.Max(0, (int)Math.Ceiling(sides[side] / step - .5)); column < width && (column + .5) * step <= sides[side + 1]; column++)
                        levels[line * width + column] = area.LevelMeters;
            }
        }
        for (int cell = 0; cell < _depths.Length; cell++)
        {
            int column = cell % Columns * 2, line = cell / Columns * 2;
            float level = levels[line * width + column], depth = float.PositiveInfinity;
            for (int quarter = 0; quarter < 4; quarter++)
            {
                int x = column + quarter % 2, z = line + quarter / 2;
                // A lock in the middle of the cell closes it, and so does land.
                if (!(MathF.Abs(levels[z * width + x] - level) <= LargestStepMeters) || !terrain.TrySampleHeight((x + .5f) * step, (z + .5f) * step, out float ground)) { depth = float.NaN; break; }
                depth = MathF.Min(depth, level - ground);
            }
            if (!float.IsNaN(depth)) (_depths[cell], _surfaces[cell]) = (MathF.Max(depth, 0), level);
        }
    }

    private void Set(int cell, float depth, float surface)
    {
        if (depth < _depths[cell]) return;
        (_depths[cell], _surfaces[cell]) = (depth, surface);
    }

    private void AddCrossings(IReadOnlyList<BattlefieldCrossingDefinition> crossings)
    {
        var bridges = new Dictionary<string, int[]>(StringComparer.Ordinal);
        var fords = new HashSet<int>();
        foreach (BattlefieldCrossingDefinition crossing in crossings)
        {
            bool bridge = crossing.LogisticsEdgeKey.Contains("bridge", StringComparison.OrdinalIgnoreCase);
            var cells = new List<int>();
            int left = Math.Max(0, (int)MathF.Ceiling(crossing.PassageBounds.Minimum.X / CellMeters - .5f)), right = Math.Min(Columns - 1, (int)MathF.Floor(crossing.PassageBounds.Maximum.X / CellMeters - .5f));
            int top = Math.Max(0, (int)MathF.Ceiling(crossing.PassageBounds.Minimum.Z / CellMeters - .5f)), bottom = Math.Min(Rows - 1, (int)MathF.Floor(crossing.PassageBounds.Maximum.Z / CellMeters - .5f));
            for (int row = top; row <= bottom; row++)
                for (int column = left; column <= right; column++)
                {
                    int cell = row * Columns + column;
                    // The surface is known for every cell inside of an outline, also where the ground is a deck.
                    if (_surfaces[cell] == 0 && _depths[cell] <= 0) continue;
                    if (!bridge) { _depths[cell] = 0; fords.Add(cell); continue; }
                    _depths[cell] = BridgeDepthMeters;
                    _decks[cell] = true;
                    cells.Add(cell);
                }
            if (cells.Count > 0) bridges[crossing.Key] = [.. cells];
        }
        // Afterwards, so that every part of a long bridge has its own deck first and a ford nearby stays a ford.
        float[] shallow = [.. _depths];
        foreach ((string key, int[] deck) in bridges.ToArray())
        {
            var cells = new List<int>(deck);
            var known = new HashSet<int>(deck);
            for (int ring = 0, next = 0; ring < ApproachCells; ring++)
                for (int end = cells.Count; next < end; next++)
                    foreach (int near in Beside(cells[next]))
                        if (shallow[near] > 0 && shallow[near] < ApproachDepthMeters || shallow[near] <= 0 && _surfaces[near] != 0 && !fords.Contains(near))
                            if (known.Add(near)) cells.Add(near);
            foreach (int cell in cells) (_depths[cell], _decks[cell]) = (BridgeDepthMeters, true);
            bridges[key] = [.. cells];
        }
        Bridges = bridges;
    }

    private IEnumerable<int> Beside(int cell)
    {
        int column = cell % Columns;
        if (column > 0) yield return cell - 1;
        if (column < Columns - 1) yield return cell + 1;
        if (cell >= Columns) yield return cell - Columns;
        if (cell + Columns < _depths.Length) yield return cell + Columns;
    }

    private void SeparateLevels()
    {
        var steps = new List<int>();
        for (int cell = 0; cell < _depths.Length; cell++)
        {
            if (_depths[cell] <= 0) continue;
            if (Beside(cell).Any(other => Differs(cell, other))) steps.Add(cell);
        }
        foreach (int cell in steps) _depths[cell] = 0;

        bool Differs(int cell, int other) => _depths[other] > 0 && MathF.Abs(_surfaces[cell] - _surfaces[other]) > LargestStepMeters;
    }
}
