using System.Numerics;

namespace ForgeLine.World;

/// <summary>Cover that players built. It is stored by grid cell, so the number of trenches does not slow down a check.</summary>
public readonly record struct BuiltCover(AxisAlignedBounds Bounds, double InfantryDamageMultiplier);

public enum CoverKind : byte { House, Building, Wall, Fence, Rock, Wreck, Rubble, Trees, Hedge, Crater, Vehicle, Trench }

/// <summary>A place beside something that stops fire.</summary>
/// <param name="Position">Where the squad stands.</param>
/// <param name="Facing">Unit direction (x, z) towards the obstacle. Fire from there is reduced. Zero protects on all sides.</param>
/// <param name="HeightMeters">Height of the obstacle.</param>
public readonly record struct CoverSpot(Vector3 Position, Vector2 Facing, CoverKind Kind, float HeightMeters)
{
    public const double LightMultiplier = .75, HeavyMultiplier = .55;
    /// <summary>A squad uses a spot this far around it.</summary>
    public const float ReachMeters = 3.2f;
    /// <summary>Cosine of the largest angle between the obstacle and the fire: 60 degrees to each side.</summary>
    public const float ArcCosine = .5f;
    private const float HeavyHeightMeters = 1.2f;

    public bool ProtectsAllAround => Facing == Vector2.Zero;
    public bool IsHeavy => HeightMeters >= HeavyHeightMeters && Kind is CoverKind.House or CoverKind.Building or CoverKind.Wall or
        CoverKind.Fence or CoverKind.Rock or CoverKind.Wreck or CoverKind.Vehicle;
    public double DamageMultiplier => IsHeavy ? HeavyMultiplier : LightMultiplier;

    /// <param name="flight">Unit direction (x, z) in which the shot flies.</param>
    public bool Stops(Vector2 flight) => ProtectsAllAround || -Vector2.Dot(flight, Facing) >= ArcCosine;
    public bool Reaches(Vector3 position)
    {
        float x = position.X - Position.X, z = position.Z - Position.Z;
        return x * x + z * z <= ReachMeters * ReachMeters;
    }
}

/// <summary>
/// The infantry cover of a match: the fixed areas of the map, the cover that players built and the spots beside
/// walls, wrecks, craters and trees. Everything but the areas is derived in the current tick and never saved.
/// </summary>
public sealed class CoverMap
{
    public const string BuiltKey = "built.trench";
    public const string BuiltName = "TRENCH";

    /// <summary>A squad at the edge of a trench counts as inside, because units stop a little before their target.</summary>
    public const float BuiltReachMeters = 1.5f;

    private const float CellSizeMeters = 16;
    // Replaced as a whole on every change, so a frozen map can go on using the earlier ones.
    private Dictionary<(int X, int Z), List<BuiltCover>> _cells = [];
    private List<BuiltCover> _built = [];
    private CoverMap? _frozen;
    // The spots of a square never change in place. The table itself is copied before a change if a frozen map uses it.
    private Dictionary<(int X, int Z), CoverSpot[]> _spots = [];
    private Dictionary<(int Source, uint Part), CoverSpot[]> _sources = [];

    public CoverMap(TacticalAreaSet areas)
    {
        ArgumentNullException.ThrowIfNull(areas);
        Areas = areas;
    }

    /// <summary>The fixed areas of the map. They are part of the map data and limited to 32.</summary>
    public TacticalAreaSet Areas { get; }

    public IReadOnlyList<BuiltCover> Built => _built;

    /// <summary>Replaces the built cover and returns whether anything changed.</summary>
    public bool SetBuilt(IReadOnlyList<BuiltCover> built)
    {
        ArgumentNullException.ThrowIfNull(built);
        if (_built.SequenceEqual(built)) return false;
        _built = [.. built];
        _cells = [];
        _frozen = null;
        foreach (BuiltCover cover in _built)
        {
            (int minimumX, int minimumZ) = Cell(cover.Bounds.Minimum - new Vector3(BuiltReachMeters));
            (int maximumX, int maximumZ) = Cell(cover.Bounds.Maximum + new Vector3(BuiltReachMeters));
            for (int z = minimumZ; z <= maximumZ; z++)
                for (int x = minimumX; x <= maximumX; x++)
                {
                    if (!_cells.TryGetValue((x, z), out List<BuiltCover>? cell)) _cells[(x, z)] = cell = [];
                    cell.Add(cover);
                }
        }
        return true;
    }

    public int SpotCount { get; private set; }

    /// <summary>Replaces the spots that belong to one obstacle. An empty list removes them.</summary>
    public void SetSpots((int Source, uint Part) owner, ReadOnlySpan<CoverSpot> spots)
    {
        _sources.TryGetValue(owner, out CoverSpot[]? old);
        if (spots.SequenceEqual(old)) return;
        if (_frozen is not null) { _spots = new(_spots); _frozen = null; }
        if (old is not null)
        {
            _sources.Remove(owner);
            SpotCount -= old.Length;
            foreach (CoverSpot spot in old)
                foreach ((int, int) key in Squares(spot))
                {
                    CoverSpot[] left = _spots[key];
                    int index = Array.IndexOf(left, spot);
                    if (left.Length == 1) _spots.Remove(key);
                    else _spots[key] = [.. left.AsSpan(0, index), .. left.AsSpan(index + 1)];
                }
        }
        if (spots.IsEmpty) return;
        _sources.Add(owner, spots.ToArray());
        SpotCount += spots.Length;
        foreach (CoverSpot spot in spots)
            foreach ((int, int) key in Squares(spot)) _spots[key] = _spots.TryGetValue(key, out CoverSpot[]? here) ? [.. here, spot] : [spot];
    }

