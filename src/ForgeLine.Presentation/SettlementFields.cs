using System.Numerics;
using ForgeLine.Game;

namespace ForgeLine.Presentation;

/// <summary>A field of a settlement. Without crop tiles it has been harvested.</summary>
internal readonly record struct SettlementField(GroundFootprint Footprint, bool Harvested);

public static class SettlementFields
{
    private const float CellMeters = 64;

    internal static SettlementField[] Create(SettlementPlan settlement)
    {
        ArgumentNullException.ThrowIfNull(settlement);
        ILookup<(int, int), Vector2> crops = settlement.Objects.Where(o => SettlementCatalog.Models[o.Model].Role == SettlementRole.Crop)
            .Select(o => new Vector2(o.X / 1000f, o.Z / 1000f)).ToLookup(Cell);
        return [.. settlement.Grounds.Where(g => g.Kind == SettlementGroundKind.Field).Select(ground =>
        {
            var footprint = new GroundFootprint(new(ground.X / 1000f, ground.Z / 1000f), ground.HalfWidth / 1000f, ground.HalfDepth / 1000f,
                ground.YawCentidegrees * MathF.PI / 18000);
            Vector2 reach = new(new Vector2(footprint.HalfWidth, footprint.HalfDepth).Length());
            var (minX, minZ) = Cell(footprint.Center - reach);
            var (maxX, maxZ) = Cell(footprint.Center + reach);
            for (int z = minZ; z <= maxZ; z++)
                for (int x = minX; x <= maxX; x++)
                    if (crops[(x, z)].Any(footprint.Contains)) return new SettlementField(footprint, false);
            return new SettlementField(footprint, true);
        })];
    }

    /// <summary>On a large harvested field, towards the nearest field with crops. Null if the map has no such pair.</summary>
    public static Vector3? FindHarvest(SettlementPlan settlement)
    {
        SettlementField[] fields = [.. Create(settlement).Where(f => MathF.Min(f.Footprint.HalfWidth, f.Footprint.HalfDepth) >= 16)];
        Vector2[] places = [.. from harvested in fields where harvested.Harvested from grown in fields where !grown.Harvested
            let a = harvested.Footprint.Center let b = grown.Footprint.Center
            orderby Vector2.Distance(a, b), a.X, a.Y select Vector2.Lerp(a, b, .2f)];
        return places.Length == 0 ? null : new(places[0].X, 0, places[0].Y);
    }

    private static (int, int) Cell(Vector2 point) => ((int)MathF.Floor(point.X / CellMeters), (int)MathF.Floor(point.Y / CellMeters));
}

/// <summary>
/// The rows of all fields, for the vertices of the terrain. A direction is stored with twice its angle. Opposite directions
/// are then equal, and where two fields meet at a right angle their rows cancel out instead of turning.
/// </summary>
internal sealed class TerrainFieldRows
{
    /// <summary>Machines turn on this border, so it has no rows.</summary>
    internal const float HeadlandMeters = 7;
    internal const float FurrowMeters = 1.1f;
    private const float CellMeters = 128;

    private readonly Dictionary<(int X, int Z), List<SettlementField>> _cells = [];

    internal static TerrainFieldRows Empty { get; } = new([]);

    internal TerrainFieldRows(IEnumerable<SettlementField> fields)
    {
        foreach (SettlementField field in fields)
        {
            Vector2 extent = field.Footprint.Extent;
            for (int z = Cell(field.Footprint.Center.Y - extent.Y); z <= Cell(field.Footprint.Center.Y + extent.Y); z++)
                for (int x = Cell(field.Footprint.Center.X - extent.X); x <= Cell(field.Footprint.Center.X + extent.X); x++)
                {
                    if (!_cells.TryGetValue((x, z), out var list)) _cells.Add((x, z), list = []);
                    list.Add(field);
                }
        }
    }

    /// <summary>X and Y: direction across the rows with twice its angle, as long as the rows are strong. Z: share of stubble.</summary>
    internal Vector3 Sample(Vector2 point)
    {
        if (!_cells.TryGetValue((Cell(point.X), Cell(point.Y)), out var fields)) return Vector3.Zero;
        Vector3 result = Vector3.Zero;
        foreach (var (footprint, harvested) in fields)
        {
            Vector2 offset = point - footprint.Center;
            var (sine, cosine) = MathF.SinCos(footprint.Yaw);
            float width = footprint.HalfWidth - MathF.Abs(offset.X * cosine - offset.Y * sine);
            float depth = footprint.HalfDepth - MathF.Abs(offset.X * sine + offset.Y * cosine);
            float inside = MathF.Min(width, depth);
            if (inside <= 0) continue;
            float strength = MathF.Min(1, inside / MathF.Min(HeadlandMeters, .5f * MathF.Min(footprint.HalfWidth, footprint.HalfDepth)));
            var (doubleSine, doubleCosine) = MathF.SinCos(-2 * footprint.Yaw);
            result += new Vector3(doubleCosine, doubleSine, harvested ? 1 : 0) * strength;
        }
        return result;
    }

    private static int Cell(float value) => (int)MathF.Floor(value / CellMeters);
}
