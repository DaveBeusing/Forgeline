using System.Numerics;
using ForgeLine.World;

namespace ForgeLine.Presentation;

public sealed partial class RtsInformationOverlayRenderer
{
    private static readonly string[] SectorMarks = ["?", "S", "C", "T", "L", "E"];

    /// <summary>Draws the pattern and letter of every sector and the front line below the minimap symbols.</summary>
    private void EmitSectors(SectorControlSnapshot sectors, bool showStates, in HudRect map, in AxisAlignedBounds bounds,
        float scale, int width, int height, bool showUnknown = true)
    {
        if (showStates) EmitSectorPattern(sectors, map, bounds, width, height);
        Vector4 front = new(1, .36f, .22f, 1);
        float line = MathF.Max(1.5f, 2 * scale);
        for (int index = 0; index < sectors.Front.Count; index++)
        {
            FrontLineSegment segment = sectors.Front[index];
            Vector2 start = MapGrid.OnMap(segment.Start, map, bounds), end = MapGrid.OnMap(segment.End, map, bounds);
            EmitPixelLine(start, end, line, front, width, height);
            if ((index & 3) == 0)
                EmitPixelLine(end, end + new Vector2(segment.TowardsEnemy.X, -segment.TowardsEnemy.Y) * 5 * scale, line, front, width, height);
        }

        if (!showStates) return;
        float size = 12 * scale;
        foreach (SectorControlReadModel sector in sectors.Sectors.Each())
        {
            if (!showUnknown && sector.State == SectorState.Unknown) continue;
            Vector2 center = MapGrid.OnMap(sector.Position, map, bounds);
            var box = new HudRect(Math.Clamp(center.X - size * .5f, map.X, MathF.Max(map.X, map.Right - size)),
                Math.Clamp(center.Y - size * .5f, map.Y, MathF.Max(map.Y, map.Bottom - size)), size, size);
            EmitQuad(box.X, box.Y, box.Width, box.Height, ForgeLineUiPalette.BackgroundDeep with { W = .85f }, width, height);
            string mark = SectorMarks[sector.State == SectorState.Lost && !sector.Held ? 5 : (int)sector.State];
            Vector4 color = SectorControlRules.Color(sector.State);
            if (!_text.AddCentered(mark, box, 11 * scale, color, width, height))
                EmitText(mark, box.X + 3 * scale, box.Y + 2 * scale, box.Right, color, scale * .7f, width, height);
            EmitAirspace(sector.Airspace, box, scale, width, height);
        }
    }

    /// <summary>A wing above the letter: upwards for the own airspace, downwards for the one of the enemy, both when nobody controls it.</summary>
    private void EmitAirspace(AirspaceState state, in HudRect box, float scale, int width, int height)
    {
        if (state == AirspaceState.Open) return;
        Vector4 color = AirspaceRules.Color(state);
        float line = MathF.Max(1.5f, 1.5f * scale), rise = 4 * scale, bottom = box.Y - 2 * scale;
        EmitQuad(box.X, bottom - rise - 2 * scale, box.Width, rise + 3 * scale, ForgeLineUiPalette.BackgroundDeep with { W = .85f }, width, height);
        if (state != AirspaceState.Enemy) EmitWing(box, bottom, bottom - rise, line, color, width, height);
        if (state != AirspaceState.Own) EmitWing(box, bottom - rise, bottom, line, color, width, height);
    }

    private void EmitWing(in HudRect box, float ends, float middle, float line, Vector4 color, int width, int height)
    {
        var top = new Vector2(box.X + box.Width * .5f, middle);
        EmitPixelLine(new(box.X + line, ends), top, line, color, width, height);
        EmitPixelLine(top, new(box.Right - line, ends), line, color, width, height);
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
                    Vector2 a = MapGrid.OnMap(CellCorner(bounds, start, z), map, bounds), b = MapGrid.OnMap(CellCorner(bounds, x, z + 1), map, bounds);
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
}
