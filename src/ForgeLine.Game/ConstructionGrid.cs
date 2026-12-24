using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Game;

public static class ConstructionGrid
{
    public const float CellSizeMeters = 4;

    public static Vector3 Snap(Vector3 point) => new(
        MathF.Round(point.X / CellSizeMeters) * CellSizeMeters,
        point.Y,
        MathF.Round(point.Z / CellSizeMeters) * CellSizeMeters);

    /// <summary>
    /// Walls stand on the borders between the 16 m cells of the route search. Units can then stand directly behind
    /// a wall, and a gap of one segment stays open.
    /// </summary>
    public const float WallGridMeters = 16;

    /// <summary>Distance between two segments of a line.</summary>
    public static float SegmentLength(BuildingDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return MathF.Ceiling(definition.Footprint.Width / CellSizeMeters) * CellSizeMeters;
    }

    /// <summary>Snaps a building, or a segment of the field defences, to its grid.</summary>
    public static Vector3 Snap(Vector3 point, BuildingDefinition definition, BuildingOrientation orientation)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Fortification == FortificationKind.None) return SnapBuilding(point, definition.Footprint, orientation);
        if (definition.Fortification == FortificationKind.Wall)
        {
            bool alongX = orientation is BuildingOrientation.North or BuildingOrientation.South;
            return new Vector3(
                alongX ? SnapCell(point.X, 4) : MathF.Round(point.X / WallGridMeters) * WallGridMeters,
                point.Y,
                alongX ? MathF.Round(point.Z / WallGridMeters) * WallGridMeters : SnapCell(point.Z, 4));
        }
        var cells = BuildingCells(definition.Footprint, orientation);
        return new Vector3(SnapCell(point.X, cells.Width), point.Y, SnapCell(point.Z, cells.Depth));

        static float SnapCell(float position, int cells)
        {
            float size = cells * CellSizeMeters;
            return MathF.Floor(position / size) * size + size * 0.5f;
        }
    }

    public static bool IsAligned(Vector3 point, BuildingDefinition definition, BuildingOrientation orientation)
    {
        Vector3 snapped = Snap(point, definition, orientation);
        return MathF.Abs(point.X - snapped.X) <= 0.001f && MathF.Abs(point.Z - snapped.Z) <= 0.001f;
    }

    // Physical building dimensions are not resized. Only the logical reservation
    // expands to complete grid cells, centered around the authored building pivot.
    public static (int Width, int Depth) BuildingCells(
        BuildingFootprint footprint, BuildingOrientation orientation)
    {
        Vector3 half = footprint.GetHalfExtents(orientation);
        return (
            checked((int)MathF.Ceiling(2.0f * half.X / CellSizeMeters)),
            checked((int)MathF.Ceiling(2.0f * half.Z / CellSizeMeters)));
    }

    public static Vector3 SnapBuilding(
        Vector3 point, BuildingFootprint footprint, BuildingOrientation orientation)
    {
        var cells = BuildingCells(footprint, orientation);
        return new Vector3(
            SnapAxis(point.X, cells.Width), point.Y, SnapAxis(point.Z, cells.Depth));
    }

    public static bool IsBuildingAligned(
        Vector3 point, BuildingFootprint footprint, BuildingOrientation orientation)
    {
        Vector3 snapped = SnapBuilding(point, footprint, orientation);
        return MathF.Abs(point.X - snapped.X) <= 0.001f &&
               MathF.Abs(point.Z - snapped.Z) <= 0.001f;
    }

    public static AxisAlignedBounds BuildingEnvelope(
        Vector3 ground, BuildingFootprint footprint, BuildingOrientation orientation)
    {
        var cells = BuildingCells(footprint, orientation);
        float halfWidth = cells.Width * CellSizeMeters * 0.5f;
        float halfDepth = cells.Depth * CellSizeMeters * 0.5f;
        return new AxisAlignedBounds(
            new Vector3(ground.X - halfWidth, ground.Y, ground.Z - halfDepth),
            new Vector3(ground.X + halfWidth, ground.Y + footprint.Height, ground.Z + halfDepth));
    }

    private static float SnapAxis(float position, int cells)
    {
        // Odd-sized envelopes use half-cell centers, so both edges still lie
        // on the same zero-origin grid as freely placed conveyor segments.
        float phase = (cells & 1) == 0 ? 0.0f : CellSizeMeters * 0.5f;
        return MathF.Round((position - phase) / CellSizeMeters) * CellSizeMeters + phase;
    }
}
