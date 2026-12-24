using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class RtsInformationOverlayRenderer
{
    private static readonly string[] SectorMarks = ["?", "S", "C", "T", "L", "E"];

    /// <summary>Draws the pattern and letter of every sector and the front line below the minimap symbols.</summary>
    private void EmitSectors(SectorControlSnapshot sectors, bool showStates, in HudRect map, in AxisAlignedBounds bounds,
        float scale, int width, int height)
    {
        if (showStates) EmitSectorPattern(sectors, map, bounds, width, height);
        Vector4 front = new(1, .36f, .22f, 1);
        float line = MathF.Max(1.5f, 2 * scale);
        for (int index = 0; index < sectors.Front.Count; index++)
        {
            FrontLineSegment segment = sectors.Front[index];
            Vector2 start = OnMap(segment.Start, map, bounds), end = OnMap(segment.End, map, bounds);
            EmitPixelLine(start, end, line, front, width, height);
            if ((index & 3) == 0)
                EmitPixelLine(end, end + new Vector2(segment.TowardsEnemy.X, -segment.TowardsEnemy.Y) * 5 * scale, line, front, width, height);
        }

        if (!showStates) return;
        float size = 12 * scale;
        foreach (SectorControlReadModel sector in sectors.Sectors)
        {
            Vector2 center = OnMap(sector.Position, map, bounds);
            var box = new HudRect(Math.Clamp(center.X - size * .5f, map.X, MathF.Max(map.X, map.Right - size)),
                Math.Clamp(center.Y - size * .5f, map.Y, MathF.Max(map.Y, map.Bottom - size)), size, size);
            EmitQuad(box.X, box.Y, box.Width, box.Height, new(.025f, .035f, .04f, .85f), width, height);
            string mark = SectorMarks[sector.State == SectorState.Lost && !sector.Held ? 5 : (int)sector.State];
            Vector4 color = SectorControlRules.Color(sector.State);
            if (!_text.AddCentered(mark, box, 11 * scale, color, width, height))
                EmitText(mark, box.X + 3 * scale, box.Y + 2 * scale, box.Right, color, scale * .7f, width, height);
        }
    }

    private void EmitSectorPattern(SectorControlSnapshot sectors, in HudRect map, in AxisAlignedBounds bounds, int width, int height)
    {
        for (int z = 0; z < sectors.Rows; z++)
        {
            int start = 0;
            int filled = -1;
            for (int x = 0; x <= sectors.Columns; x++)
            {
                int sector = x < sectors.Columns ? sectors.Cells[z * sectors.Columns + x] : -1;
                if (sector >= 0 && !SectorControlRules.Fills(sectors.Sectors[sector].State, x, z)) sector = -1;
                if (sector == filled) continue;
                if (filled >= 0)
                {
                    // Neighbours with the same pattern share one rectangle.
                    Vector2 a = OnMap(CellCorner(bounds, start, z + 1), map, bounds), b = OnMap(CellCorner(bounds, x, z), map, bounds);
                    EmitQuad(a.X, a.Y, b.X - a.X, b.Y - a.Y,
                        SectorControlRules.Color(sectors.Sectors[filled].State) with { W = .3f }, width, height);
                }
                start = x;
                filled = sector;
            }
        }
    }

    private static Vector3 CellCorner(in AxisAlignedBounds bounds, int x, int z) =>
        new(bounds.Minimum.X + x * SectorControlTracker.CellMeters, 0, bounds.Minimum.Z + z * SectorControlTracker.CellMeters);

    private static Vector2 OnMap(Vector3 position, in HudRect map, in AxisAlignedBounds bounds)
    {
        Vector2 normalized = RtsMinimapModelBuilder.NormalizeWorldPosition(position, bounds);
        return new(map.X + normalized.X * map.Width, map.Y + (1 - normalized.Y) * map.Height);
    }
}
