using System.Numerics;
using System.Text.Json.Serialization;

namespace ForgeLine.Game;

/// <summary>How the land meets the sea.</summary>
public enum CoastShore : byte
{
    /// <summary>Too steep for every vehicle, and blocked.</summary>
    Bank = 0,
    /// <summary>Rises slowly, so vehicles can land and drive inland.</summary>
    Beach = 1,
    /// <summary>A level place beside deep water, with a straight shore.</summary>
    Harbour = 2
}

/// <summary>A part of the shore, by its distance from the middle of the map. It lies on both sides.</summary>
public readonly record struct CoastStretch(CoastShore Shore, float FromMeters, float ToMeters);

/// <summary>A place on the shore. Side 0 is the west, 1 the east, and -1 the middle that both share.</summary>
public readonly record struct CoastPlace(CoastShore Shore, int Side, Vector3 Position);

/// <summary>An island in the middle of the sea. Its edge is measured in steps around one half, from the border of the map to the land.</summary>
public sealed record CoastIsland(float ReachMeters, IReadOnlyList<float> EdgeMeters);

/// <summary>
/// The sea of a generated map. It covers one whole border, and the shore on the east side is the mirrored one of the west side.
/// The ground of the simulation already contains the bed of the sea, the beaches and the banks, also beyond the border of the map.
/// </summary>
public sealed class MapCoast
{
    /// <summary>The shore is known this far beyond the border.</summary>
    public const int BeyondMeters = 1_536;
    /// <summary>Distance between two samples of the shore.</summary>
    public const int StepMeters = 16;
    /// <summary>A harbour stands on level ground that reaches this far inland.</summary>
    public const float HarbourGroundMeters = 130;
    public const float HarbourHeightMeters = 2, HarbourDepthMeters = 5;
    private const float BlendMeters = 32, WideBlendMeters = 190, FarthestMeters = 704, BankRise = 7, BankFoot = 12;

