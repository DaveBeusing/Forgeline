using System.Numerics;

namespace ForgeLine.World;

/// <summary>Cover that players built. It is stored by grid cell, so the number of trenches does not slow down a check.</summary>
public readonly record struct BuiltCover(AxisAlignedBounds Bounds, double InfantryDamageMultiplier);

/// <summary>
/// The infantry cover of a match: the fixed areas of the map and the cover that players built. The built part
/// follows the completed trenches of the current tick and is never saved.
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

    /// <summary>The cover of this moment. It never changes, so another thread may ask it.</summary>
    public CoverMap Freeze() => _frozen ??= new CoverMap(Areas) { _built = _built, _cells = _cells };

    /// <summary>The best cover at a position. Overlapping cover does not add up.</summary>
    public InfantryProtection ProtectionAt(Vector3 position)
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
        foreach (TacticalAreaDefinition area in Areas.Areas) if (area.Key == key) return area.DisplayName;
        return string.Empty;
    }

    private static bool Reaches(in AxisAlignedBounds bounds, Vector3 position) =>
        position.X >= bounds.Minimum.X - BuiltReachMeters && position.X <= bounds.Maximum.X + BuiltReachMeters &&
        position.Z >= bounds.Minimum.Z - BuiltReachMeters && position.Z <= bounds.Maximum.Z + BuiltReachMeters;

    private static (int X, int Z) Cell(Vector3 position) =>
        ((int)MathF.Floor(position.X / CellSizeMeters), (int)MathF.Floor(position.Z / CellSizeMeters));
}