    private static IEnumerable<(int, int)> Squares(CoverSpot spot)
    {
        (int fromX, int fromZ) = Cell(spot.Position - new Vector3(CoverSpot.ReachMeters));
        (int toX, int toZ) = Cell(spot.Position + new Vector3(CoverSpot.ReachMeters));
        for (int z = fromZ; z <= toZ; z++)
            for (int x = fromX; x <= toX; x++) yield return (x, z);
    }

    /// <summary>All spots within a distance, the ones of each square in the order in which they were added.</summary>
    public void FindSpots(Vector3 middle, float radius, List<CoverSpot> found)
    {
        ArgumentNullException.ThrowIfNull(found);
        found.Clear();
        (int fromX, int fromZ) = Cell(middle - new Vector3(radius));
        (int toX, int toZ) = Cell(middle + new Vector3(radius));
        for (int z = fromZ; z <= toZ; z++)
            for (int x = fromX; x <= toX; x++)
            {
                if (!_spots.TryGetValue((x, z), out CoverSpot[]? spots)) continue;
                foreach (CoverSpot spot in spots)
                    if (Cell(spot.Position) == (x, z) && Vector2.DistanceSquared(new(spot.Position.X, spot.Position.Z), new(middle.X, middle.Z)) <= radius * radius) found.Add(spot);
            }
    }

    /// <summary>The cover of this moment. It never changes, so another thread may ask it.</summary>
    public CoverMap Freeze() => _frozen ??= new CoverMap(Areas) { _built = _built, _cells = _cells, _spots = _spots, SpotCount = SpotCount };

    /// <summary>The best cover at a position against fire from anywhere, or from its best side.</summary>
    public InfantryProtection ProtectionAt(Vector3 position) => ProtectionAt(position, Vector3.Zero);

    /// <summary>The best cover at a position against a shot. Overlapping cover does not add up.</summary>
    /// <param name="flight">Direction in which the shot flies. Zero if it is not known: then every side counts.</param>
    public InfantryProtection ProtectionAt(Vector3 position, Vector3 flight)
    {
        InfantryProtection best = ProtectionAllAround(position);
        if (!_spots.TryGetValue(Cell(position), out CoverSpot[]? spots)) return best;
        var way = new Vector2(flight.X, flight.Z);
        bool known = way.LengthSquared() > 1e-6f;
        if (known) way = Vector2.Normalize(way);
        foreach (ref readonly CoverSpot spot in spots.AsSpan())
            if (spot.DamageMultiplier < best.DamageMultiplier && spot.Reaches(position) && (!known || spot.Stops(way)))
                best = new(SpotKeys[(int)spot.Kind], spot.DamageMultiplier);
        return best;
    }

    /// <summary>Shell fragments come from above, so only trenches and craters help.</summary>
    public double FragmentMultiplierAt(Vector3 position)
    {
        double best = 1;
        if (_built.Count > 0 && _cells.TryGetValue(Cell(position), out List<BuiltCover>? cell))
            foreach (BuiltCover cover in cell)
                if (Reaches(cover.Bounds, position)) best = Math.Min(best, cover.InfantryDamageMultiplier);
        if (_spots.TryGetValue(Cell(position), out CoverSpot[]? spots))
            foreach (ref readonly CoverSpot spot in spots.AsSpan())
                if (spot.Kind == CoverKind.Crater && spot.Reaches(position)) best = Math.Min(best, spot.DamageMultiplier);
        return best;
    }

    /// <summary>The best cover from the areas of the map and from trenches. Both protect against fire from all sides.</summary>
    public InfantryProtection ProtectionAllAround(Vector3 position)
    {
        InfantryProtection best = Areas.ProtectionAt(position);
        if (_built.Count == 0 || !_cells.TryGetValue(Cell(position), out List<BuiltCover>? cell)) return best;
        foreach (BuiltCover cover in cell)
            if (cover.InfantryDamageMultiplier < best.DamageMultiplier && Reaches(cover.Bounds, position))
                best = new(BuiltKey, cover.InfantryDamageMultiplier);
        return best;
    }

    public string NameOf(string key)
    {
        if (key == BuiltKey) return BuiltName;
        if (key == WoodMap.Key) return WoodMap.DisplayName;
        int spot = Array.IndexOf(SpotKeys, key);
        if (spot >= 0) return SpotNames[spot];
        foreach (TacticalAreaDefinition area in Areas.Areas) if (area.Key == key) return area.DisplayName;
        return string.Empty;
    }

    // In the order of CoverKind.
    private static readonly string[] SpotKeys = [.. Enum.GetNames<CoverKind>().Select(static name => "spot." + name.ToLowerInvariant())];
    private static readonly string[] SpotNames = ["HOUSE", "BUILDING", "WALL", "FENCE", "ROCK", "WRECK", "RUBBLE", "TREES", "HEDGE", "CRATER", "VEHICLE"];

    private static bool Reaches(in AxisAlignedBounds bounds, Vector3 position) =>
        position.X >= bounds.Minimum.X - BuiltReachMeters && position.X <= bounds.Maximum.X + BuiltReachMeters &&
        position.Z >= bounds.Minimum.Z - BuiltReachMeters && position.Z <= bounds.Maximum.Z + BuiltReachMeters;

    private static (int X, int Z) Cell(Vector3 position) =>
        ((int)MathF.Floor(position.X / CellSizeMeters), (int)MathF.Floor(position.Z / CellSizeMeters));
}