    public MapCoast(string key, float widthMeters, float heightMeters, bool south, float levelMeters, IReadOnlyList<float> reachMeters,
        IReadOnlyList<CoastStretch> stretches, CoastIsland? island)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(reachMeters);
        ArgumentNullException.ThrowIfNull(stretches);
        if (reachMeters.Count != (int)(widthMeters / 2 + BeyondMeters) / StepMeters + 1) throw new ArgumentException("The shore has to be known for the whole map and its surroundings.", nameof(reachMeters));
        (Key, WidthMeters, HeightMeters, South, LevelMeters, Island) = (key, widthMeters, heightMeters, south, levelMeters, island);
        ReachMeters = Array.AsReadOnly(reachMeters.ToArray());
        Stretches = Array.AsReadOnly(stretches.ToArray());
    }

    public string Key { get; }
    public float WidthMeters { get; }
    public float HeightMeters { get; }
    /// <summary>Whether the sea covers the south border instead of the north one.</summary>
    public bool South { get; }
    public float LevelMeters { get; }
    /// <summary>How far the sea reaches from the border into the map, every <see cref="StepMeters"/> from the middle outward.</summary>
    public IReadOnlyList<float> ReachMeters { get; }
    /// <summary>Everything else is a steep bank.</summary>
    public IReadOnlyList<CoastStretch> Stretches { get; }
    public CoastIsland? Island { get; }

    /// <summary>All beaches and harbour places on the mainland, from the middle outward. They lie at the edge of the water.</summary>
    [JsonIgnore]
    public IReadOnlyList<CoastPlace> Places => _places ??= FindPlaces();
    private IReadOnlyList<CoastPlace>? _places;

    /// <summary>Meters to the nearest shore, positive on land and negative at sea.</summary>
    public float Inland(float x, float z) => MathF.Max(MainlandAt(x, z), IslandAt(x, z));

    public bool IsIsland(float x, float z) => IslandAt(x, z) > 0;

    /// <summary>The height of the ground with the bed of the sea, the shore and a slope up to the country.</summary>
    /// <param name="natural">The height without a sea.</param>
    public float Height(float x, float z, float natural)
    {
        float mainland = MainlandAt(x, z), island = IslandAt(x, z);
        bool onIsland = island > mainland;
        // Further inland the kinds of shore blend over a longer way, or folds would run up into the country.
        float inland = onIsland ? island : mainland, blend = float.Lerp(BlendMeters, WideBlendMeters, Smooth(8, 90, inland));
        float harbour = onIsland ? 0 : Share(CoastShore.Harbour, x, blend), beach = onIsland ? IslandBeach(x, z) : MathF.Min(Share(CoastShore.Beach, x, blend), 1 - harbour), bank = 1 - beach - harbour;
        if (inland <= 0)
        {
            float away = -inland;
            float depth = bank * 5 * Smooth(0, 14, away) + beach * MathF.Min(away * .07f, 5) + harbour * HarbourDepthMeters * Smooth(0, 10, away);
            return LevelMeters - depth - 6 * Smooth(60, 480, away);
        }
        float shore = LevelMeters + bank * BankRise * Smooth(0, BankFoot, inland) + beach * MathF.Min(inland * .035f, 2.4f) + harbour * HarbourHeightMeters * Smooth(0, 5, inland);
        // The island is as flat as a harbour needs it, with a low rise in the middle.
        if (onIsland) return float.Lerp(shore, LevelMeters + 5, Smooth(24, 90, inland));
        float level = bank * 24 + beach * 70 + harbour * HarbourGroundMeters;
        float slope = Math.Clamp(MathF.Abs(natural - LevelMeters) * 18, 128, 420);
        return float.Lerp(shore, natural, Smooth(level, level + slope, inland));
    }

    /// <summary>The share of one kind of shore, from 0 to 1. Kinds blend where they meet.</summary>
    public float Share(CoastShore shore, float x, float blend = BlendMeters)
    {
        float middle = MathF.Abs(x - WidthMeters / 2), share = 0;
        foreach (CoastStretch stretch in Stretches)
            if (stretch.Shore == shore)
                share = MathF.Max(share, MathF.Min(stretch.FromMeters <= 0 ? 1 : Smooth(stretch.FromMeters - blend, stretch.FromMeters, middle), 1 - Smooth(stretch.ToMeters, stretch.ToMeters + blend, middle)));
        return share;
    }

    /// <summary>The share of beach at the nearest shore, on the mainland and on the island.</summary>
    public float BeachShare(float x, float z) => IslandAt(x, z) > MainlandAt(x, z) ? IslandBeach(x, z) : Share(CoastShore.Beach, x);

    /// <summary>The share of steep bank at the nearest shore.</summary>
    public float BankShare(float x, float z) => 1 - BeachShare(x, z) - (IslandAt(x, z) > MainlandAt(x, z) ? 0 : Share(CoastShore.Harbour, x));

    /// <summary>How far the sea reaches into the map at one place along the border.</summary>
    public float ReachAt(float x)
    {
        float place = Math.Clamp(MathF.Abs(x - WidthMeters / 2) / StepMeters, 0, ReachMeters.Count - 1);
        int from = Math.Min((int)place, ReachMeters.Count - 2);
        return float.Lerp(ReachMeters[from], ReachMeters[from + 1], place - from);
    }

    /// <summary>The place at this distance from the border with the sea.</summary>
    public float ToZ(float reach) => South ? HeightMeters - reach : reach;

    /// <summary>The surface for the picture and for ships, with the island as a hole. It goes on beyond three borders of the map.</summary>
    public MapWaterArea CreateWater()
    {
        var outline = new List<int>();
        int count = ReachMeters.Count - 1;
        float middle = WidthMeters / 2;
        for (int i = -count; i <= count; i++) Add(outline, middle + i * StepMeters, ToZ(ReachMeters[Math.Abs(i)]));
        Add(outline, middle + count * StepMeters, ToZ(-BeyondMeters));
        Add(outline, middle - count * StepMeters, ToZ(-BeyondMeters));
        if (Island is not { } island) return new(Key, LevelMeters, false, [.. outline], []);
        var hole = new List<int>();
        int last = island.EdgeMeters.Count - 1;
        for (int i = 0; i < last * 2; i++)
        {
            int step = i <= last ? i : last * 2 - i;
            Vector2 toward = Direction(2f * step / last) * island.EdgeMeters[step];
            Add(hole, middle + (i <= last ? toward.X : -toward.X), ToZ(island.ReachMeters + toward.Y));
        }
        return new(Key, LevelMeters, false, [.. outline], [[.. hole]]);

        static void Add(List<int> ring, float x, float z) { ring.Add((int)MathF.Round(x * 10)); ring.Add((int)MathF.Round(z * 10)); }
    }

    private float MainlandAt(float x, float z)
    {
        _distances ??= MeasureDistances();
        float column = Math.Clamp(MathF.Abs(x - WidthMeters / 2) / StepMeters, 0, _columns - 1.001f), row = ((South ? HeightMeters - z : z) + BeyondMeters) / StepMeters;
        if (row >= _rows - 1) return FarthestMeters;
        row = MathF.Max(row, 0);
        int left = (int)column, top = (int)row, at = top * _columns + left;
        return float.Lerp(float.Lerp(_distances[at], _distances[at + 1], column - left), float.Lerp(_distances[at + _columns], _distances[at + _columns + 1], column - left), row - top);
    }

    private float[]? _distances;
    private int _columns, _rows;

    /// <summary>The distances to the shore from all crossings of a grid on the east side, up to <see cref="FarthestMeters"/>.</summary>
    private float[] MeasureDistances()
    {
        _columns = ReachMeters.Count;
        _rows = (int)((ReachMeters.Max() + FarthestMeters + BeyondMeters) / StepMeters) + 2;
        var distances = new float[_columns * _rows];
        for (int row = 0; row < _rows; row++)
            for (int column = 0; column < _columns; column++)
            {
                float along = row * StepMeters - BeyondMeters, offset = along - ReachMeters[column], nearest = MathF.Min(offset * offset, FarthestMeters * FarthestMeters);
                for (int step = 0; step * StepMeters * (step * StepMeters) < nearest; step++)
                    foreach (int from in (ReadOnlySpan<int>)[column - step - 1, column + step])
                    {
                        // The other side of the map mirrors this one.
                        if (from + 1 >= _columns) continue;
                        float a = ReachMeters[Math.Abs(from)], b = ReachMeters[Math.Abs(from + 1)], side = (column - from) * StepMeters, rise = b - a;
                        float share = Math.Clamp((side * StepMeters + (along - a) * rise) / (StepMeters * StepMeters + rise * rise), 0, 1);
                        float awayX = side - share * StepMeters, awayZ = along - a - share * rise;
                        nearest = MathF.Min(nearest, awayX * awayX + awayZ * awayZ);
                    }
                distances[row * _columns + column] = MathF.CopySign(MathF.Sqrt(nearest), offset);
            }
        return distances;
    }

    private float IslandAt(float x, float z)
    {
        if (Island is not { } island) return float.NegativeInfinity;
        float across = MathF.Abs(x - WidthMeters / 2), along = (South ? HeightMeters - z : z) - island.ReachMeters, sum = across + MathF.Abs(along);
        if (sum < .01f) return island.EdgeMeters[0];
        // From 0 toward the open sea over 1 at the side to 2 toward the land.
        float turn = along < 0 ? across / sum : 1 + along / sum, place = turn / 2 * (island.EdgeMeters.Count - 1);
        int from = Math.Min((int)place, island.EdgeMeters.Count - 2);
        return float.Lerp(island.EdgeMeters[from], island.EdgeMeters[from + 1], place - from) - MathF.Sqrt(across * across + along * along);
    }

    // Boats land at both ends of the island. Toward the sea and the land it is steep.
    private float IslandBeach(float x, float z)
    {
        float across = MathF.Abs(x - WidthMeters / 2), along = MathF.Abs((South ? HeightMeters - z : z) - Island!.ReachMeters);
        return 1 - Smooth(.30f, .42f, along / MathF.Max(across + along, .01f));
    }

    /// <summary>A direction without an angle, so that every machine gets the same bits.</summary>
    private static Vector2 Direction(float turn) => Vector2.Normalize(turn < 1 ? new(turn, turn - 1) : new(2 - turn, turn - 1));

    private CoastPlace[] FindPlaces()
    {
        var places = new List<CoastPlace>();
        foreach (CoastStretch stretch in Stretches)
            if (stretch.FromMeters <= 0) places.Add(At(stretch.Shore, -1, 0));
            else for (int side = 0; side < 2; side++) places.Add(At(stretch.Shore, side, (side == 0 ? -1 : 1) * (stretch.FromMeters + stretch.ToMeters) / 2));
        return [.. places];

        CoastPlace At(CoastShore shore, int side, float across) => new(shore, side, new(WidthMeters / 2 + across, LevelMeters, ToZ(ReachAt(WidthMeters / 2 + across))));
    }

    internal static float Smooth(float from, float to, float value)
    {
        float t = Math.Clamp((value - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
